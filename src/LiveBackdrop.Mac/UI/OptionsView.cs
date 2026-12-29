using Avalonia.Controls;
using Avalonia.Platform.Storage;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Host;
using LiveBackdrop.Mac.Native;
using LiveBackdrop.Mac.Platform;

namespace LiveBackdrop.Mac.UI;

/// <summary>Less frequently changed settings. Engine changes apply with "Apply" (they restart the pipeline).</summary>
internal sealed class OptionsView : UserControl
{
    private static readonly int[] FrameRates = { 15, 24, 30 };
    private static readonly string[] BuiltInQualities = { "Fast", "Balanced", "Accurate" };
    private static readonly (string Text, int Width)[] ModelQualities = { ("Fast", 256), ("Balanced", 384), ("High", 512), ("Best", 768) };

    private readonly AppController _app;
    private readonly Window _owner;
    private readonly TextBlock _cameraStatus = Ui.Text();
    private readonly Button _cameraInstall = new();
    private readonly Button _cameraRemove = new() { Content = "Remove" };
    private readonly ComboBox _fps = new() { Width = 120 };
    private readonly ComboBox _finder = new() { Width = 320 };
    private readonly ComboBox _quality = new() { Width = 200 };
    private readonly TextBlock _modelStatus = Ui.Hint("");
    private readonly Button _modelDownload = new() { Content = "Download the model" };
    private readonly CheckBox _focus = Ui.Check("Run the AI only around you (faster)");
    private readonly CheckBox _still = Ui.Check("Skip the AI while nothing moves (faster)");
    private readonly NumericUpDown _stall = new() { Minimum = 2, Maximum = 120, Increment = 1, Width = 120, FormatString = "0" };
    private readonly TextBox _ffmpeg = new() { Width = 240, Watermark = "Auto-detect" };
    private readonly TextBlock _ffmpegFound = Ui.Hint("");
    private readonly TextBlock _wyzeStatus = Ui.Text();
    private readonly CheckBox _login = Ui.Check("Open LiveBackdrop when you log in");
    private readonly CheckBox _minimized = Ui.Check("Start in the menu bar without opening the window");
    private readonly CheckBox _autoCam = Ui.Check("Turn the virtual camera on at launch");
    private readonly CheckBox _onDemand = Ui.Check("Only work while an app is showing the camera (saves power)");
    private readonly CheckBox _hotkeys = Ui.Check("Global hotkeys (⌃⌥0…9, ⌃⌥R, ⌃⌥B)");
    private readonly CheckBox _checkUpdates = Ui.Check("Check for new versions once a day");
    private readonly TextBlock _updateStatus = Ui.Text();
    private readonly Button _updateButton = new();
    private bool _loading;
    private readonly Avalonia.Threading.DispatcherTimer _engineTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly TextBlock _engineNote = Ui.Hint("");
    private Button _wyzeForget = null!;

    /// <summary>The Settings window's panes. The main window adds its camera and reconnect controls to Camera and Advanced.</summary>
    public StackPanel General { get; } = new() { Margin = new Avalonia.Thickness(20, 16, 20, 6) };
    public StackPanel Camera { get; } = new() { Margin = new Avalonia.Thickness(20, 16, 20, 6) };
    public StackPanel Accounts { get; } = new() { Margin = new Avalonia.Thickness(20, 16, 20, 6) };
    public StackPanel Advanced { get; } = new() { Margin = new Avalonia.Thickness(20, 16, 20, 6) };

    /// <summary>Raised when hotkey enablement changes, so the menu bar can re-register.</summary>
    public static event Action? HotkeysToggled;

    public OptionsView(AppController app, Window owner)
    {
        _app = app;
        _owner = owner;
        foreach (var f in FrameRates) _fps.Items.Add($"{f} fps");
        _finder.Items.Add("Built into macOS (recommended)");
        _finder.Items.Add("Downloadable model (about 15 MB)");

        _cameraInstall.Click += async (_, _) =>
        {
            if (_owner is MainWindow mw) await mw.InstallCameraAsync();
            else await _app.InstallCameraDriverAsync();
            UpdateStatusLabels();
        };
        _cameraRemove.Click += async (_, _) =>
        {
            if (!await Dialogs.ConfirmAsync(_owner, "LiveBackdrop Camera", "Remove LiveBackdrop Camera from macOS? Meeting apps will no longer see it.", "Remove")) return;
            if (_app.VirtualCameraOn) _app.StopVirtualCamera();
            var err = await _app.UninstallCameraDriverAsync();
            if (err is not null) await Dialogs.InfoAsync(_owner, "LiveBackdrop Camera", err);
            UpdateStatusLabels();
        };
        _modelDownload.Click += async (_, _) => await DownloadModelAsync();
        _finder.SelectionChanged += (_, _) => { if (!_loading) { ShowQualities(); EngineChanged(); } };
        _fps.SelectionChanged += (_, _) => EngineChanged();
        _quality.SelectionChanged += (_, _) => EngineChanged();
        _focus.OnChecked(_ => EngineChanged());
        _still.OnChecked(_ => EngineChanged());
        _ffmpeg.LostFocus += (_, _) => { if ((_ffmpeg.Text ?? "").Trim() != (_app.Settings.FfmpegPath ?? "")) EngineChanged(); };
        _ffmpeg.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) EngineChanged(); };
        _engineTimer.Tick += (_, _) => { _engineTimer.Stop(); ApplyEngine(); };

        var browse = Ui.Button("Choose…", () => _ = BrowseFfmpegAsync());
        _wyzeForget = Ui.Button("Forget Wyze account", () => _ = ForgetWyzeAsync());

        Ui.Name(_stall, "Seconds without a picture before reconnecting");
        Ui.Name(_ffmpeg, "ffmpeg location");
        Ui.Name(_fps, "Frame rate");
        Ui.Name(_finder, "How LiveBackdrop finds you");
        Ui.Name(_quality, "Quality");

        // The Settings window's panes (General, Camera, Accounts, Advanced), each a column of grouped boxes.
        General.Children.Add(Ui.Group(null, null, _login, _minimized, _autoCam, _hotkeys));
        General.Children.Add(Ui.Group("LiveBackdrop Camera", "Running only while an app watches saves power: LiveBackdrop rests between meetings.",
            new StackPanel { Spacing = 6, Children = { _cameraStatus, Ui.Row(_cameraInstall, _cameraRemove) } },
            _onDemand,
            Ui.LabeledRow("Frame rate (1280 × 720)", _fps)));
        General.Children.Add(Ui.Group("Updates", "Asks GitHub for the latest release; nothing about you or your cameras is sent.",
            _checkUpdates, new StackPanel { Spacing = 6, Children = { _updateStatus, _updateButton } }));
        General.Children.Add(Ui.Group("Help", $"LiveBackdrop {MacUpdater.Current.ToString(3)}. All video processing happens on this Mac; nothing is sent to the cloud.",
            Ui.Row(Ui.Button("Request Help…", () => _ = RequestHelpAsync()), Ui.Button("Run Setup Again", () => _ = RunSetupAsync()),
                Ui.Button("Show Log Folder", () => Reveal(_app.Log.CurrentFile)),
                Ui.Button("Copy Diagnostics", () => _ = CopyDiagnosticsAsync()))));

        Camera.Children.Add(Ui.Group("Finding you in the picture",
            "Built into macOS runs on this Mac's Neural Engine and needs no download. The model is the one the Windows version uses; try it if the edges look better to you.",
            Ui.LabeledRow("Method", _finder), Ui.LabeledRow("Quality", _quality),
            new StackPanel { Spacing = 6, Children = { _modelStatus, _modelDownload } },
            _focus, _still, _engineNote));

        Accounts.Children.Add(Ui.Group("Wyze", "LiveBackdrop signs in only to find your cameras and refresh their addresses. Video stays on your network.",
            _wyzeStatus, _wyzeForget));

        Advanced.Children.Add(Ui.Group("Reconnecting", null,
            Ui.Row(Ui.Text("Reconnect a background after"), _stall, Ui.Text("seconds without a picture"))));
        Advanced.Children.Add(Ui.Group("Video tool (ffmpeg)", "Opens network cameras, streams and video files. LiveBackdrop includes it; choose another copy only if you need to.",
            Ui.Row(_ffmpeg, browse), _ffmpegFound));

        _minimized.OnChecked(v => Save(s => s.StartMinimized = v));
        _autoCam.OnChecked(v => Save(s => s.StartVirtualCameraOnLaunch = v));
        _onDemand.OnChecked(v => Save(s => s.CameraOnDemand = v));
        _hotkeys.OnChecked(v => { Save(s => s.EnableHotkeys = v); if (!_loading) HotkeysToggled?.Invoke(); });
        _checkUpdates.OnChecked(v => Save(s => s.CheckForUpdates = v));
        _stall.ValueChanged += (_, _) => Save(s => s.StallTimeoutSeconds = (int)(_stall.Value ?? 10));
        _login.OnChecked(v =>
        {
            if (_loading) return;
            if (!LoginItem.Set(v)) _ = Dialogs.InfoAsync(_owner, "Open at login", "macOS didn't allow it. You can add LiveBackdrop in System Settings › General › Login Items.");
            Save(s => s.RunAtStartup = v);
        });
        _updateButton.Click += async (_, _) =>
        {
            if (MacUpdater.Shared.Available is not null) { MacUpdater.Shared.OpenDownloadPage(); return; }
            _updateButton.IsEnabled = false;
            _updateStatus.Text = "Checking…";
            await MacUpdater.Shared.CheckAsync(force: true);
            _updateButton.IsEnabled = true;
            UpdateUpdateStatus();
        };
        MacUpdater.Shared.Changed += UpdateUpdateStatus;
        DetachedFromVisualTree += (_, _) => MacUpdater.Shared.Changed -= UpdateUpdateStatus;
        UpdateUpdateStatus();
    }

    public void LoadFromSettings()
    {
        _loading = true;
        try
        {
            var s = _app.Settings;
            _fps.SelectedIndex = Math.Max(0, Array.IndexOf(FrameRates, s.OutputFps));
            _finder.SelectedIndex = s.PersonFinder == PersonFinder.Model ? 1 : 0;
            ShowQualities();
            _focus.IsChecked = s.FocusOnPerson;
            _still.IsChecked = s.SkipStillFrames;
            _stall.Value = Math.Clamp(s.StallTimeoutSeconds, 2, 120);
            _ffmpeg.Text = s.FfmpegPath ?? "";
            _login.IsChecked = LoginItem.IsEnabled(s.RunAtStartup);
            _minimized.IsChecked = s.StartMinimized;
            _autoCam.IsChecked = s.StartVirtualCameraOnLaunch;
            _onDemand.IsChecked = s.CameraOnDemand;
            _hotkeys.IsChecked = s.EnableHotkeys;
            _checkUpdates.IsChecked = s.CheckForUpdates;
        }
        finally { _loading = false; }
        UpdateStatusLabels();
    }

    private bool ModelChosen => _finder.SelectedIndex == 1;

    private void ShowQualities()
    {
        var s = _app.Settings;
        _quality.Items.Clear();
        if (ModelChosen)
        {
            foreach (var (t, _) in ModelQualities) _quality.Items.Add(t);
            int q = Array.FindIndex(ModelQualities, x => x.Width == s.SegmentationWidth);
            _quality.SelectedIndex = q < 0 ? 2 : q;
        }
        else
        {
            foreach (var t in BuiltInQualities) _quality.Items.Add(t);
            _quality.SelectedIndex = Math.Clamp(s.BuiltInQuality, 0, 2);
        }
        UpdateModelStatus();
    }

    private void UpdateModelStatus()
    {
        bool need = ModelChosen && _app.ModelPath is null;
        _modelDownload.IsVisible = need;
        _modelStatus.IsVisible = ModelChosen;
        _modelStatus.Text = need ? "The model (about 15 MB) hasn't been downloaded yet." : "Model downloaded.";
    }

    private void UpdateStatusLabels()
    {
        bool installed = !_app.VirtualCameraNeedsDriver;
        _cameraStatus.Text = installed
            ? "\"LiveBackdrop Camera\" is installed. Choose it as the camera in Zoom, Teams, Meet, FaceTime…"
            : MacVirtualCamera.WaitingForApproval
                ? "Waiting for you to allow it in System Settings › General › Login Items & Extensions › Camera Extensions."
                : "Not installed. macOS asks you to allow it once.";
        _cameraInstall.Content = installed ? "Reinstall" : "Install camera";
        _cameraRemove.IsVisible = installed;
        _ffmpegFound.Text = _app.FfmpegPath is null ? "Not found. Network cameras and video files need it; cameras on this Mac don't." : "Using " + _app.FfmpegPath;
        _wyzeStatus.Text = _app.Settings.Wyze is { IsComplete: true } w
            ? $"Wyze: signed in as {w.Email}. Camera addresses are refreshed automatically when LiveBackdrop starts."
            : "No accounts. Adding a Wyze camera asks you to sign in to Wyze.";
        _wyzeForget.IsVisible = _app.Settings.Wyze is not null;
        UpdateModelStatus();
    }

    private void UpdateUpdateStatus()
    {
        var u = MacUpdater.Shared;
        var cur = MacUpdater.Current.ToString(3);
        _updateStatus.Text = u.Available is { } a ? $"Version {a.Version.ToString(3)} is available (you have {cur})."
            : u.LastError is { } e ? "Couldn't check: " + e
            : _app.Settings.LastUpdateCheckUtc is { } t ? $"Up to date (version {cur}, checked {t.ToLocalTime():g})."
            : $"Version {cur}.";
        _updateButton.Content = u.Available is { } b ? $"Download {b.Version.ToString(3)}…" : "Check now";
    }

    private async Task DownloadModelAsync()
    {
        _modelDownload.IsEnabled = false;
        try
        {
            var progress = new Progress<double>(p => _modelStatus.Text = $"Downloading… {p:P0}");
            await ModelStore.DownloadAsync(AppController.Http, progress, _app.Log);
            _app.ModelInstalled();
        }
        catch (Exception ex) { _app.Log.Warn("Model download failed: " + ex.Message); _modelStatus.Text = "The download didn't finish. Check the internet connection, then click Download the model again."; _modelDownload.IsEnabled = true; return; }
        _modelDownload.IsEnabled = true;
        UpdateModelStatus();
    }

    private async Task BrowseFfmpegAsync()
    {
        var files = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose ffmpeg", AllowMultiple = false });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) { _ffmpeg.Text = path; EngineChanged(); }
    }

    private async Task RunSetupAsync()
    {
        await new SetupWindow(_app).ShowDialog(_owner);
        if (_owner is MainWindow mw) mw.LoadFromSettings(); else LoadFromSettings();
    }

    /// <summary>Copies the report and opens an email to paste it into; nothing is sent until the user does.</summary>
    private async Task RequestHelpAsync()
    {
        try
        {
            var problem = await Dialogs.PromptAsync(_owner, "Request Help", "What's going wrong?", "");
            if (problem is null) return;
            var (text, file) = MacDiagnostics.Save(_app);
            int choice = await Dialogs.ChooseAsync(_owner, "Request Help",
                $"LiveBackdrop will copy a report and open an email to {HelpRequest.Address}. Paste the report in with ⌘V. Nothing is sent until you press Send.\n\n"
                + "The report has details of this Mac, your LiveBackdrop settings and the recent log. Passwords, keys and sign-in names are removed. "
                + "Camera names and network addresses stay in, so look it over.", "Open Email", "Show the Report", "Cancel");
            if (choice == 1) Reveal(file);
            if (choice != 0) return;
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip) await clip.SetTextAsync(text);
            var link = HelpRequest.MailLink(problem, MacUpdater.Current.ToString(3), text.Split("\n## AI")[0], "⌘V");
            System.Diagnostics.Process.Start("open", new[] { link });
        }
        catch (Exception ex) { await Dialogs.InfoAsync(_owner, "Request Help", ex.Message); }
    }

    private async Task CopyDiagnosticsAsync()
    {
        try
        {
            var (text, file) = MacDiagnostics.Save(_app);
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clip) await clip.SetTextAsync(text);
            if (await Dialogs.ConfirmAsync(_owner, "Diagnostics",
                    "A report is on the clipboard and saved as\n" + file + "\n\nPaste it into a GitHub issue or an email. Passwords, keys, "
                    + "sign-in names and stream credentials are removed, but please look it over first.", "Show the file", "Close"))
                Reveal(file);
        }
        catch (Exception ex) { await Dialogs.InfoAsync(_owner, "Diagnostics", ex.Message); }
    }

    private static void Reveal(string file)
    {
        try { System.Diagnostics.Process.Start("open", new[] { "-R", file }); } catch { /* nothing to do */ }
    }

    /// <summary>Engine settings restart the video, so a burst of changes is applied once, shortly after the last.</summary>
    private void EngineChanged()
    {
        if (_loading) return;
        _engineTimer.Stop();
        _engineTimer.Start();
    }

    private void ApplyEngine()
    {
        var s = _app.Settings;
        var ffmpeg = string.IsNullOrWhiteSpace(_ffmpeg.Text) ? null : _ffmpeg.Text.Trim();
        string? ffmpegProblem = null;
        if (ffmpeg is not null && !File.Exists(ffmpeg))
        {
            ffmpegProblem = "There's no file at that location, so LiveBackdrop kept using the one it had. Choose ffmpeg again, or clear the box to find it automatically.";
            ffmpeg = s.FfmpegPath;
        }
        s.OutputWidth = MacVirtualCamera.Width;
        s.OutputHeight = MacVirtualCamera.Height;
        s.OutputFps = FrameRates[Math.Max(0, _fps.SelectedIndex)];
        s.PersonFinder = ModelChosen ? PersonFinder.Model : PersonFinder.BuiltIn;
        if (ModelChosen) s.SegmentationWidth = ModelQualities[Math.Max(0, _quality.SelectedIndex)].Width;
        else s.BuiltInQuality = Math.Max(0, _quality.SelectedIndex);
        s.FocusOnPerson = _focus.IsChecked == true;
        s.SkipStillFrames = _still.IsChecked == true;
        s.FfmpegPath = ffmpeg;
        s.Normalize();
        _app.SaveNow();
        _app.RefreshFfmpeg();
        _app.RebuildPipeline();
        UpdateStatusLabels();
        if (ffmpegProblem is not null) _ffmpegFound.Text = ffmpegProblem;
        _engineNote.Text = $"Applied at {DateTime.Now:HH:mm:ss}. The video restarts for a moment when these change.";
        if (_owner is MainWindow mw) mw.LoadFromSettings();
    }

    private async Task ForgetWyzeAsync()
    {
        if (_app.Settings.Wyze is null) return;
        if (!await Dialogs.ConfirmAsync(_owner, "Forget Wyze account",
                "Sign out of Wyze on this Mac? Your Wyze cameras stay in the list, but their addresses won't be refreshed until you sign in again.", "Forget"))
            return;
        _app.Settings.Wyze = null;
        _app.WyzeAccountChanged();
        _app.SaveNow();
        UpdateStatusLabels();
    }

    private void Save(Action<AppSettings> change)
    {
        if (_loading) return;
        change(_app.Settings);
        _app.SaveNow();
    }
}

/// <summary>"Open at login", through SMAppService.</summary>
internal static class LoginItem
{
    public static bool IsEnabled(bool fallback)
    {
        if (!MacNative.Available) return fallback;
        try { return MacNative.lb_login_item_status() == 1; } catch { return fallback; }
    }

    public static bool Set(bool on)
    {
        if (!MacNative.Available) return false;
        try { return MacNative.lb_login_item_set(on ? 1 : 0) == 0; } catch { return false; }
    }
}
