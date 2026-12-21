using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Pipeline;

public enum BackgroundMode
{
    /// <summary>The live background camera is delivering frames.</summary>
    Live,
    /// <summary>Live background is unavailable; showing the fallback image.</summary>
    Fallback,
    /// <summary>No live background is configured; showing the fallback image by choice.</summary>
    Static,
}

public enum CleanPlateState
{
    /// <summary>No empty-room image for this camera, or it's switched off.</summary>
    Off,
    /// <summary>Helping the AI.</summary>
    Active,
    /// <summary>Much of the room no longer matches: the camera moved or the room changed.</summary>
    LooksOutdated,
}

public sealed record PipelineStatus(
    bool Running,
    SourceState Foreground,
    string? ForegroundError,
    SourceState? Background,
    string? BackgroundError,
    BackgroundMode BackgroundMode,
    double OutputFps,
    double SegmentationFps,
    string Segmenter,
    CleanPlateState CleanPlate = CleanPlateState.Off,
    CutoutMethod Method = CutoutMethod.None,
    string? ActivePlate = null,
    double? RoomMismatch = null,
    string? EffectsDevice = null,
    bool ShowingDaylight = false);
