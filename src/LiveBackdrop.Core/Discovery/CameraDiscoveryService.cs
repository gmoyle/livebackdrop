using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Core.Discovery;

/// <summary>Runs every discovery method in parallel and merges the results.</summary>
public sealed class CameraDiscoveryService
{
    private readonly HttpClient _http;
    private readonly ILogger _log;

    public CameraDiscoveryService(HttpClient http, ILogger? log = null)
    {
        _http = http;
        _log = log ?? NullLogger.Instance;
    }

    public sealed record Result(IReadOnlyList<DiscoveredCamera> Cameras, IReadOnlyList<string> Problems);

    public async Task<Result> DiscoverAsync(string? wyzeBridgeUrl, string? wyzeApiKey, CancellationToken ct = default)
    {
        var problems = new List<string>();
        var onvif = Guard("ONVIF", () => OnvifDiscovery.DiscoverAsync(TimeSpan.FromSeconds(3), _log, ct));
        var wyze = string.IsNullOrWhiteSpace(wyzeBridgeUrl)
            ? Task.FromResult<IReadOnlyList<DiscoveredCamera>>(Array.Empty<DiscoveredCamera>())
            : Guard("wyze-bridge", async () =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                return await WyzeBridgeDiscovery.DiscoverAsync(_http, wyzeBridgeUrl!, wyzeApiKey, timeout.Token).ConfigureAwait(false);
            });

        await Task.WhenAll(onvif, wyze).ConfigureAwait(false);
        var all = wyze.Result.Concat(onvif.Result).ToList();
        return new Result(all, problems);

        async Task<IReadOnlyList<DiscoveredCamera>> Guard(string what, Func<Task<IReadOnlyList<DiscoveredCamera>>> run)
        {
            try { return await run().ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var msg = ex is OperationCanceledException ? "timed out" : ex.Message;
                lock (problems) problems.Add($"{what}: {msg}");
                _log.Info($"Discovery via {what} found nothing: {msg}");
                return Array.Empty<DiscoveredCamera>();
            }
        }
    }
}
