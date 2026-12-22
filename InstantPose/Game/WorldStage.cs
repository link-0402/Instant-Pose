using System.Numerics;

namespace InstantPose.Game;

/// <summary>
/// The game calls behind <see cref="WorldStage"/> (<see cref="StageGame"/>): shared groups made from their <c>.sgb</c> and destroyed, their
/// timelines played and stopped and their instances walked; plain BG models made, placed once loaded and destroyed; standalone VFX made with
/// their fade and run, and destroyed. A handle is the object's address, used only while the game still holds it as this game made it.
/// </summary>
internal interface IStageGame
{
    /// <summary>Starts the scans in the background the first time; never waits.</summary>
    void Prepare();

    /// <summary>Whether every scan has finished and matched once.</summary>
    bool Ready { get; }

    /// <summary>Why stages can't be shown, once the scans have finished; null while they run or when all matched.</summary>
    string? Problem { get; }

    /// <summary>A new shared group at the transform; 0 when the game made none.</summary>
    nint CreateGroup(string path, StageTransform transform);

    /// <summary>Whether the group is still this game's: the virtual table it had at the create, its layout still the global one.</summary>
    bool GroupAlive(nint group);

    /// <summary>Whether the group's file and its timelines have loaded, so a timeline played now plays.</summary>
    bool GroupLoaded(nint group);

    /// <summary>Whether the group's file has loaded, and its nested groups' files, so its instances are made, whether it has timelines or not.</summary>
    bool GroupFileLoaded(nint group);

    /// <summary>Plays the group's timeline in the slot; what the game returned (not proof it plays).</summary>
    bool PlayTimeline(nint group, uint slot);

    void StopTimeline(nint group, uint slot);

    /// <summary>Adds the address of each of the group's instances, nested groups' included, to the set.</summary>
    void AddInstances(nint group, ISet<nint> into);

    void DestroyGroup(nint group);

    /// <summary>A new BG model with the transform written; 0 when the game made none.</summary>
    nint CreateModel(string path, StageTransform transform);

    bool ModelAlive(nint model);

    /// <summary>The model's resource load state (<see cref="WorldStage.ModelLoaded"/> once loaded), -1 without a resource.</summary>
    int ModelLoadState(nint model);

    /// <summary>Writes the transform again and tells the scene, once the model has loaded.</summary>
    void PlaceModel(nint model, StageTransform transform);

    void DestroyModel(nint model);

    /// <summary>A new standalone VFX at the transform with the fade, running; 0 when the game made none.</summary>
    nint CreateVfx(string path, StageTransform transform, float[] fade);

    bool VfxAlive(nint vfx);

    void DestroyVfx(nint vfx);

    /// <summary>
    /// Forgets the world as last read, so the next model or VFX check reads it again, once, for every check after it (a generated stage holds
    /// thousands of pieces: one read a tick, not one a piece). The stage calls it at the start of each tick and of each teardown; what this
    /// game makes meanwhile counts as in the world.
    /// </summary>
    void RereadWorld();

    /// <summary>
    /// Whether the world's read stopped at its cap before the ring closed (read now when due). While it did, a piece not found in it is
    /// unknown, not gone: its virtual table still decides, so it is still destroyed on teardown.
    /// </summary>
    bool WorldCapped { get; }
}

/// <summary>The stage's lights as the light list holds them (<see cref="StageLightList"/>): made with a label, deleted, looked up, moved.</summary>
internal interface IStageLights
{
    (int? Id, string? Problem) Add(LightValues values, string label);

    void Delete(int id);

    bool Has(int id);

    void Move(int id, Vector3 by);
}

/// <summary>
/// The stage's lights in Instant Pose's light list, so they show in the Lights tab to edit or delete like any other; marked as the stage's
/// (<see cref="LightView.Stage"/>), so no scene, autosave, lighting setup or light preset takes them, as a studio set's.
/// </summary>
internal sealed class StageLightList(LightList list) : IStageLights
{
    public (int? Id, string? Problem) Add(LightValues values, string label)
    {
        var (made, problem) = list.Load(values, true, label, stage: true);
        return (made?.Id, problem);
    }

    public void Delete(int id) => list.Delete(id);

    public bool Has(int id) => list.Has(id);

    public void Move(int id, Vector3 by)
    {
        if (list.Read(id) is { } read)
            list.Set(id, read.Values with { Position = read.Values.Position + by }, LightFields.Position);
    }
}

/// <summary>The time lock as the stage uses it (<see cref="StageTimeLocks"/>): the time held (null while unlocked), set, released.</summary>
internal interface IStageTime
{
    long? Held { get; }

    string? SetMinute(int minute);

    string? SetTime(long time);

    void Release(string reason);
}

/// <summary>The stage's time through the World editor's time lock (<see cref="WorldLocks"/>).</summary>
internal sealed class StageTimeLocks(WorldLocks locks) : IStageTime
{
    public long? Held => locks.HeldTime;

    public string? SetMinute(int minute) => locks.SetMinute(minute);

    public string? SetTime(long time) => locks.SetTime(time);

    public void Release(string reason) => locks.ReleaseTime(reason);
}

/// <summary>What a stage piece is: a shared group, a plain model, a terrain plate (a model too) or a standalone VFX.</summary>
internal enum StagePieceKind
{
    Group,
    Model,
    Plate,
    Vfx,
}

/// <summary>
/// A spawned piece as the stage holds it: what it is, its address (0 when the game made none), the transform it was made at (moved by the
/// stage's offset) and, for a model or plate, whether it is placed (for a group, whether its file has loaded or it is gone); how long it has
/// waited (a model or plate to load, a group since it was made), and whether it was reported for not loading in <see cref="WorldStage.LoadSeconds"/>.
/// </summary>
internal sealed record StageSpawn(string Key, string Path, nint Address, StageTransform Transform)
{
    public bool Placed { get; set; }

    public double Waited { get; set; }

    public bool Late { get; set; }
}

/// <summary>
/// A duty scene rebuilt around the selected actor, on top of the void (the vault's Duty Scene Rebuild, Bridge spikes of 2026-12-14): the
/// stage's shared groups, models, terrain plates and VFX spawned client-side, its floor timeline played, its lights made in the light list and
/// its minute of the day locked, all moved by the translation that takes the duty's player start to the actor (<see cref="StagePlacement.Target"/>).
/// <list type="bullet">
/// <item>Only pieces within <see cref="Radius"/> of the duty's start (in XZ) and <see cref="VerticalBand"/> of it in Y are spawned, through a queue drained nearest-first, at most
/// <see cref="SpawnsPerTick"/> a tick; the show makes the first of them at once (all of a small stage). A radius change makes the stage again,
/// as a move does. The Ground switch spawns or destroys the terrain plates; a plate is within the radius when any of its square is
/// (<see cref="PlateDistance"/>). The world is read at most once a tick and once a teardown for every model and VFX check
/// (<see cref="IStageGame.RereadWorld"/>).</item>
/// <item>A duty without a curated file is shown from its layout (<see cref="ShowTerritory"/>): read once in the background and built by
/// <see cref="StageBuilder"/>; a curated file for the same zone wins.</item>
/// <item>Showing one turns the void on; the void's sweep passes the stage's own instances by (<see cref="Owned"/>). The groups are walked for
/// them each tick (a group's children arrive as it loads) until the queue is empty, every group's file has loaded (or waited
/// <see cref="LoadSeconds"/>) and the walk has found nothing new for <see cref="WalkSettleSeconds"/>; a move, a respawn and a timeline played or
/// stopped walk again. Turning the void off, any way, removes the stage first (<see cref="WorldVoid.Leaving"/>). The void is handed back: when
/// the show turned it on, the stage's checkbox turns it off again; on already, it stays on.</item>
/// <item>Models and plates are placed and the floor timeline and the animated states played on the tick once they have loaded; a timeline
/// played before its group has loaded reports success and does nothing. A piece still queued is waited for. A model, plate or group
/// not loaded after <see cref="LoadSeconds"/> is reported; a model or plate is still placed when it loads later, and a group loading later
/// walks the groups again; a timeline waiting on its group is given up on. Nothing plays by itself but the floor; an animated state plays only when asked
/// (<see cref="PlayTimeline"/>), and plays again after a move or respawn.</item>
/// <item>Removed on its checkbox, any void off, GPose end, a zone change, logout and unload, whatever is still queued dropped: lights deleted,
/// the floor timeline and the animated states stopped, then the VFX, the models, the plates and the groups destroyed, each only while the game
/// still holds it. In another zone than the show's the groups are forgotten unwritten (the layout's are gone); on a zone change and logout the
/// lights are left to the light list's own forget.</item>
/// <item>The time as it was before the show (locked at its time, or unlocked) is put back when the stage goes by its checkbox or a void off in
/// GPose, unless the time was changed since; GPose end and the other exits leave it to the world's own restore. A stage without a minute
/// leaves the time alone.</item>
/// <item>The stage's lights are the <see cref="MaxLights"/> nearest its start, of those within <see cref="LightBand"/> of it in Y; a stage light deleted in the Lights tab is dropped from the
/// stage's, and when none is left the Duty lights switch reads off. They are left out of scene saves (<see cref="StageLightList"/>).</item>
/// <item>The duty sky (<see cref="StageSky"/>, the Duty sky switch, on by default) is started with the show when the stage's file names one, and
/// stopped first on every removal (its file released on a zone change and logout too: the reference is ours, not the layout's); a move keeps
/// it. Its failure, a failed scan included, leaves the stage shown.</item>
/// </list>
/// No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class WorldStage
{
    /// <summary>A resource handle's load state once loaded.</summary>
    public const int ModelLoaded = 7;

    /// <summary>How long a model, plate, group or timeline may take to load before the stage gives up on it.</summary>
    public const double LoadSeconds = 15;

    /// <summary>The most pieces (groups, models, plates and VFX) made in one tick.</summary>
    public const int SpawnsPerTick = 32;

    /// <summary>
    /// The stage's radius around the duty's start in XZ, in metres: by default (all of it: The Final Day's nebula backdrop shows only at 2000;
    /// The Final Steps of Faith at 2000, about 1170 pieces, ran fine in the game round of 2026-12-14), and the range it is held to.
    /// </summary>
    public const float DefaultRadius = 2000, MinRadius = 50, MaxRadius = 2000;

    /// <summary>The most lights a stage makes, those nearest its start.</summary>
    public const int MaxLights = 16;

    /// <summary>How far above or below the duty's start, in metres, a piece may be to be made (the plates aside).</summary>
    public const float VerticalBand = 150;

    /// <summary>
    /// The same for a light: wider, as an arena's key light may hang high above it (u5e1's overhead spot, 191 m up); a cutscene set's lights
    /// 500 m below (The Final Day's) stay out.
    /// </summary>
    public const float LightBand = 300;

    /// <summary>How long the walk must find nothing new, every group loaded, before it stops.</summary>
    public const double WalkSettleSeconds = 1;

    /// <summary>The most problems listed (and warned); the rest are only counted.</summary>
    public const int MaxProblems = 5;

    public const string NotGPosing = "Enter GPose to show a stage.";
    public const string NoActor = "Select an actor in GPose first.";
    public const string HandMade = "A hand-made stage has no layer switches.";

    public const string NoGenerator = "No duty's stage can be generated here.";

    public const string Scanning = "The stage is still getting ready. Try again in a moment.";
    public const string Unavailable = "Stages aren't available in this game version.";
    public const string NotShown = "No stage is shown.";
    public const string WorldCapped = "The world holds more objects than the stage reads, so a piece it doesn't find counts as still there.";

    private readonly IStageGame game;
    private readonly StageSky sky;
    private readonly WorldVoid world;
    private readonly IStageLights lights;
    private readonly IStageTime time;
    private readonly Func<uint> territory;
    private readonly Func<bool> gposing;
    private readonly Func<Vector3?> target;
    private readonly Action<string>? warn;
    private readonly Func<uint, IReadOnlySet<int>?, StageBuild>? generated;

    private readonly List<StageSpawn> groups = [];
    private readonly List<StageSpawn> models = [];
    private readonly List<StageSpawn> plates = [];
    private readonly List<StageSpawn> vfx = [];
    // The pieces still to make, nearest the duty's start first, and how many were made (or tried) since the last spawn.
    private readonly List<Pending> queue = [];
    private int made;
    private readonly List<int> lightIds = [];
    private readonly HashSet<nint> owned = [];
    // GPose Together's layers by zone (null: the defaults), over the settings' (SetLobbyLayers).
    private readonly Dictionary<uint, IReadOnlySet<int>?> lobbyLayers = [];
    // Where the show asked for puts the stage (GPose Together's controller's offset) instead of around the selected actor; null for there.
    private Vector3? showAt;
    private bool floorPending;
    // The zone a waiting show was asked for in.
    private uint pendingZone;
    // The animated states asked for and waiting for their group, those played (to stop on removal and play again after a move), and the last
    // played per group. A group keeps one of each: its last asked for and its last played (a stop clears it), so a move replays just that.
    private readonly List<(string Group, uint Slot)> plays = [];
    private readonly HashSet<(string Group, uint Slot)> playing = [];
    // Every slot played on the groups made since they were (one replaced included), each stopped before its group goes.
    private readonly HashSet<(string Group, uint Slot)> started = [];
    private readonly Dictionary<string, (uint Slot, bool Returned)> lastPlayed = new(StringComparer.OrdinalIgnoreCase);
    // Whether the walk has stopped, and how long it has found nothing new.
    private bool walkDone;
    private double walkSettled;
    // Whether this show's problems already say the world's read was capped.
    private bool worldCapReported;
    // Seconds until the world is asked again whether it is past what is read.
    private double capWait;
    private readonly List<string> problems = [];
    private int failures;
    // The time held before the show (null: unlocked) and the time the show set (null: it set none).
    private long? timeBefore;
    // The duty sky's weather the waiting show was asked with; 0 for its default.
    private byte pendingWeather;
    private long? timeSet;
    // Whether the show turned the void on (so the stage's removal turns it off again).
    private bool voidOurs;

    /// <summary>A piece waiting in the queue: its kind, key, path, transform in the duty's world, fade (a VFX's) and XZ distance from the start.</summary>
    private sealed record Pending(StagePieceKind Kind, string Key, string Path, StageTransform Transform, float[]? Fade, float Distance);

    /// <param name="generated">
    /// A duty's generated scene by its zone, its layers on by default or as the set says (<see cref="StageGenerator.Get"/>): read in the
    /// background, so it may still be getting ready.
    /// </param>
    public WorldStage(IStageGame game, StageSky sky, StageCatalog catalog, WorldVoid world, IStageLights lights, IStageTime time, Func<uint> territory,
        Func<bool> gposing, Func<Vector3?> target, Action<string>? warn = null, Func<uint, IReadOnlySet<int>?, StageBuild>? generated = null)
    {
        this.generated = generated;
        this.game = game;
        this.sky = sky;
        Catalog = catalog;
        this.world = world;
        this.lights = lights;
        this.time = time;
        this.territory = territory;
        this.gposing = gposing;
        this.target = target;
        this.warn = warn;
        Selected = catalog.Scenes.Count > 0 ? catalog.Scenes[0].Id : "";
        world.Excluded = () => owned;
        // A void off in GPose (its checkbox, Reset all) puts the time back too; one forgotten unwritten or after GPose leaves it.
        world.Leaving = (dropped, reason) => Remove(reason, dropped, putTimeBack: !dropped && gposing());
        // Any void off (its checkbox, Reset all, release_all), even with the void already off, ends a show still waiting.
        world.Restoring = _ => CancelPending();
    }

    public StageCatalog Catalog { get; }

    /// <summary>The picker's stage id.</summary>
    public string Selected { get; set; }

    /// <summary>The stage shown; null while none is.</summary>
    public StageScene? Scene { get; private set; }

    public bool On => Scene != null;

    /// <summary>The zone the stage was shown in; 0 while none is.</summary>
    public uint Territory { get; private set; }

    /// <summary>Whether the floor timeline plays the ice floor (the duty's own) rather than the dark one.</summary>
    public bool IceFloor { get; private set; } = true;

    /// <summary>Whether the stage's lights are made with it; reads off once every one of them was deleted elsewhere.</summary>
    public bool DutyLights { get; private set; } = true;

    /// <summary>Whether the stage's duty sky is shown with it, when its file names one.</summary>
    public bool DutySky { get; private set; } = true;

    /// <summary>Whether the stage's terrain plates are spawned with it, when it has any.</summary>
    public bool Ground { get; private set; } = true;

    /// <summary>How far from the duty's start, in XZ, pieces are spawned; <see cref="MinRadius"/> to <see cref="MaxRadius"/>.</summary>
    public float Radius { get; private set; } = DefaultRadius;

    /// <summary>The duty sky: its state, file, weather and problem.</summary>
    public StageSky Sky => sky;

    /// <summary>The translation the stage is shown with: the actor's position less the duty's player start.</summary>
    public Vector3 Offset { get; private set; }

    /// <summary>
    /// What went wrong after the stage came up (a piece the game didn't make or load), shown under the checkbox: the first
    /// <see cref="MaxProblems"/>, then how many more; null when none.
    /// </summary>
    public string? Problem => problems.Count == 0 ? null
        : failures > problems.Count ? $"{string.Join(" ", problems)} And {failures - problems.Count} more." : string.Join(" ", problems);

    /// <summary>How many pieces failed since the show (made by none, gone, not loaded).</summary>
    public int Failures => failures;

    /// <summary>The pieces made (or tried) since the last show, move or respawn.</summary>
    public int Made => made;

    /// <summary>The pieces still waiting to be made.</summary>
    public int Queued => queue.Count;

    /// <summary>Whether the groups are still walked each tick for their instances.</summary>
    public bool Walking => On && !walkDone;

    /// <summary>The instance addresses of the stage's groups as last walked, which the void passes by.</summary>
    public IReadOnlySet<nint> Owned => owned;

    public IReadOnlyList<StageSpawn> Groups => groups;

    public IReadOnlyList<StageSpawn> Models => models;

    public IReadOnlyList<StageSpawn> Plates => plates;

    public IReadOnlyList<StageSpawn> Vfx => vfx;

    public IReadOnlyList<int> LightIds => lightIds;

    /// <summary>Whether the floor timeline still waits for its group to load.</summary>
    public bool FloorPending => floorPending;

    /// <summary>The slot last played and what the game returned; null before any.</summary>
    public (uint Slot, bool Returned)? FloorPlayed { get; private set; }

    /// <summary>Each group's animated state last played (<see cref="PlayTimeline"/>) and what the game returned, by group key.</summary>
    public IReadOnlyDictionary<string, (uint Slot, bool Returned)> LastPlayed => lastPlayed;

    /// <summary>The animated states played and not stopped since, by group key and slot.</summary>
    public IReadOnlyCollection<(string Group, uint Slot)> Playing => playing;

    /// <summary>The animated states asked for that wait for their group to be made or loaded.</summary>
    public IReadOnlyList<(string Group, uint Slot)> PendingPlays => plays;

    /// <summary>Starts the scans, the sky's too, in the background (the World editor's draw), so a show doesn't wait for them.</summary>
    public void Prepare()
    {
        game.Prepare();
        sky.Prepare();
    }

    /// <summary>The problem a show would refuse with before it touches anything, or null: not in GPose, the scans failed or still run.</summary>
    public string? Refusal => !gposing() ? NotGPosing : game.Problem != null ? Unavailable : !game.Ready ? Scanning : null;

    /// <summary>
    /// Shows the stage (another one shown is removed first) around the selected actor, turning the void on; null when done, else why not. A
    /// generated scene's id (<see cref="StageIds.Generated"/>) shows it as <see cref="ShowTerritory"/> does.
    /// </summary>
    public string? Show(string id)
    {
        if (Catalog.Find(id) == null && StageIds.Territory(id) is { } zone)
            return ShowTerritory(zone);
        if (Refusal is { } refused)
        {
            game.Prepare();
            return refused;
        }
        return Catalog.Find(id) is { } scene ? ShowScene(scene) : $"Unknown stage {id}.";
    }

    /// <summary>
    /// Shows the duty of that zone: its curated stage when one is (the curated file wins), else its generated scene, read in the background the
    /// first time (asked before the show's other checks, so the read starts even while refused): until it is ready the show is refused with
    /// <see cref="Scanning"/>, and a read that failed says why. Null when done, else why not.
    /// </summary>
    public string? ShowTerritory(uint territory)
    {
        if (Catalog.Scenes.FirstOrDefault(scene => scene.Territory == territory) is { } curated)
            return Show(curated.Id);
        var build = generated?.Invoke(territory, Chosen(territory));
        if (Refusal is { } refused)
        {
            game.Prepare();
            return refused;
        }
        if (build is not { } made)
            return "No duty's stage can be generated here.";
        if (made.Problem is { } problem)
            return problem;
        return made.Scene is { } scene ? ShowScene(scene) : Scanning;
    }

    private string? ShowScene(StageScene scene)
    {
        if (Scene?.Id == scene.Id)
            return null;
        Vector3 offset;
        if (showAt is { } at)
            offset = at;
        else if (target() is { } actor)
            offset = StagePlacement.Offset(actor, scene.Start);
        else
            return NoActor;
        if (On)
            Remove("another stage was picked", sceneGone: false, putTimeBack: true, switching: true);
        // The void turned on here goes off again with the stage; one on already stays (a switch keeps what the first show found).
        var turnsVoidOn = !world.On;
        if (world.Enable() is { } voidRefused)
            return voidRefused;
        voidOurs |= turnsVoidOn;
        Selected = scene.Id;
        Scene = scene;
        Territory = territory();
        ClearProblems();
        Offset = offset;
        Spawn(scene);
        if (DutyLights)
            AddLights(scene);
        if (DutySky && scene.Env is { } env)
            sky.Start(env);
        timeBefore = time.Held;
        timeSet = null;
        // No minute: the time isn't touched, so nothing is put back for it either.
        if (scene.Minute is { } minute)
        {
            if (time.SetMinute(minute) is { } locked)
                warn?.Invoke($"The stage's time couldn't be set: {locked}");
            else
                timeSet = time.Held;
        }
        return null;
    }

    /// <summary>Removes the stage (its checkbox), putting the time back as it was, and the void off again when the show turned it on.</summary>
    public void Hide() => Remove("turned off", sceneGone: false, putTimeBack: true, handBackVoid: true);

    /// <summary>Switches the floor between the ice floor and the dark one; played once its group has loaded. Null, or why not.</summary>
    public string? SetIceFloor(bool ice)
    {
        IceFloor = ice;
        if (Scene?.Floor == null)
            return Scene == null ? null : "This stage has no floor to switch.";
        floorPending = true;
        PlayFloor();
        return null;
    }

    /// <summary>Makes or deletes the stage's lights. Null, or why not.</summary>
    public string? SetDutyLights(bool on)
    {
        // Pruned first: lights deleted elsewhere don't count, and the prune can't undo this switch.
        PruneLights();
        DutyLights = on;
        if (Scene is not { } scene)
            return null;
        if (!on)
        {
            DeleteLights();
            return null;
        }
        return lightIds.Count == 0 ? AddLights(scene) : null;
    }

    /// <summary>Shows or removes the duty sky; while a stage is shown, its file is loaded or released now. Null, or why not.</summary>
    public string? SetDutySky(bool on)
    {
        DutySky = on;
        if (Scene is not { } scene)
            return null;
        if (scene.Env is not { } env)
            return on ? "This stage has no duty sky." : null;
        if (!on)
            sky.Stop("turned off");
        else if (sky.State is StageSkyState.Off or StageSkyState.Failed)
            sky.Start(env);
        return null;
    }

    /// <summary>Shows another weather of the duty sky shown. Null, or why not.</summary>
    public string? SetSkyWeather(byte weather) => Scene?.Env == null ? "No stage with a duty sky is shown." : sky.SetWeather(weather);

    /// <summary>
    /// Spawns or destroys the stage's terrain plates: on, they are queued (nearest first, within the radius); off, the plates made are destroyed
    /// now and those queued dropped. Null, or why not.
    /// </summary>
    public string? SetGround(bool on)
    {
        // A stage shown outside GPose is on its way out (the tick removes it): nothing is made or destroyed for it.
        if (On && !gposing())
            return NotGPosing;
        Ground = on;
        if (Scene is not { } scene)
            return null;
        if (scene.Plates.Length == 0)
            return on ? "This stage has no ground." : null;
        if (!on)
        {
            queue.RemoveAll(piece => piece.Kind == StagePieceKind.Plate);
            game.RereadWorld();
            DestroyModels(plates, "the ground was turned off");
        }
        else if (plates.Count == 0 && !queue.Any(piece => piece.Kind == StagePieceKind.Plate))
            Enqueue(PlatePieces(scene));
        return null;
    }

    /// <summary>Sets the stage's radius (held to <see cref="MinRadius"/> to <see cref="MaxRadius"/>); a stage shown is made again with it. Null, or why not.</summary>
    public string? SetRadius(float radius)
    {
        if (!float.IsFinite(radius))
            return "The radius must be a number of metres.";
        if (On && !gposing())
            return NotGPosing;
        var held = Math.Clamp(radius, MinRadius, MaxRadius);
        if (held == Radius)
            return null;
        Radius = held;
        if (Scene is { } scene)
            Respawn(scene, Offset, "the radius changed");
        return null;
    }

    /// <summary>The layers chosen per duty zone for its generated scene, kept in the plugin's settings; null keeps none (the defaults every time).</summary>
    public StageLayerChoices? LayerChoices { get; set; }

    /// <summary>
    /// The zone's generated scene's layers on or off as kept for it (<see cref="LayerChoices"/>, else the builder's defaults), which a layer
    /// switch starts from. Null, with why, for a zone with a hand-made stage, or while its scene isn't ready (or can't be generated).
    /// </summary>
    public StageLayer[]? LayersOf(uint territory, out string? why)
    {
        why = Catalog.Scenes.Any(scene => scene.Territory == territory) ? HandMade : generated == null ? NoGenerator : null;
        if (why != null)
            return null;
        var build = generated!(territory, Chosen(territory));
        why = build.Problem ?? (build.Scene == null ? Scanning : build.Scene.Layers == null ? "This stage has no layers." : null);
        return build.Scene?.Layers;
    }

    /// <summary>
    /// The layer <paramref name="text"/> names among <paramref name="layers"/>: <c>file:name</c>, or a bare name that only one layer has (case
    /// ignored); -1 and why when none or more than one does.
    /// </summary>
    public static int FindLayer(IReadOnlyList<StageLayer> layers, string text, out string? why)
    {
        why = null;
        var colon = text.IndexOf(':');
        var file = colon >= 0 ? text[..colon] : null;
        var name = colon >= 0 ? text[(colon + 1)..] : text;
        var found = layers.Select((layer, index) => (layer, index)).Where(each => string.Equals(each.layer.Name, name, StringComparison.OrdinalIgnoreCase)
            && (file == null || string.Equals(each.layer.File, file, StringComparison.OrdinalIgnoreCase))).ToList();
        if (found.Count == 1)
            return found[0].index;
        why = found.Count == 0 ? $"The stage has no layer {text}."
            : $"More than one layer is named {text}: {string.Join(", ", found.Select(each => $"{each.layer.File}:{each.layer.Name} ({each.index})"))}. Give file:name or the index.";
        return -1;
    }

    /// <summary>Turns one layer of the zone's generated scene on or off (<see cref="SetLayers"/>), from the set kept for it. Null, or why not.</summary>
    public string? SetLayer(uint territory, int index, bool on, bool persist = true)
    {
        if (LayersOf(territory, out var why) is not { } layers)
            return why;
        if (index < 0 || index >= layers.Length)
            return $"The stage has no layer {index}.";
        var enabled = layers.Select((layer, at) => (layer, at)).Where(each => each.at == index ? on : each.layer.On).Select(each => each.at).ToHashSet();
        return SetLayers(territory, layers.Select((layer, at) => (layer, at)).All(each => each.layer.DefaultOn == enabled.Contains(each.at)) ? null : enabled, persist);
    }

    /// <summary>
    /// Sets the zone's generated scene's layers (null: the defaults), kept for the zone (<see cref="LayerChoices"/>, saved unless not
    /// <paramref name="persist"/>: the Bridge's, which release_settings puts back) once the scene builds with them; when that scene is shown and
    /// its layers change, it is made again where it is (<see cref="Rebuild"/>). A reset forgets the kept set whatever the build says. Null, or
    /// why not.
    /// </summary>
    public string? SetLayers(uint territory, IReadOnlySet<int>? enabled, bool persist = true) => SetLayers(territory, enabled, persist, keep: true);

    /// <summary>
    /// GPose Together's layers for the zone (another player's stage): built and shown as <see cref="SetLayers(uint, IReadOnlySet{int}?, bool)"/>
    /// does, but held here only, never in the settings (<see cref="LayerChoices"/>, not even unsaved), until <see cref="ForgetLobbyLayers"/> or
    /// your own change of the zone's layers. Null, or why not.
    /// </summary>
    public string? SetLobbyLayers(uint territory, IReadOnlySet<int>? enabled) => SetLayers(territory, enabled, persist: false, keep: false);

    /// <summary>
    /// The lobby's layers (<see cref="SetLobbyLayers"/>) forgotten: each zone builds with its kept set again from its next build, except the stage
    /// shown now, whose layers stay as they are (still not in the settings), so your next toggle starts from what you see.
    /// </summary>
    public void ForgetLobbyLayers()
    {
        var shown = Scene is { Layers: not null } scene && lobbyLayers.TryGetValue(scene.Territory, out var layers) ? (scene.Territory, layers) : default;
        lobbyLayers.Clear();
        if (shown.Territory != 0)
            lobbyLayers[shown.Territory] = shown.layers;
    }

    private string? SetLayers(uint territory, IReadOnlySet<int>? enabled, bool persist, bool keep)
    {
        if (Catalog.Scenes.Any(scene => scene.Territory == territory))
            return HandMade;
        if (generated == null)
            return NoGenerator;
        var shown = Scene is { Layers: not null } scene && scene.Territory == territory ? scene : null;
        if (shown != null && !gposing())
            return NotGPosing;
        var defaults = generated(territory, null);
        if (defaults.Problem is { } failed)
            return failed;
        if (defaults.Scene is not { } plain)
            return Scanning;
        if (plain.Layers is not { } layers)
            return "This stage has no layers.";
        if (enabled?.FirstOrDefault(index => index < 0 || index >= layers.Length, -1) is { } wrong and not -1)
            return $"The stage has no layer {wrong}.";
        if (enabled == null)
            Keep(territory, null, layers, persist, keep);
        var build = generated(territory, enabled);
        if (build.Problem is { } problem)
            return problem;
        if (build.Scene is not { } rebuilt)
            return Scanning;
        if (enabled != null)
            Keep(territory, enabled, layers, persist, keep);
        return shown == null ? null : Rebuild(shown, rebuilt);
    }

    /// <summary>The zone's layers kept in the settings (your own change, which ends the lobby's for the zone), or held as the lobby's only.</summary>
    private void Keep(uint territory, IReadOnlySet<int>? enabled, IReadOnlyList<StageLayer> layers, bool persist, bool keep)
    {
        if (!keep)
        {
            lobbyLayers[territory] = enabled;
            return;
        }
        lobbyLayers.Remove(territory);
        LayerChoices?.Set(territory, enabled, layers, persist);
    }

    /// <summary>The zone's layers back to the builder's defaults (<see cref="SetLayers"/> with none). Null, or why not.</summary>
    public string? ResetLayers(uint territory, bool persist = true) => SetLayers(territory, null, persist);

    /// <summary>
    /// After the settings were put back (release_settings): a shown generated stage whose layers aren't the ones kept for it (or the defaults)
    /// is built again with those. Null, or why not.
    /// </summary>
    public string? ResyncLayers()
    {
        if (Scene is not { Layers: not null } shown || generated == null || !gposing())
            return null;
        var build = generated(shown.Territory, Chosen(shown.Territory));
        if (build.Problem is { } problem)
            return problem;
        return build.Scene is { } rebuilt ? Rebuild(shown, rebuilt) : Scanning;
    }

    /// <summary>Starts reading the zone's duty in the background (the picker's choice), so a show soon after finds it ready.</summary>
    public void ReadAhead(uint territory) => generated?.Invoke(territory, Chosen(territory));

    /// <summary>
    /// The shown scene made again with other layers where it is: nothing when its layers are the same; its sky kept, its lights too unless the
    /// layers changed them (a lights problem then is a warning and a problem line: the stage itself was built). Null.
    /// </summary>
    private string? Rebuild(StageScene shown, StageScene rebuilt)
    {
        if (ReferenceEquals(shown, rebuilt) || shown.Layers!.Select(layer => layer.On).SequenceEqual(rebuilt.Layers!.Select(layer => layer.On)))
            return null;
        Respawn(rebuilt, Offset, "the layers changed");
        if (!SameLights(shown, rebuilt))
        {
            PruneLights();
            DeleteLights();
            if (DutyLights && AddLights(rebuilt) is { } lightsProblem)
                warn?.Invoke($"The stage was built again with its new layers, but {lightsProblem}");
        }
        return null;
    }

    /// <summary>
    /// The zone's layer set to build with: the one kept for it when it fits the zone's layout (read once its default build is ready), else null,
    /// the defaults; a kept set saved against another layout is dropped, with a warning.
    /// </summary>
    private IReadOnlySet<int>? Chosen(uint territory)
    {
        if (lobbyLayers.TryGetValue(territory, out var lobby))
            return lobby;
        if (LayerChoices is not { } choices || !choices.Has(territory) || generated?.Invoke(territory, null).Scene?.Layers is not { } layers)
            return null;
        var enabled = choices.Get(territory, layers, out var dropped);
        if (dropped)
            warn?.Invoke($"The layers kept for zone {territory} were chosen for another version of its layout; its stage is back to its default layers.");
        return enabled;
    }

    /// <summary>The stage id whose show waits for its duty's files (or the scans) to be read, tried each tick (<see cref="Request"/>); null for none.</summary>
    public string? PendingShow { get; private set; }

    /// <summary>Why the last waiting show (<see cref="PendingShow"/>) didn't show once tried for good; null when it showed or none waited.</summary>
    public string? PendingProblem { get; private set; }

    /// <summary>
    /// The user's show (the Show checkbox, the duty picker, Build duty): <see cref="Show"/> now, or, while its duty's files or the scans are
    /// still read (<see cref="Scanning"/>), kept as <see cref="PendingShow"/> and tried each tick until it shows or fails. A new request, any removal
    /// (the checkbox, Bridge stage_off, GPose end, a zone change, the void's off, Reset all) and leaving GPose or the zone drop it. With
    /// <paramref name="at"/> (GPose Together's controller's <see cref="Offset"/>) the stage is shown there, not around the selected actor; with
    /// <paramref name="skyWeather"/> (an undo's) its duty sky shows that weather, not its default. Null when shown, else why not.
    /// </summary>
    public string? Request(string id, Vector3? at = null, byte skyWeather = 0)
    {
        CancelPending();
        showAt = at;
        var problem = Show(id);
        if (problem == Scanning)
        {
            PendingShow = id;
            pendingZone = territory();
            pendingWeather = skyWeather;
        }
        else
        {
            showAt = null;
            if (problem == null)
                Weather(skyWeather);
        }
        return problem;
    }

    /// <summary>The weather a show was asked with, for the duty sky it started; 0 keeps the sky's default.</summary>
    private void Weather(byte weather)
    {
        if (weather != 0 && DutySky && Scene?.Env != null && SetSkyWeather(weather) is { } problem)
            warn?.Invoke($"The duty sky's weather couldn't be put back: {problem}");
    }

    /// <summary>Forgets the waiting show (<see cref="PendingShow"/>) and what the last one said.</summary>
    public void CancelPending()
    {
        PendingShow = null;
        PendingProblem = null;
        showAt = null;
        pendingWeather = 0;
    }

    /// <summary>Moves the stage shown to <paramref name="offset"/> (GPose Together's controller's): its pieces queued again there, its lights moved by as much. Null, or why not.</summary>
    public string? MoveTo(Vector3 offset)
    {
        if (Scene is not { } scene || offset == Offset)
            return null;
        if (!gposing())
            return NotGPosing;
        var by = offset - Offset;
        Respawn(scene, offset, "moved");
        foreach (var id in lightIds.Where(lights.Has))
            lights.Move(id, by);
        return null;
    }

    /// <summary>The waiting show tried again (the tick): dropped out of GPose or in another zone, kept while still read, else done with its answer.</summary>
    private void TryPending()
    {
        if (PendingShow is not { } id)
            return;
        if (!gposing() || territory() != pendingZone)
        {
            CancelPending();
            return;
        }
        var problem = Show(id);
        if (problem == Scanning)
            return;
        var weather = pendingWeather;
        PendingShow = null;
        PendingProblem = problem;
        showAt = null;
        pendingWeather = 0;
        if (problem == null)
            Weather(weather);
    }
    /// <summary>Whether two scenes make the same lights (their labels, which number them, aside).</summary>
    private static bool SameLights(StageScene a, StageScene b) =>
        a.Lights.Select(light => light with { Label = string.Empty, Layer = -1 }).SequenceEqual(b.Lights.Select(light => light with { Label = string.Empty, Layer = -1 }));

    /// <summary>
    /// Plays the group's animated state in the slot (one its <c>timelines</c> list), once the group has been made and has loaded. Null, or why
    /// not: no stage, no such group or slot, or a battle-burst variant (<see cref="StageTimeline.Burst"/>), which never plays.
    /// </summary>
    public string? PlayTimeline(string group, uint slot)
    {
        if (Timeline(group, slot, out var piece) is { } refused)
            return refused;
        if (piece.Timelines!.First(timeline => timeline.Slot == slot) is { } state && StageTimeline.Burst(state.Name))
            return $"{state.Name} is a battle effect; it isn't played.";
        plays.RemoveAll(play => string.Equals(play.Group, piece.Key, StringComparison.OrdinalIgnoreCase));
        plays.Add((piece.Key, slot));
        PlayPending();
        return null;
    }

    /// <summary>Stops the group's animated state in the slot, or drops it while it still waits. Null, or why not.</summary>
    public string? StopTimeline(string group, uint slot)
    {
        if (Timeline(group, slot, out var piece) is { } refused)
            return refused;
        plays.Remove((piece.Key, slot));
        playing.Remove((piece.Key, slot));
        started.Remove((piece.Key, slot));
        if (FindGroup(piece.Key) is { Address: not 0 } spawn && game.GroupAlive(spawn.Address))
        {
            game.StopTimeline(spawn.Address, slot);
            Rewalk();
        }
        return null;
    }

    /// <summary>Moves the stage onto the selected actor: its pieces queued again there and its lights moved by as much. Null, or why not.</summary>
    public string? Move()
    {
        if (Scene is not { } scene)
            return null;
        if (!gposing())
            return NotGPosing;
        if (target() is not { } actor)
            return NoActor;
        var offset = StagePlacement.Offset(actor, scene.Start);
        var by = offset - Offset;
        Respawn(scene, offset, "moved");
        foreach (var id in lightIds.Where(lights.Has))
            lights.Move(id, by);
        return null;
    }

    /// <summary>
    /// The session's tick, before the void's: removed once GPose has ended or the zone changed; else the stage's lights deleted elsewhere
    /// dropped, the next pieces made, loaded models and plates placed, the floor and the animated states played and the groups walked.
    /// </summary>
    public void Tick(double seconds)
    {
        TryPending();
        if (!On)
            return;
        game.RereadWorld();
        if (!gposing())
        {
            Remove("GPose ended", sceneGone: false, putTimeBack: false);
            return;
        }
        if (territory() != Territory)
        {
            Remove("the zone changed", sceneGone: true, putTimeBack: false);
            return;
        }
        PruneLights();
        sky.Tick(seconds);
        foreach (var group in groups)
            group.Waited += seconds;
        Drain();
        Place(models, "model", seconds);
        Place(plates, "plate", seconds);
        WatchGroups();
        // The question walks the whole world: about once a second, and no more once it was answered yes.
        capWait -= seconds;
        if (!worldCapReported && capWait <= 0 && (models.Count > 0 || plates.Count > 0 || vfx.Count > 0))
        {
            capWait = 1;
            if (game.WorldCapped)
            {
                worldCapReported = true;
                Fail(WorldCapped);
            }
        }
        PlayFloor();
        PlayPending();
        Walk(seconds);
    }

    /// <summary>The world's exit: removed, the lights forgotten on a zone change and logout; the time left to the world's restore.</summary>
    public void Exit(WorldExit exit, string reason) =>
        Remove(reason, sceneGone: exit is WorldExit.ZoneChanged or WorldExit.Logout, putTimeBack: false);

    /// <summary>Walks the stage's living groups for their instances again.</summary>
    public void Refresh()
    {
        owned.Clear();
        foreach (var group in groups)
            if (group.Address != 0 && game.GroupAlive(group.Address))
                game.AddInstances(group.Address, owned);
    }

    /// <summary>Queues the scene's pieces within the radius (the plates when Ground is on), makes the first of them, then plays the floor once loaded.</summary>
    private void Spawn(StageScene scene)
    {
        made = 0;
        var pieces = scene.Groups.Where(piece => InBand(scene, piece.Transform.Position)).Select(piece => ToPending(scene, StagePieceKind.Group, piece.Key, piece.Path, piece.Transform, null))
            .Concat(scene.Models.Where(piece => InBand(scene, piece.Transform.Position)).Select(piece => ToPending(scene, StagePieceKind.Model, piece.Key, piece.Path, piece.Transform, null)))
            .Concat(Ground ? PlatePieces(scene) : [])
            .Concat(scene.Vfx.Where(piece => InBand(scene, piece.Transform.Position)).Select(piece => ToPending(scene, StagePieceKind.Vfx, piece.Key, piece.Path, piece.Transform, piece.Fade)));
        Enqueue(pieces);
        floorPending = scene.Floor != null;
        FloorPlayed = null;
        Drain();
        PlayFloor();
        Walk(0);
    }

    /// <summary>The stage made again at <paramref name="offset"/> (a move, a radius change): destroyed, queued again, the animated states played again.</summary>
    private void Respawn(StageScene scene, Vector3 offset, string reason)
    {
        // One state a group: the last played, or the one asked for since (newer); a group the scene no longer has is dropped.
        var last = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        foreach (var (group, slot) in playing.Concat(plays))
            last[group] = slot;
        var replay = last.Where(play => scene.Groups.Any(piece => string.Equals(piece.Key, play.Key, StringComparison.OrdinalIgnoreCase)))
            .Select(play => (play.Key, play.Value)).ToList();
        Destroy(forgetGroups: territory() != Territory, reason);
        // A layer change brings its scene, built again (the one torn down above was the old).
        Scene = scene;
        Territory = territory();
        Offset = offset;
        ClearProblems();
        Spawn(scene);
        plays.AddRange(replay);
        PlayPending();
    }

    /// <summary>The plates as queued pieces, each at the XZ distance from the duty's start to the nearest point of its square (<see cref="PlateDistance"/>).</summary>
    private static IEnumerable<Pending> PlatePieces(StageScene scene) =>
        scene.Plates.Select(piece => new Pending(StagePieceKind.Plate, piece.Key, piece.Path, piece.Transform, null, PlateDistance(scene, piece.Transform.Position)));

    private static Pending ToPending(StageScene scene, StagePieceKind kind, string key, string path, StageTransform transform, float[]? fade) =>
        new(kind, key, path, transform, fade, Distance(scene, transform.Position));

    /// <summary>
    /// Whether a piece is within <see cref="VerticalBand"/> of the duty's start in Y (a light within <paramref name="band"/>): a cutscene set kept
    /// far below or above the arena (The Final Day's at -500) isn't made. The plates are exempt (their position's Y is 0, their mesh holds the height).
    /// </summary>
    private static bool InBand(StageScene scene, Vector3 position, float band = VerticalBand) => MathF.Abs(position.Y - scene.Start.Y) <= band;

    /// <summary>The XZ distance from the duty's start, which the radius and the queue's order go by.</summary>
    private static float Distance(StageScene scene, Vector3 position) =>
        Vector2.Distance(new Vector2(position.X, position.Z), new Vector2(scene.Start.X, scene.Start.Z));

    /// <summary>
    /// The XZ distance from the duty's start to the nearest point of the plate's square (its position ± half the scene's
    /// <see cref="StageScene.PlateSize"/>), so the plate under the start is always made; by its position alone without a width.
    /// </summary>
    public static float PlateDistance(StageScene scene, Vector3 centre)
    {
        var half = scene.PlateSize / 2;
        var dx = MathF.Max(0f, MathF.Abs(centre.X - scene.Start.X) - half);
        var dz = MathF.Max(0f, MathF.Abs(centre.Z - scene.Start.Z) - half);
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    /// <summary>Adds the pieces within the radius to the queue, keeping it nearest-first (ties in the order queued: groups, models, plates, VFX).</summary>
    private void Enqueue(IEnumerable<Pending> pieces)
    {
        var merged = queue.Concat(pieces.Where(piece => piece.Distance <= Radius)).OrderBy(piece => piece.Distance).ToList();
        queue.Clear();
        queue.AddRange(merged);
    }

    /// <summary>Makes the next <see cref="SpawnsPerTick"/> pieces of the queue; the walk starts again for the new groups.</summary>
    private void Drain()
    {
        var count = Math.Min(SpawnsPerTick, queue.Count);
        if (count == 0)
            return;
        var batch = queue.GetRange(0, count);
        queue.RemoveRange(0, count);
        foreach (var piece in batch)
        {
            made++;
            var at = piece.Transform.Moved(Offset);
            switch (piece.Kind)
            {
                case StagePieceKind.Group:
                    groups.Add(Make(piece, at, () => game.CreateGroup(piece.Path, at)));
                    break;
                case StagePieceKind.Model:
                    models.Add(Make(piece, at, () => game.CreateModel(piece.Path, at)));
                    break;
                case StagePieceKind.Plate:
                    plates.Add(Make(piece, at, () => game.CreateModel(piece.Path, at)));
                    break;
                default:
                    vfx.Add(Make(piece, at, () => game.CreateVfx(piece.Path, at, piece.Fade ?? [])));
                    break;
            }
        }
        Rewalk();
    }

    private StageSpawn Make(Pending piece, StageTransform at, Func<nint> create)
    {
        nint address = 0;
        try
        {
            address = create();
        }
        catch (Exception e)
        {
            warn?.Invoke($"Making the stage's {piece.Key} failed: {e.GetType().Name}: {e.Message}");
        }
        if (address == 0)
            Fail($"The game didn't make the stage's {piece.Key}.");
        return new StageSpawn(piece.Key, piece.Path, address, at);
    }

    /// <summary>
    /// Places each model or plate made once it has loaded; one gone is given up on, one not loaded after <see cref="LoadSeconds"/> is reported
    /// and still placed when it loads later.
    /// </summary>
    private void Place(List<StageSpawn> spawns, string what, double seconds)
    {
        foreach (var spawn in spawns.Where(spawn => spawn.Address != 0 && !spawn.Placed))
        {
            if (!game.ModelAlive(spawn.Address))
            {
                spawn.Placed = true;
                Fail($"The {what} {spawn.Key} is gone.");
                continue;
            }
            if (game.ModelLoadState(spawn.Address) == ModelLoaded)
            {
                game.PlaceModel(spawn.Address, spawn.Transform);
                spawn.Placed = true;
                continue;
            }
            spawn.Waited += seconds;
            if (spawn.Waited >= LoadSeconds && !spawn.Late)
            {
                spawn.Late = true;
                Fail($"The {what} {spawn.Key} didn't load.");
            }
        }
    }

    /// <summary>
    /// Watches each group made until its file has loaded (<see cref="StageSpawn.Placed"/>) or it is gone: one not loaded after
    /// <see cref="LoadSeconds"/> is reported, and its loading later walks the groups again (its instances arrive then).
    /// </summary>
    private void WatchGroups()
    {
        foreach (var group in groups.Where(group => group.Address != 0 && !group.Placed))
        {
            if (!game.GroupAlive(group.Address))
            {
                group.Placed = true;
                continue;
            }
            if (game.GroupFileLoaded(group.Address))
            {
                group.Placed = true;
                if (group.Late)
                    Rewalk();
                continue;
            }
            if (group.Waited >= LoadSeconds && !group.Late)
            {
                group.Late = true;
                Fail($"The group {group.Key} didn't load.");
            }
        }
    }

    /// <summary>
    /// Walks the groups again unless the walk has stopped: it stops once nothing is queued, every group has loaded (or is gone, or waited
    /// <see cref="LoadSeconds"/>) and the walk has found no more instances for <see cref="WalkSettleSeconds"/>.
    /// </summary>
    private void Walk(double seconds)
    {
        if (walkDone)
            return;
        var before = owned.Count;
        Refresh();
        if (queue.Count == 0 && owned.Count == before && groups.All(Settled))
        {
            walkSettled += seconds;
            walkDone = walkSettled >= WalkSettleSeconds;
        }
        else
            walkSettled = 0;
    }

    private bool Settled(StageSpawn group) =>
        group.Address == 0 || group.Waited >= LoadSeconds || !game.GroupAlive(group.Address) || game.GroupFileLoaded(group.Address);

    /// <summary>Starts the walk again (new groups, a timeline played or stopped, which may bring instances).</summary>
    private void Rewalk()
    {
        walkDone = false;
        walkSettled = 0;
    }

    /// <summary>Plays the floor's slot once its group has been made and has loaded; gives up <see cref="LoadSeconds"/> after the group was made.</summary>
    private void PlayFloor()
    {
        if (!floorPending || Scene?.Floor is not { } floor)
            return;
        var group = FindGroup(floor.Group);
        if (group == null)
        {
            // Still queued: waited for. Neither made nor queued: the radius left it out.
            if (Waiting(floor.Group))
                return;
            floorPending = false;
            Fail("The floor is outside the stage's radius.");
            return;
        }
        if (group.Address == 0 || !game.GroupAlive(group.Address))
        {
            floorPending = false;
            Fail("The floor is gone.");
            return;
        }
        if (!game.GroupLoaded(group.Address))
        {
            if (group.Waited >= LoadSeconds)
            {
                floorPending = false;
                Fail("The floor didn't load.");
            }
            return;
        }
        var slot = IceFloor ? floor.On : floor.Off;
        if (FloorPlayed is { } played && played.Slot != slot)
            game.StopTimeline(group.Address, played.Slot);
        FloorPlayed = (slot, game.PlayTimeline(group.Address, slot));
        floorPending = false;
        Refresh();
        Rewalk();
    }

    /// <summary>
    /// Plays each animated state asked for whose group has been made and has loaded; gives up on one gone, left out by the radius or not loaded
    /// <see cref="LoadSeconds"/> after its group was made.
    /// </summary>
    private void PlayPending()
    {
        foreach (var play in plays.ToList())
        {
            var group = FindGroup(play.Group);
            if (group == null)
            {
                if (Waiting(play.Group))
                    continue;
                plays.Remove(play);
                Fail($"The group {play.Group} is outside the stage's radius, so slot {play.Slot} didn't play.");
                continue;
            }
            if (group.Address == 0 || !game.GroupAlive(group.Address))
            {
                plays.Remove(play);
                Fail($"The group {play.Group} is gone, so slot {play.Slot} didn't play.");
                continue;
            }
            if (!game.GroupLoaded(group.Address))
            {
                if (group.Waited >= LoadSeconds)
                {
                    plays.Remove(play);
                    Fail($"The group {play.Group} didn't load, so slot {play.Slot} didn't play.");
                }
                continue;
            }
            plays.Remove(play);
            lastPlayed[play.Group] = (play.Slot, game.PlayTimeline(group.Address, play.Slot));
            playing.RemoveWhere(played => string.Equals(played.Group, play.Group, StringComparison.OrdinalIgnoreCase));
            playing.Add((play.Group, play.Slot));
            started.Add((play.Group, play.Slot));
            Rewalk();
        }
    }

    /// <summary>Why the group's slot can't be played or stopped (no stage, no such group, no such slot in its <c>timelines</c>), or null with the group.</summary>
    private string? Timeline(string group, uint slot, out StagePiece piece)
    {
        piece = null!;
        if (Scene is not { } scene)
            return NotShown;
        if (!gposing())
            return NotGPosing;
        if (scene.Groups.FirstOrDefault(each => string.Equals(each.Key, group, StringComparison.OrdinalIgnoreCase)) is not { } found)
            return $"The stage has no group {group}.";
        if (found.Timelines?.Any(timeline => timeline.Slot == slot) != true)
            return $"The group {found.Key} has no animated state in slot {slot}.";
        piece = found;
        return null;
    }

    private StageSpawn? FindGroup(string key) => groups.FirstOrDefault(spawn => string.Equals(spawn.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a group of that key is still in the queue.</summary>
    private bool Waiting(string key) =>
        queue.Any(piece => piece.Kind == StagePieceKind.Group && string.Equals(piece.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Makes the stage's lights within the <see cref="LightBand"/>, the <see cref="MaxLights"/> of them nearest its start (in XZ).</summary>
    private string? AddLights(StageScene scene)
    {
        string? problem = null;
        foreach (var light in scene.Lights.Where(light => InBand(scene, light.Position, LightBand)).OrderBy(light => Distance(scene, light.Position)).Take(MaxLights))
        {
            var (id, refused) = lights.Add(light.Values(Offset), light.Label);
            if (id is { } madeId)
                lightIds.Add(madeId);
            problem ??= refused;
        }
        if (problem != null)
            Fail($"The stage's lights: {problem}");
        return problem;
    }

    /// <summary>Drops the stage's lights deleted elsewhere (the Lights tab); with the last one gone the Duty lights switch reads off.</summary>
    private void PruneLights()
    {
        if (lightIds.Count == 0 || lightIds.RemoveAll(id => !lights.Has(id)) == 0)
            return;
        if (lightIds.Count == 0)
            DutyLights = false;
    }

    private void DeleteLights()
    {
        foreach (var id in lightIds)
            if (lights.Has(id))
                lights.Delete(id);
        lightIds.Clear();
    }

    /// <summary>
    /// Removes the stage: its lights (forgotten when the scene is gone: a zone change, logout), then its pieces (<see cref="Destroy"/>; the
    /// groups forgotten in another zone than the show's, whatever is still queued dropped), then the time put back when asked, then the void
    /// turned off again when asked and the show turned it on; nothing when none is shown. Switching stages keeps the void's hand-back for the next one.
    /// </summary>
    private void Remove(string reason, bool sceneGone, bool putTimeBack, bool handBackVoid = false, bool switching = false)
    {
        // Any removal ends a show still waiting: the user's wish for it is gone.
        CancelPending();
        if (!On)
            return;
        // The sky first: its active flag and the plan's sky go before its file's reference, which isn't the layout's (given back on every exit).
        Try(reason, "removing the duty sky", () => sky.Stop(reason));
        try
        {
            if (sceneGone)
                lightIds.Clear();
            else
                DeleteLights();
        }
        catch (Exception e)
        {
            lightIds.Clear();
            warn?.Invoke($"Deleting the stage's lights failed ({reason}): {e.GetType().Name}: {e.Message}");
        }
        Destroy(forgetGroups: territory() != Territory, reason);
        Scene = null;
        Territory = 0;
        ClearProblems();
        Offset = Vector3.Zero;
        if (putTimeBack)
            Try(reason, "putting the time back", () => PutTimeBack(reason));
        timeBefore = null;
        timeSet = null;
        if (switching)
            return;
        var ours = voidOurs;
        voidOurs = false;
        // Last, with the stage gone: the void's off runs Leaving, which finds nothing shown.
        if (handBackVoid && ours && world.On)
            Try(reason, "showing the zone again", () => world.Restore($"the stage was removed ({reason})"));
    }

    /// <summary>The time as before the show (locked at its time, or unlocked), only while it is still the time the show set.</summary>
    private void PutTimeBack(string reason)
    {
        if (timeSet is not { } set || time.Held != set)
            return;
        if (timeBefore is { } before)
        {
            if (time.SetTime(before) is { } problem)
                warn?.Invoke($"The time couldn't be put back ({reason}): {problem}");
        }
        else
            time.Release(reason);
    }

    /// <summary>
    /// The queue dropped, the floor timeline and the animated states stopped, then the VFX, the models, the plates and the groups destroyed, each
    /// while the game still holds it; the groups forgotten unwritten when <paramref name="forgetGroups"/>. Every list emptied, whatever fails.
    /// </summary>
    private void Destroy(bool forgetGroups, string reason = "moved")
    {
        queue.Clear();
        // Teardown may come outside the tick (the checkbox, a move, the void's off): the world is read once for all of it.
        game.RereadWorld();
        if (!forgetGroups && FloorPlayed is { } played && Scene?.Floor is { } floor && FindGroup(floor.Group) is { Address: not 0 } group)
            Try(reason, "stopping the floor", () =>
            {
                if (game.GroupAlive(group.Address))
                    game.StopTimeline(group.Address, played.Slot);
            });
        if (!forgetGroups)
            foreach (var (key, slot) in started)
                if (FindGroup(key) is { Address: not 0 } spawn)
                    Try(reason, $"stopping {key}'s slot {slot}", () =>
                    {
                        if (game.GroupAlive(spawn.Address))
                            game.StopTimeline(spawn.Address, slot);
                    });
        foreach (var spawn in vfx.Where(spawn => spawn.Address != 0))
            Try(reason, $"destroying {spawn.Key}", () =>
            {
                if (game.VfxAlive(spawn.Address))
                    game.DestroyVfx(spawn.Address);
            });
        DestroyModels(models, reason);
        DestroyModels(plates, reason);
        if (!forgetGroups)
            foreach (var spawn in groups.Where(spawn => spawn.Address != 0))
                Try(reason, $"destroying {spawn.Key}", () =>
                {
                    if (game.GroupAlive(spawn.Address))
                        game.DestroyGroup(spawn.Address);
                });
        vfx.Clear();
        groups.Clear();
        owned.Clear();
        made = 0;
        floorPending = false;
        FloorPlayed = null;
        plays.Clear();
        playing.Clear();
        started.Clear();
        lastPlayed.Clear();
        Rewalk();
    }

    /// <summary>Destroys each model or plate while the game still holds it, and empties the list, whatever fails.</summary>
    private void DestroyModels(List<StageSpawn> spawns, string reason)
    {
        foreach (var spawn in spawns.Where(spawn => spawn.Address != 0))
            Try(reason, $"destroying {spawn.Key}", () =>
            {
                if (game.ModelAlive(spawn.Address))
                    game.DestroyModel(spawn.Address);
            });
        spawns.Clear();
    }

    private void Try(string reason, string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            warn?.Invoke($"The stage's {what} failed ({reason}): {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>Counts the problem; the first <see cref="MaxProblems"/> are listed and warned.</summary>
    private void Fail(string problem)
    {
        failures++;
        if (problems.Count >= MaxProblems)
            return;
        problems.Add(problem);
        warn?.Invoke(problem);
    }

    private void ClearProblems()
    {
        problems.Clear();
        failures = 0;
        worldCapReported = false;
        capWait = 0;
    }
}
