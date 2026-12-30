using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.App.Platform;
using LiveBackdrop.Core.Pipeline;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>
/// The app lives in the system tray. The menu (and global hotkeys) cover
/// everything needed mid-meeting: switch background, toggle removal, and
/// start/stop the virtual camera, without opening the window.
/// </summary>
public sealed class TrayAppContext : ApplicationContext
{
    private readonly AppController _app;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _backgroundMenu = new("&Background");
    private readonly ToolStripMenuItem _removalItem = new("Cut me &out");
    private readonly ToolStripMenuItem _mainItem = new("&Main camera");
    private readonly ToolStripMenuItem _statusItem = new() { Enabled = false };
    private readonly ToolStripMenuItem _cameraItem = new();
    private readonly ToolStripMenuItem _awayItem = new("Be right &back");
    private readonly ToolStripMenuItem _hideItem = new("&Hide me");
    private readonly ToolStripMenuItem _updateItem = new() { Visible = false };
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 20_000 };
    private bool _updateOfferPending;
    private readonly HotkeyWindow _hotkeys = new();
    private MainForm? _form;
    private BackgroundMode? _lastMode;

    public TrayAppContext(AppController app, bool startMinimized, bool justUpdated = false)
    {
        _app = app;
        if (justUpdated) startMinimized = false; // they clicked Update, so show them it worked

        var menu = new ContextMenuStrip();
        // Windows order: the default action (bold) first, then what you do in a meeting, then the app itself.
        menu.Items.Add(new ToolStripMenuItem("&Open LiveBackdrop", null, (_, _) => ShowWindow()) { Font = new Font(menu.Font, FontStyle.Bold) });
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_backgroundMenu);
        menu.Items.Add(_mainItem);
        menu.Items.Add(_removalItem);
        menu.Items.Add(_hideItem);
        menu.Items.Add(_awayItem);
        menu.Items.Add(_cameraItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("&Settings…", null, (_, _) => ShowSettings()));
        menu.Items.Add(_updateItem);
        menu.Items.Add(new ToolStripMenuItem("E&xit", null, (_, _) => Exit()));
        menu.Opening += (_, _) => RefreshMenu();
        _cameraItem.Click += (_, _) => ToggleCamera();
        _removalItem.Click += (_, _) => ToggleRemoval();
        _awayItem.Click += (_, _) => _app.ToggleAway();
        _hideItem.Click += (_, _) => _app.ToggleHidden();
        _updateItem.Click += async (_, _) => await Updater.Shared.InstallAsync(null);
        Updater.Shared.Exit = Exit;
        Updater.Shared.Changed += OnUpdateChanged;
        _app.VirtualCameraUsageChanged += () => { if (_updateOfferPending) OnUpdateChanged(); };
        // First check shortly after start, then every few hours (it only asks GitHub once a day).
        _updateTimer.Tick += async (_, _) => { _updateTimer.Interval = 6 * 3600_000; await Updater.Shared.CheckAsync(); };
        _updateTimer.Start();
        _app.AwayChanged += UpdateTrayText;
        _app.HiddenChanged += UpdateTrayText;

        _tray = new NotifyIcon { Icon = AppIcons.Idle, Text = "LiveBackdrop", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => ShowWindow();

        _app.VirtualCameraChanged += on => { _tray.Icon = on ? AppIcons.Live : AppIcons.Idle; UpdateTrayText(); };
        _app.StatusChanged += OnStatus;
        _app.CleanPlateSuggested += OnPlateSuggested;
        _app.VirtualCameraUsageChanged += UpdateTrayText;
        _app.StandbyChanged += UpdateTrayText;
        _tray.BalloonTipClicked += (_, _) => { var a = _balloonClick; _balloonClick = null; a?.Invoke(); };
        _tray.BalloonTipClosed += (_, _) => _balloonClick = null;
        OptionsPanel.HotkeysToggled += RegisterHotkeys;
        RegisterHotkeys();

        _ = _app.RefreshWyzeCamerasAsync();

        if (_app.Settings.StartVirtualCameraOnLaunch)
        {
            var err = _app.StartVirtualCamera();
            // On first run the setup installs the driver; don't complain about it first.
            if (err is not null && (_app.Settings.SetupCompleted || !_app.VirtualCameraNeedsDriver))
                Balloon("Virtual camera not started", err, ToolTipIcon.Warning);
        }
        // First run: walk through setup. Settings from before the wizard existed count as set up.
        if (!_app.Settings.SetupCompleted && _app.Settings.Cameras.Count > 0) { _app.Settings.SetupCompleted = true; _app.SaveNow(); }
        if (!_app.Settings.SetupCompleted) RunSetup();
        else if (!startMinimized) ShowWindow();
        else Balloon("LiveBackdrop is running", "It's in the tray. Double-click the icon to open it.", ToolTipIcon.Info);
        if (justUpdated) Balloon("LiveBackdrop is up to date", $"Now running version {LiveBackdrop.App.Platform.Updater.Current.ToString(3)}.", ToolTipIcon.Info);
    }

    private void RefreshMenu()
    {
        _cameraItem.Text = _app.VirtualCameraOn ? "&Turn camera off" : "&Turn camera on";
        _statusItem.Text = _app.Away ? "Be right back is showing"
            : _app.Hidden ? "Hide me is on: only the background shows"
            : !_app.VirtualCameraOn ? "Camera off"
            : _app.VirtualCameraInUse == true ? "In use by " + (_app.VirtualCameraUser ?? "an app")
            : _app.VirtualCameraOnStandby ? "Camera ready, starts when an app uses it"
            : "Camera on, not in use";
        _removalItem.Checked = _app.Settings.BackgroundRemoval;
        _awayItem.Checked = _app.Away;
        _awayItem.ShortcutKeyDisplayString = _app.Settings.EnableHotkeys ? "Ctrl+Alt+B" : null;
        _hideItem.Checked = _app.Hidden;
        _hideItem.ShortcutKeyDisplayString = _app.Settings.EnableHotkeys ? "Ctrl+Alt+H" : null;

        _removalItem.ShortcutKeyDisplayString = _app.Settings.EnableHotkeys ? "Ctrl+Alt+R" : null;
        _mainItem.DropDownItems.Clear();
        foreach (var cam in _app.Settings.MainCameras)
        {
            var id = cam.Id;
            _mainItem.DropDownItems.Add(new ToolStripMenuItem(cam.Name, null, (_, _) => _app.SetForeground(id)) { Checked = id == _app.Settings.ForegroundCameraId });
        }
        if (_mainItem.DropDownItems.Count > 0) _mainItem.DropDownItems.Add(new ToolStripSeparator());
        _mainItem.DropDownItems.Add(new ToolStripMenuItem("&Add main camera…", null, (_, _) => { ShowWindow(); _form!.AddMainCamera(); }));

        _backgroundMenu.DropDownItems.Clear();
        int n = 1;
        foreach (var cam in _app.BackgroundCandidates)
        {
            var id = cam.Id;
            _backgroundMenu.DropDownItems.Add(new ToolStripMenuItem(cam.Name, null, (_, _) => _app.SetBackground(id))
            {
                Checked = id == _app.Settings.BackgroundCameraId,
                ShortcutKeyDisplayString = _app.Settings.EnableHotkeys && n <= 9 ? $"Ctrl+Alt+{n}" : null,
            });
            n++;
        }
        if (n > 1) _backgroundMenu.DropDownItems.Add(new ToolStripSeparator());
        _backgroundMenu.DropDownItems.Add(new ToolStripMenuItem(BackupName + " (backup)", null, (_, _) => _app.SetBackground(null))
        {
            Checked = _app.Settings.BackgroundCameraId is null,
            ShortcutKeyDisplayString = _app.Settings.EnableHotkeys ? "Ctrl+Alt+0" : null,
        });
        _backgroundMenu.DropDownItems.Add(new ToolStripSeparator());
        _backgroundMenu.DropDownItems.Add(new ToolStripMenuItem("&Add background…", null, (_, _) => { ShowWindow(); _form!.AddBackground(); }));
    }

    /// <summary>The backup's name, or the built-in gradient when there's no backup.</summary>
    private string BackupName => _app.Settings.Backup?.Name ?? "Built-in gradient";

    private void RegisterHotkeys()
    {
        _hotkeys.UnregisterAll();
        if (!_app.Settings.EnableHotkeys) return;
        var taken = new List<string>();
        if (!_hotkeys.RegisterCtrlAlt(Keys.D0, () => { _app.SetBackground(null); Balloon("Background", BackupName + " (backup)", ToolTipIcon.None); }))
            taken.Add("Ctrl+Alt+0");
        for (int i = 1; i <= 9; i++)
        {
            int index = i - 1;
            if (!_hotkeys.RegisterCtrlAlt(Keys.D0 + i, () =>
            {
                var list = _app.BackgroundCandidates;
                if (index < list.Count)
                {
                    _app.SetBackground(list[index].Id);
                    Balloon("Background", list[index].Name, ToolTipIcon.None);
                }
            }))
                taken.Add($"Ctrl+Alt+{i}");
        }
        if (!_hotkeys.RegisterCtrlAlt(Keys.R, () =>
            {
                ToggleRemoval();
                Balloon(_app.Settings.BackgroundRemoval ? "Cut-out on" : "Cut-out off",
                    _app.Settings.BackgroundRemoval ? "The background is behind you." : "Meeting apps see your main camera as it is.", ToolTipIcon.None);
            }))
        {
            _app.Log.Warn("Ctrl+Alt+R is used by another app; cut-out hotkey not available.");
            taken.Add("Ctrl+Alt+R");
        }
        if (!_hotkeys.RegisterCtrlAlt(Keys.B, () =>
            {
                _app.ToggleAway();
                Balloon(_app.Away ? "Be right back" : "You're back", _app.Away ? "Meeting apps see your away screen." : "Meeting apps see you again.", ToolTipIcon.None);
            }))
        {
            _app.Log.Warn("Ctrl+Alt+B is used by another app; 'Be right back' hotkey not available.");
            taken.Add("Ctrl+Alt+B");
        }
        if (!_hotkeys.RegisterCtrlAlt(Keys.H, () =>
            {
                _app.ToggleHidden();
                Balloon(_app.Hidden ? "Hide me" : "You're back", _app.Hidden ? "Meeting apps see only the background." : "Meeting apps see you again.", ToolTipIcon.None);
            }))
        {
            _app.Log.Warn("Ctrl+Alt+H is used by another app; 'Hide me' hotkey not available.");
            taken.Add("Ctrl+Alt+H");
        }
        if (taken.Count > 0)
            Balloon("Some shortcuts aren't available",
                $"{string.Join(", ", taken)} {(taken.Count == 1 ? "is" : "are")} already used by another app. Use the tray menu instead.", ToolTipIcon.Warning);
    }

    private void ToggleRemoval()
    {
        _app.Settings.BackgroundRemoval = !_app.Settings.BackgroundRemoval;
        _app.ApplyEffects();
    }

    private void ToggleCamera()
    {
        if (_app.VirtualCameraOn) { _app.StopVirtualCamera(); return; }
        var err = _app.StartVirtualCamera();
        if (err is not null) Balloon("Virtual camera not started", err, ToolTipIcon.Warning);
    }

    private void OnStatus(PipelineStatus st)
    {
        // Tell the user when the live background drops or comes back, but only while the camera is in use.
        if (_app.VirtualCameraOn && _lastMode is not null && st.BackgroundMode != _lastMode)
        {
            if (st.BackgroundMode == BackgroundMode.Fallback)
            {
                Balloon("Background offline", $"Showing the backup ({BackupName})" + (_app.Settings.AutomaticRecovery ? " until it reconnects." : "."), ToolTipIcon.Warning);
                _tray.Icon = AppIcons.Warning;
            }
            else if (st.BackgroundMode == BackgroundMode.Live && _lastMode == BackgroundMode.Fallback)
            {
                Balloon("Background back", _app.Pipeline?.BackgroundCamera?.Name ?? "", ToolTipIcon.Info);
                _tray.Icon = AppIcons.Live;
            }
        }
        if (_app.VirtualCameraOn && st.Foreground is SourceState.Failed && _lastMode is not null && _lastFgFailed is false)
            Balloon("Main camera stopped", st.ForegroundError ?? "The main camera stopped sending video.", ToolTipIcon.Error);
        _lastFgFailed = st.Foreground is SourceState.Failed;
        _lastMode = st.BackgroundMode;
    }

    private bool _lastFgFailed;
    private Action? _balloonClick;

    private void UpdateTrayText()
    {
        string text = _app.Away ? "LiveBackdrop — be right back (Ctrl+Alt+B to return)"
            : _app.Hidden ? "LiveBackdrop — hide me (Ctrl+Alt+H to return)"
            : !_app.VirtualCameraOn ? "LiveBackdrop"
            : _app.VirtualCameraInUse == true ? "LiveBackdrop — in use by " + (_app.VirtualCameraUser ?? "an app")
            : _app.VirtualCameraOnStandby ? "LiveBackdrop — camera ready, starts when an app uses it"
            : "LiveBackdrop — " + _app.VirtualCameraName + " on";
        _tray.Text = text.Length > 63 ? text[..62] + "…" : text; // NotifyIcon's limit
    }

    private void OnPlateSuggested(LiveBackdrop.Core.Imaging.PlateLibrary.Reason reason)
    {
        if (_form is { IsDisposed: false } f && f.CanShowSuggestions) return; // the window shows its own banner
        Balloon("Empty-room picture", LiveBackdrop.App.UI.MainForm.SuggestionText(reason) + " Click to capture it.", ToolTipIcon.Info, () =>
        {
            if (_app.VirtualCameraInUse == true) return; // a meeting started meanwhile
            ShowWindow();
            _form!.ShowCleanPlate();
        });
    }

    private void Balloon(string title, string text, ToolTipIcon icon, Action? onClick = null)
    {
        _balloonClick = onClick;
        _tray.ShowBalloonTip(onClick is null ? 3000 : 10000, title, string.IsNullOrEmpty(text) ? " " : text, icon);
    }

    private void OnUpdateChanged()
    {
        var u = Updater.Shared.Available;
        _updateItem.Visible = u is not null;
        if (u is not null) _updateItem.Text = $"&Update to {u.Version.ToString(3)}…";
        if (!Updater.Shared.ShouldOffer) { _updateOfferPending = false; return; }
        // Not in the middle of a meeting: wait until the camera's free.
        if (_app.VirtualCameraInUse == true) { _updateOfferPending = true; return; }
        _updateOfferPending = false;
        Balloon($"LiveBackdrop {u!.Version.ToString(3)} is available", "Click to update. It takes a few seconds and keeps your settings.", ToolTipIcon.Info,
            async () => await Updater.Shared.InstallAsync(null));
        Updater.Shared.MarkOffered(); // once unasked; it stays in the tray menu and Options
    }

    private void RunSetup()
    {
        using (var wizard = new SetupWizardForm(_app)) wizard.ShowDialog();
        ShowWindow();
    }

    /// <summary>Opens Settings by itself, without the main window.</summary>
    private void ShowSettings()
    {
        if (_form is null || _form.IsDisposed) _form = new MainForm(_app);
        _form.ShowSettings();
    }

    private void ShowWindow()
    {
        if (_form is null || _form.IsDisposed) _form = new MainForm(_app);
        _form.Show();
        if (_form.WindowState == FormWindowState.Minimized) _form.WindowState = FormWindowState.Normal;
        _form.Activate();
    }

    private void Exit()
    {
        _updateTimer.Dispose();
        OptionsPanel.HotkeysToggled -= RegisterHotkeys;
        _hotkeys.Dispose();
        _tray.Visible = false;
        _form?.Dispose();
        _app.Dispose();
        _tray.Dispose();
        ExitThread();
    }
}
