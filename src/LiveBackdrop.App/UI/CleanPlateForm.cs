using System.Media;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.UI;

/// <summary>
/// Captures the empty room: a countdown so you can step out of view, a short
/// capture, then a look at the result before it's saved.
/// </summary>
public sealed class CleanPlateForm : Form
{
    private readonly AppController _app;
    private readonly PreviewControl _preview = new() { Width = 640, Height = 360 };
    private readonly Label _message = new() { AutoSize = true, MaximumSize = new Size(640, 0), Margin = new Padding(0, 8, 0, 8) };
    private readonly TextBox _name = new() { AccessibleName = "Picture name", Width = 200 };
    private readonly ComboBox _delay = new() { AccessibleName = "Countdown", DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly CheckBox _sound = new() { Text = "Beep each second", AutoSize = true, Checked = true, Margin = new Padding(12, 6, 0, 0) };
    private readonly Button _start = new() { Text = "Start countdown", AutoSize = true };
    private readonly Button _use = new() { Text = "Use this", AutoSize = true, Visible = false };
    private readonly Button _cancel = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
    private CancellationTokenSource? _run;
    private CleanPlate? _result;

    private const string Intro =
        "LiveBackdrop will take a picture of the room behind you with nobody in it. "
        + "It then knows exactly what to remove, the way a green screen works, and the AI makes fewer mistakes.\n\n"
        + "Click Start, step out of view before the countdown ends, and stay out until it says done. "
        + "Leave the camera and lights as they'll be in your meeting.";

    public CleanPlateForm(AppController app)
    {
        _app = app;
        Text = "Capture the empty room";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        foreach (var s in new[] { 3, 5, 10, 15 }) _delay.Items.Add($"{s} seconds");
        _delay.SelectedIndex = 2;
        _message.Text = Intro;
        _name.Text = app.SuggestCleanPlateName();

        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        col.Controls.Add(_preview);
        col.Controls.Add(_message);
        col.Controls.Add(Ui.Row(new Label { Text = "Name", AutoSize = true, Margin = new Padding(0, 6, 6, 0) }, _name,
            new Label { Text = "Countdown", AutoSize = true, Margin = new Padding(16, 6, 6, 0) }, _delay, _sound));
        col.Controls.Add(Ui.Row(_start, _use, _cancel));
        col.Location = new Point(Padding.Left, Padding.Top); // a form's padding only moves docked controls
        Controls.Add(col);
        CancelButton = _cancel;

        _start.Click += async (_, _) => await RunAsync();
        _use.Click += (_, _) =>
        {
            if (_result is null) return;
            _result.Name = string.IsNullOrWhiteSpace(_name.Text) ? _app.SuggestCleanPlateName() : _name.Text.Trim();
            try { _app.SaveCleanPlate(_result); }
            catch (Exception ex) { MessageBox.Show(this, "Couldn't save the picture. Make sure your disk isn't full, then click Use this again. (" + ex.Message + ")", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            DialogResult = DialogResult.OK;
            Close();
        };

        _app.FrameReady += _preview.Submit;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _app.AcquirePreview();
    }

    private async Task RunAsync()
    {
        if (_app.VirtualCameraInUse == true && MessageBox.Show(this,
                $"{_app.VirtualCameraUser ?? "An app"} is using LiveBackdrop Camera right now, so people may see the room while you're out of view. Capture anyway?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        _run?.Cancel();
        _run = new CancellationTokenSource();
        var ct = _run.Token;
        _result = null;
        _use.Visible = false;
        _start.Enabled = _delay.Enabled = false;
        _preview.Frozen = false;
        try
        {
            int seconds = new[] { 3, 5, 10, 15 }[_delay.SelectedIndex];
            _message.Text = "Step out of view now…";
            for (int s = seconds; s > 0; s--)
            {
                _preview.BigText = s.ToString();
                if (_sound.Checked) SystemSounds.Beep.Play();
                await Task.Delay(1000, ct);
            }

            _preview.BigText = "Hold still…";
            _message.Text = "Capturing the empty room. Stay out of view.";
            var plate = await _app.CaptureCleanPlateAsync(null, ct);
            if (_sound.Checked) SystemSounds.Asterisk.Play();

            _result = plate;
            _preview.BigText = null;
            var still = plate.Image.Clone();
            if (_app.Settings.MirrorForeground) Compositor.MirrorHorizontally(still); // as you see yourself
            _preview.ShowStill(still);
            _message.Text = plate.MovingFraction > 0.03
                ? $"Done, but something moved while capturing ({plate.MovingFraction:P0} of the picture). "
                  + "If you or anything else was in view, click Retake. Otherwise, Use this."
                : "Done. You can come back. This is the room LiveBackdrop will remove. "
                  + "Use this, or Retake if anything's in the way.";
            _use.Visible = true;
            _start.Text = "Retake";
        }
        catch (OperationCanceledException) { _preview.BigText = null; }
        catch (Exception ex)
        {
            _preview.BigText = null;
            _app.Log.Warn("Empty-room capture failed: " + ex.Message);
            _message.Text = "The picture couldn't be taken. Check the main camera shows in the preview, then try again.";
            _start.Text = "Try again";
        }
        finally
        {
            _start.Enabled = _delay.Enabled = true;
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _run?.Cancel();
        _app.FrameReady -= _preview.Submit;
        _app.ReleasePreview();
        base.OnFormClosed(e);
    }
}
