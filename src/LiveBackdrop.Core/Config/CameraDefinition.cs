using System.Text.Json.Serialization;

namespace LiveBackdrop.Core.Config;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CameraKind
{
    /// <summary>A camera attached to this computer (webcam, capture card). Address is the device name.</summary>
    LocalDevice,
    /// <summary>An RTSP stream (ONVIF IP cameras, NVRs, Wyze RTSP firmware…).</summary>
    Rtsp,
    /// <summary>An HTTP/HTTPS stream FFmpeg can open (MJPEG, HLS, …).</summary>
    Http,
    /// <summary>A local video or image file, looped.</summary>
    File,
    /// <summary>
    /// A Wyze camera streamed directly over the local network. Address is the
    /// wyze:// source without its key; the key (enr) is kept encrypted in
    /// <see cref="CameraDefinition.ProtectedPassword"/>.
    /// </summary>
    Wyze,
    /// <summary>
    /// A camera that Windows' own camera system (Media Foundation) offers but
    /// DirectShow doesn't, such as network cameras added under Settings → Cameras.
    /// Address is the Windows device id; the app captures it itself, not through ffmpeg.
    /// </summary>
    WindowsCamera,
    /// <summary>
    /// A camera macOS offers (built-in, USB, Continuity Camera). Address is its
    /// AVFoundation unique ID; the Mac app captures it itself.
    /// </summary>
    MacCamera,
}

/// <summary>A camera the user has saved. Used for both foreground and background roles.</summary>
public sealed class CameraDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public CameraKind Kind { get; set; }

    /// <summary>Device name, stream URL or file path, depending on <see cref="Kind"/>.</summary>
    public string Address { get; set; } = "";

    public string? Username { get; set; }

    /// <summary>
    /// Password as stored on disk. The app protects it with Windows DPAPI via
    /// <see cref="ISecretProtector"/>; never write a raw password here.
    /// </summary>
    public string? ProtectedPassword { get; set; }

    /// <summary>RTSP over TCP is far more reliable through Wi-Fi and NAT than UDP.</summary>
    public bool RtspOverTcp { get; set; } = true;

    /// <summary>Where this camera came from (e.g. "ONVIF", "Wyze", "manual").</summary>
    public string? Origin { get; set; }

    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Address : Name;

    public CameraDefinition Clone() => (CameraDefinition)MemberwiseClone();
}

/// <summary>Encrypts secrets at rest. The Windows app supplies a DPAPI implementation.</summary>
public interface ISecretProtector
{
    string Protect(string plain);
    string Unprotect(string protectedValue);
}

/// <summary>Stores secrets as-is. Only for tests and non-Windows tooling.</summary>
public sealed class PlainTextSecretProtector : ISecretProtector
{
    public static PlainTextSecretProtector Instance { get; } = new();
    public string Protect(string plain) => plain;
    public string Unprotect(string protectedValue) => protectedValue;
}
