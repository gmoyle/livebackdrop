using Avalonia;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Mac.Native;
using LiveBackdrop.Mac.Platform;

namespace LiveBackdrop.Mac;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var log = new FileLogger(AppPaths.LocalSub("logs"));

        // One copy at a time: a second launch just leaves the first running.
        using var instance = SingleInstance.TryAcquire(Path.Combine(AppPaths.LocalSub("run"), "instance.lock"));
        if (instance is null)
        {
            log.Info("LiveBackdrop is already running; this copy exits.");
            return 0;
        }

        log.Info($"LiveBackdrop {MacUpdater.Current.ToString(3)} starting on {System.Runtime.InteropServices.RuntimeInformation.OSDescription}"
                 + (MacNative.Available ? "" : " (native layer missing: running without Mac features)"));
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Error("Unhandled: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { log.Error("Unobserved task: " + e.Exception); e.SetObserved(); };

        var store = new SettingsStore(Path.Combine(SettingsStore.DefaultDirectory, "settings.json"), log);
        var settings = store.Load();
        // LiveBackdrop Camera offers one size; render at exactly that.
        settings.OutputWidth = MacVirtualCamera.Width;
        settings.OutputHeight = MacVirtualCamera.Height;

        App.Store = store;
        App.StartSettings = settings;
        App.Log = log;
        App.StartMinimized = settings.StartMinimized || args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
        Displays.WaitUntilAwake(log);
        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            log.Error("Fatal: " + ex);
            throw;
        }
    }

    // Also used by the Avalonia previewer and the headless UI tests.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new MacOSPlatformOptions { ShowInDock = false })
        .LogToTrace();
}

/// <summary>An exclusive lock on a file, held for the life of the process.</summary>
internal static class SingleInstance
{
    public static FileStream? TryAcquire(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
    }
}
