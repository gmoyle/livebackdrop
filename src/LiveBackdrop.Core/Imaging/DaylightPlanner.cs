using System.Text.Json;

namespace LiveBackdrop.Core.Imaging;

/// <summary>What's known about a camera's daylight recording and the best light seen.</summary>
public sealed record DaylightState(DateTime? RecordedAt = null, double RecordedQuality = 0, double Best = 0, DateTime? BestAt = null)
{
    public static DaylightState Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<DaylightState>(File.ReadAllText(path)) ?? new() : new(); }
        catch { return new(); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this));
    }
}

/// <summary>
/// Decides when to record the daylight loop, from how the camera looks rather
/// than the clock, so it suits any camera, indoors or out, in any time zone
/// and season. It records the first time the picture looks like good daylight,
/// then again when the light is clearly better than in the saved recording
/// (at most once a day), and refreshes it weekly at a good moment.
/// </summary>
public static class DaylightPlanner
{
    /// <summary>How much the best-seen score fades per day, so a once-off glorious day doesn't set the bar forever.</summary>
    public const double BestHalfLifeDays = 14;

    /// <summary>0 (not daylight) to 1: colourful and well exposed, neither dim nor blown out.</summary>
    public static double Quality(float luma, float chroma)
    {
        if (luma < 70 || chroma < 12) return 0;
        double exposure = luma <= 150 ? luma / 150.0 : Math.Max(0, 1 - (luma - 150) / 105.0);
        double colour = Math.Min(chroma, 40) / 40.0;
        return Math.Round(0.6 * colour + 0.4 * exposure, 4);
    }

    /// <summary>The best seen so far, faded with time, updated with <paramref name="quality"/>.</summary>
    public static DaylightState Observe(DaylightState s, double quality, DateTime now)
    {
        double best = FadedBest(s, now);
        return quality > best ? s with { Best = quality, BestAt = now } : s;
    }

    public static double FadedBest(DaylightState s, DateTime now)
    {
        if (s.BestAt is not { } at) return s.Best;
        double days = Math.Max(0, (now - at).TotalDays);
        return s.Best * Math.Pow(0.5, days / BestHalfLifeDays);
    }

    public static bool ShouldRecord(DaylightState s, double quality, DateTime now)
    {
        if (quality <= 0) return false;
        if (s.RecordedAt is not { } at) return true;                  // first good daylight
        var age = now - at;
        if (age < TimeSpan.FromHours(20)) return false;                 // at most about once a day
        double best = Math.Max(FadedBest(s, now), quality);
        if (quality >= 0.9 * best && quality > s.RecordedQuality * 1.1) return true; // clearly better light
        return age > TimeSpan.FromDays(7) && quality >= 0.75 * best;  // weekly refresh at a decent moment
    }
}
