using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Output;

/// <summary>
/// Publishes frames to a virtual-camera driver through a named shared-memory
/// queue (see <see cref="FrameQueueLayout"/>). The driver runs inside each
/// meeting app that opens the camera and reads the newest frame from here.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class SharedMemoryCameraSink : IFrameSink
{
    private readonly FrameQueueLayout _layout;
    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _base;
    private readonly byte[] _nv12;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _disposed;

    public string Name { get; }

    public SharedMemoryCameraSink(string mappingName, string displayName, int width, int height, int fps)
    {
        Name = displayName;
        _layout = new FrameQueueLayout(width, height, fps);
        _nv12 = new byte[_layout.FrameSize];
        try
        {
            _map = MemoryMappedFile.CreateNew(mappingName, _layout.TotalSize, MemoryMappedFileAccess.ReadWrite);
        }
        catch (IOException)
        {
            throw new InvalidOperationException(
                $"The {displayName} is already being fed by another program (another copy of LiveBackdrop, or OBS's own \"Start Virtual Camera\"). Stop it and try again.");
        }
        _view = _map.CreateViewAccessor(0, _layout.TotalSize, MemoryMappedFileAccess.ReadWrite);
        byte* p = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        _base = p + _view.PointerOffset;

        new Span<byte>(_base, _layout.TotalSize).Clear();
        U32(FrameQueueLayout.OffState) = FrameQueueLayout.StateStarting;
        U32(FrameQueueLayout.OffType) = 0; // video
        U32(FrameQueueLayout.OffWidth) = (uint)width;
        U32(FrameQueueLayout.OffHeight) = (uint)height;
        *(ulong*)(_base + FrameQueueLayout.OffInterval) = _layout.Interval;
        for (int i = 0; i < 3; i++) U32(FrameQueueLayout.OffOffsets + i * 4) = (uint)_layout.SlotOffsets[i];
    }

    private ref uint U32(int offset) => ref *(uint*)(_base + offset);

    public void Write(Frame frame)
    {
        if (_disposed) return;
        if (frame.Width != _layout.Width || frame.Height != _layout.Height) return;

        Nv12Converter.Convert(frame, _nv12);

        uint inc = Interlocked.Increment(ref U32(FrameQueueLayout.OffWriteIndex));
        int slot = _layout.SlotOffsets[inc % 3];
        *(ulong*)(_base + slot) = (ulong)(_clock.Elapsed.Ticks * 100); // ns
        _nv12.AsSpan().CopyTo(new Span<byte>(_base + slot + FrameQueueLayout.FrameHeaderSize, _nv12.Length));
        Thread.MemoryBarrier();
        Volatile.Write(ref U32(FrameQueueLayout.OffReadIndex), inc);
        Volatile.Write(ref U32(FrameQueueLayout.OffState), FrameQueueLayout.StateReady);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Volatile.Write(ref U32(FrameQueueLayout.OffState), FrameQueueLayout.StateStopping);
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _map.Dispose();
    }
}
