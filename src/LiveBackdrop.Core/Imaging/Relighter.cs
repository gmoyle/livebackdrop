namespace LiveBackdrop.Core.Imaging;

/// <summary>Per-channel multipliers for the person (1 = unchanged).</summary>
public readonly record struct ChannelGains(float B, float G, float R)
{
    public static ChannelGains One { get; } = new(1, 1, 1);
    public bool IsOne => Math.Abs(B - 1) < 0.004f && Math.Abs(G - 1) < 0.004f && Math.Abs(R - 1) < 0.004f;
}

/// <summary>
/// Makes you look lit by the scene behind you: nudges your brightness and
/// colour cast part of the way towards the background's (a warm sunset
/// garden warms you a little, a dim evening scene dims you a little). It only
/// shifts averages, so contrast and skin detail are untouched. Changes are
/// eased over about a second so a passing cloud doesn't make you flicker,
/// and limited so you're never turned into a silhouette or a lamp.
/// </summary>
public sealed class Relighter
{
    private ChannelGains _current = ChannelGains.One;

    public ChannelGains Current => _current;

    /// <summary>How quickly gains follow a change (per update; ~10 updates a second).</summary>
    public float Ease { get; init; } = 0.12f;

    public void Reset() => _current = ChannelGains.One;

    /// <param name="strength">0..100: how far to move towards the background's light.</param>
    public ChannelGains Update(Frame person, AlphaMask mask, Frame background, int strength)
    {
        var target = Target(person, mask, background, strength);
        if (target is null) return _current = EaseTowards(ChannelGains.One);
        return _current = EaseTowards(target.Value);
    }

    private ChannelGains EaseTowards(ChannelGains t) => new(
        _current.B + (t.B - _current.B) * Ease,
        _current.G + (t.G - _current.G) * Ease,
        _current.R + (t.R - _current.R) * Ease);

    /// <summary>The gains to aim for, or null when there's no person to light.</summary>
    public static ChannelGains? Target(Frame person, AlphaMask mask, Frame background, int strength)
    {
        float s = Math.Clamp(strength, 0, 100) / 100f;
        if (s <= 0) return ChannelGains.One;

        var (pb, pg, pr, pn) = Mean(person, mask, inside: true);
        var (bb, bg, br, bn) = Mean(background, null, inside: false);
        if (pn < 50 || bn < 50) return null;

        float pY = Luma(pb, pg, pr), bY = Luma(bb, bg, br);
        if (pY < 8 || bY < 4) return null;

        // Brightness: move a third of the way (at full strength) in ratio terms.
        float luma = Math.Clamp(MathF.Pow(bY / pY, 0.35f * s), 0.75f, 1.3f);

        // Colour cast: compare each channel relative to luma, move a quarter of the way.
        float Cast(float p, float b) => Math.Clamp(MathF.Pow(Math.Max(b / bY, 0.05f) / Math.Max(p / pY, 0.05f), 0.25f * s), 0.88f, 1.14f);
        float cb = Cast(pb, bb), cg = Cast(pg, bg), cr = Cast(pr, br);
        // Keep the cast from changing brightness on its own.
        float norm = Luma(cb * pb, cg * pg, cr * pr) / Math.Max(1e-3f, Luma(pb, pg, pr));
        return new ChannelGains(luma * cb / norm, luma * cg / norm, luma * cr / norm);
    }

    private static float Luma(float b, float g, float r) => 0.114f * b + 0.587f * g + 0.299f * r;

    private static (float B, float G, float R, int N) Mean(Frame f, AlphaMask? mask, bool inside)
    {
        var d = f.Data;
        int w = f.Width, h = f.Height, step = Math.Max(2, w / 160);
        long sb = 0, sg = 0, sr = 0;
        int n = 0;
        for (int y = step / 2; y < h; y += step)
        {
            for (int x = step / 2; x < w; x += step)
            {
                if (mask is not null)
                {
                    int mx = x * mask.Width / w, my = y * mask.Height / h;
                    bool isPerson = mask.Data[my * mask.Width + mx] >= 200;
                    if (isPerson != inside) continue;
                }
                int i = (y * w + x) * 4;
                // Ignore clipped highlights and deep shadows: they say little about the light.
                int l = (d[i] * 29 + d[i + 1] * 150 + d[i + 2] * 77) >> 8;
                if (l > 245 || l < 6) continue;
                sb += d[i]; sg += d[i + 1]; sr += d[i + 2];
                n++;
            }
        }
        return n == 0 ? (0, 0, 0, 0) : (sb / (float)n, sg / (float)n, sr / (float)n, n);
    }

    /// <summary>Lookup tables for the gains (256 entries per channel), for the CPU blend.</summary>
    public static void Tables(ChannelGains g, byte[] b, byte[] gr, byte[] r)
    {
        for (int v = 0; v < 256; v++)
        {
            b[v] = (byte)Math.Min(255, (int)(v * g.B + 0.5f));
            gr[v] = (byte)Math.Min(255, (int)(v * g.G + 0.5f));
            r[v] = (byte)Math.Min(255, (int)(v * g.R + 0.5f));
        }
    }
}
