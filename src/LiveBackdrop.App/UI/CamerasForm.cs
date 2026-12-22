using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>The saved camera list.</summary>
public sealed class CamerasForm : Form
{
    private readonly AppController _app;
    private readonly ListView _list = new() { AccessibleName = "Cameras", View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false };

    public CamerasForm(AppController app)
    {
        _app = app;
        Text = "Cameras";
        Size = new Size(760, 420);
        MinimumSize = new Size(600, 300);
        StartPosition = FormStartPosition.CenterParent;

        _list.Columns.Add("Name", 200);
        _list.Columns.Add("Type", 110);
        _list.Columns.Add("Address", 300);
        _list.Columns.Add("Source", 90);
        _list.DoubleClick += (_, _) => Edit();

        var add = new Button { Text = "Add…", AutoSize = true };
        add.Click += (_, _) => Add();
        var wyze = new Button { Text = "Wyze cameras…", AutoSize = true };
        wyze.Click += (_, _) => { using var d = new WyzeAccountForm(_app); d.ShowDialog(this); Reload(); };
        var find = new Button { Text = "Find on network…", AutoSize = true };
        find.Click += (_, _) => { using var d = new DiscoveryForm(_app); d.ShowDialog(this); Reload(); };
        var edit = new Button { Text = "Edit…", AutoSize = true };
        edit.Click += (_, _) => Edit();
        var remove = new Button { Text = "Remove", AutoSize = true };
        remove.Click += (_, _) => Remove();
        var up = new Button { Text = "Move up", AutoSize = true };
        up.Click += (_, _) => MoveSelected(-1);
        var down = new Button { Text = "Move down", AutoSize = true };
        down.Click += (_, _) => MoveSelected(+1);
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.OK };

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, FlowDirection = FlowDirection.TopDown, Width = 150, Padding = new Padding(8) };
        foreach (var b in new[] { add, wyze, find, edit, remove, up, down, close }) { b.Width = 130; b.AutoSize = false; buttons.Controls.Add(b); }
        var hint = new Label
        {
            Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(8), ForeColor = SystemColors.GrayText,
            Text = "Each background's shortcut is shown next to its name. Move a camera up or down to change its shortcut.",
        };

        Controls.Add(_list);
        Controls.Add(buttons);
        Controls.Add(hint);
        CancelButton = close;
        Reload();
    }

    private void Reload(string? selectId = null)
    {
        _list.BeginUpdate();
        _list.Items.Clear();
        var order = _app.BackgroundCandidates.Select(c => c.Id).ToList();
        foreach (var c in _app.Settings.Cameras)
        {
            // Show each background's shortcut, so nobody has to count down the list.
            var name = c.Id == _app.Settings.ForegroundCameraId ? c.Name + "  (your camera)"
                : order.IndexOf(c.Id) is var i and >= 0 and < 9 ? $"{c.Name}  (Ctrl+Alt+{i + 1})" : c.Name;
            var item = new ListViewItem(new[] { name, KindText(c.Kind), FfmpegArguments.Redact(c.Address), c.Origin ?? "" }) { Tag = c };
            if (c.Id == _app.Settings.ForegroundCameraId) item.Font = new Font(_list.Font, FontStyle.Bold);
            _list.Items.Add(item);
            if (c.Id == selectId) item.Selected = true;
        }
        _list.EndUpdate();
    }

    private static string KindText(CameraKind k) => k switch
    {
        CameraKind.LocalDevice => "This PC",
        CameraKind.Rtsp => "RTSP",
        CameraKind.Http => "HTTP",
        CameraKind.File => "File",
        CameraKind.Wyze => "Wyze",
        CameraKind.WindowsCamera => "This PC",
        _ => k.ToString(),
    };

    private CameraDefinition? Selected => _list.SelectedItems.Count == 0 ? null : (CameraDefinition)_list.SelectedItems[0].Tag!;

    private void Add()
    {
        var cam = new CameraDefinition { Kind = CameraKind.Rtsp };
        using var dlg = new CameraEditForm(_app, cam, isNew: true);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _app.Settings.Cameras.Add(cam);
        _app.Settings.ForegroundCameraId ??= cam.Kind is CameraKind.LocalDevice or CameraKind.WindowsCamera ? cam.Id : null;
        _app.CamerasChanged();
        Reload(cam.Id);
    }

    private void Edit()
    {
        if (Selected is not { } cam) return;
        if (cam.Kind == CameraKind.Wyze)
        {
            // Address and key come from the Wyze account; only the name is editable here.
            var name = Ui.Prompt(this, "Rename camera", "Name for this camera:", cam.Name);
            if (!string.IsNullOrWhiteSpace(name)) { cam.Name = name.Trim(); _app.CamerasChanged(); Reload(cam.Id); }
            return;
        }
        using var dlg = new CameraEditForm(_app, cam, isNew: false);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _app.CamerasChanged();
        Reload(cam.Id);
    }

    private void Remove()
    {
        if (Selected is not { } cam) return;
        var effect = cam.Id == _app.Settings.ForegroundCameraId ? "\n\nIt's your camera now, so the preview and meeting apps will show nothing until you choose another."
            : cam.Id == _app.Settings.BackgroundCameraId ? "\n\nIt's your live background now, so the fallback background is shown until you choose another."
            : "";
        if (MessageBox.Show(this, $"Remove \"{cam.Name}\"?{effect}", "Remove camera", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _app.Settings.Cameras.Remove(cam);
        _app.CamerasChanged();
        Reload();
    }

    private void MoveSelected(int delta)
    {
        if (Selected is not { } cam) return;
        var list = _app.Settings.Cameras;
        int i = list.IndexOf(cam), j = i + delta;
        if (j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        _app.CamerasChanged();
        Reload(cam.Id);
    }
}
