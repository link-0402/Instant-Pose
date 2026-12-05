using System.Numerics;

namespace InstantPose.Windows;

/// <summary>
/// The reopen button's rules (<c>ReopenButton</c>): when it shows, a click told from a drag, and where it stands. Pure; the offline
/// tests compile this file.
/// </summary>
internal static class ReopenRule
{
    /// <summary>How far, in pixels at 100 %, the mouse goes with the button held before the press is a drag rather than a click.</summary>
    public const float DragThreshold = 6f;

    /// <summary>Where the button stands before it is first moved, from the game window's top left, in pixels at 100 %.</summary>
    public static readonly Vector2 DefaultSpot = new(24, 160);

    /// <summary>Whether the button shows: in GPose, with the posing window closed and the setting on. A cutscene's hide skips every window.</summary>
    public static bool Shows(bool gposing, bool windowOpen, bool setting) => gposing && !windowOpen && setting;

    /// <summary>Whether the mouse has gone <paramref name="moved"/> since the press, past the <paramref name="threshold"/>: a drag.</summary>
    public static bool Dragged(Vector2 moved, float threshold) => moved.LengthSquared() > threshold * threshold;

    /// <summary>The button's spot from the game window's top left: the saved one (or <paramref name="fallback"/>), kept so the whole button stays inside the window.</summary>
    public static Vector2 Place(Vector2? saved, Vector2 fallback, Vector2 viewport, Vector2 button) =>
        Vector2.Clamp(saved ?? fallback, Vector2.Zero, Vector2.Max(Vector2.Zero, viewport - button));
}
