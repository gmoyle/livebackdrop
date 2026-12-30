using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LiveBackdrop.Core.Sources;

/// <summary>One live camera on a web page that shows several, as the add screen offers it.</summary>
/// <param name="Name">What the page calls it.</param>
/// <param name="Address">What to save: its player's page, which leads to the video each time (the video's own server can change).</param>
/// <param name="Picture">A still from the camera, when its host offers one.</param>
public sealed record PageCamera(string Name, string Address, string? Picture);

/// <param name="Cameras">The live ones, in the page's order.</param>
/// <param name="Refused">The site turned a program away (a "prove you're a person" page), so what's on it is unknown.</param>
public sealed record PageScan(IReadOnlyList<PageCamera> Cameras, bool Refused)
{
    public static readonly PageScan None = new(Array.Empty<PageCamera>(), false);
}

/// <summary>
/// Lists the cameras on a public web page: a resort's "mountain cams", or a directory of webcams.
/// Each player in the page is followed to its video (see <see cref="StreamFinder"/>) and only live
/// ones are kept. Some webcam hosts show only a still on other people's pages and start the player
/// from a script; those are recognised by the still's address. Never for a page at home or with a
/// sign-in: that's one camera, and <see cref="StreamFinder.FindAsync"/> handles it.
/// </summary>
public static partial class PageCameras
{
    /// <summary>What to tell someone whose page turned LiveBackdrop away.</summary>
    public const string RefusedMessage = "That website only shows its page to web browsers, so LiveBackdrop can't see its cameras. "
        + "Try another page that shows the same cameras, such as a webcam directory, or the address of one camera's own player.";

    /// <summary>What the add screen says over the list, when <paramref name="added"/> of them are backgrounds already.</summary>
    public static string ChooseMessage(int live, int added) =>
        added == 0 ? $"This page has {live} live cameras. Choose one."
        : added >= live ? (live == 1 ? "You've added the camera on this page." : $"You've added all {live} cameras on this page.")
        : $"This page has {live} live cameras, and you've added {added}. Choose another.";

    private static readonly TimeSpan Overall = TimeSpan.FromSeconds(20);
    private const int MaxPageBytes = 1024 * 1024, MaxCameras = 16, AtOnce = 4;

    /// <summary>Webcam hosts whose still leads to a player: from the camera's id there, its player page and its still.</summary>
    private static readonly (Regex Link, Func<string, (string Player, string Picture)> Make)[] Hosts =
    {
        (Brownrice(), id => ($"https://player.brownrice.com/embed/{id}", $"https://player.brownrice.com/snapshot/{id}")),
    };

    /// <param name="handler">For tests: answers instead of the network.</param>
    public static async Task<PageScan> ListAsync(string address, CancellationToken ct, HttpMessageHandler? handler = null)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var page) || page.Scheme is not ("http" or "https")
            || page.UserInfo.Length > 0 || !StreamFinder.IsPublic(page)) return PageScan.None;
        using var http = handler is null ? new HttpClient { Timeout = Timeout.InfiniteTimeSpan } : new HttpClient(handler, disposeHandler: false);
        http.DefaultRequestHeaders.Add("User-Agent", WebAgent.Name);
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overall.CancelAfter(Overall);
        try
        {
            var (html, refused) = await ReadAsync(http, page, overall.Token).ConfigureAwait(false);
            if (html is null) return new(Array.Empty<PageCamera>(), refused);
            var found = Players(html, page);
            if (found.Count == 0) return new(Array.Empty<PageCamera>(), LooksRefused(html));

            var live = new PageCamera?[found.Count];
            using var gate = new SemaphoreSlim(AtOnce);
            await Task.WhenAll(found.Select(async (cam, i) =>
            {
                await gate.WaitAsync(overall.Token).ConfigureAwait(false);
                try { if (await StreamFinder.FindAsync(cam.Address, overall.Token, handler, openOnly: true).ConfigureAwait(false) is not null) live[i] = cam; }
                finally { gate.Release(); }
            })).ConfigureAwait(false);
            return new(live.OfType<PageCamera>().ToList(), false);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return PageScan.None; } // adding the address as it is still works
    }

    /// <summary>A camera's still, for its row in the list. Null if it can't be had quickly.</summary>
    public static async Task<byte[]?> PictureAsync(string address, CancellationToken ct, HttpMessageHandler? handler = null)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !StreamFinder.IsPublic(u)) return null;
        using var http = handler is null ? new HttpClient { Timeout = TimeSpan.FromSeconds(8) } : new HttpClient(handler, disposeHandler: false);
        http.DefaultRequestHeaders.Add("User-Agent", WebAgent.Name);
        try
        {
            using var reply = await http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!reply.IsSuccessStatusCode || reply.Content.Headers.ContentType?.MediaType?.StartsWith("image/", StringComparison.Ordinal) != true) return null;
            await using var body = await reply.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[4 * 1024 * 1024];
            int length = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
            return length > 0 && length < buffer.Length ? buffer[..length] : null;
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return null; }
    }

    /// <summary>The players a page shows, named, in the page's order and once each. Not yet checked for video.</summary>
    public static IReadOnlyList<PageCamera> Players(string html, Uri page)
    {
        var found = new List<(int At, PageCamera Camera)>();
        var text = html.Replace("\\/", "/");

        foreach (Match m in Frame().Matches(text))
        {
            if (!Uri.TryCreate(page, WebUtility.HtmlDecode(m.Groups["src"].Value).Trim(), out var u) || !Allowed(u, page)) continue;
            var (player, picture) = Hosted(u.AbsoluteUri) ?? (u.AbsoluteUri, null);
            var name = Attribute(m.Value, "title") ?? Attribute(m.Value, "aria-label") ?? HeadingBefore(text, m.Index);
            found.Add((m.Index, new(name ?? "", player, picture)));
        }
        // A still from a known host, standing in for the player a script starts.
        foreach (var (link, make) in Hosts)
            foreach (Match m in link.Matches(text))
            {
                var (player, picture) = make(m.Groups["id"].Value);
                var tag = TagAround(text, m.Index);
                var name = tag is not null && tag.StartsWith("<img", StringComparison.OrdinalIgnoreCase) ? Attribute(tag, "alt") : null;
                found.Add((m.Index, new(name ?? "", player, picture)));
            }

        return found.OrderBy(f => f.At)
            .GroupBy(f => f.Camera.Address, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First().Camera with
            {
                Name = Tidy(g.Select(f => f.Camera.Name).FirstOrDefault(n => n.Length > 0)) ?? NameFrom(g.Key),
                Picture = g.Select(f => f.Camera.Picture).FirstOrDefault(p => p is not null),
            })
            .Where(c => StreamFinder.IsPublic(new Uri(c.Address)))
            .Take(MaxCameras).ToList();
    }

    /// <summary>The player and still of a known host's camera at this address, if it is one.</summary>
    private static (string Player, string? Picture)? Hosted(string address)
    {
        foreach (var (link, make) in Hosts)
            if (link.Match(address) is { Success: true } m) return make(m.Groups["id"].Value);
        return null;
    }

    // Public, never from https down to http, and not the page itself.
    private static bool Allowed(Uri u, Uri page) =>
        StreamFinder.IsPublic(u) && u.UserInfo.Length == 0 && u.AbsoluteUri != page.AbsoluteUri
        && (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && page.Scheme == Uri.UriSchemeHttp));

    private static async Task<(string? Html, bool Refused)> ReadAsync(HttpClient http, Uri page, CancellationToken ct)
    {
        using var reply = await http.GetAsync(page, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (reply.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable) return (null, true);
        if (!reply.IsSuccessStatusCode || reply.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml")) return (null, false);
        await using var body = await reply.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var buffer = new byte[MaxPageBytes];
        int length = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        return (Encoding.UTF8.GetString(buffer, 0, length), false);
    }

    /// <summary>
    /// The page a site shows a program it won't serve: a bot check, or an apology instead of the page.
    /// Those are short; a whole page that mentions a captcha somewhere isn't one.
    /// </summary>
    public static bool LooksRefused(string html) => html.Length < 30000 && Refusal().IsMatch(html);

    private static string? Attribute(string tag, string name)
    {
        var m = Regex.Match(tag, $@"\s{name}\s*=\s*([""'])(.*?)\1", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var value = m.Success ? Plain(m.Groups[2].Value) : "";
        return value.Length > 0 ? value : null;
    }

    /// <summary>The tag a link sits in, such as the &lt;img&gt; whose src it is.</summary>
    private static string? TagAround(string text, int at)
    {
        int open = text.LastIndexOf('<', at), close = text.IndexOf('>', at);
        return open >= 0 && close > at && text.LastIndexOf('>', at) < open && close - open < 2000 ? text[open..(close + 1)] : null;
    }

    /// <summary>The nearest heading above a player, within a short way of it.</summary>
    private static string? HeadingBefore(string text, int at)
    {
        int from = Math.Max(0, at - 1500);
        var last = Heading().Matches(text[from..at]).LastOrDefault();
        return last is null ? null : Plain(last.Groups["text"].Value) is { Length: > 0 } t ? t : null;
    }

    private static string Plain(string html) => Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]+>", " ")), @"\s+", " ").Trim();

    /// <summary>"Heavenly Top of Dipper Cam webcam preview" → "Heavenly Top of Dipper Cam".</summary>
    private static string? Tidy(string? name)
    {
        if (name is null) return null;
        name = Suffix().Replace(name, "").Trim(' ', '-', '–', '—', '·', ':', '|');
        name = Regex.Replace(name, @"\s+[—–]\s+", " ");
        return name.Length is > 0 and <= 80 ? name : null;
    }

    private static string NameFrom(string address)
    {
        var u = new Uri(address);
        var last = u.Segments.LastOrDefault()?.Trim('/') ?? "";
        return last.Length > 0 && !last.Contains('.') ? last : u.Host;
    }

    [GeneratedRegex(@"<iframe\b[^>]*?\ssrc\s*=\s*([""'])(?<src>.*?)\1[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Frame();

    [GeneratedRegex(@"https?://player\.brownrice\.com/(?:snapshot|embed)/(?<id>[A-Za-z0-9_-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Brownrice();

    [GeneratedRegex(@"<h[1-6]\b[^>]*>(?<text>.*?)</h[1-6]>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"\s*\b(?:(?:live\s+)?(?:web\s?cam(?:era)?|camera)\s+)?(?:preview|thumbnail|snapshot|still|image|player)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Suffix();

    [GeneratedRegex(@"captcha|cannot process your request|access denied|attention required|just a moment\.\.\.|pardon our interruption|request unsuccessful|are you a robot|verify you are human", RegexOptions.IgnoreCase)]
    private static partial Regex Refusal();
}
