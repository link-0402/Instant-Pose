using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// The environment presets' game side, shared by the World editor and the Bridge tool: what the World editor holds now saved under a name
/// (<see cref="EnvironmentRecords.From(WorldLocks, WorldSectionEdits, WorldWaterHousing)"/>), and a preset, the user's or a built-in one,
/// applied so it replaces the environment (<see cref="EnvironmentPresetStore.Apply"/>). A change with <c>persist</c> false (the Bridge's) goes
/// to the store's unsaved copy. Framework thread only.
/// </summary>
internal static class EnvironmentPresetActions
{
    /// <summary>
    /// Saves the environment held now, and the fog when it is on, as the preset <paramref name="name"/>, replacing one of that name. The preset,
    /// or why not.
    /// </summary>
    public static (EnvironmentPreset? Preset, string? Problem) Save(PoseSession session, string name, bool persist = true)
    {
        var store = session.EnvironmentPresets;
        var record = EnvironmentRecords.From(session.WorldLocks, session.WorldSections, session.WorldWaterHousing);
        var fog = session.PostFx.HeightFog is { Enabled: true } on ? on : null;
        return store.Save(name, record, persist, fog) is { } why ? (null, why) : (store.Find(name), null);
    }

    /// <summary>
    /// Applies the preset <paramref name="name"/>, a built-in one with <paramref name="builtIn"/>, replacing the environment, and the fog when
    /// it has one (one without leaves the fog as it is, one of the fog alone the environment; <see cref="EnvironmentPresetStore.Apply(EnvironmentPreset, bool, WorldLocks, WorldSectionEdits, WorldWaterHousing, string, HeightFogSettings, Action{HeightFogSettings})"/>).
    /// What it did, or why not (another GPose Together member has control of the scene, <see cref="PoseSession.SceneHeldBy"/>).
    /// </summary>
    public static (EnvironmentApplied? Applied, string? Problem) Apply(PoseSession session, string name, bool builtIn, string reason)
    {
        if (session.SceneHeldBy() is { } held)
            return (null, held);
        var store = session.EnvironmentPresets;
        if ((builtIn ? store.FindBuiltIn(name) : store.Find(name)) is not { } preset)
            return (null, EnvironmentPresetStore.NoPreset);
        var fx = session.PostFx;
        return (EnvironmentPresetStore.Apply(preset, session.GPose.IsGPosing, session.WorldLocks, session.WorldSections, session.WorldWaterHousing, reason,
            fx.HeightFog, fog => fx.SetHeightFog(fog)), null);
    }
}
