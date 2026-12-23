using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together's synced actors (G4b, gpose-together-map section 3.12) on two and three sessions over the loopback relay, each with a scene sync
/// and its spawns on a fake game: a spawn made on one side appears on the other, posed only once made, dressed and frozen (a pose sent first
/// lands then); its look change and rename; its delete; made again after a Replace and a GPose end there, nothing asked of its maker; never
/// echoed back nor sent as the receiver's own; others' changes, deletes and poses of it refused; its maker leaving; the snapshot to a late joiner;
/// one record's size against the relay's frame and the snapshot's chunks; a player's name hidden; and the ghost member's spawns.
/// </summary>
internal static partial class TogetherScenarios
{
    static void RunActors()
    {
        Scenarios.Run(ActorMadeAndPosed);
        Scenarios.Run(ActorRemadeAfterReplace);
        Scenarios.Run(ActorEditsRefused);
        Scenarios.Run(ActorMakerLeaves);
        Scenarios.Run(ActorSnapshotToLateJoiner);
        Scenarios.Run(ActorRecordSize);
        Scenarios.Run(ActorPlayerNameHidden);
        Scenarios.Run(ActorGhost);
        Scenarios.Run(ActorMakerRejoins);
        Scenarios.Run(ActorRejoinNewIds);
        Scenarios.Run(ActorNewcomerAfterMakerLeft);
        Scenarios.Run(ActorLinkFollowsSpawn);
        Scenarios.Run(LateLinkIsNoStep);
        Scenarios.Run(ActorCallsThrow);
        Scenarios.Run(ActorWaitsForBody);
        Scenarios.Run(ActorBodyWait);
        Scenarios.Run(ActorBodyLateReapplies);
    }

    /// <summary>
    /// A game whose spawns are clones made at the lowest free index from 240, settled unless <see cref="Hold"/>, dressed at once unless
    /// <see cref="HoldDress"/>, their bodies final unless <see cref="NoBody"/>.
    /// </summary>
    sealed class ActorWorld : IRemoteActorGame
    {
        public bool InGPose { get; set; } = true;
        public bool Busy { get; set; }
        public bool Hold, HoldDress, NoBody;
        public int Clones, Looks;
        public readonly List<StandInActor> Live = [];
        public readonly List<StandInActor> Deleted = [];
        public readonly HashSet<StandInActor> Frozen = [];
        public readonly ActorNames Names = new();
        public readonly Dictionary<int, CharaFile> Dressed = [];
        public readonly Dictionary<int, JsonObject> Own = [];

        /// <summary>Own spawns listed but not readable now (a look or its colours going on).</summary>
        public readonly HashSet<int> Unreadable = [];

        /// <summary>Game calls that throw, as one can: naming any spawn, deleting the spawns at these indices.</summary>
        public bool NameThrows;
        public readonly HashSet<int> DeleteThrows = [];

        public (StandInActor? Spawned, string? Problem) Clone()
        {
            Clones++;
            var index = Enumerable.Range(240, 100).First(i => Live.All(spawn => spawn.ObjectIndex != i));
            var spawn = new StandInActor(index, 0x7000 + index, new object());
            Live.Add(spawn);
            return (spawn, null);
        }

        public bool Alive(StandInActor spawn) => Live.Contains(spawn);

        public bool Ready(StandInActor spawn) => Live.Contains(spawn) && !Hold;

        public void Name(StandInActor spawn, string name, bool player)
        {
            if (NameThrows)
                throw new InvalidOperationException("the name couldn't be set");
            Names.Set(new ActorId(spawn.ObjectIndex, spawn.Address), name, player);
        }

        public string? Look(StandInActor spawn, CharaFile look)
        {
            Looks++;
            Dressed[spawn.ObjectIndex] = look;
            return null;
        }

        public bool Dressing(StandInActor spawn) => HoldDress;

        public void Delete(StandInActor spawn)
        {
            if (DeleteThrows.Contains(spawn.ObjectIndex))
                throw new InvalidOperationException("the spawn couldn't be deleted");
            if (Live.Remove(spawn))
                Deleted.Add(spawn);
        }

        public void KeepFrozen(StandInActor actor)
        {
            if (Live.Contains(actor))
                Frozen.Add(actor);
        }

        public bool FreezeSettled(StandInActor actor) => Frozen.Contains(actor);

        public bool BodyFinal(StandInActor actor) => Live.Contains(actor) && !NoBody;

        public void Release(StandInActor actor) => Frozen.Remove(actor);

        public IEnumerable<int> OwnSpawns => Own.Keys.ToArray();

        public JsonObject? OwnRecord(int objectIndex) => !Unreadable.Contains(objectIndex) && Own.TryGetValue(objectIndex, out var record) ? (JsonObject)record.DeepClone() : null;

        public StandInActor Single => Live.Single();

        /// <summary>GPose ends: the game takes every spawn.</summary>
        public void EndGPose()
        {
            InGPose = false;
            Live.Clear();
            Frozen.Clear();
        }
    }

    /// <summary>A scene game holding only your own actors, each under its id.</summary>
    sealed class ActorScene : ISceneGame
    {
        public readonly Dictionary<int, (Guid Id, JsonObject Record)> Own = [];

        public bool InGPose => true;

        public bool Busy => false;

        public IEnumerable<(SceneKind Kind, int Local)> Objects => [.. Own.Keys.Select(local => (SceneKind.Actor, local))];

        public JsonObject? Read(SceneKind kind, int local) => Own.TryGetValue(local, out var own) ? own.Record : null;

        public Guid? Id(SceneKind kind, int local) => Own.TryGetValue(local, out var own) ? own.Id : null;

        public ApplyResult Apply(SceneKind kind, int? local, JsonObject record, out int made)
        {
            made = 0;
            return ApplyResult.Deferred;
        }

        public ApplyResult Delete(SceneKind kind, int local) => ApplyResult.Deferred;

        public bool Viewing(SceneKind kind, int local) => false;
    }

    const int Spawn = 230;

    static (Player Player, ActorWorld World) WithActors(LoopbackRelay relay, string name, int seed)
    {
        var world = new ActorWorld();
        return (new Player(relay, name, seed, scene: true, actors: world), world);
    }

    /// <summary>Every colour a Brio export writes, as a typical <c>.chara</c> carries them.</summary>
    static Dictionary<HeldField, Vector4> Colours() =>
        CharaFiles.ColourKeys.ToDictionary(key => key.Field, _ => new Vector4(0.512345f, 0.401234f, 0.301234f, 1f));

    static CharaFile TypicalLook(string nickname = "Pip Moon", byte hair = 0) =>
        CharaFiles.From(AppearanceScenarios.Look() is var look && hair != 0 ? look with { Customize = WithHair(look.Customize, hair) } : AppearanceScenarios.Look(), Colours(), nickname);

    static byte[] WithHair(byte[] customize, byte hair)
    {
        var bytes = (byte[])customize.Clone();
        // The customize array's hairstyle byte.
        bytes[6] = hair;
        return bytes;
    }

    static JsonObject ActorRecord(string name, bool player = false, byte hair = 0) => ActorRecords.Write(name, player, TypicalLook(name, hair))!;

    /// <summary>A spawn of the player's at the index: its record on the game, owned (its pose sent), a base pose of its own.</summary>
    static void Spawned(Player player, ActorWorld world, int objectIndex, JsonObject record)
    {
        world.Own[objectIndex] = record;
        player.Game.Owns.Add(objectIndex);
        player.Bases[objectIndex] = PoseFixture.Model(PoseFixture.Locals(player.Seed + objectIndex));
    }

    static void TurnSpawn(Player player, int objectIndex, float radians)
    {
        player.Frame();
        player.Gestures.Begin(Key(objectIndex));
        player.TurnHand(radians);
        player.Gestures.End();
    }

    static int PosesAt(Player player, int objectIndex) => player.Recorder.Poses.Count(pose => pose.Index == objectIndex);

    static Dictionary<string, MotionTransform> OneBone() => new(StringComparer.Ordinal) { [TogetherCodec.BoneKey(SkeletonSlot.Body, 0, "j_kosi")] = MotionTransform.Identity };

    static void ActorMadeAndPosed()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        bWorld.Hold = true;
        Spawned(a, aWorld, Spawn, ActorRecord("Pip"));
        Tick(players, 3);
        var id = a.Ids.IdOf(Spawn);
        Assertions.Check(a.Rig().Sync.Owners(SceneKind.Actor) is { Count: 1 } mine && mine[id] == a.Session.You &&
                         b.Rig().Sync.Owners(SceneKind.Actor) is { Count: 1 } theirs && theirs[id] == a.Session.You,
            "Ada's spawn goes out under the id its poses carry, hers on both sides");
        Assertions.Check(bWorld.Clones == 1 && b.Actors!.Count == 1 && b.Actors.Statuses[0].Stage == RemoteActorStage.Spawning && b.Ids.Resolve(id) == null,
            "Bea clones it at once; it doesn't resolve while it is being drawn");
        TurnSpawn(a, Spawn, 0.6f);
        Tick(players, 3);
        var clone = bWorld.Single;
        Assertions.Check(PosesAt(b, clone.ObjectIndex) == 0 && b.Apply.Failed == 0 && b.Session.Dropped(DropReason.NotOwner) == 0 && b.Ids.Owner(id) == a.Session.You,
            "a pose sent before it is ready waits, no refusal counted, its id claimed by its maker");
        bWorld.Hold = false;
        Tick(players, 4);
        Assertions.Check(b.Ids.Resolve(id) == clone.ObjectIndex && bWorld.Frozen.Contains(clone) && bWorld.Names.Get(new ActorId(clone.ObjectIndex, clone.Address)) == "Pip" &&
                         CharaFiles.Write(bWorld.Dressed[clone.ObjectIndex]) == CharaFiles.Write(TypicalLook("Pip")),
            "settled: named, dressed in Ada's look, frozen, then it resolves");
        Assertions.Check(PosesAt(b, clone.ObjectIndex) == 1 && b.Apply.Failed == 0, "the waiting pose lands on it then, once");
        var sent = b.Wire!.Data;
        Tick(players, 15);
        Assertions.Check(b.Wire.Data == sent && b.Rig().Sync.Count(SceneKind.Actor) == 1 && a.Rig().Sync.Count(SceneKind.Actor) == 1,
            $"nothing echoed: Bea sends nothing over 1.5 s of reads ({b.Wire.Data - sent} frames)");
        b.Game.Owns.Add(clone.ObjectIndex);
        var waiting = a.Apply.Pending;
        b.Feed.SendAll();
        Tick(players, 3);
        // Posed by hand on Bea's side: nothing of it goes out.
        var before = b.Wire.Data;
        b.Bases[clone.ObjectIndex] = PoseFixture.Model(PoseFixture.Locals(b.Seed + 50));
        TurnSpawn(b, clone.ObjectIndex, 0.3f);
        Tick(players, 3);
        b.Bases.Remove(clone.ObjectIndex);
        Assertions.Check(b.Wire.Data == before && a.Apply.Pending == waiting && PosesAt(b, clone.ObjectIndex) == 2,
            $"a gesture on it on Bea's side sends nothing ({b.Wire.Data - before} frames), and Ada's pose is put back on it");
        Assertions.Check(!b.Game.Owned(clone.ObjectIndex) && !b.Ids.IsLocal(id) && a.Apply.Pending == waiting && a.Session.Dropped(DropReason.Owned) == 0,
            "never Bea's: not owned even as a spawn of hers, no id of hers, nothing of it sent when she sends all she owns");
        Assertions.Check(b.Actors!.LookRefusal(clone.ObjectIndex) == ActorRules.RemoteSpawnLook && b.Actors.CreatorAt(clone.ObjectIndex) == a.Session.You &&
                         a.Actors!.LookRefusal(Spawn) == null && b.Actors.IdAt(clone.ObjectIndex) == id,
            "its look is refused on Bea's side (Ada made it), never on Ada's; its link id is Ada's");
        // Ada's spawn unreadable for a while (its look or colours going on): no delete, nothing sent.
        aWorld.Unreadable.Add(Spawn);
        var sentA = a.Wire!.Data;
        Tick(players, 15);
        aWorld.Unreadable.Clear();
        Assertions.Check(a.Wire.Data == sentA && bWorld.Clones == 1 && b.Ids.Resolve(id) == clone.ObjectIndex && b.Actors.Count == 1,
            "Ada's spawn can't be read for 1.5 s: nothing sent, Bea keeps the same clone");
        // A look change: dressed again, unresolved meanwhile, the pose put on again after.
        bWorld.HoldDress = true;
        aWorld.Own[Spawn] = ActorRecord("Pip", hair: 9);
        Tick(players, 12);
        Assertions.Check(bWorld.Looks == 2 && b.Ids.Resolve(id) == null && b.Actors.LookRefusal(clone.ObjectIndex) == null,
            "Ada changes its look: Bea dresses it again, unresolved (its own look let through) while it goes on");
        bWorld.HoldDress = false;
        Tick(players, 3);
        Assertions.Check(b.Ids.Resolve(id) == clone.ObjectIndex && PosesAt(b, clone.ObjectIndex) == 3 && bWorld.Clones == 1,
            "dressed: it resolves again and Ada's pose is put on again, the same clone");
        aWorld.Own[Spawn] = ActorRecord("Pip Two", hair: 9);
        Tick(players, 12);
        Assertions.Check(bWorld.Names.Get(new ActorId(clone.ObjectIndex, clone.Address)) == "Pip Two" && bWorld.Looks == 2 && b.Ids.Resolve(id) == clone.ObjectIndex,
            "renamed: the name follows, not dressed again");
        aWorld.Own.Remove(Spawn);
        Tick(players, 3);
        Assertions.Check(bWorld.Live.Count == 0 && bWorld.Deleted.Contains(clone) && b.Actors.Count == 0 && b.Ids.Resolve(id) == null &&
                         b.Rig().Sync.Count(SceneKind.Actor) == 0 && a.Rig().Sync.Count(SceneKind.Actor) == 0,
            "Ada deletes it: it goes on Bea's side too");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>Ada's spawn at 230, made and posed on each of <paramref name="others"/>: its id.</summary>
    static Guid ReadySpawn(Player a, ActorWorld aWorld, Player[] players, JsonObject? record = null)
    {
        Spawned(a, aWorld, Spawn, record ?? ActorRecord("Pip"));
        Tick(players, 3);
        TurnSpawn(a, Spawn, 0.6f);
        Tick(players, 4);
        return a.Ids.IdOf(Spawn);
    }

    static void ActorRemadeAfterReplace()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        var id = ReadySpawn(a, aWorld, players);
        var clone = bWorld.Single.ObjectIndex;
        Assertions.Require(b.Ids.Resolve(id) == clone && PosesAt(b, clone) == 1, "Ada's spawn is ready and posed on Bea's side");
        var (sentA, sentB) = (a.Wire!.Data, b.Wire!.Data);
        // A scene's Replace on Bea's side deletes every spawn of hers, the clone too.
        bWorld.Live.Clear();
        Tick(players, 12);
        Assertions.Check(bWorld.Clones == 2 && b.Ids.Resolve(id) == clone && PosesAt(b, clone) == 2,
            "made again at the same index, Ada's kept pose put on again");
        Assertions.Check(a.Wire.Data == sentA && b.Wire.Data == sentB && aWorld.Own.ContainsKey(Spawn) && a.Rig().Sync.Count(SceneKind.Actor) == 1,
            "nothing asked of Ada, nothing sent by Bea (no delete), Ada's spawn untouched");
        bWorld.EndGPose();
        b.Rig().EndGPose();
        Tick(players, 2);
        Assertions.Check(b.Ids.Resolve(id) == null && b.Rig().Sync.Count(SceneKind.Actor) == 1 && b.Wire.Data == sentB && b.Actors!.Count == 1,
            "Bea's GPose ends: nothing resolves, the actor kept, no delete sent");
        bWorld.InGPose = true;
        b.Rig().StartGPose();
        Tick(players, 12);
        Assertions.Check(bWorld.Clones == 3 && b.Ids.Resolve(id) == clone && PosesAt(b, clone) == 3 && a.Wire.Data == sentA,
            "the next GPose: made again with the kept pose, still nothing asked of Ada");
        // Ada's GPose ends: her spawns go for good, for everyone.
        aWorld.EndGPose();
        aWorld.Own.Clear();
        a.Rig().EndGPose();
        Tick(players, 3);
        Assertions.Check(bWorld.Live.Count == 0 && b.Actors!.Count == 0 && b.Ids.Resolve(id) == null, "Ada's GPose ends: her spawn is deleted on Bea's side");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ActorEditsRefused()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var (c, cWorld) = WithActors(relay, "Cid", 3);
        var players = Lobby(relay, a, b, c);
        var id = ReadySpawn(a, aWorld, players);
        var clone = bWorld.Single;
        Assertions.Require(cWorld.Live.Count == 1 && c.Ids.Resolve(id) != null, "Cid has Ada's spawn too");
        c.Session.Send(new ScenePayload(SceneKind.Actor, id, false, a.Session.You, ActorRecord("Taken")));
        c.Session.Send(new ScenePayload(SceneKind.Actor, id, true, a.Session.You, null));
        Tick(players, 3);
        Assertions.Check(bWorld.Live.SequenceEqual([clone]) && bWorld.Names.Get(new ActorId(clone.ObjectIndex, clone.Address)) == "Pip" && b.Actors!.Count == 1 &&
                         aWorld.Own.ContainsKey(Spawn) && a.Rig().Sync.Count(SceneKind.Actor) == 1 && b.Rig().Sync.Count(SceneKind.Actor) == 1,
            "Cid's change and delete of Ada's spawn are taken nowhere");
        var (dropsB, dropsA, poses) = (b.Session.Dropped(DropReason.NotOwner), a.Session.Dropped(DropReason.Owned), PosesAt(b, clone.ObjectIndex));
        c.Session.Send(new PosePayload(id, true, OneBone(), true));
        Tick(players, 3);
        Assertions.Check(b.Session.Dropped(DropReason.NotOwner) == dropsB + 1 && a.Session.Dropped(DropReason.Owned) == dropsA + 1 && PosesAt(b, clone.ObjectIndex) == poses,
            "Cid's pose on it is dropped: not his (Bea), Ada's own (Ada)");
        a.Session.Dispose();
        b.Session.Dispose();
        c.Session.Dispose();
    }

    static void ActorMakerLeaves()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var (c, _) = WithActors(relay, "Cid", 3);
        var players = Lobby(relay, a, b, c);
        var id = ReadySpawn(a, aWorld, players);
        var clone = bWorld.Single.ObjectIndex;
        a.Session.Leave();
        Tick([b, c], 3);
        Assertions.Check(bWorld.Live.Count == 1 && b.Ids.Resolve(id) == clone && b.Rig().Sync.Owners(SceneKind.Actor) is { Count: 1 } owners &&
                         owners[id] == b.Session.Controller && b.Session.Controller != 0,
            "Ada leaves: her spawn stays where it is, its record passed to the controller");
        var (drops, poses) = (b.Session.Dropped(DropReason.NotOwner), PosesAt(b, clone));
        c.Session.Send(new PosePayload(id, true, OneBone(), true));
        Tick([b, c], 3);
        Assertions.Check(b.Session.Dropped(DropReason.NotOwner) == drops + 1 && PosesAt(b, clone) == poses, "no one else may pose it: Cid's pose is dropped");
        bWorld.Live.Clear();
        Tick([b, c], 12);
        Assertions.Check(bWorld.Clones == 2 && b.Ids.Resolve(id) == clone && PosesAt(b, clone) == poses + 1 && b.Actors!.LookRefusal(clone) == ActorRules.RemoteSpawnLook,
            "made again after a Replace, Ada's last pose still kept and put on, its look still refused");
        b.Session.Dispose();
        c.Session.Dispose();
    }

    static void ActorSnapshotToLateJoiner()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, _) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        var id = ReadySpawn(a, aWorld, players);
        Spawned(a, aWorld, Spawn + 1, ActorRecord("Pod"));
        Spawned(a, aWorld, Spawn + 2, ActorRecord("Pan", player: true));
        Tick(players, 3);
        var (c, cWorld) = WithActors(relay, "Cid", 3);
        c.Session.Join(a.Session.Code!, c.Me);
        Tick([a, b, c], 15);
        Assertions.Check(c.Rig().Sync.Snapshots == 1 && c.Actors!.Count == 3 && cWorld.Live.Count == 3 && c.Rig().Sync.Count(SceneKind.Actor) == 3,
            "Cid joins late: the snapshot brings Ada's three spawns, each made");
        Assertions.Check(c.Ids.Resolve(id) is { } index && PosesAt(c, index) >= 1 && c.Ids.Owner(id) == a.Session.You,
            "the posed one gets Ada's pose (sent to the newcomer), claimed by her");
        a.Session.Dispose();
        b.Session.Dispose();
        c.Session.Dispose();
    }

    static void ActorRecordSize()
    {
        var record = ActorRecords.WithMaker(ActorRecord("Pip Moon", player: true), new ActorMaker("Ada Moonwhisper", 40));
        var json = Encoding.UTF8.GetByteCount(record.ToJsonString());
        using var crypto = new PayloadCrypto(LobbyCode.Keys(LobbyCode.New()).PayloadKey);
        var sealedPayload = crypto.Seal(TogetherCodec.Encode(new ScenePayload(SceneKind.Actor, Guid.NewGuid(), false, 3, record)));
        var frame = Encoding.UTF8.GetByteCount(RelayFrames.Data(sealedPayload, null, 1));
        Assertions.Check(frame < RelayFrames.MaxFrameBytes / 8, $"a typical actor record (every customize byte, gear slot and colour): {json} bytes of JSON, a {frame}-byte frame, well under the relay's {RelayFrames.MaxFrameBytes}");
        Assertions.Check(ActorRecords.Read(record, out _) is { Name: "Pip Moon", Player: true } read && CharaFiles.Write(read.Look) == CharaFiles.Write(TypicalLook("Pip Moon")) &&
                         read.Maker == new ActorMaker("Ada Moonwhisper", 40) && ActorRecords.Read(ActorRecord("Pip"), out _) is { Maker: null } &&
                         TogetherCodec.Valid(SceneKind.Actor, record) && TogetherCodec.Reserved.Contains("actor") && SceneKinds.Of("actor") == SceneKind.Actor &&
                         SceneKinds.Name(SceneKind.Actor) == "actor",
            "read back: name, player flag and look as written; valid; the kind named actor both ways");
        var noFlag = (JsonObject)record.DeepClone();
        noFlag.Remove("Player");
        var longName = (JsonObject)record.DeepClone();
        longName["Name"] = new string('x', ActorNames.MaxLength + 1);
        var badLook = (JsonObject)record.DeepClone();
        badLook["Look"] = new JsonObject { ["ModelType"] = 0 };
        var badMaker = (JsonObject)record.DeepClone();
        badMaker["Maker"] = new JsonObject { ["Name"] = "Ada", ["World"] = -1 };
        Assertions.Check(!TogetherCodec.Valid(SceneKind.Actor, noFlag) && !TogetherCodec.Valid(SceneKind.Actor, longName) && !TogetherCodec.Valid(SceneKind.Actor, badLook) &&
                         !TogetherCodec.Valid(SceneKind.Actor, badMaker),
            "refused: no Player flag, a name too long, a look with no character, a maker that doesn't read");
        // Sixty of them in one snapshot: cut into chunks, each sealed under the frame limit, all read back.
        long now = 0;
        var scene = new ActorScene();
        for (var i = 0; i < 60; i++)
            scene.Own[200 + i] = (Guid.NewGuid(), ActorRecord($"Pip {i}"));
        var sync = new SceneSync(scene, new FakeStates(), () => now);
        sync.Start(1, 1, false, "lobby");
        sync.Take(1);
        var parts = sync.Snapshot(2);
        var largest = parts.Max(part => Encoding.UTF8.GetByteCount(RelayFrames.Data(crypto.Seal(TogetherCodec.Encode(part.Payload)), 2, 1)));
        var newcomer = new SceneSync(new ActorScene(), new FakeStates(), () => now);
        newcomer.Start(2, 1, true, "lobby");
        foreach (var part in parts)
            newcomer.Receive((SnapPayload)part.Payload, SnapSeq, [1, 2]);
        Assertions.Check(parts.Count > 1 && largest < RelayFrames.MaxFrameBytes && newcomer.Count(SceneKind.Actor) == 60 && newcomer.Owners(SceneKind.Actor).Values.All(owner => owner == 1),
            $"60 actors' snapshot: {parts.Count} chunks of at most {SceneSync.MaxSnapBytes} bytes, the largest frame {largest} bytes; all 60 read back, owner kept");
    }

    static void ActorPlayerNameHidden()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        ReadySpawn(a, aWorld, players, ActorRecord("Pip Moon", player: true));
        Spawned(a, aWorld, Spawn + 1, ActorRecord("Pod"));
        Tick(players, 4);
        var pip = new ActorId(bWorld.Live[0].ObjectIndex, bWorld.Live[0].Address);
        var pod = new ActorId(bWorld.Live[1].ObjectIndex, bWorld.Live[1].Address);
        Assertions.Check(bWorld.Names.Player(pip) && bWorld.Names.Get(pip, false) == "Pip Moon" && bWorld.Names.Get(pip, true) is { } hidden && hidden != "Pip Moon",
            $"a player's name from the record: named so, hidden under Hide player names ({bWorld.Names.Get(pip, true)})");
        Assertions.Check(!bWorld.Names.Player(pod) && bWorld.Names.Get(pod, true) == "Pod", "any other name shows either way");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ActorGhost()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, world) = WithActors(relay, "Ada", 1);
        a.Session.Create(a.Me);
        Tick([a], 1);
        using var ghost = new TogetherGhost(relay.Connect(a.Session.LobbyId!), LobbyCode.Parse(a.Session.Code)!, new HelloPayload(a.Me.Plugin, "Gus Ghost", 40));
        Tick([a], 3);
        ghost.Pump();
        Assertions.Require(ghost.Joined && ghost.Member != 0 && ghost.Member != a.Session.You, "the ghost is welcomed with a member id of its own");
        var id = ghost.Actor(ActorRecord("Gus's pal"));
        var bones = Enumerable.Range(0, 150).ToDictionary(i => $"j_x_{i:000}", i => new MotionTransform(new Vector3(i * 0.01f, 1, 0), Quaternion.Identity, Vector3.One));
        Assertions.Check(ghost.Pose(new PoseFile("Test", System.Collections.Immutable.ImmutableDictionary.CreateRange(bones)), id) == 150,
            "the ghost makes a spawn and sends its pose at once");
        // Cloned, dressed, done dressing, frozen, its body final a tick on: a tick each.
        Tick([a], 6);
        var clone = world.Single.ObjectIndex;
        Assertions.Check(a.Ids.Resolve(id) == clone && a.Recorder.Poses is [{ Index: var posed, Pose: var got }] && posed == clone && got.Bones.Count == 150 &&
                         a.Actors!.CreatorAt(clone) == ghost.Member,
            $"Ada makes it, then the ghost's pose lands on it in one apply (resolves {a.Ids.Resolve(id)}, clone {clone}, poses {string.Join(" ", a.Recorder.Poses.Select(pose => $"{pose.Index}:{pose.Pose.Bones.Count}"))}, maker {a.Actors!.CreatorAt(clone)} ghost {ghost.Member})");
        ghost.Model(new Vector3(3, 0, -4), 90, id);
        Tick([a], 2);
        Assertions.Check(a.Recorder.Models is [{ Index: var moved, Value: var model }] && moved == clone && model.Position == new Vector3(3, 0, -4),
            "its model transform lands on it too");
        Assertions.Check(ghost.ActorDelete(id) && !ghost.ActorDelete(id), "the ghost deletes it, once");
        Tick([a], 2);
        Assertions.Check(world.Live.Count == 0 && a.Actors!.Count == 0, "gone on Ada's side");
        a.Session.Dispose();
    }

    static void ActorMakerRejoins()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var (c, cWorld) = WithActors(relay, "Cid", 3);
        var players = Lobby(relay, a, b, c);
        var id = ReadySpawn(a, aWorld, players);
        var clone = bWorld.Single;
        var was = a.Session.You;
        Assertions.Require(b.Ids.Resolve(id) == clone.ObjectIndex && b.Actors!.MakerAt(clone.ObjectIndex) == new ActorMaker("Ada", 40),
            "Ada's spawn ready on Bea's side, its record naming Ada as its maker");
        // Ada's connection drops (no leave of hers), then she joins the same lobby again, under a new member id.
        a.Wire!.Close();
        Tick(players, 3);
        Assertions.Require(a.Session.State == TogetherState.Closed && b.Rig().Sync.Owners(SceneKind.Actor)[id] == b.Session.Controller && bWorld.Live.Count == 1,
            "Ada's connection drops: her spawn stays, passed to the controller");
        a.Session.Join(b.Session.Code!, a.Me);
        Tick(players, 40);
        Assertions.Check(a.Session.You != was && a.Ids.IdOf(Spawn) == id && bWorld.Live.SequenceEqual([clone]) && bWorld.Clones == 1 && cWorld.Clones == 1 &&
                         b.Actors!.Count == 1 && c.Actors!.Count == 1 && b.Rig().Sync.Count(SceneKind.Actor) == 1 && a.Rig().Sync.Count(SceneKind.Actor) == 1 &&
                         a.Rig().Sync.Swept == 0,
            $"Ada back as member {a.Session.You} (was {was}): her spawn keeps its id, no second one anywhere, nothing swept (the same instance)");
        var (poses, drops) = (PosesAt(b, clone.ObjectIndex), b.Session.Dropped(DropReason.NotOwner));
        TurnSpawn(a, Spawn, 0.9f);
        Tick(players, 3);
        Assertions.Check(PosesAt(b, clone.ObjectIndex) > poses && b.Session.Dropped(DropReason.NotOwner) == drops && b.Ids.Owner(id) == a.Session.You,
            "posing it resumes: Ada's pose under her new member id is taken, hers again");
        aWorld.Own.Remove(Spawn);
        Tick(players, 3);
        Assertions.Check(bWorld.Live.Count == 0 && cWorld.Live.Count == 0 && b.Actors!.Count == 0 && c.Actors!.Count == 0 && b.Rig().Sync.Count(SceneKind.Actor) == 0,
            "and her delete of it is taken: it goes everywhere");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void ActorRejoinNewIds()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        var id = ReadySpawn(a, aWorld, players);
        // Ada's connection drops; while she is away her spawn at 230 is deleted and another made there (the tracker drops the old one's id).
        a.Wire!.Close();
        Tick(players, 3);
        a.Session.ActorRemoved(Spawn);
        aWorld.Own[Spawn] = ActorRecord("Pod");
        a.Session.Join(b.Session.Code!, a.Me);
        Tick(players, 40);
        var renewed = a.Ids.IdOf(Spawn);
        Assertions.Check(renewed != id && b.Actors!.Count == 1 && bWorld.Live.Count == 1 && b.Ids.Resolve(renewed) == bWorld.Single.ObjectIndex && b.Ids.Resolve(id) == null &&
                         bWorld.Names.Get(new ActorId(bWorld.Single.ObjectIndex, bWorld.Single.Address)) == "Pod" && b.Rig().Sync.Count(SceneKind.Actor) == 1,
            "another spawn at the same index while away: a new id, the old one deleted on Bea's side (Ada's delete under her new member id), one clone");
        // Ada leaves for good, then joins again: her spawn gets a new id, and the old one goes.
        a.Session.Leave();
        Tick(players, 3);
        a.Session.Join(b.Session.Code!, a.Me);
        Tick(players, 40);
        var again = a.Ids.IdOf(Spawn);
        Assertions.Check(again != renewed && b.Actors!.Count == 1 && bWorld.Live.Count == 1 && b.Ids.Resolve(again) == bWorld.Single.ObjectIndex && b.Ids.Resolve(renewed) == null &&
                         b.Rig().Sync.Count(SceneKind.Actor) == 1 && a.Rig().Sync.Count(SceneKind.Actor) == 1,
            "left for good, then back: her spawn under a new id, the old one gone on Bea's side, still one clone");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ActorNewcomerAfterMakerLeft()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, _) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        var id = ReadySpawn(a, aWorld, players);
        a.Session.Leave();
        Tick([b], 3);
        Assertions.Check(a.Ids.IdOf(Spawn) != id, "Ada leaves for good: her spawn's id goes too (a join after gives it a new one)");
        var (d, dWorld) = WithActors(relay, "Dan", 4);
        d.Session.Join(b.Session.Code!, d.Me);
        Tick([b, d], 15);
        var clone = dWorld.Single.ObjectIndex;
        Assertions.Check(d.Ids.Resolve(id) == clone && d.Actors!.CreatorAt(clone) == b.Session.You && d.Actors.MakerAt(clone) == new ActorMaker("Ada", 40),
            "Dan joins after Ada left: her spawn made from the controller's snapshot, its maker read from the record (Ada), not the controller");
        var drops = d.Session.Dropped(DropReason.NotOwner);
        b.Session.Send(new PosePayload(id, true, OneBone(), true));
        Tick([b, d], 3);
        Assertions.Check(d.Session.Dropped(DropReason.NotOwner) == drops + 1 && d.Ids.Owner(id) == null, "the controller's pose on it isn't taken: it is still Ada's");
        b.Session.Dispose();
        d.Session.Dispose();
    }

    static void ActorLinkFollowsSpawn()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        // The clone is made at 240.
        const int Clone = 240;
        a.Rig().BoneGame.Actors.Add(SceneRig.Actor(Spawn));
        b.Rig().BoneGame.Actors.Add(SceneRig.Actor(Clone));
        bWorld.Hold = true;
        Spawned(a, aWorld, Spawn, ActorRecord("Pip"));
        Tick(players, 3);
        var id = a.Ids.IdOf(Spawn);
        var light = a.Rig().AddLight();
        Assertions.Require(a.Rig().Links.Attach(BoneLinkTarget.Light(light), SceneRig.Actor(Spawn), "j_te_r") == null, "Ada's light attaches to her spawn's hand");
        Tick(players, 6);
        var target = BoneLinkTarget.Light(b.Rig().LightOf(a.Rig().Sync.Owners(SceneKind.Light).Keys.Single()));
        var sent = b.Wire!.Data;
        Assertions.Check(b.Rig().Links.Find(target) == null && b.Ids.Resolve(id) == null, "Bea has the light before the spawn is ready: its link only carried");
        bWorld.Hold = false;
        Tick(players, 6);
        Assertions.Check(b.Ids.Resolve(id) == Clone && b.Rig().Links.Find(target) is { } on && on.Link.Actor == SceneRig.Actor(Clone) && on.Link.Bone == "j_te_r" &&
                         b.Wire.Data == sent,
            $"the spawn ready: the carried link goes on its hand, nothing sent ({b.Wire.Data - sent} frames)");
        bWorld.HoldDress = true;
        aWorld.Own[Spawn] = ActorRecord("Pip", hair: 9);
        Tick(players, 12);
        Assertions.Check(b.Ids.Resolve(id) == null && b.Actors!.IdAt(Clone) == id && b.Rig().Links.Find(target) != null && b.Wire.Data == sent &&
                         a.Rig().Links.Find(BoneLinkTarget.Light(light)) != null,
            $"dressed again: the light stays on it, its link still named by the spawn's id, nothing sent ({b.Wire.Data - sent} frames)");
        bWorld.HoldDress = false;
        Tick(players, 3);
        // A Replace on Bea's side takes the clone: the link drops here, carried until the clone is made again and ready.
        bWorld.Live.Clear();
        b.Rig().BoneGame.Actors.Remove(SceneRig.Actor(Clone));
        Tick(players, 2);
        Assertions.Check(b.Rig().Links.Find(target) == null && b.Wire.Data == sent && a.Rig().Links.Find(BoneLinkTarget.Light(light)) != null,
            $"the clone gone: the link dropped here but kept in the record, nothing sent ({b.Wire.Data - sent} frames)");
        b.Rig().BoneGame.Actors.Add(SceneRig.Actor(Clone));
        Tick(players, 6);
        Assertions.Check(b.Ids.Resolve(id) == Clone && bWorld.Clones == 2 && b.Rig().Links.Find(target) is { } back && back.Link.Actor == SceneRig.Actor(Clone) &&
                         b.Wire.Data == sent && a.Rig().Links.Find(BoneLinkTarget.Light(light)) != null,
            $"made again: the link back on its hand, still nothing sent ({b.Wire.Data - sent} frames)");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>A member's light goes on their spawn once that is ready, while the scene is only read: no undo step of yours, and your redo stays.</summary>
    static void LateLinkIsNoStep()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        const int Clone = 240;
        a.Rig().BoneGame.Actors.Add(SceneRig.Actor(Spawn));
        var rig = b.Rig();
        rig.BoneGame.Actors.Add(SceneRig.Actor(Clone));
        bWorld.Hold = true;
        Spawned(a, aWorld, Spawn, ActorRecord("Pip"));
        Tick(players, 3);
        var light = a.Rig().AddLight();
        Assertions.Require(a.Rig().Links.Attach(BoneLinkTarget.Light(light), SceneRig.Actor(Spawn), "j_te_r") == null, "Ada's light attaches to her spawn's hand");
        Tick(players, 6);
        var target = BoneLinkTarget.Light(rig.LightOf(a.Rig().Sync.Owners(SceneKind.Light).Keys.Single()));

        // Bea's undo over her real lists, the lobby's tick absorbed as the plugin does.
        var tree = new SceneTree();
        var now = 0L;
        var history = new SceneHistory([new SceneObjectParts(rig.Lights, rig.Props, tree, new LightSetupGroups(rig.Lights, tree), rig.Links, _ => null)], () => true, rig.Warnings.Add, () => now);
        var said = 0;
        rig.Changing = () =>
        {
            said++;
            history.Changing();
        };
        void Frames(int count)
        {
            for (var i = 0; i < count; i++)
            {
                now += 100;
                history.Absorb(() => Tick(players, 1));
                history.Tick(false);
            }
        }
        history.Tick(false);
        rig.AddProp();
        Frames(10);
        Assertions.Require(history.Undo().Done, "Bea's own prop is undone");
        Frames(10);
        Assertions.Require(history is { UndoCount: 0, RedoCount: 1 } && rig.Links.Find(target) == null, "Bea has only a redo, the link still carried");

        bWorld.Hold = false;
        Frames(10);
        Assertions.Check(rig.Links.Find(target) is { } on && on.Link.Actor == SceneRig.Actor(Clone), "the spawn ready: the link goes on");
        Assertions.Check(history is { UndoCount: 0, RedoCount: 1 }, $"a late link is no undo step and keeps the redo ({history.UndoCount}, {history.RedoCount})");
        Assertions.Check(!history.Undo().Done && rig.Links.Find(target) != null, "so an undo can't take the light off for the lobby");
        var before = said;
        Frames(10);
        Assertions.Check(said == before, $"and nothing is said on quiet ticks ({said - before})");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ActorCallsThrow()
    {
        var world = new ActorWorld();
        var actors = new RemoteActors(world, _ => Guid.NewGuid(), () => 0);
        actors.Apply(Guid.NewGuid(), 2, null, ActorRecord("Pip"), out var pip);
        world.NameThrows = true;
        actors.Tick(true);
        var first = world.Single.ObjectIndex;
        Assertions.Check(actors.IsRemote(first) && actors.Statuses[0] is { Stage: RemoteActorStage.Spawning, Problem: not null },
            "naming the clone throws: it is another member's all the same (never yours to send), the problem kept");
        world.NameThrows = false;
        actors.Apply(Guid.NewGuid(), 2, null, ActorRecord("Pod"), out _);
        actors.Tick(true);
        var second = world.Live.Single(spawn => spawn.ObjectIndex != first).ObjectIndex;
        world.DeleteThrows.Add(first);
        var threw = false;
        try
        {
            actors.Delete(pip);
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        Assertions.Check(threw && actors.Count == 2 && actors.IsRemote(first), "a delete that throws keeps the handle: the clone is still another member's");
        actors.Clear();
        Assertions.Check(actors.Count == 0 && world.Live.Count == 1 && world.Live[0].ObjectIndex == first && actors.IsRemote(first) && !actors.IsRemote(second),
            "Clear with one delete throwing: the other still deleted, every handle gone, the one left still never yours");
        world.DeleteThrows.Clear();
        actors.Tick(false);
        Assertions.Check(world.Live.Count == 0 && !actors.IsRemote(first), "its delete tried again on the next tick: gone");
    }

    /// <summary>
    /// The spawn's body not final (its animation not attached) after its freeze settled: unresolved and the waiting pose held, then a tick of
    /// body read final more before it lands; the same for the clone made again after a Replace.
    /// </summary>
    static void ActorWaitsForBody()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        bWorld.NoBody = true;
        Spawned(a, aWorld, Spawn, ActorRecord("Pip"));
        Tick(players, 3);
        var id = a.Ids.IdOf(Spawn);
        TurnSpawn(a, Spawn, 0.6f);
        Tick(players, 10);
        var clone = bWorld.Single;
        Assertions.Check(bWorld.Frozen.Contains(clone) && b.Actors!.Statuses[0].Stage == RemoteActorStage.Freezing && b.Ids.Resolve(id) == null &&
                         PosesAt(b, clone.ObjectIndex) == 0,
            "body: dressed and frozen, its body not final: unresolved, Ada's pose waiting");
        bWorld.NoBody = false;
        Tick(players, 1);
        Assertions.Check(b.Ids.Resolve(id) == null && PosesAt(b, clone.ObjectIndex) == 0, "body: the tick its body first reads final: still unresolved, nothing applied");
        Tick(players, 1);
        Assertions.Check(b.Ids.Resolve(id) == clone.ObjectIndex && PosesAt(b, clone.ObjectIndex) == 1, "body: final a tick on: it resolves and the pose lands, once");
        // A Replace on Bea's side: the clone made again waits for its own body.
        bWorld.NoBody = true;
        bWorld.Live.Clear();
        Tick(players, 12);
        Assertions.Check(bWorld.Clones == 2 && bWorld.Frozen.Contains(bWorld.Single) && b.Ids.Resolve(id) == null && PosesAt(b, clone.ObjectIndex) == 1,
            "body: made again after a Replace, frozen, its body not final: unresolved, the kept pose not put on yet");
        bWorld.NoBody = false;
        Tick(players, 1);
        Assertions.Check(b.Ids.Resolve(id) == null && PosesAt(b, clone.ObjectIndex) == 1, "body: the remade clone's first final read: still unresolved");
        Tick(players, 1);
        Assertions.Check(b.Ids.Resolve(id) == clone.ObjectIndex && PosesAt(b, clone.ObjectIndex) == 2 && !b.Logs.Any(line => line.Contains("no final body")),
            "body: final a tick on: the remade clone resolves and the kept pose lands again, no give-up logged");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>The body wait on its own: a final read that breaks starts the hold again, and a body never final resolves 5 s after the freeze settled, logged once.</summary>
    static void ActorBodyWait()
    {
        long now = 0;
        var logged = new List<string>();
        var world = new ActorWorld();
        var actors = new RemoteActors(world, _ => Guid.NewGuid(), () => now, logged.Add);
        var id = Guid.NewGuid();
        actors.Apply(id, 2, null, ActorRecord("Pip"), out _);
        void Step(int ticks)
        {
            for (var tick = 0; tick < ticks; tick++)
            {
                now += 100;
                actors.Tick(true);
            }
        }
        // Cloned, dressed, done dressing, its freeze settled with its body final: a tick each.
        Step(4);
        Assertions.Require(world.Frozen.Count == 1 && actors.Statuses[0].Stage == RemoteActorStage.Freezing && actors.Resolve(id) == null,
            "body wait: frozen with a final body, not resolved in the tick its freeze settled");
        world.NoBody = true;
        Step(1);
        world.NoBody = false;
        Step(1);
        Assertions.Check(actors.Resolve(id) == null, "body wait: final, then not, then final again: the hold starts over");
        Step(1);
        Assertions.Check(actors.Resolve(id) == world.Single.ObjectIndex && logged.Count == 0, "body wait: final a tick on: resolved, nothing logged");

        now = 0;
        var never = new ActorWorld { NoBody = true };
        var stuck = new RemoteActors(never, _ => Guid.NewGuid(), () => now, logged.Add);
        var late = new List<Guid>();
        stuck.BodyLate += late.Add;
        stuck.Apply(id, 2, null, ActorRecord("Pip"), out _);
        for (var tick = 0; tick < 4; tick++)
        {
            now += 100;
            stuck.Tick(true);
        }
        // The freeze settled at 400.
        var settledAt = now;
        while (now < settledAt + StandInFreeze.BodyWait.GiveUpMilliseconds - 100)
        {
            now += 100;
            stuck.Tick(true);
        }
        Assertions.Check(stuck.Resolve(id) == null && stuck.Statuses[0].Stage == RemoteActorStage.Freezing && logged.Count == 0,
            "body wait: a body never final: unresolved 4.9 s after its freeze settled");
        now += 100;
        stuck.Tick(true);
        Assertions.Check(stuck.Resolve(id) == never.Single.ObjectIndex && logged.Count(line => line.Contains("no final body 5 s after its freeze settled")) == 1,
            $"body wait: 5 s after its freeze settled: resolved anyway, logged ({string.Join(" | ", logged)})");
        for (var tick = 0; tick < 20; tick++)
        {
            now += 100;
            stuck.Tick(true);
        }
        Assertions.Check(stuck.Resolve(id) == never.Single.ObjectIndex && logged.Count == 1 && late.Count == 0, "body wait: logged once only, nothing re-applied");
        // Its body final after all: the pose goes on again once it has held a tick.
        never.NoBody = false;
        now += 100;
        stuck.Tick(true);
        Assertions.Check(late.Count == 0, "body wait: the body's first final read after the give-up: nothing yet");
        now += 100;
        stuck.Tick(true);
        Assertions.Check(late.SequenceEqual([id]) && logged.Count(line => line == "GPose Together: member spawn 100000 has its body final after all; its pose goes on it again.") == 1,
            "body wait: final a tick on: the spawn's id raised to be re-applied, logged");
        for (var tick = 0; tick < 10; tick++)
        {
            now += 100;
            stuck.Tick(true);
        }
        Assertions.Check(late.Count == 1 && logged.Count == 2 && stuck.Resolve(id) == never.Single.ObjectIndex, "body wait: raised once only");
    }

    /// <summary>
    /// Over the loopback relay: a spawn whose body never read final resolves at the give-up with the waiting pose, which goes on again once
    /// its body holds final, once, nothing asked of its maker.
    /// </summary>
    static void ActorBodyLateReapplies()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        bWorld.NoBody = true;
        Spawned(a, aWorld, Spawn, ActorRecord("Pip"));
        Tick(players, 3);
        var id = a.Ids.IdOf(Spawn);
        TurnSpawn(a, Spawn, 0.6f);
        Tick(players, 60);
        var clone = bWorld.Single.ObjectIndex;
        Assertions.Check(b.Ids.Resolve(id) == clone && PosesAt(b, clone) == 1 && b.Logs.Count(line => line.Contains("no final body")) == 1,
            "body late: given up on after 5 s: resolved, Ada's pose landed (on a body not final), logged");
        var sent = a.Wire!.Data;
        // What waits on Bea's side for other reasons (Ada's own character, which she doesn't see here).
        var waiting = b.Apply.Pending;
        bWorld.NoBody = false;
        Tick(players, 1);
        Assertions.Check(PosesAt(b, clone) == 1, "body late: its first final read: nothing again yet");
        Tick(players, 2);
        Assertions.Check(PosesAt(b, clone) == 2 && b.Logs.Count(line => line.Contains("has its body final after all")) == 1,
            "body late: final a tick on: Ada's kept pose put on it again, logged");
        Tick(players, 5);
        Assertions.Check(PosesAt(b, clone) == 2 && a.Wire.Data == sent && b.Apply.Pending == waiting,
            $"body late: once only, nothing asked of Ada, nothing more waiting (poses {PosesAt(b, clone)}, Ada's frames {a.Wire.Data - sent}, pending {b.Apply.Pending} of {waiting})");
        a.Session.Dispose();
        b.Session.Dispose();
    }
}
