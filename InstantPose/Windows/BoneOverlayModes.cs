using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>Which bones show on the GPose character.</summary>
public enum BoneOverlayMode : byte
{
    Off,

    /// <summary>Only the selected bones, with the gizmo.</summary>
    Selected,

    /// <summary>Every bone that isn't hidden, with the gizmo.</summary>
    All,
}

/// <summary>The areas of the body whose bones get a dot on the actor (the overlay's Body, Face and Hair buttons); any mix, all by default.</summary>
[Flags]
public enum OverlayAreas : byte
{
    None = 0,
    Body = 1,
    Face = 2,
    Hair = 4,
    All = Body | Face | Hair,
}

/// <summary>
/// What a gizmo drag does (Brio's <c>PosingOperation</c>). The bone gizmo switches between Translate and Rotate.
/// </summary>
public enum GizmoOperation : byte
{
    Translate,
    Rotate,
    Scale,

    /// <summary>Move and turn together, as Brio's universal gizmo.</summary>
    Universal,
}

/// <summary>Whose axes the gizmo or the rotation ball use (each has its own setting).</summary>
public enum GizmoAxes : byte
{
    /// <summary>The primary bone's own (ImGuizmo's local mode).</summary>
    Bone,

    /// <summary>The character's: up, forward and to the side (ImGuizmo's world mode).</summary>
    Character,
}

/// <summary>
/// The overlay switch's steps, which bones get a dot (by mode and area), and which dot the mouse is on. Copied from Instant Edit's
/// <c>Ui/Pose/BoneOverlayModes.cs</c> without its onion skins; there is no bone map yet, so All shows every bone. Pure, so
/// it is tested without ImGui; the offline tests compile this file.
/// </summary>
internal static class BoneOverlayModes
{
    public static GizmoOperation NextGizmo(GizmoOperation mode) =>
        mode == GizmoOperation.Translate ? GizmoOperation.Rotate : GizmoOperation.Translate;

    /// <summary>The mode after <paramref name="mode"/>: off, selected, all and round again.</summary>
    public static BoneOverlayMode Next(BoneOverlayMode mode) => mode switch
    {
        BoneOverlayMode.Off => BoneOverlayMode.Selected,
        BoneOverlayMode.Selected => BoneOverlayMode.All,
        _ => BoneOverlayMode.Off,
    };

    /// <summary>
    /// Whether a bone that isn't hidden gets a dot; <paramref name="selected"/> when it is in the selection, <paramref name="area"/> its area
    /// (<see cref="Area"/>) and <paramref name="shown"/> the areas the overlay shows. A selected bone keeps its dot in any area, so the gizmo
    /// never loses its bone.
    /// </summary>
    public static bool Dot(BoneOverlayMode mode, bool selected, OverlayAreas area = OverlayAreas.All, OverlayAreas shown = OverlayAreas.All) => mode switch
    {
        BoneOverlayMode.Selected => selected,
        BoneOverlayMode.All => selected || (area & shown) != 0,
        _ => false,
    };

    /// <summary>
    /// A bone's area, as the bone map's pages split them: hair by <see cref="HairChains.IsHair"/>, face for every other bone below a
    /// <c>j_kao</c> (the face partial's bones under its hidden root, the ears under the body's head; Brio's <c>IsFaceBone</c> without the head
    /// itself, which the body page shows), body for the rest.
    /// </summary>
    public static OverlayAreas Area(Skeleton model, Bone bone)
    {
        if (HairChains.IsHair(model, bone))
            return OverlayAreas.Hair;
        for (var above = bone.Parent; above != null; above = above.Parent)
            if (above.Name == "j_kao")
                return OverlayAreas.Face;
        return OverlayAreas.Body;
    }

    /// <summary>
    /// The shown dot nearest <paramref name="mouse"/> and closer than <paramref name="reach"/>, or -1; the first of two as near. Of
    /// two dots within a pixel of each other (a helper on its joint), one that isn't <paramref name="helper"/> wins.
    /// </summary>
    public static int Nearest(ReadOnlySpan<Vector2> at, ReadOnlySpan<bool> shown, Vector2 mouse, float reach, ReadOnlySpan<bool> helper = default)
    {
        var best = reach;
        var nearest = -1;
        for (var i = 0; i < at.Length && i < shown.Length; i++)
        {
            if (!shown[i])
                continue;
            var distance = Vector2.Distance(at[i], mouse);
            var wins = nearest >= 0 && Vector2.Distance(at[i], at[nearest]) <= 1 && Helper(helper, i) != Helper(helper, nearest)
                ? !Helper(helper, i)
                : distance < best;
            if (wins)
            {
                best = distance;
                nearest = i;
            }
        }
        return nearest;
    }

    /// <summary>Whether a bone's dot is a helper's (<c>n_</c> or <c>nf_</c>), which loses to a joint's on the same spot.</summary>
    public static bool IsHelper(string name) => name.StartsWith("n_", StringComparison.Ordinal) || name.StartsWith("nf_", StringComparison.Ordinal);

    private static bool Helper(ReadOnlySpan<bool> helper, int i) => i < helper.Length && helper[i];
}
