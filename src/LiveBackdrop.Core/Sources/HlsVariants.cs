using System.Globalization;
using System.Text.RegularExpressions;

namespace LiveBackdrop.Core.Sources;

/// <summary>
/// Picks one quality level of an HLS stream before ffmpeg opens it. Given a "master" playlist
/// (a list of quality levels), ffmpeg opens every level and downloads a segment of each just to
/// see what's in it: 7 to 10 seconds before the first picture for a five-level test stream,
/// against about 2 for one level, and longer than a stream's 15 seconds for its first frame on a
/// slow connection. LiveBackdrop only needs one level, the one closest to its output size.
/// </summary>
public static partial class HlsVariants
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5), DefaultRequestHeaders = { { "User-Agent", WebAgent.Name } } };

    public sealed record Variant(Uri Address, int Width, int Height, long Bandwidth);

    /// <summary>
    /// The level to give ffmpeg for <paramref name="address"/>, or the address itself when it isn't
    /// an HTTP(S) master playlist, can't be fetched, or lists no levels. Never throws for that.
    /// </summary>
    public static async Task<string> ChooseAsync(string address, int targetHeight, CancellationToken ct)
    {
        if (!LooksLikeHls(address, out var uri)) return address;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var text = await Http.GetStringAsync(uri, timeout.Token).ConfigureAwait(false);
            return Pick(Parse(text, uri), targetHeight)?.Address.ToString() ?? address;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return address; // ffmpeg can still open the master itself, only more slowly
        }
    }

    public static bool LooksLikeHls(string address, out Uri uri)
    {
        uri = null!;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
        if (!u.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)) return false;
        uri = u;
        return true;
    }

    /// <summary>The levels a master playlist lists (none for a media playlist), with absolute addresses.</summary>
    public static IReadOnlyList<Variant> Parse(string playlist, Uri playlistAddress)
    {
        var levels = new List<Variant>();
        var lines = playlist.Split('\n').Select(l => l.Trim()).ToArray();
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("#EXT-X-STREAM-INF:", StringComparison.Ordinal)) continue;
            var attrs = lines[i]["#EXT-X-STREAM-INF:".Length..];
            int w = 0, h = 0;
            if (Resolution().Match(attrs) is { Success: true } r)
            {
                w = int.Parse(r.Groups[1].Value, CultureInfo.InvariantCulture);
                h = int.Parse(r.Groups[2].Value, CultureInfo.InvariantCulture);
            }
            long bw = Bandwidth().Match(attrs) is { Success: true } b ? long.Parse(b.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            // The level's address is the next line that isn't a tag or blank.
            var next = lines.Skip(i + 1).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('#'));
            if (next is null || !Uri.TryCreate(playlistAddress, next, out var address)) continue;
            levels.Add(new Variant(address, w, h, bw));
        }
        return levels;
    }

    /// <summary>
    /// The smallest level at least <paramref name="targetHeight"/> tall (so the picture isn't blown
    /// up), else the tallest. Levels without a resolution go by bandwidth: the highest, as a guess.
    /// </summary>
    public static Variant? Pick(IReadOnlyList<Variant> levels, int targetHeight)
    {
        if (levels.Count == 0) return null;
        var sized = levels.Where(v => v.Height > 0).ToList();
        if (sized.Count == 0) return levels.MaxBy(v => v.Bandwidth);
        return sized.Where(v => v.Height >= targetHeight).OrderBy(v => v.Height).ThenBy(v => v.Bandwidth).FirstOrDefault()
               ?? sized.OrderByDescending(v => v.Height).ThenByDescending(v => v.Bandwidth).First();
    }

    [GeneratedRegex(@"RESOLUTION=(\d+)x(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex Resolution();

    [GeneratedRegex(@"(?:^|,)BANDWIDTH=(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex Bandwidth();
}
