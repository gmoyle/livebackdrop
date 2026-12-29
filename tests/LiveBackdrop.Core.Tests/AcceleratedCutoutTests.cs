using System.IO.Compression;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Segmentation;

namespace LiveBackdrop.Core.Tests;

/// <summary>The graphics card, Core ML and so on must cut out the same person as the CPU does. Needs LIVEBACKDROP_MODEL.</summary>
public class AcceleratedCutoutTests
{
    private const int W = 256, H = 144;

    private static Frame Person()
    {
        using var packed = typeof(AcceleratedCutoutTests).Assembly.GetManifestResourceStream("person")!;
        using var data = new GZipStream(packed, CompressionMode.Decompress);
        var bgr = new byte[W * H * 3];
        data.ReadExactly(bgr);
        var frame = new Frame(W, H);
        for (int i = 0; i < W * H; i++)
        {
            Array.Copy(bgr, i * 3, frame.Data, i * 4, 3);
            frame.Data[i * 4 + 3] = 255;
        }
        return frame;
    }

    [Fact]
    public void The_cutout_matches_the_CPUs_at_every_zoom()
    {
        var model = Environment.GetEnvironmentVariable("LIVEBACKDROP_MODEL");
        if (string.IsNullOrEmpty(model) || !File.Exists(model)) return;

        var kept = Directory.CreateTempSubdirectory("lb-kept");
        try
        {
            Compare(model, kept.FullName);
            if (!OperatingSystem.IsMacOS()) return;
            Assert.Equal(3, kept.GetFiles("ready", SearchOption.AllDirectories).Length);
            Compare(model, kept.FullName); // now with what Core ML kept
        }
        finally { kept.Delete(recursive: true); }
    }

    private static void Compare(string model, string kept)
    {
        var person = Person();
        using var cpu = new RvmSegmenter(model, 512, 16 / 9.0, useGpu: false);
        using var fast = new RvmSegmenter(model, 512, 16 / 9.0, useGpu: true, preparedDirectory: kept);
        if (OperatingSystem.IsMacOS()) Assert.Contains("Core ML", fast.Description); // rather than falling back
        var expected = new AlphaMask(W, H);
        var actual = new AlphaMask(W, H);
        foreach (var (scale, size) in new[] { (1.0, "512x288"), (0.5, "256x144"), (0.75, "384x224") })
        {
            cpu.InputScale = fast.InputScale = scale;
            // A new size is prepared in the background.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!fast.Description.Contains(size) && clock.Elapsed.TotalSeconds < 60)
            {
                fast.Segment(person, actual);
                Thread.Sleep(20);
            }
            Assert.Contains(size, fast.Description);
            cpu.Reset();
            fast.Reset();
            for (int i = 0; i < 6; i++)
            {
                cpu.Segment(person, expected);
                fast.Segment(person, actual);
            }
            Assert.InRange(expected.Data.Average(b => b), 60, 160); // there is a person
            double off = expected.Data.Zip(actual.Data, (a, b) => Math.Abs(a - b) > 32 ? 1.0 : 0).Average();
            Assert.True(off < 0.005, $"{off:P1} of the cut-out differs from the CPU's at {size} ({fast.Description}).");
        }
        if (OperatingSystem.IsMacOS()) Assert.Contains("Core ML", fast.Description);
    }
}
