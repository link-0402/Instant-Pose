using System.Numerics;
using Dalamud.Configuration;
using InstantPose.Posing;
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

    /// <summary>Whether the dot offsets move the dots and the gizmo (Brio's <c>UseOverlayOffset</c>, on by default).</summary>
    public bool UseOverlayOffset { get; set; } = true;

    /// <summary>Per bone name, a nudge in the bone's own axes for where its dot and gizmo show (Brio's <c>BoneOverlayOffsets</c>); the bone doesn't move.</summary>
    public Dictionary<string, Vector3> BoneOverlayOffsets { get; set; } = [];

    /// <summary>The hotkeys by action (Brio's <c>InputManagerConfiguration.KeyBindings</c>); an action missing here takes its default.</summary>
    public Dictionary<HotkeyAction, HotkeyBinding> Hotkeys { get; set; } = new(Windows.Hotkeys.Defaults);

    /// <summary>The last pose import's options (p2-map section 4): the next import starts with them.</summary>
    public ImportOptions ImportOptions { get; set; } = new();

    /// <summary>Named import options (the importer presets); the built-in ones aren't stored.</summary>
    public Dictionary<string, ImportOptions> ImportPresets { get; set; } = [];

    /// <summary>The folder a pose file was last opened from or saved to; null before the first.</summary>
    public string? PoseFolder { get; set; }
}
