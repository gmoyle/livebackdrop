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

    /// <summary>You at your desk for a couple of seconds, so the guard knows where you usually are.</summary>
    private static long Settle(SubjectGuard g, Func<AlphaMask> you, long t = 0)
    {
        for (int i = 0; i < 25; i++, t += 100) g.Apply(you(), t);
        return t;
    }

    [Fact]
    public void Removes_someone_who_walks_into_you()
    {
        var g = new SubjectGuard();
        long t = Settle(g, You);
        // Someone steps in from the right and overlaps your shoulder for 2 s: one merged shape.
        for (int i = 0; i < 20; i++, t += 100)
        {
            var m = You();
            Shape(m, 230, 50, 330, H);
            g.Apply(m, t);
            Assert.True(g.RemovedMerged, $"frame {i}");
            Assert.Equal(0, At(m, 300, 150));   // them: gone
            Assert.Equal(255, At(m, 180, 150)); // you: still there
            Assert.Equal(255, At(m, 225, 150)); // right up to your own edge
        }
    }

    [Fact]
    public void Keeps_you_when_you_lean_over()
    {
        var g = new SubjectGuard();
        long t = Settle(g, You);
        // Leaning right by 60 px over half a second: same size, new place.
        for (int i = 1; i <= 15; i++, t += 100)
        {
            int dx = Math.Min(60, i * 12);
            var m = new AlphaMask(W, H);
            Shape(m, 150 + dx, 60, 240 + dx, H);
            g.Apply(m, t);
            Assert.False(g.RemovedMerged, $"frame {i}");
            Assert.Equal(255, At(m, 195 + dx, 150));
            Assert.Equal(255, At(m, 235 + dx, 150));
        }
    }

    [Fact]
    public void Keeps_your_raised_arm()
    {
        var g = new SubjectGuard();
        long t = Settle(g, You);
        for (int i = 0; i < 10; i++, t += 100)
        {
            var m = You();
            Shape(m, 236, 20, 262, 80); // an arm up beside your head
            g.Apply(m, t);
            Assert.False(g.RemovedMerged);
            Assert.Equal(255, At(m, 249, 30));
        }
    }

    [Fact]
    public void Someone_who_leans_in_and_stays_appears_after_a_few_seconds()
    {
        var g = new SubjectGuard();
        long t = Settle(g, You);
        bool hidden = false, shown = false;
        for (int i = 0; i < 80; i++, t += 100) // 8 s
        {
            var m = You();
            Shape(m, 230, 50, 330, H);
            g.Apply(m, t);
            bool visible = At(m, 300, 150) == 255;
            if (i < 30) hidden |= !visible;
            if (i >= 60) shown = visible;
        }
        Assert.True(hidden, "Should be hidden at first.");
        Assert.True(shown, "Should be let in after staying.");
    }
}
