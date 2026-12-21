using LiveBackdrop.App.UI;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Host;

namespace LiveBackdrop.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // The downloaded copy of a new version, asked to install itself over this one.
        if (args.Length >= 3 && args[0] == "--apply-update" && int.TryParse(args[2], out int oldPid))
        {
            ApplicationConfiguration.Initialize();
            var ulog = new FileLogger(AppPaths.LocalSub("logs"));
            ulog.Info($"Installing LiveBackdrop {Application.ProductVersion} into {args[1]}");
            LiveBackdrop.App.Platform.Updater.ApplyAndRestart(args[1], oldPid, ulog);
            return;
        }

        using var single = new Mutex(true, @"Local\LiveBackdrop.SingleInstance" + InstanceSuffix(), out bool first);
        if (!first)
        {
            MessageBox.Show("LiveBackdrop is already running — look for its icon in the system tray.", "LiveBackdrop", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();

        var dir = SettingsStore.DefaultDirectory;
        var log = new FileLogger(AppPaths.LocalSub("logs"));
        log.Info($"LiveBackdrop {Application.ProductVersion} starting");
        LiveBackdrop.App.Platform.Updater.CleanUpAfterUpdate(log);

        Application.ThreadException += (_, e) => Report(log, e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Error("Unhandled: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { log.Error("Unobserved task: " + e.Exception); e.SetObserved(); };

        var store = new SettingsStore(Path.Combine(dir, "settings.json"), log);
        var settings = store.Load();
        bool minimized = settings.StartMinimized || args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);

        // WinForms installs its SynchronizationContext with the first control;
        // create it now so AppController captures the UI context.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var app = new AppController(new LiveBackdrop.App.Platform.WindowsPlatform(), store, settings, log);
        LiveBackdrop.App.Platform.Updater.Shared = new LiveBackdrop.App.Platform.Updater(app);
        Application.Run(new TrayAppContext(app, minimized, args.Contains("--updated", StringComparer.OrdinalIgnoreCase)));
        log.Info("LiveBackdrop exited");
    }

    /// <summary>A test profile (LIVEBACKDROP_DATA_DIR) runs alongside your own copy.</summary>
    private static string InstanceSuffix() =>
        AppPaths.Override is { } dir ? "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dir.ToLowerInvariant())))[..16] : "";

    private static void Report(ILogger log, Exception ex)
    {
        log.Error("UI exception: " + ex);
        MessageBox.Show(ex.Message, "LiveBackdrop — unexpected error", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
