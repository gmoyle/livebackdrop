using System.Diagnostics;
using LiveBackdrop.App.Platform;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Pipeline;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>
/// The main window: live preview on the left, controls on the right,
/// "Start virtual camera" at the bottom. Every control applies immediately.
/// </summary>
public sealed class MainForm : Form
{
    private readonly AppController _app;
    private readonly PreviewControl _preview = new() { Dock = DockStyle.Fill };
    private readonly ComboBox _foreground = new() { AccessibleName = "Your camera", DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    private readonly ComboBox _background = new() { AccessibleName = "Live background", DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    private readonly LabeledSlider _blur = new("Background blur", 0, 100, "%");
    private readonly CheckBox _removal = new() { Text = "Background removal", AutoSize = true };
    private readonly CheckBox _recovery = new() { Text = "Automatic stream recovery", AutoSize = true };
    private readonly CheckBox _alwaysDay = new() { Text = "Always daylight", AutoSize = true };
    private readonly Button _awayButton = new() { Text = "Be right back", Height = 32, Dock = DockStyle.Bottom };
    private readonly ComboBox _awayStyle = new() { AccessibleName = "Be right back style", DropDownStyle = ComboBoxStyle.DropDownList, Width = 300, Items = { "A \"Be right back\" card over the background", "Freeze the picture" } };
    private readonly System.Windows.Forms.Timer _awayTyping = new() { Interval = 400 };
    private readonly TextBox _awayMessage = new() { AccessibleName = "Be right back message", Width = 300, PlaceholderText = "Optional message, e.g. Back in 5 minutes" };
    private readonly CheckBox _hideOthers = new() { Text = "Hide people walking behind me", AutoSize = true };
    private readonly Label _dayStatus = Ui.Hint("");
    private readonly LinkLabel _dayForget = new() { Text = "Record a new one", AutoSize = true, Visible = false };
    private readonly CheckBox _mirror = new() { Text = "Mirror my camera", AutoSize = true };
    private readonly LabeledSlider _smoothing = new("Edge smoothing", 0, 95);
    private readonly LabeledSlider _feather = new("Edge softness", 0, 10);
    private readonly ComboBox _cutoutMode = new() { AccessibleName = "Cut-out method", DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    private readonly ListBox _plateList = new() { AccessibleName = "Empty-room pictures", Width = 320, Height = 76, IntegralHeight = false };
    private readonly Label _coverage = new() { AutoSize = true, MaximumSize = new Size(330, 0), ForeColor = SystemColors.GrayText };
    private readonly Label _plateStatus = new() { AutoSize = true, MaximumSize = new Size(330, 0), Margin = new Padding(0, 2, 0, 4) };
    private readonly Button _renamePlate = new() { Text = "Rename…", AutoSize = true };
    private readonly Button _removePlate = new() { Text = "Remove", AutoSize = true };
    private readonly CheckBox _suggestPlates = new() { Text = "Suggest new pictures as the light changes", AutoSize = true };
    private readonly Panel _plateBanner = new() { Dock = DockStyle.Top, Height = 40, Visible = false, BackColor = Color.FromArgb(222, 236, 255), Padding = new Padding(8) };
    private readonly Label _plateBannerText = new() { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(0, 6, 8, 0) };

    private static readonly (CutoutMode Mode, string Text)[] CutoutModes =
    {
        (CutoutMode.Automatic, "Automatic (recommended)"),
        (CutoutMode.AiAndEmptyRoom, "AI + empty room (most accurate)"),
        (CutoutMode.EmptyRoomOnly, "Empty room only (fastest)"),
        (CutoutMode.AiOnly, "AI only"),
    };
    private readonly LabeledSlider _plateStrength = new("How much to trust the empty room", 0, 100, "%");
    private readonly LabeledSlider _plateTolerance = new("Room-match tolerance", 0, 100);
    private readonly Button _undoReset = new() { Text = "Undo reset", AutoSize = true, Visible = false };
    private AppSettings? _beforeReset;
    private CleanPlateState _plateState;
    private string? _shownActivePlate;
    private readonly LabeledSlider _bgBrightness = new("Brightness", -100, 100);
    private readonly LabeledSlider _bgContrast = new("Contrast", -100, 100);
    private readonly LabeledSlider _bgSaturation = new("Saturation", -100, 100);
    private readonly LabeledSlider _bgWarmth = new("Warmth", -100, 100);
    private readonly LabeledSlider _fgBrightness = new("My brightness", -100, 100);
    private readonly LabeledSlider _fgSaturation = new("My saturation", -100, 100);
    private readonly LabeledSlider _relight = new("Match the background's light", 0, 100, "%");
    private readonly LabeledSlider _parallax = new("Window depth", 0, 100, "%");
    private readonly TextBox _fallback = new() { AccessibleName = "Fallback background", Width = 240, ReadOnly = true, PlaceholderText = "Built-in gradient" };
    private readonly Button _start = new() { Text = "Start virtual camera", Height = 44, Dock = DockStyle.Bottom, Font = new Font((SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont).FontFamily, 11f, FontStyle.Bold) };
    private readonly ToolStripStatusLabel _statusFg = new();
    private readonly ToolStripStatusLabel _statusBg = new();
    private readonly ToolStripStatusLabel _statusCam = new();
    private readonly ToolStripStatusLabel _statusEngine = new() { Spring = true, TextAlign = ContentAlignment.MiddleRight };
    private readonly Panel _modelBanner = new() { Dock = DockStyle.Top, Height = 40, Visible = false, BackColor = Color.FromArgb(255, 244, 206), Padding = new Padding(8) };
    private readonly Label _modelText = new() { AutoSize = true, MaximumSize = new Size(560, 0), Text = "Background removal needs a one-time 15 MB AI model download (runs locally — no video leaves this PC).", Margin = new Padding(0, 6, 8, 0) };
    private readonly Button _modelButton = new() { Text = "Download", AutoSize = true };
    private readonly OptionsPanel _options;

    private bool _loading;

    public MainForm(AppController app)
    {
        _app = app;
        Text = "LiveBackdrop";
        Icon = AppIcons.Idle;
        // Fit smaller screens (1024×768 laptops, 150% scaling) instead of hanging off the edge.
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new Size(Math.Min(980, work.Width), Math.Min(640, work.Height));
        Size = new Size(Math.Min(1180, work.Width), Math.Min(720, work.Height));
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
        var capture = new Button { Text = "Add…", AutoSize = true };
        capture.Click += (_, _) => ShowCleanPlate();
        _renamePlate.Click += (_, _) => RenameSelectedPlate();
        _removePlate.Click += (_, _) => RemoveSelectedPlate();
        _plateList.SelectedIndexChanged += (_, _) => _renamePlate.Enabled = _removePlate.Enabled = _plateList.SelectedIndex >= 0;
        main.Controls.Add(Ui.Caption("Empty room"));
        main.Controls.Add(Ui.Hint("Photograph the room with nobody in it and LiveBackdrop knows exactly what to remove, like a green screen. Add a picture for each time of day or lighting; the best match is used automatically."));
        main.Controls.Add(_plateList);
        main.Controls.Add(Ui.Row(capture, _renamePlate, _removePlate));
        main.Controls.Add(_coverage);
        main.Controls.Add(_plateStatus);
        main.Controls.Add(Ui.Caption("Cut-out method"));
        main.Controls.Add(_cutoutMode);
        main.Controls.Add(Ui.Hint("Automatic uses the empty room alone when it matches the AI closely (much faster), both together when it doesn't, and the AI alone when the room no longer matches any picture."));
        main.Controls.Add(_suggestPlates);
        main.Controls.Add(_hideOthers);
        main.Controls.Add(Ui.Hint("Someone who sits down next to you on purpose appears after a few seconds."));
        main.Controls.Add(_mirror);
        main.Controls.Add(_recovery);
        main.Controls.Add(_alwaysDay);
        main.Controls.Add(Ui.Hint("When the background camera switches to night vision, show a daytime recording of it instead. LiveBackdrop records one by itself around midday."));
        main.Controls.Add(_dayStatus);
        main.Controls.Add(_dayForget);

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
        look.Controls.AddRange(new Control[] { _fgBrightness, _fgSaturation, _relight });
        look.Controls.Add(Ui.Hint("Nudges your brightness and colour towards the scene behind you, so you look like you're really there."));
        look.Controls.Add(_parallax);
        look.Controls.Add(Ui.Hint("The scene shifts a little when you move your head, as if seen through a window."));
        look.Controls.Add(Ui.Caption("Cut-out edges"));
        look.Controls.AddRange(new Control[] { _smoothing, _feather });
        look.Controls.Add(Ui.Caption("Empty-room matching"));
        look.Controls.Add(Ui.Hint("Trust: how much the empty-room picture may overrule the AI. Tolerance: raise it if bits of the room show through, lower it if parts of you disappear."));
        look.Controls.AddRange(new Control[] { _plateStrength, _plateTolerance });
        look.Controls.Add(Ui.Caption("Be right back"));
        look.Controls.Add(Ui.Hint("Ctrl+Alt+B (or the button under the tabs) hides you when you step away. Press it again when you're back."));
        look.Controls.Add(_awayStyle);
        look.Controls.Add(_awayMessage);
        var reset = new Button { Text = "Reset look", AutoSize = true };
        reset.Click += (_, _) => ResetLook();
        _undoReset.Click += (_, _) => UndoReset();
        look.Controls.Add(Ui.Row(reset, _undoReset));

        _options = new OptionsPanel(app) { Dock = DockStyle.Fill };

        var tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(new TabPage("Cameras & effects") { Controls = { main } });
        tabs.TabPages.Add(new TabPage("Look") { Controls = { look } });
        tabs.TabPages.Add(new TabPage("Options") { Controls = { _options } });

        var right = new Panel { Dock = DockStyle.Right, Width = 410, Padding = new Padding(6) };
        right.Controls.Add(tabs);
        right.Controls.Add(_start);
        right.Controls.Add(_awayButton);

        FitBanner(_modelBanner, Ui.Row(_modelText, _modelButton));
        var bannerCapture = new Button { Text = "Capture now…", AutoSize = true };
        var bannerLater = new Button { Text = "Not now", AutoSize = true };
        var bannerNever = new Button { Text = "Don't ask again", AutoSize = true };
        bannerCapture.Click += (_, _) => { _plateBanner.Visible = false; ShowCleanPlate(); };
        bannerLater.Click += (_, _) => { _plateBanner.Visible = false; _app.SnoozeCleanPlateSuggestion(); };
        bannerNever.Click += (_, _) => { _plateBanner.Visible = false; Effects(s => s.SuggestCleanPlates = false); LoadFromSettings(); };
        FitBanner(_plateBanner, Ui.Row(_plateBannerText, bannerCapture, bannerLater, bannerNever));
        _modelButton.Click += async (_, _) => await DownloadModelAsync();

        var status = new StatusStrip();
        status.Items.AddRange(new ToolStripItem[] { _statusFg, new ToolStripSeparator(), _statusBg, new ToolStripSeparator(), _statusCam, _statusEngine });

        var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
        left.Controls.Add(_preview);

        Controls.Add(left);
        Controls.Add(right);
        Controls.Add(_modelBanner);
        Controls.Add(_plateBanner);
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
        foreach (var m in CutoutModes) _cutoutMode.Items.Add(m.Text);
        _cutoutMode.SelectedIndexChanged += (_, _) => Effects(s => s.CutoutMode = CutoutModes[Math.Max(0, _cutoutMode.SelectedIndex)].Mode);
        _suggestPlates.CheckedChanged += (_, _) => Effects(s => s.SuggestCleanPlates = _suggestPlates.Checked);
        _app.CleanPlateSuggested += ShowPlateSuggestion;
        _app.VirtualCameraUsageChanged += OnCameraUsage;
        _app.StandbyChanged += OnCameraUsage;
        _plateStrength.ValueChanged += (_, _) => Effects(s => s.CleanPlateStrength = _plateStrength.Value);
        _plateTolerance.ValueChanged += (_, _) => Effects(s => s.CleanPlateTolerance = _plateTolerance.Value);
        foreach (var sl in new[] { _bgBrightness, _bgContrast, _bgSaturation, _bgWarmth })
            sl.ValueChanged += (_, _) => Effects(s => s.BackgroundColor = new ColorAdjustment(_bgBrightness.Value, _bgContrast.Value, _bgSaturation.Value, _bgWarmth.Value));
        _hideOthers.CheckedChanged += (_, _) => Effects(s => s.HideOthers = _hideOthers.Checked);
        _alwaysDay.CheckedChanged += (_, _) => { Effects(s => s.AlwaysDaylight = _alwaysDay.Checked); UpdateDaylight(); };
        _dayForget.LinkClicked += (_, _) => { _app.DeleteDaylightRecording(); UpdateDaylight(); };
        _app.DaylightChanged += UpdateDaylight;
        _relight.ValueChanged += (_, _) => Effects(s => s.RelightStrength = _relight.Value);
        _parallax.ValueChanged += (_, _) => Effects(s => s.ParallaxStrength = _parallax.Value);
        foreach (var sl in new[] { _fgBrightness, _fgSaturation })
            sl.ValueChanged += (_, _) => Effects(s => s.ForegroundColor = s.ForegroundColor with { Brightness = _fgBrightness.Value, Saturation = _fgSaturation.Value });
        _recovery.CheckedChanged += (_, _) => { if (!_loading) Own(() => _app.SetAutomaticRecovery(_recovery.Checked)); };
        _start.Click += (_, _) => ToggleVirtualCamera();
        _awayButton.Click += (_, _) => _app.ToggleAway();
        _app.AwayChanged += UpdateAwayButton;
        _awayStyle.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            _app.Settings.AwayStyle = _awayStyle.SelectedIndex == 1 ? AwayMode.Frozen : AwayMode.Card;
            _awayMessage.Enabled = _awayStyle.SelectedIndex != 1;
            Own(_app.AwaySettingsChanged);
        };
        _awayMessage.TextChanged += (_, _) =>
        {
            if (_loading) return;
            _app.Settings.AwayMessage = string.IsNullOrWhiteSpace(_awayMessage.Text) ? null : _awayMessage.Text;
            // Redraw the card once typing pauses, not on every key.
            _awayTyping.Stop();
            _awayTyping.Start();
        };
        _awayTyping.Tick += (_, _) =>
        {
            _awayTyping.Stop();
            Own(_app.AwaySettingsChanged);
        };

        // Only while the window is showing: hidden in the tray, the picture can stay on the GPU.
        VisibleChanged += (_, _) =>
        {
            if (Visible == _previewing) return;
            _previewing = Visible;
            if (Visible) _app.FrameReady += _preview.Submit; else _app.FrameReady -= _preview.Submit;
        };
        _app.StatusChanged += ShowStatus;
        _app.SettingsChanged += OnExternalSettingsChange;
        _app.VirtualCameraChanged += _ => { UpdateStartButton(); OnCameraUsage(); };

        LoadFromSettings();
        UpdateStartButton();
        UpdateAwayButton();
        OnCameraUsage();
    }

    private bool _previewing;

    /// <summary>A banner exactly as tall as its row (which can wrap to two lines of text).</summary>
    private static void FitBanner(Panel banner, Control row)
    {
        banner.Controls.Add(row);
        void Fit()
        {
            row.Location = new Point(banner.Padding.Left, banner.Padding.Top);
            int h = row.PreferredSize.Height + banner.Padding.Vertical;
            if (banner.Height != h) banner.Height = h;
        }
        row.SizeChanged += (_, _) => Fit();
        banner.VisibleChanged += (_, _) => Fit();
        Fit();
    }

    private void UpdateAwayButton()
    {
        _awayButton.Text = _app.Away ? "I'm back" : "Be right back";
        _awayButton.BackColor = _app.Away ? Color.FromArgb(230, 160, 30) : SystemColors.Control;
        _awayButton.UseVisualStyleBackColor = !_app.Away;
    }

    private void UpdateDaylight()
    {
        var at = _app.DaylightRecordedAt;
        _dayStatus.Visible = _alwaysDay.Checked;
        _dayStatus.Text = _app.Settings.BackgroundCameraId is null ? "Choose a live background first."
            : at is { } t ? $"Daytime recording from {t:ddd d MMM, HH:mm}. It's refreshed weekly."
            : "No daytime recording yet: one is made automatically the first time the light is good while LiveBackdrop is running.";
        _dayForget.Visible = _alwaysDay.Checked && at is not null;
    }

    private void OnCameraUsage()
    {
        _statusCam.Text = !_app.VirtualCameraOn ? "Virtual camera off"
            : _app.VirtualCameraInUse switch
            {
                true => "In use by " + (_app.VirtualCameraUser ?? "an app"),
                false when _app.VirtualCameraOnStandby => "Virtual camera ready — starts when an app uses it",
                false => "Virtual camera on, not in use",
                null => "Virtual camera on",
            };
        // A meeting just started: put away anything that asks you to step out of view.
        if (_app.VirtualCameraInUse == true) _plateBanner.Visible = false;
    }

    // ---- Lifetime: only run the pipeline for the preview while visible --

    private bool _previewHeld;

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && !_previewHeld) { _previewHeld = true; _app.AcquirePreview(); CheckPrerequisites(); }
        else if (!Visible && _previewHeld) { _previewHeld = false; _app.ReleasePreview(); _preview.Clear(); }
        _app.CanSuggestCleanPlate = Visible && WindowState != FormWindowState.Minimized;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // Minimising stops the preview work (the virtual camera keeps running).
        _app.CanSuggestCleanPlate = Visible && WindowState != FormWindowState.Minimized;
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
            _awayTyping.Dispose();
            _app.FrameReady -= _preview.Submit;
            _app.StatusChanged -= ShowStatus;
            _app.SettingsChanged -= OnExternalSettingsChange;
            _app.CleanPlateSuggested -= ShowPlateSuggestion;
            _app.VirtualCameraUsageChanged -= OnCameraUsage;
            _app.StandbyChanged -= OnCameraUsage;
            _app.DaylightChanged -= UpdateDaylight;
            _app.AwayChanged -= UpdateAwayButton;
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
            _alwaysDay.Checked = s.AlwaysDaylight;
            _hideOthers.Checked = s.HideOthers;
            _awayStyle.SelectedIndex = s.AwayStyle == AwayMode.Frozen ? 1 : 0;
            _awayMessage.Enabled = s.AwayStyle != AwayMode.Frozen;
            if (_awayMessage.Text != (s.AwayMessage ?? "")) _awayMessage.Text = s.AwayMessage ?? "";
            UpdateDaylight();
            _blur.Value = s.BackgroundBlurPercent;
            _smoothing.Value = s.MaskSmoothing;
            _feather.Value = s.MaskFeather;
            _cutoutMode.SelectedIndex = Math.Max(0, Array.FindIndex(CutoutModes, m => m.Mode == s.CutoutMode));
            _suggestPlates.Checked = s.SuggestCleanPlates;
            _plateStrength.Value = s.CleanPlateStrength;
            _plateTolerance.Value = s.CleanPlateTolerance;
            UpdatePlateStatus();
            _bgBrightness.Value = s.BackgroundColor.Brightness;
            _bgContrast.Value = s.BackgroundColor.Contrast;
            _bgSaturation.Value = s.BackgroundColor.Saturation;
            _bgWarmth.Value = s.BackgroundColor.Warmth;
            _fgBrightness.Value = s.ForegroundColor.Brightness;
            _fgSaturation.Value = s.ForegroundColor.Saturation;
            _relight.Value = s.RelightStrength;
            _parallax.Value = s.ParallaxStrength;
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
        _beforeReset = new AppSettings
        {
            BackgroundColor = s.BackgroundColor, ForegroundColor = s.ForegroundColor, MaskSmoothing = s.MaskSmoothing,
            MaskFeather = s.MaskFeather, CleanPlateStrength = s.CleanPlateStrength, CleanPlateTolerance = s.CleanPlateTolerance,
            RelightStrength = s.RelightStrength, ParallaxStrength = s.ParallaxStrength,
        };
        _undoReset.Visible = true;
        s.BackgroundColor = new();
        s.ForegroundColor = new();
        s.MaskSmoothing = new AppSettings().MaskSmoothing;
        s.MaskFeather = new AppSettings().MaskFeather;
        s.CleanPlateStrength = new AppSettings().CleanPlateStrength;
        s.CleanPlateTolerance = new AppSettings().CleanPlateTolerance;
        s.RelightStrength = new AppSettings().RelightStrength;
        s.ParallaxStrength = new AppSettings().ParallaxStrength;
        _app.ApplyEffects();
        LoadFromSettings();
    }

    private void UndoReset()
    {
        if (_beforeReset is not { } b) return;
        var s = _app.Settings;
        s.BackgroundColor = b.BackgroundColor;
        s.ForegroundColor = b.ForegroundColor;
        s.MaskSmoothing = b.MaskSmoothing;
        s.MaskFeather = b.MaskFeather;
        s.CleanPlateStrength = b.CleanPlateStrength;
        s.CleanPlateTolerance = b.CleanPlateTolerance;
        s.RelightStrength = b.RelightStrength;
        s.ParallaxStrength = b.ParallaxStrength;
        _beforeReset = null;
        _undoReset.Visible = false;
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

    public void ShowCleanPlate()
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
        var plates = _app.CleanPlates;
        var active = _app.LastStatus?.ActivePlate;
        int keep = _plateList.SelectedIndex;
        _plateList.BeginUpdate();
        _plateList.Items.Clear();
        foreach (var p in plates)
        {
            bool inUse = p.Name == active && _plateState != CleanPlateState.Off;
            _plateList.Items.Add($"{p.Name}  ·  {p.CapturedUtc.ToLocalTime():d MMM, HH:mm}{(inUse ? "  (in use)" : "")}");
        }
        _plateList.SelectedIndex = Math.Min(keep, _plateList.Items.Count - 1);
        _plateList.EndUpdate();
        _renamePlate.Enabled = _removePlate.Enabled = _plateList.SelectedIndex >= 0;

        var covered = PlateLibrary.Covered(plates);
        _coverage.Text = plates.Count == 0 ? "" :
            "Times of day: " + string.Join("  ", PlateLibrary.All.Select(t => (covered.Contains(t) ? "✓ " : "· ") + PlateLibrary.Name(t)));

        if (plates.Count == 0)
        {
            _plateStatus.ForeColor = SystemColors.ControlText;
            _plateStatus.Text = "No pictures for this camera yet. Click Add….";
        }
        else if (_plateState == CleanPlateState.LooksOutdated)
        {
            _plateStatus.ForeColor = Color.Firebrick;
            _plateStatus.Text = "The room doesn't match any picture now (did the camera move, or the light change?). Using the AI alone. Add a picture for how it looks now.";
        }
        else _plateStatus.Text = "";
    }

    private CleanPlate? SelectedPlate =>
        _plateList.SelectedIndex >= 0 && _plateList.SelectedIndex < _app.CleanPlates.Count ? _app.CleanPlates[_plateList.SelectedIndex] : null;

    private void RenameSelectedPlate()
    {
        if (SelectedPlate is not { } p) return;
        var name = Ui.Prompt(this, "Rename picture", "Name", p.Name);
        if (name is null) return;
        try { _app.RenameCleanPlate(p.Id, name); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Rename picture", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        UpdatePlateStatus();
    }

    private void RemoveSelectedPlate()
    {
        if (SelectedPlate is not { } p) return;
        if (MessageBox.Show(this, $"Remove the empty-room picture \"{p.Name}\"?", "Remove picture", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        _app.DeleteCleanPlate(p.Id);
        UpdatePlateStatus();
    }

    /// <summary>Shown here when the window is in view; otherwise the tray shows a notification.</summary>
    public bool CanShowSuggestions => Visible && WindowState != FormWindowState.Minimized;

    private void ShowPlateSuggestion(PlateLibrary.Reason reason)
    {
        if (!CanShowSuggestions) return;
        _plateBannerText.Text = SuggestionText(reason);
        _plateBanner.Visible = true;
    }

    public static string SuggestionText(PlateLibrary.Reason reason)
    {
        var when = PlateLibrary.Name(PlateLibrary.Of(DateTime.Now)).ToLowerInvariant();
        return reason switch
        {
            PlateLibrary.Reason.FirstPicture => "Tip: a picture of the empty room makes background removal cleaner and faster.",
            PlateLibrary.Reason.NewTimeOfDay => $"The room looks different this {when}. Add an empty-room picture for the {when}?",
            _ => "The room doesn't match your empty-room pictures any more. Add one for how it looks now?",
        };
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
        _start.Text = on ? "Stop virtual camera" : "Start virtual camera";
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
            BackgroundMode.Live when st.ShowingDaylight => "Background: daytime recording (the camera is in night mode)",
            BackgroundMode.Live => "Background: live",
            BackgroundMode.Fallback => $"Background: fallback ({Describe(st.Background ?? SourceState.Idle, st.BackgroundError)})",
            _ => "Background: fallback image",
        };
        _statusEngine.Text = $"{st.OutputFps:0} fps · " + st.Method switch
        {
            CutoutMethod.EmptyRoomOnly => $"empty room only ({st.ActivePlate})",
            CutoutMethod.AiAndEmptyRoom => $"{st.Segmenter} + empty room ({st.ActivePlate})",
            CutoutMethod.None => "background removal off",
            _ => st.Segmenter,
        } + (st.EffectsDevice is null ? "" : " · effects on GPU");
        if (st.CleanPlate != _plateState || st.ActivePlate != _shownActivePlate)
        {
            _plateState = st.CleanPlate;
            _shownActivePlate = st.ActivePlate;
            UpdatePlateStatus();
        }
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
            _app.Log.Warn("Model download failed: " + ex.Message);
            _modelText.Text = "The model download didn't finish. Check the internet connection, then click the button to try again.";
        }
        finally { _modelButton.Enabled = true; }
    }
}
