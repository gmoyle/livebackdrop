using System.Diagnostics;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Wyze;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>
/// Sign in to Wyze and pick cameras. Sign-in only fetches each camera's local
/// address and key; video then streams directly from the camera on your
/// network, through LiveBackdrop's built-in relay.
/// </summary>
public sealed class WyzeAccountForm : Form
{
    private readonly AppController _app;
    private readonly SourceRole _role;
    private readonly TextBox _email = new() { AccessibleName = "Wyze email", Width = 300 };
    private readonly TextBox _password = new() { AccessibleName = "Wyze password", Width = 300, UseSystemPasswordChar = true };
    private readonly TextBox _apiId = new() { AccessibleName = "API key ID", Width = 300 };
    private readonly TextBox _apiKey = new() { AccessibleName = "API key", Width = 300, UseSystemPasswordChar = true };
    private readonly Button _signIn = new() { Text = "Sign in and list cameras", AutoSize = true };
    private readonly ListView _list = new() { AccessibleName = "Wyze cameras", View = View.Details, CheckBoxes = true, FullRowSelect = true, Width = 520, Height = 200 };
    private readonly Label _status = new() { AutoSize = true, MaximumSize = new Size(520, 0) };
    private readonly Button _add = new() { AutoSize = true, Enabled = false };

    public int Added { get; private set; }

    public WyzeAccountForm(AppController app, SourceRole role = SourceRole.Background)
    {
        _app = app;
        _role = role;
        Text = role == SourceRole.Main ? "Add a Wyze main camera" : "Add Wyze backgrounds";
        _add.Text = role == SourceRole.Main ? "Add as main camera" : "Add as backgrounds";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        col.Controls.Add(Ui.Hint("LiveBackdrop signs in to your Wyze account only to find your cameras. Video streams straight from each camera over your home network — it never goes through Wyze's cloud or ours."));
        col.Controls.Add(Ui.Caption("Wyze email"));
        col.Controls.Add(_email);
        col.Controls.Add(Ui.Caption("Wyze password"));
        col.Controls.Add(_password);
        col.Controls.Add(Ui.Caption("API key ID and API key"));
        col.Controls.Add(_apiId);
        col.Controls.Add(_apiKey);
        var getKey = new LinkLabel { Text = "Get a free API key from Wyze (takes a minute)", AutoSize = true };
        getKey.LinkClicked += (_, _) => Process.Start(new ProcessStartInfo(WyzeCloudClient.DeveloperConsoleUrl) { UseShellExecute = true });
        col.Controls.Add(getKey);
        col.Controls.Add(Ui.Row(_signIn));
        col.Controls.Add(_list);
        col.Controls.Add(_status);
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        col.Controls.Add(Ui.Row(_add, close));
        col.Location = new Point(Padding.Left, Padding.Top); // a form's padding only moves docked controls
        Controls.Add(col);
        CancelButton = close;
        AcceptButton = _signIn;

        _list.Columns.Add("Camera", 170);
        _list.Columns.Add("Model", 120);
        _list.Columns.Add("Status", 210);

        if (app.Settings.Wyze is { } a)
        {
            _email.Text = a.Email;
            _apiId.Text = a.ApiId;
            _password.Text = a.ProtectedPassword is null ? "" : app.Secrets.Unprotect(a.ProtectedPassword);
            _apiKey.Text = a.ProtectedApiKey is null ? "" : app.Secrets.Unprotect(a.ProtectedApiKey);
        }
        if (!app.HasWyzeSupport)
            _status.Text = "Wyze streaming component (go2rtc.exe) is missing from the LiveBackdrop folder. Reinstall LiveBackdrop.";

        _signIn.Click += async (_, _) => await SignInAsync();
        _add.Click += (_, _) => AddSelected();
        Shown += async (_, _) => { if (app.Settings.Wyze is { IsComplete: true }) await SignInAsync(); };
    }

    private WyzeAccount Account() => new()
    {
        Email = _email.Text.Trim(),
        ApiId = _apiId.Text.Trim(),
        ProtectedPassword = string.IsNullOrEmpty(_password.Text) ? null : _app.Secrets.Protect(_password.Text),
        ProtectedApiKey = string.IsNullOrEmpty(_apiKey.Text) ? null : _app.Secrets.Protect(_apiKey.Text.Trim()),
    };

    private async Task SignInAsync()
    {
        var account = Account();
        if (!account.IsComplete) { _status.Text = "Fill in all four fields."; return; }

        _signIn.Enabled = _add.Enabled = false;
        _list.Items.Clear();
        _status.ForeColor = SystemColors.ControlText;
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
                string status = cam.WhyNotSupported ?? (saved.Contains(cam.Mac) ? "Added" : cam.Online ? "Ready" : "Ready (offline right now)");
                var item = new ListViewItem(new[] { cam.Nickname, cam.Model, status }) { Tag = cam };
                if (!cam.CanAdd) item.ForeColor = SystemColors.GrayText;
                item.Checked = cam.CanAdd && !saved.Contains(cam.Mac);
                _list.Items.Add(item);
            }
            _status.Text = cams.Count == 0 ? "No cameras on this account." : $"Found {cams.Count} camera(s). Tick the ones to use.";
            _add.Enabled = cams.Any(c => c.CanAdd);
        }
        catch (Exception ex)
        {
            _status.ForeColor = Color.Firebrick;
            _status.Text = ex is WyzeException ? ex.Message : "Couldn't reach Wyze. Check the internet connection and try again.";
        }
        finally { _signIn.Enabled = true; }
    }

    private void AddSelected()
    {
        foreach (ListViewItem item in _list.CheckedItems)
        {
            var cam = (WyzeCamera)item.Tag!;
            if (!cam.CanAdd) continue;
            bool isNew = !_app.Settings.Cameras.Any(c => c.Kind == CameraKind.Wyze && string.Equals(WyzeStreamUrl.Mac(c.Address), cam.Mac, StringComparison.OrdinalIgnoreCase));
            var def = _app.AddOrUpdateWyzeCamera(cam, _role);
            if (isNew) _app.AddSource(def, _role);
            item.SubItems[2].Text = "Added";
            item.Checked = false;
            Added++;
        }
        _status.Text = Added == 0 ? "Tick at least one camera." : $"Added {Added} to your {(_role == SourceRole.Main ? "main cameras" : "backgrounds")}.";
        if (Added > 0) { DialogResult = DialogResult.OK; Close(); }
    }
}
