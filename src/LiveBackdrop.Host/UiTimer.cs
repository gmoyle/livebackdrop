namespace LiveBackdrop.Host;

/// <summary>
/// A timer whose ticks run on the UI thread, for any UI toolkit: it posts to
/// the <see cref="SynchronizationContext"/> it was made on.
/// </summary>
public sealed class UiTimer : IDisposable
{
    private readonly SynchronizationContext _ui;
    private readonly Timer _timer;
    private int _generation;
    private bool _running;

    public UiTimer(SynchronizationContext ui, int intervalMs)
    {
        _ui = ui;
        Interval = intervalMs;
        _timer = new Timer(_ => Fire());
    }

    public int Interval { get; set; }
    public event EventHandler? Tick;

    public void Start()
    {
        _running = true;
        Interlocked.Increment(ref _generation);
        _timer.Change(Interval, Interval);
    }

    public void Stop()
    {
        _running = false;
        Interlocked.Increment(ref _generation);
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private void Fire()
    {
        int gen = Volatile.Read(ref _generation);
        _ui.Post(_ =>
        {
            // A tick queued before Stop (or a restart) is dropped, as WinForms' timer would.
            if (!_running || gen != Volatile.Read(ref _generation)) return;
            Tick?.Invoke(this, EventArgs.Empty);
        }, null);
    }

    public void Dispose()
    {
        Stop();
        _timer.Dispose();
    }
}
