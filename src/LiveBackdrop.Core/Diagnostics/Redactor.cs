using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LiveBackdrop.Core.Diagnostics;

/// <summary>
/// Removes what shouldn't leave the PC from diagnostics: passwords and keys,
/// sign-in names, credentials inside stream addresses (rtsp://user:pass@…,
/// Wyze's uid/enr), and the Windows user name in file paths.
/// </summary>
public static partial class Redactor
{
    public const string Removed = "[removed]";

    [GeneratedRegex(@"(?<=://)[^/@\s""'?]+@", RegexOptions.CultureInvariant)]
    private static partial Regex UserInfo();

    [GeneratedRegex(@"(?<=[?&;](?:enr|uid|password|passwd|pass|pwd|token|access_token|key|apikey|api_key|auth|secret|signature|sig)=)[^&\s""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretParameter();

    [GeneratedRegex(@"(?i)(password|passwd|pwd|token|api[_ ]?key|secret)(\s*[:=]\s*)(\S+)", RegexOptions.CultureInvariant)]
    private static partial Regex SecretPhrase();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    private static readonly string[] SecretNames = { "password", "apikey", "apiid", "token", "secret", "email", "username" };

    /// <summary>Redacts free text, such as log lines.</summary>
    public static string Text(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        var s = UserInfo().Replace(text, Removed + "@");
        s = SecretParameter().Replace(s, Removed);
        s = SecretPhrase().Replace(s, m => m.Groups[1].Value + m.Groups[2].Value + Removed);
        s = Email().Replace(s, Removed);
        foreach (var dir in UserFolders())
            s = s.Replace(dir, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        var user = Environment.UserName;
        if (user.Length >= 3) s = Regex.Replace(s, $@"(?<=[\\/]){Regex.Escape(user)}(?=[\\/])", "%USERNAME%", RegexOptions.IgnoreCase);
        return s;
    }

    /// <summary>Redacts a JSON document: secret-looking properties emptied, every string run through <see cref="Text"/>.</summary>
    public static string Json(string json)
    {
        var node = JsonNode.Parse(json);
        Walk(node);
        return node?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "null";
    }

    private static void Walk(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (name, child) in o.ToList())
                {
                    if (child is JsonValue v && v.TryGetValue(out string? str) && !string.IsNullOrEmpty(str))
                        o[name] = IsSecretName(name) ? Removed : Text(str);
                    else Walk(child);
                }
                break;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++)
                {
                    if (a[i] is JsonValue v && v.TryGetValue(out string? str)) a[i] = Text(str);
                    else Walk(a[i]);
                }
                break;
        }
    }

    private static bool IsSecretName(string name) =>
        SecretNames.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<string> UserFolders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home) && home.Length > 3) yield return home;
    }
}
