using System.Runtime.InteropServices;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Output;
using LiveBackdrop.Host;
using LiveBackdrop.Mac.Native;

namespace LiveBackdrop.Mac.Platform;

/// <summary>
/// "LiveBackdrop Camera" on the Mac: a camera extension (native/mac/CameraExtension)
/// that macOS loads once it's approved. Frames go into its input stream.
/// </summary>
public sealed unsafe class MacVirtualCamera : IVirtualCamera
{
    /// <summary>The extension offers exactly this size (see Provider.swift).</summary>
    public const int Width = 1280, Height = 720;

    public string Name => "LiveBackdrop Camera";

    public bool NeedsInstall => !MacNative.Available || MacNative.lb_camera_installed() == 0;

    public string InstallHint =>
        "LiveBackdrop Camera isn't installed yet. Click \"Install camera\", then allow it in System Settings → General → Login Items & Extensions → Camera Extensions.";

    public IVirtualCameraOutput Open(int width, int height, int fps)
    {
        if (width != Width || height != Height)
            throw new InvalidOperationException($"On the Mac the camera's size is {Width}×{Height}; set the output size to match.");
        var h = MacNative.lb_sink_open(width, height, fps);
        if (h == IntPtr.Zero) throw new InvalidOperationException(MacNative.LastError);
        return new MacCameraOutput(h, width, height);
    }

    public Task<string?> InstallAsync() => Request(install: true);
    public Task<string?> UninstallAsync() => Request(install: false);

    /// <summary>The outcome of the last request: approval still needed in System Settings.</summary>
    public static bool WaitingForApproval { get; private set; }

    private static Task<string?> Request(bool install)
    {
        if (!MacNative.Available) return Task.FromResult<string?>("This copy of LiveBackdrop doesn't include the camera.");
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = GCHandle.Alloc(tcs);
        if (install) MacNative.lb_camera_install(&OnResult, GCHandle.ToIntPtr(handle));
        else MacNative.lb_camera_uninstall(&OnResult, GCHandle.ToIntPtr(handle));
        return tcs.Task;
    }

    [UnmanagedCallersOnly]
    private static void OnResult(IntPtr context, int code, byte* message)
    {
        var handle = GCHandle.FromIntPtr(context);
        var tcs = (TaskCompletionSource<string?>)handle.Target!;
        string text = Marshal.PtrToStringUTF8((IntPtr)message) ?? "";
        // 1: macOS asks the user to approve it in System Settings; a final answer follows.
        WaitingForApproval = code == 1;
        if (code == 1) { tcs.TrySetResult(text); return; }
        // 0 done, 2 done after a restart (say so), -1 failed (say why).
        tcs.TrySetResult(code == 0 ? null : code == -1 ? Explain(text) : text);
        handle.Free();
    }

    /// <summary>macOS's reasons, in words a person can act on.</summary>
    internal static string Explain(string reason)
    {
        if (reason.Contains("entitlement", StringComparison.OrdinalIgnoreCase)
            || reason.Contains("signature", StringComparison.OrdinalIgnoreCase)
            || reason.Contains("not signed", StringComparison.OrdinalIgnoreCase))
            return "This copy of LiveBackdrop is a test build that isn't signed by its developer, so macOS won't add the camera from it. "
                   + "Everything else works. Download a signed release (one whose name doesn't end in \"-unsigned\") to use LiveBackdrop Camera.";
        if (reason.Contains("Applications", StringComparison.OrdinalIgnoreCase) || reason.Contains("location", StringComparison.OrdinalIgnoreCase))
            return "macOS only adds cameras from apps in the Applications folder. Move LiveBackdrop there, open it again, and try once more.";
        return "macOS didn't add the camera: " + reason;
    }
}

/// <summary>The open camera: NV12 frames into its input stream.</summary>
public sealed unsafe class MacCameraOutput : IVirtualCameraOutput, INv12Sink
{
    private IntPtr _handle;
    private readonly int _width, _height;
    private byte[] _nv12 = Array.Empty<byte>();
    private bool _standby;

    public MacCameraOutput(IntPtr handle, int width, int height)
    {
        _handle = handle;
        _width = width;
        _height = height;
        // Until the first frame: keep the camera's queue moving so watching is noticed.
        Standby();
    }

    public string Name => "LiveBackdrop Camera";
    public bool ReportsUsage => true;

    public (TimeSpan Ago, int ProcessId)? LastConsumer
    {
        get
        {
            if (_handle == IntPtr.Zero) return null;
            long ms = MacNative.lb_sink_watched_ms_ago(_handle);
            return ms < 0 ? null : (TimeSpan.FromMilliseconds(ms), 0);
        }
    }

    public void Write(Frame frame)
    {
        if (_handle == IntPtr.Zero || frame.Width != _width || frame.Height != _height) return;
        int n = Nv12Converter.BufferSize(_width, _height);
        if (_nv12.Length < n) _nv12 = new byte[n];
        Nv12Converter.Convert(frame, _nv12);
        WriteNv12(_nv12, _width, _height);
    }

    public void WriteNv12(ReadOnlySpan<byte> nv12, int width, int height)
    {
        if (_handle == IntPtr.Zero || width != _width || height != _height) return;
        if (_standby) { MacNative.lb_sink_standby(_handle, 0); _standby = false; }
        fixed (byte* p = nv12) MacNative.lb_sink_write_nv12(_handle, p, width, height);
    }

    public void Standby()
    {
        if (_handle == IntPtr.Zero) return;
        MacNative.lb_sink_standby(_handle, 1);
        _standby = true;
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        MacNative.lb_sink_close(_handle);
        _handle = IntPtr.Zero;
    }
}
