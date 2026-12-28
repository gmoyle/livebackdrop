using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Wyze;
using LiveBackdrop.Host;

namespace LiveBackdrop.Mac.UI;

/// <summary>"A Wyze camera": sign in to Wyze and tick the cameras to add as main cameras or backgrounds.</summary>
internal sealed class WyzeWindow : Window
{
    private readonly AppController _app;
    private readonly SourceRole _role;
    private readonly TextBox _email = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Wyze email", Width = 320 };
    private readonly TextBox _password = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Wyze password", Width = 320, PasswordChar = '•' };
    private readonly TextBox _apiId = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "API key ID", Width = 320, Watermark = "API key ID" };
    private readonly TextBox _apiKey = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "API key", Width = 320, Watermark = "API key", PasswordChar = '•' };
    private readonly Button _signIn = new() { Content = "Sign in and list cameras", IsDefault = true };
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly TextBlock _status = Ui.Text();
    private readonly Button _add = new() { IsEnabled = false };
    private readonly List<(CheckBox Box, TextBlock State, WyzeCamera Camera)> _rows = new();

    public int Added { get; private set; }

    public WyzeWindow(AppController app, SourceRole role = SourceRole.Background)
    {
        _app = app;
        _role = role;
        Title = role == SourceRole.Main ? "Add a Wyze main camera" : "Add Wyze backgrounds";
        _add.Content = role == SourceRole.Main ? "Add as main camera" : "Add as backgrounds";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _status.MaxWidth = 540;
        // Under their labels, not centred in the window.
        foreach (var box in new[] { _email, _password, _apiId, _apiKey }) box.HorizontalAlignment = HorizontalAlignment.Left;

        var close = new Button { Content = "Close", IsCancel = true };
        close.Click += (_, _) => Close();
        var getKey = Ui.Button("Get a free API key from Wyze (takes a minute)", () => MainWindow.OpenUrl(WyzeCloudClient.DeveloperConsoleUrl));
        getKey.Classes.Add("link");
        var hint = Ui.Hint("LiveBackdrop signs in to your Wyze account only to find your cameras. Video streams straight from each camera over your home network — it never goes through Wyze's cloud or ours.");
        hint.MaxWidth = 540;
        Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 2,
            Children =
            {
                hint,
                Ui.Caption("Wyze email"), _email,
                Ui.Caption("Wyze password"), _password,
                Ui.Caption("API key ID and API key"), _apiId, _apiKey, getKey,
                Ui.Row(_signIn),
                new Border { BorderThickness = new Thickness(1), BorderBrush = Brushes.Gray, Padding = new Thickness(6), Width = 540, MinHeight = 120,
                    Child = new ScrollViewer { MaxHeight = 220, Content = _list } },
                _status,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Right, Children = { close, _add } },
            },
        };

        if (app.Settings.Wyze is { } a)
        {
            _email.Text = a.Email;
            _apiId.Text = a.ApiId;
            _password.Text = a.ProtectedPassword is null ? "" : app.Secrets.Unprotect(a.ProtectedPassword);
            _apiKey.Text = a.ProtectedApiKey is null ? "" : app.Secrets.Unprotect(a.ProtectedApiKey);
        }
        if (!app.HasWyzeSupport)
            _status.Text = "The Wyze streaming component (go2rtc) is missing from LiveBackdrop.app. Download LiveBackdrop again.";
        _signIn.Click += async (_, _) => await SignInAsync();
        _add.Click += (_, _) => AddSelected();
        Opened += async (_, _) => { if (app.Settings.Wyze is { IsComplete: true }) await SignInAsync(); };
    }

    private WyzeAccount Account() => new()
    {
        Email = (_email.Text ?? "").Trim(),
        ApiId = (_apiId.Text ?? "").Trim(),
        ProtectedPassword = string.IsNullOrEmpty(_password.Text) ? null : _app.Secrets.Protect(_password.Text),
        ProtectedApiKey = string.IsNullOrEmpty(_apiKey.Text) ? null : _app.Secrets.Protect(_apiKey.Text.Trim()),
    };

    private async Task SignInAsync()
    {
        var account = Account();
        if (!account.IsComplete) { _status.Text = "Fill in all four fields."; return; }
        _signIn.IsEnabled = _add.IsEnabled = false;
        _list.Children.Clear();
        _rows.Clear();
        _status.Foreground = null;
        _status.Text = "Signing in to Wyze…";
        try
        {
            var cams = await _app.ListWyzeCamerasAsync(account);
            _app.Settings.Wyze = account; // remember only after a successful sign-in
            _app.WyzeAccountChanged();
            _app.SaveNow();
            var saved = _app.Settings.Cameras.Where(c => c.Kind == CameraKind.Wyze).Select(c => WyzeStreamUrl.Mac(c.Address)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var cam in cams)
            {
                string state = cam.WhyNotSupported ?? (saved.Contains(cam.Mac) ? "Added" : cam.Online ? "Ready" : "Ready (offline right now)");
                var box = new CheckBox { Content = $"{cam.Nickname}  ({cam.Model})", IsEnabled = cam.CanAdd, IsChecked = cam.CanAdd && !saved.Contains(cam.Mac), Width = 300 };
                var label = new TextBlock { Text = state, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Width = 210 };
                _rows.Add((box, label, cam));
                _list.Children.Add(Ui.Row(box, label));
            }
            _status.Text = cams.Count == 0 ? "No cameras on this account." : $"Found {cams.Count} camera(s). Tick the ones to use.";
            _add.IsEnabled = cams.Any(c => c.CanAdd);
        }
        catch (Exception ex)
        {
            _status.Foreground = Ui.Problem;
            _status.Text = ex is WyzeException ? ex.Message : "Couldn't reach Wyze. Check the internet connection and try again.";
        }
        finally { _signIn.IsEnabled = true; }
    }

    private void AddSelected()
    {
        int added = 0;
        foreach (var (box, state, cam) in _rows)
        {
            if (box.IsChecked != true || !cam.CanAdd) continue;
            bool isNew = !_app.Settings.Cameras.Any(c => c.Kind == CameraKind.Wyze && string.Equals(WyzeStreamUrl.Mac(c.Address), cam.Mac, StringComparison.OrdinalIgnoreCase));
            var def = _app.AddOrUpdateWyzeCamera(cam, _role);
            if (isNew) _app.AddSource(def, _role);
            state.Text = "Added";
            box.IsChecked = false;
            added++;
        }
        Added += added;
        _app.CamerasChanged();
        var where = _role == SourceRole.Main ? "main cameras" : "backgrounds";
        _status.Text = added == 0 ? "Tick at least one camera." : $"Added {added} to your {where}.";
        if (added > 0) Close();
    }
}
