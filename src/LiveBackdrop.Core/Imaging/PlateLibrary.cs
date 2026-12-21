namespace LiveBackdrop.Core.Imaging;

public enum TimeOfDay { Morning, Afternoon, Evening, Night }

/// <summary>
/// Helps build up a set of empty-room pictures that covers how the room looks
/// through the day. Decides when it's worth asking the user to capture another.
/// </summary>
public static class PlateLibrary
{
    public static readonly TimeOfDay[] All = { TimeOfDay.Morning, TimeOfDay.Afternoon, TimeOfDay.Evening, TimeOfDay.Night };

    /// <summary>Morning 5-12, afternoon 12-17, evening 17-21, night 21-5 (local time).</summary>
    public static TimeOfDay Of(DateTime local) => local.Hour switch
    {
        >= 5 and < 12 => TimeOfDay.Morning,
        >= 12 and < 17 => TimeOfDay.Afternoon,
        >= 17 and < 21 => TimeOfDay.Evening,
        _ => TimeOfDay.Night,
    };

    public static TimeOfDay Of(CleanPlate plate) => Of(plate.CapturedUtc.ToLocalTime());

    public static string Name(TimeOfDay t) => t.ToString();

    /// <summary>A default name for a new picture: the time of day, numbered if taken.</summary>
    public static string SuggestName(IEnumerable<CleanPlate> existing, DateTime local)
    {
        var baseName = Name(Of(local));
        var names = existing.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(baseName)) return baseName;
        for (int n = 2; ; n++)
            if (!names.Contains($"{baseName} {n}")) return $"{baseName} {n}";
    }

    public static IReadOnlySet<TimeOfDay> Covered(IEnumerable<CleanPlate> plates) => plates.Select(Of).ToHashSet();

    /// <summary>Why we'd ask for another picture, or null when the library is fine for now.</summary>
    public enum Reason { FirstPicture, NewTimeOfDay, RoomChanged }

    /// <summary>
    /// Whether to offer capturing another empty-room picture now.
    /// </summary>
    /// <param name="plates">Saved pictures for the current camera.</param>
    /// <param name="local">Current local time.</param>
    /// <param name="bestMismatch">How much of the room fails to match the best saved picture (0-1), measured for a while; null if unknown.</param>
    /// <param name="snoozedUntil">The user said "not now" until this time.</param>
    public static Reason? ShouldOffer(IReadOnlyCollection<CleanPlate> plates, DateTime local, double? bestMismatch, DateTime? snoozedUntil)
    {
        if (snoozedUntil is { } until && local < until) return null;
        if (plates.Count >= CleanPlateStore.MaxPerCamera) return null;
        if (plates.Count == 0) return Reason.FirstPicture;
        if (bestMismatch is not { } m) return null;

        // The saved pictures clearly don't fit any more, whatever the time.
        if (m > Pipeline.CutoutController.MismatchLimit) return Reason.RoomChanged;
        // A new time of day, and the room looks somewhat different from what we have.
        if (!Covered(plates).Contains(Of(local)) && m > Pipeline.CutoutController.MatchAgain) return Reason.NewTimeOfDay;
        return null;
    }

    /// <summary>"Not now" lasts until the current time of day ends.</summary>
    public static DateTime SnoozeEnd(DateTime local)
    {
        var day = local.Date;
        return Of(local) switch
        {
            TimeOfDay.Morning => day.AddHours(12),
            TimeOfDay.Afternoon => day.AddHours(17),
            TimeOfDay.Evening => day.AddHours(21),
            _ => local.Hour >= 21 ? day.AddDays(1).AddHours(5) : day.AddHours(5),
        };
    }
}
