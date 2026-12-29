namespace LiveBackdrop.Core.Sources;

/// <summary>
/// Turns what a source reports when it fails (an ffmpeg message, a missing helper, a timeout) into
/// plain words with what to do about it. The raw text stays in the log. Shared by the Mac and
/// Windows apps, so both say the same thing.
/// </summary>
public static partial class SourceProblems
{
    /// <summary>
    /// The Background tab's line while the background in use is down: what's happening, why (when the
    /// source has said), and that the backup is shown. "Still connecting" while there's no reason yet:
    /// a camera that hasn't sent its first picture hasn't failed. Wyze cameras can take a minute or two.
    /// </summary>
    public static string Describe(string name, Config.CameraKind kind, bool failed, string? error, bool reconnectsByItself,
                                  string logPlace = "Settings › Help › Show log folder")
    {
        var why = Explain(error, logPlace);
        string what = failed ? $"{name} is offline."
            : why is null ? $"{name} is still connecting." + (kind == Config.CameraKind.Wyze ? " Wyze cameras can take a minute or two." : "")
            : $"{name} isn't connecting.";
        var then = reconnectsByItself ? " The backup is shown until it's back." : " The backup is shown; reconnecting by itself is off.";
        return what + (why is null ? "" : " " + why) + then;
    }

    /// <param name="raw">The source's own message, or null.</param>
    /// <param name="logPlace">Where the log is opened ("Settings › Help › Show log folder" on the Mac, "Settings › General › Open log folder" on Windows).</param>
    public static string? Explain(string? raw, string logPlace = "Settings › Help › Show log folder")
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var m = Pointer().Replace(raw.Trim(), ""); // ffmpeg's "[tcp @ 000001f4016de040]" can contain a 401 by chance
        var web = WebAddress(m);
        m = Address().Replace(m, ""); // nor may an address, such as one ending in CCTV-404
        bool Has(params string[] words) => words.Any(w => m.Contains(w, StringComparison.OrdinalIgnoreCase));

        if (Has("go2rtc", "gwell-proxy") && Has("wasn't found", "not found", "missing", "didn't start", "did not start", "didn't become ready"))
            return "Part of LiveBackdrop that streams Wyze cameras is missing or didn't start. Download LiveBackdrop again.";
        if (Has("401", "unauthorized", "authorization failed", "authentication failed", "wrong password"))
            return "The camera turned down the user name or password. Use Edit… to check them.";
        if (IsRefusal(m) && web is not null) return WebsiteRefuses + " If it needs a user name and password, use Edit… to add them.";
        if (Has("403", "forbidden"))
            return "The camera wouldn't let LiveBackdrop in. Use Edit… to check the user name and password, and that the account may watch the stream.";
        if (Has("404", "not found") && !Has("no such file"))
            return "The camera answered, but has no stream at that address. Use Edit… to check it.";
        if (Has("no such file", "does not exist", "could not find file"))
            return "The file isn't there any more. Use Edit… to choose it again.";
        if (Has("connection refused"))
            return "The camera refused the connection. Use Edit… to check the address and port.";
        if (Has("no route to host", "host is unreachable", "network is unreachable", "could not resolve", "name or service not known", "nodename nor servname", "failed to resolve"))
            return "The camera can't be reached. Check it's switched on and on the same network as this computer.";
        if (Has("timed out", "timeout", "didn't answer", "Error number -138 ")) // -138: ffmpeg on Windows
            return "The camera didn't answer in time. Check it's switched on and on the same network as this computer.";
        if (Has("stream stalled"))
            return "The picture stopped coming. LiveBackdrop keeps trying.";
        if (Has("invalid data found", "could not find codec", "unsupported"))
            return "That address doesn't give a video LiveBackdrop can read. Check it's the camera's video stream.";

        // Already written for people (ours start with a capital and end with a full stop, with no log syntax).
        bool logLike = m.StartsWith('[') || Has("ffmpeg", "exited with code", "0x", "errno", "av_");
        if (!logLike && m.Length > 0 && char.IsUpper(m[0]) && m.Length < 200) return raw.Trim();
        return $"The stream stopped. The details are in the log ({logPlace}).";
    }

    public const string WebsiteRefuses = "That website doesn't let LiveBackdrop open the page or its video.";

    /// <summary>"Forbidden" or "too many requests" from a website, which isn't a camera asking for a sign-in.</summary>
    internal static bool IsRefusal(string message) =>
        new[] { "403 Forbidden", "access denied", "429 Too Many", "4XX Client Error" }.Any(w => message.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>The public website an ffmpeg message is about, or null (a camera at home).</summary>
    private static Uri? WebAddress(string message) =>
        Address().Match(message) is { Success: true } a && Uri.TryCreate(a.Value, UriKind.Absolute, out var u) && StreamFinder.IsPublic(u) ? u : null;

    [System.Text.RegularExpressions.GeneratedRegex(@" @ (?:0x)?[0-9a-fA-F]{6,16}(?=\])")]
    private static partial System.Text.RegularExpressions.Regex Pointer();

    [System.Text.RegularExpressions.GeneratedRegex(@"(?:https?|rtsps?)://[^\s|'""]+")]
    private static partial System.Text.RegularExpressions.Regex Address();
}
