using LiveBackdrop.App.Platform;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>
/// Add or edit one camera on this PC, stream, or file, as a main camera or a background. Adding a
/// stream asks only for its address, connects, and asks for a sign-in only if the camera does
/// (<see cref="StreamSetup"/>). Editing shows everything, with a "Test" button that shows a snapshot.
/// </summary>
public sealed class SourceEditForm : Form
{
    private readonly AppController _app;
    private readonly CameraDefinition _camera;
    private readonly bool _isNew;
    private readonly SourceKind _uiKind;
    private readonly TextBox _name = new() { AccessibleName = "Name", Width = 360 };
    private readonly CheckBox _backup = new() { Text = "Use as the backup: shown with Ctrl+Alt+0 and whenever another background drops", AutoSize = true, MaximumSize = new Size(360, 0) };
    private readonly ComboBox _address = new() { AccessibleName = "Address", Width = 360 };
    private readonly Label _addressHint = new() { AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(360, 0) };
    private readonly TextBox _user = new() { AccessibleName = "User name", PlaceholderText = "User name", Width = 170 };
    private readonly TextBox _pass = new() { AccessibleName = "Password", PlaceholderText = "Password", Width = 170, UseSystemPasswordChar = true };
    // Hidden until a Test brings back a picture: an empty black box before then says nothing.
    private readonly PictureBox _snapshot = new() { Width = 360, Height = 203, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black, Visible = false };
    private readonly Label _testResult = new() { AutoSize = true, MaximumSize = new Size(360, 0) };
    private readonly Button _test = new() { Text = "Test", AutoSize = true };
    private CancellationTokenSource? _testCts;
    private readonly List<(string Display, CameraKind Kind, string Address, string Name)> _local = new();

    private string _kindHint = "";
    private const string LogPlace = "Settings › General › Open log folder";
    private readonly Control? _signIn;
    private readonly Button _ok, _anyway;
    private readonly string _passBefore;
    private bool _overTcp;
    // A page with several webcams lists them here to choose from.
    private readonly StackList _pageCams = new() { AccessibleName = "Cameras on this page" };
    private readonly Panel _pageCamsBox = new() { Width = 360, Height = 0, AutoScroll = true, BackColor = Fluent.Card, Visible = false, Margin = new Padding(3, 6, 3, 3) };
    private string? _scanned;
    private PageCamera? _chosen;
    /// <summary>For tests: lists a page's cameras instead of the network.</summary>
    internal Func<string, CancellationToken, Task<PageScan>> ListPage { get; set; } = (address, ct) => PageCameras.ListAsync(address, ct);

    public SourceEditForm(AppController app, CameraDefinition camera, SourceRole role, bool isNew)
    {
        _app = app;
        _isNew = isNew;
        _camera = camera;
        _uiKind = camera.Kind switch
        {
            CameraKind.LocalDevice or CameraKind.WindowsCamera => SourceKind.ThisPc,
            CameraKind.File => SourceKind.File,
            _ => SourceKind.Stream,
        };
        var roleName = Sources.RoleName(role);
        Text = isNew ? $"Add a {roleName}" : $"Edit {roleName}";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var (kindTitle, kindHint) = Sources.Describe(_uiKind, role);
        _kindHint = kindHint;
        bool local = _uiKind == SourceKind.ThisPc, stream = _uiKind == SourceKind.Stream, file = _uiKind == SourceKind.File;
        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var heading = Ui.Caption(kindTitle);
        heading.Font = new Font(heading.Font.FontFamily, 11f, FontStyle.Bold);
        col.Controls.Add(heading);
        col.Controls.Add(Ui.Caption(local ? "Camera" : file ? "File" : "Address"));
        var browse = new Button { Text = "Browse…", AutoSize = true, Visible = file };
        browse.Click += (_, _) => Browse();
        if (file) _address.Width = 280;
        col.Controls.Add(Ui.Row(_address, browse));
        col.Controls.Add(_addressHint);
        if (stream && isNew)
        {
            _pageCamsBox.Controls.Add(_pageCams);
            col.Controls.Add(_pageCamsBox);
            _address.TextChanged += (_, _) => { if (StreamAddress.FromUser(_address.Text ?? "") != _scanned) ForgetPage(); };
        }
        if (stream)
        {
            var signIn = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(0), Visible = !isNew };
            signIn.Controls.Add(Ui.Caption(isNew ? "Sign in to the camera" : "Sign-in (if the camera needs one)"));
            signIn.Controls.Add(Ui.Row(_user, _pass));
            col.Controls.Add(_signIn = signIn);
        }
        // A new stream names itself after its address and is tested by adding it; Edit has the rest.
        bool addressOnly = stream && isNew;
        var nameCaption = Ui.Caption("Name");
        nameCaption.Visible = _name.Visible = !addressOnly;
        col.Controls.Add(nameCaption);
        col.Controls.Add(_name);
        // Only when adding: after that, the Background tab's Backup list is the one place to change it.
        _backup.Visible = isNew && file && role == SourceRole.Background;
        col.Controls.Add(_backup);
        var testRow = Ui.Row(_test);
        testRow.Visible = !addressOnly;
        col.Controls.Add(testRow);
        col.Controls.Add(_snapshot);
        col.Controls.Add(_testResult);

        // Windows order: OK first, then Cancel.
        _ok = new Button { Text = isNew ? "Add" : "Save", DialogResult = DialogResult.None, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        // For a camera that's off just now: it's saved as typed, and connects when it's back.
        _anyway = new Button { Text = isNew ? "Add anyway" : "Save anyway", AutoSize = true, Visible = false };
        _ok.Click += async (_, _) => await OkAsync();
        _anyway.Click += (_, _) => { if (Commit(Draft())) Done(); };
        col.Controls.Add(Ui.Row(_ok, cancel, _anyway));
        AcceptButton = _ok;
        CancelButton = cancel;
        col.Location = new Point(Padding.Left, Padding.Top); // a form's padding only moves docked controls
        Controls.Add(col);

        _test.Click += async (_, _) =>
        {
            if (_testCts is not null) { _testCts.Cancel(); return; }
            await ConnectAsync();
        };

        _name.Text = camera.Name;
        _address.Text = camera.Address;
        _user.Text = camera.Username ?? "";
        _pass.Text = string.IsNullOrEmpty(camera.ProtectedPassword) ? "" : app.Secrets.Unprotect(camera.ProtectedPassword);
        _passBefore = _pass.Text;
        _overTcp = camera.RtspOverTcp;
        // A first picture or video becomes the backup unless there already is one.
        _backup.Checked = app.Settings.Backup is null;
        if (stream) _kindHint += " For example 192.168.1.50 or rtsp://192.168.1.50:554/stream1.";
        _addressHint.Text = _kindHint;
        _address.DropDownStyle = local ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown;
        if (local) Shown += async (_, _) => await ListLocalCamerasAsync();
    }

    private async Task ListLocalCamerasAsync()
    {
        _address.Items.Clear();
        _local.Clear();

        _addressHint.Text = "Looking for cameras…";
        var (found, problems) = await Sources.ListLocalCamerasAsync(_app);
        foreach (var l in found) _local.Add((l.Display, l.Kind, l.Address, l.Name));

        if (IsDisposed) return;
        _address.Items.Clear();
        foreach (var l in _local) _address.Items.Add(l.Display);
        int current = _local.FindIndex(l => l.Kind == _camera.Kind && l.Address == _camera.Address);
        if (current >= 0) _address.SelectedIndex = current;
        else if (_address.Items.Count > 0) _address.SelectedIndex = 0;

        _addressHint.Text = _local.Count > 0 ? _kindHint
            : problems.Count > 0 ? "Couldn't list cameras: " + string.Join("; ", problems)
            : await CameraCheck.WhyNoneAsync(_app);
    }

    private void Browse()
    {
        using var dlg = new OpenFileDialog { Title = "Choose a video or picture", Filter = "Videos and pictures|*.mp4;*.mov;*.mkv;*.webm;*.png;*.jpg;*.jpeg;*.bmp;*.webp|All files|*.*" };
        if (dlg.ShowDialog(this) == DialogResult.OK) _address.Text = dlg.FileName;
    }

    private CameraDefinition Draft()
    {
        var c = _camera.Clone();
        string? localName = null;
        switch (_uiKind)
        {
            case SourceKind.ThisPc:
                c.Kind = CameraKind.LocalDevice;
                c.Address = "";
                if (_address.SelectedIndex >= 0 && _address.SelectedIndex < _local.Count)
                {
                    var l = _local[_address.SelectedIndex];
                    (c.Kind, c.Address, localName) = (l.Kind, l.Address, l.Name);
                }
                break;
            case SourceKind.File:
                c.Kind = CameraKind.File;
                c.Address = (_address.Text ?? "").Trim();
                break;
            default:
                c.Address = StreamAddress.FromUser(_address.Text ?? "");
                if (_chosen is not null && c.Address == _scanned) (c.Address, localName) = (_chosen.Address, _chosen.Name);
                c.Kind = c.Address.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? CameraKind.Http : CameraKind.Rtsp;
                break;
        }
        bool stream = _uiKind == SourceKind.Stream;
        c.Username = stream && !string.IsNullOrWhiteSpace(_user.Text) ? _user.Text.Trim() : null;
        c.ProtectedPassword = stream && !string.IsNullOrEmpty(_pass.Text) ? _app.Secrets.Protect(_pass.Text) : null;
        if (stream) StreamSetup.TakeSignIn(c, _app.Secrets);
        c.Name = !string.IsNullOrWhiteSpace(_name.Text) ? _name.Text.Trim() : localName ?? DefaultName(c);
        c.RtspOverTcp = _overTcp;
        return c;
    }

    private static string DefaultName(CameraDefinition c) => c.Kind switch
    {
        CameraKind.LocalDevice => c.Address,
        CameraKind.File => Path.GetFileNameWithoutExtension(c.Address),
        _ => Uri.TryCreate(c.Address, UriKind.Absolute, out var u) ? $"{u.Host}{u.AbsolutePath.TrimEnd('/')}" : c.Address,
    };

    private string? Validate(CameraDefinition c)
    {
        if (string.IsNullOrEmpty(c.Address))
            return _uiKind switch { SourceKind.ThisPc => "Pick a camera.", SourceKind.File => "Choose a file.", _ => "Enter the camera's address." };
        if (_uiKind == SourceKind.Stream && !c.Address.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase) && !c.Address.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return "Stream addresses start with rtsp://, http:// or https://.";
        if (c.Kind == CameraKind.File && !File.Exists(c.Address)) return "That file doesn't exist.";
        return null;
    }

    private void Done() { DialogResult = DialogResult.OK; Close(); }

    private async Task OkAsync()
    {
        if (_testCts is not null) return; // connecting already
        var c = Draft();
        bool connect = _uiKind == SourceKind.Stream
            && (_isNew || c.Address != _camera.Address || c.Username != _camera.Username || _pass.Text != _passBefore);
        if (connect && _isNew && _uiKind == SourceKind.Stream && !await ChoosePageCameraAsync()) return;
        if (connect)
        {
            if (await ConnectAsync() is not { } works) return;
            c = works;
        }
        if (Commit(c)) Done();
    }

    private bool Commit(CameraDefinition c)
    {
        var error = Validate(c);
        if (error is not null)
        {
            MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        _camera.Name = c.Name; _camera.Kind = c.Kind; _camera.Address = c.Address;
        _camera.Username = c.Username; _camera.ProtectedPassword = c.ProtectedPassword; _camera.RtspOverTcp = c.RtspOverTcp;
        if (_backup.Visible) _camera.IsBackup = _backup.Checked; // editing keeps it as it is
        _camera.Origin ??= "manual";
        return true;
    }

    /// <summary>Tries what's entered and says how it went, asking for a sign-in if the camera wants one. The working camera, or null.</summary>
    private async Task<CameraDefinition?> ConnectAsync()
    {
        var c = Draft();
        void Say(string text, Color colour) { _testResult.ForeColor = colour; _testResult.Text = text; }
        if (Validate(c) is { } error) { Say(error, Color.Firebrick); return null; }
        if (!_app.HasFfmpeg && c.Kind != CameraKind.WindowsCamera)
        {
            Say("ffmpeg.exe is missing from the LiveBackdrop folder, so streams and files can't be opened. Reinstall LiveBackdrop.", Color.Firebrick);
            return null;
        }

        using var cts = _testCts = new CancellationTokenSource();
        _test.Text = "Cancel";
        _ok.Enabled = _anyway.Visible = false;
        Say("Connecting…", SystemColors.ControlText);
        try
        {
            var r = await StreamSetup.ConnectAsync(_app.CreateSourceFactory(), c, LogPlace, cts.Token);
            if (IsDisposed || !Visible) return null; // closed meanwhile
            if (r.Outcome is not (StreamSetup.Outcome.Works or StreamSetup.Outcome.Cancelled)) _app.Log.Info(Redactor.Text($"Connecting to {c.Name}: {r.Raw}")); // the raw reason, for the log
            if (r.Picture is { } f) { _snapshot.Image?.Dispose(); _snapshot.Image = FrameBitmap.From(f); _snapshot.Visible = !(_isNew && _uiKind == SourceKind.Stream); }
            bool works = r.Outcome == StreamSetup.Outcome.Works;
            Say(r.Message, works ? Color.ForestGreen : r.Outcome is StreamSetup.Outcome.NeedsSignIn or StreamSetup.Outcome.Cancelled ? SystemColors.ControlText : Color.Firebrick);
            if (works) { _overTcp = r.Camera.RtspOverTcp; return r.Camera; }
            if (r.Outcome is StreamSetup.Outcome.NeedsSignIn or StreamSetup.Outcome.WrongSignIn && _signIn is not null)
            {
                _signIn.Visible = true;
                var box = r.Outcome == StreamSetup.Outcome.NeedsSignIn ? _user : _pass;
                BeginInvoke(() => { box.Focus(); box.SelectAll(); });
            }
            _anyway.Visible = _uiKind == SourceKind.Stream && r.Outcome is StreamSetup.Outcome.Failed or StreamSetup.Outcome.WrongSignIn;
            return null;
        }
        finally
        {
            _testCts = null;
            _test.Text = "Test";
            _ok.Enabled = true;
        }
    }

    /// <summary>
    /// A web page with several cameras (a resort's, or a directory of webcams) lists them to choose from.
    /// True to go on and connect: one is chosen, or the page doesn't have several. False while the list waits.
    /// </summary>
    private async Task<bool> ChoosePageCameraAsync()
    {
        var address = StreamAddress.FromUser(_address.Text ?? "");
        if (address == _scanned) return _chosen is not null || _pageCams.Controls.Count == 0;
        ForgetPage();
        using var cts = _testCts = new CancellationTokenSource();
        _test.Text = "Cancel";
        _ok.Enabled = _anyway.Visible = false;
        _testResult.ForeColor = SystemColors.ControlText;
        _testResult.Text = "Looking for cameras on this page…";
        PageScan scan;
        try { scan = await ListPage(address, cts.Token); }
        finally { _testCts = null; _test.Text = "Test"; _ok.Enabled = true; }
        if (IsDisposed || cts.IsCancellationRequested) { if (!IsDisposed) _testResult.Text = "Cancelled."; return false; }
        _scanned = address;
        _testResult.Text = "";
        if (scan.Refused)
        {
            _app.Log.Info(Redactor.Text($"Listing cameras on {address}: the site turned LiveBackdrop away"));
            _testResult.ForeColor = Color.Firebrick;
            _testResult.Text = PageCameras.RefusedMessage;
            return false;
        }
        if (scan.Cameras.Count == 0) return true;
        var saved = _app.Settings.Cameras.Select(c => c.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (scan.Cameras.Count == 1 && !saved.Contains(scan.Cameras[0].Address)) { _chosen = scan.Cameras[0]; return true; }

        _app.Log.Info($"Found {scan.Cameras.Count} live cameras on a web page");
        int added = 0;
        foreach (var cam in scan.Cameras)
        {
            var host = Uri.TryCreate(cam.Address, UriKind.Absolute, out var u) ? u.Host : null;
            if (saved.Contains(cam.Address))
            {
                // Already a background: shown, so the page's list is whole, but not offered again.
                added++;
                var have = new NavRow(Fluent.Video, cam.Name, host) { AccessibleName = $"{cam.Name}, already added", Badge = "Added", Enabled = false };
                _pageCams.Controls.Add(have);
                if (cam.Picture is { } still) _ = ShowPictureAsync(have, still);
                continue;
            }
            var row = new NavRow(Fluent.Video, cam.Name, host) { AccessibleName = cam.Name };
            row.CheckedChanged += (_, _) =>
            {
                if (!row.Checked) return;
                _chosen = cam;
                _ok.Text = $"Add {cam.Name}";
                _ok.Enabled = true;
            };
            row.DoubleClick += async (_, _) => { row.Checked = true; await OkAsync(); };
            _pageCams.Controls.Add(row);
            if (cam.Picture is { } picture) _ = ShowPictureAsync(row, picture);
        }
        _pageCams.FitTo(_pageCamsBox.Width - SystemInformation.VerticalScrollBarWidth - 2);
        _pageCamsBox.Height = Math.Min(_pageCams.PreferredSize.Height + 8, 240);
        _pageCamsBox.Visible = true;
        _ok.Enabled = false; // until one is chosen
        _testResult.Text = PageCameras.ChooseMessage(scan.Cameras.Count, added);
        return false;
    }

    private async Task ShowPictureAsync(NavRow row, string address)
    {
        if (await PageCameras.PictureAsync(address, CancellationToken.None) is not { } bytes || row.IsDisposed) return;
        try
        {
            using var data = new MemoryStream(bytes);
            using var full = Image.FromStream(data);
            row.Thumbnail = new Bitmap(full, new Size(96, (int)Math.Round(96.0 * full.Height / Math.Max(1, full.Width))));
            row.Invalidate();
        }
        catch (Exception) { /* the symbol stays */ }
    }

    private void ForgetPage()
    {
        if (_scanned is null && _chosen is null) return;
        _scanned = null;
        _chosen = null;
        foreach (var row in _pageCams.Controls.OfType<NavRow>().ToList()) { row.Thumbnail?.Dispose(); row.Dispose(); }
        _pageCams.Controls.Clear();
        _pageCamsBox.Visible = false;
        _ok.Text = _isNew ? "Add" : "Save";
        _ok.Enabled = true;
        _testResult.Text = "";
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _testCts?.Cancel();
        foreach (var row in _pageCams.Controls.OfType<NavRow>()) row.Thumbnail?.Dispose();
        _snapshot.Image?.Dispose();
        base.OnFormClosed(e);
    }
}

internal static class FrameBitmap
{
    public static Bitmap From(LiveBackdrop.Core.Imaging.Frame f)
    {
        var bmp = new Bitmap(f.Width, f.Height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        var data = bmp.LockBits(new Rectangle(0, 0, f.Width, f.Height), System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
        try
        {
            for (int y = 0; y < f.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(f.Data, y * f.Stride, data.Scan0 + y * data.Stride, f.Stride);
        }
        finally { bmp.UnlockBits(data); }
        return bmp;
    }
}
