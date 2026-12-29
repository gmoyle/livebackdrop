namespace LiveBackdrop.Core.Diagnostics;

/// <summary>
/// "Request help": opens an email, already addressed, in the user's own mail app. Nothing is sent
/// until they press Send there. A mail link can only carry a short text, so it holds what's wrong
/// and the summary; the full report goes on the clipboard, to be pasted in.
/// </summary>
public static class HelpRequest
{
    public const string Address = "greg.moyle@gmail.com";
    /// <summary>Windows and some mail apps drop links longer than about 2,000 characters.</summary>
    public const int MaxLink = 1900;

    /// <param name="problem">The user's own words.</param>
    /// <param name="summary">The start of the report: versions, the computer and its cameras.</param>
    public static string MailLink(string problem, string version, string summary, string pasteKeys)
    {
        string start = $"mailto:{Address}?subject={Uri.EscapeDataString($"LiveBackdrop {version}: help")}&body=";
        string intro = Trim(problem.Trim(), 700) + $"\r\n\r\n(Please paste the full report here: {pasteKeys}. It's already copied.)\r\n\r\n\r\n";
        summary = Redactor.Text(summary);
        while (true)
        {
            var link = start + Uri.EscapeDataString(intro + summary);
            if (link.Length <= MaxLink) return link;
            if (summary.Length > 0) summary = Trim(summary, Math.Max(0, summary.Length - 60));
            else intro = Trim(intro, intro.Length - 60);
        }
    }

    private static string Trim(string text, int length)
    {
        if (text.Length <= length) return text;
        if (length > 0 && char.IsHighSurrogate(text[length - 1])) length--; // never half an emoji
        return text[..length];
    }
}
