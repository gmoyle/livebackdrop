using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Segmentation;
using LiveBackdrop.Core.Sources;
using LiveBackdrop.Core.Wyze;
using LiveBackdrop.Host;
using LiveBackdrop.Mac.Native;

namespace LiveBackdrop.Mac.Platform;

/// <summary>The Mac's side of <see cref="IAppPlatform"/>.</summary>
public sealed class MacPlatform : IAppPlatform
{
    public ISecretProtector Secrets { get; } =
        MacNative.Available ? new KeychainSecretProtector() : PlainTextSecretProtector.Instance;

    public IVirtualCamera Camera { get; } = new MacVirtualCamera();

    public IFrameSourceFactory Sources(IFrameSourceFactory? ffmpeg) => new MacFrameSourceFactory(ffmpeg);

    /// <summary>macOS's own person finder needs nothing downloaded.</summary>
    public static bool UsesVision(AppSettings s) => s.PersonFinder == PersonFinder.BuiltIn && MacNative.Available;

    public bool SegmenterNeedsModel(AppSettings settings) => !UsesVision(settings);

    public ISegmenter CreateSegmenter(AppSettings s, double aspect, ILogger log)
    {
        if (UsesVision(s)) return new VisionSegmenter(s.BuiltInQuality, s.SegmentationWidth, aspect, log);
        var model = ModelStore.Find(s.ModelPath) ?? throw new FileNotFoundException("The background-removal model hasn't been downloaded yet.");
        return new RvmSegmenter(model, s.SegmentationWidth, aspect, s.UseGpu, log,
            preparedDirectory: Path.Combine(ModelStore.UserModelDirectory, "coreml"));
    }

    // The CPU effects are quick on Apple Silicon, and the frame is copied only within shared memory.
    public IGpuEffects? CreateGpuEffects(int width, int height, ILogger log) => null;

    public Frame RenderAwayCard(int width, int height, string? message) => AwayCardRenderer.Render(width, height, message);

    // Camera extensions don't say which app is reading.
    public string? DescribeProcess(int processId) => null;

    public string? FindGo2Rtc() => Go2RtcHost.Find();
}
