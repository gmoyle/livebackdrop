using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Core.Discovery;

/// <summary>
/// Finds ONVIF IP cameras on the local network with WS-Discovery: a SOAP
/// "Probe" multicast to 239.255.255.250:3702, collecting "ProbeMatch" replies.
/// Most non-Wyze IP cameras (Reolink, Amcrest, Hikvision, Dahua, Tapo, …) answer.
/// </summary>
public static class OnvifDiscovery
{
    private static readonly IPEndPoint Multicast = new(IPAddress.Parse("239.255.255.250"), 3702);

    public static string BuildProbe(Guid messageId) =>
        $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <e:Envelope xmlns:e="http://www.w3.org/2003/05/soap-envelope" xmlns:w="http://schemas.xmlsoap.org/ws/2004/08/addressing" xmlns:d="http://schemas.xmlsoap.org/ws/2005/04/discovery" xmlns:dn="http://www.onvif.org/ver10/network/wsdl">
          <e:Header>
            <w:MessageID>uuid:{messageId}</w:MessageID>
            <w:To e:mustUnderstand="true">urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To>
            <w:Action e:mustUnderstand="true">http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action>
          </e:Header>
          <e:Body>
            <d:Probe><d:Types>dn:NetworkVideoTransmitter</d:Types></d:Probe>
          </e:Body>
        </e:Envelope>
        """;

    public static async Task<IReadOnlyList<DiscoveredCamera>> DiscoverAsync(TimeSpan listenFor, ILogger? log = null, CancellationToken ct = default)
    {
        var found = new Dictionary<string, DiscoveredCamera>(StringComparer.OrdinalIgnoreCase);
        var probe = Encoding.UTF8.GetBytes(BuildProbe(Guid.NewGuid()));

        // Probe from every IPv4 interface: on multi-homed PCs (VPN, Hyper-V,
        // Docker) the OS default route is often not the camera LAN.
        var locals = LocalIPv4Addresses().DefaultIfEmpty(IPAddress.Any).ToList();
        var tasks = locals.Select(async local =>
        {
            try
            {
                using var udp = new UdpClient(new IPEndPoint(local, 0));
                udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 2);
                await udp.SendAsync(probe, Multicast, ct).ConfigureAwait(false);
                await Task.Delay(150, ct).ConfigureAwait(false);
                await udp.SendAsync(probe, Multicast, ct).ConfigureAwait(false); // UDP: send twice

                using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
                window.CancelAfter(listenFor);
                while (!window.IsCancellationRequested)
                {
                    UdpReceiveResult r;
                    try { r = await udp.ReceiveAsync(window.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                    foreach (var cam in ParseProbeMatches(Encoding.UTF8.GetString(r.Buffer), r.RemoteEndPoint.Address.ToString()))
                        lock (found) found.TryAdd(cam.OnvifServiceUrl ?? cam.Host, cam);
                }
            }
            catch (SocketException ex)
            {
                log?.Debug($"WS-Discovery on {local} failed: {ex.Message}");
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
        return found.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Parses a ProbeMatches SOAP reply. Tolerant of namespace prefixes and missing fields.</summary>
    public static IEnumerable<DiscoveredCamera> ParseProbeMatches(string xml, string fallbackHost)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (System.Xml.XmlException) { yield break; }

        foreach (var match in doc.Descendants().Where(e => e.Name.LocalName == "ProbeMatch"))
        {
            var xaddrs = Child(match, "XAddrs")?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
            // Prefer an IPv4 http endpoint.
            var service = xaddrs.FirstOrDefault(a => Uri.TryCreate(a, UriKind.Absolute, out var u) && u.HostNameType == UriHostNameType.IPv4)
                          ?? xaddrs.FirstOrDefault();
            string host = service is not null && Uri.TryCreate(service, UriKind.Absolute, out var su) ? su.Host : fallbackHost;

            var scopes = (Child(match, "Scopes") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string? name = Scope(scopes, "name");
            string? hardware = Scope(scopes, "hardware");
            string? mfr = Scope(scopes, "mfr") ?? Scope(scopes, "manufacturer");

            string display = name ?? hardware ?? $"IP camera {host}";
            string? details = string.Join(" ", new[] { mfr, hardware }.Where(s => !string.IsNullOrEmpty(s)).Distinct());
            yield return new DiscoveredCamera(display, host, "ONVIF", null, service, string.IsNullOrEmpty(details) ? null : details);
        }
    }

    private static string? Child(XElement e, string localName) =>
        e.Descendants().FirstOrDefault(c => c.Name.LocalName == localName)?.Value.Trim();

    private static string? Scope(IEnumerable<string> scopes, string key)
    {
        var prefix = $"onvif://www.onvif.org/{key}/";
        var s = scopes.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        return s is null ? null : Uri.UnescapeDataString(s[prefix.Length..]).Replace('_', ' ').Trim();
    }

    private static IEnumerable<IPAddress> LocalIPv4Addresses()
    {
        try
        {
            return System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                            && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback
                            && n.SupportsMulticast)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .ToList();
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            return Array.Empty<IPAddress>();
        }
    }
}
