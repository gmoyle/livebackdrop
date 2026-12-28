using System.Runtime.InteropServices;
using System.Text;

namespace LiveBackdrop.Mac.Native;

/// <summary>
/// libLiveBackdropMac (native/mac/Bridge): the Mac APIs the app uses, as plain
/// C functions. Every call that can fail returns a negative number or a null
/// handle; <see cref="LastError"/> says why.
/// </summary>
internal static unsafe partial class MacNative
{
    private const string Lib = "libLiveBackdropMac";

    /// <summary>Whether the native library is here (it is in the .app; not in tests on Linux).</summary>
    public static bool Available { get; } = Probe();

    private static bool Probe()
    {
        if (!OperatingSystem.IsMacOS()) return false;
        try { return lb_version() >= 1; }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    public static string LastError
    {
        get
        {
            var buf = new byte[1024];
            fixed (byte* p = buf)
            {
                int n = lb_last_error(p, buf.Length);
                return Encoding.UTF8.GetString(buf, 0, Math.Clamp(n, 0, buf.Length - 1));
            }
        }
    }

    /// <summary>Reads a string from a "copy into my buffer, return the full length" function.</summary>
    public static string ReadString(delegate*<byte*, int, int> f)
    {
        int cap = 4096;
        while (true)
        {
            var buf = new byte[cap];
            int n;
            fixed (byte* p = buf) n = f(p, cap);
            if (n < cap) return Encoding.UTF8.GetString(buf, 0, Math.Max(0, n));
            cap = n + 1;
        }
    }

    [LibraryImport(Lib)] public static partial int lb_version();
    [LibraryImport(Lib)] public static partial int lb_last_error(byte* buf, int capacity);

    // Cameras
    [LibraryImport(Lib)] public static partial int lb_cameras_json(byte* buf, int capacity);
    [LibraryImport(Lib)] public static partial int lb_camera_authorization();
    [LibraryImport(Lib)] public static partial int lb_settings_window(double* x, double* y, double* w, double* h);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial int lb_symbol_png(string name, double pointSize, int weight, double scale, byte* buf, int capacity);
    [LibraryImport(Lib)] public static partial void lb_camera_request(delegate* unmanaged<IntPtr, int, void> callback, IntPtr context);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr lb_capture_open(string deviceId, int width, int height, int fps,
        delegate* unmanaged<IntPtr, byte*, int, int, int, void> onFrame, delegate* unmanaged<IntPtr, byte*, void> onStopped, IntPtr context);
    [LibraryImport(Lib)] public static partial void lb_capture_close(IntPtr handle);

    // Vision
    [LibraryImport(Lib)] public static partial IntPtr lb_segmenter_create(int quality);
    [LibraryImport(Lib)] public static partial int lb_segmenter_run(IntPtr handle, byte* bgra, int width, int height, int stride, byte* mask, int maskWidth, int maskHeight);
    [LibraryImport(Lib)] public static partial void lb_segmenter_close(IntPtr handle);

    // The virtual camera
    [LibraryImport(Lib)] public static partial int lb_camera_installed();
    [LibraryImport(Lib)] public static partial void lb_camera_install(delegate* unmanaged<IntPtr, int, byte*, void> callback, IntPtr context);
    [LibraryImport(Lib)] public static partial void lb_camera_uninstall(delegate* unmanaged<IntPtr, int, byte*, void> callback, IntPtr context);
    [LibraryImport(Lib)] public static partial IntPtr lb_sink_open(int width, int height, int fps);
    [LibraryImport(Lib)] public static partial int lb_sink_write_nv12(IntPtr handle, byte* nv12, int width, int height);
    [LibraryImport(Lib)] public static partial void lb_sink_standby(IntPtr handle, int on);
    [LibraryImport(Lib)] public static partial long lb_sink_watched_ms_ago(IntPtr handle);
    [LibraryImport(Lib)] public static partial void lb_sink_close(IntPtr handle);

    // Keychain-backed secrets
    [LibraryImport(Lib)] public static partial int lb_secret_seal(byte* input, int length, byte* output, int capacity);
    [LibraryImport(Lib)] public static partial int lb_secret_open(byte* input, int length, byte* output, int capacity);

    // Hotkeys and login item
    [LibraryImport(Lib)] public static partial void lb_hotkeys_set_callback(delegate* unmanaged<int, void> callback);
    [LibraryImport(Lib)] public static partial int lb_hotkey_register(int id, int keyCode, int modifiers);
    [LibraryImport(Lib)] public static partial void lb_hotkey_unregister(int id);
    [LibraryImport(Lib)] public static partial int lb_login_item_status();
    [LibraryImport(Lib)] public static partial int lb_login_item_set(int on);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial void lb_notify(string title, string body);
}
