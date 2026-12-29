using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LiveBackdrop.Core.Tests;

/// <summary>A tiny camera web server on this computer. Anything it wasn't given is a 404.</summary>
public sealed class FakeCamera : IDisposable
{
    public enum Auth { None, Basic, Digest }
    public const string User = "me", Password = "s3cret";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    public string Address { get; }
    public Auth SignIn { get; init; }
    /// <summary>Paths starting with this want the sign-in.</summary>
    public string Locked { get; init; } = "/";

    public FakeCamera(params (string Path, string Type, string Body)[] pages)
    {
        _listener.Start();
        Address = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/";
        _ = Task.Run(async () =>
        {
            try
            {
                while (true) _ = AnswerAsync(await _listener.AcceptTcpClientAsync(), pages);
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException) { }
        });
    }

    /// <summary>Two seconds of plain blue as MJPEG, one byte per character.</summary>
    public static async Task<string> VideoAsync(string ffmpeg)
    {
        var clip = Path.Combine(Path.GetTempPath(), $"lb-page-{Guid.NewGuid():N}.mjpeg");
        try
        {
            using (var make = System.Diagnostics.Process.Start(ffmpeg, new[] { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=c=0x3366CC:s=320x240:r=10", "-frames:v", "20", "-f", "mpjpeg", clip })!)
                await make.WaitForExitAsync();
            return Encoding.Latin1.GetString(await File.ReadAllBytesAsync(clip));
        }
        finally { File.Delete(clip); }
    }

    private async Task AnswerAsync(TcpClient client, (string Path, string Type, string Body)[] pages)
    {
        using var c = client;
        try
        {
            using var reader = new StreamReader(c.GetStream(), Encoding.ASCII, leaveOpen: true);
            var path = (await reader.ReadLineAsync())?.Split(' ')[1];
            string? line, sentSignIn = null;
            while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                if (line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase)) sentSignIn = line[14..].Trim();
            var page = pages.FirstOrDefault(p => p.Path == path);
            var reply = SignIn != Auth.None && path?.StartsWith(Locked) == true && !Accepts(sentSignIn)
                ? $"HTTP/1.1 401 Unauthorized\r\nWWW-Authenticate: {(SignIn == Auth.Basic ? "Basic realm=\"cam\"" : "Digest realm=\"cam\", nonce=\"abc123\", qop=\"auth\"")}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                : page.Path is null
                ? "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                : $"HTTP/1.1 200 OK\r\nContent-Type: {page.Type}\r\nContent-Length: {page.Body.Length}\r\nConnection: close\r\n\r\n{page.Body}";
            await c.GetStream().WriteAsync(Encoding.Latin1.GetBytes(reply));
        }
        catch (IOException) { }
    }

    private bool Accepts(string? sent)
    {
        if (sent is null) return false;
        if (SignIn == Auth.Basic) return sent == "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes($"{User}:{Password}"));
        string Part(string name) => Regex.Match(sent, $@"\b{name}=""?([^"",]*)").Groups[1].Value;
        static string Md5(string s) => Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes(s))).ToLowerInvariant();
        return sent.StartsWith("Digest ") && Part("response") ==
            Md5($"{Md5($"{User}:cam:{Password}")}:abc123:{Part("nc")}:{Part("cnonce")}:auth:{Md5($"GET:{Part("uri")}")}");
    }

    public void Dispose() => _listener.Stop();
}
