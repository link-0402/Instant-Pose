using System.Numerics;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// The scene loader's game side (p8-map row P8.3a): <see cref="SceneLoader"/> driven once a framework tick after the session's, through the
/// services that own each part's undo (<see cref="ActorSpawns"/> and <see cref="ActorLinks"/> for spawns and their links, <see cref="CharaApplies"/>
/// for looks, the gestures and <see cref="ModelTransformService"/> for poses and model transforms, <see cref="PropSpawns"/>,
/// <see cref="LightList"/>, <see cref="CameraList"/>, <see cref="EnvironmentRecords.Apply"/>, and the Scene window's <see cref="SceneTree"/> with
/// its hides through <see cref="SceneTreeActions"/>). Every call is checked again against the actor's
/// index and address, and a plugin or placement call only against Instant Pose's own spawns; your character (its GPose copy) gets only its look (memory) and its pose and
/// model transform. A pose goes on the way an import's preview does, but in one tick: its partials watched until their copies are there,
/// then a group gesture begun, each member sent its target from the file, the model transform set inside it, and the group ended as one undo
/// step. A zone change, logout and the unload stop a load under way, as GPose's end does through the loader's tick. An MCDF file is read off
/// the framework thread (<see cref="McdfFiles.Load"/>) and its folder dropped on every path that doesn't hand it to a spawn. Framework thread
/// only, but for the MCDF reads.
/// </summary>
internal sealed class SceneLoading : ISceneLoadGame, IDisposable
{
    /// <summary>What a scene's pose takes: every bone and slot the file has, its positions (<see cref="ScenePose.Every"/>) and scales, no face guard (the pose was made on this look), no actor transform (the scene has its own).</summary>
    private static readonly ImportOptions PoseOptions = new()
    {
        Position = true, Scale = true, LeftOut = [], FaceGuard = false, Weapons = true, Prop = true, Ornament = true, ModelTransform = false,
    };

    private readonly PoseSession session;
    private readonly PoseEditor editor;
    private readonly IClientState clientState;
    private readonly IFramework framework;
    private readonly SceneTreeActions tree;
    private readonly HashSet<PartialKey> watched = [];
    private readonly SceneAnimating animating;

    public SceneLoading(PoseSession session, PoseEditor editor, IClientState clientState, IFramework framework, SceneTreeActions tree)
    {
        this.session = session;
        this.editor = editor;
        this.clientState = clientState;
        this.framework = framework;
        this.tree = tree;
        animating = new SceneAnimating(session);
        Loader = new SceneLoader(this, session.Spawns);
        clientState.TerritoryChanged += OnTerritoryChanged;
        clientState.Logout += OnLogout;
    }

    public SceneLoader Loader { get; }

    /// <summary>The scene file at the path read, or why not. Any thread: a file of up to 64 MB is read and parsed off the framework thread.</summary>
    public static SceneRead ReadFile(string path)
    {
        try
        {
            if (new FileInfo(path).Length > SceneRecords.MaximumBytes)
                return new SceneRead(null, [], $"Couldn't read the scene: it's larger than {SceneRecords.MaximumBytes / (1024 * 1024)} MB.");
            return SceneRecords.Read(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new SceneRead(null, [], $"Couldn't open the scene: {e.Message}");
        }
    }

    public void Tick(IFramework _)
    {
        var loading = Loader.Running;
        Loader.Tick();
        // A load isn't undone: the scene's steps start again from what it made.
        if (loading || Loader.Running)
            session.SceneHistory.Clear();
    }

    /// <summary>A tracked actor went: its watches are forgotten without unwatching, so the next actor at its index starts afresh.</summary>
    public void ActorRemoved(int objectIndex) => watched.RemoveWhere(key => key.ObjectIndex == objectIndex);

    private void OnTerritoryChanged(uint territory) => framework.RunOnFrameworkThread(() => Loader.Stop("you changed zone"));

    private void OnLogout(int type, int code) => framework.RunOnFrameworkThread(() => Loader.Stop("you logged out"));

    public void Dispose()
    {
        clientState.TerritoryChanged -= OnTerritoryChanged;
        clientState.Logout -= OnLogout;
        Loader.Stop("the plugin was unloaded");
        StopWatching();
    }

    // ---- ISceneLoadGame ----

    public bool InGPose => session.GPose.IsGPosing;

    public uint Territory => session.WorldState.Territory;

    public (ActorId Id, ActorPlace Place, ModelPose? Model)? You =>
        session.YourCopy.Index is var index && session.Tracker.Find(index) is { } actor && session.Actions.Place(index) is { } place
            ? (new ActorId(actor.ObjectIndex, actor.Address), place, session.Transforms.Get(index))
            : null;

    public bool Tracked(ActorId actor) => GPoseIndices.InRange(actor.ObjectIndex) && session.Tracker.Find(actor.ObjectIndex)?.Address == actor.Address;

    public bool Redrawing(ActorId actor)
    {
        var index = actor.ObjectIndex;
        return !Tracked(actor) || session.Links.RedrawPending(index) || session.Appearances.Redrawing(index) != null || session.RedrawHold.Restoring(index) || session.Charas.Waiting(index) ||
               session.Actions.Place(index) == null;
    }

    public int DeleteProps() => session.Props.DeleteAll();

    public int DeleteLights() => session.Lights.DeleteAll();

    public (int Deleted, string? Problem) DeleteCameras() => session.Cameras.DeleteAll();

    public string? Place(ActorId spawn, Vector3 spot, float yaw) => Ours(spawn) ?? session.Actions.PlaceAt(spawn.ObjectIndex, spot, yaw);

    public void Rename(ActorId actor, string name, bool player)
    {
        if (Tracked(actor))
            session.Names.Set(actor, name, player);
    }

    public bool HidePlayerNames => session.HidePlayerNames;

    public string? SetCollection(ActorId spawn, PartnerLink collection) => Ours(spawn) ?? session.Links.SetCollection(spawn.ObjectIndex, collection);

    public long? FileSize(string path) => SizeOf(path);

    /// <summary>The file's size in bytes, or null when it isn't there or can't be looked at. Any thread.</summary>
    public static long? SizeOf(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? file.Length : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public ISceneFileRead ReadMcdf(string path) => new McdfRead(this, path);

    public string? ApplyLook(ActorId actor, CharaFile look, bool redraw)
    {
        if (actor.ObjectIndex != session.YourCopy.Index && Ours(actor) is { } refused)
            return refused;
        if (!Tracked(actor))
            return "the actor is gone";
        var index = actor.ObjectIndex;
        // The toggles of an actor on the plugins route are Glamourer's, as the Appearance window's are.
        var routed = session.Links.RouteOf(index) == LookRoute.Plugins ? look.Present & LookFields.Toggles : LookFields.None;
        var refusal = routed != LookFields.None && session.SetLook(index, look.Look, routed).Problem is { } kept
            ? $"Its hat, visor, weapon and ear toggles weren't set: {kept}" : null;
        var problem = session.Charas.ApplyScene(index, look, routed, redraw);
        return refusal != null && problem != null ? $"{refusal} {problem}" : refusal ?? problem;
    }

    public bool PoseReady(ActorId id)
    {
        if (Actor(id) is not { } actor)
            return false;
        foreach (var key in ImportPreview.PoseKeys(actor))
            if (session.Captures.Watch(key))
                watched.Add(key);
        return ImportPreview.PoseKeys(actor).All(key =>
            session.Captures.Latest(key) is { } capture && capture.Partial == actor.Slots[(int)key.Slot].Model.Partial(key.Partial));
    }

    public IReadOnlyDictionary<int, string>? Rests(ActorId actor) => Actor(actor)?.Body.Model.Rests();

    public ActorLook? Drawn(ActorId actor) => Tracked(actor) ? session.Appearances.Read(actor.ObjectIndex)?.Drawn : null;

    public (bool Retry, string? Problem) ApplyPose(ActorId id, ScenePose scene) => ApplyPose(id, scene, PoseOptions);

    /// <summary><see cref="ApplyPose(ActorId, ScenePose)"/> taking what <paramref name="options"/> say of the pose (a group pose's).</summary>
    public (bool Retry, string? Problem) ApplyPose(ActorId id, ScenePose scene, ImportOptions options)
    {
        if (Actor(id) is not { } actor)
            return (false, "the actor is gone");
        // A drag or a group that doesn't yield finishes first; an import's preview yields to this, as to any tool.
        if (session.Gestures.Active != null || session.Gestures.Group is { Yields: false })
            return (true, null);
        var keys = Keys(actor, SkeletonSlot.Body);
        if (keys.Count == 0)
            return (false, "it has no skeleton to pose");
        ImportPlan? plan = null;
        if (scene.Pose is { } pose)
        {
            plan = ImportChoice.Plan(ImportSource.Of(pose, "Scene"), options with { EveryPositionOf = scene.Every }, actor.Body.Model, [], editor.Filter.Categories,
                slot => LiveSlot(actor, slot), session.Models.SetPositionHook.State == HookState.Installed);
            keys.AddRange(plan.Slots.SelectMany(slot => Keys(actor, slot)));
        }
        if (keys.Any(key => session.Captures.Latest(key) == null) || !session.Gestures.BeginGroup(keys))
            return (true, null);
        if (plan != null)
        {
            var group = session.Gestures.Group!;
            var written = ExpressionSliders.ImportWrites(plan, actor.Body.Model);
            var set = session.ExpressionData.Sets.GetValueOrDefault(actor.Body.RaceSexId);
            foreach (var member in group.Members)
            {
                var partial = member.Partial;
                var slot = member.Key.Slot;
                if (session.Gestures.Update(member.Key, current =>
                        ExpressionSliders.ImportTarget(plan, slot, partial, current, set, actor.Body.Face, group.WeightsStart, written)))
                    continue;
                // Never held across ticks: an exit's reset would strand it.
                session.Gestures.CancelGroup();
                return (true, null);
            }
            // The saved face already holds the sliders' deltas: the weights, each bone's included, come back with it in the same step. None
            // saved, or another face: the face bones the pose writes hold no weight after, as any import's.
            if (written.Count > 0)
            {
                if (scene.Expressions is { } weights && weights.RaceSexId == actor.Body.RaceSexId && weights.Face == actor.Body.Face)
                    session.Gestures.SetExpressions(actor.ObjectIndex, weights);
                else
                    session.Gestures.ExpressionsReplaced(actor.ObjectIndex, written.Contains);
            }
        }
        string? problem = null;
        if (scene.Model is { } value && !session.Models.Set(actor, value))
            problem = "its model transform was refused: invalid scale, or its model changed";
        if (scene.ResetModel)
            session.Transforms.Reset(actor.ObjectIndex);
        session.Gestures.EndGroup();
        return (false, problem);
    }

    public bool Hidden(ActorId actor) => Tracked(actor) && session.Actions.Hidden(actor.ObjectIndex);

    public string? SetHidden(ActorId actor, bool hidden) =>
        actor.ObjectIndex != session.YourCopy.Index && Ours(actor) is { } refused ? refused
        : !Tracked(actor) ? "the actor is gone"
        : session.Actions.SetVisible(actor.ObjectIndex, !hidden);

    // GPose's own toggle, so only while the marker reads it free and no status add has it cleared (a toggle then would free it); a GPose
    // Together member's actor keeps the freeze Together gives it.
    public unsafe void Freeze(ActorId actor)
    {
        if (!InGPose || editor.Theirs(actor.ObjectIndex) || Actor(actor) is not { } pose || session.StatusGame.Thawing(actor))
            return;
        // Before the freeze, which holds it: a speed written after would let it run.
        animating.RunOn(pose);
        var character = session.Tracker.Validate(pose);
        if (character != null && !GPoseService.MotionFrozen(character))
            GPoseService.ToggleMotionFreeze(character);
    }

    public void StopWatching()
    {
        foreach (var key in watched)
            session.Captures.Unwatch(key);
        watched.Clear();
        animating.RunAll();
    }

    public void PrepareAnimations()
    {
        if (session.Slappy.Availability == SlappyAvailability.Setup)
            session.AnimationList.Loading();
    }

    public bool Animate(ActorId id, SceneAnimation animation) =>
        session.Slappy.Availability != SlappyAvailability.Setup || editor.Theirs(id.ObjectIndex) || !Adult(id) || Actor(id) is not { } actor || animating.Step(actor, animation);

    public string? RestoreSlappy(SceneSlappy slappy, IReadOnlyDictionary<Guid, ActorId> live) => session.SlappySetup.Restore(slappy, live, Adult);

    public bool SlappyRestoring => session.SlappySetup.Restoring;

    public bool SlappyLost => session.SlappySetup.RestoreLost;

    public void StopSlappy() => session.SlappySetup.StopRestore();

    public (int? Prop, string? Problem) AddProp(PropRecord prop)
    {
        var (view, problem) = session.Props.Add(prop.Model, prop.Stain0, prop.Stain1, prop.Label);
        if (view == null)
            return (null, problem);
        return (view.Id, session.Props.SetTransform(view.Id, prop.Transform) ?? (prop.Hidden ? session.Props.SetHidden(view.Id, true) : null));
    }

    public (int? Light, string? Problem) AddLight(LightRecord light)
    {
        var (view, problem) = session.Lights.Load(light.Values, light.Visible, light.Name, light.Gobo, fixture: light.Fixture);
        return (view?.Id, problem);
    }

    public IReadOnlyDictionary<int, string> HideOriginals(IReadOnlyList<(int Light, WorldLightSpot Original)> copies) => session.Lights.Adopt(copies);

    public string? Attach(BoneLinkTarget target, ActorId actor, BoneLinkRecord link) =>
        !Tracked(actor) ? "the actor is gone" : session.BoneLinks.Restore(target, actor, link.Bone, link.Offset, link.Turn);

    public (int? Camera, string? Problem) AddCamera(CameraRecord camera, ActorId? orbit, ActorId? track)
    {
        if (orbit is { } target && !Tracked(target))
            orbit = null;
        if (track is { } bones && !Tracked(bones))
            track = null;
        return session.Cameras.Load(camera, null, orbit, track) is { } problem ? (null, problem) : (session.Cameras.Current.Id, null);
    }

    public string? SelectCamera(int camera) => session.Cameras.Select(camera);

    /// <summary>The scene's environment, unless another GPose Together member has control of the scene: then the lobby's stays, said in a note (the rest still loads).</summary>
    public EnvironmentApplied ApplyEnvironment(EnvironmentRecord environment) => session.SceneHeldBy() is { } held
        ? new EnvironmentApplied(WorldParts.None, [$"not applied, the lobby's stays. {held}"])
        : EnvironmentRecords.Apply(environment, session.GPose.IsGPosing, session.WorldLocks, session.WorldSections, session.WorldWaterHousing);

    public string? ApplyEffects(PostFxRecord effects) => session.PostFx.ApplyRecord(effects);

    /// <summary>
    /// The scene's fog, your debug view kept, unless another GPose Together member has control of the scene: then the lobby's stays, said in a
    /// note, as for the environment.
    /// </summary>
    public string? ApplyFog(HeightFogSettings fog) => session.SceneHeldBy() is { } held
        ? $"not applied, the lobby's stays. {held}"
        : session.PostFx.SetHeightFog(fog with { DebugView = session.PostFx.HeightFog.DebugView });

    public (int Made, IReadOnlyList<string> Problems) RestoreFolders(IReadOnlyList<SceneFolder> folders, IReadOnlyDictionary<Guid, SceneItem> items,
        IReadOnlyDictionary<Guid, LightSetupGroup> setups)
    {
        var ids = new Dictionary<(Guid Source, SceneGroup Group), Guid>();
        var (made, change) = session.Tree.Restore(folders, items, ids);
        var problems = tree.Apply(change).ToList();
        foreach (var (folder, group) in setups)
            if (ids.TryGetValue((folder, SceneGroup.Lights), out var id) && session.LightGroups.Restore(id, group) is { } why)
                problems.Add(why);
        return (made, problems);
    }

    // ---- Helpers ----

    /// <summary>Why the actor isn't Instant Pose's own spawn, still at its index with its address; null when it is.</summary>
    private string? Ours(ActorId actor) =>
        !GPoseIndices.InRange(actor.ObjectIndex) || !session.Spawns.Views.Any(view => view.Actor.ObjectIndex == actor.ObjectIndex && view.Actor.Address == actor.Address)
            ? "it isn't a spawned actor"
            : !Tracked(actor) ? "the actor is gone" : null;

    /// <summary>Whether the actor is there and drawn with an adult body, the only ones Slappy &amp; Grabby's setup goes on.</summary>
    private unsafe bool Adult(ActorId id) => Actor(id) is { } actor && AnimationPlayer.SlappyPairs(session.Tracker.Validate(actor));

    private ActorPose? Actor(ActorId id) => Tracked(id) ? session.Tracker.Find(id.ObjectIndex) : null;

    /// <summary>The partials of the slot a pose goes on: every one with bones, a rest pose and parents before their children (the import's).</summary>
    private static List<PartialKey> Keys(ActorPose actor, SkeletonSlot slot)
    {
        var keys = new List<PartialKey>();
        foreach (var partial in actor.Slots[(int)slot].Model.Partials)
            if (partial is { Bones.Length: > 0, Description: not null } && OffsetConverter.Fits(partial))
                keys.Add(new PartialKey(actor.ObjectIndex, slot, partial.Index));
        return keys;
    }

    /// <summary>The slot's skeleton when the actor has something out there with bones, else null (the import's).</summary>
    private static Skeleton? LiveSlot(ActorPose actor, SkeletonSlot slot) =>
        actor.Slots[(int)slot] is { DrawObject: not 0 } live && live.Model.Partials.Any(partial => partial is { Bones.Length: > 0 }) ? live.Model : null;

    /// <summary>
    /// One MCDF file read and extracted on a task; on the framework thread put on our spawn through <see cref="ActorLinks.ApplyMcdf"/>, which
    /// takes its folder. Dropped (or never applied) its folder goes, at once or when the read ends.
    /// </summary>
    private sealed class McdfRead : ISceneFileRead
    {
        private readonly SceneLoading owner;
        private readonly Lock gate = new();
        private readonly Task<(McdfLoad? Load, string? Problem)> reading;
        // Under the gate: the load once read, whether it was dropped, whether a spawn took its folder.
        private McdfLoad? loaded;
        private bool dropped;
        private bool taken;

        public McdfRead(SceneLoading owner, string path)
        {
            this.owner = owner;
            var folders = owner.session.McdfFolders;
            var stopping = owner.session.McdfStopping;
            reading = Task.Run(() =>
            {
                var load = McdfFiles.Load(path, folders, stopping, out var problem);
                lock (gate)
                {
                    loaded = load;
                    // Dropped while it read, or the session ended: nothing will take the folder.
                    if (load != null && (dropped || stopping.IsCancellationRequested))
                        folders.Drop(load.Folder);
                }
                return (load, problem);
            });
        }

        public bool Done => reading.IsCompleted;

        public string? Problem => !reading.IsCompleted ? null
            : !reading.IsCompletedSuccessfully ? $"couldn't read it: {reading.Exception?.InnerException?.Message}"
            : reading.Result.Load == null ? reading.Result.Problem ?? "couldn't read it" : null;

        public (bool Applied, string? Problem) Apply(ActorId spawn)
        {
            if (!reading.IsCompletedSuccessfully || reading.Result.Load is not { } load)
                return (false, Problem ?? "it's still being read");
            lock (gate)
            {
                if (dropped || taken)
                    return (false, "it was dropped");
                taken = true;
            }
            var session = owner.session;
            if (owner.Ours(spawn) is { } refused)
            {
                session.McdfFolders.Drop(load.Folder);
                return (false, refused);
            }
            var (applied, problem) = session.Links.ApplyMcdf(spawn.ObjectIndex, load);
            session.Mcdf.Record(new McdfResult(new LookActor(spawn.ObjectIndex, spawn.Address), load.Source, applied, problem));
            return (applied, problem);
        }

        public void Drop()
        {
            lock (gate)
            {
                if (dropped || taken)
                    return;
                dropped = true;
                if (loaded is { } load)
                    owner.session.McdfFolders.Drop(load.Folder);
            }
        }
    }
}
