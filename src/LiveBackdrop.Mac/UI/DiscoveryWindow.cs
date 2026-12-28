using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Discovery;
using LiveBackdrop.Host;

namespace LiveBackdrop.Mac.UI;

/// <summary>"A camera on your network": finds IP cameras (ONVIF) and adds the ones ticked as main cameras or backgrounds.</summary>
internal sealed class DiscoveryWindow : Window
{
    private readonly AppController _app;
    private readonly SourceRole _role;
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly TextBlock _status = Ui.Text();
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Height = 4, MinHeight = 4, Margin = new Thickness(0, 6, 0, 8), IsVisible = false };
    private readonly Button _scan = new() { Content = "Scan again" };
    private readonly Button _add = new() { IsDefault = true };
    private readonly List<(CheckBox Box, DiscoveredCamera Camera)> _rows = new();

    public DiscoveryWindow(AppController app, SourceRole role = SourceRole.Background)
    {
        _app = app;
        _role = role;
        Title = role == SourceRole.Main ? "Add a main camera from your network" : "Add backgrounds from your network";
        _add.Content = role == SourceRole.Main ? "Add as main camera" : "Add as backgrounds";
        Width = 760;
        Height = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var close = new Button { Content = "Close", IsCancel = true };
        close.Click += (_, _) => Close();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { _scan, close, _add } };
        var dock = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(bar, Dock.Bottom);
        // What's happening goes at the top, where the eye starts; the list fills the rest.
        var top = new StackPanel { Children = { _status, _progress } };
        DockPanel.SetDock(top, Dock.Top);
        dock.Children.Add(bar);
        dock.Children.Add(top);
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 4), Child = new ScrollViewer { Content = _list } };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        dock.Children.Add(frame);
        Ui.Name(_progress, "Scanning");
        Content = dock;

        _scan.Click += async (_, _) => await ScanAsync();
        _add.Click += async (_, _) => await AddSelectedAsync();
        Opened += async (_, _) => await ScanAsync();
    }

    private async Task ScanAsync()
    {
        _scan.IsEnabled = _add.IsEnabled = false;
        _list.Children.Clear();
        _rows.Clear();
        _status.Text = "Looking for cameras on your network (ONVIF). This takes a few seconds…";
        _progress.IsVisible = true;
        try
        {
            var r = await new CameraDiscoveryService(_app.Log).DiscoverAsync();
            var known = _app.Settings.Cameras.Select(c => c.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var cam in r.Cameras)
            {
                bool added = cam.StreamUrl is not null && known.Contains(cam.StreamUrl);
                var box = new CheckBox
                {
                    Content = new TextBlock { Text = $"{cam.Name}{(added ? " (added)" : "")}   ·  {cam.Origin}  ·  {cam.StreamUrl ?? cam.Host}  {cam.Details}", TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    IsEnabled = !added,
                };
                _rows.Add((box, cam));
                _list.Children.Add(box);
            }
            _status.Text = r.Cameras.Count == 0
                ? "No cameras answered. A camera needs ONVIF turned on to be found; otherwise close this and add it as \"A stream address\". Wyze cameras have their own choice, \"A Wyze camera\"."
                : $"Found {r.Cameras.Count} camera(s). Tick the ones to add." + (r.Problems.Count > 0 ? "  (" + string.Join("; ", r.Problems) + ")" : "");
        }
        catch (Exception ex) { _status.Text = "The scan stopped early. Check this Mac is on the same network as the cameras, then scan again. (" + ex.Message + ")"; }
        finally { _scan.IsEnabled = _add.IsEnabled = true; _progress.IsVisible = false; }
    }

    private async Task AddSelectedAsync()
    {
        var chosen = _rows.Where(r => r.Box.IsChecked == true).Select(r => r.Camera).ToList();
        if (chosen.Count == 0) { _status.Text = "Tick at least one camera."; return; }
        int added = 0, already = 0;
        foreach (var cam in chosen)
        {
            switch (await AddOneAsync(this, _app, cam, _role, text => _status.Text = text))
            {
                case AddOutcome.Added: added++; break;
                case AddOutcome.AlreadyAdded: already++; break;
            }
        }
        _status.Text = $"Added {added}." + (already > 0 ? $" {already} {(already == 1 ? "was" : "were")} already added, so left as {(already == 1 ? "it was" : "they were")}." : "");
        if (added > 0 && already == 0) Close(); // stay open to say what was skipped
    }

    internal enum AddOutcome { Added, AlreadyAdded, Skipped }

    /// <summary>
    /// Saves one camera found on the network in <paramref name="role"/>. An ONVIF camera first asks for its own
    /// sign-in, then for its stream address. Used here and by the "Found on your network" list in the Add chooser.
    /// </summary>
    internal static async Task<AddOutcome> AddOneAsync(Window owner, AppController app, DiscoveredCamera cam, SourceRole role, Action<string>? say = null)
    {
        var def = cam.ToDefinition();
        if (cam.NeedsStreamResolution)
        {
            var login = await CredentialsAsync(owner, cam.Name);
            if (login is not { } l) return AddOutcome.Skipped;
            say?.Invoke($"Asking {cam.Name} for its stream address…");
            try
            {
                var url = await new OnvifClient(AppController.Http).GetStreamUriAsync(cam.OnvifServiceUrl!, l.User, l.Password);
                // Store credentials separately (encrypted), not inside the URL.
                def.Address = StripUserInfo(url);
                def.Username = l.User;
                def.ProtectedPassword = string.IsNullOrEmpty(l.Password) ? null : app.Secrets.Protect(l.Password);
            }
            catch (Exception ex)
            {
                await Dialogs.InfoAsync(owner, "Couldn't get the stream address", $"{cam.Name}: {ex.Message}");
                return AddOutcome.Skipped;
            }
        }
        if (app.Settings.Cameras.Any(c => string.Equals(c.Address, def.Address, StringComparison.OrdinalIgnoreCase))) return AddOutcome.AlreadyAdded;
        app.AddSource(def, role);
        return AddOutcome.Added;
    }

    private static string StripUserInfo(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.UserInfo)
            ? url.Replace(u.UserInfo + "@", "", StringComparison.Ordinal)
            : url;

    private static async Task<(string User, string Password)?> CredentialsAsync(Window owner, string camera)
    {
        (string, string)? result = null;
        var user = new TextBox { Width = 240, Text = "admin" };
        var pass = new TextBox { Width = 240, PasswordChar = '•' };
        var win = new Window { Title = "Camera sign-in", SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var ok = new Button { Content = "OK", IsDefault = true };
        ok.Click += (_, _) => { result = ((user.Text ?? "").Trim(), pass.Text ?? ""); win.Close(); };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => win.Close();
        win.Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 2,
            Children =
            {
                Ui.Text($"Sign in to {camera} (the camera's own login):"),
                Ui.Caption("User name"), user, Ui.Caption("Password"), pass,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
            },
        };
        await win.ShowDialog(owner);
        return result;
    }
}
