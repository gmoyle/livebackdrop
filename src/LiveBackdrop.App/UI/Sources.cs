using LiveBackdrop.Core.Config;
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
        SourceKind.Stream => ("A stream address", "RTSP, HTTP, MJPEG or HLS, e.g. rtsp://192.168.1.50:554/stream1"),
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
            catch (Exception ex) { problems.Add(ex.Message); }
        }
        static bool Virtual(string name) => name.Contains("LiveBackdrop", StringComparison.OrdinalIgnoreCase) || name.Contains("OBS Virtual", StringComparison.OrdinalIgnoreCase);
        foreach (var d in dshow.Where(d => !Virtual(d))) found.Add(new(d, CameraKind.LocalDevice, d, d));
        try
        {
            foreach (var w in await LiveBackdrop.App.Platform.WindowsCameras.ListAsync())
                if (!Virtual(w.Name) && !dshow.Contains(w.Name, StringComparer.OrdinalIgnoreCase) && !found.Any(l => l.Address == w.Id))
                    found.Add(new($"{w.Name} (Windows camera)", CameraKind.WindowsCamera, w.Id, w.Name));
        }
        catch (Exception ex) { problems.Add(ex.Message); }
        return (found, problems);
    }

    /// <summary>Asks what kind of source, then adds it in <paramref name="role"/>. Returns the first source added, if any.</summary>
    public static CameraDefinition? Add(IWin32Window owner, AppController app, SourceRole role)
    {
        SourceKind kind;
        using (var pick = new AddSourceForm(role))
        {
            if (pick.ShowDialog(owner) != DialogResult.OK || pick.Kind is not { } k) return null;
            kind = k;
        }
        var before = app.Settings.Cameras.Select(c => c.Id).ToHashSet();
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

/// <summary>"What kind of source?": the first step of Add main camera… and Add background….</summary>
public sealed class AddSourceForm : Form
{
    public SourceKind? Kind { get; private set; }

    public AddSourceForm(SourceRole role)
    {
        Text = role == SourceRole.Main ? "Add a main camera" : "Add a background";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        var question = Ui.Caption(role == SourceRole.Main ? "What kind of camera points at you?" : "What should appear behind you?");
        question.Font = new Font(question.Font.FontFamily, 11f, FontStyle.Bold);
        col.Controls.Add(question);
        var radios = new List<(RadioButton Radio, SourceKind Kind)>();
        foreach (var k in Sources.KindsFor(role))
        {
            var (title, hint) = Sources.Describe(k, role);
            var radio = new RadioButton { Text = title, AutoSize = true, Checked = radios.Count == 0, Margin = new Padding(0, 8, 0, 0), AccessibleName = title, AccessibleDescription = hint };
            radio.Font = new Font(radio.Font, FontStyle.Bold);
            var kind = k;
            radio.DoubleClick += (_, _) => { Kind = kind; DialogResult = DialogResult.OK; Close(); };
            radios.Add((radio, k));
            col.Controls.Add(radio);
            var note = Ui.Hint(hint);
            note.Margin = new Padding(18, 0, 0, 2);
            note.MaximumSize = new Size(380, 0);
            col.Controls.Add(note);
        }

        // Windows order: OK first, then Cancel.
        var ok = new Button { Text = "Continue", AutoSize = true, DialogResult = DialogResult.OK };
        ok.Click += (_, _) => Kind = radios.First(r => r.Radio.Checked).Kind;
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var buttons = Ui.Row(ok, cancel);
        buttons.Margin = new Padding(0, 12, 0, 0);
        col.Controls.Add(buttons);
        AcceptButton = ok;
        CancelButton = cancel;
        Controls.Add(col);
    }
}
