using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The staged scene loader (P8.3a, p8-map row P8.3a) over the real <see cref="ActorSpawns"/> on fake game and plugin calls, every call logged
/// in one list: the stage order and what each does; the waits (redraws hold a stage, each wait capped and the load going on); a cancel at each
/// stage leaving what is done and listing the rest; Replace deleting only Instant Pose's own; the territory rules; the camera orbit remap; the
/// MCDF found by name and size or the <c>.chara</c> look instead, or picked by the user (P9.4); that 201 never gets a plugin call or a placement; the exits; the refusals.
/// </summary>
internal static partial class SceneLoadScenarios
{
    public static void Run()
    {
        Scenarios.Run(Order);
        Scenarios.Run(Placement);
        Scenarios.Run(PlayerNames);
        Scenarios.Run(LinksOnSpawnsOnly);
        Scenarios.Run(WaitsHold);
        Scenarios.Run(WaitCaps);
        Scenarios.Run(CancelAtEachStage);
        Scenarios.Run(ReplaceDeletesOursOnly);
        Scenarios.Run(TerritoryRules);
        Scenarios.Run(OrbitRemap);
        Scenarios.Run(TrackRemap);
        Scenarios.Run(BoneLinksRemap);
        Scenarios.Run(McdfFallback);
        Scenarios.Run(McdfChecks);
        Scenarios.Run(McdfPicks);
        Scenarios.Run(Parts);
        Scenarios.Run(Freezes);
        Scenarios.Run(FogWithEnvironment);
        Scenarios.Run(Exits);
        Scenarios.Run(Refusals);
        Scenarios.Run(NeverBelowGPose);
        Scenarios.Run(YouAt200);
        Scenarios.Run(SpawnAt200Kept);
        Scenarios.Run(PureRules);
        Scenarios.Run(FolderRemap);
        Scenarios.Run(LightSetupsRestored);
        Scenarios.Run(SlappyLinks);
        Scenarios.Run(SlappyNotPutBack);
        RunRoundTrips();
    }

    private const uint SavedIn = 132, Elsewhere = 133;

    private const string Folder = @"C:\Temp\p83-scenes";

    private static readonly ActorId YouId = new(201, 0x1000);

    private static readonly Vector3 YouAt = new(100, 0, 50);

    private const float YourYaw = 0.5f;

    private static readonly SceneOrigin SavedOrigin = new(new Vector3(10, 2, -5), 1.0f);

    private static readonly Guid YouScene = new("a1111111-0000-0000-0000-000000000001"), OneScene = new("a1111111-0000-0000-0000-000000000002"),
        TwoScene = new("a1111111-0000-0000-0000-000000000003");

    private static readonly PartnerLink Collection = new(new Guid("c1111111-0000-0000-0000-000000000001"), "Duo"),
        Design = new(new Guid("d1111111-0000-0000-0000-000000000001"), "Red dress"),
        Profile = new(new Guid("e1111111-0000-0000-0000-000000000001"), "Tall");

    private static readonly Guid UsersId = new("f1111111-0000-0000-0000-000000000001"), DefaultId = new("f1111111-0000-0000-0000-000000000002");

    private static readonly CameraView View = new(new Vector2(0.5f, -0.2f), Vector2.Zero, 3, 0, 0);

    private static PoseFile Pose() => new("Instant", ImmutableDictionary.CreateRange(StringComparer.Ordinal, new Dictionary<string, MotionTransform>
    {
        ["j_kosi"] = new(new Vector3(0.1f, 0.2f, 0), Quaternion.Identity, Vector3.One),
    }));

    private static CharaFile Look() =>
        CharaFiles.Read(Encoding.UTF8.GetBytes("{\"Race\":\"Hyur\",\"Gender\":\"Feminine\",\"Tribe\":\"Midlander\",\"ModelType\":0,\"Nickname\":\"Actor 2\"}"), out _)!;

    private static readonly ModelPose YourModel = new(new ActorTransform(Vector3.Zero, Quaternion.Identity, Vector3.One),
        new ActorTransform(new Vector3(0, 0.5f, 0), Quaternion.Identity, new Vector3(1.2f)));

    private static CameraRecord Camera(string name) => new(CameraKind.Game, name, new CameraSetup(new Vector3(0, 0.1f, 0), null, true, false, true, false), View);

    /// <summary>Your face expression weights (P9.8b): a Miqo'te F's brow half up.</summary>
    private static readonly ExpressionWeights YourWeights = ExpressionWeights.Of(801, 1, [0.5f, .. new float[ExpressionData.Ids.Length - 1]])!;

    /// <summary>You (renamed "Hero", a model edit, links a forged file could hold, expression weights), "Actor 2" (hidden, every link and an MCDF) and "Bard" (a design, saved frozen).</summary>
    private static SceneRecord Scene(SceneLinks? yourLinks = null) => new(new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), SavedIn, 2, SavedOrigin,
        [
            new SceneActor(YouScene, true, "Hero", Vector3.Zero, 0, YourModel, Pose(), Look(), Links: yourLinks, Expressions: YourWeights),
            new SceneActor(OneScene, false, "Actor 2", new Vector3(2, 0, 1), 1, null, Pose(), Look(), Hidden: true,
                Links: new SceneLinks(Collection, Design, Profile, "AAEC", new SceneMcdf("one.mcdf", 4096))),
            new SceneActor(TwoScene, false, "Bard", new Vector3(-2, 0, 1), -1, null, Pose(), Look(), Links: new SceneLinks(null, Design, null, null, null),
                Frozen: true),
        ],
        [new ScenePropEntry(Guid.NewGuid(), new PropRecord("Sword", new PropModel(201, 5, 1), 3, 0, new ActorTransform(new Vector3(1, 0, 1), Quaternion.Identity, Vector3.One)))],
        [new SceneLightEntry(Guid.NewGuid(), new LightRecord("Key", LightDefaults.For((uint)LightShapeId.PointLight)!.Value with { Position = new Vector3(0, 2, 0) }))],
        [
            new SceneCameraEntry(Guid.NewGuid(), Camera("Close"), OneScene, Current: true),
            new SceneCameraEntry(Guid.NewGuid(), Camera("Wide"), YouScene),
            new SceneCameraEntry(Guid.NewGuid(), Camera("Lost"), Guid.NewGuid()),
        ],
        new EnvironmentRecord(new EnvironmentTime(600, 3), 2, [], true), []);

    private static SceneFrame Here() => ScenePlacement.OutOf(new SceneOrigin(YouAt, YourYaw));

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;

    private static bool Has(IEnumerable<string> items, string part) => items.Any(item => item.Contains(part, StringComparison.Ordinal));

    static void Order()
    {
        var rig = new Rig();
        rig.SpawnOld();
        var before = rig.Calls.Count;
        Assertions.Require(rig.Start(Scene(), SceneLoadOptions.Default with { Replace = true }) == null, "order: the load starts" + rig.Log);
        var ticks = rig.Run();
        var report = rig.Loader.Report;
        Assertions.Check(report.Stage == SceneLoadStage.Done && report.Problem == null && report.Stages.Select(stage => stage.Stage).SequenceEqual(
                [SceneLoadStage.Replacing, SceneLoadStage.Spawning, SceneLoadStage.Linking, SceneLoadStage.Looking, SceneLoadStage.Posing, SceneLoadStage.Placing]),
            $"order: every stage runs once, in order, and the load is done in {ticks} ticks ({string.Join(", ", report.Stages)})");
        var calls = rig.Since(before);
        string[] steps =
        [
            "delete 202", "delete props", "delete lights", "delete cameras", "spawn 201", "place 202", "rename 203 Bard", "collection 202 Duo", "glamourer apply 202 AAEC",
            "profile apply 202", "mcdf apply 202", "look 203 redraw=True", "hidden 202 True", "pose 201", "freeze 203", "stop watching", "prop Sword", "light Key",
            "camera Wide", "camera Close", "environment",
        ];
        var at = steps.Select(step => Array.FindIndex(calls, call => call.StartsWith(step, StringComparison.Ordinal))).ToArray();
        Assertions.Check(at.All(index => index >= 0) && at.Zip(at.Skip(1)).All(pair => pair.First < pair.Second),
            $"order: replace, spawns, placement, links, MCDF, looks, hidden, poses and freezes, then props, lights, cameras (the current last) and the environment ({string.Join(",", at)})" +
            Detail(calls));
        var posed = Array.IndexOf(calls, "pose 203");
        Assertions.Check(posed >= 0 && posed + 1 < calls.Length && calls[posed + 1] == "freeze 203" && calls.Count(call => call.StartsWith("freeze ", StringComparison.Ordinal)) == 1,
            "order: the actor saved frozen is frozen right after its pose, and no other actor is" + Detail(calls));
        Assertions.Check(calls.Count(call => call.StartsWith("pose ", StringComparison.Ordinal)) == 3 && calls.Count(call => call.StartsWith("spawn ", StringComparison.Ordinal)) == 2,
            "order: two spawns made, three actors posed (You and both spawns), each once" + Detail(calls));
        Assertions.Check(rig.Loader.Actors.Select(actor => actor.ObjectIndex).SequenceEqual([201, 202, 203]) && rig.Spawns.Count == 2,
            "order: the load lists 201 and its two new spawns; the old spawn is gone");
        Assertions.Check(Has(report.Done, "Replace: deleted 1 spawned actor, 2 props, 1 light and 2 cameras.") && Has(report.LeftOut, "skipped its design \"Red dress\" because its saved Glamourer state"),
            $"order: the report says what Replace deleted, and the design the Glamourer state won over ({string.Join(" / ", report.LeftOut)})");
        // The scene's "Lost" camera orbits an actor that isn't in it.
        Assertions.Check(!rig.Loader.Whole, "whole: a load that left something out isn't whole");
        var all = new Rig();
        var scene = Scene();
        Assertions.Require(all.Start(scene with { Cameras = [.. scene.Cameras.Where(camera => camera.Camera.Name != "Lost")], Environment = null }, SceneLoadOptions.Default) == null, "whole: the load starts");
        var early = all.Loader.Whole;
        all.Run();
        Assertions.Check(!early && all.Loader.Whole && all.Loader.Report.LeftOut.Count == 1,
            $"whole: a load is whole once done, a design skipped for its Glamourer state aside ({string.Join(" / ", all.Loader.Report.LeftOut)})");
        var part = new Rig();
        part.Start(scene with { Cameras = [] }, new SceneLoadOptions(SceneLoadOptions.Default.Parts & ~SceneParts.Lights));
        part.Run();
        Assertions.Check(part.Loader.Report.Stage == SceneLoadStage.Done && !part.Loader.Whole, "whole: a load without the lights isn't whole");
        Assertions.Check(!calls.Contains("look 201 redraw=False") && !calls.Any(call => call.StartsWith("look 202", StringComparison.Ordinal)),
            "order: your look isn't applied unless ticked, and a spawn whose MCDF went on keeps it, not its .chara" + Detail(calls));
        var more = rig.Calls.Count;
        rig.Ticks(30);
        Assertions.Check(rig.Calls.Skip(more).All(call => !call.StartsWith("camera", StringComparison.Ordinal) && !call.StartsWith("pose", StringComparison.Ordinal) &&
                                                          !call.StartsWith("spawn", StringComparison.Ordinal)),
            "order: a finished load makes no call more");
    }

    /// <summary>
    /// A GPose Together member's spawn saved under the member's name (G4a, <see cref="SceneActor.Player"/>): renamed as a player character's,
    /// and named "Actor N" (its place in the scene) in what the load lists while Hide player names is on; by the name with it off.
    /// </summary>
    static void PlayerNames()
    {
        var scene = Scene();
        scene = scene with { Actors = [scene.Actors[0], scene.Actors[1], scene.Actors[2] with { Name = "Bea Rivers", Player = true }] };
        var hidden = new Rig();
        hidden.Game.HidePlayerNames = true;
        hidden.Start(scene);
        hidden.Run();
        var report = hidden.Loader.Report;
        var lines = report.Done.Concat(report.LeftOut).ToList();
        Assertions.Check(hidden.Calls.Contains("rename 203 Bea Rivers (player)") && hidden.Calls.Contains("rename 201 Hero"),
            "player names: the member's name comes back marked a player's; an ordinary rename isn't" + hidden.Log);
        Assertions.Check(Has(lines, "Spawned Actor 3 as") && lines.Any(line => line.StartsWith("Actor 3: ", StringComparison.Ordinal)) && lines.All(line => !line.Contains("Bea", StringComparison.Ordinal)),
            $"player names: with Hide player names on the load lists it as Actor 3, never by the name ({string.Join(" / ", lines)})");
        var shown = new Rig();
        shown.Start(scene);
        shown.Run();
        Assertions.Check(Has(shown.Loader.Report.Done, "Spawned Bea Rivers as") && shown.Calls.Contains("rename 203 Bea Rivers (player)"),
            "player names: with it off the load lists it by the name");
        Assertions.Check(SceneLoads.Label(scene.Actors[2], 3, true) == "Actor 3" && SceneLoads.Label(scene.Actors[1], 2, true) == "Actor 2" &&
                         SceneLoads.Label(scene.Actors[0], 1, true) == "Hero" && SceneLoads.Label(scene.Actors[2], 3, false) == "Bea Rivers",
            "player names: only a player's name is masked");
    }

    static void Placement()
    {
        var rig = new Rig();
        rig.Start(Scene());
        rig.Run();
        var here = Here();
        var scene = Scene();
        Assertions.Check(rig.Game.Placed.TryGetValue(202, out var one) && Near(one.Spot, here.Point(scene.Actors[1].Spot)) && MathF.Abs(one.Yaw - here.Facing(1)) < 1e-4f &&
                         rig.Game.Placed.TryGetValue(203, out var two) && Near(two.Spot, here.Point(scene.Actors[2].Spot)),
            "here: each spawn is placed at its saved spot and yaw turned and moved by your character's grounded spot and yaw now");
        Assertions.Check(!rig.Game.Placed.ContainsKey(201), "here: your character is never placed");
        Assertions.Check(rig.Game.Models.TryGetValue(201, out var model) && model is { } value && Near(value.Position, here.Model(YourModel).Value.Position) &&
                         value.Scale == YourModel.Value.Scale && rig.Game.Models[202] == null,
            "here: your model transform goes on in the frame; a spawn with none gets its pose only");
        Assertions.Check(rig.Game.Expressions[201] == YourWeights && rig.Game.Expressions[202] == null,
            "expressions: your saved weights go on with your pose; a spawn without any gets none");
        Assertions.Check(rig.Calls.Contains("rename 201 Hero") && rig.Calls.Contains("rename 203 Bard") && !rig.Calls.Any(call => call.StartsWith("rename 202", StringComparison.Ordinal)),
            "names: a saved rename comes back, You's too; an \"Actor N\" name gives none");
        Assertions.Check(rig.Calls.Contains("hidden 202 True") && !rig.Calls.Contains("hidden 203 True"), "hidden: a spawn saved hidden is hidden again");

        var saved = new Rig();
        saved.Start(Scene(), SceneLoadOptions.Default with { WhereSaved = true });
        saved.Run();
        var back = ScenePlacement.OutOf(SavedOrigin);
        Assertions.Check(saved.Game.Placed.TryGetValue(202, out var at) && Near(at.Spot, back.Point(scene.Actors[1].Spot)) && saved.Loader.Report.Warning == null,
            "where saved: in the saved territory a spawn goes back to its world spot, with no warning");

        // An older file: every actor had a Companion key, a spawn's minion, mount or ornament in it. The spawn still loads, with a note.
        // Its actors only: this rig's cameras and folders hold parts a file can't (a camera orbiting no actor).
        var written = SceneRecords.Write(scene with { Cameras = [], Folders = [] }, out var unwritten);
        Assertions.Check(written != null, $"old companion: the scene writes ({unwritten})");
        if (written == null)
            return;
        var root = JsonNode.Parse(written)!.AsObject();
        root["Actors"]![0]!.AsObject()["Companion"] = null;
        root["Actors"]![1]!.AsObject()["Companion"] = new JsonObject { ["Kind"] = "Mount", ["Id"] = 12 };
        var old = SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
        Assertions.Check(unwritten == null && old is { Scene.Actors.Count: 3, Problem: null } && old.LeftOut.Count == 1 &&
                         old.LeftOut[0] == $"{scene.Actors[1].Name}'s mount isn't restored: companions are no longer spawned.",
            $"old companion: the file reads whole, one note for the spawn that had a mount ({string.Join(" / ", old.LeftOut)})");
        var mounted = new Rig();
        Assertions.Check(mounted.Loader.Start(old, Folder, SceneLoadOptions.Default) == null, "old companion: the load starts");
        mounted.Run();
        Assertions.Check(mounted.Calls.Contains("spawn 201 Pose One") && mounted.Calls.Contains("place 202") &&
                         Has(mounted.Loader.Report.LeftOut, "mount isn't restored: companions are no longer spawned") &&
                         mounted.Loader.Report.Stage == SceneLoadStage.Done,
            "old companion: the spawn is made and placed, the note is in the load's report" + mounted.Log);
    }

    static void LinksOnSpawnsOnly()
    {
        // A file could hold links on You: none goes on 201, whatever is ticked.
        var rig = new Rig();
        rig.Start(Scene(new SceneLinks(Collection, Design, Profile, "AAEC", new SceneMcdf("one.mcdf", 4096))), new SceneLoadOptions(SceneParts.All));
        rig.Run();
        var on201 = rig.Calls.Where(call => call.Split(' ') is [_, "201", ..] or [_, _, "201", ..]).ToList();
        Assertions.Check(on201.All(call => call.StartsWith("spawn 201 ", StringComparison.Ordinal) || call is "rename 201 Hero" or "look 201 redraw=False" || call.StartsWith("pose 201", StringComparison.Ordinal)),
            $"201: only a clone source, its rename, its look (ticked) and its pose; no collection, design, state, profile, MCDF or placement ({string.Join(" | ", on201)})");
        Assertions.Check(!rig.Calls.Any(call => call is "glamourer apply 201 AAEC" || call.StartsWith("assign 201", StringComparison.Ordinal) ||
                                                 call.StartsWith("profile apply 201", StringComparison.Ordinal) || call.StartsWith("collection 201", StringComparison.Ordinal) ||
                                                 call.StartsWith("mcdf apply 201", StringComparison.Ordinal) || call.StartsWith("glamourer design 201", StringComparison.Ordinal)),
            "201: never a plugin write" + rig.Log);
        Assertions.Check(rig.Calls.Contains("look 201 redraw=False"), "201: its look, when ticked, goes on without a redraw");
        Assertions.Check(rig.Calls.Contains("glamourer design 203 D") && rig.Calls.Contains("collection 202 Duo") && rig.Calls.Contains("glamourer apply 202 AAEC") &&
                         rig.Calls.Any(call => call.StartsWith("profile apply 202", StringComparison.Ordinal)),
            "spawns: the collection, the state (or the design without one) and the profile go on the new spawns" + rig.Log);
        Assertions.Check(rig.Game.Reads.Count == 1 && rig.Calls.Contains("mcdf apply 202"), "spawns: the MCDF is read once, for the spawn only");
    }

    static void WaitsHold()
    {
        var rig = new Rig();
        rig.Game.Busy.Add(202);
        rig.Start(Scene());
        rig.RunUntil(() => rig.Loader.Stage == SceneLoadStage.Linking);
        rig.Ticks(200);
        Assertions.Check(rig.Loader.Stage == SceneLoadStage.Linking && !rig.Calls.Any(call => call.StartsWith("look ", StringComparison.Ordinal)),
            "wait: a spawn redrawing holds the links' stage; no look goes on yet");
        rig.Game.Busy.Clear();
        var held = rig.RunUntil(() => rig.Loader.Stage != SceneLoadStage.Linking);
        Assertions.Check(held >= SceneLoader.QuietFrames && held <= SceneLoader.QuietFrames + 1,
            $"wait: once the redraw ends, the stage ends after {SceneLoader.QuietFrames} quiet frames ({held})");

        var poses = new Rig();
        poses.Game.Unready.Add(203);
        poses.Start(Scene());
        poses.RunUntil(() => poses.Loader.Stage == SceneLoadStage.Posing);
        poses.Ticks(5);
        Assertions.Check(poses.Loader.Stage == SceneLoadStage.Posing && poses.Calls.Contains("pose 201") && !poses.Calls.Contains("pose 203"),
            "wait: a pose waits for its copies; the others go on meanwhile");
        poses.Game.Unready.Clear();
        poses.Ticks(1);
        Assertions.Check(poses.Calls.Contains("pose 203") && poses.Loader.Stage == SceneLoadStage.Placing, "wait: the pose goes on once its copies are there");

        var retry = new Rig();
        retry.Game.Retries = 3;
        retry.Start(Scene());
        retry.Run();
        Assertions.Check(retry.Calls.Count(call => call.StartsWith("pose ", StringComparison.Ordinal)) == 3 && retry.Loader.Report.Stage == SceneLoadStage.Done,
            "wait: a pose asked to retry (a gesture open) is tried again next frame, once applied");

        var spawned = new Rig();
        spawned.Start(Scene());
        spawned.RunUntil(() => spawned.Loader.Stage != SceneLoadStage.Spawning);
        Assertions.Check(spawned.Spawns.Views.All(view => view.Settled) && spawned.Calls.IndexOf("place 202") > spawned.Calls.FindLastIndex(call => call.StartsWith("clear offset 202", StringComparison.Ordinal)),
            "wait: a spawn is placed only once settled (drawn, its offset cleared)" + spawned.Log);
    }

    static void WaitCaps()
    {
        var rig = new Rig();
        rig.Game.Busy.Add(203);
        rig.Start(Scene());
        rig.RunUntil(() => rig.Loader.Stage == SceneLoadStage.Linking);
        var linking = rig.RunUntil(() => rig.Loader.Stage != SceneLoadStage.Linking, SceneLoader.LinkFrames + 50);
        Assertions.Check(linking == SceneLoader.LinkFrames + 1 && Has(rig.Loader.Report.LeftOut, "Bard: the plugin links' redraws took too long"),
            $"cap: a redraw that never ends lets the links' stage go on after {SceneLoader.LinkFrames} frames, listed ({linking})");
        var looking = rig.RunUntil(() => rig.Loader.Stage != SceneLoadStage.Looking, SceneLoader.LookFrames + 50);
        Assertions.Check(looking == SceneLoader.LookFrames + 1 && rig.Loader.Stage == SceneLoadStage.Posing, $"cap: the looks' wait too ({looking})");
        rig.Run();
        Assertions.Check(rig.Loader.Report.Stage == SceneLoadStage.Done && rig.Calls.Contains("prop Sword"), "cap: the load still ends with the rest in");

        var poses = new Rig();
        poses.Game.Unready.Add(202);
        poses.Start(Scene());
        poses.RunUntil(() => poses.Loader.Stage == SceneLoadStage.Posing);
        var posing = poses.RunUntil(() => poses.Loader.Stage != SceneLoadStage.Posing, 500);
        Assertions.Check(posing == SceneLoader.PoseFrames + 1 && !poses.Calls.Contains("pose 202") && Has(poses.Loader.Report.LeftOut, "Actor 2: its pose wasn't applied"),
            $"cap: a pose whose copies never come is listed after {SceneLoader.PoseFrames} frames ({posing})");

        var reading = new Rig();
        reading.Game.ReadsDone = false;
        reading.Start(Scene());
        reading.Run();
        Assertions.Check(reading.Game.Reads.Single().Drops > 0 && Has(reading.Loader.Report.LeftOut, "its MCDF took too long to read") && reading.Calls.Contains("look 202 redraw=True"),
            "cap: an MCDF read that never ends is dropped after the links' cap, and the spawn takes its .chara look");

        var undrawn = new Rig();
        // The spawns never step on (their own caps draw them anyway by ~120 frames): the loader's own cap is the net.
        undrawn.Frozen = true;
        undrawn.Start(Scene());
        var spawning = undrawn.RunUntil(() => undrawn.Loader.Stage != SceneLoadStage.Spawning, SceneLoader.SpawnFrames + 50);
        Assertions.Check(spawning == SceneLoader.SpawnFrames + 1 && Has(undrawn.Loader.Report.LeftOut, "didn't load within 1500 frames") && !undrawn.Calls.Any(call => call.StartsWith("place", StringComparison.Ordinal)),
            $"cap: spawns not drawn in {SceneLoader.SpawnFrames} frames are listed and get nothing more ({spawning})");
        undrawn.Run();
        Assertions.Check(undrawn.Loader.Report.Stage == SceneLoadStage.Done && undrawn.Calls.Contains("pose 201") && !undrawn.Calls.Any(call => call is "pose 202" or "collection 202 Duo"),
            "cap: You is still posed; the undrawn spawns get no link and no pose");
        Assertions.Check(undrawn.Game.Reads.Single().Drops > 0 && !undrawn.Calls.Contains("mcdf apply 202"),
            "cap: with no spawn left for the links, the MCDF read is dropped, its folder with it");

        var gone = new Rig();
        gone.Start(Scene());
        gone.Ticks(1);
        gone.Spawner.Slots.Remove(2);
        gone.Run();
        Assertions.Check(Has(gone.Loader.Report.LeftOut, "Actor 2: it was gone before it loaded") && !gone.Calls.Any(call => call is "place 202" or "pose 202" or "collection 202 Duo" or "mcdf apply 202") && gone.Game.Reads.Single().Drops > 0 &&
                         gone.Calls.Contains("pose 203") && gone.Loader.Report.Stage == SceneLoadStage.Done,
            "gone: a spawn that goes before it settles is listed and gets nothing more; the other goes on" + gone.Log);

        var lingering = new Rig();
        lingering.SpawnOld();
        lingering.Game.Lingering.Add(202);
        lingering.Start(Scene(), SceneLoadOptions.Default with { Replace = true });
        var replacing = lingering.RunUntil(() => lingering.Loader.Stage != SceneLoadStage.Replacing, 500);
        Assertions.Check(replacing == SceneLoader.ReplaceFrames + 1 && Has(lingering.Loader.Report.LeftOut, "1 deleted actor still hadn't gone"),
            $"cap: Replace waits for the deleted spawns to leave the tracker, at most {SceneLoader.ReplaceFrames} frames ({replacing})");
        var waited = new Rig();
        waited.SpawnOld();
        waited.Game.Lingering.Add(202);
        waited.Start(Scene(), SceneLoadOptions.Default with { Replace = true });
        waited.Ticks(10);
        var spawnsBefore = waited.Calls.Count(call => call.StartsWith("spawn ", StringComparison.Ordinal));
        waited.Game.Lingering.Clear();
        waited.Ticks(2);
        Assertions.Check(spawnsBefore == 0 && waited.Calls.Count(call => call.StartsWith("spawn ", StringComparison.Ordinal)) == 2 && waited.Loader.Stage == SceneLoadStage.Spawning, "wait: no spawn is made while a deleted one is still tracked");
    }

    static void CancelAtEachStage()
    {
        foreach (var stage in new[] { SceneLoadStage.Replacing, SceneLoadStage.Spawning, SceneLoadStage.Linking, SceneLoadStage.Looking, SceneLoadStage.Posing, SceneLoadStage.Placing })
        {
            var rig = new Rig();
            rig.SpawnOld();
            if (stage == SceneLoadStage.Replacing)
                rig.Game.Lingering.Add(202);
            if (stage == SceneLoadStage.Linking)
                rig.Game.ReadsDone = false;
            rig.Start(Scene(), SceneLoadOptions.Default with { Replace = true });
            rig.RunUntil(() => rig.Loader.Stage == stage);
            rig.Ticks(stage is SceneLoadStage.Placing or SceneLoadStage.Posing ? 0 : 1);
            var at = rig.Calls.Count;
            var spawnsThen = rig.Spawns.Count;
            Assertions.Require(rig.Loader.Stage == stage, $"cancel: the load is at {stage} ({rig.Loader.Stage})");
            Assertions.Check(rig.Loader.Cancel() && !rig.Loader.Running && rig.Loader.Report is { Stage: SceneLoadStage.Cancelled, Problem: "Cancelled" } report &&
                             report.Stages[^1].Stage == stage && Has(report.LeftOut, "Cancelled: "),
                $"cancel at {stage}: the load ends, the stage timed, the rest listed ({string.Join(" / ", rig.Loader.Report.LeftOut)})");
            rig.Ticks(20);
            var after = rig.Since(at);
            Assertions.Check(after.All(call => call is "stop watching" or "mcdf drop" || call.StartsWith("clear offset", StringComparison.Ordinal) ||
                                               call.StartsWith("draw ", StringComparison.Ordinal) || call.StartsWith("glamourer", StringComparison.Ordinal) ||
                                               call.StartsWith("profile", StringComparison.Ordinal) || call.StartsWith("assign", StringComparison.Ordinal)) &&
                             !after.Any(call => call.StartsWith("delete", StringComparison.Ordinal)) && rig.Spawns.Count == spawnsThen,
                $"cancel at {stage}: no load call follows, and what is done stays (no delete)" + Detail(after));
            Assertions.Check(!rig.Loader.Cancel(), $"cancel at {stage}: a second cancel does nothing");
            if (stage == SceneLoadStage.Linking)
                Assertions.Check(rig.Game.Reads.Single().Drops > 0, "cancel at Linking: the MCDF read not applied is dropped");
        }
    }

    static void ReplaceDeletesOursOnly()
    {
        var rig = new Rig();
        rig.SpawnOld();
        rig.Start(Scene(), SceneLoadOptions.Default with { Replace = true });
        rig.Run();
        var deletes = rig.Calls.Where(call => call.StartsWith("delete ", StringComparison.Ordinal)).ToList();
        Assertions.Check(deletes.SequenceEqual(["delete 202", "delete props", "delete lights", "delete cameras"]),
            $"replace: only our spawn, our props, our lights and our cameras are deleted; never 201 or another plugin's actor (240) ({string.Join(", ", deletes)})");
        Assertions.Check(rig.Spawner.Slots.ContainsKey(40) && !rig.Calls.Any(call => call.Contains(" 240", StringComparison.Ordinal)), "replace: the other plugin's actor is untouched");
        Assertions.Check(!Has(rig.Loader.Report.LeftOut, "cameras weren't deleted"), "replace: the cameras going is no left-out line");

        var refused = new Rig();
        refused.SpawnOld();
        refused.Game.CamerasRefused = "A cutscene plays.";
        refused.Start(Scene(), SceneLoadOptions.Default with { Replace = true });
        refused.Run();
        Assertions.Check(Has(refused.Loader.Report.LeftOut, "Replace: the cameras weren't deleted: A cutscene plays") &&
                         Has(refused.Loader.Report.Done, "1 light and 0 cameras") && refused.Loader.Report.Stage == SceneLoadStage.Done,
            "replace: cameras that can't go are listed with why, and the load goes on" + refused.Log);

        var keep = new Rig();
        keep.SpawnOld();
        keep.Start(Scene());
        keep.Run();
        Assertions.Check(!keep.Calls.Any(call => call.StartsWith("delete", StringComparison.Ordinal)) && keep.Spawns.Count == 3 && keep.Loader.Report.Stages[0].Stage == SceneLoadStage.Spawning,
            "keep: nothing is deleted, the scene's spawns are added to ours");
    }

    static void TerritoryRules()
    {
        var rig = new Rig();
        rig.Game.Territory = Elsewhere;
        var refused = rig.Start(Scene(), SceneLoadOptions.Default with { WhereSaved = true });
        Assertions.Check(refused != null && refused.Contains("zone", StringComparison.Ordinal) && !rig.Loader.Running && rig.Calls.Count == 0,
            $"where saved: refused in another territory, before any call ({refused})");
        Assertions.Check(rig.Start(Scene()) == null && rig.Loader.Report.Warning is { } warning && warning.Contains("another zone", StringComparison.Ordinal),
            "here: another territory loads with a warning");
        rig.Run();
        Assertions.Check(rig.Loader.Report is { Stage: SceneLoadStage.Done, Warning: not null }, "here: the warning stays on the report");
        var zero = new Rig();
        zero.Game.Territory = 0;
        Assertions.Check(zero.Start(Scene() with { Territory = 0 }, SceneLoadOptions.Default with { WhereSaved = true }) != null, "where saved: never with territory 0");
    }

    static void BoneLinksRemap()
    {
        // The light on the spawn's hand, the prop on your head: each attached again on the actor loaded for its scene id.
        var scene = Scene();
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f);
        scene = scene with
        {
            Lights = [scene.Lights[0] with { Light = scene.Lights[0].Light with { Link = new BoneLinkRecord(OneScene, "j_te_r", new Vector3(0, 0.5f, 0), turn) } }],
            Props = [scene.Props[0] with { Prop = scene.Props[0].Prop with { Link = new BoneLinkRecord(YouScene, "j_kao", Vector3.Zero, Quaternion.Identity) } }],
        };
        var rig = new Rig();
        rig.Start(scene);
        rig.Run();
        Assertions.Check(rig.Calls.Contains("attach light 1 202 j_te_r") && rig.Calls.Contains("attach prop 1 201 j_kao") &&
                         rig.Calls.IndexOf("attach prop 1 201 j_kao") == rig.Calls.IndexOf("prop Sword") + 1 &&
                         rig.Calls.IndexOf("attach light 1 202 j_te_r") == rig.Calls.IndexOf("light Key") + 1,
            "bone links: each light and prop made is attached right away to the actor loaded for its scene id" + rig.Log);
        Assertions.Check(Has(rig.Loader.Report.Done, "Light 'Key' is attached to j_te_r again") && Has(rig.Loader.Report.Done, "Prop 'Sword' is attached to j_kao again"),
            $"bone links: the report says what follows which bone ({string.Join(" / ", rig.Loader.Report.Done)})");

        // Without the actors part the spawn isn't loaded: the light stays where the scene put it, listed; You's prop still attaches.
        var lightsOnly = new Rig();
        lightsOnly.Start(scene, SceneLoadOptions.Default with { Parts = SceneParts.Lights | SceneParts.Props });
        lightsOnly.Run();
        Assertions.Check(!lightsOnly.Calls.Any(call => call.StartsWith("attach light", StringComparison.Ordinal)) && lightsOnly.Calls.Contains("attach prop 1 201 j_kao") &&
                         Has(lightsOnly.Loader.Report.LeftOut, "Light 'Key' was attached to an actor that wasn't loaded"),
            $"bone links: one whose actor wasn't loaded is listed and not attached ({string.Join(" / ", lightsOnly.Loader.Report.LeftOut)})" + lightsOnly.Log);

        var refused = new Rig();
        refused.Game.AttachRefused = "it isn't tracked any more";
        refused.Start(scene);
        refused.Run();
        Assertions.Check(Has(refused.Loader.Report.LeftOut, "Light 'Key' couldn't be attached to j_te_r: it isn't tracked any more") && refused.Loader.Report.Stage == SceneLoadStage.Done,
            "bone links: an attach the game refuses is listed and the load goes on");
    }

    /// <summary>P9.6: a camera's tracked bones go to the actor loaded for their scene id; an id with no actor loaded tracks nothing, listed.</summary>
    static void TrackRemap()
    {
        var scene = Scene();
        var bones = new CameraTrackLink(CameraTrackMode.Aim, null, ["j_kao"]);
        var rig = new Rig();
        rig.Start(scene with
        {
            Cameras =
            [
                scene.Cameras[0] with { Track = OneScene, Camera = scene.Cameras[0].Camera with { Track = bones } },
                scene.Cameras[1],
                scene.Cameras[2] with { Track = Guid.NewGuid(), Camera = scene.Cameras[2].Camera with { Track = bones } },
            ],
        });
        rig.Run();
        Assertions.Check(rig.Calls.Contains("camera Close orbit=202 track=202") && rig.Calls.Contains("camera Wide orbit=201") && rig.Calls.Contains("camera Lost orbit=none"),
            "track: a camera tracks the bones of the actor loaded for its scene id; an unknown id tracks none" + rig.Log);
        Assertions.Check(Has(rig.Loader.Report.LeftOut, "Camera 'Lost' tracked an actor that wasn't loaded") &&
                         !Has(rig.Loader.Report.LeftOut, "Camera 'Close' tracked"), "track: one with no actor is listed, the other isn't");
    }

    static void OrbitRemap()    {
        var rig = new Rig();
        rig.Start(Scene());
        rig.Run();
        Assertions.Check(rig.Calls.Contains("camera Close orbit=202") && rig.Calls.Contains("camera Wide orbit=201") && rig.Calls.Contains("camera Lost orbit=none"),
            "orbit: a camera orbits the actor loaded for its scene id; You's goes to 201; an unknown id orbits none" + rig.Log);
        Assertions.Check(Has(rig.Loader.Report.LeftOut, "Camera 'Lost' orbited an actor that wasn't loaded"), "orbit: one with no actor is listed");
        Assertions.Check(rig.Calls.FindLastIndex(call => call.StartsWith("camera", StringComparison.Ordinal)) == rig.Calls.IndexOf("camera Close orbit=202") &&
                         !rig.Calls.Any(call => call.StartsWith("select", StringComparison.Ordinal)),
            "cameras: the scene's current camera is loaded last, so it stays current");
        Assertions.Check(SceneLoads.Orbit(null, new Dictionary<Guid, ActorId> { [OneScene] = new(202, 1) }) == null &&
                         SceneLoads.Orbit(OneScene, new Dictionary<Guid, ActorId> { [OneScene] = new(202, 1) }) == new ActorId(202, 1),
            "orbit: the pure remap");

        var noCurrent = new Rig();
        var scene = Scene();
        noCurrent.Start(scene with { Cameras = [.. scene.Cameras.Select(camera => camera with { Current = false })] });
        noCurrent.Run();
        Assertions.Check(noCurrent.Calls.Contains("select 0"), "cameras: with none current in the scene, the default camera is current again");

        var noSpawns = new Rig();
        noSpawns.Start(Scene(), SceneLoadOptions.Default with { Parts = SceneParts.Cameras });
        noSpawns.Run();
        Assertions.Check(noSpawns.Calls.Contains("camera Close orbit=none") && noSpawns.Calls.Contains("camera Wide orbit=201") && !noSpawns.Calls.Any(call => call.StartsWith("spawn", StringComparison.Ordinal)),
            "orbit: without the actors part, a spawn's camera orbits none and You's still 201");
    }

    static void McdfFallback()
    {
        var right = new Rig();
        right.Start(Scene());
        right.Run();
        Assertions.Check(right.Game.Reads.Single().Path == Path.Combine(Folder, "one.mcdf") && right.Calls.Contains("mcdf apply 202") && !right.Calls.Contains("look 202 redraw=True") &&
                         Has(right.Loader.Report.Done, "applied its MCDF one.mcdf") && Has(right.Loader.Report.Done, "its look comes from its MCDF file"),
            "mcdf: a file of the saved name and size beside the scene goes on, and its look is the MCDF's" + right.Log);

        var late = new Rig();
        late.Game.ReadsDone = false;
        late.Start(Scene());
        late.RunUntil(() => late.Loader.Stage == SceneLoadStage.Linking);
        late.Ticks(100);
        var held = late.Loader.Stage == SceneLoadStage.Linking;
        late.Game.ReadsDone = true;
        late.Run();
        Assertions.Check(held && late.Calls.Contains("mcdf apply 202") && !late.Calls.Contains("look 202 redraw=True") && late.Game.Reads.Single().Drops == 0,
            "mcdf: the links' stage waits for a read still under way and applies it once read" + late.Log);

        var wrong = new Rig();
        wrong.Game.Sizes[Path.Combine(Folder, "one.mcdf")] = 100;
        wrong.Start(Scene());
        wrong.Run();
        Assertions.Check(wrong.Game.Reads.Count == 0 && wrong.Calls.Contains("look 202 redraw=True") && Has(wrong.Loader.Report.LeftOut, "is 100 bytes, but was 4096 bytes when saved"),
            "mcdf: another size isn't read; the spawn takes its .chara look, listed");

        var missing = new Rig();
        missing.Game.Sizes.Clear();
        missing.Start(Scene());
        missing.Run();
        Assertions.Check(missing.Game.Reads.Count == 0 && missing.Calls.Contains("look 202 redraw=True") && Has(missing.Loader.Report.LeftOut, "one.mcdf isn't next to the scene file"),
            "mcdf: a missing file: the .chara look, listed");

        var unread = new Rig();
        unread.Game.ReadProblem = "The file is damaged.";
        unread.Start(Scene());
        unread.Run();
        Assertions.Check(unread.Game.Reads.Single().Drops > 0 && !unread.Calls.Contains("mcdf apply 202") && unread.Calls.Contains("look 202 redraw=True") &&
                         Has(unread.Loader.Report.LeftOut, "couldn't read its MCDF one.mcdf (The file is damaged)"),
            "mcdf: a read that fails is dropped; the .chara look, listed");

        var refused = new Rig();
        refused.Game.ApplyFails = true;
        refused.Start(Scene());
        refused.Run();
        Assertions.Check(refused.Calls.Contains("mcdf apply 202") && refused.Calls.Contains("look 202 redraw=True") && Has(refused.Loader.Report.LeftOut, "couldn't apply its MCDF"),
            "mcdf: one that doesn't go on: the .chara look, listed");

        var noFolder = new Rig();
        noFolder.Start(Scene(), folder: null);
        noFolder.Run();
        Assertions.Check(noFolder.Game.Reads.Count == 0 && Has(noFolder.Loader.Report.LeftOut, "folder is unknown"), "mcdf: no folder, no look-up");

        var noLinks = new Rig();
        noLinks.Start(Scene(), SceneLoadOptions.Default with { Parts = SceneLoadOptions.Default.Parts & ~SceneParts.Links });
        noLinks.Run();
        Assertions.Check(noLinks.Game.Reads.Count == 0 && noLinks.Calls.Contains("look 202 redraw=True") && !noLinks.Calls.Any(call => call.StartsWith("collection", StringComparison.Ordinal)),
            "mcdf: without the links part nothing is read or linked; the .chara looks go on");
    }

    private const string Moved = @"D:\Moved\renamed.mcdf";

    /// <summary>P9.4's classification: beside the scene found, missing or of another size; a pick that is there read whatever its name and size; ignored only while nothing is beside.</summary>
    static void McdfChecks()
    {
        var mcdf = new SceneMcdf("a.mcdf", 10);
        var beside = Path.Combine(Folder, "a.mcdf");
        Func<string, long?> Disk(long? besideSize, long? movedSize) => path => path == beside ? besideSize : path == Moved ? movedSize : null;

        Assertions.Check(SceneLoads.McdfCheck(Folder, mcdf, null, Disk(10, null)) == new SceneMcdfCheck(SceneMcdfStatus.Found, beside, null, null),
            "mcdf check: the saved name and size beside the scene is found, its path read");
        Assertions.Check(SceneLoads.McdfCheck(Folder, mcdf, null, Disk(null, 10)) == new SceneMcdfCheck(SceneMcdfStatus.Missing, null, "a.mcdf isn't next to the scene file", null) &&
                         SceneLoads.McdfCheck(null, mcdf, null, Disk(10, null)) is { Status: SceneMcdfStatus.Missing, Path: null, Problem: { } unknown } && unknown.Contains("folder is unknown", StringComparison.Ordinal),
            "mcdf check: nothing beside the scene, or no folder to look in, is missing");
        Assertions.Check(SceneLoads.McdfCheck(Folder, mcdf, null, Disk(11, null)) ==
                         new SceneMcdfCheck(SceneMcdfStatus.WrongSize, null, "a.mcdf next to the scene file is 11 bytes, but was 10 bytes when saved", null),
            "mcdf check: another size beside the scene is the wrong size, not read");
        Assertions.Check(SceneLoads.McdfPath(Folder, mcdf, Disk(11, null)) == (null, "a.mcdf next to the scene file is 11 bytes, but was 10 bytes when saved") &&
                         SceneLoads.McdfPath(Folder, mcdf, Disk(10, null)) == (beside, null),
            "mcdf path: unchanged by the picks");

        Assertions.Check(SceneLoads.McdfCheck(Folder, mcdf, Moved, Disk(null, 10)) == new SceneMcdfCheck(SceneMcdfStatus.Picked, Moved, null, null),
            "mcdf check: a pick that is there, of the saved size, is read with no note");
        Assertions.Check(SceneLoads.McdfCheck(Folder, mcdf, Moved, Disk(null, 99)) is { Status: SceneMcdfStatus.Picked, Path: Moved, Note: { } note } &&
                         note == "the picked MCDF, renamed.mcdf, is 99 bytes, but a.mcdf was 10 bytes when saved; using it anyway",
            "mcdf check: a pick of another size is still read, the size noted");
        Assertions.Check(SceneLoads.McdfCheck(Folder, mcdf, Moved, Disk(10, 99)).Path == Moved && SceneLoads.McdfCheck(null, mcdf, Moved, Disk(null, 10)).Status == SceneMcdfStatus.Picked,
            "mcdf check: a pick wins over the file found beside, and needs no scene folder");
        Assertions.Check(SceneLoads.McdfCheck(Folder, mcdf, Moved, Disk(10, null)) is { Status: SceneMcdfStatus.Found, Path: { } path, Note: { } gone } && path == beside &&
                         gone.Contains("is missing", StringComparison.Ordinal) &&
                         SceneLoads.McdfCheck(Folder, mcdf, Moved, Disk(null, null)) is { Status: SceneMcdfStatus.Missing, Note: not null },
            "mcdf check: a pick that isn't there is noted, and the file beside looked for");

        Assertions.Check(SceneLoads.McdfCheck(Folder, mcdf, SceneLoads.Ignore, Disk(null, null)) ==
                         new SceneMcdfCheck(SceneMcdfStatus.Ignored, null, "a.mcdf isn't next to the scene file", null) &&
                         SceneLoads.McdfCheck(Folder, mcdf, SceneLoads.Ignore, Disk(11, null)).Status == SceneMcdfStatus.Ignored,
            "mcdf check: an ignored one missing or of another size is ignored, with today's reason");
        Assertions.Check(SceneLoads.McdfCheck(Folder, mcdf, SceneLoads.Ignore, Disk(10, null)) == new SceneMcdfCheck(SceneMcdfStatus.Found, beside, null, null),
            "mcdf check: an ignored one found beside the scene after all is read");

        var scene = Scene(new SceneLinks(null, null, null, null, new SceneMcdf("one.mcdf", 4096)));
        var rows = SceneLoads.Mcdfs(scene, Folder, new Dictionary<Guid, string> { [YouScene] = Moved, [OneScene] = SceneLoads.Ignore }, _ => null);
        Assertions.Check(rows.Count == 1 && rows[0].Actor.Id == OneScene && rows[0].Check.Status == SceneMcdfStatus.Ignored &&
                         SceneLoads.Mcdfs(scene, Folder, null, _ => null).Single().Check.Status == SceneMcdfStatus.Missing,
            "mcdfs: each spawn with an MCDF, never You or a spawn without one, with its pick by scene actor id");
    }

    /// <summary>P9.4 in the loader: a pick read before the file beside the scene; absent, gone, ignored; the size note; never for You; only with the links.</summary>
    static void McdfPicks()
    {
        var beside = Path.Combine(Folder, "one.mcdf");
        var pick = new Dictionary<Guid, string> { [OneScene] = Moved };

        var moved = new Rig();
        moved.Game.Sizes.Clear();
        moved.Game.Sizes[Moved] = 4096;
        moved.Start(Scene(), picks: pick);
        moved.Run();
        Assertions.Check(moved.Game.Reads.Single().Path == Moved && moved.Calls.Contains("mcdf apply 202") && !moved.Calls.Contains("look 202 redraw=True") &&
                         Has(moved.Loader.Report.Done, "Actor 2: applied its MCDF renamed.mcdf") && !Has(moved.Loader.Report.LeftOut, "MCDF") &&
                         !Has(moved.Loader.Report.Done, "picked MCDF"),
            "pick: a moved file picked from another folder is read and goes on, named in the report; no size note at the saved size" + moved.Log);

        var over = new Rig();
        over.Game.Sizes[Moved] = 4096;
        over.Start(Scene(), picks: pick);
        over.Run();
        Assertions.Check(over.Game.Reads.Single().Path == Moved, "pick: read rather than the file found beside the scene");

        var other = new Rig();
        other.Game.Sizes.Clear();
        other.Game.Sizes[Moved] = 100;
        other.Start(Scene(), picks: pick);
        other.Run();
        const string sizeNote = "Actor 2: the picked MCDF, renamed.mcdf, is 100 bytes, but one.mcdf was 4096 bytes when saved; using it anyway.";
        var on = other.Loader.Report.Done.ToList().FindIndex(line => line.StartsWith("Actor 2: applied its MCDF renamed.mcdf", StringComparison.Ordinal));
        Assertions.Check(other.Game.Reads.Single().Path == Moved && other.Calls.Contains("mcdf apply 202") && on >= 0 &&
                         other.Loader.Report.Done.ToList().IndexOf(sizeNote) == on + 1,
            "pick: another size skips the size check and is noted in the report, right after the line saying it is on" + other.Log);

        var unreadable = new Rig();
        unreadable.Game.Sizes.Clear();
        unreadable.Game.Sizes[Moved] = 100;
        unreadable.Game.ReadProblem = "The file is damaged.";
        unreadable.Start(Scene(), picks: pick);
        unreadable.Run();
        Assertions.Check(Has(unreadable.Loader.Report.LeftOut, "couldn't read its MCDF renamed.mcdf") && !Has(unreadable.Loader.Report.Done, "using it anyway") &&
                         !Has(unreadable.Loader.Report.LeftOut, "using it anyway") && unreadable.Calls.Contains("look 202 redraw=True"),
            "pick: one of another size that can't be read says so, with no note that it is used" + unreadable.Log);

        var none = new Rig();
        none.Start(Scene());
        none.Run();
        var absent = new Rig();
        absent.Game.Sizes[Moved] = 4096;
        // Bard has no MCDF: a pick for it is no pick for Actor 2.
        absent.Start(Scene(), picks: new Dictionary<Guid, string> { [TwoScene] = Moved });
        absent.Run();
        Assertions.Check(absent.Calls.SequenceEqual(none.Calls) && absent.Loader.Report.Done.SequenceEqual(none.Loader.Report.Done) &&
                         absent.Loader.Report.LeftOut.SequenceEqual(none.Loader.Report.LeftOut) && absent.Game.Reads.Single().Path == beside,
            "pick absent: the load is the same as without picks, the file beside read" + Detail(absent.Calls.Except(none.Calls)));

        var gone = new Rig();
        gone.Start(Scene(), picks: pick);
        gone.Run();
        Assertions.Check(gone.Game.Reads.Single().Path == beside && gone.Calls.Contains("mcdf apply 202") &&
                         Has(gone.Loader.Report.LeftOut, $"Actor 2: the picked MCDF, {Moved}, is missing, so the one next to the scene file is used."),
            "pick gone: listed, and the file beside the scene is read");
        var lost = new Rig();
        lost.Game.Sizes.Clear();
        lost.Start(Scene(), picks: pick);
        lost.Run();
        Assertions.Check(lost.Game.Reads.Count == 0 && lost.Calls.Contains("look 202 redraw=True") && Has(lost.Loader.Report.LeftOut, "is missing") &&
                         lost.Loader.Report.LeftOut.Contains("Actor 2: its MCDF wasn't loaded (one.mcdf isn't next to the scene file), so its .chara look is used instead."),
            "pick gone, nothing beside: the .chara look with today's line");

        var ignored = new Rig();
        ignored.Game.Sizes.Clear();
        ignored.Start(Scene(), picks: new Dictionary<Guid, string> { [OneScene] = SceneLoads.Ignore });
        ignored.Run();
        Assertions.Check(ignored.Game.Reads.Count == 0 && ignored.Calls.Contains("look 202 redraw=True") && !Has(ignored.Loader.Report.LeftOut, "picked") &&
                         ignored.Loader.Report.LeftOut.Contains("Actor 2: its MCDF wasn't loaded (one.mcdf isn't next to the scene file), so its .chara look is used instead."),
            "ignored: the .chara look with today's line, no read");
        var turnedUp = new Rig();
        turnedUp.Start(Scene(), picks: new Dictionary<Guid, string> { [OneScene] = SceneLoads.Ignore });
        turnedUp.Run();
        Assertions.Check(turnedUp.Game.Reads.Single().Path == beside, "ignored: a file found beside the scene by the load is still read");

        var yours = new Rig();
        yours.Game.Sizes[Moved] = 4096;
        yours.Start(Scene(new SceneLinks(null, null, null, null, new SceneMcdf("one.mcdf", 4096))), new SceneLoadOptions(SceneParts.All),
            picks: new Dictionary<Guid, string> { [YouScene] = Moved });
        yours.Run();
        Assertions.Check(yours.Game.Reads.Single().Path == beside && !yours.Calls.Any(call => call.StartsWith("mcdf apply 201", StringComparison.Ordinal)),
            "pick: one keyed to You reads nothing for 201");

        var noFolder = new Rig();
        noFolder.Game.Sizes[Moved] = 4096;
        noFolder.Start(Scene(), folder: null, picks: pick);
        noFolder.Run();
        Assertions.Check(noFolder.Game.Reads.Single().Path == Moved && !Has(noFolder.Loader.Report.LeftOut, "folder is unknown"),
            "pick: works with no scene folder");

        var noLinks = new Rig();
        noLinks.Game.Sizes[Moved] = 4096;
        noLinks.Start(Scene(), SceneLoadOptions.Default with { Parts = SceneLoadOptions.Default.Parts & ~SceneParts.Links }, picks: pick);
        noLinks.Run();
        Assertions.Check(noLinks.Game.Reads.Count == 0 && !Has(noLinks.Loader.Report.Done, "picked") && noLinks.Calls.Contains("look 202 redraw=True"),
            "pick: without the links part nothing is read");
    }

    static void Parts()
    {
        var poses = new Rig();
        poses.Start(Scene(), new SceneLoadOptions(SceneParts.Poses));
        poses.Run();
        Assertions.Check(poses.Calls.SequenceEqual(["pose 201", "stop watching"]) && poses.Loader.Report.Stages.Select(stage => stage.Stage).SequenceEqual([SceneLoadStage.Posing]),
            "parts: poses alone pose You and nothing else: no spawn, rename or link" + poses.Log);

        var world = new Rig();
        world.Start(Scene(), new SceneLoadOptions(SceneParts.Props | SceneParts.Lights | SceneParts.Environment));
        world.Run();
        Assertions.Check(world.Calls.SequenceEqual(["prop Sword", "light Key", "environment"]) && Has(world.Loader.Report.LeftOut, "The environment: a note"),
            "parts: props, lights and environment alone; the environment's notes are listed" + world.Log);

        var folders = new Rig();
        var scene = Scene() with { Folders = [new SceneFolder(Guid.NewGuid(), "Group", null, false, [])] };
        folders.Start(scene, leftOut: ["From the file: a part was left out."]);
        folders.Run();
        Assertions.Check(folders.Loader.Report.LeftOut[0] == "From the file: a part was left out." && Has(folders.Loader.Report.Done, "Restored the scene's 1 folder") &&
                         folders.Game.Tree.Count == 1 && folders.Calls[^1] == "folders 1",
            "report: the file's own left-out list comes first, and the scene's empty folder is made again, last" + folders.Log);
    }

    /// <summary>
    /// An actor saved frozen (<see cref="SceneActor.Frozen"/>) is frozen with the poses part only; one with no pose or model still is, in the
    /// Posing stage; an actor not saved frozen (as every actor of an older file) never gets a freeze call.
    /// </summary>
    static void Freezes()
    {
        static int Count(Rig rig) => rig.Calls.Count(call => call.StartsWith("freeze ", StringComparison.Ordinal));

        var noPoses = new Rig();
        noPoses.Start(Scene(), SceneLoadOptions.Default with { Parts = SceneLoadOptions.Default.Parts & ~SceneParts.Poses });
        noPoses.Run();
        Assertions.Check(Count(noPoses) == 0 && !noPoses.Calls.Any(call => call.StartsWith("pose ", StringComparison.Ordinal)) && noPoses.Loader.Report.Stage == SceneLoadStage.Done,
            "freeze: without the poses part no actor is frozen" + noPoses.Log);

        var scene = Scene();
        var bare = new Rig();
        bare.Start(scene with { Actors = [scene.Actors[0], scene.Actors[1], scene.Actors[2] with { Pose = null, Model = null }] });
        bare.Run();
        Assertions.Check(bare.Calls.Contains("freeze 203") && !bare.Calls.Contains("pose 203") && Count(bare) == 1 &&
                         bare.Loader.Report.Stages.Any(stage => stage.Stage == SceneLoadStage.Posing) && bare.Loader.Report.Stage == SceneLoadStage.Done,
            "freeze: an actor saved frozen with no pose or model is still frozen, in the Posing stage" + bare.Log);

        var thawed = new Rig();
        thawed.Start(scene with { Actors = [.. scene.Actors.Select(actor => actor with { Frozen = false })] });
        thawed.Run();
        Assertions.Check(Count(thawed) == 0 && thawed.Calls.Count(call => call.StartsWith("pose ", StringComparison.Ordinal)) == 3,
            "freeze: no actor saved unfrozen gets a freeze call (nothing is unfrozen either)" + thawed.Log);

        var alone = new Rig();
        alone.Start(scene with { Actors = [scene.Actors[0] with { Pose = null, Model = null, Frozen = true }] }, new SceneLoadOptions(SceneParts.Poses));
        alone.Run();
        Assertions.Check(alone.Calls.SequenceEqual(["freeze 201", "stop watching"]) && alone.Loader.Report.Stages.Select(stage => stage.Stage).SequenceEqual([SceneLoadStage.Posing]),
            "freeze: poses alone with only You saved frozen, nothing to pose: the Posing stage runs for the freeze" + alone.Log);
    }

    static void FogWithEnvironment()
    {
        var fog = HeightFogSettings.Default with { Enabled = true, FloorY = 2 };
        var options = new SceneLoadOptions(SceneParts.Environment);

        var now = new Rig();
        now.Start(Scene() with { Fog = fog }, options);
        now.Run();
        Assertions.Check(now.Calls.SequenceEqual(["environment", "fog 0"]) && Has(now.Loader.Report.Done, "Applied the fog"),
            "fog: a scene's fog goes on with the environment part, its floor as far below you as it was saved" + now.Log);

        var older = new Rig();
        older.Start(Scene() with { Effects = new PostFxRecord(HeightFog: fog with { FloorY = 3 }) }, options);
        older.Run();
        Assertions.Check(older.Calls.SequenceEqual(["environment", "fog 1"]),
            "fog: an older scene's fog, kept with its effects, goes on with the environment part" + older.Log);

        var both = new Rig();
        both.Start(Scene() with { Fog = fog, Effects = new PostFxRecord(HeightFog: fog with { FloorY = 3 }) }, options);
        both.Run();
        Assertions.Check(both.Calls.Contains("fog 0") && !both.Calls.Contains("fog 1"), "fog: the scene's own fog wins over the effects' older one" + both.Log);

        var effectsOnly = new Rig();
        effectsOnly.Start(Scene() with { Fog = fog }, new SceneLoadOptions(SceneParts.Effects));
        effectsOnly.Run();
        Assertions.Check(!effectsOnly.Calls.Any(call => call.StartsWith("fog", StringComparison.Ordinal)),
            "fog: without the environment part the fog stays as it is" + effectsOnly.Log);

        var none = new Rig();
        none.Start(Scene(), options);
        none.Run();
        Assertions.Check(!none.Calls.Any(call => call.StartsWith("fog", StringComparison.Ordinal)), "fog: a scene without fog leaves it alone" + none.Log);

        var refused = new Rig();
        refused.Game.FogRefusal = "not applied, the lobby's stays.";
        refused.Start(Scene() with { Fog = fog }, options);
        refused.Run();
        Assertions.Check(Has(refused.Loader.Report.LeftOut, "The fog: not applied") && !Has(refused.Loader.Report.Done, "Applied the fog"),
            "fog: a refused fog is listed as left out, the rest loads" + refused.Log);
    }

    static void LightSetupsRestored()
    {
        // "Lamps" holds the light, with a centre set on "Actor 2"; "Plain" is a Lights folder without one.
        var baseScene = Scene();
        var lamps = new Guid("b2222222-0000-0000-0000-000000000001");
        var plain = new Guid("b2222222-0000-0000-0000-000000000002");
        var setup = new SceneLightSetup(new Vector3(0.5f, 1.6f, 1), 0.3f, 1.5f, 20, 2, OneScene);
        var scene = baseScene with
        {
            Folders =
            [
                new SceneFolder(lamps, "Lamps", null, false, [baseScene.Lights[0].Id], SceneGroup.Lights, setup),
                new SceneFolder(plain, "Plain", null, false, [], SceneGroup.Lights),
            ],
        };
        foreach (var (where, options, frame) in new[]
                 {
                     ("here", SceneLoadOptions.Default, Here()),
                     ("where saved", SceneLoadOptions.Default with { WhereSaved = true }, ScenePlacement.OutOf(SavedOrigin)),
                 })
        {
            var rig = new Rig();
            rig.Start(scene, options);
            rig.Run();
            var made = rig.Game.Tree.Folders.Single(folder => folder.Name == "Lamps");
            Assertions.Check(rig.Game.Setups.Count == 1 && rig.Game.Setups.TryGetValue(made.Id, out var group) && Near(group.Centre, frame.Point(setup.Centre)) &&
                             MathF.Abs(CameraMaths.Wrap(group.Yaw - frame.Facing(setup.Yaw))) < 1e-4f && group is { Size: 1.5f, Turn: 20, Strength: 2 } &&
                             group.Subject == rig.Loader.Actors[1],
                $"setups {where}: the made Lights folder gets its centre placed as its lights are, its yaw turned with them, the controls kept, set on the spawn loaded for its actor" + rig.Log);
            Assertions.Check(!Has(rig.Loader.Report.LeftOut, "lighting setup"), $"setups {where}: nothing listed" + rig.Log);
        }

        // Lights alone: no spawn is made, so the centre is set on no one, listed.
        var lightsOnly = new Rig();
        lightsOnly.Start(scene, new SceneLoadOptions(SceneParts.Lights));
        lightsOnly.Run();
        Assertions.Check(lightsOnly.Game.Setups.Values.SingleOrDefault() is { Subject: null } && Has(lightsOnly.Loader.Report.LeftOut, "Folder 'Lamps': its lighting setup was set on an actor that wasn't loaded"),
            "setups: an actor left out of the load drops the setup's actor with a note, the centre kept" + lightsOnly.Log);

        // Props alone: the Lights folder isn't made, so nothing is said about its setup's actor.
        var propsOnly = new Rig();
        propsOnly.Start(scene, new SceneLoadOptions(SceneParts.Props));
        propsOnly.Run();
        Assertions.Check(propsOnly.Game.Tree.Folders.All(folder => folder.Name != "Lamps") && propsOnly.Game.Setups.Count == 0 &&
                         !Has(propsOnly.Loader.Report.LeftOut, "lighting setup"),
            "setups: a load without lights makes no Lights folder with lights, and lists nothing about its setup" + propsOnly.Log);

        // Set on You, who is always there: kept with lights alone.
        var onYou = new Rig();
        onYou.Start(scene with { Folders = [scene.Folders[0] with { Setup = setup with { Subject = YouScene } }, scene.Folders[1]] }, new SceneLoadOptions(SceneParts.Lights));
        onYou.Run();
        Assertions.Check(onYou.Game.Setups.Values.SingleOrDefault() is { Subject: { } you } && you == YouId && !Has(onYou.Loader.Report.LeftOut, "lighting setup"),
            "setups: one set on You keeps you" + onYou.Log);
    }

    static void FolderRemap()
    {
        // "Group" (hidden) holds You, the spawn "Bard", the prop and an inner folder with the light and a camera; "Others" holds only "Actor 2".
        var baseScene = Scene();
        var group = new Guid("b1111111-0000-0000-0000-000000000001");
        var inner = new Guid("b1111111-0000-0000-0000-000000000002");
        var others = new Guid("b1111111-0000-0000-0000-000000000003");
        var scene = baseScene with
        {
            Folders =
            [
                new SceneFolder(group, "Group", null, true, [YouScene, TwoScene, baseScene.Props[0].Id, inner]),
                new SceneFolder(inner, "Inner", group, false, [baseScene.Lights[0].Id, baseScene.Cameras[1].Id]),
                new SceneFolder(others, "Others", null, false, [OneScene]),
            ],
        };
        var rig = new Rig();
        rig.Start(scene);
        rig.Run();
        var tree = rig.Game.Tree;
        var items = rig.Game.FolderItems;
        Assertions.Check(items.Count == 1 + 2 + 1 + 1 + 3 && items[YouScene] == SceneItem.Actor(YouId, true) && items[TwoScene].Kind == SceneItemKind.Spawn &&
                         items[TwoScene].Id == 203 && items[OneScene].Id == 202 && items[baseScene.Props[0].Id] == SceneItem.Prop(1) &&
                         items[baseScene.Lights[0].Id] == SceneItem.Light(1) && items[baseScene.Cameras[1].Id].Kind == SceneItemKind.Camera,
            "folders: the load hands over every part it made or posed by its scene id: You as 201, each spawn by its new index and address, the prop, light and cameras by their new ids" + rig.Log);
        // An older scene's folders hold several groups' parts: "Group" is split into its cameras, actors, props and lights, "Inner" into its cameras and lights.
        var made = tree.Folders;
        var groups = made.Where(folder => folder.Name == "Group").ToList();
        var inners = made.Where(folder => folder.Name == "Inner").ToList();
        Assertions.Check(made.Count == 7 && made.All(folder => folder.Id != group && folder.Id != inner && folder.Id != others) &&
                         groups.Select(folder => folder.Kind).SequenceEqual([SceneGroup.Cameras, SceneGroup.Actors, SceneGroup.Props, SceneGroup.Lights]) &&
                         groups.All(folder => folder.Hidden && folder.Parent == null) && inners.Select(folder => folder.Kind).SequenceEqual([SceneGroup.Cameras, SceneGroup.Lights]) &&
                         inners.All(piece => groups.Any(folder => folder.Id == piece.Parent && folder.Kind == piece.Kind)) &&
                         made[^1] is { Name: "Others", Parent: null, Kind: SceneGroup.Actors },
            "folders: made again with new ids, a folder holding several groups' parts split into one per group, each inner piece under its parent's, names and hides kept");
        Assertions.Check(tree.FolderOf(SceneItem.Actor(YouId, true)) == groups[1].Id && tree.FolderOf(items[TwoScene]) == groups[1].Id &&
                         tree.FolderOf(SceneItem.Prop(1)) == groups[2].Id && tree.FolderOf(SceneItem.Light(1)) == inners[1].Id &&
                         tree.FolderOf(items[baseScene.Cameras[1].Id]) == inners[0].Id && tree.FolderOf(items[OneScene]) == made[^1].Id,
            "folders: each loaded part is in its group's piece of the folder the scene put it in");
        Assertions.Check(rig.Game.FolderChange is { } change && change.Hide.Contains(SceneItem.Actor(YouId, true)) && change.Hide.Contains(SceneItem.Light(1)) &&
                         change.Hide.Contains(SceneItem.Prop(1)) && !change.Hide.Contains(items[OneScene]) && change.Delete.Count == 0,
            "folders: the hidden folder's hide carries down on load, through its inner folder (Brio's applied only at the toggle), and deletes nothing");

        // Poses alone: You's place in the folders isn't the scene's to change.
        var again = new Rig();
        var (mine, _) = again.Game.Tree.Create("Holds you", SceneGroup.Actors);
        again.Game.Tree.Move(SceneNode.Of(SceneItem.Actor(YouId, true)), mine);
        again.Start(scene, new SceneLoadOptions(SceneParts.Poses));
        again.Run();
        var second = again.Game.Tree;
        Assertions.Check(second.Count == 1 && second.FolderOf(SceneItem.Actor(YouId, true)) == mine && again.Game.FolderItems.Count == 0 &&
                         again.Game.FolderChange is { Hide.Count: 0 },
            "folders: poses alone hand over no part, so no folder is made and You stays in the folder it was in, not hidden by the scene's");
        Assertions.Check(Has(again.Loader.Report.LeftOut, "Skipped 3 folders"), "folders: the report lists the folders not made" + again.Log);

        // Actors loaded with Keep: You moves out of the folder it was in into the scene's.
        var keep = new Rig();
        var (yours, _) = keep.Game.Tree.Create("Holds you", SceneGroup.Actors);
        keep.Game.Tree.Move(SceneNode.Of(SceneItem.Actor(YouId, true)), yours);
        keep.Start(scene, new SceneLoadOptions(SceneParts.Actors));
        keep.Run();
        Assertions.Check(keep.Game.Tree.FolderOf(SceneItem.Actor(YouId, true)) is { } home && keep.Game.Tree.Find(home)!.Name == "Group" &&
                         keep.Game.Tree.Find(yours!.Value)!.Children.Count == 0,
            "folders: with the actors loaded, You moves into the scene's folder, out of the one it was in" + keep.Log);

        var cancelled = new Rig();
        cancelled.Game.Busy.Add(202);
        cancelled.Start(scene);
        cancelled.Ticks(3);
        cancelled.Loader.Cancel();
        Assertions.Check(cancelled.Game.Tree.Count == 0 && !cancelled.Calls.Any(call => call.StartsWith("folders", StringComparison.Ordinal)) &&
                         Has(cancelled.Loader.Report.LeftOut, "the scene's folders weren't created"),
            "folders: a cancelled load makes no folder and says so" + cancelled.Log);
    }

    static void Exits()
    {
        foreach (var (what, exit) in new (string, Action<Rig>)[]
                 {
                     ("GPose ended", rig => rig.Game.InGPose = false),
                     ("the zone changed", rig => rig.Game.Territory = Elsewhere),
                     ("your character changed or is gone", rig => rig.Game.You = null),
                 })
        {
            var rig = new Rig();
            rig.Game.ReadsDone = false;
            rig.Start(Scene());
            rig.RunUntil(() => rig.Loader.Stage == SceneLoadStage.Linking);
            exit(rig);
            var at = rig.Calls.Count;
            rig.Loader.Tick();
            Assertions.Check(rig.Loader.Report is { Stage: SceneLoadStage.Stopped } report && report.Problem == $"Stopped: {what}" && Has(report.LeftOut, $"Stopped: {what}: ") &&
                             rig.Since(at).All(call => call is "stop watching" or "mcdf drop") && rig.Game.Reads.Single().Drops > 0,
                $"exit: {what} stops the load with no game call; the MCDF read is dropped, the rest listed ({rig.Loader.Report.Problem})");
        }
        var unload = new Rig();
        unload.Start(Scene());
        unload.Ticks(3);
        unload.Loader.Stop("the plugin unloaded");
        Assertions.Check(unload.Loader.Report.Stage == SceneLoadStage.Stopped && !unload.Loader.Running, "exit: the unload stops it");
        var idle = new Rig();
        idle.Loader.Stop("nothing");
        Assertions.Check(idle.Loader.Report.Stage == SceneLoadStage.Idle && idle.Calls.Count == 0, "exit: a stop with no load does nothing");

        var throws = new Rig();
        throws.Game.ThrowOnProp = true;
        throws.Start(Scene());
        throws.Run();
        Assertions.Check(throws.Loader.Report is { Stage: SceneLoadStage.Stopped } thrown && thrown.Problem!.Contains("something went wrong", StringComparison.Ordinal),
            "exit: a step that throws stops the load, said why");
    }

    static void Refusals()
    {
        var rig = new Rig();
        Assertions.Check(rig.Loader.Start(new SceneRead(null, [], "Bad file."), Folder, SceneLoadOptions.Default) == "Bad file.", "refused: no scene");
        rig.Game.InGPose = false;
        Assertions.Check(rig.Start(Scene()) is { } outside && outside.Contains("GPose", StringComparison.Ordinal), "refused: outside GPose");
        rig.Game.InGPose = true;
        Assertions.Check(rig.Start(Scene(), new SceneLoadOptions(SceneParts.None)) != null, "refused: no part");
        var you = rig.Game.You;
        rig.Game.You = null;
        Assertions.Check(rig.Start(Scene()) != null, "refused: your GPose character not drawn");
        rig.Game.You = you!.Value with { Place = new ActorPlace(new Vector3(float.NaN), Vector3.Zero, 0) };
        Assertions.Check(rig.Start(Scene()) != null, "refused: a spot that isn't finite");
        Assertions.Check(rig.Calls.Count == 0 && !rig.Loader.Running, "refused: no call made by a refusal");
        rig.Game.You = you;
        Assertions.Check(rig.Start(Scene()) == null && rig.Start(Scene()) is { } twice && twice.Contains("already loading", StringComparison.Ordinal), "refused: a second load while one runs");
    }

    static void NeverBelowGPose()
    {
        var rig = new Rig();
        rig.Spawner.ObjectBase = 199;
        rig.Spawner.FirstSlot = 0;
        rig.Start(Scene());
        rig.Run();
        Assertions.Check(rig.Calls.Contains("delete 199") && !rig.Calls.Any(call => call is "place 199" or "collection 199 Duo" or "pose 199" || call.StartsWith("rename 199", StringComparison.Ordinal)) &&
                         Has(rig.Loader.Report.LeftOut, "outside GPose's actors") && !rig.Loader.Actors.Any(actor => actor.ObjectIndex < GPoseIndices.Special),
            "below 200: a spawn landing below the GPose actors is deleted at once and gets nothing" + rig.Log);
    }

    /// <summary>Your copy at 200, another player's at 201 (a crowded spot): the scene is placed around 200 and its spawns cloned from it.</summary>
    static void YouAt200()
    {
        var rig = new Rig();
        var you = new ActorId(200, 0x1000);
        rig.Spawner.YourIndex = 200;
        rig.Game.You = rig.Game.You!.Value with { Id = you };
        Assertions.Require(rig.Start(Scene()) == null, "your copy at 200: the load starts" + rig.Log);
        rig.Run();
        var spawns = rig.Calls.Where(call => call.StartsWith("spawn ", StringComparison.Ordinal)).ToList();
        Assertions.Check(rig.Loader.Report is { Stage: SceneLoadStage.Done, Problem: null } && spawns.Count == 2 && spawns.All(call => call.StartsWith("spawn 200 ", StringComparison.Ordinal)),
            "your copy at 200: both spawns are clones of 200, none of 201" + rig.Log);
        Assertions.Check(rig.Loader.Actors.First() == you && rig.Calls.Contains("pose 200") && !rig.Calls.Any(call => call.StartsWith("pose 201", StringComparison.Ordinal) || call.StartsWith("rename 201", StringComparison.Ordinal) || call.StartsWith("hidden 201", StringComparison.Ordinal) || call.StartsWith("look 201", StringComparison.Ordinal) || call.StartsWith("spawn 201", StringComparison.Ordinal)),
            "your copy at 200: it is posed as You, and the other player's copy at 201 gets nothing" + rig.Log);
    }

    /// <summary>A spawn landing at 200 (a player character of ours there is tracked): kept, placed and posed like any other.</summary>
    static void SpawnAt200Kept()
    {
        var rig = new Rig();
        rig.Spawner.FirstSlot = 0;
        Assertions.Require(rig.Start(Scene()) == null, "a spawn at 200: the load starts" + rig.Log);
        rig.Run();
        Assertions.Check(rig.Loader.Report is { Stage: SceneLoadStage.Done, Problem: null } && rig.Loader.Actors.Any(actor => actor.ObjectIndex == 200) &&
                         rig.Calls.Contains("place 200") && !rig.Calls.Contains("delete 200") && !Has(rig.Loader.Report.LeftOut, "outside GPose's actors"),
            "a spawn at 200: kept and placed, nothing left out" + rig.Log);
    }

    static void PureRules()
    {
        var scene = Scene();
        var (frame, warning, problem) = SceneLoads.Frame(scene, false, SavedIn, new SceneOrigin(YouAt, YourYaw));
        Assertions.Check(frame == Here() && warning == null && problem == null, "frame: here, same territory, no warning");
        var nan = new SceneOrigin(new Vector3(float.NaN), 0);
        var savedFrame = SceneLoads.Frame(scene, true, SavedIn, nan);
        Assertions.Check(savedFrame.Frame == ScenePlacement.OutOf(SavedOrigin) && savedFrame.Problem == null, "frame: where saved ignores your spot");
        var notFinite = SceneLoads.Frame(scene, false, SavedIn, nan);
        Assertions.Check(notFinite.Frame == null && notFinite.Problem != null, "frame: here refuses a spot not finite");
        var savedElsewhere = SceneLoads.Frame(scene, true, Elsewhere, new SceneOrigin(YouAt, 0));
        var hereElsewhere = SceneLoads.Frame(scene, false, Elsewhere, new SceneOrigin(YouAt, 0));
        Assertions.Check(savedElsewhere.Frame == null && savedElsewhere.Problem != null && hereElsewhere.Frame != null && hereElsewhere.Warning != null && hereElsewhere.Problem == null,
            "frame: another territory refuses where saved and warns here");
        var mcdf = new SceneMcdf("a.mcdf", 10);
        var found = SceneLoads.McdfPath(Folder, mcdf, _ => 10);
        Assertions.Check(found.Path == Path.Combine(Folder, "a.mcdf") && found.Problem == null && SceneLoads.McdfPath(Folder, mcdf, _ => 11).Path == null &&
                         SceneLoads.McdfPath(Folder, mcdf, _ => null).Path == null && SceneLoads.McdfPath("", mcdf, _ => 10).Path == null,
            "mcdf path: found only beside the scene with the saved size");
        Assertions.Check(SceneLoads.Fallback("Actor 3") && SceneLoads.Fallback("Actor 12") && !SceneLoads.Fallback("Actor") && !SceneLoads.Fallback("Actor X") &&
                         !SceneLoads.Fallback("Actor -1") && !SceneLoads.Fallback("actor 3") && !SceneLoads.Fallback("Hero") && !SceneLoads.Fallback("Actor 3 "),
            "names: only \"Actor N\" is the fallback");
        Assertions.Check(SceneLoadOptions.Default.Takes(SceneParts.Actors) && !SceneLoadOptions.Default.Takes(SceneParts.YourLook) && !SceneLoadOptions.Default.Replace &&
                         !SceneLoadOptions.Default.WhereSaved && new SceneLoadOptions(SceneParts.All).Takes(SceneParts.Looks | SceneParts.Poses),
            "options: the default takes all but your look, keeps, here");
    }

    private static string Detail(IEnumerable<string> calls) => $" ({string.Join(" | ", calls)})";

    /// <summary>The loader over the real spawns and the fakes, every call in one list; each tick steps the spawns first, as the session's tick does.</summary>
    private sealed class Rig
    {
        public readonly List<string> Calls = [];
        public readonly SpawnGame Spawner;
        public readonly LoadGame Game;
        public readonly ActorSpawns Spawns;
        public readonly Looks Glamourer;
        public readonly SceneLoader Loader;
        public bool Frozen;

        public Rig()
        {
            Spawner = new SpawnGame(Calls);
            Game = new LoadGame(Calls, Spawner);
            Glamourer = new Looks(Calls);
            Spawns = new ActorSpawns(Spawner, new Collections(Calls), Glamourer, new Profiles(Calls), new SpawnAssignments(null));
            // As the session wires it: a look's redraw drops the Glamourer state put on our spawn.
            var whole = new LookEdit(AppearanceScenarios.Look(), AppearanceScenarios.Look(), LookFields.All);
            Game.LookRedraws = actor => Spawns.DropLook(actor.ObjectIndex, actor.Address, whole);
            Loader = new SceneLoader(Game, Spawns);
            Game.Sizes[Path.Combine(Folder, "one.mcdf")] = 4096;
        }

        public string? Start(SceneRecord scene, SceneLoadOptions? options = null, string? folder = Folder, IReadOnlyList<string>? leftOut = null,
            IReadOnlyDictionary<Guid, string>? picks = null) =>
            Loader.Start(new SceneRead(scene, leftOut ?? [], null), folder, options ?? SceneLoadOptions.Default, picks);

        /// <summary>An older spawn of ours (object 202), settled, with no call logged; another plugin's actor at 240.</summary>
        public void SpawnOld()
        {
            Spawns.Clone(201, false);
            Ticks(30);
            Calls.Clear();
        }

        public void Tick()
        {
            if (!Frozen)
                Spawns.Step();
            Loader.Tick();
        }

        public void Ticks(int count)
        {
            for (var i = 0; i < count; i++)
                Tick();
        }

        /// <summary>Ticks until <paramref name="done"/>; how many.</summary>
        public int RunUntil(Func<bool> done, int max = 20000)
        {
            var ticks = 0;
            while (!done() && ticks < max)
            {
                Tick();
                ticks++;
            }
            return ticks;
        }

        public int Run() => RunUntil(() => !Loader.Running);

        public string[] Since(int count) => [.. Calls.Skip(count)];

        public string Log => Detail(Calls);
    }

    /// <summary>Your copy at 201 ("Player One"), another plugin's actor at 240; slots from <see cref="FirstSlot"/> (object 200 + slot), ready and drawn at once.</summary>
    private sealed class SpawnGame(List<string> calls) : ISpawnGame
    {
        public readonly Dictionary<uint, nint> Slots = new() { [40] = 0x9400 };
        private readonly HashSet<nint> drawn = [];
        public bool InGPose { get; set; } = true;
        public string? GuardProblem { get; set; }
        public string? PlayerName => "Player One";
        public uint FirstSlot = 2;
        // The object index of slot 0, and your copy's index (at a crowded spot 200, with another player's copy at 201).
        public int ObjectBase = 200;
        public int YourIndex = 201;

        public SpawnSource? Source(int objectIndex) => objectIndex == YourIndex ? new SpawnSource("Player One") : objectIndex switch
        {
            240 => new SpawnSource("Brio One"),
            _ => Slots.ContainsKey((uint)(objectIndex - ObjectBase)) ? new SpawnSource("Spawn") : null,
        };

        public bool NameTaken(string name) => name is "Player One" or "Brio One";

        public (WorldActor? Actor, string? Problem) WorldSource(int objectIndex, nint address) => (null, WorldSources.Empty(objectIndex));

        public (SpawnedActor? Actor, string? Problem) Spawn(int sourceIndex, string name, bool copyPosition, nint worldAddress = 0)
        {
            calls.Add($"spawn {sourceIndex} {name}");
            var slot = FirstSlot;
            // Slot 1 is object 201, your copy's (or another player's copy beside yours): never handed out, nor your copy's.
            while (Slots.ContainsKey(slot) || slot == 1 || ObjectBase + slot == YourIndex)
                slot++;
            Slots[slot] = 0x1000 + (nint)slot * 0x10;
            return (new SpawnedActor(slot, (ushort)(ObjectBase + slot), Slots[slot]), null);
        }

        public bool Exists(SpawnedActor actor) => Slots.TryGetValue(actor.Slot, out var address) && address == actor.Address;

        public bool ReadyToDraw(SpawnedActor actor) => Exists(actor);

        public void Draw(SpawnedActor actor)
        {
            calls.Add($"draw {actor.ObjectIndex}");
            drawn.Add(actor.Address);
        }

        public bool IsDrawn(SpawnedActor actor) => Exists(actor) && drawn.Contains(actor.Address);

        public nint DrawObjectOf(SpawnedActor actor) => IsDrawn(actor) ? actor.Address + 0x100000 : 0;

        public void ClearDrawOffset(SpawnedActor actor) => calls.Add($"clear offset {actor.ObjectIndex}");

        public void Delete(SpawnedActor actor)
        {
            calls.Add($"delete {actor.ObjectIndex}");
            if (Exists(actor))
                Slots.Remove(actor.Slot);
        }

        public void SpawnsLive(bool live)
        {
        }
    }

    /// <summary>Penumbra: each spawn its own parent; your copy on its own collection, the rest on Default.</summary>
    private sealed class Collections(List<string> calls) : ISpawnCollections
    {
        private readonly Dictionary<int, CollectionInfo> assigned = new() { [201] = new CollectionInfo(false, UsersId, "X") };

        public bool Available { get; set; } = true;

        private readonly Dictionary<int, int> parents = [];

        public int ParentOf(int objectIndex) => objectIndex == 201 ? 0 : parents.GetValueOrDefault(objectIndex, objectIndex);

        public CollectionInfo? Current(int objectIndex) => assigned.TryGetValue(objectIndex, out var own) ? own : new CollectionInfo(false, DefaultId, "Default");

        public AssignOutcome SetParent(int objectIndex, int parentIndex)
        {
            calls.Add($"parent {objectIndex} {parentIndex}");
            parents[objectIndex] = parentIndex;
            return new AssignOutcome(AssignStatus.Applied);
        }

        public AssignOutcome Assign(int objectIndex, Guid? collection, bool allowCreate, bool allowDelete)
        {
            calls.Add($"assign {objectIndex}");
            if (collection is { } id)
                assigned[objectIndex] = new CollectionInfo(true, id, "Assigned");
            else
                assigned.Remove(objectIndex);
            return new AssignOutcome(AssignStatus.Applied);
        }
    }

    private sealed class Looks(List<string> calls) : ISpawnLooks
    {
        public bool Available { get; set; } = true;

        public LinkOutcome ApplyAnswer = new(LinkStatus.Done);

        public (LinkOutcome Outcome, string? State) Read(int objectIndex)
        {
            calls.Add($"glamourer read {objectIndex}");
            return (new LinkOutcome(LinkStatus.Nothing), null);
        }

        public LinkOutcome Apply(int objectIndex, string state)
        {
            calls.Add($"glamourer apply {objectIndex} {state}");
            return ApplyAnswer;
        }

        public LinkOutcome ApplyDesign(int objectIndex, Guid design)
        {
            calls.Add($"glamourer design {objectIndex} {(design == Design.Id ? "D" : "?")}");
            return new LinkOutcome(LinkStatus.Done);
        }

        public LinkOutcome Forget(string name)
        {
            calls.Add($"glamourer forget {name}");
            return new LinkOutcome(LinkStatus.Done);
        }
    }

    private sealed class Profiles(List<string> calls) : ISpawnProfiles
    {
        public bool Available { get; set; } = true;

        public (LinkOutcome Outcome, string? Profile) Read(int objectIndex)
        {
            calls.Add($"profile read object {objectIndex}");
            return (new LinkOutcome(LinkStatus.Nothing), null);
        }

        public (LinkOutcome Outcome, string? Profile) ReadProfile(Guid profile)
        {
            calls.Add("profile read");
            return (new LinkOutcome(LinkStatus.Done), "{}");
        }

        public (LinkOutcome Outcome, Guid? Temporary) Apply(int objectIndex, string profile)
        {
            calls.Add($"profile apply {objectIndex}");
            return (new LinkOutcome(LinkStatus.Done), Guid.NewGuid());
        }

        public LinkOutcome Remove(Guid temporary)
        {
            calls.Add("profile remove");
            return new LinkOutcome(LinkStatus.Done);
        }

        public LinkOutcome Clear(int objectIndex)
        {
            calls.Add($"profile clear {objectIndex}");
            return new LinkOutcome(LinkStatus.Nothing);
        }
    }

    /// <summary>The loader's own game calls, logged: redraws held by <see cref="Busy"/>, pose copies by <see cref="Unready"/>, deleted spawns kept tracked by <see cref="Lingering"/>.</summary>
    private sealed class LoadGame(List<string> calls, SpawnGame spawner) : ISceneLoadGame
    {
        public readonly HashSet<int> Busy = [], Unready = [], Lingering = [];
        public readonly Dictionary<string, long> Sizes = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<FileRead> Reads = [];
        public readonly Dictionary<int, (Vector3 Spot, float Yaw)> Placed = [];
        public readonly Dictionary<int, ActorTransform?> Models = [];
        public readonly Dictionary<int, ExpressionWeights?> Expressions = [];
        /// <summary>What the load put on and made, as a capture would find it (<see cref="LoadedAndSaved"/>); the looks actors are drawn with, their rest poses, and who is hidden, set by a test.</summary>
        public readonly Dictionary<int, ScenePose> Poses = [];
        public readonly Dictionary<int, CharaFile> Worn = [];
        public readonly Dictionary<int, ActorLook> DrawnLooks = [];
        public readonly Dictionary<int, Dictionary<int, string>> RestsNow = [];
        public readonly Dictionary<int, (string? Name, bool Player)> Renames = [];
        public readonly Dictionary<int, PartnerLink> Collected = [];
        public readonly HashSet<int> Concealed = [], FrozenActors = [];
        public readonly List<PropRecord> PropsMade = [];
        public readonly List<LightRecord> LightsMade = [];
        public readonly List<(CameraRecord Camera, ActorId? Orbit, ActorId? Track)> CamerasMade = [];
        public readonly Dictionary<BoneLinkTarget, BoneLink> Attached = [];
        public readonly Dictionary<int, WorldLightSpot> Originals = [];
        public EnvironmentRecord? EnvironmentOn;
        public PostFxRecord? EffectsOn;
        public HeightFogSettings? FogOn;
        public int Selected;
        public string? OriginalRefused;
        public bool ReadsDone = true, ApplyFails, ThrowOnProp;
        public string? ReadProblem;
        public int Retries;
        private int cameras, props, lights;

        public bool InGPose { get; set; } = true;

        public uint Territory { get; set; } = SavedIn;

        public (ActorId Id, ActorPlace Place, ModelPose? Model)? You { get; set; } = (YouId, new ActorPlace(YouAt, Vector3.Zero, YourYaw), null);

        public bool Tracked(ActorId actor) => actor == YouId || actor == You?.Id || Lingering.Contains(actor.ObjectIndex) ||
                                              spawner.Slots.TryGetValue((uint)(actor.ObjectIndex - spawner.ObjectBase), out var address) && address == actor.Address;

        public bool Redrawing(ActorId actor) => Busy.Contains(actor.ObjectIndex);

        public int DeleteProps()
        {
            calls.Add("delete props");
            return 2;
        }

        public int DeleteLights()
        {
            calls.Add("delete lights");
            return 1;
        }

        public string? CamerasRefused;

        public (int Deleted, string? Problem) DeleteCameras()
        {
            if (CamerasRefused != null)
                return (0, CamerasRefused);
            calls.Add("delete cameras");
            return (2, null);
        }

        public string? Place(ActorId spawn, Vector3 spot, float yaw)
        {
            calls.Add($"place {spawn.ObjectIndex}");
            Placed[spawn.ObjectIndex] = (spot, yaw);
            return null;
        }

        public void Rename(ActorId actor, string name, bool player)
        {
            calls.Add($"rename {actor.ObjectIndex} {name}{(player ? " (player)" : "")}");
            Renames[actor.ObjectIndex] = (name, player);
        }

        public bool HidePlayerNames { get; set; }

        public string? SetCollection(ActorId spawn, PartnerLink collection)
        {
            calls.Add($"collection {spawn.ObjectIndex} {collection.Name}");
            Collected[spawn.ObjectIndex] = collection;
            return null;
        }

        public long? FileSize(string path) => Sizes.TryGetValue(path, out var size) ? size : null;

        public ISceneFileRead ReadMcdf(string path)
        {
            calls.Add($"read {Path.GetFileName(path)}");
            var read = new FileRead(calls, path, this);
            Reads.Add(read);
            return read;
        }

        public Action<ActorId>? LookRedraws;

        public string? ApplyLook(ActorId actor, CharaFile look, bool redraw)
        {
            calls.Add($"look {actor.ObjectIndex} redraw={redraw}");
            Worn[actor.ObjectIndex] = look;
            if (redraw)
                LookRedraws?.Invoke(actor);
            return null;
        }

        public bool PoseReady(ActorId actor) => !Unready.Contains(actor.ObjectIndex);

        public IReadOnlyDictionary<int, string>? Rests(ActorId actor) => RestsNow.GetValueOrDefault(actor.ObjectIndex);

        public ActorLook? Drawn(ActorId actor) => DrawnLooks.GetValueOrDefault(actor.ObjectIndex);

        public (bool Retry, string? Problem) ApplyPose(ActorId actor, ScenePose pose)
        {
            if (Retries > 0)
            {
                Retries--;
                return (true, null);
            }
            calls.Add($"pose {actor.ObjectIndex}");
            Poses[actor.ObjectIndex] = pose;
            Models[actor.ObjectIndex] = pose.Model;
            Expressions[actor.ObjectIndex] = pose.Expressions;
            return (false, null);
        }

        public bool Hidden(ActorId actor) => Concealed.Contains(actor.ObjectIndex);

        public string? SetHidden(ActorId actor, bool hidden)
        {
            calls.Add($"hidden {actor.ObjectIndex} {hidden}");
            if (hidden)
                Concealed.Add(actor.ObjectIndex);
            else
                Concealed.Remove(actor.ObjectIndex);
            return null;
        }

        public void Freeze(ActorId actor)
        {
            calls.Add($"freeze {actor.ObjectIndex}");
            FrozenActors.Add(actor.ObjectIndex);
            // As the game's: the freeze lets the animation go, so another step would start it again.
            animated.Remove(actor);
        }

        public void StopWatching() => calls.Add("stop watching");

        /// <summary>How often an actor's animation is stepped until it is held (an actor's own number by its index), the setup handed over, and how often the last one was dropped.</summary>
        public int AnimateSteps = 1, SlappyStops;
        public readonly Dictionary<int, int> StepsOf = [];
        public (SceneSlappy Scene, Dictionary<Guid, ActorId> Live)? Slappy;
        private readonly Dictionary<ActorId, int> animated = [];

        public void PrepareAnimations() => calls.Add("prepare animations");

        public bool Animate(ActorId actor, SceneAnimation animation)
        {
            var steps = StepsOf.GetValueOrDefault(actor.ObjectIndex, AnimateSteps);
            var done = animated.GetValueOrDefault(actor);
            if (done >= steps)
                return true;
            // Playing a clip takes a freeze off.
            if (done == 0)
                FrozenActors.Remove(actor.ObjectIndex);
            calls.Add($"animate {actor.ObjectIndex}");
            return (animated[actor] = done + 1) >= steps;
        }

        public void StopSlappy() => SlappyStops++;

        /// <summary>Why Slappy takes nothing, and where what it took stands.</summary>
        public string? SlappyRefused;

        public bool SlappyRestoring { get; set; }

        public bool SlappyLost { get; set; }

        public string? RestoreSlappy(SceneSlappy slappy, IReadOnlyDictionary<Guid, ActorId> live)
        {
            calls.Add("slappy");
            Slappy = (slappy, new Dictionary<Guid, ActorId>(live));
            return SlappyRefused;
        }

        public (int? Prop, string? Problem) AddProp(PropRecord prop)
        {
            if (ThrowOnProp)
                throw new InvalidOperationException("prop");
            calls.Add($"prop {prop.Label}");
            PropsMade.Add(prop);
            return (++props, null);
        }

        public (int? Light, string? Problem) AddLight(LightRecord light)
        {
            calls.Add($"light {light.Name}");
            LightsMade.Add(light);
            return (++lights, null);
        }

        public IReadOnlyDictionary<int, string> HideOriginals(IReadOnlyList<(int Light, WorldLightSpot Original)> copies)
        {
            if (OriginalRefused is { } why)
                return copies.ToDictionary(copy => copy.Light, _ => why);
            calls.Add($"hide originals {string.Join(",", copies.Select(copy => copy.Light))}");
            foreach (var (light, original) in copies)
                Originals[light] = original;
            return new Dictionary<int, string>();
        }

        public string? AttachRefused;

        public string? Attach(BoneLinkTarget target, ActorId actor, BoneLinkRecord link)
        {
            calls.Add($"attach {target} {actor.ObjectIndex} {link.Bone}");
            Attached[target] = new BoneLink(actor, link.Bone, link.Offset, link.Turn);
            return AttachRefused;
        }

        public (int? Camera, string? Problem) AddCamera(CameraRecord camera, ActorId? orbit, ActorId? track)
        {
            calls.Add($"camera {camera.Name} orbit={orbit?.ObjectIndex.ToString() ?? "none"}{(track is { } tracked ? $" track={tracked.ObjectIndex}" : string.Empty)}");
            CamerasMade.Add((camera, orbit, track));
            // As in the game, a camera added is the current one.
            Selected = ++cameras;
            return (cameras, null);
        }

        public string? SelectCamera(int camera)
        {
            calls.Add($"select {camera}");
            Selected = camera;
            return null;
        }

        public EnvironmentApplied ApplyEnvironment(EnvironmentRecord environment)
        {
            calls.Add("environment");
            EnvironmentOn = environment;
            return new EnvironmentApplied(WorldParts.Weather, ["a note"]);
        }

        public string? FogRefusal;

        public string? ApplyFog(HeightFogSettings fog)
        {
            calls.Add($"fog {fog.FloorY.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            FogOn = fog;
            return FogRefusal;
        }

        public string? ApplyEffects(PostFxRecord effects)
        {
            calls.Add("effects");
            EffectsOn = effects;
            return null;
        }

        /// <summary>The Scene tab's folders, made again by the real tree; the parts the load handed over, and the hides asked for.</summary>
        public readonly SceneTree Tree = new();
        public IReadOnlyDictionary<Guid, SceneItem> FolderItems = new Dictionary<Guid, SceneItem>();
        public SceneTreeChange? FolderChange;

        /// <summary>The lighting setup centres the load placed, by the live Lights folder made for each (as SceneLoading gives them to the groups).</summary>
        public readonly Dictionary<Guid, LightSetupGroup> Setups = [];

        public (int Made, IReadOnlyList<string> Problems) RestoreFolders(IReadOnlyList<SceneFolder> folders, IReadOnlyDictionary<Guid, SceneItem> items,
            IReadOnlyDictionary<Guid, LightSetupGroup> setups)
        {
            var ids = new Dictionary<(Guid Source, SceneGroup Group), Guid>();
            var (made, change) = Tree.Restore(folders, items, ids);
            calls.Add($"folders {made}");
            FolderItems = new Dictionary<Guid, SceneItem>(items);
            FolderChange = change;
            foreach (var (folder, group) in setups)
                if (ids.TryGetValue((folder, SceneGroup.Lights), out var id))
                    Setups[id] = group;
            return (made, []);
        }
    }

    /// <summary>An MCDF read: done and failing as the game fake says when made.</summary>
    private sealed class FileRead(List<string> calls, string path, LoadGame game) : ISceneFileRead
    {
        public readonly string Path = path;
        public int Drops;

        public bool Done => game.ReadsDone;

        public string? Problem => game.ReadProblem;

        public (bool Applied, string? Problem) Apply(ActorId spawn)
        {
            calls.Add($"mcdf apply {spawn.ObjectIndex}");
            return game.ApplyFails ? (false, "Penumbra refused it.") : (true, null);
        }

        public void Drop()
        {
            Drops++;
            calls.Add("mcdf drop");
        }
    }
}
