using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Segmentation;

/// <summary>Finds the person in a frame.</summary>
public interface ISegmenter : IDisposable
{
    string Description { get; }

    /// <summary>Writes person coverage for <paramref name="frame"/> into <paramref name="mask"/> (any size; it is resampled).</summary>
    void Segment(Frame frame, AlphaMask mask);

    /// <summary>Forget temporal state (call when the foreground camera changes).</summary>
    void Reset();
}

/// <summary>Treats the whole frame as foreground. Used when removal is off or no model is available.</summary>
public sealed class PassThroughSegmenter : ISegmenter
{
    public string Description => "None";
    public void Segment(Frame frame, AlphaMask mask) => mask.Fill(255);
    public void Reset() { }
    public void Dispose() { }
}
