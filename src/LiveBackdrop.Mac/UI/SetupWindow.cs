using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Host;
using LiveBackdrop.Mac.Platform;

namespace LiveBackdrop.Mac.UI;

/// <summary>First run: add the camera to macOS, choose the main camera and a background, photograph the room.</summary>
internal sealed class SetupWindow : Window
{
    private readonly AppController _app;
    private readonly PreviewView _preview = new() { Width = 400, Height = 225, MaxFps = 20 };
    private readonly ContentControl _page = new() { Width = 500 };
    private readonly TextBlock _step = new() { FontSize = 11.5, Opacity = 0.6 };
    private readonly TextBlock _heading = new() { FontSize = 20, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
    private readonly Button _back = new() { Content = "Back" };
    private readonly Button _next = new() { Content = "Next", IsDefault = true };
    private readonly Button _skip = new() { Content = "Skip setup" };
    private readonly (string Title, Func<Control> Build)[] _pages;
    private int _index;
    private bool _previewing;

    public SetupWindow(AppController app)
    {
        _app = app;
        Title = "Set up LiveBackdrop";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _pages = new (string, Func<Control>)[]
        {
            ("Welcome", BuildWelcome),
            ("Main camera", BuildForeground),
            ("Background", BuildBackground),
            ("The empty room", BuildPlate),
            ("All set", BuildDone),
        };
        _back.Click += (_, _) => Go(_index - 1);
        _next.Click += (_, _) => { if (_index == _pages.Length - 1) Finish(); else Go(_index + 1); };
        _skip.Click += (_, _) => Finish();

        var right = new StackPanel { Spacing = 6, Margin = new Thickness(20, 0, 0, 0), Children = { _preview, Ui.Hint("What meeting apps will see.") } };
        var body = new StackPanel { Orientation = Orientation.Horizontal, Children = { _page, right } };
        var buttons = new DockPanel { Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(_skip, Dock.Left);
        buttons.Children.Add(_skip);
        buttons.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _back, _next } });
        Content = new StackPanel { Margin = new Thickness(24), MinHeight = 420, Children = { _step, _heading, body, buttons } };

        _app.FrameReady += _preview.Submit;
        Opened += (_, _) => Go(0);
    }

    private void Go(int index)
    {
        _index = Math.Clamp(index, 0, _pages.Length - 1);
        _step.Text = $"Step {_index + 1} of {_pages.Length}";
        _heading.Text = _index == _pages.Length - 1 && _app.VirtualCameraNeedsDriver ? "Almost set" : _pages[_index].Title;
        _page.Content = _pages[_index].Build();
        _back.IsEnabled = _index > 0;
        _next.Content = _index == _pages.Length - 1 ? "Finish" : "Next";
        _skip.IsVisible = _index < _pages.Length - 1;
        bool want = _index >= 1;
        if (want && !_previewing) { _app.AcquirePreview(); _previewing = true; }
        _preview.BigText = _app.Settings.ForegroundCameraId is null ? "Choose a main camera" : null;
    }

    private void Finish()
    {
        _app.Settings.SetupCompleted = true;
        _app.ApplyEffects(); // saves
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _app.FrameReady -= _preview.Submit;
        if (_previewing) _app.ReleasePreview();
        if (!_app.Settings.SetupCompleted) { _app.Settings.SetupCompleted = true; _app.SaveNow(); }
        base.OnClosed(e);
    }

    private static TextBlock Para(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };

    private static StackPanel Page(params Control[] children)
    {
        var p = new StackPanel { Spacing = 4 };
        p.Children.AddRange(children);
        return p;
    }

    // ---- 1. Welcome and the virtual camera -----------------------------------------

    private Control BuildWelcome()
    {
        var state = Ui.Text();
        var install = new Button { Content = "Add LiveBackdrop Camera to macOS" };
        void Update()
        {
            bool done = !_app.VirtualCameraNeedsDriver;
            state.Text = done ? "✓ LiveBackdrop Camera is ready."
                : MacVirtualCamera.WaitingForApproval ? "Now turn LiveBackdrop on in System Settings, under Camera Extensions. The guide beside it shows where."
                : "macOS asks you to allow it once.";
            install.IsVisible = !done;
        }
        var reopen = Ui.Button("Reopen LiveBackdrop", App.Relaunch);
        reopen.IsVisible = false;
        install.Click += async (_, _) =>
        {
            install.IsEnabled = false;
            state.Text = "Waiting for macOS…";
            var err = await _app.InstallCameraDriverAsync();
            if (err is not null && !MacVirtualCamera.WaitingForApproval) state.Text = err;
            else
            {
                Update();
                if (MacVirtualCamera.WaitingForApproval) CameraApproval.Show(this);
                // Wait as long as it takes to find the switch. Once macOS says it's done, the camera
                // appears within seconds, or this copy needs reopening to see it.
                DateTime? doneAt = MacVirtualCamera.WaitingForApproval ? null : DateTime.UtcNow;
                while (_app.VirtualCameraNeedsDriver && IsVisible && _index == 0)
                {
                    await Task.Delay(500);
                    if (doneAt is null && !MacVirtualCamera.WaitingForApproval) doneAt = DateTime.UtcNow;
                    if (doneAt is { } t && DateTime.UtcNow - t > TimeSpan.FromSeconds(10)) break;
                }
                CameraApproval.Dismiss();
                Update();
                if (_app.VirtualCameraNeedsDriver && doneAt is not null)
                {
                    state.Text = "LiveBackdrop Camera is on, but LiveBackdrop has to reopen to use it.";
                    install.IsVisible = false;
                    reopen.IsVisible = true;
                }
            }
            install.IsEnabled = true;
        };
        Update();
        return Page(
            Para("LiveBackdrop puts a live camera feed of your choice behind you — your garden, a window, the beach — and shows the result as a camera called \"LiveBackdrop Camera\" in Zoom, Teams, Meet, FaceTime and any other app."),
            Para("Everything happens on this Mac. Nothing is sent to the cloud."),
            Ui.Caption("Add the camera"), state, install, reopen,
            Ui.Hint("If LiveBackdrop isn't in your Applications folder, move it there first: macOS only adds cameras from apps in Applications."));
    }

    // ---- 2. Main camera ------------------------------------------------------------

    private Control BuildForeground()
    {
        var list = new ListBox { Height = 160 };
        var state = Ui.Text();
        var mirror = Ui.Check("Mirror me (like looking in a mirror)");
        mirror.IsChecked = _app.Settings.MirrorForeground;
        mirror.OnChecked(v => { _app.Settings.MirrorForeground = v; _app.ApplyEffects(); });

        IReadOnlyList<MacCameraInfo> found = Array.Empty<MacCameraInfo>();
        async Task FillAsync()
        {
            state.Text = "Looking for cameras…";
            if (!await MacCameras.EnsureAccessAsync())
            {
                state.Text = "LiveBackdrop isn't allowed to use cameras. Turn it on in System Settings › Privacy & Security › Camera, then come back to this step.";
                return;
            }
            try { found = MacCameras.List(); }
            catch (Exception ex) { _app.Log.Warn("Listing cameras failed: " + ex.Message); state.Text = "macOS didn't list this Mac's cameras. Reconnect the camera, then go Back and Next to look again."; return; }
            list.ItemsSource = found.Select(f => f.Name).ToList();
            var current = _app.Settings.FindCamera(_app.Settings.ForegroundCameraId);
            int sel = current is null ? -1 : found.ToList().FindIndex(f => f.Id == current.Address);
            if (sel < 0 && found.Count == 1) sel = 0;
            list.SelectedIndex = sel;
            state.Text = found.Count == 0 ? "No camera found on this Mac. Connect one, or choose Another kind of camera…."
                : list.SelectedIndex < 0 ? "Click the camera that points at you." : "";
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= found.Count) return;
            var f = found[list.SelectedIndex];
            var cam = _app.Settings.MainCameras.FirstOrDefault(c => c.Kind == CameraKind.MacCamera && c.Address == f.Id);
            if (cam is null)
            {
                cam = new CameraDefinition { Name = f.Name, Kind = CameraKind.MacCamera, Address = f.Id, Origin = "setup" };
                _app.AddSource(cam, SourceRole.Main);
            }
            if (cam.Id == _app.Settings.ForegroundCameraId) return;
            _app.SetForeground(cam.Id);
            _preview.BigText = null;
            state.Text = "";
        };
        var other = Ui.Button("Another kind of camera…", async () =>
        {
            var added = await Sources.AddAsync(this, _app, SourceRole.Main);
            if (added is null) return;
            _app.SetForeground(added.Id);
            list.SelectedIndex = -1;
            _preview.BigText = null;
            state.Text = $"Main camera: {added.Name}.";
        });
        _ = FillAsync();
        return Page(Para("Which camera points at you? Usually the Mac's own camera."), list, state, other, mirror);
    }

    // ---- 3. Background ---------------------------------------------------------------

    private Control BuildBackground()
    {
        var list = new ListBox { Height = 150 };
        var note = Ui.Hint("");
        List<CameraDefinition> choices = new();
        bool filling = false;
        void Refill()
        {
            filling = true;
            choices = _app.Settings.Backgrounds.ToList();
            list.ItemsSource = choices.Select(c => $"{c.Name}  ·  {Sources.KindText(c)}{(c.IsBackup ? "  ·  backup" : "")}").ToList();
            list.SelectedIndex = _app.Settings.BackgroundCameraId is { } id ? choices.FindIndex(c => c.Id == id) : choices.FindIndex(c => c.IsBackup);
            note.Text = _app.Settings.Backup is { } b ? $"Backup: {b.Name}. It's shown if a background drops." : "";
            filling = false;
        }
        list.SelectionChanged += (_, _) =>
        {
            if (filling || list.SelectedIndex < 0) return;
            var c = choices[list.SelectedIndex];
            _app.SetBackground(c.IsBackup ? null : c.Id);
        };

        var add = Ui.Button("Add background…", async () =>
        {
            var added = await Sources.AddAsync(this, _app, SourceRole.Background);
            if (added is not null && !added.IsBackup) _app.SetBackground(added.Id);
            Refill();
        });
        var picture = Ui.Button("Just a picture for now…", () => _ = PickPictureAsync(Refill));
        Refill();
        return Page(
            Para("What should appear behind you? A camera somewhere else (a window, the garden), a live stream, a video or a picture. Add as many as you like: ⌃⌥1…9 switches between them."),
            list, Ui.Row(add, picture), note);
    }

    private async Task PickPictureAsync(Action refill)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a picture",
            FileTypeFilter = new[] { FilePickerFileTypes.ImageAll },
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
        // A picture becomes a background, and the backup if there isn't one yet.
        var picture = new CameraDefinition { Name = Path.GetFileNameWithoutExtension(path), Kind = CameraKind.File, Address = path, Origin = "setup", IsBackup = _app.Settings.Backup is null };
        _app.AddSource(picture, SourceRole.Background);
        refill();
    }

    // ---- 4. Empty room ----------------------------------------------------------------

    private Control BuildPlate()
    {
        var state = Ui.Text();
        void Update() => state.Text = _app.CleanPlates.Count > 0 ? $"✓ {_app.CleanPlates.Count} picture(s) saved." : "";
        var capture = Ui.Button("Capture the empty room…", async () => { await new CleanPlateWindow(_app).ShowDialog(this); Update(); });
        capture.IsEnabled = _app.Settings.ForegroundCameraId is not null;
        if (!capture.IsEnabled) state.Text = "Choose a main camera first (step 2).";
        else Update();
        return Page(
            Para("Optional, but it makes a big difference: LiveBackdrop photographs the room with nobody in it, then knows exactly what to remove, like a green screen."),
            Para("You can add more later for other times of day; LiveBackdrop picks the best match by itself."),
            capture, state);
    }

    // ---- 5. Done ----------------------------------------------------------------------

    private Control BuildDone()
    {
        var login = Ui.Check("Open LiveBackdrop when you log in (recommended)");
        login.IsChecked = LoginItem.IsEnabled(_app.Settings.RunAtStartup);
        login.OnChecked(v => { LoginItem.Set(v); _app.Settings.RunAtStartup = v; _app.SaveNow(); });
        var tips = new Control[]
        {
            Ui.Caption("Tips"),
            Para("• ⌃⌥1…9 switches the background during a meeting, ⌃⌥0 shows the backup, ⌃⌥H shows only the background, and ⌃⌥B hides you when you step away.\n• Add more with + next to Backgrounds. Look, on the right, adjusts colours and edges.\n• LiveBackdrop lives in the menu bar. Run this setup again any time from Settings › General."),
        };
        if (_app.VirtualCameraNeedsDriver)
        {
            // Don't promise a camera that meeting apps can't see yet.
            var page = Page(
                Ui.Caption("One step left: add the camera"),
                Para(MacVirtualCamera.WaitingForApproval
                    ? "LiveBackdrop Camera is waiting for you to allow it in System Settings › General › Login Items & Extensions › Camera Extensions. Until then, Zoom, Teams and other apps can't see it."
                    : "LiveBackdrop Camera isn't added to macOS yet, so Zoom, Teams and other apps can't see it."),
                Ui.Button("Go to step 1 to add it", () => Go(0)),
                Ui.Hint("You can also finish now and add it later from Settings."),
                login);
            page.Children.AddRange(tips);
            return page;
        }
        var done = Page(
            Para("In Zoom, Teams, Meet, FaceTime or any app, choose \"LiveBackdrop Camera\" as your camera. LiveBackdrop starts by itself when an app opens it, and rests when the meeting ends."),
            login);
        done.Children.AddRange(tips);
        if (!_app.VirtualCameraOn)
        {
            var err = _app.StartVirtualCamera();
            if (err is not null) done.Children.Add(Para("The virtual camera couldn't start: " + err));
        }
        return done;
    }
}
