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
    private readonly ComboBox _foreground = new() { AccessibleName = "Main camera", DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    // One row per background: a radio button uses it, the "…" menu edits it without switching.
    private readonly TableLayoutPanel _background = new()
    {
        AccessibleName = "Backgrounds", ColumnCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        BorderStyle = BorderStyle.FixedSingle, Padding = new Padding(4, 2, 4, 2), MinimumSize = new Size(320, 0),
    };
    // Shown under the rows only while the background in use is down: why, and what to do about it.
    private readonly Label _bgProblemText = new() { AutoSize = true, MaximumSize = new Size(330, 0), ForeColor = Color.Firebrick, Margin = new Padding(0, 6, 0, 2) };
    private readonly Button _bgFix = new() { AutoSize = true };
    private readonly FlowLayoutPanel _bgProblem = new() { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Visible = false, Margin = new Padding(0) };
    private readonly ComboBox _backup = new() { AccessibleName = "Backup", DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    private readonly Button _mainEdit = new() { Text = "Edit…", AutoSize = true }, _mainRemove = new() { Text = "Remove", AutoSize = true };
    private readonly LabeledSlider _blur = new("Blur", 0, 100, "%");
    private readonly CheckBox _removal = new() { Text = "Cut me out    (Ctrl+Alt+R)", Dock = DockStyle.Bottom, Height = 30, Padding = new Padding(4, 0, 0, 0) };
    private readonly CheckBox _recovery = new() { Text = "Reconnect a background that drops, by itself", AutoSize = true };
    private readonly CheckBox _alwaysDay = new() { Text = "Always daylight", AutoSize = true };
    private readonly Button _awayButton = new() { Text = "Be right back", Height = 32, Dock = DockStyle.Bottom };
    private readonly ComboBox _awayStyle = new() { AccessibleName = "Be right back style", DropDownStyle = ComboBoxStyle.DropDownList, Width = 300, Items = { "A \"Be right back\" card over the background", "Freeze the picture" } };
    private readonly System.Windows.Forms.Timer _awayTyping = new() { Interval = 400 };
    private readonly TextBox _awayMessage = new() { AccessibleName = "Be right back message", Width = 300, PlaceholderText = "Optional message, e.g. Back in 5 minutes" };
    private readonly CheckBox _hideOthers = new() { Text = "Hide people walking behind me", AutoSize = true };
    private readonly Label _dayStatus = Ui.Hint("");
    private readonly LinkLabel _dayForget = new() { Text = "Record a new one", AutoSize = true, Visible = false };
    private readonly CheckBox _mirror = new() { Text = "Mirror me (like looking in a mirror)", AutoSize = true };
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
    private readonly Button _start = new() { Text = "Start virtual camera", Height = 44, Dock = DockStyle.Bottom, Font = new Font((SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont).FontFamily, 11f, FontStyle.Bold) };
    private readonly ToolStripStatusLabel _statusFg = new();
    private readonly ToolStripStatusLabel _statusBg = new();
    private readonly ToolStripStatusLabel _statusCam = new();
    private readonly ToolStripStatusLabel _statusEngine = new() { Spring = true, TextAlign = ContentAlignment.MiddleRight };
    private readonly Panel _modelBanner = new() { Dock = DockStyle.Top, Height = 40, Visible = false, BackColor = Color.FromArgb(255, 244, 206), Padding = new Padding(8) };
    private readonly Label _modelText = new() { AutoSize = true, MaximumSize = new Size(560, 0), Text = "The cut-out needs a one-time 15 MB AI model download (runs locally — no video leaves this PC).", Margin = new Padding(0, 6, 8, 0) };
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

        // ---- Main camera: the camera pointed at you, and what belongs to it --
        var main = Ui.Column();
        main.Controls.Add(Ui.Caption("Main camera"));
        main.Controls.Add(Ui.Hint("The camera pointed at you."));
        main.Controls.Add(_foreground);
        var addMain = new Button { Text = "Add main camera…", AutoSize = true };
        addMain.Click += (_, _) => AddSource(SourceRole.Main);
        main.Controls.Add(Ui.Row(addMain, _mainEdit, _mainRemove));
        main.Controls.Add(Ui.Caption("You"));
        main.Controls.Add(_mirror);
        main.Controls.Add(_hideOthers);
        main.Controls.Add(Ui.Hint("Someone who sits down next to you on purpose appears after a few seconds."));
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
        main.Controls.Add(_suggestPlates);
        main.Controls.Add(Ui.Caption("Cut-out method"));
        main.Controls.Add(_cutoutMode);
        main.Controls.Add(Ui.Hint("Automatic uses the empty room alone when it matches the AI closely (much faster), both together when it doesn't, and the AI alone when the room no longer matches any picture."));
        main.Controls.Add(Ui.Caption("Empty-room matching"));
        main.Controls.Add(Ui.Hint("Trust: how much the empty-room picture may overrule the AI. Tolerance: raise it if bits of the room show through, lower it if parts of you disappear."));
        main.Controls.AddRange(new Control[] { _plateStrength, _plateTolerance });

        // ---- Background: what appears behind you. Choosing one switches to it, as the tray menu does.
        var background = Ui.Column();
        background.Controls.Add(Ui.Caption("Background"));
        background.Controls.Add(Ui.Hint("What appears behind you. Click one to use it; its shortcut does the same during a meeting. The … button (or a right-click) edits, moves or removes it."));
        background.Controls.Add(_background);
        var reconnect = new Button { Text = "Reconnect now", AutoSize = true };
        reconnect.Click += (_, _) => _app.ReconnectBackground();
        _bgFix.Click += async (_, _) => await FixBackgroundAsync();
        _bgProblem.Controls.Add(_bgProblemText);
        _bgProblem.Controls.Add(Ui.Row(reconnect, _bgFix));
        background.Controls.Add(_bgProblem);
        var addBackground = new Button { Text = "Add background…", AutoSize = true };
        addBackground.Click += (_, _) => AddSource(SourceRole.Background);
        background.Controls.Add(Ui.Row(addBackground));
        background.Controls.Add(Ui.Caption("Backup"));
        background.Controls.Add(Ui.Hint("Shown with Ctrl+Alt+0, and whenever a background drops, until it's back. Any picture or video in your backgrounds can be the backup."));
        background.Controls.Add(_backup);
        background.Controls.Add(_recovery);
        background.Controls.Add(Ui.Caption("Daylight"));
        background.Controls.Add(_alwaysDay);
        background.Controls.Add(Ui.Hint("When a background camera switches to night vision, show a daytime recording of it instead. LiveBackdrop records one by itself when the light is good."));
        background.Controls.Add(_dayStatus);
        background.Controls.Add(_dayForget);

        var look = Ui.Column();
        look.Controls.Add(Ui.Caption("Background"));
        // The colour sliders, folded away until wanted (shown by themselves when one isn't at 0).
        look.Controls.Add(_blur);
        look.Controls.Add(_bgColourLink);
        look.Controls.AddRange(_bgColourSliders);
        look.Controls.Add(Ui.Caption("You"));
        look.Controls.Add(_fgColourLink);
        look.Controls.AddRange(_fgColourSliders);
        look.Controls.Add(_relight);
        _bgColourLink.LinkClicked += (_, _) => ShowColour(_bgColourLink, _bgColourSliders, !_bgColourSliders[0].Visible);
        _fgColourLink.LinkClicked += (_, _) => ShowColour(_fgColourLink, _fgColourSliders, !_fgColourSliders[0].Visible);
        ShowColour(_bgColourLink, _bgColourSliders, false);
        ShowColour(_fgColourLink, _fgColourSliders, false);
        look.Controls.Add(Ui.Hint("Nudges your brightness and colour towards the scene behind you, so you look like you're really there."));
        look.Controls.Add(_parallax);
        look.Controls.Add(Ui.Hint("The scene shifts a little when you move your head, as if seen through a window."));
        look.Controls.Add(Ui.Caption("Cut-out edges"));
        look.Controls.AddRange(new Control[] { _smoothing, _feather });
        look.Controls.Add(Ui.Caption("Be right back"));
        look.Controls.Add(Ui.Hint("Ctrl+Alt+B (or the button under the tabs) hides you when you step away. Press it again when you're back."));
        look.Controls.Add(_awayStyle);
        look.Controls.Add(_awayMessage);
        var reset = new Button { Text = "Reset look", AutoSize = true };
        reset.Click += (_, _) => ResetLook();
        _undoReset.Click += (_, _) => UndoReset();
        look.Controls.Add(Ui.Row(reset, _undoReset));

        _options = new OptionsPanel(app) { Dock = DockStyle.Fill };

        var tabs = _tabs = new TabControl { Dock = DockStyle.Fill };
        tabs.TabPages.Add(new TabPage("Main camera") { Controls = { main } });
        tabs.TabPages.Add(new TabPage("Background") { Controls = { background } });
        tabs.TabPages.Add(new TabPage("Look") { Controls = { look } });
        tabs.TabPages.Add(new TabPage("Options") { Controls = { _options } });

        var right = new Panel { Dock = DockStyle.Right, Width = _app.Settings.SettingsPanelWidth, Padding = new Padding(6) };
        right.Controls.Add(tabs);
        // The cut-out is the product's main switch after the camera itself, so it sits with Start.
        _rowTips.SetToolTip(_removal, "Puts the background behind you. Off: meeting apps see your main camera as it is. Ctrl+Alt+R switches it during a meeting.");
        right.Controls.Add(_removal);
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

        // Drag the edge between the preview and the settings to make the settings wider; the preview
        // scales to what's left. The width is remembered (double-click the edge to reset it).
        var splitter = new Splitter
        {
            Dock = DockStyle.Right, Width = 6, MinSize = AppSettings.MinSettingsPanelWidth, MinExtra = 320,
            AccessibleName = "Settings panel width", Cursor = Cursors.SizeWE,
        };
        _rowTips.SetToolTip(splitter, "Drag to make the settings wider or narrower");
        splitter.SplitterMoved += (_, _) => RememberPanelWidth(right.Width);
        splitter.DoubleClick += (_, _) => { right.Width = AppSettings.DefaultSettingsPanelWidth; RememberPanelWidth(right.Width); };
        Controls.Add(left);
        Controls.Add(splitter); // docks just inside the settings panel (controls dock last-added first)
        Controls.Add(right);
        Controls.Add(_modelBanner);
        Controls.Add(_plateBanner);
        Controls.Add(status);

        // ---- Wiring -----------------------------------------------------
        _foreground.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            var id = (_foreground.SelectedItem as Choice)?.Id;
            if (id?.StartsWith(Detected) == true)
            {
                // A camera on this PC that isn't saved yet: save it as a main camera, then use it.
                var found = _detected.First(d => Detected + d.Kind + ":" + d.Address == id);
                var cam = new CameraDefinition { Name = found.Name, Kind = found.Kind, Address = found.Address, Origin = "detected" };
                Own(() => { _app.AddSource(cam, SourceRole.Main); _app.SetForeground(cam.Id); });
                BeginInvoke(LoadFromSettings); // the list now shows it as saved; not mid-selection
                return;
            }
            Own(() => _app.SetForeground(id));
            UpdateSourceButtons();
        };
        _backup.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            Own(() => _app.SetBackup((_backup.SelectedItem as Choice)?.Id));
            BeginInvoke(LoadFromSettings); // the background list names the backup; not mid-selection
        };
        _mainEdit.Click += (_, _) => EditSource(SelectedMain);
        _mainRemove.Click += (_, _) => RemoveSource(SelectedMain);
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
        Shown += (_, _) => _ = DetectCamerasAsync();
        Activated += (_, _) => _ = DetectCamerasAsync();
        _foreground.DropDown += (_, _) => _ = DetectCamerasAsync();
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
        _dayStatus.Text = _app.Settings.BackgroundCameraId is null ? "Choose a background first: the backup has no daytime recording."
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
            _rowTips.Dispose();
            foreach (var m in _rowMenus) m.Dispose();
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
            FillMainCameras();
            FillBackgrounds();
            Fill(_backup, s.Backgrounds.Where(c => c.Kind == CameraKind.File).Select(c => new Choice(c.Id, c.Name)), s.Backup?.Id, Gradient);
            UpdateSourceButtons();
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
            // Don't hide a change: colour sliders moved off 0 are shown.
            if (s.BackgroundColor != new ColorAdjustment()) ShowColour(_bgColourLink, _bgColourSliders, true);
            if (s.ForegroundColor != new ColorAdjustment()) ShowColour(_fgColourLink, _fgColourSliders, true);
            _relight.Value = s.RelightStrength;
            _parallax.Value = s.ParallaxStrength;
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

    private const string Gradient = "Built-in gradient";

    private void RememberPanelWidth(int width)
    {
        int w = Math.Clamp(width, AppSettings.MinSettingsPanelWidth, AppSettings.MaxSettingsPanelWidth);
        if (w == _app.Settings.SettingsPanelWidth) return;
        _app.Settings.SettingsPanelWidth = w;
        _app.SaveNow();
    }
    private readonly LinkLabel _bgColourLink = new() { AutoSize = true, Margin = new Padding(0, 4, 0, 4), AccessibleName = "Background colour" };
    private readonly LinkLabel _fgColourLink = new() { AutoSize = true, Margin = new Padding(0, 4, 0, 4), AccessibleName = "Your colour" };
    private Control[] _bgColourSliders => new Control[] { _bgBrightness, _bgContrast, _bgSaturation, _bgWarmth };
    private Control[] _fgColourSliders => new Control[] { _fgBrightness, _fgSaturation };

    private static void ShowColour(LinkLabel link, Control[] sliders, bool show)
    {
        foreach (var c in sliders) c.Visible = show;
        link.Text = show ? "Hide colour settings" : "Show colour settings";
    }
    private readonly List<ContextMenuStrip> _rowMenus = new();
    private readonly ToolTip _rowTips = new();
    private TabControl _tabs = null!;

    /// <summary>
    /// The backgrounds in shortcut order, the backup (Ctrl+Alt+0) last. The radio button shows and sets the one
    /// in use; the "…" menu (or a right-click, or the menu key) edits, moves or removes a row without switching to it.
    /// </summary>
    private void FillBackgrounds()
    {
        var s = _app.Settings;
        var order = _app.BackgroundCandidates;
        _background.SuspendLayout();
        // A row's menu may be running the click that rebuilt the list: dispose the old rows once it returns.
        var old = _background.Controls.Cast<Control>().ToList();
        var oldMenus = _rowMenus.ToList();
        _rowMenus.Clear();
        foreach (var c in old) _background.Controls.Remove(c);
        if (IsHandleCreated) BeginInvoke(() => { foreach (var c in old) c.Dispose(); foreach (var m in oldMenus) m.Dispose(); });
        _background.RowStyles.Clear();
        _background.RowCount = 0;
        _background.ColumnStyles.Clear();
        _background.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _background.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _background.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        for (int i = 0; i < order.Count; i++)
            AddBackgroundRow(order[i], i < 9 ? $"Ctrl+Alt+{i + 1}" : "", order[i].Id == s.BackgroundCameraId, i, order.Count);
        AddBackgroundRow(s.Backup, "Ctrl+Alt+0", s.BackgroundCameraId is null, -1, order.Count);
        _background.ResumeLayout();
    }

    /// <summary>One background: "Garden · Stream   Ctrl+Alt+1   …". A null source is the built-in gradient.</summary>
    private void AddBackgroundRow(CameraDefinition? source, string shortcut, bool inUse, int index, int count)
    {
        bool backup = source is null || source.IsBackup;
        var label = source is null ? $"{Gradient}  ·  backup"
            : $"{source.Name}  ·  {Sources.KindText(source)}{(backup ? "  ·  backup" : "")}";
        // All rows share one container, so Windows groups the radio buttons (arrow keys move between them).
        var use = new RadioButton { Text = label, AutoSize = true, Checked = inUse, Margin = new Padding(0, 4, 8, 4), AccessibleName = $"{label}, {shortcut}" };
        use.CheckedChanged += (_, _) =>
        {
            if (_loading || !use.Checked) return;
            // The backup row (or the built-in gradient) means "no other background".
            Own(() => _app.SetBackground(backup ? null : source!.Id));
            UpdateDaylight();
        };
        var keys = new Label { Text = shortcut, AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 7, 6, 0) };
        int row = _background.RowCount++;
        _background.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _background.Controls.Add(use, 0, row);
        _background.Controls.Add(keys, 1, row);
        if (source is null) return;

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("&Edit…", null, (_, _) => EditSource(source)));
        if (!backup)
        {
            menu.Items.Add(new ToolStripMenuItem("Move &up", null, (_, _) => MoveBackground(source, -1)) { Enabled = index > 0 });
            menu.Items.Add(new ToolStripMenuItem("Move &down", null, (_, _) => MoveBackground(source, +1)) { Enabled = index < count - 1 });
        }
        menu.Items.Add(new ToolStripMenuItem("&Remove…", null, (_, _) => RemoveSource(source)));
        var more = new Button { Text = "…", Width = 32, Height = 24, Margin = new Padding(0, 2, 0, 2), AccessibleName = $"More for {source.Name}" };
        more.Click += (_, _) => menu.Show(more, new Point(0, more.Height));
        _rowTips.SetToolTip(more, "Edit, move or remove");
        _rowMenus.Add(menu);
        use.ContextMenuStrip = menu; // right-click, Shift+F10 or the menu key
        keys.ContextMenuStrip = menu;
        _background.Controls.Add(more, 2, row);
    }

    /// <summary>Choice ids for cameras on this PC that aren't saved yet.</summary>
    private const string Detected = "detected:";
    private List<Sources.LocalCamera> _detected = new();
    private bool _detecting;
    private DateTime _detectedAt = DateTime.MinValue;

    /// <summary>
    /// Looks for this PC's cameras in the background (it runs ffmpeg, so it takes a moment), at most every
    /// few seconds: when the window opens or comes back to the front, and when the list is opened.
    /// </summary>
    private async Task DetectCamerasAsync()
    {
        if (_detecting || DateTime.UtcNow - _detectedAt < TimeSpan.FromSeconds(5)) return;
        _detecting = true;
        try
        {
            var (found, _) = await Sources.ListLocalCamerasAsync(_app);
            _detectedAt = DateTime.UtcNow;
            bool changed = !found.Select(f => f.Address).SequenceEqual(_detected.Select(d => d.Address));
            _detected = found;
            // Not while the list is open: it would close under the pointer. The next opening shows it.
            if (changed && !IsDisposed && !_foreground.DroppedDown) FillMainCameras();
        }
        catch (Exception ex) { _app.Log.Warn("Listing cameras failed: " + ex.Message); }
        finally { _detecting = false; }
    }

    /// <summary>
    /// Saved main cameras first, then cameras on this PC that aren't saved yet ("new"): picking one saves it.
    /// So a webcam you've just plugged in is one click away, as in setup.
    /// </summary>
    private void FillMainCameras()
    {
        var s = _app.Settings;
        var saved = s.MainCameras.Select(c => new Choice(c.Id, $"{c.Name}  ·  {Sources.KindText(c)}"));
        var savedAddresses = s.MainCameras.Where(c => c.IsLocal).Select(c => c.Address).ToHashSet();
        var fresh = _detected.Where(d => !savedAddresses.Contains(d.Address))
            .Select(d => new Choice(Detected + d.Kind + ":" + d.Address, $"{d.Display}  ·  Camera on this PC  ·  new"));
        bool was = _loading;
        _loading = true;
        try { Fill(_foreground, saved.Concat(fresh), s.ForegroundCameraId, "No main camera"); }
        finally { _loading = was; }
    }

    private CameraDefinition? SelectedMain => _app.Settings.FindCamera((_foreground.SelectedItem as Choice)?.Id);

    private void UpdateSourceButtons()
    {
        _mainEdit.Enabled = _mainRemove.Enabled = SelectedMain is not null;
    }

    private void AddSource(SourceRole role)
    {
        var added = Sources.Add(this, _app, role);
        if (added is not null)
        {
            if (role == SourceRole.Main) _app.SetForeground(added.Id);
            else if (!added.IsBackup) _app.SetBackground(added.Id);
        }
        LoadFromSettings();
    }

    private void EditSource(CameraDefinition? source)
    {
        if (source is null) return;
        Sources.Edit(this, _app, source);
        LoadFromSettings();
    }

    private void RemoveSource(CameraDefinition? source)
    {
        if (source is null) return;
        Sources.Remove(this, _app, source);
        LoadFromSettings();
    }

    private void MoveBackground(CameraDefinition bg, int delta)
    {
        _app.MoveSource(bg.Id, delta);
        LoadFromSettings();
    }

    /// <summary>Shows the Background tab (Add background… in the tray menu).</summary>
    public void ShowBackgrounds() => _tabs.SelectedIndex = 1;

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

    public void ShowCleanPlate()
    {
        if (_app.Settings.ForegroundCameraId is null)
        {
            MessageBox.Show(this, "Choose a main camera first.", "Capture empty room", MessageBoxButtons.OK, MessageBoxIcon.Information);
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
            _plateStatus.Text = "No pictures for this main camera yet. Click Add….";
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
            PlateLibrary.Reason.FirstPicture => "Tip: a picture of the empty room makes the cut-out cleaner and faster.",
            PlateLibrary.Reason.NewTimeOfDay => $"The room looks different this {when}. Add an empty-room picture for the {when}?",
            _ => "The room doesn't match your empty-room pictures any more. Add one for how it looks now?",
        };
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

    /// <summary>
    /// Why the background in use isn't showing, for the Background tab: null while it's fine, or when the
    /// backup is chosen on purpose. Same words as the Mac app.
    /// </summary>
    internal static string? BackgroundProblem(PipelineStatus st, AppSettings s)
    {
        if (st.BackgroundMode != BackgroundMode.Fallback || s.FindCamera(s.BackgroundCameraId) is not { } bg) return null;
        var what = st.Background == SourceState.Failed ? $"{bg.Name} is offline." : $"{bg.Name} isn't connecting.";
        var why = SourceProblems.Explain(st.BackgroundError, "Options › Open log folder") is { } plain ? " " + plain : "";
        var then = s.AutomaticRecovery ? " The backup is shown until it's back." : " The backup is shown; reconnecting by itself is off.";
        return what + why + then;
    }

    /// <summary>Says on the Background tab why the background in use dropped, with Reconnect now and a way to fix it.</summary>
    private void ShowBackgroundProblem(PipelineStatus st)
    {
        var text = BackgroundProblem(st, _app.Settings);
        _bgProblem.Visible = text is not null;
        if (text is null) return;
        if (_bgProblemText.Text != text) _bgProblemText.Text = text;
        bool wyze = _app.Settings.FindCamera(_app.Settings.BackgroundCameraId)?.Kind == CameraKind.Wyze;
        // A Wyze camera's address comes from the account: signing in again refreshes it. Others: fix the address or password.
        _bgFix.Text = wyze ? "Sign in to Wyze again…" : "Edit…";
        _bgFix.AccessibleName = wyze ? "Sign in to Wyze again" : "Edit the background";
    }

    private async Task FixBackgroundAsync()
    {
        if (_app.Settings.FindCamera(_app.Settings.BackgroundCameraId) is not { } bg) return;
        if (bg.Kind == CameraKind.Wyze)
        {
            using (var dlg = new WyzeAccountForm(_app, SourceRole.Background)) dlg.ShowDialog(this);
            await _app.RefreshWyzeCamerasAsync(); // picks up a new IP address from the account
        }
        else Sources.Edit(this, _app, bg);
        _app.ReconnectBackground();
        LoadFromSettings();
    }

    private void ShowStatus(PipelineStatus st)
    {
        var s = _app.Settings;
        _statusFg.Text = s.FindCamera(s.ForegroundCameraId) is { } main
            ? $"Main camera: {main.Name} · {Describe(st.Foreground, st.ForegroundError)}"
            : "Main camera: none";
        var name = s.FindCamera(s.BackgroundCameraId)?.Name;
        _statusBg.Text = st.BackgroundMode switch
        {
            BackgroundMode.Live when st.ShowingDaylight => $"Background: {name} · daytime recording (the camera is in night mode)",
            BackgroundMode.Live => $"Background: {name} · live",
            BackgroundMode.Fallback => $"Background: {name} · {Describe(st.Background ?? SourceState.Idle, null)}, showing the backup",
            _ => $"Background: {s.Backup?.Name ?? Gradient} (backup)",
        };
        _statusBg.ToolTipText = st.BackgroundError; // the reason, when there is one
        ShowBackgroundProblem(st);
        _statusEngine.Text = $"{st.OutputFps:0} fps · " + st.Method switch
        {
            CutoutMethod.EmptyRoomOnly => $"empty room only ({st.ActivePlate})",
            CutoutMethod.AiAndEmptyRoom => $"{st.Segmenter} + empty room ({st.ActivePlate})",
            CutoutMethod.None => "cut-out off",
            _ => st.Segmenter,
        } + (st.EffectsDevice is null ? "" : " · effects on GPU");
        if (st.CleanPlate != _plateState || st.ActivePlate != _shownActivePlate)
        {
            _plateState = st.CleanPlate;
            _shownActivePlate = st.ActivePlate;
            UpdatePlateStatus();
        }
        _preview.Overlay = st.BackgroundMode == BackgroundMode.Fallback ? "Background offline: showing the backup until it's back" : null;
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
