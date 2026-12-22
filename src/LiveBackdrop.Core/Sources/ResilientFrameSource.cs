using LiveBackdrop.Core.Diagnostics;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Sources;

public enum SourceState
{
    Idle,
    Connecting,
    Live,
    /// <summary>Lost the stream; waiting before the next attempt.</summary>
    Reconnecting,
    /// <summary>Gave up (automatic recovery is off, or the source can't be created).</summary>
    Failed,
    Stopped,
}

public sealed record ReconnectPolicy(
    bool Enabled = true,
    TimeSpan? InitialDelay = null,
    TimeSpan? MaxDelay = null,
    TimeSpan? StallTimeout = null,
    TimeSpan? FirstFrameTimeout = null)
{
    public TimeSpan Initial => InitialDelay ?? TimeSpan.FromSeconds(1);
    public TimeSpan Max => MaxDelay ?? TimeSpan.FromSeconds(30);
    public TimeSpan Stall => StallTimeout ?? TimeSpan.FromSeconds(6);
    /// <summary>How long a new connection may take to show its first frame: twice the stall time unless set.</summary>
    public TimeSpan FirstFrame => FirstFrameTimeout ?? Stall * 2;

    /// <summary>Exponential backoff: 1s, 2s, 4s … capped at <see cref="Max"/>.</summary>
    public TimeSpan DelayForAttempt(int failedAttempts)
    {
        if (failedAttempts <= 0) return TimeSpan.Zero;
        double ms = Initial.TotalMilliseconds * Math.Pow(2, Math.Min(failedAttempts - 1, 16));
        return TimeSpan.FromMilliseconds(Math.Min(ms, Max.TotalMilliseconds));
    }
}

/// <summary>
/// Keeps a stream alive: (re)creates the underlying <see cref="IFrameSource"/>,
/// detects stalls with a watchdog, backs off between attempts, and always
/// holds the most recent frame for the render loop to copy.
/// </summary>
public sealed class ResilientFrameSource : IDisposable
{
    private readonly Func<IFrameSource> _factory;
    private readonly ReconnectPolicy _policy;
    private readonly ILogger _log;
    private readonly object _gate = new();
    private readonly Frame _latest;
    private long _sequence;
    private long _lastFrameTicks;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private volatile SourceState _state = SourceState.Idle;

    public string Name { get; }
    public int Width => _latest.Width;
    public int Height => _latest.Height;
    public SourceState State => _state;
    public string? LastError { get; private set; }
    public int ConsecutiveFailures { get; private set; }

    /// <summary>Raised from a background thread whenever <see cref="State"/> changes.</summary>
    public event Action<ResilientFrameSource, SourceState>? StateChanged;

    public ResilientFrameSource(string name, int width, int height, Func<IFrameSource> factory, ReconnectPolicy policy, ILogger? log = null)
    {
        Name = name;
        _factory = factory;
        _policy = policy;
        _log = log ?? NullLogger.Instance;
        _latest = new Frame(width, height);
    }

    /// <summary>Milliseconds since the last good frame, or null if none has ever arrived.</summary>
    public long? MillisecondsSinceLastFrame
    {
        get
        {
            long t = Interlocked.Read(ref _lastFrameTicks);
            return t == 0 ? null : Environment.TickCount64 - t;
        }
    }

    /// <summary>True when a frame has arrived recently enough to be trusted.</summary>
    public bool HasFreshFrame => State == SourceState.Live && MillisecondsSinceLastFrame is { } ms && ms < _policy.Stall.TotalMilliseconds;

    public void Start()
    {
        if (_loop is not null) return;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    /// <summary>
    /// Copies the newest frame into <paramref name="destination"/> if it is newer
    /// than <paramref name="lastSequence"/>. Returns false when nothing new arrived.
    /// </summary>
    public bool TryCopyLatest(Frame destination, ref long lastSequence)
    {
        lock (_gate)
        {
            if (_sequence == 0 || _sequence == lastSequence) return false;
            _latest.CopyTo(destination);
            lastSequence = _sequence;
            return true;
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            SetState(SourceState.Connecting);
            bool gotFrame = false;
            IFrameSource? source = null;
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            Timer? watchdog = null;
            long attemptStarted = Environment.TickCount64;

            try
            {
                source = _factory();

                // Stall watchdog: cancel the attempt when frames stop arriving
                // (or never start). Connecting gets a little extra grace.
                watchdog = new Timer(_ =>
                {
                    long since = gotFrame
                        ? Environment.TickCount64 - Interlocked.Read(ref _lastFrameTicks)
                        : Environment.TickCount64 - attemptStarted;
                    double limit = (gotFrame ? _policy.Stall : _policy.FirstFrame).TotalMilliseconds;
                    if (since > limit)
                    {
                        LastError = gotFrame ? "Stream stalled (no frames)." : "Timed out waiting for the first frame.";
                        try { attempt.Cancel(); } catch (ObjectDisposedException) { }
                    }
                }, null, 500, 500);

                await source.RunAsync(frame =>
                {
                    lock (_gate)
                    {
                        if (frame.SameSizeAs(_latest)) frame.CopyTo(_latest);
                        _sequence++;
                    }
                    Interlocked.Exchange(ref _lastFrameTicks, Environment.TickCount64);
                    if (!gotFrame)
                    {
                        gotFrame = true;
                        ConsecutiveFailures = 0;
                        LastError = null;
                        SetState(SourceState.Live);
                    }
                }, attempt.Token).ConfigureAwait(false);

                if (!ct.IsCancellationRequested && !attempt.IsCancellationRequested)
                    LastError ??= "Stream ended.";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException) when (attempt.IsCancellationRequested)
            {
                // The watchdog gave up on this attempt; LastError says why.
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
            finally
            {
                watchdog?.Dispose();
                source?.Dispose();
            }

            if (ct.IsCancellationRequested) break;

            ConsecutiveFailures++;
            _log.Warn($"[{Name}] {LastError ?? "Stream lost."} (failure {ConsecutiveFailures})");

            if (!_policy.Enabled)
            {
                SetState(SourceState.Failed);
                return;
            }

            SetState(SourceState.Reconnecting);
            try { await Task.Delay(_policy.DelayForAttempt(ConsecutiveFailures), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
        SetState(SourceState.Stopped);
    }

    private void SetState(SourceState s)
    {
        if (_state == s) return;
        _state = s;
        _log.Info($"[{Name}] {s}");
        try { StateChanged?.Invoke(this, s); }
        catch (Exception ex) { _log.Error($"[{Name}] state handler failed: {ex.Message}"); }
    }

    public void Stop()
    {
        var cts = _cts;
        var loop = _loop;
        _cts = null;
        _loop = null;
        if (cts is null) return;
        cts.Cancel();
        try { loop?.Wait(TimeSpan.FromSeconds(5)); } catch (AggregateException) { }
        cts.Dispose();
    }

    public void Dispose() => Stop();
}
