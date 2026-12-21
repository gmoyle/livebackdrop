using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Tests;

public class GuidedUpsamplerTests
{
    private const int W = 640, H = 360;

    /// <summary>A head-and-shoulders shape, true alpha 0/255, and a picture with you at <paramref name="you"/> grey over a <paramref name="room"/> grey room.</summary>
    private static (Frame Picture, AlphaMask Truth) Scene(byte you, byte room, bool sameBrightnessDifferentColour = false)
    {
        var f = new Frame(W, H);
        var m = new AlphaMask(W, H);
        var rnd = new Random(7);
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                double hx = (x - 321.3) / 71.0, hy = (y - 141.7) / 88.0;
                bool head = hx * hx + hy * hy <= 1;
                bool body = y > 205 + Math.Abs(x - 321.3) * 0.2 && Math.Abs(x - 321.3) < 190 - (H - y) * 0.3;
                bool inside = head || body;
                m.Data[y * W + x] = inside ? (byte)255 : (byte)0;
                int i = (y * W + x) * 4;
                int n = rnd.Next(-6, 7); // camera noise
                if (sameBrightnessDifferentColour)
                {
                    // Same luma (~120), different hue.
                    if (inside) { f.Data[i] = 40; f.Data[i + 1] = 120; f.Data[i + 2] = (byte)(199 + n / 2); }
                    else { f.Data[i] = (byte)(219 + n / 2); f.Data[i + 1] = 129; f.Data[i + 2] = 60; }
                }
                else
                {
                    byte v = (byte)Math.Clamp((inside ? you : room) + n, 0, 255);
                    f.Data[i] = f.Data[i + 1] = f.Data[i + 2] = v;
                }
                f.Data[i + 3] = 255;
            }
        return (f, m);
    }

    /// <summary>What the AI would see and say: point-sampled input, area-averaged (soft) alpha.</summary>
    private static (float[] Rgb, AlphaMask Mask) Low(Frame picture, AlphaMask truth, int F)
    {
        int w = W / F, h = H / F, n = w * h;
        var rgb = new float[3 * n];
        var mask = new AlphaMask(w, h);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sx = x * F + F / 2, sy = y * F + F / 2, i = (sy * W + sx) * 4;
                rgb[y * w + x] = picture.Data[i + 2] / 255f;
                rgb[n + y * w + x] = picture.Data[i + 1] / 255f;
                rgb[2 * n + y * w + x] = picture.Data[i] / 255f;
                int sum = 0;
                for (int dy = 0; dy < F; dy++)
                    for (int dx = 0; dx < F; dx++) sum += truth.Data[(y * F + dy) * W + x * F + dx];
                mask.Data[y * w + x] = (byte)(sum / (F * F));
            }
        return (rgb, mask);
    }

    /// <summary>Mean error in a band around the true edge, where it matters.</summary>
    private static double EdgeError(AlphaMask result, AlphaMask truth)
    {
        double sum = 0; int n = 0;
        for (int y = 3; y < H - 3; y++)
            for (int x = 3; x < W - 3; x++)
            {
                int i = y * W + x;
                bool edge = truth.Data[i] != truth.Data[i - 3] || truth.Data[i] != truth.Data[i + 3]
                    || truth.Data[i] != truth.Data[i - 3 * W] || truth.Data[i] != truth.Data[i + 3 * W];
                if (!edge) continue;
                sum += Math.Abs(result.Data[i] - truth.Data[i]);
                n++;
            }
        return sum / n;
    }

    [Theory]
    [InlineData(4)] // the AI at a quarter of the size: fitted at that size
    [InlineData(2)] // at half: big enough that the fit runs at half of that again
    public void Sharpens_edges_the_picture_shows(int F)
    {
        var (pic, truth) = Scene(you: 190, room: 70);
        var (luma, low) = Low(pic, truth, F);
        var plain = new AlphaMask(W, H);
        AlphaMask.Resize(low, plain);
        var guided = new AlphaMask(W, H);
        new GuidedUpsampler().Upsample(luma, low, pic, guided);

        double before = EdgeError(plain, truth), after = EdgeError(guided, truth);
        Console.WriteLine($"sharp 1/{F}: bilinear {before:0.0}, guided {after:0.0}");
        Assert.True(after < before * 0.6, $"Edge error: bilinear {before:0.0}, guided {after:0.0}.");
        // Solid areas stay solid.
        Assert.Equal(255, guided.Data[300 * W + 320]);
        Assert.Equal(0, guided.Data[20 * W + 20]);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(2)]
    public void Is_no_worse_where_you_and_the_room_are_equally_bright(int F)
    {
        var (pic, truth) = Scene(0, 0, sameBrightnessDifferentColour: true);
        var (luma, low) = Low(pic, truth, F);
        var plain = new AlphaMask(W, H);
        AlphaMask.Resize(low, plain);
        var guided = new AlphaMask(W, H);
        new GuidedUpsampler().Upsample(luma, low, pic, guided);
        double before = EdgeError(plain, truth), after = EdgeError(guided, truth);
        Console.WriteLine($"same-brightness 1/{F}: bilinear {before:0.0}, guided {after:0.0}");
        Assert.True(after < before * 1.1 + 2, $"Edge error: bilinear {before:0.0}, guided {after:0.0}.");
    }

    [Fact]
    public void Handles_the_same_size()
    {
        var (pic, truth) = Scene(190, 70);
        var luma = new float[3 * W * H];
        for (int k = 0; k < W * H; k++) luma[k] = luma[W * H + k] = luma[2 * W * H + k] = pic.Data[k * 4] / 255f;
        var out1 = new AlphaMask(W, H);
        new GuidedUpsampler().Upsample(luma, truth, pic, out1);
        Assert.Equal(255, out1.Data[300 * W + 320]);
        Assert.Equal(0, out1.Data[20 * W + 20]);
    }
}
