using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LiveBackdrop.Mac.Native;

namespace LiveBackdrop.Mac.UI;

/// <summary>
/// The guide shown while macOS waits for LiveBackdrop Camera to be allowed: System Settings opens
/// at Login Items &amp; Extensions, and this small window floats beside it, showing the row to look
/// for with its switch on. It closes by itself once the camera is allowed.
/// </summary>
internal sealed class CameraApproval : Window
{
    public const string SettingsUrl = "x-apple.systempreferences:com.apple.LoginItems-Settings.extension";

    private static CameraApproval? _shown;
    private readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(700) };

    /// <summary>Opens System Settings at Camera Extensions and shows the guide beside it.</summary>
    public static void Show(Window? owner)
    {
        MainWindow.OpenUrl(SettingsUrl);
        if (_shown is { IsVisible: true }) { _shown.Place(); return; }
        _shown = new CameraApproval();
        _shown.Show();
    }

    /// <summary>Closes the guide, if it's open.</summary>
    public static void Dismiss()
    {
        var g = _shown;
        _shown = null;
        g?.Close();
    }

    internal CameraApproval() // internal for tests: Show() also opens System Settings
    {
        Title = "Turn on LiveBackdrop Camera";
        Topmost = true;            // stays above System Settings
        ShowActivated = false;     // doesn't take focus from System Settings
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;

        var steps = new StackPanel
        {
            Spacing = 6,
            Children =
            {
                Step(1, "In System Settings, find Camera Extensions. If there's an ⓘ button next to it, click it."),
                Step(2, "Switch LiveBackdrop on, like this:"),
            },
        };
        var again = new Button { Content = "Open System Settings again" };
        again.Click += (_, _) => { MainWindow.OpenUrl(SettingsUrl); Place(); };
        var close = new Button { Content = "Close" };
        close.Click += (_, _) => Close();
        Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 12, Width = 330,
            Children =
            {
                new TextBlock { Text = "Turn on LiveBackdrop Camera", FontSize = 15, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "macOS asks once before an app can add a camera that meeting apps can use.", TextWrapping = TextWrapping.Wrap, Opacity = 0.75 },
                steps,
                ExampleRow(),
                new TextBlock { Text = "If macOS asks, use Touch ID or your Mac's password. This window closes by itself when it's done.", TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Opacity = 0.7 },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { close, again } },
            },
        };
        Opened += (_, _) => { Place(); _follow.Start(); };
        _follow.Tick += (_, _) => Place(); // follow System Settings if it moves or opens late
        Closed += (_, _) => { _follow.Stop(); if (_shown == this) _shown = null; };
    }

    private static Control Step(int n, string text) => new StackPanel
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Children =
        {
            new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromRgb(0, 98, 204)),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = n.ToString(), Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            },
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Width = 300 },
        },
    };

    /// <summary>What the row in System Settings looks like: the app's icon, its name, and the switch, on.</summary>
    private static Control ExampleRow()
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(10, 8) };
        var icon = Icon();
        if (icon is not null) { icon.Margin = new Thickness(0, 0, 10, 0); row.Children.Add(icon); }
        var name = new TextBlock { Text = "LiveBackdrop", VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold };
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        // A switch, on: the accent track with the knob on the right, drawn rather than a glyph.
        var knob = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(2) };
        var track = new Border { Width = 38, Height = 22, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(Color.FromRgb(0, 122, 255)), Child = knob, VerticalAlignment = VerticalAlignment.Center };
        var ring = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(2), BorderBrush = new SolidColorBrush(Color.FromArgb(160, 0, 122, 255)), Padding = new Thickness(3), Child = track };
        Grid.SetColumn(ring, 2);
        row.Children.Add(ring);
        // A gentle pulse on the ring draws the eye to the switch.
        var pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        bool up = false;
        pulse.Tick += (_, _) => { up = !up; ring.Opacity = up ? 0.35 : 1; };
        ring.AttachedToVisualTree += (_, _) => pulse.Start();
        ring.DetachedFromVisualTree += (_, _) => pulse.Stop();
        var frame = new Border { CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Child = row };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("SystemControlForegroundBaseLowBrush"));
        frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("TextControlBackground"));
        Ui.Name(frame, "Example: LiveBackdrop with its switch on");
        return frame;
    }

    private static Image? Icon()
    {
        try
        {
            var dir = Path.GetDirectoryName(Environment.ProcessPath ?? "");
            var png = dir is null ? null : Path.GetFullPath(Path.Combine(dir, "..", "Resources", "AppIcon.png"));
            if (png is null || !File.Exists(png)) return null;
            return new Image { Source = new Bitmap(png), Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
        }
        catch { return null; }
    }

    private static unsafe bool SettingsWindow(double* x, double* y, double* w, double* h)
    {
        try { return MacNative.Available && MacNative.lb_settings_window(x, y, w, h) == 1; }
        catch (EntryPointNotFoundException) { return false; } // an older native layer: use the corner
    }

    /// <summary>Beside System Settings (right if there's room, else left); bottom-right of the screen if it isn't open yet.</summary>
    private unsafe void Place()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;
        double scale = screen.Scaling;
        var area = screen.WorkingArea; // pixels
        double myW = Bounds.Width > 0 ? Bounds.Width : 366, myH = Bounds.Height > 0 ? Bounds.Height : 320;
        int px, py;
        double x = 0, y = 0, w = 0, h = 0;
        if (SettingsWindow(&x, &y, &w, &h))
        {
            // CGWindow bounds are in points from the top-left of the main display.
            double right = (x + w + 12) * scale, left = (x - 12 - myW) * scale;
            px = (int)(right + myW * scale <= area.Right ? right : Math.Max(area.X, left));
            py = (int)Math.Max(area.Y, y * scale + 60 * scale);
        }
        else
        {
            px = (int)(area.Right - (myW + 24) * scale);
            py = (int)(area.Bottom - (myH + 24) * scale);
        }
        var target = new PixelPoint(px, py);
        if (Position != target) Position = target;
    }
}
