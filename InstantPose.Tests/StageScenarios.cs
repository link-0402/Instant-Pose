using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The stage (<see cref="WorldStage"/>) over a fake game, layout and light list: the placement moves the duty's player start onto the target by
/// translation only; the embedded Beyond the Stars data holds only the pieces the spikes showed, every path a background one, and the parser
/// refuses a chara/ model, a path of the wrong kind and a floor group it lacks; showing turns the void on, which passes the stage's instances by
/// (also children that arrive late or were hidden before they were owned); models are placed and the floor played once loaded; removed on its
/// checkbox, GPose end, the void's off, a zone change (groups forgotten unwritten) and moved by making it again; a failed scan, scans still
/// running, no GPose and no target refuse it before anything is made.
/// </summary>
internal static class StageScenarios
{
    public static void Run()
    {
        Scenarios.Run(PlacementMath);
        Scenarios.Run(SceneDataExcludesArenaAndEvent);
        Scenarios.Run(ParserRefusesBadPaths);
        Scenarios.Run(ShowSpawnsAroundTarget);
        Scenarios.Run(VoidPassesStageBy);
        Scenarios.Run(LoadsThenPlacesAndPlays);
        Scenarios.Run(HideAndVoidOffRemove);
        Scenarios.Run(GPoseEndAndZoneChange);
        Scenarios.Run(MoveRespawnsAndMovesLights);
        Scenarios.Run(DutyLightsSwitch);
        Scenarios.Run(RefusedBeforeAnything);
        Scenarios.Run(LoadTimeout);
        Scenarios.Run(TargetOrder);
        Scenarios.Run(OtherTerritoryForgetsGroups);
        Scenarios.Run(TimePutBack);
        Scenarios.Run(DeletedLightsPruned);
        Scenarios.Run(DarkFloorPickedBeforeShow);
        Scenarios.Run(MoveWhileModelLoading);
        Scenarios.Run(MoveOutsideGPoseRefused);
        Scenarios.Run(GroupsInNoLayoutMap);
        Scenarios.Run(VoidHandedBack);
    }

    private const uint Zone = 979;
    private const nint ZoneHouse = 0x100, ZoneTree = 0x200;
    private static readonly Vector3 Actor = new(10f, 5f, -3f);

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;

    /// <summary>The layout the void reads: the zone's instances and the stage groups' children, which land in it too. Writes go to the shared log.</summary>
    private sealed class FakeVoidGame(List<string> log) : IVoidGame
    {
        public readonly Dictionary<nint, (ulong Key, bool Active)> Instances = [];
        public uint Territory { get; set; } = Zone;
        public string? PlateProblem => null;
        public bool PlatesReady => false;

        public void Prepare()
        {
        }

        public IReadOnlyList<VoidInstance> ReadInstances() => [.. Instances.Select(pair => new VoidInstance(pair.Key, VoidKind.BgPart, pair.Value.Key, pair.Value.Active))];

        public void SetActive(nint address, bool active)
        {
            log.Add($"void set 0x{address:X} {active}");
            Instances[address] = Instances[address] with { Active = active };
        }

        public IReadOnlyList<VoidPlate> ReadPlates() => [];

        public bool SinkPlate(VoidPlate plate) => false;

        public bool RaisePlate(VoidPlate plate) => false;
    }

    private sealed class FakeGroup(string path, StageTransform transform)
    {
        public readonly string Path = path;
        public readonly StageTransform Transform = transform;
        public readonly List<nint> Children = [];
        // Its Layout field still the global layout (a root group made natively is in no layout map, only its children are).
        public bool InGlobalLayout = true;
        public bool Loaded;
    }

    /// <summary>The stage's game: groups with children (in the layout too), models with a load state, VFX; every call in the shared log.</summary>
    private sealed class FakeStageGame(List<string> log, FakeVoidGame layout) : IStageGame
    {
        public readonly Dictionary<nint, FakeGroup> Groups = [];
        public readonly Dictionary<nint, (string Path, StageTransform Transform, int LoadState)> Models = [];
        public readonly Dictionary<nint, (string Path, StageTransform Transform, float[] Fade)> Vfx = [];
        public bool Ready { get; set; } = true;
        public string? Problem { get; set; }
        public bool GroupsLoaded = true;
        public int Prepared;
        private nint next = 0x10000;

        public void Prepare() => Prepared++;

        public nint CreateGroup(string path, StageTransform transform)
        {
            var address = next += 0x1000;
            var group = Groups[address] = new FakeGroup(path, transform) { Loaded = GroupsLoaded };
            AddChild(address);
            AddChild(address);
            log.Add($"create group {Key(path)}");
            return address;
        }

        /// <summary>A child arriving in the group (and the layout) as it loads.</summary>
        public nint AddChild(nint group)
        {
            var child = group + Groups[group].Children.Count + 1;
            Groups[group].Children.Add(child);
            layout.Instances[child] = ((ulong)child, true);
            return child;
        }

        /// <summary>As the game's: made here and its layout still the global one; no layout map is asked (the group is in none).</summary>
        public bool GroupAlive(nint group) => Groups.TryGetValue(group, out var made) && made.InGlobalLayout;

        public bool GroupLoaded(nint group) => Groups[group].Loaded;

        public bool PlayTimeline(nint group, uint slot)
        {
            log.Add($"play {Key(Groups[group].Path)} {slot}");
            return true;
        }

        public void StopTimeline(nint group, uint slot) => log.Add($"stop {Key(Groups[group].Path)} {slot}");

        public void AddInstances(nint group, ISet<nint> into)
        {
            foreach (var child in Groups[group].Children)
                into.Add(child);
        }

        public void DestroyGroup(nint group)
        {
            log.Add($"destroy group {Key(Groups[group].Path)}");
            foreach (var child in Groups[group].Children)
                layout.Instances.Remove(child);
            Groups.Remove(group);
        }

        public nint CreateModel(string path, StageTransform transform)
        {
            var address = next += 0x1000;
            Models[address] = (path, transform, 3);
            log.Add($"create model {Key(path)}");
            return address;
        }

        public bool ModelAlive(nint model) => Models.ContainsKey(model);

        public int ModelLoadState(nint model) => Models[model].LoadState;

        public void PlaceModel(nint model, StageTransform transform)
        {
            Models[model] = Models[model] with { Transform = transform };
            log.Add($"place model {Key(Models[model].Path)}");
        }

        public void DestroyModel(nint model)
        {
            log.Add($"destroy model {Key(Models[model].Path)}");
            Models.Remove(model);
        }

        public nint CreateVfx(string path, StageTransform transform, float[] fade)
        {
            var address = next += 0x1000;
            Vfx[address] = (path, transform, fade);
            log.Add($"create vfx {Key(path)}");
            return address;
        }

        public bool VfxAlive(nint vfx) => Vfx.ContainsKey(vfx);

        public void DestroyVfx(nint vfx)
        {
            log.Add($"destroy vfx {Key(Vfx[vfx].Path)}");
            Vfx.Remove(vfx);
        }

        public void SetLoadState(int state)
        {
            foreach (var address in Models.Keys.ToList())
                Models[address] = Models[address] with { LoadState = state };
        }

        public FakeGroup Group(string key) => Groups.Values.Single(group => Key(group.Path).Contains(key, StringComparison.Ordinal));

        private static string Key(string path) => System.IO.Path.GetFileNameWithoutExtension(path);
    }

    private sealed class FakeLights(List<string> log) : IStageLights
    {
        public readonly Dictionary<int, (LightValues Values, string Label)> Lights = [];
        private int next;

        public (int? Id, string? Problem) Add(LightValues values, string label)
        {
            Lights[++next] = (values, label);
            log.Add($"light add {label}");
            return (next, null);
        }

        public void Delete(int id)
        {
            log.Add($"light delete {Lights[id].Label}");
            Lights.Remove(id);
        }

        public bool Has(int id) => Lights.ContainsKey(id);

        public void Move(int id, Vector3 by) => Lights[id] = Lights[id] with { Values = Lights[id].Values with { Position = Lights[id].Values.Position + by } };
    }

    /// <summary>The time lock: the time held (null while unlocked); a minute set locks at 1,000,000 plus its seconds.</summary>
    private sealed class FakeTime(List<string> log) : IStageTime
    {
        public long? Held { get; set; }

        public string? SetMinute(int minute)
        {
            log.Add($"time minute {minute}");
            Held = 1_000_000 + minute * 60L;
            return null;
        }

        public string? SetTime(long time)
        {
            log.Add($"time set {time}");
            Held = time;
            return null;
        }

        public void Release(string reason)
        {
            log.Add("time release");
            Held = null;
        }
    }

    private sealed class Fixture
    {
        public readonly List<string> Log = [];
        public readonly List<string> Warnings = [];
        public readonly FakeVoidGame Layout;
        public readonly FakeStageGame Game;
        public readonly FakeLights Lights;
        public readonly FakeTime Time;
        public readonly WorldVoid Void;
        public readonly WorldStage Stage;
        public bool GPosing = true;
        public Vector3? Target = Actor;

        public Fixture()
        {
            Layout = new FakeVoidGame(Log);
            Layout.Instances[ZoneHouse] = (1, true);
            Layout.Instances[ZoneTree] = (2, true);
            Game = new FakeStageGame(Log, Layout);
            Lights = new FakeLights(Log);
            Time = new FakeTime(Log);
            Void = new WorldVoid(Layout, () => GPosing, Warnings.Add);
            Stage = new WorldStage(Game, StageCatalog.Load(), Void, Lights, Time, () => Layout.Territory, () => GPosing, () => Target, Warnings.Add);
        }

        public StageScene Scene => Stage.Catalog.Find("u5e1")!;

        public bool Active(nint address) => Layout.Instances[address].Active;

        /// <summary>One frame of the session: the stage's tick before the void's.</summary>
        public void Frame(double seconds = WorldVoid.SweepSeconds)
        {
            Stage.Tick(seconds);
            Void.Tick(seconds);
        }
    }

    static void PlacementMath()
    {
        var start = new Vector3(100f, 0f, 108f);
        Assertions.Check(Near(StagePlacement.Offset(Actor, start), new Vector3(-90f, 5f, -111f)), "placement: the offset takes the duty's start to the actor");
        Assertions.Check(Near(start + StagePlacement.Offset(Actor, start), Actor), "placement: the start lands on the actor");
        var turn = Quaternion.CreateFromYawPitchRoll(0.3f, 0.1f, 0f);
        var piece = new StageTransform(new Vector3(100f, -0.02f, 100f), turn, new Vector3(2f));
        var moved = piece.Moved(new Vector3(-90f, 5f, -111f));
        Assertions.Check(Near(moved.Position, new Vector3(10f, 4.98f, -11f)) && moved.Rotation == turn && moved.Scale == new Vector3(2f),
            "placement: a piece is translated only, its rotation and scale kept");
        var f = new Fixture();
        var light = f.Scene.Lights[0];
        var values = light.Values(new Vector3(1f, 2f, 3f));
        Assertions.Check(Near(values.Position, light.Position + new Vector3(1f, 2f, 3f)) && values.Rotation == light.Rotation,
            "placement: a light is moved by the offset, its turn kept");
    }

    static void SceneDataExcludesArenaAndEvent()
    {
        var catalog = StageCatalog.Load();
        Assertions.Check(catalog.Problem == null, $"data: every stage file reads ({catalog.Problem})");
        var scene = catalog.Find("u5e1");
        Assertions.Check(scene != null && scene.Name == "Beyond the Stars" && scene.Territory == 1013 && Near(scene.Start, new Vector3(100f, 0f, 108f)) && scene.Minute == 0,
            "data: Beyond the Stars, its zone, the player start and midnight");
        if (scene == null)
            return;
        Assertions.Check(scene.Groups.Select(group => group.Key).SequenceEqual(["lsa02", "lsa03", "sta00", "gmc01"]), "data: the four battle groups, nothing else");
        Assertions.Check(Near(scene.Groups[0].Transform.Position, new Vector3(100f, -0.02f, 100f)), "data: lsa02 lowered 0.02 against the flicker");
        Assertions.Check(Near(scene.Groups[3].Transform.Position, new Vector3(100f, -2f, 100f)), "data: gmc01 at its layout height");
        Assertions.Check(scene.Models.Length == 1 && scene.Models[0].Path == "bg/ex4/04_uvs_u5/evt/u5e1/bgparts/u5e1_a2_flor1.mdl"
                         && Near(scene.Models[0].Transform.Position, new Vector3(100f, 0.19f, 100f)), "data: the one BG part, a2_flor1");
        Assertions.Check(scene.Vfx.Length == 1 && scene.Vfx[0].Path.EndsWith("b2461ginga_f1.avfx", StringComparison.Ordinal) && scene.Vfx[0].Fade.SequenceEqual([0f, 0f, 550f, 600f]),
            "data: one starfield with its fade");
        Assertions.Check(scene.Floor is { Group: "gmc01", On: 0, Off: 2 } && scene.Floor.Allowed.SequenceEqual([0u, 2u]),
            "data: the floor is gmc01's slots 0 and 2, the only ones allowed (not the burst's 1 and 3)");
        var paths = scene.Groups.Concat(scene.Models).Select(piece => piece.Path).Concat(scene.Vfx.Select(vfx => vfx.Path)).ToList();
        foreach (var banned in new[] { "b2460", "sgvf_w_evt_0150", "b0150", "terrain", "/event", "sgbg_u5e1_a1_flor1.sgb", "b2343" })
            Assertions.Check(!paths.Any(path => path.Contains(banned, StringComparison.OrdinalIgnoreCase)), $"data: nothing from {banned} (arena, exit, plates or event layers)");
        Assertions.Check(paths.All(path => path.StartsWith("bg/", StringComparison.Ordinal) || path.StartsWith("bgcommon/", StringComparison.Ordinal)),
            "data: every path is a background one");
        Assertions.Check(scene.Lights.Length == 2, "data: two lights");
        var overhead = scene.Lights[0];
        Assertions.Check(overhead is { Label: "Stage overhead light", FalloffType: 0, FalloffFactor: 1f, Intensity: 1f, SpotAngle: 50f, AngularFalloff: 20f, Specular: true, Range: 250f }
                         && Near(overhead.Color, new Vector3(178.3f, 175.2f, 225f)) && Near(overhead.Position, new Vector3(100f, 191.3802f, 59.32044f)),
            "data: the overhead spot, linear");
        var side = scene.Lights[1];
        Assertions.Check(side is { Label: "Stage side light", FalloffType: 1, FalloffFactor: 3f, SpotAngle: 40f, AngularFalloff: 20f, Specular: false, Range: 330f }
                         && Near(side.Color, new Vector3(6400f, 1663f, 1957f)), "data: the side spot, quadratic");
        var values = overhead.Values(Vector3.Zero);
        Assertions.Check(values is { LightShape: 3, LightFlags: 1, ShadowPlaneNear: 0.01f, ShadowPlaneFar: 17f, CharacterShadowRange: 110f } && values.FlatLightSkewAngleDegrees == Vector2.Zero
                         && values.Problem(LightFields.All) == null, "data: a light's other fields are a new spot light's, and write");
    }

    static void ParserRefusesBadPaths()
    {
        const string Head = """{ "version": 1, "id": "x", "name": "X", "territory": 1, "start": [0, 0, 0], "minute": 0, """;
        const string Place = """ "position": [0, 0, 0], "rotation": [0, 0, 0, 1], "scale": [1, 1, 1] """;
        void Refused(string body, string what)
        {
            try
            {
                StageCatalog.Parse(Head + body + "}");
                Assertions.Fail($"parse: {what} is refused");
            }
            catch (InvalidDataException)
            {
                Assertions.Check(true, $"parse: {what} is refused");
            }
        }
        Refused($$""" "models": [{ "key": "m", "path": "chara/monster/m0001/obj/body/b0001/model/m0001b0001.mdl", {{Place}} }] """, "a chara/ model");
        Refused($$""" "groups": [{ "key": "g", "path": "bg/ex4/x.mdl", {{Place}} }] """, "a group that isn't an .sgb");
        Refused($$""" "vfx": [{ "key": "v", "path": "vfx/common/eff/x.avfx", {{Place}}, "fade": [0, 0, 1, 2] }] """, "a VFX outside bg/");
        Refused($$""" "models": [{ "key": "m", "path": "bg/../chara/x.mdl", {{Place}} }] """, "a path that climbs out");
        Refused($$""" "groups": [{ "key": "g", "path": "bg/x.sgb", {{Place}} }], "floor": { "group": "h", "on": 0, "off": 2, "allowed": [0, 2] } """, "a floor group it lacks");
        Refused($$""" "groups": [{ "key": "g", "path": "bg/x.sgb", {{Place}} }], "floor": { "group": "g", "on": 1, "off": 2, "allowed": [0, 2] } """, "a floor slot it doesn't allow (the burst's 1)");
        Refused($$""" "groups": [{ "key": "g", "path": "bg/x.sgb", {{Place}} }], "floor": { "group": "g", "on": 0, "off": 3, "allowed": [0, 2] } """, "a floor slot it doesn't allow (the burst's 3)");
        Refused($$""" "groups": [{ "key": "g", "path": "bg/x.sgb", {{Place}} }], "floor": { "group": "g", "on": 0, "off": 2 } """, "a floor without its allowed slots");
        Refused($$""" "groups": [{ "key": "g", "path": "bg/x.sgb", {{Place}} }, { "key": "g", "path": "bg/y.sgb", {{Place}} }] """, "a key used twice");
        var fine = StageCatalog.Parse(Head + $$""" "groups": [{ "key": "g", "path": "bgcommon/x.sgb", {{Place}} }] """ + "}");
        Assertions.Check(fine.Groups.Length == 1 && fine.Models.Length == 0 && fine.Lights.Length == 0 && fine.Floor == null, "parse: a bgcommon/ group alone is fine");
    }

    static void ShowSpawnsAroundTarget()
    {
        var f = new Fixture();
        Assertions.Check(f.Stage.Show("u5e1") == null && f.Stage.On && f.Void.On, "show: shown, the void turned on");
        var offset = Actor - new Vector3(100f, 0f, 108f);
        Assertions.Check(Near(f.Stage.Offset, offset), "show: the offset is the target less the duty's start");
        Assertions.Check(f.Game.Groups.Count == 4 && f.Game.Models.Count == 1 && f.Game.Vfx.Count == 1, "show: four groups, a model and a VFX made");
        Assertions.Check(Near(f.Game.Group("lsa02").Transform.Position, new Vector3(100f, -0.02f, 100f) + offset), "show: a group made at its place moved by the offset");
        Assertions.Check(Near(f.Game.Vfx.Values.Single().Transform.Position, new Vector3(100f, 0f, 100f) + offset) && f.Game.Vfx.Values.Single().Fade.SequenceEqual([0f, 0f, 550f, 600f]),
            "show: the VFX made at its place with its fade");
        Assertions.Check(f.Lights.Lights.Count == 2 && f.Lights.Lights.Values.Any(light => light.Label == "Stage side light"
                         && Near(light.Values.Position, new Vector3(254.4274f, 7.6759f, 96.20413f) + offset)), "show: the two lights made, moved by the offset");
        Assertions.Check(f.Log.Count(line => line.StartsWith("time", StringComparison.Ordinal)) == 1 && f.Log.Contains("time minute 0") && f.Stage.Territory == Zone,
            "show: the time locked at midnight, the zone kept");
        Assertions.Check(f.Stage.Show("u5e1") == null && f.Game.Groups.Count == 4 && f.Lights.Lights.Count == 2, "show again: nothing more made");
        Assertions.Check(f.Stage.Show("nope") != null, "show: an unknown stage is refused");
    }

    static void VoidPassesStageBy()
    {
        var f = new Fixture();
        f.Stage.Show("u5e1");
        var children = f.Game.Groups.Values.SelectMany(group => group.Children).ToList();
        Assertions.Check(children.Count == 8 && f.Stage.Owned.Count == 8 && f.Void.ExcludedCount == 8, "void: the groups' children are owned and excluded");
        f.Frame();
        Assertions.Check(!f.Active(ZoneHouse) && !f.Active(ZoneTree), "void: the zone hidden");
        Assertions.Check(children.All(f.Active), $"void: the stage's instances stay on ({string.Join(", ", f.Log.Where(line => line.StartsWith("void", StringComparison.Ordinal)))})");

        // A child arriving as its group loads: owned by the stage's tick before the void's sweep.
        var late = f.Game.AddChild(f.Game.Groups.Keys.First());
        f.Frame();
        Assertions.Check(f.Active(late) && f.Void.Found(late) == null, "void: a child arriving later isn't hidden");

        // One the sweep hid before the stage owned it (the void ticked alone): forgotten unwritten once owned, never shown again by the void.
        var hidden = f.Game.AddChild(f.Game.Groups.Keys.Last());
        f.Void.Tick(WorldVoid.SweepSeconds);
        Assertions.Check(!f.Active(hidden), "void: a child the sweep reached first is hidden");
        f.Frame();
        Assertions.Check(!f.Active(hidden) && f.Void.Found(hidden) == null && !f.Log.Contains($"void set 0x{hidden:X} True"), "void: then forgotten unwritten once owned");
    }

    static void LoadsThenPlacesAndPlays()
    {
        var f = new Fixture();
        f.Game.GroupsLoaded = false;
        f.Stage.Show("u5e1");
        Assertions.Check(f.Stage.FloorPending && !f.Log.Any(line => line.StartsWith("play", StringComparison.Ordinal)), "floor: not played before its group has loaded");
        f.Frame(0.1);
        Assertions.Check(!f.Log.Contains("place model u5e1_a2_flor1"), "model: not placed while loading");
        f.Game.SetLoadState(WorldStage.ModelLoaded);
        f.Frame(0.1);
        Assertions.Check(f.Log.Count(line => line == "place model u5e1_a2_flor1") == 1 && f.Stage.Models[0].Placed, "model: placed once loaded");
        var model = f.Game.Models.Values.Single();
        Assertions.Check(Near(model.Transform.Position, new Vector3(100f, 0.19f, 100f) + f.Stage.Offset), "model: placed at its place moved by the offset");
        f.Game.Group("gmc01").Loaded = true;
        f.Frame(0.1);
        Assertions.Check(f.Log.Contains("play sgbg_u5e1_a0_gmc01 0") && !f.Stage.FloorPending && f.Stage.FloorPlayed == (0u, true), "floor: the ice floor played once loaded");
        f.Frame(0.1);
        Assertions.Check(f.Log.Count(line => line.StartsWith("place", StringComparison.Ordinal)) == 1 && f.Log.Count(line => line.StartsWith("play", StringComparison.Ordinal)) == 1,
            "later ticks: nothing placed or played again");

        Assertions.Check(f.Stage.SetIceFloor(false) == null, "floor: switched");
        var stop = f.Log.IndexOf("stop sgbg_u5e1_a0_gmc01 0");
        Assertions.Check(stop >= 0 && f.Log.IndexOf("play sgbg_u5e1_a0_gmc01 2") > stop && !f.Stage.IceFloor, "floor: the ice one stopped, the dark one played");
    }

    static void HideAndVoidOffRemove()
    {
        var f = new Fixture();
        f.Stage.Show("u5e1");
        f.Frame();
        f.Log.Clear();
        f.Stage.Hide();
        var order = f.Log.Where(line => !line.StartsWith("void", StringComparison.Ordinal)).ToList();
        Assertions.Check(order.Take(2).All(line => line.StartsWith("light delete", StringComparison.Ordinal)) && order[2] == "stop sgbg_u5e1_a0_gmc01 0"
                         && order[3].StartsWith("destroy vfx", StringComparison.Ordinal) && order[4].StartsWith("destroy model", StringComparison.Ordinal)
                         && order.Skip(5).Count(line => line.StartsWith("destroy group", StringComparison.Ordinal)) == 4,
            $"hide: lights, the floor's stop, the VFX, the model, then the groups ({string.Join("; ", order)})");
        Assertions.Check(!f.Stage.On && f.Game.Groups.Count == 0 && f.Lights.Lights.Count == 0 && f.Stage.Owned.Count == 0, "hide: everything gone");
        Assertions.Check(!f.Void.On && f.Active(ZoneHouse) && f.Active(ZoneTree), "hide: the void the show turned on is off again, the zone shown");

        // The void's off removes the stage first, before it shows the zone again.
        f.Stage.Show("u5e1");
        f.Frame();
        f.Log.Clear();
        f.Void.Restore("checkbox");
        var lastDestroy = f.Log.FindLastIndex(line => line.StartsWith("destroy group", StringComparison.Ordinal));
        var firstShown = f.Log.FindIndex(line => line.StartsWith("void set", StringComparison.Ordinal));
        Assertions.Check(!f.Stage.On && !f.Void.On && lastDestroy >= 0 && firstShown > lastDestroy && f.Active(ZoneHouse),
            $"void off: the stage removed before the zone is shown again ({string.Join("; ", f.Log)})");

        // The World editor's Reset all and the Bridge's release_all go through the same off.
        f.Stage.Show("u5e1");
        f.Void.Restore("Reset all");
        Assertions.Check(!f.Stage.On && f.Game.Groups.Count == 0, "Reset all: the stage removed");
    }

    static void GPoseEndAndZoneChange()
    {
        // GPose end: the lights were deleted already by the lights' exit; the rest destroyed.
        var f = new Fixture();
        f.Stage.Show("u5e1");
        f.Lights.Lights.Clear();
        f.GPosing = false;
        f.Frame(0.01);
        Assertions.Check(!f.Stage.On && !f.Void.On && f.Game.Groups.Count == 0 && f.Game.Models.Count == 0 && f.Game.Vfx.Count == 0, "GPose end: the stage removed by its tick");

        // The session's exit path: the stage before the void.
        var g = new Fixture();
        g.Stage.Show("u5e1");
        g.Stage.Exit(WorldExit.GPoseEnded, "GPose ended");
        g.Void.Exit(WorldExit.GPoseEnded, "GPose ended");
        Assertions.Check(!g.Stage.On && g.Game.Groups.Count == 0 && g.Active(ZoneHouse), "GPose end exit: removed, then the zone shown");

        // A zone change (the zone already another): the groups forgotten unwritten (the layout's are gone), the scene objects still destroyed
        // while the world holds them, the lights left to the light list's forget.
        var h = new Fixture();
        h.Stage.Show("u5e1");
        h.Log.Clear();
        h.Layout.Territory = 132;
        h.Stage.Exit(WorldExit.ZoneChanged, "zone");
        Assertions.Check(!h.Stage.On && h.Game.Groups.Count == 4 && !h.Log.Any(line => line.StartsWith("destroy group", StringComparison.Ordinal) || line.StartsWith("stop", StringComparison.Ordinal)),
            "zone change: no group destroyed or timeline stopped");
        Assertions.Check(h.Game.Models.Count == 0 && h.Game.Vfx.Count == 0, "zone change: the model and VFX destroyed while the world holds them");
        Assertions.Check(h.Lights.Lights.Count == 2 && h.Stage.LightIds.Count == 0, "zone change: the lights forgotten, not deleted");

        // Logout in the show's zone, through the void's drop (its Leaving, dropped): the groups still listed are destroyed, the lights forgotten.
        var i = new Fixture();
        i.Stage.Show("u5e1");
        i.Void.Exit(WorldExit.Logout, "logout");
        Assertions.Check(!i.Stage.On && i.Game.Groups.Count == 0 && i.Game.Vfx.Count == 0 && i.Lights.Lights.Count == 2,
            "logout in the show's zone: the living groups destroyed, the lights forgotten");

        // A group whose layout is no longer the global one isn't touched.
        var k = new Fixture();
        k.Stage.Show("u5e1");
        k.Game.Groups.Values.First().InGlobalLayout = false;
        k.Log.Clear();
        k.Stage.Exit(WorldExit.Logout, "logout");
        Assertions.Check(k.Log.Count(line => line.StartsWith("destroy group", StringComparison.Ordinal)) == 3, "logout: only the groups still in the global layout are destroyed");

        // Unload: removed like GPose end.
        var j = new Fixture();
        j.Stage.Show("u5e1");
        j.Stage.Exit(WorldExit.Unload, "unload");
        Assertions.Check(!j.Stage.On && j.Game.Groups.Count == 0 && j.Lights.Lights.Count == 0, "unload: everything destroyed and deleted");
    }

    static void MoveRespawnsAndMovesLights()
    {
        var f = new Fixture();
        f.Stage.Show("u5e1");
        var before = f.Stage.Offset;
        var light = f.Lights.Lights.Values.First().Values.Position;
        f.Target = Actor + new Vector3(4f, 0f, 2f);
        f.Log.Clear();
        Assertions.Check(f.Stage.Move() == null, "move: done");
        Assertions.Check(Near(f.Stage.Offset, before + new Vector3(4f, 0f, 2f)), "move: the offset follows the target");
        Assertions.Check(f.Log.Count(line => line.StartsWith("destroy group", StringComparison.Ordinal)) == 4 && f.Game.Groups.Count == 4
                         && Near(f.Game.Group("sta00").Transform.Position, new Vector3(100f, 0f, 100f) + f.Stage.Offset), "move: the groups made again at the new place");
        Assertions.Check(Near(f.Lights.Lights.Values.First().Values.Position, light + new Vector3(4f, 0f, 2f)) && f.Lights.Lights.Count == 2,
            "move: the lights moved by as much, not made again");
        Assertions.Check(f.Stage.Owned.Count == 8 && f.Stage.FloorPlayed != null, "move: the new instances owned, the floor played again");
        f.Target = null;
        Assertions.Check(f.Stage.Move() == WorldStage.NoActor, "move: refused without a target");
    }

    static void DutyLightsSwitch()
    {
        var f = new Fixture();
        f.Stage.SetDutyLights(false);
        f.Stage.Show("u5e1");
        Assertions.Check(f.Lights.Lights.Count == 0, "lights off: the stage comes without its lights");
        f.Stage.SetDutyLights(true);
        Assertions.Check(f.Lights.Lights.Count == 2 && f.Stage.LightIds.Count == 2, "lights on: both made");
        // One deleted in the Lights tab: the rest deleted on off, the gone one passed by.
        f.Lights.Lights.Remove(f.Stage.LightIds[0]);
        f.Stage.SetDutyLights(false);
        Assertions.Check(f.Lights.Lights.Count == 0 && f.Stage.LightIds.Count == 0, "lights off: the stage's deleted");
    }

    static void RefusedBeforeAnything()
    {
        var f = new Fixture();
        f.Game.Ready = false;
        f.Game.Problem = "A stage function wasn't found once: VFX object run.";
        Assertions.Check(f.Stage.Show("u5e1") == WorldStage.Unavailable && !f.Stage.On && !f.Void.On && f.Game.Groups.Count == 0 && f.Lights.Lights.Count == 0,
            "a failed scan: refused, nothing made, the void left off");
        var g = new Fixture();
        g.Game.Ready = false;
        Assertions.Check(g.Stage.Show("u5e1") == WorldStage.Scanning && g.Game.Prepared > 0 && !g.Void.On, "scans running: refused, the scans started");
        var h = new Fixture { GPosing = false };
        Assertions.Check(h.Stage.Show("u5e1") == WorldStage.NotGPosing && h.Game.Groups.Count == 0, "outside GPose: refused");
        var i = new Fixture { Target = null };
        Assertions.Check(i.Stage.Show("u5e1") == WorldStage.NoActor && !i.Void.On, "no target: refused before the void turns on");
    }

    static void LoadTimeout()
    {
        var f = new Fixture();
        f.Game.GroupsLoaded = false;
        f.Stage.Show("u5e1");
        for (var tick = 0; tick < 4; tick++)
            f.Frame(WorldStage.LoadSeconds / 3);
        Assertions.Check(f.Stage.Problem is { } problem && problem.Contains("didn't load", StringComparison.Ordinal) && !f.Stage.FloorPending && f.Stage.Models[0].Placed,
            $"a model and floor that never load: given up on with a problem ({f.Stage.Problem})");
        Assertions.Check(f.Stage.On, "still shown with what did load");
    }

    static void TargetOrder()
    {
        // The selected actor: the first pick, else the posed actor, else the GPose target, else your GPose actor; the first whose position reads.
        var places = new Dictionary<int, Vector3> { [5] = new(1f, 0f, 0f), [7] = new(2f, 0f, 0f), [9] = new(3f, 0f, 0f), [201] = new(4f, 0f, 0f) };
        Vector3? Position(int index) => places.TryGetValue(index, out var place) ? place : null;
        Assertions.Check(StagePlacement.Target([5, 7], 7, 9, 201, Position) == places[5], "target: the first picked actor first");
        Assertions.Check(StagePlacement.Target([], 7, 9, 201, Position) == places[7], "target: without picks, the posed actor");
        Assertions.Check(StagePlacement.Target([], -1, 9, 201, Position) == places[9], "target: without either, the GPose target");
        Assertions.Check(StagePlacement.Target([], -1, -1, 201, Position) == places[201], "target: without a GPose target, your GPose actor");
        Assertions.Check(StagePlacement.Target([3], 8, -1, 201, Position) == places[201], "target: an index that reads no position is passed over");
        Assertions.Check(StagePlacement.Target([], -1, -1, -1, Position) == null && StagePlacement.Target([5], 7, 9, 201, _ => null) == null,
            "target: none when nothing reads");

        // The stage uses it for show and move; with nothing resolved both refuse.
        var f = new Fixture { Target = null };
        Assertions.Check(f.Stage.Show("u5e1") == WorldStage.NoActor && f.Game.Groups.Count == 0, "show: refused when no actor resolves");
    }

    static void OtherTerritoryForgetsGroups()
    {
        // The tick in another zone than the show's: removed, the groups forgotten unwritten.
        var f = new Fixture();
        f.Stage.Show("u5e1");
        f.Log.Clear();
        f.Layout.Territory = 132;
        f.Frame(0.01);
        Assertions.Check(!f.Stage.On && f.Game.Groups.Count == 4 && !f.Log.Any(line => line.StartsWith("destroy group", StringComparison.Ordinal) || line.StartsWith("stop", StringComparison.Ordinal)),
            "another zone, the tick: removed, no group destroyed or timeline stopped");
        Assertions.Check(f.Game.Vfx.Count == 0 && f.Game.Models.Count == 0 && f.Lights.Lights.Count == 2, "another zone, the tick: the scene objects destroyed, the lights forgotten");

        // The void's off in another zone (forgotten, Leaving dropped).
        var g = new Fixture();
        g.Stage.Show("u5e1");
        g.Layout.Territory = 132;
        g.Void.Restore("checkbox");
        Assertions.Check(!g.Stage.On && g.Game.Groups.Count == 4, "another zone, the void's off: the groups forgotten unwritten");

        // The checkbox in another zone: the groups still forgotten.
        var h = new Fixture();
        h.Stage.Show("u5e1");
        h.Layout.Territory = 132;
        h.Stage.Hide();
        Assertions.Check(!h.Stage.On && h.Game.Groups.Count == 4 && h.Stage.Territory == 0, "another zone, the checkbox: the groups forgotten unwritten");

        // An exit back in the show's zone destroys them.
        var i = new Fixture();
        i.Stage.Show("u5e1");
        i.Stage.Exit(WorldExit.GPoseEnded, "GPose ended");
        Assertions.Check(i.Game.Groups.Count == 0, "the show's zone: the groups destroyed");
    }

    static void TimePutBack()
    {
        // Unlocked before: the checkbox releases the stage's lock.
        var f = new Fixture();
        f.Stage.Show("u5e1");
        Assertions.Check(f.Time.Held == 1_000_000, "time: locked at the stage's minute");
        f.Stage.Hide();
        Assertions.Check(f.Time.Held == null && f.Log.Contains("time release"), "time: unlocked again on hide");

        // Locked before: put back at that time.
        var g = new Fixture();
        g.Time.Held = 777;
        g.Stage.Show("u5e1");
        g.Stage.Hide();
        Assertions.Check(g.Time.Held == 777 && g.Log.Contains("time set 777"), "time: the earlier lock put back on hide");

        // Changed while the stage was up: left as it is.
        var h = new Fixture();
        h.Stage.Show("u5e1");
        h.Time.Held = 555;
        h.Stage.Hide();
        Assertions.Check(h.Time.Held == 555 && !h.Log.Contains("time release"), "time: a change made since is kept");

        // The void's off in GPose puts it back too.
        var i = new Fixture();
        i.Stage.Show("u5e1");
        i.Void.Restore("checkbox");
        Assertions.Check(i.Time.Held == null && i.Log.Contains("time release"), "time: put back on the void's off");

        // Reset all released it first: nothing more.
        var j = new Fixture();
        j.Stage.Show("u5e1");
        j.Time.Release("Reset all");
        j.Log.Clear();
        j.Void.Restore("Reset all");
        Assertions.Check(!j.Log.Any(line => line.StartsWith("time", StringComparison.Ordinal)), "time: after Reset all, untouched");

        // GPose end, unload and the scene's exits leave it to the world's restore.
        var k = new Fixture();
        k.Stage.Show("u5e1");
        k.GPosing = false;
        k.Frame(0.01);
        var l = new Fixture();
        l.Stage.Show("u5e1");
        l.Stage.Exit(WorldExit.Unload, "unload");
        Assertions.Check(k.Time.Held == 1_000_000 && l.Time.Held == 1_000_000 && !k.Log.Contains("time release") && !l.Log.Contains("time release"),
            "time: GPose end and unload leave it to the world's restore");

        // Move doesn't touch it.
        var m = new Fixture();
        m.Stage.Show("u5e1");
        m.Target = Actor + Vector3.UnitX;
        m.Stage.Move();
        Assertions.Check(m.Log.Count(line => line.StartsWith("time", StringComparison.Ordinal)) == 1, "time: move leaves it");
    }

    static void DeletedLightsPruned()
    {
        // One deleted in the Lights tab: dropped from the stage's, the switch still on.
        var f = new Fixture();
        f.Stage.Show("u5e1");
        f.Lights.Lights.Remove(f.Stage.LightIds[0]);
        f.Frame(0.01);
        Assertions.Check(f.Stage.LightIds.Count == 1 && f.Stage.DutyLights, "lights: a deleted one dropped, the switch still on");
        // Both deleted: the switch reads off, and ticking it makes them again.
        f.Lights.Lights.Clear();
        f.Frame(0.01);
        Assertions.Check(f.Stage.LightIds.Count == 0 && !f.Stage.DutyLights, "lights: all deleted, the switch reads off");
        f.Stage.SetDutyLights(true);
        Assertions.Check(f.Lights.Lights.Count == 2 && f.Stage.LightIds.Count == 2 && f.Stage.DutyLights, "lights: ticked again, both made again");
        // Deleted between ticks, then switched on: pruned first, so they are made again.
        f.Lights.Lights.Clear();
        f.Stage.SetDutyLights(true);
        Assertions.Check(f.Lights.Lights.Count == 2 && f.Stage.LightIds.Count == 2, "lights: pruned before the count, so made again");
    }

    static void DarkFloorPickedBeforeShow()
    {
        var f = new Fixture();
        Assertions.Check(f.Stage.SetIceFloor(false) == null && !f.Stage.IceFloor, "floor: the dark floor picked before the show");
        f.Stage.Show("u5e1");
        Assertions.Check(f.Log.Contains("play sgbg_u5e1_a0_gmc01 2") && !f.Log.Contains("play sgbg_u5e1_a0_gmc01 0") && f.Stage.FloorPlayed == (2u, true),
            "floor: the show plays slot 2");
    }

    static void MoveWhileModelLoading()
    {
        var f = new Fixture();
        f.Stage.Show("u5e1");
        f.Frame(0.1);
        f.Target = Actor + new Vector3(0f, 0f, 6f);
        Assertions.Check(f.Stage.Move() == null, "move while loading: done");
        Assertions.Check(f.Log.Count(line => line == "destroy model u5e1_a2_flor1") == 1 && f.Game.Models.Count == 1 && !f.Stage.Models[0].Placed,
            "move while loading: the loading model destroyed, a new one waits");
        f.Game.SetLoadState(WorldStage.ModelLoaded);
        f.Frame(0.1);
        Assertions.Check(f.Log.Count(line => line == "place model u5e1_a2_flor1") == 1
                         && Near(f.Game.Models.Values.Single().Transform.Position, new Vector3(100f, 0.19f, 100f) + f.Stage.Offset),
            "move while loading: the new model placed once loaded, at the new place");
    }

    static void MoveOutsideGPoseRefused()
    {
        var f = new Fixture();
        f.Stage.Show("u5e1");
        f.GPosing = false;
        f.Log.Clear();
        Assertions.Check(f.Stage.Move() == WorldStage.NotGPosing && f.Game.Groups.Count == 4 && f.Log.Count == 0, "move outside GPose: refused, nothing touched");
    }

    static void GroupsInNoLayoutMap()
    {
        // As in game (live probe of 866b1c0): the root groups are in no layout map, only their children are; they still count as alive.
        var f = new Fixture();
        f.Stage.Show("u5e1");
        var groups = f.Game.Groups.Keys.ToList();
        Assertions.Check(groups.Count == 4 && groups.All(group => !f.Layout.Instances.ContainsKey(group)), "groups: in no layout map, their children are");
        Assertions.Check(f.Stage.Owned.Count == 8 && f.Stage.FloorPlayed == (0u, true) && f.Stage.Problem == null, "groups: alive by their layout, children walked, floor played");
        f.Frame();
        Assertions.Check(f.Game.Groups.Values.SelectMany(group => group.Children).All(f.Active), "groups: the void passes their children by");
        f.Log.Clear();
        f.Stage.Hide();
        Assertions.Check(f.Game.Groups.Count == 0 && f.Log.Count(line => line.StartsWith("destroy group", StringComparison.Ordinal)) == 4 && f.Log.Contains("stop sgbg_u5e1_a0_gmc01 0"),
            "groups: the floor stopped and all four destroyed on removal");
    }

    static void VoidHandedBack()
    {
        // Off before the show: the checkbox turns it off again, every time.
        var f = new Fixture();
        f.Stage.Show("u5e1");
        f.Frame();
        f.Stage.Hide();
        Assertions.Check(!f.Void.On && f.Active(ZoneHouse), "void off before: off again after the stage");
        f.Stage.Show("u5e1");
        Assertions.Check(f.Void.On, "void: on again with the next show");
        f.Stage.Hide();
        Assertions.Check(!f.Void.On, "void: off again after the second stage");

        // Move keeps it on.
        var g = new Fixture();
        g.Stage.Show("u5e1");
        g.Target = Actor + Vector3.UnitZ;
        g.Stage.Move();
        Assertions.Check(g.Void.On && g.Stage.On, "void: a move keeps it on");

        // On before the show: left on.
        var h = new Fixture();
        h.Void.Enable();
        h.Stage.Show("u5e1");
        h.Frame();
        h.Stage.Hide();
        Assertions.Check(h.Void.On && !h.Active(ZoneHouse), "void on before: left on after the stage");

        // The void's own off removes the stage; a later show over a void turned on by hand leaves it on.
        var i = new Fixture();
        i.Stage.Show("u5e1");
        i.Void.Restore("checkbox");
        i.Void.Enable();
        i.Stage.Show("u5e1");
        i.Stage.Hide();
        Assertions.Check(i.Void.On, "void: turned on by hand after the void's own off, left on");
    }
}
