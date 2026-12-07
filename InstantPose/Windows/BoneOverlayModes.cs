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

/// <summary>
/// What a gizmo drag does (Brio's <c>PosingOperation</c>). The on-actor bone gizmo only moves (the rotation ball turns); the others remain for
/// the snap steps, the light gizmo and the Bridge's turn drags.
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
