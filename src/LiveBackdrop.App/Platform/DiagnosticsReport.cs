using System.Runtime.InteropServices;
using System.Text;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.Platform;

/// <summary>
/// Everything useful for "it doesn't work" in one text: versions, hardware,
/// camera driver and AI state, the current pipeline status, settings and the
/// recent log, with passwords, keys, sign-in names, stream credentials and the
/// Windows user name removed (<see cref="Redactor"/>).
/// </summary>
public static class DiagnosticsReport
{
    public static async Task<string> BuildAsync(AppController app)
    {
        var cameras = await CameraCheck.ReportAsync(app.FfmpegPath);
        return Build(app, cameras);
    }

    private static string Build(AppController app, IReadOnlyList<(string Name, string Value)> cameras)
    {
        var sb = new StringBuilder();
        void Line(string k, object? v) => sb.Append(k).Append(": ").AppendLine(v?.ToString() ?? "-");
        void Section(string title) => sb.AppendLine().Append("## ").AppendLine(title);
        void Try(string what, Action a)
        {
            try { a(); } catch (Exception ex) { Line(what, "couldn't read: " + ex.Message); }
        }

        sb.AppendLine("# LiveBackdrop diagnostics");
        Line("Created", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz"));
        Line("Version", Application.ProductVersion);
        Line("Windows", RuntimeInformation.OSDescription + " " + RuntimeInformation.OSArchitecture);
        Try("PC", () =>
        {
            using var bios = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            using var cpu = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            Line("PC", $"{bios?.GetValue("SystemManufacturer")} {bios?.GetValue("SystemFamily")} {bios?.GetValue("SystemProductName")}");
            Line("Processor", cpu?.GetValue("ProcessorNameString")?.ToString()?.Trim());
        });
        Line(".NET", RuntimeInformation.FrameworkDescription);
        Line("CPU cores", Environment.ProcessorCount);
        Try("Memory", () => Line("Memory", $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024 * 1024.0):0.0} GB"));
        Try("Screen", () =>
        {
            var s = Screen.PrimaryScreen!;
            using var g = Graphics.FromHwnd(IntPtr.Zero);
            Line("Screen", $"{s.Bounds.Width}×{s.Bounds.Height}, work area {s.WorkingArea.Width}×{s.WorkingArea.Height}, {g.DpiX / 96f:P0} scale");
        });

        Section("Cameras");
        foreach (var (name, value) in cameras) Line(name, Redactor.Text(value));

        Section("Graphics");
        Try("Adapters", () =>
        {
            using var factory = Vortice.DXGI.DXGI.CreateDXGIFactory1<Vortice.DXGI.IDXGIFactory1>();
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
                using (adapter)
                {
                    var d = adapter.Description1;
                    Line($"Adapter {i}", $"{d.Description} ({d.DedicatedVideoMemory / (1024 * 1024)} MB, {d.Flags})");
                }
        });

        Section("AI");
        Line("Model", app.ModelPath is { } m ? Redactor.Text(m) : "not downloaded");
        Try("Runtime", () =>
        {
            Line("ONNX Runtime", OrtEnv.Instance().GetVersionString());
            foreach (var d in OrtEnv.Instance().GetEpDevices())
                Line("Device", $"{d.EpName} on {d.HardwareDevice.Type} ({d.HardwareDevice.Vendor})");
        });

        Section("Virtual camera");
        Try("Driver", () => Line("Driver installed", VirtualCameraDriver.IsInstalled()));
        Line("Driver bundled", VirtualCameraDriver.IsBundled);
        Line("Camera", app.VirtualCameraName);
        Line("On", app.VirtualCameraOn);
        Line("Standby", app.VirtualCameraOnStandby);
        Line("In use", app.VirtualCameraInUse);
        Line("Used by", app.VirtualCameraUser);
        Line("Away", app.Away);

        Section("Pipeline");
        Line("ffmpeg", app.FfmpegPath is { } f ? Redactor.Text(f) : "not found");
        Line("Status", app.LastStatus is { } st ? Redactor.Text(st.ToString()) : "not running");
        Line("Update", Updater.Shared.Available is { } u ? $"{u.Tag} available" : Updater.Shared.LastError ?? "none found");

        Section("Settings (passwords, keys and sign-in names removed)");
        Try("Settings", () => sb.AppendLine(Redactor.Json(SettingsStore.ToJson(app.Settings))));

        Section("Recent log");
        Try("Log", () =>
        {
            var file = app.Log.CurrentFile;
            if (!File.Exists(file)) { sb.AppendLine("(empty)"); return; }
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var lines = new StreamReader(s).ReadToEnd().Split('\n');
            foreach (var l in lines.TakeLast(400)) sb.AppendLine(Redactor.Text(l.TrimEnd('\r')));
        });
        return sb.ToString();
    }

    /// <summary>Copies a report to the clipboard and saves it next to the logs. Returns the file.</summary>
    public static string CopyAndSave(string text)
    {
        var file = Path.Combine(AppPaths.LocalSub("logs"), $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        try { Clipboard.SetText(text); } catch { /* clipboard busy; the file is there */ }
        return file;
    }
}
