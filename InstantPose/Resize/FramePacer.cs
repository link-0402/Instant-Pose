using System;

namespace InstantPose.Resize;

// Called once per game framework tick, outside the UI/session lock. Delaying
// that tick limits the game's production of frames, including additional ImGui
// viewports, without touching simulation delta time or persistent FPS settings.
internal sealed class FramePacer
{
    private readonly Func<long> _timestamp;
    private readonly Action<long> _sleep;
    private readonly Action _tail;
    private readonly long _frequency;
    private readonly long _margin;
    private long? _previous;

    /// <param name="timestamp">The monotonic clock, in ticks of <paramref name="frequency"/> per second.</param>
    /// <param name="sleep">The coarse wait, about the given number of ticks; it may wake early or late.</param>
    /// <param name="tail">One short step of the fine wait before the deadline (a spin), rechecked on the clock after each.</param>
    internal FramePacer(Func<long> timestamp, long frequency, Action<long> sleep, Action tail)
    {
        if (frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));
        _timestamp = timestamp;
        _frequency = frequency;
        _sleep = sleep;
        _tail = tail;
        // The coarse wait stops 1.5 ms short of the deadline; the fine wait does the rest.
        _margin = frequency * 3 / 2000;
    }

    /// <summary>Waits until the frame is due at <paramref name="fps"/>, already validated by the caller; 0 or less doesn't wait.</summary>
    public void Pace(int fps)
    {
        long now = _timestamp();
        if (fps <= 0 || _previous is not { } previous)
        {
            _previous = now;
            return;
        }
        long interval = (_frequency + fps - 1) / fps;
        long deadline = previous + interval;
        if (now >= deadline)
        {
            // Already late (a slow frame, a long reload): anchor to now, so no
            // debt accumulates and no burst of catch-up frames follows.
            _previous = now;
            return;
        }
        long remaining;
        while ((remaining = deadline - now) > _margin)
        {
            // Recheck the monotonic clock after every wake: it may come early.
            _sleep(remaining - _margin);
            now = _timestamp();
        }
        while (now < deadline)
        {
            _tail();
            now = _timestamp();
        }
        // The next frame is due an interval after this deadline, so a late wake
        // shortens only the next wait and the average rate stays on the cap. A
        // wake a whole interval late anchors to now instead, like a late frame.
        _previous = now - deadline >= interval ? now : deadline;
    }
}
