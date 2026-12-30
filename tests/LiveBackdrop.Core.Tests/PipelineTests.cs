using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Output;
using LiveBackdrop.Core.Pipeline;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Sources;
using static LiveBackdrop.Core.Tests.SourceTests;

namespace LiveBackdrop.Core.Tests;

public class PipelineTests
{
    private const int W = 64, H = 36;

    /// <summary>Foreground camera = 250 grey, background camera = 40 grey; "bad" cameras fail.</summary>
    private sealed class Factory : IFrameSourceFactory
    {
        public IFrameSource Create(CameraDefinition camera, DecodeTarget target) => camera.Address switch
        {
            "fg" => new FakeSource(int.MaxValue, false, value: 250, width: target.Width, height: target.Height),
            "bg" => new FakeSource(int.MaxValue, false, value: 40, width: target.Width, height: target.Height),
            var a when a.EndsWith(".mp4") => new FakeSource(int.MaxValue, false, value: 120, width: target.Width, height: target.Height),
            _ => new FakeSource(0, fail: true, width: target.Width, height: target.Height),
        };
    }

    /// <summary>The "person" is the left half of the frame.</summary>
    private sealed class LeftHalf : ISegmenter
    {
        public string Description => "left half";
        public void Segment(Frame frame, AlphaMask mask)
        {
            for (int y = 0; y < mask.Height; y++)
                for (int x = 0; x < mask.Width; x++)
                    mask.Data[y * mask.Width + x] = (byte)(x < mask.Width / 2 ? 255 : 0);
        }
        public void Reset() { }
        public void Dispose() { }
    }

    private sealed class CaptureSink : IFrameSink
    {
        private Frame? _last;
        public string Name => "capture";
        public int Count;
        public void Write(Frame frame) { lock (this) { _last = frame.Clone(); Count++; } }
        public Frame? Last { get { lock (this) return _last; } }
        public void Dispose() { }
    }

    private static CameraDefinition Cam(string addr) => new() { Name = addr, Address = addr, Kind = CameraKind.Rtsp };
    private static byte G(Frame f, int x, int y) => f.Data[(y * f.Width + x) * 4 + 1];

    private static BackdropPipeline Create(out CaptureSink sink, ReconnectPolicy? policy = null)
    {
        var p = new BackdropPipeline(W, H, 30, new Factory(), () => new LeftHalf(),
            policy ?? new ReconnectPolicy(InitialDelay: TimeSpan.FromMilliseconds(20), StallTimeout: TimeSpan.FromSeconds(1)));
        sink = new CaptureSink();
        p.AddSink(sink);
        p.Effects = new EffectSettings(BackgroundRemoval: true, BlurPercent: 0, MaskSmoothing: 0, MaskFeather: 0);
        return p;
    }

    [Fact]
    public async Task Composites_person_over_live_background()
    {
        using var p = Create(out var sink);
        p.SetForeground(Cam("fg"));
        p.SetBackground(Cam("bg"));
        p.Start();

        await WaitUntil(() => p.Status.BackgroundMode == BackgroundMode.Live && p.Status.Foreground == SourceState.Live && sink.Count > 10);
        await Task.Delay(100);
        var f = sink.Last!;
        Assert.Equal(250, G(f, 2, H / 2));      // person
        Assert.Equal(40, G(f, W - 3, H / 2));   // live background
    }

    [Fact]
    public async Task Falls_back_to_static_image_when_background_stream_fails()
    {
        using var p = Create(out var sink);
        var fallback = new Frame(W, H); fallback.Fill(0, 100, 0);
        p.SetFallback(fallback);
        p.SetForeground(Cam("fg"));
        p.SetBackground(Cam("broken"));
        p.Start();

        await WaitUntil(() => p.Status.Foreground == SourceState.Live && sink.Count > 10);
        await Task.Delay(100);
        Assert.Equal(BackgroundMode.Fallback, p.Status.BackgroundMode);
        Assert.Equal(100, G(sink.Last!, W - 3, H / 2));
        Assert.Equal(250, G(sink.Last!, 2, H / 2));
    }

    [Fact]
    public async Task Switching_background_live_takes_effect_without_restart()
    {
        using var p = Create(out var sink);
        var fallback = new Frame(W, H); fallback.Fill(0, 100, 0);
        p.SetFallback(fallback);
        p.SetForeground(Cam("fg"));
        p.Start();
        await WaitUntil(() => p.Status.Foreground == SourceState.Live && sink.Count > 5);
        Assert.Equal(BackgroundMode.Static, p.Status.BackgroundMode);

        p.SetBackground(Cam("bg"));
        await WaitUntil(() => p.Status.BackgroundMode == BackgroundMode.Live);
        await Task.Delay(100);
        Assert.Equal(40, G(sink.Last!, W - 3, H / 2));
    }

    [Fact]
    public async Task With_removal_off_the_camera_passes_through()
    {
        using var p = Create(out var sink);
        p.Effects = p.Effects with { BackgroundRemoval = false };
        p.SetForeground(Cam("fg"));
        p.SetBackground(Cam("bg"));
        p.Start();
        await WaitUntil(() => p.Status.Foreground == SourceState.Live && sink.Count > 10);
        // The first frames after the camera goes live can still be background-only on a slow machine.
        await WaitUntil(() => sink.Last is { } f && G(f, W - 3, H / 2) == 250);
        Assert.Equal(250, G(sink.Last!, W - 3, H / 2));
    }

    [Fact]
    public async Task Shows_the_daylight_recording_while_the_background_is_at_night()
    {
        using var p = Create(out var sink);
        p.NightCheckIntervalMs = 10;
        p.Night.Hold = 3;
        p.Effects = p.Effects with { BackgroundRemoval = false, AlwaysDaylight = true };
        p.SetBackground(Cam("bg")); // a colourless (night-vision-like) picture
        p.SetDaylightLoop("day.mp4");
        p.Start();
        // No foreground camera: the output is the background.
        await WaitUntil(() => p.ShowingDaylight);
        await WaitUntil(() => sink.Last is { } f && G(f, 5, 5) == 120);

        // Switched off: back to the live picture.
        p.Effects = p.Effects with { AlwaysDaylight = false };
        await WaitUntil(() => !p.ShowingDaylight);
        await WaitUntil(() => sink.Last is { } f && G(f, 5, 5) == 40);
    }

    [Fact]
    public async Task Be_right_back_hides_you_and_comes_back()
    {
        using var p = Create(out var sink);
        p.SetForeground(Cam("fg"));
        p.SetBackground(Cam("bg"));
        p.Start();
        await WaitUntil(() => sink.Last is { } f0 && G(f0, 2, H / 2) == 250 && G(f0, W - 2, H / 2) == 40);

        // Card: you're gone, the background shows, and the card is drawn over it.
        var card = new Frame(W, H); // fully transparent...
        int i = (2 * W + 2) * 4;   // ...except one opaque pixel at (2, 2)
        card.Data[i] = 0; card.Data[i + 1] = 200; card.Data[i + 2] = 0; card.Data[i + 3] = 255;
        p.SetAway(AwayMode.Card, card);
        Assert.Equal(AwayMode.Card, p.Away);
        await WaitUntil(() => sink.Last is { } f && G(f, 2, H / 2) == 40);
        Assert.Equal(200, G(sink.Last!, 2, 2));

        // Back: you reappear.
        p.SetAway(AwayMode.Off);
        await WaitUntil(() => sink.Last is { } f && G(f, 2, H / 2) == 250 && G(f, 2, 2) == 250);

        // Frozen: the picture holds even when what it would show changes.
        p.SetAway(AwayMode.Frozen);
        await WaitUntil(() => p.Status.Away == AwayMode.Frozen);
        int before = sink.Count;
        p.Effects = p.Effects with { BackgroundRemoval = false }; // live output would be all 250
        await WaitUntil(() => sink.Count > before + 10);
        Assert.Equal(40, G(sink.Last!, W - 2, H / 2));

        p.SetAway(AwayMode.Off);
        await WaitUntil(() => sink.Last is { } f && G(f, W - 2, H / 2) == 250);
    }

    [Fact]
    public async Task Hide_me_shows_only_the_background_with_no_card()
    {
        using var p = Create(out var sink);
        p.SetForeground(Cam("fg"));
        p.SetBackground(Cam("bg"));
        p.Start();
        await WaitUntil(() => sink.Last is { } f0 && G(f0, 2, H / 2) == 250);

        // A card handed over anyway isn't drawn: Hide me shows the scene and nothing else.
        var card = new Frame(W, H);
        int i = (2 * W + 2) * 4;
        card.Data[i + 1] = 200; card.Data[i + 3] = 255;
        p.SetAway(AwayMode.Hidden, card);
        await WaitUntil(() => p.Status.Away == AwayMode.Hidden);
        await WaitUntil(() => sink.Last is { } f && G(f, 2, H / 2) == 40);
        Assert.Equal(40, G(sink.Last!, 2, 2));

        p.SetAway(AwayMode.Off);
        await WaitUntil(() => sink.Last is { } f && G(f, 2, H / 2) == 250);
    }

    /// <summary>A "GPU" that does the work with the CPU code, counting what was asked of it.</summary>
    private sealed class CpuGpu : IGpuEffects
    {
        private readonly Compositor _c = new();
        private Frame? _bg, _last;
        public int Readbacks, Nv12s, KeptOnDevice;
        public string Name => "test GPU";
        public bool SupportsNv12 => true;
        public void PrepareBackground(Frame background, int blurPercent, ColorAdjustment color)
        {
            _c.PrepareBackground(background, blurPercent, color);
            _bg = background.Clone();
        }
        public void Blend(Frame foreground, AlphaMask mask, Frame? output, ChannelGains gains = default)
        {
            _last ??= new Frame(foreground.Width, foreground.Height);
            Compositor.Blend(foreground, _bg!, mask, _last, gains == default ? ChannelGains.One : gains);
            if (output is null) Interlocked.Increment(ref KeptOnDevice); else _last.CopyTo(output);
        }
        public void ToNv12(byte[] nv12) { Interlocked.Increment(ref Nv12s); Nv12Converter.Convert(_last!, nv12); }
        public void ReadResult(Frame output) { Interlocked.Increment(ref Readbacks); _last!.CopyTo(output); }
        public void Dispose() { }
    }

    private sealed class Nv12Capture : INv12Sink
    {
        public string Name => "nv12";
        public int Bgra, Nv12;
        public byte[]? Last;
        public void Write(Frame frame) { lock (this) { Bgra++; Last = new byte[Nv12Converter.BufferSize(frame.Width, frame.Height)]; Nv12Converter.Convert(frame, Last); } }
        public void WriteNv12(ReadOnlySpan<byte> nv12, int width, int height) { lock (this) { Nv12++; Last = nv12.ToArray(); } }
        public void Dispose() { }
    }

    [Fact]
    public async Task Only_the_camera_watching_keeps_the_frame_on_the_GPU()
    {
        var gpu = new CpuGpu();
        using var p = new BackdropPipeline(W, H, 30, new Factory(), () => new LeftHalf(),
            new ReconnectPolicy(InitialDelay: TimeSpan.FromMilliseconds(20), StallTimeout: TimeSpan.FromSeconds(1)));
        p.GpuEffectsFactory = () => gpu;
        p.Effects = new EffectSettings(BackgroundRemoval: true, BlurPercent: 0, MaskSmoothing: 0, MaskFeather: 0);
        var cam = new Nv12Capture();
        p.AddSink(cam);
        p.SetForeground(Cam("fg"));
        p.SetBackground(Cam("bg"));
        p.Start();

        // Nobody else looking: NV12 straight from the "GPU", no BGRA readback.
        // (Until your camera is live, the background-only frames are plain CPU copies.)
        await WaitUntil(() => cam.Nv12 > 5);
        int bgra0; lock (cam) bgra0 = cam.Bgra;
        int nv0 = cam.Nv12;
        await WaitUntil(() => cam.Nv12 > nv0 + 10);
        lock (cam) Assert.Equal(bgra0, cam.Bgra);
        Assert.Equal(0, gpu.Readbacks);
        Assert.True(gpu.KeptOnDevice > 0);
        // Left half is you (Y of 250 grey), right half the background (Y of 40 grey).
        byte[] last; lock (cam) last = cam.Last!;
        Assert.Equal(((66 + 129 + 25) * 250 + 128 >> 8) + 16, last[H / 2 * W + 2]);
        Assert.Equal(((66 + 129 + 25) * 40 + 128 >> 8) + 16, last[H / 2 * W + W - 2]);

        // The window opens (a preview listener): BGRA comes back again.
        int seen = 0;
        Action<Frame> preview = f => Interlocked.Increment(ref seen);
        p.FrameReady += preview;
        await WaitUntil(() => seen > 5);
        Assert.True(gpu.Readbacks > 0 || cam.Bgra > 0);
        p.FrameReady -= preview;

        // Be right back draws on the CPU, so the camera gets that picture.
        p.SetAway(AwayMode.Card);
        int before; lock (cam) before = cam.Bgra;
        await WaitUntil(() => { lock (cam) return cam.Bgra > before + 3; });
        lock (cam) last = cam.Last!;
        Assert.Equal(((66 + 129 + 25) * 40 + 128 >> 8) + 16, last[H / 2 * W + 2]); // you're hidden
    }

    [Fact]
    public async Task Keeps_emitting_frames_without_any_camera()
    {
        using var p = Create(out var sink);
        p.Start();
        await WaitUntil(() => sink.Count > 5);
        Assert.Equal(BackgroundMode.Static, p.Status.BackgroundMode);
    }

    [Fact]
    public async Task Captures_an_empty_room_and_uses_it_to_correct_the_AI()
    {
        using var p = Create(out var sink);
        p.SetForeground(Cam("fg"));
        p.SetBackground(Cam("bg"));
        p.Start();
        await WaitUntil(() => p.Status.Foreground == SourceState.Live && sink.Count > 5);

        // The fake camera never changes, so the "empty room" is exactly what it shows.
        var plate = await p.CaptureCleanPlateAsync(TimeSpan.FromMilliseconds(400));
        Assert.True(plate.MovingFraction < 0.01);
        plate.Name = "Test room";
        p.Effects = p.Effects with { CutoutMode = CutoutMode.AiAndEmptyRoom };
        p.SetCleanPlates(new[] { plate });
        await WaitUntil(() => p.Status.CleanPlate == CleanPlateState.Active && p.Status.Method == CutoutMethod.AiAndEmptyRoom);
        Assert.Equal("Test room", p.Status.ActivePlate);
        await Task.Delay(150);

        // The AI says the left half is a person, but nothing differs from the empty room,
        // so at full strength the plate overrules it and the background shows through.
        p.Effects = p.Effects with { CleanPlateStrength = 100 };
        // Mask smoothing eases into the change over a few frames; slow CI machines need longer.
        await WaitUntil(() => G(sink.Last!, W / 2 - 2, H / 2) == 40);
        var f = sink.Last!;
        Assert.Equal(40, G(f, W / 2 - 2, H / 2));
        Assert.Equal(40, G(f, 2, H / 2));

        p.SetCleanPlates(Array.Empty<CleanPlate>());
        await WaitUntil(() => p.Status.CleanPlate == CleanPlateState.Off && p.Status.Method == CutoutMethod.AiOnly);
        await WaitUntil(() => G(sink.Last!, W / 2 - 2, H / 2) == 250);
        Assert.Equal(250, G(sink.Last!, W / 2 - 2, H / 2));
    }

    /// <summary>An AI that sees nobody (the fake camera shows an empty room), and counts its runs.</summary>
    private sealed class Nobody : ISegmenter
    {
        public int Runs;
        public string Description => "nobody";
        public void Segment(Frame frame, AlphaMask mask) { Interlocked.Increment(ref Runs); mask.Fill(0); }
        public void Reset() { }
        public void Dispose() { }
    }

    [Fact]
    public async Task Automatic_mode_drops_the_AI_once_the_empty_room_agrees_with_it()
    {
        var ai = new Nobody();
        using var p = new BackdropPipeline(W, H, 30, new Factory(), () => ai,
            new ReconnectPolicy(InitialDelay: TimeSpan.FromMilliseconds(20), StallTimeout: TimeSpan.FromSeconds(1)));
        var sink = new CaptureSink();
        p.AddSink(sink);
        p.Effects = new EffectSettings(BackgroundRemoval: true, BlurPercent: 0, MaskSmoothing: 0, MaskFeather: 0, CutoutMode: CutoutMode.Automatic);
        p.SetForeground(Cam("fg"));
        p.Start();
        // Frames reach the sink before the cut-out has run once, so wait for it to report a method.
        await WaitUntil(() => p.Status.Foreground == SourceState.Live && sink.Count > 5 && p.Status.Method != CutoutMethod.None);
        Assert.Equal(CutoutMethod.AiOnly, p.Status.Method); // no empty-room picture yet

        p.SetCleanPlates(new[] { await p.CaptureCleanPlateAsync(TimeSpan.FromMilliseconds(300)) });
        await WaitUntil(() => p.Status.Method == CutoutMethod.EmptyRoomOnly, TimeSpan.FromSeconds(10));

        // Now the AI only spot-checks: a burst of 3 frames every 2 seconds, nowhere near the frame rate.
        int before = Volatile.Read(ref ai.Runs);
        await Task.Delay(1500);
        Assert.InRange(Volatile.Read(ref ai.Runs) - before, 0, CutoutController.CheckFrames);
        Assert.Equal(CleanPlateState.Active, p.Status.CleanPlate);
    }

    [Fact]
    public async Task A_failing_segmenter_degrades_to_passthrough_instead_of_crashing()
    {
        using var p = new BackdropPipeline(W, H, 30, new Factory(), () => throw new FileNotFoundException("no model"),
            new ReconnectPolicy());
        var sink = new CaptureSink();
        p.AddSink(sink);
        p.SetForeground(Cam("fg"));
        p.Start();
        await WaitUntil(() => sink.Count > 10 && p.Status.Segmenter.StartsWith("Unavailable"));
        Assert.Contains("no model", p.Status.Segmenter);
    }
}
