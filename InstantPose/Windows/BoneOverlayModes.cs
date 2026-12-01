using System.Numerics;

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

/// <summary>What the gizmo on the primary bone does (Brio's <c>PosingOperation</c>).</summary>
public enum GizmoOperation : byte
{
    Translate,
    Rotate,
    Scale,

    /// <summary>Move and turn together, as Brio's universal gizmo.</summary>
    Universal,
}

/// <summary>Whose axes the gizmo and the rotation ball use.</summary>
public enum GizmoAxes : byte
{
    /// <summary>The primary bone's own (ImGuizmo's local mode).</summary>
    Bone,

    /// <summary>The character's: up, forward and to the side (ImGuizmo's world mode).</summary>
    Character,
}

/// <summary>
/// The overlay switch's steps, which bones get a dot, and which dot the mouse is on. Copied from Instant Edit's
/// <c>Ui/Pose/BoneOverlayModes.cs</c> without its onion skins; there is no bone map yet, so All shows every bone. Pure, so
/// it is tested without ImGui; the offline tests compile this file.
/// </summary>
internal static class BoneOverlayModes
{
    /// <summary>The mode after <paramref name="mode"/>: off, selected, all and round again.</summary>
    public static BoneOverlayMode Next(BoneOverlayMode mode) => mode switch
    {
        BoneOverlayMode.Off => BoneOverlayMode.Selected,
        BoneOverlayMode.Selected => BoneOverlayMode.All,
        _ => BoneOverlayMode.Off,
    };

    /// <summary>Whether a bone that isn't hidden gets a dot; <paramref name="selected"/> when it is in the selection.</summary>
    public static bool Dot(BoneOverlayMode mode, bool selected) => mode switch
    {
        BoneOverlayMode.Selected => selected,
        BoneOverlayMode.All => true,
        _ => false,
    };

    /// <summary>The shown dot nearest <paramref name="mouse"/> and closer than <paramref name="reach"/>, or -1; the first of two as near.</summary>
    public static int Nearest(ReadOnlySpan<Vector2> at, ReadOnlySpan<bool> shown, Vector2 mouse, float reach)
    {
        var best = reach;
        var nearest = -1;
        for (var i = 0; i < at.Length && i < shown.Length; i++)
        {
            if (!shown[i])
                continue;
            var distance = Vector2.Distance(at[i], mouse);
            if (distance < best)
            {
                best = distance;
                nearest = i;
            }
        }
        return nearest;
    }
}
