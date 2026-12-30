using System.Runtime.InteropServices;
using LiveBackdrop.Core.Diagnostics;

namespace LiveBackdrop.Mac.Platform;

/// <summary>
/// Avalonia can't start while no display is awake: its render timer needs one, and without it
/// the app quits at launch. That happens when it opens at login, or after an update, with the
/// screen asleep. So startup waits here until a display wakes.
/// </summary>
internal static partial class Displays
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    [LibraryImport(CoreGraphics)]
    private static unsafe partial int CGGetActiveDisplayList(uint maxDisplays, uint* displays, uint* count);

    /// <summary>How many displays are awake and drawable. A sleeping display is online but not active.</summary>
    public static unsafe int Awake()
    {
        uint count = 0;
        // If the call itself fails, don't hold startup up on it.
        return CGGetActiveDisplayList(0, null, &count) == 0 ? (int)count : 1;
    }

    /// <summary>Returns once <paramref name="awake"/> reports a display, checking every <paramref name="every"/>.</summary>
    public static void WaitUntilAwake(ILogger log, Func<int>? awake = null, TimeSpan? every = null, Action<TimeSpan>? sleep = null)
    {
        awake ??= Awake;
        var step = every ?? TimeSpan.FromSeconds(2);
        sleep ??= Thread.Sleep;
        if (awake() > 0) return;

        log.Info("The display is asleep; LiveBackdrop will start when it wakes.");
        var waited = TimeSpan.Zero;
        do { sleep(step); waited += step; } while (awake() <= 0);
        log.Info($"A display woke after {waited.TotalSeconds:0} s; starting.");
    }
}
