using LiveBackdrop.App.Platform;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>Add or edit one camera on this PC, stream, or file, as a main camera or a background, with a "Test" button that shows a snapshot.</summary>
public sealed class SourceEditForm : Form
{
    private readonly AppController _app;
    private readonly CameraDefinition _camera;
    private readonly SourceKind _uiKind;
    private readonly TextBox _name = new() { AccessibleName = "Name", Width = 360 };
    private readonly CheckBox _backup = new() { Text = "Use as the backup: shown with Ctrl+Alt+0 and whenever another background drops", AutoSize = true, MaximumSize = new Size(360, 0) };
    private readonly ComboBox _address = new() { AccessibleName = "Address", Width = 360 };
    private readonly Label _addressHint = new() { AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(360, 0) };
    private readonly TextBox _user = new() { AccessibleName = "User name", Width = 170 };
    private readonly TextBox _pass = new() { AccessibleName = "Password", Width = 170, UseSystemPasswordChar = true };
    private readonly CheckBox _tcp = new() { Text = "RTSP over TCP (recommended)", AutoSize = true };
    private readonly PictureBox _snapshot = new() { Width = 360, Height = 203, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Black };
    private readonly Label _testResult = new() { AutoSize = true, MaximumSize = new Size(360, 0) };
    private readonly Button _test = new() { Text = "Test", AutoSize = true };
    private CancellationTokenSource? _testCts;
    private readonly List<(string Display, CameraKind Kind, string Address, string Name)> _local = new();

    private string _kindHint = "";

    public SourceEditForm(AppController app, CameraDefinition camera, SourceRole role, bool isNew)
    {
        _app = app;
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
        if (stream)
        {
            col.Controls.Add(Ui.Caption("Sign-in (if the stream needs one)"));
            col.Controls.Add(Ui.Row(_user, _pass));
            col.Controls.Add(_tcp);
        }
        col.Controls.Add(Ui.Caption("Name"));
        col.Controls.Add(_name);
        _backup.Visible = file && role == SourceRole.Background;
        col.Controls.Add(_backup);
        col.Controls.Add(Ui.Row(_test));
        col.Controls.Add(_snapshot);
        col.Controls.Add(_testResult);

        // Windows order: OK first, then Cancel.
        var ok = new Button { Text = isNew ? "Add" : "Save", DialogResult = DialogResult.None, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        ok.Click += (_, _) => { if (Commit()) { DialogResult = DialogResult.OK; Close(); } };
        col.Controls.Add(Ui.Row(ok, cancel));
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(col);

        _test.Click += async (_, _) => await TestAsync();

        _name.Text = camera.Name;
        _address.Text = camera.Address;
        _user.Text = camera.Username ?? "";
        _pass.Text = string.IsNullOrEmpty(camera.ProtectedPassword) ? "" : app.Secrets.Unprotect(camera.ProtectedPassword);
        _tcp.Checked = camera.RtspOverTcp;
        // A first picture or video becomes the backup unless there already is one.
        _backup.Checked = isNew ? app.Settings.Backup is null : camera.IsBackup;
        _addressHint.Text = kindHint;
        _address.DropDownStyle = local ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown;
        if (local) Shown += async (_, _) => await ListLocalCamerasAsync();
    }

    private async Task ListLocalCamerasAsync()
    {
        _address.Items.Clear();
        _local.Clear();

        _addressHint.Text = "Looking for cameras…";
        var problems = new List<string>();
        var dshow = new List<string>();
        if (_app.FfmpegPath is not null)
        {
            try { dshow.AddRange(await LocalCameraEnumerator.ListAsync(_app.FfmpegPath)); }
            catch (Exception ex) { problems.Add(ex.Message); }
        }
        foreach (var d in dshow) _local.Add((d, CameraKind.LocalDevice, d, d));

        // Cameras only Windows' newer camera system offers (e.g. network cameras added in Settings).
        try
        {
            foreach (var w in await WindowsCameras.ListAsync())
                if (!dshow.Contains(w.Name, StringComparer.OrdinalIgnoreCase) && !_local.Any(l => l.Address == w.Id))
                    _local.Add(($"{w.Name} (Windows camera)", CameraKind.WindowsCamera, w.Id, w.Name));
        }
        catch (Exception ex) { problems.Add(ex.Message); }

        if (IsDisposed) return;
        _address.Items.Clear();
        foreach (var l in _local) _address.Items.Add(l.Display);
        int current = _local.FindIndex(l => l.Kind == _camera.Kind && l.Address == _camera.Address);
        if (current >= 0) _address.SelectedIndex = current;
        else if (_address.Items.Count > 0) _address.SelectedIndex = 0;

        _addressHint.Text = _local.Count > 0 ? _kindHint
            : problems.Count > 0 ? "Couldn't list cameras: " + string.Join("; ", problems)
            : "No cameras found on this PC.";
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
                c.Address = StreamAddress.Unwrap(_address.Text ?? "");
                c.Kind = c.Address.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? CameraKind.Http : CameraKind.Rtsp;
                break;
        }
        c.Name = !string.IsNullOrWhiteSpace(_name.Text) ? _name.Text.Trim() : localName ?? DefaultName(c);
        bool stream = _uiKind == SourceKind.Stream;
        c.Username = stream && !string.IsNullOrWhiteSpace(_user.Text) ? _user.Text.Trim() : null;
        c.ProtectedPassword = stream && !string.IsNullOrEmpty(_pass.Text) ? _app.Secrets.Protect(_pass.Text) : null;
        c.RtspOverTcp = _tcp.Checked;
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
            return _uiKind switch { SourceKind.ThisPc => "Pick a camera.", SourceKind.File => "Choose a file.", _ => "Enter the stream's address." };
        if (_uiKind == SourceKind.Stream && !c.Address.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase) && !c.Address.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return "Stream addresses start with rtsp://, http:// or https://.";
        if (c.Kind == CameraKind.File && !File.Exists(c.Address)) return "That file doesn't exist.";
        return null;
    }

    private bool Commit()
    {
        var c = Draft();
        var error = Validate(c);
        if (error is not null)
        {
            MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        _camera.Name = c.Name; _camera.Kind = c.Kind; _camera.Address = c.Address;
        _camera.Username = c.Username; _camera.ProtectedPassword = c.ProtectedPassword; _camera.RtspOverTcp = c.RtspOverTcp;
        _camera.IsBackup = _backup.Visible && _backup.Checked;
        _camera.Origin ??= "manual";
        return true;
    }

    private async Task TestAsync()
    {
        if (_testCts is not null) { _testCts.Cancel(); return; }
        var c = Draft();
        var error = Validate(c);
        if (error is not null) { _testResult.Text = error; return; }
        if (!_app.HasFfmpeg && c.Kind != CameraKind.WindowsCamera) { _testResult.Text = "ffmpeg.exe is missing from the LiveBackdrop folder, so streams and files can't be opened. Reinstall LiveBackdrop."; return; }

        _testCts = new CancellationTokenSource();
        _test.Text = "Cancel";
        _testResult.ForeColor = SystemColors.ControlText;
        _testResult.Text = "Connecting…";
        try
        {
            var r = await CameraProbe.TestAsync(_app.CreateSourceFactory(), c, 640, 360, TimeSpan.FromSeconds(15), _testCts.Token);
            _testResult.Text = r.Message;
            _testResult.ForeColor = r.Success ? Color.ForestGreen : Color.Firebrick;
            if (r.FirstFrame is { } f) { _snapshot.Image?.Dispose(); _snapshot.Image = FrameBitmap.From(f); }
        }
        finally
        {
            _testCts.Dispose();
            _testCts = null;
            _test.Text = "Test";
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _testCts?.Cancel();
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
