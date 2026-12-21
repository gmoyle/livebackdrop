using System.Security.Cryptography;
using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Core.Segmentation;

/// <summary>
/// Locates and, on first run, downloads the segmentation model. The download
/// is pinned by SHA-256, so a tampered or truncated file is never loaded.
/// </summary>
public static class ModelStore
{
    public const string FileName = "rvm_mobilenetv3_fp32.onnx";
    public const string DownloadUrl = "https://github.com/PeterL1n/RobustVideoMatting/releases/download/v1.0.0/rvm_mobilenetv3_fp32.onnx";
    public const string Sha256 = "88d4531297118f595bf2fd60f6f566aec2e559393802d1f436c380f0cbbd2828";
    public const long ApproximateBytes = 14_975_696;

    public static string UserModelDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiveBackdrop", "models");

    /// <summary>Explicit path, then a copy shipped next to the app, then the per-user download location.</summary>
    public static string? Find(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath)) return File.Exists(explicitPath) ? explicitPath : null;
        foreach (var p in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "models", FileName),
                     Path.Combine(UserModelDirectory, FileName),
                 })
            if (File.Exists(p)) return p;
        return null;
    }

    public static async Task<string> DownloadAsync(HttpClient http, IProgress<double>? progress = null, ILogger? log = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(UserModelDirectory);
        var target = Path.Combine(UserModelDirectory, FileName);
        var tmp = target + ".download";

        log?.Info($"Downloading segmentation model from {DownloadUrl}");
        using (var resp = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? ApproximateBytes;
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = File.Create(tmp);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                done += n;
                progress?.Report(Math.Min(1.0, done / (double)total));
            }
        }

        var hash = await ComputeSha256Async(tmp, ct).ConfigureAwait(false);
        if (!hash.Equals(Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(tmp);
            throw new InvalidDataException($"Downloaded model failed its integrity check (SHA-256 {hash}).");
        }
        File.Move(tmp, target, overwrite: true);
        log?.Info($"Model saved to {target}");
        return target;
    }

    public static async Task<string> ComputeSha256Async(string path, CancellationToken ct = default)
    {
        await using var f = File.OpenRead(path);
        var bytes = await SHA256.HashDataAsync(f, ct).ConfigureAwait(false);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
