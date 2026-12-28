using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Pipeline;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Mac.UI;

/// <summary>Words shown in several places (same as the Windows app's).</summary>
internal static class Texts
{
    public static string Describe(SourceState s, string? error) => s switch
    {
        SourceState.Live => "live",
        SourceState.Connecting => "connecting…",
        SourceState.Reconnecting => "reconnecting" + (error is null ? "" : $" — {Shorten(error)}"),
        SourceState.Failed => "offline" + (error is null ? "" : $" — {Shorten(error)}"),
        SourceState.Idle => "none",
        _ => s.ToString().ToLowerInvariant(),
    };

    public static string Shorten(string s) => s.Length > 70 ? s[..70] + "…" : s;

    /// <summary>The checkbox and menu item that turn the cut-out on (⌃⌥R).</summary>
    public const string CutOut = "Cut me out";

    /// <summary>What the cut-out switch does, for its tooltip.</summary>
    public const string CutOutHint = "Puts the background behind you. Off: meeting apps see your main camera as it is. ⌃⌥R switches it during a meeting.";

    /// <summary>What's shown when there is no backup picture.</summary>
    public const string Gradient = "Built-in gradient";

    /// <summary>The backup's name, for the menu, notifications and status bar.</summary>
    public static string BackupName(AppSettings s) => s.Backup?.Name ?? Gradient;

    public static string MainCamera(PipelineStatus st, AppSettings s) =>
        s.FindCamera(s.ForegroundCameraId) is { } c
            ? $"Main camera: {c.Name} · {Describe(st.Foreground, st.ForegroundError)}"
            : "Main camera: none";

    public static string Background(PipelineStatus st, AppSettings s)
    {
        var name = s.FindCamera(s.BackgroundCameraId)?.Name;
        return st.BackgroundMode switch
        {
            BackgroundMode.Live when st.ShowingDaylight => $"Background: {name} · daytime recording (the camera is in night mode)",
            BackgroundMode.Live => $"Background: {name} · live",
            BackgroundMode.Fallback => $"Background: {name} · {Describe(st.Background ?? SourceState.Idle, null)}, showing the backup",
            _ => $"Background: {BackupName(s)} (backup)",
        };
    }

    /// <summary>
    /// Why the background in use isn't showing, for the Background tab: null while it's fine, or when the
    /// backup is chosen on purpose. The reason is the source's own (already in plain words, details in the log).
    /// </summary>
    public static string? BackgroundProblem(PipelineStatus st, AppSettings s)
    {
        if (st.BackgroundMode != BackgroundMode.Fallback || s.FindCamera(s.BackgroundCameraId) is not { } bg) return null;
        var what = st.Background == SourceState.Failed ? $"{bg.Name} is offline" : $"{bg.Name} isn't connecting";
        var why = string.IsNullOrWhiteSpace(st.BackgroundError) ? "." : ": " + st.BackgroundError!.TrimEnd('.') + ".";
        var then = s.AutomaticRecovery ? " The backup is shown until it's back." : " The backup is shown; reconnecting by itself is off.";
        return what + why + then;
    }

    public static string Engine(PipelineStatus st) => $"{st.OutputFps:0} fps · " + st.Method switch
    {
        CutoutMethod.EmptyRoomOnly => $"empty room only ({st.ActivePlate})",
        CutoutMethod.AiAndEmptyRoom => $"{st.Segmenter} + empty room ({st.ActivePlate})",
        CutoutMethod.None => "cut-out off",
        _ => st.Segmenter,
    };

    public static string Suggestion(PlateLibrary.Reason reason)
    {
        var when = PlateLibrary.Name(PlateLibrary.Of(DateTime.Now)).ToLowerInvariant();
        return reason switch
        {
            PlateLibrary.Reason.FirstPicture => "Tip: a picture of the empty room makes the cut-out cleaner and faster.",
            PlateLibrary.Reason.NewTimeOfDay => $"The room looks different this {when}. Add an empty-room picture for the {when}?",
            _ => "The room doesn't match your empty-room pictures any more. Add one for how it looks now?",
        };
    }
}
