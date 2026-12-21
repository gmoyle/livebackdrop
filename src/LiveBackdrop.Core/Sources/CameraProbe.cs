using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Sources;

/// <summary>One-shot connection test for the camera editor's "Test" button.</summary>
public static class CameraProbe
{
    public sealed record Result(bool Success, string Message, Frame? FirstFrame, TimeSpan Elapsed);

    public static async Task<Result> TestAsync(IFrameSourceFactory factory, CameraDefinition camera, int width, int height, TimeSpan timeout, CancellationToken ct = default)
    {
        var started = DateTime.UtcNow;
        Frame? first = null;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            using var src = factory.Create(camera, new DecodeTarget(width, height, 10));
            await src.RunAsync(f =>
            {
                if (first is not null) return;
                first = f.Clone();
                cts.Cancel(); // got what we came for
            }, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (first is null)
        {
            return new Result(false, ex.Message, null, DateTime.UtcNow - started);
        }

        var elapsed = DateTime.UtcNow - started;
        if (first is not null) return new Result(true, $"Connected in {elapsed.TotalSeconds:0.0}s.", first, elapsed);
        if (ct.IsCancellationRequested) return new Result(false, "Cancelled.", null, elapsed);
        return new Result(false, $"No picture within {timeout.TotalSeconds:0}s. Check the address, credentials and that the camera is online.", null, elapsed);
    }
}
