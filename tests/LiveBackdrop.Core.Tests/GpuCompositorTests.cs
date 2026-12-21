using LiveBackdrop.Core.Imaging;
using Xunit;

namespace LiveBackdrop.Core.Tests;

/// <summary>Runs on Windows (CI uses the WARP software device); skipped elsewhere.</summary>
public class GpuCompositorTests
{
    private const int W = 640, H = 360;

    private static Frame Picture(int seed)
    {
        var f = new Frame(W, H);
        var rnd = new Random(seed);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = (y * W + x) * 4;
                f.Data[i] = (byte)Math.Clamp(x * 255 / W + rnd.Next(-20, 21), 0, 255);
                f.Data[i + 1] = (byte)Math.Clamp(y * 255 / H + rnd.Next(-20, 21), 0, 255);
                f.Data[i + 2] = (byte)((x / 32 + y / 32) % 2 * 200 + 30);
                f.Data[i + 3] = 255;
            }
        return f;
    }

    private static int MaxDiff(Frame a, Frame b)
    {
        int max = 0;
        for (int i = 0; i < a.Data.Length; i++)
        {
            if ((i & 3) == 3) continue; // alpha
            max = Math.Max(max, Math.Abs(a.Data[i] - b.Data[i]));
        }
        return max;
    }

    private static GpuCompositor? Gpu()
    {
        if (!OperatingSystem.IsWindows()) return null;
        return GpuCompositor.TryCreate(W, H, allowSoftware: true);
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 0)]
    [InlineData(40, 0, 0, 0, 0)]
    [InlineData(100, 20, 30, -40, 25)]
    [InlineData(0, -10, 0, 60, -30)]
    public void Prepares_the_background_like_the_CPU(int blur, int brightness, int contrast, int saturation, int warmth)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var gpu = Gpu();
        Assert.NotNull(gpu); // Windows always has at least WARP
        var color = new ColorAdjustment(brightness, contrast, saturation, warmth);

        var cpu = Picture(1);
        new Compositor().PrepareBackground(cpu, blur, color);
        var onGpu = Picture(1);
        gpu!.PrepareBackground(onGpu, blur, color);

        Assert.True(MaxDiff(cpu, onGpu) <= 1, $"GPU differs from CPU by {MaxDiff(cpu, onGpu)}.");
    }

    [Fact]
    public void Blends_like_the_CPU()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var gpu = Gpu();
        Assert.NotNull(gpu);
        var color = new ColorAdjustment(0, 10, 20, 0);
        var bg = Picture(2);
        var fg = Picture(3);
        var mask = new AlphaMask(W, H);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                mask.Data[y * W + x] = (byte)Math.Clamp((x - 200) * 2, 0, 255); // hard, soft and empty areas

        var cpuBg = bg.Clone();
        new Compositor().PrepareBackground(cpuBg, 30, color);
        var cpuOut = new Frame(W, H);
        Compositor.Blend(fg, cpuBg, mask, cpuOut);

        var gpuBg = bg.Clone();
        gpu!.PrepareBackground(gpuBg, 30, color);
        var gpuOut = new Frame(W, H);
        gpu.Blend(fg, mask, gpuOut);

        Assert.True(MaxDiff(cpuOut, gpuOut) <= 1, $"GPU differs from CPU by {MaxDiff(cpuOut, gpuOut)}.");
        // And a second foreground over the same, still-resident background.
        var fg2 = Picture(4);
        Compositor.Blend(fg2, cpuBg, mask, cpuOut);
        gpu.Blend(fg2, mask, gpuOut);
        Assert.True(MaxDiff(cpuOut, gpuOut) <= 1);

        // With relighting gains.
        var g = new ChannelGains(0.9f, 1.05f, 1.2f);
        Compositor.Blend(fg2, cpuBg, mask, cpuOut, g);
        gpu.Blend(fg2, mask, gpuOut, g);
        Assert.True(MaxDiff(cpuOut, gpuOut) <= 1, $"Relit: GPU differs from CPU by {MaxDiff(cpuOut, gpuOut)}.");
    }

    [Fact]
    public void Converts_to_NV12_exactly_like_the_CPU()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var gpu = Gpu();
        Assert.NotNull(gpu);
        Assert.True(gpu!.SupportsNv12);
        var mask = new AlphaMask(W, H);
        for (int i = 0; i < mask.Data.Length; i++) mask.Data[i] = (byte)(i % 251);
        gpu.PrepareBackground(Picture(5), 20, new ColorAdjustment(0, 0, 0, 0));
        gpu.Blend(Picture(6), mask, null); // nothing comes back...

        var bgra = new Frame(W, H);
        gpu.ReadResult(bgra);              // ...until asked
        var expected = new byte[Nv12Converter.BufferSize(W, H)];
        Nv12Converter.Convert(bgra, expected);
        var onGpu = new byte[expected.Length];
        gpu.ToNv12(onGpu);
        for (int i = 0; i < expected.Length; i++)
            if (expected[i] != onGpu[i]) Assert.Fail($"NV12 differs at byte {i} ({(i < W * H ? "Y" : "UV")}): CPU {expected[i]}, GPU {onGpu[i]}.");
    }
}
