using System;
using System.Drawing;

namespace InstantPose.Resize;

// Tracks plugin-owned scaling even when UI preservation is disabled. A failed
// restore at high resolution must not silently remove the performance limit.
internal sealed class ScalingFrameLimit
{
    public const int DefaultFps = 30;
    public const int MinFps = 5;
    public const int MaxFps = 120;

    public bool SessionActive { get; private set; }
    public int ActiveLimit { get; private set; }

    public static int Normalize(int fps) => Math.Clamp(fps, MinFps, MaxFps);

    public void Request(Size target, Size original)
    {
        if (target != original) SessionActive = true;
    }

    public int Update(bool enabled, int fps, bool workPending, bool nativeResizePending,
        bool failed, ScreenGeometry? geometry, Size original)
    {
        if (SessionActive && !nativeResizePending && (!workPending || failed) &&
            geometry is { } settled && settled.Matches(original))
            SessionActive = false;

        ActiveLimit = enabled && SessionActive ? Normalize(fps) : 0;
        return ActiveLimit;
    }

    public void Stop() { SessionActive = false; ActiveLimit = 0; }
}
