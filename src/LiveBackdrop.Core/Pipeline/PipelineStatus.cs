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

public sealed record PipelineStatus(
    bool Running,
    SourceState Foreground,
    string? ForegroundError,
    SourceState? Background,
    string? BackgroundError,
    BackgroundMode BackgroundMode,
    double OutputFps,
    double SegmentationFps,
    string Segmenter);
