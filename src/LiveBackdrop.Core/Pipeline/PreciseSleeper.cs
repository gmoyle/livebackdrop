using System.Runtime.InteropServices;

namespace LiveBackdrop.Core.Pipeline;

/// <summary>
/// Sleeps to within about a millisecond. Thread.Sleep on Windows wakes on the
/// system tick (15.6 ms unless something raised the timer resolution), which
/// at 30 fps turns an even 33 ms rhythm into 31/47 ms. Windows 10 1803+ has
/// high-resolution waitable timers that don't change the system-wide tick;
/// elsewhere (or if they're unavailable) this is Thread.Sleep.
/// </summary>
public sealed class PreciseSleeper : IDisposable
{
    private IntPtr _timer;

    public PreciseSleeper()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { _timer = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerAllAccess); }
        catch { _timer = IntPtr.Zero; }
    }

    /// <summary>Whether the high-resolution timer is in use.</summary>
    public bool IsPrecise => _timer != IntPtr.Zero;

    public void Sleep(double milliseconds)
    {
        if (milliseconds <= 0) { Thread.Yield(); return; }
        if (_timer != IntPtr.Zero)
        {
            long due = -(long)(milliseconds * 10_000); // relative, in 100 ns
            if (SetWaitableTimerEx(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0))
            {
                WaitForSingleObject(_timer, Infinite);
                return;
            }
        }
        Thread.Sleep(Math.Max(0, (int)milliseconds));
    }

    public void Dispose()
    {
        if (_timer != IntPtr.Zero) { CloseHandle(_timer); _timer = IntPtr.Zero; }
    }

    private const uint CreateWaitableTimerHighResolution = 0x00000002, TimerAllAccess = 0x1F0003, Infinite = 0xFFFFFFFF;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimerEx(IntPtr timer, ref long dueTime, int period, IntPtr completion, IntPtr arg, IntPtr wakeContext, uint tolerableDelay);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

/// <summary>How evenly frames went out: the spread of the gaps between them.</summary>
public sealed class FrameTiming
{
    private readonly double _target;
    private double _last = double.NaN, _sumSq, _worst;
    private int _n;

    public FrameTiming(double targetIntervalMs) => _target = targetIntervalMs;

    public void Tick(double nowMs)
    {
        if (!double.IsNaN(_last))
        {
            double err = nowMs - _last - _target;
            _sumSq += err * err;
            _worst = Math.Max(_worst, Math.Abs(err));
            _n++;
        }
        _last = nowMs;
    }

    /// <summary>RMS and worst deviation from the target gap since the last call; resets.</summary>
    public (double RmsMs, double WorstMs) Take()
    {
        var r = _n == 0 ? (0, 0) : (Math.Sqrt(_sumSq / _n), _worst);
        _sumSq = _worst = 0; _n = 0;
        return r;
    }
}
