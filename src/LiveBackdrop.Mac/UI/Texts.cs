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

    public static string Background(PipelineStatus st) => st.BackgroundMode switch
    {
        BackgroundMode.Live when st.ShowingDaylight => "Background: daytime recording (the camera is in night mode)",
        BackgroundMode.Live => "Background: live",
        BackgroundMode.Fallback => $"Background: fallback ({Describe(st.Background ?? SourceState.Idle, st.BackgroundError)})",
        _ => "Background: fallback image",
    };

    public static string Engine(PipelineStatus st) => $"{st.OutputFps:0} fps · " + st.Method switch
    {
        CutoutMethod.EmptyRoomOnly => $"empty room only ({st.ActivePlate})",
        CutoutMethod.AiAndEmptyRoom => $"{st.Segmenter} + empty room ({st.ActivePlate})",
        CutoutMethod.None => "background removal off",
        _ => st.Segmenter,
    };

    public static string Suggestion(PlateLibrary.Reason reason)
    {
        var when = PlateLibrary.Name(PlateLibrary.Of(DateTime.Now)).ToLowerInvariant();
        return reason switch
        {
            PlateLibrary.Reason.FirstPicture => "Tip: a picture of the empty room makes background removal cleaner and faster.",
            PlateLibrary.Reason.NewTimeOfDay => $"The room looks different this {when}. Add an empty-room picture for the {when}?",
            _ => "The room doesn't match your empty-room pictures any more. Add one for how it looks now?",
        };
    }
}
