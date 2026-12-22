using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LiveBackdrop.Core.Wyze;

/// <summary>A Wyze camera as listed by the account, with what's needed to stream it locally.</summary>
public sealed record WyzeCamera(
    string Nickname,
    string Mac,
    string Model,
    string? Ip,
    string? P2PId,
    string? Enr,
    bool Dtls,
    string? Firmware,
    bool Online)
{
    /// <summary>
    /// Local streaming needs the camera's LAN IP, its P2P id and key, and
    /// DTLS-capable firmware. Gwell-based models (Cam OG, Pan v4) report no IP.
    /// </summary>
    public bool CanStreamLocally => !string.IsNullOrEmpty(Ip) && !string.IsNullOrEmpty(P2PId) && !string.IsNullOrEmpty(Enr) && Dtls;

    public string? WhyNotSupported =>
        CanStreamLocally ? null
        // An unplugged or sleeping camera also comes back without an IP, so say that first.
        : string.IsNullOrEmpty(Ip) && !Online ? "Offline in Wyze right now. Plug it in or wake it, wait a minute, then refresh this list."
        : string.IsNullOrEmpty(Ip) ? "This model uses Wyze's newer Gwell protocol, which isn't supported yet."
        : !Dtls ? "Update this camera's firmware in the Wyze app (DTLS firmware is required)."
        : "Wyze didn't return this camera's connection details.";

    /// <summary>The wyze:// source understood by go2rtc, without the secret key.</summary>
    public string StreamUrlWithoutKey => WyzeStreamUrl.Build(Ip!, P2PId!, null, Mac, Model, Dtls);

    public string StreamUrl => WyzeStreamUrl.Build(Ip!, P2PId!, Enr, Mac, Model, Dtls);
}

public static class WyzeStreamUrl
{
    public static string Build(string ip, string uid, string? enr, string mac, string model, bool dtls)
    {
        var q = new List<string> { "uid=" + Uri.EscapeDataString(uid) };
        if (enr is not null) q.Add("enr=" + Uri.EscapeDataString(enr));
        q.Add("mac=" + Uri.EscapeDataString(mac));
        q.Add("model=" + Uri.EscapeDataString(model));
        if (dtls) q.Add("dtls=true");
        return $"wyze://{ip}?{string.Join("&", q)}";
    }

    /// <summary>Adds (or replaces) the enr key in a stored URL.</summary>
    public static string WithKey(string url, string enr)
    {
        int qi = url.IndexOf('?');
        var head = qi < 0 ? url : url[..qi];
        var parts = qi < 0 ? new List<string>() : url[(qi + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.StartsWith("enr=", StringComparison.Ordinal)).ToList();
        parts.Insert(Math.Min(1, parts.Count), "enr=" + Uri.EscapeDataString(enr));
        return head + "?" + string.Join("&", parts);
    }

    public static string? Mac(string url)
    {
        int qi = url.IndexOf('?');
        if (qi < 0) return null;
        return url[(qi + 1)..].Split('&').Select(p => p.Split('=', 2)).Where(kv => kv.Length == 2 && kv[0] == "mac").Select(kv => Uri.UnescapeDataString(kv[1])).FirstOrDefault();
    }
}

public class WyzeException : Exception
{
    public WyzeException(string message) : base(message) { }
}

/// <summary>The account has two-step verification turned on; Wyze's developer API keys can't complete it.</summary>
public sealed class WyzeMfaRequiredException : WyzeException
{
    public WyzeMfaRequiredException(string options)
        : base($"This Wyze account uses two-step verification ({options}). Sign-in with an API key can't complete it; turn two-step verification off in the Wyze app, or use a separate Wyze account that the cameras are shared with.") { }
}

public sealed record WyzeSession(string AccessToken, string? UserId);

/// <summary>
/// Minimal Wyze cloud client: signs in with the account's developer API key
/// and lists cameras with the details needed for local P2P streaming. Video
/// itself never goes through Wyze's cloud. Mirrors the client in go2rtc
/// (pkg/wyze/cloud.go), which does the streaming.
/// </summary>
public sealed class WyzeCloudClient
{
    public const string AuthBase = "https://auth-prod.api.wyze.com";
    public const string ApiBase = "https://api.wyzecam.com";
    public const string DeveloperConsoleUrl = "https://developer-api-console.wyze.com/#/apikey/view";
    private const string AppName = "com.hualai.WyzeCam";
    private const string AppVersion = "2.50.0";
    // Static app identifiers that the Wyze app (and every client) sends.
    private const string Sc = "9f275790cab94a72bd206c8876429f3c";
    private const string Sv = "9d74946e652647e9b6c9d59326aef104";

    private readonly HttpClient _http;
    private readonly string _apiId, _apiKey;
    private readonly string _phoneId = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    public WyzeCloudClient(HttpClient http, string apiId, string apiKey)
    {
        _http = http;
        _apiId = apiId.Trim();
        _apiKey = apiKey.Trim();
    }

    /// <summary>MD5 applied three times (hex), as Wyze expects. "md5:&lt;hash&gt;" passes a pre-hashed value through.</summary>
    public static string HashPassword(string password)
    {
        var s = password.Trim();
        if (s.StartsWith("md5:", StringComparison.OrdinalIgnoreCase)) return s[4..];
        for (int i = 0; i < 3; i++) s = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
        return s;
    }

    public async Task<WyzeSession> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, AuthBase + "/api/user/login")
        {
            Content = JsonContent.Create(new { email = email.Trim(), password = HashPassword(password) }),
        };
        req.Headers.TryAddWithoutValidation("Apikey", _apiKey);
        req.Headers.TryAddWithoutValidation("Keyid", _apiId);
        req.Headers.TryAddWithoutValidation("User-Agent", "LiveBackdrop");

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseLogin(text, (int)resp.StatusCode);
    }

    public static WyzeSession ParseLogin(string json, int status = 200)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException) { throw new WyzeException($"Wyze sign-in failed (HTTP {status})."); }
        if (root is not JsonObject o) throw new WyzeException($"Wyze sign-in failed (HTTP {status}).");

        var mfa = o["mfa_options"] as JsonArray;
        if (mfa is { Count: > 0 }) throw new WyzeMfaRequiredException(string.Join(", ", mfa.Select(x => x?.ToString())));

        var token = Str(o, "access_token");
        if (!string.IsNullOrEmpty(token)) return new WyzeSession(token, Str(o, "user_id"));

        var message = Str(o, "description") ?? Str(o, "msg") ?? Str(o, "message") ?? $"HTTP {status}";
        var code = Str(o, "errorCode") ?? Str(o, "code");
        throw new WyzeException(Friendly(code, message));
    }

    private static string Friendly(string? code, string message) => code switch
    {
        "1000" => "Wyze rejected the API key ID or API key. Check them in the Wyze developer console.",
        "2000" or "1009" => "Wrong Wyze email or password.",
        _ => "Wyze sign-in failed: " + message,
    };

    public async Task<IReadOnlyList<WyzeCamera>> GetCamerasAsync(WyzeSession session, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>
        {
            ["access_token"] = session.AccessToken,
            ["phone_id"] = _phoneId,
            ["app_name"] = AppName,
            ["app_ver"] = AppName + "___" + AppVersion,
            ["app_version"] = AppVersion,
            ["phone_system_type"] = 1,
            ["sc"] = Sc,
            ["sv"] = Sv,
            ["ts"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
        using var resp = await _http.PostAsJsonAsync(ApiBase + "/app/v2/home_page/get_object_list", body, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseCameras(text);
    }

    public static IReadOnlyList<WyzeCamera> ParseCameras(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new WyzeException("Unexpected reply from Wyze.");
        var code = Str(root, "code");
        if (code != "1") throw new WyzeException("Wyze couldn't list devices: " + (Str(root, "msg") ?? code ?? "unknown error"));

        var list = new List<WyzeCamera>();
        if (root["data"]?["device_list"] is not JsonArray devices) return list;
        foreach (var d in devices.OfType<JsonObject>())
        {
            if (Str(d, "product_type") != "Camera") continue;
            var p = d["device_params"] as JsonObject;
            list.Add(new WyzeCamera(
                Nickname: Str(d, "nickname") ?? Str(d, "mac") ?? "Wyze camera",
                Mac: Str(d, "mac") ?? "",
                Model: Str(d, "product_model") ?? "",
                Ip: p is null ? null : Str(p, "ip"),
                P2PId: p is null ? null : Str(p, "p2p_id"),
                Enr: Str(d, "enr"),
                Dtls: p is not null && Str(p, "dtls") == "1",
                Firmware: Str(d, "firmware_ver"),
                Online: Str(d, "conn_state") == "1"));
        }
        return list.OrderBy(c => c.Nickname, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? Str(JsonObject o, string name)
    {
        var n = o[name];
        if (n is null) return null;
        var s = n is JsonValue v && v.TryGetValue<string>(out var str) ? str : n.ToJsonString();
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }
}
