using System;

namespace InstantPose.Resize;

/// <summary>
/// The general frame rate cap (the Window size window's Frame rate, <c>/ipose fps</c>), which applies everywhere, and the choice each tick
/// between it and the cap while larger (<see cref="ScalingFrameLimit"/>): one cap, so the frame pacer never waits twice.
/// </summary>
internal static class FrameRateLimit
{
    public const int DefaultFps = 60;
    public const int MinFps = 5;
    public const int MaxFps = 360;

    public static int Normalize(int fps) => Math.Clamp(fps, MinFps, MaxFps);

    /// <summary>The general cap as set: its normalized FPS while on, 0 while off.</summary>
    public static int Active(bool enabled, int fps) => enabled ? Normalize(fps) : 0;

    /// <summary>The cap's state as <c>/ipose fps</c> and the FPS hotkey say it in chat.</summary>
    public static string Describe(bool enabled, int fps) =>
        enabled ? $"FPS limit on: at most {fps} FPS." : $"FPS limit off ({fps} FPS when on).";

    /// <summary>The cap a tick is paced to: the lower of the caps that are on (0 is off), 0 when neither is.</summary>
    public static int Effective(int general, int scaled)
    {
        if (general <= 0)
            return Math.Max(scaled, 0);
        return scaled <= 0 ? general : Math.Min(general, scaled);
    }
}
