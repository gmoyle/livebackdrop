using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Tests;

/// <summary>
/// Tests against the real ffmpeg binary and the real RVM model. They are
/// skipped (pass trivially) when those aren't available on the machine.
/// Set LIVEBACKDROP_MODEL to the .onnx path to run the model test.
/// </summary>
public class IntegrationTests
{
    private static string? Ffmpeg => FfmpegLocator.Find();

    [Fact]
    public async Task Ffmpeg_source_decodes_frames_at_the_requested_size()
    {
        if (Ffmpeg is null) return;
        var args = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=640x480:rate=30", "-frames:v", "5",
            "-vf", FfmpegArguments.VideoFilter(new DecodeTarget(320, 180, 30)), "-pix_fmt", "bgra", "-f", "rawvideo", "pipe:1" };
        using var src = new FfmpegFrameSource(Ffmpeg, args, 320, 180, "testsrc");
        int n = 0;
        await src.RunAsync(f => { Assert.Equal(320, f.Width); n++; }, CancellationToken.None);
        Assert.Equal(5, n);
    }

    [Fact]
    public async Task Records_a_daylight_clip_that_plays_back_as_a_looping_file()
    {
        if (Ffmpeg is null) return;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(dir.FullName, "cam.mp4");
            using var rec = new DaylightRecorder(Ffmpeg, path, 320, 180, fps: 15, seconds: 6);
            var done = new TaskCompletionSource<bool>();
            rec.Finished += (_, ok) => done.TrySetResult(ok);
            var frame = new Frame(320, 180);
            frame.Fill(60, 150, 90); // a green garden
            for (long t = 0; t < 8000 && !rec.IsFinished; t += 33)
            {
                rec.Offer(frame, t);
                await Task.Delay(2);
            }
            Assert.True(await done.Task.WaitAsync(TimeSpan.FromSeconds(60)));
            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".part.mp4"));

            // Played the way the pipeline does: a looping file source.
            var cam = new CameraDefinition { Name = "day", Kind = CameraKind.File, Address = path };
            var args = FfmpegArguments.ForStream(cam, path, new DecodeTarget(320, 180, 15));
            using var src = new FfmpegFrameSource(Ffmpeg, args, 320, 180, "daylight");
            Frame? last = null;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await src.RunAsync(f => last = f.Clone(), cts.Token); } catch (OperationCanceledException) { }
            Assert.NotNull(last);
            Assert.InRange((int)last!.Data[(90 * 320 + 160) * 4 + 1], 135, 165); // still green after H.264
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Ffmpeg_source_reports_a_useful_error_for_a_bad_input()
    {
        if (Ffmpeg is null) return;
        var cam = new CameraDefinition { Kind = CameraKind.File, Address = "/definitely/missing.mp4" };
        using var src = new FfmpegFrameSource(Ffmpeg, FfmpegArguments.ForStream(cam, cam.Address, new DecodeTarget(64, 36, 10)), 64, 36, "bad");
        var ex = await Assert.ThrowsAsync<FrameSourceException>(() => src.RunAsync(_ => { }, CancellationToken.None));
        Assert.Contains("No such file", ex.Message);
    }

    [Fact]
    public async Task Image_loader_decodes_and_fits_a_still_image()
    {
        if (Ffmpeg is null) return;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var png = Path.Combine(dir.FullName, "bg.png");
            var p = System.Diagnostics.Process.Start(Ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=0x3366CC:s=400x300", "-frames:v", "1", png })!;
            await p.WaitForExitAsync();
            var frame = await FfmpegImageLoader.LoadAsync(Ffmpeg, png, 160, 90);
            Assert.Equal(160, frame.Width);
            int i = (45 * 160 + 80) * 4;
            Assert.InRange((int)frame.Data[i], 0xCC - 3, 0xCC + 3);     // B
            Assert.InRange((int)frame.Data[i + 2], 0x33 - 3, 0x33 + 3); // R
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Rvm_model_runs_and_keeps_recurrent_state()
    {
        var model = Environment.GetEnvironmentVariable("LIVEBACKDROP_MODEL");
        if (string.IsNullOrEmpty(model) || !File.Exists(model)) return;

        using var seg = new RvmSegmenter(model, 256, 16 / 9.0, useGpu: false);
        var frame = new Frame(640, 360);
        frame.Fill(90, 140, 60);
        var mask = new AlphaMask(640, 360);
        for (int i = 0; i < 3; i++) seg.Segment(frame, mask); // runs repeatedly with fed-back state
        // A flat green field contains no person.
        Assert.True(mask.Data.Average(b => b) < 40, "Expected an (almost) empty mask for an empty scene.");
        seg.Reset();
        seg.Segment(frame, mask);
    }

    [Fact]
    public void Rvm_model_runs_at_the_smaller_sizes_used_when_focused()
    {
        var model = Environment.GetEnvironmentVariable("LIVEBACKDROP_MODEL");
        if (string.IsNullOrEmpty(model) || !File.Exists(model)) return;

        using var seg = new RvmSegmenter(model, 512, 16 / 9.0, useGpu: false);
        var frame = new Frame(640, 360);
        frame.Fill(90, 140, 60);
        var mask = new AlphaMask(640, 360);
        foreach (var scale in new[] { 0.375, 0.5, 0.625, 0.75, 0.875, 1.0, 0.5 })
        {
            seg.InputScale = scale;
            for (int i = 0; i < 2; i++) seg.Segment(frame, mask);
            Assert.True(mask.Data.Average(b => b) < 40, $"Empty scene at scale {scale}.");
        }
    }

    [Fact]
    public void Asking_for_the_NPU_without_one_falls_back()
    {
        var model = Environment.GetEnvironmentVariable("LIVEBACKDROP_MODEL");
        if (string.IsNullOrEmpty(model) || !File.Exists(model)) return;

        using var seg = new RvmSegmenter(model, 256, 16 / 9.0, useGpu: false, preferNpu: true);
        Assert.Contains("CPU", seg.Description); // CI machines have no NPU
        var frame = new Frame(320, 180);
        var mask = new AlphaMask(320, 180);
        seg.Segment(frame, mask);
    }
}
