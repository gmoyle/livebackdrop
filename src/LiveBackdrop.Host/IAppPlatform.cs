using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Output;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Host;

/// <summary>What the Windows and Mac apps do differently, for <see cref="AppController"/>.</summary>
public interface IAppPlatform
{
    /// <summary>Encrypts saved passwords and keys (DPAPI on Windows, the Keychain on the Mac).</summary>
    ISecretProtector Secrets { get; }

    /// <summary>The virtual camera meeting apps see.</summary>
    IVirtualCamera Camera { get; }

    /// <summary>
    /// Adds the OS's own cameras to ffmpeg's sources. <paramref name="ffmpeg"/>
    /// is null when ffmpeg wasn't found.
    /// </summary>
    IFrameSourceFactory Sources(IFrameSourceFactory? ffmpeg);

    /// <summary>
    /// Makes the person-finder for the current settings (before the focus and
    /// stillness wrappers). Throws <see cref="FileNotFoundException"/> when it
    /// needs a model that isn't downloaded.
    /// </summary>
    ISegmenter CreateSegmenter(AppSettings settings, double aspect, ILogger log);

    /// <summary>Whether the person-finder needs the downloaded model (the Mac's built-in one doesn't).</summary>
    bool SegmenterNeedsModel(AppSettings settings);

    /// <summary>The GPU's version of the per-frame effects, or null to do them on the CPU.</summary>
    IGpuEffects? CreateGpuEffects(int width, int height, ILogger log);

    /// <summary>The "Be right back" card: frame-sized BGRA, straight alpha, transparent around the card.</summary>
    Frame RenderAwayCard(int width, int height, string? message);

    /// <summary>A readable name for the app with this process id ("Zoom"), or null.</summary>
    string? DescribeProcess(int processId);

    /// <summary>Where go2rtc is, or null.</summary>
    string? FindGo2Rtc();
}

/// <summary>The virtual camera ("LiveBackdrop Camera") as the OS provides it.</summary>
public interface IVirtualCamera
{
    /// <summary>The camera's name as meeting apps list it.</summary>
    string Name { get; }

    /// <summary>It can't start until it's installed (one approval).</summary>
    bool NeedsInstall { get; }

    /// <summary>What to tell someone whose camera isn't installed.</summary>
    string InstallHint { get; }

    /// <summary>Opens the camera for writing frames. Throws with a readable message.</summary>
    IVirtualCameraOutput Open(int width, int height, int fps);

    /// <summary>Returns null on success, or what went wrong.</summary>
    Task<string?> InstallAsync();
    Task<string?> UninstallAsync();
}
