using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Output;

/// <summary>Receives every composited frame (virtual camera, preview, recorder…).</summary>
public interface IFrameSink : IDisposable
{
    string Name { get; }
    /// <summary>Called on the render thread. The frame is only valid during the call.</summary>
    void Write(Frame frame);
}
