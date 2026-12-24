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

/// <summary>What a saved source is for. Chosen when it's added; the two words the app uses everywhere.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SourceRole
{
    /// <summary>The main camera: the one pointed at you.</summary>
    Main,
    /// <summary>A background: what appears behind you.</summary>
    Background,
}

/// <summary>A camera, stream, video or picture the user has saved, as a main camera or a background.</summary>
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

    /// <summary>Main camera or background. Null only in settings from before roles existed (sorted out on load).</summary>
    public SourceRole? Role { get; set; }

    /// <summary>
    /// A background shown whenever no other background is chosen or one drops (⌃⌥0).
    /// At most one; only a background. Replaces the old separate "fallback image".
    /// </summary>
    public bool IsBackup { get; set; }

    /// <summary>Where this camera came from (e.g. "ONVIF", "Wyze", "manual").</summary>
    public string? Origin { get; set; }

    /// <summary>A camera on this computer rather than a stream or file.</summary>
    public bool IsLocal => Kind is CameraKind.LocalDevice or CameraKind.MacCamera or CameraKind.WindowsCamera;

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
