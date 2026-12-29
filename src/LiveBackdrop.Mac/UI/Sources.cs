using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Discovery;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;
using LiveBackdrop.Mac.Platform;

namespace LiveBackdrop.Mac.UI;

/// <summary>The kinds of source a main camera or background can be. Wyze is one kind among the rest.</summary>
internal enum SourceKind { ThisMac, Network, Wyze, Stream, File }

/// <summary>
/// The one way in for each role: "Add main camera…" and "Add background…" both come here.
/// It asks what kind of source it is, then opens that kind's own form.
/// </summary>
internal static class Sources
{
    /// <summary>The SF Symbol for each kind of source in the chooser.</summary>
    public static string Symbol(SourceKind kind) => kind switch
    {
        SourceKind.ThisMac => "web.camera",
        SourceKind.Network => "network",
        SourceKind.Wyze => "video",
        SourceKind.Stream => "link",
        SourceKind.File => "photo.on.rectangle",
        _ => "questionmark.square",
    };

    public static string RoleName(SourceRole role) => role == SourceRole.Main ? "main camera" : "background";

    /// <summary>Kinds in the order offered: the likeliest first for each role.</summary>
    public static IReadOnlyList<SourceKind> KindsFor(SourceRole role) => role == SourceRole.Main
        ? new[] { SourceKind.ThisMac, SourceKind.Network, SourceKind.Wyze, SourceKind.Stream }
        : new[] { SourceKind.Network, SourceKind.Wyze, SourceKind.Stream, SourceKind.File, SourceKind.ThisMac };

    public static (string Title, string Hint) Describe(SourceKind kind, SourceRole role) => kind switch
    {
        SourceKind.ThisMac => ("A camera on this Mac", role == SourceRole.Main
            ? "The built-in camera, a USB webcam, a capture card, or your iPhone (Continuity Camera)."
            : "A second webcam pointed out of a window, say."),
        SourceKind.Network => ("A camera on your network", "Finds IP cameras that support ONVIF, then asks for each one's sign-in."),
        SourceKind.Wyze => ("A Wyze camera", "Sign in to your Wyze account. Video streams straight from the camera over your home network."),
        SourceKind.Stream => ("A stream address", "A camera's web page or its stream: RTSP, HTTP, MJPEG or HLS."),
        SourceKind.File => ("A video or picture", "A file on this Mac, looped. A picture makes a good backup for when another background drops."),
        _ => (kind.ToString(), ""),
    };

    /// <summary>What kind a saved source is, in the same words as the Add picker.</summary>
    public static string KindText(CameraDefinition c) => c.Kind switch
    {
        CameraKind.MacCamera or CameraKind.LocalDevice => "Camera on this Mac",
        CameraKind.Wyze => "Wyze camera",
        CameraKind.Rtsp when string.Equals(c.Origin, "ONVIF", StringComparison.OrdinalIgnoreCase) => "Network camera",
        CameraKind.Rtsp or CameraKind.Http => "Stream",
        CameraKind.File => (IsPicture(c.Address) ? "Picture" : "Video") + (File.Exists(c.Address) ? "" : " · file missing"),
        _ => c.Kind.ToString(),
    };

    public static bool IsPicture(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".heic" or ".webp";

    /// <summary>Asks what kind of source, then adds it in <paramref name="role"/>. Returns the first source added, if any.</summary>
    public static async Task<CameraDefinition?> AddAsync(Window owner, AppController app, SourceRole role, SourceKind? kind = null)
    {
        var before = app.Settings.Cameras.Select(c => c.Id).ToHashSet();
        if (kind is null)
        {
            var known = app.Settings.Cameras.Select(c => c.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var choice = await new AddSourceWindow(role, async ct => (await new CameraDiscoveryService(app.Log).DiscoverAsync(ct)).Cameras, known)
                .ShowDialog<AddChoice?>(owner);
            if (choice is null) return null;
            if (choice.Camera is { } found)
            {
                // Picked straight from "Found on your network": no second window, only its sign-in.
                await DiscoveryWindow.AddOneAsync(owner, app, found, role);
                return app.Settings.Cameras.FirstOrDefault(c => !before.Contains(c.Id));
            }
            kind = choice.Kind;
        }
        switch (kind.Value)
        {
            case SourceKind.Network: await new DiscoveryWindow(app, role).ShowDialog(owner); break;
            case SourceKind.Wyze: await new WyzeWindow(app, role).ShowDialog(owner); break;
            default:
                var source = new CameraDefinition { Kind = kind.Value switch { SourceKind.ThisMac => CameraKind.MacCamera, SourceKind.File => CameraKind.File, _ => CameraKind.Rtsp } };
                if (await new SourceEditWindow(app, source, role, isNew: true).ShowDialog<bool>(owner)) app.AddSource(source, role);
                break;
        }
        return app.Settings.Cameras.FirstOrDefault(c => !before.Contains(c.Id));
    }

    /// <summary>Edits a saved source. A Wyze camera's address comes from the account, so only its name changes.</summary>
    public static async Task EditAsync(Window owner, AppController app, CameraDefinition source)
    {
        if (source.Kind == CameraKind.Wyze)
        {
            var name = await Dialogs.PromptAsync(owner, "Rename", "Name", source.Name);
            if (!string.IsNullOrWhiteSpace(name)) { source.Name = name.Trim(); app.CamerasChanged(); }
            return;
        }
        var role = source.Role ?? SourceRole.Background;
        bool wasBackup = source.IsBackup;
        if (!await new SourceEditWindow(app, source, role, isNew: false).ShowDialog<bool>(owner)) return;
        if (source.IsBackup != wasBackup || source.IsBackup) app.SetBackup(source.IsBackup ? source.Id : null);
        else app.CamerasChanged();
    }

    /// <summary>Asks, then forgets a source, saying what happens if it's in use.</summary>
    public static async Task RemoveAsync(Window owner, AppController app, CameraDefinition source)
    {
        var s = app.Settings;
        var effect = source.Id == s.ForegroundCameraId
                ? "\n\nIt's the main camera now, so the preview and meeting apps show nothing until you choose another."
            : source.Id == s.BackgroundCameraId
                ? "\n\nIt's the background now, so the backup is shown until you choose another."
            : source.IsBackup
                ? "\n\nIt's the backup, so the built-in gradient is shown if a background drops."
            : "";
        var title = source.Role == SourceRole.Main ? "Remove main camera" : "Remove background";
        if (!await Dialogs.ConfirmAsync(owner, title, $"Remove \"{source.Name}\"?{effect}", "Remove")) return;
        app.RemoveSource(source.Id);
    }
}

/// <summary>What the Add chooser returns: a kind of source to set up, or a camera it found on the network.</summary>
internal sealed record AddChoice(SourceKind Kind, DiscoveredCamera? Camera = null);

/// <summary>
/// "What kind of source?": the first step of Add main camera… and Add background…. Large tiles for the kinds,
/// and under them the cameras it finds on the network while it's open, so a camera that answers is one click away.
/// </summary>
internal sealed class AddSourceWindow : Window
{
    private readonly CancellationTokenSource _scan = new();
    private readonly StackPanel _found = new() { Spacing = 0 };
    private readonly TextBlock _foundStatus = Ui.Hint("Looking…");
    private readonly Button _continue = new() { Content = "Continue", IsDefault = true };
    private readonly List<(RadioButton Radio, AddChoice Choice)> _choices = new();

    /// <param name="discover">Finds cameras on the network; null leaves the "Found on your network" list out.</param>
    /// <param name="known">Addresses already saved, so those cameras aren't offered again.</param>
    public AddSourceWindow(SourceRole role, Func<CancellationToken, Task<IReadOnlyList<DiscoveredCamera>>>? discover = null, IReadOnlySet<string>? known = null)
    {
        Title = role == SourceRole.Main ? "Add a main camera" : "Add a background";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        CanMinimize = false;
        CanMaximize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        // Large tiles, three to a row, each with its symbol: the kinds read at a glance, as in a Mac
        // template chooser. They're radio buttons, so the arrow keys and VoiceOver work as before.
        var kinds = Sources.KindsFor(role);
        var options = new Avalonia.Controls.Primitives.UniformGrid { Columns = 3 };
        foreach (var k in kinds)
        {
            var (title, hint) = Sources.Describe(k, role);
            var radio = new KindTile(Sources.Symbol(k), title, hint) { IsChecked = _choices.Count == 0 };
            Ui.Name(radio, title);
            var choice = new AddChoice(k);
            radio.DoubleTapped += (_, _) => Close(choice);
            Track(radio, choice);
            options.Children.Add(radio);
        }

        _continue.Click += (_, _) => Close(_choices.FirstOrDefault(c => c.Radio.IsChecked == true).Choice);
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => Close((AddChoice?)null);
        var question = role == SourceRole.Main
            ? "What kind of camera points at you?"
            : "What should appear behind you?";
        var body = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 12, Width = 600,
            Children = { new TextBlock { Text = question, FontSize = 15, FontWeight = FontWeight.SemiBold }, options },
        };
        if (discover is not null)
        {
            var heading = new TextBlock { Text = "Found on your network", FontSize = 11, FontWeight = FontWeight.SemiBold };
            heading.Bind(TextBlock.ForegroundProperty, heading.GetResourceObservable("LbSecondaryText"));
            _found.Children.Add(_foundStatus);
            _foundStatus.Margin = new Thickness(8, 6);
            var box = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(0, 4), Child = new ScrollViewer { Content = _found, MaxHeight = 160 } };
            box.Bind(Border.BackgroundProperty, box.GetResourceObservable("LbGroupFill"));
            Ui.Name(_found, "Found on your network");
            body.Children.Add(new StackPanel { Spacing = 6, Children = { heading, box } });
            Opened += async (_, _) => await ScanAsync(discover, known, role);
        }
        // Mac order: the main button on the right.
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, _continue } });
        Content = body;
    }

    private void Track(RadioButton radio, AddChoice choice)
    {
        _choices.Add((radio, choice));
        radio.IsCheckedChanged += (_, _) =>
        {
            if (radio.IsChecked != true) return;
            // A camera found on the network is added at once; a kind opens its own form next.
            _continue.Content = choice.Camera is { } cam ? $"Add {cam.Name}" : "Continue";
        };
    }

    private async Task ScanAsync(Func<CancellationToken, Task<IReadOnlyList<DiscoveredCamera>>> discover, IReadOnlySet<string>? known, SourceRole role)
    {
        IReadOnlyList<DiscoveredCamera> found;
        try { found = await discover(_scan.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception) { found = Array.Empty<DiscoveredCamera>(); }
        if (_scan.IsCancellationRequested) return;
        int shown = 0;
        foreach (var cam in found)
        {
            if (cam.StreamUrl is { } url && known?.Contains(url) == true) continue;
            var line = string.Join(" · ", new[] { cam.Details, cam.Host }.Where(t => !string.IsNullOrWhiteSpace(t)));
            var row = new SidebarRow("kind", SidebarRow.Tile("video"), cam.Name, line);
            Ui.Name(row, $"{cam.Name}, found on your network");
            var choice = new AddChoice(SourceKind.Network, cam);
            row.DoubleTapped += (_, _) => Close(choice);
            Track(row, choice);
            _found.Children.Insert(shown++, row);
        }
        _foundStatus.Text = shown > 0 ? ""
            : $"No cameras answered. A camera needs ONVIF turned on to be found here; otherwise choose \"A stream address\".";
        _foundStatus.IsVisible = shown == 0;
    }

    protected override void OnClosed(EventArgs e)
    {
        _scan.Cancel();
        base.OnClosed(e);
    }
}

/// <summary>One choice in the add-source chooser: a symbol, a name and a line about it, in a rounded tile.</summary>
internal sealed class KindTile : RadioButton
{
    public KindTile(string symbol, string title, string hint)
    {
        GroupName = "kind";
        Margin = new Thickness(4);
        var label = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var line = new TextBlock { Text = hint, TextWrapping = TextWrapping.Wrap, FontSize = 11, LineHeight = 14 };
        line.Bind(TextBlock.ForegroundProperty, line.GetResourceObservable("LbSecondaryText"));
        var icon = new SymbolIcon(symbol, 22, 2) { HorizontalAlignment = HorizontalAlignment.Left };
        icon.Bind(SymbolIcon.ForegroundProperty, icon.GetResourceObservable("LbAccent"));
        Content = new StackPanel { Spacing = 6, Children = { icon, label, line } };
        Template = new Avalonia.Controls.Templates.FuncControlTemplate<KindTile>((tile, _) => new Avalonia.Controls.Presenters.ContentPresenter
        {
            Name = "PART_ContentPresenter",
            [!Avalonia.Controls.Presenters.ContentPresenter.ContentProperty] = tile[!ContentProperty],
            [!Avalonia.Controls.Presenters.ContentPresenter.BackgroundProperty] = tile[!BackgroundProperty],
            [!Avalonia.Controls.Presenters.ContentPresenter.BorderBrushProperty] = tile[!BorderBrushProperty],
            [!Avalonia.Controls.Presenters.ContentPresenter.BorderThicknessProperty] = tile[!BorderThicknessProperty],
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12),
            MinHeight = 120,
        });
        IsCheckedChanged += (_, _) => Restyle();
        ActualThemeVariantChanged += (_, _) => Restyle();
        AttachedToVisualTree += (_, _) => Restyle();
    }

    private void Restyle()
    {
        bool on = IsChecked == true;
        Background = Find(on ? "LbRowHover" : "LbGroupFill");
        BorderBrush = Find(on ? "LbAccent" : "LbHairline");
        BorderThickness = new Thickness(on ? 2 : 1);
    }

    private IBrush? Find(string key) => this.TryFindResource(key, ActualThemeVariant, out var v) ? v as IBrush : null;
}

/// <summary>
/// Add or edit one camera on this Mac, stream, or file. Adding a stream asks only for its address,
/// connects, and asks for a sign-in only if the camera does (<see cref="StreamSetup"/>). Editing
/// shows everything, with a "Test" button that shows a snapshot.
/// </summary>
internal sealed class SourceEditWindow : Window
{
    private readonly AppController _app;
    private readonly CameraDefinition _source;
    private readonly SourceKind _kind;
    private readonly TextBox _name = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Name", Width = 380, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _address = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Address", Width = 300 };
    private readonly ComboBox _local = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Camera on this Mac", Width = 380 };
    private readonly Button _browse = new() { Content = "Choose…" };
    private readonly TextBlock _addressHint = Ui.Hint("");
    private readonly TextBox _user = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "User name", Width = 185, Watermark = "User name" };
    private readonly TextBox _pass = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Password", Width = 185, Watermark = "Password", PasswordChar = '•' };
    private readonly StackPanel _signIn = new() { IsVisible = false };
    private readonly Button _save = new() { IsDefault = true }, _anyway = new() { IsVisible = false };
    private readonly bool _isNew;
    private readonly string _passBefore;
    private bool _overTcp;
    private readonly CheckBox _backup = Ui.Check("Use as the backup: shown with ⌃⌥0 and whenever another background drops");
    // Hidden until a Test brings back a picture: an empty black box before then says nothing.
    private readonly PreviewView _snapshot = new() { Width = 380, Height = 214, IsVisible = false };
    private readonly TextBlock _testResult = Ui.Text();
    private readonly Button _test = new() { Content = "Test" };
    private CancellationTokenSource? _testCts;
    private IReadOnlyList<MacCameraInfo> _macCameras = Array.Empty<MacCameraInfo>();

    public SourceEditWindow(AppController app, CameraDefinition source, SourceRole role, bool isNew)
    {
        _app = app;
        _isNew = isNew;
        _source = source;
        _kind = source.Kind switch
        {
            CameraKind.MacCamera or CameraKind.LocalDevice => SourceKind.ThisMac,
            CameraKind.File => SourceKind.File,
            _ => SourceKind.Stream,
        };
        var roleName = Sources.RoleName(role);
        Title = isNew ? $"Add a {roleName}" : $"Edit {roleName}";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _browse.Click += async (_, _) => await BrowseAsync();
        _test.Click += async (_, _) =>
        {
            if (_testCts is not null) { _testCts.Cancel(); return; }
            await ConnectAsync();
        };
        _save.Content = isNew ? "Add" : "Save";
        _save.Click += async (_, _) => await SaveAsync();
        // For a camera that's off just now: it's saved as typed, and connects when it's back.
        _anyway.Content = isNew ? "Add Anyway" : "Save Anyway";
        _anyway.Click += async (_, _) => { if (await CommitAsync(Draft())) Close(true); };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => Close(false);

        var (kindTitle, kindHint) = Sources.Describe(_kind, role);
        bool local = _kind == SourceKind.ThisMac, stream = _kind == SourceKind.Stream, file = _kind == SourceKind.File;
        _addressHint.Text = kindHint + (stream ? " For example 192.168.1.50 or rtsp://192.168.1.50:554/stream1." : "");
        _local.IsVisible = local;
        _address.IsVisible = !local;
        _browse.IsVisible = file;
        // Only when adding: after that, the Background tab's Backup list is the one place to change it.
        _backup.IsVisible = isNew && file && role == SourceRole.Background;
        _address.Watermark = stream ? "rtsp://… or http://…" : null;

        var panel = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 2,
            Children =
            {
                new TextBlock { Text = kindTitle, FontSize = 15, FontWeight = FontWeight.SemiBold },
                Ui.Caption(local ? "Camera" : file ? "File" : "Address"), _local, Ui.Row(_address, _browse), _addressHint,
            },
        };
        if (stream)
        {
            _signIn.Children.Add(Ui.Caption(isNew ? "Sign in to the camera" : "Sign-in (if the camera needs one)"));
            _signIn.Children.Add(Ui.Row(_user, _pass));
            _signIn.IsVisible = !isNew;
            panel.Children.Add(_signIn);
        }
        // A new stream names itself after its address and is tested by adding it; Edit has the rest.
        var nameCaption = Ui.Caption("Name");
        nameCaption.IsVisible = _name.IsVisible = _test.IsVisible = !(stream && isNew);
        panel.Children.Add(nameCaption);
        panel.Children.Add(_name);
        panel.Children.Add(_backup);
        panel.Children.Add(Ui.Row(_test));
        panel.Children.Add(_snapshot);
        panel.Children.Add(_testResult);
        // Mac order: the main button on the right, Cancel to its left.
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, Children = { _anyway, cancel, _save } });
        Content = panel;
        _testResult.MaxWidth = 380;
        _addressHint.MaxWidth = 380;
        _backup.MaxWidth = 380;

        _name.Text = source.Name;
        _address.Text = source.Address;
        _user.Text = source.Username ?? "";
        _pass.Text = string.IsNullOrEmpty(source.ProtectedPassword) ? "" : app.Secrets.Unprotect(source.ProtectedPassword);
        _passBefore = _pass.Text;
        _overTcp = source.RtspOverTcp;
        // A first picture or video becomes the backup unless there already is one.
        _backup.IsChecked = app.Settings.Backup is null;
        if (local) ListMacCameras();
    }

    private void ListMacCameras()
    {
        try { _macCameras = MacCameras.List(); }
        catch (Exception ex) { _macCameras = Array.Empty<MacCameraInfo>(); _app.Log.Warn("Listing cameras failed: " + ex.Message); _addressHint.Text = "macOS didn't list this Mac's cameras. Reconnect the camera, or quit and reopen LiveBackdrop."; }
        _local.ItemsSource = _macCameras.Select(c => c.Name).ToList();
        int current = _macCameras.ToList().FindIndex(c => c.Id == _source.Address);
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
            FileTypeFilter = new[] { new FilePickerFileType("Videos and pictures") { Patterns = new[] { "*.mp4", "*.mov", "*.mkv", "*.webm", "*.png", "*.jpg", "*.jpeg", "*.heic", "*.webp" } } },
        });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) _address.Text = path;
    }

    private CameraDefinition Draft()
    {
        var c = _source.Clone();
        string? localName = null;
        switch (_kind)
        {
            case SourceKind.ThisMac:
                var m = _local.SelectedIndex >= 0 && _local.SelectedIndex < _macCameras.Count ? _macCameras[_local.SelectedIndex] : null;
                c.Kind = CameraKind.MacCamera;
                c.Address = m?.Id ?? "";
                localName = m?.Name;
                break;
            case SourceKind.File:
                c.Kind = CameraKind.File;
                c.Address = (_address.Text ?? "").Trim();
                break;
            default:
                c.Address = StreamAddress.FromUser(_address.Text ?? "");
                c.Kind = c.Address.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? CameraKind.Http : CameraKind.Rtsp;
                break;
        }
        bool network = _kind == SourceKind.Stream;
        c.Username = network && !string.IsNullOrWhiteSpace(_user.Text) ? _user.Text.Trim() : null;
        c.ProtectedPassword = network && !string.IsNullOrEmpty(_pass.Text) ? _app.Secrets.Protect(_pass.Text) : null;
        if (network) StreamSetup.TakeSignIn(c, _app.Secrets);
        c.Name = !string.IsNullOrWhiteSpace(_name.Text) ? _name.Text.Trim() : localName ?? DefaultName(c);
        c.RtspOverTcp = _overTcp;
        return c;
    }

    private static string DefaultName(CameraDefinition c) => c.Kind switch
    {
        CameraKind.File => Path.GetFileNameWithoutExtension(c.Address),
        _ => Uri.TryCreate(c.Address, UriKind.Absolute, out var u) ? $"{u.Host}{u.AbsolutePath.TrimEnd('/')}" : c.Address,
    };

    private string? Validate(CameraDefinition c)
    {
        if (string.IsNullOrEmpty(c.Address))
            return _kind switch { SourceKind.ThisMac => "Pick a camera.", SourceKind.File => "Choose a file.", _ => "Enter the camera's address." };
        if (_kind == SourceKind.Stream && !c.Address.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase) && !c.Address.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return "Stream addresses start with rtsp://, http:// or https://.";
        if (_kind == SourceKind.File && !File.Exists(c.Address)) return "That file doesn't exist.";
        return null;
    }

    private async Task SaveAsync()
    {
        if (_testCts is not null) return; // connecting already
        var c = Draft();
        bool connect = _kind == SourceKind.Stream
            && (_isNew || c.Address != _source.Address || c.Username != _source.Username || (_pass.Text ?? "") != _passBefore);
        if (connect)
        {
            if (await ConnectAsync() is not { } works) return;
            c = works;
        }
        if (await CommitAsync(c)) Close(true);
    }

    private async Task<bool> CommitAsync(CameraDefinition c)
    {
        if (Validate(c) is { } error)
        {
            await Dialogs.InfoAsync(this, Title ?? "LiveBackdrop", error);
            return false;
        }
        _source.Name = c.Name; _source.Kind = c.Kind; _source.Address = c.Address;
        _source.Username = c.Username; _source.ProtectedPassword = c.ProtectedPassword; _source.RtspOverTcp = c.RtspOverTcp;
        if (_backup.IsVisible) _source.IsBackup = _backup.IsChecked == true; // editing keeps it as it is
        _source.Origin ??= "manual";
        return true;
    }

    /// <summary>Tries what's entered and says how it went, asking for a sign-in if the camera wants one. The working camera, or null.</summary>
    private async Task<CameraDefinition?> ConnectAsync()
    {
        var c = Draft();
        void Say(string text, IBrush? colour) { _testResult.Foreground = colour; _testResult.Text = text; }
        if (Validate(c) is { } error) { Say(error, Ui.Problem); return null; }
        if (!_app.HasFfmpeg && c.Kind != CameraKind.MacCamera)
        {
            Say("ffmpeg is missing from LiveBackdrop.app, so streams and files can't be opened. Download LiveBackdrop again.", Ui.Problem);
            return null;
        }
        using var cts = _testCts = new CancellationTokenSource();
        _test.Content = "Cancel";
        _save.IsEnabled = _anyway.IsVisible = false;
        Say("Connecting…", null);
        try
        {
            var r = await StreamSetup.ConnectAsync(_app.CreateSourceFactory(), c, "Settings › General › Show Log Folder", cts.Token);
            if (!IsVisible) return null; // closed meanwhile
            if (r.Outcome is not (StreamSetup.Outcome.Works or StreamSetup.Outcome.Cancelled)) _app.Log.Info(Redactor.Text($"Connecting to {c.Name}: {r.Raw}")); // the raw reason, for the log
            if (r.Picture is { } f && !(_isNew && _kind == SourceKind.Stream)) { _snapshot.ShowStill(f); _snapshot.IsVisible = true; }
            bool works = r.Outcome == StreamSetup.Outcome.Works;
            Say(r.Message, works ? Ui.Success : r.Outcome is StreamSetup.Outcome.NeedsSignIn or StreamSetup.Outcome.Cancelled ? null : Ui.Problem);
            if (works) { _overTcp = r.Camera.RtspOverTcp; return r.Camera; }
            if (r.Outcome is StreamSetup.Outcome.NeedsSignIn or StreamSetup.Outcome.WrongSignIn && _kind == SourceKind.Stream)
            {
                _signIn.IsVisible = true;
                var box = r.Outcome == StreamSetup.Outcome.NeedsSignIn ? _user : _pass;
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { box.Focus(); box.SelectAll(); });
            }
            _anyway.IsVisible = _kind == SourceKind.Stream && r.Outcome is StreamSetup.Outcome.Failed or StreamSetup.Outcome.WrongSignIn;
            return null;
        }
        finally
        {
            _testCts = null;
            _test.Content = "Test";
            _save.IsEnabled = true;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _testCts?.Cancel();
        base.OnClosed(e);
    }
}
