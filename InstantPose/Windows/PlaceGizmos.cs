using System.Numerics;
using Dalamud.Interface;

namespace InstantPose.Windows;

/// <summary>
/// A place a field's gizmo moves on the game screen: the actor's transform, a gaze spot, a prop, the cutscene's offset. It reads its place in
/// the world, and writes a moved one (and a turned one when it <see cref="Turns"/>) back through the same call its fields use, so a gizmo drag and
/// a typed value change the same thing. <see cref="Begin"/> and <see cref="End"/> wrap a drag where the fields make an undo step of it.
/// </summary>
internal sealed class PlaceTarget
{
    /// <summary>Which field owns it, such as "actor:201"; one place shows at a time.</summary>
    public required string Id { get; init; }

    /// <summary>Whether the gizmo also turns it (rings as well as arrows).</summary>
    public bool Turns { get; init; }

    /// <summary>Its place and turn in the world now; null while it can't be read (the gizmo hides).</summary>
    public required Func<(Vector3 Position, Quaternion Rotation)?> Read { get; init; }

    /// <summary>Writes a dragged place and turn; why it was refused, or null.</summary>
    public required Func<Vector3, Quaternion, string?> Write { get; init; }

    /// <summary>A drag begins; false refuses it. Null for nothing to do.</summary>
    public Func<bool>? Begin { get; init; }

    /// <summary>A drag ended. Null for nothing to do.</summary>
    public Action? End { get; init; }

    /// <summary>Whether it still applies (its editor still shown, its thing still there); the gizmo goes when it doesn't.</summary>
    public required Func<bool> Live { get; init; }
}

/// <summary>
/// The place gizmo's owner: which field's place shows on the game screen (one at a time, the bone gizmo and dots giving way meanwhile), the
/// toggle each field draws beside itself, and whether the overlay is dragging it. Every editor shares the posing window's one instance.
/// </summary>
internal sealed class PlaceGizmos
{
    /// <summary>The place shown, or null.</summary>
    public PlaceTarget? Current { get; private set; }

    /// <summary>Whether the overlay is dragging the place now (set by the overlay).</summary>
    public bool Dragging { get; set; }

    /// <summary>Why the last dragged write was refused, or null.</summary>
    public string? Problem { get; set; }

    /// <summary>The place shown while it still applies; one that stopped applying is let go.</summary>
    public PlaceTarget? Valid()
    {
        if (Current != null && !Current.Live())
            Clear();
        return Current;
    }

    /// <summary>Whether the field <paramref name="id"/>'s place shows.</summary>
    public bool Shows(string id) => Current?.Id == id;

    public void Clear()
    {
        Current = null;
        Problem = null;
    }

    /// <summary>
    /// The toggle beside a field: lit while its place shows on the game screen; a click shows it (taking over from any other) or hides it.
    /// <paramref name="make"/> runs only when it is switched on. True when clicked.
    /// </summary>
    public bool Toggle(string id, Func<PlaceTarget> make, bool turns, bool enabled = true)
    {
        var on = Shows(id);
        var tip = on ? "Hide the gizmo on the game screen."
            : turns ? "Show a gizmo on the game screen to move and rotate it." : "Show a gizmo on the game screen to move it.";
        if (!UiHelpers.IconToggle($"place-{id}", FontAwesomeIcon.ArrowsAlt, ref on, tip, enabled))
            return false;
        if (on)
            Show(make());
        else
            Clear();
        return true;
    }

    /// <summary>Shows <paramref name="target"/>'s place on the game screen, taking over from any other.</summary>
    public void Show(PlaceTarget target)
    {
        Current = target;
        Problem = null;
    }
}
