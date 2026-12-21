namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// Simple, predictable colour correction. All values are centred on zero so a
/// default instance is the identity.
/// </summary>
/// <param name="Brightness">-100..100: additive shift.</param>
/// <param name="Contrast">-100..100: scales distance from mid-grey (-100 = flat, 100 = 2x).</param>
/// <param name="Saturation">-100..100: -100 = greyscale, 100 = 2x saturation.</param>
/// <param name="Warmth">-100..100: negative cools (more blue), positive warms (more red).</param>
public sealed record ColorAdjustment(int Brightness = 0, int Contrast = 0, int Saturation = 0, int Warmth = 0)
{
    public static ColorAdjustment Identity { get; } = new();

    public bool IsIdentity => Brightness == 0 && Contrast == 0 && Saturation == 0 && Warmth == 0;
}

/// <summary>
/// Applies a <see cref="ColorAdjustment"/> to BGRA pixels. Brightness, contrast
/// and warmth fold into one lookup table per channel; saturation needs luma so it
/// is done per pixel, and only when non-zero.
/// </summary>
public sealed class ColorCorrector
{
    private readonly byte[] _lutB = new byte[256];
    private readonly byte[] _lutG = new byte[256];
    private readonly byte[] _lutR = new byte[256];
    private ColorAdjustment? _built;

    public void Apply(Frame frame, ColorAdjustment adj)
    {
        if (adj.IsIdentity) return;
        if (!Equals(_built, adj)) Build(adj);

        var d = frame.Data;
        float sat = 1f + Math.Clamp(adj.Saturation, -100, 100) / 100f;
        bool doSat = adj.Saturation != 0;
        int rows = frame.Height, stride = frame.Stride;

        Parallel.For(0, rows, y =>
        {
            int end = (y + 1) * stride;
            for (int i = y * stride; i < end; i += 4)
            {
                int b = _lutB[d[i]], g = _lutG[d[i + 1]], r = _lutR[d[i + 2]];
                if (doSat)
                {
                    // Rec. 601 luma; interpolate away from (or towards) grey.
                    float l = 0.114f * b + 0.587f * g + 0.299f * r;
                    b = Clamp(l + (b - l) * sat);
                    g = Clamp(l + (g - l) * sat);
                    r = Clamp(l + (r - l) * sat);
                }
                d[i] = (byte)b; d[i + 1] = (byte)g; d[i + 2] = (byte)r;
            }
        });
    }

    private void Build(ColorAdjustment adj)
    {
        var (b, g, r) = Tables(adj);
        b.CopyTo(_lutB, 0);
        g.CopyTo(_lutG, 0);
        r.CopyTo(_lutR, 0);
        _built = adj;
    }

    /// <summary>The per-channel lookup tables for brightness, contrast and warmth (also used on the GPU).</summary>
    public static (byte[] B, byte[] G, byte[] R) Tables(ColorAdjustment adj)
    {
        var lutB = new byte[256];
        var lutG = new byte[256];
        var lutR = new byte[256];
        float brightness = Math.Clamp(adj.Brightness, -100, 100) * 1.28f;      // up to ±128 levels
        float contrast = 1f + Math.Clamp(adj.Contrast, -100, 100) / 100f;      // 0..2
        float warmth = Math.Clamp(adj.Warmth, -100, 100) / 100f * 0.25f;       // up to ±25% gain

        for (int v = 0; v < 256; v++)
        {
            float x = (v - 127.5f) * contrast + 127.5f + brightness;
            lutG[v] = (byte)Clamp(x);
            lutR[v] = (byte)Clamp(x * (1f + warmth));
            lutB[v] = (byte)Clamp(x * (1f - warmth));
        }
        return (lutB, lutG, lutR);
    }

    private static int Clamp(float v) => v <= 0 ? 0 : v >= 255 ? 255 : (int)(v + 0.5f);
}
