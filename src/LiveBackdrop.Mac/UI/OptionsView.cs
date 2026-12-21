using Avalonia.Controls;
using Avalonia.Platform.Storage;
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
    private readonly TextBox _ffmpeg = new() { Width = 300, Watermark = "Auto-detect" };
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

    /// <summary>Raised when hotkey enablement changes, so the menu bar can re-register.</summary>
    public static event Action? HotkeysToggled;

    public OptionsView(AppController app, Window owner)
    {
        _app = app;
        _owner = owner;
        foreach (var f in FrameRates) _fps.Items.Add($"{f} fps");
        _finder.Items.Add("Built into macOS (recommended)");
        _finder.Items.Add("Downloadable model (Core ML)");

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
        _finder.SelectionChanged += (_, _) => { if (!_loading) ShowQualities(); };

        var browse = Ui.Button("Choose…", () => _ = BrowseFfmpegAsync());
        var apply = Ui.Button("Apply engine settings", ApplyEngine);
        apply.Margin = new Avalonia.Thickness(0, 8, 0, 0);

        var col = Ui.Column(
            Ui.Caption("Virtual camera"), _cameraStatus, Ui.Row(_cameraInstall, _cameraRemove),
            Ui.Caption("Output"),
            Ui.Row(_fps, Ui.Hint("1280 × 720, the size LiveBackdrop Camera offers.")),
            Ui.Caption("Finding you in the picture"), _finder,
            Ui.Hint("macOS's own person finder runs on the Neural Engine and needs no download. The model is the same one the Windows version uses; try it if the edges look better to you."),
            Ui.Caption("Quality"), _quality, _modelStatus, _modelDownload,
            _focus, _still,
            Ui.Caption("Stream recovery"),
            Ui.Row(Ui.Text("Treat a stream as dead after"), _stall, Ui.Text("seconds without a frame")),
            Ui.Caption("ffmpeg"), Ui.Row(_ffmpeg, browse), _ffmpegFound,
            apply,
            Ui.Caption("Wyze account"), _wyzeStatus,
            Ui.Row(Ui.Button("Wyze cameras…", () => _ = ShowWyzeAsync()),
                Ui.Button("Forget account", () => { _app.Settings.Wyze = null; _app.SaveNow(); UpdateStatusLabels(); })),
            Ui.Caption("Behaviour"), _login, _minimized, _autoCam, _onDemand, _hotkeys,
            Ui.Caption("Updates"), _checkUpdates, _updateStatus, _updateButton,
            Ui.Hint("Asks GitHub for the latest release; nothing about you or your cameras is sent."),
            Ui.Caption("Help"),
            Ui.Row(Ui.Button("Run the setup again", () => _ = RunSetupAsync()),
                Ui.Button("Show log folder", () => Reveal(_app.Log.CurrentFile)),
                Ui.Button("Copy diagnostics", () => _ = CopyDiagnosticsAsync())),
            Ui.Hint($"LiveBackdrop {MacUpdater.Current.ToString(3)}. All video processing happens on this Mac; nothing is sent to the cloud."));
        Content = Ui.Scroll(col);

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
            ? $"Signed in as {w.Email}. Camera addresses are refreshed automatically when LiveBackdrop starts."
            : "Not signed in. Add Wyze cameras directly — no bridge or Docker needed.";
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
        catch (Exception ex) { _modelStatus.Text = "Download failed: " + ex.Message; _modelDownload.IsEnabled = true; return; }
        _modelDownload.IsEnabled = true;
        UpdateModelStatus();
    }

    private async Task BrowseFfmpegAsync()
    {
        var files = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Choose ffmpeg", AllowMultiple = false });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) _ffmpeg.Text = path;
    }

    private async Task ShowWyzeAsync()
    {
        await new WyzeWindow(_app).ShowDialog(_owner);
        UpdateStatusLabels();
    }

    private async Task RunSetupAsync()
    {
        await new SetupWindow(_app).ShowDialog(_owner);
        if (_owner is MainWindow mw) mw.LoadFromSettings(); else LoadFromSettings();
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

    private async void ApplyEngine()
    {
        var s = _app.Settings;
        var ffmpeg = string.IsNullOrWhiteSpace(_ffmpeg.Text) ? null : _ffmpeg.Text.Trim();
        if (ffmpeg is not null && !File.Exists(ffmpeg))
        {
            await Dialogs.InfoAsync(_owner, "LiveBackdrop", "That ffmpeg path doesn't exist.");
            return;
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
        if (_owner is MainWindow mw) mw.LoadFromSettings();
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
