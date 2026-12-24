using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Core.Wyze;

/// <summary>
/// Streams Wyze's Gwell cameras (Cam OG, Window Cam) through a bundled copy of
/// gwell-proxy (AGPL-3.0, from IDisposable/docker-wyze-bridge), run as a separate
/// process. gwell-proxy speaks the cameras' protocol and serves each one as an
/// MPEG-TS stream on 127.0.0.1. It asks its host three things, over a small HTTP
/// "shim" this class serves on 127.0.0.1 behind a random path: which cameras exist,
/// each one's address on the home network, and a short-lived Wyze sign-in for each.
/// Video goes straight from the camera to this computer, not through Wyze's cloud.
/// </summary>
public sealed class GwellHost : IStreamRelay, IDisposable
{
    public const string ExecutableName = "gwell-proxy";

    private readonly string _exe;
    private readonly Func<string, CancellationToken, Task<GwellCredential>> _mint;
    private readonly Func<string, CancellationToken, Task<string?>> _findIp;
    private readonly ILogger _log;
    private readonly SemaphoreSlim _startLock = new(1, 1);
    private readonly ConcurrentDictionary<string, Camera> _cameras = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (GwellCredential Credential, DateTime Expires)> _credentials = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    private readonly CancellationTokenSource _stop = new();
    private TcpListener? _shim;
    private Process? _process;

    private sealed class Camera
    {
        public required string Id { get; init; }
        public required string StreamName { get; init; }
        public string? PinnedIp { get; set; }
        public string? LastIp { get; set; }
        public DateTime LastLookupUtc { get; set; }
    }

    /// <param name="mint">Gets a Gwell sign-in for a camera id from the Wyze account.</param>
    /// <param name="findIp">Finds a camera's address from its id; defaults to <see cref="LanAddressFinder"/>.</param>
    public GwellHost(string executablePath, Func<string, CancellationToken, Task<GwellCredential>> mint,
                     ILogger? log = null, Func<string, CancellationToken, Task<string?>>? findIp = null)
    {
        _exe = executablePath;
        _mint = mint;
        _log = log ?? NullLogger.Instance;
        var finder = new LanAddressFinder(_log);
        _findIp = findIp ?? ((id, ct) => GwellStreamUrl.HardwareMac(id) is { } mac ? finder.FindAsync(mac, ct) : Task.FromResult<string?>(null));
    }

    /// <summary>Next to the app (bundled), then PATH.</summary>
    public static string? Find()
    {
        var name = OperatingSystem.IsWindows() ? ExecutableName + ".exe" : ExecutableName;
        foreach (var dir in new[] { AppContext.BaseDirectory, Path.Combine(AppContext.BaseDirectory, "tools") })
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { var p = Path.Combine(dir.Trim('"'), name); if (File.Exists(p)) return p; }
            catch (ArgumentException) { }
        }
        return null;
    }

    public int ShimPort { get; private set; }
    public int StreamPort { get; private set; }
    public string ShimUrl => $"http://127.0.0.1:{ShimPort}/{_secret}";
    public bool IsRunning => _process is { HasExited: false };

    /// <summary>Registers a gwell:// camera and returns the local URL its video is served at.</summary>
    public async Task<string> PrepareAsync(string name, string source, CancellationToken ct)
    {
        var id = (WyzeStreamUrl.Mac(source) ?? "").ToUpperInvariant();
        if (GwellStreamUrl.HardwareMac(id) is null) throw new InvalidOperationException("This Gwell camera's saved details are incomplete. Add it again from your Wyze account.");

        var cam = _cameras.GetOrAdd(id, _ => new Camera { Id = id, StreamName = name });
        cam.PinnedIp = GwellStreamUrl.Ip(source);
        // Look the address up now, so a camera that isn't on this network fails with a clear message.
        if (await AddressAsync(cam, ct).ConfigureAwait(false) is null)
            throw new InvalidOperationException("LiveBackdrop couldn't find this camera on your network. Check it's online in the Wyze app and on the same network as this computer.");

        await EnsureRunningAsync(ct).ConfigureAwait(false);
        return $"http://127.0.0.1:{StreamPort}/stream/{Uri.EscapeDataString(id)}";
    }

    private async Task<string?> AddressAsync(Camera cam, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(cam.PinnedIp)) return cam.PinnedIp;
        // A recent answer is good enough; addresses change rarely, and a lookup can take seconds.
        if (cam.LastIp is not null && DateTime.UtcNow - cam.LastLookupUtc < TimeSpan.FromMinutes(2)) return cam.LastIp;
        var ip = await _findIp(cam.Id, ct).ConfigureAwait(false);
        cam.LastLookupUtc = DateTime.UtcNow;
        if (ip is not null && ip != cam.LastIp) _log.Info($"Gwell camera {cam.StreamName} is at {ip}.");
        return cam.LastIp = ip ?? cam.LastIp;
    }

    public async Task EnsureRunningAsync(CancellationToken ct = default)
    {
        await _startLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            StartShim();
            if (IsRunning && await IsListeningAsync(StreamPort, ct).ConfigureAwait(false)) return;
            StopProcess();
            StreamPort = FreePort();
            var psi = new ProcessStartInfo(_exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in new[] { "--shim-url", ShimUrl, "--listen", $"127.0.0.1:{StreamPort}", "--deadman-timeout", "30s",
                                      // It doubles this after a failed first try; its default (10 s) made that a 20 s wait.
                                      "--reconnect-delay", "2s" })
                psi.ArgumentList.Add(a);
            var p = Process.Start(psi) ?? throw new InvalidOperationException("gwell-proxy did not start.");
            p.OutputDataReceived += (_, e) => LogHelperLine(e.Data);
            p.ErrorDataReceived += (_, e) => LogHelperLine(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _process = p;
            _log.Info($"gwell-proxy started (pid {p.Id}, port {StreamPort})");

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (p.HasExited) throw new InvalidOperationException($"gwell-proxy exited during start (code {p.ExitCode}). See the log for details.");
                if (await IsListeningAsync(StreamPort, ct).ConfigureAwait(false)) return;
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            throw new TimeoutException("gwell-proxy didn't start within 10 seconds.");
        }
        finally { _startLock.Release(); }
    }

    private static readonly string[] Telling =
        { "Starting stream", "session lasted", "Stream error", "Discovery failed", "Re-discovery", "Token fetch failed", "Token parse failed", "panic" };

    /// <summary>Whether one of gwell-proxy's lines says how a connection went; the rest is packet-level detail.</summary>
    public static bool IsTelling(string line) => Telling.Any(t => line.Contains(t, StringComparison.OrdinalIgnoreCase));

    private void LogHelperLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var text = "[gwell] " + Redactor.Text(line.Replace(_secret, Redactor.Removed));
        if (IsTelling(line)) _log.Info(text); else _log.Debug(text);
    }

    // ---- The shim gwell-proxy calls ------------------------------------

    private void StartShim()
    {
        if (_shim is not null) return;
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        _shim = l;
        ShimPort = ((IPEndPoint)l.LocalEndpoint).Port;
        _ = Task.Run(() => AcceptLoopAsync(l, _stop.Token));
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
            catch (Exception) when (ct.IsCancellationRequested) { return; }
            catch (SocketException) { continue; }
            catch (ObjectDisposedException) { return; }
            _ = Task.Run(() => ServeAsync(client, ct));
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        try
        {
            var stream = client.GetStream();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var target = await ReadRequestTargetAsync(stream, timeout.Token).ConfigureAwait(false);
            var (status, body) = target is null ? (400, Error("bad request")) : await HandleAsync(target, timeout.Token).ConfigureAwait(false);
            var bytes = Encoding.UTF8.GetBytes(body);
            var head = $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), timeout.Token).ConfigureAwait(false);
            await stream.WriteAsync(bytes, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException) { }
    }

    /// <summary>Reads the request head and returns its target ("/secret/Camera/…?…").</summary>
    private static async Task<string?> ReadRequestTargetAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[8192];
        int len = 0;
        while (len < buf.Length)
        {
            int n = await stream.ReadAsync(buf.AsMemory(len), ct).ConfigureAwait(false);
            if (n == 0) break;
            len += n;
            if (buf.AsSpan(0, len).IndexOf("\r\n\r\n"u8) >= 0) break;
        }
        var line = Encoding.ASCII.GetString(buf, 0, len).Split("\r\n", 2)[0].Split(' ');
        return line.Length >= 2 && line[0] == "GET" ? line[1] : null;
    }

    /// <summary>Answers one shim request; public so tests can call it without a socket.</summary>
    public async Task<(int Status, string Body)> HandleAsync(string target, CancellationToken ct)
    {
        int qi = target.IndexOf('?');
        var path = qi < 0 ? target : target[..qi];
        var query = qi < 0 ? "" : target[(qi + 1)..];
        var prefix = "/" + _secret + "/Camera/";
        if (!path.StartsWith(prefix, StringComparison.Ordinal)) return (404, Error("not found"));
        var action = path[prefix.Length..];

        if (action == "CameraList")
            return (200, JsonSerializer.Serialize(_cameras.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray()));

        var id = query.Split('&').Select(p => p.Split('=', 2)).Where(kv => kv.Length == 2 && kv[0] == "deviceId").Select(kv => Uri.UnescapeDataString(kv[1])).FirstOrDefault();
        if (string.IsNullOrEmpty(id)) return (400, Error("deviceId required"));
        if (!_cameras.TryGetValue(id, out var cam)) return (404, Error("no Gwell camera " + id));

        switch (action)
        {
            case "DeviceInfo":
                var ip = await AddressAsync(cam, ct).ConfigureAwait(false) ?? "";
                return (200, JsonSerializer.Serialize(new Dictionary<string, string> { ["cameraId"] = cam.Id, ["streamName"] = cam.StreamName, ["lanIp"] = ip }));

            case "CameraToken":
                try
                {
                    var cred = await CredentialAsync(cam.Id, ct).ConfigureAwait(false);
                    return (200, JsonSerializer.Serialize(new Dictionary<string, string> { ["accessId"] = cred.AccessId, ["accessToken"] = cred.AccessToken }));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _log.Warn($"Couldn't get a Wyze sign-in for {cam.StreamName}: {ex.Message}");
                    return (502, Error(ex.Message));
                }

            default:
                return (404, Error("not found"));
        }
    }

    /// <summary>Wyze's sign-ins last a week; reuse one for a day rather than asking Wyze on every reconnect.</summary>
    private async Task<GwellCredential> CredentialAsync(string id, CancellationToken ct)
    {
        if (_credentials.TryGetValue(id, out var c) && c.Expires > DateTime.UtcNow) return c.Credential;
        var cred = await _mint(id, ct).ConfigureAwait(false);
        _credentials[id] = (cred, DateTime.UtcNow.AddDays(1));
        return cred;
    }

    /// <summary>Drops a cached sign-in, e.g. after the Wyze account changes.</summary>
    public void ForgetCredentials() => _credentials.Clear();

    private static string Error(string message) => JsonSerializer.Serialize(new Dictionary<string, string> { ["error"] = message });

    // ---- Helpers --------------------------------------------------------

    private static async Task<bool> IsListeningAsync(int port, CancellationToken ct)
    {
        if (port == 0) return false;
        using var c = new TcpClient();
        try
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
            t.CancelAfter(500);
            await c.ConnectAsync(IPAddress.Loopback, port, t.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return false; }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try { return ((IPEndPoint)l.LocalEndpoint).Port; }
        finally { l.Stop(); }
    }

    private void StopProcess()
    {
        var p = _process;
        _process = null;
        if (p is null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        p.Dispose();
    }

    public void Dispose()
    {
        _stop.Cancel();
        StopProcess();
        try { _shim?.Stop(); } catch (SocketException) { }
        _shim = null;
        _stop.Dispose();
        _startLock.Dispose();
    }
}
