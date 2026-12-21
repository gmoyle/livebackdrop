using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Sources;

/// <summary>Decodes a still image (PNG, JPEG, …) to a frame at the given size, using ffmpeg.</summary>
public static class FfmpegImageLoader
{
    public static async Task<Frame> LoadAsync(string ffmpegPath, string imagePath, int width, int height, CancellationToken ct = default)
    {
        if (!File.Exists(imagePath)) throw new FileNotFoundException("Fallback image not found.", imagePath);
        Frame? result = null;
        using var src = new FfmpegFrameSource(ffmpegPath, FfmpegArguments.ForSingleImage(imagePath, width, height), width, height, imagePath);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        await src.RunAsync(f => result ??= f.Clone(), timeout.Token).ConfigureAwait(false);
        return result ?? throw new FrameSourceException($"Could not decode image '{imagePath}'.");
    }
}
