namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// Scores how well the live picture matches an empty-room picture, ignoring
/// where the person is. Cheap (a sparse grid), so every saved picture can be
/// checked about once a second to pick the best one, and to notice when none
/// fits any more.
/// </summary>
public static class PlateMatcher
{
    /// <summary>
    /// Fraction (0-1) of the visible room that doesn't match <paramref name="plate"/>,
    /// after correcting for exposure and colour balance. <see cref="double.NaN"/>
    /// when too little of the room is visible to judge (someone very close to the camera).
    /// </summary>
    /// <param name="personMask">Last cut-out, to skip the person and their surroundings. Null = judge everything.</param>
    /// <param name="maskMirrored">The mask is mirrored relative to <paramref name="frame"/> (the "Mirror my camera" option).</param>
    public static double Score(Frame frame, CleanPlate plate, AlphaMask? personMask, bool maskMirrored, int tolerance)
    {
        int w = frame.Width, h = frame.Height;
        if (plate.Width != w || plate.Height != h) throw new ArgumentException("Plate size must match the frame.");
        int step = Math.Max(4, w / 160);
        int reach = Math.Max(2, h / 12);
        var f = frame.Data;
        var p = plate.Image.Data;

        var samples = new List<int>(w / step * (h / step));
        double sf0 = 0, sf1 = 0, sf2 = 0, sp0 = 0, sp1 = 0, sp2 = 0;
        for (int y = step / 2; y < h; y += step)
            for (int x = step / 2; x < w; x += step)
            {
                if (personMask is not null && NearPerson(personMask, maskMirrored ? w - 1 - x : x, y, reach)) continue;
                int i = y * w + x, k = i * 4;
                samples.Add(i);
                if (p[k + 1] < 12 || p[k + 1] > 243 || f[k + 1] > 250) continue; // clipped: no use for gain
                sf0 += f[k]; sf1 += f[k + 1]; sf2 += f[k + 2];
                sp0 += p[k]; sp1 += p[k + 1]; sp2 += p[k + 2];
            }
        if (samples.Count < 50) return double.NaN;

        double gB = Gain(sf0, sp0), gG = Gain(sf1, sp1), gR = Gain(sf2, sp2);
        int baseThreshold = PlateKeyer.ThresholdFor(tolerance);
        var noise = plate.Noise.Data;
        int mismatched = 0;
        foreach (int i in samples)
        {
            int k = i * 4;
            int d = PlateKeyer.Distance(f[k], f[k + 1], f[k + 2],
                (int)Math.Min(255, p[k] * gB), (int)Math.Min(255, p[k + 1] * gG), (int)Math.Min(255, p[k + 2] * gR));
            if (d > baseThreshold + noise[i] * 5 / 2 + 8) mismatched++;
        }
        return mismatched / (double)samples.Count;

        static double Gain(double live, double plate) => plate < 1 ? 1 : Math.Clamp(live / plate, 0.6, 1.7);
    }

    private static bool NearPerson(AlphaMask m, int x, int y, int reach)
    {
        int w = m.Width, h = m.Height;
        var d = m.Data;
        return d[y * w + x] > 32
            || d[y * w + Math.Max(0, x - reach)] > 32 || d[y * w + Math.Min(w - 1, x + reach)] > 32
            || d[Math.Max(0, y - reach) * w + x] > 32 || d[Math.Min(h - 1, y + reach) * w + x] > 32;
    }

    /// <summary>
    /// How closely two cut-outs agree: intersection over union of their solid
    /// parts. An empty frame (nobody in either) counts as full agreement.
    /// </summary>
    public static double Agreement(AlphaMask a, AlphaMask b)
    {
        if (a.Width != b.Width || a.Height != b.Height) throw new ArgumentException("Mask sizes differ.");
        var x = a.Data; var y = b.Data;
        int inter = 0, union = 0, n = 0;
        for (int i = 0; i < x.Length; i += 3, n++)
        {
            bool p = x[i] > 128, q = y[i] > 128;
            if (p && q) inter++;
            if (p || q) union++;
        }
        return union < n / 200 ? 1.0 : inter / (double)union;
    }
}
