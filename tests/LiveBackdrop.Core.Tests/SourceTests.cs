using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Tests;

public class SourceTests
{
    [Fact]
    public void Rtsp_arguments_use_tcp_low_latency_and_normalise_output()
    {
        var cam = new CameraDefinition { Kind = CameraKind.Rtsp, Address = "rtsp://x/live" };
        var a = FfmpegArguments.ForStream(cam, cam.Address, new DecodeTarget(1280, 720, 30));
        Assert.Contains("-rtsp_transport", a);
        Assert.Equal("tcp", a[a.IndexOf("-rtsp_transport") + 1]);
        Assert.Equal("rtsp://x/live", a[a.IndexOf("-i") + 1]);
        Assert.Equal("fps=30,scale=1280:720:force_original_aspect_ratio=increase,crop=1280:720,format=bgra", a[a.IndexOf("-vf") + 1]);
        Assert.Equal("pipe:1", a[^1]);
    }

    [Fact]
    public void Image_files_loop_and_videos_stream_loop()
    {
        var img = FfmpegArguments.ForStream(new CameraDefinition { Kind = CameraKind.File, Address = "a.JPG" }, "a.JPG", new DecodeTarget(640, 360, 15));
        Assert.Contains("-loop", img);
        var vid = FfmpegArguments.ForStream(new CameraDefinition { Kind = CameraKind.File, Address = "a.mp4" }, "a.mp4", new DecodeTarget(640, 360, 15));
        Assert.Contains("-stream_loop", vid);
    }

    [Fact]
    public void Credentials_are_percent_encoded_into_the_url_and_redacted_for_logs()
    {
        var url = FfmpegArguments.WithCredentials("rtsp://192.168.1.20:8554/garden", "me", "p@ss:w/rd");
        Assert.StartsWith("rtsp://me:p%40ss%3Aw%2Frd@192.168.1.20:8554/garden", url);
        Assert.Equal("rtsp://me:***@192.168.1.20:8554/garden", FfmpegArguments.Redact(url));
        // Existing user-info is left alone.
        Assert.Equal("rtsp://a:b@h/x", FfmpegArguments.WithCredentials("rtsp://a:b@h/x", "c", "d"));
        Assert.Equal("rtsp://h/x", FfmpegArguments.WithCredentials("rtsp://h/x", null, "d"));
    }

    [Fact]
    public void Parses_modern_dshow_device_listing_and_skips_audio_alternates_and_own_output()
    {
        const string text = """
            [dshow @ 000001] "Integrated Camera" (video)
            [dshow @ 000001]   Alternative name "@device_pnp_\\?\usb#vid_0000"
            [dshow @ 000001] "OBS Virtual Camera" (video)
            [dshow @ 000001] "Elgato Cam Link 4K" (none)
            [dshow @ 000001] "Microphone (Realtek)" (audio)
            """;
        Assert.Equal(new[] { "Integrated Camera" }, LocalCameraEnumerator.ParseDshowListing(text));
    }

    [Fact]
    public void Parses_legacy_dshow_device_listing()
    {
        const string text = """
            [dshow @ 0] DirectShow video devices (some may be both video and audio devices)
            [dshow @ 0]  "Logitech BRIO"
            [dshow @ 0]     Alternative name "@device_pnp_x"
            [dshow @ 0] DirectShow audio devices
            [dshow @ 0]  "Microphone"
            """;
        Assert.Equal(new[] { "Logitech BRIO" }, LocalCameraEnumerator.ParseDshowListing(text));
    }

    [Fact]
    public void Backoff_doubles_and_caps()
    {
        var p = new ReconnectPolicy(InitialDelay: TimeSpan.FromSeconds(1), MaxDelay: TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.Zero, p.DelayForAttempt(0));
        Assert.Equal(TimeSpan.FromSeconds(1), p.DelayForAttempt(1));
        Assert.Equal(TimeSpan.FromSeconds(4), p.DelayForAttempt(3));
        Assert.Equal(TimeSpan.FromSeconds(10), p.DelayForAttempt(30));
    }

    [Fact]
    public async Task Resilient_source_reconnects_after_the_stream_drops()
    {
        int attempts = 0;
        var policy = new ReconnectPolicy(InitialDelay: TimeSpan.FromMilliseconds(20), MaxDelay: TimeSpan.FromMilliseconds(40), StallTimeout: TimeSpan.FromSeconds(2));
        using var src = new ResilientFrameSource("test", 8, 8, () =>
        {
            int n = Interlocked.Increment(ref attempts);
            return new FakeSource(framesBeforeFailure: n == 1 ? 3 : int.MaxValue, fail: n == 1);
        }, policy);

        src.Start();
        await WaitUntil(() => attempts >= 2 && src.State == SourceState.Live);
        var f = new Frame(8, 8);
        long seq = 0;
        Assert.True(src.TryCopyLatest(f, ref seq));
        Assert.True(src.HasFreshFrame);
    }

    [Fact]
    public async Task Resilient_source_gives_up_when_recovery_is_disabled()
    {
        using var src = new ResilientFrameSource("test", 8, 8, () => new FakeSource(1, fail: true), new ReconnectPolicy(Enabled: false));
        src.Start();
        await WaitUntil(() => src.State == SourceState.Failed);
        Assert.Contains("boom", src.LastError);
    }

    [Fact]
    public async Task Resilient_source_watchdog_restarts_a_stalled_stream()
    {
        int attempts = 0;
        var policy = new ReconnectPolicy(InitialDelay: TimeSpan.FromMilliseconds(10), StallTimeout: TimeSpan.FromMilliseconds(600));
        using var src = new ResilientFrameSource("test", 8, 8, () =>
        {
            Interlocked.Increment(ref attempts);
            return new FakeSource(framesBeforeFailure: 2, fail: false, hangAfter: true);
        }, policy);
        src.Start();
        await WaitUntil(() => attempts >= 2, TimeSpan.FromSeconds(8));
    }

    internal static async Task WaitUntil(Func<bool> cond, TimeSpan? timeout = null)
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (!cond())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("Condition not met in time.");
            await Task.Delay(20);
        }
    }

    /// <summary>Emits solid frames; optionally fails or hangs after N frames.</summary>
    internal sealed class FakeSource : IFrameSource
    {
        private readonly int _n; private readonly bool _fail, _hang;
        private readonly byte _value;
        private readonly int _w, _h;
        public FakeSource(int framesBeforeFailure, bool fail, bool hangAfter = false, byte value = 200, int width = 8, int height = 8)
        { _n = framesBeforeFailure; _fail = fail; _hang = hangAfter; _value = value; _w = width; _h = height; }
        public string Description => "fake";
        public async Task RunAsync(FrameCallback onFrame, CancellationToken ct)
        {
            var f = new Frame(_w, _h);
            for (int i = 0; i < _n && !ct.IsCancellationRequested; i++)
            {
                f.Fill(_value, _value, _value);
                onFrame(f);
                await Task.Delay(10, ct);
            }
            if (_hang) await Task.Delay(Timeout.Infinite, ct);
            if (_fail) throw new FrameSourceException("boom");
        }
        public void Dispose() { }
    }
}

public class FfmpegEnvironmentTests
{
    [Fact]
    public void Ffmpeg_gets_the_trusted_certificates_for_https_streams()
    {
        var certs = Path.GetTempFileName();
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("ffmpeg");
            psi.Environment.Remove("SSL_CERT_FILE");
            LiveBackdrop.Core.Sources.FfmpegLocator.PrepareEnvironment(psi, certs);
            if (OperatingSystem.IsWindows()) Assert.False(psi.Environment.ContainsKey("SSL_CERT_FILE"));
            else Assert.Equal(certs, psi.Environment["SSL_CERT_FILE"]);

            // A setting the user already has is kept.
            var own = new System.Diagnostics.ProcessStartInfo("ffmpeg");
            own.Environment["SSL_CERT_FILE"] = "/opt/my-certs.pem";
            LiveBackdrop.Core.Sources.FfmpegLocator.PrepareEnvironment(own, certs);
            Assert.Equal("/opt/my-certs.pem", own.Environment["SSL_CERT_FILE"]);

            // No file, no change.
            var none = new System.Diagnostics.ProcessStartInfo("ffmpeg");
            none.Environment.Remove("SSL_CERT_FILE");
            LiveBackdrop.Core.Sources.FfmpegLocator.PrepareEnvironment(none, certs + ".missing");
            Assert.False(none.Environment.ContainsKey("SSL_CERT_FILE"));
        }
        finally { File.Delete(certs); }
    }
}
