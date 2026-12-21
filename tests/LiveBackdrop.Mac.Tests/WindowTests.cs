using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Themes.Fluent;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Host;
using LiveBackdrop.Mac.Platform;
using LiveBackdrop.Mac.UI;

[assembly: AvaloniaTestApplication(typeof(LiveBackdrop.Mac.Tests.TestApp))]

namespace LiveBackdrop.Mac.Tests;

public sealed class TestApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class WindowTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lb-mac-tests-" + Guid.NewGuid().ToString("N"));
    private readonly AppController _app;

    public WindowTests()
    {
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable(AppPaths.OverrideVariable, _dir);
        var log = new FileLogger(Path.Combine(_dir, "logs"));
        var store = new SettingsStore(Path.Combine(_dir, "settings.json"), log);
        var settings = store.Load();
        settings.Cameras.Add(new CameraDefinition { Name = "Garden", Kind = CameraKind.Rtsp, Address = "rtsp://192.0.2.1/stream" });
        _app = new AppController(new MacPlatform(), store, settings, log);
        MacUpdater.Shared = new MacUpdater(_app);
    }

    public void Dispose()
    {
        _app.Dispose();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static Button FindButton(Control root, string text) =>
        root.GetLogicalDescendants().OfType<Button>().First(b => b.Content as string == text);

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void Main_window_opens_and_every_tab_shows()
    {
        _app.Settings.SetupCompleted = true; // the install banner waits until setup is done
        var w = new MainWindow(_app);
        w.Show();
        var tabs = w.GetLogicalDescendants().OfType<TabControl>().First();
        for (int i = 0; i < tabs.ItemCount; i++)
        {
            tabs.SelectedIndex = i;
            Dispatch();
        }
        Assert.True(w.IsVisible);
        // Off a Mac there's no camera extension, Vision or bundled ffmpeg, so a banner says what's missing.
        Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible
            && (t.Text?.Contains("ffmpeg is missing") == true || t.Text?.Contains("15 MB download") == true || t.Text?.Contains("isn't installed yet") == true));
        w.Close(); // hides: LiveBackdrop stays in the menu bar
        Assert.False(w.IsVisible);
    }

    [AvaloniaFact]
    public void Setup_walks_through_every_page()
    {
        var w = new SetupWindow(_app);
        w.Show();
        Dispatch();
        var next = FindButton(w, "Next");
        // The last page only says "All set" once meeting apps can see the camera.
        var last = _app.VirtualCameraNeedsDriver ? "Almost set" : "All set";
        foreach (var expected in new[] { "Your camera", "What's behind you", "The empty room", last })
        {
            Click(next);
            Dispatch();
            Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == expected);
        }
        if (_app.VirtualCameraNeedsDriver)
            Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "One step left: add the camera");
        Assert.Equal("Finish", next.Content);
        Click(next);
        Assert.True(_app.Settings.SetupCompleted);
    }

    [AvaloniaFact]
    public void Camera_editor_switches_between_kinds_and_validates()
    {
        var cam = new CameraDefinition { Kind = CameraKind.Rtsp };
        var w = new CameraEditWindow(_app, cam, isNew: true);
        w.Show();
        var kind = w.GetLogicalDescendants().OfType<ComboBox>().First(c => c.ItemCount == 4);
        for (int i = 0; i < 4; i++) { kind.SelectedIndex = i; Dispatch(); }
        kind.SelectedIndex = 1; // RTSP
        var address = w.GetLogicalDescendants().OfType<TextBox>().First(t => t.IsVisible && t.Width == 300);
        address.Text = "http://wrong";
        Click(FindButton(w, "Test"));
        Dispatch();
        Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("RTSP addresses start with") == true);
        w.Close();
    }

    [AvaloniaFact]
    public void Other_windows_open()
    {
        foreach (var w in new Window[] { new CamerasWindow(_app), new WyzeWindow(_app), new CleanPlateWindow(_app) })
        {
            w.Show();
            Dispatch();
            w.Close();
        }
    }

    [AvaloniaFact]
    public void Menu_bar_icons_draw()
    {
        foreach (var s in Enum.GetValues<MenuBarIcon.State>()) Assert.NotNull(MenuBarIcon.Create(s));
    }

    private static void Dispatch() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();
}
