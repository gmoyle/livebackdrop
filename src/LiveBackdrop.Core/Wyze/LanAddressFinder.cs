using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Core.Wyze;

/// <summary>
/// Finds a device's IPv4 address on the home network from its hardware (MAC)
/// address. Wyze doesn't report Gwell cameras' addresses, and gwell-proxy can't
/// stream without one. Reads the computer's ARP table; if the device isn't there,
/// sends one tiny UDP packet to every address on the local /24 (so the computer
/// asks who has each address) and reads the table again.
/// </summary>
public sealed partial class LanAddressFinder
{
    private readonly ILogger _log;
    private readonly Func<CancellationToken, Task<string>> _readTable;

    public LanAddressFinder(ILogger? log = null, Func<CancellationToken, Task<string>>? readTable = null)
    {
        _log = log ?? NullLogger.Instance;
        _readTable = readTable ?? ReadArpTableAsync;
    }

    /// <summary>The device's address, or null if it didn't answer.</summary>
    public async Task<string?> FindAsync(string mac, CancellationToken ct = default)
    {
        mac = NormalizeMac(mac) ?? throw new ArgumentException("Not a hardware address: " + mac, nameof(mac));
        if (await LookUpAsync(mac, ct).ConfigureAwait(false) is { } known) return known;

        int sent = Sweep();
        if (sent == 0) return null;
        // ARP replies arrive within a few milliseconds; give slow Wi-Fi devices a moment.
        for (int i = 0; i < 4; i++)
        {
            await Task.Delay(500, ct).ConfigureAwait(false);
            if (await LookUpAsync(mac, ct).ConfigureAwait(false) is { } found) return found;
        }
        _log.Info($"{mac} didn't answer on the local network ({sent} addresses tried).");
        return null;
    }

    private async Task<string?> LookUpAsync(string mac, CancellationToken ct)
    {
        try
        {
            var table = ParseArpTable(await _readTable(ct).ConfigureAwait(false));
            return table.TryGetValue(mac, out var ip) ? ip : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Warn("Couldn't read the network's address table: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Hardware address → IPv4 address, from `arp -a` on Windows or `arp -an` on macOS.
    /// Both list one device per line with an IPv4 address and a hardware address
    /// (macOS drops leading zeros, Windows uses dashes); the words around them vary by language.
    /// </summary>
    public static Dictionary<string, string> ParseArpTable(string output)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split('\n'))
        {
            var ip = IpPattern().Match(line);
            var hw = MacPattern().Match(line);
            if (!ip.Success || !hw.Success) continue;
            if (NormalizeMac(hw.Value) is not { } mac || mac is "ff:ff:ff:ff:ff:ff" || mac.StartsWith("01:00:5e", StringComparison.Ordinal)) continue;
            map[mac] = ip.Value;
        }
        return map;
    }

    /// <summary>"80-48-2C-BE-98-BC", "0:11:2:…" or "80482CBE98BC" → "80:48:2c:be:98:bc".</summary>
    public static string? NormalizeMac(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = value.Trim().Split(':', '-');
        if (parts.Length == 1 && parts[0].Length == 12)
            parts = Enumerable.Range(0, 6).Select(i => parts[0].Substring(i * 2, 2)).ToArray();
        if (parts.Length != 6 || parts.Any(p => p.Length is < 1 or > 2 || !p.All(Uri.IsHexDigit))) return null;
        return string.Join(":", parts.Select(p => p.PadLeft(2, '0'))).ToLowerInvariant();
    }

    private static async Task<string> ReadArpTableAsync(CancellationToken ct)
    {
        var psi = new ProcessStartInfo(OperatingSystem.IsWindows() ? "arp" : File.Exists("/usr/sbin/arp") ? "/usr/sbin/arp" : "arp")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add(OperatingSystem.IsWindows() ? "-a" : "-an");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("arp didn't start.");
        var output = await p.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
        await p.WaitForExitAsync(ct).ConfigureAwait(false);
        return output;
    }

    /// <summary>Sends one UDP packet (to the discard port) to every other address on each local /24.</summary>
    private int Sweep()
    {
        int sent = 0;
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        var payload = new byte[] { 0 };
        foreach (var (own, prefix) in LocalNetworks())
        {
            var b = own.GetAddressBytes();
            for (int host = 1; host < 255; host++)
            {
                if (host == b[3]) continue;
                try
                {
                    socket.SendTo(payload, new IPEndPoint(new IPAddress(new[] { b[0], b[1], b[2], (byte)host }), 9));
                    sent++;
                }
                catch (SocketException) { }
            }
            _log.Debug($"Looked for devices on {b[0]}.{b[1]}.{b[2]}.0/24 (interface prefix /{prefix}).");
        }
        return sent;
    }

    /// <summary>The computer's own private IPv4 addresses on networks that are up.</summary>
    private static IEnumerable<(IPAddress Address, int Prefix)> LocalNetworks()
    {
        var seen = new HashSet<string>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            IPInterfaceProperties props;
            try { props = nic.GetIPProperties(); }
            catch (NetworkInformationException) { continue; }
            foreach (var u in props.UnicastAddresses)
            {
                if (u.Address.AddressFamily != AddressFamily.InterNetwork || !IsPrivate(u.Address)) continue;
                var b = u.Address.GetAddressBytes();
                if (!seen.Add($"{b[0]}.{b[1]}.{b[2]}")) continue;
                yield return (u.Address, u.PrefixLength);
            }
        }
    }

    public static bool IsPrivate(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168);
    }

    [GeneratedRegex(@"\b(?:25[0-5]|2[0-4]\d|1?\d?\d)(?:\.(?:25[0-5]|2[0-4]\d|1?\d?\d)){3}\b")]
    private static partial Regex IpPattern();

    [GeneratedRegex(@"\b[0-9A-Fa-f]{1,2}(?:[:-][0-9A-Fa-f]{1,2}){5}\b")]
    private static partial Regex MacPattern();
}
