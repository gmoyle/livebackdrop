using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using System.Runtime.Versioning;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Output;

/// <summary>
/// Publishes frames to a virtual-camera driver through a named shared-memory
/// queue (see <see cref="FrameQueueLayout"/>). The driver runs inside each
/// meeting app that opens the camera and reads the newest frame from here.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class SharedMemoryCameraSink : INv12Sink, IVirtualCameraOutput
{
    private readonly FrameQueueLayout _layout;
    private readonly MemoryMappedFile _map;
    private readonly SafeMemoryMappedFileHandle? _owner;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _base;
    private readonly int _nv12Size;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _disposed;

    public string Name { get; }

    /// <summary>Our own driver reports who reads frames; OBS's doesn't.</summary>
    public bool ReportsUsage => Name == "LiveBackdrop Camera";

    public SharedMemoryCameraSink(string mappingName, string displayName, int width, int height, int fps)
    {
        Name = displayName;
        _layout = new FrameQueueLayout(width, height, fps);
        _nv12Size = _layout.FrameSize;
        try
        {
            _owner = CreateSharedMapping(mappingName, _layout.TotalSize);
            _map = _owner is null
                ? MemoryMappedFile.CreateNew(mappingName, _layout.TotalSize, MemoryMappedFileAccess.ReadWrite)
                : MemoryMappedFile.OpenExisting(mappingName, MemoryMappedFileRights.ReadWrite);
        }
        catch (IOException)
        {
            _owner?.Dispose();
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

    /// <summary>
    /// How long ago the camera driver last handed a frame to an app (a meeting app,
    /// browser…), and which process; null if no app has used it since we started.
    /// Only the LiveBackdrop Camera driver reports this; OBS's never does.
    /// </summary>
    public (TimeSpan Ago, int ProcessId)? LastConsumer
    {
        get
        {
            if (_disposed) return null;
            ulong tick = Volatile.Read(ref *(ulong*)(_base + FrameQueueLayout.OffConsumerTick));
            if (tick == 0) return null;
            Thread.MemoryBarrier();
            int pid = (int)Volatile.Read(ref U32(FrameQueueLayout.OffConsumerPid));
            long ago = Environment.TickCount64 - (long)tick; // same clock as GetTickCount64
            return (TimeSpan.FromMilliseconds(Math.Max(0, ago)), pid);
        }
    }

    /// <summary>
    /// Creates the mapping so apps that run their camera code with reduced
    /// rights (low integrity, app packages) can still open it read-write to
    /// report that they're using it. Null if that isn't possible; the caller
    /// then falls back to default security.
    /// </summary>
    private static SafeMemoryMappedFileHandle? CreateSharedMapping(string name, int size)
    {
        string? user = WindowsIdentity.GetCurrent().User?.Value;
        if (user is null) return null;
        // System and this user: full access. App packages: read/write. Low-integrity
        // processes may write (no-write-up would otherwise block them).
        string sddl = $"D:P(A;;GA;;;SY)(A;;GA;;;{user})(A;;GRGW;;;AC)S:(ML;;NW;;;LW)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out var sd, out _)) return null;
        try
        {
            var sa = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = sd, Inherit = 0 };
            var handle = CreateFileMappingW(new IntPtr(-1), ref sa, PageReadWrite, 0, (uint)size, name);
            int error = Marshal.GetLastWin32Error();
            if (handle.IsInvalid) { handle.Dispose(); return error == ErrorAccessDenied ? throw new IOException("in use") : null; }
            if (error == ErrorAlreadyExists) { handle.Dispose(); throw new IOException("in use"); }
            return handle;
        }
        finally { LocalFree(sd); }
    }

    private const uint PageReadWrite = 0x04;
    private const int ErrorAlreadyExists = 183, ErrorAccessDenied = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { public int Length; public IntPtr Descriptor; public int Inherit; }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out IntPtr descriptor, out uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeMemoryMappedFileHandle CreateFileMappingW(IntPtr file, ref SecurityAttributes attributes, uint protect, uint sizeHigh, uint sizeLow, string name);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr mem);

    public void Write(Frame frame)
    {
        if (_disposed) return;
        if (frame.Width != _layout.Width || frame.Height != _layout.Height) return;

        // Straight into the next slot; the driver reads only the slot it was last told about.
        uint inc = Interlocked.Increment(ref U32(FrameQueueLayout.OffWriteIndex));
        int slot = _layout.SlotOffsets[inc % 3];
        Nv12Converter.Convert(frame, _base + slot + FrameQueueLayout.FrameHeaderSize, _nv12Size);
        Publish(inc, slot);
    }

    public void WriteNv12(ReadOnlySpan<byte> nv12, int width, int height)
    {
        if (_disposed) return;
        if (width != _layout.Width || height != _layout.Height || nv12.Length < _nv12Size) return;
        uint inc = Interlocked.Increment(ref U32(FrameQueueLayout.OffWriteIndex));
        int slot = _layout.SlotOffsets[inc % 3];
        nv12[.._nv12Size].CopyTo(new Span<byte>(_base + slot + FrameQueueLayout.FrameHeaderSize, _nv12Size));
        Publish(inc, slot);
    }

    private void Publish(uint inc, int slot)
    {
        *(ulong*)(_base + slot) = (ulong)(_clock.Elapsed.Ticks * 100); // ns
        Thread.MemoryBarrier();
        Volatile.Write(ref U32(FrameQueueLayout.OffReadIndex), inc);
        Volatile.Write(ref U32(FrameQueueLayout.OffState), FrameQueueLayout.StateReady);
    }

    /// <summary>
    /// Nothing is being produced right now (idle until an app opens the camera):
    /// the driver shows its placeholder, and keeps reporting whether an app is
    /// watching, instead of freezing on the last frame.
    /// </summary>
    public void Standby()
    {
        if (_disposed) return;
        Volatile.Write(ref U32(FrameQueueLayout.OffState), FrameQueueLayout.StateStarting);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Volatile.Write(ref U32(FrameQueueLayout.OffState), FrameQueueLayout.StateStopping);
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _map.Dispose();
        _owner?.Dispose();
    }
}
