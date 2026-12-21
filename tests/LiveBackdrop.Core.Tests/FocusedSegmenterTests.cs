using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Segmentation;
using Xunit;

namespace LiveBackdrop.Core.Tests;

public class FocusedSegmenterTests
{
    private const int W = 640, H = 360;

    /// <summary>"AI" that marks red pixels as the person, at whatever size it's given.</summary>
    private sealed class RedSegmenter : ISegmenter, IScalableSegmenter
    {
        public int Resets, Calls;
        public long PixelsSeen;
        public double InputScale { get; set; } = 1;
        public string Description => "red";
        public void Segment(Frame frame, AlphaMask mask)
        {
            Calls++;
            PixelsSeen += (long)(frame.Width * frame.Height * InputScale * InputScale);
            for (int y = 0; y < mask.Height; y++)
                for (int x = 0; x < mask.Width; x++)
                {
                    int fx = x * frame.Width / mask.Width, fy = y * frame.Height / mask.Height;
                    int i = (fy * frame.Width + fx) * 4;
                    mask.Data[y * mask.Width + x] = frame.Data[i + 2] > 200 && frame.Data[i + 1] < 80 ? (byte)255 : (byte)0;
                }
        }
        public void Reset() => Resets++;
        public void Dispose() { }
    }

    private static Frame Room()
    {
        var f = new Frame(W, H);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = (y * W + x) * 4;
                byte v = (byte)(90 + (x / 40 + y / 40) % 2 * 40); // a static checked wall
                f.Data[i] = f.Data[i + 1] = f.Data[i + 2] = v;
                f.Data[i + 3] = 255;
            }
        return f;
    }

    private static void Person(Frame f, int x0, int y0, int x1, int y1)
    {
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * W + x) * 4;
                f.Data[i] = 40; f.Data[i + 1] = 40; f.Data[i + 2] = 230;
            }
    }

    private static Frame Desk() { var f = Room(); Person(f, 270, 140, 370, H); return f; }

    [Fact]
    public void Zooms_in_on_a_person_at_a_desk_and_keeps_the_mask_right()
    {
        var inner = new RedSegmenter();
        using var seg = new FocusedSegmenter(inner);
        var mask = new AlphaMask(W, H);
        var frame = Desk();
        for (int i = 0; i < 6; i++) seg.Segment(frame, mask);

        var r = seg.Region!.Value;
        Assert.True(r.Area < W * H * 0.6, $"Region {r} should be well under the whole frame.");
        Assert.True(r.X <= 270 && r.Right >= 370 && r.Y <= 140 && r.Bottom == H, $"Region {r} must hold the person.");
        Assert.Equal(W * 10 / H, r.Width * 10 / r.Height); // the frame's shape, so the network sees no distortion
        Assert.True(inner.InputScale < 1);

        // Mask: person inside, background elsewhere, both in and out of the region.
        Assert.Equal(255, mask.Data[250 * W + 320]);
        Assert.Equal(0, mask.Data[250 * W + 200]);
        Assert.Equal(0, mask.Data[50 * W + 20]);

        // Steady: no more changes (each would reset the network's memory).
        int changes = inner.Resets;
        for (int i = 0; i < 20; i++) seg.Segment(frame, mask);
        Assert.Equal(changes, inner.Resets);
    }

    [Fact]
    public void Does_less_work_than_the_whole_frame()
    {
        var focused = new RedSegmenter();
        var plain = new RedSegmenter();
        using var seg = new FocusedSegmenter(focused);
        var mask = new AlphaMask(W, H);
        var frame = Desk();
        for (int i = 0; i < 30; i++) { seg.Segment(frame, mask); plain.Segment(frame, mask); }
        Assert.True(focused.PixelsSeen < plain.PixelsSeen * 0.7, $"{focused.PixelsSeen} vs {plain.PixelsSeen}");
    }

    [Fact]
    public void Looks_at_the_whole_frame_when_someone_walks_in()
    {
        var inner = new RedSegmenter();
        using var seg = new FocusedSegmenter(inner);
        var mask = new AlphaMask(W, H);
        var frame = Desk();
        for (int i = 0; i < 6; i++) seg.Segment(frame, mask);
        Assert.True(seg.Region!.Value.Area < W * H);

        // Someone appears at the far left, outside the focus box.
        var busy = Desk();
        Person(busy, 10, 100, 70, H);
        seg.Segment(busy, mask);
        seg.Segment(busy, mask);
        Assert.Equal(new FocusRegion(0, 0, W, H), seg.Region);
        seg.Segment(busy, mask);
        Assert.Equal(255, mask.Data[200 * W + 40]); // and they're found
    }

    [Fact]
    public void Widens_when_you_lean_to_the_edge_of_the_box()
    {
        var inner = new RedSegmenter();
        using var seg = new FocusedSegmenter(inner);
        var mask = new AlphaMask(W, H);
        for (int i = 0; i < 6; i++) seg.Segment(Desk(), mask);
        var r = seg.Region!.Value;

        var lean = Room();
        Person(lean, Math.Max(0, r.X - 40), 140, 340, H); // arm out past the left edge of the box
        for (int i = 0; i < 25; i++) seg.Segment(lean, mask);
        var after = seg.Region!.Value;
        Assert.True(after.X < r.X || after.Width == W, $"{after} should have grown left from {r}.");
        Assert.Equal(255, mask.Data[250 * W + Math.Max(0, r.X - 30)]);
    }

    [Fact]
    public void Uses_the_whole_frame_when_nobody_is_there()
    {
        var inner = new RedSegmenter();
        using var seg = new FocusedSegmenter(inner);
        var mask = new AlphaMask(W, H);
        for (int i = 0; i < 5; i++) seg.Segment(Room(), mask);
        Assert.Equal(new FocusRegion(0, 0, W, H), seg.Region);
        Assert.Equal(1, inner.InputScale);
    }
}
