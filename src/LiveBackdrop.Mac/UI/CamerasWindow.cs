using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;
using LiveBackdrop.Mac.Platform;

namespace LiveBackdrop.Mac.UI;

/// <summary>Add, edit, remove and reorder cameras.</summary>
internal sealed class CamerasWindow : Window
{
    private readonly AppController _app;
    private readonly ListBox _list = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Cameras", MinHeight = 260 };

    private sealed record Row(CameraDefinition Camera, string Text) { public override string ToString() => Text; }

    public CamerasWindow(AppController app)
    {
        _app = app;
        Title = "Cameras";
        Width = 760;
        Height = 440;
        MinWidth = 560;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _list.DoubleTapped += (_, _) => _ = EditAsync();

        var buttons = new StackPanel { Spacing = 6, Width = 160, Margin = new Thickness(10, 0, 0, 0) };
        foreach (var (text, action) in new (string, Func<Task>)[]
        {
            ("Add…", AddAsync),
            ("Wyze cameras…", async () => { await new WyzeWindow(_app).ShowDialog(this); Reload(); }),
            ("Find IP cameras…", async () => { await new DiscoveryWindow(_app).ShowDialog(this); Reload(); }),
            ("Edit…", EditAsync),
            ("Remove", RemoveAsync),
            ("Move up", () => { Move(-1); return Task.CompletedTask; }),
            ("Move down", () => { Move(+1); return Task.CompletedTask; }),
            ("Close", () => { Close(); return Task.CompletedTask; }),
        })
        {
            var b = new Button { Content = text, HorizontalAlignment = HorizontalAlignment.Stretch };
            b.Click += async (_, _) => await action();
            buttons.Children.Add(b);
        }

        var grid = new DockPanel { Margin = new Thickness(12) };
        var hint = Ui.Hint("Each background's shortcut is shown next to it. Move a camera up or down to change its shortcut.");
        DockPanel.SetDock(hint, Dock.Bottom);
        DockPanel.SetDock(buttons, Dock.Right);
        grid.Children.Add(hint);
        grid.Children.Add(buttons);
        grid.Children.Add(_list);
        Content = grid;
        Reload();
    }

    private void Reload(string? selectId = null)
    {
        var order = _app.BackgroundCandidates.Select(c => c.Id).ToList();
        string Key(CameraDefinition c) =>
            c.Id == _app.Settings.ForegroundCameraId ? "   (your camera)"
            : order.IndexOf(c.Id) is var i and >= 0 and < 9 ? $"   ⌃⌥{i + 1}" : "";
        var rows = _app.Settings.Cameras.Select(c => new Row(c,
            $"{c.Name}    ·  {KindText(c.Kind)}  ·  {FfmpegArguments.Redact(c.Address)}{Key(c)}")).ToList();
        _list.ItemsSource = rows;
        _list.SelectedItem = rows.FirstOrDefault(r => r.Camera.Id == selectId);
    }

    internal static string KindText(CameraKind k) => k switch
    {
        CameraKind.MacCamera or CameraKind.LocalDevice => "This Mac",
        CameraKind.Rtsp => "RTSP",
        CameraKind.Http => "HTTP",
        CameraKind.File => "File",
        CameraKind.Wyze => "Wyze",
        _ => k.ToString(),
    };

    private CameraDefinition? Selected => (_list.SelectedItem as Row)?.Camera;

    private async Task AddAsync()
    {
        var cam = new CameraDefinition { Kind = CameraKind.Rtsp };
        if (!await new CameraEditWindow(_app, cam, isNew: true).ShowDialog<bool>(this)) return;
        _app.Settings.Cameras.Add(cam);
        _app.Settings.ForegroundCameraId ??= cam.Kind == CameraKind.MacCamera ? cam.Id : null;
        _app.CamerasChanged();
        Reload(cam.Id);
    }

    private async Task EditAsync()
    {
        if (Selected is not { } cam) return;
        if (cam.Kind == CameraKind.Wyze)
        {
            // Address and key come from the Wyze account; only the name is editable here.
            var name = await Dialogs.PromptAsync(this, "Rename camera", "Name for this camera:", cam.Name);
            if (!string.IsNullOrWhiteSpace(name)) { cam.Name = name.Trim(); _app.CamerasChanged(); Reload(cam.Id); }
            return;
        }
        if (!await new CameraEditWindow(_app, cam, isNew: false).ShowDialog<bool>(this)) return;
        _app.CamerasChanged();
        Reload(cam.Id);
    }

    private async Task RemoveAsync()
    {
        if (Selected is not { } cam) return;
        var effect = cam.Id == _app.Settings.ForegroundCameraId ? "\n\nIt's your camera now, so the preview and meeting apps will show nothing until you choose another."
            : cam.Id == _app.Settings.BackgroundCameraId ? "\n\nIt's your live background now, so the fallback background is shown until you choose another."
            : "";
        if (!await Dialogs.ConfirmAsync(this, "Remove camera", $"Remove \"{cam.Name}\"?{effect}", "Remove")) return;
        _app.Settings.Cameras.Remove(cam);
        _app.CamerasChanged();
        Reload();
    }

    private void Move(int delta)
    {
        if (Selected is not { } cam) return;
        var list = _app.Settings.Cameras;
        int i = list.IndexOf(cam), j = i + delta;
        if (j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        _app.CamerasChanged();
        Reload(cam.Id);
    }
}

/// <summary>Add or edit one camera, with a "Test" button that shows a snapshot.</summary>
internal sealed class CameraEditWindow : Window
{
    private static readonly (CameraKind Kind, string Text, string Hint)[] Kinds =
    {
        (CameraKind.MacCamera, "Camera on this Mac", "The built-in camera, a USB webcam, a capture card, or your iPhone (Continuity Camera)."),
        (CameraKind.Rtsp, "RTSP stream (IP camera, NVR)", "e.g. rtsp://192.168.1.50:554/stream1 (for Wyze, use Wyze cameras… instead)"),
        (CameraKind.Http, "HTTP stream (MJPEG, HLS)", "e.g. http://192.168.1.60/video.mjpg"),
        (CameraKind.File, "Video or image file (looped)", "A local .mp4, .mov, .png, .jpg …"),
    };

    private readonly AppController _app;
    private readonly CameraDefinition _camera;
    private readonly TextBox _name = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Camera name", Width = 380 };
    private readonly ComboBox _kind = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Camera type", Width = 380 };
    private readonly TextBox _address = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Address", Width = 300 };
    private readonly ComboBox _local = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Camera on this Mac", Width = 380 };
    private readonly Button _browse = new() { Content = "Choose…" };
    private readonly TextBlock _addressHint = Ui.Hint("");
    private readonly TextBox _user = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "User name", Width = 185, Watermark = "User name" };
    private readonly TextBox _pass = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Password", Width = 185, Watermark = "Password", PasswordChar = '•' };
    private readonly CheckBox _tcp = Ui.Check("RTSP over TCP (recommended)");
    private readonly PreviewView _snapshot = new() { Width = 380, Height = 214 };
    private readonly TextBlock _testResult = Ui.Text();
    private readonly Button _test = new() { Content = "Test" };
    private readonly StackPanel _signIn;
    private CancellationTokenSource? _testCts;
    private IReadOnlyList<MacCameraInfo> _macCameras = Array.Empty<MacCameraInfo>();

    public CameraEditWindow(AppController app, CameraDefinition camera, bool isNew)
    {
        _app = app;
        _camera = camera;
        Title = isNew ? "Add camera" : "Edit camera";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        foreach (var k in Kinds) _kind.Items.Add(k.Text);
        _browse.Click += async (_, _) => await BrowseAsync();
        _test.Click += async (_, _) => await TestAsync();
        var save = new Button { Content = "Save", IsDefault = true };
        save.Click += async (_, _) => { if (await CommitAsync()) Close(true); };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => Close(false);
        _signIn = new StackPanel { Children = { Ui.Caption("Sign-in (if the stream needs one)"), Ui.Row(_user, _pass), _tcp } };

        Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 2,
            Children =
            {
                Ui.Caption("Name"), _name,
                Ui.Caption("Type"), _kind,
                Ui.Caption("Address"), _local, Ui.Row(_address, _browse), _addressHint,
                _signIn,
                Ui.Row(_test), _snapshot, _testResult,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, Children = { save, cancel } },
            },
        };
        _testResult.MaxWidth = 380;
        _addressHint.MaxWidth = 380;

        _name.Text = camera.Name;
        _address.Text = camera.Address;
        _user.Text = camera.Username ?? "";
        _pass.Text = string.IsNullOrEmpty(camera.ProtectedPassword) ? "" : app.Secrets.Unprotect(camera.ProtectedPassword);
        _tcp.IsChecked = camera.RtspOverTcp;
        var uiKind = camera.Kind == CameraKind.LocalDevice ? CameraKind.MacCamera : camera.Kind;
        _kind.SelectionChanged += (_, _) => OnKindChanged();
        _kind.SelectedIndex = Math.Max(0, Array.FindIndex(Kinds, k => k.Kind == uiKind));
    }

    private CameraKind SelectedKind => Kinds[Math.Max(0, _kind.SelectedIndex)].Kind;

    private void OnKindChanged()
    {
        var kind = SelectedKind;
        _addressHint.Text = Kinds[Math.Max(0, _kind.SelectedIndex)].Hint;
        bool local = kind == CameraKind.MacCamera;
        _local.IsVisible = local;
        _address.IsVisible = !local;
        _browse.IsVisible = kind == CameraKind.File;
        _signIn.IsVisible = kind is CameraKind.Rtsp or CameraKind.Http;
        _tcp.IsVisible = kind == CameraKind.Rtsp;
        if (!local) return;
        try { _macCameras = MacCameras.List(); }
        catch (Exception ex) { _macCameras = Array.Empty<MacCameraInfo>(); _app.Log.Warn("Listing cameras failed: " + ex.Message); _addressHint.Text = "macOS didn't list this Mac's cameras. Reconnect the camera, or quit and reopen LiveBackdrop."; }
        _local.ItemsSource = _macCameras.Select(c => c.Name).ToList();
        int current = _macCameras.ToList().FindIndex(c => c.Id == _camera.Address);
        _local.SelectedIndex = current >= 0 ? current : _macCameras.Count > 0 ? 0 : -1;
        if (_macCameras.Count == 0 && MacCameras.AccessDenied)
            _addressHint.Text = "LiveBackdrop isn't allowed to use cameras. Turn it on in System Settings › Privacy & Security › Camera.";
        else if (_macCameras.Count == 0) _addressHint.Text = "No cameras found on this Mac.";
    }

    private async Task BrowseAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose a video or picture",
            FileTypeFilter = new[] { new FilePickerFileType("Videos and images") { Patterns = new[] { "*.mp4", "*.mov", "*.mkv", "*.webm", "*.png", "*.jpg", "*.jpeg" } } },
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) _address.Text = path;
    }

    private CameraDefinition Draft()
    {
        var c = _camera.Clone();
        c.Kind = SelectedKind;
        string? localName = null;
        if (c.Kind == CameraKind.MacCamera)
        {
            var m = _local.SelectedIndex >= 0 && _local.SelectedIndex < _macCameras.Count ? _macCameras[_local.SelectedIndex] : null;
            c.Address = m?.Id ?? "";
            localName = m?.Name;
        }
        else c.Address = c.Kind == CameraKind.File ? (_address.Text ?? "").Trim() : StreamAddress.Unwrap(_address.Text ?? "");
        c.Name = !string.IsNullOrWhiteSpace(_name.Text) ? _name.Text.Trim() : localName ?? DefaultName(c);
        bool network = c.Kind is CameraKind.Rtsp or CameraKind.Http;
        c.Username = network && !string.IsNullOrWhiteSpace(_user.Text) ? _user.Text.Trim() : null;
        c.ProtectedPassword = network && !string.IsNullOrEmpty(_pass.Text) ? _app.Secrets.Protect(_pass.Text) : null;
        c.RtspOverTcp = _tcp.IsChecked == true;
        return c;
    }

    private static string DefaultName(CameraDefinition c) => c.Kind switch
    {
        CameraKind.File => Path.GetFileNameWithoutExtension(c.Address),
        _ => Uri.TryCreate(c.Address, UriKind.Absolute, out var u) ? $"{u.Host}{u.AbsolutePath.TrimEnd('/')}" : c.Address,
    };

    private static string? Validate(CameraDefinition c)
    {
        if (string.IsNullOrEmpty(c.Address)) return c.Kind == CameraKind.MacCamera ? "Pick a camera." : "Enter an address.";
        if (c.Kind == CameraKind.Rtsp && !c.Address.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase)) return "RTSP addresses start with rtsp:// (or rtsps://).";
        if (c.Kind == CameraKind.Http && !c.Address.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return "HTTP addresses start with http:// or https://.";
        if (c.Kind == CameraKind.File && !File.Exists(c.Address)) return "That file doesn't exist.";
        return null;
    }

    private async Task<bool> CommitAsync()
    {
        var c = Draft();
        if (Validate(c) is { } error)
        {
            await Dialogs.InfoAsync(this, Title ?? "Camera", error);
            return false;
        }
        _camera.Name = c.Name; _camera.Kind = c.Kind; _camera.Address = c.Address;
        _camera.Username = c.Username; _camera.ProtectedPassword = c.ProtectedPassword; _camera.RtspOverTcp = c.RtspOverTcp;
        _camera.Origin ??= "manual";
        return true;
    }

    private async Task TestAsync()
    {
        if (_testCts is not null) { _testCts.Cancel(); return; }
        var c = Draft();
        if (Validate(c) is { } error) { _testResult.Text = error; return; }
        if (!_app.HasFfmpeg && c.Kind != CameraKind.MacCamera) { _testResult.Text = "ffmpeg wasn't found. It's needed for network cameras and files."; return; }
        _testCts = new CancellationTokenSource();
        _test.Content = "Cancel";
        _testResult.Foreground = null;
        _testResult.Text = "Connecting…";
        try
        {
            var r = await CameraProbe.TestAsync(_app.CreateSourceFactory(), c, 640, 360, TimeSpan.FromSeconds(15), _testCts.Token);
            _testResult.Text = r.Message;
            _testResult.Foreground = r.Success ? Ui.Success : Ui.Problem;
            if (r.FirstFrame is { } f) _snapshot.ShowStill(f);
        }
        finally
        {
            _testCts.Dispose();
            _testCts = null;
            _test.Content = "Test";
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _testCts?.Cancel();
        base.OnClosed(e);
    }
}
