namespace InstantPose.Windows;

/// <summary>
/// What the main window's details show (R1a, docs/research/ui-redesign-map.md): the kind of part picked in its list. Which actor, prop, light
/// or camera it is stays the owner's own pick (the posed actor, <c>PropPanel.Picked</c>, <c>LightPanel.Picked</c>, the current camera), which
/// the overlay, the hotkeys and the GPose target sync change too. LightFolder is a Lights folder (<c>LightFolderPanel.Folder</c>), whose
/// lighting setup panel the details show (lighting-setups-map L3). ShaderLights is the Lights group's Shader lights row (the render hook's
/// G-Buffer lights, <c>ShaderLightsPanel</c>). Pure; the offline tests compile this file.
/// StudioSet is the single active layout under Props. Its pieces have no individual prop IDs.
/// </summary>
internal enum ScenePick
{
    None,
    World,
    Effects,
    Camera,
    Actor,
    Prop,
    Light,
    WorldLights,
    LightFolder,
    ShaderLights,
    StudioSet,
}

/// <summary>
/// The pick's rules: what the overlay draws and how the list and the details share the main window. Only the list (a row click, or an item made
/// there: a prop placed, a light or camera added, a duplicate, a lighting setup) or a light clicked in the game view changes the pick; the Posing window and the bone dots never do. Pure.
/// </summary>
internal static class ScenePicks
{
    /// <summary>Whether a light or the world lights are picked, so the overlay draws the lights rather than the bones.</summary>
    public static bool LightsShown(ScenePick pick) => pick is ScenePick.Light or ScenePick.WorldLights;

    /// <summary>Appearance follows an actor pick. Otherwise it shows your GPose copy without changing the main window's pick.</summary>
    public static int AppearanceActor(ScenePick pick, int? posed, int player) => pick == ScenePick.Actor ? posed ?? player : player;

    /// <summary>Whether the undo keys act on the scene (<c>SceneHistory</c>) while this is picked: all but an actor, which has its pose, and a camera, which has its own undo.</summary>
    public static bool SceneUndo(ScenePick pick) => pick is not (ScenePick.None or ScenePick.Actor or ScenePick.Camera);

    /// <summary>Return to Props when the selected studio disappears, so Undo can still restore it.</summary>
    public static ScenePick ResolveStudio(ScenePick pick, bool hasStudio) =>
        pick == ScenePick.StudioSet && !hasStudio ? ScenePick.Prop : pick;

    /// <summary>
    /// The list's drawn height: the <paramref name="stored"/> one, at least <paramref name="minList"/>, but never so tall that the details get
    /// less than <paramref name="minDetails"/> of the <paramref name="available"/> height. In a window too short for both minimums the details
    /// keep theirs and the list gets the rest (at least a pixel). The stored height itself changes only when the splitter is dragged.
    /// </summary>
    public static float ListHeight(float stored, float available, float minList, float minDetails) =>
        MathF.Max(1, MathF.Min(MathF.Max(stored, minList), available - minDetails));
}

/// <summary>
/// The details' tab of each kind (R1b's tabbed editors): it holds when another row of the same kind is picked and while other kinds are, and is
/// clamped to the kind's tab count when read. Pure.
/// </summary>
internal sealed class DetailTabs
{
    private readonly Dictionary<ScenePick, int> tabs = [];

    /// <summary>The kind's tab, within its <paramref name="count"/> tabs; the first until one is set.</summary>
    public int Get(ScenePick kind, int count) => count <= 0 ? 0 : Math.Clamp(tabs.GetValueOrDefault(kind), 0, count - 1);

    /// <summary>Keeps <paramref name="tab"/> as the kind's, clamped to its <paramref name="count"/> tabs.</summary>
    public void Set(ScenePick kind, int tab, int count) => tabs[kind] = Math.Clamp(tab, 0, Math.Max(0, count - 1));
}
