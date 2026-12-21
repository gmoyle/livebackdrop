using LiveBackdrop.Core.Imaging;
using Xunit;

namespace LiveBackdrop.Core.Tests;

public class FrameScalerTests
{
    private static byte[] Image(int w, int h, int stride, Func<int, int, (byte b, byte g, byte r)> px)
    {
        var data = new byte[stride * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (b, g, r) = px(x, y);
                int o = y * stride + x * 4;
                data[o] = b; data[o + 1] = g; data[o + 2] = r; data[o + 3] = 0;
            }
        return data;
    }

    private static (byte b, byte g, byte r, byte a) At(Frame f, int x, int y)
    {
        int o = y * f.Stride + x * 4;
        return (f.Data[o], f.Data[o + 1], f.Data[o + 2], f.Data[o + 3]);
    }

    [Fact]
    public void Solid_colour_survives_scaling_and_alpha_is_opaque()
    {
        var src = Image(1920, 1080, 1920 * 4 + 64, (_, _) => (10, 120, 230));
        var dst = new Frame(640, 360);
        FrameScaler.CoverInto(src, 1920, 1080, 1920 * 4 + 64, dst);
        Assert.Equal((10, 120, 230, 255), At(dst, 0, 0));
        Assert.Equal((10, 120, 230, 255), At(dst, 639, 359));
        Assert.Equal((10, 120, 230, 255), At(dst, 320, 180));
    }

    [Fact]
    public void Narrower_source_is_centre_cropped_vertically()
    {
        // 4:3 source, rows 0-49 red, 430-479 blue (the crop keeps rows 60-419), middle green → 16:9 output shows green at top and bottom edges.
        var src = Image(640, 480, 640 * 4, (_, y) => y < 50 ? ((byte)0, (byte)0, (byte)255) : y >= 430 ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)255, (byte)0));
        var dst = new Frame(640, 360);
        FrameScaler.CoverInto(src, 640, 480, 640 * 4, dst);
        Assert.Equal(255, At(dst, 320, 0).g);
        Assert.Equal(255, At(dst, 320, 359).g);
    }

    [Fact]
    public void Mirror_flips_horizontally()
    {
        var src = Image(200, 100, 800, (x, _) => x < 100 ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)0, (byte)255));
        var dst = new Frame(100, 50);
        FrameScaler.CoverInto(src, 200, 100, 800, dst, mirror: true);
        Assert.Equal(255, At(dst, 5, 25).r);   // right half (red) now on the left
        Assert.Equal(255, At(dst, 94, 25).b);
    }

    [Fact]
    public void Upscales_tiny_sources()
    {
        var src = Image(1, 1, 4, (_, _) => (1, 2, 3));
        var dst = new Frame(8, 8);
        FrameScaler.CoverInto(src, 1, 1, 4, dst);
        Assert.Equal((1, 2, 3, 255), At(dst, 7, 7));
    }

    [Fact]
    public void Rejects_short_buffers()
    {
        Assert.Throws<ArgumentException>(() => FrameScaler.CoverInto(new byte[10], 4, 4, 16, new Frame(2, 2)));
    }
}
