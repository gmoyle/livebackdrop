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
    /// DTLS-capable firmware. Gwell-based models report no IP and stream another way.
    /// </summary>
    public bool CanStreamLocally => !IsGwell && !string.IsNullOrEmpty(Ip) && !string.IsNullOrEmpty(P2PId) && !string.IsNullOrEmpty(Enr) && Dtls;

    /// <summary>Wyze's newer models (GW_…) speak Gwell's protocol instead of TUTK's.</summary>
    public bool IsGwell => Model.StartsWith("GW_", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gwell models that stream straight from the camera on the home network, through
    /// the bundled gwell-proxy. The rest of the Gwell family (doorbells, OG 3X, Pan Duo)
    /// stream through Wyze's cloud over WebRTC, which LiveBackdrop doesn't do.
    /// </summary>
    public bool CanStreamGwell => GwellStreamUrl.LocalModels.Contains(Model) && GwellStreamUrl.HardwareMac(Mac) is not null;

    /// <summary>LiveBackdrop can add this camera, by either route.</summary>
    public bool CanAdd => CanStreamLocally || CanStreamGwell;

    public string? WhyNotSupported =>
        CanAdd ? null
        // An unplugged or sleeping camera also comes back without an IP, so say that first.
        : string.IsNullOrEmpty(Ip) && !Online ? "Offline in Wyze right now. Plug it in or wake it, wait a minute, then refresh this list."
        : IsGwell ? "This model only streams through Wyze's cloud, which LiveBackdrop doesn't support yet."
        : string.IsNullOrEmpty(Ip) ? "Wyze didn't report this camera's address. Check it's online in the Wyze app, then refresh this list."
        : !Dtls ? "Update this camera's firmware in the Wyze app (DTLS firmware is required)."
        : "Wyze didn't return this camera's connection details.";

    /// <summary>The source LiveBackdrop saves for this camera: wyze:// (without its key) or gwell://.</summary>
    public string SavedAddress => CanStreamGwell ? GwellStreamUrl.Build(Mac, Model) : StreamUrlWithoutKey;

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

    /// <summary>The same URL pointing at another address.</summary>
    public static string WithIp(string url, string ip)
    {
        int qi = url.IndexOf('?');
        return "wyze://" + ip + (qi < 0 ? "" : url[qi..]);
    }

    public static string? Mac(string url)
    {
        int qi = url.IndexOf('?');
        if (qi < 0) return null;
        return url[(qi + 1)..].Split('&').Select(p => p.Split('=', 2)).Where(kv => kv.Length == 2 && kv[0] == "mac").Select(kv => Uri.UnescapeDataString(kv[1])).FirstOrDefault();
    }
}

/// <summary>
/// gwell://&lt;device id&gt;?mac=&lt;device id&gt;&amp;model=&lt;model&gt;[&amp;ip=&lt;address&gt;]. The device id
/// (GW_WC_80482CBE98BC) ends in the camera's hardware address; ip pins an address.
/// </summary>
public static class GwellStreamUrl
{
    public const string Scheme = "gwell://";

    /// <summary>Gwell models that stream over the home network (Cam OG, Window Cam).</summary>
    public static readonly IReadOnlySet<string> LocalModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "GW_GC1", "GW_WC" };

    public static bool IsGwell(string? address) => address is not null && address.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase);

    public static string Build(string deviceId, string model, string? ip = null)
    {
        var q = new List<string> { "mac=" + Uri.EscapeDataString(deviceId), "model=" + Uri.EscapeDataString(model) };
        if (!string.IsNullOrWhiteSpace(ip)) q.Add("ip=" + Uri.EscapeDataString(ip.Trim()));
        return Scheme + Uri.EscapeDataString(deviceId) + "?" + string.Join("&", q);
    }

    public static string? Ip(string url) => Param(url, "ip");

    /// <summary>"GW_WC_80482CBE98BC" → "80:48:2c:be:98:bc"; null if it doesn't end in one.</summary>
    public static string? HardwareMac(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId) || deviceId.Length < 12) return null;
        var hex = deviceId[^12..];
        if (!hex.All(Uri.IsHexDigit)) return null;
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2))).ToLowerInvariant();
    }

    private static string? Param(string url, string name)
    {
        int qi = url.IndexOf('?');
        if (qi < 0) return null;
        return url[(qi + 1)..].Split('&').Select(p => p.Split('=', 2)).Where(kv => kv.Length == 2 && kv[0] == name).Select(kv => Uri.UnescapeDataString(kv[1])).FirstOrDefault();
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

/// <summary>A short-lived Gwell sign-in for one camera, from Wyze's Mars service.</summary>
public sealed record GwellCredential(string AccessId, string AccessToken);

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

    public const string MarsBase = "https://wyze-mars-service.wyzecam.com";
    // The Wyze app's own identifiers for the Mars service, as in IDisposable/docker-wyze-bridge.
    private const string MarsAppId = "9319141212m2ik";
    private const string MarsSigningSecret = "wyze_app_secret_key_132";
    private const int MarsTtlMinutes = 7 * 24 * 60;

    /// <summary>
    /// Asks Wyze's Mars service for a Gwell sign-in for one camera, which gwell-proxy
    /// uses to open the camera's stream. deviceId is the camera's "mac" (GW_WC_…).
    /// </summary>
    public async Task<GwellCredential> RegisterGwellUserAsync(WyzeSession session, string deviceId, CancellationToken ct = default)
    {
        var nonce = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var body = MarsBody(nonce, _phoneId);
        using var req = new HttpRequestMessage(HttpMethod.Post, MarsBase + "/plugin/mars/v2/regist_gw_user/" + Uri.EscapeDataString(deviceId))
        {
            Content = new ByteArrayContent(body),
        };
        req.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json;charset=utf-8");
        req.Headers.TryAddWithoutValidation("User-Agent", "okhttp/4.7.2");
        req.Headers.TryAddWithoutValidation("access_token", session.AccessToken);
        req.Headers.TryAddWithoutValidation("requestid", Md5Hex(Md5Hex(nonce)));
        req.Headers.TryAddWithoutValidation("signature2", MarsSignature(session.AccessToken, body));
        req.Headers.TryAddWithoutValidation("appid", MarsAppId);

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseGwellCredential(text, (int)resp.StatusCode);
    }

    public static byte[] MarsBody(string nonce, string uniqueId) =>
        JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object> { ["nonce"] = nonce, ["ttl_minutes"] = MarsTtlMinutes, ["unique_id"] = uniqueId });

    /// <summary>HMAC-MD5 of the body, keyed with the hex MD5 of the access token plus the app secret.</summary>
    public static string MarsSignature(string accessToken, byte[] body) =>
        Convert.ToHexString(HMACMD5.HashData(Encoding.UTF8.GetBytes(Md5Hex(accessToken + MarsSigningSecret)), body)).ToLowerInvariant();

    public static GwellCredential ParseGwellCredential(string json, int status = 200)
    {
        JsonObject? o = null;
        try { o = JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { }
        var code = o is null ? null : Str(o, "code");
        if (o is null || status is < 200 or >= 300 || (code is not ("0" or "1")))
            throw new WyzeException("Wyze wouldn't let LiveBackdrop open this camera" + (o is null ? $" (HTTP {status})." : ": " + (Str(o, "msg") ?? code ?? $"HTTP {status}")));
        var data = o["data"] as JsonObject;
        var id = data is null ? null : Str(data, "accessId");
        var token = data is null ? null : Str(data, "accessToken");
        if (id is null || token is null) throw new WyzeException("Wyze didn't send this camera's sign-in details.");
        return new GwellCredential(id, token);
    }

    private static string Md5Hex(string s) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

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
