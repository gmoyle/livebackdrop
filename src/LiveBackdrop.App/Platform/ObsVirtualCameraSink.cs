using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Output;
using Microsoft.Win32;

namespace LiveBackdrop.App.Platform;

/// <summary>
/// Publishes frames as a webcam that Zoom, Teams, Meet, etc. can select, by
/// writing to the shared-memory queue of the "OBS Virtual Camera" DirectShow
/// driver. OBS Studio must be installed (it registers the driver) but does
/// not need to be running or configured — LiveBackdrop feeds the driver
/// directly, as OBS itself does. See <see cref="ObsQueueLayout"/>.
/// </summary>
public sealed unsafe class ObsVirtualCameraSink : IFrameSink
{
    /// <summary>CLSID under which OBS registers its virtual camera DirectShow source filter.</summary>
    public const string DriverClsid = "{A3FCE0F5-3493-419F-958A-ABA1250EC20B}";

    private readonly ObsQueueLayout _layout;
    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _base;
    private readonly byte[] _nv12;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _disposed;

    public string Name => "OBS Virtual Camera";

    public static bool IsDriverInstalled()
    {
        foreach (var root in new[] { @"CLSID\" + DriverClsid, @"WOW6432Node\CLSID\" + DriverClsid })
        {
            using var k = Registry.ClassesRoot.OpenSubKey(root);
            if (k is not null) return true;
        }
        return false;
    }

    public ObsVirtualCameraSink(int width, int height, int fps)
    {
        _layout = new ObsQueueLayout(width, height, fps);
        _nv12 = new byte[_layout.FrameSize];
        try
        {
            _map = MemoryMappedFile.CreateNew(ObsQueueLayout.MappingName, _layout.TotalSize, MemoryMappedFileAccess.ReadWrite);
        }
        catch (IOException)
        {
            throw new InvalidOperationException(
                "The virtual camera is already in use — most likely OBS Studio's own \"Start Virtual Camera\" is on. Stop it in OBS and try again.");
        }
        _view = _map.CreateViewAccessor(0, _layout.TotalSize, MemoryMappedFileAccess.ReadWrite);
        byte* p = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        _base = p + _view.PointerOffset;

        new Span<byte>(_base, _layout.TotalSize).Clear();
        U32(ObsQueueLayout.OffState) = ObsQueueLayout.StateStarting;
        U32(ObsQueueLayout.OffType) = 0; // SHARED_QUEUE_TYPE_VIDEO
        U32(ObsQueueLayout.OffWidth) = (uint)width;
        U32(ObsQueueLayout.OffHeight) = (uint)height;
        *(ulong*)(_base + ObsQueueLayout.OffInterval) = _layout.Interval;
        for (int i = 0; i < 3; i++) U32(ObsQueueLayout.OffOffsets + i * 4) = (uint)_layout.SlotOffsets[i];
    }

    private ref uint U32(int offset) => ref *(uint*)(_base + offset);

    public void Write(Frame frame)
    {
        if (_disposed) return;
        if (frame.Width != _layout.Width || frame.Height != _layout.Height) return;

        Nv12Converter.Convert(frame, _nv12);

        uint inc = Interlocked.Increment(ref U32(ObsQueueLayout.OffWriteIndex));
        int slot = _layout.SlotOffsets[inc % 3];
        *(ulong*)(_base + slot) = (ulong)(_clock.Elapsed.Ticks * 100); // ns
        _nv12.AsSpan().CopyTo(new Span<byte>(_base + slot + ObsQueueLayout.FrameHeaderSize, _nv12.Length));
        Thread.MemoryBarrier();
        Volatile.Write(ref U32(ObsQueueLayout.OffReadIndex), inc);
        Volatile.Write(ref U32(ObsQueueLayout.OffState), ObsQueueLayout.StateReady);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Volatile.Write(ref U32(ObsQueueLayout.OffState), ObsQueueLayout.StateStopping);
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _map.Dispose();
    }
}
