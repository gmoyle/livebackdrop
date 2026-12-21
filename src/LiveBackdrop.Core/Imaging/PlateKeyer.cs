namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// Difference keying against a <see cref="CleanPlate"/>, and fusing that with
/// the AI mask.
/// </summary>
/// <remarks>
/// <para>The difference is built to survive what really happens in a room:</para>
/// <list type="bullet">
/// <item>Auto-exposure and white balance shift when someone walks in, so each
/// frame's per-channel gain against the plate is measured on pixels that were
/// background last frame, and the plate is corrected before comparing.</item>
/// <item>The person's shadow on the wall makes it darker but keeps its colour,
/// so getting darker counts a third as much as getting brighter, and colour is
/// compared relative to brightness (a shadowed wall has the same hue).</item>
/// <item>Pixels that flickered during capture (noise, screens) get a wider tolerance.</item>
/// </list>
/// <para>Fusion lets each method cover the other's weakness. Where the room is
/// unchanged, the AI's stray background bits are removed. Where it clearly
/// changed close to the person, it is kept even if the AI missed it (hands,
/// hair, a held mug). Deep inside the AI's outline, and only where plenty of
/// the surroundings changed too (the rest of the person), the AI wins, so a
/// shirt the colour of the wall doesn't punch a hole in someone, while a lamp
/// the AI mistook for a person, with nothing changed around it, still goes.</para>
/// </remarks>
public sealed class PlateKeyer
{
    private float _gB = 1, _gG = 1, _gR = 1;
    private byte[]? _prevDiff;
    private byte[]? _scratch;
    private AlphaMask? _near, _support, _smallA, _smallB;
    private byte[]? _smallScratch;
    private double _outdated;
    private readonly byte[] _lutB = new byte[256], _lutG = new byte[256], _lutR = new byte[256];

    /// <summary>
    /// Smoothed fraction of the "definitely background" area that no longer
    /// matches the plate. Persistently high means the camera moved or the room
    /// changed, and the plate should be recaptured.
    /// </summary>
    public double OutdatedFraction => _outdated;

    public void Reset()
    {
        _gB = _gG = _gR = 1;
        _prevDiff = null;
        _outdated = 0;
    }

    /// <summary>tolerance 0-100 → base distance threshold.</summary>
    public static int ThresholdFor(int tolerance) => 6 + Math.Clamp(tolerance, 0, 100) * 2 / 5;

    /// <summary>
    /// Writes 255 where <paramref name="frame"/> differs from the plate (likely
    /// person), 0 where it matches (background). Both are in the camera's own
    /// orientation.
    /// </summary>
    public void ComputeDifference(Frame frame, CleanPlate plate, AlphaMask diff, int tolerance)
    {
        int w = frame.Width, h = frame.Height;
        if (plate.Width != w || plate.Height != h || diff.Width != w || diff.Height != h)
            throw new ArgumentException("Frame, plate and mask sizes must match.");

        UpdateGains(frame, plate);
        for (int v = 0; v < 256; v++)
        {
            _lutB[v] = (byte)Math.Min(255, v * _gB + 0.5f);
            _lutG[v] = (byte)Math.Min(255, v * _gG + 0.5f);
            _lutR[v] = (byte)Math.Min(255, v * _gR + 0.5f);
        }

        int baseThreshold = ThresholdFor(tolerance);
        const int ramp = 16;
        var f = frame.Data;
        var p = plate.Image.Data;
        var noise = plate.Noise.Data;
        var o = diff.Data;
        var lb = _lutB; var lg = _lutG; var lr = _lutR;

        Parallel.For(0, h, y =>
        {
            int i = y * w, k = i * 4;
            for (int x = 0; x < w; x++, i++, k += 4)
            {
                int b = f[k], g = f[k + 1], r = f[k + 2];
                int pb = lb[p[k]], pg = lg[p[k + 1]], pr = lr[p[k + 2]];
                int Y = (29 * b + 150 * g + 77 * r) >> 8;
                int pY = (29 * pb + 150 * pg + 77 * pr) >> 8;
                int dY = Y - pY;
                int luma = dY < 0 ? -dY / 3 : dY;                   // shadows count a third
                // Colour relative to brightness, so a shadowed wall still matches.
                int dn = Math.Max(Y, 32), pdn = Math.Max(pY, 32);
                int chroma = Math.Abs((b - Y) * 128 / dn - (pb - pY) * 128 / pdn)
                           + Math.Abs((r - Y) * 128 / dn - (pr - pY) * 128 / pdn);
                int dist = Math.Max(luma, chroma * 3 / 2);
                int lo = baseThreshold + noise[i] * 5 / 2;
                int v = (dist - lo) * 255 / ramp;
                o[i] = (byte)Math.Clamp(v, 0, 255);
            }
        });

        // Clean up speckle: a small blur, then re-sharpen the transition.
        int radius = Math.Max(1, h / 360);
        if (_scratch is null || _scratch.Length < o.Length) _scratch = new byte[o.Length];
        BoxBlur.Apply(diff, _scratch, radius, passes: 1);
        for (int i = 0; i < o.Length; i++) o[i] = (byte)Math.Clamp((o[i] - 64) * 2, 0, 255);

        if (_prevDiff is null || _prevDiff.Length != o.Length) _prevDiff = new byte[o.Length];
        Buffer.BlockCopy(o, 0, _prevDiff, 0, o.Length);
    }

    /// <summary>
    /// Measures how the camera's exposure and colour balance drifted from the
    /// plate, on a sparse grid of pixels that were background last frame.
    /// </summary>
    private void UpdateGains(Frame frame, CleanPlate plate)
    {
        int w = frame.Width, h = frame.Height;
        double sf0 = 0, sf1 = 0, sf2 = 0, sp0 = 0, sp1 = 0, sp2 = 0;
        int samples = 0;
        var f = frame.Data;
        var p = plate.Image.Data;
        var prev = _prevDiff;
        for (int y = 2; y < h; y += 4)
            for (int x = 2; x < w; x += 4)
            {
                int i = y * w + x;
                if (prev is not null && prev[i] > 32) continue;
                int k = i * 4;
                // Skip clipped pixels; they say nothing about gain.
                if (p[k + 1] < 12 || p[k + 1] > 243 || f[k + 1] > 250) continue;
                sf0 += f[k]; sf1 += f[k + 1]; sf2 += f[k + 2];
                sp0 += p[k]; sp1 += p[k + 1]; sp2 += p[k + 2];
                samples++;
            }

        // Need a decent share of the picture to trust it (person not filling the frame).
        if (samples < w * h / 16 / 10 || sp0 < 1 || sp1 < 1 || sp2 < 1) return;
        static float Mix(float old, double target) => (float)(old * 0.7 + Math.Clamp(target, 0.6, 1.7) * 0.3);
        _gB = Mix(_gB, sf0 / sp0);
        _gG = Mix(_gG, sf1 / sp1);
        _gR = Mix(_gR, sf2 / sp2);
    }

    /// <summary>
    /// Combines the AI mask (in place) with the plate difference. Both must be
    /// in the same orientation.
    /// </summary>
    /// <param name="strength">0-100: how much the plate may override the AI.</param>
    /// <param name="aiAvailable">False when there is no model: the plate difference alone is the mask.</param>
    public void Fuse(AlphaMask ai, AlphaMask diff, int strength, bool aiAvailable)
    {
        if (ai.Width != diff.Width || ai.Height != diff.Height) throw new ArgumentException("Mask sizes differ.");
        if (!aiAvailable)
        {
            diff.CopyTo(ai); // without the AI we can't tell the person from a changed room, so don't judge staleness
            return;
        }

        int w = ai.Width, h = ai.Height;
        if (_near is null || _near.Width != w || _near.Height != h)
        {
            _near = new AlphaMask(w, h);
            _support = new AlphaMask(w, h);
            int sw = (w + Shrink - 1) / Shrink, sh = (h + Shrink - 1) / Shrink;
            _smallA = new AlphaMask(sw, sh);
            _smallB = new AlphaMask(sw, sh);
            _smallScratch = new byte[sw * sh];
        }

        // Wide blurs are smooth, so they're done at a quarter size and scaled back up.
        // Of the AI mask: "near the person" (about a hand's length past its edge) and "deep inside".
        WideBlur(ai, _smallA!, _near, h / 10);
        // Of the difference: how much changed nearby, high around a real person.
        WideBlur(diff, _smallB!, _support!, h / 8);

        float s = Math.Clamp(strength, 0, 100) / 100f;
        var a = ai.Data;
        var d = diff.Data;
        var n = _near.Data;
        var sup = _support!.Data;
        Parallel.For(0, h, y =>
        {
            int i = y * w;
            for (int x = 0; x < w; x++, i++)
            {
                float av = a[i] / 255f, dv = d[i] / 255f;
                int blurred = n[i];
                float near = Math.Min(1f, blurred * 6 / 255f);
                float core = Math.Clamp((blurred - 190) / 50f, 0f, 1f);
                float protect = core * Math.Min(1f, sup[i] * 3 / 255f);
                float keep = av * (1 - s * (1 - dv) * (1 - protect));
                float add = dv * near * s;
                a[i] = (byte)(Math.Max(keep, add) * 255 + 0.5f);
            }
        });
        UpdateOutdated(diff, _near);
    }

    private const int Shrink = 4;

    private void WideBlur(AlphaMask source, AlphaMask small, AlphaMask result, int radius)
    {
        int w = source.Width, h = source.Height, sw = small.Width, sh = small.Height;
        var s = source.Data;
        var d = small.Data;
        Parallel.For(0, sh, sy =>
        {
            int y0 = sy * Shrink, y1 = Math.Min(h, y0 + Shrink);
            for (int sx = 0; sx < sw; sx++)
            {
                int x0 = sx * Shrink, x1 = Math.Min(w, x0 + Shrink), sum = 0;
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++) sum += s[y * w + x];
                d[sy * sw + sx] = (byte)(sum / ((y1 - y0) * (x1 - x0)));
            }
        });
        BoxBlur.Apply(small, _smallScratch!, Math.Max(1, radius / Shrink), passes: 2);
        AlphaMask.Resize(small, result);
    }

    private void UpdateOutdated(AlphaMask diff, AlphaMask near)
    {
        var d = diff.Data;
        int bg = 0, changed = 0;
        for (int i = 0; i < d.Length; i += 7)
        {
            if (near.Data[i] > 2) continue; // only judge far from the person
            bg++;
            if (d[i] > 128) changed++;
        }
        double fraction = bg < 100 ? _outdated : changed / (double)bg;
        _outdated = _outdated * 0.9 + fraction * 0.1;
    }
}
