using LiveBackdrop.Core.Imaging;
using Xunit;

namespace LiveBackdrop.Core.Tests;

public class SubjectGuardTests
{
    private const int W = 384, H = 216;

    private static void Shape(AlphaMask m, int x0, int y0, int x1, int y1)
    {
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++) m.Data[y * W + x] = 255;
    }

    private static AlphaMask You() { var m = new AlphaMask(W, H); Shape(m, 150, 60, 240, H); return m; }
    private static byte At(AlphaMask m, int x, int y) => m.Data[y * W + x];

    [Fact]
    public void Removes_someone_walking_past_behind_you()
    {
        var g = new SubjectGuard();
        long t = 0;
        var first = You(); g.Apply(first, t);
        // Someone walks across the left of the room, a step per frame, for 2 s.
        for (int i = 0; i < 20; i++)
        {
            t += 100;
            var m = You();
            int x = 10 + i * 3;
            Shape(m, x, 40, x + 50, H);
            g.Apply(m, t);
            Assert.Equal(0, At(m, x + 25, 150));   // gone
            Assert.Equal(255, At(m, 195, 150));     // you stay
        }
        Assert.Equal(1, g.Removed);
    }

    [Fact]
    public void Keeps_something_you_hold_up_next_to_you()
    {
        var g = new SubjectGuard();
        var m = You();
        Shape(m, 250, 70, 280, 110); // a mug held a few pixels from your shoulder
        g.Apply(m, 0);
        Assert.Equal(255, At(m, 265, 90));
    }

    [Fact]
    public void Someone_who_sits_down_next_to_you_appears_after_a_few_seconds()
    {
        var g = new SubjectGuard();
        long t = 0;
        bool seen = false;
        for (int i = 0; i < 70; i++, t += 100) // 7 s
        {
            var m = You();
            Shape(m, 20, 70, 100, H);
            g.Apply(m, t);
            bool visible = At(m, 60, 150) == 255;
            if (t < 3000) Assert.False(visible, $"Shown too early at {t} ms");
            seen |= visible;
        }
        Assert.True(seen);
    }

    [Fact]
    public void Follows_you_even_if_a_bigger_shape_walks_in()
    {
        var g = new SubjectGuard();
        g.Apply(You(), 0);
        var m = You();
        Shape(m, 270, 0, 384, H); // a big close-up of someone passing the camera
        g.Apply(m, 100);
        Assert.Equal(255, At(m, 195, 150));
        Assert.Equal(0, At(m, 330, 100));
    }
}
