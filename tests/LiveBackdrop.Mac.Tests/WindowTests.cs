using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Pipeline;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Host;
using LiveBackdrop.Mac.Platform;
using LiveBackdrop.Mac.UI;

[assembly: AvaloniaTestApplication(typeof(LiveBackdrop.Mac.Tests.TestApp))]

namespace LiveBackdrop.Mac.Tests;

public sealed class TestApp : Application
{
    public override void Initialize() => MacLook.Apply(this); // the same look as the app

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
        settings.Cameras.Add(new CameraDefinition { Name = "Garden", Kind = CameraKind.Rtsp, Address = "rtsp://192.0.2.1/stream", Role = SourceRole.Background });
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
        foreach (var expected in new[] { "Main camera", "Background", "The empty room", last })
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
    public void Source_editor_validates_a_stream_address()
    {
        var cam = new CameraDefinition { Kind = CameraKind.Rtsp };
        var w = new SourceEditWindow(_app, cam, SourceRole.Background, isNew: true);
        w.Show();
        Assert.Equal("Add a background", w.Title);
        var address = w.GetLogicalDescendants().OfType<TextBox>().First(t => t.IsVisible && t.Width == 300);
        address.Text = "ftp://wrong";
        Click(FindButton(w, "Test"));
        Dispatch();
        Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("Stream addresses start with") == true);
        w.Close();
    }

    [AvaloniaFact]
    public void Add_picker_offers_the_kinds_for_each_role()
    {
        var main = new AddSourceWindow(SourceRole.Main);
        main.Show();
        var mainKinds = main.GetLogicalDescendants().OfType<RadioButton>().Select(r => Avalonia.Automation.AutomationProperties.GetName(r)).ToList();
        Assert.Equal("A camera on this Mac", mainKinds[0]);
        Assert.DoesNotContain("A video or picture", mainKinds);
        Assert.Contains("A Wyze camera", mainKinds);
        main.Close();

        var bg = new AddSourceWindow(SourceRole.Background);
        bg.Show();
        var bgKinds = bg.GetLogicalDescendants().OfType<RadioButton>().Select(r => Avalonia.Automation.AutomationProperties.GetName(r)).ToList();
        Assert.Equal(5, bgKinds.Count);
        Assert.Contains("A video or picture", bgKinds);
        bg.Close();
    }

    [AvaloniaFact]
    public void Main_window_lists_roles_apart()
    {
        // A network main camera: opening a Mac camera here could make macOS ask for camera access.
        _app.AddSource(new CameraDefinition { Name = "FaceTime HD", Kind = CameraKind.Rtsp, Address = "rtsp://192.0.2.2/me" }, SourceRole.Main);
        var w = new MainWindow(_app);
        w.Show();
        var tabs = w.GetLogicalDescendants().OfType<TabControl>().First();
        Assert.Equal(new[] { "Main camera", "Background", "Look", "Settings" }, tabs.Items.OfType<TabItem>().Select(t => t.Header as string));
        var main = w.GetLogicalDescendants().OfType<ComboBox>().First(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Main camera");
        Assert.DoesNotContain(main.Items.Cast<object>(), i => i.ToString()!.StartsWith("Garden"));
        tabs.SelectedIndex = 1;
        Dispatch();
        var rows = w.GetLogicalDescendants().OfType<RadioButton>().Where(r => r.GroupName == "background").ToList();
        var names = rows.Select(r => Avalonia.Automation.AutomationProperties.GetName(r)!).ToList();
        Assert.StartsWith("Garden", names[0]);
        Assert.EndsWith("⌃⌥1", names[0]);
        Assert.Contains("backup", names[^1]);
        Assert.DoesNotContain(names, n => n.StartsWith("FaceTime"));

        // The radio button shows and sets the background in use.
        Assert.True(rows[^1].IsChecked);                      // nothing chosen yet: the backup
        rows[0].IsChecked = true;
        Dispatch();
        var garden = _app.Settings.Backgrounds.First(c => c.Name == "Garden").Id;
        Assert.Equal(garden, _app.Settings.BackgroundCameraId);

        // A row's "…" menu (edit, move, remove) is separate from using it: it has its own button and switches nothing.
        var more = w.GetLogicalDescendants().OfType<Button>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "More for Garden");
        Assert.NotNull(more.Flyout);
        Assert.Null(w.GetLogicalDescendants().OfType<Button>().FirstOrDefault(b => Avalonia.Automation.AutomationProperties.GetName(b)?.StartsWith("More for Built-in") == true));
        Assert.Equal(garden, _app.Settings.BackgroundCameraId);
        w.Close();
    }

    [AvaloniaFact]
    public void Main_camera_list_offers_unsaved_cameras_without_saving_them()
    {
        var w = new MainWindow(_app);
        w.Show();
        var main = w.GetLogicalDescendants().OfType<ComboBox>().First(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Main camera");
        int saved = _app.Settings.MainCameras.Count;
        main.IsDropDownOpen = true;   // lists this Mac's cameras again (whatever this machine has)
        Dispatch();
        main.IsDropDownOpen = false;
        Dispatch();
        Assert.Equal(saved, _app.Settings.MainCameras.Count); // listing saves nothing
        var items = main.Items.Cast<object>().Select(i => i.ToString()!).ToList();
        Assert.Equal("No main camera", items[0]);
        // Anything not saved yet is marked new and comes after the saved ones.
        var firstNew = items.FindIndex(t => t.EndsWith("·  new"));
        if (firstNew >= 0) Assert.All(items.Skip(firstNew), t => Assert.EndsWith("·  new", t));
        w.Close();
    }

    [AvaloniaFact]
    public void Background_tab_says_why_the_background_dropped()
    {
        var garden = _app.Settings.Backgrounds.First(c => c.Name == "Garden");
        _app.SetBackground(garden.Id);
        static PipelineStatus Status(BackgroundMode mode, SourceState? bg, string? error) =>
            new(true, SourceState.Live, null, bg, error, mode, 30, 15, "test");

        Assert.Null(Texts.BackgroundProblem(Status(BackgroundMode.Live, SourceState.Live, null), _app.Settings));
        // The source's own words are put plainly (the raw text goes to the log).
        Assert.Equal("Garden isn't connecting. The camera turned down the user name or password. Use Edit… to check them. The backup is shown until it's back.",
            Texts.BackgroundProblem(Status(BackgroundMode.Fallback, SourceState.Reconnecting, "[rtsp @ 0x1] method DESCRIBE failed: 401 Unauthorized"), _app.Settings));
        Assert.StartsWith("Garden is offline.", Texts.BackgroundProblem(Status(BackgroundMode.Fallback, SourceState.Failed, null), _app.Settings));

        // The backup chosen on purpose is not a problem.
        _app.SetBackground(null);
        Assert.Null(Texts.BackgroundProblem(Status(BackgroundMode.Fallback, null, null), _app.Settings));
    }

    [AvaloniaFact]
    public void Backup_is_offered_only_when_adding_and_kept_when_editing()
    {
        var file = Path.Combine(_dir, "Beach.jpg");
        File.WriteAllBytes(file, new byte[] { 1 });
        bool Offered(Window win) => win.GetLogicalDescendants().OfType<CheckBox>()
            .Any(c => c.IsVisible && Avalonia.Automation.AutomationProperties.GetName(c)!.StartsWith("Use as the backup"));

        var add = new SourceEditWindow(_app, new CameraDefinition { Kind = CameraKind.File }, SourceRole.Background, isNew: true);
        add.Show();
        Assert.True(Offered(add));
        add.Close();

        var beach = new CameraDefinition { Name = "Beach", Kind = CameraKind.File, Address = file, IsBackup = true };
        _app.AddSource(beach, SourceRole.Background);
        var edit = new SourceEditWindow(_app, beach, SourceRole.Background, isNew: false);
        edit.Show();
        Assert.False(Offered(edit));                 // the Backup list is the one place to change it
        Click(FindButton(edit, "Save"));
        Dispatch();
        Assert.True(beach.IsBackup);                 // saving an edit keeps it the backup
        edit.Close();
    }

    [AvaloniaFact]
    public void Cut_out_switch_sits_with_start_not_in_a_tab()
    {
        var w = new MainWindow(_app);
        w.Show();
        var cutOut = w.GetLogicalDescendants().OfType<CheckBox>().First(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Cut me out");
        Assert.DoesNotContain(cutOut.GetLogicalAncestors(), a => a is TabControl);
        Assert.Equal(_app.Settings.BackgroundRemoval, cutOut.IsChecked);
        w.Close();
    }

    [AvaloniaFact]
    public void Segmented_control_switches_the_page()
    {
        var w = new MainWindow(_app);
        w.Show();
        var tabs = w.GetLogicalDescendants().OfType<TabControl>().First();
        var segments = w.GetLogicalDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
            .Where(b => b is not CheckBox and not RadioButton).ToList();
        Assert.Equal(new[] { "Main camera", "Background", "Look", "Settings" }, segments.Select(b => b.Content as string));
        Assert.True(segments[0].IsChecked);
        Click(segments[2]);
        Dispatch();
        Assert.Equal(2, tabs.SelectedIndex);
        Assert.Equal(new bool?[] { false, false, true, false }, segments.Select(b => b.IsChecked));
        w.ShowSettings();                                   // ⌘, from the menu bar
        Dispatch();
        Assert.True(segments[3].IsChecked);

        // VoiceOver reads them as tabs; the keyboard treats them as one tab group.
        Assert.All(segments, b => Assert.Equal(Avalonia.Automation.Peers.AutomationControlType.TabItem, Avalonia.Automation.AutomationProperties.GetControlTypeOverride(b)));
        Assert.Equal(new[] { false, false, false, true }, segments.Select(b => b.IsTabStop));
        segments[3].RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Right });
        Dispatch();
        Assert.Equal(0, tabs.SelectedIndex);                // wraps round, as Mac tab groups do
        segments[0].RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Left });
        Dispatch();
        Assert.Equal(3, tabs.SelectedIndex);
        w.Close();
    }

    [AvaloniaFact]
    public void Look_folds_colour_away_unless_it_was_changed()
    {
        Expander Colour(Window w, string name) => w.GetLogicalDescendants().OfType<Expander>().First(e => Avalonia.Automation.AutomationProperties.GetName(e) == name);
        var w = new MainWindow(_app);
        w.Show();
        Assert.False(Colour(w, "Background colour").IsExpanded);
        Assert.False(Colour(w, "Your colour").IsExpanded);
        w.Close();

        _app.Settings.BackgroundColor = new LiveBackdrop.Core.Imaging.ColorAdjustment(Warmth: 20);
        var again = new MainWindow(_app);
        again.Show();
        Assert.True(Colour(again, "Background colour").IsExpanded);   // a change is never hidden
        Assert.False(Colour(again, "Your colour").IsExpanded);
        again.Close();
    }

    [AvaloniaFact]
    public void Test_preview_appears_only_with_a_picture()
    {
        var w = new SourceEditWindow(_app, new CameraDefinition { Kind = CameraKind.Rtsp }, SourceRole.Background, isNew: true);
        w.Show();
        Assert.False(w.GetLogicalDescendants().OfType<PreviewView>().Single().IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void Camera_approval_guide_shows_the_switch_to_turn_on()
    {
        var g = new CameraApproval();
        g.Show();
        Dispatch();
        Assert.True(g.Topmost);
        Assert.Contains(g.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "LiveBackdrop");
        Assert.Contains(g.GetLogicalDescendants().OfType<Border>(), b => Avalonia.Automation.AutomationProperties.GetName(b) == "Example: LiveBackdrop with its switch on");
        g.Close();
    }

    [AvaloniaFact]
    public void Settings_panel_opens_at_its_saved_width_with_a_drag_handle()
    {
        _app.Settings.SettingsPanelWidth = 640;
        var w = new MainWindow(_app);
        w.Width = 1400;
        w.Show();
        Dispatch();
        var handle = w.GetLogicalDescendants().OfType<GridSplitter>().Single();
        Assert.Equal("Settings panel width", Avalonia.Automation.AutomationProperties.GetName(handle));
        var grid = (Grid)handle.Parent!;
        Assert.Equal(640, grid.ColumnDefinitions[2].Width.Value);
        Assert.Equal(380, grid.ColumnDefinitions[2].MinWidth);  // never narrower than the controls need
        Assert.Equal(320, grid.ColumnDefinitions[0].MinWidth);  // the preview keeps a usable size
        w.Close();
    }

    [AvaloniaFact]
    public void Nothing_in_settings_is_cut_off_at_the_narrowest_panel()
    {
        _app.Settings.SettingsPanelWidth = AppSettings.MinSettingsPanelWidth;
        var w = new MainWindow(_app) { Width = 1200, Height = 900 };
        w.Show();
        var tabs = w.GetLogicalDescendants().OfType<TabControl>().First();
        for (int t = 0; t < tabs.ItemCount; t++)
        {
            tabs.SelectedIndex = t;
            Dispatch();
            foreach (var e in w.GetLogicalDescendants().OfType<Expander>()) e.IsExpanded = true;
            Dispatch(); Dispatch();
            foreach (var row in w.GetLogicalDescendants().OfType<WrapPanel>().Where(r => r.IsEffectivelyVisible && r.Bounds.Width > 0))
                foreach (var c in row.Children.Where(c => c.IsVisible))
                    Assert.True(c.Bounds.Right <= row.Bounds.Width + 0.5,
                        $"Tab {t}: {c.GetType().Name} '{(c as TextBlock)?.Text ?? (c as ContentControl)?.Content}' ends at {c.Bounds.Right:0} in a {row.Bounds.Width:0}-wide row");
        }
        w.Close();
    }

    [AvaloniaFact]
    public void Other_windows_open()
    {
        foreach (var w in new Window[] { new WyzeWindow(_app, SourceRole.Main), new WyzeWindow(_app), new CleanPlateWindow(_app) })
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
