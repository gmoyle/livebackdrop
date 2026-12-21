using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Updates;
using LiveBackdrop.Host;

namespace LiveBackdrop.Mac.Platform;

/// <summary>
/// Looks for a newer release once a day. On the Mac it opens the release page
/// rather than replacing itself: a notarised app in /Applications is replaced
/// by dragging the new one over it, which keeps macOS's approval of the camera.
/// </summary>
public sealed class MacUpdater
{
    private readonly AppController _app;
    private bool _checking;

    public MacUpdater(AppController app) => _app = app;

    public static MacUpdater Shared { get; set; } = null!;

    public static Version Current => typeof(MacUpdater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

    public UpdateInfo? Available { get; private set; }
    public string? LastError { get; private set; }
    public event Action? Changed;

    /// <summary>Checks if it's on and a day has passed (or <paramref name="force"/>). Never throws.</summary>
    public async Task<UpdateInfo?> CheckAsync(bool force = false)
    {
        var s = _app.Settings;
        if (_checking) return Available;
        if (!force && (!s.CheckForUpdates || s.LastUpdateCheckUtc is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(24))) return Available;
        _checking = true;
        try
        {
            Available = await new UpdateChecker(AppController.Http, Current, _app.Log).CheckAsync();
            LastError = null;
            s.LastUpdateCheckUtc = DateTime.UtcNow;
            _app.SaveNow();
            if (Available is not null) _app.Log.Info($"Update available: {Available.Tag}");
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            _app.Log.Warn("Update check failed: " + ex.Message);
        }
        finally { _checking = false; }
        Changed?.Invoke();
        return Available;
    }

    /// <summary>Whether to bring it up unasked: only once per version.</summary>
    public bool ShouldOffer => Available is { } u && u.Version.ToString(3) != _app.Settings.OfferedUpdateVersion;

    public void MarkOffered()
    {
        if (Available is null) return;
        _app.Settings.OfferedUpdateVersion = Available.Version.ToString(3);
        _app.SaveNow();
    }

    public void OpenDownloadPage()
    {
        var url = Available?.PageUrl ?? $"https://github.com/{UpdateChecker.Repository}/releases/latest";
        try { System.Diagnostics.Process.Start("open", url); } catch (Exception ex) { _app.Log.Warn("Couldn't open the release page: " + ex.Message); }
    }
}
