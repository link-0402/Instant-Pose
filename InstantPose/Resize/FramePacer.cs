using System;
using System.Diagnostics;
using System.Threading;

namespace InstantPose.Resize;

// Called once per game framework tick, outside the UI/session lock. Delaying
// that tick limits the game's production of frames, including additional ImGui
// viewports, without touching simulation delta time or persistent FPS settings.
internal sealed class FramePacer
{
    private readonly Func<long> _timestamp;
    private readonly Action<int> _sleep;
    private readonly long _frequency;
    private long? _previous;

    public FramePacer() : this(Stopwatch.GetTimestamp, Stopwatch.Frequency, Thread.Sleep) { }

    internal FramePacer(Func<long> timestamp, long frequency, Action<int> sleep)
    {
        if (frequency <= 0) throw new ArgumentOutOfRangeException(nameof(frequency));
        _timestamp = timestamp;
        _frequency = frequency;
        _sleep = sleep;
    }

    public void Pace(int fps)
    {
        long now = _timestamp();
        if (fps > 0 && _previous is { } previous)
        {
            long interval = (long)Math.Ceiling(_frequency / (double)ScalingFrameLimit.Normalize(fps));
            long remaining;
            while ((remaining = interval - (now - previous)) > 0)
            {
                // Sleep instead of spinning. Round up and recheck the monotonic
                // clock; the scheduler may overshoot, so this is an upper cap.
                int milliseconds = (int)Math.Ceiling(remaining * 1000.0 / _frequency);
                _sleep(Math.Clamp(milliseconds, 1, 1000 / ScalingFrameLimit.MinFps));
                now = _timestamp();
            }
        }
        // Anchor to the actual wake time. Long renders/reloads never accumulate
        // a debt that would cause a burst of catch-up frames or extra sleeping.
        _previous = now;
    }
}
