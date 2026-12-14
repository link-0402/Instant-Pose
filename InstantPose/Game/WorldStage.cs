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
}

/// <summary>The stage's lights as the light list holds them (<see cref="StageLightList"/>): made with a label, deleted, looked up, moved.</summary>
internal interface IStageLights
{
    (int? Id, string? Problem) Add(LightValues values, string label);

    void Delete(int id);

    bool Has(int id);

    void Move(int id, Vector3 by);
}

/// <summary>The stage's lights in Instant Pose's light list, so they show in the Lights tab to edit or delete like any other.</summary>
internal sealed class StageLightList(LightList list) : IStageLights
{
    public (int? Id, string? Problem) Add(LightValues values, string label)
    {
        var (made, problem) = list.Load(values, true, label);
        return (made?.Id, problem);
    }

    public void Delete(int id) => list.Delete(id);

    public bool Has(int id) => list.Find(id) != null;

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

/// <summary>A spawned piece as the stage holds it: what it is, its address (0 when the game made none) and, for a model, whether it is placed.</summary>
internal sealed record StageSpawn(string Key, string Path, nint Address)
{
    public bool Placed { get; set; }

    public double Waited { get; set; }
}

/// <summary>
/// A duty scene rebuilt around the selected actor, on top of the void (the vault's Duty Scene Rebuild, Bridge spikes of 2026-12-14): the
/// stage's shared groups, models and VFX spawned client-side, its floor timeline played, its lights made in the light list and its minute of
/// the day locked, all moved by the translation that takes the duty's player start to the actor (<see cref="StagePlacement.Target"/>).
/// <list type="bullet">
/// <item>Showing one turns the void on; the void's sweep passes the stage's own instances by (<see cref="Owned"/>, refreshed each tick, since a
/// group's children arrive as it loads). Turning the void off, any way, removes the stage first (<see cref="WorldVoid.Leaving"/>). The void
/// is handed back: when the show turned it on, the stage's checkbox turns it off again; on already, it stays on.</item>
/// <item>Models are placed and the floor timeline played on the tick once they have loaded; a timeline played before its group has loaded
/// reports success and does nothing. What hasn't loaded after <see cref="LoadSeconds"/> is given up on with a problem.</item>
/// <item>Removed on its checkbox, any void off, GPose end, a zone change, logout and unload: lights deleted, the floor timeline stopped, then
/// the VFX, the models and the groups destroyed, each only while the game still holds it. In another zone than the show's the groups are
/// forgotten unwritten (the layout's are gone); on a zone change and logout the lights are left to the light list's own forget.</item>
/// <item>The time as it was before the show (locked at its time, or unlocked) is put back when the stage goes by its checkbox or a void off in
/// GPose, unless the time was changed since; GPose end and the other exits leave it to the world's own restore.</item>
/// <item>A stage light deleted in the Lights tab is dropped from the stage's; when none is left the Duty lights switch reads off.</item>
/// </list>
/// No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class WorldStage
{
    /// <summary>A resource handle's load state once loaded.</summary>
    public const int ModelLoaded = 7;

    /// <summary>How long a model or the floor may take to load before the stage gives up on it.</summary>
    public const double LoadSeconds = 15;

    public const string NotGPosing = "Enter GPose to show a stage.";
    public const string NoActor = "Select an actor in GPose first.";
    public const string Scanning = "The stage is still getting ready. Try again in a moment.";
    public const string Unavailable = "Stages aren't available in this game version.";

    private readonly IStageGame game;
    private readonly WorldVoid world;
    private readonly IStageLights lights;
    private readonly IStageTime time;
    private readonly Func<uint> territory;
    private readonly Func<bool> gposing;
    private readonly Func<Vector3?> target;
    private readonly Action<string>? warn;

    private readonly List<StageSpawn> groups = [];
    private readonly List<StageSpawn> models = [];
    private readonly List<StageSpawn> vfx = [];
    private readonly List<int> lightIds = [];
    private readonly HashSet<nint> owned = [];
    private bool floorPending;
    private double floorWaited;
    // The time held before the show (null: unlocked) and the time the show set (null: it set none).
    private long? timeBefore;
    private long? timeSet;
    // Whether the show turned the void on (so the stage's removal turns it off again).
    private bool voidOurs;

    public WorldStage(IStageGame game, StageCatalog catalog, WorldVoid world, IStageLights lights, IStageTime time, Func<uint> territory,
        Func<bool> gposing, Func<Vector3?> target, Action<string>? warn = null)
    {
        this.game = game;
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

    /// <summary>The translation the stage is shown with: the actor's position less the duty's player start.</summary>
    public Vector3 Offset { get; private set; }

    /// <summary>What went wrong after the stage came up (a piece the game didn't make or load), shown under the checkbox; null when none.</summary>
    public string? Problem { get; private set; }

    /// <summary>The instance addresses of the stage's groups as last walked, which the void passes by.</summary>
    public IReadOnlySet<nint> Owned => owned;

    public IReadOnlyList<StageSpawn> Groups => groups;

    public IReadOnlyList<StageSpawn> Models => models;

    public IReadOnlyList<StageSpawn> Vfx => vfx;

    public IReadOnlyList<int> LightIds => lightIds;

    /// <summary>Whether the floor timeline still waits for its group to load.</summary>
    public bool FloorPending => floorPending;

    /// <summary>The slot last played and what the game returned; null before any.</summary>
    public (uint Slot, bool Returned)? FloorPlayed { get; private set; }

    /// <summary>Starts the scans in the background (the World editor's draw), so a show doesn't wait for them.</summary>
    public void Prepare() => game.Prepare();

    /// <summary>The problem a show would refuse with before it touches anything, or null: not in GPose, the scans failed or still run.</summary>
    public string? Refusal => !gposing() ? NotGPosing : game.Problem != null ? Unavailable : !game.Ready ? Scanning : null;

    /// <summary>Shows the stage (another one shown is removed first) around the selected actor, turning the void on; null when done, else why not.</summary>
    public string? Show(string id)
    {
        if (Refusal is { } refused)
        {
            game.Prepare();
            return refused;
        }
        if (Catalog.Find(id) is not { } scene)
            return $"Unknown stage {id}.";
        if (Scene?.Id == scene.Id)
            return null;
        if (target() is not { } actor)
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
        Problem = null;
        Offset = StagePlacement.Offset(actor, scene.Start);
        Spawn(scene);
        if (DutyLights)
            AddLights(scene);
        timeBefore = time.Held;
        if (time.SetMinute(scene.Minute) is { } locked)
        {
            timeSet = null;
            warn?.Invoke($"The stage's time couldn't be set: {locked}");
        }
        else
            timeSet = time.Held;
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
        floorWaited = 0;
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

    /// <summary>Moves the stage onto the selected actor: its pieces made again there and its lights moved by as much. Null, or why not.</summary>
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
        Destroy(forgetGroups: territory() != Territory);
        Territory = territory();
        Offset = offset;
        Problem = null;
        Spawn(scene);
        foreach (var id in lightIds.Where(lights.Has))
            lights.Move(id, by);
        return null;
    }

    /// <summary>
    /// The session's tick, before the void's: removed once GPose has ended or the zone changed; else the stage's lights deleted elsewhere
    /// dropped, loaded models placed, the floor played and the owned instances walked.
    /// </summary>
    public void Tick(double seconds)
    {
        if (!On)
            return;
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
        foreach (var model in models.Where(model => model.Address != 0 && !model.Placed))
        {
            if (!game.ModelAlive(model.Address))
            {
                model.Placed = true;
                Fail($"The model {model.Key} is gone.");
                continue;
            }
            if (game.ModelLoadState(model.Address) == ModelLoaded)
            {
                game.PlaceModel(model.Address, Piece(Scene!.Models, model.Key).Transform.Moved(Offset));
                model.Placed = true;
                continue;
            }
            model.Waited += seconds;
            if (model.Waited >= LoadSeconds)
            {
                model.Placed = true;
                Fail($"The model {model.Key} didn't load.");
            }
        }
        if (floorPending)
        {
            floorWaited += seconds;
            PlayFloor();
        }
        Refresh();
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

    private void Spawn(StageScene scene)
    {
        foreach (var piece in scene.Groups)
            groups.Add(Make(piece.Key, piece.Path, () => game.CreateGroup(piece.Path, piece.Transform.Moved(Offset))));
        foreach (var piece in scene.Models)
            models.Add(Make(piece.Key, piece.Path, () => game.CreateModel(piece.Path, piece.Transform.Moved(Offset))));
        foreach (var piece in scene.Vfx)
            vfx.Add(Make(piece.Key, piece.Path, () => game.CreateVfx(piece.Path, piece.Transform.Moved(Offset), piece.Fade)));
        floorPending = scene.Floor != null;
        floorWaited = 0;
        FloorPlayed = null;
        PlayFloor();
        Refresh();
    }

    private StageSpawn Make(string key, string path, Func<nint> create)
    {
        nint address = 0;
        try
        {
            address = create();
        }
        catch (Exception e)
        {
            warn?.Invoke($"Making the stage's {key} failed: {e.GetType().Name}: {e.Message}");
        }
        if (address == 0)
            Fail($"The game didn't make the stage's {key}.");
        return new StageSpawn(key, path, address);
    }

    /// <summary>Plays the floor's slot once its group has loaded; gives up after <see cref="LoadSeconds"/>.</summary>
    private void PlayFloor()
    {
        if (!floorPending || Scene?.Floor is not { } floor)
            return;
        var group = FloorGroup(floor);
        if (group == null || group.Address == 0 || !game.GroupAlive(group.Address))
        {
            floorPending = false;
            Fail("The floor is gone.");
            return;
        }
        if (!game.GroupLoaded(group.Address))
        {
            if (floorWaited >= LoadSeconds)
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
    }

    private StageSpawn? FloorGroup(StageFloor floor) =>
        groups.FirstOrDefault(spawn => string.Equals(spawn.Key, floor.Group, StringComparison.OrdinalIgnoreCase));

    private string? AddLights(StageScene scene)
    {
        string? problem = null;
        foreach (var light in scene.Lights)
        {
            var (id, refused) = lights.Add(light.Values(Offset), light.Label);
            if (id is { } made)
                lightIds.Add(made);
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
    /// groups forgotten in another zone than the show's), then the time put back when asked, then the void turned off again when asked and the
    /// show turned it on; nothing when none is shown. Switching stages keeps the void's hand-back for the next one.
    /// </summary>
    private void Remove(string reason, bool sceneGone, bool putTimeBack, bool handBackVoid = false, bool switching = false)
    {
        if (!On)
            return;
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
        Problem = null;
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
    /// The floor timeline stopped, then the VFX, the models and the groups destroyed, each while the game still holds it; the groups forgotten
    /// unwritten when <paramref name="forgetGroups"/>. Every list emptied, whatever fails.
    /// </summary>
    private void Destroy(bool forgetGroups, string reason = "moved")
    {
        if (!forgetGroups && FloorPlayed is { } played && Scene?.Floor is { } floor && FloorGroup(floor) is { Address: not 0 } group)
            Try(reason, "stopping the floor", () =>
            {
                if (game.GroupAlive(group.Address))
                    game.StopTimeline(group.Address, played.Slot);
            });
        foreach (var spawn in vfx.Where(spawn => spawn.Address != 0))
            Try(reason, $"destroying {spawn.Key}", () =>
            {
                if (game.VfxAlive(spawn.Address))
                    game.DestroyVfx(spawn.Address);
            });
        foreach (var spawn in models.Where(spawn => spawn.Address != 0))
            Try(reason, $"destroying {spawn.Key}", () =>
            {
                if (game.ModelAlive(spawn.Address))
                    game.DestroyModel(spawn.Address);
            });
        if (!forgetGroups)
            foreach (var spawn in groups.Where(spawn => spawn.Address != 0))
                Try(reason, $"destroying {spawn.Key}", () =>
                {
                    if (game.GroupAlive(spawn.Address))
                        game.DestroyGroup(spawn.Address);
                });
        vfx.Clear();
        models.Clear();
        groups.Clear();
        owned.Clear();
        floorPending = false;
        FloorPlayed = null;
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

    private void Fail(string problem)
    {
        Problem = Problem == null ? problem : $"{Problem} {problem}";
        warn?.Invoke(problem);
    }

    private static StagePiece Piece(StagePiece[] pieces, string key) => pieces.First(piece => piece.Key == key);
}
