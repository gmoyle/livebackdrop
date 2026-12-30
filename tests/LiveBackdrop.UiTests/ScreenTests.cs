using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Xunit.Abstractions;

namespace LiveBackdrop.UiTests;

/// <summary>
/// Starts the real app with a fresh, throwaway profile, clicks through the
/// first-run setup and the main window, saves a screenshot of every screen,
/// and checks that nothing is cut off, overlapping or off the screen.
///
/// Runs only when LIVEBACKDROP_UI_APP points at LiveBackdrop.exe (CI does this
/// after publishing). Screenshots go to LIVEBACKDROP_UI_SHOTS.
/// </summary>
public sealed class ScreenTests : IDisposable
{
    private static readonly string? Exe = Environment.GetEnvironmentVariable("LIVEBACKDROP_UI_APP");
    private readonly string _shots = Environment.GetEnvironmentVariable("LIVEBACKDROP_UI_SHOTS") is { Length: > 0 } s ? s : Path.Combine(Path.GetTempPath(), "livebackdrop-shots");
    private readonly string _data = Path.Combine(Path.GetTempPath(), "livebackdrop-ui-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ITestOutputHelper _out;
    private readonly List<string> _problems = new();
    private Application? _app;

    public ScreenTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void Setup_and_main_window_fit_and_respond()
    {
        if (Exe is null) return;
        Directory.CreateDirectory(_shots);
        var psi = new ProcessStartInfo(Exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(Exe)! };
        psi.Environment["LIVEBACKDROP_DATA_DIR"] = _data;
        _app = Application.Launch(psi);
        using var automation = new UIA3Automation();

        // First run: the setup appears.
        var wizard = WaitForWindow(automation, "Set up LiveBackdrop", TimeSpan.FromSeconds(60));
        string[] steps = { "Get ready", "Main camera", "Background", "The empty room", "You're live" };
        for (int i = 0; i < steps.Length; i++)
        {
            // The last page says "Almost set" instead when there's no camera driver (as on a CI machine).
            var alt = i == steps.Length - 1 ? "Almost set" : steps[i];
            Assert.True(WaitUntil(() => wizard.FindFirstDescendant(cf => cf.ByName(steps[i]).Or(cf.ByName(alt)).And(cf.ByControlType(ControlType.Text))) is not null),
                $"Setup step {i + 1} ('{steps[i]}') didn't appear.");
            Thread.Sleep(800); // let the camera list / preview settle
            Check(wizard, $"setup-{i + 1}");
            var next = Button(wizard, i == steps.Length - 1 ? "Finish" : "Next >");
            next.Invoke();
        }

        // Then the main window: the navigation pane, the command bar, the preview and Look.
        var main = WaitForWindow(automation, "LiveBackdrop", TimeSpan.FromSeconds(30));
        Thread.Sleep(800);
        Check(main, "main-window");
        foreach (var name in new[] { "Add a main camera", "Add a background", "Cut me out", "Hide me", "Turn camera on", "Look", "Settings" })
            Assert.True(main.FindFirstDescendant(cf => cf.ByName(name)) is not null, $"No '{name}' in the main window.");

        // Look hides from the command bar, and comes back.
        var look = main.FindFirstDescendant(cf => cf.ByName("Look").And(cf.ByControlType(ControlType.CheckBox).Or(cf.ByControlType(ControlType.Button))));
        Assert.True(look is not null, "No 'Look' toggle.");
        look!.Click();
        Thread.Sleep(500);
        Check(main, "main-look-hidden");
        look.Click();
        Thread.Sleep(500);

        // The Add chooser: offers to search, then tiles for the kinds.
        // Clicked with the mouse: pressing it through UI Automation would wait inside the app until the
        // modal chooser closed, and the app couldn't answer anything else meanwhile.
        var addButton = main.FindFirstDescendant(cf => cf.ByName("Add a background").And(cf.ByControlType(ControlType.Button)));
        Assert.True(addButton is not null, "No 'Add a background' button.");
        addButton!.Click();
        var add = WaitForWindow(automation, "Add a background", TimeSpan.FromSeconds(15), "add-not-shown");
        void Choose(string tile)
        {
            Assert.True(WaitUntil(() => add.FindFirstDescendant(cf => cf.ByName(tile)) is not null), $"The Add chooser has no '{tile}'.");
            add.FindFirstDescendant(cf => cf.ByName(tile))!.Click();
            Button(add, "Continue").Click();
        }
        Choose("Search for cameras");
        Assert.True(WaitUntil(() => add.FindFirstDescendant(cf => cf.ByName("Have a Wyze camera?")) is not null), "The search didn't open.");
        Thread.Sleep(3500); // shows what it's doing, and what it has found so far
        Check(add, "add-search");
        Button(add, "Back").Click();
        Choose("Choose it myself");
        Assert.True(WaitUntil(() => add.FindFirstDescendant(cf => cf.ByName("A video or picture")) is not null), "The Add chooser has no tiles.");
        Check(add, "add-background");
        Button(add, "Cancel").Click();
        Assert.True(WaitUntil(() => _app!.GetAllTopLevelWindows(automation).All(w => w.Title != "Add a background")), "The Add chooser didn't close.");

        // Settings, in its own window: every page fits.
        main.Focus();
        var settingsButton = main.FindFirstDescendant(cf => cf.ByName("Settings").And(cf.ByControlType(ControlType.Button)));
        Assert.True(settingsButton is not null, "No 'Settings' button.");
        settingsButton!.Click();
        var settings = WaitForWindow(automation, "LiveBackdrop settings", TimeSpan.FromSeconds(15), "settings-not-shown");
        foreach (var page in new[] { "General", "Camera", "Accounts", "Advanced" })
        {
            var item = settings.FindFirstDescendant(cf => cf.ByName(page).And(cf.ByControlType(ControlType.RadioButton).Or(cf.ByControlType(ControlType.TabItem))));
            Assert.True(item is not null, $"No '{page}' page in Settings.");
            item!.Click();
            Thread.Sleep(500);
            Assert.True(settings.FindFirstDescendant(cf => cf.ByName(page).And(cf.ByControlType(ControlType.Text))) is not null, $"Settings didn't show the {page} page.");
            Check(settings, "settings-" + page.ToLowerInvariant());
        }
        settings.Close();
        main.Focus();

        // Be right back toggles.
        Button(main, "Be right back").Invoke();
        Assert.True(WaitUntil(() => main.FindFirstDescendant(cf => cf.ByName("I'm back").And(cf.ByControlType(ControlType.Button))) is not null),
            "'Be right back' didn't switch to 'I'm back'.");
        Check(main, "main-away");
        Button(main, "I'm back").Invoke();
        Assert.True(WaitUntil(() => main.FindFirstDescendant(cf => cf.ByName("Be right back").And(cf.ByControlType(ControlType.Button))) is not null));

        // Hide me toggles, and stays apart from Be right back.
        var hide = main.FindFirstDescendant(cf => cf.ByName("Hide me").And(cf.ByControlType(ControlType.CheckBox).Or(cf.ByControlType(ControlType.Button))));
        Assert.True(hide is not null, "No 'Hide me' toggle.");
        hide!.Click();
        Thread.Sleep(500);
        Assert.True(hide.Patterns.Toggle.PatternOrDefault?.ToggleState.Value != FlaUI.Core.Definitions.ToggleState.Off, "'Hide me' didn't switch on.");
        Check(main, "main-hidden");
        hide.Click();
        Thread.Sleep(300);

        Assert.False(_app.HasExited, "The app exited during the test.");
        foreach (var p in _problems) _out.WriteLine(p);
        Assert.True(_problems.Count == 0, "Layout problems:\n" + string.Join("\n", _problems));
    }

    private Window WaitForWindow(UIA3Automation automation, string title, TimeSpan timeout, string? shotIfMissing = null)
    {
        Window? found = null;
        bool ok = WaitUntil(() =>
        {
            if (_app!.HasExited) throw new Xunit.Sdk.XunitException("The app exited. Log: " + Log());
            // A dialog that belongs to a window is listed under that window in UI Automation, so look
            // on the desktop and one level under each of its windows, by title.
            var desktop = automation.GetDesktop();
            found = desktop.FindFirstChild(cf => cf.ByControlType(ControlType.Window).And(cf.ByName(title)))?.AsWindow()
                ?? desktop.FindAllChildren(cf => cf.ByControlType(ControlType.Window))
                    .Select(w => w.FindFirstChild(cf => cf.ByControlType(ControlType.Window).And(cf.ByName(title))))
                    .FirstOrDefault(w => w is not null)?.AsWindow();
            return found is not null;
        }, timeout);
        if (!ok && shotIfMissing is not null)
        {
            // What was on the screen instead, and which windows the app had.
            try { Capture.Screen().ToFile(Path.Combine(_shots, shotIfMissing + ".png")); } catch { }
        }
        string seen = "";
        if (!ok)
            try { seen = string.Join(", ", automation.GetDesktop().FindAllChildren(cf => cf.ByControlType(ControlType.Window)).Select(w => $"'{w.Name}'")); } catch (Exception ex) { seen = ex.Message; }
        Assert.True(ok, $"Window '{title}' didn't appear. Windows on screen: {seen}. Log: {Log()}");
        found!.Focus();
        return found;
    }

    private static Button Button(Window w, string name)
    {
        AutomationElement? b = null;
        Assert.True(WaitUntil(() => (b = w.FindFirstDescendant(cf => cf.ByName(name).And(cf.ByControlType(ControlType.Button)))) is { IsEnabled: true }),
            $"No enabled '{name}' button.");
        return b!.AsButton();
    }

    /// <summary>Screenshot, then the layout checks; problems are collected so every screen gets its picture.</summary>
    private void Check(Window window, string name)
    {
        try { Capture.Element(window).ToFile(Path.Combine(_shots, name + ".png")); }
        catch (Exception ex) { _out.WriteLine($"{name}: screenshot failed: {ex.Message}"); }
        foreach (var p in Layout.Problems(window, WorkArea()))
            _problems.Add($"{name}: {p}");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SystemParametersInfo(uint action, uint param, ref Rect rect, uint winIni);
    private struct Rect { public int Left, Top, Right, Bottom; }

    private static System.Drawing.Rectangle WorkArea()
    {
        var r = new Rect();
        SystemParametersInfo(0x0030 /* SPI_GETWORKAREA */, 0, ref r, 0);
        return System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
    }

    private string Log()
    {
        try
        {
            var dir = Path.Combine(_data, "logs");
            var f = Directory.Exists(dir) ? Directory.GetFiles(dir).OrderBy(File.GetLastWriteTimeUtc).LastOrDefault() : null;
            if (f is null) return "(none)";
            using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var text = new StreamReader(s).ReadToEnd();
            return text.Length > 4000 ? text[^4000..] : text;
        }
        catch (Exception ex) { return "(unreadable: " + ex.Message + ")"; }
    }

    private static bool WaitUntil(Func<bool> condition, TimeSpan? timeout = null)
    {
        var end = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < end)
        {
            try { if (condition()) return true; }
            catch (Xunit.Sdk.XunitException) { throw; }
            catch { /* the UI is changing under us */ }
            Thread.Sleep(200);
        }
        return false;
    }

    public void Dispose()
    {
        try { if (_app is { HasExited: false }) { _app.Kill(); } } catch { }
        _app?.Dispose();
        for (int i = 0; i < 10; i++)
        {
            try { if (Directory.Exists(_data)) Directory.Delete(_data, true); break; }
            catch { Thread.Sleep(300); }
        }
    }
}
