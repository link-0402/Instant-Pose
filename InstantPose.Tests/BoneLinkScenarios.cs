using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Lights and props attached to bones (P9.5, rows 122 and 53; <see cref="BoneLinkMath"/>, <see cref="BoneLinkList"/>, <see cref="BoneLinkRecords"/>):
/// attach then compose gives the place back and a bone's move carries the light or prop rigidly; a turned and scaled actor's bone placed as
/// the gizmo places it, the offset not scaled; on a fake game a link follows its bone and writes only on a change, holds while the bone
/// doesn't read and finds it again, re-takes its offset after a move by hand, is dropped by a delete (silently) and by its actor going (with a
/// note), refuses before it lists anything, and a restored link puts the light on its bone at the next step; a prop keeps its own scale.
/// The records: a light's and prop's link round trip, none written as null, older files with no key read as unlinked, bad links refused, presets
/// keep none; a scene keeps its links by actor id, drops one whose actor is left out with a note, and is refused whole for an actor it hasn't.
/// </summary>
internal static class BoneLinkScenarios
{
    public static void Run()
    {
        Scenarios.Run(MathsRoundTrip);
        Scenarios.Run(TurnedScaledActor);
        Scenarios.Run(FollowsAndWritesOnChange);
        Scenarios.Run(HeldWhileBoneUnread);
        Scenarios.Run(ManualMoveRebases);
        Scenarios.Run(DeleteDropsLink);
        Scenarios.Run(ActorGoneDropsWithNote);
        Scenarios.Run(AttachRefusals);
        Scenarios.Run(RestoreWritesFirstStep);
        Scenarios.Run(PropKeepsScale);
        Scenarios.Run(RecordsWithAndWithout);
        Scenarios.Run(BadLinksRefused);
        Scenarios.Run(PresetsKeepNoLink);
        Scenarios.Run(SceneLinks);
    }

    private static readonly ActorId One = new(202, 0x2000), Two = new(203, 0x3000);

    private const string Hand = "j_te_r", Head = "j_kao";

    private static readonly Quaternion Turned = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.8f, -0.4f, 0.3f));

    private static bool Near(Vector3 a, Vector3 b, float tolerance = 1e-4f) => Vector3.Distance(a, b) < tolerance;

    private static bool Near(Quaternion a, Quaternion b, float tolerance = 1e-5f) =>
        MathF.Abs(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))) - 1) < tolerance;

    private static bool Near(WorldPlace a, WorldPlace b) => Near(a.Position, b.Position) && Near(a.Rotation, b.Rotation);

    private static Matrix4x4 Matrix(WorldPlace place) => Matrix4x4.CreateFromQuaternion(place.Rotation) * Matrix4x4.CreateTranslation(place.Position);

    /// <summary>A game holding lights by address; only what the links touch.</summary>
    private sealed class LightGameFake : ILightGame
    {
        public readonly Dictionary<nint, LightValues> Live = [];
        public int Writes;
        private nint next = 0x1000;
        public bool InGPose { get; set; } = true;
        public bool Unloading => false;
        public FreePose? CameraPose { get; set; } = new(new Vector3(1, 2, 3), 0.7f, -0.3f);

        public (nint Address, string? Problem) Create(LightValues values, LightFields fields)
        {
            next += 0x100;
            Live[next] = default(LightValues).With(values, fields);
            return (next, null);
        }

        public bool Alive(nint address) => Live.ContainsKey(address);

        public LightRead? Read(nint address) => Live.TryGetValue(address, out var values) ? new LightRead(values, 0, true) : null;

        public bool Write(nint address, LightValues values, LightFields fields)
        {
            if (!Live.TryGetValue(address, out var now))
                return false;
            Writes++;
            Live[address] = now.With(values, fields);
            return true;
        }

        public bool SetVisible(nint address, bool visible) => Live.ContainsKey(address);

        public void Destroy(nint address) => Live.Remove(address);

        public nint CameraSlot(int index) => 0;

        public string? CameraLightOff(int index, CameraLightMethod method) => null;

        public WorldWalk WalkWorld() => new([], 0, 0, false);

        public bool SetWorldVisible(nint address, bool visible) => false;

        public bool FileExists(string path) => false;

        public string? TextureUnavailable => null;

        public string? SetTexture(nint address, string path) => "No textures here.";

        public bool ClearTexture(nint address) => Live.ContainsKey(address);

        public LightTextureRead? ReadTexture(nint address) => null;
    }

    /// <summary>A game holding props by address; only what the links touch.</summary>
    private sealed class PropGameFake : IPropGame
    {
        public readonly Dictionary<nint, ActorTransform> Live = [];
        public int Moves;
        private nint next = 0x9000;
        public bool InGPose { get; set; } = true;
        public bool Unloading => false;
        public Vector3? YourSpot { get; set; } = new Vector3(1, 0, 1);
        public Vector3? CameraSpot { get; set; } = new Vector3(5, 1, 5);

        public (nint Address, string? Problem) Create(PropModel model, byte stain0, byte stain1, ActorTransform transform)
        {
            next += 0x100;
            Live[next] = transform;
            return (next, null);
        }

        public bool Alive(nint address) => Live.ContainsKey(address);

        public bool SetTransform(nint address, ActorTransform transform)
        {
            if (!Live.ContainsKey(address))
                return false;
            Moves++;
            Live[address] = transform;
            return true;
        }

        public bool Reload(nint address, PropModel model, byte stain0, byte stain1, ActorTransform transform, bool hidden) => Live.ContainsKey(address);

        public bool SetHidden(nint address, bool hidden) => Live.ContainsKey(address);

        public void Destroy(nint address) => Live.Remove(address);

        public PropRead? Read(nint address) => Live.TryGetValue(address, out var transform) ? new PropRead(new PropModel(9001, 269, 1), 0, 0, 0, transform) : null;
    }

    /// <summary>The actors tracked and their bones' places now; a bone missing doesn't read (a redraw).</summary>
    private sealed class BoneGameFake : IBoneLinkGame
    {
        public readonly HashSet<ActorId> Actors = [One, Two];
        public readonly Dictionary<(ActorId, string), WorldPlace> Bones = [];
        public bool InGPose { get; set; } = true;

        public bool Tracked(ActorId actor) => Actors.Contains(actor);

        public WorldPlace? Bone(ActorId actor, string bone) => Bones.TryGetValue((actor, bone), out var place) ? place : null;
    }

    private sealed class Fixture
    {
        public readonly LightGameFake LightGame = new();
        public readonly PropGameFake PropGame = new();
        public readonly BoneGameFake Game = new();
        public readonly List<string> Warnings = [];
        public readonly LightList Lights;
        public readonly PropSpawns Props;
        public readonly BoneLinkList Links;

        public Fixture()
        {
            Lights = new LightList(LightGame, Warnings.Add);
            Props = new PropSpawns(PropGame, Warnings.Add);
            Links = new BoneLinkList(Game, Lights, Props, Warnings.Add);
            Game.Bones[(One, Hand)] = new WorldPlace(new Vector3(2, 1, 0), Turned);
            Game.Bones[(Two, Head)] = new WorldPlace(new Vector3(-1, 1.6f, 0.5f), Quaternion.Identity);
        }

        public int Light(Vector3 at, Quaternion turn)
        {
            var (light, problem) = Lights.Add((uint)LightShapeId.SpotLight);
            var id = light?.Id ?? throw new InvalidOperationException(problem);
            Lights.Set(id, default(LightValues) with { Position = at, Rotation = turn }, LightFields.Position | LightFields.Rotation);
            return id;
        }

        public int Prop(Vector3 at, Quaternion turn, Vector3 scale)
        {
            var (prop, problem) = Props.Add(new PropModel(9001, 269, 1));
            var id = prop?.Id ?? throw new InvalidOperationException(problem);
            Props.SetTransform(id, new ActorTransform(at, turn, scale));
            return id;
        }

        public WorldPlace LightAt(int id) => Lights.Read(id) is { } read ? new WorldPlace(read.Values.Position, read.Values.Rotation) : default;

        public void MoveBone(ActorId actor, string bone, Vector3 by, Quaternion turn)
        {
            var now = Game.Bones[(actor, bone)];
            Game.Bones[(actor, bone)] = new WorldPlace(now.Position + by, Quaternion.Normalize(turn * now.Rotation));
        }
    }

    static void MathsRoundTrip()
    {
        var random = new Random(122);
        var back = 0;
        var rigid = 0;
        const int Cases = 200;
        for (var i = 0; i < Cases; i++)
        {
            var bone = new WorldPlace(PoseFixture.RandomVector(random, 10), PoseFixture.RandomTurn(random, MathF.PI));
            var thing = new WorldPlace(PoseFixture.RandomVector(random, 10), PoseFixture.RandomTurn(random, MathF.PI));
            var (offset, turn) = BoneLinkMath.Attach(bone, thing);
            if (Near(BoneLinkMath.Compose(bone, offset, turn), thing))
                back++;
            // The bone moved: the thing moves with it as one body, its place relative to the bone kept (row vectors: local * bone).
            var moved = new WorldPlace(PoseFixture.RandomVector(random, 10), PoseFixture.RandomTurn(random, MathF.PI));
            Matrix4x4.Invert(Matrix(bone), out var inverse);
            var expected = Matrix(thing) * inverse * Matrix(moved);
            var got = BoneLinkMath.Compose(moved, offset, turn);
            if (Near(got.Position, expected.Translation, 1e-3f) && Near(got.Rotation, Quaternion.CreateFromRotationMatrix(expected), 1e-4f))
                rigid++;
        }
        Assertions.Check(back == Cases, $"maths: attach then compose on the same bone gives the place back ({back} of {Cases})");
        Assertions.Check(rigid == Cases, $"maths: a moved and turned bone carries the place as one body ({rigid} of {Cases})");
        var onBone = BoneLinkMath.Attach(new WorldPlace(new Vector3(1, 2, 3), Turned), new WorldPlace(new Vector3(1, 2, 3), Turned));
        Assertions.Check(Near(onBone.Offset, Vector3.Zero) && Near(onBone.Turn, Quaternion.Identity), "maths: a place on the bone itself has no offset and no turn");
        Assertions.Check(BoneLinkMath.Close(new WorldPlace(Vector3.One, Turned), new WorldPlace(Vector3.One, -Turned)) &&
                         !BoneLinkMath.Close(new WorldPlace(Vector3.One, Turned), new WorldPlace(Vector3.One + new Vector3(0, 2 * BoneLinkMath.MoveEpsilon, 0), Turned)),
            "maths: a turn and its negation are the same; a move over the epsilon isn't");
    }

    static void TurnedScaledActor()
    {
        // The actor at (10, 0, -5), turned a quarter about Y and scaled 1.5; its bone 1 m along the model's X.
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var place = new MotionTransform(new Vector3(10, 0, -5), yaw, new Vector3(1.5f));
        var model = new MotionTransform(new Vector3(1, 0, 0), Turned, Vector3.One);
        var bone = BoneLinkMath.BoneWorld(place, model);
        Assertions.Check(Near(bone.Position, new Vector3(10, 0, -6.5f)) && Near(bone.Rotation, yaw * Turned),
            $"actor: the bone sits scaled by the actor, turned with it (+X to -Z) and moved; its turn the actor's after the bone's ({bone.Position})");
        Assertions.Check(Near(bone.Position, Vector3.Transform(model.Position, PoseGizmo.World(place.Position, place.Rotation, place.Scale))),
            "actor: the same place the gizmo's world matrix gives");

        // A light half a metre above the bone, then the actor made twice as big: the bone moves out, the light keeps its half metre.
        var f = new Fixture();
        f.Game.Bones[(One, Hand)] = bone;
        var id = f.Light(bone.Position + new Vector3(0, 0.5f, 0), Quaternion.Identity);
        Assertions.Require(f.Links.Attach(BoneLinkTarget.Light(id), One, Hand) == null, "actor: the light attaches");
        var bigger = BoneLinkMath.BoneWorld(place with { Scale = new Vector3(3) }, model);
        f.Game.Bones[(One, Hand)] = bigger;
        f.Links.Step();
        Assertions.Check(Near(bigger.Position, new Vector3(10, 0, -8)) && Near(f.LightAt(id).Position, bigger.Position + new Vector3(0, 0.5f, 0)),
            $"actor: resized, the light follows the bone and keeps its offset in metres, not scaled ({f.LightAt(id).Position})");
    }

    static void FollowsAndWritesOnChange()
    {
        var f = new Fixture();
        var start = new WorldPlace(new Vector3(2.5f, 1.2f, 0.3f), Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(-0.2f, 0.6f, 0)));
        var id = f.Light(start.Position, start.Rotation);
        var target = BoneLinkTarget.Light(id);
        var before = f.LightGame.Writes;
        Assertions.Require(f.Links.Attach(target, One, Hand) == null, "follow: the light attaches");
        f.Links.Step();
        Assertions.Check(f.LightGame.Writes == before && f.Links.Writes == 0 && Near(f.LightAt(id), start),
            "follow: attaching moves nothing, and a still bone writes nothing");
        var bone = f.Game.Bones[(One, Hand)];
        var (offset, turn) = BoneLinkMath.Attach(bone, start);
        f.MoveBone(One, Hand, new Vector3(0.3f, -0.1f, 0.2f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f));
        f.Links.Step();
        var wanted = BoneLinkMath.Compose(f.Game.Bones[(One, Hand)], offset, turn);
        Assertions.Check(f.Links.Writes == 1 && f.LightGame.Writes == before + 1 && Near(f.LightAt(id), wanted),
            "follow: a moved and turned bone writes the light once, on the bone with its offset and turn");
        Assertions.Check(f.Links.Find(target) is { Waiting: false, Written: { } written } && Near(written, wanted), "follow: the place written is kept");
        f.Links.Step();
        f.Links.Step();
        Assertions.Check(f.Links.Writes == 1 && f.LightGame.Writes == before + 1, "follow: no more writes while the bone stays");

        // Attached again to another actor's bone: the link is replaced, still where it is.
        var here = f.LightAt(id);
        Assertions.Check(f.Links.Attach(target, Two, Head) == null && f.Links.Count == 1 && f.Links.Find(target)!.Link is { Bone: Head } link && link.Actor == Two,
            "follow: attaching again replaces the link");
        f.MoveBone(Two, Head, new Vector3(0, 0, 1), Quaternion.Identity);
        f.Links.Step();
        Assertions.Check(Near(f.LightAt(id).Position, here.Position + new Vector3(0, 0, 1)), "follow: it then follows the new bone");

        f.Game.InGPose = false;
        f.MoveBone(Two, Head, new Vector3(0, 0, 1), Quaternion.Identity);
        var writes = f.Links.Writes;
        f.Links.Step();
        Assertions.Check(f.Links.Writes == writes, "follow: outside GPose the step writes nothing");
        f.Links.Clear();
        Assertions.Check(f.Links.Count == 0 && f.Links.Find(target) == null, "follow: clear drops every link");
    }

    static void HeldWhileBoneUnread()
    {
        var f = new Fixture();
        var id = f.Light(new Vector3(2, 1.5f, 0), Quaternion.Identity);
        var target = BoneLinkTarget.Light(id);
        f.Links.Attach(target, One, Hand);
        var (offset, turn) = BoneLinkMath.Attach(f.Game.Bones[(One, Hand)], f.LightAt(id));
        var held = f.LightAt(id);
        f.Game.Bones.Remove((One, Hand));
        f.Links.Step();
        f.Links.Step();
        Assertions.Check(f.Links.Find(target) is { Waiting: true } && f.Links.Writes == 0 && Near(f.LightAt(id), held) && f.Warnings.Count == 0,
            "held: while the bone doesn't read (a redraw), the link waits and the light holds, with no write and no warning");
        // The redrawn skeleton's bone, found again by name somewhere else.
        var rebuilt = new WorldPlace(new Vector3(4, 1, -1), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1));
        f.Game.Bones[(One, Hand)] = rebuilt;
        f.Links.Step();
        Assertions.Check(f.Links.Find(target) is { Waiting: false } && f.Links.Writes == 1 && Near(f.LightAt(id), BoneLinkMath.Compose(rebuilt, offset, turn)),
            "held: the bone read again, the light goes onto it with the offset it had");
        f.Game.Bones[(One, Hand)] = new WorldPlace(new Vector3(float.NaN, 0, 0), Quaternion.Identity);
        var before = f.LightAt(id);
        f.Links.Step();
        Assertions.Check(f.Links.Find(target) is { Waiting: true } && Near(f.LightAt(id), before), "held: a bone that reads as not finite holds too");
    }

    static void ManualMoveRebases()
    {
        var f = new Fixture();
        var id = f.Light(new Vector3(2, 1.5f, 0), Quaternion.Identity);
        var target = BoneLinkTarget.Light(id);
        f.Links.Attach(target, One, Hand);
        f.Links.Step();
        // Moved by hand (the gizmo, the fields, the Bridge) while attached.
        var moved = new WorldPlace(new Vector3(3, 2, -1), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f));
        f.Lights.Set(id, default(LightValues) with { Position = moved.Position, Rotation = moved.Rotation }, LightFields.Position | LightFields.Rotation);
        f.Links.Step();
        var bone = f.Game.Bones[(One, Hand)];
        var (offset, turn) = BoneLinkMath.Attach(bone, moved);
        Assertions.Check(f.Links.Writes == 0 && Near(f.LightAt(id), moved) && f.Links.Find(target)!.Link is { } link && Near(link.Offset, offset) && Near(link.Turn, turn),
            "move by hand: the light stays where it was put and its offset on the bone is taken again, not written back");
        f.MoveBone(One, Hand, new Vector3(0, 1, 0), Quaternion.Identity);
        f.Links.Step();
        Assertions.Check(f.Links.Writes == 1 && Near(f.LightAt(id).Position, moved.Position + new Vector3(0, 1, 0)),
            "move by hand: it then follows the bone from its new place");
    }

    static void DeleteDropsLink()
    {
        var f = new Fixture();
        var light = f.Light(new Vector3(2, 1, 0), Quaternion.Identity);
        var prop = f.Prop(new Vector3(2, 1, 1), Quaternion.Identity, Vector3.One);
        f.Links.Attach(BoneLinkTarget.Light(light), One, Hand);
        f.Links.Attach(BoneLinkTarget.Prop(prop), One, Hand);
        f.Lights.Delete(light);
        f.MoveBone(One, Hand, Vector3.One, Quaternion.Identity);
        f.Links.Step();
        Assertions.Check(f.Links.Count == 1 && f.Links.Find(BoneLinkTarget.Light(light)) == null && f.Links.Note == null && f.Warnings.Count == 0,
            "delete: a deleted light's link goes with it, with no note");
        f.Props.Delete(prop);
        var moves = f.PropGame.Moves;
        f.MoveBone(One, Hand, Vector3.One, Quaternion.Identity);
        f.Links.Step();
        Assertions.Check(f.Links.Count == 0 && f.PropGame.Moves == moves && f.Links.Note == null && f.Warnings.Count == 0,
            "delete: a deleted prop's link goes too, and nothing is written to it");
        Assertions.Check(!f.Links.Detach(BoneLinkTarget.Prop(prop)), "delete: detach then finds nothing");
    }

    static void ActorGoneDropsWithNote()
    {
        var f = new Fixture();
        var first = f.Light(new Vector3(2, 1, 0), Quaternion.Identity);
        var second = f.Light(new Vector3(-1, 1, 0), Quaternion.Identity);
        var prop = f.Prop(new Vector3(-1, 1, 1), Quaternion.Identity, Vector3.One);
        f.Links.Attach(BoneLinkTarget.Light(first), One, Hand);
        f.Links.Attach(BoneLinkTarget.Light(second), Two, Head);
        f.Links.Attach(BoneLinkTarget.Prop(prop), Two, Head);
        f.Links.ActorGone(One.ObjectIndex);
        Assertions.Check(f.Links.Count == 2 && f.Links.Find(BoneLinkTarget.Light(first)) == null && f.Links.Note is { } note &&
                         note.Contains($"{Hand} of object 202, which is gone", StringComparison.Ordinal) && f.Warnings.Count == 1,
            $"actor gone: its links are dropped with a note and a warning, the others kept ({f.Links.Note})");
        Assertions.Check(Near(f.LightAt(first).Position, new Vector3(2, 1, 0)), "actor gone: the light stays where it was");
        // Redrawn into another object at the same index, or no longer tracked: the step drops it.
        f.Game.Actors.Remove(Two);
        f.Links.Step();
        Assertions.Check(f.Links.Count == 0 && f.Links.Note is { } untracked && untracked.Contains("is no longer tracked", StringComparison.Ordinal),
            "actor gone: an actor no longer tracked at its index and address drops its links at the step, noted");
        f.Links.Detach(BoneLinkTarget.Light(second));
        Assertions.Check(f.Links.Note == null, "actor gone: the note goes with the next detach");
    }

    static void AttachRefusals()
    {
        var f = new Fixture();
        var id = f.Light(new Vector3(2, 1, 0), Quaternion.Identity);
        var target = BoneLinkTarget.Light(id);
        f.Game.InGPose = false;
        Assertions.Check(f.Links.Attach(target, One, Hand) == BoneLinkList.NotInGPose, "refused: outside GPose");
        f.Game.InGPose = true;
        Assertions.Check(f.Links.Attach(BoneLinkTarget.Light(99), One, Hand) == "There is no light 99." &&
                         f.Links.Attach(BoneLinkTarget.Prop(99), One, Hand) == "There is no prop 99.", "refused: a light or prop that isn't there");
        Assertions.Check(f.Links.Attach(target, new ActorId(204, 0x4000), Hand) is { } untracked && untracked.Contains("isn't a tracked actor", StringComparison.Ordinal) &&
                         f.Links.Attach(target, new ActorId(202, 0x9999), Hand) != null, "refused: an actor not tracked, or another object at its index");
        Assertions.Check(f.Links.Attach(target, One, "") != null && f.Links.Attach(target, One, "j te") != null && f.Links.Attach(target, One, new string('j', 65)) != null,
            "refused: a bone name empty, with a space or too long");
        Assertions.Check(f.Links.Attach(target, One, "j_ude_b_l") is { } unread && unread.Contains("can't be read now", StringComparison.Ordinal),
            "refused: a bone that doesn't read");
        Assertions.Check(f.Links.Count == 0 && f.Links.Restore(target, One, Hand, Vector3.Zero, default) != null &&
                         f.Links.Restore(target, One, Hand, new Vector3(float.NaN, 0, 0), Quaternion.Identity) != null && f.Links.Count == 0,
            "refused: nothing listed by a refusal; a restore with no turn or an offset that isn't finite is refused");
    }

    static void RestoreWritesFirstStep()
    {
        var f = new Fixture();
        var id = f.Light(new Vector3(50, 0, 50), Quaternion.Identity);
        var target = BoneLinkTarget.Light(id);
        var offset = new Vector3(0, 0.5f, 0.25f);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f);
        Assertions.Require(f.Links.Restore(target, One, Hand, offset, turn * 2) == null, "restore: a saved link is put back");
        Assertions.Check(f.Links.Find(target) is { Written: null } restored && Near(restored.Link.Turn, turn) && MathF.Abs(restored.Link.Turn.Length() - 1) < 1e-5f,
            "restore: nothing written yet, the turn kept unit");
        f.Links.Step();
        Assertions.Check(f.Links.Writes == 1 && Near(f.LightAt(id), BoneLinkMath.Compose(f.Game.Bones[(One, Hand)], offset, turn)),
            "restore: the next step puts the light on the bone with the saved offset and turn, whatever its place was");
    }

    static void PropKeepsScale()
    {
        var f = new Fixture();
        var scale = new Vector3(2, 2, 2);
        var id = f.Prop(new Vector3(2, 1.4f, 0.2f), Quaternion.Identity, scale);
        var target = BoneLinkTarget.Prop(id);
        Assertions.Require(f.Links.Attach(target, One, Hand) == null, "prop: it attaches");
        var start = f.Props.Find(id)!.Transform;
        var (offset, turn) = BoneLinkMath.Attach(f.Game.Bones[(One, Hand)], new WorldPlace(start.Position, start.Rotation));
        f.MoveBone(One, Hand, new Vector3(0.5f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f));
        f.Links.Step();
        var wanted = BoneLinkMath.Compose(f.Game.Bones[(One, Hand)], offset, turn);
        var now = f.Props.Find(id)!.Transform;
        var address = f.Props.Find(id)!.Address;
        Assertions.Check(Near(now.Position, wanted.Position) && Near(now.Rotation, wanted.Rotation) && now.Scale == scale && f.PropGame.Live[address].Scale == scale,
            "prop: it follows the bone, its own scale kept in the list and in the game");
    }

    private static LightRecord Light(BoneLinkRecord? link = null) =>
        new("Key", LightDefaults.For((uint)LightShapeId.SpotLight)!.Value with { Position = new Vector3(1, 2, 3), Rotation = Turned }, Link: link);

    private static PropRecord Prop(BoneLinkRecord? link = null) =>
        new("Sword", new PropModel(201, 5, 1), 3, 0, new ActorTransform(new Vector3(0.1f, 1, 2), Turned, new Vector3(1, 2, 1)), Link: link);

    private static readonly Guid YouId = new("00000000-0000-0000-0000-0000000000a1"), SpawnId = new("00000000-0000-0000-0000-0000000000a2");

    private static readonly BoneLinkRecord Linked = new(SpawnId, Hand, new Vector3(0.1f, -0.25f, 1f / 3), Quaternion.Normalize(new Quaternion(0.1f, 0.2f, -0.3f, 0.9f)));

    /// <summary>The JSON as a file holds it: written to text and parsed again.</summary>
    private static JsonNode Text(JsonNode node) => JsonNode.Parse(node.ToJsonString())!;

    static void RecordsWithAndWithout()
    {
        var light = LightRecords.Read(Text(LightRecords.Write(Light(Linked))), out var lightProblem);
        var prop = PropRecords.Read(Text(PropRecords.Write(Prop(Linked))), out var propProblem);
        Assertions.Check(light == Light(Linked) && prop == Prop(Linked) && lightProblem == null && propProblem == null,
            $"records: a light's and a prop's link written and read back the same ({lightProblem}{propProblem})");
        var bare = LightRecords.Write(Light());
        Assertions.Check(bare.ContainsKey(BoneLinkRecords.Key) && bare[BoneLinkRecords.Key] == null && LightRecords.Read(Text(bare), out _) is { Link: null } &&
                         PropRecords.Read(Text(PropRecords.Write(Prop())), out _) is { Link: null },
            "records: none is written as null and reads as none");
        var old = LightRecords.Write(Light());
        old.Remove(BoneLinkRecords.Key);
        var oldProp = PropRecords.Write(Prop());
        oldProp.Remove(BoneLinkRecords.Key);
        Assertions.Check(LightRecords.Read(Text(old), out _) == Light() && PropRecords.Read(Text(oldProp), out _) == Prop(),
            "records: a file from before links, with no key, reads as unlinked at the same version");
    }

    static void BadLinksRefused()
    {
        JsonObject With(Action<JsonObject> change)
        {
            var root = LightRecords.Write(Light(Linked));
            change(root[BoneLinkRecords.Key]!.AsObject());
            return root;
        }
        bool Refused(JsonNode node) => LightRecords.Read(Text(node), out var problem) == null && problem != null;
        Assertions.Check(Refused(With(link => link["Actor"] = "not an id")) && Refused(With(link => link["Actor"] = Guid.Empty.ToString("D"))) &&
                         Refused(With(link => link["Bone"] = "")) && Refused(With(link => link["Bone"] = "j te")) &&
                         Refused(With(link => link["Turn"] = new JsonArray(0f, 0f, 0f, 0f))) && Refused(With(link => link["Offset"] = new JsonArray(1f, 2f))) &&
                         Refused(With(link => link.Remove("Bone"))),
            "bad links: an actor that isn't an id or is empty, a bone empty or with a space, no turn, a short offset or a missing key are refused");
        var notObject = LightRecords.Write(Light());
        notObject[BoneLinkRecords.Key] = "j_te_r";
        Assertions.Check(Refused(notObject), "bad links: a link that isn't an object is refused");
        Assertions.Check(LightRecords.Problem(Light(Linked with { Bone = new string('x', BoneLinkRecords.MaxBone + 1) })) != null &&
                         PropRecords.Problem(Prop(Linked with { Offset = new Vector3(float.PositiveInfinity, 0, 0) })) != null &&
                         PropRecords.Problem(Prop(Linked with { Actor = Guid.Empty })) != null,
            "bad links: the write side refuses the same");
    }

    static void PresetsKeepNoLink()
    {
        var memory = new LightPresetStore(null);
        Assertions.Check(memory.Save(Light(Linked)) == null && memory.Find("Key") is { Link: null }, "presets: a light saved as a preset keeps no link");
        var temp = Path.Combine(Path.GetTempPath(), "ip-bone-links-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var store = new LightPresetStore(temp);
            store.Save(Light());
            var file = Path.Combine(temp, LightPresetStore.FileName);
            var root = JsonNode.Parse(File.ReadAllBytes(file))!.AsObject();
            root["Presets"]![0]![BoneLinkRecords.Key] = BoneLinkRecords.Write(Linked);
            File.WriteAllText(file, root.ToJsonString());
            var warnings = new List<string>();
            var reread = new LightPresetStore(temp, warnings.Add);
            Assertions.Check(reread.Presets.Count == 1 && reread.Presets[0].Link == null && warnings.Count == 0,
                "presets: a link in the presets file is let go, the preset kept");
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    private static SceneRecord Scene(BoneLinkRecord? lightLink, BoneLinkRecord? propLink) => new(new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), 132, 2,
        new SceneOrigin(new Vector3(100, 0, 50), 0.5f),
        [
            new SceneActor(YouId, true, "Actor 1", Vector3.Zero, 0, null, null, null),
            new SceneActor(SpawnId, false, "Actor 2", new Vector3(1, 0, 1), 1, null, null, null),
        ],
        [new ScenePropEntry(new Guid("00000000-0000-0000-0000-0000000000b1"), Prop(propLink))],
        [new SceneLightEntry(new Guid("00000000-0000-0000-0000-0000000000c1"), Light(lightLink))],
        [], null, []);

    static void SceneLinks()
    {
        var scene = Scene(Linked, Linked with { Actor = YouId, Bone = Head });
        var bytes = SceneRecords.Write(scene, out var problem);
        var read = bytes == null ? null : SceneRecords.Read(bytes);
        Assertions.Check(read is { Scene: { } back, LeftOut.Count: 0 } && back.Lights[0].Light.Link == Linked && back.Props[0].Prop.Link == Linked with { Actor = YouId, Bone = Head } &&
                         SceneRecords.Write(back, out _)!.AsSpan().SequenceEqual(bytes),
            $"scene: the light's and prop's links kept by the scene's actor ids, the same bytes written again ({problem}{read?.Problem})");

        // The spawn left out (a name too long): the light linked to it stays, attached to nothing; the prop on You keeps its link.
        var root = JsonNode.Parse(bytes!)!.AsObject();
        root["Actors"]![1]!["Name"] = new string('x', ActorNames.MaxLength + 1);
        var tampered = SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
        Assertions.Check(tampered is { Scene: { } kept, Problem: null } && kept.Actors.Count == 1 && kept.Lights.Count == 1 && kept.Lights[0].Light.Link == null &&
                         kept.Props[0].Prop.Link != null && tampered.LeftOut.Any(item => item.StartsWith("Light 1 is attached to an actor that was left out", StringComparison.Ordinal)),
            $"scene: a light attached to an actor left out is kept unattached, noted ({string.Join(" / ", tampered.LeftOut)})");

        var stranger = Linked with { Actor = new Guid("00000000-0000-0000-0000-0000000000ff") };
        Assertions.Check(SceneRecords.Write(Scene(stranger, null), out var refused) == null && refused is { } why && why.Contains("isn't in the scene", StringComparison.Ordinal),
            "scene: a link to an actor that isn't the scene's is refused on write");
        var forged = JsonNode.Parse(bytes!)!.AsObject();
        forged["Props"]![0]!["Prop"]![BoneLinkRecords.Key]!["Actor"] = stranger.Actor.ToString("D");
        var forgedRead = SceneRecords.Read(Encoding.UTF8.GetBytes(forged.ToJsonString()));
        Assertions.Check(forgedRead.Scene == null && forgedRead.Problem != null, $"scene: a file linking to an actor it hasn't is refused whole ({forgedRead.Problem})");
    }
}
