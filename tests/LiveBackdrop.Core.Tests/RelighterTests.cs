using LiveBackdrop.Core.Imaging;
using Xunit;

namespace LiveBackdrop.Core.Tests;

public class RelighterTests
{
    private const int W = 320, H = 180;

    private static (Frame Person, AlphaMask Mask) Person(byte b, byte g, byte r)
    {
        var f = new Frame(W, H);
        f.Fill(b, g, r);
        var m = new AlphaMask(W, H);
        for (int y = 40; y < H; y++)
            for (int x = 110; x < 210; x++) m.Data[y * W + x] = 255;
        return (f, m);
    }

    private static Frame Scene(byte b, byte g, byte r) { var f = new Frame(W, H); f.Fill(b, g, r); return f; }

    [Fact]
    public void Warms_you_in_front_of_a_sunset_and_cools_you_in_front_of_snow()
    {
        var (me, mask) = Person(120, 130, 140); // neutral-ish office light
        var sunset = Relighter.Target(me, mask, Scene(60, 120, 210), 100)!.Value;
        Assert.True(sunset.R > sunset.B + 0.05f, $"{sunset}");
        var snow = Relighter.Target(me, mask, Scene(220, 200, 170), 100)!.Value;
        Assert.True(snow.B > snow.R + 0.05f, $"{snow}");
    }

    [Fact]
    public void Dims_you_a_little_for_an_evening_scene_but_never_to_a_silhouette()
    {
        var (me, mask) = Person(150, 160, 170);
        var dusk = Relighter.Target(me, mask, Scene(20, 25, 30), 100)!.Value;
        float luma = 0.114f * dusk.B + 0.587f * dusk.G + 0.299f * dusk.R;
        Assert.InRange(luma, 0.74f, 0.9f);
    }

    [Fact]
    public void Does_nothing_at_zero_and_without_a_person()
    {
        var (me, mask) = Person(120, 130, 140);
        Assert.True(Relighter.Target(me, mask, Scene(60, 120, 210), 0)!.Value.IsOne);
        Assert.Null(Relighter.Target(me, new AlphaMask(W, H), Scene(60, 120, 210), 100));
        // Already matching: no change.
        var same = Relighter.Target(me, mask, Scene(120, 130, 140), 100)!.Value;
        Assert.True(same.IsOne || Math.Abs(same.R - 1) < 0.01f);
    }

    [Fact]
    public void Eases_in_rather_than_jumping()
    {
        var (me, mask) = Person(120, 130, 140);
        var r = new Relighter();
        var first = r.Update(me, mask, Scene(60, 120, 210), 100);
        var target = Relighter.Target(me, mask, Scene(60, 120, 210), 100)!.Value;
        Assert.True(first.R - 1 < (target.R - 1) * 0.2f);
        for (int i = 0; i < 60; i++) r.Update(me, mask, Scene(60, 120, 210), 100);
        Assert.InRange(r.Current.R, target.R - 0.01f, target.R + 0.01f);
    }

    [Fact]
    public void Blending_applies_the_gains_only_to_you()
    {
        var (me, mask) = Person(100, 100, 100);
        var bg = Scene(50, 50, 50);
        var outp = new Frame(W, H);
        Compositor.Blend(me, bg, mask, outp, new ChannelGains(1, 1, 1.2f));
        int inside = (100 * W + 150) * 4, outside = (10 * W + 10) * 4;
        Assert.Equal(120, outp.Data[inside + 2]);
        Assert.Equal(100, outp.Data[inside]);
        Assert.Equal(50, outp.Data[outside + 2]);
    }
}

public class NightDetectorTests
{
    private static Frame Fill(byte b, byte g, byte r) { var f = new Frame(160, 90); f.Fill(b, g, r); return f; }

    [Fact]
    public void Night_vision_turns_night_on_after_a_while_and_daylight_turns_it_off()
    {
        var d = new NightDetector { Hold = 5 };
        var ir = Fill(150, 150, 150); // bright but colourless: infrared
        for (int i = 0; i < 4; i++) d.Observe(ir);
        Assert.False(d.IsNight); // not on a single moment
        d.Observe(ir);
        Assert.True(d.IsNight);

        var garden = Fill(60, 150, 90);
        d.Observe(garden);
        Assert.True(d.IsNight); // hysteresis
        for (int i = 0; i < 5; i++) d.Observe(garden);
        Assert.False(d.IsNight);
        Assert.True(d.LooksLikeGoodDaylight);
    }

    [Fact]
    public void A_very_dark_picture_counts_as_night_and_dull_light_is_not_worth_recording()
    {
        var d = new NightDetector { Hold = 1 };
        d.Observe(Fill(5, 10, 12));
        Assert.True(d.IsNight);
        d.Observe(Fill(50, 60, 55));
        Assert.False(d.IsNight);
        Assert.False(d.LooksLikeGoodDaylight);
    }
}
