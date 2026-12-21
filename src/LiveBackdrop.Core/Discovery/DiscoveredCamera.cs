using LiveBackdrop.Core.Config;

namespace LiveBackdrop.Core.Discovery;

/// <summary>A camera found on the network, not yet saved.</summary>
/// <param name="Name">Friendly name.</param>
/// <param name="Host">IP or host name.</param>
/// <param name="Origin">"ONVIF", "wyze-bridge", …</param>
/// <param name="StreamUrl">RTSP URL when known; ONVIF devices need credentials before it can be resolved.</param>
/// <param name="OnvifServiceUrl">ONVIF device-service endpoint, for resolving the stream URL.</param>
/// <param name="Details">Model, firmware or other descriptive text.</param>
public sealed record DiscoveredCamera(
    string Name,
    string Host,
    string Origin,
    string? StreamUrl = null,
    string? OnvifServiceUrl = null,
    string? Details = null)
{
    public bool NeedsStreamResolution => StreamUrl is null && OnvifServiceUrl is not null;

    public CameraDefinition ToDefinition() => new()
    {
        Name = Name,
        Kind = CameraKind.Rtsp,
        Address = StreamUrl ?? "",
        Origin = Origin,
    };
}
