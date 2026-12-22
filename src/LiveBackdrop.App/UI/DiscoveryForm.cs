using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Discovery;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>Scans the network for ONVIF IP cameras (Wyze cameras come from the Wyze account).</summary>
public sealed class DiscoveryForm : Form
{
    private readonly AppController _app;
    private readonly ListView _list = new() { AccessibleName = "Cameras found", View = View.Details, FullRowSelect = true, CheckBoxes = true, Dock = DockStyle.Fill };
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8), AutoEllipsis = true };
    private readonly Button _scan = new() { Text = "Scan again", AutoSize = true };
    private readonly Button _add = new() { Text = "Add selected", AutoSize = true };

    public DiscoveryForm(AppController app)
    {
        _app = app;
        Text = "Find cameras";
        Size = new Size(780, 420);
        StartPosition = FormStartPosition.CenterParent;

        _list.Columns.Add("Camera", 230);
        _list.Columns.Add("Found via", 100);
        _list.Columns.Add("Address", 260);
        _list.Columns.Add("Details", 150);

        var cancel = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        var wyze = new Button { Text = "Wyze cameras…", AutoSize = true };
        wyze.Click += (_, _) =>
        {
            using var dlg = new WyzeAccountForm(_app);
            dlg.ShowDialog(this);
            if (dlg.Added > 0) { DialogResult = DialogResult.OK; Close(); }
        };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
        bar.Controls.AddRange(new Control[] { cancel, _add, _scan, wyze });

        Controls.Add(_list);
        Controls.Add(_status);
        Controls.Add(bar);
        CancelButton = cancel;

        _scan.Click += async (_, _) => await ScanAsync();
        _add.Click += async (_, _) => await AddSelectedAsync();
        Shown += async (_, _) => await ScanAsync();
    }

    private async Task ScanAsync()
    {
        _scan.Enabled = _add.Enabled = false;
        _list.Items.Clear();
        _status.Text = "Scanning the local network for IP cameras (ONVIF)…";
        try
        {
            var r = await new CameraDiscoveryService(_app.Log).DiscoverAsync();
            var known = _app.Settings.Cameras.Select(c => c.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var cam in r.Cameras)
            {
                var item = new ListViewItem(new[] { cam.Name, cam.Origin, cam.StreamUrl ?? cam.Host, cam.Details ?? "" }) { Tag = cam };
                if (cam.StreamUrl is not null && known.Contains(cam.StreamUrl)) { item.ForeColor = SystemColors.GrayText; item.Text += " (added)"; }
                _list.Items.Add(item);
            }
            _status.Text = r.Cameras.Count == 0
                ? "No IP cameras answered. For Wyze cameras click \"Wyze cameras…\". Other cameras need ONVIF turned on, or can be added by their RTSP address."
                : $"Found {r.Cameras.Count} camera(s). Tick the ones to add." + (r.Problems.Count > 0 ? "  (" + string.Join("; ", r.Problems) + ")" : "");
        }
        catch (Exception ex) { _status.Text = "The scan stopped early. Check this PC is on the same network as the cameras, then scan again. (" + ex.Message + ")"; }
        finally { _scan.Enabled = _add.Enabled = true; }
    }

    private async Task AddSelectedAsync()
    {
        var chosen = _list.CheckedItems.Cast<ListViewItem>().Select(i => (DiscoveredCamera)i.Tag!).ToList();
        if (chosen.Count == 0) { _status.Text = "Tick at least one camera."; return; }

        int added = 0;
        foreach (var cam in chosen)
        {
            var def = cam.ToDefinition();
            if (cam.NeedsStreamResolution)
            {
                // ONVIF: ask for credentials and resolve the RTSP address.
                using var login = new CredentialsPrompt(cam.Name);
                if (login.ShowDialog(this) != DialogResult.OK) continue;
                _status.Text = $"Asking {cam.Name} for its stream address…";
                try
                {
                    var url = await new OnvifClient(AppController.Http).GetStreamUriAsync(cam.OnvifServiceUrl!, login.User, login.Password);
                    // Store credentials separately (encrypted), not inside the URL.
                    def.Address = StripUserInfo(url);
                    def.Username = login.User;
                    def.ProtectedPassword = string.IsNullOrEmpty(login.Password) ? null : _app.Secrets.Protect(login.Password);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"{cam.Name}: {ex.Message}", "Couldn't get the stream address", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    continue;
                }
            }
            if (_app.Settings.Cameras.Any(c => string.Equals(c.Address, def.Address, StringComparison.OrdinalIgnoreCase))) continue;
            _app.Settings.Cameras.Add(def);
            _app.Settings.BackgroundCameraId ??= def.Id;
            added++;
        }

        _app.CamerasChanged();
        _status.Text = $"Added {added} camera(s).";
        if (added > 0) { DialogResult = DialogResult.OK; Close(); }
    }

    private static string StripUserInfo(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.UserInfo)
            ? url.Replace(u.UserInfo + "@", "", StringComparison.Ordinal)
            : url;

    private sealed class CredentialsPrompt : Form
    {
        private readonly TextBox _user = new() { AccessibleName = "User name", Width = 220, Text = "admin" };
        private readonly TextBox _pass = new() { AccessibleName = "Password", Width = 220, UseSystemPasswordChar = true };
        public string User => _user.Text.Trim();
        public string Password => _pass.Text;

        public CredentialsPrompt(string camera)
        {
            Text = "Camera sign-in";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink; Padding = new Padding(12);
            var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true };
            col.Controls.Add(new Label { Text = $"Sign in to {camera} (the camera's own login):", AutoSize = true });
            col.Controls.Add(Ui.Caption("Username")); col.Controls.Add(_user);
            col.Controls.Add(Ui.Caption("Password")); col.Controls.Add(_pass);
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel };
            col.Controls.Add(Ui.Row(ok, cancel));
            AcceptButton = ok; CancelButton = cancel;
            Controls.Add(col);
        }
    }
}
