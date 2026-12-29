using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Pipeline;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;
using LiveBackdrop.Mac.Native;
using LiveBackdrop.Mac.Platform;
using LiveBackdrop.Mac.UI;

namespace LiveBackdrop.Mac;

/// <summary>
/// The app lives in the menu bar. Its menu (and the global hotkeys) cover
/// everything needed mid-meeting: switch background, toggle removal, be right
/// back, and start or stop the virtual camera, without opening the window.
/// </summary>
internal sealed class App : Application
{
    /// <summary>Set by <see cref="Program"/> before Avalonia starts.</summary>
    public static SettingsStore Store { get; set; } = null!;
    public static AppSettings StartSettings { get; set; } = null!;
    public static FileLogger Log { get; set; } = null!;
    public static bool StartMinimized { get; set; }

    /// <summary>True once Quit was chosen, so the window really closes.</summary>
    public static bool Quitting { get; private set; }

    private static App? _current;
    private AppController _app = null!;
    private TrayIcon _tray = null!;
    private readonly NativeMenu _menu = new();
    private readonly NativeMenuItem _cameraItem = new();
    private readonly NativeMenuItem _backgroundItem = new("Background") { Menu = new NativeMenu() };
    private readonly NativeMenuItem _removalItem = new("Cut Me Out") { ToggleType = NativeMenuItemToggleType.CheckBox };
    private readonly NativeMenuItem _mainItem = new("Main Camera") { Menu = new NativeMenu() };
    private readonly NativeMenuItem _awayItem = new("Be Right Back") { ToggleType = NativeMenuItemToggleType.CheckBox };
    private readonly NativeMenuItem _updateItem = new() { IsVisible = false };
    private readonly NativeMenuItem _statusItem = new() { IsEnabled = false };
    private DispatcherTimer? _updateTimer;
    private MainWindow? _window;
    private BackgroundMode? _lastMode;
    private bool _lastFgFailed;
    private WindowIcon? _idleIcon, _liveIcon, _warnIcon;

    public override void Initialize()
    {
        Name = "LiveBackdrop";
        MacLook.Apply(this); // Fluent, made to look at home on a Mac
        RequestedThemeVariant = ThemeVariant.Default; // follows Light/Dark in System Settings
    }

    public override void OnFrameworkInitializationCompleted()
    {
        _current = this;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.Exit += (_, _) => Shutdown();
            // macOS's own Quit (Dock, log out, restart, another app) arrives here. Mark it as a real
            // quit so the window's hide-on-close doesn't cancel it.
            desktop.ShutdownRequested += (_, _) => CleanUp();
        }
        if (SynchronizationContext.Current is null) SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());

        _app = new AppController(new MacPlatform(), Store, StartSettings, Log);
        MacUpdater.Shared = new MacUpdater(_app);
        BuildTray();

        OptionsView.HotkeysToggled += RegisterHotkeys;
        RegisterHotkeys();
        _ = _app.RefreshWyzeCamerasAsync();

        MacUpdater.Shared.Changed += OnUpdateChanged;
        _app.VirtualCameraUsageChanged += () => { if (_updateOfferPending) OnUpdateChanged(); };
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _updateTimer.Tick += async (_, _) => { _updateTimer.Interval = TimeSpan.FromHours(6); await MacUpdater.Shared.CheckAsync(); };
        _updateTimer.Start();

        if (_app.Settings.StartVirtualCameraOnLaunch && !_app.VirtualCameraNeedsDriver)
        {
            var err = _app.StartVirtualCamera();
            if (err is not null) Notify("Virtual camera not started", err);
        }

        // First run: walk through setup. Settings from before the setup existed count as set up.
        if (!_app.Settings.SetupCompleted && _app.Settings.Cameras.Count > 0) { _app.Settings.SetupCompleted = true; _app.SaveNow(); }
        if (!_app.Settings.SetupCompleted) _ = RunSetupAsync();
        else if (!StartMinimized) ShowWindow();
        else Notify("LiveBackdrop is running", "It's in the menu bar.");

        // Opening the app again (Finder, Spotlight) while it's in the menu bar brings its window back.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            activatable.Activated += (_, e) => { if (e.Kind == ActivationKind.Reopen && _app.Settings.SetupCompleted) ShowWindow(); };

        if (Environment.GetEnvironmentVariable("LB_SHOTS") is { Length: > 0 } shots) _ = PicturesAsync(shots);
        base.OnFrameworkInitializationCompleted();
    }

    private async Task PicturesAsync(string dir)
    {
        Window Top() => ((IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!).Windows.Last(x => x.IsVisible);
        void Save(string name)
        {
            try
            {
                var w = Top();
                using var b = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize((int)w.Bounds.Width * 2, (int)w.Bounds.Height * 2), new Vector(192, 192));
                b.Render(w);
                b.Save(System.IO.Path.Combine(dir, name + "-drawn.png"));
            }
            catch (Exception ex) { File.WriteAllText(System.IO.Path.Combine(dir, name + "-error.txt"), ex.ToString()); }
            File.WriteAllText(System.IO.Path.Combine(dir, name + ".ready"), "");
        }
        RequestedThemeVariant = ThemeVariant.Light;
        await Task.Delay(1000);
        _window!.Width = 1240; _window.Height = 760;
        await Task.Delay(24000); Save("main"); await Task.Delay(5000);
        Dispatcher.UIThread.Post(() => _window.AddMainCamera());
        await Task.Delay(3000); Save("chooser"); await Task.Delay(5000);
        Top().Close();
        await Task.Delay(1000); _window.ShowSettings();
        await Task.Delay(3000); Save("settings"); await Task.Delay(5000);
        File.WriteAllText(System.IO.Path.Combine(dir, "done"), "");
    }

    // ---- Menu bar -------------------------------------------------------------------

    private void BuildTray()
    {
        _idleIcon = MenuBarIcon.Create(MenuBarIcon.State.Idle);
        _liveIcon = MenuBarIcon.Create(MenuBarIcon.State.Live);
        _warnIcon = MenuBarIcon.Create(MenuBarIcon.State.Warning);

        var open = new NativeMenuItem("Open LiveBackdrop");
        open.Click += (_, _) => ShowWindow();
        var settings = new NativeMenuItem("Settings…") { Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta) };
        settings.Click += (_, _) => { _window ??= new MainWindow(_app); _window.ShowSettings(); };
        _cameraItem.Click += (_, _) => _ = ToggleCameraAsync();
        _removalItem.Click += (_, _) => ToggleRemoval();
        _awayItem.Click += (_, _) => _app.ToggleAway();
        _updateItem.Click += (_, _) => MacUpdater.Shared.OpenDownloadPage();
        var quit = new NativeMenuItem("Quit LiveBackdrop") { Gesture = new KeyGesture(Key.Q, KeyModifiers.Meta) };
        quit.Click += (_, _) => Shutdown();

        // As a Mac menu bar menu reads: the state, the things you do in a meeting, then the app itself.
        _menu.Items.Add(_statusItem);
        _menu.Items.Add(new NativeMenuItemSeparator());
        _menu.Items.Add(_backgroundItem);
        _menu.Items.Add(_mainItem);
        _menu.Items.Add(_removalItem);
        _menu.Items.Add(_awayItem);
        _menu.Items.Add(_cameraItem);
        _menu.Items.Add(new NativeMenuItemSeparator());
        _menu.Items.Add(open);
        _menu.Items.Add(settings);
        _menu.Items.Add(new NativeMenuItemSeparator());
        _menu.Items.Add(_updateItem);
        _menu.Items.Add(quit);
        _menu.Opening += (_, _) => RefreshMenu();

        _tray = new TrayIcon { Icon = _idleIcon, ToolTipText = "LiveBackdrop", Menu = _menu, IsVisible = true };
        MacOSProperties.SetIsTemplateIcon(_tray, true); // drawn in the menu bar's own colour
        TrayIcon.SetIcons(this, new TrayIcons { _tray });

        _app.VirtualCameraChanged += on => { _tray.Icon = on ? _liveIcon : _idleIcon; UpdateStatusText(); };
        _app.StatusChanged += OnStatus;
        _app.AwayChanged += UpdateStatusText;
        _app.VirtualCameraUsageChanged += UpdateStatusText;
        _app.StandbyChanged += UpdateStatusText;
        _app.CleanPlateSuggested += OnPlateSuggested;
        RefreshMenu();
    }

    private void RefreshMenu()
    {
        bool keys = _app.Settings.EnableHotkeys;
        _cameraItem.Header = _app.VirtualCameraOn ? "Turn Camera Off" : "Turn Camera On";
        _removalItem.IsChecked = _app.Settings.BackgroundRemoval;
        _removalItem.Gesture = keys ? new KeyGesture(Key.R, KeyModifiers.Control | KeyModifiers.Alt) : null;
        _awayItem.IsChecked = _app.Away;
        _awayItem.Gesture = keys ? new KeyGesture(Key.B, KeyModifiers.Control | KeyModifiers.Alt) : null;

        var mains = _mainItem.Menu!;
        mains.Items.Clear();
        foreach (var cam in _app.Settings.MainCameras)
        {
            var id = cam.Id;
            var item = new NativeMenuItem(cam.Name) { ToggleType = NativeMenuItemToggleType.Radio, IsChecked = id == _app.Settings.ForegroundCameraId };
            item.Click += (_, _) => _app.SetForeground(id);
            mains.Items.Add(item);
        }
        if (mains.Items.Count > 0) mains.Items.Add(new NativeMenuItemSeparator());
        var addMain = new NativeMenuItem("Add Main Camera…");
        addMain.Click += (_, _) => { ShowWindow(); _window!.AddMainCamera(); };
        mains.Items.Add(addMain);
        var sub = _backgroundItem.Menu!;
        sub.Items.Clear();
        int n = 1;
        foreach (var cam in _app.BackgroundCandidates)
        {
            var id = cam.Id;
            var item = new NativeMenuItem(cam.Name)
            {
                ToggleType = NativeMenuItemToggleType.Radio,
                IsChecked = id == _app.Settings.BackgroundCameraId,
                Gesture = keys && n <= 9 ? new KeyGesture(Key.D0 + n, KeyModifiers.Control | KeyModifiers.Alt) : null,
            };
            item.Click += (_, _) => _app.SetBackground(id);
            sub.Items.Add(item);
            n++;
        }
        if (sub.Items.Count > 0) sub.Items.Add(new NativeMenuItemSeparator());
        var backup = new NativeMenuItem(Texts.BackupName(_app.Settings) + " (backup)")
        {
            ToggleType = NativeMenuItemToggleType.Radio,
            IsChecked = _app.Settings.BackgroundCameraId is null,
            Gesture = keys ? new KeyGesture(Key.D0, KeyModifiers.Control | KeyModifiers.Alt) : null,
        };
        backup.Click += (_, _) => _app.SetBackground(null);
        sub.Items.Add(backup);
        var add = new NativeMenuItem("Add Background…");
        add.Click += (_, _) => { ShowWindow(); _window!.AddBackground(); };
        sub.Items.Add(new NativeMenuItemSeparator());
        sub.Items.Add(add);
        UpdateStatusText();
    }

    private void UpdateStatusText()
    {
        string text = _app.Away ? "Be right back is on (⌃⌥B to return)"
            : !_app.VirtualCameraOn ? (_app.VirtualCameraNeedsDriver ? "LiveBackdrop Camera isn't installed" : "Virtual camera off")
            : _app.VirtualCameraInUse == true ? "In use" + (_app.VirtualCameraUser is { } u ? " by " + u : "")
            : _app.VirtualCameraOnStandby ? "Ready: starts when an app uses the camera"
            : _app.VirtualCameraName + " on";
        _statusItem.Header = text;
        if (_tray is not null) _tray.ToolTipText = "LiveBackdrop — " + text;
    }

    private void OnStatus(PipelineStatus st)
    {
        // Tell the user when the live background drops or comes back, but only while the camera is in use.
        if (_app.VirtualCameraOn && _lastMode is not null && st.BackgroundMode != _lastMode)
        {
            if (st.BackgroundMode == BackgroundMode.Fallback)
            {
                Notify("Background offline", $"Showing the backup ({Texts.BackupName(_app.Settings)})" + (_app.Settings.AutomaticRecovery ? " until it reconnects." : "."));
                _tray.Icon = _warnIcon;
            }
            else if (st.BackgroundMode == BackgroundMode.Live && _lastMode == BackgroundMode.Fallback)
            {
                Notify("Background back", _app.Pipeline?.BackgroundCamera?.Name ?? "");
                _tray.Icon = _liveIcon;
            }
        }
        if (_app.VirtualCameraOn && st.Foreground is SourceState.Failed && _lastMode is not null && !_lastFgFailed)
            Notify("Main camera stopped", st.ForegroundError ?? "The main camera stopped sending video.");
        _lastFgFailed = st.Foreground is SourceState.Failed;
        _lastMode = st.BackgroundMode;
    }

    private void OnPlateSuggested(PlateLibrary.Reason reason)
    {
        if (_window is { CanShowSuggestions: true }) return; // the window shows its own banner
        Notify("Empty-room picture", Texts.Suggestion(reason) + " Open LiveBackdrop to capture it.");
    }

    private bool _updateOfferPending;

    private void OnUpdateChanged()
    {
        var u = MacUpdater.Shared.Available;
        _updateItem.IsVisible = u is not null;
        if (u is not null) _updateItem.Header = $"Download version {u.Version.ToString(3)}…";
        if (!MacUpdater.Shared.ShouldOffer) { _updateOfferPending = false; return; }
        // Not in the middle of a meeting: wait until the camera's free.
        if (_app.VirtualCameraInUse == true) { _updateOfferPending = true; return; }
        _updateOfferPending = false;
        Notify($"LiveBackdrop {u!.Version.ToString(3)} is available", "Choose Download in the LiveBackdrop menu.");
        MacUpdater.Shared.MarkOffered(); // once unasked; it stays in the menu and Options
    }

    internal static void Notify(string title, string body)
    {
        if (!MacNative.Available) return;
        try { MacNative.lb_notify(title, string.IsNullOrEmpty(body) ? " " : body); }
        catch (Exception ex) { Log.Warn("Notification failed: " + ex.Message); }
    }

    // ---- Actions ----------------------------------------------------------------------

    private void ToggleRemoval()
    {
        _app.Settings.BackgroundRemoval = !_app.Settings.BackgroundRemoval;
        _app.ApplyEffects();
    }

    private async Task ToggleCameraAsync()
    {
        if (_app.VirtualCameraOn) { _app.StopVirtualCamera(); return; }
        if (_app.VirtualCameraNeedsDriver)
        {
            ShowWindow();
            if (!await _window!.InstallCameraAsync()) return;
        }
        var err = _app.StartVirtualCamera();
        if (err is not null) Notify("Virtual camera not started", err);
    }

    private async Task RunSetupAsync()
    {
        var setup = new SetupWindow(_app);
        var closed = new TaskCompletionSource();
        setup.Closed += (_, _) => closed.TrySetResult();
        setup.Show();
        setup.Activate();
        await closed.Task;
        ShowWindow();
    }

    private void ShowWindow()
    {
        _window ??= new MainWindow(_app);
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>
    /// Quits and opens LiveBackdrop again: macOS shows a camera that was swapped under a running
    /// app only to apps opened after the swap.
    /// </summary>
    public static void Relaunch()
    {
        // Contents/MacOS/LiveBackdrop → LiveBackdrop.app
        var bundle = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? "")!, "..", ".."));
        if (!bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) { Log.Warn("Can't reopen: not running from an app bundle."); return; }
        Log.Info("Reopening LiveBackdrop so it sees LiveBackdrop Camera");
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("sleep 1; /usr/bin/open \"$0\"");
            psi.ArgumentList.Add(bundle);
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex) { Log.Warn("Couldn't reopen LiveBackdrop: " + ex.Message); return; }
        _current?.Shutdown();
    }

    private void Shutdown()
    {
        if (Quitting) return;
        CleanUp();
        (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }

    /// <summary>Stops everything before the app exits. Runs once, however the quit started.</summary>
    private void CleanUp()
    {
        if (Quitting) return;
        Quitting = true;
        _updateTimer?.Stop();
        OptionsView.HotkeysToggled -= RegisterHotkeys;
        UnregisterHotkeys();
        _window?.Close();
        _tray.IsVisible = false;
        _app.Dispose();
        Log.Info("LiveBackdrop exited");
    }

    // ---- Hotkeys (Carbon RegisterEventHotKey: no Accessibility permission needed) ------

    private const int ControlKey = 0x1000, OptionKey = 0x0800;
    // kVK_ANSI_0 … kVK_ANSI_9, then R and B.
    private static readonly int[] DigitKeyCodes = { 0x1D, 0x12, 0x13, 0x14, 0x15, 0x17, 0x16, 0x1A, 0x1C, 0x19 };
    private const int RKey = 0x0F, BKey = 0x0B, RId = 10, BId = 11;
    private static bool _callbackSet;

    private unsafe void RegisterHotkeys()
    {
        UnregisterHotkeys();
        if (!_app.Settings.EnableHotkeys || !MacNative.Available) return;
        if (!_callbackSet) { MacNative.lb_hotkeys_set_callback(&OnHotkey); _callbackSet = true; }
        var taken = new List<string>();
        for (int i = 0; i <= 9; i++) Register(i, DigitKeyCodes[i], $"⌃⌥{i}", taken);
        Register(RId, RKey, "⌃⌥R", taken);
        Register(BId, BKey, "⌃⌥B", taken);
        if (taken.Count > 0)
            Notify("Some shortcuts aren't available",
                $"{string.Join(", ", taken)} {(taken.Count == 1 ? "is" : "are")} already used by another app. Use the menu bar menu instead.");
    }

    private void Register(int id, int key, string name, List<string> taken)
    {
        if (MacNative.lb_hotkey_register(id, key, ControlKey | OptionKey) == 0) return;
        _app.Log.Warn($"{name} is used by another app; that hotkey isn't available.");
        taken.Add(name);
    }

    private static void UnregisterHotkeys()
    {
        if (!MacNative.Available) return;
        for (int id = 0; id <= BId; id++) MacNative.lb_hotkey_unregister(id);
    }

    [UnmanagedCallersOnly]
    private static void OnHotkey(int id) => Dispatcher.UIThread.Post(() => _current?.HandleHotkey(id));

    private void HandleHotkey(int id)
    {
        switch (id)
        {
            case 0: _app.SetBackground(null); Notify("Background", Texts.BackupName(_app.Settings) + " (backup)"); break;
            case RId:
                ToggleRemoval();
                Notify(_app.Settings.BackgroundRemoval ? "Cut-out on" : "Cut-out off",
                    _app.Settings.BackgroundRemoval ? "The background is behind you." : "Meeting apps see your main camera as it is.");
                break;
            case BId:
                _app.ToggleAway();
                Notify(_app.Away ? "Be right back" : "You're back", _app.Away ? "Meeting apps see your away screen." : "Meeting apps see you again.");
                break;
            case >= 1 and <= 9:
                var list = _app.BackgroundCandidates;
                if (id - 1 < list.Count)
                {
                    _app.SetBackground(list[id - 1].Id);
                    Notify("Background", list[id - 1].Name);
                }
                break;
        }
    }
}
