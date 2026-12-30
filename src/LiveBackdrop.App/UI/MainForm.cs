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
/// The main window, laid out as a Windows 11 app: the main cameras and backgrounds in a navigation pane
/// at the left, a command bar across the top (Cut me out, Be right back, Turn camera on), the preview filling
/// the middle, and Look in a pane at the right that the command bar shows and hides. Things set once are in
/// the Settings window. Every control applies immediately.
/// </summary>
public sealed class MainForm : Form
{
    private readonly AppController _app;
    private readonly PreviewControl _preview = new() { Dock = DockStyle.Fill };
    // Not shown: it holds the choice of main camera for the rows in the navigation pane, as it did as a list.
    private readonly ComboBox _foreground = new() { AccessibleName = "Main camera", DropDownStyle = ComboBoxStyle.DropDownList, Width = 320 };
    private readonly StackList _mainRows = new() { AccessibleName = "Main camera" };
    // One row per background: choosing it uses it; its "…" menu edits it without switching.
    private readonly StackList _background = new() { AccessibleName = "Backgrounds" };
    private readonly Label _noMain = new() { Text = "None yet. Click + to add the camera that points at you.", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(14, 2, 8, 6), MaximumSize = new Size(230, 0), Visible = false };
    // Shown under the rows only while the background in use is down: why, and what to do about it.
    private readonly Label _bgProblemText = new() { AutoSize = true, MaximumSize = new Size(220, 0), ForeColor = Fluent.Critical, Margin = new Padding(0, 6, 0, 2) };
    private readonly Button _bgFix = new() { AutoSize = true };
    private readonly FlowLayoutPanel _bgProblem = new() { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Visible = false, Margin = new Padding(14, 6, 8, 4) };
    private readonly ComboBox _backup = new() { AccessibleName = "Backup", DropDownStyle = ComboBoxStyle.DropDownList, Width = 280 };
    private readonly LabeledSlider _blur = new("Blur", 0, 100, "%");
    private readonly FluentToggle _removal = new("Cut me out", Fluent.Person);
    private readonly CheckBox _recovery = new() { Text = "Reconnect a background that drops, by itself", AutoSize = true };
    private readonly CheckBox _alwaysDay = new() { Text = "Always daylight", AutoSize = true };
    private readonly FluentButton _awayButton = new("Be right back", Fluent.Away);
    private readonly FluentToggle _hide = new("Hide me", Fluent.Hide) { AccessibleName = "Hide me" };
    private readonly ComboBox _awayStyle = new() { AccessibleName = "Be right back style", DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, Items = { "A \"Be right back\" card over the background", "Freeze the picture" } };
    private readonly System.Windows.Forms.Timer _awayTyping = new() { Interval = 400 };
    private readonly TextBox _awayMessage = new() { AccessibleName = "Be right back message", Width = 300, PlaceholderText = "Optional message, e.g. Back in 5 minutes" };
    private readonly CheckBox _hideOthers = new() { Text = "Hide people walking behind me", AutoSize = true };
    private readonly Label _dayStatus = Ui.Hint("");
    private readonly LinkLabel _dayForget = new() { Text = "Record a new one", AutoSize = true, Visible = false };
    private readonly CheckBox _mirror = new() { Text = "Mirror me (like looking in a mirror)", AutoSize = true };
    private readonly LabeledSlider _smoothing = new("Edge smoothing", 0, 95);
    private readonly LabeledSlider _feather = new("Edge softness", 0, 10);
    private readonly ComboBox _cutoutMode = new() { AccessibleName = "Cut-out method", DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly ListBox _plateList = new() { AccessibleName = "Empty-room pictures", Width = 360, Height = 76, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
    private readonly Label _coverage = new() { AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = SystemColors.GrayText };
    private readonly Label _plateStatus = new() { AutoSize = true, MaximumSize = new Size(560, 0), Margin = new Padding(0, 2, 0, 4) };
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
    private readonly FluentButton _start = new("Turn camera on", Fluent.Video) { Accent = true };
    private readonly FluentToggle _lookToggle = new("Look", Fluent.Pane) { IconOnly = true };
    private readonly FluentButton _settingsButton = new("Settings", Fluent.Settings) { IconOnly = true };
    private readonly Label _statusFg = StatusText();
    // Takes what's left of the line and is cut short there, so a narrow window doesn't push it off the edge.
    private readonly Label _statusBg = StatusText();
    private readonly Label _statusCam = new() { AutoSize = true, ForeColor = Fluent.SecondaryText, Location = new Point(16, 30) };
    private readonly Label _statusEngine = StatusText();
    private static Label StatusText() => new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 0, 18, 2) };
    private readonly Panel _modelBanner = new() { Dock = DockStyle.Top, Height = 40, Visible = false, BackColor = Color.FromArgb(255, 244, 206), Padding = new Padding(8) };
    private readonly Label _modelText = new() { AutoSize = true, MaximumSize = new Size(560, 0), Text = "The cut-out needs a one-time 15 MB AI model download (runs locally — no video leaves this PC).", Margin = new Padding(0, 6, 8, 0) };
    private readonly Button _modelButton = new() { Text = "Download", AutoSize = true };
    private readonly OptionsPanel _options;
    private readonly Panel _look = new() { Dock = DockStyle.Right, BackColor = Fluent.Layer, AutoScroll = true, AccessibleName = "Look" };
    private readonly Splitter _lookEdge;
    private SettingsForm? _settings;

    private bool _loading;

    public MainForm(AppController app)
    {
        _app = app;
        Text = "LiveBackdrop";
        Icon = AppIcons.Idle;
        Font = Fluent.Body();
        BackColor = Fluent.Layer;
        // Fit smaller screens (1024×768 laptops, 150% scaling) instead of hanging off the edge.
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new Size(Math.Min(1000, work.Width), Math.Min(640, work.Height));
        Size = new Size(Math.Min(1240, work.Width), Math.Min(760, work.Height));
        StartPosition = FormStartPosition.CenterScreen;
        Fluent.BlendTitleBar(this, Fluent.Layer);
        _options = new OptionsPanel(app);

        // ---- Look: the pane at the right, shown and hidden from the command bar ----
        var look = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Location = new Point(14, 8), BackColor = Fluent.Layer,
        };
        look.Controls.Add(new Label { Text = "Look", AutoSize = true, Font = Fluent.Heading(14f), ForeColor = Fluent.Text, Margin = new Padding(2, 4, 0, 12) });
        look.Controls.Add(Card.Group("Background", null, new Control[] { _blur, _bgColourLink }.Concat(_bgColourSliders).ToArray()));
        look.Controls.Add(Card.Group("You",
            "Matching the light nudges your brightness and colour towards the scene behind you. Window depth shifts the scene a little when you move your head, as if seen through a window.",
            new Control[] { _mirror, _hideOthers, _relight, _parallax, _fgColourLink }.Concat(_fgColourSliders).ToArray()));
        look.Controls.Add(Card.Group("Edges", null, _smoothing, _feather));
        look.Controls.Add(Card.Group("Be right back", "Ctrl+Alt+B, or Be right back in the command bar, hides you when you step away. Press it again when you're back.",
            _awayStyle, _awayMessage));
        var reset = new Button { Text = "Reset look", AutoSize = true };
        reset.Click += (_, _) => ResetLook();
        _undoReset.Click += (_, _) => UndoReset();
        look.Controls.Add(Ui.Row(reset, _undoReset));
        _bgColourLink.LinkClicked += (_, _) => ShowColour(_bgColourLink, _bgColourSliders, !_bgColourSliders[0].Visible);
        _fgColourLink.LinkClicked += (_, _) => ShowColour(_fgColourLink, _fgColourSliders, !_fgColourSliders[0].Visible);
        ShowColour(_bgColourLink, _bgColourSliders, false);
        ShowColour(_fgColourLink, _fgColourSliders, false);
        _look.Controls.Add(look);
        _look.Width = _app.Settings.SettingsPanelWidth;
        _look.Resize += (_, _) => Card.FitColumn(look, _look.ClientSize.Width - 28 - SystemInformation.VerticalScrollBarWidth);

        // ---- Set once, so in Settings › Camera: the empty room, the cut-out method, the backup, daylight ----
        var capture = new Button { Text = "Add…", AutoSize = true };
        capture.Click += (_, _) => ShowCleanPlate();
        _renamePlate.Click += (_, _) => RenameSelectedPlate();
        _removePlate.Click += (_, _) => RemoveSelectedPlate();
        _plateList.SelectedIndexChanged += (_, _) => _renamePlate.Enabled = _removePlate.Enabled = _plateList.SelectedIndex >= 0;
        _options.Camera.Controls.Add(Card.Group("The empty room",
            "Photograph the room with nobody in it and LiveBackdrop knows exactly what to remove, like a green screen. Add a picture for each time of day or lighting; the best match is used automatically.",
            _plateList, Ui.Row(capture, _renamePlate, _removePlate), _coverage, _plateStatus, _suggestPlates));
        _options.Camera.Controls.Add(Card.Group("Cutting you out",
            "Automatic uses the empty room alone when it matches the AI closely (much faster), both together when it doesn't, and the AI alone when the room no longer matches any picture. Trust is how much the empty room may overrule the AI; raise the tolerance if bits of the room show through, lower it if parts of you disappear.",
            Ui.Labeled("Method", _cutoutMode), _plateStrength, _plateTolerance));
        _options.Camera.Controls.Add(Card.Group("Backgrounds",
            "The backup is shown with Ctrl+Alt+0, and whenever a background drops, until it's back. Any picture or video in your backgrounds can be the backup.",
            Ui.Labeled("Backup", _backup), _recovery));
        _options.Camera.Controls.Add(Card.Group("Daylight",
            "When a background camera switches to night vision, show a daytime recording of it instead. LiveBackdrop records one by itself when the light is good.",
            _alwaysDay, _dayStatus, _dayForget));

        // ---- The navigation pane: what's in front of the camera, and what's behind you ----
        var reconnect = new Button { Text = "Reconnect now", AutoSize = true };
        reconnect.Click += (_, _) => _app.ReconnectBackground();
        _bgFix.Click += async (_, _) => await FixBackgroundAsync();
        _bgProblem.Controls.Add(_bgProblemText);
        _bgProblem.Controls.Add(Ui.Row(reconnect, _bgFix));
        var mainHeader = new NavHeader("Main camera", "Add a main camera", () => AddSource(SourceRole.Main));
        var bgHeader = new NavHeader("Backgrounds", "Add a background", () => AddSource(SourceRole.Background));
        _rowTips.SetToolTip(mainHeader.AddButton, "Add a main camera");
        _rowTips.SetToolTip(bgHeader.AddButton, "Add a background");
        var navList = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Location = new Point(0, 0), BackColor = Fluent.Layer, Margin = new Padding(0),
        };
        navList.Controls.AddRange(new Control[] { mainHeader, _mainRows, _noMain, bgHeader, _background, _bgProblem });
        var nav = new Panel { Dock = DockStyle.Left, Width = Math.Min(Fluent.Scaled(this, 268), 330), BackColor = Fluent.Layer, AutoScroll = true, AccessibleName = "Sources", Padding = new Padding(0, 0, 0, 12) };
        nav.Controls.Add(navList);
        void FitNav()
        {
            int w = nav.ClientSize.Width - 8;
            mainHeader.Width = bgHeader.Width = w - 8;
            _mainRows.FitTo(w);
            _background.FitTo(w);
        }
        nav.Resize += (_, _) => FitNav();
        _mainRows.ControlAdded += (_, _) => FitNav();
        _background.ControlAdded += (_, _) => FitNav();

        // ---- The command bar, under the title bar: the title and the camera's state, then the actions ----
        _rowTips.SetToolTip(_removal, "Puts the background behind you. Off: meeting apps see your main camera as it is. Ctrl+Alt+R switches it during a meeting.");
        _rowTips.SetToolTip(_awayButton, "Hides you while you step away (Ctrl+Alt+B)");
        _rowTips.SetToolTip(_hide, "Shows only the background, without you, for when the view matters more (Ctrl+Alt+H)");
        _rowTips.SetToolTip(_lookToggle, "Show or hide Look");
        _rowTips.SetToolTip(_settingsButton, "Settings");
        _lookToggle.Checked = _app.Settings.LookPanelVisible;
        _lookToggle.AccessibleName = "Look";
        _settingsButton.Click += (_, _) => ShowSettings();
        var actions = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Fluent.Layer, Anchor = AnchorStyles.Top | AnchorStyles.Right };
        var rule = new Panel { Width = 1, Height = 22, BackColor = Fluent.CardBorder, Margin = new Padding(8, 5, 4, 0) };
        actions.Controls.AddRange(new Control[] { _removal, _hide, _awayButton, _start, rule, _lookToggle, _settingsButton });
        var appTitle = new Label { Text = "LiveBackdrop", AutoSize = true, Font = Fluent.Body(10f, FontStyle.Bold), ForeColor = Fluent.Text, Location = new Point(16, 9) };
        var bar = new Panel { Dock = DockStyle.Top, Height = 56, BackColor = Fluent.Layer };
        bar.Controls.Add(appTitle);
        bar.Controls.Add(_statusCam);
        bar.Controls.Add(actions);
        void PlaceActions() => actions.Location = new Point(bar.ClientSize.Width - actions.Width - 12, (bar.Height - actions.Height) / 2);
        bar.Resize += (_, _) => PlaceActions();
        actions.SizeChanged += (_, _) => PlaceActions();

        // ---- The stage: the preview, as large as the window allows, on a sheet with rounded corners ----
        FitBanner(_modelBanner, Ui.Row(_modelText, _modelButton));
        var bannerCapture = new Button { Text = "Capture now…", AutoSize = true };
        var bannerLater = new Button { Text = "Not now", AutoSize = true };
        var bannerNever = new Button { Text = "Don't ask again", AutoSize = true };
        bannerCapture.Click += (_, _) => { _plateBanner.Visible = false; ShowCleanPlate(); };
        bannerLater.Click += (_, _) => { _plateBanner.Visible = false; _app.SnoozeCleanPlateSuggestion(); };
        bannerNever.Click += (_, _) => { _plateBanner.Visible = false; Effects(s => s.SuggestCleanPlates = false); LoadFromSettings(); };
        FitBanner(_plateBanner, Ui.Row(_plateBannerText, bannerCapture, bannerLater, bannerNever));
        _modelButton.Click += async (_, _) => await DownloadModelAsync();

        // Side by side where they fit; otherwise on the next line rather than cut off.
        var status = new FlowLayoutPanel { BackColor = Fluent.Content, Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(16, 2, 0, 4), AccessibleName = "Status" };
        status.Controls.AddRange(new Control[] { _statusFg, _statusBg, _statusEngine });
        status.SizeChanged += (_, _) => { foreach (Control c in status.Controls) c.MaximumSize = new Size(Math.Max(100, status.Width - 34), 0); };
        var previewFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 8), BackColor = Fluent.Content };
        previewFrame.Controls.Add(_preview);
        _preview.Resize += (_, _) =>
        {
            if (_preview.Width < 4 || _preview.Height < 4) return;
            using var path = Fluent.Rounded(new Rectangle(0, 0, _preview.Width, _preview.Height), 8);
            _preview.Region = new Region(path);
        };
        var stage = new Panel { Dock = DockStyle.Fill, BackColor = Fluent.Content };
        stage.Controls.Add(previewFrame);
        stage.Controls.Add(_modelBanner);
        stage.Controls.Add(_plateBanner);
        stage.Controls.Add(status);
        // Windows 11 lays the content on the base layer as a sheet: a hairline marks its edge.
        stage.Paint += (_, e) => { using var pen = new Pen(Fluent.CardBorder); e.Graphics.DrawLine(pen, 0, 0, stage.Width, 0); e.Graphics.DrawLine(pen, 0, 0, 0, stage.Height); };

        // Drag the edge between the preview and Look to make Look wider; the preview scales to what's left.
        // The width is remembered (double-click the edge to reset it).
        _lookEdge = new Splitter
        {
            Dock = DockStyle.Right, Width = 6, MinSize = AppSettings.MinSettingsPanelWidth, MinExtra = 320, BackColor = Fluent.Layer,
            AccessibleName = "Look pane width", Cursor = Cursors.SizeWE,
        };
        _rowTips.SetToolTip(_lookEdge, "Drag to make Look wider or narrower");
        _lookEdge.SplitterMoved += (_, _) => RememberPanelWidth(_look.Width);
        _lookEdge.DoubleClick += (_, _) => { _look.Width = AppSettings.DefaultSettingsPanelWidth; RememberPanelWidth(_look.Width); };
        _lookToggle.CheckedChanged += (_, _) => ShowLook(_lookToggle.Checked, remember: true);

        // Controls dock last-added first: the command bar spans the window, then the panes, then the stage.
        Controls.Add(stage);
        Controls.Add(_lookEdge);
        Controls.Add(_look);
        Controls.Add(nav);
        Controls.Add(bar);
        ShowLook(_app.Settings.LookPanelVisible, remember: false);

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
        };
        _backup.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            Own(() => _app.SetBackup((_backup.SelectedItem as Choice)?.Id));
            BeginInvoke(LoadFromSettings); // the background list names the backup; not mid-selection
        };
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
        _hide.Checked = _app.Hidden;
        _hide.CheckedChanged += (_, _) => _app.SetHidden(_hide.Checked);
        _app.HiddenChanged += UpdateHideButton;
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
            // The text wraps to what the buttons leave, so a narrow window doesn't cut it off.
            if (row.Controls.Count > 0 && row.Controls[0] is Label text && banner.Width > 0)
            {
                int buttons = row.Controls.Cast<Control>().Skip(1).Sum(c => c.Width + c.Margin.Horizontal);
                text.MaximumSize = new Size(Math.Max(120, banner.ClientSize.Width - banner.Padding.Horizontal - buttons - text.Margin.Horizontal - 4), 0);
            }
            row.Location = new Point(banner.Padding.Left, banner.Padding.Top);
            int h = row.PreferredSize.Height + banner.Padding.Vertical;
            if (banner.Height != h) banner.Height = h;
        }
        row.SizeChanged += (_, _) => Fit();
        banner.VisibleChanged += (_, _) => Fit();
        banner.Resize += (_, _) => Fit();
        Fit();
    }

    private void UpdateHideButton() => _hide.Checked = _app.Hidden;

    private void UpdateAwayButton()
    {
        _awayButton.Text = _app.Away ? "I'm back" : "Be right back";
        _awayButton.Accent = _app.Away; // filled while you're away, so it's plain you are
    }

    private void UpdateDaylight()
    {
        var at = _app.DaylightRecordedAt;
        _dayStatus.Text = _app.Settings.BackgroundCameraId is null ? "Choose a background first: the backup has no daytime recording."
            : at is { } t ? $"Daytime recording from {t:ddd d MMM, HH:mm}. It's refreshed weekly."
            : "No daytime recording yet: one is made automatically the first time the light is good while LiveBackdrop is running.";
        _dayStatus.Visible = _alwaysDay.Checked; // after the text: a card shows a line when its text changes
        _dayForget.Visible = _alwaysDay.Checked && at is not null;
    }

    private void OnCameraUsage()
    {
        // Under the window's title, as the state of the one thing that matters: is the camera on, and who's watching.
        _statusCam.Text = !_app.VirtualCameraOn ? "Camera off"
            : _app.VirtualCameraInUse switch
            {
                true => "In use by " + (_app.VirtualCameraUser ?? "an app"),
                false when _app.VirtualCameraOnStandby => "Camera ready: starts when an app uses it",
                false => "Camera on, not in use",
                null => "Camera on",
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
            _settings?.Quit();
            _settings?.Dispose();
            _options.Dispose();
            foreach (var m in _rowMenus) m.Dispose();
            _app.FrameReady -= _preview.Submit;
            _app.StatusChanged -= ShowStatus;
            _app.SettingsChanged -= OnExternalSettingsChange;
            _app.CleanPlateSuggested -= ShowPlateSuggestion;
            _app.VirtualCameraUsageChanged -= OnCameraUsage;
            _app.StandbyChanged -= OnCameraUsage;
            _app.DaylightChanged -= UpdateDaylight;
            _app.AwayChanged -= UpdateAwayButton;
            _app.HiddenChanged -= UpdateHideButton;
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

    /// <summary>
    /// The backgrounds in shortcut order, the backup (Ctrl+Alt+0) last. Choosing a row uses it; its "…"
    /// (or a right-click, Shift+F10 or the menu key) edits, moves or removes it without switching to it.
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
        _background.Controls.Clear();
        if (IsHandleCreated) BeginInvoke(() => { foreach (var c in old) c.Dispose(); foreach (var m in oldMenus) m.Dispose(); });
        for (int i = 0; i < order.Count; i++)
            AddBackgroundRow(order[i], i < 9 ? $"Ctrl+Alt+{i + 1}" : "", order[i].Id == s.BackgroundCameraId, i, order.Count);
        AddBackgroundRow(s.Backup, "Ctrl+Alt+0", s.BackgroundCameraId is null, -1, order.Count);
        _background.ResumeLayout();
    }

    /// <summary>One background: its picture, "Garden" over "Stream", and Ctrl+Alt+1. A null source is the built-in gradient.</summary>
    private void AddBackgroundRow(CameraDefinition? source, string shortcut, bool inUse, int index, int count)
    {
        bool backup = source is null || source.IsBackup;
        var name = source?.Name ?? Gradient;
        var kind = source is null ? "Built in" : Sources.KindText(source);
        var label = $"{name}  ·  {kind}{(backup ? "  ·  backup" : "")}";
        // All rows share one container, so Windows groups the radio buttons (arrow keys move between them).
        var use = new NavRow(NavRow.GlyphFor(source), name, kind)
        {
            Thumbnail = NavRow.ThumbnailFor(source), Trailing = shortcut, Badge = backup ? "Backup" : null,
            Checked = inUse, AccessibleName = $"{label}, {shortcut}",
        };
        use.CheckedChanged += (_, _) =>
        {
            if (_loading || !use.Checked) return;
            // The backup row (or the built-in gradient) means "no other background".
            Own(() => _app.SetBackground(backup ? null : source!.Id));
            UpdateDaylight();
        };
        _background.Controls.Add(use);
        if (source is null) return;

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("&Edit…", null, (_, _) => EditSource(source)));
        if (!backup)
        {
            menu.Items.Add(new ToolStripMenuItem("Move &up", null, (_, _) => MoveBackground(source, -1)) { Enabled = index > 0 });
            menu.Items.Add(new ToolStripMenuItem("Move &down", null, (_, _) => MoveBackground(source, +1)) { Enabled = index < count - 1 });
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("&Remove…", null, (_, _) => RemoveSource(source)));
        _rowMenus.Add(menu);
        use.ContextMenuStrip = menu; // the "…", a right-click, Shift+F10 or the menu key
        use.AccessibleDescription = "Shift+F10 to edit, move or remove";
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
            if (found.Count == 0 && _app.Settings.MainCameras.Count == 0)
            {
                var why = await CameraCheck.WhyNoneAsync(_app);
                if (!IsDisposed) _noMain.Text = why;
            }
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
        FillMainRows();
    }

    /// <summary>The main cameras in the navigation pane: saved ones, then cameras on this PC not saved yet ("New": choosing one saves it).</summary>
    private void FillMainRows()
    {
        _mainRows.SuspendLayout();
        var old = _mainRows.Controls.Cast<Control>().ToList();
        _mainRows.Controls.Clear();
        if (IsHandleCreated) BeginInvoke(() => { foreach (var c in old) { c.ContextMenuStrip?.Dispose(); c.Dispose(); } });
        foreach (var choice in _foreground.Items.Cast<Choice>().Where(c => c.Id is not null))
        {
            var saved = _app.Settings.FindCamera(choice.Id);
            var found = saved is null ? _detected.FirstOrDefault(d => Detected + d.Kind + ":" + d.Address == choice.Id) : null;
            var row = new NavRow(Fluent.Webcam, saved?.Name ?? found?.Display ?? choice.Text, saved is not null ? Sources.KindText(saved) : "Camera on this PC")
            {
                Glyph = saved is not null ? NavRow.GlyphFor(saved) : Fluent.Webcam,
                Badge = saved is null ? "New" : null,
                Checked = choice.Id == _app.Settings.ForegroundCameraId,
                AccessibleName = saved is not null ? $"{saved.Name}, main camera" : $"{found?.Display ?? choice.Text}, camera on this PC, not added yet",
            };
            var pick = choice;
            row.CheckedChanged += (_, _) =>
            {
                if (_loading || !row.Checked) return;
                _foreground.SelectedItem = pick; // saves a new camera, then uses it
            };
            if (saved is not null)
            {
                var source = saved;
                var menu = new ContextMenuStrip();
                menu.Items.Add(new ToolStripMenuItem("&Edit…", null, (_, _) => EditSource(source)));
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(new ToolStripMenuItem("&Remove…", null, (_, _) => RemoveSource(source)));
                row.ContextMenuStrip = menu;
                row.AccessibleDescription = "Shift+F10 to edit or remove";
            }
            _mainRows.Controls.Add(row);
        }
        _noMain.Visible = _mainRows.Controls.Count == 0;
        _mainRows.ResumeLayout();
    }

    private CameraDefinition? SelectedMain => _app.Settings.FindCamera((_foreground.SelectedItem as Choice)?.Id);

    private async void AddSource(SourceRole role)
    {
        try
        {
            var added = await Sources.AddAsync(this, _app, role);
            if (added is not null)
            {
                if (role == SourceRole.Main) _app.SetForeground(added.Id);
                else if (!added.IsBackup) _app.SetBackground(added.Id);
            }
        }
        catch (Exception ex) { _app.Log.Warn("Adding a source failed: " + ex.Message); }
        if (!IsDisposed) LoadFromSettings();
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

    /// <summary>Add background… in the tray menu.</summary>
    public void AddBackground() => AddSource(SourceRole.Background);

    /// <summary>Add main camera… in the tray menu.</summary>
    public void AddMainCamera() => AddSource(SourceRole.Main);

    /// <summary>The Settings window, made the first time it's wanted.</summary>
    public SettingsForm Settings
    {
        get
        {
            if (_settings is null || _settings.IsDisposed)
            {
                _options.LoadFromSettings();
                _settings = new SettingsForm(_options);
            }
            return _settings;
        }
    }

    /// <summary>Opens Settings, at <paramref name="page"/> (0 General, 1 Camera, 2 Accounts, 3 Advanced) or where it was left.</summary>
    public void ShowSettings(int? page = null) => Settings.Open(page);

    /// <summary>Shows or hides the Look pane; the preview takes the room.</summary>
    private void ShowLook(bool show, bool remember)
    {
        _look.Visible = _lookEdge.Visible = show;
        if (_lookToggle.Checked != show) _lookToggle.Checked = show;
        _lookToggle.AccessibleDescription = show ? "Look is showing" : "Look is hidden";
        if (!remember || _app.Settings.LookPanelVisible == show) return;
        _app.Settings.LookPanelVisible = show; // remembered, like the pane's width
        _app.SaveNow();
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

    private void Effects(Action<AppSettings> change)
    {
        if (_loading) return;
        change(_app.Settings);
        Own(_app.ApplyEffects);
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
        _start.Text = on ? "Turn camera off" : "Turn camera on";
        _start.Accent = !on; // the window's main action while the camera is off
        Icon = on ? AppIcons.Live : AppIcons.Idle;
    }

    /// <summary>
    /// Why the background in use isn't showing, for the Background tab: null while it's fine, or when the
    /// backup is chosen on purpose. Same words as the Mac app.
    /// </summary>
    internal static string? BackgroundProblem(PipelineStatus st, AppSettings s)
    {
        if (st.BackgroundMode != BackgroundMode.Fallback || s.FindCamera(s.BackgroundCameraId) is not { } bg) return null;
        return SourceProblems.Describe(bg.Name, bg.Kind, st.Background == SourceState.Failed, st.BackgroundError, s.AutomaticRecovery, "Settings › General › Open log folder");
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
        _rowTips.SetToolTip(_statusBg, st.BackgroundError); // the reason, when there is one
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
