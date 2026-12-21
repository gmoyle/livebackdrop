using System.Runtime.Versioning;
using LiveBackdrop.App.UI;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Output;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Core.Wyze;
using LiveBackdrop.Host;

namespace LiveBackdrop.App.Platform;

/// <summary>Windows' side of <see cref="IAppPlatform"/>.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class WindowsPlatform : IAppPlatform
{
    public ISecretProtector Secrets { get; } = new DpapiSecretProtector();
    public IVirtualCamera Camera { get; } = new WindowsVirtualCamera();

    public IFrameSourceFactory Sources(IFrameSourceFactory? ffmpeg) => new AppFrameSourceFactory(ffmpeg);

    public bool SegmenterNeedsModel(AppSettings settings) => true;

    public ISegmenter CreateSegmenter(AppSettings s, double aspect, ILogger log)
    {
        var model = ModelStore.Find(s.ModelPath) ?? throw new FileNotFoundException("The background-removal model hasn't been downloaded yet.");
        if (s.PreferNpu) NpuProviders.RegisterInstalled(log);
        return new RvmSegmenter(model, s.SegmentationWidth, aspect, s.UseGpu, log, preferNpu: s.PreferNpu);
    }

    public IGpuEffects? CreateGpuEffects(int width, int height, ILogger log) => GpuCompositor.TryCreate(width, height, log);

    public Frame RenderAwayCard(int width, int height, string? message) => AwayCard.Render(width, height, message);

    public string? FindGo2Rtc() => Go2RtcHost.Find();

    public string? DescribeProcess(int pid)
    {
        if (pid <= 0) return null;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            try
            {
                var desc = p.MainModule?.FileVersionInfo.FileDescription;
                if (!string.IsNullOrWhiteSpace(desc)) return desc.Trim();
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            return p.ProcessName;
        }
        catch (ArgumentException) { return null; } // already exited
    }
}

/// <summary>Our DirectShow camera, or OBS's when only that is installed (same protocol).</summary>
public sealed class WindowsVirtualCamera : IVirtualCamera
{
    public string Name =>
        VirtualCameraDriver.IsInstalled() || !VirtualCameraDriver.IsObsInstalled() ? "LiveBackdrop Camera" : "OBS Virtual Camera";

    public bool NeedsInstall => !VirtualCameraDriver.IsInstalled() && !VirtualCameraDriver.IsObsInstalled();

    public string InstallHint =>
        "The LiveBackdrop Camera driver isn't installed yet. Click \"Install camera\" (one-time, needs administrator approval).";

    public IVirtualCameraOutput Open(int width, int height, int fps)
    {
        bool ours = VirtualCameraDriver.IsInstalled();
        return new SharedMemoryCameraSink(
            ours ? FrameQueueLayout.LiveBackdropMappingName : FrameQueueLayout.ObsMappingName,
            ours ? "LiveBackdrop Camera" : "OBS Virtual Camera",
            width, height, fps);
    }

    public Task<string?> InstallAsync() => VirtualCameraDriver.RunElevatedAsync(install: true);
    public Task<string?> UninstallAsync() => VirtualCameraDriver.RunElevatedAsync(install: false);
}
