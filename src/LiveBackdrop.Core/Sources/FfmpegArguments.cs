using LiveBackdrop.Core.Config;

namespace LiveBackdrop.Core.Sources;

/// <summary>What the decoder should produce.</summary>
public sealed record DecodeTarget(int Width, int Height, int Fps, bool Mirror = false);

/// <summary>
/// Builds ffmpeg argument lists (one element per argv entry, so nothing ever
/// needs shell quoting). Every source is normalised to the output size by
/// scaling to cover and centre-cropping, so the compositor never has to resize.
/// </summary>
public static class FfmpegArguments
{
    /// <summary>The virtual camera we publish to. Never offer it as an input: it would feed back on itself.</summary>
    public static readonly string[] OwnOutputDeviceNames = { "OBS Virtual Camera", "OBS-Camera", "LiveBackdrop" };

    public static List<string> ForStream(CameraDefinition camera, string resolvedAddress, DecodeTarget target)
    {
        var a = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error" };

        switch (camera.Kind)
        {
            case CameraKind.Rtsp:
                // Low-latency input: don't buffer, drop late frames rather than drift.
                a.AddRange(new[] { "-fflags", "nobuffer", "-flags", "low_delay" });
                if (camera.RtspOverTcp) a.AddRange(new[] { "-rtsp_transport", "tcp" });
                a.AddRange(new[] { "-timeout", "5000000" }); // socket timeout, µs
                a.AddRange(new[] { "-i", resolvedAddress });
                break;

            case CameraKind.Http:
                // Not -reconnect_streamed: given a web page, ffmpeg would then ask for it again at its end, for ever and
                // without a pause. A stream that drops is reopened by ResilientFrameSource.
                a.AddRange(new[] { "-fflags", "nobuffer", "-user_agent", WebAgent.Name, "-reconnect", "1", "-reconnect_delay_max", "5" });
                a.AddRange(new[] { "-i", resolvedAddress });
                break;

            case CameraKind.LocalDevice:
                if (OperatingSystem.IsWindows())
                    a.AddRange(new[] { "-f", "dshow", "-rtbufsize", "128M", "-i", "video=" + resolvedAddress });
                else if (OperatingSystem.IsMacOS())
                    a.AddRange(new[] { "-f", "avfoundation", "-framerate", target.Fps.ToString(), "-i", resolvedAddress });
                else
                    a.AddRange(new[] { "-f", "v4l2", "-i", resolvedAddress });
                break;

            case CameraKind.File:
                if (IsStillImage(resolvedAddress)) a.AddRange(new[] { "-loop", "1" });
                else a.AddRange(new[] { "-stream_loop", "-1" });
                a.AddRange(new[] { "-re", "-i", resolvedAddress });
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(camera), camera.Kind, "This camera kind is decoded through a relay, not directly.");
        }

        a.AddRange(Output(target));
        return a;
    }

    /// <summary>Decode a single still image (for the fallback background).</summary>
    public static List<string> ForSingleImage(string path, int width, int height)
    {
        var a = new List<string> { "-hide_banner", "-nostdin", "-loglevel", "error", "-i", path, "-frames:v", "1" };
        a.AddRange(Output(new DecodeTarget(width, height, 0)));
        return a;
    }

    public static List<string> ListWindowsDevices() =>
        new() { "-hide_banner", "-nostdin", "-list_devices", "true", "-f", "dshow", "-i", "dummy" };

    public static string VideoFilter(DecodeTarget t)
    {
        var parts = new List<string>();
        if (t.Fps > 0) parts.Add($"fps={t.Fps}");
        parts.Add($"scale={t.Width}:{t.Height}:force_original_aspect_ratio=increase");
        parts.Add($"crop={t.Width}:{t.Height}");
        if (t.Mirror) parts.Add("hflip");
        parts.Add("format=bgra");
        return string.Join(",", parts);
    }

    public static bool IsStillImage(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".webp" or ".tif" or ".tiff";

    private static IEnumerable<string> Output(DecodeTarget t) => new[]
    {
        "-an", "-sn", "-dn",
        "-vf", VideoFilter(t),
        "-pix_fmt", "bgra",
        "-f", "rawvideo",
        "pipe:1",
    };

    /// <summary>Puts credentials into a URL's user-info part (percent-encoded), unless it already has some.</summary>
    public static string WithCredentials(string url, string? username, string? password)
    {
        if (string.IsNullOrEmpty(username)) return url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !string.IsNullOrEmpty(uri.UserInfo)) return url;
        var b = new UriBuilder(uri)
        {
            UserName = Uri.EscapeDataString(username),
            Password = string.IsNullOrEmpty(password) ? "" : Uri.EscapeDataString(password),
        };
        // UriBuilder adds a default port when the original had none; keep the original form.
        var result = b.Uri.GetComponents(UriComponents.AbsoluteUri, UriFormat.UriEscaped);
        return result;
    }

    /// <summary>Hides the password in a URL for logs and the UI.</summary>
    public static string Redact(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.UserInfo)) return url;
        var user = uri.UserInfo.Split(':')[0];
        return url.Replace(uri.UserInfo + "@", user + ":***@", StringComparison.Ordinal);
    }
}
