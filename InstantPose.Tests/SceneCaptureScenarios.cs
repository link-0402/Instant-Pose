using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The scene capture (P8.2, p8-map row P8.2) with fake reads: which actors are taken (You first, our settled and drawn spawns) and which are
/// left out with why, and that nothing is read off the ones left out; which links are taken (ids and names, the MCDF by file name and size,
/// none for a spawn Penumbra ties to another object); Glamourer read only off our own spawn tied to its own "Pose N" name, never off 201;
/// the names (a rename, else "Actor N", no game name anywhere in the file's bytes); the origin (201's grounded spot, its edit's original) and
/// every part's frame; the Bridge's save path rule; and the atomic write (read back first, the old file kept on a refusal, no temp left).
/// </summary>
internal static class SceneCaptureScenarios
{
    public static void Run()
    {
        Scenarios.Run(TakenAndLeftOut);
        Scenarios.Run(YouAt200);
        Scenarios.Run(LinksTaken);
        Scenarios.Run(GlamourerRule);
        Scenarios.Run(Names);
        Scenarios.Run(OriginAndFrame);
        Scenarios.Run(OtherParts);
        Scenarios.Run(TargetOrbits);
        Scenarios.Run(TooManyParts);
        Scenarios.Run(EffectsAndWorldLights);
        Scenarios.Run(Refusals);
        Scenarios.Run(SavePathRule);
        Scenarios.Run(AtomicWrite);
        Scenarios.Run(Folders);
        Scenarios.Run(BoneLinksTaken);
        Scenarios.Run(GobosTaken);
        Scenarios.Run(LightSetupsTaken);
        Scenarios.Run(StandInsTaken);
    }

    /// <summary>
    /// GPose Together's stand-ins (G4a): our clone of a member's character (a spawn Penumbra ties to its source, a collection on it) and the
    /// member's GPose copy the game made (no spawn, its game name the member's) are taken as plain spawns under the member's character name, with
    /// no links and no Glamourer read; one note says so; one still drawing is left out; what is left out never names the member.
    /// </summary>
    static void StandInsTaken()
    {
        ActorId clone = new(209, 0x9100), copy = new(210, 0x9200), drawing = new(211, 0x9300);
        var reads = Fake();
        reads.Identities[209] = new LinkIdentity("Bea Rivers", false);
        reads.Identities[210] = new LinkIdentity("Cid Garlond", false);
        var you = Actors()[2];
        var captured = Capture(Input(
            you,
            new CaptureActor(clone, ActorKind.Together, "Pose Four", null, Place(SpawnAt, 1), null, true,
                Spawn(clone, "Pose Four") with { Parented = true, CollectionLink = Collection }, Member: "Bea Rivers"),
            new CaptureActor(copy, ActorKind.Together, "Cid Garlond", "Old list name", Place(TwoAt, 0), null, false, Member: "Cid Garlond"),
            new CaptureActor(drawing, ActorKind.Together, "Pose Five", null, Place(TwoAt, 0), null, false, Spawn(drawing, "Pose Five", settled: false), Member: "Dee Rivers")), reads);
        Assertions.Require(captured.Scene is not null, $"stand-ins: the scene is captured ({captured.Problem})");
        var scene = captured.Scene!;
        Assertions.Check(scene.Actors.Select(actor => actor.Name).SequenceEqual(["Actor 1", "Bea Rivers", "Cid Garlond"]) &&
                         scene.Actors.Skip(1).All(actor => !actor.You && actor.Links == null && actor.Pose != null && actor.Look?.Nickname == actor.Name) && scene.Actors[1].Hidden,
            $"stand-ins: the clone and the adopted copy are saved under the member's name (not a list name, not Actor N), with pose, look and hide, no links ({string.Join(", ", scene.Actors.Select(actor => actor.Name))})");
        Assertions.Check(reads.Poses.Order().SequenceEqual([201, 209, 210]) && reads.Looks.Order().SequenceEqual([201, 209, 210]) && reads.Glamourers.Count == 0,
            $"stand-ins: pose and look read off both, Glamourer never asked ({string.Join(",", reads.Glamourers)})");
        Assertions.Check(scene.Actors[0].Rests is { Count: 1 } rests && rests[0] == "0123456789ABCDEF" && scene.Actors.Skip(1).All(actor => actor.Rests == null),
            "rest poses: kept with the pose, none for an actor whose skeleton has none");
        Assertions.Check(captured.LeftOut.Count(item => item == SceneCapture.StandInsNote(2)) == 1 && !Has(captured, "Penumbra links it") && !Has(captured, "Glamourer") &&
                         Has(captured, "Skipped an actor that's still loading") &&
                         captured.LeftOut.All(item => !item.Contains("Rivers", StringComparison.Ordinal) && !item.Contains("Garlond", StringComparison.Ordinal)),
            $"stand-ins: one note for the two saved, none of the plugin-link notes, the one still drawing left out; no member named ({string.Join(" / ", captured.LeftOut)})");
        var bytes = SceneRecords.Write(scene, out var problem) ?? [];
        var text = Encoding.UTF8.GetString(bytes);
        Assertions.Check(problem == null && text.Contains("Bea Rivers", StringComparison.Ordinal) && text.Contains("Cid Garlond", StringComparison.Ordinal) &&
                         !text.Contains("Pose Four", StringComparison.Ordinal) && !text.Contains("Old list name", StringComparison.Ordinal) && !text.Contains(YourName, StringComparison.Ordinal),
            $"stand-ins: the members' names are in the file (the user's own), no game name of a spawn nor yours ({problem})");
        var back = SceneRecords.Read(bytes);
        Assertions.Check(back is { Scene: { } read, LeftOut.Count: 0 } && read.Actors.Select(actor => actor.Name).SequenceEqual(["Actor 1", "Bea Rivers", "Cid Garlond"]) &&
                         read.Actors.Skip(1).All(actor => actor.Links == null && actor.Look?.Nickname == actor.Name),
            $"stand-ins: the scene reads back whole with both names, so the save isn't refused ({back.Problem})");
        Assertions.Check(scene.Actors.Select(actor => actor.Player).SequenceEqual([false, true, true]) && back.Scene?.Actors.Select(actor => actor.Player).SequenceEqual([false, true, true]) == true &&
                         text.Split("\"Player\"").Length - 1 == 2,
            "stand-ins: both are marked a player character's name, written for them alone (an older file, without the field, reads as no player's) and read back");
        // A spawn a scene load named after a member (SceneSaver passes the player's name it goes by): saved under it, marked again.
        var reloaded = Capture(Input(you, new CaptureActor(clone, ActorKind.Ours, "Pose Four", "Bea Rivers", Place(SpawnAt, 1), null, false, Spawn(clone, "Pose Four"),
            Member: "Bea Rivers")), Fake()).Scene;
        Assertions.Check(reloaded?.Actors[1] is { Name: "Bea Rivers", Player: true }, "a reloaded member's spawn is saved under the name again, still marked a player's");
        var one =Capture(Input(you, new CaptureActor(copy, ActorKind.Together, "Cid Garlond", null, Place(TwoAt, 0), null, false, Member: "Cid Garlond")), Fake());
        Assertions.Check(one.LeftOut.Where(item => item.Contains("stand-in", StringComparison.Ordinal)).SequenceEqual([SceneCapture.StandInsNote(1)]) && SceneCapture.StandInsNote(1).StartsWith("1 GPose Together stand-in was saved", StringComparison.Ordinal) &&
                         SceneCapture.StandInsNote(2).StartsWith("2 GPose Together stand-ins were saved", StringComparison.Ordinal),
            $"stand-ins: one saved, the note in the singular ({string.Join(" / ", one.LeftOut)})");
    }

    static void LightSetupsTaken()
    {
        // "Lamps" holds Light 1 with a centre set on spawn 202; "Spare" a centre set on another plugin's actor (206), which no scene saves;
        // "Cast" is an Actors folder a stray centre names, which only a Lights folder keeps.
        var tree = new SceneTree();
        var lamps = tree.Create("Lamps", SceneGroup.Lights).Folder!.Value;
        var spare = tree.Create("Spare", SceneGroup.Lights).Folder!.Value;
        var cast = tree.Create("Cast", SceneGroup.Actors).Folder!.Value;
        tree.Move(SceneNode.Of(SceneItem.Light(1)), lamps);
        var group = new LightSetupGroup(LightAt + new Vector3(0, 0.5f, 1), 2.2f, 1.25f, -40, 1.5f, OneId);
        var input = Input();
        input = input with
        {
            Lights = [.. input.Lights.Select((light, i) => light with { Id = i + 1 })],
            Folders = tree.Folders,
            Setups = new Dictionary<Guid, LightSetupGroup> { [lamps] = group, [spare] = group with { Subject = OtherId }, [cast] = group },
        };
        var captured = Capture(input, Fake());
        Assertions.Require(captured.Scene is not null, $"setups: the scene is captured ({captured.Problem})");
        var scene = captured.Scene!;
        var into = ScenePlacement.Into(scene.Origin);
        var saved = scene.Folders.Single(folder => folder.Name == "Lamps").Setup;
        Assertions.Check(saved is { } setup && Near(setup.Centre, into.Point(group.Centre)) && MathF.Abs(setup.Yaw - into.Facing(group.Yaw)) < Tolerance &&
                         setup.Size == 1.25f && setup.Turn == -40 && setup.Strength == 1.5f && setup.Subject == scene.Actors[1].Id,
            "setups: a Lights folder's centre is saved in the frame, its yaw turned as a facing, the controls kept, its actor by the id the scene gave it");
        Assertions.Check(scene.Folders.Single(folder => folder.Name == "Spare").Setup is { Subject: null } && Has(captured, "Folder 'Spare': its lighting setup was set on an actor the scene doesn't include"),
            $"setups: one set on an actor the scene leaves out is saved on no one, listed ({string.Join(" / ", captured.LeftOut)})");
        Assertions.Check(scene.Folders.Single(folder => folder.Name == "Cast").Setup == null, "setups: only a Lights folder keeps one");
        var bytes = SceneRecords.Write(scene, out var problem);
        Assertions.Check(bytes != null && SceneRecords.Read(bytes) is { Scene: { } back, LeftOut.Count: 0 } && back.Folders.Select(folder => folder.Setup).SequenceEqual(scene.Folders.Select(folder => folder.Setup)),
            $"setups: the scene with them is written and read back whole, nothing left out, so the save isn't refused ({problem})");
        var none = Capture(input with { Setups = null }, Fake());
        Assertions.Check(none.Scene is { } plain && plain.Folders.All(folder => folder.Setup == null), "setups: no centres in the session, none in the scene");
    }

    static void GobosTaken()
    {
        // Light 1 made a spot light with a texture (P9.7).
        const string gobo = "bgcommon/hou/indoor/general/0954/texture/fun_b0_m0954_0d_i.tex";
        var input = Input();
        var spot = LightDefaults.For((uint)LightShapeId.SpotLight)!.Value with { Position = LightAt };
        input = input with { Lights = [input.Lights[0] with { Read = new LightRead(spot, 0, true), Gobo = gobo }, input.Lights[1]] };
        var captured = Capture(input, Fake());
        Assertions.Require(captured.Scene is not null, $"gobos: the scene is captured ({captured.Problem})");
        var scene = captured.Scene!;
        Assertions.Check(scene.Lights[0].Light.Gobo == gobo, "gobos: a light's texture is kept in its record");
        var bytes = SceneRecords.Write(scene, out var problem);
        Assertions.Check(bytes != null && SceneRecords.Read(bytes) is { Scene: { } back } && back.Lights[0].Light.Gobo == gobo,
            $"gobos: the scene with the texture is written and read back ({problem})");
        var plain = Capture(Input(), Fake()).Scene!;
        Assertions.Check(plain.Lights[0].Light.Gobo == null, "gobos: a light without one keeps none");
    }

    static void BoneLinksTaken()
    {
        // Light 1 on spawn 202's hand, the prop on another plugin's actor (206), which no scene saves.
        var input = Input();
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f);
        input = input with
        {
            Lights = [.. input.Lights.Select((light, i) => light with { Id = i + 1 })],
            Links = new Dictionary<BoneLinkTarget, BoneLink>
            {
                [BoneLinkTarget.Light(1)] = new(OneId, "j_te_r", new Vector3(0, 0.5f, 0), turn),
                [BoneLinkTarget.Prop(1)] = new(OtherId, "j_kao", Vector3.Zero, Quaternion.Identity),
            },
        };
        var captured = Capture(input, Fake());
        Assertions.Require(captured.Scene is not null, $"bone links: the scene is captured ({captured.Problem})");
        var scene = captured.Scene!;
        Assertions.Check(scene.Lights[0].Light.Link is { } link && link.Actor == scene.Actors[1].Id && link.Bone == "j_te_r" && link.Offset == new Vector3(0, 0.5f, 0) &&
                         link.Turn == turn,
            "bone links: a light's link is kept with its actor by the id the scene gave it, its bone, offset and turn as they were");
        Assertions.Check(scene.Props[0].Prop.Link == null && Has(captured, "is attached to an actor the scene doesn't include"),
            $"bone links: a prop attached to an actor the scene leaves out is kept unattached, listed ({string.Join(" / ", captured.LeftOut)})");
        var bytes = SceneRecords.Write(scene, out var problem);
        Assertions.Check(bytes != null && SceneRecords.Read(bytes) is { Scene: { } back } && back.Lights[0].Light.Link == scene.Lights[0].Light.Link,
            $"bone links: the scene with the link is written and read back ({problem})");
    }

    static void Folders()    {
        // "Cast" holds You, spawn 202, a spawn still drawing (left out) and the empty "Inner"; "Set" holds the prop, "Lamps" (hidden) both lights
        // (Light 2 left out), "Cams" the default camera (never saved) and "Close"; "Spare" is empty. One group each (U2).
        var tree = new SceneTree();
        var cast = tree.Create("Cast", SceneGroup.Actors).Folder!.Value;
        var inner = tree.Create("Inner", SceneGroup.Actors, cast).Folder!.Value;
        var set = tree.Create("Set", SceneGroup.Props).Folder!.Value;
        var lamps = tree.Create("Lamps", SceneGroup.Lights).Folder!.Value;
        var cams = tree.Create("Cams", SceneGroup.Cameras).Folder!.Value;
        tree.Create("Spare", SceneGroup.Actors);
        foreach (var item in new[] { SceneItem.Actor(YouId, true), SceneItem.Actor(OneId, false), SceneItem.Actor(DrawingId, false) })
            tree.Move(SceneNode.Of(item), cast, SceneNode.Of(inner));
        tree.Move(SceneNode.Of(SceneItem.Prop(1)), set);
        foreach (var item in new[] { SceneItem.Light(1), SceneItem.Light(2) })
            tree.Move(SceneNode.Of(item), lamps);
        foreach (var item in new[] { SceneItem.Camera(0), SceneItem.Camera(1) })
            tree.Move(SceneNode.Of(item), cams);
        tree.SetHidden(lamps, true);
        var input = Input();
        input = input with
        {
            Lights = [.. input.Lights.Select((light, i) => light with { Id = i + 1 })],
            Cameras = [.. input.Cameras.Select((camera, i) => camera with { Id = i })],
            Folders = tree.Folders,
        };
        var captured = Capture(input, Fake());
        Assertions.Require(captured.Scene is not null, $"folders: the scene is captured ({captured.Problem})");
        var scene = captured.Scene!;
        var close = scene.Cameras.Single(camera => camera.Camera.Name == "Close");
        Assertions.Check(scene.Folders.Count == 6 && scene.Folders[0] is { Name: "Cast", Parent: null, Hidden: false, Kind: SceneGroup.Actors } && scene.Folders[0].Id == cast &&
                         scene.Folders[0].Children.SequenceEqual([scene.Actors[0].Id, scene.Actors[1].Id, inner]) &&
                         scene.Folders[1] is { Name: "Inner", Kind: SceneGroup.Actors, Children.Count: 0 } && scene.Folders[1].Parent == cast,
            "folders: kept with their names, parents and groups, each child by the id the scene gave its part; a spawn left out is left out of its folder too");
        Assertions.Check(scene.Folders[2] is { Name: "Set", Kind: SceneGroup.Props } && scene.Folders[2].Children.SequenceEqual([scene.Props[0].Id]) &&
                         scene.Folders[3] is { Name: "Lamps", Hidden: true, Kind: SceneGroup.Lights } && scene.Folders[3].Children.SequenceEqual([scene.Lights[0].Id]) &&
                         scene.Folders[4] is { Name: "Cams", Kind: SceneGroup.Cameras } && scene.Folders[4].Id == cams && scene.Folders[4].Children.SequenceEqual([close.Id]) &&
                         scene.Folders[5] is { Name: "Spare", Children.Count: 0 },
            "folders: a hidden folder keeps its hide; a light left out and the default camera aren't children; an empty folder is kept");
        var bytes = SceneRecords.Write(scene, out var problem);
        var back = bytes != null ? SceneRecords.Read(bytes) : null;
        Assertions.Check(back is { Scene: { } read, LeftOut.Count: 0 } && read.Folders.Count == 6 &&
                         read.Folders.Zip(scene.Folders).All(pair => pair.First.Id == pair.Second.Id && pair.First.Name == pair.Second.Name &&
                                                                     pair.First.Parent == pair.Second.Parent && pair.First.Hidden == pair.Second.Hidden &&
                                                                     pair.First.Kind == pair.Second.Kind && pair.First.Children.SequenceEqual(pair.Second.Children)),
            $"folders: the scene with its folders is written and read back whole ({problem ?? back?.Problem})");
        var none = Capture(Input(), Fake());
        Assertions.Check(none.Scene is { Folders.Count: 0 }, "folders: no folders in the session, none in the scene");
    }

    private const float Tolerance = 1e-4f;

    private const string YourName = "Wol Light", OtherName = "Other Player", McdfPath = @"C:\Users\Someone\Desktop\char.mcdf";

    private static readonly Vector3 Lift = new(0, 0.1f, 0);

    private static readonly Vector3 YouAt = new(100.5f, -3.25f, 77.125f), SpawnAt = new(102, -3.25f, 80), TwoAt = new(98, -3, 75);

    private const float YourYaw = 0.75f;

    private static readonly PartnerLink Collection = new(new Guid("11111111-2222-3333-4444-555555555555"), "MCPTest"),
        Design = new(new Guid("21111111-2222-3333-4444-555555555555"), "Red dress");

    private static readonly ActorId YouId = new(201, 0x1000), OneId = new(202, 0x2000), TwoId = new(203, 0x3000), ThreeId = new(204, 0x4000),
        OtherId = new(206, 0x6000), DrawingId = new(207, 0x7000), UndrawnId = new(208, 0x8000);

    /// <summary>Counts every read, by object index, and answers as set.</summary>
    private sealed class Reads : ISceneReads
    {
        public readonly List<int> Poses = [], Looks = [], Glamourers = [];
        public readonly Dictionary<int, LinkIdentity?> Identities = [];
        public readonly Dictionary<string, long> Sizes = new(StringComparer.OrdinalIgnoreCase) { [McdfPath] = 4096 };
        public LinkOutcome Outcome = new(LinkStatus.Done);

        public bool GlamourerAvailable { get; set; } = true;

        public PoseFile? Pose(int objectIndex, out string? problem)
        {
            Poses.Add(objectIndex);
            problem = null;
            return new PoseFile("Instant", ImmutableDictionary.CreateRange(StringComparer.Ordinal, new Dictionary<string, MotionTransform>
            {
                ["j_kosi"] = new(new Vector3(0.1f, 0.2f, 0), Quaternion.Identity, Vector3.One),
            }));
        }

        public IReadOnlyDictionary<int, string>? Rests(int objectIndex) => objectIndex == 201 ? new Dictionary<int, string> { [0] = "0123456789ABCDEF" } : new Dictionary<int, string>();

        public CharaFile? Look(int objectIndex, out string? problem)
        {
            Looks.Add(objectIndex);
            problem = null;
            // As the .chara export reads it: its nickname the list's name, which may be a game name.
            return CharaFiles.Read(Encoding.UTF8.GetBytes($"{{\"Race\":\"Hyur\",\"Gender\":\"Feminine\",\"Tribe\":\"Midlander\",\"ModelType\":0,\"Nickname\":\"{YourName}\"}}"), out _);
        }

        public LinkIdentity? Identity(ActorId actor) => Identities.TryGetValue(actor.ObjectIndex, out var identity) ? identity : null;

        public (LinkOutcome Outcome, string? State) Glamourer(int objectIndex)
        {
            Glamourers.Add(objectIndex);
            return (Outcome, Outcome.Status == LinkStatus.Done ? "AAEC" : null);
        }

        public long? FileSize(string path) => Sizes.TryGetValue(path, out var size) ? size : null;
    }

    private static Reads Fake()
    {
        var reads = new Reads();
        reads.Identities[201] = new LinkIdentity(YourName, true);
        reads.Identities[202] = new LinkIdentity("Pose One", false);
        reads.Identities[203] = new LinkIdentity(YourName, true);
        reads.Identities[204] = new LinkIdentity("Pose Three", false);
        return reads;
    }

    private static SpawnView Spawn(ActorId id, string name, bool settled = true) =>
        new(new SpawnedActor(1, (ushort)id.ObjectIndex, id.Address), name, 201, settled ? SpawnStage.Ready : SpawnStage.Drawing, settled, null, [], false, false);

    private static ActorPlace Place(Vector3 grounded, float yaw) => new(grounded + Lift, Lift, yaw);

    private static readonly CameraView View = new(new Vector2(0.5f, -0.2f), Vector2.Zero, 3, 0, 0);

    private static CameraSetup Setup(ActorId? orbit, Vector3? at = null, CameraTrack? track = null) => new(new Vector3(0, 0.1f, 0), at, true, false, true, false, orbit, track);

    private static readonly Vector3 PropAt = new(101, -3, 79), LightAt = new(99, -1, 78), FlyAt = new(103, -1.5f, 76);

    private static SceneCaptureInput Input(params CaptureActor[] actors) => new(132, 2, actors.Length > 0 ? actors : Actors(),
        [new PropView(1, "Sword", new PropModel(201, 5, 1), 3, 0, new ActorTransform(PropAt, Quaternion.Identity, Vector3.One), false, 0x9000, false)],
        [
            new CaptureLight("Light 1", new LightRead(LightDefaults.For((uint)LightShapeId.PointLight)!.Value with { Position = LightAt }, 0, true), true),
            new CaptureLight("Light 2", null, false),
        ],
        [
            new CaptureCamera(CameraList.DefaultName, CameraKind.Default, Setup(null), View, default, false),
            new CaptureCamera("Close", CameraKind.Game, Setup(OneId, SpawnAt, new CameraTrack(CameraTrackMode.Follow, OneId, ["j_kao"])), View, default, true),
            new CaptureCamera("Other's", CameraKind.Game, Setup(OtherId, null, new CameraTrack(CameraTrackMode.Aim, OtherId, ["j_kao"])), View, default, false),
            new CaptureCamera("Fly", CameraKind.Free, Setup(null), View, new FreeState(new FreePose(FlyAt, 1.2f, -0.3f), 2, true, true), false),
            new CaptureCamera("Unread", CameraKind.Game, null, null, default, false),
        ],
        new EnvironmentRecord(new EnvironmentTime(600, 3), 2, [], true));

    /// <summary>Tracked in a list order with You third, to check You is saved first.</summary>
    private static CaptureActor[] Actors() =>
    [
        new(OtherId, ActorKind.NotOurs, OtherName, null, Place(TwoAt, 0), null, false),
        new(OneId, ActorKind.Ours, "Pose One", null, Place(SpawnAt, -2), null, false, Spawn(OneId, "Pose One") with
        {
            CollectionLink = Collection, DesignLink = Design, Mcdf = new McdfOnSpawn(McdfPath, Guid.NewGuid(), "folder"),
        }),
        new(YouId, ActorKind.Yours, YourName, null, Place(YouAt, YourYaw), null, false),
        // Renamed to your game name, which no file may hold; its profile copied from its source has no id.
        new(TwoId, ActorKind.Ours, "Pose Two", " wol light ", Place(TwoAt, 1), null, true, Spawn(TwoId, "Pose Two") with { CustomizePlus = true }),
        new(ThreeId, ActorKind.Ours, "Pose Three", "Hero", Place(TwoAt, 0), null, false, Spawn(ThreeId, "Pose Three") with { CollectionLink = Collection, Parented = true }),
        new(DrawingId, ActorKind.Ours, "Pose Five", null, Place(TwoAt, 0), null, false, Spawn(DrawingId, "Pose Five", settled: false)),
        new(UndrawnId, ActorKind.Ours, "Pose Six", null, null, null, false, Spawn(UndrawnId, "Pose Six")),
    ];

    private static SceneCaptured Capture(SceneCaptureInput input, Reads reads) => SceneCapture.Capture(input, reads, new DateTime(2026, 12, 5, 10, 30, 0, DateTimeKind.Utc));

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < Tolerance;

    private static bool SameAngle(float a, float b) => MathF.Abs(CameraMaths.Wrap(a - b)) < Tolerance;

    private static bool Has(SceneCaptured captured, string part) => captured.LeftOut.Any(item => item.Contains(part, StringComparison.Ordinal));

    static void TakenAndLeftOut()
    {
        var reads = Fake();
        var captured = Capture(Input(), reads);
        Assertions.Check(captured.Scene is { } scene && captured.Problem == null && scene.Actors.Count == 4 && scene.Actors[0].You && scene.Actors.Count(actor => actor.You) == 1,
            $"capture: You and three spawns are taken, You first though the list had it third ({captured.Problem})");
        Assertions.Check(reads.Poses.Order().SequenceEqual([201, 202, 203, 204]) && reads.Looks.Order().SequenceEqual([201, 202, 203, 204]),
            $"capture: poses and looks are read off the taken actors only ({string.Join(",", reads.Poses)})");
        Assertions.Check(Has(captured, "Skipped an actor that isn't a spawned actor") && Has(captured, "Skipped an actor that's still loading") &&
                         Has(captured, "Skipped an actor that isn't loaded"),
            $"capture: another plugin's actor, a spawn still drawing and one not drawn are listed with why ({string.Join(" / ", captured.LeftOut)})");
        Assertions.Check(captured.Missing!.Order().SequenceEqual([SceneCapture.ActorNotLoaded, SceneCapture.ActorLoading]),
            $"capture: what a save over the scene would lose is the actors not there yet, not another plugin's ({string.Join(" / ", captured.Missing!)})");
        Assertions.Check(captured.Scene!.Actors[0] is { Links: null, Pose: not null, Look: not null } && captured.Scene.Actors[2].Hidden && !captured.Scene.Actors[1].Hidden,
            "capture: You has no links; pose, look and hidden are kept");
        var weights = ExpressionWeights.Of(801, 1, [0.5f, .. new float[ExpressionData.Ids.Length - 1]]);
        var actors = Actors();
        actors[2] = actors[2] with { Expressions = weights };
        Assertions.Check(Capture(Input(actors), Fake()).Scene!.Actors[0].Expressions == weights && captured.Scene.Actors.All(actor => actor.Expressions == null),
            "capture: your face expression weights are kept with your pose; actors without have none");
        actors = Actors();
        actors[2] = actors[2] with { Frozen = true };
        Assertions.Check(Capture(Input(actors), Fake()).Scene!.Actors.Select(actor => actor.Frozen).SequenceEqual([true, false, false, false]) &&
                         captured.Scene.Actors.All(actor => !actor.Frozen),
            "capture: an actor GPose's motion freeze holds is saved frozen; the others aren't");
    }

    /// <summary>A crowded spot: your copy at 200 (the list's You), another player's copy at 201: you are captured from 200, 201 is left out.</summary>
    static void YouAt200()
    {
        var you = new ActorId(200, 0x1000);
        var reads = Fake();
        var captured = Capture(Input(
            new CaptureActor(YouId, ActorKind.NotOurs, OtherName, null, Place(TwoAt, 0), null, false),
            new CaptureActor(you, ActorKind.Yours, YourName, null, Place(YouAt, YourYaw), null, false),
            new CaptureActor(OneId, ActorKind.Ours, "Pose One", null, Place(SpawnAt, -2), null, false, Spawn(OneId, "Pose One"))), reads);
        Assertions.Check(captured.Scene is { } scene && scene.Actors.Count == 2 && scene.Actors[0].You && reads.Poses.Order().SequenceEqual([200, 202]) &&
                         Has(captured, "Skipped an actor that isn't a spawned actor"),
            $"capture: your copy at 200 is You and the origin; another player's copy at 201 is left out ({captured.Problem})");
    }

    static void LinksTaken()
    {
        var reads = Fake();
        var scene = Capture(Input(), reads);
        var one = scene.Scene!.Actors[1];
        Assertions.Check(one.Links is { } links && links.Collection == Collection && links.Design == Design && links.Profile == null && links.Glamourer == "AAEC" &&
                         links.Mcdf == new SceneMcdf("char.mcdf", 4096),
            "links: a spawn's collection and design by id and name, its Glamourer state, its MCDF by file name and size");
        Assertions.Check(scene.Scene.Actors[2].Links == null && Has(scene, "Customize+ profile was copied from another actor and has no ID"),
            "links: a clone's copied Customize+ profile, with no id, isn't kept and is listed");
        Assertions.Check(scene.Scene.Actors[3].Links == null && Has(scene, "Penumbra links it to another actor"),
            "links: a spawn Penumbra ties to another object keeps its look only, listed");

        var gone = Fake();
        gone.Sizes.Clear();
        var withoutFile = Capture(Input(), gone);
        Assertions.Check(withoutFile.Scene!.Actors[1].Links is { Mcdf: null, Collection: not null } && Has(withoutFile, "MCDF file is missing or empty"),
            "links: an MCDF whose file is gone isn't named, the other links stay");

        var actors = Actors();
        actors[1] = actors[1] with { Spawn = actors[1].Spawn! with { Mcdf = new McdfOnSpawn(@"D:\Mods\Wol Light 2026.mcdf", Guid.NewGuid(), "f"),
            CollectionLink = Collection with { Name = "wol light's mods" } } };
        var named = Fake();
        named.Sizes[@"D:\Mods\Wol Light 2026.mcdf"] = 10;
        var scrubbed = Capture(Input(actors), named);
        Assertions.Check(scrubbed.Scene!.Actors[1].Links is { Mcdf: null, Collection: { } kept } && kept.Id == Collection.Id && kept.Name == "Collection" &&
                         Has(scrubbed, "MCDF file's name contains a character name") && Has(scrubbed, "collection's name contains a character name"),
            "links: an MCDF or link name holding a game name: the MCDF left out, the link kept by its id with a plain name");

        var none = Actors();
        none[1] = none[1] with { Spawn = none[1].Spawn! with { CollectionLink = new PartnerLink(Guid.Empty, "None") } };
        var withNone = Capture(Input(none), Fake());
        Assertions.Check(withNone.Scene!.Actors.Count == 4 && withNone.Scene.Actors[1].Links is { Collection: null, Design: not null } && Has(withNone, "its collection wasn't saved"),
            "links: a collection with no id (Penumbra's None) is left out and listed; the spawn and its other links stay");
    }

    static void GlamourerRule()
    {
        var reads = Fake();
        var captured = Capture(Input(), reads);
        Assertions.Check(reads.Glamourers.SequenceEqual([202]),
            $"glamourer: read once, off the spawn tied to its own name; never off 201, a spawn tied to you, a parented one or one left out ({string.Join(",", reads.Glamourers)})");
        Assertions.Check(Has(captured, "Glamourer state wasn't saved because Glamourer doesn't link it to its own name"), "glamourer: a spawn tied to another player is listed, its look kept");

        foreach (var (identity, what) in new (LinkIdentity?, string)[]
                 {
                     (new LinkIdentity("Pose One", true), "tied to you"), (null, "with no identity"), (new LinkIdentity("Pose Two", false), "tied to another spawn's name"),
                 })
        {
            var other = Fake();
            other.Identities[202] = identity;
            var result = Capture(Input(), other);
            Assertions.Check(other.Glamourers.Count == 0 && result.Scene!.Actors[1].Links is { Glamourer: null, Collection: not null },
                $"glamourer: not read off our spawn {what}; its other links stay");
        }
        var off = Fake();
        off.GlamourerAvailable = false;
        Capture(Input(), off);
        Assertions.Check(off.Glamourers.Count == 0, "glamourer: not read at all without Glamourer");
        var locked = Fake();
        locked.Outcome = new LinkOutcome(LinkStatus.Locked);
        var lockedScene = Capture(Input(), locked);
        Assertions.Check(lockedScene.Scene!.Actors[1].Links!.Glamourer == null && Has(lockedScene, "another plugin has locked it"), "glamourer: a locked state isn't kept, listed");

        var you = Actors()[2];
        var ownName = new LinkIdentity("Pose One", false);
        Assertions.Check(!SceneCapture.ReadsGlamourer(you with { Spawn = Spawn(YouId, "Pose One") }, ownName, YouId.ObjectIndex) &&
                         !SceneCapture.ReadsGlamourer(you with { Kind = ActorKind.Ours, Spawn = Spawn(YouId, "Pose One") }, ownName, YouId.ObjectIndex),
            "glamourer: never off object 201, whatever it is marked");
        var at200 = you with { Id = new ActorId(200, 0x1000), Kind = ActorKind.Ours, Spawn = Spawn(new ActorId(200, 0x1000), "Pose One") };
        Assertions.Check(!SceneCapture.ReadsGlamourer(at200, ownName, 200) && SceneCapture.ReadsGlamourer(at200, ownName, YouId.ObjectIndex),
            "glamourer: never off your copy at 200 either (a crowded spot), whatever it is marked");
        var one = Actors()[1];
        Assertions.Check(SceneCapture.ReadsGlamourer(one, new LinkIdentity("pose one", false), YouId.ObjectIndex) && !SceneCapture.ReadsGlamourer(one with { Spawn = one.Spawn! with { Settled = false } }, ownName, YouId.ObjectIndex) &&
                         !SceneCapture.ReadsGlamourer(one with { Spawn = one.Spawn! with { Parented = true } }, ownName, YouId.ObjectIndex) &&
                         !SceneCapture.ReadsGlamourer(one with { Kind = ActorKind.NotOurs }, ownName, YouId.ObjectIndex),
            "glamourer: the rule holds a settled, unparented spawn of ours tied to its own name (case ignored), and nothing else");
    }

    static void Names()
    {
        var captured = Capture(Input(), Fake());
        var scene = captured.Scene!;
        Assertions.Check(scene.Actors.Select(actor => actor.Name).SequenceEqual(["Actor 1", "Actor 2", "Actor 3", "Hero"]),
            $"names: in scene order, You is Actor 1; a rename is kept unless it is any tracked actor's game name ({string.Join(", ", scene.Actors.Select(actor => actor.Name))})");
        Assertions.Check(scene.Actors.All(actor => actor.Look?.Nickname == actor.Name), "names: each look's nickname is the saved name");
        var text = Encoding.UTF8.GetString(SceneRecords.Write(scene, out var problem) ?? []);
        Assertions.Check(problem == null && text.Length > 0 && new[] { YourName, OtherName, "Pose One", "Pose Two", "Carbuncle", "Someone", "Desktop" }
                             .All(name => !text.Contains(name, StringComparison.OrdinalIgnoreCase)),
            $"names: no game name and no path anywhere in the file's bytes ({problem})");
    }

    static void OriginAndFrame()
    {
        var scene = Capture(Input(), Fake()).Scene!;
        Assertions.Check(Near(scene.Origin.Position, YouAt) && scene.Origin.Yaw == YourYaw, "origin: 201's drawn spot less its draw offset's height, and its yaw");
        Assertions.Check(Near(scene.Actors[0].Spot, Vector3.Zero) && SameAngle(scene.Actors[0].Yaw, 0), "frame: You stands at the origin, facing yaw 0");
        var back = ScenePlacement.OutOf(scene.Origin);
        Assertions.Check(Near(back.Point(scene.Actors[1].Spot), SpawnAt) && SameAngle(back.Facing(scene.Actors[1].Yaw), -2),
            "frame: a spawn's grounded spot and yaw, placed back where saved, are the world's");
        Assertions.Check(!Near(scene.Actors[1].Spot, SpawnAt - YouAt), "frame: spots turn with your yaw, not only move by your spot");
        Assertions.Check(Near(back.Point(scene.Props[0].Prop.Transform.Position), PropAt) && Near(back.Point(scene.Lights[0].Light.Values.Position), LightAt) &&
                         Near(back.Point(scene.Cameras.Single(camera => camera.Camera.Kind == CameraKind.Free).Camera.Free!.Value.Pose.Position), FlyAt) &&
                         Near(back.Point(scene.Cameras[0].Camera.Setup.Fixed!.Value), SpawnAt),
            "frame: a prop, a light, a free camera and a fixed camera position are in the same frame");

        var edited = Actors();
        var original = new ActorTransform(YouAt + Lift, ScenePlacement.Turn(YourYaw), Vector3.One);
        var moved = new ActorTransform(new Vector3(110, -3, 70), Quaternion.Identity, new Vector3(1.2f));
        edited[2] = edited[2] with { Place = new ActorPlace(moved.Position, Lift, YourYaw), Model = new ModelPose(original, moved) };
        var withEdit = Capture(Input(edited), Fake()).Scene!;
        var placed = ScenePlacement.OutOf(withEdit.Origin);
        Assertions.Check(Near(withEdit.Origin.Position, YouAt) && withEdit.Actors[0].Model is { } model && Near(placed.Point(model.Value.Position), moved.Position) &&
                         Near(placed.Point(model.Original.Position), original.Position) && model.Value.Scale == moved.Scale,
            "origin: with a model edit on 201 the origin is its original (the game's spot), and the edit is saved in the frame");

        var turned = Actors();
        turned[2] = turned[2] with { Place = Place(YouAt, 3.1f) };
        turned[1] = turned[1] with { Place = Place(SpawnAt, -3.1f) };
        var wrapped = Capture(Input(turned), Fake()).Scene!;
        Assertions.Check(wrapped.Actors.All(actor => MathF.Abs(actor.Yaw) <= MathF.PI) && SameAngle(wrapped.Actors[1].Yaw, -6.2f), "frame: yaws are wrapped to -pi to pi");
    }

    /// <summary>What the effects follow is kept by the scene's ids, never the session's; a copy of a world light keeps where that light stands and its shape.</summary>
    static void EffectsAndWorldLights()
    {
        var effects = new PostFxRecord(GodRaySettings.Default with { Enabled = true, SourceMode = GodRaySourceMode.Light, LinkedLightId = 4 },
            DofSettings.Default with { Enabled = true, FocusMode = DofFocusMode.TargetEyeAF, TargetActorIndex = OneId.ObjectIndex });
        var original = new WorldLightSpot(new Vector3(20, 5, -7), (uint)LightShapeId.SpotLight);
        var values = LightDefaults.For((uint)LightShapeId.PointLight)!.Value with { Position = LightAt };
        var input = Input() with
        {
            Effects = effects, WorldOff = 2,
            Lights = [new CaptureLight("Key", new LightRead(values, 0, true), false, 4), new CaptureLight("World light 5", new LightRead(values, 0, true), false, 5, World: original)],
        };
        var captured = Capture(input, Fake());
        var scene = captured.Scene!;
        Assertions.Check(scene.EffectLinks == new SceneEffectLinks(scene.Lights[0].Id, scene.Actors[1].Id) && scene.Effects is { GodRays.LinkedLightId: null, BokehDof.TargetActorIndex: null } &&
                         !Has(captured, "god rays") && !Has(captured, "depth of field"),
            "effects: the light and actor they follow are kept by the ids the scene gave them, the session's own left out");
        Assertions.Check(scene.Lights[0].World == null && scene.Lights[1].World == original && Has(captured, "2 world lights turned off aren't saved"),
            "world lights: a copy keeps the place of its original as the world's; those turned off without one are listed");

        var outside = Capture(input with { Lights = [], WorldOff = 0, Effects = effects with { BokehDof = effects.BokehDof! with { TargetActorIndex = OtherId.ObjectIndex } } }, Fake());
        Assertions.Check(outside.Scene is { EffectLinks: null, Effects: { GodRays.LinkedLightId: null, BokehDof.TargetActorIndex: null } } && Has(outside, "The god rays follow a light the scene doesn't include") &&
                         Has(outside, "The depth of field focuses on an actor the scene doesn't include") && !Has(outside, "world light"),
            "effects: following a light or actor the scene leaves out, they are saved following none, listed");
        var idle = Capture(input with { Lights = [], Effects = new PostFxRecord(GodRaySettings.Default with { Enabled = true, LinkedLightId = 9 }) }, Fake());
        Assertions.Check(idle.Scene is { EffectLinks: null, Effects.GodRays.LinkedLightId: null } && !Has(idle, "god rays"), "effects: a light picked but not used goes without a line");
    }

    static void OtherParts()
    {
        var captured = Capture(Input(), Fake());
        var scene = captured.Scene!;
        Assertions.Check(scene.Cameras.Count == 3 && scene.Cameras.All(camera => camera.Camera.Anchor == CameraAnchor.None && camera.Camera.Orbit == null) &&
                         scene.Cameras.Count(camera => camera.Current) == 1 && scene.Cameras[0].Current,
            "cameras: the default camera is skipped, the rest kept with no anchor and no orbit by name, the current one marked");
        Assertions.Check(scene.Cameras[0].Orbit == scene.Actors[1].Id && scene.Cameras[1].Orbit == null && Has(captured, "Camera 'Other's' orbits an actor the scene doesn't include") &&
                         Has(captured, "Skipped camera 'Unread'"),
            "cameras: an orbit becomes the saved actor's id, one on an actor left out is dropped and listed, one unread is left out");
        Assertions.Check(scene.Cameras[0].Track == scene.Actors[1].Id && scene.Cameras[0].Camera.Track == new CameraTrackLink(CameraTrackMode.Follow, null, ["j_kao"]) &&
                         scene.Cameras[0].Camera.Setup.Track == null && scene.Cameras[1].Track == null && scene.Cameras[1].Camera.Track == null &&
                         Has(captured, "Camera 'Other's' tracks an actor the scene doesn't include"),
            "cameras: tracked bones keep their actor by the saved id; on an actor left out they are dropped and listed");
        Assertions.Check(scene.Lights.Count == 1 && !scene.Lights[0].Light.Visible && scene.Lights[0].Light.Anchor == CameraAnchor.None && Has(captured, "Skipped Light 2"),
            "lights: kept off when turned off, anchor none; one the game no longer holds is listed");
        Assertions.Check(scene.Props.Count == 1 && scene.Props[0].Prop.Label == "Sword" && scene.Environment is { Weather: 2 } && scene.Territory == 132 && scene.Map == 2 &&
                         scene.Folders.Count == 0 && scene.Image == null,
            "parts: the prop, the environment, the territory and map; no folders yet, no picture");
        var empty = Capture(Input() with { Environment = new EnvironmentRecord(null, null, [], false) }, Fake());
        var bad = Capture(Input() with { Environment = new EnvironmentRecord(new EnvironmentTime(1440, 1), null, [], false) }, Fake());
        Assertions.Check(empty.Scene!.Environment == null && bad.Scene!.Environment == null && Has(bad, "Skipped the environment"),
            "environment: none when nothing is held; one its check refuses is listed");
        Assertions.Check(captured.Summary == "4 actors, 1 prop, 1 light, 3 cameras, the environment", $"summary: {captured.Summary}");
    }

    /// <summary>A game camera on the GPose target is saved orbiting that actor when it is one of the scene's other than you: a load has you as the target.</summary>
    static void TargetOrbits()
    {
        var input = Input() with
        {
            Cameras =
            [
                new CaptureCamera(CameraList.DefaultName, CameraKind.Default, Setup(null), View, default, false),
                new CaptureCamera("Target's", CameraKind.Game, Setup(null), View, default, true),
                new CaptureCamera("Hero's", CameraKind.Game, Setup(ThreeId), View, default, false),
                new CaptureCamera("Fly", CameraKind.Free, Setup(null), View, new FreeState(new FreePose(FlyAt, 1.2f, -0.3f), 2, true, true), false),
            ],
        };
        var onSpawn = Capture(input with { Target = OneId.ObjectIndex }, Fake());
        var scene = onSpawn.Scene!;
        Assertions.Check(scene.Cameras.Select(camera => camera.Orbit).SequenceEqual([scene.Actors[1].Id, scene.Actors[3].Id, null]),
            "target: a game camera on the GPose target orbits that spawn by its saved id; one with its own orbit and a free camera stay as they are");
        Assertions.Check(SceneRecords.Read(SceneRecords.Write(scene, out _)!) is { LeftOut.Count: 0, Scene: { } back } && back.Cameras[0].Orbit == scene.Actors[1].Id,
            "target: the orbit is in the file");
        foreach (var (target, what) in new[] { (YouId.ObjectIndex, "you"), (OtherId.ObjectIndex, "an actor the scene leaves out"), (DrawingId.ObjectIndex, "a spawn still loading"), (-1, "nothing") })
        {
            var captured = Capture(input with { Target = target }, Fake());
            Assertions.Check(captured.Scene!.Cameras[0].Orbit == null && captured.Scene.Cameras[1].Orbit == captured.Scene.Actors[3].Id && !Has(captured, "Camera 'Target's'"),
                $"target: with {what} as the target the camera is saved on the GPose target, as it is");
        }
    }

    static void TooManyParts()
    {
        var values = LightDefaults.For((uint)LightShapeId.PointLight)!.Value with { Position = LightAt };
        SceneCaptured With(int count) =>
            Capture(Input() with { Lights = [.. Enumerable.Range(1, count).Select(i => new CaptureLight($"Light {i}", new LightRead(values, 0, true), false, i))] }, Fake());
        Assertions.Check(With(SceneRecords.MaxLights).Scene?.Lights.Count == SceneRecords.MaxLights, "too many: as many lights as a scene holds are captured");
        var over = With(SceneRecords.MaxLights + 1);
        Assertions.Check(over.Scene == null && over.Problem == $"The scene can't be saved: It has more than {SceneRecords.MaxLights} lights.",
            $"too many: a light more and the capture says why, as with props ({over.Problem})");
    }

    static void Refusals()
    {
        var actors = Actors();
        var noYou = Capture(Input(actors.Where(actor => actor.Kind != ActorKind.Yours).ToArray()), Fake());
        Assertions.Check(noYou.Scene == null && noYou.Problem == SceneCapture.NoYou, "refused: no capture without 201 tracked, never a zero origin");
        actors[2] = actors[2] with { Place = null };
        var undrawn = Capture(Input(actors), Fake());
        Assertions.Check(undrawn.Scene == null && undrawn.Problem == SceneCapture.YouNotDrawn, "refused: no capture while 201 isn't drawn");
        var nan = Actors();
        nan[1] = nan[1] with { Place = new ActorPlace(new Vector3(float.NaN), Lift, 0) };
        var partial = Capture(Input(nan), Fake());
        Assertions.Check(partial.Scene is { Actors.Count: 3 } && partial.Scene.Cameras[0].Orbit == null && Has(partial, "Skipped Actor 2:"),
            "left out: an actor its check refuses goes, with the camera orbit on it; the rest is captured");
    }

    static void SavePathRule()
    {
        var temp = Path.GetTempPath();
        Assertions.Check(SceneFiles.TestPathProblem(Path.Combine(temp, "p82", "Scene.ipscene"), temp) == null, "save path: a .ipscene under the temp folder is taken");
        Assertions.Check(SceneFiles.TestPathProblem(Path.Combine(temp, "Scene.pose"), temp) != null && SceneFiles.TestPathProblem(Path.Combine(temp, "Scene"), temp) != null,
            "save path: another extension, or none, is refused");
        Assertions.Check(SceneFiles.TestPathProblem(@"C:\Windows\Scene.ipscene", temp) != null && SceneFiles.TestPathProblem(Path.Combine(temp, "..", "Scene.ipscene"), temp) != null &&
                         SceneFiles.TestPathProblem("", temp) != null,
            "save path: outside the temp folder, climbing out of it, or no path, is refused");

        // The Bridge's MCDF picks (P9.4) under the same rule.
        Assertions.Check(SceneFiles.TestPickProblem(Path.Combine(temp, "p94", "Moved.MCDF"), temp) == null && SceneFiles.TestPickProblem(SceneLoads.Ignore, temp) == null,
            "mcdf pick: a .mcdf under the temp folder, or \"\" to ignore it, is taken");
        Assertions.Check(SceneFiles.TestPickProblem("Moved.mcdf", temp) is { } relative && relative.Contains("full path", StringComparison.Ordinal) &&
                         SceneFiles.TestPickProblem(@"p94\Moved.mcdf", temp) != null && SceneFiles.TestPickProblem(@"\Moved.mcdf", temp) != null,
            "mcdf pick: a path that isn't full is refused, whatever the folder it runs from");
        Assertions.Check(SceneFiles.TestPickProblem(@"C:\Windows\Moved.mcdf", temp) != null && SceneFiles.TestPickProblem(Path.Combine(temp, "..", "Moved.mcdf"), temp) != null &&
                         SceneFiles.TestPickProblem(Path.Combine(temp, "Moved.chara"), temp) != null && SceneFiles.TestPickProblem(Path.Combine(temp, "Scene.ipscene"), temp) != null &&
                         SceneFiles.TestPickProblem(" ", temp) != null,
            "mcdf pick: outside the temp folder, climbing out of it, another kind of file, or blank, is refused");
    }

    static void AtomicWrite()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"ip-scene-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var scene = Capture(Input(), Fake()).Scene!;
            var path = Path.Combine(folder, "Scene.ipscene");
            var problem = SceneFiles.Save(path, scene, out var bytes);
            var read = File.Exists(path) ? SceneRecords.Read(File.ReadAllBytes(path)) : null;
            Assertions.Check(problem == null && read?.Scene is { Actors.Count: 4 } && read.LeftOut.Count == 0 && bytes == new FileInfo(path).Length,
                $"write: the scene is written whole and reads back with nothing left out ({problem})");

            var kept = Path.Combine(folder, "Kept.ipscene");
            File.WriteAllText(kept, "old");
            var refused = SceneFiles.Save(kept, scene with { Origin = new SceneOrigin(Vector3.Zero, 4) }, out var none);
            Assertions.Check(refused != null && none == 0 && File.ReadAllText(kept) == "old", $"write: a scene that can't be written leaves the old file as it was ({refused})");
            string? blocked;
            // Held open without delete sharing: a write in place would go through, a move over it can't.
            using (new FileStream(kept, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                blocked = SceneFiles.Save(kept, scene, out _);
            Assertions.Check(blocked != null && File.ReadAllText(kept) == "old",
                $"write: the scene goes to a temp file moved over the target, never written in place: a target that can't be replaced keeps its old bytes ({blocked})");
            Assertions.Check(SceneFiles.Save(Path.Combine(folder, "CON.ipscene"), scene, out _) != null, "write: a name Windows keeps is refused");
            Assertions.Check(SceneFiles.Save(Path.Combine(folder, "missing", "Scene.ipscene"), scene, out _) is { } missing && missing.StartsWith("The scene can't be saved", StringComparison.Ordinal),
                "write: a missing folder is a refusal, not a throw");
            Assertions.Check(Directory.GetFiles(folder, "*.tmp").Length == 0 && Directory.GetFiles(folder).Length == 2, "write: no temp file is left behind");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
