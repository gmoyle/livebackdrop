using System.Net.Http.Json;
using System.Text.Json;

namespace LiveBackdrop.Core.Discovery;

/// <summary>
/// Finds Wyze cameras through <see href="https://github.com/mrlt8/docker-wyze-bridge">docker-wyze-bridge</see>,
/// which signs in to the Wyze account, pulls each camera's stream over the
/// local network and republishes it as RTSP. Wyze cameras do not offer
/// ONVIF and the official RTSP firmware has been discontinued for most models,
/// so the bridge is the dependable way to get a Wyze feed.
/// </summary>
public static class WyzeBridgeDiscovery
{
    public const int DefaultRtspPort = 8554;

    public static async Task<IReadOnlyList<DiscoveredCamera>> DiscoverAsync(HttpClient http, string bridgeUrl, string? apiKey = null, CancellationToken ct = default)
    {
        var baseUri = new Uri(bridgeUrl.TrimEnd('/') + "/");
        var api = new Uri(baseUri, "api" + (string.IsNullOrEmpty(apiKey) ? "" : "?api=" + Uri.EscapeDataString(apiKey)));
        using var resp = await http.GetAsync(api, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return Parse(json, baseUri.Host);
    }

    /// <summary>
    /// Parses the bridge's <c>/api</c> response. The format has changed between
    /// bridge versions (an object keyed by camera, or an array), so this reads
    /// whichever shape it gets and only relies on a few common fields.
    /// </summary>
    public static IReadOnlyList<DiscoveredCamera> Parse(string json, string bridgeHost)
    {
        var list = new List<DiscoveredCamera>();
        using var doc = JsonDocument.Parse(json);
        IEnumerable<(string? key, JsonElement value)> items = doc.RootElement.ValueKind switch
        {
            JsonValueKind.Object when doc.RootElement.TryGetProperty("cameras", out var cams) => Enumerate(cams),
            _ => Enumerate(doc.RootElement),
        };

        foreach (var (key, cam) in items)
        {
            if (cam.ValueKind != JsonValueKind.Object) continue;
            string? uriName = Str(cam, "name_uri") ?? Str(cam, "uri") ?? key;
            string? nickname = Str(cam, "nickname") ?? Str(cam, "name") ?? uriName;
            if (uriName is null && Str(cam, "rtsp_url") is null) continue;
            if (cam.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.False) continue;

            string rtsp = Str(cam, "rtsp_url") ?? $"rtsp://{bridgeHost}:{DefaultRtspPort}/{uriName}";
            // The bridge reports its own container hostname in some setups; swap in the address we reached it on.
            if (Uri.TryCreate(rtsp, UriKind.Absolute, out var ru) && (ru.Host is "localhost" or "0.0.0.0" or "127.0.0.1") && bridgeHost is not ("localhost" or "127.0.0.1"))
                rtsp = new UriBuilder(ru) { Host = bridgeHost }.Uri.ToString();

            string? model = Str(cam, "product_model") ?? Str(cam, "model_name");
            list.Add(new DiscoveredCamera($"Wyze – {nickname}", bridgeHost, "wyze-bridge", rtsp, null, model));
        }
        return list;
    }

    private static IEnumerable<(string?, JsonElement)> Enumerate(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().Select(p => ((string?)p.Name, p.Value)),
        JsonValueKind.Array => e.EnumerateArray().Select(v => ((string?)null, v)),
        _ => Enumerable.Empty<(string?, JsonElement)>(),
    };

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
}
