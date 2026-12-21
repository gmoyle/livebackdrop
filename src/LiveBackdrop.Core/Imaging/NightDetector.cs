namespace LiveBackdrop.Core.Imaging;

/// <summary>
/// Tells whether a camera is showing night: infrared night vision (a
/// colourless picture) or simply too dark to be worth showing. Also says
/// when the picture is a good bright daytime view, worth recording. Looks at
/// a sparse sample about once a second, with hysteresis so dusk and passing
/// headlights don't flip it back and forth.
/// </summary>
public sealed class NightDetector
{
    private int _nightRun, _dayRun;

    /// <summary>Samples in a row needed to change state (about seconds).</summary>
    public int Hold { get; set; } = 20;

    public bool IsNight { get; private set; }

    /// <summary>The last sample looked like good daylight (bright and colourful).</summary>
    public bool LooksLikeGoodDaylight { get; private set; }

    public float LastLuma { get; private set; }
    public float LastChroma { get; private set; }

    public void Reset()
    {
        _nightRun = _dayRun = 0;
        IsNight = false;
        LooksLikeGoodDaylight = false;
    }

    /// <returns>True if <see cref="IsNight"/> changed.</returns>
    public bool Observe(Frame frame)
    {
        var (luma, chroma) = Measure(frame);
        LastLuma = luma;
        LastChroma = chroma;
        bool night = chroma < 5 || luma < 22;
        LooksLikeGoodDaylight = luma > 70 && chroma > 12;
        if (night) { _nightRun++; _dayRun = 0; } else { _dayRun++; _nightRun = 0; }
        bool was = IsNight;
        if (!IsNight && _nightRun >= Hold) IsNight = true;
        else if (IsNight && _dayRun >= Hold) IsNight = false;
        return was != IsNight;
    }

    /// <summary>Average brightness and colourfulness (max − min channel), 0..255.</summary>
    public static (float Luma, float Chroma) Measure(Frame frame)
    {
        var d = frame.Data;
        int w = frame.Width, h = frame.Height, step = Math.Max(2, w / 96);
        long sl = 0, sc = 0;
        int n = 0;
        for (int y = step / 2; y < h; y += step)
            for (int x = step / 2; x < w; x += step)
            {
                int i = (y * w + x) * 4;
                int b = d[i], g = d[i + 1], r = d[i + 2];
                sl += (b * 29 + g * 150 + r * 77) >> 8;
                sc += Math.Max(b, Math.Max(g, r)) - Math.Min(b, Math.Min(g, r));
                n++;
            }
        return n == 0 ? (0, 0) : (sl / (float)n, sc / (float)n);
    }
}
