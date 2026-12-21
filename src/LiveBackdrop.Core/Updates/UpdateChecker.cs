using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Core.Updates;

/// <summary>A published release newer than this copy.</summary>
public sealed record UpdateInfo(Version Version, string Tag, string PageUrl, string ZipUrl, string? Sha256Url, string Notes);

/// <summary>
/// Finds, downloads and verifies new versions from the project's GitHub
/// Releases. It sends nothing but an anonymous request for the latest release
/// (User-Agent "LiveBackdrop/&lt;version&gt;"); pre-releases are never offered.
/// </summary>
public sealed class UpdateChecker
{
    public const string Repository = "gmoyle/livebackdrop";
    private readonly HttpClient _http;
    private readonly Version _current;
    private readonly ILogger _log;

    /// <summary>The end of this platform's download's name.</summary>
    public static string AssetSuffix => OperatingSystem.IsMacOS() ? "-osx-arm64.zip" : "-win-x64.zip";

    public UpdateChecker(HttpClient http, Version current, ILogger? log = null)
    {
        _http = http;
        _current = current;
        _log = log ?? NullLogger.Instance;
    }

    /// <summary>The newer release, or null if this copy is up to date (or there's nothing usable).</summary>
    public async Task<UpdateInfo?> CheckAsync(CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("LiveBackdrop", _current.ToString(3)));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // no release yet
        res.EnsureSuccessStatusCode();
        var json = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var info = Parse(json);
        if (info is null) { _log.Warn($"The latest release has no *{AssetSuffix} download."); return null; }
        return info.Version > _current ? info : null;
    }

    /// <summary>Reads GitHub's "latest release" answer. Null if it isn't a usable release.</summary>
    public static UpdateInfo? Parse(string json) => Parse(json, AssetSuffix);

    public static UpdateInfo? Parse(string json, string assetSuffix)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!TryParseVersion(tag, out var version)) return null;
        string? zip = null, sha = null;
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            var url = a.GetProperty("browser_download_url").GetString();
            if (name.EndsWith(assetSuffix, StringComparison.OrdinalIgnoreCase)) zip = url;
            else if (name.EndsWith(assetSuffix + ".sha256", StringComparison.OrdinalIgnoreCase)) sha = url;
        }
        if (zip is null) return null;
        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        return new UpdateInfo(version, tag, page, zip, sha, notes);
    }

    /// <summary>"v1.2.3" or "1.2.3"; suffixes like "-beta.1" aren't releases we offer.</summary>
    public static bool TryParseVersion(string text, out Version version)
    {
        version = new Version(0, 0);
        text = text.Trim().TrimStart('v', 'V');
        if (text.Contains('-') || text.Contains('+')) return false;
        if (!Version.TryParse(text, out var v)) return false;
        version = new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        return true;
    }

    /// <summary>
    /// Downloads the zip, checks it against the published SHA-256 (refusing it
    /// if there is no checksum or it doesn't match) and unpacks it into
    /// <paramref name="stagingRoot"/>\&lt;version&gt;. Returns the folder holding LiveBackdrop.exe.
    /// </summary>
    public async Task<string> DownloadAsync(UpdateInfo update, string stagingRoot, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (update.Sha256Url is null) throw new InvalidDataException("The release has no checksum, so it can't be verified.");
        Directory.CreateDirectory(stagingRoot);
        var expected = ParseSha256(await GetStringAsync(update.Sha256Url, ct).ConfigureAwait(false));
        var zipPath = Path.Combine(stagingRoot, $"LiveBackdrop-{update.Tag}.zip");
        await DownloadFileAsync(update.ZipUrl, zipPath, progress, ct).ConfigureAwait(false);
        var actual = await HashAsync(zipPath, ct).ConfigureAwait(false);
        if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(zipPath);
            throw new InvalidDataException($"The download doesn't match its published checksum (expected {expected}, got {actual}).");
        }
        _log.Info($"Update {update.Tag} downloaded and verified ({actual}).");
        var target = Path.Combine(stagingRoot, update.Version.ToString(3));
        if (Directory.Exists(target)) Directory.Delete(target, true);
        ZipFile.ExtractToDirectory(zipPath, target);
        File.Delete(zipPath);
        var exe = Directory.GetFiles(target, "LiveBackdrop.exe", SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new InvalidDataException("The download doesn't contain LiveBackdrop.exe.");
        return Path.GetDirectoryName(exe)!;
    }

    /// <summary>The first 64-hex-digit word of a ".sha256" file ("hash  name").</summary>
    public static string ParseSha256(string text)
    {
        var word = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        if (word.Length != 64 || !word.All(Uri.IsHexDigit)) throw new InvalidDataException("The published checksum isn't a SHA-256.");
        return word.ToLowerInvariant();
    }

    public static async Task<string> HashAsync(string path, CancellationToken ct = default)
    {
        await using var s = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(s, ct).ConfigureAwait(false)).ToLowerInvariant();
    }

    private async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("LiveBackdrop", _current.ToString(3)));
        using var res = await _http.SendAsync(req, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private async Task DownloadFileAsync(string url, string path, IProgress<double>? progress, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("LiveBackdrop", _current.ToString(3)));
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        res.EnsureSuccessStatusCode();
        long? total = res.Content.Headers.ContentLength;
        await using var src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = File.Create(path);
        var buf = new byte[81920];
        long done = 0;
        int n;
        while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            done += n;
            if (total > 0) progress?.Report(done / (double)total.Value);
        }
    }
}
