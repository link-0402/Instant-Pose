using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// The height fog's game side, shared by the World editor, the Effects panel's older presets and the Bridge tool. The fog is the World editor's,
/// shared in GPose Together like the environment: while another member has control of the scene (<see cref="PoseSession.SceneHeldBy"/>) only its
/// debug view, each client's own, may change. Framework thread only.
/// </summary>
internal static class FogActions
{
    /// <summary>Sets the fog, refused while another member has control of the scene unless only its debug view changes. Why not, or the draw problem.</summary>
    public static string? Set(PoseSession session, HeightFogSettings next)
    {
        var fx = session.PostFx;
        if (session.SceneHeldBy() is { } held && next with { DebugView = fx.HeightFog.DebugView } != fx.HeightFog)
            return held;
        return fx.SetHeightFog(next);
    }

    /// <summary>
    /// An older effects record's fog (from before the fog moved to the World editor) put on, your debug view kept; skipped silently while another
    /// member has control of the scene, the lobby's fog staying. A record without fog leaves the fog alone.
    /// </summary>
    public static void ApplyOld(PoseSession session, PostFxRecord record)
    {
        if (record.HeightFog is { Enabled: true } fog && session.SceneHeldBy() == null)
            session.PostFx.SetHeightFog(fog with { DebugView = session.PostFx.HeightFog.DebugView });
    }
}
