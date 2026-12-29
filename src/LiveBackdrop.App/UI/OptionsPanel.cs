using System.Diagnostics;
using LiveBackdrop.App.Platform;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>
/// The Settings window's pages: General, Camera, Accounts and Advanced, each a column of cards as in
/// Windows Settings. Engine changes apply by themselves, shortly after the last change (they restart the pipeline).
/// </summary>
public sealed class OptionsPanel : IDisposable
{
    private static readonly (string Text, int W, int H)[] Resolutions = { ("640 × 360", 640, 360), ("1280 × 720 (HD)", 1280, 720), ("1920 × 1080 (Full HD)", 1920, 1080) };
    private static readonly int[] FrameRates = { 15, 24, 30 };
    private static readonly (string Text, int Width)[] Qualities = { ("Fast", 256), ("Balanced", 384), ("High", 512), ("Best (needs a GPU)", 768) };

    private readonly AppController _app;
    private readonly ComboBox _resolution = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly ComboBox _fps = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    private readonly ComboBox _quality = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly CheckBox _gpu = new() { Text = "Use the GPU for the cut-out and effects", AutoSize = true };
    private readonly CheckBox _focus = new() { Text = "Run the AI only around you (faster)", AutoSize = true };
    private readonly CheckBox _npu = new() { Text = "Use the NPU if this PC has one (saves battery)", AutoSize = true };
    private readonly CheckBox _still = new() { Text = "Skip the AI while nothing moves (faster)", AutoSize = true };
    private readonly TextBox _ffmpeg = new() { Width = 260, PlaceholderText = "Auto-detect" };
    private readonly Label _driverStatus = new() { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(0, 2, 0, 4) };
    private readonly Button _driverInstall = new() { AutoSize = true };
    private readonly Button _driverRemove = new() { Text = "Remove", AutoSize = true };
    private Button? _wyzeForget;
    private readonly Label _wyzeStatus = new() { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(0, 2, 0, 4) };
    private readonly CheckBox _startup = new() { Text = "Start with Windows", AutoSize = true };
    private readonly CheckBox _minimized = new() { Text = "Start minimised to the tray", AutoSize = true };
    private readonly CheckBox _autoCam = new() { Text = "Turn the camera on at launch", AutoSize = true };
    private readonly CheckBox _onDemand = new() { Text = "Only work while an app is showing the camera (saves power)", AutoSize = true };
    private readonly CheckBox _hotkeys = new() { Text = "Keyboard shortcuts everywhere (Ctrl+Alt+0…9, R, B)", AutoSize = true };
    private readonly CheckBox _checkUpdates = new() { Text = "Check for new versions once a day", AutoSize = true };
    private readonly Label _updateStatus = new() { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(0, 2, 0, 4) };
    private readonly Button _updateButton = new() { AutoSize = true };
    private readonly NumericUpDown _stall = new() { Minimum = 2, Maximum = 120, Width = 60 };
    private bool _loading;
    private readonly System.Windows.Forms.Timer _engineTimer = new() { Interval = 400 };
    private readonly Label _engineNote = Ui.Hint("");
    private readonly Label _ffmpegFound = Ui.Hint("");

    /// <summary>Raised when hotkey enablement changes, so the tray can re-register.</summary>
    public static event Action? HotkeysToggled;

    /// <summary>The pages. The main window adds its own cards to <see cref="Camera"/> (the empty room, backgrounds, daylight).</summary>
    public FlowLayoutPanel General { get; } = Page();
    public FlowLayoutPanel Camera { get; } = Page();
    public FlowLayoutPanel Accounts { get; } = Page();
    public FlowLayoutPanel Advanced { get; } = Page();

    /// <summary>The window the pages are shown in, for the questions they ask.</summary>
    public IWin32Window? Owner { get; set; }

    private static FlowLayoutPanel Page() => new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Margin = new Padding(0), Padding = new Padding(0), BackColor = Fluent.Content,
    };

    public OptionsPanel(AppController app)
    {
        _app = app;

        _driverInstall.Click += async (_, _) => await DriverAsync(install: true);
        _driverRemove.Click += async (_, _) =>
        {
            if (MessageBox.Show(Owner, "Remove the LiveBackdrop Camera from Windows? Meeting apps will no longer see it.", "LiveBackdrop",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await DriverAsync(install: false);
        };

        var browse = new Button { Text = "Browse…", AutoSize = true, AccessibleName = "Choose ffmpeg" };
        browse.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "ffmpeg.exe|ffmpeg.exe|Programs|*.exe" };
            if (dlg.ShowDialog(Owner) == DialogResult.OK) { _ffmpeg.Text = dlg.FileName; EngineChanged(); }
        };

        var forget = _wyzeForget = new Button { Text = "Forget Wyze account", AutoSize = true };
        forget.Click += (_, _) =>
        {
            if (_app.Settings.Wyze is null) return;
            if (MessageBox.Show(Owner, "Sign out of Wyze on this PC? Your Wyze cameras stay in the list, but their addresses won't be refreshed until you sign in again.",
                    "Forget Wyze account", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            _app.Settings.Wyze = null;
            _app.WyzeAccountChanged();
            _app.SaveNow();
            UpdateStatusLabels();
        };

        _checkUpdates.CheckedChanged += (_, _) => Save(s => s.CheckForUpdates = _checkUpdates.Checked);
        _updateButton.Click += async (_, _) =>
        {
            if (Updater.Shared.Available is not null) { await Updater.Shared.InstallAsync((Owner as Control)?.FindForm()); return; }
            _updateButton.Enabled = false;
            _updateStatus.Text = "Checking…";
            await Updater.Shared.CheckAsync(force: true);
            _updateButton.Enabled = true;
            UpdateUpdateStatus();
        };
        Updater.Shared.Changed += UpdateUpdateStatus;
        UpdateUpdateStatus();

        var setup = new LinkLabel { Text = "Run the setup again", AutoSize = true };
        setup.LinkClicked += (_, _) => { using var w = new SetupWizardForm(_app); w.ShowDialog(Owner); LoadFromSettings(); };
        var logs = new LinkLabel { Text = "Open log folder", AutoSize = true };
        logs.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_app.Log.CurrentFile}\"") { UseShellExecute = true });
        var help = new Button { Text = "Request help…", AutoSize = true };
        help.Click += (_, _) => { using var f = new RequestHelpForm(_app); f.ShowDialog(Owner); };
        var diag = new LinkLabel { Text = "Copy diagnostics (for a bug report)", AutoSize = true };
        diag.LinkClicked += async (_, _) =>
        {
            try
            {
                var file = DiagnosticsReport.CopyAndSave(await DiagnosticsReport.BuildAsync(_app));
                if (MessageBox.Show(Owner, "A report is on the clipboard and saved as\n" + file + "\n\nPaste it into a GitHub issue or an email. Passwords, keys, "
                        + "sign-in names and stream credentials are removed, but please look it over first.\n\nShow the file?",
                        "Diagnostics", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(Owner, "The report couldn't be made: " + ex.Message, "Diagnostics", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };

        // ---- General ----
        General.Controls.Add(Card.Group(null, null, _startup, _minimized, _autoCam, _hotkeys));
        General.Controls.Add(Card.Group("LiveBackdrop Camera", "Running only while an app watches saves power: LiveBackdrop rests between meetings.",
            _driverStatus, Ui.Row(_driverInstall, _driverRemove), _onDemand, Ui.Labeled("Output", _resolution, _fps)));
        General.Controls.Add(Card.Group("Updates", "Asks GitHub for the latest release; nothing about you or your cameras is sent.",
            _checkUpdates, _updateStatus, Ui.Row(_updateButton)));
        General.Controls.Add(Card.Group("Help", $"LiveBackdrop {Application.ProductVersion}. All video processing happens on this PC; nothing is sent to the cloud.",
            Ui.Row(help), setup, logs, diag));

        // ---- Camera: how you're found in the picture (the main window adds the empty room and backgrounds) ----
        Camera.Controls.Add(Card.Group("Finding you in the picture", null,
            Ui.Labeled("Quality", _quality), _gpu, _npu, _focus, _still, _engineNote));

        // ---- Accounts ----
        Accounts.Controls.Add(Card.Group("Wyze", "LiveBackdrop signs in only to find your cameras and refresh their addresses. Video stays on your network.",
            _wyzeStatus, Ui.Row(forget)));

        // ---- Advanced ----
        Advanced.Controls.Add(Card.Group("Reconnecting", null,
            Ui.Row(new Label { Text = "Reconnect a background after", AutoSize = true, Margin = new Padding(0, 6, 4, 0) }, _stall,
                new Label { Text = "seconds without a picture", AutoSize = true, Margin = new Padding(4, 6, 0, 0) })));
        Advanced.Controls.Add(Card.Group("Video tool (ffmpeg)", "Opens network cameras, streams and video files. LiveBackdrop includes it; choose another copy only if you need to.",
            Ui.Row(_ffmpeg, browse), _ffmpegFound));

        foreach (var (t, _, _) in Resolutions) _resolution.Items.Add(t);
        foreach (var f in FrameRates) _fps.Items.Add($"{f} fps");
        foreach (var (t, _) in Qualities) _quality.Items.Add(t);

        _minimized.CheckedChanged += (_, _) => Save(s => s.StartMinimized = _minimized.Checked);
        _autoCam.CheckedChanged += (_, _) => Save(s => s.StartVirtualCameraOnLaunch = _autoCam.Checked);
        _onDemand.CheckedChanged += (_, _) => Save(s => s.CameraOnDemand = _onDemand.Checked);
        _hotkeys.CheckedChanged += (_, _) => { Save(s => s.EnableHotkeys = _hotkeys.Checked); if (!_loading) HotkeysToggled?.Invoke(); };
        _stall.ValueChanged += (_, _) => Save(s => s.StallTimeoutSeconds = (int)_stall.Value);
        foreach (var box in new[] { _resolution, _fps, _quality }) box.SelectedIndexChanged += (_, _) => EngineChanged();
        foreach (var check in new[] { _gpu, _focus, _npu, _still }) check.CheckedChanged += (_, _) => EngineChanged();
        _ffmpeg.Leave += (_, _) => { if (NullIfEmpty(_ffmpeg.Text) != _app.Settings.FfmpegPath) EngineChanged(); };
        _engineTimer.Tick += (_, _) => { _engineTimer.Stop(); ApplyEngine(); };
        _resolution.AccessibleName = "Output size";
        _fps.AccessibleName = "Frame rate";
        _quality.AccessibleName = "Cut-out quality";
        _ffmpeg.AccessibleName = "ffmpeg location";
        _stall.AccessibleName = "Seconds without a picture before reconnecting";
        _startup.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            try { StartupManager.SetEnabled(_startup.Checked); Save(s => s.RunAtStartup = _startup.Checked); }
            catch (Exception ex) { MessageBox.Show(Owner, "Windows didn't allow it: " + ex.Message, "Start with Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
    }

    private void UpdateUpdateStatus()
    {
        var u = Updater.Shared;
        var last = _app.Settings.LastUpdateCheckUtc;
        _updateStatus.Text = u.Available is { } a ? $"Version {a.Version.ToString(3)} is available (you have {Platform.Updater.Current.ToString(3)})."
            : u.LastError is { } e ? "Couldn't check: " + e
            : last is { } t ? $"Up to date (version {Platform.Updater.Current.ToString(3)}, checked {t.ToLocalTime():g})."
            : $"Version {Platform.Updater.Current.ToString(3)}.";
        _updateButton.Text = u.Available is { } b ? $"Update to {b.Version.ToString(3)}…" : "Check now";
    }

    public void LoadFromSettings()
    {
        _loading = true;
        try
        {
            var s = _app.Settings;
            _resolution.SelectedIndex = Math.Max(0, Array.FindIndex(Resolutions, r => r.W == s.OutputWidth && r.H == s.OutputHeight));
            if (Array.FindIndex(Resolutions, r => r.W == s.OutputWidth) < 0) _resolution.SelectedIndex = 1;
            _fps.SelectedIndex = Math.Max(0, Array.IndexOf(FrameRates, s.OutputFps));
            int q = Array.FindIndex(Qualities, x => x.Width == s.SegmentationWidth);
            _quality.SelectedIndex = q < 0 ? 2 : q;
            _gpu.Checked = s.UseGpu;
            _focus.Checked = s.FocusOnPerson;
            _npu.Checked = s.PreferNpu;
            _still.Checked = s.SkipStillFrames;
            _ffmpeg.Text = s.FfmpegPath ?? "";
            _startup.Checked = SafeIsStartupEnabled(s.RunAtStartup);
            _minimized.Checked = s.StartMinimized;
            _autoCam.Checked = s.StartVirtualCameraOnLaunch;
            _onDemand.Checked = s.CameraOnDemand;
            _hotkeys.Checked = s.EnableHotkeys;
            _checkUpdates.Checked = s.CheckForUpdates;
            _stall.Value = Math.Clamp(s.StallTimeoutSeconds, 2, 120);
        }
        finally { _loading = false; }
        UpdateStatusLabels();
    }

    private void UpdateStatusLabels()
    {
        bool installed = VirtualCameraDriver.IsInstalled();
        bool repair = installed && VirtualCameraDriver.NeedsRepair();
        _driverStatus.Text = installed
            ? (repair ? "Installed from a different folder — click Repair to use this copy." : "\"LiveBackdrop Camera\" is installed. Choose it as the camera in Zoom, Teams, Meet…")
            : VirtualCameraDriver.IsObsInstalled()
                ? "Using OBS's virtual camera for now. Install LiveBackdrop's own camera to appear as \"LiveBackdrop Camera\"."
                : "Not installed. Installing needs a one-time administrator approval.";
        _driverInstall.Text = installed ? (repair ? "Repair" : "Reinstall") : "Install camera";
        _driverRemove.Visible = installed;

        _wyzeStatus.Text = _app.Settings.Wyze is { IsComplete: true } w
            ? $"Wyze: signed in as {w.Email}. Camera addresses are refreshed automatically when LiveBackdrop starts."
            : "No accounts. Adding a Wyze camera asks you to sign in to Wyze.";
        if (_wyzeForget is not null) _wyzeForget.Visible = _app.Settings.Wyze is not null;
        _ffmpegFound.Text = _app.FfmpegPath is null ? "Not found. Network cameras and video files need it; cameras on this PC don't." : "Using " + _app.FfmpegPath;
    }

    private async Task DriverAsync(bool install)
    {
        _driverInstall.Enabled = _driverRemove.Enabled = false;
        try
        {
            var err = install ? await _app.InstallCameraDriverAsync() : await _app.UninstallCameraDriverAsync();
            if (err is not null) MessageBox.Show(Owner, err, "LiveBackdrop Camera", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _driverInstall.Enabled = _driverRemove.Enabled = true;
            UpdateStatusLabels();
        }
    }

    private static bool SafeIsStartupEnabled(bool fallback)
    {
        try { return StartupManager.IsEnabled(); } catch { return fallback; }
    }

    private void EngineChanged()
    {
        if (_loading) return;
        _engineTimer.Stop();
        _engineTimer.Start();
    }

    private void ApplyEngine()
    {
        var s = _app.Settings;
        var r = Resolutions[Math.Max(0, _resolution.SelectedIndex)];
        s.OutputWidth = r.W;
        s.OutputHeight = r.H;
        s.OutputFps = FrameRates[Math.Max(0, _fps.SelectedIndex)];
        s.SegmentationWidth = Qualities[Math.Max(0, _quality.SelectedIndex)].Width;
        s.UseGpu = _gpu.Checked;
        s.FocusOnPerson = _focus.Checked;
        s.PreferNpu = _npu.Checked;
        s.SkipStillFrames = _still.Checked;
        var ffmpeg = NullIfEmpty(_ffmpeg.Text);
        bool badFfmpeg = ffmpeg is not null && !File.Exists(ffmpeg);
        if (!badFfmpeg) s.FfmpegPath = ffmpeg;
        s.Normalize();
        _app.SaveNow();
        _app.RefreshFfmpeg();
        _app.RebuildPipeline();
        UpdateStatusLabels();
        if (badFfmpeg) _ffmpegFound.Text = "There's no file at that location, so LiveBackdrop kept using the one it had. Choose ffmpeg again, or clear the box to find it automatically.";
        _engineNote.Text = $"Applied at {DateTime.Now:HH:mm:ss}. The video restarts for a moment when these change.";
    }

    private void Save(Action<AppSettings> change)
    {
        if (_loading) return;
        change(_app.Settings);
        _app.SaveNow();
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public void Dispose()
    {
        _engineTimer.Dispose();
        Updater.Shared.Changed -= UpdateUpdateStatus;
    }
}
