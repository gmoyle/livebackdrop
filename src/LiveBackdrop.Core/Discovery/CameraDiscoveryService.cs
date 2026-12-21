using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Core.Discovery;

/// <summary>Finds ONVIF IP cameras on the local network. (Wyze cameras come from the Wyze account instead.)</summary>
public sealed class CameraDiscoveryService
{
    private readonly ILogger _log;

    public CameraDiscoveryService(ILogger? log = null) => _log = log ?? NullLogger.Instance;

    public sealed record Result(IReadOnlyList<DiscoveredCamera> Cameras, IReadOnlyList<string> Problems);

    public async Task<Result> DiscoverAsync(CancellationToken ct = default)
    {
        try
        {
            var cams = await OnvifDiscovery.DiscoverAsync(TimeSpan.FromSeconds(3), _log, ct).ConfigureAwait(false);
            return new Result(cams, Array.Empty<string>());
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _log.Info("ONVIF discovery failed: " + ex.Message);
            return new Result(Array.Empty<DiscoveredCamera>(), new[] { "ONVIF: " + ex.Message });
        }
    }
}
