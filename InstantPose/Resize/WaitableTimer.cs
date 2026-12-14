using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace InstantPose.Resize;

/// <summary>
/// The frame pacer's coarse wait: a high-resolution waitable timer (Windows 10 1803 and later), which wakes within about half a millisecond
/// without raising the system timer resolution (no timeBeginPeriod). Where one can't be made, or after disposal, Thread.Sleep in whole
/// milliseconds. Used on the framework thread only.
/// </summary>
internal sealed class WaitableTimer : IDisposable
{
    private const uint CreateWaitableTimerHighResolution = 0x00000002;
    private const uint TimerModifyState = 0x0002;
    private const uint Synchronize = 0x00100000;
    private const uint WaitObject0 = 0;
    // Never wait without a bound on the game's main thread; no frame waits this long.
    private const uint WaitLimitMilliseconds = 1000;

    private readonly SafeWaitHandle? handle;

    public WaitableTimer()
    {
        var created = CreateWaitableTimerExW(IntPtr.Zero, null, CreateWaitableTimerHighResolution, TimerModifyState | Synchronize);
        if (created.IsInvalid)
            created.Dispose();
        else
            handle = created;
    }

    /// <summary>Whether the high-resolution timer was made (false falls back to Thread.Sleep).</summary>
    public bool HighResolution => handle != null;

    /// <summary>Waits about <paramref name="ticks"/> <see cref="Stopwatch"/> ticks.</summary>
    public void Sleep(long ticks)
    {
        if (ticks <= 0)
            return;
        if (handle is { IsClosed: false })
        {
            // Relative due times are negative, in 100 ns units.
            long dueTime = -Math.Max(1, (long)(ticks * (10_000_000.0 / Stopwatch.Frequency)));
            if (SetWaitableTimer(handle, ref dueTime, 0, IntPtr.Zero, IntPtr.Zero, false))
            {
                WaitForSingleObject(handle, WaitLimitMilliseconds);
                return;
            }
        }
        // Rounded down: the pacer's fine wait does the rest.
        Thread.Sleep((int)Math.Clamp(ticks * 1000 / Stopwatch.Frequency, 0, WaitLimitMilliseconds));
    }

    public void Dispose() => handle?.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr timerAttributes, string? timerName, uint flags, uint desiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period, IntPtr completionRoutine,
        IntPtr completionArgument, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
}
