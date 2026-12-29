using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace LiveBackdrop.Core.Sources;

/// <summary>
/// Finds a camera's video when all we were given is the address of its web page, which is what
/// people copy from the browser (http://192.168.1.50 rather than http://192.168.1.50:81/stream).
/// Used only after ffmpeg has said an address isn't video, so streams that work never pay for it.
/// Only ever asks the camera itself: addresses on other hosts are ignored.
/// </summary>
public static partial class StreamFinder
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly TimeSpan Overall = TimeSpan.FromSeconds(8), PerAddress = TimeSpan.FromSeconds(3);
    private const int MaxPageBytes = 512 * 1024, MaxFromPage = 12;

    /// <summary>Where common cameras and camera software put their video, tried when the page doesn't say.</summary>
    private static readonly string[] WellKnown =
    {
        ":81/stream",               // ESP32 cameras
        "/stream", "/video", "/video_feed", "/mjpeg", "/video.mjpg", "/stream.mjpg",
        "/?action=stream",          // mjpg-streamer, OctoPrint
        "/webcam/?action=stream",
        "/mjpg/video.mjpg",         // Axis
        "/axis-cgi/mjpg/video.cgi",
    };

    /// <summary>The video behind the web page at <paramref name="address"/>, or null when it isn't a page or none is found. Never throws for that.</summary>
    public static async Task<string?> FindAsync(string address, CancellationToken ct)
    {
        if (!IsWeb(address, out var page)) return null;
        try
        {
            using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            overall.CancelAfter(Overall);
            var html = await ReadPageAsync(page, overall.Token).ConfigureAwait(false);
            if (html is null) return null;
            var fromPage = Candidates(html, page);
            return await FirstVideoAsync(fromPage, overall.Token).ConfigureAwait(false)
                   ?? await FirstVideoAsync(Common(page).Except(fromPage).ToList(), overall.Token).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null; // the caller still has ffmpeg's own reason
        }
    }

    /// <summary>Addresses on the same host that the page mentions and that could be video, likeliest first.</summary>
    public static IReadOnlyList<Uri> Candidates(string html, Uri page)
    {
        var found = new List<(Uri Address, int Score)>();
        void Add(string text, int score)
        {
            text = System.Net.WebUtility.HtmlDecode(text).Trim();
            if (text.Length == 0 || text.StartsWith('#') || !Uri.TryCreate(page, text, out var u)) return;
            if (!SameHost(u, page) || u.GetLeftPart(UriPartial.Query) == page.GetLeftPart(UriPartial.Query)) return;
            if (NotVideo().IsMatch(u.AbsolutePath)) return;
            if (VideoWord().IsMatch(u.PathAndQuery)) score += 2;
            found.Add((WithSignIn(u, page), score));
        }

        // Scripts often put the address together: 'http://' + location.hostname + ':81/stream'
        foreach (Match m in PortAndPath().Matches(html))
            if (int.TryParse(m.Groups[1].Value, out int port) && port is > 0 and <= 65535)
                Add(new UriBuilder(page) { Port = port, Path = "/", Query = "" }.Uri.GetLeftPart(UriPartial.Authority) + m.Groups[2].Value, 3);
        foreach (Match m in MediaSource().Matches(html)) Add(m.Groups[2].Value, 2);
        foreach (Match m in Quoted().Matches(html))
            if (VideoWord().IsMatch(m.Groups[2].Value)) Add(m.Groups[2].Value, 0);

        return found.GroupBy(f => f.Address).Select(g => (g.Key, Score: g.Max(f => f.Score)))
            .OrderByDescending(f => f.Score).Take(MaxFromPage).Select(f => f.Key).ToList();
    }

    /// <summary>Whether a reply with this Content-Type is moving pictures (a still JPEG isn't).</summary>
    public static bool IsVideo(string? mediaType) => mediaType?.ToLowerInvariant() switch
    {
        null => false,
        "multipart/x-mixed-replace" or "application/vnd.apple.mpegurl" or "application/x-mpegurl" or "audio/mpegurl" or "audio/x-mpegurl" => true,
        var t => t.StartsWith("video/", StringComparison.Ordinal),
    };

    private static IEnumerable<Uri> Common(Uri page) => WellKnown.Select(w =>
    {
        int port = page.Port;
        if (PortAndPath().Match($"'{w}'") is { Success: true } m) (port, w) = (int.Parse(m.Groups[1].Value), m.Groups[2].Value);
        var root = new UriBuilder(page.Scheme, page.Host, port).Uri;
        return WithSignIn(new Uri(root, w), page);
    });

    /// <summary>The first (in order) that answers with video. A few at a time: small cameras handle few connections.</summary>
    private static async Task<string?> FirstVideoAsync(IReadOnlyList<Uri> addresses, CancellationToken ct)
    {
        foreach (var few in addresses.Chunk(3))
        {
            var isVideo = await Task.WhenAll(few.Select(a => AnswersWithVideoAsync(a, ct))).ConfigureAwait(false);
            int i = Array.IndexOf(isVideo, true);
            if (i >= 0) return few[i].AbsoluteUri;
        }
        return null;
    }

    private static async Task<bool> AnswersWithVideoAsync(Uri address, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(PerAddress);
        try
        {
            // Only the headers: disposing the reply hangs up, so the stream is free for ffmpeg.
            using var reply = await GetAsync(address, timeout.Token).ConfigureAwait(false);
            return reply.IsSuccessStatusCode && IsVideo(reply.Content.Headers.ContentType?.MediaType);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private static async Task<string?> ReadPageAsync(Uri page, CancellationToken ct)
    {
        using var reply = await GetAsync(page, ct).ConfigureAwait(false);
        if (!reply.IsSuccessStatusCode || reply.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml")) return null;
        await using var body = await reply.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using Stream text = reply.Content.Headers.ContentEncoding.Contains("gzip") // the stock ESP32 page always is
            ? new System.IO.Compression.GZipStream(body, System.IO.Compression.CompressionMode.Decompress) : body;
        var buffer = new byte[MaxPageBytes];
        int length = await text.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(buffer, 0, length);
    }

    private static Task<HttpResponseMessage> GetAsync(Uri address, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        if (!string.IsNullOrEmpty(address.UserInfo)) // HttpClient ignores a sign-in in the address
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(address.UserInfo))));
        return Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static bool IsWeb(string address, out Uri uri) =>
        Uri.TryCreate(address, UriKind.Absolute, out uri!) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    // Never from https to http, which would send the sign-in in the clear.
    private static bool SameHost(Uri a, Uri page) =>
        string.Equals(a.Host, page.Host, StringComparison.OrdinalIgnoreCase)
        && (a.Scheme == page.Scheme || (a.Scheme == Uri.UriSchemeHttps && page.Scheme == Uri.UriSchemeHttp));

    private static Uri WithSignIn(Uri address, Uri page)
    {
        if (string.IsNullOrEmpty(page.UserInfo) || !string.IsNullOrEmpty(address.UserInfo)) return address;
        var parts = page.UserInfo.Split(':', 2);
        return new UriBuilder(address) { UserName = parts[0], Password = parts.Length > 1 ? parts[1] : "" }.Uri;
    }

    /// <summary>A quoted string that starts, or continues after a host name, with a port and a path.</summary>
    [GeneratedRegex(@"[""'`}]:(\d{2,5})(/[^""'`\s<>\\$]*)")]
    private static partial Regex PortAndPath();

    [GeneratedRegex(@"<(?:img|video|source|iframe|embed)\b[^>]*?\ssrc\s*=\s*([""'])(.*?)\1", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex MediaSource();

    [GeneratedRegex(@"([""'`])((?:https?://|/)[^""'`\s<>\\$]{1,300})\1", RegexOptions.IgnoreCase)]
    private static partial Regex Quoted();

    [GeneratedRegex(@"stream|mjpe?g|video|live|\.m3u8|webcam", RegexOptions.IgnoreCase)]
    private static partial Regex VideoWord();

    [GeneratedRegex(@"\.(?:js|css|png|jpe?g|gif|svg|ico|webp|woff2?|json|html?)$", RegexOptions.IgnoreCase)]
    private static partial Regex NotVideo();
}
