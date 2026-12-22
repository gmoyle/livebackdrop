using LiveBackdrop.App.Platform;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>Add or edit one camera, with a "Test" button that shows a snapshot.</summary>
public sealed class CameraEditForm : Form
{
    private readonly AppController _app;
    private readonly CameraDefinition _camera;
    private readonly TextBox _name = new() { AccessibleName = "Camera name", Width = 360 };
    private readonly ComboBox _kind = new() { AccessibleName = "Camera type", DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };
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

    private static readonly (CameraKind Kind, string Text, string Hint)[] Kinds =
    {
        (CameraKind.LocalDevice, "Camera on this PC", "Any camera Windows supports: webcams, capture cards and network cameras added in Windows Settings."),
        (CameraKind.Rtsp, "RTSP stream (IP camera, NVR)", "e.g. rtsp://192.168.1.50:554/stream1 (for Wyze, use the Wyze… button instead)"),
        (CameraKind.Http, "HTTP stream (MJPEG, HLS)", "e.g. http://192.168.1.60/video.mjpg"),
        (CameraKind.File, "Video or image file (looped)", "A local .mp4, .mov, .png, .jpg …"),
    };

    public CameraEditForm(AppController app, CameraDefinition camera, bool isNew)
    {
        _app = app;
        _camera = camera;
        Text = isNew ? "Add camera" : "Edit camera";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        col.Controls.Add(Ui.Caption("Name"));
        col.Controls.Add(_name);
        col.Controls.Add(Ui.Caption("Type"));
        col.Controls.Add(_kind);
        col.Controls.Add(Ui.Caption("Address"));
        var browse = new Button { Text = "…", Width = 30 };
        browse.Click += (_, _) => Browse();
        col.Controls.Add(Ui.Row(_address, browse));
        col.Controls.Add(_addressHint);
        col.Controls.Add(Ui.Caption("Sign-in (if the stream needs one)"));
        col.Controls.Add(Ui.Row(_user, _pass));
        col.Controls.Add(_tcp);
        col.Controls.Add(Ui.Row(_test));
        col.Controls.Add(_snapshot);
        col.Controls.Add(_testResult);

        var ok = new Button { Text = "Save", DialogResult = DialogResult.None, AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        ok.Click += (_, _) => { if (Commit()) { DialogResult = DialogResult.OK; Close(); } };
        col.Controls.Add(Ui.Row(ok, cancel));
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(col);

        foreach (var k in Kinds) _kind.Items.Add(k.Text);
        _kind.SelectedIndexChanged += async (_, _) => await OnKindChanged();
        _test.Click += async (_, _) => await TestAsync();

        _name.Text = camera.Name;
        _address.Text = camera.Address;
        _user.Text = camera.Username ?? "";
        _pass.Text = string.IsNullOrEmpty(camera.ProtectedPassword) ? "" : app.Secrets.Unprotect(camera.ProtectedPassword);
        _tcp.Checked = camera.RtspOverTcp;
        var uiKind = camera.Kind == CameraKind.WindowsCamera ? CameraKind.LocalDevice : camera.Kind;
        _kind.SelectedIndex = Math.Max(0, Array.FindIndex(Kinds, k => k.Kind == uiKind));
    }

    private CameraKind SelectedKind => Kinds[Math.Max(0, _kind.SelectedIndex)].Kind;

    private async Task OnKindChanged()
    {
        var kind = SelectedKind;
        _addressHint.Text = Kinds[_kind.SelectedIndex].Hint;
        bool network = kind is CameraKind.Rtsp or CameraKind.Http;
        _user.Enabled = _pass.Enabled = network;
        _tcp.Visible = kind == CameraKind.Rtsp;
        _address.DropDownStyle = kind == CameraKind.LocalDevice ? ComboBoxStyle.DropDownList : ComboBoxStyle.DropDown;
        _address.Items.Clear();

        _local.Clear();
        if (kind != CameraKind.LocalDevice) return;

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

        if (SelectedKind != CameraKind.LocalDevice) return; // the user moved on while we looked
        _address.Items.Clear();
        foreach (var l in _local) _address.Items.Add(l.Display);
        int current = _local.FindIndex(l => l.Kind == _camera.Kind && l.Address == _camera.Address);
        if (current >= 0) _address.SelectedIndex = current;
        else if (_address.Items.Count > 0) _address.SelectedIndex = 0;

        _addressHint.Text = _local.Count > 0 ? Kinds[_kind.SelectedIndex].Hint
            : problems.Count > 0 ? "Couldn't list cameras: " + string.Join("; ", problems)
            : "No cameras found on this PC.";
    }

    private void Browse()
    {
        if (SelectedKind != CameraKind.File) return;
        using var dlg = new OpenFileDialog { Filter = "Videos and images|*.mp4;*.mov;*.mkv;*.webm;*.png;*.jpg;*.jpeg|All files|*.*" };
        if (dlg.ShowDialog(this) == DialogResult.OK) _address.Text = dlg.FileName;
    }

    private CameraDefinition Draft()
    {
        var c = _camera.Clone();
        c.Kind = SelectedKind;
        c.Address = c.Kind == CameraKind.File ? (_address.Text ?? "").Trim() : StreamAddress.Unwrap(_address.Text ?? "");
        string? localName = null;
        if (c.Kind == CameraKind.LocalDevice && _address.SelectedIndex >= 0 && _address.SelectedIndex < _local.Count)
        {
            var l = _local[_address.SelectedIndex];
            (c.Kind, c.Address, localName) = (l.Kind, l.Address, l.Name);
        }
        c.Name = !string.IsNullOrWhiteSpace(_name.Text) ? _name.Text.Trim() : localName ?? DefaultName(c);
        c.Username = string.IsNullOrWhiteSpace(_user.Text) ? null : _user.Text.Trim();
        c.ProtectedPassword = string.IsNullOrEmpty(_pass.Text) ? null : _app.Secrets.Protect(_pass.Text);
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
        if (string.IsNullOrEmpty(c.Address)) return c.Kind == CameraKind.LocalDevice ? "Pick a camera." : "Enter an address.";
        if (c.Kind == CameraKind.Rtsp && !c.Address.StartsWith("rtsp", StringComparison.OrdinalIgnoreCase)) return "RTSP addresses start with rtsp:// (or rtsps://).";
        if (c.Kind == CameraKind.Http && !c.Address.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return "HTTP addresses start with http:// or https://.";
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
        _camera.Origin ??= "manual";
        return true;
    }

    private async Task TestAsync()
    {
        if (_testCts is not null) { _testCts.Cancel(); return; }
        var c = Draft();
        var error = Validate(c);
        if (error is not null) { _testResult.Text = error; return; }
        if (!_app.HasFfmpeg && c.Kind != CameraKind.WindowsCamera) { _testResult.Text = "ffmpeg wasn't found."; return; }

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
