using System.Diagnostics;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Updates;
using LiveBackdrop.Host;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.Platform;

/// <summary>
/// Checks for, downloads and starts installing new versions. The install itself
/// is done by the new copy, run from its download folder with
/// <c>--apply-update &lt;app folder&gt; &lt;old pid&gt;</c> (see <see cref="ApplyAndRestart"/>).
/// </summary>
public sealed class Updater
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly AppController _app;
    private bool _checking;

    public Updater(AppController app) => _app = app;

    /// <summary>The app's one updater (made at start-up).</summary>
    public static Updater Shared { get; set; } = null!;

    public static Version Current => typeof(Updater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);
    public static string StagingRoot => AppPaths.LocalSub("updates");

    /// <summary>The newer version found by the last check, if any.</summary>
    public UpdateInfo? Available { get; private set; }
    public string? LastError { get; private set; }
    public event Action? Changed;
    /// <summary>How to quit cleanly once the new copy has started (set by the tray).</summary>
    public Action? Exit { get; set; }

    /// <summary>Checks if it's on and a day has passed (or <paramref name="force"/>). Never throws.</summary>
    public async Task<UpdateInfo?> CheckAsync(bool force = false)
    {
        var s = _app.Settings;
        if (_checking) return Available;
        if (!force && (!s.CheckForUpdates || s.LastUpdateCheckUtc is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(24))) return Available;
        _checking = true;
        try
        {
            Available = await new UpdateChecker(Http, Current, _app.Log).CheckAsync();
            LastError = null;
            s.LastUpdateCheckUtc = DateTime.UtcNow;
            _app.SaveNow();
            if (Available is not null) _app.Log.Info($"Update available: {Available.Tag}");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _app.Log.Warn("Update check failed: " + ex.Message);
        }
        finally { _checking = false; }
        Changed?.Invoke();
        return Available;
    }

    /// <summary>Whether to bring it up unasked: only once per version.</summary>
    public bool ShouldOffer => Available is { } u && u.Version.ToString(3) != _app.Settings.OfferedUpdateVersion;

    public void MarkOffered()
    {
        if (Available is null) return;
        _app.Settings.OfferedUpdateVersion = Available.Version.ToString(3);
        _app.SaveNow();
    }

    /// <summary>
    /// Asks, downloads with a progress window, then starts the new copy and calls
    /// <paramref name="exit"/>. Where the app's folder can't be written, opens the release page instead.
    /// </summary>
    public async Task InstallAsync(IWin32Window? owner)
    {
        if (_installing) return; // already asking or downloading
        _installing = true;
        try { await InstallOnceAsync(owner); }
        finally { _installing = false; }
    }

    private bool _installing;

    /// <summary>
    /// Asks in front of everything. Started from the tray there may be no window of ours in front, and then
    /// the question would open behind the others while our windows wait for its answer.
    /// </summary>
    private static DialogResult Ask(IWin32Window? owner, string text, MessageBoxIcon icon)
    {
        using var front = new Form { TopMost = true, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.CenterScreen, Size = new Size(1, 1), Opacity = 0 };
        if (owner is null) { front.Show(); front.Activate(); }
        return MessageBox.Show(owner ?? front, text, "LiveBackdrop update", MessageBoxButtons.YesNo, icon);
    }

    private async Task InstallOnceAsync(IWin32Window? owner)
    {
        var exit = Exit ?? (() => Application.Exit());
        if (Available is not { } u) return;
        var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        if (!UpdateInstaller.CanWrite(appDir))
        {
            if (Ask(owner, $"LiveBackdrop {u.Version.ToString(3)} is available, but this copy is in a folder it can't change ({appDir}).\n\nOpen the download page?", MessageBoxIcon.Information) == DialogResult.Yes)
                Open(u.PageUrl);
            return;
        }
        string warn = _app.VirtualCameraInUse == true ? "\n\nAn app is using the camera right now: it will see the placeholder for a few seconds while LiveBackdrop restarts." : "";
        if (Ask(owner, $"Update LiveBackdrop from {Current.ToString(3)} to {u.Version.ToString(3)}?\n\nIt downloads the new version from GitHub, checks it, and restarts.{warn}", MessageBoxIcon.Question) != DialogResult.Yes) return;

        using var progress = new Form
        {
            Text = "Updating LiveBackdrop", FormBorderStyle = FormBorderStyle.FixedDialog, ControlBox = false,
            StartPosition = FormStartPosition.CenterScreen, ClientSize = new Size(360, 70), ShowInTaskbar = true, TopMost = true,
        };
        var bar = new ProgressBar { Left = 12, Top = 30, Width = 336, Height = 20, Maximum = 1000 };
        progress.Controls.Add(new Label { Left = 12, Top = 8, AutoSize = true, Text = $"Downloading {u.Tag}…" });
        progress.Controls.Add(bar);
        progress.Show(owner);
        string folder;
        try
        {
            folder = await new UpdateChecker(Http, Current, _app.Log).DownloadAsync(u, StagingRoot,
                new Progress<double>(p => bar.Value = Math.Clamp((int)(p * 1000), 0, 1000)));
        }
        catch (Exception ex)
        {
            progress.Close();
            _app.Log.Error("Update download failed: " + ex);
            if (Ask(owner, "The update couldn't be downloaded: " + ex.Message + "\n\nOpen the download page instead?", MessageBoxIcon.Warning) == DialogResult.Yes) Open(u.PageUrl);
            return;
        }
        progress.Close();

        var psi = new ProcessStartInfo(Path.Combine(folder, "LiveBackdrop.exe")) { UseShellExecute = false, WorkingDirectory = folder };
        psi.ArgumentList.Add("--apply-update");
        psi.ArgumentList.Add(appDir);
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        Process.Start(psi);
        _app.Log.Info($"Restarting into {u.Tag}.");
        exit();
    }

    /// <summary>
    /// Run by the downloaded copy: waits for the old one to exit, copies itself
    /// over the app folder and starts it. Shows an error rather than leaving nothing running.
    /// </summary>
    public static void ApplyAndRestart(string appDir, int oldPid, ILogger log)
    {
        try
        {
            try { using var old = Process.GetProcessById(oldPid); old.WaitForExit(60_000); }
            catch (ArgumentException) { /* already gone */ }
            Thread.Sleep(500); // let it release its files
            int aside = UpdateInstaller.Apply(AppContext.BaseDirectory, appDir, log);
            log.Info($"Update installed into {appDir} ({aside} file(s) in use were moved aside).");
            UpdateInstalledVersion(appDir, log);
        }
        catch (Exception ex)
        {
            log.Error("Update install failed: " + ex);
            MessageBox.Show("The update couldn't be installed: " + ex.Message + "\n\nLiveBackdrop will start the version you had.", "LiveBackdrop update",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        var exe = Path.Combine(appDir, "LiveBackdrop.exe");
        Process.Start(new ProcessStartInfo(exe, "--updated") { UseShellExecute = false, WorkingDirectory = appDir });
    }

    /// <summary>When the installer put the app here, keeps the version Windows lists under Installed apps right.</summary>
    private static void UpdateInstalledVersion(string appDir, ILogger log)
    {
        try
        {
            // The installer's AppId (installer/LiveBackdrop.iss) followed by Inno Setup's "_is1".
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\LiveBackdrop_is1", writable: true);
            if (k?.GetValue("InstallLocation") is string at && string.Equals(at.TrimEnd('\\'), appDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                k.SetValue("DisplayVersion", Current.ToString(3));
        }
        catch (Exception ex) { log.Warn("Couldn't update the version in Installed apps: " + ex.Message); }
    }

    /// <summary>At a normal start: remove what earlier updates left behind.</summary>
    public static void CleanUpAfterUpdate(ILogger log)
    {
        UpdateInstaller.CleanUp(AppContext.BaseDirectory, log);
        try { if (Directory.Exists(StagingRoot)) Directory.Delete(StagingRoot, true); }
        catch { /* the new copy may still be exiting; next time */ }
    }

    private static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
