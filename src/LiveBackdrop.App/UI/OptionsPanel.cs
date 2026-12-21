using System.Diagnostics;
using LiveBackdrop.App.Platform;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>Less frequently changed settings. Engine changes apply with "Apply" (they restart the pipeline).</summary>
public sealed class OptionsPanel : UserControl
{
    private static readonly (string Text, int W, int H)[] Resolutions = { ("640 × 360", 640, 360), ("1280 × 720 (HD)", 1280, 720), ("1920 × 1080 (Full HD)", 1920, 1080) };
    private static readonly int[] FrameRates = { 15, 24, 30 };
    private static readonly (string Text, int Width)[] Qualities = { ("Fast", 256), ("Balanced", 384), ("High", 512), ("Best (needs a GPU)", 768) };

    private readonly AppController _app;
    private readonly ComboBox _resolution = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly ComboBox _fps = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 80 };
    private readonly ComboBox _quality = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    private readonly CheckBox _gpu = new() { Text = "Use the GPU for background removal and effects", AutoSize = true };
    private readonly CheckBox _focus = new() { Text = "Run the AI only around you (faster)", AutoSize = true };
    private readonly CheckBox _npu = new() { Text = "Use the NPU if this PC has one (saves battery)", AutoSize = true };
    private readonly CheckBox _still = new() { Text = "Skip the AI while nothing moves (faster)", AutoSize = true };
    private readonly TextBox _ffmpeg = new() { Width = 230, PlaceholderText = "Auto-detect" };
    private readonly Label _driverStatus = new() { AutoSize = true, MaximumSize = new Size(330, 0), Margin = new Padding(0, 2, 0, 4) };
    private readonly Button _driverInstall = new() { AutoSize = true };
    private readonly Button _driverRemove = new() { Text = "Remove", AutoSize = true };
    private readonly Label _wyzeStatus = new() { AutoSize = true, MaximumSize = new Size(330, 0), Margin = new Padding(0, 2, 0, 4) };
    private readonly CheckBox _startup = new() { Text = "Start with Windows", AutoSize = true };
    private readonly CheckBox _minimized = new() { Text = "Start minimised to the tray", AutoSize = true };
    private readonly CheckBox _autoCam = new() { Text = "Turn the virtual camera on at launch", AutoSize = true };
    private readonly CheckBox _onDemand = new() { Text = "Only work while an app is showing the camera (saves power)", AutoSize = true };
    private readonly CheckBox _hotkeys = new() { Text = "Global hotkeys (Ctrl+Alt+0…9, R, B)", AutoSize = true };
    private readonly CheckBox _checkUpdates = new() { Text = "Check for new versions once a day", AutoSize = true };
    private readonly Label _updateStatus = new() { AutoSize = true, MaximumSize = new Size(330, 0), Margin = new Padding(0, 2, 0, 4) };
    private readonly Button _updateButton = new() { AutoSize = true };
    private readonly NumericUpDown _stall = new() { Minimum = 2, Maximum = 120, Width = 60 };
    private bool _loading;

    /// <summary>Raised when hotkey enablement changes, so the tray can re-register.</summary>
    public static event Action? HotkeysToggled;

    public OptionsPanel(AppController app)
    {
        _app = app;
        var col = Ui.Column();

        col.Controls.Add(Ui.Caption("Virtual camera"));
        col.Controls.Add(_driverStatus);
        col.Controls.Add(Ui.Row(_driverInstall, _driverRemove));
        _driverInstall.Click += async (_, _) => await DriverAsync(install: true);
        _driverRemove.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, "Remove the LiveBackdrop Camera from Windows? Meeting apps will no longer see it.", "LiveBackdrop",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await DriverAsync(install: false);
        };
        col.Controls.Add(Ui.Caption("Output size"));
        col.Controls.Add(Ui.Row(_resolution, _fps));
        col.Controls.Add(Ui.Caption("Background removal quality"));
        col.Controls.Add(_quality);
        col.Controls.Add(_gpu);
        col.Controls.Add(_npu);
        col.Controls.Add(_focus);
        col.Controls.Add(_still);
        col.Controls.Add(Ui.Caption("Stream recovery"));
        col.Controls.Add(Ui.Row(new Label { Text = "Treat a stream as dead after", AutoSize = true, Margin = new Padding(0, 6, 4, 0) }, _stall,
            new Label { Text = "s without a frame", AutoSize = true, Margin = new Padding(4, 6, 0, 0) }));
        col.Controls.Add(Ui.Caption("ffmpeg"));
        var browse = new Button { Text = "…", Width = 30 };
        browse.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "ffmpeg.exe|ffmpeg.exe|Programs|*.exe" };
            if (dlg.ShowDialog(this) == DialogResult.OK) _ffmpeg.Text = dlg.FileName;
        };
        col.Controls.Add(Ui.Row(_ffmpeg, browse));
        col.Controls.Add(Ui.Hint(app.FfmpegPath is null ? "Not found." : "Using " + app.FfmpegPath));

        var apply = new Button { Text = "Apply engine settings", AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        apply.Click += (_, _) => ApplyEngine();
        col.Controls.Add(apply);

        col.Controls.Add(Ui.Caption("Wyze account"));
        col.Controls.Add(_wyzeStatus);
        var wyze = new Button { Text = "Wyze cameras…", AutoSize = true };
        wyze.Click += (_, _) => { using var d = new WyzeAccountForm(_app); d.ShowDialog(this); UpdateStatusLabels(); };
        var forget = new Button { Text = "Forget account", AutoSize = true };
        forget.Click += (_, _) => { _app.Settings.Wyze = null; _app.SaveNow(); UpdateStatusLabels(); };
        col.Controls.Add(Ui.Row(wyze, forget));

        col.Controls.Add(Ui.Caption("Behaviour"));
        col.Controls.AddRange(new Control[] { _startup, _minimized, _autoCam, _onDemand, _hotkeys });

        col.Controls.Add(Ui.Caption("Updates"));
        col.Controls.Add(_checkUpdates);
        col.Controls.Add(_updateStatus);
        col.Controls.Add(_updateButton);
        col.Controls.Add(Ui.Hint("Asks GitHub for the latest release; nothing about you or your cameras is sent."));
        _checkUpdates.CheckedChanged += (_, _) => Save(s => s.CheckForUpdates = _checkUpdates.Checked);
        _updateButton.Click += async (_, _) =>
        {
            if (Updater.Shared.Available is not null) { await Updater.Shared.InstallAsync(FindForm()); return; }
            _updateButton.Enabled = false;
            _updateStatus.Text = "Checking…";
            await Updater.Shared.CheckAsync(force: true);
            _updateButton.Enabled = true;
            UpdateUpdateStatus();
        };
        Updater.Shared.Changed += UpdateUpdateStatus;
        Disposed += (_, _) => Updater.Shared.Changed -= UpdateUpdateStatus;
        UpdateUpdateStatus();

        var setup = new LinkLabel { Text = "Run the setup again", AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        setup.LinkClicked += (_, _) => { using var w = new SetupWizardForm(_app); w.ShowDialog(FindForm()); LoadFromSettings(); };
        col.Controls.Add(setup);
        var logs = new LinkLabel { Text = "Open log folder", AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        logs.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_app.Log.CurrentFile}\"") { UseShellExecute = true });
        col.Controls.Add(logs);
        var diag = new LinkLabel { Text = "Copy diagnostics (for a bug report)", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
        diag.LinkClicked += (_, _) =>
        {
            try
            {
                var file = DiagnosticsReport.CopyAndSave(_app);
                if (MessageBox.Show(this, "A report is on the clipboard and saved as\n" + file + "\n\nPaste it into a GitHub issue or an email. Passwords, keys, "
                        + "sign-in names and stream credentials are removed, but please look it over first.\n\nShow the file?",
                        "Diagnostics", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Diagnostics", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        col.Controls.Add(diag);
        col.Controls.Add(Ui.Hint($"LiveBackdrop {Application.ProductVersion}. All video processing happens on this PC; nothing is sent to the cloud."));
        Controls.Add(col);

        foreach (var (t, _, _) in Resolutions) _resolution.Items.Add(t);
        foreach (var f in FrameRates) _fps.Items.Add($"{f} fps");
        foreach (var (t, _) in Qualities) _quality.Items.Add(t);

        _minimized.CheckedChanged += (_, _) => Save(s => s.StartMinimized = _minimized.Checked);
        _autoCam.CheckedChanged += (_, _) => Save(s => s.StartVirtualCameraOnLaunch = _autoCam.Checked);
        _onDemand.CheckedChanged += (_, _) => Save(s => s.CameraOnDemand = _onDemand.Checked);
        _hotkeys.CheckedChanged += (_, _) => { Save(s => s.EnableHotkeys = _hotkeys.Checked); if (!_loading) HotkeysToggled?.Invoke(); };
        _stall.ValueChanged += (_, _) => Save(s => s.StallTimeoutSeconds = (int)_stall.Value);
        _startup.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            try { StartupManager.SetEnabled(_startup.Checked); Save(s => s.RunAtStartup = _startup.Checked); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Start with Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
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
            ? $"Signed in as {w.Email}. Camera addresses are refreshed automatically when LiveBackdrop starts."
            : "Not signed in. Add Wyze cameras directly — no bridge or Docker needed.";
    }

    private async Task DriverAsync(bool install)
    {
        _driverInstall.Enabled = _driverRemove.Enabled = false;
        try
        {
            var err = install ? await _app.InstallCameraDriverAsync() : await _app.UninstallCameraDriverAsync();
            if (err is not null) MessageBox.Show(this, err, "LiveBackdrop Camera", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
        s.FfmpegPath = NullIfEmpty(_ffmpeg.Text);
        if (s.FfmpegPath is not null && !File.Exists(s.FfmpegPath))
        {
            MessageBox.Show(this, "That ffmpeg path doesn't exist.", "LiveBackdrop", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        s.Normalize();
        _app.SaveNow();
        _app.RefreshFfmpeg();
        _app.RebuildPipeline();
    }

    private void Save(Action<AppSettings> change)
    {
        if (_loading) return;
        change(_app.Settings);
        _app.SaveNow();
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
