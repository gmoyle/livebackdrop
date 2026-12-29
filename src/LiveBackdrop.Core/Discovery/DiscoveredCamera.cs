using LiveBackdrop.Core.Config;

namespace LiveBackdrop.Core.Discovery;

/// <summary>A camera found on the network or on this computer, not yet saved.</summary>
/// <param name="Name">Friendly name.</param>
/// <param name="Host">IP or host name.</param>
/// <param name="Origin">"ONVIF", …</param>
/// <param name="StreamUrl">Its address when known (for a camera on this computer, what opens it); ONVIF devices need credentials before it can be resolved.</param>
/// <param name="OnvifServiceUrl">ONVIF device-service endpoint, for resolving the stream URL.</param>
/// <param name="Details">Model, firmware or other descriptive text.</param>
public sealed record DiscoveredCamera(
    string Name,
    string Host,
    string Origin,
    string? StreamUrl = null,
    string? OnvifServiceUrl = null,
    string? Details = null,
    CameraKind Kind = CameraKind.Rtsp)
{
    public bool NeedsStreamResolution => StreamUrl is null && OnvifServiceUrl is not null;

    /// <summary>It answers like a camera, but only its owner knows the rest of the address.</summary>
    public bool NeedsAddress => StreamUrl is null && OnvifServiceUrl is null;

    public CameraDefinition ToDefinition() => new()
    {
        Name = Name,
        Kind = Kind,
        Address = StreamUrl ?? "",
        Origin = Origin,
    };
}
