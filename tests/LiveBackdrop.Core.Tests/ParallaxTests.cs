using LiveBackdrop.Core.Imaging;
using Xunit;

namespace LiveBackdrop.Core.Tests;

public class ParallaxTests
{
    private const int W = 320, H = 180;

    private static AlphaMask Person(int cx)
    {
        var m = new AlphaMask(W, H);
        for (int y = 40; y < H; y++)
            for (int x = cx - 30; x < cx + 30; x++) m.Data[y * W + x] = 255;
        return m;
    }

    [Fact]
    public void Finds_the_head()
    {
        var head = Parallax.FindHead(Person(200))!.Value;
        Assert.InRange(head.X, 0.6f, 0.65f);
        Assert.InRange(head.Y, 0.22f, 0.32f);
        Assert.Null(Parallax.FindHead(new AlphaMask(W, H)));
    }

    [Fact]
    public void Scene_moves_against_your_head_and_settles_when_still()
    {
        var p = new Parallax();
        for (int i = 0; i < 30; i++) p.Update(Person(160), 100);
        var rest = p.Crop;
        Assert.True(rest.W < 0.95f); // zoomed in to leave room
        Assert.InRange(rest.X, (1 - rest.W) / 2 - 0.01f, (1 - rest.W) / 2 + 0.01f); // centred on your usual spot

        // Lean right: the crop moves right, so the scene appears to move left.
        for (int i = 0; i < 20; i++) p.Update(Person(220), 100);
        Assert.True(p.Crop.X > rest.X + 0.01f, $"{p.Crop} vs {rest}");

        // Sitting still costs nothing: no more changes once settled.
        for (int i = 0; i < 40; i++) p.Update(Person(220), 100);
        int changes = 0;
        for (int i = 0; i < 10; i++) if (p.Update(Person(220), 100)) changes++;
        Assert.True(changes <= 2, $"{changes} redraws while still");
    }

    [Fact]
    public void Off_means_the_whole_background()
    {
        var p = new Parallax();
        for (int i = 0; i < 5; i++) p.Update(Person(220), 0);
        Assert.Equal((0f, 0f, 1f, 1f), p.Crop);
    }

    [Fact]
    public void Renders_the_crop()
    {
        var src = new Frame(W, H);
        for (int x = 0; x < W; x++) for (int y = 0; y < H; y++) src.Data[(y * W + x) * 4] = (byte)(x * 255 / W);
        var dst = new Frame(W, H);
        Parallax.Render(src, (0.5f, 0f, 0.5f, 1f), dst); // right half, stretched
        Assert.InRange(dst.Data[(90 * W + 0) * 4], 125, 132);
        Assert.InRange(dst.Data[(90 * W + W - 1) * 4], 250, 255);
    }
}
