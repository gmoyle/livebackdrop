using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace LiveBackdrop.App.Platform;

/// <summary>
/// Installs and checks LiveBackdrop's own virtual camera ("LiveBackdrop
/// Camera"): a small DirectShow source DLL, shipped in 64- and 32-bit builds,
/// that meeting apps load like any webcam driver. Registering any camera with
/// Windows needs administrator rights once, so installing shows a UAC prompt.
/// </summary>
public static class VirtualCameraDriver
{
    public const string Clsid = "{60CA7BC7-8057-4CE2-A1DB-F2B5A288E79A}";
    public const string ObsClsid = "{A3FCE0F5-3493-419F-958A-ABA1250EC20B}";

    public static string Dll64 => Path.Combine(AppContext.BaseDirectory, "LiveBackdropCam64.dll");
    public static string Dll32 => Path.Combine(AppContext.BaseDirectory, "LiveBackdropCam32.dll");

    public static bool IsBundled => File.Exists(Dll64);

    /// <summary>Registered, and pointing at a DLL that still exists.</summary>
    public static bool IsInstalled() => RegisteredPath(RegistryView.Registry64) is { } p && File.Exists(p);

    /// <summary>True when the registered DLL is a different copy (e.g. the app was moved or updated elsewhere).</summary>
    public static bool NeedsRepair()
    {
        var p = RegisteredPath(RegistryView.Registry64);
        return p is not null && !string.Equals(Path.GetFullPath(p), Path.GetFullPath(Dll64), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsObsInstalled() => RegisteredPath(RegistryView.Registry64, ObsClsid) is not null;

    private static string? RegisteredPath(RegistryView view, string clsid = Clsid)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
            using var k = root.OpenSubKey($@"CLSID\{clsid}\InprocServer32");
            return k?.GetValue(null) as string;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    /// <summary>Registers (or unregisters) both DLLs in one elevated step. Returns null on success, else a message.</summary>
    public static async Task<string?> RunElevatedAsync(bool install)
    {
        if (!IsBundled) return "The camera driver files are missing from the LiveBackdrop folder. Reinstall LiveBackdrop.";
        var regsvr = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "regsvr32.exe");
        var regsvr32bit = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SysWOW64", "regsvr32.exe");
        var u = install ? "" : "/u ";
        var cmd = $"/c \"\"{regsvr}\" /s {u}\"{Dll64}\"";
        if (File.Exists(Dll32) && File.Exists(regsvr32bit)) cmd += $" & \"{regsvr32bit}\" /s {u}\"{Dll32}\"";
        cmd += "\"";

        var psi = new ProcessStartInfo("cmd.exe", cmd) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using var p = Process.Start(psi)!;
            await p.WaitForExitAsync();
            if (install && !IsInstalled()) return "Windows didn't register the camera driver. See the log for details.";
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // ERROR_CANCELLED: user said no to UAC
        {
            return "Cancelled. The virtual camera needs a one-time administrator approval to install.";
        }
    }
}
