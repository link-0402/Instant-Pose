using System.Globalization;
using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>The parts of a scene a load takes (p8-map row 167): each checkbox of the load window (P8.3b).</summary>
[Flags]
internal enum SceneParts
{
    None = 0,

    /// <summary>The scene's spawns, spawned again, placed, with their names and hidden state.</summary>
    Actors = 1,

    /// <summary>The spawns' looks (their <c>.chara</c>).</summary>
    Looks = 2,

    /// <summary>Your GPose character's look (201's <c>.chara</c>, memory only): off unless ticked (decision 2).</summary>
    YourLook = 4,

    /// <summary>
    /// The spawns' plugin links: collection, Glamourer state or design, Customize+ profile and MCDF file. Slappy &amp; Grabby's links and settings
    /// too, yours included, with the animations their actors played.
    /// </summary>
    Links = 8,

    /// <summary>Every actor's pose, model transform and motion freeze, You's too.</summary>
    Poses = 16,

    Props = 32,
    Lights = 64,
    Cameras = 128,
    Environment = 256,
    Effects = 512,

    All = Actors | Looks | YourLook | Links | Poses | Props | Lights | Cameras | Environment | Effects,
}

/// <summary>
/// How a scene is loaded (p8-map rows 167, 169 and 170): the parts taken; Keep adds to what is there, <paramref name="Replace"/> first deletes
/// Instant Pose's spawns, props, lights and cameras (never the default camera); "Here" places the scene by your GPose character now, <paramref name="WhereSaved"/> where it was
/// saved, only in the territory it was saved in.
/// </summary>
internal sealed record SceneLoadOptions(SceneParts Parts, bool Replace = false, bool WhereSaved = false)
{
    /// <summary>Everything but your look, kept, here (decision 2: your look only if ticked).</summary>
    public static readonly SceneLoadOptions Default = new(SceneParts.All & ~SceneParts.YourLook);

    public bool Takes(SceneParts part) => (Parts & part) == part;
}

internal enum SceneLoadStage
{
    Idle,
    Replacing,
    Spawning,
    Linking,
    Looking,
    Posing,
    Placing,
    Done,
    Cancelled,
    Stopped,
}

/// <summary>A stage a load went through, and the frames it took.</summary>
internal sealed record SceneStageTime(SceneLoadStage Stage, int Frames);

/// <summary>
/// What a load did and didn't (each a sentence): the stage it is at or ended in, what was done, what was left out and why (the file's own
/// <see cref="SceneRead.LeftOut"/> first), the stages with their frames, a warning (another territory), and why it was stopped or refused.
/// </summary>
internal sealed record SceneLoadReport(SceneLoadStage Stage, IReadOnlyList<string> Done, IReadOnlyList<string> LeftOut, IReadOnlyList<SceneStageTime> Stages,
    string? Warning, string? Problem);

/// <summary>An MCDF file being read and extracted off the framework thread for a scene's spawn.</summary>
internal interface ISceneFileRead
{
    /// <summary>Whether the read ended, read or not.</summary>
    bool Done { get; }

    /// <summary>Why the file couldn't be read, once done; null when it was.</summary>
    string? Problem { get; }

    /// <summary>Puts the file read on our spawn, which takes its folder whatever happens; whether it went on, and why not or what was left out.</summary>
    (bool Applied, string? Problem) Apply(ActorId spawn);

    /// <summary>The read isn't wanted: its folder goes now, or as soon as the read ends. Safe to call more than once and after an apply.</summary>
    void Drop();
}

/// <summary>
/// What a load puts on an actor as one undo step: the pose's bones (null for none), with every position on the partials <paramref name="Every"/>
/// names (<see cref="SceneLoads.Positions"/>; elsewhere only those off the body's rest pose), and the expression weights they hold (null: all 0),
/// and the model transform's value in the world, or with <paramref name="ResetModel"/> the one it has taken off.
/// </summary>
internal sealed record ScenePose(PoseFile? Pose, ActorTransform? Model, ExpressionWeights? Expressions = null, IReadOnlySet<int>? Every = null, bool ResetModel = false);

/// <summary>
/// The game and the services a scene load drives besides <see cref="ActorSpawns"/> (the adapter's: <c>SceneLoading</c>). Every call names an
/// actor by index and address and is checked again against them. Framework thread only.
/// </summary>
internal interface ISceneLoadGame
{
    bool InGPose { get; }

    uint Territory { get; }

    /// <summary>Your GPose character (<see cref="YourCopy"/>, usually object 201) now: its identity, where it is drawn and its model transform edit; null when it isn't tracked or drawn.</summary>
    (ActorId Id, ActorPlace Place, ModelPose? Model)? You { get; }

    /// <summary>Whether the actor is still tracked at its index with its address.</summary>
    bool Tracked(ActorId actor);

    /// <summary>Whether the actor is being redrawn, waits for Penumbra's redraw (a collection or MCDF change) or for a <c>.chara</c>'s colours, or has no draw object.</summary>
    bool Redrawing(ActorId actor);

    /// <summary>Destroys every prop Instant Pose placed; how many.</summary>
    int DeleteProps();

    /// <summary>Destroys every light Instant Pose made (the camera lights left as they are); how many.</summary>
    int DeleteLights();

    /// <summary>Deletes every camera Instant Pose made, the default camera made current first (it stays); how many, and why they couldn't go, or null.</summary>
    (int Deleted, string? Problem) DeleteCameras();

    /// <summary>Puts our spawn at the grounded spot, facing <paramref name="yaw"/>. Why not, or null.</summary>
    string? Place(ActorId spawn, Vector3 spot, float yaw);

    /// <summary>
    /// The actor list's name for the actor, for this GPose session; with <paramref name="player"/> a player character's name
    /// (<see cref="SceneActor.Player"/>), which the lists hide while Hide player names is on (<see cref="ActorNames.Set"/>).
    /// </summary>
    void Rename(ActorId actor, string name, bool player);

    /// <summary>The Hide player names setting: what the load lists shows a player character's saved name as "Actor N" while it is on.</summary>
    bool HidePlayerNames { get; }

    /// <summary>Penumbra's collection on our spawn (its own "Pose N" assignment), redrawn once Penumbra has it. Why not, or null.</summary>
    string? SetCollection(ActorId spawn, PartnerLink collection);

    /// <summary>The file's size in bytes, or null when it isn't there.</summary>
    long? FileSize(string path);

    /// <summary>Starts reading and extracting the MCDF file off the framework thread.</summary>
    ISceneFileRead ReadMcdf(string path);

    /// <summary>The look on the actor (memory, put back by the looks' exit); <paramref name="redraw"/> redraws so every part goes into the override table. Why not, or null.</summary>
    string? ApplyLook(ActorId actor, CharaFile look, bool redraw);

    /// <summary>Watches the actor's partials; whether each has its copy from the writer's latest frame.</summary>
    bool PoseReady(ActorId actor);

    /// <summary>The rest poses of the actor's body now (<see cref="Skeleton.Rests"/>), or null when it isn't tracked.</summary>
    IReadOnlyDictionary<int, string>? Rests(ActorId actor) => null;

    /// <summary>The look the actor is drawn with now, or null when it can't be read.</summary>
    ActorLook? Drawn(ActorId actor) => null;

    /// <summary>The pose on the actor, as one undo step. Retry: not now (a gesture under way, a copy missed), try next frame; else why not, or null.</summary>
    (bool Retry, string? Problem) ApplyPose(ActorId actor, ScenePose pose);

    /// <summary>Whether Instant Pose hides the actor now.</summary>
    bool Hidden(ActorId actor) => false;

    string? SetHidden(ActorId actor, bool hidden);

    /// <summary>
    /// GPose's motion freeze on the actor (<see cref="SceneActor.Frozen"/>), only when it isn't frozen already, never on a GPose Together
    /// member's actor (their stand-ins keep their own freeze). Never takes a freeze off.
    /// </summary>
    void Freeze(ActorId actor);

    /// <summary>Takes off every watch <see cref="PoseReady"/> put on.</summary>
    void StopWatching();

    /// <summary>A new prop with the record's model, stains, label, transform (world) and hidden state: its id, with why a part didn't go on, or null with why not.</summary>
    (int? Prop, string? Problem) AddProp(PropRecord prop);

    /// <summary>A new light with the record's values (world), on or off: its id, or null with why not.</summary>
    (int? Light, string? Problem) AddLight(LightRecord light);

    /// <summary>The world light at each spot hidden again as the one the light was copied from (<see cref="LightList.Adopt"/>). Why not, by the light, for those that weren't.</summary>
    IReadOnlyDictionary<int, string> HideOriginals(IReadOnlyList<(int Light, WorldLightSpot Original)> copies) => new Dictionary<int, string>();

    /// <summary>
    /// The light or prop this load made attached to the actor's body bone with the saved offset and turn (<see cref="BoneLinkList.Restore"/>),
    /// moved onto it by the links' next step. Why not, or null.
    /// </summary>
    string? Attach(BoneLinkTarget target, ActorId actor, BoneLinkRecord link);

    /// <summary>
    /// A new camera from the record (world), orbiting <paramref name="orbit"/> and tracking the record's bones of <paramref name="track"/>, made
    /// current: its id, or null with why.
    /// </summary>
    (int? Camera, string? Problem) AddCamera(CameraRecord camera, ActorId? orbit, ActorId? track);

    /// <summary>Makes the camera current (0, the default camera). Why not, or null.</summary>
    string? SelectCamera(int camera);

    EnvironmentApplied ApplyEnvironment(EnvironmentRecord environment);
    string? ApplyEffects(PostFxRecord effects) => null;

    /// <summary>Puts the scene's height fog on (the debug view held here kept). Why not, or null.</summary>
    string? ApplyFog(HeightFogSettings fog) => null;

    /// <summary>
    /// The scene's folders made again in the Scene window (<see cref="SceneTree.Restore"/>), each child the part this load made or posed for its
    /// scene id in <paramref name="items"/>, and what a hidden folder holds hidden; then each Lights folder made gets its lighting setup centre
    /// from <paramref name="setups"/> (by the scene folder's id, placed in the world; <see cref="LightSetupGroups.Restore"/>). How many folders
    /// were made, and what didn't go on.
    /// </summary>
    (int Made, IReadOnlyList<string> Problems) RestoreFolders(IReadOnlyList<SceneFolder> folders, IReadOnlyDictionary<Guid, SceneItem> items,
        IReadOnlyDictionary<Guid, LightSetupGroup> setups);

    /// <summary>A scene with animations starts loading: what plays them is made ready.</summary>
    void PrepareAnimations()
    {
    }

    /// <summary>
    /// The next step, one a tick, of starting what the actor played and holding it at its saved time, so its pose goes on over the frame it was
    /// made on; whether it is held or won't play. It runs on with <see cref="Freeze"/> or <see cref="StopWatching"/>.
    /// </summary>
    bool Animate(ActorId actor, SceneAnimation animation) => true;

    /// <summary>
    /// Starts putting Slappy &amp; Grabby's links and settings back on the actors loaded for the scene's (<paramref name="live"/>); it goes on
    /// after the load (<see cref="SlappySetup.Restore"/>). Why it can't, or null.
    /// </summary>
    string? RestoreSlappy(SceneSlappy slappy, IReadOnlyDictionary<Guid, ActorId> live) => null;

    /// <summary>Whether what <see cref="RestoreSlappy"/> started is still going on.</summary>
    bool SlappyRestoring => false;

    /// <summary>Whether it ended with something not put back.</summary>
    bool SlappyLost => false;

    /// <summary>Another load starts: the last one's links and settings still going on (<see cref="RestoreSlappy"/>) are dropped.</summary>
    void StopSlappy()
    {
    }
}

/// <summary>Where a spawn's MCDF stands before a load (p9-map row 171): beside the scene file with its saved size, not there, there with another size, or the user's choice.</summary>
internal enum SceneMcdfStatus
{
    Found,
    Missing,
    WrongSize,

    /// <summary>The user picked a file that is there: read whatever its name and size.</summary>
    Picked,

    /// <summary>The user chose not to pick one for a file that isn't beside the scene: the spawn takes its <c>.chara</c> look.</summary>
    Ignored,
}

/// <summary>
/// A spawn's MCDF checked (<see cref="SceneLoads.McdfCheck"/>): its status, the file a load reads or null, why none (the line a load lists),
/// and a note for the report: the picked file's other size, or a pick that isn't there.
/// </summary>
internal sealed record SceneMcdfCheck(SceneMcdfStatus Status, string? Path, string? Problem, string? Note);

/// <summary>The pure rules of a scene load: the frame by the territory rule, the MCDF beside the scene file or picked, the orbit remap, "Actor N" names. No game access.</summary>
internal static class SceneLoads
{
    /// <summary>The pick that says "ignore it": the spawn takes its <c>.chara</c> look unless the file turns up beside the scene by the load.</summary>
    public const string Ignore = "";

    /// <summary>
    /// The frame a load places by (decision 4): "Where saved" puts the scene's world values back, only in the territory it was saved in
    /// (<see cref="ScenePlacement.WhereSavedAllowed"/>), else it is refused; "Here" places it by <paramref name="here"/> (your character's
    /// grounded spot and yaw now) and warns when the territory isn't the scene's.
    /// </summary>
    public static (SceneFrame? Frame, string? Warning, string? Problem) Frame(SceneRecord scene, bool whereSaved, uint territoryNow, SceneOrigin here)
    {
        var same = ScenePlacement.WhereSavedAllowed(scene, territoryNow);
        if (whereSaved)
            return same
                ? (ScenePlacement.OutOf(scene.Origin), null, null)
                : (null, null, "\"Where saved\" only works in the zone the scene was saved in. Load it here instead.");
        if (!here.IsValid)
            return (null, null, "Your character's position is invalid, so the scene can't be placed around it.");
        var warning = same ? null
            : "The scene was saved in another zone. It's placed around your character, and the ground here may be higher or lower.";
        return (ScenePlacement.OutOf(here), warning, null);
    }

    /// <summary>
    /// Where the scene's MCDF is: a file of its name and size beside the scene file (decision 9: a scene keeps no path), or null with why not,
    /// so the spawn takes its <c>.chara</c> look instead.
    /// </summary>
    public static (string? Path, string? Problem) McdfPath(string? sceneFolder, SceneMcdf mcdf, Func<string, long?> size)
    {
        var (_, path, problem) = Beside(sceneFolder, mcdf, size);
        return (path, problem);
    }

    /// <summary>
    /// The spawn's MCDF with the user's <paramref name="pick"/> (null: none; <see cref="Ignore"/>): a picked file that is there is read
    /// whatever its name and size (p9-map row 171: the size is only noted); else the file beside the scene as <see cref="McdfPath"/> finds
    /// it, noting a pick that isn't there. Ignored only while nothing is beside the scene to read.
    /// </summary>
    public static SceneMcdfCheck McdfCheck(string? sceneFolder, SceneMcdf mcdf, string? pick, Func<string, long?> size)
    {
        string? gone = null;
        if (!string.IsNullOrEmpty(pick))
        {
            if (size(pick) is { } picked)
                return new SceneMcdfCheck(SceneMcdfStatus.Picked, pick, null, picked == mcdf.Size ? null
                    : $"the picked MCDF, {Path.GetFileName(pick)}, is {picked} bytes, but {mcdf.Name} was {mcdf.Size} bytes when saved; using it anyway");
            gone = $"the picked MCDF, {pick}, is missing, so the one next to the scene file is used";
        }
        var (status, path, problem) = Beside(sceneFolder, mcdf, size);
        return new SceneMcdfCheck(pick == Ignore && path == null ? SceneMcdfStatus.Ignored : status, path, problem, gone);
    }

    /// <summary>Each spawn of the scene with an MCDF (never You: links go on the new spawns only), checked with its pick by scene actor id.</summary>
    public static IReadOnlyList<(SceneActor Actor, SceneMcdfCheck Check)> Mcdfs(SceneRecord scene, string? sceneFolder, IReadOnlyDictionary<Guid, string>? picks,
        Func<string, long?> size) =>
        [.. scene.Actors.Where(actor => !actor.You && actor.Links?.Mcdf != null)
            .Select(actor => (actor, McdfCheck(sceneFolder, actor.Links!.Mcdf!, picks?.GetValueOrDefault(actor.Id), size)))];

    private static (SceneMcdfStatus Status, string? Path, string? Problem) Beside(string? sceneFolder, SceneMcdf mcdf, Func<string, long?> size)
    {
        if (string.IsNullOrEmpty(sceneFolder))
            return (SceneMcdfStatus.Missing, null, $"the scene's folder is unknown, so {mcdf.Name} can't be found");
        var path = Path.Combine(sceneFolder, mcdf.Name);
        return size(path) switch
        {
            null => (SceneMcdfStatus.Missing, null, $"{mcdf.Name} isn't next to the scene file"),
            var found when found != mcdf.Size => (SceneMcdfStatus.WrongSize, null, $"{mcdf.Name} next to the scene file is {found} bytes, but was {mcdf.Size} bytes when saved"),
            _ => (SceneMcdfStatus.Found, path, null),
        };
    }

    /// <summary>The body's partials with the face's and the hair's bones; those after them are gear's.</summary>
    internal const int FacePartial = 1, HairPartial = 2;

    private static readonly LookFields FaceBytes = LookFiles.FaceAsks | LookBits.CustomizeByte(ActorLook.BodyType) | LookFields.ModelId;

    /// <summary>
    /// The body's partials the actor's saved pose goes back on with every position, <c>Every</c>: those that rest as they did when it was saved
    /// (<see cref="SceneActor.Rests"/> and <paramref name="rests"/>), as a bone's place means another shape on another face, hairstyle, piece of
    /// gear or modded skeleton. <c>Others</c>: those that rest otherwise now, so on another face the saved expression weights aren't its. An older
    /// file kept no rest poses: there the face alone, by the look <paramref name="now"/> and the saved one (without one, by the face its expression
    /// weights name).
    /// </summary>
    public static (IReadOnlySet<int> Every, IReadOnlyList<int> Others) Positions(SceneActor saved, IReadOnlyDictionary<int, string>? rests, ActorLook? now)
    {
        if (saved.Rests is { } were)
            return Positions(were, rests);
        if (now == null)
            return (new HashSet<int>(), []);
        var face = FaceOf(now, LookFields.All);
        bool? kept = saved.Look is { } look && FaceOf(look.Look, look.Present) is { } was ? was == face
            : saved.Expressions is { } weights ? face is { } drawn && (drawn.RaceSexId, drawn.Face) == (weights.RaceSexId, weights.Face)
            : null;
        return (kept == true ? new HashSet<int> { FacePartial } : [], kept == false ? [FacePartial] : []);
    }

    /// <summary>The partials of <paramref name="were"/> that rest the same in <paramref name="rests"/>, and those that rest otherwise.</summary>
    public static (IReadOnlySet<int> Every, IReadOnlyList<int> Others) Positions(IReadOnlyDictionary<int, string> were, IReadOnlyDictionary<int, string>? rests)
    {
        var same = were.Where(rest => rests?.ContainsKey(rest.Key) == true).ToLookup(rest => rests![rest.Key] == rest.Value, rest => rest.Key);
        return (same[true].ToHashSet(), [.. same[false].Order()]);
    }

    /// <summary>Whether <see cref="Positions(SceneActor, IReadOnlyDictionary{int, string}, ActorLook)"/> found another face than the saved one.</summary>
    public static bool OtherFace(IReadOnlyList<int> others) => others.Contains(FacePartial);

    /// <summary>The line for hair and gear that rest otherwise than when the pose was saved, whose bones' positions stay off; null without any.</summary>
    public static string? OtherParts(IReadOnlyList<int> others) => (others.Contains(HairPartial), others.Any(partial => partial > HairPartial)) switch
    {
        (true, true) => "its hair and gear aren't the ones the pose was saved on, so their bones were only turned and scaled.",
        (true, false) => "its hair isn't the one the pose was saved on, so its hair bones were only turned and scaled.",
        (false, true) => "its gear isn't the one the pose was saved on, so its gear bones were only turned and scaled.",
        _ => null,
    };

    /// <summary>
    /// A player race's look's race and sex id, as its model's (<c>Human.RaceSexId</c>: 801 for a Miqo'te F, 3 more for a young body), its raw face
    /// byte, and its tribe, whose faces are its own; null for another model, or a look without them.
    /// </summary>
    private static (ushort RaceSexId, byte Face, byte Tribe)? FaceOf(ActorLook look, LookFields present)
    {
        var customize = look.Customize;
        if ((present & FaceBytes) != FaceBytes || look.ModelId != 0 || customize[ActorLook.Race] is < LookSanitizer.Hyur or > LookSanitizer.Viera ||
            customize[ActorLook.Tribe] is < 1 or > 16 || customize[ActorLook.Sex] > LookSanitizer.Feminine)
            return null;
        return ((ushort)(LookFiles.DataId(customize[ActorLook.Tribe], customize[ActorLook.Sex]) + (customize[ActorLook.BodyType] == LookSanitizer.Young ? 3 : 0)),
            customize[ActorLook.Face], customize[ActorLook.Tribe]);
    }

    /// <summary>
    /// The camera placed by <paramref name="frame"/>, a game camera's angle turned with the scene: the file holds the world's as it was saved at
    /// <paramref name="saved"/>, and the game's horizontal angle turns by the same amount as a yaw.
    /// </summary>
    public static CameraRecord Camera(CameraRecord camera, SceneOrigin saved, SceneFrame frame)
    {
        var placed = frame.Camera(camera);
        var angle = placed.View.Angle;
        return placed.Kind != CameraKind.Game ? placed
            : placed with { View = placed.View with { Angle = angle with { X = frame.Facing(ScenePlacement.Into(saved).Facing(angle.X)) } } };
    }

    /// <summary>The effects placed by <paramref name="frame"/> (<see cref="SceneFrame.Effects"/>): the file holds the world's places as they were at <paramref name="saved"/>.</summary>
    public static PostFxRecord Effects(PostFxRecord effects, SceneOrigin saved, SceneFrame frame) => frame.Effects(ScenePlacement.Into(saved).Effects(effects));

    /// <summary>The fog placed as <see cref="Effects"/> places the effects.</summary>
    public static HeightFogSettings Fog(HeightFogSettings fog, SceneOrigin saved, SceneFrame frame) => frame.Fog(ScenePlacement.Into(saved).Fog(fog));

    /// <summary>The live actor a camera orbits, by the scene actor's id; null when it orbits none or that actor wasn't loaded.</summary>
    public static ActorId? Orbit(Guid? orbit, IReadOnlyDictionary<Guid, ActorId> live) => orbit is { } id && live.TryGetValue(id, out var actor) ? actor : null;

    /// <summary>
    /// A folder's saved lighting setup centre placed in the world by <paramref name="frame"/> as its lights are (<see cref="SceneFrame.Setup"/>),
    /// set on the actor loaded for its scene actor id; on none when that actor wasn't loaded.
    /// </summary>
    public static LightSetupGroup Setup(SceneLightSetup setup, SceneFrame frame, IReadOnlyDictionary<Guid, ActorId> live)
    {
        var placed = frame.Setup(setup);
        return new LightSetupGroup(placed.Centre, placed.Yaw, placed.Size, placed.Turn, placed.Strength, Orbit(setup.Subject, live));
    }

    /// <summary>
    /// What a load's lists name the scene's actor <paramref name="number"/> (You is 1) by: its saved name, but "Actor N" for a player character's
    /// (<see cref="SceneActor.Player"/>) while <paramref name="hidePlayers"/> (the Hide player names setting) is on.
    /// </summary>
    public static string Label(SceneActor actor, int number, bool hidePlayers) => hidePlayers && actor.Player ? SceneNames.Fallback(number) : actor.Name;

    /// <summary>Whether the saved name is the "Actor N" a file holds for an actor without a rename (<see cref="SceneNames.Fallback"/>): no rename to give back.</summary>
    public static bool Fallback(string name) =>
        name.StartsWith("Actor ", StringComparison.Ordinal) && int.TryParse(name.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out _);
}

/// <summary>
/// A scene loaded into the live GPose session (p8-map row P8.3a, section 4's load order, decisions 2, 3, 4 and 9), one stage at a time on the
/// framework thread, each waiting on what the game shows rather than a fixed tick count (Brio's load ends after 250 ticks whatever happened),
/// each wait capped, a part not ready by its cap listed and the load going on:
/// <list type="number">
/// <item>Replacing (Replace only): every spawn of ours (<see cref="ActorSpawns.DeleteAll"/>), prop, light and camera Instant Pose made is
/// deleted (decision 2), and nothing else: not the default camera, the camera lights or another plugin's actor; then the old spawns are waited for to leave the tracker (<see cref="ReplaceFrames"/>), as the next spawns take their slots.</item>
/// <item>Spawning: each saved spawn a clone of your GPose character with no plugin look of yours (<c>copyLook</c> off); once settled
/// (<see cref="SpawnFrames"/>) it is placed at its spot and yaw in the frame and given its name. An older file's minion, mount or ornament on
/// a spawn isn't restored, listed by the reader (<see cref="SceneRead.LeftOut"/>).</item>
/// <item>Linking: on each settled spawn, its collection (its own "Pose N" assignment), its Glamourer state (which wins over its design: both
/// were saved, the state holds the design), else its design, its profile (a temporary one), then its MCDF file once read: the file the user
/// picked for it (P9.4), else found beside the scene file by name and size (else its <c>.chara</c> look is used, listed); then the redraws are waited for, quiet for
/// <see cref="QuietFrames"/> frames (<see cref="LinkFrames"/>).</item>
/// <item>Looking: each spawn's look with a redraw (only its tints and wetness when its MCDF went on), and your character's when ticked, then
/// quiet again (<see cref="LookFrames"/>); then the colours and dyes of the saved Glamourer state again on each spawn whose look's redraw
/// dropped it (<see cref="ActorSpawns.DropLook"/>), as only that state holds those of its advanced customization, and quiet once more.</item>
/// <item>Posing, once everything is drawn: what the actors in Slappy &amp; Grabby's setup played, held at its saved time
/// (<see cref="AnimateFrames"/>), then each actor's pose and model transform (in the frame) as one undo step once its pose copies are
/// there (<see cref="PoseFrames"/>), with the positions and expression weights its face, hair and gear allow (<see cref="SceneLoads.Positions"/>), then
/// its motion freeze when it was saved frozen (<see cref="SceneActor.Frozen"/>, with the poses part:
/// one saved frozen without a pose or model is frozen at once), and its hidden state. Your character, saved without a model transform or shown,
/// loses the transform or the hide it has now.</item>
/// <item>Placing: props and lights (one attached to a bone attached again, P9.5, on the actor loaded for its scene actor id; one copied from a
/// world light hides that light again in the zone it was saved in), cameras (an
/// orbit by the scene actor's id goes to the actor loaded for it; the current camera last), the environment with the fog, and the effects, the
/// light and actor they follow those loaded for the scene's.</item>
/// <item>Done: the scene's folders made again in the Scene window with new ids, holding the parts this load made or posed (P8.4): placed last,
/// as the parts must be there to go in them (the map's order put them third); then each Lights folder's lighting setup centre (L5), placed in
/// the frame as its lights are, set on the actor loaded for it (listed when that actor wasn't loaded); then Slappy &amp; Grabby's links start going on.</item>
/// </list>
/// Safety: nothing below the GPose actors (200 on) is named; your character (its GPose copy) gets its pose, model transform and, if ticked, its look, never a plugin
/// call or a placement; plugin calls go only to the spawns this load made, Penumbra only through their own assignments. A cancel leaves what is
/// done in place and lists the rest; every exit (GPose's end, your character changing, a zone change, the unload) stops the load with no game
/// call, and an MCDF read not applied is dropped with its folder. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class SceneLoader(ISceneLoadGame game, ActorSpawns spawns)
{
    /// <summary>Frames Replace waits for the deleted spawns to leave the tracker.</summary>
    public const int ReplaceFrames = ActorSpawns.DrawFrames;

    /// <summary>Frames the spawns get to settle: past a spawn's longest settle, as a <c>.chara</c> spawn waits.</summary>
    public const int SpawnFrames = CharaApplies.MaxWaitFrames;

    /// <summary>Frames the links get, MCDF reads and their redraws included, before the load goes on without what isn't there.</summary>
    public const int LinkFrames = 3600;

    /// <summary>Frames the looks' redraws get.</summary>
    public const int LookFrames = CharaApplies.MaxWaitFrames;

    /// <summary>Frames the poses wait for their copies.</summary>
    public const int PoseFrames = 60;

    /// <summary>Of those, the frames your pose waits for the skeletons of a hairstyle or gear just put on in place.</summary>
    public const int DressFrames = 30;

    /// <summary>Of those, the frames the actors' animations get to be held at their saved time.</summary>
    public const int AnimateFrames = 30;

    /// <summary>Frames in a row with no redraw under way and every spawn settled that end a wait: a redraw asked for starts within a frame or two.</summary>
    public const int QuietFrames = ActorSpawns.RedrawFrames;

    private sealed class Entry(SceneActor scene, string label)
    {
        public readonly SceneActor Scene = scene;
        // What the load lists name it by: its saved name, but "Actor N" (its place in the scene, You 1) for a player character's while Hide
        // player names is on as the load starts.
        public readonly string Label = label;
        public ActorId? Live;
        public bool Settled;
        public bool Failed;
        public ISceneFileRead? Mcdf;
        // The name of the file read: the saved one, or the picked file's.
        public string? McdfName;
        // The picked file's other size, noted once the file is on.
        public string? McdfNote;
        public bool McdfHandled;
        public bool McdfApplied;
        // Its saved Glamourer state went on; false again once put back after its look.
        public bool Stated;
        public bool Posed;

        public bool Ready => Live != null && Settled && !Failed;
    }

    private readonly List<Entry> entries = [];
    private readonly Dictionary<Guid, ActorId> live = [];
    // Every part this load made or posed, by its scene id: the folders' children.
    private readonly Dictionary<Guid, SceneItem> items = [];
    private readonly List<string> done = [];
    private readonly List<string> left = [];
    // How many of those lose nothing of the scene.
    private int harmless;
    private readonly List<SceneStageTime> stages = [];
    private List<ActorId> deleted = [];
    private SceneRecord? scene;
    private SceneLoadOptions options = SceneLoadOptions.Default;
    private SceneFrame frame;
    private ActorId you;
    private uint territory;
    private int frames;
    private int quiet;
    private string? warning;
    private string? problem;

    public SceneLoadStage Stage { get; private set; } = SceneLoadStage.Idle;

    public bool Running => Stage is >= SceneLoadStage.Replacing and <= SceneLoadStage.Placing;

    /// <summary>Whether no load runs and the last one's Slappy &amp; Grabby links have gone on too: until then a save would miss them.</summary>
    public bool Settled => !Running && !game.SlappyRestoring;

    /// <summary>Frames spent in the stage under way.</summary>
    public int StageFrames => frames;

    /// <summary>The actors this load made or posed, by object index and address: your copy and its spawns.</summary>
    public IReadOnlyList<ActorId> Actors => [.. entries.Where(entry => entry.Live != null).Select(entry => entry.Live!.Value)];

    public SceneLoadReport Report => new(Stage, [.. done], [.. left], [.. stages], warning, problem);

    /// <summary>
    /// Whether the load that ended brought in all of the scene, your look aside (it is left to you): nothing cancelled, unticked or left out but
    /// what saving the scene again doesn't lose. Final once <see cref="Settled"/>.
    /// </summary>
    public bool Whole => Stage == SceneLoadStage.Done && options.Takes(SceneLoadOptions.Default.Parts) && left.Count == harmless && !game.SlappyLost;

    /// <summary>
    /// Starts loading <paramref name="read"/>'s scene, read from <paramref name="folder"/> (where its MCDF files are looked for), with
    /// <paramref name="options"/>; the ticks do the rest. <paramref name="picks"/>: an MCDF file the user picked per scene actor id, read
    /// before the one beside the scene (<see cref="SceneLoads.McdfCheck"/>). Refused while a load runs, outside GPose, without your GPose
    /// character drawn, with no part asked for, and for "Where saved" in another territory. Why not, or null.
    /// </summary>
    public string? Start(SceneRead read, string? folder, SceneLoadOptions options, IReadOnlyDictionary<Guid, string>? picks = null)
    {
        if (Running)
            return "A scene is already loading. Cancel it first.";
        if (read.Scene is not { } loading)
            return read.Problem ?? "There is no scene to load.";
        if (!game.InGPose)
            return "Enter GPose to load a scene.";
        if (options.Parts == SceneParts.None)
            return "Pick at least one part of the scene to load.";
        if (game.You is not { } yours)
            return "Your character isn't loaded yet. Scenes are placed around it.";
        var here = SceneCapture.Origin(new CaptureActor(yours.Id, ActorKind.Yours, string.Empty, null, yours.Place, yours.Model, false), yours.Place);
        var (placed, warned, refused) = SceneLoads.Frame(loading, options.WhereSaved, game.Territory, here);
        if (placed is not { } by)
            return refused;

        Reset();
        game.StopSlappy();
        scene = loading;
        this.options = options;
        frame = by;
        warning = warned;
        you = yours.Id;
        territory = game.Territory;
        left.AddRange(read.LeftOut);
        var hide = game.HidePlayerNames;
        for (var i = 0; i < loading.Actors.Count; i++)
        {
            var actor = loading.Actors[i];
            var entry = new Entry(actor, SceneLoads.Label(actor, i + 1, hide));
            if (actor.You)
            {
                entry.Live = you;
                entry.Settled = true;
                live[actor.Id] = you;
                // Your place in the folders goes with your name and hidden state: only when the actors are loaded.
                if (options.Takes(SceneParts.Actors))
                    items[actor.Id] = SceneItem.Actor(you, true);
                if (options.Takes(SceneParts.Actors) && !SceneLoads.Fallback(actor.Name))
                    game.Rename(you, actor.Name, actor.Player);
            }
            else if (!options.Takes(SceneParts.Actors))
                continue;
            entries.Add(entry);
        }
        StartReads(folder, picks);
        if (entries.Any(entry => Animation(entry) != null))
            game.PrepareAnimations();
        Next(SceneLoadStage.Replacing);
        return null;
    }

    /// <summary>
    /// The MCDF files of the spawns, the picked one or else the one beside the scene file, read off the framework thread from the start, so
    /// they are there by the links. A picked file of another size is noted once it is on (<see cref="Linking"/>); a pick that isn't there is
    /// listed and the file beside looked for.
    /// </summary>
    private void StartReads(string? folder, IReadOnlyDictionary<Guid, string>? picks)
    {
        if (!options.Takes(SceneParts.Links))
            return;
        // Links go on the new spawns only (decision 3): never on 201, whatever the file holds.
        foreach (var entry in entries.Where(entry => !entry.Scene.You))
        {
            if (entry.Scene.Links?.Mcdf is not { } mcdf)
                continue;
            var check = SceneLoads.McdfCheck(folder, mcdf, picks?.GetValueOrDefault(entry.Scene.Id), game.FileSize);
            if (check.Status == SceneMcdfStatus.Picked)
                entry.McdfNote = check.Note;
            else if (check.Note is { } note)
                left.Add($"{entry.Label}: {note}.");
            if (check.Path is not { } path)
            {
                entry.McdfHandled = true;
                left.Add($"{entry.Label}: its MCDF wasn't loaded ({check.Problem}), so its .chara look is used instead.");
                continue;
            }
            entry.McdfName = Path.GetFileName(path);
            entry.Mcdf = game.ReadMcdf(path);
        }
    }

    /// <summary>Each framework tick, after the session's: the stage under way moves on as far as the game lets it.</summary>
    public void Tick()
    {
        if (!Running)
            return;
        if (!game.InGPose)
        {
            Stop("GPose ended");
            return;
        }
        if (game.You?.Id != you)
        {
            Stop("your character changed or is gone");
            return;
        }
        if (game.Territory != territory)
        {
            Stop("the zone changed");
            return;
        }
        frames++;
        try
        {
            switch (Stage)
            {
                case SceneLoadStage.Replacing:
                    Replacing();
                    break;
                case SceneLoadStage.Spawning:
                    Spawning();
                    break;
                case SceneLoadStage.Linking:
                    Linking();
                    break;
                case SceneLoadStage.Looking:
                    Looking();
                    break;
                case SceneLoadStage.Posing:
                    Posing();
                    break;
                case SceneLoadStage.Placing:
                    Placing();
                    break;
            }
        }
        catch (Exception e)
        {
            Stop($"something went wrong: {e.Message}");
        }
    }

    /// <summary>Cancels the load under way: what is done stays, the rest is listed. False when none runs.</summary>
    public bool Cancel()
    {
        if (!Running)
            return false;
        End(SceneLoadStage.Cancelled, "Cancelled");
        return true;
    }

    /// <summary>An exit (GPose's end, a zone change, the unload): the load stops with no game call, the rest listed. Nothing when none runs.</summary>
    public void Stop(string reason)
    {
        if (Running)
            End(SceneLoadStage.Stopped, $"Stopped: {reason}");
    }

    // ---- Stages ----

    private void Replacing()
    {
        if (frames == 1)
        {
            deleted = [.. spawns.Views.Select(view => new ActorId(view.Actor.ObjectIndex, view.Actor.Address))];
            var actors = spawns.DeleteAll();
            var props = game.DeleteProps();
            var lights = game.DeleteLights();
            var (cameras, kept) = game.DeleteCameras();
            done.Add($"Replace: deleted {Count(actors, "spawned actor")}, {Count(props, "prop")}, {Count(lights, "light")} and {Count(cameras, "camera")}.");
            if (kept != null)
                Harmless($"Replace: the cameras weren't deleted: {kept.TrimEnd('.')}.");
        }
        if (deleted.All(actor => !game.Tracked(actor)))
            Next(SceneLoadStage.Spawning);
        else if (frames > ReplaceFrames)
        {
            Harmless($"Replace: {Count(deleted.Count(game.Tracked), "deleted actor")} still hadn't gone after {ReplaceFrames} frames.");
            Next(SceneLoadStage.Spawning);
        }
    }

    private void Spawning()
    {
        if (frames == 1)
            foreach (var entry in entries.Where(entry => !entry.Scene.You))
                Spawn(entry);
        foreach (var entry in entries.Where(entry => !entry.Scene.You && entry.Live != null && !entry.Settled && !entry.Failed))
        {
            if (View(entry) is not { } view)
            {
                Fail(entry, "it was gone before it loaded");
                continue;
            }
            if (view.Settled)
                Settle(entry);
        }
        var waiting = entries.Where(entry => !entry.Scene.You && entry.Live != null && !entry.Settled && !entry.Failed).ToList();
        if (waiting.Count == 0)
            Next(SceneLoadStage.Linking);
        else if (frames > SpawnFrames)
        {
            foreach (var entry in waiting)
                Fail(entry, $"it didn't load within {SpawnFrames} frames, so it stays as it is, without the rest of the scene");
            Next(SceneLoadStage.Linking);
        }
    }

    /// <summary>A clone of your GPose character for the saved spawn, with no plugin look of yours.</summary>
    private void Spawn(Entry entry)
    {
        var (view, why) = spawns.Clone(you.ObjectIndex, copyPosition: true, copyLook: false);
        if (view == null)
        {
            entry.Failed = true;
            left.Add($"{entry.Label} wasn't spawned: {why}");
            return;
        }
        var actor = new ActorId(view.Actor.ObjectIndex, view.Actor.Address);
        // Never below the GPose actors (200 on): a spawn there isn't one this load may touch.
        if (!GPoseIndices.InRange(actor.ObjectIndex))
        {
            spawns.Delete(actor.ObjectIndex);
            entry.Failed = true;
            left.Add($"{entry.Label} wasn't spawned: it appeared outside GPose's actors.");
            return;
        }
        entry.Live = actor;
        live[entry.Scene.Id] = actor;
        items[entry.Scene.Id] = SceneItem.Actor(actor, false);
        done.Add($"Spawned {entry.Label} as {view.Name}.");
    }

    /// <summary>The spawn has settled: placed in the frame and given its saved name.</summary>
    private void Settle(Entry entry)
    {
        entry.Settled = true;
        var actor = entry.Live!.Value;
        if (game.Place(actor, frame.Point(entry.Scene.Spot), frame.Facing(entry.Scene.Yaw)) is { } why)
            left.Add($"{entry.Label} wasn't placed: {why}");
        if (!SceneLoads.Fallback(entry.Scene.Name))
            game.Rename(actor, entry.Scene.Name, entry.Scene.Player);
    }

    private void Linking()
    {
        if (frames == 1)
            foreach (var entry in Spawned().Where(entry => entry.Scene.Links != null))
                Link(entry);
        foreach (var entry in entries.Where(entry => entry.Mcdf != null && !entry.McdfHandled))
        {
            if (!entry.Ready)
            {
                entry.McdfHandled = true;
                entry.Mcdf!.Drop();
                continue;
            }
            if (!entry.Mcdf!.Done)
                continue;
            entry.McdfHandled = true;
            var name = entry.McdfName;
            if (entry.Mcdf.Problem is { } unread)
            {
                entry.Mcdf.Drop();
                left.Add($"{entry.Label}: couldn't read its MCDF {name} ({unread.TrimEnd('.')}), so its .chara look is used instead.");
                continue;
            }
            var (applied, why) = entry.Mcdf.Apply(entry.Live!.Value);
            entry.McdfApplied = applied;
            if (applied)
            {
                done.Add($"{entry.Label}: applied its MCDF {name}{(why != null ? $" ({why.TrimEnd('.')})" : "")}.");
                if (entry.McdfNote is { } note)
                    done.Add($"{entry.Label}: {note}.");
            }
            else
                left.Add($"{entry.Label}: couldn't apply its MCDF {name} ({why?.TrimEnd('.')}), so its .chara look is used instead.");
        }
        var reading = entries.Any(entry => entry.Mcdf != null && !entry.McdfHandled);
        if (Wait(reading, Spawned(), LinkFrames, "the plugin links' redraws"))
        {
            foreach (var entry in entries.Where(entry => entry.Mcdf != null && !entry.McdfHandled))
            {
                entry.McdfHandled = true;
                entry.Mcdf!.Drop();
                left.Add($"{entry.Label}: its MCDF took too long to read, so its .chara look is used instead.");
            }
            Next(SceneLoadStage.Looking);
        }
    }

    /// <summary>
    /// The spawn's links through <see cref="ActorSpawns"/> and the adapter's Penumbra route, each refusal listed: the collection first (its
    /// redraw follows), then the Glamourer state or else the design, then the profile. The MCDF goes on once read.
    /// </summary>
    private void Link(Entry entry)
    {
        var links = entry.Scene.Links!;
        var actor = entry.Live!.Value;
        if (links.Collection is { } collection)
            Record(entry, game.SetCollection(actor, collection), $"its collection \"{collection.Name}\"");
        if (links.Glamourer is { } state)
        {
            var refused = spawns.ApplyState(actor.ObjectIndex, state);
            entry.Stated = refused == null;
            Record(entry, refused, "its Glamourer state");
            if (links.Design is { } skipped)
                Harmless($"{entry.Label}: skipped its design \"{skipped.Name}\" because its saved Glamourer state already has its look.");
        }
        else if (links.Design is { } design)
            Record(entry, spawns.SetDesign(actor.ObjectIndex, design), $"its design \"{design.Name}\"");
        if (links.Profile is { } profile)
            Record(entry, spawns.SetProfile(actor.ObjectIndex, profile), $"its profile \"{profile.Name}\"");
    }

    private void Looking()
    {
        if (frames == 1)
        {
            if (options.Takes(SceneParts.YourLook) && entries.FirstOrDefault(entry => entry.Scene.You) is { Scene.Look: { } yours } self)
                Record(self, game.ApplyLook(you, yours, false), "its look");
            if (options.Takes(SceneParts.Looks))
                foreach (var entry in Spawned().Where(entry => entry.Scene.Look != null))
                {
                    if (entry.McdfApplied)
                    {
                        done.Add($"{entry.Label}: its look comes from its MCDF file.");
                        // An MCDF holds no tints or wetness. Nothing else of the look goes on: a redraw would drop the MCDF's.
                        if (SceneLooks.HeldOnly(entry.Scene.Look!) is { } held)
                            Record(entry, game.ApplyLook(entry.Live!.Value, held, false), "its tints and wetness");
                        continue;
                    }
                    Record(entry, game.ApplyLook(entry.Live!.Value, entry.Scene.Look!, true), "its look");
                }
        }
        if (Wait(false, entries.Where(entry => entry.Ready), LookFrames, "the looks' redraws") && !(PutStatesBack() && frames <= LookFrames))
            Next(SceneLoadStage.Posing);
    }

    /// <summary>
    /// What only the saved Glamourer state holds again, once, on each spawn whose look's redraw dropped it (<see cref="ActorSpawns.ApplyStateOver"/>);
    /// whether any went on, so its redraw is waited for.
    /// </summary>
    private bool PutStatesBack()
    {
        var any = false;
        foreach (var entry in Spawned().Where(entry => entry.Stated && entry.Scene.Look != null && View(entry) is { Glamourer: false }).ToList())
        {
            entry.Stated = false;
            var (applied, why) = spawns.ApplyStateOver(entry.Live!.Value.ObjectIndex, entry.Scene.Links!.Glamourer!, entry.Scene.Look!.Look.Customize);
            if (why != null)
                left.Add($"{entry.Label}: couldn't put back its Glamourer state after its look, so colours set in Glamourer may be missing: {why.TrimEnd('.')}.");
            any |= applied;
        }
        if (any)
            quiet = 0;
        return any;
    }

    private void Posing()
    {
        if (frames == 1 && options.Takes(SceneParts.Actors))
            foreach (var entry in entries.Where(Hides))
                Record(entry, game.SetHidden(entry.Live!.Value, entry.Scene.Hidden), "its hidden state");
        // Every one stepped before any pose, so they start in the same frame. One already posed isn't: its freeze let its animation go, and
        // starting it again would take the freeze off.
        var held = frames > AnimateFrames ? [] : entries.Where(entry => entry.Ready && !entry.Posed && Animation(entry) is { } animation && !game.Animate(entry.Live!.Value, animation)).ToList();
        foreach (var entry in Posed().Where(entry => !held.Contains(entry)))
        {
            var actor = entry.Live!.Value;
            if (!game.Tracked(actor))
            {
                Fail(entry, "it was gone before its pose was applied");
                continue;
            }
            var reset = ResetsModel(entry);
            // Saved frozen with nothing to pose: only the freeze goes on.
            if (entry.Scene.Pose == null && entry.Scene.Model == null && !reset)
            {
                entry.Posed = true;
                game.Freeze(actor);
                continue;
            }
            if (!game.PoseReady(actor))
                continue;
            var model = entry.Scene.Model is { } saved ? frame.Model(saved).Value : (ActorTransform?)null;
            var (every, others) = SceneLoads.Positions(entry.Scene, game.Rests(actor), game.Drawn(actor));
            if (Dressing(entry, every))
                continue;
            var otherFace = SceneLoads.OtherFace(others);
            var (retry, why) = game.ApplyPose(actor, new ScenePose(entry.Scene.Pose, model, otherFace ? null : entry.Scene.Expressions, every, reset));
            if (retry)
                continue;
            entry.Posed = true;
            Record(entry, why, entry.Scene.Pose != null && (model != null || reset) ? "its pose and model transform" : entry.Scene.Pose != null ? "its pose" : "its model transform");
            if (otherFace && entry.Scene.Pose?.Bones.Keys.Any(name => name.StartsWith(ImportChoice.FacePrefix, StringComparison.Ordinal)) == true)
                left.Add($"{entry.Label}: its face isn't the one the pose was saved on, so its face bones were only turned and scaled, and its expression sliders are at 0.");
            if (entry.Scene.Pose != null && SceneLoads.OtherParts(others) is { } parts)
                left.Add($"{entry.Label}: {parts}");
            // Right after its pose, before its animation carries it off.
            if (entry.Scene.Frozen)
                game.Freeze(actor);
        }
        var waiting = Posed().ToList();
        if (held.Count > 0 || waiting.Count > 0 && frames <= PoseFrames)
            return;
        foreach (var entry in waiting)
            left.Add($"{entry.Label}: its pose wasn't applied because the actor wasn't ready within {PoseFrames} frames, or an edit was still in progress.");
        game.StopWatching();
        Next(SceneLoadStage.Placing);
    }

    private void Placing()
    {
        var loading = scene!;
        if (options.Takes(SceneParts.Props))
            foreach (var entry in loading.Props)
            {
                var (prop, why) = game.AddProp(frame.Prop(entry.Prop));
                Part(why, $"Prop '{entry.Prop.Label}'");
                if (prop is not { } id)
                    continue;
                items[entry.Id] = SceneItem.Prop(id);
                Attach(BoneLinkTarget.Prop(id), entry.Prop.Link, $"Prop '{entry.Prop.Label}'");
            }
        if (options.Takes(SceneParts.Lights))
        {
            var copies = new List<(int Light, WorldLightSpot Original)>();
            foreach (var entry in loading.Lights)
            {
                var (light, why) = game.AddLight(frame.Light(entry.Light));
                Part(why, $"Light '{entry.Light.Name}'");
                if (light is not { } id)
                    continue;
                items[entry.Id] = SceneItem.Light(id);
                Attach(BoneLinkTarget.Light(id), entry.Light.Link, $"Light '{entry.Light.Name}'");
                // Elsewhere the zone hasn't the light it was copied from.
                if (entry.World is { } original && ScenePlacement.WhereSavedAllowed(loading, territory))
                    copies.Add((id, original));
            }
            if (copies.Count > 0 && game.HideOriginals(copies) is { Count: > 0 } lit)
                foreach (var entry in loading.Lights)
                    if (items.TryGetValue(entry.Id, out var item) && lit.TryGetValue(item.Id, out var on))
                        left.Add($"Light '{entry.Light.Name}': the world light it was copied from wasn't turned off: {on.TrimEnd('.')}.");
        }
        if (options.Takes(SceneParts.Cameras) && loading.Cameras.Count > 0)
        {
            // Each camera loaded becomes current: the scene's current one last.
            foreach (var entry in loading.Cameras.OrderBy(entry => entry.Current))
            {
                var orbit = SceneLoads.Orbit(entry.Orbit, live);
                if (entry.Orbit != null && orbit == null)
                    left.Add($"Camera '{entry.Camera.Name}' orbited an actor that wasn't loaded, so it orbits the GPose target.");
                var track = SceneLoads.Orbit(entry.Track, live);
                if (entry.Track != null && track == null)
                    left.Add($"Camera '{entry.Camera.Name}' tracked an actor that wasn't loaded, so it no longer tracks anything.");
                var (camera, why) = game.AddCamera(SceneLoads.Camera(entry.Camera, loading.Origin, frame), orbit, track);
                if (camera is { } id)
                    items[entry.Id] = SceneItem.Camera(id);
                Part(why, $"Camera '{entry.Camera.Name}'");
            }
            if (!loading.Cameras.Any(entry => entry.Current) && game.SelectCamera(0) is { } back)
                Harmless($"Couldn't switch back to the default camera: {back}");
        }
        if (options.Takes(SceneParts.Environment) && loading.Environment is { } environment)
        {
            var applied = game.ApplyEnvironment(environment);
            if (applied.Applied != WorldParts.None)
                done.Add($"Applied the environment ({EnvFields.Titles(applied.Applied).ToLowerInvariant()}).");
            left.AddRange(applied.Notes.Select(note => $"The environment: {note}"));
        }
        if (Fog is { } fog)
        {
            if (game.ApplyFog(SceneLoads.Fog(fog, loading.Origin, frame)) is { } fogErr)
                left.Add($"The fog: {fogErr}");
            else
                done.Add("Applied the fog.");
        }
        if (Effects is { } effects)
        {
            if (game.ApplyEffects(Linked(SceneLoads.Effects(effects, loading.Origin, frame))) is { } fxErr)
                left.Add($"Effects: {fxErr}");
            else
                done.Add("Applied native post-processing effects.");
        }
        Next(SceneLoadStage.Done);
    }

    // ---- Steps ----

    /// <summary>What the actor played as the scene was saved, when this load puts Slappy &amp; Grabby's setup back; null for nothing.</summary>
    private SceneAnimation? Animation(Entry entry) =>
        options.Takes(SceneParts.Links) ? scene!.Slappy?.Actors.FirstOrDefault(actor => actor.Actor == entry.Scene.Id)?.Animation : null;

    /// <summary>The fog this load puts on: it goes with the environment; an older scene kept it with the effects. Null leaves the fog as it is.</summary>
    private HeightFogSettings? Fog => options.Takes(SceneParts.Environment) && (scene!.Fog ?? scene.Effects?.HeightFog) is { Enabled: true } fog ? fog : null;

    /// <summary>The effects this load puts on, or null.</summary>
    private PostFxRecord? Effects => options.Takes(SceneParts.Effects) && scene!.Effects is { HoldsAnything: true } effects ? effects : null;

    /// <summary>
    /// The effects following the light and the actor this load made or posed for the scene's (<see cref="SceneEffectLinks"/>). Without one the
    /// effect follows none, listed: an older file holds only the ids of the session it was saved in, which name something else now.
    /// </summary>
    private PostFxRecord Linked(PostFxRecord effects)
    {
        var links = scene!.EffectLinks;
        if (effects.GodRays is { } rays && (links?.Light != null || rays.LinkedLightId != null))
        {
            int? light = links?.Light is { } id && items.TryGetValue(id, out var item) ? item.Id : null;
            effects = effects with { GodRays = rays with { LinkedLightId = light } };
            if (light == null && rays is { Enabled: true, SourceMode: GodRaySourceMode.Light })
                left.Add("Effects: the light the god rays followed wasn't loaded, or the file doesn't say which it was. Pick one again.");
        }
        if (effects.BokehDof is { } dof && (links?.Actor != null || dof.TargetActorIndex != null))
        {
            var target = SceneLoads.Orbit(links?.Actor, live)?.ObjectIndex;
            effects = effects with { BokehDof = dof with { TargetActorIndex = target } };
            if (target == null && dof is { Enabled: true, FocusMode: DofFocusMode.TargetEyeAF })
                left.Add("Effects: the actor the depth of field focused on wasn't loaded, or the file doesn't say who it was. Pick one again.");
        }
        return effects;
    }

    /// <summary>Whether the actor's hidden state changes: it was saved hidden, or it is your character, saved shown and hidden now (a spawn is new, so shown).</summary>
    private bool Hides(Entry entry) => entry.Ready && (entry.Scene.Hidden || entry.Scene.You && game.Hidden(entry.Live!.Value));

    /// <summary>
    /// Whether the skeleton of a hairstyle or gear your look just put on may still be loading: it goes on in place, with no redraw to wait for,
    /// and some of the partials the pose was saved on aren't there yet. For <see cref="DressFrames"/> frames at most.
    /// </summary>
    private bool Dressing(Entry entry, IReadOnlySet<int> every) => frames <= DressFrames && options.Takes(SceneParts.YourLook) &&
        entry.Scene is { You: true, Look: not null, Pose: not null, Rests: { } rests } && !rests.Keys.All(every.Contains);

    /// <summary>Whether your character, saved without a model transform, has one to take off: the scene is placed around where it stands without it.</summary>
    private bool ResetsModel(Entry entry) => entry.Scene is { You: true, Model: null } && game.You is { Model: not null };

    /// <summary>
    /// Whether a wait ends now: nothing <paramref name="busy"/> and none of <paramref name="actors"/> redrawing or unsettled for
    /// <see cref="QuietFrames"/> frames in a row, or <paramref name="cap"/> frames passed (what still redraws listed).
    /// </summary>
    private bool Wait(bool busy, IEnumerable<Entry> actors, int cap, string what)
    {
        var list = actors.ToList();
        var unsettled = list.Where(entry => !Calm(entry)).ToList();
        quiet = busy || unsettled.Count > 0 ? 0 : quiet + 1;
        if (quiet >= QuietFrames)
            return true;
        if (frames <= cap)
            return false;
        if (unsettled.Count > 0)
            left.Add($"{string.Join(", ", unsettled.Select(entry => entry.Label))}: {what} took too long, so loading continued.");
        return true;
    }

    /// <summary>Whether the actor is drawn and still: no redraw under way or asked for, and a spawn settled.</summary>
    private bool Calm(Entry entry)
    {
        var actor = entry.Live!.Value;
        if (game.Redrawing(actor))
            return false;
        return entry.Scene.You || View(entry) is { Settled: true };
    }

    private IEnumerable<Entry> Spawned() => entries.Where(entry => !entry.Scene.You && entry.Ready);

    private IEnumerable<Entry> Posed() => options.Takes(SceneParts.Poses)
        ? entries.Where(entry => entry.Ready && !entry.Posed && (entry.Scene.Pose != null || entry.Scene.Model != null || entry.Scene.Frozen || ResetsModel(entry)))
        : [];

    private SpawnView? View(Entry entry) =>
        entry.Live is { } actor ? spawns.Views.FirstOrDefault(view => view.Actor.ObjectIndex == actor.ObjectIndex && view.Actor.Address == actor.Address) : null;

    private void Fail(Entry entry, string why)
    {
        entry.Failed = true;
        left.Add($"{entry.Label}: {why}.");
    }

    private void Record(Entry entry, string? why, string what)
    {
        if (why == null)
            done.Add($"{entry.Label}: applied {what}.");
        else
            left.Add($"{entry.Label}: couldn't apply {what}: {why.TrimEnd('.')}.");
    }

    /// <summary>The light or prop made attached to its saved bone, on the actor this load made or posed for the link's scene id; listed when that actor wasn't loaded.</summary>
    private void Attach(BoneLinkTarget target, BoneLinkRecord? link, string what)
    {
        if (link == null)
            return;
        if (!live.TryGetValue(link.Actor, out var actor))
        {
            left.Add($"{what} was attached to an actor that wasn't loaded. It stays where the scene put it, unattached.");
            return;
        }
        if (game.Attach(target, actor, link) is { } why)
            left.Add($"{what} couldn't be attached to {link.Bone}: {why.TrimEnd('.')}.");
        else
            done.Add($"{what} is attached to {link.Bone} again.");
    }

    private void Part(string? why, string what)
    {
        if (why == null)
            done.Add($"Loaded {what}.");
        else
            left.Add($"{what} wasn't loaded: {why.TrimEnd('.')}.");
    }

    /// <summary>The next stage that has something to do, the one ended timed; Done when none has.</summary>
    private void Next(SceneLoadStage from)
    {
        if (Running)
            stages.Add(new SceneStageTime(Stage, frames));
        var next = from;
        while (next < SceneLoadStage.Done && !Needed(next))
            next++;
        Stage = next;
        frames = 0;
        quiet = 0;
        // Linking skipped (no spawn of its own ready for links): a read under way for a spawn that failed has nothing to go on.
        if (next > SceneLoadStage.Linking)
            DropReads();
        if (next == SceneLoadStage.Done)
        {
            Folders();
            if (options.Takes(SceneParts.Links) && scene!.Slappy is { } slappy && game.RestoreSlappy(slappy, live) is { } why)
                left.Add($"The scene's Slappy & Grabby links weren't put back: {why}.");
        }
    }

    /// <summary>The scene's folders made again with the parts this load made or posed; a folder whose parts all stayed out isn't made.</summary>
    private void Folders()
    {
        var loading = scene!;
        if (loading.Folders.Count == 0)
            return;
        var setups = new Dictionary<Guid, LightSetupGroup>();
        foreach (var folder in loading.Folders)
        {
            if (folder.Setup is not { } setup)
                continue;
            var group = setups[folder.Id] = SceneLoads.Setup(setup, frame, live);
            // A Lights folder holds only lights: without them in the load it isn't made, so its actor isn't worth a note.
            if (setup.Subject != null && group.Subject == null && options.Takes(SceneParts.Lights))
                left.Add($"Folder '{folder.Name}': its lighting setup was set on an actor that wasn't loaded. Use Set centre to choose another.");
        }
        int made;
        IReadOnlyList<string> problems;
        try
        {
            (made, problems) = game.RestoreFolders(loading.Folders, items, setups);
        }
        catch (Exception e)
        {
            // The load itself is done: what went wrong with the folders is listed rather than lost after the last stage.
            left.Add($"Folders: couldn't create the scene's folders: {e.Message.TrimEnd('.')}.");
            return;
        }
        if (made > 0)
            done.Add($"Restored the scene's {Count(made, "folder")} in the list.");
        if (made < loading.Folders.Count)
            Harmless($"Skipped {Count(loading.Folders.Count - made, "folder")}: nothing in them was loaded.");
        left.AddRange(problems.Select(problem => $"Folders: {problem.TrimEnd('.')}."));
    }

    /// <summary>Drops every MCDF read not applied, its folder with it.</summary>
    private void DropReads()
    {
        foreach (var entry in entries.Where(entry => entry.Mcdf != null && !entry.McdfHandled))
        {
            entry.McdfHandled = true;
            entry.Mcdf!.Drop();
        }
    }

    private bool Needed(SceneLoadStage stage)
    {
        var loading = scene!;
        return stage switch
        {
            SceneLoadStage.Replacing => options.Replace,
            SceneLoadStage.Spawning => entries.Any(entry => !entry.Scene.You),
            SceneLoadStage.Linking => options.Takes(SceneParts.Links) && Spawned().Any(entry => entry.Scene.Links != null),
            SceneLoadStage.Looking => options.Takes(SceneParts.Looks) && Spawned().Any(entry => entry.Scene.Look != null) ||
                                      options.Takes(SceneParts.YourLook) && entries.Any(entry => entry.Scene.You && entry.Scene.Look != null),
            SceneLoadStage.Posing => Posed().Any() || entries.Any(entry => entry.Ready && Animation(entry) != null) || options.Takes(SceneParts.Actors) && entries.Any(Hides),
            SceneLoadStage.Placing => options.Takes(SceneParts.Props) && loading.Props.Count > 0 || options.Takes(SceneParts.Lights) && loading.Lights.Count > 0 ||
                                      options.Takes(SceneParts.Cameras) && loading.Cameras.Count > 0 ||
                                      options.Takes(SceneParts.Environment) && loading.Environment != null || Fog != null || Effects != null,
            _ => true,
        };
    }

    /// <summary>A cancel or a stop: the stage under way timed, what wasn't loaded listed, the MCDF reads not applied dropped, the pose watches off.</summary>
    private void End(SceneLoadStage end, string why)
    {
        var at = Stage;
        stages.Add(new SceneStageTime(at, frames));
        Stage = end;
        problem = why;
        DropReads();
        game.StopWatching();
        for (var stage = at; stage < SceneLoadStage.Done; stage++)
            if (Rest(stage) is { } rest)
                left.Add($"{why}: {rest}");
        if (scene!.Folders.Count > 0)
            left.Add($"{why}: the scene's folders weren't created in the list.");
        if (options.Takes(SceneParts.Links) && scene.Slappy != null)
            left.Add($"{why}: the scene's Slappy & Grabby links weren't put back.");
    }

    /// <summary>What a stage not finished leaves undone, or null when it had nothing to do.</summary>
    private string? Rest(SceneLoadStage stage)
    {
        var loading = scene!;
        return stage switch
        {
            SceneLoadStage.Replacing when options.Replace => "some old spawned actors may still be there.",
            SceneLoadStage.Spawning when entries.Any(entry => !entry.Scene.You && !entry.Settled && !entry.Failed) =>
                "some actors weren't spawned or placed; those already spawned stay.",
            SceneLoadStage.Linking when options.Takes(SceneParts.Links) && entries.Any(entry => !entry.Scene.You && entry.Scene.Links != null && !entry.Failed) =>
                "some plugin links and MCDF files weren't applied.",
            SceneLoadStage.Looking when options.Takes(SceneParts.Looks) || options.Takes(SceneParts.YourLook) => "some looks weren't applied.",
            SceneLoadStage.Posing when options.Takes(SceneParts.Poses) && entries.Any(entry => !entry.Posed && (entry.Scene.Pose != null || entry.Scene.Model != null || entry.Scene.Frozen || ResetsModel(entry))) =>
                "some poses, model transforms and motion freezes weren't applied.",
            SceneLoadStage.Placing when Needed(SceneLoadStage.Placing) => "the props, lights, cameras, environment and effects weren't loaded.",
            _ => null,
        };
    }

    /// <summary>Lists what was left out though saving the scene again loses nothing by it (<see cref="Whole"/>).</summary>
    private void Harmless(string what)
    {
        left.Add(what);
        harmless++;
    }

    private void Reset()
    {
        entries.Clear();
        live.Clear();
        items.Clear();
        done.Clear();
        left.Clear();
        harmless = 0;
        stages.Clear();
        deleted = [];
        warning = null;
        problem = null;
        frames = 0;
        quiet = 0;
        Stage = SceneLoadStage.Idle;
    }

    private static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
}
