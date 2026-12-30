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

    /// <summary>Which areas' bones (body, face, hair) get a dot on the GPose character; all by default. Selected bones keep theirs.</summary>
    public OverlayAreas OverlayAreas { get; set; } = OverlayAreas.All;

    /// <summary>Whose axes the on-actor gizmo uses for moves and rotations. Defaults to the bone's own.</summary>
    public GizmoAxes GizmoAxes { get; set; } = GizmoAxes.Bone;

    /// <summary>Whose axes the rotation ball turns about, apart from the gizmo's; the bone's own by default.</summary>
    public GizmoAxes BallAxes { get; set; } = GizmoAxes.Bone;

    /// <summary>Whether ImGuizmo may flip an axis toward the camera (Brio's <c>AllowGizmoAxisFlip</c>, on by default).</summary>
    public bool AllowAxisFlip { get; set; } = true;

    /// <summary>Whether holding Ctrl makes a gizmo drag snap to steps (Ktisis's <c>AllowHoldSnap</c>, on by default; <see cref="Camera.GizmoSnap"/>).</summary>
    public bool AllowHoldSnap { get; set; } = true;

    /// <summary>Whether holding Shift during a gizmo move drops it onto the world surface under the mouse (Ktisis's <c>AllowRaySnap</c>, on by default).</summary>
    public bool AllowRaySnap { get; set; } = true;

    /// <summary>Whether gizmo drags and ball turns solve IK where the bone allows it (Instant Edit's IK box, on by default).</summary>
    public bool Ik { get; set; } = true;

    /// <summary>Whether a leg or an arm dragged with IK swings its knee or elbow out of bodies (<see cref="Posing.Contact.LimbGuard"/>; on by default).</summary>
    public bool KeepOutOfBodies { get; set; } = true;

    /// <summary>Whether a turn of several bones turns them together about the primary bone (the pivot toggle; off by default, Brio's rule).</summary>
    public bool PivotTurns { get; set; }

    /// <summary>Reach to's last gap: how far short of the target bone the bone stops, in metres (<see cref="Posing.BoneReach.Gap"/>).</summary>
    public float ReachGap { get; set; } = Posing.BoneReach.DefaultGap;

    /// <summary>Whether the bones of the NSFW categories (IVCS penis, vagina, butt) can show (Ktisis's <c>ShowNsfwBones</c>; off here).</summary>
    public bool ShowNsfwBones { get; set; }

    /// <summary>Whether the bone list and the dots show only moved bones and the selection (moved past Instant Edit's thresholds, <see cref="Posing.BoneMoved"/>; off by default).</summary>
    public bool OnlyMovedBones { get; set; }

    /// <summary>Whether the bone map shows the character from the front, their left side on the map's right (<see cref="Windows.PoseMap.Place"/>; on by default).</summary>
    public bool MapFrontView { get; set; } = true;

    /// <summary>Whether a button to open the main window shows in GPose while it is closed (Ktisis's <c>OpenTrayOnWorkspaceClose</c>, on by default).</summary>
    public bool ShowReopenButton { get; set; } = true;

    /// <summary>Where the reopen button was last dragged to, in pixels from the game window's top left; null before the first drag.</summary>
    public Vector2? ReopenButtonPosition { get; set; }

    /// <summary>Whether the Posing window (R1a) shows beside the main window; on by default, saved when it opens or closes.</summary>
    public bool ShowPosingWindow { get; set; } = true;

    /// <summary>Whether the Animation window is open; off by default, saved when it opens or closes.</summary>
    public bool ShowAnimationWindow { get; set; }

    /// <summary>Whether the Appearance window is open; off by default, saved when it opens or closes.</summary>
    public bool ShowAppearanceWindow { get; set; }

    /// <summary>Whether the Slappy window is open; off by default, saved when it opens or closes.</summary>
    public bool ShowSlappyWindow { get; set; }

    /// <summary>Whether the GPose Together window is open; off by default, saved when it opens or closes.</summary>
    public bool ShowTogetherWindow { get; set; }

    /// <summary>
    /// Whether GPose Together lists you to your party members and friends who run Instant Pose, and them to you (gpose-together-map section 3.15,
    /// "Show me to party and friends"); on by default. Off, you see no one either.
    /// </summary>
    public bool TogetherListed { get; set; } = true;

    /// <summary>
    /// Whether a party member's or friend's knock on your lobby asks you first (Let in / Decline) instead of letting them in at once; off by default.
    /// One you haven't confirmed yet (<see cref="Together.PresenceBook"/>) always asks.
    /// </summary>
    public bool TogetherAskFirst { get; set; }

    /// <summary>The main window's list height above its details, in pixels at 100 %; changed only by dragging the splitter between them.</summary>
    public float SceneListHeight { get; set; } = 300;

    /// <summary>Named category presets: a name to the enabled categories' ids (Ktisis's presets, on Brio's categories).</summary>
    public Dictionary<string, List<string>> CategoryPresets { get; set; } = [];

    /// <summary>Whether the dots of joints past their range (the pose hints, <see cref="Posing.PoseHints"/>) get a ring in the hint's colour; on by default.</summary>
    public bool ShowHintRings { get; set; } = true;

    /// <summary>Whether the dot offsets move the dots and the gizmo (Brio's <c>UseOverlayOffset</c>, on by default).</summary>
    public bool UseOverlayOffset { get; set; } = true;

    /// <summary>Per bone name, a nudge in the bone's own axes for where its dot and gizmo show (Brio's <c>BoneOverlayOffsets</c>); the bone doesn't move.</summary>
    public Dictionary<string, Vector3> BoneOverlayOffsets { get; set; } = [];

    /// <summary>The hotkeys by action (Brio's <c>InputManagerConfiguration.KeyBindings</c>); an action missing here takes its default.</summary>
    [Newtonsoft.Json.JsonConverter(typeof(HotkeyTableConverter))]
    public Dictionary<HotkeyAction, HotkeyBinding> Hotkeys { get; set; } = new(Windows.Hotkeys.Defaults);

    /// <summary>The last pose import's options (p2-map section 4): the next import starts with them.</summary>
    public ImportOptions ImportOptions { get; set; } = new();

    /// <summary>Named import options (the importer presets); the built-in ones aren't stored.</summary>
    public Dictionary<string, ImportOptions> ImportPresets { get; set; } = [];

    /// <summary>The folder a pose file was last opened from or saved to; null before the first.</summary>
    public string? PoseFolder { get; set; }

    /// <summary>The pose library's folders (p2-map section 6); none until the user adds one.</summary>
    public List<string> PoseLibraryFolders { get; set; } = [];

    /// <summary>The library folder shown last, empty for the library's own list.</summary>
    public string PoseLibraryFolder { get; set; } = string.Empty;

    /// <summary>Whether the library shows the newest poses first rather than by name.</summary>
    public bool PoseLibraryNewestFirst { get; set; }

    /// <summary>The library's picture size, in pixels at 100% (Brio's <c>IconSize</c>).</summary>
    public int PoseLibraryTile { get; set; } = 120;

    public const int MinPoseLibraryTile = 64, MaxPoseLibraryTile = 256;

    /// <summary>Whether Make thumbnails also makes one for poses that show their folder's (a pose pack's one picture), off by default.</summary>
    public bool PoseThumbnailsIncludeShared { get; set; }

    /// <summary>Seconds Make thumbnails waits for hair and cloth to settle after each pose lands (<see cref="Posing.PoseThumbnailPlan.MaxHairWait"/> at most).</summary>
    public float PoseThumbnailsHairWait { get; set; } = Posing.PoseThumbnailPlan.DefaultHairWait;

    /// <summary>Favourite poses, by path relative to their library folder (Brio's <c>Library.Favorites</c>, <see cref="Posing.PoseFavourites"/>).</summary>
    public HashSet<string> PoseFavourites { get; set; } = [];

    /// <summary>The pose library's folders pinned to the top of their listing, keyed as favourites are (<see cref="Windows.PoseLibraryState.SetPinned"/>).</summary>
    public HashSet<string> PinnedPoseFolders { get; set; } = [];

    /// <summary>Whether each edited actor's pose is saved now and then (Brio's <c>AutoSaveSystemEnabled</c>, on by default).</summary>
    public bool AutoSave { get; set; } = true;

    /// <summary>Seconds between autosaves (Brio's <c>AutoSaveInterval</c>).</summary>
    public int AutoSaveSeconds { get; set; } = PoseAutoSaves.DefaultSeconds;

    /// <summary>How many autosave folders are kept, the newest (Brio's <c>MaxAutoSaves</c>).</summary>
    public int AutoSaveKeep { get; set; } = PoseAutoSaves.DefaultKeep;

    /// <summary>Whether picking an actor to pose makes it the GPose target (Brio's <c>GPoseTargetChangesWithBrio</c>, off by default).</summary>
    public bool PickSetsGPoseTarget { get; set; }

    /// <summary>Whether a new GPose target becomes the actor to pose (Brio's <c>BrioTargetChangesWithGPose</c>, on by default).</summary>
    public bool GPoseTargetPicks { get; set; } = true;

    /// <summary>
    /// Whether every list, actor picker and the game's GPose target window show a player character as "Actor N" (Ktisis's
    /// <c>IncognitoPlayerNames</c>, off by default; p8-map decision 9, <see cref="Game.ShownNames"/>); an Actors-list name shows either way.
    /// </summary>
    public bool HidePlayerNames { get; set; }

    /// <summary>The favourite named expressions, by id (<see cref="Posing.NamedFace.Id"/>).</summary>
    public HashSet<string> FaceFavourites { get; set; } = [];

    /// <summary>The prop catalog's favourites, as packed model ids (<see cref="Game.PropModel.Value"/>), at most <see cref="Game.PropCatalog.MaxFavourites"/> (Brio's catalog favourites).</summary>
    public List<ulong> PropFavourites { get; set; } = [];

    /// <summary>The props placed last, newest first, as packed model ids, at most <see cref="Game.PropCatalog.MaxRecents"/> (Brio's recently spawned).</summary>
    public List<ulong> PropRecents { get; set; } = [];

    /// <summary>Minion replacements the user filed under Environment.</summary>
    public HashSet<string> MinionEnvironments { get; set; } = [];

    /// <summary>Minion replacements the user filed under Props. Discovery alone leaves both sets empty.</summary>
    public HashSet<string> MinionProps { get; set; } = [];

    /// <summary>A new free camera's speed, metres a second (Brio's <c>DefaultFreeCameraMovementSpeed</c>, here in Instant Edit's units and default).</summary>
    public float FreeCameraSpeed { get; set; } = Game.FreeCameraMotion.DefaultSpeed;

    /// <summary>Whether a new free camera's keys move it (Brio's <c>FreeCameraHasMovementEnabledByDefault</c>, on by default).</summary>
    public bool FreeCameraMoves { get; set; } = true;

    /// <summary>Whether the free camera's keys and turn flip with its roll past 90 degrees (Brio's <c>FlipKeyBindsPastNinety</c>, off by default).</summary>
    public bool FreeCameraFlipKeys { get; set; }

    /// <summary>The camera undo steps kept per camera, apart from the pose's history (Brio's <c>UndoStackSize</c>, 50 by default; 0 keeps none).</summary>
    public int CameraUndoSize { get; set; } = Game.CameraHistory.DefaultLimit;

    /// <summary>The folder an .xcp cutscene file was last opened from (Brio's <c>LastXATPath</c>); null before the first.</summary>
    public string? CutsceneFolder { get; set; }

    /// <summary>Whether Instant Pose's windows hide while a cutscene plays (Brio's "Hide Brio On Play", off by default).</summary>
    public bool CutsceneHideWindows { get; set; }

    /// <summary>The composition guides drawn over the game view in GPose (<see cref="Camera.CompositionGuides"/>); off by default.</summary>
    public Camera.GuideSettings Guides { get; set; } = new();

    /// <summary>What a .chara import takes, as <see cref="Game.NpcParts"/> bits (Ktisis's <c>ImportCharaModes</c>, remembered; all by default).</summary>
    public int CharaImportParts { get; set; } = (int)Game.NpcParts.All;

    /// <summary>The folder a .chara file was last opened from or saved to; null before the first.</summary>
    public string? CharaFolder { get; set; }

    /// <summary>What a scene load takes, as <see cref="Game.SceneParts"/> bits (p8-map row 167, remembered; all but your look by default).</summary>
    public int SceneLoadParts { get; set; } = (int)Game.SceneLoadOptions.Default.Parts;

    /// <summary>Whether a scene load first deletes what Instant Pose made (Replace) rather than adding to it (Keep, the default).</summary>
    public bool SceneLoadReplace { get; set; }

    /// <summary>Whether a scene load puts the scene where it was saved (offered only in that territory) rather than by your GPose character ("Here", the default).</summary>
    public bool SceneLoadWhereSaved { get; set; }

    /// <summary>The scene library's folders (p8-map decision 6, Ktisis's <c>CustomLocations</c>); none until the user adds one. The autosaves show first, read-only.</summary>
    public List<string> SceneLibraryFolders { get; set; } = [];

    /// <summary>The scene library's folders pinned to the top of their listing, keyed as the pose library's are.</summary>
    public HashSet<string> PinnedSceneFolders { get; set; } = [];

    /// <summary>
    /// Whether other plugins may pose through Instant Pose's own IPC (p8-map decision 8, Brio's <c>EnableBrioIPC</c>, on by default); off, its
    /// gates are unregistered.
    /// </summary>
    public bool AllowPoseIpc { get; set; } = true;

    /// <summary>
    /// Whether Instant Pose may make new Penumbra calls (p8-map decision 10, Brio's <c>AllowPenumbraIntegration</c>, on by default): a spawn's
    /// collection and an MCDF's temporary one. Off, those are refused; what it set already is put back all the same.
    /// </summary>
    public bool AllowPenumbra { get; set; } = true;

    /// <summary>Whether Instant Pose may make new Glamourer calls (Brio's <c>AllowGlamourerIntegration</c>, on by default); put backs run either way.</summary>
    public bool AllowGlamourer { get; set; } = true;

    /// <summary>Whether Instant Pose may make new Customize+ calls (Brio's <c>AllowCustomizeIntegration</c>, on by default); put backs run either way.</summary>
    public bool AllowCustomizePlus { get; set; } = true;

    /// <summary>Whether the first-time setup was finished or closed; until then it opens when Instant Pose starts.</summary>
    public bool SetupDone { get; set; }

    /// <summary>The last version whose changelog was shown (three parts, "0.2.3"); a newer one opens the changelog at load. Empty until then.</summary>
    public string LastSeenChangelogVersion { get; set; } = "";

    /// <summary>The window size feature (from WindowResize+): target size, hotkeys, frame limit and the ReShade add-on's preview and depth.</summary>
    public Resize.WindowSizeSettings WindowSize { get; set; } = new();

    /// <summary>The folder pose from picture reads its model files from, one the user picked that has them; null for the plugin's own (<c>ImagePose</c> in its config folder).</summary>
    public string? ImagePoseFolder { get; set; }

    /// <summary>Whether the user accepted pose from picture's model files and their licence (the consent); until then the consent opens first.</summary>
    public bool ImagePoseAccepted { get; set; }

    /// <summary>
    /// The layers turned on per duty zone for its generated stage (<see cref="Game.StageLayerChoices"/>), by TerritoryType id; a zone left at
    /// the builder's defaults isn't listed. (An earlier, unreleased build kept bare indices as <c>StageLayers</c>; that key is no longer read.)
    /// </summary>
    public Dictionary<uint, StageLayerSet> StageLayerSets { get; set; } = [];

    /// <summary>The folder high-quality stills are saved in; null for <see cref="Game.PictureSaver.DefaultFolder"/>.</summary>
    public string? StillFolder { get; set; }

    /// <summary>The frames a high-quality still averages: one of <see cref="Game.StillOptics.Counts"/>.</summary>
    public int StillFrames { get; set; } = 64;

    /// <summary>The frames drawn after each of a still's camera shifts before one is taken, so DLSS or TAA settle.</summary>
    public int StillSettleFrames { get; set; } = 2;

    /// <summary>Whether a still makes the depth of field's blur itself, by moving the camera over a lens opening.</summary>
    public bool StillRealDof { get; set; }

    /// <summary>
    /// GPose Together's relay (gpose-together-map section 3.7, relay/ on Cloudflare Workers): its address without the <c>/v1/lobby/</c> path.
    /// Fixed, not a setting: no build offers a way to change it. The <c>TogetherRelay</c> key earlier builds saved is no longer read. No lobby
    /// connects until one is created or joined; the party and friends directory (<c>/v1/presence</c>) connects while <see cref="TogetherListed"/>.
    /// </summary>
    public const string TogetherRelay = "wss://instantpose-together.instantpose-together-relay.workers.dev";
}

/// <summary>
/// A duty zone's generated stage's layers turned on (<see cref="Configuration.StageLayerSets"/>): how many layers its layout had, and each layer
/// on by index, file and name, so a layout the game changed since reads as another (and the set is dropped).
/// </summary>
[Serializable]
public sealed class StageLayerSet
{
    public int LayerCount { get; set; }

    public List<StageLayerPick> Enabled { get; set; } = [];
}

/// <summary>One layer turned on: its index in the layout, its file (<c>bg</c>, <c>vfx</c> and so on) and its name.</summary>
[Serializable]
public sealed class StageLayerPick
{
    public int Index { get; set; }

    public string File { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;
}
