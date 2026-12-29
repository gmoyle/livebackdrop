using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Discovery;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>"A camera on your network": scans for ONVIF IP cameras and adds the ones ticked as main cameras or backgrounds.</summary>
public sealed class DiscoveryForm : Form
{
    private readonly AppController _app;
    private readonly SourceRole _role;
    private readonly ListView _list = new() { AccessibleName = "Cameras found", View = View.Details, FullRowSelect = true, CheckBoxes = true, Dock = DockStyle.Fill };
    private readonly Label _status = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8) };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Top, Height = 6, Style = ProgressBarStyle.Marquee, Visible = false, AccessibleName = "Scanning" };
    private readonly Button _scan = new() { Text = "Scan again", AutoSize = true };
    private readonly Button _add = new() { AutoSize = true };

    public DiscoveryForm(AppController app, SourceRole role = SourceRole.Background)
    {
        _app = app;
        _role = role;
        Text = role == SourceRole.Main ? "Add a main camera from your network" : "Add backgrounds from your network";
        _add.Text = role == SourceRole.Main ? "Add as main camera" : "Add as backgrounds";
        Size = new Size(780, 420);
        StartPosition = FormStartPosition.CenterParent;

        _list.Columns.Add("Camera", 230);
        _list.Columns.Add("Found via", 100);
        _list.Columns.Add("Address", 260);
        _list.Columns.Add("Details", 150);

        var cancel = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
        bar.Controls.AddRange(new Control[] { cancel, _add, _scan });

        // What's happening goes at the top, where the eye starts; the list fills the rest.
        void Fit() => _status.MaximumSize = new Size(ClientSize.Width, 0); // so it wraps
        Resize += (_, _) => Fit();
        Fit();
        Controls.Add(_list);
        Controls.Add(_progress);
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
        _status.Text = "Looking for cameras on your network (ONVIF). This takes a few seconds…";
        _progress.Visible = true;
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
            // Wide enough for everything in them; the list scrolls sideways if that's more than fits.
            foreach (ColumnHeader c in _list.Columns) { int was = c.Width; c.Width = -2; if (c.Width < was) c.Width = was; }
            _status.Text = r.Cameras.Count == 0
                ? "No cameras answered. A camera needs ONVIF turned on to be found; otherwise close this and add it as \"A stream address\". Wyze cameras have their own choice, \"A Wyze camera\"."
                : $"Found {r.Cameras.Count} camera(s). Tick the ones to add." + (r.Problems.Count > 0 ? "  (" + string.Join("; ", r.Problems) + ")" : "");
        }
        catch (Exception ex) { _status.Text = "The scan stopped early. Check this PC is on the same network as the cameras, then scan again. (" + ex.Message + ")"; }
        finally { _scan.Enabled = _add.Enabled = true; _progress.Visible = false; }
    }

    private async Task AddSelectedAsync()
    {
        var chosen = _list.CheckedItems.Cast<ListViewItem>().Select(i => (DiscoveredCamera)i.Tag!).ToList();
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
        if (added > 0 && already == 0) { DialogResult = DialogResult.OK; Close(); } // stay open to say what was skipped
    }

    internal enum AddOutcome { Added, AlreadyAdded, Skipped }

    /// <summary>
    /// Saves one camera found on the network in <paramref name="role"/>. An ONVIF camera first asks for its own
    /// sign-in, then for its stream address. Used here and by the "Found on your network" list in the Add chooser.
    /// </summary>
    internal static async Task<AddOutcome> AddOneAsync(IWin32Window owner, AppController app, DiscoveredCamera cam, SourceRole role, Action<string>? say = null)
    {
        var def = cam.ToDefinition();
        if (cam.NeedsStreamResolution)
        {
            using var login = new CredentialsPrompt(cam.Name);
            if (login.ShowDialog(owner) != DialogResult.OK) return AddOutcome.Skipped;
            say?.Invoke($"Asking {cam.Name} for its stream address…");
            try
            {
                var url = await new OnvifClient(AppController.Http).GetStreamUriAsync(cam.OnvifServiceUrl!, login.User, login.Password);
                // Store credentials separately (encrypted), not inside the URL.
                def.Address = StripUserInfo(url);
                def.Username = login.User;
                def.ProtectedPassword = string.IsNullOrEmpty(login.Password) ? null : app.Secrets.Protect(login.Password);
            }
            catch (Exception ex)
            {
                MessageBox.Show(owner, $"{cam.Name}: {ex.Message}", "Couldn't get the stream address", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
