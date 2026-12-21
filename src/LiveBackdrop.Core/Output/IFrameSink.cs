using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Output;

/// <summary>Receives every composited frame (virtual camera, preview, recorder…).</summary>
public interface IFrameSink : IDisposable
{
    string Name { get; }
    /// <summary>Called on the render thread. The frame is only valid during the call.</summary>
    void Write(Frame frame);
}

/// <summary>
/// A sink that wants NV12 in the end. When the GPU already converted the
/// frame, the pipeline hands over that instead and the BGRA frame may never
/// have left the GPU.
/// </summary>
public interface INv12Sink : IFrameSink
{
    /// <summary>Called on the render thread; <paramref name="nv12"/> is only valid during the call.</summary>
    void WriteNv12(ReadOnlySpan<byte> nv12, int width, int height);
}

/// <summary>An open virtual camera.</summary>
public interface IVirtualCameraOutput : IFrameSink
{
    /// <summary>Whether it can say when an app is watching (OBS's Windows driver can't).</summary>
    bool ReportsUsage { get; }

    /// <summary>
    /// When an app last took a frame, and which (0 when the OS doesn't say).
    /// Null when nobody has.
    /// </summary>
    (TimeSpan Ago, int ProcessId)? LastConsumer { get; }

    /// <summary>Nothing new is coming for now: show the placeholder.</summary>
    void Standby();
}
