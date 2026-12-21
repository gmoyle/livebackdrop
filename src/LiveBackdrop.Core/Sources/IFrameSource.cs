using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Sources;

/// <summary>Called for each decoded frame. The frame buffer is only valid for the duration of the call.</summary>
public delegate void FrameCallback(Frame frame);

/// <summary>
/// One attempt at reading a video stream. <see cref="RunAsync"/> delivers
/// frames until the stream ends (returns) or fails (throws). Reconnection is
/// not this type's job; see <see cref="ResilientFrameSource"/>.
/// </summary>
public interface IFrameSource : IDisposable
{
    string Description { get; }
    Task RunAsync(FrameCallback onFrame, CancellationToken cancellationToken);
}

public sealed class FrameSourceException : Exception
{
    public FrameSourceException(string message, Exception? inner = null) : base(message, inner) { }
}
