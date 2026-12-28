using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The stage (<see cref="WorldStage"/>) over a fake game, layout and light list: the placement moves the duty's player start onto the target by
/// translation only; the embedded Beyond the Stars data holds only the pieces the spikes showed, every path a background one, and the parser
/// refuses a chara/ model, a path of the wrong kind and a floor group it lacks; showing turns the void on, which passes the stage's instances by
/// (also children that arrive late or were hidden before they were owned); models are placed and the floor played once loaded; removed on its
/// checkbox, GPose end, the void's off, a zone change (groups forgotten unwritten) and moved by making it again; a failed scan, scans still
/// running, no GPose and no target refuse it before anything is made. The duty sky (<see cref="StageSky"/>): its file and weather read and
/// checked; shown with the stage and switched, its weather changed; on every removal the active flag and the plan's sky cleared before its file
/// is released, and nothing written after; kept on a move; a failed scan, a file that never loads, a weather the file lacks and a throw in the
/// detour fail the sky alone; written into the state before the plan's sections, so the baseline keeps the duty's values under the overrides.
/// At scale (step 2): the format's plates, timelines, point lights and optional minute read and checked; the queue drained nearest-first at
/// <see cref="WorldStage.SpawnsPerTick"/> a tick, only within the radius, and dropped on every removal half-way; plates and the Ground switch;
/// no minute leaves the time alone; animated states played only when asked and once loaded; at most 16 lights, the nearest, marked so saves
/// leave them out; a lenient check drops and counts bad pieces; the walk stops once everything has loaded and starts again when it must.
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
        Scenarios.Run(SkyParsed);
        Scenarios.Run(SkyShownWithStage);
        Scenarios.Run(SkySwitch);
        Scenarios.Run(SkyGoesOnEveryRemoval);
        Scenarios.Run(SkyKeptOnMove);
        Scenarios.Run(SkyScanFailure);
        Scenarios.Run(SkyWaitsAndGivesUp);
        Scenarios.Run(SkyBeforeSections);
        Scenarios.Run(SkyFaultInDetour);
        Scenarios.Run(NewFormatParsed);
        Scenarios.Run(QueueNearestFirstWithBudget);
        Scenarios.Run(RadiusFilters);
        Scenarios.Run(RemovedWhileQueued);
        Scenarios.Run(PlatesAndGround);
        Scenarios.Run(NoMinuteLeavesTime);
        Scenarios.Run(TimelinesPlayAfterLoad);
        Scenarios.Run(LightCapAndShape);
        Scenarios.Run(StageLightsLeftOutOfSaves);
        Scenarios.Run(DroppedPieces);
        Scenarios.Run(WalkStops);
        Scenarios.Run(WorldReadOncePerTick);
        Scenarios.Run(PlateSquares);
        Scenarios.Run(ShowTerritory);
        Scenarios.Run(VerticalBand);
        Scenarios.Run(BurstsNeverPlay);
        Scenarios.Run(SkyLikelyWeather);
        Scenarios.Run(WorldCapReported);
        Scenarios.Run(TimelinesOnePerGroup);
        Scenarios.Run(LayerToggles);
        Scenarios.Run(LayerChoicesChecked);
        Scenarios.Run(LayerNames);
        Scenarios.Run(PendingShow);
        Scenarios.Run(LobbyLayersAndPlace);
    }

    /// <summary>
    /// GPose Together's stage (gpose-together-map section 3.10): the lobby's layers build and show like your own but never reach the settings, not
    /// even unsaved, until forgotten or until you change the zone's layers yourself; a stage shown at the controller's offset, and moved to a new one.
    /// </summary>
    static void LobbyLayersAndPlace()
    {
        var duty = new LayeredDuty();
        var config = new Configuration();
        var saves = 0;
        var f = new Fixture(duty.Generate, []);
        f.Stage.LayerChoices = new StageLayerChoices(() => config.StageLayerSets, () => saves++);
        f.Stage.ShowTerritory(997);
        f.Log.Clear();
        Assertions.Check(f.Stage.SetLobbyLayers(997, new HashSet<int> { 0, 2 }) == null && Made(f, "model").Order().SequenceEqual(["a", "c"]) &&
                         !config.StageLayerSets.ContainsKey(997) && saves == 0,
            "lobby layers: the stage built again with them; nothing in the settings, not even unsaved");
        f.Stage.Hide();
        f.Log.Clear();
        f.Stage.ShowTerritory(997);
        Assertions.Check(Made(f, "model").Order().SequenceEqual(["a", "c"]) && f.Stage.LayersOf(997, out _)!.Select(layer => layer.On).SequenceEqual([true, false, true]),
            "lobby layers: held for the next show while in the lobby");
        // Left while shown: the stage keeps the lobby's layers, still not in the settings, and your next toggle starts from them.
        f.Stage.ForgetLobbyLayers();
        Assertions.Check(f.Stage.LayersOf(997, out _)!.Select(layer => layer.On).SequenceEqual([true, false, true]) && !config.StageLayerSets.ContainsKey(997) && saves == 0,
            "lobby layers: left while the stage shows them, they stay its layers, never saved");
        f.Stage.Hide();
        f.Stage.ForgetLobbyLayers();
        f.Log.Clear();
        f.Stage.ShowTerritory(997);
        Assertions.Check(Made(f, "model").Order().SequenceEqual(["a", "b"]) && !config.StageLayerSets.ContainsKey(997), "lobby layers: forgotten once not shown, the defaults again");
        f.Stage.SetLobbyLayers(997, new HashSet<int> { 0, 2 });
        Assertions.Check(f.Stage.SetLayer(997, 1, true) == null && Kept(config)?.SequenceEqual([0, 1, 2]) == true && saves == 1,
            "lobby layers: your own change starts from what is shown, is kept and saved, and ends the lobby's for the zone");
        f.Stage.ForgetLobbyLayers();
        Assertions.Check(f.Stage.LayersOf(997, out _)!.Select(layer => layer.On).SequenceEqual([true, true, true]), "lobby layers: your own set stays once the lobby's are forgotten");

        // Placed at the controller's offset, not around the selected actor; moved when the controller's moves.
        f.Stage.Hide();
        var at = new Vector3(120, 4, -60);
        Assertions.Check(f.Stage.Request(StageIds.Generated(997), at) == null && f.Stage.Offset == at && f.Stage.Offset != Actor,
            $"placed: shown at the controller's offset ({f.Stage.Offset})");
        var lamp = f.Lights.Lights.Count > 0 ? f.Lights.Lights.Values.First().Values.Position : (Vector3?)null;
        f.Log.Clear();
        var moved = at + new Vector3(5, 0, 0);
        Assertions.Check(f.Stage.MoveTo(moved) == null && f.Stage.Offset == moved && Creates(f) > 0 &&
                         (lamp == null || f.Lights.Lights.Values.First().Values.Position == lamp.Value + new Vector3(5, 0, 0)),
            "placed: moved to the controller's new offset, its pieces made there and its lights moved by as much");
        f.Log.Clear();
        Assertions.Check(f.Stage.MoveTo(moved) == null && Creates(f) == 0, "placed: the same offset again moves nothing");
        f.Stage.Hide();
        Assertions.Check(f.Stage.Request(StageIds.Generated(997)) == null && f.Stage.Offset == Actor, "placed: a show of your own is around the selected actor again");
    }

    static void TimelinesOnePerGroup()
    {
        var scene = Synthetic(groups: [Group("g", 1f, new StageTimeline(0, "idle"), new StageTimeline(2, "glow"), new StageTimeline(3, "open")), Group("k", 2f, new StageTimeline(1, "on"))]);
        List<string> Plays(Fixture f) => [.. f.Log.Where(line => line.StartsWith("play ", StringComparison.Ordinal)).Order()];
        var f = new Fixture(scene);
        f.Stage.Show("big");
        f.Stage.PlayTimeline("g", 0);
        f.Stage.PlayTimeline("g", 2);
        f.Stage.PlayTimeline("g", 3);
        f.Stage.PlayTimeline("k", 1);
        Assertions.Check(f.Stage.Playing.Order().SequenceEqual([("g", 3u), ("k", 1u)]) && f.Stage.LastPlayed["g"].Slot == 3,
            $"one a group: only the last played kept ({string.Join(", ", f.Stage.Playing)})");
        f.Log.Clear();
        f.Target = Actor + Vector3.UnitX;
        f.Stage.Move();
        f.Frame(0.1);
        Assertions.Check(Plays(f).SequenceEqual(["play g 3", "play k 1"]), $"one a group: a move replays just the last ({string.Join("; ", Plays(f))})");
        Assertions.Check(f.Log.Contains("stop g 0") && f.Log.Contains("stop g 2") && f.Log.Contains("stop g 3"), "one a group: every slot played still stopped before the group goes");
        Assertions.Check(f.Stage.StopTimeline("g", 3) == null && f.Stage.Playing.SequenceEqual([("k", 1u)]), "one a group: a stop clears it");
        f.Log.Clear();
        f.Stage.SetRadius(1000f);
        f.Frame(0.1);
        Assertions.Check(Plays(f).SequenceEqual(["play k 1"]), $"one a group: a stopped group isn't replayed ({string.Join("; ", Plays(f))})");

        // Asked for while the group loads: the newer ask replaces the older, and that is what a move keeps.
        var g = new Fixture(scene);
        g.Game.GroupsLoaded = false;
        g.Stage.Show("big");
        g.Stage.PlayTimeline("g", 0);
        g.Stage.PlayTimeline("g", 2);
        Assertions.Check(g.Stage.PendingPlays.SequenceEqual([("g", 2u)]), "one a group: a newer ask replaces the waiting one");
        g.Target = Actor + Vector3.UnitZ;
        g.Stage.Move();
        g.Stage.PlayTimeline("g", 3);
        g.Game.GroupsLoaded = true;
        foreach (var group in g.Game.Groups.Values)
            group.Loaded = true;
        g.Frame(0.1);
        Assertions.Check(Plays(g).SequenceEqual(["play g 3"]) && g.Stage.Playing.SequenceEqual([("g", 3u)]), $"one a group: only the newest plays ({string.Join("; ", Plays(g))})");
    }

    // A generated duty, zone 997, with three layers: 0 (a group with states and a model), 1 (a model and the duty's lamp), 2 (off by default, a
    // model); each build a new scene, as asked ("defaults" or the indices), failing for a set while broken says so.
    internal sealed class LayeredDuty
    {
        public readonly List<string> Asked = [];
        public bool Broken;
        public string? Failed;
        // Set while the duty's files are still read: every build not ready.
        public bool Reading;

        private static readonly StageLight Lamp = new("lamp", 0, 1f, Vector3.One, 1f, 45f, 0.5f, false, 10f, new Vector3(5f, 10f, 0f), Quaternion.Identity, Layer: 1);

        public StageBuild Generate(uint zone, IReadOnlySet<int>? enabled)
        {
            var on = enabled ?? new HashSet<int> { 0, 1 };
            Asked.Add(enabled == null ? "defaults" : string.Join(",", on.Order()));
            if (zone != 997)
                return new StageBuild(null, "There is no zone.");
            if (Reading)
                return default;
            if (Failed != null)
                return new StageBuild(null, Failed);
            if (Broken && enabled != null)
                return new StageBuild(null, "The duty's stage couldn't be built: test.");
            var layers = new[] { ("bg", true, 2), ("lights", true, 1), ("festival", false, 1) }
                .Select((layer, index) => new StageLayer("bg", layer.Item1, 0, layer.Item3, on.Contains(index) ? layer.Item3 : 0, 0, 0, layer.Item2, on.Contains(index))).ToArray();
            var models = new[] { Model("a", 1f), Model("b", 2f), Model("c", 3f) }.Where((_, index) => on.Contains(index)).ToArray();
            var scene = Synthetic("tt997", groups: on.Contains(0) ? [Group("g", 1f, new StageTimeline(0, "idle"), new StageTimeline(2, "glow"))] : [], models: models,
                lights: on.Contains(1) ? [Lamp] : []) with { Territory = 997, Name = "Duty", Env = new StageEnv(U5e1Env, 160, [160]), Layers = layers };
            return new StageBuild(scene, null);
        }
    }

    /// <summary>The layer indices kept on for the zone, as saved; null when none are.</summary>
    private static List<int>? Kept(Configuration config, uint zone = 997) =>
        config.StageLayerSets.TryGetValue(zone, out var set) ? [.. set.Enabled.Select(pick => pick.Index)] : null;

    private static int Destroys(Fixture f) => f.Log.Count(line => line.StartsWith("destroy", StringComparison.Ordinal));

    static void LayerToggles()
    {
        var duty = new LayeredDuty();
        var asked = duty.Asked;
        var config = new Configuration();
        var saves = 0;
        Fixture Session()
        {
            var made = new Fixture(duty.Generate, []);
            made.Stage.LayerChoices = new StageLayerChoices(() => config.StageLayerSets, () => saves++);
            return made;
        }
        var f = Session();
        Assertions.Check(f.Stage.ShowTerritory(997) == null && Made(f, "model").SequenceEqual(["a", "b"]) && f.Lights.Lights.Count == 1 && f.Sky.State == StageSkyState.Shown,
            "layers: shown with the defaults, the lamp made, the sky shown");
        Assertions.Check(f.Stage.LayersOf(997, out _) is { } shown && shown.Select(layer => layer.On).SequenceEqual([true, true, false]), "layers: read as kept (the defaults)");
        f.Stage.PlayTimeline("g", 2);
        f.Log.Clear();

        // A layer on whose set leaves the lights as they were: built again, the lights and the sky kept, the state replayed.
        Assertions.Check(f.Stage.SetLayer(997, 2, true) == null && f.Stage.Scene!.Layers![2].On && Made(f, "model").Order().SequenceEqual(["a", "b", "c"])
                         && asked[^1] == "0,1,2", $"layers: on, the stage built again with it ({string.Join(", ", Made(f, "model"))})");
        Assertions.Check(!f.Log.Any(line => line.StartsWith("light", StringComparison.Ordinal)) && f.Lights.Lights.Count == 1 && f.Env.Loads == 1 && f.Env.Releases == 0
                         && f.Sky.State == StageSkyState.Shown, "layers: the lights and the sky kept through the rebuild");
        f.Frame(0.1);
        Assertions.Check(f.Log.Contains("play g 2"), "layers: the group's state played again");
        Assertions.Check(Kept(config)?.SequenceEqual([0, 1, 2]) == true && saves == 1, "layers: the set kept for the duty, saved");
        var set = config.StageLayerSets[997];
        Assertions.Check(set.LayerCount == 3 && set.Enabled.Select(pick => $"{pick.Index} {pick.File}:{pick.Name}").SequenceEqual(["0 bg:bg", "1 bg:lights", "2 bg:festival"]),
            "layers: each kept by index, file and name, with the layout's layer count");

        // No change: nothing made again.
        f.Log.Clear();
        Assertions.Check(f.Stage.SetLayer(997, 2, true) == null && Destroys(f) == 0 && Creates(f) == 0 && saves == 1, "layers: a layer set as it is makes nothing again");

        // A layer off that held the lamp: the lights follow the new set.
        Assertions.Check(f.Stage.SetLayer(997, 1, false) == null && f.Lights.Lights.Count == 0 && f.Stage.LightIds.Count == 0 && Kept(config)!.SequenceEqual([0, 2]),
            "layers: off with the lamp's layer, the lamp goes");
        f.Log.Clear();
        Assertions.Check(f.Stage.SetLayer(997, 0, false) == null && f.Game.Groups.Count == 0 && !f.Log.Any(line => line.StartsWith("play", StringComparison.Ordinal)),
            "layers: a group the scene no longer has isn't replayed");
        Assertions.Check(f.Stage.SetLayer(997, 9, true) != null && f.Stage.SetLayer(997, -1, true) != null && f.Stage.SetLayers(997, new HashSet<int> { 7 }) != null,
            "layers: a layer the stage hasn't refused");
        f.GPosing = false;
        Assertions.Check(f.Stage.SetLayer(997, 0, true) == WorldStage.NotGPosing && Kept(config)!.SequenceEqual([2]), "layers: refused outside GPose while shown, nothing kept");
        f.GPosing = true;

        // Hidden: a change is kept for the next show, which uses it.
        f.Stage.Hide();
        Assertions.Check(f.Stage.SetLayer(997, 1, true) == null && Kept(config)!.SequenceEqual([1, 2]) && f.Game.Models.Count == 0, "layers: hidden, kept for the next show");
        Assertions.Check(f.Stage.LayersOf(997, out _) is { } saved && saved.Select(layer => layer.On).SequenceEqual([false, true, true]), "layers: hidden, read as kept");
        f.Log.Clear();
        f.Stage.ShowTerritory(997);
        Assertions.Check(Made(f, "model").Order().SequenceEqual(["b", "c"]) && f.Lights.Lights.Count == 1, "layers: the next show uses the kept set");

        // Another session over the same settings: the same set.
        var g = Session();
        g.Stage.ShowTerritory(997);
        Assertions.Check(Made(g, "model").Order().SequenceEqual(["b", "c"]), "layers: kept in the settings, used by a new session");

        // Reset: the defaults back, nothing kept; back at the defaults by hand keeps nothing either; a reset at the defaults makes nothing again.
        var before = saves;
        Assertions.Check(g.Stage.ResetLayers(997) == null && Kept(config) == null && saves == before + 1 && asked[^1] == "defaults"
                         && g.Stage.Scene!.Layers!.Select(layer => layer.On).SequenceEqual([true, true, false]) && g.Lights.Lights.Count == 1, "layers: Reset to defaults");
        g.Log.Clear();
        Assertions.Check(g.Stage.ResetLayers(997) == null && saves == before + 1 && Destroys(g) == 0 && Creates(g) == 0, "layers: a reset at the defaults saves and makes nothing");
        g.Stage.SetLayer(997, 2, true);
        g.Stage.SetLayer(997, 2, false);
        Assertions.Check(Kept(config) == null, "layers: back at the defaults by hand, nothing kept");

        // A set whose build fails: said, nothing kept, the stage left as it was.
        duty.Broken = true;
        var scene = g.Stage.Scene;
        before = saves;
        Assertions.Check(g.Stage.SetLayer(997, 2, true) == "The duty's stage couldn't be built: test." && Kept(config) == null && saves == before
                         && ReferenceEquals(g.Stage.Scene, scene), "layers: a set that doesn't build isn't kept");
        duty.Broken = false;

        // Not persisted (the Bridge's): kept in the settings object, not saved.
        before = saves;
        Assertions.Check(g.Stage.SetLayer(997, 2, true, persist: false) == null && Kept(config)!.SequenceEqual([0, 1, 2]) && saves == before,
            "layers: the Bridge's change kept unsaved");
        var hold = new SettingsHold<Configuration>(config, () => { }, settings => JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(settings))!);
        hold.Take();
        g.Stage.SetLayer(997, 0, false, persist: false);
        hold.Release();
        Assertions.Check(Kept(config)!.SequenceEqual([0, 1, 2]), "layers: release_settings puts the kept set back");

        // A lights problem once the stage was built again: a warning and a problem line, not a refusal.
        g.Lights.Refuse = "The light list is full.";
        Assertions.Check(g.Stage.SetLayer(997, 1, false) == null && g.Stage.SetLayer(997, 1, true) == null && g.Lights.Lights.Count == 0
                         && g.Warnings.Any(line => line.Contains("The light list is full.", StringComparison.Ordinal)) && g.Stage.Problem != null,
            "layers: a lights problem after the rebuild is a warning");
        g.Lights.Refuse = null;

        // A hand-made stage has no layer switches; without a generator nothing can be set.
        Assertions.Check(g.Stage.SetLayer(1013, 0, true) == WorldStage.HandMade && g.Stage.LayersOf(1013, out var handMade) == null && handMade == WorldStage.HandMade
                         && g.Stage.ResetLayers(1013) == WorldStage.HandMade, "layers: a zone with a hand-made stage refused");
        Assertions.Check(new Fixture().Stage.SetLayer(997, 0, true) != null, "layers: without a generator, refused");
    }

    static void LayerChoicesChecked()
    {
        var duty = new LayeredDuty();
        var config = new Configuration();
        var saves = 0;
        Fixture Session()
        {
            var made = new Fixture(duty.Generate, []);
            made.Stage.LayerChoices = new StageLayerChoices(() => config.StageLayerSets, () => saves++);
            return made;
        }
        StageLayerSet Set(params (int Index, string File, string Name)[] picks) =>
            new() { LayerCount = 3, Enabled = [.. picks.Select(pick => new StageLayerPick { Index = pick.Index, File = pick.File, Name = pick.Name })] };

        // A set that fits the layout is used.
        config.StageLayerSets[997] = Set((0, "bg", "bg"), (2, "bg", "festival"));
        var f = Session();
        f.Stage.ShowTerritory(997);
        Assertions.Check(Made(f, "model").Order().SequenceEqual(["a", "c"]) && !f.Warnings.Any(line => line.Contains("another version", StringComparison.Ordinal)), "kept set: one that fits the layout is used");

        // Saved against another layout (a layer renamed, another file, another count): dropped with one warning, the defaults shown.
        foreach (var (what, stale) in new[]
                 {
                     ("a renamed layer", Set((0, "bg", "bg"), (2, "bg", "spring"))),
                     ("another file", Set((0, "vfx", "bg"))),
                     ("another layer count", Set((0, "bg", "bg"))),
                 })
        {
            if (what == "another layer count")
                stale.LayerCount = 4;
            config.StageLayerSets[997] = stale;
            saves = 0;
            var g = Session();
            g.Stage.ShowTerritory(997);
            g.Stage.Hide();
            g.Stage.ShowTerritory(997);
            Assertions.Check(Made(g, "model").SequenceEqual(["a", "b", "a", "b"]) && !config.StageLayerSets.ContainsKey(997) && saves == 1
                             && g.Warnings.Count(line => line.Contains("another version of its layout", StringComparison.Ordinal)) == 1,
                $"kept set: {what} dropped once, with a warning, the defaults shown ({string.Join(", ", Made(g, "model"))})");
        }

        // The bare-index format of an earlier build: not read, so the defaults.
        var old = JsonSerializer.Deserialize<Configuration>("""{ "StageLayers": { "997": [0, 2] } }""")!;
        Assertions.Check(old.StageLayerSets.Count == 0, "kept set: the earlier bare-index format is dropped");

        // Put back by release_settings while shown with another set: built again to the set put back.
        config.StageLayerSets.Clear();
        var h = Session();
        h.Stage.ShowTerritory(997);
        var hold = new SettingsHold<Configuration>(config, () => { }, settings => JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(settings))!);
        hold.Take();
        h.Stage.SetLayer(997, 2, true, persist: false);
        Assertions.Check(Made(h, "model").Contains("c"), "release: the test's layer on");
        hold.Release();
        h.Log.Clear();
        Assertions.Check(h.Stage.ResyncLayers() == null && h.Stage.Scene!.Layers!.Select(layer => layer.On).SequenceEqual([true, true, false]) && Destroys(h) > 0
                         && !h.Game.Models.Values.Any(model => model.Path.EndsWith("c.mdl", StringComparison.Ordinal)), "release: the shown stage built again to the set put back");
        h.Log.Clear();
        Assertions.Check(h.Stage.ResyncLayers() == null && Destroys(h) == 0, "release: nothing made again when it already matches");

        // A switch after a release starts from the kept set, not the shown scene's.
        hold.Take();
        h.Stage.SetLayer(997, 2, true, persist: false);
        hold.Release();
        Assertions.Check(h.Stage.SetLayer(997, 1, false) == null && config.StageLayerSets[997].Enabled.Select(pick => pick.Index).SequenceEqual([0])
                         && !h.Game.Models.Values.Any(model => model.Path.EndsWith("c.mdl", StringComparison.Ordinal)), "release: a switch starts from the kept set");
    }

    static void LayerNames()
    {
        StageLayer Layer(string file, string name) => new(file, name, 0, 1, 1, 0, 0, true, true);
        StageLayer[] layers = [Layer("bg", "a"), Layer("vfx", "a"), Layer("bg", "B")];
        Assertions.Check(WorldStage.FindLayer(layers, "b", out _) == 2 && WorldStage.FindLayer(layers, "vfx:A", out _) == 1 && WorldStage.FindLayer(layers, "bg:a", out _) == 0,
            "layer names: a name only one layer has, or file:name, case ignored");
        Assertions.Check(WorldStage.FindLayer(layers, "a", out var why) == -1 && why is { } ambiguous && ambiguous.Contains("bg:a (0)", StringComparison.Ordinal)
                         && ambiguous.Contains("vfx:a (1)", StringComparison.Ordinal), $"layer names: a name two layers have refused, both listed ({why})");
        Assertions.Check(WorldStage.FindLayer(layers, "x", out var none) == -1 && none!.Contains("no layer x", StringComparison.Ordinal)
                         && WorldStage.FindLayer(layers, "lgb:a", out _) == -1, "layer names: an unknown name or file refused");
    }

    static void PendingShow()
    {
        var duty = new LayeredDuty();
        Fixture Waiting()
        {
            var made = new Fixture(duty.Generate, []);
            duty.Reading = true;
            duty.Failed = null;
            Assertions.Check(made.Stage.Request("tt997") == WorldStage.Scanning && made.Stage.PendingShow == "tt997" && !made.Stage.On, "pending: kept while the duty's files are read");
            return made;
        }

        // Shown on the tick once ready, without any window drawn.
        var f = Waiting();
        f.Frame();
        Assertions.Check(f.Stage.PendingShow == "tt997" && !f.Stage.On, "pending: still waiting on the tick while read");
        duty.Reading = false;
        f.Frame();
        Assertions.Check(f.Stage is { On: true, PendingShow: null, PendingProblem: null, Scene.Id: "tt997" }, "pending: shown on the tick once ready");

        // A read that fails: the wait ends with why.
        var g = Waiting();
        duty.Reading = false;
        duty.Failed = "The duty's layout couldn't be read: no level file.";
        g.Frame();
        Assertions.Check(g.Stage is { On: false, PendingShow: null } && g.Stage.PendingProblem == duty.Failed, "pending: a failed read ends it with why");
        duty.Failed = null;

        // Each way the wish goes: the wait is dropped and nothing is shown once the files are read.
        void Dropped(string what, Action<Fixture> end)
        {
            var made = Waiting();
            end(made);
            var dropped = made.Stage.PendingShow == null;
            duty.Reading = false;
            made.GPosing = true;
            made.Frame();
            made.Frame();
            Assertions.Check(dropped && made.Stage.Scene?.Id != "tt997", $"pending: dropped on {what}, never shown after");
        }
        Dropped("the untick (Hide)", made => made.Stage.Hide());
        Dropped("Bridge stage_off (Hide)", made => made.Stage.Hide());
        Dropped("GPose end (the tick)", made =>
        {
            made.GPosing = false;
            made.Frame();
        });
        Dropped("GPose end (the world's exit)", made => made.Stage.Exit(WorldExit.GPoseEnded, "GPose ended"));
        Dropped("a zone change (the tick)", made =>
        {
            made.Layout.Territory = 980;
            made.Frame();
            made.Layout.Territory = Zone;
        });
        Dropped("a zone change (the world's exit)", made => made.Stage.Exit(WorldExit.ZoneChanged, "the zone changed"));
        Dropped("the void's off with the void off (Reset all, the checkbox)", made => made.Void.Restore("checkbox"));
        Dropped("the void's off with the void on", made =>
        {
            made.Void.Enable();
            made.Void.Restore("checkbox");
        });
        Dropped("another request that shows at once", made => made.Stage.Request("u5e1"));

        // Picking the stage already shown drops a wait for another.
        var h = new Fixture(duty.Generate, []);
        h.Stage.Request("u5e1");
        duty.Reading = true;
        Assertions.Check(h.Stage.Request("tt997") == WorldStage.Scanning && h.Stage.PendingShow == "tt997" && h.Stage.Scene?.Id == "u5e1", "pending: waits while another stage is shown");
        Assertions.Check(h.Stage.Request("u5e1") == null && h.Stage.PendingShow == null, "pending: picking the stage shown drops it");
        duty.Reading = false;
        h.Frame();
        Assertions.Check(h.Stage.Scene?.Id == "u5e1", "pending: the stage shown stays");

        // Waiting while another is shown, then ready: that one replaces it.
        duty.Reading = true;
        h.Stage.Request("tt997");
        duty.Reading = false;
        h.Frame();
        Assertions.Check(h.Stage is { Scene.Id: "tt997", PendingShow: null }, "pending: once ready it replaces the stage shown");
    }

    static void SkyLikelyWeather()
    {
        // The file has sections for 160 and 2, in that order.
        Fixture Shown(StageEnv env, bool loadsAtOnce = true)
        {
            var f = new Fixture(Synthetic(models: [Model("m", 1f)]) with { Env = env });
            f.Env.LoadsAtOnce = loadsAtOnce;
            f.Stage.Show("big");
            return f;
        }
        Assertions.Check(Shown(new StageEnv(U5e1Env, 5, [5, 2, 160])).Sky is { State: StageSkyState.Shown, Weather: 2 }, "sky likely: the zone's most likely weather the file has");
        Assertions.Check(Shown(new StageEnv(U5e1Env, 5, [5])).Sky is { State: StageSkyState.Shown, Weather: 160 }, "sky likely: none the file has, the file's first");
        Assertions.Check(Shown(new StageEnv(U5e1Env, 0, [])).Sky is { State: StageSkyState.Shown, Weather: 160 }, "sky likely: no WeatherRate row, the file's first");
        Assertions.Check(Shown(new StageEnv(U5e1Env, 2)).Sky is { State: StageSkyState.Shown, Weather: 2 }, "sky likely: a curated file's weather as it says");
        var g = Shown(new StageEnv(U5e1Env, 160, [160]), loadsAtOnce: false);
        g.Stage.SetSkyWeather(2);
        g.Env.FinishLoads();
        g.Frame();
        Assertions.Check(g.Sky is { State: StageSkyState.Shown, Weather: 2 }, "sky likely: a weather asked for while the file loads wins");
        var refused = false;
        try
        {
            StageCatalog.Checked(Synthetic() with { Env = new StageEnv(U5e1Env, 0) }, lenient: true);
        }
        catch (InvalidDataException)
        {
            refused = true;
        }
        Assertions.Check(refused, "sky likely: weather 0 without the zone's list is refused");
    }

    static void WorldCapReported()
    {
        var f = new Fixture(Synthetic(models: [Model("m", 1f)]));
        f.Stage.Show("big");
        f.Game.WorldCapped = true;
        f.Frame();
        f.Frame();
        Assertions.Check(f.Stage.Problem?.Contains(WorldStage.WorldCapped, StringComparison.Ordinal) == true && f.Stage.Failures == 1, $"world cap: reported once ({f.Stage.Problem})");
        f.Stage.Hide();
        Assertions.Check(f.Game.Models.Count == 0, "world cap: its pieces still destroyed on teardown");
    }

    private const uint Zone = 979;
    private const nint ZoneHouse = 0x100, ZoneTree = 0x200;
    private static readonly Vector3 Actor = new(10f, 5f, -3f);

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;

    /// <summary>The layout the void reads: the zone's instances and the stage groups' children, which land in it too. Writes go to the shared log.</summary>
    internal sealed class FakeVoidGame(List<string> log) : IVoidGame
    {
        public readonly Dictionary<nint, (ulong Key, bool Active)> Instances = [];
        public uint Territory { get; set; } = Zone;
        public string? PlateProblem => null;
        public bool PlatesReady => false;
        public string? GrassProblem => null;
        public bool GrassReady => false;

        public void Prepare()
        {
        }

        public IReadOnlyList<VoidInstance> ReadInstances() => [.. Instances.Select(pair => new VoidInstance(pair.Key, VoidKind.BgPart, pair.Value.Key, pair.Value.Active, 0))];

        public VoidLayer? LayerOf(VoidInstance instance) => null;

        public IReadOnlyList<VoidLayer> ReadLayers() => [];

        public void SetLayerFlags(nint address, byte flags) => throw new InvalidOperationException($"layer 0x{address:X} isn't in the layout");

        public IReadOnlyList<VoidPlate> ReadGrass() => [];

        public void SetActive(nint address, bool active)
        {
            log.Add($"void set 0x{address:X} {active}");
            Instances[address] = Instances[address] with { Active = active };
        }

        public IReadOnlyList<VoidPlate> ReadPlates() => [];

        public bool SinkPlate(VoidPlate plate) => false;

        public bool RaisePlate(VoidPlate plate) => false;
    }

    internal sealed class FakeGroup(string path, StageTransform transform)
    {
        public readonly string Path = path;
        public readonly StageTransform Transform = transform;
        public readonly List<nint> Children = [];
        // Its Layout field still the global layout (a root group made natively is in no layout map, only its children are).
        public bool InGlobalLayout = true;
        // Its file and timelines loaded; its file alone (null: as Loaded), as a group without timelines would be.
        public bool Loaded;
        public bool? FileLoaded;
    }

    /// <summary>The stage's game: groups with children (in the layout too), models with a load state, VFX; every call in the shared log.</summary>
    internal sealed class FakeStageGame(List<string> log, FakeVoidGame layout) : IStageGame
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

        public bool GroupFileLoaded(nint group) => Groups[group].FileLoaded ?? Groups[group].Loaded;

        /// <summary>How many group walks ran (<see cref="AddInstances"/> calls).</summary>
        public int Walks;

        public bool PlayTimeline(nint group, uint slot)
        {
            log.Add($"play {Key(Groups[group].Path)} {slot}");
            return true;
        }

        public void StopTimeline(nint group, uint slot) => log.Add($"stop {Key(Groups[group].Path)} {slot}");

        public void AddInstances(nint group, ISet<nint> into)
        {
            Walks++;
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

        /// <summary>How many times the world was read: once at the first model or VFX check after each <see cref="RereadWorld"/>, as the game's.</summary>
        public int WorldReads;
        private bool worldRead;

        public void RereadWorld() => worldRead = false;

        /// <summary>As the game's when its read stops at the cap (the alive checks here don't use the world, so nothing else changes).</summary>
        public bool WorldCapped { get; set; }

        private void ReadWorld()
        {
            if (!worldRead)
                WorldReads++;
            worldRead = true;
        }

        public bool ModelAlive(nint model)
        {
            ReadWorld();
            return Models.ContainsKey(model);
        }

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

        public bool VfxAlive(nint vfx)
        {
            ReadWorld();
            return Vfx.ContainsKey(vfx);
        }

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

    internal sealed class FakeLights(List<string> log) : IStageLights
    {
        public readonly Dictionary<int, (LightValues Values, string Label)> Lights = [];
        private int next;

        // Set: every add refused with it.
        public string? Refuse;

        public (int? Id, string? Problem) Add(LightValues values, string label)
        {
            if (Refuse != null)
                return (null, Refuse);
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
    internal sealed class FakeTime(List<string> log) : IStageTime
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

    /// <summary>
    /// The duty sky's game: a file that loads at once (or once told), with sections for <see cref="Ids"/> (160 gives sky 345, any other 26);
    /// loads and releases in the sky's own log, each release with the plan's sky and the active flag as they are then. A section written after
    /// its file was released is flagged, never written.
    /// </summary>
    internal sealed class FakeEnv(List<string> log) : IStageEnv
    {
        public readonly HashSet<nint> Held = [];
        public readonly Dictionary<nint, bool> LoadDone = [];
        public readonly Dictionary<nint, uint> Skies = [];
        public byte[] Ids = [160, 2];
        public bool LoadsAtOnce = true;
        public bool Throw;
        public bool AppliedAfterRelease;
        public int Loads, Releases, Prepared;
        public Func<string>? AtRelease;
        private nint next = 0x90000;

        public bool Ready { get; set; } = true;
        public string? Problem { get; set; }

        public void Prepare() => Prepared++;

        public nint Load(string path)
        {
            Loads++;
            log.Add($"env load {path}");
            var handle = next += 0x10000;
            Held.Add(handle);
            LoadDone[handle] = LoadsAtOnce;
            return handle;
        }

        public void FinishLoads()
        {
            foreach (var handle in Held)
                LoadDone[handle] = true;
        }

        public bool Loaded(nint handle) => Held.Contains(handle) && LoadDone[handle];

        public byte[] Weathers(nint handle) => Loaded(handle) ? Ids : [];

        public nint Section(nint handle, byte weather)
        {
            if (!Loaded(handle) || System.Array.IndexOf(Ids, weather) is not (>= 0 and var index))
                return 0;
            var section = handle + 0x100 + index * 0x3C8;
            Skies[section] = weather == 160 ? 345u : 26u;
            return section;
        }

        public unsafe void Apply(nint section, nint dest)
        {
            if (!Held.Any(handle => section > handle && section < handle + 0x10000))
            {
                AppliedAfterRelease = true;
                return;
            }
            if (Throw)
                throw new InvalidOperationException("the section's timeline is gone");
            var state = (EnvLayout*)dest;
            state->SkyId = Skies[section];
            state->Lighting.SunLightColor = new Vector3(0.5f);
        }

        public void Release(nint handle)
        {
            Releases++;
            log.Add($"env release {AtRelease?.Invoke()}");
            Held.Remove(handle);
        }
    }

    internal sealed class Fixture
    {
        public readonly List<string> Log = [];
        public readonly List<string> Warnings = [];
        // The sky's loads and releases and the plan's sky switches, apart from the stage's log.
        public readonly List<string> SkyLog = [];
        public readonly FakeVoidGame Layout;
        public readonly FakeStageGame Game;
        public readonly FakeLights Lights;
        public readonly FakeTime Time;
        public readonly FakeEnv Env;
        public readonly StageSky Sky;
        public readonly WorldVoid Void;
        public readonly WorldStage Stage;
        // The world plan the hooks would follow, the baseline the state copy detour feeds, and the environment state it writes into.
        public WorldPlan Plan = WorldPlan.None;
        public readonly WorldBaseline Baseline = new(new EnvironmentRecordScenarios.FakeGame([]), () => { }, () => true);
        public readonly nint State = NewState();
        public bool GPosing = true;
        public Vector3? Target = Actor;

        /// <summary>Over the embedded stages, or <paramref name="scenes"/> instead.</summary>
        public Fixture(params StageScene[] scenes)
            : this(null, scenes)
        {
        }

        /// <summary>With the generated scenes by zone (<see cref="WorldStage.ShowTerritory"/>).</summary>
        public Fixture(Func<uint, IReadOnlySet<int>?, StageBuild>? generated, StageScene[] scenes)
        {
            Layout = new FakeVoidGame(Log);
            Layout.Instances[ZoneHouse] = (1, true);
            Layout.Instances[ZoneTree] = (2, true);
            Game = new FakeStageGame(Log, Layout);
            Lights = new FakeLights(Log);
            Time = new FakeTime(Log);
            Env = new FakeEnv(SkyLog);
            Sky = new StageSky(Env, () => Plan, next =>
            {
                SkyLog.Add($"plan sky {next.DutySky}");
                Plan = next;
            }, Warnings.Add);
            Env.AtRelease = () => $"plan {Plan.DutySky} active {Sky.Active}";
            Void = new WorldVoid(Layout, () => GPosing, Warnings.Add);
            Stage = new WorldStage(Game, Sky, scenes.Length == 0 ? StageCatalog.Load() : new StageCatalog(scenes), Void, Lights, Time, () => Layout.Territory,
                () => GPosing, () => Target, Warnings.Add, generated);
        }

        public StageScene Scene => Stage.Catalog.Find("u5e1")!;

        /// <summary>The environment state as the state copy detour leaves it.</summary>
        public unsafe ref EnvLayout EnvState => ref *(EnvLayout*)State;

        /// <summary>One state copy into <paramref name="dest"/> (default the environment state), as the detour runs it with <paramref name="plan"/> (default the plan now).</summary>
        public (bool Sky, WorldParts Written) Copy(WorldPlan? plan = null, nint? dest = null) =>
            EnvSections.Frame(dest ?? State, State, plan ?? Plan, ref EnvState, Baseline, Sky);

        private static unsafe nint NewState() => (nint)NativeMemory.AllocZeroed(0x2F8);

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
        // The groups still load, so the stage keeps walking them (WalkStops: once all have loaded and nothing new comes, it stops).
        var f = new Fixture();
        f.Game.GroupsLoaded = false;
        f.Stage.Show("u5e1");
        var children = f.Game.Groups.Values.SelectMany(group => group.Children).ToList();
        Assertions.Check(children.Count == 8 && f.Stage.Owned.Count == 8 && f.Void.ExcludedCount == 8, "void: the groups' children are owned and excluded");
        f.Frame();
        Assertions.Check(!f.Active(ZoneHouse) && !f.Active(ZoneTree), "void: the zone hidden");
        Assertions.Check(children.All(f.Active), $"void: the stage's instances stay on ({string.Join(", ", f.Log.Where(line => line.StartsWith("void", StringComparison.Ordinal)))})");

        // A child arriving as its group loads: owned by the stage's tick before the void's sweep.
        Assertions.Check(f.Stage.Walking, "void: the groups still load, so they are still walked");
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
        Assertions.Check(f.Stage.Problem is { } problem && problem.Contains("didn't load", StringComparison.Ordinal) && !f.Stage.FloorPending
                         && f.Stage.Models[0] is { Placed: false, Late: true }, $"a model and floor that never load: reported with a problem ({f.Stage.Problem})");
        Assertions.Check(f.Stage.On, "still shown with what did load");
        var failures = f.Stage.Failures;
        f.Frame(WorldStage.LoadSeconds);
        Assertions.Check(f.Stage.Failures == failures, "late: each reported once");

        // Loading after its time, the model still gets its placement write; the group's loading walks the groups again.
        f.Game.SetLoadState(WorldStage.ModelLoaded);
        f.Log.Clear();
        f.Frame();
        Assertions.Check(f.Log.Any(line => line.StartsWith("place model", StringComparison.Ordinal)) && f.Stage.Models[0].Placed, "late: a model loading after its 15 s is placed then");
        var g = new Fixture(Synthetic(groups: [Group("slow", 1f)]));
        g.Game.GroupsLoaded = false;
        g.Stage.Show("big");
        g.Frame(WorldStage.LoadSeconds);
        g.Frame(WorldStage.WalkSettleSeconds);
        g.Frame(WorldStage.WalkSettleSeconds);
        Assertions.Check(!g.Stage.Walking && g.Stage.Problem?.Contains("The group slow didn't load.", StringComparison.Ordinal) == true,
            $"late: a group not loaded after 15 s is reported, the walk settles ({g.Stage.Problem})");
        g.Game.Group("slow").Loaded = true;
        var walks = g.Game.Walks;
        g.Frame();
        Assertions.Check(g.Stage.Walking && g.Game.Walks > walks, "late: its loading later walks the groups again");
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
        // The radius, the ground and the animated states the same: nothing is made or played for a stage on its way out.
        Assertions.Check(f.Stage.SetRadius(1000f) == WorldStage.NotGPosing && f.Stage.Radius == WorldStage.DefaultRadius
                         && f.Stage.SetGround(false) == WorldStage.NotGPosing && f.Stage.Ground && f.Stage.PlayTimeline("gmc01", 0) == WorldStage.NotGPosing
                         && f.Log.Count == 0, "radius, ground and timelines outside GPose: refused, nothing touched");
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

    private const string U5e1Env = "bgcommon/env/global/ex4_genv/genv_uvs_u5/genv_u5_evt/genv_u5e1.envb";

    static void SkyParsed()
    {
        var scene = StageCatalog.Load().Find("u5e1");
        Assertions.Check(scene?.Env is { Path: U5e1Env, Weather: 160 }, "sky data: u5e1's envb and weather 160");
        const string Head = """{ "version": 1, "id": "x", "name": "X", "territory": 1, "start": [0, 0, 0], "minute": 0 """;
        void Refused(string env, string what)
        {
            try
            {
                StageCatalog.Parse(Head + $", \"env\": {env} }}");
                Assertions.Fail($"sky parse: {what} is refused");
            }
            catch (InvalidDataException)
            {
                Assertions.Check(true, $"sky parse: {what} is refused");
            }
        }
        Refused("""{ "path": "bgcommon/env/x.sgb", "weather": 1 }""", "a path that isn't an .envb");
        Refused("""{ "path": "chara/x.envb", "weather": 1 }""", "a path outside bg/ and bgcommon/");
        Refused("""{ "path": "bg/../chara/x.envb", "weather": 1 }""", "a path that climbs out");
        Refused("""{ "path": "bg/x.envb", "weather": 0 }""", "weather 0");
        Refused("""{ "path": "bg/x.envb", "weather": 256 }""", "weather 256");
        Refused("""{ "path": "bg/x.envb", "weather": 1.5 }""", "a weather that isn't whole");
        Refused("""{ "path": "bg/x.envb" }""", "no weather");
        Refused("""{ "weather": 1 }""", "no path");
        Refused("\"bg/x.envb\"", "an env that isn't an object");
        var fine = StageCatalog.Parse(Head + """, "env": { "path": "bg/ffxiv/x.envb", "weather": 255 } }""");
        Assertions.Check(fine.Env is { Path: "bg/ffxiv/x.envb", Weather: 255 }, "sky parse: a bg/ envb with weather 255 is fine");
        Assertions.Check(StageCatalog.Parse(Head + "}").Env == null, "sky parse: a stage without env has no sky");
        Assertions.Check((WorldPlan.None with { DutySky = true }) is { NeedsCopy: true, NeedsUpdate: false, NeedsWater: false }, "plan: the duty sky needs the copy only");
    }

    static void SkyShownWithStage()
    {
        var f = new Fixture();
        Assertions.Check(f.Stage.Show("u5e1") == null && f.Stage.DutySky, "sky: the stage shown, the switch on by default");
        Assertions.Check(f.Sky is { State: StageSkyState.Shown, Active: true, Weather: 160 } && f.Env.Loads == 1 && f.SkyLog[0] == $"env load {U5e1Env}"
                         && f.Sky.Weathers.SequenceEqual(new byte[] { 160, 2 }), "sky: the file loaded once, weather 160's section found, the file's weathers read");
        Assertions.Check(f.Plan.DutySky && f.Plan.NeedsCopy, "sky: the plan holds it, so the state copy hook goes on");
        Assertions.Check(f.Copy() == (true, WorldParts.None) && f.EnvState.SkyId == 345 && f.Sky.FramesApplied == 1, "sky: a frame writes the duty's sky 345");
        f.Frame();
        Assertions.Check(f.Env.Loads == 1 && f.Sky.State == StageSkyState.Shown, "sky: the tick loads nothing more");
        Assertions.Check(f.Stage.SetSkyWeather(2) == null && f.Sky.Weather == 2 && f.Copy().Sky && f.EnvState.SkyId == 26, "sky weather: another of the file's weathers");
        Assertions.Check(f.Stage.SetSkyWeather(7) is { } refused && refused.Contains('7') && f.Sky.Weather == 2 && f.Copy().Sky && f.EnvState.SkyId == 26,
            "sky weather: one the file lacks is refused, the shown one stays");
        Assertions.Check(f.Env.Loads == 1 && f.Env.Releases == 0, "sky weather: the file is kept");
    }

    static void SkySwitch()
    {
        var f = new Fixture();
        f.Stage.Show("u5e1");
        var held = f.Plan;
        Assertions.Check(f.Stage.SetDutySky(false) == null && !f.Stage.DutySky && f.Stage.On, "sky off: done, the stage stays");
        Assertions.Check(f.SkyLog.Contains("env release plan False active False") && f.Env.Releases == 1 && !f.Plan.DutySky && f.Sky.State == StageSkyState.Off,
            $"sky off: the flag and the plan's sky cleared before the release ({string.Join("; ", f.SkyLog)})");
        Assertions.Check(f.Copy(held) == (false, WorldParts.None) && !f.Env.AppliedAfterRelease && f.Sky.FramesApplied == 0,
            "sky off: a frame with the plan as it was writes nothing");
        Assertions.Check(f.Stage.SetDutySky(true) == null && f.Env.Loads == 2 && f.Sky is { State: StageSkyState.Shown, Weather: 160 } && f.Plan.DutySky,
            "sky on again: loaded again at the default weather");

        // Off before the show: nothing loaded until it is switched on.
        var g = new Fixture();
        g.Stage.SetDutySky(false);
        g.Stage.Show("u5e1");
        Assertions.Check(g.Env.Loads == 0 && g.Sky.State == StageSkyState.Off && !g.Plan.DutySky, "sky off before the show: nothing loaded");
        Assertions.Check(g.Stage.SetDutySky(true) == null && g.Env.Loads == 1 && g.Sky.Active, "sky on while shown: loaded now");
        Assertions.Check(new Fixture().Stage.SetSkyWeather(2) != null, "sky weather: refused with no stage shown");
    }

    static void SkyGoesOnEveryRemoval()
    {
        void Removed(string what, Action<Fixture> remove)
        {
            var f = new Fixture();
            f.Stage.Show("u5e1");
            var held = f.Plan;
            remove(f);
            Assertions.Check(!f.Stage.On && f.Env.Releases == 1 && f.Env.Held.Count == 0 && f.Sky is { State: StageSkyState.Off, Active: false } && !f.Plan.DutySky,
                $"{what}: the sky's file released once, the plan's sky off");
            Assertions.Check(f.SkyLog.Count(line => line.StartsWith("env release", StringComparison.Ordinal)) == 1
                             && f.SkyLog.Contains("env release plan False active False"), $"{what}: the flag and the plan's sky cleared first ({string.Join("; ", f.SkyLog)})");
            Assertions.Check(f.Copy(held) == (false, WorldParts.None) && !f.Env.AppliedAfterRelease, $"{what}: nothing written after the release");
        }
        Removed("checkbox", f => f.Stage.Hide());
        Removed("void off", f => f.Void.Restore("checkbox"));
        Removed("GPose end (the tick)", f =>
        {
            f.GPosing = false;
            f.Frame(0.01);
        });
        Removed("GPose end (the exit)", f => f.Stage.Exit(WorldExit.GPoseEnded, "GPose ended"));
        // A zone change and logout: the file's reference is ours, not the layout's, so it is released all the same.
        Removed("zone change (the tick)", f =>
        {
            f.Layout.Territory = 132;
            f.Frame(0.01);
        });
        Removed("zone change (the exit)", f =>
        {
            f.Layout.Territory = 132;
            f.Stage.Exit(WorldExit.ZoneChanged, "zone");
        });
        Removed("logout", f => f.Void.Exit(WorldExit.Logout, "logout"));
        Removed("unload", f => f.Stage.Exit(WorldExit.Unload, "unload"));
        // Reset all: the baseline lets the hooks go (the plan none) before the void's off removes the stage.
        Removed("Reset all", f =>
        {
            f.Plan = WorldPlan.None;
            f.Void.Restore("Reset all");
        });
    }

    static void SkyKeptOnMove()
    {
        var f = new Fixture();
        f.Stage.Show("u5e1");
        var section = f.Sky.Section;
        f.Target = Actor + new Vector3(3f, 0f, 1f);
        Assertions.Check(f.Stage.Move() == null && f.Env.Loads == 1 && f.Env.Releases == 0 && f.Sky is { State: StageSkyState.Shown, Active: true }
                         && f.Sky.Section == section && f.Plan.DutySky, "move: the sky kept, not loaded again");
    }

    static void SkyScanFailure()
    {
        var f = new Fixture();
        f.Env.Ready = false;
        f.Env.Problem = "A duty sky function wasn't found once: Environment section lookup.";
        Assertions.Check(f.Stage.Refusal == null && f.Stage.Show("u5e1") == null && f.Stage.On && f.Game.Groups.Count == 4 && f.Lights.Lights.Count == 2,
            "a failed sky scan: the stage still shows");
        Assertions.Check(f.Sky.State == StageSkyState.Failed && f.Sky.Problem is { } why && why.Contains(StageSky.Unavailable, StringComparison.Ordinal)
                         && why.Contains("section lookup", StringComparison.Ordinal) && f.Env.Loads == 0 && !f.Plan.DutySky,
            $"a failed sky scan: the sky alone fails, with the reason ({f.Sky.Problem})");
        f.Frame();
        Assertions.Check(f.Env.Loads == 0 && f.Sky.State == StageSkyState.Failed, "a failed sky scan: no later tick loads it");
        f.Stage.Hide();
        Assertions.Check(f.Sky is { State: StageSkyState.Off, Problem: null } && f.Env.Releases == 0, "a failed sky scan: the removal clears it");
    }

    static void SkyWaitsAndGivesUp()
    {
        // The scans still run: the sky waits, then loads on the tick once they are done.
        var f = new Fixture();
        f.Env.Ready = false;
        f.Stage.Prepare();
        f.Stage.Show("u5e1");
        Assertions.Check(f.Env.Prepared > 0 && f.Sky.State == StageSkyState.Waiting && f.Env.Loads == 0 && !f.Plan.DutySky, "sky scans running: it waits");
        f.Env.Ready = true;
        f.Frame(0.1);
        Assertions.Check(f.Sky.State == StageSkyState.Shown && f.Env.Loads == 1 && f.Plan.DutySky, "sky scans done: loaded and shown on the tick");

        // A file still loading: shown once loaded, at the weather picked meanwhile.
        var g = new Fixture();
        g.Env.LoadsAtOnce = false;
        g.Stage.Show("u5e1");
        Assertions.Check(g.Sky.State == StageSkyState.Loading && !g.Sky.Active && !g.Copy().Sky, "sky loading: nothing written yet");
        Assertions.Check(g.Stage.SetSkyWeather(2) == null, "sky loading: a weather picked meanwhile");
        g.Frame(WorldStage.LoadSeconds / 3);
        g.Env.FinishLoads();
        g.Frame(0.1);
        Assertions.Check(g.Sky is { State: StageSkyState.Shown, Weather: 2 } && g.Copy().Sky && g.EnvState.SkyId == 26, "sky loading: shown once loaded, at that weather");

        // A file that never loads: given up on, released, the stage stays.
        var h = new Fixture();
        h.Env.LoadsAtOnce = false;
        h.Stage.Show("u5e1");
        for (var tick = 0; tick < 4; tick++)
            h.Frame(WorldStage.LoadSeconds / 3);
        Assertions.Check(h.Sky.State == StageSkyState.Failed && h.Sky.Problem is { } why && why.Contains("didn't load", StringComparison.Ordinal)
                         && h.Env.Releases == 1 && h.Stage.On, $"sky never loads: given up on and released, the stage stays ({h.Sky.Problem})");

        // A file without the default weather: failed and released.
        var i = new Fixture();
        i.Env.Ids = [2];
        i.Stage.Show("u5e1");
        Assertions.Check(i.Sky.State == StageSkyState.Failed && i.Sky.Problem!.Contains("160", StringComparison.Ordinal) && i.Env.Releases == 1 && !i.Plan.DutySky,
            "sky without its weather: failed and released");
    }

    static void SkyBeforeSections()
    {
        var f = new Fixture();
        f.Stage.Show("u5e1");
        // The sky section overridden by the user (sky 7), the lighting left to the duty.
        Assertions.Check(f.Baseline.Touch(WorldParts.Sky), "order: the sky section touched");
        var values = default(EnvLayout);
        values.SkyId = 7;
        f.Plan = f.Plan with { Sections = WorldParts.Sky, Values = values };
        Assertions.Check(f.Copy() == (true, WorldParts.Sky), "order: the duty sky, then the plan's sky section");
        Assertions.Check(f.EnvState.SkyId == 7 && f.EnvState.Lighting.SunLightColor == new Vector3(0.5f), "order: the user's sky on top, the duty's sun under it");
        Assertions.Check(f.Baseline.Sections.SkyId == 345, "order: the baseline keeps the duty's sky, what a release writes back");

        // Another destination, or the plan without the sky: the duty's sky isn't written.
        f.EnvState.SkyId = 1;
        Assertions.Check(f.Copy(dest: f.State + 0x1000) == (false, WorldParts.None) && f.EnvState.SkyId == 1, "order: a copy elsewhere is left alone");
        Assertions.Check(f.Copy(f.Plan with { DutySky = false, Sections = WorldParts.None }) == (false, WorldParts.None) && f.EnvState.SkyId == 1,
            "order: a plan without the duty sky writes none");
    }

    static void SkyFaultInDetour()
    {
        var f = new Fixture();
        f.Stage.Show("u5e1");
        f.Env.Throw = true;
        var values = default(EnvLayout);
        values.SkyId = 7;
        f.Baseline.Touch(WorldParts.Sky);
        f.Plan = f.Plan with { Sections = WorldParts.Sky, Values = values };
        Assertions.Check(f.Copy() == (false, WorldParts.Sky) && f.EnvState.SkyId == 7, "a throw: the sky not written, the sections still are");
        Assertions.Check(!f.Sky.Active && f.Plan.DutySky && f.Env.Releases == 0, "a throw: the sky inactive at once, the hooks left to the tick");
        f.Env.Throw = false;
        Assertions.Check(!f.Copy().Sky, "a throw: no later frame writes it");
        f.Frame(0.01);
        Assertions.Check(f.Sky.State == StageSkyState.Failed && f.Sky.Problem is { } why && why.Contains("turned off", StringComparison.Ordinal)
                         && f.Env.Releases == 1 && !f.Plan.DutySky && f.Stage.On, $"a throw: the tick fails the sky alone and releases it ({f.Sky.Problem})");
    }

    // Synthetic stages around the origin: pieces placed along X (and Z) at the distances the queue and the radius go by.
    private static StagePiece Model(string key, float x, float z = 0f) =>
        new(key, $"bg/test/{key}.mdl", new StageTransform(new Vector3(x, 0f, z), Quaternion.Identity, Vector3.One));

    private static StagePiece Group(string key, float x, params StageTimeline[] timelines) =>
        new(key, $"bg/test/{key}.sgb", new StageTransform(new Vector3(x, 0f, 0f), Quaternion.Identity, Vector3.One), timelines.Length == 0 ? null : timelines);

    private static StagePiece Plate(string key, float x, float z) =>
        new(key, $"bg/test/bgplate/{key}.mdl", new StageTransform(new Vector3(x, 3f, z), Quaternion.Identity, Vector3.One));

    private static StageScene Synthetic(string id = "big", StagePiece[]? groups = null, StagePiece[]? models = null, StagePiece[]? plates = null,
        StageLight[]? lights = null, int? minute = null, StageFloor? floor = null) =>
        new(id, "Synthetic", Zone, Vector3.Zero, minute, groups ?? [], models ?? [], [], plates ?? [], floor, lights ?? []);

    private static List<string> Made(Fixture f, string kind) =>
        [.. f.Log.Where(line => line.StartsWith($"create {kind} ", StringComparison.Ordinal)).Select(line => line[$"create {kind} ".Length..])];

    private static int Creates(Fixture f) => f.Log.Count(line => line.StartsWith("create", StringComparison.Ordinal));

    static void NewFormatParsed()
    {
        const string Head = """{ "version": 1, "id": "x", "name": "X", "territory": 1, "start": [0, 0, 0] """;
        const string Place = """ "position": [0, 0, 0], "rotation": [0, 0, 0, 1], "scale": [1, 1, 1] """;
        StageScene Parsed(string body) => StageCatalog.Parse(Head + body + "}");
        void Refused(string body, string what)
        {
            try
            {
                Parsed(body);
                Assertions.Fail($"format: {what} is refused");
            }
            catch (InvalidDataException)
            {
                Assertions.Check(true, $"format: {what} is refused");
            }
        }
        Assertions.Check(Parsed("").Minute == null && Parsed(""", "minute": 720""").Minute == 720, "format: the minute may be left out");
        Refused(""", "minute": 1440""", "minute 1440");
        Refused(""", "minute": null""", "a minute that isn't a number");

        var plates = Parsed($$""", "plates": [{ "path": "bg/ex4/x/bgplate/0001.mdl", "position": [32, -5, 96] }, { "key": "p", "path": "bgcommon/x/0002.mdl", "position": [0, 0, 0] }]""").Plates;
        Assertions.Check(plates.Length == 2 && plates[0] is { Key: "plate0", Path: "bg/ex4/x/bgplate/0001.mdl" } && plates[1].Key == "p"
                         && Near(plates[0].Transform.Position, new Vector3(32f, -5f, 96f)) && plates[0].Transform.Rotation == Quaternion.Identity && plates[0].Transform.Scale == Vector3.One,
            "format: plates are a path and a position, unturned at scale 1, keyed by their place without a key");
        Refused(""", "plates": [{ "path": "bg/x/0001.tex", "position": [0, 0, 0] }]""", "a plate that isn't an .mdl");
        Refused(""", "plates": [{ "path": "chara/x/0001.mdl", "position": [0, 0, 0] }]""", "a plate outside bg/");
        Refused($$""", "models": [{ "key": "plate0", "path": "bg/x.mdl", {{Place}} }], "plates": [{ "path": "bg/p.mdl", "position": [0, 0, 0] }]""", "a plate key used twice");

        var timed = Parsed($$""", "groups": [{ "key": "g", "path": "bg/x.sgb", {{Place}}, "timelines": [{ "slot": 0, "name": "idle" }, { "slot": 15, "name": "open" }] }, { "key": "h", "path": "bg/y.sgb", {{Place}} }]""");
        Assertions.Check(timed.Groups[0].Timelines is [{ Slot: 0, Name: "idle" }, { Slot: 15, Name: "open" }] && timed.Groups[1].Timelines == null,
            "format: a group's timelines are its named slots; a group without has none");
        Refused($$""", "groups": [{ "key": "g", "path": "bg/x.sgb", {{Place}}, "timelines": [{ "slot": 16, "name": "x" }] }]""", "a timeline slot past 15");
        Refused($$""", "groups": [{ "key": "g", "path": "bg/x.sgb", {{Place}}, "timelines": [{ "slot": 1, "name": "a" }, { "slot": 1, "name": "b" }] }]""", "a timeline slot listed twice");
        Refused($$""", "groups": [{ "key": "g", "path": "bg/x.sgb", {{Place}}, "timelines": [{ "slot": 1 }] }]""", "a timeline without a name");

        const string LightHead = """ "label": "L", "falloff": "linear", "falloffFactor": 1, "color": [1, 1, 1], "intensity": 1, "range": 10, "position": [0, 5, 0] """;
        var point = Parsed($$""", "lights": [{ {{LightHead}}, "shape": "point" }]""").Lights[0];
        Assertions.Check(point.Shape == (uint)LightShapeId.PointLight && point.Rotation == Quaternion.Identity && point.Values(Vector3.Zero) is { LightShape: 2 } values
                         && values.Problem(LightFields.All) == null, "format: a point light needs no cone or turn, and writes");
        Refused($$""", "lights": [{ {{LightHead}}, "shape": "flat" }]""", "a light shape other than spot or point");
        Refused($$""", "lights": [{ {{LightHead}} }]""", "a spot light without its cone");
        var spot = Parsed($$""", "lights": [{ {{LightHead}}, "spotAngle": 30, "angularFalloff": 5, "rotation": [0, 0, 0, 1] }]""").Lights[0];
        Assertions.Check(spot.Shape == (uint)LightShapeId.SpotLight && spot.Values(Vector3.Zero).LightShape == 3, "format: a light is a spot by default");
    }

    static void QueueNearestFirstWithBudget()
    {
        // 80 models 1 m apart, listed shuffled: the show makes the 32 nearest the start, each tick 32 more, nearest first.
        var models = Enumerable.Range(0, 80).Select(i => (i * 37) % 80).Select(d => Model($"m{d:D2}", d + 1f)).ToArray();
        var f = new Fixture(Synthetic(models: models));
        Assertions.Check(f.Stage.Show("big") == null, "queue: shown");
        string[] Nearest(int count) => [.. Enumerable.Range(0, count).Select(d => $"m{d:D2}")];
        Assertions.Check(Made(f, "model").SequenceEqual(Nearest(WorldStage.SpawnsPerTick)) && f.Stage is { Made: 32, Queued: 48 },
            $"queue: the show makes the 32 nearest, nearest first ({f.Stage.Made} made, {f.Stage.Queued} queued)");
        f.Frame(0.01);
        Assertions.Check(Made(f, "model").SequenceEqual(Nearest(64)) && f.Stage is { Made: 64, Queued: 16 }, "queue: a tick makes 32 more, the next nearest");
        f.Frame(0.01);
        Assertions.Check(Made(f, "model").SequenceEqual(Nearest(80)) && f.Stage is { Made: 80, Queued: 0 } && f.Stage.Models.Count == 80, "queue: the last 16 on the next tick");
        f.Frame(0.01);
        Assertions.Check(Creates(f) == 80, "queue: nothing more once drained");

        // Kinds mixed: distance first, so a model at 1 m comes before a group at 5 m; at the same distance groups before models.
        var g = new Fixture(Synthetic(groups: [Group("far", 5f), Group("tie", 1f)], models: [Model("near", 1f)]));
        g.Stage.Show("big");
        var order = g.Log.Where(line => line.StartsWith("create", StringComparison.Ordinal)).ToList();
        Assertions.Check(order.SequenceEqual(["create group tie", "create model near", "create group far"]), $"queue: nearest first across kinds ({string.Join("; ", order)})");

        // The curated u5e1 is small: whole at the show, in the order it always had.
        var u = new Fixture();
        u.Stage.Show("u5e1");
        Assertions.Check(u.Stage is { Queued: 0, Made: 6 } && u.Log.Where(line => line.StartsWith("create", StringComparison.Ordinal)).SequenceEqual(
            ["create group sgbg_u5e1_a1_lsa02", "create group sgbg_u5e1_a2_lsa03", "create group sgbg_u5e1_a3_sta00", "create group sgbg_u5e1_a0_gmc01",
             "create model u5e1_a2_flor1", "create vfx b2461ginga_f1"]), "queue: u5e1 is whole at the show, groups, the model, then the VFX");
    }

    static void RadiusFilters()
    {
        var scene = Synthetic(models: [Model("a", 100f), Model("b", 299f), Model("c", 301f), Model("d", 1000f), Model("e", 0f, 250f), Model("f", 212f, 212f)]);
        // 2000 m by default (The Final Day's backdrop needs it): all six; at 300 only the pieces within 300 m (in XZ) of the start.
        var all = new Fixture(scene);
        all.Stage.Show("big");
        Assertions.Check(WorldStage.DefaultRadius == 2000f && all.Stage.Radius == 2000f && Made(all, "model").Count == 6, "radius: 2000 m by default, everything in it");
        var f = new Fixture(scene);
        f.Stage.SetRadius(300f);
        f.Stage.Show("big");
        Assertions.Check(Made(f, "model").Order().SequenceEqual(["a", "b", "e", "f"]),
            $"radius: at 300 m only the pieces within 300 m (in XZ) of the start ({string.Join(", ", Made(f, "model"))})");
        f.Log.Clear();
        Assertions.Check(f.Stage.SetRadius(2000f) == null && f.Stage.Radius == 2000f, "radius: widened");
        Assertions.Check(f.Log.Count(line => line.StartsWith("destroy model", StringComparison.Ordinal)) == 4 && Made(f, "model").Count == 6 && f.Game.Models.Count == 6,
            "radius: a change while shown makes the stage again, all six now");
        Assertions.Check(f.Stage.SetRadius(10f) == null && f.Stage.Radius == WorldStage.MinRadius && f.Game.Models.Count == 0, "radius: held to 50 m, nothing that near");
        Assertions.Check(f.Stage.SetRadius(5000f) == null && f.Stage.Radius == WorldStage.MaxRadius, "radius: held to 2000 m");
        Assertions.Check(f.Stage.SetRadius(float.NaN) != null && f.Stage.Radius == WorldStage.MaxRadius, "radius: not a number refused");
        f.Log.Clear();
        Assertions.Check(f.Stage.SetRadius(2000f) == null && f.Log.Count == 0, "radius: the same radius makes nothing again");

        // Set before the show: the show uses it.
        var g = new Fixture(scene);
        g.Stage.SetRadius(150f);
        g.Stage.Show("big");
        Assertions.Check(Made(g, "model").SequenceEqual(["a"]), "radius: set before the show, used by it");

        // u5e1's lights stay through a radius change, moved by nothing and not made again.
        var u = new Fixture();
        u.Stage.Show("u5e1");
        u.Log.Clear();
        u.Stage.SetRadius(1000f);
        Assertions.Check(u.Lights.Lights.Count == 2 && !u.Log.Any(line => line.StartsWith("light", StringComparison.Ordinal)) && u.Game.Groups.Count == 4
                         && u.Stage.FloorPlayed == (0u, true) && u.Sky.State == StageSkyState.Shown && u.Env.Loads == 1, "radius: the lights and the sky kept, the floor played again");

        // A floor whose group the radius leaves out: said so, not waited for.
        var h = new Fixture(Synthetic(groups: [Group("far", 500f)], floor: new StageFloor("far", 0, 2, [0, 2])));
        h.Stage.SetRadius(300f);
        h.Stage.Show("big");
        Assertions.Check(!h.Stage.FloorPending && h.Stage.Problem is { } why && why.Contains("outside the stage's radius", StringComparison.Ordinal),
            $"radius: a floor outside it is given up with why ({h.Stage.Problem})");
    }

    static void RemovedWhileQueued()
    {
        // 50 groups and 50 models: the show makes 32 (16 of each, groups first at each distance), 68 wait.
        var scene = Synthetic(groups: [.. Enumerable.Range(1, 50).Select(d => Group($"g{d:D2}", d))],
            models: [.. Enumerable.Range(1, 50).Select(d => Model($"m{d:D2}", d))]);
        void Removed(string what, Action<Fixture> remove, bool groupsForgotten = false)
        {
            var f = new Fixture(scene, scene with { Id = "other" });
            f.Stage.Show("big");
            Assertions.Check(f.Stage is { Made: 32, Queued: 68 } && f.Game.Groups.Count == 16 && f.Game.Models.Count == 16, $"{what}: half-drained before");
            remove(f);
            Assertions.Check(f.Stage.Queued == (f.Stage.On ? 68 : 0) && f.Stage.Made == (f.Stage.On ? 32 : 0) && f.Game.Models.Count == (f.Stage.On ? 16 : 0)
                             && f.Game.Groups.Count == (groupsForgotten || f.Stage.On ? 16 : 0),
                $"{what}: what was made destroyed{(groupsForgotten ? " (the groups forgotten)" : string.Empty)}, the queue dropped ({f.Stage.Queued} queued, {f.Game.Models.Count} models, {f.Game.Groups.Count} groups)");
            var creates = Creates(f);
            f.Frame(0.01);
            f.Frame(0.01);
            Assertions.Check(f.Stage.On ? Creates(f) > creates : Creates(f) == creates, $"{what}: {(f.Stage.On ? "only the new stage's queue drains" : "nothing made after")}");
        }
        Removed("checkbox", f => f.Stage.Hide());
        Removed("void off", f => f.Void.Restore("checkbox"));
        Removed("GPose end (the tick)", f =>
        {
            f.GPosing = false;
            f.Frame(0.01);
        });
        Removed("GPose end (the exit)", f => f.Stage.Exit(WorldExit.GPoseEnded, "GPose ended"));
        Removed("zone change (the tick)", f =>
        {
            f.Layout.Territory = 132;
            f.Frame(0.01);
        }, groupsForgotten: true);
        Removed("zone change (the exit)", f =>
        {
            f.Layout.Territory = 132;
            f.Stage.Exit(WorldExit.ZoneChanged, "zone");
        }, groupsForgotten: true);
        Removed("logout", f => f.Void.Exit(WorldExit.Logout, "logout"));
        Removed("unload", f => f.Stage.Exit(WorldExit.Unload, "unload"));
        Removed("Reset all", f => f.Void.Restore("Reset all"));
        // Another stage picked: the first's queue dropped with it, the second's own 32 made.
        Removed("another stage", f => f.Stage.Show("other"));

        // Move half-way: what was made destroyed, the queue made again from the nearest at the new place.
        var g = new Fixture(scene);
        g.Stage.Show("big");
        g.Frame(0.01);
        g.Target = Actor + new Vector3(5f, 0f, 0f);
        g.Log.Clear();
        Assertions.Check(g.Stage.Move() == null && g.Log.Count(line => line.StartsWith("destroy", StringComparison.Ordinal)) == 64
                         && g.Stage is { Made: 32, Queued: 68 } && Made(g, "group")[0] == "g01", "move: the 64 made destroyed, queued again nearest first");
        Assertions.Check(Near(g.Game.Group("g01").Transform.Position, new Vector3(1f, 0f, 0f) + g.Stage.Offset), "move: made at the new place");
    }

    static void PlatesAndGround()
    {
        var scene = Synthetic(models: [Model("m", 1f)], plates: [Plate("p0", 16f, 16f), Plate("p1", 48f, 16f), Plate("p2", 400f, 16f)]);
        var f = new Fixture(scene);
        f.Stage.SetRadius(300f);
        f.Stage.Show("big");
        Assertions.Check(Made(f, "model").SequenceEqual(["m", "p0", "p1"]) && f.Stage.Plates.Count == 2 && f.Stage.Ground, "plates: spawned like models, within the radius, Ground on by default");
        var plate = f.Game.Models.Values.Single(model => model.Path.EndsWith("p0.mdl", StringComparison.Ordinal));
        Assertions.Check(Near(plate.Transform.Position, new Vector3(16f, 3f, 16f) + f.Stage.Offset) && plate.Transform.Rotation == Quaternion.Identity && plate.Transform.Scale == Vector3.One,
            "plates: at their native place plus the offset, unturned, scale 1 (no lift)");
        f.Game.SetLoadState(WorldStage.ModelLoaded);
        f.Frame(0.01);
        Assertions.Check(f.Log.Contains("place model p0") && f.Stage.Plates.All(spawn => spawn.Placed), "plates: placed once loaded");
        f.Log.Clear();
        Assertions.Check(f.Stage.SetGround(false) == null && !f.Stage.Ground && f.Stage.Plates.Count == 0 && f.Game.Models.Count == 1
                         && f.Log.SequenceEqual(["destroy model p0", "destroy model p1"]), "Ground off: the plates destroyed, the model kept");
        Assertions.Check(f.Stage.SetGround(true) == null && f.Stage.Queued == 2, "Ground on: the plates queued again");
        f.Frame(0.01);
        Assertions.Check(f.Stage.Plates.Count == 2 && f.Game.Models.Count == 3, "Ground on: made on the tick");
        f.Target = Actor + Vector3.UnitX;
        f.Stage.Move();
        Assertions.Check(f.Stage.Plates.Count == 2 && Near(f.Game.Models.Values.Single(model => model.Path.EndsWith("p0.mdl", StringComparison.Ordinal)).Transform.Position,
            new Vector3(16f, 3f, 16f) + f.Stage.Offset), "move: the plates made again at the new place");
        f.Stage.Hide();
        Assertions.Check(f.Game.Models.Count == 0, "hide: the plates destroyed too");

        // Ground off while plates still wait: the queued ones dropped, the made ones destroyed.
        var many = Synthetic(plates: [.. Enumerable.Range(0, 40).Select(i => Plate($"q{i:D2}", i, 0f))]);
        var g = new Fixture(many);
        g.Stage.Show("big");
        Assertions.Check(g.Stage is { Queued: 8 } && g.Stage.Plates.Count == 32, "Ground: 32 plates made, 8 queued");
        g.Stage.SetGround(false);
        g.Frame(0.01);
        Assertions.Check(g.Stage.Queued == 0 && g.Stage.Plates.Count == 0 && g.Game.Models.Count == 0 && Creates(g) == 32, "Ground off half-way: nothing left, nothing more made");

        // Off before the show: no plates; a stage without plates has no Ground to switch on.
        var h = new Fixture(scene);
        h.Stage.SetGround(false);
        h.Stage.Show("big");
        Assertions.Check(Made(h, "model").SequenceEqual(["m"]), "Ground off before the show: no plates");
        var u = new Fixture();
        u.Stage.Show("u5e1");
        Assertions.Check(u.Stage.SetGround(true) != null && u.Stage.SetGround(false) == null && u.Stage.Plates.Count == 0, "Ground: u5e1 has none to switch on");
    }

    static void NoMinuteLeavesTime()
    {
        // Unlocked before: the show locks nothing, the hide releases nothing.
        var f = new Fixture(Synthetic(models: [Model("m", 1f)]));
        f.Stage.Show("big");
        f.Stage.Hide();
        Assertions.Check(!f.Log.Any(line => line.StartsWith("time", StringComparison.Ordinal)) && f.Time.Held == null, "no minute: the time untouched, nothing put back");

        // Locked before: left at that time through the show and the hide.
        var g = new Fixture(Synthetic(models: [Model("m", 1f)]));
        g.Time.Held = 777;
        g.Stage.Show("big");
        g.Void.Restore("checkbox");
        Assertions.Check(g.Time.Held == 777 && !g.Log.Any(line => line.StartsWith("time", StringComparison.Ordinal)), "no minute: a lock held before stays as it was");

        // With a minute (u5e1's 0) it is still set and put back.
        var u = new Fixture();
        u.Stage.Show("u5e1");
        u.Stage.Hide();
        Assertions.Check(u.Log.Contains("time minute 0") && u.Log.Contains("time release"), "minute: still set and put back");
    }

    static void TimelinesPlayAfterLoad()
    {
        var scene = Synthetic(groups: [Group("g", 1f, new StageTimeline(0, "idle"), new StageTimeline(3, "open")), Group("h", 2f)]);
        var f = new Fixture(scene);
        Assertions.Check(f.Stage.PlayTimeline("g", 3) == WorldStage.NotShown, "timeline: refused with no stage shown");
        f.Game.GroupsLoaded = false;
        f.Stage.Show("big");
        f.Frame(0.1);
        Assertions.Check(!f.Log.Any(line => line.StartsWith("play", StringComparison.Ordinal)), "timeline: nothing plays by itself");
        Assertions.Check(f.Stage.PlayTimeline("G", 3) == null && f.Stage.PendingPlays.SequenceEqual([("g", 3u)]) && !f.Log.Any(line => line.StartsWith("play", StringComparison.Ordinal)),
            "timeline: asked for before its group has loaded, it waits");
        f.Frame(0.1);
        Assertions.Check(!f.Log.Contains("play g 3"), "timeline: still waits while loading");
        f.Game.Group("g").Loaded = true;
        f.Frame(0.1);
        Assertions.Check(f.Log.Count(line => line == "play g 3") == 1 && f.Stage.LastPlayed["g"] == (3u, true) && f.Stage.Playing.Contains(("g", 3u)) && !f.Stage.PendingPlays.Any(),
            "timeline: played once loaded, the last played kept");
        f.Frame(0.1);
        Assertions.Check(f.Log.Count(line => line == "play g 3") == 1, "timeline: played once");
        Assertions.Check(f.Stage.PlayTimeline("g", 5) != null && f.Stage.PlayTimeline("h", 0) != null && f.Stage.PlayTimeline("nope", 0) != null,
            "timeline: a slot the group doesn't list, a group without timelines and an unknown group are refused");
        Assertions.Check(f.Stage.StopTimeline("g", 3) == null && f.Log.Contains("stop g 3") && f.Stage.Playing.Count == 0, "timeline: stopped");
        Assertions.Check(f.Stage.PlayTimeline("g", 0) == null && f.Log.Contains("play g 0"), "timeline: a loaded group plays at once");

        // A move plays it again once the new group has loaded; the removal stops it before the group goes.
        f.Target = Actor + Vector3.UnitZ;
        f.Log.Clear();
        f.Stage.Move();
        Assertions.Check(f.Log.IndexOf("stop g 0") is >= 0 and var stopped && stopped < f.Log.IndexOf("destroy group g") && f.Stage.PendingPlays.SequenceEqual([("g", 0u)]),
            "move: stopped before the group goes, waiting to play again");
        f.Game.Group("g").Loaded = true;
        f.Frame(0.1);
        Assertions.Check(f.Log.Contains("play g 0") && f.Stage.Playing.Contains(("g", 0u)), "move: played again once the new group has loaded");
        f.Log.Clear();
        f.Stage.Hide();
        Assertions.Check(f.Log.IndexOf("stop g 0") is >= 0 and var halted && halted < f.Log.IndexOf("destroy group g"), "hide: stopped before the group is destroyed");

        // A group that never loads: given up LoadSeconds after it was made, with why.
        var g = new Fixture(scene);
        g.Game.GroupsLoaded = false;
        g.Stage.Show("big");
        g.Stage.PlayTimeline("g", 0);
        for (var tick = 0; tick < 4; tick++)
            g.Frame(WorldStage.LoadSeconds / 3);
        Assertions.Check(!g.Stage.PendingPlays.Any() && g.Stage.Problem is { } why && why.Contains("didn't load", StringComparison.Ordinal), $"timeline: a group that never loads given up ({g.Stage.Problem})");

        // A group still queued: waited for without a timer, played once made and loaded.
        var queued = Synthetic(groups: [Group("late", 95f, new StageTimeline(1, "on"))], models: [.. Enumerable.Range(1, 90).Select(d => Model($"m{d:D2}", d))]);
        var h = new Fixture(queued);
        h.Game.GroupsLoaded = false;
        h.Stage.Show("big");
        Assertions.Check(h.Stage.PlayTimeline("late", 1) == null && h.Stage.Groups.Count == 0, "timeline: its group still queued");
        h.Frame(WorldStage.LoadSeconds);
        h.Frame(WorldStage.LoadSeconds);
        Assertions.Check(h.Stage.Groups.Count == 1 && h.Stage.PendingPlays.SequenceEqual([("late", 1u)])
                         && h.Stage.Problem?.Contains("late", StringComparison.Ordinal) != true, "timeline: the queue's wait doesn't count against it");
        h.Game.Group("late").Loaded = true;
        h.Frame(0.1);
        Assertions.Check(h.Log.Contains("play late 1"), "timeline: played once its group was made and loaded");
    }

    static void LightCapAndShape()
    {
        // 20 lights 10 m apart, listed shuffled, every other a point light: the 16 nearest the start are made.
        var lights = Enumerable.Range(0, 20).Select(i => (i * 7) % 20).Select(d => new StageLight($"L{d:D2}", 0, 1f, Vector3.One, 1f, 45f, 0.5f, false, 10f,
            new Vector3(d * 10f, 50f, 0f), Quaternion.Identity, d % 2 == 0 ? (uint)LightShapeId.PointLight : (uint)LightShapeId.SpotLight)).ToArray();
        var f = new Fixture(Synthetic(lights: lights));
        f.Stage.Show("big");
        var labels = f.Lights.Lights.Values.Select(light => light.Label).Order().ToList();
        Assertions.Check(labels.Count == WorldStage.MaxLights && labels.SequenceEqual(Enumerable.Range(0, 16).Select(d => $"L{d:D2}")), $"lights: the 16 nearest the start ({string.Join(", ", labels)})");
        Assertions.Check(f.Lights.Lights.Values.Single(light => light.Label == "L00").Values.LightShape == (uint)LightShapeId.PointLight
                         && f.Lights.Lights.Values.Single(light => light.Label == "L01").Values.LightShape == (uint)LightShapeId.SpotLight, "lights: point and spot made as such");
        Assertions.Check(f.Stage.SetDutyLights(false) == null && f.Stage.SetDutyLights(true) == null && f.Lights.Lights.Count == 16, "lights: switched on again, still 16");
    }

    static void StageLightsLeftOutOfSaves()
    {
        // The real light list: a stage's light is marked, so the scene save, autosave, lighting setups and light presets leave it out (Unsaved).
        var list = new LightList(new LightScenarios.FakeGame());
        var stage = new StageLightList(list);
        var (id, problem) = stage.Add(LightDefaults.For((uint)LightShapeId.SpotLight)!.Value, "Stage overhead light");
        Assertions.Check(problem == null && id is { } made && list.Find(made) is { Stage: true, Studio: false, Unsaved: true, Label: "Stage overhead light" },
            "saves: a stage light is the stage's, left out");
        var (mine, _) = list.Load(LightDefaults.For((uint)LightShapeId.PointLight)!.Value, true, "Mine");
        var (studio, _) = list.Load(LightDefaults.For((uint)LightShapeId.SpotLight)!.Value, true, "Softbox", studio: true);
        Assertions.Check(mine is { Unsaved: false, Stage: false } && studio is { Unsaved: true, Stage: false }, "saves: the user's light is saved, a studio set's isn't, as before");
        Assertions.Check(list.Views.Where(view => !view.Unsaved).Select(view => view.Label).SequenceEqual(["Mine"]), "saves: the scene's capture filter keeps only the user's");

        var tree = new SceneTree();
        var (side, _) = stage.Add(LightDefaults.For((uint)LightShapeId.PointLight)!.Value, "Stage side light");
        Assertions.Check(tree.UnfiledLights(list.Views, stage: true).Select(light => light.Id).SequenceEqual([id!.Value, side!.Value])
                         && tree.UnfiledLights(list.Views, stage: false).Select(light => light.Label).SequenceEqual(["Mine", "Softbox"])
                         && tree.Folders.Count == 0, "duty folder: only stage lights grouped, no folder in saves");

        // A lighting setup saved from a folder holding the stage's light and the user's: only the user's is saved.
        var setups = new LightSetupGroups(list, tree);
        var folder = tree.Create("Lamps", SceneGroup.Lights).Folder!.Value;
        setups.SetCentre(folder, Vector3.Zero, 0, null);
        tree.Move(SceneNode.Of(SceneItem.Light(id!.Value)), folder);
        Assertions.Check(tree.UnfiledLights(list.Views, stage: true).Single().Id == side, "duty folder: a light moved into a user folder appears only there");
        stage.Delete(side.Value);
        Assertions.Check(!tree.UnfiledLights(list.Views, stage: true).Any(), "duty folder: gone with the last unfiled stage light");
        Assertions.Check(setups.Capture(folder, "x", "").Problem == LightSetupGroups.NoLights, "saves: a lighting setup of the stage's light alone has no lights");
        tree.Move(SceneNode.Of(SceneItem.Light(mine!.Id)), folder);
        Assertions.Check(setups.Capture(folder, "x", "").Setup is { Lights: [{ Name: "Mine" }] }, "saves: with the user's light too, only that one is saved");
    }

    static void DroppedPieces()
    {
        const string Place = """ "position": [0, 0, 0], "rotation": [0, 0, 0, 1], "scale": [1, 1, 1] """;
        var json = $$"""
            { "version": 1, "id": "gen", "name": "Generated", "territory": 1, "start": [0, 0, 0],
              "groups": [{ "key": "g", "path": "bg/x.sgb", {{Place}} }, { "key": "bad", "path": "chara/x.sgb", {{Place}} }],
              "models": [{ "key": "m", "path": "bg/x.mdl", {{Place}} }, { "key": "m2", "path": "bg/x.sgb", {{Place}} }],
              "vfx": [{ "key": "v", "path": "vfx/x.avfx", {{Place}}, "fade": [0, 0, 1, 2] }],
              "plates": [{ "path": "bg/p/0000.mdl", "position": [0, 0, 0] }, { "path": "bg/p/0001.tex", "position": [0, 0, 0] }],
              "floor": { "group": "bad", "on": 0, "off": 2, "allowed": [0, 2] } }
            """;
        try
        {
            StageCatalog.Parse(json);
            Assertions.Fail("dropped: a curated file with a bad path is refused whole");
        }
        catch (InvalidDataException)
        {
            Assertions.Check(true, "dropped: a curated file with a bad path is refused whole");
        }
        var scene = StageCatalog.Parse(json, lenient: true);
        Assertions.Check(scene.Dropped == 4 && scene.Groups.Select(piece => piece.Key).SequenceEqual(["g"]) && scene.Models.Select(piece => piece.Key).SequenceEqual(["m"])
                         && scene.Vfx.Length == 0 && scene.Plates.Select(piece => piece.Key).SequenceEqual(["plate0"]) && scene.Floor == null,
            $"dropped: a generated scene keeps the good pieces and counts the four bad ({scene.Dropped}), its floor going with its group");

        // The builder's entry point on a scene made in memory: the same check, the count added.
        var built = new StageScene("b", "Built", 1, Vector3.Zero, null, [Group("ok", 1f), new StagePiece("up", "bg/../chara/x.sgb", default)],
            [Model("chara", 1f) with { Path = "chara/monster/m0001.mdl" }], [], [], null, [], Dropped: 1);
        var kept = StageCatalog.Checked(built, lenient: true);
        Assertions.Check(kept.Dropped == 3 && kept.Groups.Length == 1 && kept.Models.Length == 0, "dropped: the builder's scene checked the same way, the count added to");
        void Refused(StageScene bad, string what)
        {
            try
            {
                StageCatalog.Checked(bad, lenient: true);
                Assertions.Fail($"dropped: {what} still refused when lenient");
            }
            catch (InvalidDataException)
            {
                Assertions.Check(true, $"dropped: {what} still refused when lenient");
            }
        }
        Refused(built with { Groups = [Group("ok", 1f), Group("ok", 2f)] }, "a key used twice");
        Refused(built with { Groups = [Group("ok", 1f, new StageTimeline(20, "x"))] }, "a timeline slot past 15");
        Refused(built with { Floor = new StageFloor("missing", 0, 2, [0, 2]) }, "a floor group it never had");
        Refused(built with { Lights = [new StageLight("flat", 0, 1f, Vector3.One, 1f, 45f, 0.5f, false, 10f, Vector3.Zero, Quaternion.Identity, (uint)LightShapeId.FlatLight)] },
            "a light that is neither a spot nor a point light");
        Refused(built with { Env = new StageEnv("chara/x.envb", 1) }, "a sky file outside bg/");
        var odd = StageCatalog.Checked(built with { Models = [Model("nan", float.NaN), Model("still", 0f) with { Transform = default }, Model("fine", 1f)] }, lenient: true);
        Assertions.Check(odd.Models.Select(piece => piece.Key).SequenceEqual(["fine"]) && odd.Dropped == 4,
            "dropped: a piece whose transform isn't finite or whose rotation is zero is dropped too");

        // Shown like any other, the count kept for stage_get.
        var f = new Fixture(scene);
        Assertions.Check(f.Stage.Show("gen") == null && f.Stage.Scene!.Dropped == 4 && f.Game.Groups.Count == 1, "dropped: the generated scene shows, its drops reported");
    }

    static void WalkStops()
    {
        var f = new Fixture();
        f.Game.GroupsLoaded = false;
        f.Stage.Show("u5e1");
        var walks = f.Game.Walks;
        f.Frame();
        f.Frame();
        Assertions.Check(f.Stage.Walking && f.Game.Walks > walks, "walk: while the groups load, they are walked each tick");
        foreach (var group in f.Game.Groups.Values)
            group.Loaded = true;
        var frames = 0;
        while (f.Stage.Walking && frames++ < 20)
            f.Frame();
        Assertions.Check(!f.Stage.Walking && frames <= 5, $"walk: stops once every group has loaded and nothing new came for a while ({frames} frames)");
        walks = f.Game.Walks;
        f.Frame();
        f.Frame();
        Assertions.Check(f.Game.Walks == walks, "walk: no more walks once stopped");
        Assertions.Check(f.Stage.Owned.Count == 8 && f.Void.ExcludedCount == 8 && f.Game.Groups.Values.SelectMany(group => group.Children).All(f.Active),
            "walk: the instances walked stay owned, the void still passes them by");

        // A timeline played walks again (it may bring instances); then it stops again.
        f.Stage.SetIceFloor(false);
        Assertions.Check(f.Stage.Walking, "walk: a timeline played starts it again");
        frames = 0;
        while (f.Stage.Walking && frames++ < 20)
            f.Frame();
        Assertions.Check(!f.Stage.Walking, "walk: and it stops again");

        // A move walks the new groups.
        f.Target = Actor + Vector3.UnitX;
        f.Stage.Move();
        Assertions.Check(f.Stage.Walking && f.Stage.Owned.Count == 8, "walk: a move walks the new groups");

        // A group without timelines counts as loaded once its file has; one that never loads stops counting after LoadSeconds.
        var g = new Fixture(Synthetic(groups: [Group("plain", 1f)]));
        g.Game.GroupsLoaded = false;
        g.Stage.Show("big");
        g.Game.Group("plain").FileLoaded = true;
        frames = 0;
        while (g.Stage.Walking && frames++ < 20)
            g.Frame();
        Assertions.Check(!g.Stage.Walking, "walk: a group without timelines settles once its file has loaded");
        var h = new Fixture(Synthetic(groups: [Group("never", 1f)]));
        h.Game.GroupsLoaded = false;
        h.Stage.Show("big");
        h.Frame(WorldStage.LoadSeconds / 2);
        Assertions.Check(h.Stage.Walking, "walk: a group still loading keeps it going");
        h.Frame(WorldStage.LoadSeconds / 2);
        h.Frame(WorldStage.WalkSettleSeconds);
        Assertions.Check(!h.Stage.Walking, "walk: a group that never loads stops counting after LoadSeconds");
    }

    static void WorldReadOncePerTick()
    {
        // 100 models still loading and 40 VFX: each tick checks every unplaced model against one read of the world, and so does a teardown.
        var vfx = Enumerable.Range(0, 40).Select(i => new StageVfx($"v{i:D2}", $"bg/test/v{i:D2}.avfx", new StageTransform(new Vector3(i % 10, 0f, 0f), Quaternion.Identity, Vector3.One), [])).ToArray();
        var scene = Synthetic(models: [.. Enumerable.Range(0, 100).Select(i => Model($"m{i:D3}", i % 10))]) with { Vfx = vfx };
        var f = new Fixture(scene);
        f.Stage.Show("big");
        for (var tick = 0; tick < 5; tick++)
            f.Frame(0.01);
        Assertions.Check(f.Stage is { Queued: 0, Models.Count: 100, Vfx.Count: 40 } && f.Stage.Models.All(spawn => !spawn.Placed), "world: every piece made, the models still loading");
        var reads = f.Game.WorldReads;
        f.Frame(0.01);
        Assertions.Check(f.Game.WorldReads == reads + 1, $"world: one read a tick for 100 unplaced models ({f.Game.WorldReads - reads})");
        reads = f.Game.WorldReads;
        f.Target = Actor + Vector3.UnitX;
        f.Stage.Move();
        Assertions.Check(f.Game.WorldReads == reads + 1, $"world: one read for a move's teardown ({f.Game.WorldReads - reads})");
        for (var tick = 0; tick < 5; tick++)
            f.Frame(0.01);
        reads = f.Game.WorldReads;
        f.Stage.Hide();
        Assertions.Check(f.Game.WorldReads == reads + 1 && f.Game.Models.Count == 0 && f.Game.Vfx.Count == 0, $"world: one read for the whole teardown of 140 pieces ({f.Game.WorldReads - reads})");
    }

    static void PlateSquares()
    {
        // Start at the origin, plates 128 m wide: one centred 340 m away reaches to 276 m, inside the 300 m radius; one at 400 m (336 m) doesn't.
        var scene = Synthetic(models: [Model("m", 5f)], plates: [Plate("near", 340f, 0f), Plate("far", 400f, 0f), Plate("under", 60f, 60f)]) with { PlateSize = 128f };
        Assertions.Check(Math.Abs(WorldStage.PlateDistance(scene, new Vector3(340f, 3f, 0f)) - 276f) < 1e-3f && WorldStage.PlateDistance(scene, new Vector3(60f, 3f, 60f)) == 0f,
            "plates: the distance to the nearest point of the square, 0 for the plate under the start");
        var f = new Fixture(scene);
        f.Stage.SetRadius(300f);
        f.Stage.Show("big");
        Assertions.Check(Made(f, "model").SequenceEqual(["under", "m", "near"]), $"plates: within the radius by their square, the one under the start first ({string.Join(", ", Made(f, "model"))})");

        // Without a width the plate's position alone counts, as before.
        var g = new Fixture(scene with { PlateSize = 0f });
        g.Stage.SetRadius(300f);
        g.Stage.Show("big");
        Assertions.Check(Made(g, "model").SequenceEqual(["m", "under"]), $"plates: no width, by their position ({string.Join(", ", Made(g, "model"))})");
        Assertions.Check(StageCatalog.Parse("""{ "version": 1, "id": "p", "name": "P", "territory": 1, "start": [0, 0, 0], "plateSize": 128 }""").PlateSize == 128f,
            "plates: a file's plateSize is read");
    }

    static void ShowTerritory()
    {
        var made = Synthetic("tt997", models: [Model("m", 1f)]) with { Territory = 997, Name = "The Final Day" };
        StageBuild state = default;
        var asked = new List<uint>();
        StageBuild Generate(uint zone)
        {
            asked.Add(zone);
            return zone == 997 ? state : new StageBuild(null, "There is no zone.");
        }
        var f = new Fixture((zone, _) => Generate(zone), []);
        Assertions.Check(f.Stage.ShowTerritory(1013) == null && f.Stage.Scene?.Id == "u5e1" && asked.Count == 0, "territory: the curated file for the zone wins, nothing generated");
        f.Stage.Hide();
        f.GPosing = false;
        Assertions.Check(f.Stage.ShowTerritory(997) == WorldStage.NotGPosing && asked.SequenceEqual([997u]), "territory: refused outside GPose, the read asked for all the same");
        f.GPosing = true;
        Assertions.Check(f.Stage.ShowTerritory(997) == WorldStage.Scanning && !f.Stage.On, "territory: still getting ready while the layout is read");
        state = new StageBuild(null, "The duty's layout couldn't be read: no level file.");
        Assertions.Check(f.Stage.ShowTerritory(997) == state.Problem && !f.Stage.On, "territory: a failed read says why");
        state = new StageBuild(made, null);
        f.Log.Clear();
        Assertions.Check(f.Stage.ShowTerritory(997) == null && f.Stage is { Scene.Id: "tt997", Selected: "tt997" } && Made(f, "model").SequenceEqual(["m"]),
            "territory: the generated scene is shown once ready");
        Assertions.Check(f.Stage.Show("tt997") == null && f.Stage.Show("TT997") == null && Creates(f) == 1, "territory: its id shows the same scene, not again");
        f.Stage.Hide();
        Assertions.Check(f.Stage.Show(f.Stage.Selected) == null && f.Stage.Scene?.Id == "tt997", "territory: the picker's id shows it again");
        Assertions.Check(f.Stage.ShowTerritory(5) == "There is no zone." && f.Stage.Scene?.Id == "tt997", "territory: another zone that fails leaves the stage shown");
        Assertions.Check(new Fixture().Stage.ShowTerritory(997) != null, "territory: without a generator, refused");
    }

    static void VerticalBand()
    {
        // A cutscene set 500 m under the start (The Final Day's) with 16 lights of its own, nearer in XZ than the arena's one light 40 m up.
        static StagePiece At(StagePiece piece, float y) => piece with { Transform = piece.Transform with { Position = piece.Transform.Position with { Y = y } } };
        var below = Enumerable.Range(0, 16).Select(i => new StageLight($"cut{i:D2}", 0, 1f, Vector3.One, 1f, 45f, 0.5f, false, 10f, new Vector3(i, -500f, 0f), Quaternion.Identity)).ToArray();
        // u5e1's overhead spot hangs 191 m up: lights have the wider band, 300 m.
        var arena = new StageLight("arena", 0, 1f, Vector3.One, 1f, 45f, 0.5f, false, 10f, new Vector3(30f, 191f, 0f), Quaternion.Identity);
        var deep = new StageLight("deep", 0, 1f, Vector3.One, 1f, 45f, 0.5f, false, 10f, new Vector3(0f, -301f, 0f), Quaternion.Identity);
        var vfx = new StageVfx("deep", "bg/test/deep.avfx", new StageTransform(new Vector3(1f, -151f, 0f), Quaternion.Identity, Vector3.One), []);
        var scene = Synthetic(groups: [At(Group("sunk", 1f), -500f)], models: [Model("floor", 2f), At(Model("edge", 3f), 150f), At(Model("cut", 1f), -500f)],
            plates: [Plate("under", 0f, 0f)], lights: [.. below, deep, arena]) with { Vfx = [vfx], PlateSize = 128f };
        var f = new Fixture(scene);
        f.Stage.Show("big");
        Assertions.Check(Made(f, "model").SequenceEqual(["under", "floor", "edge"]) && Made(f, "group").Count == 0 && Made(f, "vfx").Count == 0,
            $"band: only pieces within 150 m of the start in Y, the plates aside ({string.Join(", ", Made(f, "model"))})");
        Assertions.Check(f.Lights.Lights.Values.Select(light => light.Label).SequenceEqual(["arena"]), "band: the lights within 300 m, capped after it, so the arena's comes");
    }

    static void BurstsNeverPlay()
    {
        var f = new Fixture(Synthetic(groups: [Group("g", 1f, new StageTimeline(0, "floor_on"), new StageTimeline(1, "floor_on_a"), new StageTimeline(3, "gmc07_off_a01"))]));
        f.Stage.Show("big");
        Assertions.Check(f.Stage.PlayTimeline("g", 1) is { } why && why.Contains("battle effect", StringComparison.Ordinal) && f.Stage.PlayTimeline("g", 3) != null
                         && f.Stage.PendingPlays.Count == 0, "bursts: a listed _a or _a01 slot is refused");
        Assertions.Check(f.Stage.PlayTimeline("g", 0) == null, "bursts: the plain state plays");
        Assertions.Check(StageTimeline.Burst("gmc05_relog_a") && StageTimeline.Burst("Floor_Off_A") && !StageTimeline.Burst("frame_on") && !StageTimeline.Burst("hk_ring_a_on"),
            "bursts: by the name's end");
    }
}
