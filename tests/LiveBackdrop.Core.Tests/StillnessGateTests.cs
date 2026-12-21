using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Segmentation;
using Xunit;

namespace LiveBackdrop.Core.Tests;

public class StillnessGateTests
{
    private const int W = 320, H = 180;

    private sealed class CountingSegmenter : ISegmenter
    {
        public int Calls;
        public string Description => "count";
        public void Segment(Frame frame, AlphaMask mask) { Calls++; mask.Fill((byte)(Calls % 200 + 20)); }
        public void Reset() { }
        public void Dispose() { }
    }

    private static Frame Scene(int personX, int noiseSeed = 0)
    {
        var f = new Frame(W, H);
        var rnd = new Random(noiseSeed);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = (y * W + x) * 4;
                int v = (x >= personX && x < personX + 60 && y > 50 ? 200 : 100) + (noiseSeed == 0 ? 0 : rnd.Next(-6, 7));
                f.Data[i] = f.Data[i + 1] = f.Data[i + 2] = (byte)v;
                f.Data[i + 3] = 255;
            }
        return f;
    }

    [Fact]
    public void Reuses_the_mask_while_you_sit_still_even_with_camera_noise()
    {
        long now = 0;
        var inner = new CountingSegmenter();
        using var gate = new StillnessGate(inner, () => now);
        var mask = new AlphaMask(W, H);
        gate.Segment(Scene(100, 1), mask);
        byte first = mask.Data[0];
        for (int i = 2; i < 20; i++) { now += 33; gate.Segment(Scene(100, i), mask); }
        Assert.Equal(1, inner.Calls);
        Assert.Equal(first, mask.Data[0]); // the reused mask, not a blank one
    }

    [Fact]
    public void Runs_the_AI_as_soon_as_you_move()
    {
        long now = 0;
        var inner = new CountingSegmenter();
        using var gate = new StillnessGate(inner, () => now);
        var mask = new AlphaMask(W, H);
        gate.Segment(Scene(100), mask);
        now += 33;
        gate.Segment(Scene(108), mask); // moved 8 px
        Assert.Equal(2, inner.Calls);
    }

    [Fact]
    public void Slow_drift_adds_up_and_runs_it()
    {
        long now = 0;
        var inner = new CountingSegmenter();
        using var gate = new StillnessGate(inner, () => now);
        var mask = new AlphaMask(W, H);
        gate.Segment(Scene(100), mask);
        // 1 px per frame is under the threshold each time, but adds up against the frame the AI saw.
        for (int x = 101; x <= 104; x++) { now += 33; gate.Segment(Scene(x), mask); }
        Assert.True(inner.Calls >= 2);
    }

    [Fact]
    public void Runs_at_least_once_a_second()
    {
        long now = 0;
        var inner = new CountingSegmenter();
        using var gate = new StillnessGate(inner, () => now);
        var mask = new AlphaMask(W, H);
        for (int i = 0; i < 70; i++) { gate.Segment(Scene(100), mask); now += 33; }
        Assert.InRange(inner.Calls, 3, 4); // ~2.3 s of frames
    }
}
