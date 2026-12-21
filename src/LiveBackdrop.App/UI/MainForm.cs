using System.Diagnostics;
using LiveBackdrop.App.Platform;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Pipeline;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.App.UI;

/// <summary>
/// The main window: live preview on the left, controls on the right,
/// "Start Virtual Camera" at the bottom. Every control applies immediately.
/// </summary>
public sealed class MainForm : Form
{
    private readonly AppController _app;
    private readonly PreviewControl _preview = new() { Dock = DockStyle.Fill };
    private readonly ComboBox _foreground = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    private readonly ComboBox _background = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    private readonly LabeledSlider _blur = new("Background blur", 0, 100, "%");
    private readonly CheckBox _removal = new() { Text = "Background removal", AutoSize = true };
    private readonly CheckBox _recovery = new() { Text = "Automatic stream recovery", AutoSize = true };
    private readonly CheckBox _mirror = new() { Text = "Mirror my camera", AutoSize = true };
    private readonly LabeledSlider _smoothing = new("Edge smoothing", 0, 95);
    private readonly LabeledSlider _feather = new("Edge softness", 0, 10);
    private readonly CheckBox _usePlate = new() { Text = "Use it to help background removal", AutoSize = true };
    private readonly Label _plateStatus = new() { AutoSize = true, MaximumSize = new Size(330, 0), Margin = new Padding(0, 2, 0, 4) };
    private readonly Button _forgetPlate = new() { Text = "Forget", AutoSize = true };
    private readonly LabeledSlider _plateStrength = new("Trust the empty room", 0, 100, "%");
    private readonly LabeledSlider _plateTolerance = new("Tolerance", 0, 100);
    private CleanPlateState _plateState;
    private readonly LabeledSlider _bgBrightness = new("Brightness", -100, 100);
    private readonly LabeledSlider _bgContrast = new("Contrast", -100, 100);
    private readonly LabeledSlider _bgSaturation = new("Saturation", -100, 100);
    private readonly LabeledSlider _bgWarmth = new("Warmth", -100, 100);
    private readonly LabeledSlider _fgBrightness = new("My brightness", -100, 100);
    private readonly LabeledSlider _fgSaturation = new("My saturation", -100, 100);
    private readonly TextBox _fallback = new() { Width = 240, ReadOnly = true, PlaceholderText = "Built-in gradient" };
    private readonly Button _start = new() { Text = "Start Virtual Camera", Height = 44, Dock = DockStyle.Bottom, Font = new Font((SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont).FontFamily, 11f, FontStyle.Bold) };
    private readonly ToolStripStatusLabel _statusFg = new();
    private readonly ToolStripStatusLabel _statusBg = new();
    private readonly ToolStripStatusLabel _statusEngine = new() { Spring = true, TextAlign = ContentAlignment.MiddleRight };
    private readonly Panel _modelBanner = new() { Dock = DockStyle.Top, Height = 40, Visible = false, BackColor = Color.FromArgb(255, 244, 206), Padding = new Padding(8) };
    private readonly Label _modelText = new() { AutoSize = true, Text = "Background removal needs a one-time 15 MB AI model download (runs locally — no video leaves this PC).", Margin = new Padding(0, 6, 8, 0) };
    private readonly Button _modelButton = new() { Text = "Download", AutoSize = true };
    private readonly OptionsPanel _options;

    private bool _loading;

    public MainForm(AppController app)
    {
        _app = app;
        Text = "LiveBackdrop";
        Icon = AppIcons.Idle;
        MinimumSize = new Size(980, 640);
        Size = new Size(1180, 720);
        StartPosition = FormStartPosition.CenterScreen;

        // ---- Right-hand controls ---------------------------------------
        var main = Ui.Column();
        main.Controls.Add(Ui.Caption("Foreground camera"));
        main.Controls.Add(_foreground);
        main.Controls.Add(Ui.Caption("Live background"));
        main.Controls.Add(_background);
        var manage = new Button { Text = "Cameras…", AutoSize = true };
        manage.Click += (_, _) => ShowCameras();
        var wyze = new Button { Text = "Wyze…", AutoSize = true };
        wyze.Click += (_, _) => ShowWyze();
        var discover = new Button { Text = "Find IP cameras…", AutoSize = true };
        discover.Click += (_, _) => ShowDiscovery();
        main.Controls.Add(Ui.Row(manage, wyze, discover));
        main.Controls.Add(Ui.Hint("Tip: Ctrl+Alt+1…9 switches background during a meeting, Ctrl+Alt+0 shows the fallback image."));

        main.Controls.Add(Ui.Caption("Effects"));
        main.Controls.Add(_removal);
        main.Controls.Add(_blur);
        var capture = new Button { Text = "Capture empty room…", AutoSize = true };
        capture.Click += (_, _) => ShowCleanPlate();
        _forgetPlate.Click += (_, _) => { _app.ForgetCleanPlate(); UpdatePlateStatus(); };
        main.Controls.Add(Ui.Caption("Empty room"));
        main.Controls.Add(Ui.Hint("Photograph the room with nobody in it and LiveBackdrop knows exactly what to remove, like a green screen. Recapture if you move the camera."));
        main.Controls.Add(_plateStatus);
        main.Controls.Add(Ui.Row(capture, _forgetPlate));
        main.Controls.Add(_usePlate);
        main.Controls.Add(_mirror);
        main.Controls.Add(_recovery);

        main.Controls.Add(Ui.Caption("Fallback background"));
        main.Controls.Add(Ui.Hint("Shown if the live background stream drops, until it reconnects."));
        var browse = new Button { Text = "Choose…", AutoSize = true };
        browse.Click += (_, _) => ChooseFallback();
        var clear = new Button { Text = "Clear", AutoSize = true };
        clear.Click += (_, _) => { _app.SetFallbackImage(null); _fallback.Text = ""; };
        main.Controls.Add(Ui.Row(_fallback, browse, clear));

        var look = Ui.Column();
        look.Controls.Add(Ui.Caption("Background colour"));
        look.Controls.AddRange(new Control[] { _bgBrightness, _bgContrast, _bgSaturation, _bgWarmth });
        look.Controls.Add(Ui.Caption("Me"));
        look.Controls.AddRange(new Control[] { _fgBrightness, _fgSaturation });
        look.Controls.Add(Ui.Caption("Cut-out edges"));
        look.Controls.AddRange(new Control[] { _smoothing, _feather });
        look.Controls.Add(Ui.Caption("Empty-room matching"));
        look.Controls.Add(Ui.Hint("Trust: how much the empty-room picture may overrule the AI. Tolerance: raise it if bits of the room show through, lower it if parts of you disappear."));
        look.Controls.AddRange(new Control[] { _plateStrength, _plateTolerance });
        var reset = new Button { Text = "Reset look", AutoSize = true };
        reset.Click += (_, _) => ResetLook();
        look.Controls.Add(reset);

        _options = new OptionsPanel(app) { Dock = DockStyle.Fill };

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(new TabPage("Cameras & effects") { Controls = { main } });
        tabs.TabPages.Add(new TabPage("Look") { Controls = { look } });
        tabs.TabPages.Add(new TabPage("Options") { Controls = { _options } });

        var right = new Panel { Dock = DockStyle.Right, Width = 380, Padding = new Padding(6) };
        right.Controls.Add(tabs);
        right.Controls.Add(_start);

        _modelBanner.Controls.Add(Ui.Row(_modelText, _modelButton));
        _modelButton.Click += async (_, _) => await DownloadModelAsync();

        var status = new StatusStrip();
        status.Items.AddRange(new ToolStripItem[] { _statusFg, new ToolStripSeparator(), _statusBg, _statusEngine });

        var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        left.Controls.Add(_preview);

        Controls.Add(left);
        Controls.Add(right);
        Controls.Add(_modelBanner);
        Controls.Add(status);

        // ---- Wiring -----------------------------------------------------
        _foreground.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            Own(() => _app.SetForeground((_foreground.SelectedItem as Choice)?.Id));
            LoadFromSettings(); // the background list excludes the foreground camera
        };
        _background.SelectedIndexChanged += (_, _) => { if (!_loading) Own(() => _app.SetBackground((_background.SelectedItem as Choice)?.Id)); };
        _removal.CheckedChanged += (_, _) => Effects(s => s.BackgroundRemoval = _removal.Checked);
        _mirror.CheckedChanged += (_, _) => Effects(s => s.MirrorForeground = _mirror.Checked);
        _blur.ValueChanged += (_, _) => Effects(s => s.BackgroundBlurPercent = _blur.Value);
        _smoothing.ValueChanged += (_, _) => Effects(s => s.MaskSmoothing = _smoothing.Value);
        _feather.ValueChanged += (_, _) => Effects(s => s.MaskFeather = _feather.Value);
        _usePlate.CheckedChanged += (_, _) => Effects(s => s.UseCleanPlate = _usePlate.Checked);
        _plateStrength.ValueChanged += (_, _) => Effects(s => s.CleanPlateStrength = _plateStrength.Value);
        _plateTolerance.ValueChanged += (_, _) => Effects(s => s.CleanPlateTolerance = _plateTolerance.Value);
        foreach (var sl in new[] { _bgBrightness, _bgContrast, _bgSaturation, _bgWarmth })
            sl.ValueChanged += (_, _) => Effects(s => s.BackgroundColor = new ColorAdjustment(_bgBrightness.Value, _bgContrast.Value, _bgSaturation.Value, _bgWarmth.Value));
        foreach (var sl in new[] { _fgBrightness, _fgSaturation })
            sl.ValueChanged += (_, _) => Effects(s => s.ForegroundColor = s.ForegroundColor with { Brightness = _fgBrightness.Value, Saturation = _fgSaturation.Value });
        _recovery.CheckedChanged += (_, _) => { if (!_loading) Own(() => _app.SetAutomaticRecovery(_recovery.Checked)); };
        _start.Click += (_, _) => ToggleVirtualCamera();

        _app.FrameReady += _preview.Submit;
        _app.StatusChanged += ShowStatus;
        _app.SettingsChanged += OnExternalSettingsChange;
        _app.VirtualCameraChanged += _ => UpdateStartButton();

        LoadFromSettings();
        UpdateStartButton();
    }

    // ---- Lifetime: only run the pipeline for the preview while visible --

    private bool _previewHeld;

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && !_previewHeld) { _previewHeld = true; _app.AcquirePreview(); CheckPrerequisites(); }
        else if (!Visible && _previewHeld) { _previewHeld = false; _app.ReleasePreview(); _preview.Clear(); }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // Minimising stops the preview work (the virtual camera keeps running).
        if (WindowState == FormWindowState.Minimized && _previewHeld) { _previewHeld = false; _app.ReleasePreview(); }
        else if (WindowState != FormWindowState.Minimized && Visible && !_previewHeld) { _previewHeld = true; _app.AcquirePreview(); }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Closing the window keeps the app in the tray.
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _app.FrameReady -= _preview.Submit;
            _app.StatusChanged -= ShowStatus;
            _app.SettingsChanged -= OnExternalSettingsChange;
        }
        base.Dispose(disposing);
    }

    // ---- Settings <-> controls -----------------------------------------

    private sealed record Choice(string? Id, string Text)
    {
        public override string ToString() => Text;
    }

    private void LoadFromSettings()
    {
        _loading = true;
        try
        {
            var s = _app.Settings;
            Fill(_foreground, s.Cameras.Select(c => new Choice(c.Id, c.Name)), s.ForegroundCameraId, "(none)");
            Fill(_background,
                s.Cameras.Where(c => c.Id != s.ForegroundCameraId).Select(c => new Choice(c.Id, c.Name)),
                s.BackgroundCameraId, "None — fallback image only");
            _removal.Checked = s.BackgroundRemoval;
            _mirror.Checked = s.MirrorForeground;
            _recovery.Checked = s.AutomaticRecovery;
            _blur.Value = s.BackgroundBlurPercent;
            _smoothing.Value = s.MaskSmoothing;
            _feather.Value = s.MaskFeather;
            _usePlate.Checked = s.UseCleanPlate;
            _plateStrength.Value = s.CleanPlateStrength;
            _plateTolerance.Value = s.CleanPlateTolerance;
            UpdatePlateStatus();
            _bgBrightness.Value = s.BackgroundColor.Brightness;
            _bgContrast.Value = s.BackgroundColor.Contrast;
            _bgSaturation.Value = s.BackgroundColor.Saturation;
            _bgWarmth.Value = s.BackgroundColor.Warmth;
            _fgBrightness.Value = s.ForegroundColor.Brightness;
            _fgSaturation.Value = s.ForegroundColor.Saturation;
            _fallback.Text = s.FallbackImagePath ?? "";
            _options.LoadFromSettings();
        }
        finally { _loading = false; }
    }

    private static void Fill(ComboBox box, IEnumerable<Choice> items, string? selectedId, string noneText)
    {
        box.BeginUpdate();
        box.Items.Clear();
        box.Items.Add(new Choice(null, noneText));
        foreach (var i in items) box.Items.Add(i);
        box.SelectedItem = box.Items.Cast<Choice>().FirstOrDefault(c => c.Id == selectedId) ?? box.Items[0];
        box.EndUpdate();
    }

    private void Effects(Action<AppSettings> change)
    {
        if (_loading) return;
        change(_app.Settings);
        Own(_app.ApplyEffects);
    }

    private bool _ownChange;

    /// <summary>Runs a change made from this window, so the echo doesn't reload the controls mid-drag.</summary>
    private void Own(Action a)
    {
        _ownChange = true;
        try { a(); } finally { _ownChange = false; }
    }

    private void OnExternalSettingsChange()
    {
        // Tray menu / hotkeys change settings too; keep the controls in sync
        // without re-applying (LoadFromSettings guards with _loading).
        if (!_loading && !_ownChange && IsHandleCreated) LoadFromSettings();
    }

    private void ResetLook()
    {
        var s = _app.Settings;
        s.BackgroundColor = new();
        s.ForegroundColor = new();
        s.MaskSmoothing = new AppSettings().MaskSmoothing;
        s.MaskFeather = new AppSettings().MaskFeather;
        s.CleanPlateStrength = new AppSettings().CleanPlateStrength;
        s.CleanPlateTolerance = new AppSettings().CleanPlateTolerance;
        _app.ApplyEffects();
        LoadFromSettings();
    }

    private void ChooseFallback()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Choose a fallback background",
            Filter = "Images and videos|*.png;*.jpg;*.jpeg;*.bmp;*.webp;*.mp4;*.mov;*.mkv|All files|*.*",
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _fallback.Text = dlg.FileName;
        _app.SetFallbackImage(dlg.FileName);
    }

    // ---- Dialogs ---------------------------------------------------------

    private void ShowCameras()
    {
        using var dlg = new CamerasForm(_app);
        dlg.ShowDialog(this);
        _app.CamerasChanged();
        LoadFromSettings();
    }

    private void ShowCleanPlate()
    {
        if (_app.Settings.ForegroundCameraId is null)
        {
            MessageBox.Show(this, "Choose your foreground camera first.", "Capture empty room", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new CleanPlateForm(_app);
        dlg.ShowDialog(this);
        LoadFromSettings();
    }

    private void UpdatePlateStatus()
    {
        var plate = _app.CurrentCleanPlate;
        _forgetPlate.Enabled = _usePlate.Enabled = plate is not null;
        if (plate is null)
        {
            _plateStatus.ForeColor = SystemColors.ControlText;
            _plateStatus.Text = "Not captured for this camera yet.";
        }
        else if (_plateState == CleanPlateState.LooksOutdated && _usePlate.Checked)
        {
            _plateStatus.ForeColor = Color.Firebrick;
            _plateStatus.Text = "The room no longer matches the empty-room picture. Did the camera move? Capture it again.";
        }
        else
        {
            _plateStatus.ForeColor = SystemColors.ControlText;
            _plateStatus.Text = $"Captured {plate.CapturedUtc.ToLocalTime():d MMM, HH:mm}.";
        }
    }

    private void ShowWyze()
    {
        using var dlg = new WyzeAccountForm(_app);
        dlg.ShowDialog(this);
        _app.CamerasChanged();
        LoadFromSettings();
    }

    private void ShowDiscovery()
    {
        using var dlg = new DiscoveryForm(_app);
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _app.CamerasChanged();
            LoadFromSettings();
        }
    }

    // ---- Virtual camera & status ----------------------------------------

    private void ToggleVirtualCamera()
    {
        if (_app.VirtualCameraOn)
        {
            _app.StopVirtualCamera();
            return;
        }
        if (_app.VirtualCameraNeedsDriver)
        {
            var answer = MessageBox.Show(this,
                "LiveBackdrop needs to add \"LiveBackdrop Camera\" to Windows so meeting apps can see it.\n\nThis is a one-time step and Windows will ask for administrator approval. Install it now?",
                "Install LiveBackdrop Camera", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (answer != DialogResult.OK) return;
            _ = InstallThenStartAsync();
            return;
        }
        var error = _app.StartVirtualCamera();
        if (error is not null)
            MessageBox.Show(this, error, "Couldn't start the virtual camera", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    private async Task InstallThenStartAsync()
    {
        _start.Enabled = false;
        try
        {
            var err = await _app.InstallCameraDriverAsync();
            if (err is not null) { MessageBox.Show(this, err, "LiveBackdrop Camera", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            _options.LoadFromSettings();
            err = _app.StartVirtualCamera();
            if (err is not null) MessageBox.Show(this, err, "Couldn't start the virtual camera", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else MessageBox.Show(this, "Done. In your meeting app, choose \"LiveBackdrop Camera\" as the camera.", "LiveBackdrop Camera", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally { _start.Enabled = true; }
    }

    private void UpdateStartButton()
    {
        bool on = _app.VirtualCameraOn;
        _start.Text = on ? "Stop Virtual Camera" : "Start Virtual Camera";
        _start.BackColor = on ? Color.FromArgb(200, 40, 40) : Color.FromArgb(0, 120, 215);
        _start.ForeColor = Color.White;
        _start.FlatStyle = FlatStyle.Flat;
        Icon = on ? AppIcons.Live : AppIcons.Idle;
    }

    private void ShowStatus(PipelineStatus st)
    {
        _statusFg.Text = $"Camera: {Describe(st.Foreground, st.ForegroundError)}";
        _statusBg.Text = st.BackgroundMode switch
        {
            BackgroundMode.Live => "Background: live",
            BackgroundMode.Fallback => $"Background: fallback ({Describe(st.Background ?? SourceState.Idle, st.BackgroundError)})",
            _ => "Background: fallback image",
        };
        _statusEngine.Text = $"{st.OutputFps:0} fps · {st.Segmenter}" + (st.CleanPlate == CleanPlateState.Off ? "" : " + empty room");
        if (st.CleanPlate != _plateState) { _plateState = st.CleanPlate; UpdatePlateStatus(); }
        _preview.Overlay = st.BackgroundMode == BackgroundMode.Fallback ? "Live background offline — reconnecting…" : null;
    }

    private static string Describe(SourceState s, string? error) => s switch
    {
        SourceState.Live => "live",
        SourceState.Connecting => "connecting…",
        SourceState.Reconnecting => "reconnecting" + (error is null ? "" : $" — {Shorten(error)}"),
        SourceState.Failed => "offline" + (error is null ? "" : $" — {Shorten(error)}"),
        SourceState.Idle => "none",
        _ => s.ToString().ToLowerInvariant(),
    };

    private static string Shorten(string s) => s.Length > 70 ? s[..70] + "…" : s;

    private void CheckPrerequisites()
    {
        if (!_app.HasFfmpeg)
        {
            _modelText.Text = "ffmpeg.exe is missing from the LiveBackdrop folder. Reinstall LiveBackdrop, or set its path under Options.";
            _modelButton.Text = "Get ffmpeg";
            _modelBanner.Visible = true;
            return;
        }
        _modelButton.Text = "Download";
        _modelBanner.Visible = _app.ModelPath is null;
    }

    private async Task DownloadModelAsync()
    {
        if (!_app.HasFfmpeg)
        {
            Process.Start(new ProcessStartInfo("https://www.gyan.dev/ffmpeg/builds/") { UseShellExecute = true });
            return;
        }
        _modelButton.Enabled = false;
        try
        {
            var progress = new Progress<double>(p => _modelText.Text = $"Downloading model… {p:P0}");
            await ModelStore.DownloadAsync(AppController.Http, progress, _app.Log);
            _modelBanner.Visible = false;
            _app.ModelInstalled();
        }
        catch (Exception ex)
        {
            _modelText.Text = "Download failed: " + ex.Message;
        }
        finally { _modelButton.Enabled = true; }
    }
}
