using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LiveBackdrop.Core.Sources;

/// <summary>
/// Finds a camera's video when all we were given is the address of its web page, which is what
/// people copy from the browser (http://192.168.1.50 rather than http://192.168.1.50:81/stream).
/// Used only after ffmpeg has said an address isn't video, so streams that work never pay for it.
/// A camera at home, or one with a sign-in, is only ever asked itself: addresses on other hosts are
/// ignored. A public web page may keep its video elsewhere (a webcam host's player), so there the
/// player is followed to the playlist it names; see <see cref="FindPlaylistAsync"/>. There only live video
/// counts: a page's decoration is often a video too.
/// </summary>
public static partial class StreamFinder
{
    private static readonly TimeSpan Overall = TimeSpan.FromSeconds(8), PerAddress = TimeSpan.FromSeconds(3);
    private const int MaxPageBytes = 512 * 1024, MaxFromPage = 12, MaxPlayerFiles = 6, MaxPlaylists = 6;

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

    /// <summary>
    /// The video behind the web page at <paramref name="address"/> (or, when there's nothing at that
    /// path, behind the camera's front page). Null when it isn't a page or none is found; never throws
    /// for that. When the only likely places want a sign-in, one of those: opening it says so.
    /// </summary>
    /// <param name="openOnly">Leave out places that only ask for a sign-in, which any device might do.</param>
    /// <param name="handler">For tests: answers instead of the network.</param>
    public static async Task<string?> FindAsync(string address, CancellationToken ct, HttpMessageHandler? handler = null, bool openOnly = false)
    {
        if (!IsWeb(address, out var page)) return null;
        Uri? locked = null;
        using var http = handler is null ? Client(page) : new HttpClient(handler, disposeHandler: false);
        http.DefaultRequestHeaders.Add("User-Agent", WebAgent.Name);
        try
        {
            using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            overall.CancelAfter(Overall);
            var (html, missing) = await ReadPageAsync(http, page, overall.Token).ConfigureAwait(false);
            if (missing && page.PathAndQuery != "/")
            {
                page = new Uri(page, "/");
                (html, _) = await ReadPageAsync(http, page, overall.Token).ConfigureAwait(false);
            }
            if (html is null) return null;
            bool live = page.UserInfo.Length == 0 && IsPublic(page);
            var fromPage = Candidates(html, page);
            foreach (var guess in new[] { false, true })
            {
                if (guess && await FindPlaylistAsync(http, html, page, overall.Token).ConfigureAwait(false) is { } playlist) return playlist.AbsoluteUri;
                var addresses = guess ? Common(page).Except(fromPage).ToList() : fromPage;
                // A few at a time: small cameras handle few connections.
                foreach (var few in addresses.Chunk(3))
                {
                    var replies = await Task.WhenAll(few.Select(a => AskAsync(http, a, overall.Token, live))).ConfigureAwait(false);
                    int wantsSignIn = Array.IndexOf(replies, Reply.WantsSignIn);
                    for (int i = 0; i < few.Length; i++)
                        if (replies[i] == Reply.Video && (!live || await IsLiveVideoAsync(http, few[i], overall.Token).ConfigureAwait(false))) return few[i].AbsoluteUri;
                    if (wantsSignIn >= 0) locked ??= few[wantsSignIn];
                }
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested) { /* the caller still has ffmpeg's own reason */ }
        return openOnly ? null : locked?.AbsoluteUri;
    }

    /// <summary>
    /// The HLS playlist a public web page's player uses, on whatever host it is. Reads the page, the
    /// frames in it and scripts from the same site (player.example.com, live9.example.com), a few at
    /// most. Never for a page with a sign-in or on the home network, and never leads into one.
    /// </summary>
    private static async Task<Uri?> FindPlaylistAsync(HttpClient http, string html, Uri page, CancellationToken ct)
    {
        if (page.UserInfo.Length > 0 || !IsPublic(page)) return null;
        var toRead = new Queue<(string? Text, Uri From)>(new[] { ((string?)html, page) });
        var seen = new HashSet<Uri> { page };
        while (toRead.TryDequeue(out var next))
        {
            var text = next.Text;
            try { text ??= (await ReadPageAsync(http, next.From, ct, scripts: true).ConfigureAwait(false)).Html; }
            catch (Exception) when (!ct.IsCancellationRequested) { /* the others may still say */ }
            if (text is null) continue;
            var (playlists, more) = PlayerLinks(text, next.From);
            foreach (var p in playlists.Take(MaxPlaylists))
                if (seen.Add(p) && await AskAsync(http, p, ct).ConfigureAwait(false) == Reply.Video && await IsLiveVideoAsync(http, p, ct).ConfigureAwait(false)) return p;
            foreach (var m in more)
                if (seen.Count < MaxPlayerFiles + playlists.Count && seen.Add(m)) toRead.Enqueue((null, m));
        }
        return null;
    }

    /// <summary>Whether a playlist leads to live pictures. Looks one level down, where a recording says that it ends.</summary>
    private static async Task<bool> IsLiveVideoAsync(HttpClient http, Uri playlist, CancellationToken ct)
    {
        if (!IsPlaylist(playlist)) return true;
        for (int level = 0; level < 2; level++)
        {
            string text;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(PerAddress);
            try
            {
                using var reply = await GetAsync(http, playlist, timeout.Token).ConfigureAwait(false);
                if (!reply.IsSuccessStatusCode) return level > 0; // the first has just answered; the next may be busy
                await using var body = await reply.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                var buffer = new byte[MaxPageBytes];
                text = Encoding.UTF8.GetString(buffer, 0, await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, timeout.Token).ConfigureAwait(false));
            }
            catch (Exception) when (!ct.IsCancellationRequested) { return true; } // ffmpeg will say
            if (!IsLiveVideo(text)) return false;
            if (HlsVariants.Parse(text, playlist).FirstOrDefault() is not { } next) return true;
            if (!IsPublic(next.Address)) return false;
            playlist = next.Address;
        }
        return true;
    }

    /// <summary>False for a playlist that is only sound (a radio station), or a recording rather than live.</summary>
    public static bool IsLiveVideo(string playlist)
    {
        var lines = playlist.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Contains("#EXT-X-ENDLIST")) return false;
        var levels = lines.Where(l => l.StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)).ToList();
        if (levels.Count > 0) return levels.Any(l => l.Contains("RESOLUTION=", StringComparison.OrdinalIgnoreCase) || !l.Contains("CODECS=", StringComparison.OrdinalIgnoreCase) || VideoCodec().IsMatch(l));
        var parts = lines.Where(l => l[0] != '#').ToList();
        return parts.Count == 0 || !parts.All(p => SoundFile().IsMatch(p));
    }

    private static bool IsPlaylist(Uri u) => u.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase);

    /// <summary>The playlists that a public page or player script names, and the frames and same-site scripts that may name one.</summary>
    public static (IReadOnlyList<Uri> Playlists, IReadOnlyList<Uri> More) PlayerLinks(string text, Uri from)
    {
        text = text.Replace("\\/", "/"); // as JSON writes addresses
        List<Uri> Resolve(IEnumerable<string> links) => links
            .Select(l => Uri.TryCreate(from, WebUtility.HtmlDecode(l).Trim(), out var u) ? u : null).OfType<Uri>()
            .Where(u => IsPublic(u) && u.UserInfo.Length == 0 && (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && from.Scheme == Uri.UriSchemeHttp)))
            .Distinct().ToList();
        var frames = Resolve(Frame().Matches(text).Select(m => m.Groups[2].Value));
        var scripts = Resolve(Script().Matches(text).Select(m => m.Groups[2].Value)).Where(u => Site(u) == Site(from));
        return (Resolve(Playlist().Matches(text).Select(m => m.Groups[2].Value)), frames.Concat(scripts).ToList());
    }

    private static string Site(Uri u) => string.Join('.', u.Host.ToLowerInvariant().Split('.').TakeLast(2));

    /// <summary>On the internet by its address. YouTube is left out: its terms don't allow taking the video out of its player.</summary>
    internal static bool IsPublic(Uri u)
    {
        if (IPAddress.TryParse(u.Host.Trim('[', ']'), out var ip))
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            var b = ip.GetAddressBytes();
            return !IPAddress.IsLoopback(ip) && (b.Length == 16
                ? (b[0] & 0xE0) == 0x20 // 2000::/3, the public range
                : b[0] is not (0 or 10 or 127 or >= 224) && !(b[0] == 172 && b[1] is >= 16 and < 32) && !(b[0] == 192 && b[1] == 168)
                  && !(b[0] == 169 && b[1] == 254) && !(b[0] == 100 && b[1] is >= 64 and < 128));
        }
        var host = u.Host.ToLowerInvariant();
        return host.Contains('.') && !new[] { ".local", ".lan", ".home", ".internal", ".localhost", ".home.arpa" }.Any(host.EndsWith)
            && Site(u) is not ("youtube.com" or "youtu.be" or "youtube-nocookie.com" or "googlevideo.com");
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

    private enum Reply { Other, Video, WantsSignIn }

    /// <param name="live">A video file doesn't count, only a stream.</param>
    private static async Task<Reply> AskAsync(HttpClient http, Uri address, CancellationToken ct, bool live = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(PerAddress);
        try
        {
            // Only the headers: disposing the reply hangs up, so the stream is free for ffmpeg.
            using var reply = await GetAsync(http, address, timeout.Token).ConfigureAwait(false);
            if (reply.StatusCode == HttpStatusCode.Unauthorized) return Reply.WantsSignIn;
            var type = reply.Content.Headers.ContentType?.MediaType;
            // Servers often don't know a playlist's type; an error page instead of one is HTML.
            bool playlist = IsPlaylist(address) && type is not "text/html";
            if (live && !playlist && (VideoFile().IsMatch(address.AbsolutePath) || (reply.Content.Headers.ContentLength is not null && type?.StartsWith("video/", StringComparison.OrdinalIgnoreCase) == true))) return Reply.Other;
            return reply.IsSuccessStatusCode && (playlist || IsVideo(type)) ? Reply.Video : Reply.Other;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return Reply.Other;
        }
    }

    /// <summary>
    /// Only the headers. A public server that turns a request away ("403 Forbidden") is asked again a
    /// few times: some let in only a share of new viewers, at random. At home, or with a sign-in,
    /// "Forbidden" means it, so it's asked once.
    /// </summary>
    private static async Task<HttpResponseMessage> GetAsync(HttpClient http, Uri address, CancellationToken ct)
    {
        bool retry = address.UserInfo.Length == 0 && IsPublic(address);
        for (int attempt = 1; ; attempt++)
        {
            var reply = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (reply.StatusCode != HttpStatusCode.Forbidden || !retry || attempt >= FfmpegFrameSource.RefusalTries) return reply;
            reply.Dispose();
            await Task.Delay(TimeSpan.FromMilliseconds(150 * attempt), ct).ConfigureAwait(false);
        }
    }

    /// <summary>The page's text (null if it isn't a page), and whether there's nothing at that address.</summary>
    private static async Task<(string? Html, bool Missing)> ReadPageAsync(HttpClient http, Uri page, CancellationToken ct, bool scripts = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (scripts) timeout.CancelAfter(PerAddress);
        ct = timeout.Token;
        using var reply = await http.GetAsync(page, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (reply.StatusCode == HttpStatusCode.NotFound) return (null, true);
        var type = reply.Content.Headers.ContentType?.MediaType;
        if (!reply.IsSuccessStatusCode || !(type is "text/html" or "application/xhtml+xml" || (scripts && type?.Contains("javascript") == true))) return (null, false);
        await using var body = await reply.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using Stream text = reply.Content.Headers.ContentEncoding.Contains("gzip") // the stock ESP32 page always is
            ? new System.IO.Compression.GZipStream(body, System.IO.Compression.CompressionMode.Decompress) : body;
        var buffer = new byte[MaxPageBytes];
        int length = await text.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        return (Encoding.UTF8.GetString(buffer, 0, length), false);
    }

    /// <summary>A client that signs in (Basic or Digest) with what's in the camera's address, to that camera only.</summary>
    private static HttpClient Client(Uri camera) =>
        new(new SocketsHttpHandler { Credentials = camera.UserInfo.Length > 0 ? new CameraSignIn(camera) : null, PreAuthenticate = true })
        { Timeout = Timeout.InfiniteTimeSpan };

    private sealed class CameraSignIn(Uri camera) : ICredentials
    {
        public NetworkCredential? GetCredential(Uri uri, string authType)
        {
            if (!SameHost(uri, camera) || !(authType.Equals("Basic", StringComparison.OrdinalIgnoreCase) || authType.Equals("Digest", StringComparison.OrdinalIgnoreCase))) return null;
            var parts = camera.UserInfo.Split(':', 2);
            return new NetworkCredential(Uri.UnescapeDataString(parts[0]), parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
        }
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

    [GeneratedRegex(@"([""'`])([^""'`\s<>\\$]{1,500}?\.m3u8[^""'`\s<>\\$]{0,500})\1", RegexOptions.IgnoreCase)]
    private static partial Regex Playlist();

    [GeneratedRegex(@"<(?:iframe|embed)\b[^>]*?\ssrc\s*=\s*([""'])(.*?)\1", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Frame();

    [GeneratedRegex(@"<script\b[^>]*?\ssrc\s*=\s*([""'])(.*?)\1", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Script();

    [GeneratedRegex(@"stream|mjpe?g|video|live|\.m3u8|webcam", RegexOptions.IgnoreCase)]
    private static partial Regex VideoWord();

    [GeneratedRegex(@"\.(?:mp4|m4v|webm|mov|ogv|avi)$", RegexOptions.IgnoreCase)]
    private static partial Regex VideoFile();

    [GeneratedRegex(@"\.(?:aac|mp3|m4a|ac3)(?:\?|$)", RegexOptions.IgnoreCase)]
    private static partial Regex SoundFile();

    [GeneratedRegex(@"avc|hvc1|hev1|vp0?[89]|av01|mp4v|dvh", RegexOptions.IgnoreCase)]
    private static partial Regex VideoCodec();

    [GeneratedRegex(@"\.(?:js|css|png|jpe?g|gif|svg|ico|webp|woff2?|json|html?)$", RegexOptions.IgnoreCase)]
    private static partial Regex NotVideo();
}
