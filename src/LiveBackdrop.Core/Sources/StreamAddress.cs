namespace LiveBackdrop.Core.Sources;

/// <summary>Tidies addresses people paste in.</summary>
public static class StreamAddress
{
    private static readonly string[] Schemes = { "http://", "https://", "rtsp://", "rtsps://", "rtmp://", "rtmps://" };

    /// <summary>
    /// A link to a web player that carries the stream in its query
    /// (e.g. https://player.example/?url=https%3A%2F%2Fcdn%2Flive.m3u8) becomes the stream's own address.
    /// Anything else is returned trimmed.
    /// </summary>
    public static string Unwrap(string address)
    {
        address = (address ?? "").Trim();
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Query)) return address;
        if (LooksLikeStream(uri.AbsolutePath)) return address; // the stream itself, with its own query
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            if (eq < 0) continue;
            string value;
            try { value = Uri.UnescapeDataString(part[(eq + 1)..].Replace('+', ' ')).Trim(); }
            catch (UriFormatException) { continue; }
            if (Schemes.Any(s => value.StartsWith(s, StringComparison.OrdinalIgnoreCase))
                && Uri.TryCreate(value, UriKind.Absolute, out var inner)
                && (LooksLikeStream(inner.AbsolutePath) || inner.Scheme.StartsWith("rt", StringComparison.OrdinalIgnoreCase)))
                return value;
        }
        return address;
    }

    private static bool LooksLikeStream(string path) =>
        path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".mjpg", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".mjpeg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase);
}
