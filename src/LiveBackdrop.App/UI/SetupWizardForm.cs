using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.App.Platform;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>
/// First-run setup: get the camera driver and AI model, choose the main camera
/// and a background, photograph the empty room, then see yourself as a
/// meeting would. Every step can be skipped and redone later from Settings.
/// </summary>
public sealed class SetupWizardForm : Form
{
    private readonly AppController _app;
    private readonly Label _title = new() { AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!.FontFamily, 15f, FontStyle.Bold), Margin = new Padding(0, 0, 0, 4) };
    private readonly Label _step = new() { AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(0, 0, 0, 12) };
    private readonly Panel _page = new() { Width = 520, Height = 420 };
    private readonly MeetingMockControl _mock = new() { Width = 520, Height = 420, Margin = new Padding(16, 0, 0, 0) };
    private readonly Button _back = new() { Text = "< Back", AutoSize = true };
    private readonly Button _next = new() { Text = "Next >", AutoSize = true };
    private readonly Button _skip = new() { Text = "Skip setup", AutoSize = true };
    private readonly List<(string Title, Func<Control> Build)> _pages;
    private int _index;
    private bool _previewing;

    // Step 1 state
    private Label? _driverState, _modelState;
    private Button? _driverButton, _modelButton;

    // Step 2/3 state
    private readonly List<(string Display, CameraKind Kind, string Address, string Name)> _found = new();

    public SetupWizardForm(AppController app)
    {
        _app = app;
        Text = "Set up LiveBackdrop";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        _pages = new()
        {
            ("Get ready", BuildPrerequisites),
            ("Main camera", BuildForeground),
            ("Background", BuildBackground),
            ("The empty room", BuildEmptyRoom),
            ("You're live", BuildDone),
        };

        var header = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        header.Controls.Add(_title);
        header.Controls.Add(_step);
        // The meeting preview shrinks to fit smaller screens (the instructions keep their width).
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        int spare = work.Width - _page.Width - _mock.Margin.Horizontal - Padding.Horizontal - 40;
        if (spare < _mock.Width)
        {
            _mock.Width = Math.Max(280, spare);
            _mock.Height = _mock.Width * 420 / 520;
        }
        var body = Ui.Row(_page, _mock);
        int bodyWidth = _page.Width + _mock.Margin.Horizontal + _mock.Width;
        var buttons = Ui.Row(_skip, new Label { Width = Math.Max(40, bodyWidth - 360), Height = 1 }, _back, _next);
        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        col.Controls.AddRange(new Control[] { header, body, buttons });
        col.Location = new Point(Padding.Left, Padding.Top); // a form's padding only moves docked controls
        Controls.Add(col);

        _back.Click += (_, _) => Show(_index - 1);
        _next.Click += (_, _) => { if (_index == _pages.Count - 1) Finish(); else Show(_index + 1); };
        _skip.Click += (_, _) => Finish();
        _app.FrameReady += _mock.Submit;
        _app.SettingsChanged += UpdateMockName;
        Show(0);
    }

    private void Show(int index)
    {
        _index = Math.Clamp(index, 0, _pages.Count - 1);
        var (title, build) = _pages[_index];
        _title.Text = title;
        _step.Text = $"Step {_index + 1} of {_pages.Count}";
        _page.Controls.Clear();
        var content = build();
        content.Dock = DockStyle.Fill;
        _page.Controls.Add(content);
        _back.Enabled = _index > 0;
        _next.Text = _index == _pages.Count - 1 ? "Finish" : "Next >";
        _skip.Visible = _index < _pages.Count - 1;

        // The live picture from step 2 on, once there's a camera to show.
        bool want = _index >= 1 && _app.HasFfmpeg;
        if (want && !_previewing) { _app.AcquirePreview(); _previewing = true; }
        _mock.Hint = _app.Settings.ForegroundCameraId is null ? "Your picture appears here once you choose a camera." : null;
        UpdateMockName();
    }

    private void UpdateMockName() => _mock.YourName = Environment.UserName;

    private void Finish()
    {
        _app.Settings.SetupCompleted = true;
        _app.ApplyEffects(); // saves
        DialogResult = DialogResult.OK;
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _app.FrameReady -= _mock.Submit;
        _app.SettingsChanged -= UpdateMockName;
        if (_previewing) _app.ReleasePreview();
        // Closing the window counts as done too: don't nag on every launch.
        if (!_app.Settings.SetupCompleted) { _app.Settings.SetupCompleted = true; _app.SaveNow(); }
        base.OnFormClosed(e);
    }

    private static FlowLayoutPanel Column() => new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };

    private static Label Para(string text, bool bold = false) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(500, 0), Margin = new Padding(0, 0, 0, 10),
        Font = bold ? new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold) : SystemFonts.MessageBoxFont,
    };

    // ---- 1. Prerequisites --------------------------------------------------

    private Control BuildPrerequisites()
    {
        var col = Column();
        col.Controls.Add(Para("LiveBackdrop puts a live camera feed of your choice behind you in any meeting app. "
            + "This takes about a minute. Everything runs on this PC; no video goes to the cloud."));
        col.Controls.Add(Para("LiveBackdrop Camera", bold: true));
        col.Controls.Add(Para("Adds a camera called \"LiveBackdrop Camera\" to Windows that Zoom, Teams and browsers can choose. One-time; Windows asks for administrator approval."));
        _driverState = new Label { AutoSize = true, Margin = new Padding(0, 6, 8, 0) };
        _driverButton = new Button { Text = "Install", AutoSize = true };
        _driverButton.Click += async (_, _) => await InstallDriverAsync();
        col.Controls.Add(Ui.Row(_driverButton, _driverState));
        col.Controls.Add(new Label { Height = 12 });
        col.Controls.Add(Para("Background-removal AI", bold: true));
        col.Controls.Add(Para("A 15 MB model that finds you in the picture. Downloaded once and checked against a pinned fingerprint."));
        _modelState = new Label { AutoSize = true, Margin = new Padding(0, 6, 8, 0) };
        _modelButton = new Button { Text = "Download", AutoSize = true };
        _modelButton.Click += async (_, _) => await DownloadModelAsync();
        col.Controls.Add(Ui.Row(_modelButton, _modelState));
        if (!_app.HasFfmpeg)
            col.Controls.Add(Para("ffmpeg.exe is missing from the LiveBackdrop folder, so cameras can't be opened. Reinstall LiveBackdrop to fix this."));
        UpdatePrerequisites();
        return col;
    }

    private void UpdatePrerequisites()
    {
        if (_driverState is null || _modelState is null) return;
        bool driver = VirtualCameraDriver.IsInstalled();
        _driverState.Text = driver ? "✓ Installed" : VirtualCameraDriver.IsObsInstalled() ? "Optional: OBS's camera works too" : "Not installed yet";
        _driverButton!.Visible = !driver && VirtualCameraDriver.IsBundled;
        bool model = _app.ModelPath is not null;
        _modelState.Text = model ? "✓ Ready" : "Not downloaded yet";
        _modelButton!.Visible = !model;
    }

    private async Task InstallDriverAsync()
    {
        _driverButton!.Enabled = false;
        _driverState!.Text = "Waiting for approval…";
        try
        {
            var err = await _app.InstallCameraDriverAsync();
            if (err is not null) _driverState.Text = err;
            else UpdatePrerequisites();
        }
        finally { _driverButton.Enabled = true; }
    }

    private async Task DownloadModelAsync()
    {
        _modelButton!.Enabled = false;
        try
        {
            var progress = new Progress<double>(p => _modelState!.Text = $"Downloading… {p:P0}");
            await ModelStore.DownloadAsync(AppController.Http, progress, _app.Log);
            _app.ModelInstalled();
            UpdatePrerequisites();
        }
        catch (Exception ex) { _app.Log.Warn("Model download failed: " + ex.Message); _modelState!.Text = "The download didn't finish. Check the internet connection and try again."; }
        finally { _modelButton.Enabled = true; }
    }

    // ---- 2. Main camera ------------------------------------------------------

    private Control BuildForeground()
    {
        var col = Column();
        col.Controls.Add(Para("Which camera points at you? Usually your webcam."));
        var list = new ListBox { Width = 480, Height = 160, IntegralHeight = false };
        var state = new Label { AutoSize = true, MaximumSize = new Size(480, 0), Margin = new Padding(0, 6, 0, 6), Text = "Looking for cameras…" };
        var mirror = new CheckBox { Text = "Mirror me (like looking in a mirror)", AutoSize = true, Checked = _app.Settings.MirrorForeground };
        mirror.CheckedChanged += (_, _) => { _app.Settings.MirrorForeground = mirror.Checked; _app.ApplyEffects(); };
        var other = new Button { Text = "Another kind of camera…", AutoSize = true };
        col.Controls.AddRange(new Control[] { list, state, other, mirror });

        var entries = new List<(string Text, Func<CameraDefinition> Get)>();
        foreach (var c in _app.Settings.MainCameras)
        {
            var cam = c;
            entries.Add((cam.Name, () => cam));
        }
        void Refill()
        {
            list.Items.Clear();
            foreach (var e in entries) list.Items.Add(e.Text);
            var current = _app.Settings.FindCamera(_app.Settings.ForegroundCameraId);
            int sel = entries.FindIndex(e => current is not null && e.Text == current.Name);
            if (sel >= 0) list.SelectedIndex = sel;
        }
        Refill();
        other.Click += async (_, _) =>
        {
            var added = await Sources.AddAsync(this, _app, SourceRole.Main);
            if (added is null) return;
            _app.SetForeground(added.Id);
            entries.Add((added.Name, () => added));
            Refill();
            _mock.Hint = null;
        };
        list.SelectedIndexChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            var cam = entries[list.SelectedIndex].Get();
            if (cam.Id == _app.Settings.ForegroundCameraId) return;
            _app.SetForeground(cam.Id);
            _mock.Hint = null;
        };

        _ = FindLocalCamerasAsync().ContinueWith(async t =>
        {
            if (list.IsDisposed) return;
            foreach (var f in _found)
            {
                if (entries.Any(e => _app.Settings.MainCameras.Any(c => c.Address == f.Address && e.Text == c.Name))) continue;
                var found = f;
                entries.Add((found.Display, () => AddCamera(found.Name, found.Kind, found.Address, "setup")));
            }
            Refill();
            state.Text = entries.Count == 0 ? "Checking…"
                : list.SelectedIndex < 0 ? "Click the camera that points at you." : "";
            if (list.SelectedIndex < 0 && entries.Count == 1) list.SelectedIndex = 0;
            if (entries.Count > 0) return;
            var why = await CameraCheck.WhyNoneAsync(_app);
            if (!list.IsDisposed && entries.Count == 0) state.Text = why + " Or plug in a webcam, or choose Another kind of camera….";
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return col;
    }

    private async Task FindLocalCamerasAsync()
    {
        if (_found.Count > 0) return;
        var dshow = new List<string>();
        if (_app.FfmpegPath is not null)
        {
            try { dshow.AddRange(await LocalCameraEnumerator.ListAsync(_app.FfmpegPath)); }
            catch (Exception ex) { _app.Log.Warn("Setup: couldn't list cameras: " + ex.Message); }
        }
        foreach (var d in dshow.Where(d => !d.Contains("LiveBackdrop", StringComparison.OrdinalIgnoreCase) && !d.Contains("OBS Virtual", StringComparison.OrdinalIgnoreCase)))
            _found.Add((d, CameraKind.LocalDevice, d, d));
        try
        {
            foreach (var w in await WindowsCameras.ListAsync())
                if (!dshow.Contains(w.Name, StringComparer.OrdinalIgnoreCase))
                    _found.Add(($"{w.Name} (Windows camera)", CameraKind.WindowsCamera, w.Id, w.Name));
        }
        catch (Exception ex) { _app.Log.Warn("Setup: couldn't list Windows cameras: " + ex.Message); }
    }

    private CameraDefinition AddCamera(string name, CameraKind kind, string address, string origin)
    {
        var existing = _app.Settings.MainCameras.FirstOrDefault(c => c.Kind == kind && c.Address == address);
        if (existing is not null) return existing;
        var cam = new CameraDefinition { Name = name, Kind = kind, Address = address, Origin = origin };
        _app.AddSource(cam, SourceRole.Main);
        return cam;
    }

    // ---- 3. Background --------------------------------------------------------

    private Control BuildBackground()
    {
        var col = Column();
        col.Controls.Add(Para("What should appear behind you? A camera somewhere else (a window, the garden), a live stream, a video or a picture. Add as many as you like: Ctrl+Alt+1…9 switches between them."));
        var list = new ListBox { Width = 480, Height = 150, IntegralHeight = false };
        col.Controls.Add(list);
        var add = new Button { Text = "Add background…", AutoSize = true };
        var picture = new Button { Text = "Just a picture for now…", AutoSize = true };
        col.Controls.Add(Ui.Row(add, picture));
        var note = Para("");
        col.Controls.Add(note);

        List<CameraDefinition> choices = new();
        bool filling = false;
        void Refill()
        {
            filling = true;
            choices = _app.Settings.Backgrounds.ToList();
            list.Items.Clear();
            foreach (var c in choices) list.Items.Add($"{c.Name}  ·  {Sources.KindText(c)}{(c.IsBackup ? "  ·  backup" : "")}");
            int sel = _app.Settings.BackgroundCameraId is { } id ? choices.FindIndex(c => c.Id == id) : choices.FindIndex(c => c.IsBackup);
            if (sel >= 0) list.SelectedIndex = sel;
            note.Text = _app.Settings.Backup is { } b ? $"Backup: {b.Name}. It's shown if a background drops." : "";
            filling = false;
        }
        Refill();
        list.SelectedIndexChanged += (_, _) =>
        {
            if (filling || list.SelectedIndex < 0) return;
            var c = choices[list.SelectedIndex];
            _app.SetBackground(c.IsBackup ? null : c.Id);
        };
        add.Click += async (_, _) =>
        {
            // Pick what was just added, which is almost always what you meant.
            var added = await Sources.AddAsync(this, _app, SourceRole.Background);
            if (added is not null && !added.IsBackup) _app.SetBackground(added.Id);
            Refill();
        };
        picture.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "Pictures|*.jpg;*.jpeg;*.png;*.bmp;*.webp|All files|*.*", Title = "Choose a background picture" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            // A picture becomes a background, and the backup if there isn't one yet.
            var pic = new CameraDefinition { Name = Path.GetFileNameWithoutExtension(dlg.FileName), Kind = CameraKind.File, Address = dlg.FileName, Origin = "setup", IsBackup = _app.Settings.Backup is null };
            _app.AddSource(pic, SourceRole.Background);
            Refill();
        };
        return col;
    }

    // ---- 4. Empty room ------------------------------------------------------------

    private Control BuildEmptyRoom()
    {
        var col = Column();
        col.Controls.Add(Para("Optional, but worth it: take a picture of the room with nobody in it. LiveBackdrop then knows exactly what to remove, "
            + "like a green screen, so edges are cleaner and it uses less power."));
        col.Controls.Add(Para("You'll get a countdown to step out of view. You can add more pictures later, for example one for evening light."));
        var capture = new Button { Text = "Capture the empty room…", AutoSize = true };
        var state = Para("");
        void Update() => state.Text = _app.CleanPlates.Count > 0 ? $"✓ {_app.CleanPlates.Count} picture(s) saved." : "";
        capture.Enabled = _app.Settings.ForegroundCameraId is not null;
        if (!capture.Enabled) state.Text = "Choose a main camera first (step 2).";
        else Update();
        capture.Click += (_, _) =>
        {
            using var dlg = new CleanPlateForm(_app);
            dlg.ShowDialog(this);
            Update();
        };
        col.Controls.Add(capture);
        col.Controls.Add(state);
        return col;
    }

    // ---- 5. Done ----------------------------------------------------------------

    private Control BuildDone()
    {
        var col = Column();
        col.Controls.Add(Para("This is roughly how people in your meeting will see you."));
        if (_app.VirtualCameraNeedsDriver)
        {
            // Don't promise a camera that meeting apps can't see yet.
            _title.Text = "Almost set";
            col.Controls.Add(Para("One step left: add the camera", bold: true));
            col.Controls.Add(Para("LiveBackdrop Camera isn't installed yet, so Zoom, Teams and other apps can't see it."));
            var back = new Button { Text = "Go to step 1 to install it", AutoSize = true };
            back.Click += (_, _) => Show(0);
            col.Controls.Add(back);
            col.Controls.Add(Para("You can also finish now and install it later from Settings › General."));
        }
        else
        {
            var name = VirtualCameraDriver.IsInstalled() ? "LiveBackdrop Camera" : "OBS Virtual Camera";
            col.Controls.Add(Para($"In Zoom, Teams, Meet or any app, choose \"{name}\" as your camera. "
                + "LiveBackdrop starts by itself when an app opens it, and rests when the meeting ends."));
        }
        var startup = new CheckBox { Text = "Start LiveBackdrop with Windows (recommended)", AutoSize = true, Checked = _app.Settings.RunAtStartup };
        startup.CheckedChanged += (_, _) =>
        {
            try { StartupManager.SetEnabled(startup.Checked); _app.Settings.RunAtStartup = startup.Checked; _app.ApplyEffects(); }
            catch (Exception ex) { MessageBox.Show(this, "Windows didn't allow it: " + ex.Message, "Start with Windows", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        col.Controls.Add(startup);
        col.Controls.Add(Para(""));
        col.Controls.Add(Para("Tips", bold: true));
        col.Controls.Add(Para("• Ctrl+Alt+1…9 switches the background during a meeting, Ctrl+Alt+0 shows the backup, Ctrl+Alt+H shows only the background, and Ctrl+Alt+B hides you when you step away.\n• Add more with + next to Backgrounds. Look, on the right, adjusts colours and edges.\n• Run this setup again any time from Settings › General."));

        if (!_app.VirtualCameraOn && !_app.VirtualCameraNeedsDriver)
        {
            var err = _app.StartVirtualCamera();
            if (err is not null) col.Controls.Add(Para("The virtual camera couldn't start: " + err));
        }
        return col;
    }
}

/// <summary>A pretend meeting window: two other people and your live tile.</summary>
internal sealed class MeetingMockControl : Control
{
    private readonly PreviewControl _you = new() { MaxFps = 20 };
    private string _name = "You";

    public MeetingMockControl()
    {
        DoubleBuffered = true;
        BackColor = Color.FromArgb(32, 33, 36);
        Controls.Add(_you);
    }

    public string? Hint { get => _you.BigText; set => _you.BigText = value; }
    public string YourName { get => _name; set { _name = string.IsNullOrWhiteSpace(value) ? "You" : value; Invalidate(); } }

    public void Submit(LiveBackdrop.Core.Imaging.Frame frame) => _you.Submit(frame);

    private Rectangle Tile(int i)
    {
        // Big tile for you on top, two small ones below, like a speaker view.
        int pad = 12, w = Width - pad * 2;
        int bigH = Math.Min((Height - pad * 3) * 2 / 3, w * 9 / 16);
        int bigW = bigH * 16 / 9;
        if (i == 0) return new Rectangle((Width - bigW) / 2, pad, bigW, bigH);
        int y = pad + bigH + 30; // room for your name under the big tile
        int smallH = Height - y - pad - 30; // and for the toolbar at the bottom
        int smallW = Math.Min(smallH * 16 / 9, (w - pad) / 2);
        smallH = smallW * 9 / 16;
        int x0 = (Width - smallW * 2 - pad) / 2;
        return new Rectangle(x0 + (i - 1) * (smallW + pad), y, smallW, smallH);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        _you.Bounds = Tile(0);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var tileBrush = new SolidBrush(Color.FromArgb(60, 64, 67));
        using var faceBrush = new SolidBrush(Color.FromArgb(95, 99, 104));
        using var text = new SolidBrush(Color.White);
        using var small = new Font(Font.FontFamily, 9f);
        string[] others = { "Alex", "Sam" };
        for (int i = 1; i <= 2; i++)
        {
            var r = Tile(i);
            g.FillRectangle(tileBrush, r);
            int d = r.Height / 2;
            var circle = new Rectangle(r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2 - 6, d, d);
            g.FillEllipse(faceBrush, circle);
            var initial = others[i - 1][..1];
            var size = g.MeasureString(initial, Font);
            g.DrawString(initial, Font, text, circle.X + (d - size.Width) / 2, circle.Y + (d - size.Height) / 2);
            g.DrawString(others[i - 1], small, text, r.X + 6, r.Bottom - 18);
        }
        var you = Tile(0);
        using var ring = new Pen(Color.FromArgb(138, 180, 248), 3);
        g.DrawRectangle(ring, Rectangle.Inflate(you, 2, 2));
        g.DrawString(_name + " (LiveBackdrop Camera)", small, text, you.X, you.Bottom + 6);

        // A toolbar like every meeting app has.
        int barY = Height - 30;
        using var bar = new SolidBrush(Color.FromArgb(45, 46, 49));
        g.FillRectangle(bar, 0, barY, Width, 30);
        using var red = new SolidBrush(Color.FromArgb(234, 67, 53));
        int cx = Width / 2;
        g.FillEllipse(faceBrush, cx - 60, barY + 5, 20, 20);
        g.FillEllipse(faceBrush, cx - 30, barY + 5, 20, 20);
        g.FillRectangle(red, cx + 4, barY + 7, 44, 16);
    }
}
