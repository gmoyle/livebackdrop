using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace LiveBackdrop.Core.Discovery;

/// <summary>
/// Just enough ONVIF to turn a discovered device into an RTSP URL:
/// GetCapabilities → media service, GetProfiles → first profile,
/// GetStreamUri → RTSP. Authenticates with WS-Security UsernameToken digest.
/// </summary>
public sealed class OnvifClient
{
    private readonly HttpClient _http;
    public OnvifClient(HttpClient http) => _http = http;

    private const string Tds = "http://www.onvif.org/ver10/device/wsdl";
    private const string Trt = "http://www.onvif.org/ver10/media/wsdl";
    private const string Tt = "http://www.onvif.org/ver10/schema";

    /// <summary>Returns the RTSP URL of the device's first (usually main) profile, with credentials embedded.</summary>
    public async Task<string> GetStreamUriAsync(string deviceServiceUrl, string? username, string? password, CancellationToken ct = default)
    {
        var caps = await CallAsync(deviceServiceUrl,
            $"<tds:GetCapabilities xmlns:tds=\"{Tds}\"><tds:Category>Media</tds:Category></tds:GetCapabilities>",
            username, password, ct).ConfigureAwait(false);
        var mediaUrl = ParseMediaServiceUrl(caps) ?? deviceServiceUrl;

        var profiles = await CallAsync(mediaUrl, $"<trt:GetProfiles xmlns:trt=\"{Trt}\"/>", username, password, ct).ConfigureAwait(false);
        var token = ParseFirstProfileToken(profiles) ?? throw new InvalidOperationException("The camera reported no media profiles.");

        var body = $"""
            <trt:GetStreamUri xmlns:trt="{Trt}" xmlns:tt="{Tt}">
              <trt:StreamSetup><tt:Stream>RTP-Unicast</tt:Stream><tt:Transport><tt:Protocol>RTSP</tt:Protocol></tt:Transport></trt:StreamSetup>
              <trt:ProfileToken>{System.Security.SecurityElement.Escape(token)}</trt:ProfileToken>
            </trt:GetStreamUri>
            """;
        var uriXml = await CallAsync(mediaUrl, body, username, password, ct).ConfigureAwait(false);
        var uri = ParseStreamUri(uriXml) ?? throw new InvalidOperationException("The camera did not return a stream URL.");
        return Sources.FfmpegArguments.WithCredentials(uri, username, password);
    }

    private async Task<string> CallAsync(string url, string body, string? user, string? pass, CancellationToken ct)
    {
        var envelope = BuildEnvelope(body, user, pass, DateTime.UtcNow, RandomNumberGenerator.GetBytes(16));
        using var content = new StringContent(envelope, Encoding.UTF8, "application/soap+xml");
        using var resp = await _http.PostAsync(url, content, ct).ConfigureAwait(false);
        var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            var fault = ParseFault(text);
            if (resp.StatusCode is System.Net.HttpStatusCode.Unauthorized || (fault?.Contains("NotAuthorized", StringComparison.OrdinalIgnoreCase) ?? false))
                throw new UnauthorizedAccessException("The camera rejected the username or password.");
            throw new HttpRequestException($"ONVIF call failed ({(int)resp.StatusCode}): {fault ?? resp.ReasonPhrase}");
        }
        return text;
    }

    public static string BuildEnvelope(string body, string? user, string? pass, DateTime createdUtc, byte[] nonce)
    {
        string header = "";
        if (!string.IsNullOrEmpty(user))
        {
            string created = createdUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
            string digest = PasswordDigest(nonce, created, pass ?? "");
            header = $"""
                <s:Header>
                  <wsse:Security xmlns:wsse="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd" xmlns:wsu="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd">
                    <wsse:UsernameToken>
                      <wsse:Username>{System.Security.SecurityElement.Escape(user)}</wsse:Username>
                      <wsse:Password Type="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest">{digest}</wsse:Password>
                      <wsse:Nonce EncodingType="http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary">{Convert.ToBase64String(nonce)}</wsse:Nonce>
                      <wsu:Created>{created}</wsu:Created>
                    </wsse:UsernameToken>
                  </wsse:Security>
                </s:Header>
                """;
        }
        return $"""<?xml version="1.0" encoding="UTF-8"?><s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope">{header}<s:Body>{body}</s:Body></s:Envelope>""";
    }

    /// <summary>WS-Security: Base64(SHA1(nonce + created + password)).</summary>
    public static string PasswordDigest(byte[] nonce, string created, string password)
    {
        var c = Encoding.UTF8.GetBytes(created);
        var p = Encoding.UTF8.GetBytes(password);
        var all = new byte[nonce.Length + c.Length + p.Length];
        nonce.CopyTo(all, 0);
        c.CopyTo(all, nonce.Length);
        p.CopyTo(all, nonce.Length + c.Length);
        return Convert.ToBase64String(SHA1.HashData(all));
    }

    public static string? ParseMediaServiceUrl(string xml) =>
        Find(xml, e => e.Name.LocalName == "Media" && e.Parent?.Name.LocalName == "Capabilities")
            ?.Elements().FirstOrDefault(x => x.Name.LocalName == "XAddr")?.Value.Trim();

    public static string? ParseFirstProfileToken(string xml) =>
        Find(xml, e => e.Name.LocalName == "Profiles")?.Attribute("token")?.Value;

    public static string? ParseStreamUri(string xml) =>
        Find(xml, e => e.Name.LocalName == "Uri" && e.Parent?.Name.LocalName == "MediaUri")?.Value.Trim();

    public static string? ParseFault(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            var reason = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Text")?.Value;
            var sub = doc.Descendants().Where(e => e.Name.LocalName == "Value").Select(e => e.Value).LastOrDefault();
            return string.Join(" ", new[] { sub, reason }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        catch (System.Xml.XmlException) { return null; }
    }

    private static XElement? Find(string xml, Func<XElement, bool> predicate)
    {
        try { return XDocument.Parse(xml).Descendants().FirstOrDefault(predicate); }
        catch (System.Xml.XmlException) { return null; }
    }
}
