using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Pipeline;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Host;

namespace LiveBackdrop.Mac.UI;

/// <summary>
/// The main window, as on Windows: the live preview on the left, the controls
/// on the right, "Start Virtual Camera" at the bottom. Every change applies at once.
/// </summary>
internal sealed class MainWindow : Window
{
    private readonly AppController _app;
    private readonly PreviewView _preview = new();
    private readonly ComboBox _foreground = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    // One row per background: a radio button uses it, the "…" menu edits it without switching.
    private readonly StackPanel _background = new() { Spacing = 0 };
    // Shown under the rows only while the background in use is down: why, and what to do about it.
    private readonly TextBlock _bgProblemText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _bgFix = new();
    private readonly StackPanel _bgProblem = new() { Spacing = 4, Margin = new Thickness(0, 6, 0, 2), IsVisible = false };
    private readonly TextBlock _backupMissing = Ui.Hint("");
    private readonly ComboBox _backup = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _mainEdit = new() { Content = "Edit…" }, _mainRemove = new() { Content = "Remove" };
    private readonly LabeledSlider _blur = new("Blur", 0, 100, "%");
    private readonly CheckBox _removal = Ui.Check(Texts.CutOut);
    private readonly CheckBox _hide = Ui.Check("Hide me");
    private readonly CheckBox _recovery = Ui.Check("Reconnect a background that drops, by itself");
    private readonly CheckBox _alwaysDay = Ui.Check("Always daylight");
    private readonly TextBlock _dayStatus = Ui.Hint("");
    private readonly Button _dayForget = new() { Content = "Record a new one", IsVisible = false };
    private readonly CheckBox _hideOthers = Ui.Check("Hide people walking behind me");
    private readonly CheckBox _mirror = Ui.Check("Mirror me (like looking in a mirror)");
    private readonly ComboBox _cutoutMode = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ListBox _plateList = new() { Height = 90 };
    private readonly TextBlock _coverage = Ui.Hint("");
    private readonly TextBlock _plateStatus = Ui.Text();
    private readonly CheckBox _suggestPlates = Ui.Check("Suggest new pictures as the light changes");
    private readonly LabeledSlider _smoothing = new("Edge smoothing", 0, 95);
    private readonly LabeledSlider _feather = new("Edge softness", 0, 10);
    private readonly LabeledSlider _plateStrength = new("How much to trust the empty room", 0, 100, "%");
    private readonly LabeledSlider _plateTolerance = new("Room-match tolerance", 0, 100);
    private readonly LabeledSlider _bgBrightness = new("Brightness", -100, 100);
    private readonly LabeledSlider _bgContrast = new("Contrast", -100, 100);
    private readonly LabeledSlider _bgSaturation = new("Saturation", -100, 100);
    private readonly LabeledSlider _bgWarmth = new("Warmth", -100, 100);
    private readonly LabeledSlider _fgBrightness = new("My brightness", -100, 100);
    private readonly LabeledSlider _fgSaturation = new("My saturation", -100, 100);
    private readonly LabeledSlider _relight = new("Match the background's light", 0, 100, "%");
    private readonly LabeledSlider _parallax = new("Window depth", 0, 100, "%");
    private readonly ComboBox _awayStyle = new() { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = new[] { "A \"Be right back\" card over the background", "Freeze the picture" } };
    private readonly TextBox _awayMessage = new() { Watermark = "Optional message, e.g. Back in 5 minutes" };
    private readonly DispatcherTimer _awayTyping = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly Button _start = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Height = 40, FontWeight = FontWeight.Bold, Foreground = Brushes.White };
    // The colour sliders, folded away until wanted (opened by themselves when one isn't at 0).
    private readonly Expander _bgColour = new() { Header = "Colour", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Expander _fgColour = new() { Header = "Colour", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Button _plateRename = new() { Content = "Rename…", IsEnabled = false };
    private readonly Button _plateRemove = new() { Content = "Remove", IsEnabled = false };
    private readonly Button _undoReset = new() { Content = "Undo reset", IsVisible = false };
    private readonly StackPanel _mainRows = new();
    private readonly Border _sidebar = new(), _inspector = new();
    private readonly GridSplitter _handle = new();
    private readonly Avalonia.Controls.Primitives.ToggleButton _inspectorToggle = new() { Padding = new Thickness(8, 0) };
    private SettingsWindow? _settingsWindow;
    private AppSettings? _beforeReset;
    private readonly Button _awayButton = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _statusFg = new(), _statusBg = new(), _statusCam = new(), _statusEngine = new() { HorizontalAlignment = HorizontalAlignment.Right };
    private readonly Border _banner = new() { IsVisible = false, Padding = new Thickness(12, 8) };
    private readonly TextBlock _bannerText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _bannerButtons = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly OptionsView _options;

    private static readonly (CutoutMode Mode, string Text)[] CutoutModes =
    {
        (CutoutMode.Automatic, "Automatic (recommended)"),
        (CutoutMode.AiAndEmptyRoom, "AI + empty room (most accurate)"),
        (CutoutMode.EmptyRoomOnly, "Empty room only (fastest)"),
        (CutoutMode.AiOnly, "AI only"),
    };

    private sealed record Choice(string? Id, string Text) { public override string ToString() => Text; }

    private bool _loading, _ownChange, _previewHeld;
    private CleanPlateState _plateState;
    private string? _shownActivePlate;

    public MainWindow(AppController app)
    {
        _app = app;
        Title = "LiveBackdrop";
        Width = 1180;
        Height = 740;
        MinWidth = 900;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        MinWidth = 960;
        // A unified title bar and toolbar, with the sidebar showing the desktop through it, as Mac apps have.
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaChromeHints = Avalonia.Platform.ExtendClientAreaChromeHints.SystemChrome | Avalonia.Platform.ExtendClientAreaChromeHints.OSXThickTitleBar;
        ExtendClientAreaTitleBarHeightHint = 52;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.None };
        _options = new OptionsView(app, this);

        // ---- Look: the inspector at the right, shown and hidden from the toolbar ----
        _bgColour.Content = new StackPanel { Margin = new Thickness(16, 2, 0, 0), Children = { _bgBrightness, _bgContrast, _bgSaturation, _bgWarmth } };
        _fgColour.Content = new StackPanel { Margin = new Thickness(16, 2, 0, 0), Children = { _fgBrightness, _fgSaturation } };
        Ui.Name(_bgColour, "Background colour");
        Ui.Name(_fgColour, "Your colour");
        _undoReset.Click += (_, _) => UndoReset();
        var look = new StackPanel { Margin = new Thickness(14, 14, 14, 10) };
        look.Children.Add(new TextBlock { Text = "Look", FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(4, 0, 0, 12) });
        look.Children.Add(Ui.Group("Background", null, _blur, _bgColour));
        look.Children.Add(Ui.Group("You",
            "Matching the light nudges your brightness and colour towards the scene behind you. Window depth shifts the scene a little when you move your head, as if seen through a window.",
            _mirror, _hideOthers, _relight, _parallax, _fgColour));
        look.Children.Add(Ui.Group("Edges", null, _smoothing, _feather));
        look.Children.Add(Ui.Group("Be right back", "⌃⌥B, or Be Right Back in the toolbar, hides you when you step away. Press it again when you're back.",
            Ui.LabeledRow("Show", _awayStyle), _awayMessage));
        look.Children.Add(Ui.Row(Ui.Button("Reset Look", ResetLook), _undoReset));
        _awayStyle.HorizontalAlignment = HorizontalAlignment.Right;
        _awayStyle.MaxWidth = 250;

        Ui.Name(_foreground, "Main camera");
        Ui.Name(_background, "Backgrounds");
        Ui.Name(_awayStyle, "Be right back style");
        Ui.Name(_awayMessage, "Be right back message");
        Ui.Name(_preview, "Preview");
        _plateRename.Click += (_, _) => _ = RenamePlateAsync();
        _plateRemove.Click += (_, _) => _ = RemovePlateAsync();
        _plateList.SelectionChanged += (_, _) => _plateRename.IsEnabled = _plateRemove.IsEnabled = SelectedPlate is not null;

        // ---- Set once, so in Settings › Camera: the empty room, the cut-out method, the backup, daylight ----
        _cutoutMode.HorizontalAlignment = _backup.HorizontalAlignment = HorizontalAlignment.Right;
        _cutoutMode.MinWidth = _backup.MinWidth = 240;
        _options.Camera.Children.Add(Ui.Group("The empty room",
            "Photograph the room with nobody in it and LiveBackdrop knows exactly what to remove, like a green screen. Add a picture for each time of day or lighting; the best match is used automatically.",
            _plateList, Ui.Row(Ui.Button("Add…", () => _ = ShowCleanPlateAsync()), _plateRename, _plateRemove), _coverage, _plateStatus, _suggestPlates));
        _options.Camera.Children.Add(Ui.Group("Cutting you out",
            "Automatic uses the empty room alone when it matches the AI closely (much faster), both together when it doesn't, and the AI alone when the room no longer matches any picture. Trust is how much the empty room may overrule the AI; raise the tolerance if bits of the room show through, lower it if parts of you disappear.",
            Ui.LabeledRow("Method", _cutoutMode), _plateStrength, _plateTolerance));
        _options.Camera.Children.Add(Ui.Group("Backgrounds",
            "The backup is shown with ⌃⌥0, and whenever a background drops, until it's back. Any picture or video in your backgrounds can be the backup.",
            Ui.LabeledRow("Backup", _backup), _backupMissing, _recovery));
        _options.Camera.Children.Add(Ui.Group("Daylight",
            "When a background camera switches to night vision, show a daytime recording of it instead. LiveBackdrop records one by itself when the light is good.",
            _alwaysDay, _dayStatus, _dayForget));
        Ui.Name(_backup, "Backup");
        Ui.Name(_cutoutMode, "Cut-out method");
        Ui.Name(_plateList, "Empty-room pictures");

        // ---- The sidebar: what's in front of the camera, and what's behind you ----
        _bgProblem.Margin = new Thickness(16, 8, 12, 4);
        var sideList = new StackPanel
        {
            Margin = new Thickness(0, 0, 0, 12),
            Children =
            {
                SectionHeader("Main camera", "Add a main camera", () => _ = AddAsync(SourceRole.Main)),
                _mainRows,
                SectionHeader("Backgrounds", "Add a background", () => _ = AddAsync(SourceRole.Background)),
                _background, _bgProblem,
            },
        };
        var sideTop = new Border { Height = 52, Background = Brushes.Transparent };
        DockPanel.SetDock(sideTop, Dock.Top);
        _sidebar.Width = 236;
        _sidebar.BorderThickness = new Thickness(0, 0, 0.5, 0);
        _sidebar.Bind(Border.BorderBrushProperty, _sidebar.GetResourceObservable("LbHairline"));
        _sidebar.Child = new DockPanel { Children = { sideTop, new ScrollViewer { Content = sideList, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } } };
        Ui.Name(_sidebar, "Sources");
        MakeDraggable(sideTop);

        // ---- The toolbar, in the title bar: the title and the camera's state, then the actions ----
        ToolTip.SetTip(_removal, Texts.CutOutHint + " (⌃⌥R)");
        _removal.Theme = FindToggleTheme();
        _removal.Content = Labelled("person.crop.rectangle", "Cut Me Out");
        ToolTip.SetTip(_hide, "Show only the background, without you, for when the view matters more (⌃⌥H)");
        _hide.Theme = FindToggleTheme();
        _hide.Content = Labelled("eye.slash", "Hide Me");
        _inspectorToggle.Content = new SymbolIcon("sidebar.right", 15);
        _inspectorToggle.IsChecked = true; // the saved choice is applied once the layout exists
        Ui.Name(_inspectorToggle, "Hide the Look inspector");
        ToolTip.SetTip(_inspectorToggle, "Show or hide Look");
        _inspectorToggle.IsCheckedChanged += (_, _) =>
        {
            bool show = _inspectorToggle.IsChecked == true;
            ShowInspector(show);
            if (_app.Settings.LookPanelVisible == show) return;
            _app.Settings.LookPanelVisible = show; // remembered, like the panel's width
            _app.SaveNow();
        };
        foreach (var b in new Control[] { _removal, _hide, _awayButton, _start, _inspectorToggle })
        {
            b.Height = 28;
            b.VerticalAlignment = VerticalAlignment.Center;
        }
        _awayButton.HorizontalAlignment = _start.HorizontalAlignment = HorizontalAlignment.Left;
        _start.Height = 28;
        _start.FontWeight = FontWeight.Normal;
        _start.ClearValue(ForegroundProperty);
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Resources = MacLook.ToolbarToggleColours(),
            Children = { _removal, _hide, _awayButton, _start, new Border { Width = 0.5, Height = 20, Margin = new Thickness(4, 0) }, _inspectorToggle },
        };
        ((Border)actions.Children[4]).Bind(Border.BackgroundProperty, actions.GetResourceObservable("LbHairline"));
        DockPanel.SetDock(actions, Dock.Right);
        _statusCam.FontSize = 11;
        _statusCam.Margin = new Thickness(0);
        _statusCam.Bind(TextBlock.ForegroundProperty, _statusCam.GetResourceObservable("LbSecondaryText"));
        var title = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 12, 0),
            Children = { new TextBlock { Text = "LiveBackdrop", FontSize = 13, FontWeight = FontWeight.SemiBold }, _statusCam },
        };
        var toolbar = new DockPanel { Height = 52, Background = Brushes.Transparent, Children = { actions, title } };
        MakeDraggable(toolbar);

        // ---- The stage: the preview, as large as the window allows ----
        var bannerRow = new DockPanel { Children = { _bannerButtons, _bannerText } };
        DockPanel.SetDock(_bannerButtons, Dock.Right);
        _banner.Child = bannerRow;
        _banner.Margin = new Thickness(16, 4, 16, 0);
        _banner.CornerRadius = new CornerRadius(8);

        // Side by side where they fit; otherwise on the next line rather than past the edge or cut off.
        var status = new WrapPanel { Margin = new Thickness(18, 0, 18, 10), ItemSpacing = 18, LineSpacing = 2 };
        Ui.Name(status, "Status");
        foreach (var t in new[] { _statusFg, _statusBg, _statusEngine })
        {
            t.FontSize = 11;
            t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("LbSecondaryText"));
            t.TextWrapping = TextWrapping.Wrap;
            t.Bind(ToolTip.TipProperty, t.GetObservable(TextBlock.TextProperty));
            status.Children.Add(t);
        }
        var previewBox = new Border { Margin = new Thickness(16, 10, 16, 10), CornerRadius = new CornerRadius(10), Child = _preview, ClipToBounds = true };
        var stage = new DockPanel();
        DockPanel.SetDock(_banner, Dock.Top);
        DockPanel.SetDock(status, Dock.Bottom);
        stage.Children.Add(_banner);
        stage.Children.Add(status);
        stage.Children.Add(previewBox);
        stage.Bind(Panel.BackgroundProperty, stage.GetResourceObservable("LbStage"));

        // The inspector's width: drag its edge (the preview scales to what's left); double-click resets it. Remembered.
        _inspector.Child = new ScrollViewer { Content = look, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        _inspector.BorderThickness = new Thickness(0.5, 0, 0, 0);
        _inspector.Bind(Border.BorderBrushProperty, _inspector.GetResourceObservable("LbHairline"));
        _inspector.Bind(Border.BackgroundProperty, _inspector.GetResourceObservable("LbInspector"));
        Ui.Name(_inspector, "Look");
        _panelColumn = new ColumnDefinition(new GridLength(_app.Settings.SettingsPanelWidth))
        {
            MinWidth = AppSettings.MinSettingsPanelWidth, MaxWidth = AppSettings.MaxSettingsPanelWidth,
        };
        _handle.Width = 5;
        _handle.Background = Brushes.Transparent;
        _handle.ResizeDirection = GridResizeDirection.Columns;
        _handle.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.SizeWestEast);
        Ui.Name(_handle, "Look inspector width");
        ToolTip.SetTip(_handle, "Drag to make Look wider or narrower");
        _handle.DragCompleted += (_, _) => RememberPanelWidth();
        _handle.DoubleTapped += (_, _) => { _panelColumn.Width = new GridLength(AppSettings.DefaultSettingsPanelWidth); RememberPanelWidth(); };

        // Sidebar | stage | edge | inspector; the toolbar spans everything right of the sidebar.
        var content = new Grid { RowDefinitions = new RowDefinitions("52,*") };
        content.Bind(Panel.BackgroundProperty, content.GetResourceObservable("LbStage"));
        content.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 320 });
        content.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        content.ColumnDefinitions.Add(_panelColumn);
        Grid.SetColumnSpan(toolbar, 3);
        Grid.SetRow(stage, 1);
        Grid.SetRow(_handle, 1);
        Grid.SetColumn(_handle, 1);
        Grid.SetRow(_inspector, 1);
        Grid.SetColumn(_inspector, 2);
        content.Children.Add(toolbar);
        content.Children.Add(stage);
        content.Children.Add(_handle);
        content.Children.Add(_inspector);
        var toolbarRule = new Border { Height = 0.5, VerticalAlignment = VerticalAlignment.Bottom };
        toolbarRule.Bind(Border.BackgroundProperty, toolbarRule.GetResourceObservable("LbHairline"));
        Grid.SetColumnSpan(toolbarRule, 3);
        content.Children.Add(toolbarRule);
        if (!_app.Settings.LookPanelVisible) _inspectorToggle.IsChecked = false; // as it was left

        var body = new DockPanel();
        DockPanel.SetDock(_sidebar, Dock.Left);
        body.Children.Add(_sidebar);
        body.Children.Add(content);
        Content = body;
        ActualThemeVariantChanged += (_, _) => { StyleBanner(); ApplyMaterial(); };
        PropertyChanged += (_, e) => { if (e.Property == ActualTransparencyLevelProperty) ApplyMaterial(); };
        StyleBanner();
        ApplyMaterial();

        // ---- Wiring ---------------------------------------------------------
        _foreground.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            var id = (_foreground.SelectedItem as Choice)?.Id;
            if (id?.StartsWith(Detected) == true)
            {
                // A camera on this Mac that isn't saved yet: save it as a main camera, then use it.
                var found = _detected.First(d => Detected + d.Id == id);
                var cam = new CameraDefinition { Name = found.Name, Kind = CameraKind.MacCamera, Address = found.Id, Origin = "detected" };
                Own(() => { _app.AddSource(cam, SourceRole.Main); _app.SetForeground(cam.Id); });
                Dispatcher.UIThread.Post(LoadFromSettings); // the list now shows it as saved; not mid-selection
                return;
            }
            Own(() => _app.SetForeground(id));
            UpdateSourceButtons();
        };
        // A camera plugged in while LiveBackdrop is open shows up the next time the list opens.
        _foreground.DropDownOpened += (_, _) => { if (DetectCameras()) FillMainCameras(); };
        Activated += (_, _) => { if (DetectCameras()) FillMainCameras(); };
        var reconnect = Ui.Button("Reconnect now", () => _app.ReconnectBackground());
        _bgFix.Click += (_, _) => _ = FixBackgroundAsync();
        _bgProblem.Children.Add(_bgProblemText);
        _bgProblem.Children.Add(Ui.Row(reconnect, _bgFix));
        _backup.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            Own(() => _app.SetBackup((_backup.SelectedItem as Choice)?.Id));
            Dispatcher.UIThread.Post(LoadFromSettings); // the background list names the backup; not mid-selection
        };
        _mainEdit.Click += (_, _) => _ = EditAsync(SelectedMain);
        _mainRemove.Click += (_, _) => _ = RemoveAsync(SelectedMain);
        _removal.OnChecked(v => Effects(s => s.BackgroundRemoval = v));
        _mirror.OnChecked(v => Effects(s => s.MirrorForeground = v));
        _hideOthers.OnChecked(v => Effects(s => s.HideOthers = v));
        _suggestPlates.OnChecked(v => Effects(s => s.SuggestCleanPlates = v));
        _alwaysDay.OnChecked(v => { Effects(s => s.AlwaysDaylight = v); UpdateDaylight(); });
        _recovery.OnChecked(v => { if (!_loading) Own(() => _app.SetAutomaticRecovery(v)); });
        _dayForget.Click += (_, _) => { _app.DeleteDaylightRecording(); UpdateDaylight(); };
        _blur.ValueChanged += () => Effects(s => s.BackgroundBlurPercent = _blur.Value);
        _smoothing.ValueChanged += () => Effects(s => s.MaskSmoothing = _smoothing.Value);
        _feather.ValueChanged += () => Effects(s => s.MaskFeather = _feather.Value);
        _cutoutMode.ItemsSource = CutoutModes.Select(m => m.Text).ToList();
        _cutoutMode.SelectionChanged += (_, _) => Effects(s => s.CutoutMode = CutoutModes[Math.Max(0, _cutoutMode.SelectedIndex)].Mode);
        _plateStrength.ValueChanged += () => Effects(s => s.CleanPlateStrength = _plateStrength.Value);
        _plateTolerance.ValueChanged += () => Effects(s => s.CleanPlateTolerance = _plateTolerance.Value);
        foreach (var sl in new[] { _bgBrightness, _bgContrast, _bgSaturation, _bgWarmth })
            sl.ValueChanged += () => Effects(s => s.BackgroundColor = new ColorAdjustment(_bgBrightness.Value, _bgContrast.Value, _bgSaturation.Value, _bgWarmth.Value));
        foreach (var sl in new[] { _fgBrightness, _fgSaturation })
            sl.ValueChanged += () => Effects(s => s.ForegroundColor = s.ForegroundColor with { Brightness = _fgBrightness.Value, Saturation = _fgSaturation.Value });
        _relight.ValueChanged += () => Effects(s => s.RelightStrength = _relight.Value);
        _parallax.ValueChanged += () => Effects(s => s.ParallaxStrength = _parallax.Value);
        _awayStyle.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            _app.Settings.AwayStyle = _awayStyle.SelectedIndex == 1 ? AwayMode.Frozen : AwayMode.Card;
            _awayMessage.IsEnabled = _awayStyle.SelectedIndex != 1;
            Own(_app.AwaySettingsChanged);
        };
        _awayMessage.TextChanged += (_, _) =>
        {
            if (_loading) return;
            _app.Settings.AwayMessage = string.IsNullOrWhiteSpace(_awayMessage.Text) ? null : _awayMessage.Text;
            _awayTyping.Stop(); // redraw the card once typing pauses
            _awayTyping.Start();
        };
        _awayTyping.Tick += (_, _) => { _awayTyping.Stop(); Own(_app.AwaySettingsChanged); };
        _start.Click += (_, _) => _ = ToggleVirtualCameraAsync();
        _awayButton.Click += (_, _) => _app.ToggleAway();
        _hide.OnChecked(_app.SetHidden);
        _hide.IsChecked = _app.Hidden;

        _app.AwayChanged += UpdateAwayButton;
        _app.HiddenChanged += UpdateHideButton;
        _app.StatusChanged += ShowStatus;
        _app.SettingsChanged += OnExternalSettingsChange;
        _app.VirtualCameraChanged += OnCameraChanged;
        _app.VirtualCameraUsageChanged += OnCameraUsage;
        _app.StandbyChanged += OnCameraUsage;
        _app.CleanPlateSuggested += ShowPlateSuggestion;
        _app.DaylightChanged += UpdateDaylight;

        LoadFromSettings();
        UpdateStartButton();
        UpdateAwayButton();
        OnCameraUsage();
    }

    private void OnCameraChanged(bool _) { UpdateStartButton(); OnCameraUsage(); }

    // ---- Lifetime: the preview only runs while the window is showing ----

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        Hold(true);
        CheckPrerequisites();
    }

    // Mac window shortcuts: a menu-bar app has no main menu, so the window handles them.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Meta && e.Key == Key.W) { Hide(); e.Handled = true; return; }
        if (e.KeyModifiers == KeyModifiers.Meta && e.Key == Key.OemComma) { ShowSettings(); e.Handled = true; return; }
        base.OnKeyDown(e);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Closing the window keeps LiveBackdrop in the menu bar; quitting the app closes it for real.
        bool appQuitting = App.Quitting || e.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown;
        if (!appQuitting) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty || change.Property == WindowStateProperty)
            Hold(IsVisible && WindowState != WindowState.Minimized);
    }

    private void Hold(bool on)
    {
        _app.CanSuggestCleanPlate = on;
        if (on == _previewHeld) return;
        _previewHeld = on;
        if (on) { _app.FrameReady += _preview.Submit; _app.AcquirePreview(); }
        else { _app.FrameReady -= _preview.Submit; _app.ReleasePreview(); _preview.Clear(); }
    }

    protected override void OnClosed(EventArgs e)
    {
        Hold(false);
        _awayTyping.Stop();
        _app.AwayChanged -= UpdateAwayButton;
        _app.HiddenChanged -= UpdateHideButton;
        _app.StatusChanged -= ShowStatus;
        _app.SettingsChanged -= OnExternalSettingsChange;
        _app.VirtualCameraChanged -= OnCameraChanged;
        _app.VirtualCameraUsageChanged -= OnCameraUsage;
        _app.StandbyChanged -= OnCameraUsage;
        _app.CleanPlateSuggested -= ShowPlateSuggestion;
        _app.DaylightChanged -= UpdateDaylight;
        base.OnClosed(e);
    }

    // ---- Settings <-> controls ---------------------------------------------

    public void LoadFromSettings()
    {
        _loading = true;
        try
        {
            var s = _app.Settings;
            FillMainCameras();
            FillBackgrounds();
            var pictures = s.Backgrounds.Where(c => c.Kind == CameraKind.File).Select(c => new Choice(c.Id, c.Name));
            Fill(_backup, pictures, s.Backup?.Id, Texts.Gradient);
            // A backup whose file was moved or deleted shows the gradient instead: say so, and how to fix it.
            bool missing = s.Backup is { Kind: CameraKind.File } b && !File.Exists(b.Address);
            _backupMissing.IsVisible = missing;
            _backupMissing.Text = missing ? $"Its file isn't there any more, so the {Texts.Gradient.ToLowerInvariant()} is shown instead. Choose another, or add a picture with Add background…." : "";
            _backupMissing.Foreground = missing ? Ui.Problem : null;
            UpdateSourceButtons();
            _removal.IsChecked = s.BackgroundRemoval;
            _mirror.IsChecked = s.MirrorForeground;
            _recovery.IsChecked = s.AutomaticRecovery;
            _alwaysDay.IsChecked = s.AlwaysDaylight;
            _hideOthers.IsChecked = s.HideOthers;
            _suggestPlates.IsChecked = s.SuggestCleanPlates;
            _awayStyle.SelectedIndex = s.AwayStyle == AwayMode.Frozen ? 1 : 0;
            _awayMessage.IsEnabled = s.AwayStyle != AwayMode.Frozen;
            if (_awayMessage.Text != (s.AwayMessage ?? "")) _awayMessage.Text = s.AwayMessage ?? "";
            _blur.Value = s.BackgroundBlurPercent;
            _smoothing.Value = s.MaskSmoothing;
            _feather.Value = s.MaskFeather;
            _cutoutMode.SelectedIndex = Math.Max(0, Array.FindIndex(CutoutModes, m => m.Mode == s.CutoutMode));
            _plateStrength.Value = s.CleanPlateStrength;
            _plateTolerance.Value = s.CleanPlateTolerance;
            _bgBrightness.Value = s.BackgroundColor.Brightness;
            _bgContrast.Value = s.BackgroundColor.Contrast;
            _bgSaturation.Value = s.BackgroundColor.Saturation;
            _bgWarmth.Value = s.BackgroundColor.Warmth;
            _fgBrightness.Value = s.ForegroundColor.Brightness;
            _fgSaturation.Value = s.ForegroundColor.Saturation;
            // Don't hide a change: a section with a slider moved off 0 starts open.
            if (s.BackgroundColor != new ColorAdjustment()) _bgColour.IsExpanded = true;
            if (s.ForegroundColor != new ColorAdjustment()) _fgColour.IsExpanded = true;
            _relight.Value = s.RelightStrength;
            _parallax.Value = s.ParallaxStrength;
            UpdateDaylight();
            UpdatePlateStatus();
            _options.LoadFromSettings();
        }
        finally { _loading = false; }
    }

    private static void Fill(ComboBox box, IEnumerable<Choice> items, string? selectedId, string noneText)
    {
        var list = new List<Choice> { new(null, noneText) };
        list.AddRange(items);
        box.ItemsSource = list;
        box.SelectedItem = list.FirstOrDefault(c => c.Id == selectedId) ?? list[0];
    }

    private ColumnDefinition _panelColumn = null!;

    /// <summary>Saves the settings panel's width after its edge is dragged (double-click resets it).</summary>
    private void RememberPanelWidth()
    {
        int w = (int)Math.Round(_panelColumn.ActualWidth > 0 ? _panelColumn.ActualWidth : _panelColumn.Width.Value);
        if (w == _app.Settings.SettingsPanelWidth) return;
        _app.Settings.SettingsPanelWidth = w;
        _app.Settings.Normalize();
        _app.SaveNow();
    }

    /// <summary>A sidebar section's heading, with its + button at the trailing edge, as in Finder and Music.</summary>
    private static Control SectionHeader(string text, string addName, Action add)
    {
        var plus = new Button
        {
            Content = new SymbolIcon("plus", 12, 4), Width = 24, Height = 22, Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        Ui.Name(plus, addName);
        ToolTip.SetTip(plus, addName + "…");
        plus.Click += (_, _) => add();
        DockPanel.SetDock(plus, Dock.Right);
        var label = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("LbSecondaryText"));
        return new DockPanel { Margin = new Thickness(16, 14, 10, 4), Children = { plus, label } };
    }

    /// <summary>An SF Symbol and a label, for toolbar buttons.</summary>
    private static Control Labelled(string symbol, string text) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 6,
        Children = { new SymbolIcon(symbol, 14) { VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center } },
    };

    /// <summary>The theme's toggle-button look, so the Cut Me Out check box draws as a toolbar toggle.</summary>
    private static Avalonia.Styling.ControlTheme? FindToggleTheme() =>
        Application.Current?.TryFindResource(typeof(Avalonia.Controls.Primitives.ToggleButton), out var theme) == true ? theme as Avalonia.Styling.ControlTheme : null;

    /// <summary>Lets an empty part of the title bar move the window, as the real title bar does; a double-click zooms it.</summary>
    private void MakeDraggable(Control area)
    {
        area.PointerPressed += (_, e) =>
        {
            if (e.Source != area || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else BeginMoveDrag(e);
        };
    }

    /// <summary>The sidebar shows the desktop through it where macOS allows it; otherwise it is solid.</summary>
    private void ApplyMaterial()
    {
        bool glass = ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur;
        Background = glass ? Brushes.Transparent : null;
        if (glass) _sidebar.Bind(Border.BackgroundProperty, _sidebar.GetResourceObservable("LbSidebar"));
        else _sidebar.Bind(Border.BackgroundProperty, _sidebar.GetResourceObservable("LbInspector"));
    }

    private void ShowInspector(bool show)
    {
        _inspector.IsVisible = _handle.IsVisible = show;
        _panelColumn.MinWidth = show ? AppSettings.MinSettingsPanelWidth : 0;
        _panelColumn.Width = show ? new GridLength(_app.Settings.SettingsPanelWidth) : new GridLength(0);
        Ui.Name(_inspectorToggle, show ? "Hide the Look inspector" : "Show the Look inspector");
    }

    /// <summary>The main cameras in the sidebar: saved ones, then this Mac's cameras not saved yet ("New": choosing one saves it).</summary>
    private void FillMainRows()
    {
        _mainRows.Children.Clear();
        var choices = (_foreground.ItemsSource as IEnumerable<Choice>)?.Where(c => c.Id is not null).ToList() ?? new();
        foreach (var choice in choices)
        {
            var saved = _app.Settings.FindCamera(choice.Id);
            var found = saved is null ? _detected.FirstOrDefault(d => Detected + d.Id == choice.Id) : null;
            var name = saved?.Name ?? found?.Name ?? choice.Text;
            var trailing = new List<Control>();
            if (saved is null) trailing.Add(SidebarRow.Badge("New"));
            var row = new SidebarRow("main", SidebarRow.Tile(saved is null ? "web.camera" : SidebarRow.SymbolFor(saved)), name,
                saved is null ? "Camera on this Mac" : Sources.KindText(saved), trailing.ToArray())
            {
                IsChecked = ReferenceEquals(_foreground.SelectedItem, choice),
            };
            Ui.Name(row, saved is null ? $"{name}, camera on this Mac, not added yet" : $"{name}, main camera");
            row.IsCheckedChanged += (_, _) =>
            {
                if (_loading || row.IsChecked != true) return;
                _foreground.SelectedItem = choice;
            };
            if (saved is not null)
            {
                var menu = new MenuFlyout();
                var edit = new MenuItem { Header = "Edit…" };
                edit.Click += (_, _) => _ = EditAsync(saved);
                var remove = new MenuItem { Header = "Remove…" };
                remove.Click += (_, _) => _ = RemoveAsync(saved);
                menu.Items.Add(edit);
                menu.Items.Add(remove);
                row.ContextFlyout = menu;
            }
            _mainRows.Children.Add(row);
        }
        if (choices.Count == 0)
        {
            var none = Ui.Hint("No camera yet. Use + to add the camera pointed at you.");
            none.Margin = new Thickness(16, 2, 12, 6);
            _mainRows.Children.Add(none);
        }
    }

    /// <summary>
    /// The backgrounds in shortcut order, the backup (⌃⌥0) last. The radio button shows and sets the one
    /// in use; the "…" menu (or a right-click) edits, moves or removes a row without switching to it.
    /// </summary>
    private void FillBackgrounds()
    {
        var s = _app.Settings;
        var order = _app.BackgroundCandidates;
        _background.Children.Clear();
        for (int i = 0; i < order.Count; i++)
            _background.Children.Add(BackgroundRow(order[i], i < 9 ? $"⌃⌥{i + 1}" : "", order[i].Id == s.BackgroundCameraId, i, order.Count));
        _background.Children.Add(BackgroundRow(s.Backup, "⌃⌥0", s.BackgroundCameraId is null, -1, order.Count));
    }

    /// <summary>
    /// One background in the sidebar: its picture, its name and kind, and its shortcut (the backup is
    /// badged). A null source is the built-in gradient. Choosing a row uses it; right-click, or the
    /// "…" that appears on the row, edits, moves or removes it without switching.
    /// </summary>
    private Control BackgroundRow(CameraDefinition? source, string shortcut, bool inUse, int index, int count)
    {
        bool backup = source is null || source.IsBackup;
        var name = source?.Name ?? Texts.Gradient;
        var label = source is null ? $"{Texts.Gradient}  ·  backup"
            : $"{source.Name}  ·  {Sources.KindText(source)}{(backup ? "  ·  backup" : "")}";
        var trailing = new List<Control>();
        Button? more = null;
        if (source is not null)
        {
            var menu = new MenuFlyout();
            void Item(string text, bool enabled, Action click)
            {
                var m = new MenuItem { Header = text, IsEnabled = enabled };
                m.Click += (_, _) => click();
                menu.Items.Add(m);
            }
            Item("Edit…", true, () => _ = EditAsync(source));
            if (!backup)
            {
                Item("Move Up", index > 0, () => MoveBackground(source, -1));
                Item("Move Down", index < count - 1, () => MoveBackground(source, +1));
            }
            Item("Remove…", true, () => _ = RemoveAsync(source));
            more = new Button
            {
                Content = new SymbolIcon("ellipsis.circle", 14), Flyout = menu, Padding = new Thickness(2), Width = 22, Height = 22,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), IsVisible = false,
            };
            Ui.Name(more, $"More for {source.Name}");
            ToolTip.SetTip(more, "Edit, move or remove");
            trailing.Add(more);
        }
        if (backup) trailing.Add(SidebarRow.Badge("Backup"));
        trailing.Add(new TextBlock { Text = shortcut, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, MinWidth = 26, TextAlignment = TextAlignment.Right });
        var kind = source is null ? "Built in" : Sources.KindText(source);
        var row = new SidebarRow("background", SidebarRow.Tile(SidebarRow.SymbolFor(source), SidebarRow.Thumbnail(source)), name, kind, trailing.ToArray())
        {
            IsChecked = inUse,
        };
        Ui.Name(row, $"{label}, {shortcut}");
        row.IsCheckedChanged += (_, _) =>
        {
            if (_loading || row.IsChecked != true) return;
            // The backup row (or the built-in gradient) means "no other background".
            Own(() => _app.SetBackground(backup ? null : source!.Id));
            UpdateDaylight();
        };
        if (more is not null)
        {
            row.PointerEntered += (_, _) => more.IsVisible = true;
            row.PointerExited += (_, _) => more.IsVisible = more.Flyout?.IsOpen == true;
            row.ContextFlyout = more.Flyout; // right-click (or Control-click) opens the same menu
        }
        return row;
    }

    /// <summary>Choice ids for cameras on this Mac that aren't saved yet.</summary>
    private const string Detected = "detected:";
    private IReadOnlyList<Platform.MacCameraInfo> _detected = Array.Empty<Platform.MacCameraInfo>();

    /// <summary>Lists this Mac's cameras (no permission needed to list them). True when the list changed.</summary>
    private bool DetectCameras()
    {
        IReadOnlyList<Platform.MacCameraInfo> now;
        try { now = Platform.MacCameras.List().Where(c => !c.Name.Contains("LiveBackdrop", StringComparison.OrdinalIgnoreCase)).ToList(); }
        catch (Exception ex) { _app.Log.Warn("Listing cameras failed: " + ex.Message); return false; }
        bool changed = !now.Select(c => c.Id).SequenceEqual(_detected.Select(c => c.Id));
        _detected = now;
        return changed;
    }

    /// <summary>
    /// Saved main cameras first, then cameras on this Mac that aren't saved yet ("new"): picking one saves it.
    /// So a webcam you've just plugged in is one click away, as in setup.
    /// </summary>
    private void FillMainCameras()
    {
        var s = _app.Settings;
        if (_detected.Count == 0) DetectCameras();
        var saved = s.MainCameras.Select(c => new Choice(c.Id, $"{c.Name}  ·  {Sources.KindText(c)}"));
        var savedAddresses = s.MainCameras.Where(c => c.IsLocal).Select(c => c.Address).ToHashSet();
        var fresh = _detected.Where(d => !savedAddresses.Contains(d.Id)).Select(d => new Choice(Detected + d.Id, $"{d.Name}  ·  Camera on this Mac  ·  new"));
        bool was = _loading;
        _loading = true;
        try { Fill(_foreground, saved.Concat(fresh), s.ForegroundCameraId, "No main camera"); FillMainRows(); }
        finally { _loading = was; }
    }

    private CameraDefinition? SelectedMain => _app.Settings.FindCamera((_foreground.SelectedItem as Choice)?.Id);

    private void UpdateSourceButtons()
    {
        _mainEdit.IsEnabled = _mainRemove.IsEnabled = SelectedMain is not null;
    }

    private async Task AddAsync(SourceRole role)
    {
        var added = await Sources.AddAsync(this, _app, role);
        if (added is not null)
        {
            if (role == SourceRole.Main) _app.SetForeground(added.Id);
            else if (!added.IsBackup) _app.SetBackground(added.Id);
        }
        LoadFromSettings();
    }

    private async Task EditAsync(CameraDefinition? source)
    {
        if (source is null) return;
        await Sources.EditAsync(this, _app, source);
        LoadFromSettings();
    }

    private async Task RemoveAsync(CameraDefinition? source)
    {
        if (source is null) return;
        await Sources.RemoveAsync(this, _app, source);
        LoadFromSettings();
    }

    private void MoveBackground(CameraDefinition bg, int delta)
    {
        _app.MoveSource(bg.Id, delta);
        LoadFromSettings();
    }

    private void Effects(Action<AppSettings> change)
    {
        if (_loading) return;
        change(_app.Settings);
        Own(_app.ApplyEffects);
    }

    /// <summary>Runs a change made here, so its echo doesn't reload the controls mid-drag.</summary>
    private void Own(Action a)
    {
        _ownChange = true;
        try { a(); } finally { _ownChange = false; }
    }

    private void OnExternalSettingsChange()
    {
        if (!_loading && !_ownChange) LoadFromSettings();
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
        _undoReset.IsVisible = true;
        var d = new AppSettings();
        s.BackgroundColor = new();
        s.ForegroundColor = new();
        s.MaskSmoothing = d.MaskSmoothing;
        s.MaskFeather = d.MaskFeather;
        s.CleanPlateStrength = d.CleanPlateStrength;
        s.CleanPlateTolerance = d.CleanPlateTolerance;
        s.RelightStrength = d.RelightStrength;
        s.ParallaxStrength = d.ParallaxStrength;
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
        _undoReset.IsVisible = false;
        _app.ApplyEffects();
        LoadFromSettings();
    }

    /// <summary>Opens the window and the "Add a background" sheet (Add Background… in the menu bar).</summary>
    public void AddBackground()
    {
        Reveal();
        _ = AddAsync(SourceRole.Background);
    }

    /// <summary>Opens the window and the "Add a main camera" sheet (Add Main Camera… in the menu bar).</summary>
    public void AddMainCamera()
    {
        Reveal();
        _ = AddAsync(SourceRole.Main);
    }

    /// <summary>Opens the Settings window on its last pane (⌘, here or in the menu bar).</summary>
    public void ShowSettings() => Settings.Open();

    /// <summary>The Settings window, made the first time it's wanted and kept (closing it hides it).</summary>
    internal SettingsWindow Settings => _settingsWindow ??= new SettingsWindow(_options);

    private void Reveal()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    // ---- Status ---------------------------------------------------------------

    private void UpdateAwayButton()
    {
        _awayButton.Content = Labelled("cup.and.saucer", _app.Away ? "I'm Back" : "Be Right Back");
        ToolTip.SetTip(_awayButton, _app.Away ? "Show yourself again (⌃⌥B)" : "Hide yourself while you step away (⌃⌥B)");
        Ui.Name(_awayButton, _app.Away ? "I'm back" : "Be right back");
        // While away the button stays orange, so it's plain you're hidden. Dark text on it in both themes.
        if (_app.Away) _awayButton.Background = new SolidColorBrush(Color.FromRgb(230, 160, 30)); else _awayButton.ClearValue(BackgroundProperty);
        if (_app.Away) _awayButton.Foreground = Brushes.Black; else _awayButton.ClearValue(ForegroundProperty);
    }

    private void UpdateHideButton() => _hide.IsChecked = _app.Hidden;

    private void UpdateStartButton()
    {
        bool on = _app.VirtualCameraOn;
        _start.Content = Labelled(on ? "video.slash" : "video", on ? "Turn Camera Off" : "Turn Camera On");
        Ui.Name(_start, on ? "Turn camera off" : "Turn camera on");
        // Off, turning it on is the one thing to do, so it's the accent button; on, it's an ordinary one.
        _start.Classes.Set("accent", !on);
    }

    private void UpdateDaylight()
    {
        var at = _app.DaylightRecordedAt;
        _dayStatus.IsVisible = _alwaysDay.IsChecked == true;
        _dayStatus.Text = _app.Settings.BackgroundCameraId is null ? "Choose a background first: the backup has no daytime recording."
            : at is { } t ? $"Daytime recording from {t:ddd d MMM, HH:mm}. It's refreshed weekly."
            : "No daytime recording yet: one is made automatically the first time the light is good while LiveBackdrop is running.";
        _dayForget.IsVisible = _alwaysDay.IsChecked == true && at is not null;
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
        if (_app.VirtualCameraInUse == true && _bannerFor == "plate") _banner.IsVisible = false;
    }

    private void ShowStatus(PipelineStatus st)
    {
        _statusFg.Text = Texts.MainCamera(st, _app.Settings);
        _statusBg.Text = Texts.Background(st, _app.Settings);
        ToolTip.SetTip(_statusBg, st.BackgroundError); // the reason, when there is one
        ShowBackgroundProblem(st);
        _statusEngine.Text = Texts.Engine(st);
        if (st.CleanPlate != _plateState || st.ActivePlate != _shownActivePlate)
        {
            _plateState = st.CleanPlate;
            _shownActivePlate = st.ActivePlate;
            UpdatePlateStatus();
        }
        _preview.Overlay = st.BackgroundMode == BackgroundMode.Fallback ? "Background offline: showing the backup until it's back" : null;
        _preview.BigText = _app.Settings.ForegroundCameraId is null ? "Choose a main camera: the Main camera tab, on the right." : null;
        var said = _preview.BigText ?? _preview.Overlay;
        Ui.Name(_preview, said is null ? "Preview" : "Preview: " + said); // VoiceOver can't read drawn text
    }

    /// <summary>Says on the Background tab why the background in use dropped, with Reconnect now and a way to fix it.</summary>
    private void ShowBackgroundProblem(PipelineStatus st)
    {
        var text = Texts.BackgroundProblem(st, _app.Settings);
        _bgProblem.IsVisible = text is not null;
        if (text is null) return;
        _bgProblemText.Text = text;
        _bgProblemText.Foreground = Ui.Problem;
        bool wyze = _app.Settings.FindCamera(_app.Settings.BackgroundCameraId)?.Kind == CameraKind.Wyze;
        // A Wyze camera's address comes from the account: signing in again refreshes it. Others: fix the address or password.
        _bgFix.Content = wyze ? "Sign in to Wyze again…" : "Edit…";
        Ui.Name(_bgFix, wyze ? "Sign in to Wyze again" : "Edit the background");
    }

    private async Task FixBackgroundAsync()
    {
        if (_app.Settings.FindCamera(_app.Settings.BackgroundCameraId) is not { } bg) return;
        if (bg.Kind == CameraKind.Wyze)
        {
            await new WyzeWindow(_app, SourceRole.Background).ShowDialog(this);
            await _app.RefreshWyzeCamerasAsync(); // picks up a new IP address from the account
        }
        else await Sources.EditAsync(this, _app, bg);
        _app.ReconnectBackground();
        LoadFromSettings();
    }

    // ---- Banners ----------------------------------------------------------------

    private string? _bannerFor;

    /// <summary>A notice strip that reads well in Light and Dark.</summary>
    private void StyleBanner()
    {
        bool dark = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;
        _banner.Background = new SolidColorBrush(dark ? Color.FromRgb(74, 60, 16) : Color.FromRgb(255, 244, 206));
        _bannerText.Foreground = new SolidColorBrush(dark ? Color.FromRgb(250, 236, 190) : Color.FromRgb(40, 32, 0));
    }

    private void ShowBanner(string key, string text, params (string Label, Action Click)[] buttons)
    {
        _bannerFor = key;
        _bannerText.Text = text;
        _bannerButtons.Children.Clear();
        foreach (var (label, click) in buttons)
        {
            var b = new Button { Content = label };
            b.Click += (_, _) => click();
            _bannerButtons.Children.Add(b);
        }
        _banner.IsVisible = true;
    }

    private void HideBanner(string key)
    {
        if (_bannerFor == key) _banner.IsVisible = false;
    }

    private void CheckPrerequisites()
    {
        if (!_app.HasFfmpeg)
            ShowBanner("ffmpeg", "ffmpeg is missing from LiveBackdrop.app, so network cameras and pictures can't be opened. Download LiveBackdrop again.");
        else if (_app.NeedsModel)
            ShowBanner("model", "The cut-out with the downloadable model needs a one-time 15 MB download (it runs on this Mac — no video leaves it).",
                ("Download", () => _ = DownloadModelAsync()));
        else if (_app.VirtualCameraNeedsDriver && _app.Settings.SetupCompleted)
            ShowBanner("camera", "LiveBackdrop Camera isn't installed yet, so meeting apps can't see it.", ("Install…", () => _ = InstallCameraAsync()));
        else _banner.IsVisible = false;
    }

    private async Task DownloadModelAsync()
    {
        try
        {
            var progress = new Progress<double>(p => _bannerText.Text = $"Downloading model… {p:P0}");
            await ModelStore.DownloadAsync(AppController.Http, progress, _app.Log);
            HideBanner("model");
            _app.ModelInstalled();
        }
        catch (Exception ex) { _app.Log.Warn("Model download failed: " + ex.Message); ShowBanner("model", "The model download didn't finish. Check the internet connection and try again.", ("Try again", () => _ = DownloadModelAsync())); }
    }

    public bool CanShowSuggestions => IsVisible && WindowState != WindowState.Minimized;

    private void ShowPlateSuggestion(PlateLibrary.Reason reason)
    {
        if (!CanShowSuggestions) return;
        ShowBanner("plate", Texts.Suggestion(reason),
            ("Capture now…", () => { HideBanner("plate"); _ = ShowCleanPlateAsync(); }),
            ("Not now", () => { HideBanner("plate"); _app.SnoozeCleanPlateSuggestion(); }),
            ("Don't ask again", () => { HideBanner("plate"); Effects(s => s.SuggestCleanPlates = false); LoadFromSettings(); }));
    }

    // ---- Empty-room pictures ----------------------------------------------------

    private void UpdatePlateStatus()
    {
        var plates = _app.CleanPlates;
        var active = _app.LastStatus?.ActivePlate;
        int keep = _plateList.SelectedIndex;
        _plateList.ItemsSource = plates.Select(p =>
            $"{p.Name}  ·  {p.CapturedUtc.ToLocalTime():d MMM, HH:mm}{(p.Name == active && _plateState != CleanPlateState.Off ? "  (in use)" : "")}").ToList();
        _plateList.SelectedIndex = Math.Min(keep, plates.Count - 1);
        var covered = PlateLibrary.Covered(plates);
        _coverage.Text = plates.Count == 0 ? "" :
            "Times of day: " + string.Join("  ", PlateLibrary.All.Select(t => (covered.Contains(t) ? "✓ " : "· ") + PlateLibrary.Name(t)));
        _plateStatus.Foreground = _plateState == CleanPlateState.LooksOutdated ? Ui.Problem : null;
        _plateRename.IsEnabled = _plateRemove.IsEnabled = SelectedPlate is not null;
        _plateStatus.Text = plates.Count == 0 ? "No pictures for this main camera yet. Click Add…."
            : _plateState == CleanPlateState.LooksOutdated
                ? "The room doesn't match any picture now (did the camera move, or the light change?). Using the AI alone. Add a picture for how it looks now."
                : "";
    }

    private CleanPlate? SelectedPlate =>
        _plateList.SelectedIndex >= 0 && _plateList.SelectedIndex < _app.CleanPlates.Count ? _app.CleanPlates[_plateList.SelectedIndex] : null;

    private async Task RenamePlateAsync()
    {
        if (SelectedPlate is not { } p) return;
        var name = await Dialogs.PromptAsync(this, "Rename picture", "Name", p.Name);
        if (name is null) return;
        try { _app.RenameCleanPlate(p.Id, name); }
        catch (Exception ex) { await Dialogs.InfoAsync(this, "Rename picture", ex.Message); }
        UpdatePlateStatus();
    }

    private async Task RemovePlateAsync()
    {
        if (SelectedPlate is not { } p) return;
        if (!await Dialogs.ConfirmAsync(this, "Remove picture", $"Remove the empty-room picture \"{p.Name}\"?", "Remove")) return;
        _app.DeleteCleanPlate(p.Id);
        UpdatePlateStatus();
    }

    public async Task ShowCleanPlateAsync()
    {
        if (_app.Settings.ForegroundCameraId is null)
        {
            await Dialogs.InfoAsync(this, "Capture empty room", "Choose a main camera first.");
            return;
        }
        await new CleanPlateWindow(_app).ShowDialog(this);
        LoadFromSettings();
    }

    // ---- Virtual camera ---------------------------------------------------------------

    private async Task ToggleVirtualCameraAsync()
    {
        if (_app.VirtualCameraOn) { _app.StopVirtualCamera(); return; }
        if (_app.VirtualCameraNeedsDriver)
        {
            if (!await Dialogs.ConfirmAsync(this, "Install LiveBackdrop Camera",
                    "LiveBackdrop needs to add \"LiveBackdrop Camera\" to macOS so meeting apps can see it.\n\nThis is a one-time step: macOS will ask you to allow it in System Settings.", "Install"))
                return;
            if (!await InstallCameraAsync()) return;
        }
        var error = _app.StartVirtualCamera();
        if (error is not null) await Dialogs.InfoAsync(this, "Couldn't start the virtual camera", error);
    }

    private CancellationTokenSource? _installWait;

    /// <summary>
    /// Installs the camera extension and waits for macOS to load it. True when it's ready.
    /// Says "allow it" only while macOS really is waiting for approval; when macOS has added the
    /// camera but this copy of LiveBackdrop can't see it (macOS swapped the camera under a running
    /// app), offers to reopen LiveBackdrop instead of waiting for a switch that's already on.
    /// </summary>
    public async Task<bool> InstallCameraAsync()
    {
        _start.IsEnabled = false;
        try
        {
            var message = await _app.InstallCameraDriverAsync();
            bool approving = Platform.MacVirtualCamera.WaitingForApproval;
            if (!approving && message is not null)
            {
                await Dialogs.InfoAsync(this, "LiveBackdrop Camera", message);
                return false;
            }
            _installWait?.Cancel();
            using var wait = _installWait = new CancellationTokenSource();
            var openSettings = ("Open System Settings", (Action)(() => CameraApproval.Show(this)));
            var stop = ("Stop waiting", (Action)(() => wait.Cancel()));
            if (approving)
            {
                ShowBanner("camera", "Turn LiveBackdrop on in System Settings, under Camera Extensions. The guide shows where.", openSettings, stop);
                CameraApproval.Show(this);
            }
            // While macOS waits for the switch, wait as long as it takes. Once macOS says it's done,
            // the camera appears within a few seconds, or this app needs reopening to see it.
            DateTime? doneAt = approving ? null : DateTime.UtcNow;
            while (_app.VirtualCameraNeedsDriver && !wait.IsCancellationRequested)
            {
                try { await Task.Delay(500, wait.Token); } catch (OperationCanceledException) { break; }
                if (doneAt is null && !Platform.MacVirtualCamera.WaitingForApproval) doneAt = DateTime.UtcNow;
                if (doneAt is { } t && DateTime.UtcNow - t > TimeSpan.FromSeconds(10)) break;
            }
            if (_installWait == wait) _installWait = null;
            CameraApproval.Dismiss();
            bool ready = !_app.VirtualCameraNeedsDriver;
            if (ready) HideBanner("camera");
            else if (doneAt is not null && !wait.IsCancellationRequested)
                ShowBanner("camera", "LiveBackdrop Camera is on, but LiveBackdrop has to reopen to use it.", ("Reopen LiveBackdrop", App.Relaunch));
            else ShowBanner("camera", "LiveBackdrop Camera isn't allowed yet, so meeting apps can't see it.", ("Install…", () => _ = InstallCameraAsync()));
            _options.LoadFromSettings();
            return ready;
        }
        finally { _start.IsEnabled = true; }
    }

    internal static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start("open", url); } catch { /* nothing to do */ }
    }
}
