using System.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Output;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Core.Wyze;

namespace LiveBackdrop.Core.Tests;

/// <summary>
/// End-to-end tests that need real Windows pieces. CI opts in:
///  LIVEBACKDROP_VCAM_TEST=1  — the LiveBackdrop Camera driver is registered;
///  LIVEBACKDROP_GO2RTC=path  — a go2rtc executable to host.
/// Elsewhere they return immediately.
/// </summary>
public class WindowsEndToEndTests
{
    private static string? Ffmpeg => FfmpegLocator.Find();

    [Fact]
    public async Task Virtual_camera_driver_shows_frames_published_by_the_app()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("LIVEBACKDROP_VCAM_TEST") != "1" || Ffmpeg is null) return;

        // 1. The camera is listed like any webcam.
        var listing = await RunFfmpegText(FfmpegArguments.ListWindowsDevices());
        Assert.Contains("LiveBackdrop Camera", listing);

        // 2. Publish a solid colour and capture it back through DirectShow.
        const int W = 640, H = 360;
        using var sink = new SharedMemoryCameraSink(FrameQueueLayout.LiveBackdropMappingName, "LiveBackdrop Camera", W, H, 30);
        Assert.Null(sink.LastConsumer); // nobody has used it yet
        var frame = new Frame(W, H);
        frame.Fill(b: 40, g: 180, r: 220); // orange-ish
        using var cts = new CancellationTokenSource();
        var writer = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested) { sink.Write(frame); await Task.Delay(30); }
        });

        try
        {
            var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-f", "dshow", "-video_size", $"{W}x{H}",
                "-i", "video=LiveBackdrop Camera", "-frames:v", "15", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" };
            Frame? last = null;
            int n = 0;
            using var src = new FfmpegFrameSource(Ffmpeg, args, W, H, "dshow capture");
            await src.RunAsync(f => { last = f.Clone(); n++; }, new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);

            Assert.True(n >= 10, $"Only {n} frames captured.");
            int i = (H / 2 * W + W / 2) * 4;
            // Through NV12 and back: allow for limited-range rounding.
            Assert.InRange((int)last!.Data[i + 2], 205, 235); // R
            Assert.InRange((int)last.Data[i + 1], 165, 195);  // G
            Assert.InRange((int)last.Data[i], 25, 60);        // B

            // 3. The driver reported that an app (ffmpeg, standing in for Zoom) was taking frames.
            var consumer = sink.LastConsumer;
            Assert.NotNull(consumer);
            Assert.True(consumer!.Value.Ago < TimeSpan.FromSeconds(5), $"Last heartbeat {consumer.Value.Ago} ago.");
            Assert.NotEqual(0, consumer.Value.ProcessId);
            Assert.NotEqual(Environment.ProcessId, consumer.Value.ProcessId);
        }
        finally
        {
            cts.Cancel();
            await writer;
        }
    }

    [Fact]
    public async Task An_app_opening_the_camera_wakes_a_camera_on_standby()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("LIVEBACKDROP_VCAM_TEST") != "1" || Ffmpeg is null) return;

        // The app keeps the queue open but produces nothing until someone watches.
        const int W = 640, H = 360;
        using var sink = new SharedMemoryCameraSink(FrameQueueLayout.LiveBackdropMappingName, "LiveBackdrop Camera", W, H, 30);
        sink.Standby();
        var frame = new Frame(W, H);
        frame.Fill(b: 200, g: 60, r: 30); // blue-ish
        using var cts = new CancellationTokenSource();
        bool woke = false;
        var app = Task.Run(async () =>
        {
            // Like AppController: wait for the driver's heartbeat, then start "processing".
            while (!cts.IsCancellationRequested && sink.LastConsumer is null) await Task.Delay(50);
            woke = !cts.IsCancellationRequested;
            while (!cts.IsCancellationRequested) { sink.Write(frame); await Task.Delay(30); }
        });

        try
        {
            var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-f", "dshow", "-video_size", $"{W}x{H}",
                "-i", "video=LiveBackdrop Camera", "-frames:v", "90", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" };
            Frame? first = null, last = null;
            using var src = new FfmpegFrameSource(Ffmpeg, args, W, H, "dshow standby");
            await src.RunAsync(f => { first ??= f.Clone(); last = f.Clone(); }, new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);

            Assert.True(woke, "The driver never reported the app while showing its placeholder.");
            int i = (H / 2 * W + W / 2) * 4;
            Assert.True(first!.Data[i] < 120, "The first frame should be the placeholder, not the app's picture.");
            Assert.InRange((int)last!.Data[i], 180, 225);  // B: the app's frames arrived once it woke
            Assert.InRange((int)last.Data[i + 2], 15, 50); // R
        }
        finally
        {
            cts.Cancel();
            await app;
        }
    }

    [Fact]
    public async Task Virtual_camera_shows_a_placeholder_when_the_app_is_not_publishing()
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("LIVEBACKDROP_VCAM_TEST") != "1" || Ffmpeg is null) return;
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-f", "dshow", "-video_size", "1280x720",
            "-i", "video=LiveBackdrop Camera", "-frames:v", "3", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" };
        int n = 0;
        using var src = new FfmpegFrameSource(Ffmpeg, args, 1280, 720, "dshow placeholder");
        await src.RunAsync(_ => n++, new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token);
        Assert.Equal(3, n);
    }

    [Fact]
    public async Task Go2rtc_host_relays_a_stream_to_local_rtsp()
    {
        var exe = Environment.GetEnvironmentVariable("LIVEBACKDROP_GO2RTC");
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe) || Ffmpeg is null) return;

        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var clip = Path.Combine(dir.FullName, "clip.mp4");
            await RunFfmpegText(new() { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=15", "-t", "20",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-g", "15", clip });

            using var host = new Go2RtcHost(exe, Path.Combine(dir.FullName, "go2rtc"));
            var url = await host.PrepareAsync("test_clip", "ffmpeg:" + clip + "#video=h264", CancellationToken.None);
            Assert.StartsWith($"rtsp://127.0.0.1:{host.RtspPort}/", url);

            var cam = new LiveBackdrop.Core.Config.CameraDefinition { Kind = LiveBackdrop.Core.Config.CameraKind.Rtsp, Address = url };
            int n = 0;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            using var src = new FfmpegFrameSource(Ffmpeg, FfmpegArguments.ForStream(cam, url, new DecodeTarget(320, 180, 15)), 320, 180, "relay");
            await src.RunAsync(_ => { if (++n >= 5) cts.Cancel(); }, cts.Token);
            Assert.True(n >= 5, $"Only {n} frames came through go2rtc.");

            // Registering the same stream again is harmless (it's done on every reconnect).
            await host.PrepareAsync("test_clip", "ffmpeg:" + clip + "#video=h264", CancellationToken.None);
        }
        finally
        {
            try { dir.Delete(true); } catch (IOException) { }
        }
    }

    private static async Task<string> RunFfmpegText(List<string> args)
    {
        var psi = new ProcessStartInfo(Ffmpeg!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        var outp = p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        return await err + await outp;
    }
}
