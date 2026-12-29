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
        using (var pick = new AddSourceForm(role, async ct => (await new CameraDiscoveryService(app.Log).DiscoverAsync(ct)).Cameras, known))
        {
            if (pick.ShowDialog(owner) != DialogResult.OK || pick.Kind is not { } k) return null;
            if (pick.Camera is { } found)
            {
                // Picked straight from "Found on your network": no second window, only its sign-in.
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
/// "What kind of source?": the first step of Add main camera… and Add background…. Large tiles for the kinds,
/// and under them the cameras it finds on the network while it's open, so a camera that answers is one click away.
/// </summary>
public sealed class AddSourceForm : Form
{
    private readonly CancellationTokenSource _scan = new();
    private readonly StackList _found = new() { AccessibleName = "Found on your network", BackColor = Fluent.Card };
    private readonly Label _foundStatus = new() { Text = "Looking…", AutoSize = true, ForeColor = SystemColors.GrayText, Margin = new Padding(10, 8, 10, 8) };
    private readonly FluentButton _continue = new("Continue") { Accent = true, DialogResult = DialogResult.OK };
    private readonly List<(RadioButton Radio, SourceKind Kind, DiscoveredCamera? Camera)> _choices = new();

    public SourceKind? Kind { get; private set; }
    /// <summary>A camera picked from "Found on your network", to add straight away.</summary>
    public DiscoveredCamera? Camera { get; private set; }

    /// <param name="discover">Finds cameras on the network; null leaves the "Found on your network" list out.</param>
    /// <param name="known">Addresses already saved, so those cameras aren't offered again.</param>
    public AddSourceForm(SourceRole role, Func<CancellationToken, Task<IReadOnlyList<DiscoveredCamera>>>? discover = null, IReadOnlySet<string>? known = null)
    {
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

        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Fluent.Content };
        var question = new Label
        {
            Text = role == SourceRole.Main ? "What kind of camera points at you?" : "What should appear behind you?",
            AutoSize = true, Font = Fluent.Heading(13f), ForeColor = Fluent.Text, Margin = new Padding(0, 0, 0, 12),
        };
        col.Controls.Add(question);

        // Large tiles, three to a row, each with its icon: the kinds read at a glance. They're radio
        // buttons in one container, so the arrow keys and screen readers work as before.
        var tiles = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(3 * 204, 0), BackColor = Fluent.Content, Margin = new Padding(0) };
        foreach (var k in Sources.KindsFor(role))
        {
            var (title, hint) = Sources.Describe(k, role);
            var tile = new KindTile(GlyphFor(k), title, hint) { Checked = _choices.Count == 0, AccessibleName = title, AccessibleDescription = hint };
            var kind = k;
            tile.DoubleClick += (_, _) => Pick(kind, null);
            Track(tile, k, null);
            tiles.Controls.Add(tile);
        }
        col.Controls.Add(tiles);

        if (discover is not null)
        {
            col.Controls.Add(new Label { Text = "Found on your network", AutoSize = true, Font = Fluent.Body(9f, FontStyle.Bold), ForeColor = Fluent.Text, Margin = new Padding(2, 14, 0, 6) });
            // A fixed height that scrolls: growing to fit and scrolling at once can loop forever in Windows Forms.
            var box = new Card { Padding = new Padding(4), AutoSize = false, Size = new Size(3 * 204 - 8, 120), AutoScroll = true };
            box.Controls.Add(_found);
            _found.Controls.Add(_foundStatus);
            col.Controls.Add(box);
            Shown += async (_, _) => await ScanAsync(discover, known, box.Width - 12 - SystemInformation.VerticalScrollBarWidth);
        }

        // Windows order: the main button first, then Cancel, at the right.
        var cancel = new FluentButton("Cancel") { DialogResult = DialogResult.Cancel };
        _continue.Click += (_, _) =>
        {
            var c = _choices.FirstOrDefault(x => x.Radio.Checked);
            Kind = c.Kind;
            Camera = c.Camera;
        };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = false, Size = new Size(3 * 204 - 8, 36), BackColor = Fluent.Content, Margin = new Padding(0, 16, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(_continue);
        col.Controls.Add(buttons);
        AcceptButton = _continue;
        CancelButton = cancel;
        Controls.Add(col);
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

    private void Track(RadioButton radio, SourceKind kind, DiscoveredCamera? camera)
    {
        _choices.Add((radio, kind, camera));
        radio.CheckedChanged += (_, _) =>
        {
            if (!radio.Checked) return;
            // The tiles and the found cameras are in different containers, so they're unchecked by hand.
            foreach (var (other, _, _) in _choices) if (other != radio && other.Checked) other.Checked = false;
            // A camera found on the network is added at once; a kind opens its own form next.
            _continue.Text = camera is { } cam ? $"Add {cam.Name}" : "Continue";
        };
    }

    private async Task ScanAsync(Func<CancellationToken, Task<IReadOnlyList<DiscoveredCamera>>> discover, IReadOnlySet<string>? known, int width)
    {
        IReadOnlyList<DiscoveredCamera> found;
        try { found = await discover(_scan.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception) { found = Array.Empty<DiscoveredCamera>(); }
        if (_scan.IsCancellationRequested || IsDisposed) return;
        int shown = 0;
        foreach (var cam in found)
        {
            if (cam.StreamUrl is { } url && known?.Contains(url) == true) continue;
            var line = string.Join(" · ", new[] { cam.Details, cam.Host }.Where(t => !string.IsNullOrWhiteSpace(t)));
            var row = new NavRow(Fluent.Video, cam.Name, line) { AccessibleName = $"{cam.Name}, found on your network", Width = width, BackColor = Fluent.Card };
            var c = cam;
            row.DoubleClick += (_, _) => Pick(SourceKind.Network, c);
            Track(row, SourceKind.Network, cam);
            _found.Controls.Add(row);
            _found.Controls.SetChildIndex(row, shown++);
        }
        _foundStatus.Text = shown > 0 ? "" : "No cameras answered. A camera needs ONVIF turned on to be found here; otherwise choose \"A stream address\".";
        _foundStatus.MaximumSize = new Size(width - 20, 0);
        _foundStatus.Visible = shown == 0;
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

    public KindTile(char glyph, string title, string hint)
    {
        _glyph = glyph;
        _hint = hint;
        Text = title;
        Font = Fluent.Body();
        AutoSize = false;
        Size = new Size(196, 128);
        Margin = new Padding(0, 0, 8, 8);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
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
        Fluent.DrawGlyph(g, _glyph, new Rectangle(14, 12, 24, 24), 20, Fluent.Accent);
        using var bold = Fluent.Body(9f, FontStyle.Bold);
        TextRenderer.DrawText(g, Text, bold, new Rectangle(14, 42, Width - 28, 20), Fluent.Text, TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        using var small = Fluent.Body(8f);
        TextRenderer.DrawText(g, _hint, small, new Rectangle(14, 62, Width - 28, Height - 70), Fluent.SecondaryText,
            TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues)
        {
            using var pen = new Pen(Fluent.Text, 2) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset };
            using var path = Fluent.Rounded(new Rectangle(3, 3, Width - 7, Height - 7), 6);
            g.DrawPath(pen, path);
        }
    }
}
