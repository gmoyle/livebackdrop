using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Host;

namespace LiveBackdrop.Mac.UI;

/// <summary>Counts down, lets you step out of view, and photographs the empty room.</summary>
internal sealed class CleanPlateWindow : Window
{
    private static readonly int[] Delays = { 3, 5, 10, 15 };
    private const string Intro =
        "LiveBackdrop will take a picture of the room behind you with nobody in it. "
        + "It then knows exactly what to remove, the way a green screen works, and the AI makes fewer mistakes.\n\n"
        + "Click Start, step out of view before the countdown ends, and stay out until it says done. "
        + "Leave the camera and lights as they'll be in your meeting.";

    private readonly AppController _app;
    private readonly PreviewView _preview = new() { Width = 560, Height = 315 };
    private readonly TextBlock _message = Ui.Text(Intro);
    private readonly TextBox _name = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Picture name", Width = 220 };
    private readonly ComboBox _delay = new() { [Avalonia.Automation.AutomationProperties.NameProperty] = "Countdown", Width = 130 };
    private readonly CheckBox _sound = Ui.Check("Sound");
    private readonly Button _start = new() { Content = "Start", IsDefault = true };
    private readonly Button _use = new() { Content = "Use this", IsVisible = false };
    private CancellationTokenSource? _run;
    private CleanPlate? _result;

    public CleanPlateWindow(AppController app)
    {
        _app = app;
        Title = "Capture the empty room";
        SizeToContent = SizeToContent.WidthAndHeight;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        foreach (var s in Delays) _delay.Items.Add($"{s} seconds");
        _delay.SelectedIndex = 2;
        _sound.IsChecked = true;
        _name.Text = app.SuggestCleanPlateName();
        _message.MaxWidth = 560;

        var cancel = new Button { Content = "Cancel", IsCancel = true };
        cancel.Click += (_, _) => Close(false);
        _start.Click += async (_, _) => await RunAsync();
        _use.Click += async (_, _) =>
        {
            if (_result is null) return;
            _result.Name = string.IsNullOrWhiteSpace(_name.Text) ? _app.SuggestCleanPlateName() : _name.Text.Trim();
            try { _app.SaveCleanPlate(_result); }
            catch (Exception ex) { await Dialogs.InfoAsync(this, Title ?? "", "Couldn't save the picture. Make sure your disk isn't full, then click Use this again. (" + ex.Message + ")"); return; }
            Close(true);
        };

        Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8,
            Children =
            {
                _preview, _message,
                Ui.Row(Ui.Text("Name"), _name, Ui.Text("   Countdown"), _delay, _sound),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _start, _use, cancel } },
            },
        };
        foreach (var c in ((StackPanel)((StackPanel)Content).Children[2]).Children)
            if (c is TextBlock t) t.VerticalAlignment = VerticalAlignment.Center;

        _app.FrameReady += _preview.Submit;
        Opened += (_, _) => _app.AcquirePreview();
    }

    private async Task RunAsync()
    {
        if (_app.VirtualCameraInUse == true && !await Dialogs.ConfirmAsync(this, Title ?? "",
                $"{_app.VirtualCameraUser ?? "An app"} is using LiveBackdrop Camera right now, so people may see the room while you're out of view. Capture anyway?",
                "Capture anyway"))
            return;
        _run?.Cancel();
        _run = new CancellationTokenSource();
        var ct = _run.Token;
        _result = null;
        _use.IsVisible = false;
        _start.IsEnabled = _delay.IsEnabled = false;
        _preview.Frozen = false;
        try
        {
            int seconds = Delays[Math.Max(0, _delay.SelectedIndex)];
            _message.Text = "Step out of view now…";
            for (int s = seconds; s > 0; s--)
            {
                _preview.BigText = s.ToString();
                if (_sound.IsChecked == true) Sound("Tink");
                await Task.Delay(1000, ct);
            }
            _preview.BigText = "Hold still…";
            _message.Text = "Capturing the empty room. Stay out of view.";
            var plate = await _app.CaptureCleanPlateAsync(null, ct);
            if (_sound.IsChecked == true) Sound("Glass");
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
            _use.IsVisible = true;
            _start.Content = "Retake";
        }
        catch (OperationCanceledException) { _preview.BigText = null; }
        catch (Exception ex)
        {
            _preview.BigText = null;
            _app.Log.Warn("Empty-room capture failed: " + ex.Message);
            _message.Text = "The picture couldn't be taken. Check the main camera shows in the preview, then try again.";
            _start.Content = "Try again";
        }
        finally { _start.IsEnabled = _delay.IsEnabled = true; }
    }

    private static void Sound(string name)
    {
        try { System.Diagnostics.Process.Start("afplay", $"/System/Library/Sounds/{name}.aiff"); } catch { /* no sound */ }
    }

    protected override void OnClosed(EventArgs e)
    {
        _run?.Cancel();
        _app.FrameReady -= _preview.Submit;
        _app.ReleasePreview();
        base.OnClosed(e);
    }
}
