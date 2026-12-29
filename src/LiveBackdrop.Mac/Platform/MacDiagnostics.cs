using System.Runtime.InteropServices;
using System.Text;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Host;
using LiveBackdrop.Mac.Native;

namespace LiveBackdrop.Mac.Platform;

/// <summary>The Mac's "copy diagnostics": versions, camera and AI state, status, settings and the recent log, redacted.</summary>
public static class MacDiagnostics
{
    public static string Build(AppController app)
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
        Line("Version", MacUpdater.Current.ToString(3));
        Line("macOS", RuntimeInformation.OSDescription + " " + RuntimeInformation.OSArchitecture);
        Line(".NET", RuntimeInformation.FrameworkDescription);
        Line("CPU cores", Environment.ProcessorCount);
        Try("Memory", () => Line("Memory", $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024 * 1024.0):0.0} GB"));
        Line("Native layer", MacNative.Available ? "loaded" : "missing");

        Section("Cameras");
        Line("Camera access", MacCameras.AccessDenied ? "denied" : "allowed or not asked yet");
        Try("Cameras on this Mac", () => Line("Cameras on this Mac", string.Join(", ", MacCameras.List().Select(c => c.Name)) is { Length: > 0 } names ? Redactor.Text(names) : "none"));

        Section("AI");
        Line("Person finder", MacPlatform.UsesVision(app.Settings) ? $"macOS Vision (quality {app.Settings.BuiltInQuality})" : "model");
        Line("Model", app.ModelPath is { } m ? Redactor.Text(m) : "not downloaded");

        Section("Virtual camera");
        Line("Camera", app.VirtualCameraName);
        Line("Installed", !app.VirtualCameraNeedsDriver);
        Line("Waiting for approval", MacVirtualCamera.WaitingForApproval);
        Line("On", app.VirtualCameraOn);
        Line("Standby", app.VirtualCameraOnStandby);
        Line("In use", app.VirtualCameraInUse);
        Line("Away", app.Away);

        Section("Pipeline");
        Line("ffmpeg", app.FfmpegPath is { } f ? Redactor.Text(f) : "not found");
        Line("Wyze support", app.HasWyzeSupport);
        Line("Wyze Gwell support", app.HasGwellSupport);
        Line("Status", app.LastStatus is { } st ? Redactor.Text(st.ToString()) : "not running");
        Line("Update", MacUpdater.Shared.Available is { } u ? $"{u.Tag} available" : MacUpdater.Shared.LastError ?? "none found");

        Section("Settings (passwords, keys and sign-in names removed)");
        Try("Settings", () => sb.AppendLine(Redactor.Json(SettingsStore.ToJson(app.Settings))));

        Section("Recent log");
        Try("Log", () =>
        {
            var file = app.Log.CurrentFile;
            if (!File.Exists(file)) { sb.AppendLine("(empty)"); return; }
            using var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            foreach (var l in new StreamReader(s).ReadToEnd().Split('\n').TakeLast(400)) sb.AppendLine(Redactor.Text(l.TrimEnd('\r')));
        });
        return sb.ToString();
    }

    /// <summary>Saves the report next to the logs and returns its text and file.</summary>
    public static (string Text, string File) Save(AppController app)
    {
        var text = Build(app);
        var file = Path.Combine(AppPaths.LocalSub("logs"), $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return (text, file);
    }
}
