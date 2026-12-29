using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Sources;

namespace LiveBackdrop.Core.Discovery;

/// <summary>
/// Finds cameras that don't announce themselves, only when the user asks to search: looks at the
/// addresses next to this computer's on its home network for ones that serve video on a web page
/// (ESP32 and similar), or that answer on the port network cameras use (RTSP). Private networks only.
/// </summary>
public static class NetworkCameraScan
{
    private static readonly int[] WebPorts = { 80, 8080 }, RtspPorts = { 554, 8554 };
    private static readonly TimeSpan Connect = TimeSpan.FromMilliseconds(700), Overall = TimeSpan.FromSeconds(20);

    public static Task<IReadOnlyList<DiscoveredCamera>> ScanAsync(CancellationToken ct) => ScanAsync(Neighbours(), WebPorts, RtspPorts, ct);

    /// <param name="connect">For tests: how long a device gets to answer at all.</param>
    public static async Task<IReadOnlyList<DiscoveredCamera>> ScanAsync(IReadOnlyList<IPAddress> hosts, int[] webPorts, int[] rtspPorts, CancellationToken ct, TimeSpan? connect = null)
    {
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overall.CancelAfter(Overall);
        using var connects = new SemaphoreSlim(128);
        using var pages = new SemaphoreSlim(8);
        var found = await Task.WhenAll(hosts.Select(async host =>
        {
            try
            {
                var open = await Task.WhenAll(webPorts.Concat(rtspPorts).Select(p => IsOpenAsync(host, p, connect ?? Connect, connects, overall.Token))).ConfigureAwait(false);
                for (int i = 0; i < webPorts.Length; i++)
                {
                    if (!open[i]) continue;
                    var page = new UriBuilder("http", host.ToString(), webPorts[i]).Uri.AbsoluteUri.TrimEnd('/');
                    await pages.WaitAsync(overall.Token).ConfigureAwait(false);
                    try
                    {
                        if (await StreamFinder.FindAsync(page, overall.Token, openOnly: true).ConfigureAwait(false) is not null)
                            return new DiscoveredCamera($"Camera at {host}", host.ToString(), "scan", page, Details: "Video on its web page", Kind: CameraKind.Http);
                    }
                    finally { pages.Release(); }
                }
                for (int i = 0; i < rtspPorts.Length; i++)
                    if (open[webPorts.Length + i])
                        return new DiscoveredCamera($"Camera at {host}", $"{host}:{rtspPorts[i]}", "scan", Details: "Needs the rest of its address");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { /* out of time: the others still count */ }
            return null;
        })).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return found.OfType<DiscoveredCamera>().ToList();
    }

    private static async Task<bool> IsOpenAsync(IPAddress host, int port, TimeSpan connect, SemaphoreSlim atOnce, CancellationToken ct)
    {
        await atOnce.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(connect);
            using var tcp = new TcpClient(host.AddressFamily);
            await tcp.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException || (ex is OperationCanceledException && !ct.IsCancellationRequested)) { return false; }
        finally { atOnce.Release(); }
    }

    /// <summary>The up to 254 addresses around each of this computer's own, without itself and the router.</summary>
    private static IReadOnlyList<IPAddress> Neighbours()
    {
        try
        {
            var mine = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211)
                .Select(n => n.GetIPProperties())
                .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork)) // a real network, not Hyper-V's or Docker's
                .ToList();
            var skip = mine.SelectMany(p => p.UnicastAddresses.Select(a => a.Address).Concat(p.GatewayAddresses.Select(g => g.Address))).ToHashSet();
            return mine.SelectMany(p => p.UnicastAddresses.Select(a => a.Address)).Where(IsPrivate).SelectMany(Around).Distinct().Where(a => !skip.Contains(a)).ToList();
        }
        catch (NetworkInformationException) { return Array.Empty<IPAddress>(); }
    }

    /// <summary>The 254 addresses that share this one's first three numbers.</summary>
    public static IEnumerable<IPAddress> Around(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return Enumerable.Range(1, 254).Select(last => new IPAddress(new[] { b[0], b[1], b[2], (byte)last }));
    }

    public static bool IsPrivate(IPAddress address) => address.AddressFamily == AddressFamily.InterNetwork
        && address.GetAddressBytes() is var b && (b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and < 32) || (b[0] == 192 && b[1] == 168));
}
