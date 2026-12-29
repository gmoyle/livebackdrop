using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Core.Discovery;

/// <summary>Finds ONVIF IP cameras on the local network. (Wyze cameras come from the Wyze account instead.)</summary>
public sealed class CameraDiscoveryService
{
    private readonly ILogger _log;

    public CameraDiscoveryService(ILogger? log = null) => _log = log ?? NullLogger.Instance;

    public sealed record Result(IReadOnlyList<DiscoveredCamera> Cameras, IReadOnlyList<string> Problems);

    /// <summary>Everything that can be found on the network: ONVIF cameras, and ones that don't announce themselves (<see cref="NetworkCameraScan"/>).</summary>
    public async Task<IReadOnlyList<DiscoveredCamera>> SearchAsync(CancellationToken ct = default)
    {
        var onvif = DiscoverAsync(ct);
        var scan = NetworkCameraScan.ScanAsync(ct);
        var announced = (await onvif.ConfigureAwait(false)).Cameras;
        IReadOnlyList<DiscoveredCamera> others = Array.Empty<DiscoveredCamera>();
        try { others = await scan.ConfigureAwait(false); }
        catch (Exception ex) when (!ct.IsCancellationRequested) { _log.Info("Searching the network failed: " + ex.Message); }
        var hosts = announced.Select(c => c.Host).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = announced.Concat(others.Where(o => !hosts.Contains(o.Host.Split(':')[0]))).ToList();
        _log.Info($"Search found {announced.Count} ONVIF and {all.Count - announced.Count} other cameras on the network");
        return all;
    }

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
