using Dalamud.Configuration;
using InstantPose.Windows;

namespace InstantPose;

/// <summary>Instant Pose's saved settings.</summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>Which bones show on the GPose character.</summary>
    public BoneOverlayMode OverlayMode { get; set; } = BoneOverlayMode.All;

    /// <summary>What the gizmo does; Brio's default is turning.</summary>
    public GizmoOperation GizmoOperation { get; set; } = GizmoOperation.Rotate;

    /// <summary>Whose axes the gizmo and the rotation ball use; Brio's default is the bone's own.</summary>
    public GizmoAxes GizmoAxes { get; set; } = GizmoAxes.Bone;

    /// <summary>Whether ImGuizmo may flip an axis toward the camera (Brio's <c>AllowGizmoAxisFlip</c>, on by default).</summary>
    public bool AllowAxisFlip { get; set; } = true;

    /// <summary>Whether gizmo drags and ball turns solve IK where the bone allows it (Instant Edit's IK box, on by default).</summary>
    public bool Ik { get; set; } = true;

    /// <summary>Whether a turn of several bones turns them together about the primary bone (the pivot toggle; off by default, Brio's rule).</summary>
    public bool PivotTurns { get; set; }

    /// <summary>Whether the bones of the NSFW categories (IVCS penis, vagina, butt) can show (Ktisis's <c>ShowNsfwBones</c>; off here).</summary>
    public bool ShowNsfwBones { get; set; }

    /// <summary>Named category presets: a name to the enabled categories' ids (Ktisis's presets, on Brio's categories).</summary>
    public Dictionary<string, List<string>> CategoryPresets { get; set; } = [];
}
