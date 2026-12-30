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
    public void Main_window_opens_with_sidebar_stage_and_inspector()
    {
        _app.Settings.SetupCompleted = true; // the install banner waits until setup is done
        var w = new MainWindow(_app);
        w.Show();
        Dispatch();
        Assert.True(w.IsVisible);
        Assert.Empty(w.GetLogicalDescendants().OfType<TabControl>());   // no tabs: sidebar, preview and Look
        Assert.Contains(w.GetLogicalDescendants().OfType<Border>(), b => Avalonia.Automation.AutomationProperties.GetName(b) == "Sources");
        Assert.Contains(w.GetLogicalDescendants().OfType<Border>(), b => Avalonia.Automation.AutomationProperties.GetName(b) == "Look");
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
        Click(FindButton(w, "Add"));
        Dispatch();
        Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("Stream addresses start with") == true);
        w.Close();
    }

    [AvaloniaFact]
    public void Adding_a_stream_asks_only_for_its_address()
    {
        static string?[] Boxes(Window w) => w.GetLogicalDescendants().OfType<TextBox>().Where(t => t.IsEffectivelyVisible)
            .Select(Avalonia.Automation.AutomationProperties.GetName).ToArray();
        var add = new SourceEditWindow(_app, new CameraDefinition { Kind = CameraKind.Rtsp }, SourceRole.Background, isNew: true);
        add.Show();
        Assert.Equal(new[] { "Address" }, Boxes(add));
        Assert.DoesNotContain(add.GetLogicalDescendants().OfType<CheckBox>(), c => c.IsEffectivelyVisible);
        add.Close();

        var edit = new SourceEditWindow(_app, _app.Settings.Cameras[0], SourceRole.Background, isNew: false);
        edit.Show();
        Assert.Equal(new[] { "Address", "User name", "Password", "Name" }, Boxes(edit));
        edit.Close();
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
        Dispatch();
        var mains = w.GetLogicalDescendants().OfType<RadioButton>().Where(r => r.GroupName == "main")
            .Select(r => Avalonia.Automation.AutomationProperties.GetName(r)!).ToList();
        Assert.Equal("FaceTime HD, main camera", mains[0]);
        Assert.DoesNotContain(mains, n => n.StartsWith("Garden"));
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
        _app.AddSource(new CameraDefinition { Name = "Desk", Kind = CameraKind.Rtsp, Address = "rtsp://192.0.2.3/me" }, SourceRole.Main);
        int saved = _app.Settings.MainCameras.Count;
        var w = new MainWindow(_app);
        w.Show();   // lists this Mac's cameras (whatever this machine has)
        Dispatch();
        Assert.Equal(saved, _app.Settings.MainCameras.Count); // listing saves nothing
        var rows = w.GetLogicalDescendants().OfType<RadioButton>().Where(r => r.GroupName == "main")
            .Select(r => Avalonia.Automation.AutomationProperties.GetName(r)!).ToList();
        Assert.Equal("Desk, main camera", rows[0]);
        // Anything not saved yet is marked new and comes after the saved ones.
        var firstNew = rows.FindIndex(t => t.EndsWith("not added yet"));
        if (firstNew >= 0) Assert.All(rows.Skip(firstNew), t => Assert.EndsWith("not added yet", t));
        w.Close();
    }

    [AvaloniaFact]
    public void Sidebar_says_why_the_background_dropped()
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
    public void Cut_out_switch_sits_in_the_toolbar()
    {
        var w = new MainWindow(_app);
        w.Show();
        var cutOut = w.GetLogicalDescendants().OfType<CheckBox>().First(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Cut me out");
        Assert.DoesNotContain(cutOut.GetLogicalAncestors(), a => a is TabControl);
        Assert.Equal(_app.Settings.BackgroundRemoval, cutOut.IsChecked);
        w.Close();
    }

    [AvaloniaFact]
    public void Hide_me_sits_in_the_toolbar_and_follows_the_shortcut()
    {
        var w = new MainWindow(_app);
        w.Show();
        var hide = w.GetLogicalDescendants().OfType<CheckBox>().First(c => Avalonia.Automation.AutomationProperties.GetName(c) == "Hide me");
        Assert.False(hide.IsChecked);
        hide.IsChecked = true;            // the button
        Assert.True(_app.Hidden);
        _app.ToggleHidden();              // ⌃⌥H or the menu
        Assert.False(hide.IsChecked);
        Assert.False(_app.Away);          // Be right back is its own thing
        w.Close();
    }

    [AvaloniaFact]
    public void Settings_window_has_a_toolbar_of_panes()
    {
        var w = new MainWindow(_app);
        w.Show();
        w.ShowSettings();                                   // ⌘, here or in the menu bar
        Dispatch();
        var set = w.Settings;
        Assert.True(set.IsVisible);
        Assert.False(set.CanMinimize);                      // Apple: a settings window has no minimise or zoom
        Assert.False(set.CanMaximize);
        var panes = set.GetLogicalDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
            .Where(b => b is not CheckBox and not RadioButton && Avalonia.Automation.AutomationProperties.GetControlTypeOverride(b) == Avalonia.Automation.Peers.AutomationControlType.TabItem).ToList();
        Assert.Equal(new[] { "General", "Camera", "Accounts", "Advanced" }, panes.Select(b => Avalonia.Automation.AutomationProperties.GetName(b)));
        Assert.Equal("General", set.Title);                 // the title names the pane
        Click(panes[1]);
        Dispatch();
        Assert.Equal("Camera", set.Title);
        Assert.Equal(new bool?[] { false, true, false, false }, panes.Select(b => b.IsChecked));
        Assert.Equal(new[] { false, true, false, false }, panes.Select(b => b.IsTabStop));
        // The empty room and the cut-out method are set once, so they're in Settings › Camera, not the main window.
        Assert.Contains(set.GetLogicalDescendants().OfType<ListBox>(), l => Avalonia.Automation.AutomationProperties.GetName(l) == "Empty-room pictures");
        panes[1].RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Left });
        panes[0].RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Left });
        Dispatch();
        Assert.Equal("Advanced", set.Title);                // wraps round, as Mac tab groups do
        set.Close();                                        // hides; the last pane comes back next time
        Assert.False(set.IsVisible);
        w.ShowSettings();
        Dispatch();
        Assert.Equal("Advanced", set.Title);
        set.Hide();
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
    public void Look_inspector_opens_at_its_saved_width_with_a_drag_handle()
    {
        _app.Settings.SettingsPanelWidth = 640;
        var w = new MainWindow(_app);
        w.Width = 1400;
        w.Show();
        Dispatch();
        var handle = w.GetLogicalDescendants().OfType<GridSplitter>().Single();
        Assert.Equal("Look inspector width", Avalonia.Automation.AutomationProperties.GetName(handle));
        var grid = (Grid)handle.Parent!;
        Assert.Equal(640, grid.ColumnDefinitions[2].Width.Value);
        Assert.Equal(380, grid.ColumnDefinitions[2].MinWidth);  // never narrower than the controls need
        Assert.Equal(320, grid.ColumnDefinitions[0].MinWidth);  // the preview keeps a usable size
        w.Close();
    }

    [AvaloniaFact]
    public void Nothing_is_cut_off_in_the_narrowest_inspector_or_any_settings_pane()
    {
        _app.Settings.SettingsPanelWidth = AppSettings.MinSettingsPanelWidth;
        var w = new MainWindow(_app) { Width = 1200, Height = 900 };
        w.Show();
        void Check(Window win, string where)
        {
            foreach (var e in win.GetLogicalDescendants().OfType<Expander>()) e.IsExpanded = true;
            Dispatch(); Dispatch();
            foreach (var row in win.GetLogicalDescendants().OfType<WrapPanel>().Where(r => r.IsEffectivelyVisible && r.Bounds.Width > 0))
                foreach (var c in row.Children.Where(c => c.IsVisible))
                    Assert.True(c.Bounds.Right <= row.Bounds.Width + 0.5,
                        $"{where}: {c.GetType().Name} '{(c as TextBlock)?.Text ?? (c as ContentControl)?.Content}' ends at {c.Bounds.Right:0} in a {row.Bounds.Width:0}-wide row");
        }
        Check(w, "Look");
        var set = w.Settings;
        set.Show();
        for (int p = 0; p < 4; p++)
        {
            set.Show(p);
            Dispatch();
            Check(set, set.Title!);
        }
        set.Hide();
        w.Close();
    }

    [AvaloniaFact]
    public void Look_inspector_hides_from_the_toolbar()
    {
        var w = new MainWindow(_app);
        w.Show();
        var toggle = w.GetLogicalDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
            .First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Hide the Look inspector");
        var look = w.GetLogicalDescendants().OfType<Border>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Look");
        toggle.IsChecked = false;
        Dispatch();
        Assert.False(look.IsVisible);
        Assert.Equal("Show the Look inspector", Avalonia.Automation.AutomationProperties.GetName(toggle));
        Assert.False(_app.Settings.LookPanelVisible);
        w.Close();

        // Hidden is remembered: the next window opens without it.
        var again = new MainWindow(_app);
        again.Show();
        Dispatch();
        var look2 = again.GetLogicalDescendants().OfType<Border>().First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Look");
        Assert.False(look2.IsVisible);
        var toggle2 = again.GetLogicalDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
            .First(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Show the Look inspector");
        toggle2.IsChecked = true;
        Dispatch();
        Assert.True(look2.IsVisible);
        Assert.True(_app.Settings.LookPanelVisible);
        again.Close();
    }

    [AvaloniaFact]
    public void Status_line_wraps_and_is_never_cut_off()
    {
        var w = new MainWindow(_app) { Width = 960 };
        w.Show();
        Dispatch();
        var status = w.GetLogicalDescendants().OfType<WrapPanel>().First(g => Avalonia.Automation.AutomationProperties.GetName(g) == "Status");
        var lines = status.Children.OfType<TextBlock>().ToList();
        foreach (var t in lines) t.Text = "Background: A camera with a very long name indeed · connecting…, showing the backup until it's back";
        Dispatch();
        foreach (var t in lines)
        {
            Assert.True(t.Bounds.Right <= status.Bounds.Width + 0.5, $"'{t.Text}' runs to {t.Bounds.Right} in a line {status.Bounds.Width} wide");
            Assert.Equal(Avalonia.Media.TextTrimming.None, t.TextTrimming);
        }
        w.Close();
    }

    [AvaloniaFact]
    public void Add_picker_lists_cameras_found_on_the_network()
    {
        var garden = new LiveBackdrop.Core.Discovery.DiscoveredCamera("Garden camera", "192.0.2.41", "ONVIF", OnvifServiceUrl: "http://192.0.2.41/onvif/device_service", Details: "Reolink");
        var saved = new LiveBackdrop.Core.Discovery.DiscoveredCamera("Driveway", "192.0.2.52", "ONVIF", StreamUrl: "rtsp://192.0.2.52/live");
        var phone = new LiveBackdrop.Core.Discovery.DiscoveredCamera("Desk webcam", "This Mac", "setup", "cam-1", Kind: CameraKind.MacCamera);
        var w = new AddSourceWindow(SourceRole.Background, new Func<CancellationToken, Task<IReadOnlyList<LiveBackdrop.Core.Discovery.DiscoveredCamera>>>[]
            {
                _ => Task.FromResult<IReadOnlyList<LiveBackdrop.Core.Discovery.DiscoveredCamera>>(new[] { phone }),
                _ => Task.FromResult<IReadOnlyList<LiveBackdrop.Core.Discovery.DiscoveredCamera>>(new[] { garden, saved }),
                _ => throw new InvalidOperationException("one search failing doesn't hide the others"),
            },
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "rtsp://192.0.2.52/live" });
        w.Show();
        Dispatch();
        List<string?> Radios() => w.GetLogicalDescendants().OfType<RadioButton>().Select(Avalonia.Automation.AutomationProperties.GetName).ToList();
        Assert.Equal(new[] { "Search for cameras", "Choose it myself" }, Radios()); // asks first
        Click(FindButton(w, "Continue"));
        Dispatch();
        Assert.Equal(new[] { "Desk webcam, found", "Garden camera, found", "Have a Wyze camera?" }, Radios()); // the one already saved isn't offered again
        Assert.False(FindButton(w, "Continue").IsEnabled); // nothing chosen yet
        w.GetLogicalDescendants().OfType<SidebarRow>().ElementAt(1).IsChecked = true;
        Dispatch();
        Assert.True(FindButton(w, "Add Garden camera").IsEnabled);
        // Back, and choosing by kind.
        Click(FindButton(w, "Back"));
        Dispatch();
        w.GetLogicalDescendants().OfType<KindTile>().Last().IsChecked = true;
        Click(FindButton(w, "Continue"));
        Dispatch();
        Assert.Contains("A video or picture", Radios());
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

    [AvaloniaFact]
    public async Task A_page_with_several_cameras_lists_them_to_choose_from()
    {
        var cams = new[]
        {
            new PageCamera("Top of Dipper", "https://player.example.com/embed/dipper", null),
            new PageCamera("Top of Tram", "https://player.example.com/embed/tram", null),
        };
        var w = new SourceEditWindow(_app, new CameraDefinition { Kind = CameraKind.Rtsp }, SourceRole.Background, isNew: true)
        {
            ListPage = (_, _) => Task.FromResult(new PageScan(cams, false)),
        };
        w.Show();
        var address = w.GetLogicalDescendants().OfType<TextBox>().First(t => t.IsVisible && t.Width == 300);
        address.Text = "https://cams.example.org/heavenly/";
        var add = FindButton(w, "Add");
        Click(add);
        await Task.Delay(50);
        Dispatch();
        var rows = w.GetLogicalDescendants().OfType<SidebarRow>().Where(r => r.IsEffectivelyVisible).ToList();
        Assert.Equal(new[] { "Top of Dipper", "Top of Tram" }, rows.Select(Avalonia.Automation.AutomationProperties.GetName));
        Assert.False(add.IsEnabled); // until one is chosen
        Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "This page has 2 live cameras. Choose one.");
        rows[1].IsChecked = true;
        Assert.True(add.IsEnabled);
        Assert.Equal("Add Top of Tram", add.Content);
        // Another address forgets the list.
        address.Text = "https://cams.example.org/other/";
        Dispatch();
        Assert.DoesNotContain(w.GetLogicalDescendants().OfType<SidebarRow>(), r => r.IsEffectivelyVisible);
        Assert.Equal("Add", add.Content);
        w.Close();
    }

    [AvaloniaFact]
    public async Task Cameras_already_added_are_marked_and_not_offered_again()
    {
        _app.Settings.Cameras.Add(new CameraDefinition { Name = "Top of Tram", Kind = CameraKind.Http, Address = "https://player.example.com/embed/tram", Role = SourceRole.Background });
        var cams = new[]
        {
            new PageCamera("Top of Dipper", "https://player.example.com/embed/dipper", null),
            new PageCamera("Top of Tram", "https://player.example.com/embed/tram", null),
        };
        var w = new SourceEditWindow(_app, new CameraDefinition { Kind = CameraKind.Rtsp }, SourceRole.Background, isNew: true)
        {
            ListPage = (_, _) => Task.FromResult(new PageScan(cams, false)),
        };
        w.Show();
        w.GetLogicalDescendants().OfType<TextBox>().First(t => t.IsVisible && t.Width == 300).Text = "https://cams.example.org/heavenly/";
        Click(FindButton(w, "Add"));
        await Task.Delay(50);
        Dispatch();
        var rows = w.GetLogicalDescendants().OfType<SidebarRow>().Where(r => r.IsEffectivelyVisible).ToList();
        Assert.Equal(new[] { "Top of Dipper", "Top of Tram, already added" }, rows.Select(Avalonia.Automation.AutomationProperties.GetName));
        Assert.True(rows[0].IsEnabled);
        Assert.False(rows[1].IsEnabled);
        Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == "This page has 2 live cameras, and you've added 1. Choose another.");
        w.Close();
    }

    [AvaloniaFact]
    public async Task A_site_that_turns_programs_away_says_so()
    {
        var w = new SourceEditWindow(_app, new CameraDefinition { Kind = CameraKind.Rtsp }, SourceRole.Background, isNew: true)
        {
            ListPage = (_, _) => Task.FromResult(new PageScan(Array.Empty<PageCamera>(), true)),
        };
        w.Show();
        w.GetLogicalDescendants().OfType<TextBox>().First(t => t.IsVisible && t.Width == 300).Text = "https://www.resort.example.com/mountain-cams";
        Click(FindButton(w, "Add"));
        await Task.Delay(50);
        Dispatch();
        Assert.Contains(w.GetLogicalDescendants().OfType<TextBlock>(), t => t.Text == PageCameras.RefusedMessage);
        w.Close();
    }

    private static void Dispatch() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();
}
