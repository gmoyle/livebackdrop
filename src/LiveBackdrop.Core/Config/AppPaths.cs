namespace LiveBackdrop.Core.Config;

/// <summary>
/// Where LiveBackdrop keeps its files. Normally %AppData%\LiveBackdrop (settings)
/// and %LocalAppData%\LiveBackdrop (logs, models, pictures, recordings).
/// Setting LIVEBACKDROP_DATA_DIR puts everything in that one folder instead,
/// so automated tests run against a fresh, throwaway profile.
/// </summary>
public static class AppPaths
{
    public const string OverrideVariable = "LIVEBACKDROP_DATA_DIR";

    public static string? Override
    {
        get
        {
            var v = Environment.GetEnvironmentVariable(OverrideVariable);
            return string.IsNullOrWhiteSpace(v) ? null : Path.GetFullPath(v);
        }
    }

    /// <summary>Settings.</summary>
    public static string Roaming => Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LiveBackdrop");

    /// <summary>Logs, models, empty-room pictures, daylight recordings.</summary>
    public static string Local => Override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiveBackdrop");

    public static string LocalSub(string name) => Path.Combine(Local, name);
}
