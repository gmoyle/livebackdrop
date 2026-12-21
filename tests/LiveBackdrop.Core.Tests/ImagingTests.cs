using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Tests;

public class ImagingTests
{
    private static Frame Solid(int w, int h, byte b, byte g, byte r) { var f = new Frame(w, h); f.Fill(b, g, r); return f; }
    private static (byte b, byte g, byte r) Px(Frame f, int x, int y) { int i = (y * f.Width + x) * 4; return (f.Data[i], f.Data[i + 1], f.Data[i + 2]); }

    [Fact]
    public void Blend_uses_foreground_where_mask_is_full_and_background_where_empty()
    {
        var fg = Solid(4, 2, 0, 0, 255);
        var bg = Solid(4, 2, 255, 0, 0);
        var mask = new AlphaMask(4, 2);
        mask.Data[0] = 255; mask.Data[1] = 0; mask.Data[2] = 128;
        var o = new Frame(4, 2);

        Compositor.Blend(fg, bg, mask, o);

        Assert.Equal((0, 0, 255), Px(o, 0, 0));
        Assert.Equal((255, 0, 0), Px(o, 1, 0));
        var mid = Px(o, 2, 0);
        Assert.InRange(mid.r, 126, 130);
        Assert.InRange(mid.b, 125, 129);
        Assert.Equal(255, o.Data[3]);
    }

    [Fact]
    public void Box_blur_keeps_a_constant_image_constant_including_edges()
    {
        var f = Solid(64, 40, 10, 120, 200);
        BoxBlur.Apply(f, new Frame(64, 40), radius: 7);
        for (int i = 0; i < f.Data.Length; i += 4)
            Assert.Equal((10, 120, 200), (f.Data[i], f.Data[i + 1], f.Data[i + 2]));
    }

    [Fact]
    public void Box_blur_spreads_a_hard_edge()
    {
        var f = new Frame(40, 4);
        for (int y = 0; y < 4; y++) for (int x = 20; x < 40; x++) { int i = (y * 40 + x) * 4; f.Data[i] = f.Data[i + 1] = f.Data[i + 2] = 255; }
        BoxBlur.Apply(f, new Frame(40, 4), radius: 3);
        Assert.Equal(0, Px(f, 0, 0).r);
        Assert.Equal(255, Px(f, 39, 0).r);
        Assert.InRange((int)Px(f, 20, 0).r, 60, 200); // soft transition at the edge
    }

    [Fact]
    public void Prepare_background_blurs_without_shifting_a_flat_colour()
    {
        var f = Solid(160, 90, 30, 60, 90);
        new Compositor().PrepareBackground(f, 50, ColorAdjustment.Identity);
        Assert.Equal((30, 60, 90), Px(f, 80, 45));
        Assert.Equal((30, 60, 90), Px(f, 0, 0));
    }

    [Fact]
    public void Blur_radius_scales_with_percentage_and_resolution()
    {
        Assert.Equal(0, Compositor.BlurRadiusFor(0, 720));
        Assert.Equal(Compositor.MaxBlurRadius, Compositor.BlurRadiusFor(100, 720));
        Assert.Equal(Compositor.MaxBlurRadius * 3 / 2, Compositor.BlurRadiusFor(100, 1080));
        Assert.True(Compositor.BlurRadiusFor(1, 720) >= 1);
    }

    [Fact]
    public void Identity_colour_adjustment_changes_nothing()
    {
        var f = Solid(8, 8, 12, 34, 56);
        new ColorCorrector().Apply(f, new ColorAdjustment());
        Assert.Equal((12, 34, 56), Px(f, 3, 3));
    }

    [Fact]
    public void Brightness_saturation_and_warmth_move_in_the_expected_direction()
    {
        var cc = new ColorCorrector();
        var bright = Solid(2, 2, 100, 100, 100);
        cc.Apply(bright, new ColorAdjustment(Brightness: 50));
        Assert.True(Px(bright, 0, 0).g > 150);

        var grey = Solid(2, 2, 0, 0, 255);
        cc.Apply(grey, new ColorAdjustment(Saturation: -100));
        var p = Px(grey, 0, 0);
        Assert.Equal(p.r, p.g);
        Assert.Equal(p.g, p.b);

        var warm = Solid(2, 2, 128, 128, 128);
        cc.Apply(warm, new ColorAdjustment(Warmth: 100));
        Assert.True(Px(warm, 0, 0).r > Px(warm, 0, 0).b);
    }

    [Fact]
    public void Mirror_flips_rows()
    {
        var f = new Frame(3, 1);
        f.Data[0] = 1; f.Data[8] = 3;
        Compositor.MirrorHorizontally(f);
        Assert.Equal(3, f.Data[0]);
        Assert.Equal(1, f.Data[8]);
    }

    [Fact]
    public void Mask_resize_preserves_uniform_values()
    {
        var a = new AlphaMask(16, 9); a.Fill(200);
        var b = new AlphaMask(1280, 720);
        AlphaMask.Resize(a, b);
        Assert.All(b.Data, v => Assert.Equal(200, v));
    }

    [Fact]
    public void Mask_refiner_smooths_over_time()
    {
        var r = new MaskRefiner();
        var m = new AlphaMask(4, 4);
        m.Fill(0); r.Refine(m, 50, 0);
        m.Fill(255); r.Refine(m, 50, 0);
        Assert.InRange((int)m.Data[0], 120, 135); // halfway, not a jump
    }

    [Theory]
    [InlineData(0, 0, 0, 16, 128, 128)]       // black
    [InlineData(255, 255, 255, 235, 128, 128)] // white
    [InlineData(0, 0, 255, 82, 90, 240)]      // red (BGRA order: b,g,r)
    public void Nv12_conversion_matches_bt601_limited_range(byte b, byte g, byte r, int y, int u, int v)
    {
        var f = Solid(4, 2, b, g, r);
        var buf = new byte[Nv12Converter.BufferSize(4, 2)];
        Nv12Converter.Convert(f, buf);
        Assert.InRange(buf[0], y - 1, y + 1);
        Assert.InRange(buf[8], u - 1, u + 1);
        Assert.InRange(buf[9], v - 1, v + 1);
    }

    [Fact]
    public void Overlay_blends_by_the_overlay_alpha()
    {
        var target = Solid(2, 1, 100, 100, 100);
        var over = new Frame(2, 1);
        over.Data[0] = 200; over.Data[1] = 0; over.Data[2] = 255; over.Data[3] = 255; // opaque
        over.Data[4] = 200; over.Data[5] = 0; over.Data[6] = 255; over.Data[7] = 0;   // transparent
        Compositor.Overlay(over, target);
        Assert.Equal(new byte[] { 200, 0, 255 }, target.Data[0..3]);
        Assert.Equal(new byte[] { 100, 100, 100 }, target.Data[4..7]);

        var half = Solid(1, 1, 0, 0, 0);
        var o2 = new Frame(1, 1); o2.Data[0] = 255; o2.Data[3] = 128;
        Compositor.Overlay(o2, half);
        Assert.InRange(half.Data[0], 127, 129);
    }
}
