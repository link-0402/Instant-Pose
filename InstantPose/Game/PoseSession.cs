using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// Everything that touches the game for posing: GPose state, the actor tracker, the edit store and its writer, the
/// skeleton hooks, the physics freeze, the actors' model transforms, the actors Instant Pose spawned, the actor list's names, picks and
/// hidden actors, the gazes the writer turns the bones for, the status effects Instant Pose added, the props it placed, the lights it made and GPose's camera lights it changed, the name the GPose target window shows, and the game camera's
/// baseline, hooks, properties, camera list and cutscene player, and the world's (environment, time, weather, water, house, festivals) baseline, hooks, time and weather locks, section switches, water freeze, house edits and festivals, driven by one framework-tick handler so their order is fixed. The camera's baseline is taken on the first tick in GPose with a camera; when GPose
/// ends, first, the camera lights' baselines are dropped (on dispose in GPose their changed fields go back) and the lights we made are destroyed (on dispose next to the world's put-back), then a cutscene stops, the saved cameras are forgotten and the camera settings dropped with their hooks let go (a free camera landed, the game's own view back), then the fields a camera feature changed are put back,
/// then the world's hooks are let go and the parts a world feature changed put back, then the values Instant Pose holds and the looks it changed on GPose actors, then the Glamourer and Customize+ changes it made on them (by the player's name); a zone change and logout put the world and those plugin changes back too and forget the lights, held values and looks untouched. Edits, with their gestures, undo steps and pose captures, are dropped when their actor stops being
/// tracked, when GPose ends and on dispose; model transforms are put back to their originals when GPose ends and on dispose (first, while
/// the actors are still tracked), and forgotten with an actor that went; the statuses we added come off next, then our spawns are deleted and our props destroyed,
/// before the tracker lets go of the actors. Built and disposed on the framework thread.
/// </summary>
internal sealed class PoseSession : IDisposable
{
    private readonly IFramework framework;
    private readonly IClientState clientState;
    private readonly IPluginLog log;
    private readonly IDataManager data;
    private readonly Func<bool> hidePlayerNames;
    private readonly HookStatus tickErrors = new("Pose session tick", "framework tick");
    // The bones the lights, props and camera tracking read, and the actor the camera orbits, asked each tick.
    private readonly BoneLinkGame? boneLinkGame;

    public PoseSession(IDalamudPluginInterface pluginInterface, IFramework framework, IClientState clientState, IObjectTable objects, ISigScanner scanner,
        IGameInteropProvider interop, IDataManager data, Func<bool> hidePlayerNames, Func<int> cameraUndoSize, Func<LinkPlugin, bool> pluginAllowed, IPluginLog log)
    {
        Switches = new PluginSwitches(pluginAllowed);
        this.framework = framework;
        this.clientState = clientState;
        this.log = log;
        this.data = data;
        this.hidePlayerNames = hidePlayerNames;
        AnimationList = new AnimationLibraryCache(() => AnimationLibrary.Read(data));
        HookStatus.FrameworkThreadId = Environment.CurrentManagedThreadId;
        Expressions = new ExpressionStore(raceSexId => ExpressionData.Sets.GetValueOrDefault(raceSexId));
        History = new PoseHistory(Transforms, Expressions);
        Gestures = new PoseGestures(Edits, History, Captures, Transforms, Expressions);
        var hooks = new HookFactory(scanner, interop, log);
        // A failure part way must not leave hooks or patches behind: the user hot-reloads dev plugins.
        try
        {
            GPose = new GPoseService(clientState, hooks, log);
            Tracker = new ActorTracker(objects, hooks, log);
            Writer = new PoseWriter(Tracker, Edits, Captures);
            Skeletons = new SkeletonHooks(hooks, log, AfterBonePhysics);
            Physics = new PhysicsFreeze(PhysicsCode.Find(scanner), message => log.Information(message), message => log.Warning(message));
            Models = new ModelTransformService(Tracker, objects, Transforms, () => GPose.IsGPosing, hooks, log);
            Spawner = new ActorSpawner(Tracker, objects, () => GPose.IsGPosing, () => YourCopy.Index, hooks, log);
            Collections = new PenumbraCollections(pluginInterface, log, index => Tracker.Find(index) != null);
            Surfaces = new BodySurfaces(pluginInterface, framework, data, Tracker, Writer, Collections, log);
            var fit = new AnimationFit(data, Collections, log);
            Animations = new AnimationPlayer(Tracker, () => GPose.IsGPosing, fit, log);
            // A spawn about to be deleted plays nothing more: its playback is forgotten before the game frees it.
            Spawner.BeforeDelete = Animations.ActorGone;
            Slappy = new SlappyIpc(pluginInterface, log);
            SlappyGuard = new SlappyGuard(Slappy, Animations.SlappyBars);
            SlappySetup = new SlappySetup(Slappy, () => GPose.IsGPosing, () => Frame, index => Tracker.Find(index) is { } actor ? ShownName(actor) : null);
            Looks = new GlamourerStates(pluginInterface, log);
            Profiles = new CustomizePlusProfiles(pluginInterface, log);
            Assignments = new SpawnAssignments(pluginInterface.GetPluginConfigDirectory(), message => log.Warning(message));
            Presets = new PartnerPresetStore(pluginInterface.GetPluginConfigDirectory(), message => log.Warning(message));
            // Whatever earlier runs left in the MCDF folders goes at load; their temporary collections went with Penumbra's memory or that run's unload.
            // Another running client's folder stays: its spawns use those files.
            // Under the system's temp folder, not the configuration folder: up to 8 GB of extracted files that nothing needs past this run.
            using (var game = Process.GetCurrentProcess())
            {
                var parent = Path.Combine(Path.GetTempPath(), "InstantPose");
                McdfFolders = McdfProcessFolders.For(parent, game.Id, game.StartTime.ToFileTimeUtc());
                foreach (var stale in McdfProcessFolders.ClearLeft(parent, McdfFolders, McdfProcessFolders.Running, () => McdfProcessFolders.Alone(game)))
                    log.Warning($"An MCDF folder couldn't be deleted at load: {stale}");
            }
            Spawns = new ActorSpawns(Spawner, Collections, Looks, Profiles, Assignments, message => log.Warning(message), Presets.Uses, Collections, McdfFolders, Switches,
                () => YourCopy.Index, (palette, tribe, sex, value) => CustomizeSheet.Drawn(palette, tribe, sex, value));
            // Your copy is never one of our spawns, which Penumbra may tie to you too.
            YourCopy = new YourCopy(new YourCopyGame(Tracker, Collections, Spawns.Owns, () => objects.LocalPlayer?.Name.TextValue));
            // Before the look's game calls: a weapons setting written to an actor it hid is handed to it, and a clone of such an actor takes its
            // own weapon slots.
            Actions = new ActorActions(Tracker, () => YourCopy.Index, log);
            Spawner.OwnWeaponSlots = Actions.OwnWeaponSlots;
            AppearanceGame = new AppearanceGame(Tracker, objects, () => GPose.IsGPosing, pluginInterface, data, Actions, log);
            // Made off; the override table turns them on while it holds an entry.
            AppearanceHooks = new AppearanceHooks(hooks, log);
            Appearances = new ActorAppearances(AppearanceGame, message => log.Warning(message), AppearanceHooks.Apply,
                (actor, edit) => Spawns.DropLook(actor.ObjectIndex, actor.Address, edit), actor => Spawns.CarriesLook(actor.ObjectIndex, actor.Address), Spawns.FollowsSource,
                (actor, edit) => Spawns.ChangesColours(actor.ObjectIndex, actor.Address, edit), actor => Spawns.PutColoursBack(actor.ObjectIndex, actor.Address),
                index => Links.HiddenHat(index), (index, hat) => Links.HatUnder(index, hat),
                (index, look) => Links.SetToggles(index, look with { HatHidden = false }, LookFields.HatHidden) == null);
            Spawns.Baselines = Appearances.Baseline;
            Spawns.LookDropped = index => Links.SendAgain(index);
            RedrawHold = new RedrawHold(new RedrawHoldGame(Tracker, Transforms, Animations, fit, () => GPose.IsGPosing), () => Environment.TickCount64,
                actor => SpawnSettled(actor) == false);
            Holds = new LookHolds(AppearanceGame, message => log.Warning(message));
            Charas = new CharaApplies(Appearances, Holds, SpawnSettled, message => log.Warning(message),
                (actor, note) => Spawns.AddNote(actor.ObjectIndex, actor.Address, note));
            LinkGame = new LinkGame(AppearanceGame, Collections, objects,
                index => Spawns.Views.FirstOrDefault(view => view.Actor.ObjectIndex == index)?.Name);
            // The route to plugins waits for the look's own changes to be reverted; a spawn's collection redraw waits for a redraw of ours.
            Links = new ActorLinks(LinkGame, Looks, Profiles, Spawns, message => log.Warning(message),
                index => Appearances.Baseline.Find(index) != null || Appearances.Redrawing(index) != null, index => Appearances.Redrawing(index) != null, Switches,
                Appearances.LookPut, Appearances.DrawHat, Appearances.OwnHat);
            Mcdf = new McdfQueue(McdfFolders, SpawnSettled, Links.ApplyMcdf, message => log.Warning(message));
            Gaze = new GazeGame(Tracker, Writer, () => GPose.IsGPosing);
            Gazes = new ActorGazes(Gaze);
            StatusSheet = new StatusCatalog(data, log);
            StatusGame = new StatusGame(Tracker, StatusSheet, () => GPose.IsGPosing);
            Statuses = new ActorStatuses(StatusGame, message => log.Warning(message));
            TargetName = new TargetNameHook(Tracker, Names, () => GPose.IsGPosing, hidePlayerNames, hooks, log);
            PropSheets = new PropSheets(data, log);
            CustomizeSheet = new CustomizeSheets(data, log);
            NpcSheet = new NpcSheets(data, log);
            PropGame = new PropGame(objects, () => GPose.IsGPosing, () => framework.IsFrameworkUnloading, () => Frame, () => YourCopy.Index, log);
            Minions = new MinionCatalog(pluginInterface, data, Collections, Switches, log);
            var minionGame = new MinionGame(Spawner, Collections, Minions, () => YourCopy.Index);
            Tracker.IsProp = minionGame.Owns;
            Props = new PropSpawns(PropGame, message => log.Warning(message), minionGame);
            CameraBaseline = new CameraBaseline(CameraState, message => log.Warning(message));
            // The bones read live: the lights and props on bones and the camera's tracked bones.
            var boneGame = boneLinkGame = new BoneLinkGame(Tracker, Writer, () => GPose.IsGPosing);
            CameraHooks = new CameraHooks(hooks, CameraState, Tracker.Resolve, boneGame, log);
            CameraControl = new CameraControl(CameraState, CameraBaseline, CameraHooks, boneGame);
            Cameras = new CameraList(CameraControl, cameraUndoSize);
            Cutscene = new CutscenePlayer(CameraControl);
            // A light is made where the camera is: the free camera's pose while one flies, else the view's eye and direction. Its intensity is set
            // for the focus actor's eye as far away as the camera is.
            LightGame = new LightGame(() => GPose.IsGPosing, () => framework.IsFrameworkUnloading, () => CameraControl.ViewPose, () => ResolveFocusEyeWorld(null), data.FileExists, hooks, log);
            Lights = new LightList(LightGame, message => log.Warning(message));
            // The studio sets go around your GPose character's grounded spot, facing its way; their files are shipped beside the plugin.
            StudioGame = new StudioSetGame(pluginInterface, Collections, Switches, () => GPose.IsGPosing, () => framework.IsFrameworkUnloading, () => Frame, log);
            StudioSets = new StudioSets(StudioGame, new StudioLights(Lights), StudioOrigin, message => log.Warning(message));
            StudioSets.Use(StudioCatalogs.Load(Path.Combine(pluginInterface.AssemblyLocation.DirectoryName!, "Resources", "Studio")));
            foreach (var problem in StudioSets.Catalog.Problems)
                log.Warning($"Studio sets: {problem}");
            if (StudioSets.Catalog.Missing is { Count: > 0 } missing)
                log.Warning($"Studio sets: {missing.Count} files are missing, first {missing[0]}.");
            GoboSheet = LoadGobos(log);
            // The lights and props on bones follow them right after each frame's bone writes; the camera's tracked bones are read there
            // too, for its update hook, which reads no bone itself.
            BoneLinks = new BoneLinkList(boneGame, Lights, Props, message => log.Warning(message));
            Writer.AfterWrite = () =>
            {
                BoneLinks.Step();
                CameraControl.Plan.Tracking?.Sample(boneGame);
            };
            CameraPresets = new CameraPresetStore(pluginInterface.GetPluginConfigDirectory(), message => log.Warning(message));
            LightPresets = new LightPresetStore(pluginInterface.GetPluginConfigDirectory(), message => log.Warning(message));
            LightSetups = new LightSetupStore(pluginInterface.GetPluginConfigDirectory(), message => log.Warning(message));
            SavedFaces = new SavedFaceStore(pluginInterface.GetPluginConfigDirectory(), message => log.Warning(message));
            BuiltInLightSetups = LoadLightSetups(log);
            LightGroups = new LightSetupGroups(Lights, Tree);
            // The baseline lets the hooks go before it writes anything back; the copy detour hands it the game's fresh section values.
            WorldBaseline = new WorldBaseline(WorldState, () => WorldHooks?.Apply(WorldPlan.None), () => GPose.IsGPosing, message => log.Warning(message));
            WorldHooks = new WorldHooks(hooks, WorldBaseline, log);
            VoidGame = new VoidGame(() => WorldState.Territory, hooks);
            // The characters the tracker doesn't hold hide with the zone.
            WorldVoid = new WorldVoid(VoidGame, () => GPose.IsGPosing, message => log.Warning(message), new VoidCharacterGame(objects, Tracker));
            WeatherSheet = new WeatherCatalog(data, log);
            WorldLocks = new WorldLocks(WorldState, WorldBaseline, () => WorldHooks.Plan, WorldHooks.Apply, () => GPose.IsGPosing, id => WeatherSheet.Find(id) != null);
            // The stage sits on the void: it registers what the void passes by and what goes before the void's off.
            StageGame = new StageGame(hooks, objects);
            // The duty sky is written by the state copy detour, through the world plan the locks and sections share.
            StageEnvGame = new StageEnvGame(hooks, () => WorldHooks.CopyHook.State == HookState.Unavailable ? WorldHooks.CopyHook.Reason ?? "not found" : null);
            var sky = new StageSky(StageEnvGame, () => WorldHooks.Plan, WorldHooks.Apply, message => log.Warning(message));
            WorldHooks.Sky = sky;
            // A duty without a curated stage is generated from its layout, read from the game's files on a worker the first time it is asked for.
            StageGenerator = LoadStageExcludes(log) is { } excludes ? new StageGenerator(territory => StageReader.Read(data.GameData, territory), excludes) : null;
            Stage = new WorldStage(StageGame, sky, LoadStages(log), WorldVoid, new StageLightList(Lights), new StageTimeLocks(WorldLocks),
                () => WorldState.Territory, () => GPose.IsGPosing, StageTarget, message => log.Warning(message), StageGenerator == null ? null : StageGenerator.Get);
            WorldSections = new WorldSectionEdits(WorldBaseline, () => WorldHooks.Plan, WorldHooks.Apply, () => GPose.IsGPosing);
            // The SSAO function is found by the hooks' scan, after the state the baseline reads was made.
            WorldState.SsaoFunction = WorldHooks.SsaoAddress;
            WorldWaterHousing = new WorldWaterHousing(WorldState, WorldBaseline, () => WorldHooks.Plan, WorldHooks.Apply, () => GPose.IsGPosing,
                () => WorldHooks.WaterHook.State == HookState.Unavailable ? "Freezing the water is unavailable." : null,
                () => WorldHooks.SsaoProblem);
            Darken = new DarkenSurroundings(WorldSections, WorldWaterHousing);
            PostFxHost = new PostFxHost(() => GPose.IsGPosing, hooks, log, pluginInterface.GetPluginConfigDirectory());
            PostFx = new PostFxController(PostFxHost);
            PostFxHost.ResolveDropShadowSubjects = ResolveDropShadowSubjects;
            // The still's camera shift goes in the matrix load the cutscene calls; its pictures come from the effects' own place in the frame.
            var stillFrames = new StillCapture(device => new Graphics.StillAccumulator(device));
            PostFxHost.Still = stillFrames;
            StillGame = new StillGame(hooks, CameraHooks.MatrixLoadScan, () => GPose.IsGPosing, () => Cutscene.State != CutsceneState.Stopped, UnfrozenActors, log);
            Still = new StillRun(StillGame, stillFrames, () => PostFx.BokehDof, ResolveFocusEyeWorld, PostFx.SetCapturing,
                (picture, folder) => PictureSaver.Save(picture, folder, DateTime.Now), (error, message) => log.Warning(error, message)) { DrawProblem = () => PostFx.Status.Problem };
            PostFxPresets = new PostFxPresetStore(pluginInterface.GetPluginConfigDirectory(), message => log.Warning(message));
            EnvironmentPresets = new EnvironmentPresetStore(pluginInterface.GetPluginConfigDirectory(), EnvironmentPresetStore.LoadBuiltIn(message => log.Warning(message)), message => log.Warning(message));
            FestivalSheet = LoadFestivals(log);
            // Brio's area rule reads where the player stands (the overworld character, also in GPose), on the ground: world X and Z.
            Festivals = new WorldFestivalEdits(WorldState, WorldBaseline, FestivalSheet, () => GPose.IsGPosing,
                () => objects.LocalPlayer is { } player ? new Vector2(player.Position.X, player.Position.Z) : null);
            SceneHistory = new SceneHistory(
            [
                new SceneSetParts(Stage, StudioSets, WorldVoid, SceneHeldBy),
                new SceneWorldParts(WorldLocks, WorldSections, WorldWaterHousing, Darken, Festivals, SceneHeldBy),
                new SceneEffectParts(PostFx, SceneHeldBy),
                new SceneObjectParts(Lights, Props, Tree, LightGroups, BoneLinks,
                    target => HeldBy(target.Kind == BoneLinkKind.Light ? Together.SceneKind.Light : Together.SceneKind.Prop, target.Id)),
            ], () => GPose.IsGPosing, message => log.Warning(message));
            Hooks =[GPose.EnterHook, GPose.ExitHook, Tracker.InitHook, Tracker.DtorHook, Tracker.TerminateHook, Skeletons.UpdateBonePhysics,
                Models.SetPositionHook, Spawner.GuardHook, TargetName.NameHook, CameraHooks.UpdateHook, CameraHooks.SceneViewHook, CameraHooks.CollisionHook,
                CameraHooks.OrbitHook, WorldHooks.CopyHook, WorldHooks.UpdateHook, WorldHooks.WaterHook, AppearanceHooks.CreateHook,
                AppearanceHooks.EnableDrawHook, PostFxHost.OMSetRenderTargetsHook, PostFxHost.PresentHook, PostFxHost.ResizeBuffersHook, StillGame.Hook];

            GPose.StateChanged += OnGPoseChanged;
            Tracker.ActorRemoved += OnActorRemoved;
            clientState.TerritoryChanged += OnTerritoryChanged;
            clientState.Logout += OnLogout;
            log.Information($"Pose session started; {(GPose.IsGPosing ? "in GPose" : "not in GPose")}.");
            if (GPose.IsGPosing)
                Tracker.Walk("walk at plugin start");
            YourCopy.Step();
            framework.Update += OnUpdate;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public GPoseService GPose { get; } = null!;

    /// <summary>The plugin's log, for the editors' failures.</summary>
    public IPluginLog Log => log;

    public ActorTracker Tracker { get; } = null!;

    /// <summary>Which tracked actor is your posed copy (usually 201, at a crowded spot 200), worked out again when the tracked actors change.</summary>
    public YourCopy YourCopy { get; } = null!;

    public SkeletonHooks Skeletons { get; } = null!;

    /// <summary>The bone edits. Safe to change from any thread.</summary>
    public EditStore Edits { get; } = new();

    public PoseWriter Writer { get; } = null!;

    /// <summary>The partials whose base and final pose the writer copies out. Framework thread only.</summary>
    public PoseCaptures Captures { get; } = new();

    /// <summary>The actors' model transforms (position, rotation and scale of the whole actor). Framework thread only.</summary>
    public ActorTransforms Transforms { get; } = new();

    /// <summary>Puts the model transforms on the game's draw objects.</summary>
    public ModelTransformService Models { get; } = null!;

    /// <summary>The actors' face expression slider weights, beside their edits (p9-map rows 47 and 89). Framework thread only.</summary>
    public ExpressionStore Expressions { get; }

    private (IReadOnlyDictionary<ushort, ExpressionSet> Sets, string? Problem)? expressionData;

    /// <summary>The expression sliders' data, read from the plugin on first use; empty with why when it can't be read.</summary>
    public (IReadOnlyDictionary<ushort, ExpressionSet> Sets, string? Problem) ExpressionData
    {
        get
        {
            if (expressionData is { } read)
                return read;
            try
            {
                expressionData = (Posing.ExpressionData.Load(), null);
            }
            catch (InvalidDataException e)
            {
                log.Error(e, "The expression data couldn't be read.");
                expressionData = (new Dictionary<ushort, ExpressionSet>(), $"The expression data couldn't be read: {e.Message}");
            }
            return expressionData.Value;
        }
    }

    private NamedFaceCatalog? builtInFaces;

    /// <summary>The built-in named expressions, read from the plugin on first use; empty with why when they can't be read.</summary>
    public NamedFaceCatalog BuiltInFaces => builtInFaces ??= NamedFaceCatalog.Load();

    /// <summary>Undo and redo per actor: bone edits, model transforms and expression weights. Framework thread only.</summary>
    public PoseHistory History { get; }

    /// <summary>Undo and redo of the lights, props, folders, world and effects, apart from the pose's and the cameras'. Framework thread only.</summary>
    public SceneHistory SceneHistory { get; } = null!;

    /// <summary>The gesture API every editing tool goes through. Framework thread only.</summary>
    public PoseGestures Gestures { get; }

    public PhysicsFreeze Physics { get; } = null!;

    /// <summary>The game calls that spawn and delete actors, and the <c>HeightScaleUpdate</c> guard.</summary>
    public ActorSpawner Spawner { get; } = null!;

    /// <summary>The Animation window's game animations on GPose actors.</summary>
    public AnimationPlayer Animations { get; } = null!;

    /// <summary>The game's animation list, read once: the Animation window's, and GPose Together's for the clips other members play.</summary>
    public AnimationLibraryCache AnimationList { get; }

    /// <summary>Slappy &amp; Grabby's IPC, for the Slappy window.</summary>
    public SlappyIpc Slappy { get; } = null!;

    /// <summary>Takes Slappy &amp; Grabby's pairs and links out once an actor in one no longer has an adult body. Framework thread only.</summary>
    public SlappyGuard SlappyGuard { get; } = null!;

    /// <summary>The Slappy window's links, settings and timing over the IPC, and a loaded scene's put back. Framework thread only.</summary>
    public SlappySetup SlappySetup { get; } = null!;

    /// <summary>What the Slappy window's Align and Nudge call: <see cref="SlappyAlign"/> once the posing core has started. Framework thread only.</summary>
    public ISlappyAligner SlappyAligner { get; set; } = NoSlappyAligner.Instance;

    /// <summary>The Settings window's Allow switches for Penumbra, Glamourer and Customize+ (P8.7a), which the spawns and the plugin panels ask before a new call.</summary>
    public PluginSwitches Switches { get; }

    /// <summary>Penumbra's collection calls for the spawns.</summary>
    public PenumbraCollections Collections { get; } = null!;

    /// <summary>The actors' body surfaces for hand contact, built from their drawn models on the thread pool.</summary>
    public BodySurfaces Surfaces { get; } = null!;

    /// <summary>Glamourer's state calls for the spawns.</summary>
    public GlamourerStates Looks { get; } = null!;

    /// <summary>Customize+'s profile calls for the spawns.</summary>
    public CustomizePlusProfiles Profiles { get; } = null!;

    /// <summary>The Penumbra assignments our spawns made and haven't undone yet, kept in their own file. Framework thread only.</summary>
    public SpawnAssignments Assignments { get; } = null!;

    /// <summary>The partner presets, kept in their own file. Framework thread only.</summary>
    public PartnerPresetStore Presets { get; } = null!;

    /// <summary>The actors Instant Pose spawned, the only ones it ever deletes. Framework thread only.</summary>
    public ActorSpawns Spawns { get; } = null!;

    /// <summary>The game calls behind the appearance setter.</summary>
    public AppearanceGame AppearanceGame { get; } = null!;

    /// <summary>The character create and enable draw hooks that replay the override table at each redraw, on only while it holds an entry.</summary>
    public AppearanceHooks AppearanceHooks { get; } = null!;

    /// <summary>The looks Instant Pose changed on GPose actors (200 on), with their redraws, first-touch baselines and override table. Framework thread only.</summary>
    public ActorAppearances Appearances { get; } = null!;

    /// <summary>Keeps each actor's place and pose over any redraw.</summary>
    public RedrawHold RedrawHold { get; } = null!;

    /// <summary>The tints, wetness and shader colours Instant Pose holds on GPose actors (200 on), written again every tick while set. Framework thread only.</summary>
    public LookHolds Holds { get; } = null!;

    /// <summary>The .chara files applied to GPose actors, and those waiting for a spawn to settle or a redraw to end. Framework thread only.</summary>
    public CharaApplies Charas { get; } = null!;

    /// <summary>The folder MCDF files are extracted into, this game process's own, emptied at load and unload. Any thread.</summary>
    public McdfFolders McdfFolders { get; } = null!;

    /// <summary>The spawns from an MCDF file waiting to settle before their file goes on, and the last MCDF apply. Framework thread only.</summary>
    public McdfQueue Mcdf { get; } = null!;

    /// <summary>Cancelled when the session ends: an MCDF read or extraction under way stops, and its result is dropped.</summary>
    public CancellationToken McdfStopping => mcdfStopping.Token;

    private readonly CancellationTokenSource mcdfStopping = new();

    /// <summary>The game reads behind the plugin panels and the route.</summary>
    public LinkGame LinkGame { get; } = null!;

    /// <summary>The Appearance window's plugin panels and per-actor route, with the plugin changes recorded on GPose actors (200 on). Framework thread only.</summary>
    public ActorLinks Links { get; } = null!;

    /// <summary>The actor list's hide, show and Move to you on any tracked actor. Framework thread only.</summary>
    public ActorActions Actions { get; } = null!;

    /// <summary>The game reads the gazes need, and the hand-over of their aims to the writer.</summary>
    public GazeGame Gaze { get; } = null!;

    /// <summary>The look-at editor's gazes, one per actor, for this GPose session. Framework thread only.</summary>
    public ActorGazes Gazes { get; } = null!;

    /// <summary>The Status sheet for the status picker and the names, read once on the framework thread.</summary>
    public StatusCatalog StatusSheet { get; } = null!;

    /// <summary>The status manager calls the statuses need.</summary>
    public StatusGame StatusGame { get; } = null!;

    /// <summary>The status effects Instant Pose added to GPose actors, the only ones it ever takes off by itself. Framework thread only.</summary>
    public ActorStatuses Statuses { get; } = null!;

    /// <summary>The name the game's GPose target window shows: the Actors list's, or "Actor N" for a player with the hide setting on.</summary>
    public TargetNameHook TargetName { get; } = null!;

    /// <summary>The prop catalog (weapon and tool models) and the stains, read once on a task.</summary>
    public PropSheets PropSheets { get; } = null!;

    /// <summary>The Appearance window's menus (CharaMakeType) and colours (<c>human.cmp</c>), read once on the framework thread.</summary>
    public CustomizeSheets CustomizeSheet { get; } = null!;

    /// <summary>The Appearance window's NPC library (battle and event NPCs, mounts, minions, ornaments), read once on a task.</summary>
    public NpcSheets NpcSheet { get; } = null!;

    /// <summary>The game calls that make, move, restain, hide and destroy props.</summary>
    public PropGame PropGame { get; } = null!;

    public MinionCatalog Minions { get; } = null!;

    public (Vector3 Position, float Yaw)? StudioOrigin() =>
        Actions.Place(YourCopy.Index) is { } place ? (ScenePlacement.Grounded(place.Drawn, place.DrawOffset), place.Yaw) : null;

    /// <summary>The props Instant Pose placed, the only ones it ever touches. Framework thread only.</summary>
    public PropSpawns Props { get; } = null!;

    /// <summary>The game calls that make, edit and destroy lights, and read and turn off GPose's camera lights.</summary>
    public LightGame LightGame { get; } = null!;

    /// <summary>The lights Instant Pose made, the only ones it ever destroys, and the camera lights it changed. Framework thread only.</summary>
    public LightList Lights { get; } = null!;

    /// <summary>The game and Penumbra calls behind the studio sets.</summary>
    public StudioSetGame StudioGame { get; } = null!;

    /// <summary>The studio set placed around your GPose character, its pieces the only world objects it ever destroys. Framework thread only.</summary>
    public StudioSets StudioSets { get; } = null!;

    /// <summary>The light presets, kept in their own file. Framework thread only.</summary>
    public LightPresetStore LightPresets { get; } = null!;

    /// <summary>Your lighting setups, kept in their own file. Framework thread only.</summary>
    public LightSetupStore LightSetups { get; } = null!;

    /// <summary>The built-in lighting setups, read once from the embedded file (empty when it can't be read).</summary>
    public LightSetupCatalog BuiltInLightSetups { get; } = null!;

    /// <summary>Your saved expressions, kept in their own file. Framework thread only.</summary>
    public SavedFaceStore SavedFaces { get; } = null!;

    /// <summary>The Lights folders with a centre (placed lighting setups), for this GPose session: dropped with their folder. Framework thread only.</summary>
    public LightSetupGroups LightGroups { get; } = null!;

    /// <summary>A body bone read live in the world, as the bone links read it (a lighting setup's centre is the head, Reach to's target any body bone); null before the constructor made it.</summary>
    public IBoneLinkGame? Bones => boneLinkGame;

    /// <summary>The lights and props attached to an actor's bone, moved after each frame's bone writes. Framework thread only.</summary>
    public BoneLinkList BoneLinks { get; } = null!;

    /// <summary>The game camera's fields, read and written. Framework thread only.</summary>
    public CameraState CameraState { get; } = new();

    /// <summary>The game camera as GPose found it, and the fields a camera feature changed since. Framework thread only.</summary>
    public CameraBaseline CameraBaseline { get; } = null!;

    /// <summary>The camera hooks, each on only while the camera control needs it, and the signature scans for the report.</summary>
    public CameraHooks CameraHooks { get; } = null!;

    /// <summary>The game camera's properties, position, limits and collision, set by the camera editor and the Bridge. Framework thread only.</summary>
    public CameraControl CameraControl { get; } = null!;

    /// <summary>The camera list: the default camera and the saved ones, switched through the camera control, for this GPose session. Framework thread only.</summary>
    public CameraList Cameras { get; } = null!;

    /// <summary>The camera presets, kept in their own file. Framework thread only.</summary>
    public CameraPresetStore CameraPresets { get; } = null!;

    /// <summary>The .xcp cutscene camera's player, stepped every tick in GPose and stopped when GPose ends. Framework thread only.</summary>
    public CutscenePlayer Cutscene { get; } = null!;

    /// <summary>The world's environment, time, weather, housing and festival fields, read and written. Framework thread only.</summary>
    public WorldState WorldState { get; } = new();

    /// <summary>The world parts a feature changed and their values as found, put back on GPose end, unload, zone change and logout. Framework thread only.</summary>
    public WorldBaseline WorldBaseline { get; } = null!;

    /// <summary>The world hooks (state copy, environment update, water, Eorzea time), each on only while the world plan needs it, and the signature scans for the report.</summary>
    public WorldHooks WorldHooks { get; } = null!;

    /// <summary>The layout and terrain calls behind the void, and its signature scans for the report. Framework thread only.</summary>
    public VoidGame VoidGame { get; } = null!;

    /// <summary>Void mode: the zone's scenery hidden, put back with the rest of the world. Framework thread only.</summary>
    public WorldVoid WorldVoid { get; } = null!;

    /// <summary>The shared group, model and VFX calls behind the stage, and its signature scans for the report. Framework thread only.</summary>
    public StageGame StageGame { get; } = null!;

    /// <summary>The environment file calls behind the stage's duty sky, and its signature scans for the report. Framework thread only.</summary>
    public StageEnvGame StageEnvGame { get; } = null!;

    /// <summary>A duty scene rebuilt around the selected actor on top of the void, removed with it. Framework thread only.</summary>
    public WorldStage Stage { get; } = null!;

    /// <summary>The duties' generated stages (<see cref="StageGenerator"/>); null when the exclusions couldn't be read.</summary>
    public StageGenerator? StageGenerator { get; }

    /// <summary>The Stage section's duty picker list (<see cref="DutyCatalog"/>), read from the sheets on a worker the first time it is asked for.</summary>
    public Task<IReadOnlyList<DutyEntry>> Duties => duties ??= Task.Run(() => DutyCatalog.Build(DutyRows.Read(data.GameData)));

    private Task<IReadOnlyList<DutyEntry>>? duties;

    /// <summary>The posing window's posed actor's object index (-1 for none), set by the plugin once the editor exists; the stage's placement asks it.</summary>
    public Func<int>? PosedActor { get; set; }

    /// <summary>Where the stage goes: the first picked actor, else the posed one, else the GPose target, else your GPose actor (<see cref="StagePlacement.Target"/>).</summary>
    public Vector3? StageTarget() => StagePlacement.Target([.. Picks.Picked.Select(picked => (int)picked.ObjectIndex)], PosedActor?.Invoke() ?? -1,
        StageGame.GPoseTargetIndex, YourCopy.Index, StageGame.Position);

    /// <summary>Resolves eye/head world position for Bone-Locked Auto-Focus Bokeh DoF.</summary>
    public Vector3? ResolveFocusEyeWorld(int? explicitIndex)
    {
        var idx = explicitIndex ?? (Picks.Picked.Count > 0 ? Picks.Picked[0].ObjectIndex : UnpickedFocus());
        if (idx < 0 || Tracker.Find(idx) is not { } actor)
            return null;
        return Gaze.AimPoint(new ActorId(actor.ObjectIndex, actor.Address));
    }

    /// <summary>The focus actor's object index while none is picked: the posed one, else the GPose target, else your GPose actor.</summary>
    private int UnpickedFocus() => PosedActor?.Invoke() is { } posed and >= 0 ? posed
        : StageGame.GPoseTargetIndex is var target and >= 0 ? target
        : YourCopy.Index;

    private static readonly SkeletonSlot[] DropShadowSlots = [SkeletonSlot.Body, SkeletonSlot.MainHand, SkeletonSlot.OffHand, SkeletonSlot.Prop, SkeletonSlot.Ornament];
    private readonly LiveSlot dropShadowSlot = new();
    private Vector3[] dropShadowBones = new Vector3[256];

    /// <summary>
    /// The Drop Shadow's subjects: each picked actor (up to four), else the one focus actor <see cref="ResolveFocusEyeWorld"/> would use.
    /// Each box spans the actor's live bones in every slot read (body, weapons, prop, ornament) grown by the margin; the floor is its feet.
    /// Framework thread only.
    /// </summary>
    public DropShadowSubjects ResolveDropShadowSubjects()
    {
        var subjects = default(DropShadowSubjects);
        var margin = PostFx.DropShadow.MarginMeters;
        if (Picks.Picked.Count > 0)
        {
            foreach (var picked in Picks.Picked)
            {
                if (subjects.Count >= DropShadowSubjects.Max)
                    break;
                AddDropShadowSubject(ref subjects, picked, margin);
            }
            return subjects;
        }

        if (UnpickedFocus() is var idx and >= 0 && Tracker.Find(idx) is { } actor)
            AddDropShadowSubject(ref subjects, new ActorId(actor.ObjectIndex, actor.Address), margin);
        return subjects;
    }

    private unsafe void AddDropShadowSubject(ref DropShadowSubjects subjects, ActorId id, float margin)
    {
        if (Tracker.Resolve(id) == 0 || Tracker.Find(id.ObjectIndex) is not { } actor)
            return;
        var character = Tracker.Validate(actor);
        if (character == null)
            return;
        // An actor not drawn (hidden with the eye, or still loading) gets no box.
        var drawn = character->GameObject.DrawObject;
        if (drawn == null || !drawn->IsVisible)
            return;
        // The feet as Gaze's aim point reads them (the draw object's position); the floor is the real ground under them, without the draw
        // offset Simple Heels raises them by (as ActorActions.Place reads it).
        var feet = (Vector3)drawn->Object.Position;
        var floorY = feet.Y - character->GameObject.DrawOffset.Y;
        // Hidden weapon slots (their hide bits, bit 0 main hand, 1 off hand, 2 the system slot Brio's prop uses) and a hidden ornament add no bones.
        var weaponsHidden = ActorActions.WeaponSlotsHidden(character);
        var ornamentDrawn = character->OrnamentData.OrnamentObject == null ? null : character->OrnamentData.OrnamentObject->DrawObject;

        var count = 0;
        foreach (var slotKind in DropShadowSlots)
        {
            var slotHidden = slotKind switch
            {
                SkeletonSlot.MainHand => (weaponsHidden & 1) != 0,
                SkeletonSlot.OffHand => (weaponsHidden & 2) != 0,
                SkeletonSlot.Prop => (weaponsHidden & 4) != 0,
                SkeletonSlot.Ornament => ornamentDrawn != null && !ornamentDrawn->IsVisible,
                _ => false,
            };
            if (slotHidden || !Writer.ReadLive(id.ObjectIndex, slotKind, dropShadowSlot) || dropShadowSlot.Model is not { } model)
                continue;
            var world = Camera.PoseGizmo.World(dropShadowSlot.Position, dropShadowSlot.Rotation, dropShadowSlot.Scale);
            for (var p = 0; p < model.Partials.Count; p++)
            {
                if (dropShadowSlot.Partial(p) is not { } transforms)
                    continue;
                if (count + transforms.Length > dropShadowBones.Length)
                    Array.Resize(ref dropShadowBones, Math.Max(dropShadowBones.Length * 2, count + transforms.Length));
                foreach (var t in transforms)
                    dropShadowBones[count++] = Vector3.Transform(t.Position, world);
            }
        }

        var box = DropShadowMath.BoundsFromBones(dropShadowBones.AsSpan(0, count), margin) ?? DropShadowMath.DefaultBox(feet, actor.Scale);
        subjects.Add(box.Min, box.Max, floorY);
    }

    /// <summary>Computes a depth cutoff 0.8 m behind the active/selected actor for Depth Backdrops.</summary>
    public float? SnapBackdropCutoffMeters(float marginMeters = 0.8f)
    {
        if (ResolveFocusEyeWorld(null) is not { } actorWorld || Camera.GameCamera.Read() is not { View: var view })
            return null;
        return BackdropMath.SnapBehindActor(actorWorld, view, marginMeters);
    }

    /// <summary>Reads the active/selected actor's grounded floor Y altitude for Height Fog.</summary>
    public float? SnapFogFloorY()
    {
        var idx = Picks.Picked.Count > 0 ? Picks.Picked[0].ObjectIndex
            : PosedActor?.Invoke() is { } posedIdx and >= 0 ? posedIdx
            : StageGame.GPoseTargetIndex is var targetIdx and >= 0 ? targetIdx
            : YourCopy.Index;
        if (idx >= 0 && Actions.Place(idx) is { } place)
            return ScenePlacement.Grounded(place.Drawn, place.DrawOffset).Y;
        if (ResolveFocusEyeWorld(null) is { } headWorld)
            return headWorld.Y - 1.45f;
        return null;
    }

    /// <summary>The Weather sheet's names and icons for the weather picker, read once on the framework thread.</summary>
    public WeatherCatalog WeatherSheet { get; } = null!;

    /// <summary>The time and weather locks, set by the World editor and the Bridge, put back with the rest of the world. Framework thread only.</summary>
    public WorldLocks WorldLocks { get; } = null!;

    /// <summary>The environment sections' switches and values, set by the World editor and the Bridge, put back with the rest of the world. Framework thread only.</summary>
    public WorldSectionEdits WorldSections { get; } = null!;

    /// <summary>The lighting setups' Darken surroundings slider, through the Lighting section and indoors the house's brightness; its state goes with them. Framework thread only.</summary>
    public DarkenSurroundings Darken { get; } = null!;

    /// <summary>Shared D3D11 Pre-UI hooks and linear-HDR pipeline for native post-processing effects.</summary>
    public PostFxHost PostFxHost { get; } = null!;

    /// <summary>GPose native post-processing effects controller. Framework thread only.</summary>
    public PostFxController PostFx { get; } = null!;

    /// <summary>User effects presets kept in EffectsPresets.json. Framework thread only.</summary>
    public PostFxPresetStore PostFxPresets { get; } = null!;

    private float postFxElapsed;

    /// <summary>The high-quality still's hook on the camera's matrix load, on only during a run.</summary>
    public StillGame StillGame { get; } = null!;

    /// <summary>The high-quality still: started by the Effects page and the Bridge, stepped every tick, stopped on every exit. Framework thread only.</summary>
    public StillRun Still { get; } = null!;

    /// <summary>The GPose actors whose motion isn't frozen, which a still would blur.</summary>
    private unsafe int UnfrozenActors()
    {
        var count = 0;
        foreach (var actor in Tracker.Actors)
            if (Tracker.Validate(actor) is var character && character != null && !GPoseService.MotionFrozen(character))
                count++;
        return count;
    }

    /// <summary>The water freeze and the house's brightness and SSAO, set by the World editor and the Bridge, put back with the rest of the world. Framework thread only.</summary>
    public WorldWaterHousing WorldWaterHousing { get; } = null!;

    /// <summary>The environment presets, the user's kept in their own file, the built-in ones read once from the embedded file. Framework thread only.</summary>
    public EnvironmentPresetStore EnvironmentPresets { get; } = null!;

    /// <summary>Brio's festival list, read once from the embedded file (empty when it can't be read).</summary>
    public FestivalCatalog FestivalSheet { get; } = null!;

    /// <summary>The festivals, set by the World editor and the Bridge, put back with the rest of the world. Framework thread only.</summary>
    public WorldFestivalEdits Festivals { get; } = null!;

    /// <summary>Ktisis's light texture list, read once from the embedded file (empty when it can't be read).</summary>
    public GoboCatalog GoboSheet { get; } = null!;

    /// <summary>Whether the game's files hold <paramref name="path"/> (the World editor's texture picker lists only textures that exist).</summary>
    public bool GameFileExists(string path) => data.FileExists(path);

    /// <summary>The names the actor list shows in place of the game's, for this GPose session. Framework thread only.</summary>
    public ActorNames Names { get; } = new();

    /// <summary>The Hide player names setting, read live (a Bridge test's settings release puts it back in place).</summary>
    public bool HidePlayerNames => hidePlayerNames();

    /// <summary>
    /// GPose Together's soft locks as the editors read them (who else is editing a light, prop or camera; G5b), while Together runs; null
    /// otherwise. Every edit of a light, prop or camera from the UI, the overlay and the Bridge refuses on it.
    /// </summary>
    public Together.TogetherLocks? TogetherLocks { get; set; }

    /// <summary>
    /// Whether the status effects added to the actor at the index reach the GPose Together lobby: true on an actor you own (your character, your
    /// spawns), false on another member's; null outside a lobby (or while Together doesn't run), where only you see them.
    /// </summary>
    public Func<int, bool?>? StatusesShared { get; set; }

    /// <summary>Why the light, prop or camera at the list id can't be edited now (another GPose Together member is editing it), or null.</summary>
    public string? HeldBy(Together.SceneKind kind, int local) => TogetherLocks?.Refusal(kind, local);

    /// <summary>
    /// Why the environment (time, weather, sections, water), the fog, void mode, the studio set and the stage can't be changed now (another GPose Together
    /// member has control of the scene and you follow it), or null. Every change of them from the UI, the scene loads and the Bridge refuses on
    /// it; GPose Together's own applies and the world's restores don't.
    /// </summary>
    public string? SceneHeldBy() => TogetherLocks?.SceneRefusal();

    /// <summary>The name every list and picker shows for the tracked actor (<see cref="ShownNames.Of"/>): its rename, else hidden or the game's.</summary>
    public string ShownName(ActorPose actor) =>
        ShownNames.Of(Names.Get(new ActorId(actor.ObjectIndex, actor.Address), hidePlayerNames()), actor.Name, hidePlayerNames(), actor.IsPlayer, actor.ObjectIndex);

    /// <summary>An actor picker's entry for the tracked actor: <see cref="ShownName"/> and its object index.</summary>
    public string PickerLabel(ActorPose actor) =>
        ShownNames.Picker(Names.Get(new ActorId(actor.ObjectIndex, actor.Address), hidePlayerNames()), actor.Name, hidePlayerNames(), actor.IsPlayer, actor.ObjectIndex);

    /// <summary>The actor list's rows picked for the bulk clone and delete, pruned every tick. Framework thread only.</summary>
    public ActorPicks Picks { get; } = new();

    /// <summary>The Scene window's folders for this GPose session (P8.4): a part that goes leaves them, pruned every tick. Framework thread only.</summary>
    public SceneTree Tree { get; } = new();

    /// <summary>
    /// Each actor's stash (Brio's pose stash, kept as edits): an <see cref="EditStore.Snapshot"/> whose part for the actor
    /// <see cref="PoseGestures.Replace"/> gives back. Dropped with the actor's edits. Framework thread only.
    /// </summary>
    public Dictionary<int, BoneEdit[]> Stash { get; } = [];

    /// <summary>Each actor's last applied import and the options it ran with, for Reapply. Dropped with the actor's edits. Framework thread only.</summary>
    public Dictionary<int, (ImportSource Source, ImportOptions Options)> LastImports { get; } = [];

    /// <summary>Every hook, in the order the debug view lists them.</summary>
    public IReadOnlyList<HookStatus> Hooks { get; } = [];

    /// <summary>Framework ticks since the session started.</summary>
    public long Frame { get; private set; }

    /// <summary>Runs in the <c>UpdateBonePhysics</c> detour after the game's function, inside its try.</summary>
    private void AfterBonePhysics()
    {
        if (!GPose.IsGPosing)
            return;
        if (Environment.CurrentManagedThreadId == HookStatus.FrameworkThreadId)
        {
            // Before the bones: what follows a bone reads the body's place.
            RedrawHold.StepLate();
            Models.Late();
            Props.Late();
        }
        Writer.Write();
    }

    private void OnUpdate(IFramework _)
    {
        try
        {
            HookStatus.FrameworkThreadId = Environment.CurrentManagedThreadId;
            Frame++;
            foreach (var hook in Hooks)
                hook.Roll();
            GPose.Tick();
            // Here rather than at GPose start, which a plugin loaded in GPose never sees: the camera as found, and its update hook made (off).
            if (GPose.IsGPosing)
            {
                CameraBaseline.Take();
                CameraHooks.Prepare();
                // A flown game camera that has settled back is folded into its offset, before this frame's camera update.
                Cameras.Tick();
                // The actor the camera orbits, for Follow's sample after this frame's bone writes: asked only while a camera (the current one
                // or a saved one, so a switch back finds it) follows bones.
                var follows = CameraControl.Setup.Track?.Mode == CameraTrackMode.Follow ||
                              Cameras.Cameras.Any(camera => camera.Setup.Track?.Mode == CameraTrackMode.Follow);
                boneLinkGame?.AskOrbit(follows ? CameraBaseline.Address : 0);
                // Before the game's update: this frame's cutscene view, for the scene view hook.
                Cutscene.Tick(framework.UpdateDelta.TotalSeconds);
            }
            Physics.Tick(GPose.IsGPosing);
            Tracker.Tick(GPose.IsGPosing);
            // Right after the tracker: your copy found again when the tracked actors changed.
            YourCopy.Step();
            // After the tracker: a playback whose actor went is forgotten, a redraw releases its hold, then the speeds are held.
            Animations.Step();
            // An orbit target the orbit hook found gone before the tracker saw it go: the cameras orbit the game's target again.
            if (CameraHooks.TakeLostOrbit() is { } lost)
                Cameras.OrbitGone(lost.ObjectIndex, lost.Address);
            // So does a tracked actor the update hook found gone: the cameras stop tracking its bones.
            if (CameraHooks.TakeLostTrack() is { } untracked)
                Cameras.OrbitGone(untracked.ObjectIndex, untracked.Address);
            Spawns.Step();
            // Before the redraws' step reads a look: a hidden actor a redraw showed again gets its weapon slots back as they were.
            Actions.Step();
            // After the tracker: each redraw steps on the actors as this tick has them, before the model transforms see a new draw object.
            Appearances.Step();
            // After the redraws: a spawn whose collection changed is redrawn by Penumbra once no redraw of ours runs on it.
            Links.Step();
            // After the spawns and the redraws: a .chara file waiting for a spawn to settle goes on, and a file's colours once its redraw ended.
            Charas.Step();
            // After the spawns' step: a spawn from an MCDF file that has settled gets its file (its redraw then waits in the links' step).
            Mcdf.Step();
            // After everything that changes a look: a pair with an actor that no longer has an adult body goes before this frame is drawn.
            SlappyGuard.Step(GPose.IsGPosing);
            SlappySetup.Step();
            // After the redraws: the held tints, wetness and shader colours written again on this tick's draw objects, before the game's
            // update and draw of this frame (Ktisis's per-frame write; p7-map open checks 4 and 5).
            Holds.Step();
            if (Minions.TakeRestart())
                foreach (var prop in Props.Views)
                    Props.Retry(prop.Id);
            Props.Step();
            Lights.Step();
            // Out of GPose a set left goes; in GPose, pieces gone by themselves are forgotten and the files follow Penumbra's Base collection.
            StudioSets.Step(framework.UpdateDelta.TotalSeconds);
            Picks.Prune(actor => Tracker.Find(actor.ObjectIndex)?.Address == actor.Address);
            if (Tree.Placed > 0)
                Tree.Prune(InScene);
            // A folder with a centre may be empty, so not inside the prune above: the centres of folders gone go.
            if (LightGroups.Count > 0)
                LightGroups.Prune();
            // The slider's base goes as soon as its section is put back or edited by anything else.
            Darken.Step();
            // After the tracker: the aims for this frame's writer, from this tick's actors and camera.
            Gazes.Step();
            Statuses.Step();
            StatusGame.Tick();
            StatusSheet.Tick();
            CustomizeSheet.Tick();
            WeatherSheet.Tick();
            // In and out of GPose: a festival set waits here for the layout, the put back after GPose's end too.
            WorldBaseline.FestivalQueue.Step();
            // Before the void's sweep: the stage's loaded pieces placed and its instances walked, so the sweep passes them by.
            Stage.Tick(framework.UpdateDelta.TotalSeconds);
            // In GPose while on, after the tracker: the characters it doesn't hold hidden every tick, and scenery the game switched on again or
            // streamed in hidden again every half second.
            WorldVoid.Tick(framework.UpdateDelta.TotalSeconds);
            // After the tracker and the looks, before the model transforms are written: the line-up's next pass goes on in this frame.
            (SlappyAligner as SlappyAlign)?.Step();
            // After every redraw's step and the animations' own replay, before the model transforms: a body that came back gets its place and pose.
            RedrawHold.Step();
            Models.Tick();
            var dt = (float)Math.Max(0.0, framework.UpdateDelta.TotalSeconds);
            Still.Tick();
            // Grain, particles and mist hold still while a still is taken.
            if (!Still.Running)
                postFxElapsed += dt;
            if (GPose.IsGPosing && PostFx.NeedsHost)
                PostFxHost.Tick(PostFx, Lights, ResolveFocusEyeWorld, dt, postFxElapsed);
        }
        catch (Exception error)
        {
            tickErrors.Fail(error, log);
        }
    }

    private void OnGPoseChanged(bool gposing)
    {
        if (gposing)
        {
            Tracker.Walk("walk at GPose start");
            YourCopy.Step();
            return;
        }
        // A still's camera shift before anything else.
        Step(() => Still.Stop("GPose ended"));
        // The animations first, before any redraw a restore below starts: each actor still there gets its own base and mode back as fields.
        Step(() => Animations.GPoseEnded());
        // The bone links first and silently: the lights and props they move go below, and the actors' removal would note each one.
        Step(() => BoneLinks.Clear());
        // The game has taken its camera lights down by now: their baselines are dropped unwritten. The imported world lights are shown again
        // (after a fresh walk), then the lights we made are destroyed.
        ExitLights("GPose ended");
        // A cutscene stops, the cameras are forgotten and the camera hooks let go first, then the camera's touched fields go back.
        Step(() => Cutscene.Abort("GPose ended"));
        Step(() => Cameras.Clear());
        Step(() => CameraControl.Clear());
        Step(() => RestoreCamera("GPose ended"));
        Step(() => RestoreWorld(WorldExit.GPoseEnded, "GPose ended"));
        Step(() => PostFx.Clear());
        // The game has taken the GPose actors down with GPose: the looks' baselines and redraws are forgotten with no game call.
        RestoreLooks(LookExit.GPoseEnded, "GPose ended");
        // The plugin changes on GPose actors go back by the player's name (the actors are gone), before our spawns' delete undoes theirs.
        ExitLinks(LookExit.GPoseEnded, "GPose ended");
        Step(() => Models.RestoreAll());
        // While the actors are still tracked: the statuses we added come off the ones still there.
        Step(() => RemoveStatuses("GPose ended"));
        // The game keeps a spawned actor after GPose: ours go now, on the first frame without it.
        Step(() => DeleteSpawns("GPose ended"));
        Step(() => DestroyProps("GPose ended"));
        // The game keeps a studio piece after GPose too (measured): ours go now, then their files' temporary mod.
        ClearStudio("GPose ended");
        Step(() => Tracker.Clear("GPose ended"));
        Step(DropAll);
        Step(() => Writer.SetProbe(null));
        Step(() => Physics.Disable("GPose ended"));
    }

    /// <summary>One step of an exit, which isn't tried again: one that fails is logged, and the later ones still put the game back.</summary>
    private void Step(Action step, [CallerArgumentExpression(nameof(step))] string what = "")
    {
        try
        {
            step();
        }
        catch (Exception error)
        {
            log.Error(error, "A step of an exit failed: {Step}", what);
        }
    }

    private static StageCatalog LoadStages(IPluginLog log)
    {
        try
        {
            var catalog = StageCatalog.Load();
            if (catalog.Problem != null)
                log.Warning(catalog.Problem);
            return catalog;
        }
        catch (Exception error)
        {
            log.Warning(error, "The stages couldn't be read: no stage is offered.");
            return new StageCatalog([]);
        }
    }

    /// <summary>The generated stages' exclusions; null when they can't be read, and then no stage is generated (an arena marker must never spawn).</summary>
    private static StageExcludes? LoadStageExcludes(IPluginLog log)
    {
        try
        {
            return StageExcludes.Load();
        }
        catch (Exception error)
        {
            // Any failure: the plugin still starts, only without generated stages.
            log.Warning($"The generated stages' exclusions couldn't be read, so no duty's stage is generated: {error.GetType().Name}: {error.Message}");
            return null;
        }
    }

    private static FestivalCatalog LoadFestivals(IPluginLog log)
    {
        try
        {
            return FestivalCatalog.Load();
        }
        catch (Exception error)
        {
            log.Warning(error, "The festival list couldn't be read: no festival is offered.");
            return new FestivalCatalog([]);
        }
    }

    private static LightSetupCatalog LoadLightSetups(IPluginLog log)
    {
        try
        {
            var catalog = LightSetupCatalog.Load();
            if (catalog.Problem != null)
                log.Warning(catalog.Problem);
            return catalog;
        }
        catch (Exception error)
        {
            log.Warning(error, "The built-in lighting setups couldn't be read: none is offered.");
            return new LightSetupCatalog([], "The built-in lighting setups couldn't be read.");
        }
    }

    private static GoboCatalog LoadGobos(IPluginLog log)
    {
        try
        {
            return GoboCatalog.Load();
        }
        catch (Exception error)
        {
            log.Warning(error, "The light texture list couldn't be read: no texture is offered.");
            return new GoboCatalog([]);
        }
    }

    /// <summary>
    /// The exit path of every part a scene load puts in (the Bridge's restore_check), in GPose with the actors still tracked, in the unload's
    /// order: the camera list and the camera's changed fields, the world, the lights, the looks and held values, the plugin changes, the model
    /// transforms, then our spawns deleted (each with its links and MCDF) and our props destroyed. The bone edits stay: they go with their actors.
    /// Framework thread.
    /// </summary>
    public void RestoreSceneParts(string reason)
    {
        Still.Stop(reason);
        SceneHistory.Clear();
        BoneLinks.Clear();
        Cutscene.Abort(reason);
        Cameras.Clear();
        CameraControl.Clear();
        RestoreCamera(reason);
        RestoreWorld(WorldExit.GPoseEnded, reason);
        ExitLights(reason);
        // The lights' exit took the studio set's matching lights too: the set drops them and turns them off (its pieces stay).
        StudioSets.LightsGone();
        RestoreLooks(LookExit.Unload, reason);
        ExitLinks(LookExit.Unload, reason);
        Models.RestoreAll();
        DeleteSpawns(reason);
        Mcdf.Clear();
        DestroyProps(reason);
    }

    private void RestoreCamera(string reason)
    {
        if (CameraBaseline.Restore(reason) is var fields and not CameraFields.None)
            log.Information($"Put the camera's {fields} back: {reason}.");
    }

    /// <summary>
    /// The world's exit path: the world hooks let go, then the parts a world feature changed put back as the restore table says for
    /// <paramref name="exit"/> (<see cref="WorldBaseline.Restore"/>), then the void's scenery shown again or, on a zone change and logout,
    /// forgotten (<see cref="WorldVoid.Exit"/>), the stage removed before it (<see cref="WorldStage.Exit"/>). The Bridge's restore_check runs
    /// it too. Framework thread.
    /// </summary>
    public WorldRestore RestoreWorld(WorldExit exit, string reason)
    {
        var result = default(WorldRestore);
        try
        {
            result = WorldBaseline.Restore(exit, reason);
            if (result != default)
                log.Information($"The world: put back {result.Written}, let go {result.LetGo}, left {result.Dropped}: {reason}.");
        }
        catch (Exception error)
        {
            log.Warning(error, $"The world's exit failed: {reason}.");
        }
        // Null when the constructor failed before them. The stage goes before the void shows the zone again.
        try
        {
            Stage?.Exit(exit, reason);
        }
        catch (Exception error)
        {
            log.Warning(error, $"The stage's exit failed: {reason}.");
        }
        if (WorldVoid?.Exit(exit, reason) is { } done && done != default)
            log.Information($"The void: showed {done.Shown} instances and {done.Characters} characters, gave {done.Layers} layers their re-apply back, "
                + $"raised {done.Raised} plates and grass cells, forgot {done.Dropped} unwritten: {reason}.");
        return result;
    }

    /// <summary>
    /// The looks' exit path: the held values first (<see cref="LookHolds.Exit"/>, on the draw objects as they are before a put back redraws),
    /// then the looks (<see cref="ActorAppearances.Exit"/>), our spawns' left unwritten when GPose ends or the plugin unloads (their delete comes
    /// next). Framework thread.
    /// </summary>
    private void RestoreLooks(LookExit exit, string reason)
    {
        // A .chara file waiting for a spawn or a redraw has nothing left to go on, nor an MCDF file waiting for its spawn (its folder goes).
        Charas?.Clear();
        Mcdf?.Clear();
        try
        {
            var held = Holds.Exit(exit, Spawns.Owns);
            if (held.Count > 0)
                log.Information($"Put back the held values of {held.Count(result => result.Written != HeldFields.None)} of {held.Count} {(held.Count == 1 ? "actor" : "actors")}: {reason}.");
        }
        catch (Exception error)
        {
            log.Warning(error, $"The held values' exit failed: {reason}.");
        }
        try
        {
            var results = Appearances.Exit(exit, Spawns.Owns);
            var written = results.Count(result => result.Drawn != LookFields.None || result.Data != LookFields.None);
            if (results.Count > 0)
                log.Information($"Put back the looks of {written} of {results.Count} changed {(results.Count == 1 ? "actor" : "actors")}: {reason}.");
        }
        catch (Exception error)
        {
            log.Warning(error, $"The looks' exit failed: {reason}.");
        }
    }

    // Brio drops its time and weather locks on both (TimeService.cs:100-113, EnvironmentService.cs:129, 146-150). P6 changes the world only in
    // GPose, so GPose end, which GPoseService sees first, normally covers them; these are the fallback. RunOnFrameworkThread runs inline when
    // the event already comes on the framework thread.
    private void OnTerritoryChanged(uint territory) => framework.RunOnFrameworkThread(() => RestoreWorldSafe(WorldExit.ZoneChanged, $"the zone changed to {territory}"));

    private void OnLogout(int type, int code) => framework.RunOnFrameworkThread(() => RestoreWorldSafe(WorldExit.Logout, "logout"));

    /// <summary>For <see cref="CharaApplies"/>: whether our spawn at the actor's index and address has settled; null when it is no spawn of ours (any more).</summary>
    private bool? SpawnSettled(LookActor actor) =>
        Spawns.Views.FirstOrDefault(view => view.Actor.ObjectIndex == actor.ObjectIndex && view.Actor.Address == actor.Address) is { } spawn ? spawn.Settled : null;

    /// <summary>The lights forgotten with no game call (their addresses may hold something else by now), then the world put back as the exit says.</summary>
    private void RestoreWorldSafe(WorldExit exit, string reason)
    {
        try
        {
            Still.Stop(reason);
            SceneHistory.Clear();
            BoneLinks.Clear();
            if (Lights.Forget() is var count and > 0)
                log.Information($"Forgot {count} {(count == 1 ? "light" : "lights")} without touching them: {reason}.");
            // The actors are gone with the zone: the looks changed and redraws under way are forgotten with no game call.
            if (Appearances.Baseline.Count + Appearances.Redraws.Count is var looks and > 0)
                log.Information($"Forgot {looks} changed looks and redraws without touching them: {reason}.");
            if (Holds.Count > 0)
                log.Information($"Forgot the held values of {Holds.Count} {(Holds.Count == 1 ? "actor" : "actors")} without touching them: {reason}.");
            Charas.Clear();
            Mcdf.Clear();
            Holds.Exit(exit == WorldExit.Logout ? LookExit.Logout : LookExit.ZoneChanged);
            Appearances.Exit(exit == WorldExit.Logout ? LookExit.Logout : LookExit.ZoneChanged);
            // Glamourer and Customize+ keep their states past the actors: the plugin changes still go back, by the player's name.
            ExitLinks(exit == WorldExit.Logout ? LookExit.Logout : LookExit.ZoneChanged, reason);
            RestoreWorld(exit, reason);
            PostFx?.Clear();
            // Whether a zone change or logout takes the world's children with it isn't measured: the guard destroys each piece the world
            // still holds unchanged and forgets the rest; the lights were forgotten above.
            ClearStudio(reason);
        }
        catch (Exception error)
        {
            tickErrors.Fail(error, log);
        }
    }

    /// <summary>The plugin changes' exit (<see cref="ActorLinks.Exit"/>); a failure is logged and the rest of the exit still runs.</summary>
    private void ExitLinks(LookExit exit, string reason)
    {
        try
        {
            // The put backs ask each plugin whether it is there: asked again now, so an answer kept from before can't skip one.
            Recheck();
            if (Links.Exit(exit) is var count and > 0)
                log.Information($"Put back {count} plugin {(count == 1 ? "change" : "changes")} on GPose actors: {reason}.");
        }
        catch (Exception error)
        {
            log.Warning(error, $"The plugin changes' exit failed: {reason}.");
        }
    }

    /// <summary>
    /// A look change from the Appearance window or the Bridge through the actor's route (<see cref="ActorLinks.Split"/>): the toggles of an actor
    /// on the plugins route go to Glamourer first, then the rest to the setter with those toggles as drawn now. The setter's outcome (null when
    /// nothing went to it), why not, and the fields Glamourer took.
    /// </summary>
    public (LookOutcome? Outcome, string? Problem, LookFields Routed) SetLook(int objectIndex, ActorLook target, LookFields asked, bool forceRedraw = false)
    {
        var (plugins, memory) = ActorLinks.Split(asked, Links.RouteOf(objectIndex));
        var worn = (plugins & LookFields.HatHidden) != 0 ? Appearances.Read(objectIndex)?.Drawn.Gear[GearSlot.Head] : null;
        if (plugins != LookFields.None && Links.SetToggles(objectIndex, target, plugins, worn) is { } refused)
            return (null, refused, LookFields.None);
        // Glamourer took the weapons toggle into its state and onto the actor: on an actor the actor list hid it is put back on show, and its
        // weapon slots are hidden again at once (by their hide bits, unseen by Glamourer).
        if ((plugins & LookFields.WeaponHidden) != 0 && Tracker.Find(objectIndex) is { } tracked)
            Actions.FollowWeaponSetting(objectIndex, tracked.Address, target.WeaponHidden);
        if (memory == LookFields.None && !forceRedraw)
            return (null, null, plugins);
        if (plugins != LookFields.None && Appearances.Read(objectIndex) is { } now)
            target = target.Merge(now.Drawn, plugins);
        var (outcome, problem) = Appearances.Set(objectIndex, target, memory, forceRedraw, worn: worn);
        return (outcome, problem, plugins);
    }

    /// <summary>The lights' exit; it runs first when GPose ends, so a failure is logged and the rest of the exit still runs.</summary>
    private void ExitLights(string reason)
    {
        try
        {
            var (restored, shown, destroyed) = Lights.Exit();
            if (restored > 0 || shown > 0 || destroyed > 0)
                log.Information($"Put back {restored} camera {(restored == 1 ? "light" : "lights")}, showed {shown} imported world {(shown == 1 ? "light" : "lights")} again "
                    + $"and destroyed {destroyed} {(destroyed == 1 ? "light" : "lights")}: {reason}.");
        }
        catch (Exception error)
        {
            log.Warning(error, $"The lights' exit failed: {reason}.");
        }
    }

    private void DeleteSpawns(string reason)
    {
        Recheck();
        if (Spawns.DeleteAll() is var count and > 0)
            log.Information($"Deleted {count} spawned {(count == 1 ? "actor" : "actors")}: {reason}.");
    }

    /// <summary>Penumbra's, Glamourer's and Customize+'s version gates asked again at their next read (<see cref="ShortCache{T}"/>); any thread.</summary>
    public void Recheck()
    {
        Collections?.Recheck();
        // Penumbra may have loaded or gone: your copy is asked for again.
        YourCopy?.Recheck();
        Looks?.Recheck();
        Profiles?.Recheck();
        Slappy?.Recheck();
    }

    private void DestroyProps(string reason)
    {
        if (Props.DeleteAll() is var count and > 0)
            log.Information($"Destroyed {count} {(count == 1 ? "prop" : "props")}: {reason}.");
    }

    /// <summary>The studio set removed (<see cref="StudioSets.Clear"/>); a failure is logged and the rest of the exit still runs.</summary>
    private void ClearStudio(string reason)
    {
        try
        {
            if (StudioSets.Clear(reason) is var count and > 0)
                log.Information($"Removed the studio set's {count} {(count == 1 ? "piece" : "pieces")}: {reason}.");
        }
        catch (Exception error)
        {
            log.Warning(error, $"The studio set's removal failed: {reason}.");
        }
    }

    private void RemoveStatuses(string reason, bool unloading = false)
    {
        // A frozen actor's marker cleared by an add comes back on unload; at GPose's end the actors (and the freeze) go with GPose.
        StatusGame.EndThaws(unloading);
        if (Statuses.RemoveOurs() is var count and > 0)
            log.Information($"Removed {count} added status {(count == 1 ? "effect" : "effects")}: {reason}.");
    }

    private void OnActorRemoved(int objectIndex)
    {
        // Its playback is forgotten with no game call: the actor is gone.
        Animations.ActorGone(objectIndex);
        Spawns.ActorGone(objectIndex);
        // Its route is forgotten; a plugin change left with no actor goes back by the player's name.
        Links.ActorGone(objectIndex);
        // Its look's baseline is forgotten; a redraw that disabled it enables it now if it is still there (GPose's end drops every actor).
        Appearances.ActorGone(objectIndex);
        RedrawHold.Forget(objectIndex);
        Holds.ActorGone(objectIndex);
        Charas.ActorGone(objectIndex);
        Mcdf.ActorGone(objectIndex);
        // A camera orbiting it orbits the game's target again, and one tracking its bones stops: the slot is handed out again at the same address.
        Cameras.OrbitGone(objectIndex);
        // The lights and props on its bones stay where they are, attached to nothing, with a note.
        BoneLinks.ActorGone(objectIndex);
        // Nor may an undo attach them to the next actor there.
        SceneHistory.Rewrite(value => SceneObjectParts.ForgetActor(value, objectIndex));
        // The game hands a slot out again at the same address: only this keeps the next actor at the index from taking these over.
        Names.Forget(objectIndex);
        Picks.Forget(objectIndex);
        Tree.Forget(objectIndex);
        Actions.Forget(objectIndex);
        // Its gaze and every gaze at it.
        Gazes.ForgetActor(objectIndex);
        // What we added to it is forgotten, with no game call.
        Statuses.ForgetActor(objectIndex);
        Models.Forget(objectIndex);
        Surfaces.Forget(objectIndex);
        var dropped = ForgetEdits(objectIndex);
        Captures.ClearActor(objectIndex);
        LastImports.Remove(objectIndex);
        // A Bridge probe on the actor would go on measuring the next one at its index.
        if (Writer.Probe?.ObjectIndex == objectIndex)
            Writer.SetProbe(null);
        if (dropped > 0)
            log.Information($"Dropped {dropped} edits of actor {objectIndex}.");
    }

    /// <summary>
    /// Forgets the actor's edits with their gestures, undo steps, expression weights and, unless <paramref name="keepStash"/>, its stash, with no
    /// undo step and no game call (the writer stops writing them): as when the actor goes, or (the stash kept: it is the user's) when GPose
    /// Together's adopted copy of another player stops standing in. The number of edits dropped.
    /// </summary>
    public int ForgetEdits(int objectIndex, bool keepStash = false)
    {
        var dropped = Edits.ClearActor(objectIndex);
        Gestures.Drop(objectIndex);
        History.Clear(objectIndex);
        Expressions.Clear(objectIndex);
        if (!keepStash)
            Stash.Remove(objectIndex);
        return dropped;
    }

    /// <summary>Whether the Scene window's part is still there: its actor tracked at its index and address, its prop, light or camera still in its list.</summary>
    private bool InScene(SceneItem item) => item.Kind switch
    {
        SceneItemKind.Prop => Props.Find(item.Id) != null,
        SceneItemKind.Light => Lights.Has(item.Id),
        SceneItemKind.Camera => Cameras.Find(item.Id) != null,
        _ => Tracker.Find(item.Id)?.Address == item.Address,
    };

    /// <summary>Drops every edit with the gestures, the undo steps, the captures, the stashes and the imports to reapply that go with them.</summary>
    private void DropAll()
    {
        Edits.ClearAll();
        Gestures.Reset();
        History.ClearAll();
        Expressions.ClearAll();
        Captures.ClearAll();
        Transforms.ClearAll();
        Stash.Clear();
        LastImports.Clear();
        Names.Clear();
        Picks.Clear();
        Tree.Clear();
        // Null when the constructor failed before it.
        LightGroups?.Clear();
        SceneHistory?.Clear();
        // The writer turns nothing for a gaze from here on. Null when the constructor failed before it.
        Gazes?.Clear();
        BoneLinks?.Clear();
        // No game call: the statuses were taken off while the actors were still tracked.
        Statuses?.Forget();
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        // A line-up under way puts its actor and the freezes back while everything it goes through is there.
        if (!framework.IsFrameworkUnloading)
            Step(() => SlappyAligner.Cancel());
        // A still's camera shift before anything else, and its hook.
        Step(() => Still?.Close());
        Step(() => StillGame?.Dispose());
        // The animations first, while the actors are tracked and before any restore below redraws one: each actor still there in GPose gets
        // its speeds, base and mode back and plays its own base again; not while the game shuts down (nothing is touched then).
        if (Animations != null && !framework.IsFrameworkUnloading)
            Step(() => Animations.RestoreAll());
        // Slappy times its links itself again, and its changes are no longer listened to.
        if (!framework.IsFrameworkUnloading)
            Step(() => SlappySetup?.Unload());
        Step(() => Slappy?.Dispose());
        // An MCDF read under way stops first; its result is dropped, and the folder is emptied once our spawns are gone (below).
        Step(mcdfStopping.Cancel);
        // So does a read of the NPC or prop sheets: it runs the plugin's code.
        Step(() => NpcSheet?.Dispose());
        Step(() => PropSheets?.Dispose());
        Step(() => Minions?.Dispose());
        // The camera first: a cutscene stopped and its hooks let go (the orbit hook too), then what a camera feature changed goes back while the
        // camera is still the baseline's.
        Step(() => Cutscene?.Abort("the plugin unloads"));
        Step(() => Cameras?.Clear());
        Step(() => CameraControl?.Clear());
        if (CameraBaseline != null)
            Step(() => RestoreCamera("the plugin unloads"));
        Step(() => CameraHooks?.Dispose());
        // Then the world: its hooks let go and what a world feature changed put back, before the hooks are disposed. Not while the game
        // shuts down: the put-back calls game functions (festivals, weather, SSAO) whose objects go with it, as props skip theirs.
        clientState.TerritoryChanged -= OnTerritoryChanged;
        clientState.Logout -= OnLogout;
        if (WorldBaseline != null && !framework.IsFrameworkUnloading)
            Step(() => RestoreWorld(WorldExit.Unload, "the plugin unloads"));
        Step(() => PostFx?.Clear());
        Step(() => PostFxHost?.Dispose());
        Step(() => WorldHooks?.Dispose());
        // The lights the same way: the camera lights' changed fields back, the imported world lights shown again, then ours destroyed (a hot
        // reload leaves none behind).
        if (Lights != null && !framework.IsFrameworkUnloading)
            ExitLights("the plugin unloads");
        // The looks changed go back while the actors are still tracked, by redraws that can't wait frames (Penumbra's when it is there),
        // before our spawns go; not while the game shuts down.
        if (Appearances != null && !framework.IsFrameworkUnloading)
            RestoreLooks(LookExit.Unload, "the plugin unloads");
        // Then the plugin changes on GPose actors, before our spawns' delete; not while the game shuts down (Glamourer and Customize+ keep
        // them in memory only).
        if (Links != null && !framework.IsFrameworkUnloading)
            ExitLinks(LookExit.Unload, "the plugin unloads");
        // The exit emptied the override table and turned its hooks off before any put back; while the game shuts down they are only let go.
        Step(() => AppearanceHooks?.Dispose());
        // The actors are still tracked: their model transforms go back first, the hidden ones show again and the statuses we added come
        // off, then our spawns and props go (a hot reload leaves none behind; a game shutting down keeps its props, PropSpawns.DeleteAll).
        Step(() => Models?.RestoreAll());
        // Not while the game shuts down, as the looks' put back: the characters' memory goes with it.
        if (!framework.IsFrameworkUnloading)
            Step(() => Actions?.ShowAll());
        if (Statuses != null)
            Step(() => RemoveStatuses("the plugin unloads", unloading: true));
        if (Spawns != null)
            Step(() => DeleteSpawns("the plugin unloads"));
        // The delete removed each spawn's MCDF collection and folder; what waits for a spawn, and whatever is left, goes now.
        Step(() => Mcdf?.Clear());
        Step(() =>
        {
            if (McdfFolders != null && McdfProcessFolders.Clear(McdfFolders) is { } left)
                log.Warning($"The MCDF folder couldn't be emptied at unload: {left}");
        });
        if (Props != null)
            Step(() => DestroyProps("the plugin unloads"));
        // The studio pieces too (only forgotten while the game shuts down), then their files' temporary mod (a hot reload leaves none behind).
        if (StudioSets != null)
            ClearStudio("the plugin unloads");
        Step(() => StudioGame?.Dispose());
        Step(() => TargetName?.Dispose());
        Step(() => Spawner?.Dispose());
        Step(() => Models?.Dispose());
        if (GPose != null)
            GPose.StateChanged -= OnGPoseChanged;
        if (Tracker != null)
            Tracker.ActorRemoved -= OnActorRemoved;
        Step(() => Skeletons?.Dispose());
        Step(() => Physics?.Dispose());
        Step(() => Tracker?.Dispose());
        Step(() => GPose?.Dispose());
        Step(DropAll);
    }
}
