using LiveBackdrop.App.UI;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.App;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        using var single = new Mutex(true, @"Local\LiveBackdrop.SingleInstance", out bool first);
        if (!first)
        {
            MessageBox.Show("LiveBackdrop is already running — look for its icon in the system tray.", "LiveBackdrop", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();

        var dir = SettingsStore.DefaultDirectory;
        var log = new FileLogger(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiveBackdrop", "logs"));
        log.Info($"LiveBackdrop {Application.ProductVersion} starting");

        Application.ThreadException += (_, e) => Report(log, e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => log.Error("Unhandled: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { log.Error("Unobserved task: " + e.Exception); e.SetObserved(); };

        var store = new SettingsStore(Path.Combine(dir, "settings.json"), log);
        var settings = store.Load();
        bool minimized = settings.StartMinimized || args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);

        // WinForms installs its SynchronizationContext with the first control;
        // create it now so AppController captures the UI context.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var app = new AppController(store, settings, log);
        Application.Run(new TrayAppContext(app, minimized));
        log.Info("LiveBackdrop exited");
    }

    private static void Report(ILogger log, Exception ex)
    {
        log.Error("UI exception: " + ex);
        MessageBox.Show(ex.Message, "LiveBackdrop — unexpected error", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }
}
