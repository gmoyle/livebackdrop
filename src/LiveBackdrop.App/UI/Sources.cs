using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Discovery;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>The kinds of source a main camera or background can be. Wyze is one kind among the rest.</summary>
public enum SourceKind { ThisPc, Network, Wyze, Stream, File }

/// <summary>
/// The one way in for each role: "Add main camera…" and "Add background…" both come here.
/// It asks what kind of source it is, then opens that kind's own form. Same as the Mac app.
/// </summary>
internal static class Sources
{
    public static string RoleName(SourceRole role) => role == SourceRole.Main ? "main camera" : "background";

    /// <summary>Kinds in the order offered: the likeliest first for each role.</summary>
    public static IReadOnlyList<SourceKind> KindsFor(SourceRole role) => role == SourceRole.Main
        ? new[] { SourceKind.ThisPc, SourceKind.Network, SourceKind.Wyze, SourceKind.Stream }
        : new[] { SourceKind.Network, SourceKind.Wyze, SourceKind.Stream, SourceKind.File, SourceKind.ThisPc };

    public static (string Title, string Hint) Describe(SourceKind kind, SourceRole role) => kind switch
    {
        SourceKind.ThisPc => ("A camera on this PC", role == SourceRole.Main
            ? "A webcam, a capture card, or a network camera added in Windows Settings."
            : "A second webcam pointed out of a window, say."),
        SourceKind.Network => ("A camera on your network", "Finds IP cameras that support ONVIF, then asks for each one's sign-in."),
        SourceKind.Wyze => ("A Wyze camera", "Sign in to your Wyze account. Video streams straight from the camera over your home network."),
        SourceKind.Stream => ("A stream address", "A camera's web page or its stream: RTSP, HTTP, MJPEG or HLS."),
        SourceKind.File => ("A video or picture", "A file on this PC, looped. A picture makes a good backup for when another background drops."),
        _ => (kind.ToString(), ""),
    };

    /// <summary>What kind a saved source is, in the same words as the Add picker.</summary>
    public static string KindText(CameraDefinition c) => c.Kind switch
    {
        CameraKind.LocalDevice or CameraKind.WindowsCamera or CameraKind.MacCamera => "Camera on this PC",
        CameraKind.Wyze => "Wyze camera",
        CameraKind.Rtsp when string.Equals(c.Origin, "ONVIF", StringComparison.OrdinalIgnoreCase) => "Network camera",
        CameraKind.Rtsp or CameraKind.Http => "Stream",
        CameraKind.File => (IsPicture(c.Address) ? "Picture" : "Video") + (File.Exists(c.Address) ? "" : " · file missing"),
        _ => c.Kind.ToString(),
    };

    public static bool IsPicture(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".heic";

    /// <summary>A camera on this PC, as found: what to show, how to open it, and its plain name.</summary>
    public sealed record LocalCamera(string Display, CameraKind Kind, string Address, string Name);

    /// <summary>
    /// The cameras on this PC: DirectShow ones (through ffmpeg) and those only Windows' newer camera
    /// system offers (e.g. network cameras added in Settings). Leaves out virtual cameras such as our own.
    /// </summary>
    public static async Task<(List<LocalCamera> Cameras, List<string> Problems)> ListLocalCamerasAsync(AppController app)
    {
        var found = new List<LocalCamera>();
        var problems = new List<string>();
        var dshow = new List<string>();
        if (app.FfmpegPath is not null)
        {
            try { dshow.AddRange(await LiveBackdrop.Core.Sources.LocalCameraEnumerator.ListAsync(app.FfmpegPath)); }
            catch (Exception ex) { problems.Add(ex.Message); app.Log.Warn("Listing DirectShow cameras failed: " + ex.Message); }
        }
        static bool Virtual(string name) => name.Contains("LiveBackdrop", StringComparison.OrdinalIgnoreCase) || name.Contains("OBS Virtual", StringComparison.OrdinalIgnoreCase);
        foreach (var d in dshow.Where(d => !Virtual(d))) found.Add(new(d, CameraKind.LocalDevice, d, d));
        try
        {
            foreach (var w in await LiveBackdrop.App.Platform.WindowsCameras.ListAsync())
                if (!Virtual(w.Name) && !dshow.Contains(w.Name, StringComparer.OrdinalIgnoreCase) && !found.Any(l => l.Address == w.Id))
                    found.Add(new($"{w.Name} (Windows camera)", CameraKind.WindowsCamera, w.Id, w.Name));
        }
        catch (Exception ex) { problems.Add(ex.Message); app.Log.Warn("Listing Windows cameras failed: " + ex.Message); }
        return (found, problems);
    }

    /// <summary>Asks what kind of source, then adds it in <paramref name="role"/>. Returns the first source added, if any.</summary>
    public static async Task<CameraDefinition?> AddAsync(IWin32Window owner, AppController app, SourceRole role)
    {
        SourceKind kind;
        var before = app.Settings.Cameras.Select(c => c.Id).ToHashSet();
        var known = app.Settings.Cameras.Select(c => c.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
        app.Log.Info($"Add a {RoleName(role)}: choosing the kind");
        using (var pick = new AddSourceForm(role, new Func<CancellationToken, Task<IReadOnlyList<DiscoveredCamera>>>[]
               {
                   async _ => (await ListLocalCamerasAsync(app)).Cameras.Select(c => new DiscoveredCamera(c.Name, "This PC", "setup", c.Address, Kind: c.Kind)).ToList(),
                   ct => new CameraDiscoveryService(app.Log).SearchAsync(ct),
               }, known, role == SourceRole.Main ? () => LiveBackdrop.App.Platform.CameraCheck.WhyNoneAsync(app) : null))
        {
            if (pick.ShowDialog(owner) != DialogResult.OK || pick.Kind is not { } k) return null;
            if (pick.Camera is { } found)
            {
                if (found.NeedsAddress)
                {
                    var partly = new CameraDefinition { Kind = CameraKind.Rtsp, Address = $"rtsp://{found.Host}/" };
                    using var rest = new SourceEditForm(app, partly, role, isNew: true);
                    if (rest.ShowDialog(owner) == DialogResult.OK) app.AddSource(partly, role);
                    return app.Settings.Cameras.FirstOrDefault(c => !before.Contains(c.Id));
                }
                // Picked straight from the search: no second window, only its sign-in.
                await DiscoveryForm.AddOneAsync(owner, app, found, role);
                return app.Settings.Cameras.FirstOrDefault(c => !before.Contains(c.Id));
            }
            kind = k;
        }
        switch (kind)
        {
            case SourceKind.Network: { using var d = new DiscoveryForm(app, role); d.ShowDialog(owner); break; }
            case SourceKind.Wyze: { using var d = new WyzeAccountForm(app, role); d.ShowDialog(owner); break; }
            default:
                var source = new CameraDefinition { Kind = kind switch { SourceKind.ThisPc => CameraKind.LocalDevice, SourceKind.File => CameraKind.File, _ => CameraKind.Rtsp } };
                using (var dlg = new SourceEditForm(app, source, role, isNew: true))
                    if (dlg.ShowDialog(owner) == DialogResult.OK) app.AddSource(source, role);
                break;
        }
        return app.Settings.Cameras.FirstOrDefault(c => !before.Contains(c.Id));
    }

    /// <summary>Edits a saved source. A Wyze camera's address comes from the account, so only its name changes.</summary>
    public static void Edit(IWin32Window owner, AppController app, CameraDefinition source)
    {
        if (source.Kind == CameraKind.Wyze)
        {
            var name = Ui.Prompt(owner, "Rename", "Name:", source.Name);
            if (!string.IsNullOrWhiteSpace(name)) { source.Name = name.Trim(); app.CamerasChanged(); }
            return;
        }
        bool wasBackup = source.IsBackup;
        using var dlg = new SourceEditForm(app, source, source.Role ?? SourceRole.Background, isNew: false);
        if (dlg.ShowDialog(owner) != DialogResult.OK) return;
        if (source.IsBackup != wasBackup || source.IsBackup) app.SetBackup(source.IsBackup ? source.Id : null);
        else app.CamerasChanged();
    }

    /// <summary>Asks, then forgets a source, saying what happens if it's in use.</summary>
    public static void Remove(IWin32Window owner, AppController app, CameraDefinition source)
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
        if (MessageBox.Show(owner, $"Remove \"{source.Name}\"?{effect}", title, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        app.RemoveSource(source.Id);
    }
}

/// <summary>
/// The first step of Add main camera… and Add background…. It offers to search first, so nobody has to know
/// what kind of camera they have; the kinds are there for those who'd rather choose.
/// </summary>
public sealed class AddSourceForm : Form
{
    private readonly CancellationTokenSource _scan = new();
    private readonly SourceRole _role;
    private readonly IReadOnlyList<Func<CancellationToken, Task<IReadOnlyList<DiscoveredCamera>>>>? _searches;
    private readonly IReadOnlySet<string>? _known;
    private readonly Func<Task<string>>? _whyNone;
    private readonly StackList _found = new() { AccessibleName = "Cameras found", BackColor = Fluent.Card };
    private readonly Label _foundStatus = new() { AutoSize = true, ForeColor = Fluent.SecondaryText, Margin = new Padding(10, 8, 10, 8) };
    private readonly Label _question = new() { AutoSize = true, Font = Fluent.Heading(13f), ForeColor = Fluent.Text, Margin = new Padding(0, 0, 0, 12) };
    private readonly FlowLayoutPanel _body = new() { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Fluent.Content, Margin = new Padding(0) };
    private readonly FluentButton _continue = new("Continue") { Accent = true }, _back = new("Back") { Visible = false };
    private readonly List<(RadioButton Radio, Action Choose, string Button)> _choices = new();
    private readonly int _step, _gap;

    public SourceKind? Kind { get; private set; }
    /// <summary>A camera picked from the search, to add straight away.</summary>
    public DiscoveredCamera? Camera { get; private set; }

    /// <param name="searches">Each finds some cameras; what one finds is shown as soon as it's done. Null offers the kinds straight away.</param>
    /// <param name="known">Addresses already saved, so those cameras aren't offered again.</param>
    /// <param name="whyNone">Says why this PC has no camera, when the search finds none.</param>
    public AddSourceForm(SourceRole role, IReadOnlyList<Func<CancellationToken, Task<IReadOnlyList<DiscoveredCamera>>>>? searches = null, IReadOnlySet<string>? known = null, Func<Task<string>>? whyNone = null)
    {
        (_role, _searches, _known, _whyNone) = (role, searches, known, whyNone);
        Text = role == SourceRole.Main ? "Add a main camera" : "Add a background";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(20);
        Font = Fluent.Body();
        BackColor = Fluent.Content;
        Fluent.BlendTitleBar(this, Fluent.Content);
        // Text grows with Windows' display scale, so the tiles do too.
        (_step, _gap) = (Fluent.Scaled(this, 204), Fluent.Scaled(this, 8));

        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Fluent.Content };
        col.Controls.Add(_question);
        col.Controls.Add(_body);

        // Windows order: the main button first, then Cancel, at the right.
        var cancel = new FluentButton("Cancel") { DialogResult = DialogResult.Cancel };
        _continue.Click += (_, _) => _choices.FirstOrDefault(c => c.Radio.Checked).Choose?.Invoke();
        _back.Click += (_, _) => ShowStart();
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, MinimumSize = new Size(3 * _step - _gap, 36), BackColor = Fluent.Content, Margin = new Padding(0, 16, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(_continue);
        buttons.Controls.Add(_back);
        col.Controls.Add(buttons);
        AcceptButton = _continue;
        CancelButton = cancel;
        col.Location = new Point(Padding.Left, Padding.Top); // a form's padding only moves docked controls
        Controls.Add(col);
        if (_searches is null) ShowKinds(); else ShowStart();
    }

    private void Clear(string question, bool back)
    {
        _choices.Clear();
        _question.Text = question;
        _back.Visible = back;
        var old = _body.Controls.Cast<Control>().ToList();
        _body.Controls.Clear();
        if (IsHandleCreated) BeginInvoke(() => { foreach (var c in old) if (c.Parent is null) c.Dispose(); });
    }

    private void ShowStart()
    {
        Clear(_role == SourceRole.Main ? "Shall we look for your camera?" : "Shall we look for cameras to use as a background?", back: false);
        Tiles(2, (Fluent.Network, "Search for cameras", "Looks on this PC and your home network, and lists what it finds. No need to know what kind you have.", ShowSearch),
            (Fluent.Link, "Choose it myself", _role == SourceRole.Main ? "A camera on this PC, a Wyze camera, or a camera's address." : "A webcam page or other address, a Wyze camera, a video or a picture.", ShowKinds));
    }

    private void ShowKinds()
    {
        Clear(_role == SourceRole.Main ? "What kind of camera points at you?" : "What should appear behind you?", back: _searches is not null);
        Tiles(3, Sources.KindsFor(_role).Select(k => { var (title, hint) = Sources.Describe(k, _role); return (GlyphFor(k), title, hint, (Action)(() => Pick(k, null))); }).ToArray());
    }

    /// <summary>Large tiles, each with its icon. They're radio buttons in one container, so the arrow keys and screen readers work.</summary>
    private void Tiles(int across, params (char Glyph, string Title, string Hint, Action Choose)[] items)
    {
        int width = 3 * _step / across;
        var tiles = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(3 * _step, 0), BackColor = Fluent.Content, Margin = new Padding(0) };
        foreach (var (glyph, title, hint, choose) in items)
        {
            var tile = new KindTile(glyph, title, hint, width - _gap) { Checked = _choices.Count == 0, AccessibleName = title, AccessibleDescription = hint };
            tile.DoubleClick += (_, _) => choose();
            Track(tile, choose, "Continue");
            tiles.Controls.Add(tile);
        }
        // All as tall as the longest needs.
        int tallest = tiles.Controls.OfType<KindTile>().Max(t => t.TextHeight);
        foreach (var t in tiles.Controls.OfType<KindTile>()) t.Height = tallest;
        _body.Controls.Add(tiles);
        _continue.Enabled = true;
        _continue.Text = "Continue";
        if (IsHandleCreated) tiles.Controls[0].Focus();
    }

    private bool _searched;
    private void ShowSearch()
    {
        Clear("Choose a camera", back: true);
        // A fixed height that scrolls: growing to fit and scrolling at once can loop forever in Windows Forms.
        var box = new Card { Padding = new Padding(4), AutoSize = false, Size = new Size(3 * _step - _gap, Fluent.Scaled(this, 260)), AutoScroll = true };
        int width = box.Width - 12 - SystemInformation.VerticalScrollBarWidth;
        var list = new StackList { AccessibleName = "Cameras found", BackColor = Fluent.Card };
        _foundStatus.MaximumSize = new Size(width - 20, 0);
        list.Controls.Add(_found);
        list.Controls.Add(_foundStatus);
        // Wyze cameras answer nobody on the network, so they're always offered.
        var wyze = new NavRow(Fluent.Video, "Have a Wyze camera?", "Sign in to your Wyze account to list yours") { Width = width, BackColor = Fluent.Card };
        void Wyze() => Pick(SourceKind.Wyze, null);
        wyze.DoubleClick += (_, _) => Wyze();
        list.Controls.Add(wyze);
        box.Controls.Add(list);
        _body.Controls.Add(box);
        foreach (var row in _found.Controls.OfType<NavRow>()) { row.Checked = false; Track(row, ((Action, string))row.Tag!); }
        Track(wyze, Wyze, "Continue");
        _continue.Enabled = false; // until something is chosen
        _continue.Text = "Continue";
        if (!_searched) { _searched = true; _ = SearchAsync(width); }
    }

    private async Task SearchAsync(int width)
    {
        _foundStatus.Text = "Looking on this PC and your network. This takes up to 20 seconds…";
        await Task.WhenAll(_searches!.Select(async search =>
        {
            IReadOnlyList<DiscoveredCamera> cameras;
            try { cameras = await search(_scan.Token); }
            catch (Exception) { return; } // what the others find still counts
            if (_scan.IsCancellationRequested || IsDisposed) return;
            foreach (var cam in cameras.Where(c => c.StreamUrl is not { } url || _known?.Contains(url) != true)) AddRow(cam, width);
        }));
        if (_scan.IsCancellationRequested || IsDisposed) return;
        bool none = _found.Controls.Count == 0;
        var text = none ? "No new cameras answered. Some need network access or ONVIF turned on in their own app first. You can also go back and choose it yourself." : "That's everything that answered.";
        if (none && _whyNone is not null) text = await _whyNone() + "\n\n" + text;
        if (!IsDisposed) _foundStatus.Text = text;
    }

    private void AddRow(DiscoveredCamera cam, int width)
    {
        var line = string.Join(" · ", new[] { cam.Details, cam.Host }.Where(t => !string.IsNullOrWhiteSpace(t)));
        var row = new NavRow(cam.Host == "This PC" ? Fluent.Webcam : Fluent.Video, cam.Name, line) { AccessibleName = $"{cam.Name}, found", Width = width, BackColor = Fluent.Card };
        void Choose() => Pick(SourceKind.Network, cam);
        (Action, string) tag = (Choose, cam.NeedsAddress ? "Continue" : $"Add {cam.Name}");
        row.Tag = tag;
        row.DoubleClick += (_, _) => Choose();
        _found.Controls.Add(row);
        if (_found.Parent?.Parent is not null) Track(row, tag); // else when the search is shown again
    }

    private static char GlyphFor(SourceKind k) => k switch
    {
        SourceKind.ThisPc => Fluent.Webcam,
        SourceKind.Network => Fluent.Network,
        SourceKind.Wyze => Fluent.Video,
        SourceKind.Stream => Fluent.Link,
        SourceKind.File => Fluent.Photo,
        _ => Fluent.Video,
    };

    private void Pick(SourceKind kind, DiscoveredCamera? camera)
    {
        Kind = kind;
        Camera = camera;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void Track(RadioButton radio, (Action Choose, string Button) choice) => Track(radio, choice.Choose, choice.Button);

    private readonly HashSet<RadioButton> _wired = new();
    private void Track(RadioButton radio, Action choose, string button)
    {
        _choices.Add((radio, choose, button));
        if (!_wired.Add(radio)) return;
        radio.CheckedChanged += (_, _) =>
        {
            if (!radio.Checked) return;
            // The rows are in different containers, so the others are unchecked by hand.
            foreach (var (other, _, _) in _choices) if (other != radio && other.Checked) other.Checked = false;
            _continue.Text = button; // a camera that was found is added at once; the rest have a next step
            _continue.Enabled = true;
        };
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _scan.Cancel();
        base.OnFormClosed(e);
    }
}

/// <summary>One choice in the add-source chooser: an icon, a name and a line about it, in a rounded tile.</summary>
internal sealed class KindTile : RadioButton
{
    private bool _hot;
    private readonly char _glyph;
    private readonly string _hint;

    private const TextFormatFlags Wrapped = TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
    private readonly Font _titleFont = Fluent.Body(9f, FontStyle.Bold), _hintFont = Fluent.Body(8f);
    private readonly int _titleTop, _titleHeight, _hintHeight;

    /// <summary>The height that shows the whole title and line, on as many lines as they take.</summary>
    public int TextHeight => _titleTop + _titleHeight + Fluent.Scaled(this, 2) + _hintHeight + Fluent.Scaled(this, 12);
    private int Side => Fluent.Scaled(this, 14);

    public KindTile(char glyph, string title, string hint, int width)
    {
        _glyph = glyph;
        _hint = hint;
        Text = title;
        Font = Fluent.Body();
        AutoSize = false;
        var room = new Size(width - 2 * Side, int.MaxValue);
        _titleTop = Fluent.Scaled(this, 42);
        _titleHeight = TextRenderer.MeasureText(title, _titleFont, room, Wrapped).Height;
        _hintHeight = TextRenderer.MeasureText(hint, _hintFont, room, Wrapped).Height;
        Size = new Size(width, TextHeight);
        Margin = new Padding(0, 0, Fluent.Scaled(this, 8), Fluent.Scaled(this, 8));
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _titleFont.Dispose(); _hintFont.Dispose(); }
        base.Dispose(disposing);
    }

    protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Fluent.Under(this));
        var box = new Rectangle(1, 1, Width - 3, Height - 3);
        Fluent.FillRounded(g, box, 8, _hot && !Checked ? Color.FromArgb(251, 251, 251) : Fluent.Card, Checked ? Fluent.Accent : Fluent.CardBorder);
        if (Checked)
        {
            using var pen = new Pen(Fluent.Accent, 2);
            using var path = Fluent.Rounded(new Rectangle(1, 1, Width - 3, Height - 3), 8);
            g.DrawPath(pen, path);
        }
        Fluent.DrawGlyph(g, _glyph, new Rectangle(Side, Fluent.Scaled(this, 12), Fluent.Scaled(this, 24), Fluent.Scaled(this, 24)), Fluent.Scaled(this, 20), Fluent.Accent);
        TextRenderer.DrawText(g, Text, _titleFont, new Rectangle(Side, _titleTop, Width - 2 * Side, _titleHeight), Fluent.Text, Wrapped);
        TextRenderer.DrawText(g, _hint, _hintFont, new Rectangle(Side, _titleTop + _titleHeight + Fluent.Scaled(this, 2), Width - 2 * Side, _hintHeight), Fluent.SecondaryText, Wrapped);
        if (Focused && ShowFocusCues)
        {
            using var pen = new Pen(Fluent.Text, 2) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset };
            using var path = Fluent.Rounded(new Rectangle(3, 3, Width - 7, Height - 7), 6);
            g.DrawPath(pen, path);
        }
    }
}
