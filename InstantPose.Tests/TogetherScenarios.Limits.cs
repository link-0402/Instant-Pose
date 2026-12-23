using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// What the scene sync takes from a member who sends too much or what no game holds: snapshot chunks nobody asked for or of ever new snapshots,
/// lights without end (each naming you as its owner, deleted and brought back, or in a snapshot), deletes of what was never there, and a stage or
/// studio place past a float's range, whose state can't be written back; payloads, records and snapshots that are JSON yet can't be read or
/// handed on; seqs in a snapshot past any the relay gave; and bones and ids without end.
/// </summary>
internal static partial class TogetherScenarios
{
    static JsonObject StubLight(int range = 3) => new() { ["Name"] = "Key", ["Range"] = range };

    /// <summary>The relay seq of a snapshot's chunks handed to a sync directly, past every value's in it.</summary>
    const long SnapSeq = 1_000_000;

    static void SceneSnapshotOneAtATime()
    {
        var holder = new SceneSync(new StubScene(), new FakeStates(), () => 1000);
        holder.Start(1, 1, false);
        holder.Take(1);
        var whole = ((SnapPayload)holder.Snapshot(2).Single().Payload).Data;
        var half = whole.Length / 2;
        SnapPayload Part(Guid id, int index) => new(id, index, 2, index == 0 ? whole[..half] : whole[half..]);

        var settled = new SceneSync(new StubScene(), new FakeStates(), () => 1000);
        settled.Start(2, 1, false);
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        settled.Receive(Part(one, 0), SnapSeq, [1, 2]);
        settled.Receive(Part(one, 1), SnapSeq, [1, 2]);
        Assertions.Check(settled.Snapshots == 0 && settled.Latest("void") == null, "a snapshot nobody asked for isn't read");

        var newcomer = new SceneSync(new StubScene(), new FakeStates(), () => 1000);
        newcomer.Start(2, 1, true);
        newcomer.Receive(Part(one, 0), SnapSeq, [1, 2]);
        newcomer.Receive(Part(two, 0), SnapSeq, [1, 2]);
        newcomer.Receive(Part(one, 1), SnapSeq, [1, 2]);
        Assertions.Check(newcomer.Snapshots == 0 && newcomer.AwaitingSnapshot, "one at a time: another snapshot's chunk drops what came of the one before");
        newcomer.Receive(Part(one, 0), SnapSeq, [1, 2]);
        Assertions.Check(newcomer.Snapshots == 1 && !newcomer.AwaitingSnapshot && newcomer.Latest("void") != null, "a snapshot whole is read, its chunks in any order");
        newcomer.Receive(Part(two, 0), SnapSeq, [1, 2]);
        newcomer.Receive(Part(two, 1), SnapSeq, [1, 2]);
        Assertions.Check(newcomer.Snapshots == 1, "and a second answer after it isn't");
    }

    static Dictionary<string, MotionTransform> Bones(int from, int count, float x, SkeletonSlot slot = SkeletonSlot.Body, int partial = 0) =>
        Enumerable.Range(from, count).ToDictionary(i => TogetherCodec.BoneKey(slot, partial, $"j_{i}"), _ => MotionTransform.Identity with { Position = new Vector3(x, 0, 0) });

    /// <summary>Another member's actor takes <see cref="RemoteApply.MaxBones"/> bones: waiting, in a split's parts and kept; a whole actor is far below it.</summary>
    static void BonesBounded()
    {
        const int Most = RemoteApply.MaxBones, Over = Most + 1000;
        (RemoteApply Apply, Recorder Target, Guid Id) Fresh()
        {
            var ids = new SyncIds(new Resolver { Map = { [("Bea", 40)] = Other } });
            ids.Start("Ada", 40);
            ids.AddMember(2, "Bea", 40);
            var recorder = new Recorder();
            return (new RemoteApply(recorder, ids), recorder, SyncIds.CharacterId("Bea", 40));
        }

        // More than a real actor has: a body in four partials and four more skeletons, each part full as the feed sends them.
        var (apply, target, id) = Fresh();
        var whole = new Dictionary<string, MotionTransform>();
        for (var part = 0; part < 4; part++)
            foreach (var (key, value) in Bones(1000 * part, 300, 1, partial: part))
                whole[key] = value;
        foreach (var slot in new[] { SkeletonSlot.MainHand, SkeletonSlot.OffHand, SkeletonSlot.Prop, SkeletonSlot.Ornament })
            foreach (var (key, value) in Bones(0, 100, 1, slot))
                whole[key] = value;
        var chunks = whole.Chunk(ChangeFeed.MaxBones).ToArray();
        for (var i = 0; i < chunks.Length; i++)
            apply.Enqueue(new PosePayload(id, i == 0, chunks[i].ToDictionary(), i == chunks.Length - 1, i < chunks.Length - 1));
        apply.Tick();
        apply.Reapply(id);
        apply.Tick();
        Assertions.Check(target.Poses.Count == 2 && target.Poses.All(pose => SceneRecords.BoneCount(pose.Pose) == whole.Count) && whole.Count == 1600,
            $"a whole actor of 1,600 bones lands whole, and again from what is kept ({string.Join(", ", target.Poses.Select(pose => SceneRecords.BoneCount(pose.Pose)))})");

        // Waiting for the actor, in one payload after another.
        (apply, target, id) = Fresh();
        target.Result = ApplyResult.Deferred;
        for (var from = 0; from < Over; from += 100)
            apply.Enqueue(new PosePayload(id, false, Bones(from, 100, 1), false));
        apply.Enqueue(new PosePayload(id, false, Bones(0, 1, 2), false));
        target.Result = ApplyResult.Applied;
        apply.Tick();
        Assertions.Check(target.Poses.Single().Pose.Bones is { Count: Most } waited && waited["j_0"].Position.X == 2 && waited.ContainsKey($"j_{Most - 1}"),
            $"bones without end while they wait: the first {Most} kept, one of them still changed ({target.Poses.Single().Pose.Bones.Count})");

        // Applied each time, with ever new names, then put on again from what is kept.
        for (var from = Over; from < Over + 500; from += 100)
        {
            apply.Enqueue(new PosePayload(id, false, Bones(from, 100, 3), false));
            apply.Tick();
        }
        apply.Enqueue(new PosePayload(id, false, Bones(1, 1, 4), false));
        apply.Tick();
        apply.Reapply(id);
        apply.Tick();
        var again = target.Poses[^1].Pose.Bones;
        Assertions.Check(again.Count == Most && again["j_0"].Position.X == 2 && again["j_1"].Position.X == 4 && again["j_2"].Position.X == 1 && apply.Failed == 0,
            $"new names applied one after another: what is kept stays as it was, a later change of it lands and is kept ({again.Count})");

        // The parts of a split that takes no end.
        (apply, target, id) = Fresh();
        for (var from = 0; from < Over; from += 100)
            apply.Enqueue(new PosePayload(id, from == 0, Bones(from, 100, 1), false, true));
        apply.Enqueue(new PosePayload(id, false, Bones(0, 1, 2), true));
        apply.Tick();
        Assertions.Check(target.Poses.Single().Pose.Bones is { Count: Most } split && split["j_0"].Position.X == 2,
            $"a split's parts without end: the first {Most}, its last part still taken ({target.Poses.Single().Pose.Bones.Count})");
        apply.Enqueue(new PosePayload(id, true, Bones(0, 50, 5), true));
        apply.Tick();
        Assertions.Check(target.Poses[^1].Pose.Bones["j_49"].Position.X == 5 && apply.Pending == 0, "and the next pose lands as ever");
    }

    /// <summary>The same for the edits of an actor that animates.</summary>
    static void OffsetsBounded()
    {
        const int Most = RemoteApply.MaxBones;
        var ids = new SyncIds(new Resolver { Map = { [("Bea", 40)] = Other } });
        ids.Start("Ada", 40);
        ids.AddMember(2, "Bea", 40);
        var id = SyncIds.CharacterId("Bea", 40);
        var target = new AnimTarget();
        var anims = new RemoteAnims(target, ids, new RemoteApply(new Recorder(), ids), () => 0);
        Dictionary<string, BoneOffset> Nods(int from, int count) =>
            Enumerable.Range(from, count).ToDictionary(i => TogetherCodec.BoneKey(SkeletonSlot.Body, 0, $"j_{i}"), _ => Nod);
        anims.Enqueue(new AnimPayload(id, 1, Dance, 0, 1, false, 1, 0, 0, 0), 5_000_000);
        for (var from = 0; from < Most + 1000; from += 100)
            anims.Enqueue(new OffsetsPayload(id, Nods(from, 100), false));
        var turned = Nod with { Position = new Vector3(0.5f, 0, 0) };
        anims.Enqueue(new OffsetsPayload(id, new Dictionary<string, BoneOffset> { [TogetherCodec.BoneKey(SkeletonSlot.Body, 0, "j_0")] = turned }, true));
        for (var i = 0; i < 3; i++)
            anims.Tick(5000);
        Assertions.Check(target.Offsets.GetValueOrDefault(Other) is { Count: Most } set && set[TogetherCodec.BoneKey(SkeletonSlot.Body, 0, "j_0")] == turned,
            $"edits without end: the first {Most} go on, one of them still changed ({target.Offsets.GetValueOrDefault(Other)?.Count})");
        anims.Enqueue(new OffsetsPayload(id, Nods(9000, 3), true));
        for (var i = 0; i < 3; i++)
            anims.Tick(5000);
        Assertions.Check(target.Offsets[Other].Count == 3, "and the next whole set takes their place");
    }

    /// <summary>One spawn of a member's made here.</summary>
    sealed class OneSpawn(Guid spawn, int maker) : IRemoteSpawns
    {
        public int? Resolve(Guid id) => null;

        public int? Creator(Guid id) => id == spawn ? maker : null;

        public Guid? Maker(Guid id) => null;

        public Guid? IdAt(int objectIndex) => null;
    }

    static void ClaimsBounded()
    {
        var ids = new SyncIds(new Resolver());
        ids.Start("Ada", 40);
        ids.AddMember(2, "Bea", 40);
        ids.AddMember(3, "Cid", 40);
        var bea = SyncIds.CharacterId("Bea", 40);
        var sent = Enumerable.Range(0, SyncIds.MaxClaims + 500).Select(_ => Guid.NewGuid()).ToArray();
        var taken = sent.Where(id => ids.Claim(id, 2)).ToArray();
        // Bea's character counts as one of them.
        Assertions.Check(taken.Length == SyncIds.MaxClaims - 1 && taken.SequenceEqual(sent[..taken.Length]) && taken.Length > 5 * GPoseIndices.Count,
            $"ids without end from a member: the first {SyncIds.MaxClaims - 1} are hers, over five times what GPose has actors ({taken.Length})");
        Assertions.Check(ids.Owner(sent[^1]) == null && taken.All(id => ids.Claim(id, 2) && ids.Owner(id) == 2) && ids.Claim(bea, 2),
            "past it a new id is no one's; hers stay hers, her character's too");
        Assertions.Check(ids.Claim(sent[^1], 3) && ids.Owner(sent[^1]) == 3, "another member has room of their own");
        var spawn = Guid.NewGuid();
        ids.Remote = new OneSpawn(spawn, 2);
        Assertions.Check(ids.Claim(spawn, 2) && !ids.Claim(spawn, 3), "a spawn of hers made here is hers past it too");
        ids.RemoveMember(2);
        ids.AddMember(4, "Bea", 40);
        Assertions.Check(ids.Claim(Guid.NewGuid(), 4), "left and back, she has room again");
    }

    static void SceneTheirsBounded()
    {
        long now = 1000, seq = 100;
        int[] members = [1, 2, 3];
        var game = new StubScene();
        var logs = new List<string>();
        for (var i = 1; i <= 3; i++)
            game.Live[(SceneKind.Light, 9000 + i)] = StubLight(i);
        var sync = new SceneSync(game, new FakeStates(), () => now, logs.Add);
        sync.Start(1, 1, false);
        foreach (var due in sync.Take(1))
            due.Sent?.Invoke(++seq);
        // Each names you as its owner: whose value it was made from counts, not whom it names.
        Guid Light()
        {
            var id = Guid.NewGuid();
            sync.Receive(new ScenePayload(SceneKind.Light, id, false, 1, StubLight()), 2, ++seq, members);
            return id;
        }
        void Delete(Guid id) => sync.Receive(new ScenePayload(SceneKind.Light, id, true, 1, null), 2, ++seq, members);
        var theirs = Enumerable.Range(0, SceneSync.MaxTheirs + 50).Select(_ => Light()).ToArray();
        sync.Tick(1);
        Assertions.Check(game.Live.Count == SceneSync.MaxTheirs + 3 && sync.Count(SceneKind.Light) == SceneSync.MaxTheirs + 3 && sync.KindOf(theirs[^1]) == null &&
                         sync.Problem == $"The other players have more than {SceneSync.MaxTheirs} lights: the rest aren't shown here until there are fewer." &&
                         logs.Count == 1,
            $"250 lights from a member: 200 made beside your 3, said once ({game.Live.Count} here, {logs.Count} logged)");
        sync.Receive(new ScenePayload(SceneKind.Light, theirs[0], false, 1, StubLight(9)), 2, ++seq, members);
        sync.Receive(new ScenePayload(SceneKind.Prop, Guid.NewGuid(), false, 2, StubLight()), 2, ++seq, members);
        sync.Tick(1);
        Assertions.Check((int)game.Live[(SceneKind.Light, sync.LocalOf(theirs[0])!.Value)]["Range"]! == 9 && sync.Count(SceneKind.Prop) == 1,
            "one here still changes, and another kind has its own room");
        game.Live[(SceneKind.Light, 9100)] = StubLight(7);
        now += 200;
        Assertions.Check(sync.Take(1).Count(due => due.Payload is ScenePayload { Object: SceneKind.Light, Delete: false }) == 1, "a light of yours past it still goes out");

        Delete(theirs[1]);
        sync.Tick(1);
        var fresh = Light();
        sync.Receive(new ScenePayload(SceneKind.Light, theirs[1], false, 1, StubLight()), 2, ++seq, members);
        sync.Tick(1);
        Assertions.Check(sync.LocalOf(fresh) != null && sync.LocalOf(theirs[1]) == null && sync.Count(SceneKind.Light) == SceneSync.MaxTheirs + 4,
            "one deleted makes room for one more; the deleted one sent again has none");

        // The same through a snapshot.
        var holderGame = new StubScene();
        for (var i = 0; i < SceneSync.MaxTheirs + 50; i++)
            holderGame.Live[(SceneKind.Light, i)] = StubLight(i);
        var holder = new SceneSync(holderGame, new FakeStates(), () => now);
        holder.Start(1, 1, false);
        foreach (var due in holder.Take(1))
            due.Sent?.Invoke(++seq);
        var parts = holder.Snapshot(2);
        // The stub's records aren't whole ones, which a snapshot's reader checks: real ones in their place.
        var real = new SceneRig(new SyncIds(new Resolver()), () => 0, _ => { });
        var record = real.Objects.Read(SceneKind.Light, real.AddLight())!.ToJsonString();
        var text = string.Concat(parts.Select(part => ((SnapPayload)part.Payload).Data));
        for (var i = 0; i < SceneSync.MaxTheirs + 50; i++)
            text = text.Replace($"\"rec\":{StubLight(i).ToJsonString()}", $"\"rec\":{record}", StringComparison.Ordinal);
        var newcomer = new SceneSync(new StubScene(), new FakeStates(), () => now);
        newcomer.Start(2, 1, true);
        newcomer.Receive(new SnapPayload(Guid.NewGuid(), 0, 1, text), SnapSeq, [1, 2]);
        Assertions.Check(newcomer.Snapshots == 1 && newcomer.Count(SceneKind.Light) == SceneSync.MaxTheirs && newcomer.Problem != null,
            $"a snapshot with 250 lights: 200 taken, said ({newcomer.Count(SceneKind.Light)})");
    }

    static void SceneDeletesBounded()
    {
        long seq = 100;
        int[] members = [1, 2];
        var game = new StubScene { InGPose = false };
        var sync = new SceneSync(game, new FakeStates(), () => 1000);
        sync.Start(1, 1, false);
        var ids = Enumerable.Range(0, SceneSync.MaxTombstones + 500).Select(_ => Guid.NewGuid()).ToArray();
        foreach (var id in ids)
            sync.Receive(new ScenePayload(SceneKind.Light, id, true, 2, null), 2, ++seq, members);
        Assertions.Check(ids.Count(id => sync.KindOf(id) != null) == SceneSync.MaxTombstones && sync.KindOf(ids[0]) == null && sync.KindOf(ids[^1]) != null && sync.Pending == 0,
            $"1,500 deletes of what was never here, out of GPose: the newest 1,000 remembered, nothing waiting ({ids.Count(id => sync.KindOf(id) != null)})");
        sync.Receive(new ScenePayload(SceneKind.Light, ids[^1], false, 2, StubLight()), 2, seq - 1, members);
        Assertions.Check(sync.Count(SceneKind.Light) == 0 && sync.Pending == 0, "an older value doesn't bring one back");
    }

    static void SceneStatePastFloat()
    {
        TogetherPayload? Stage(string at) => TogetherCodec.Decode(Encoding.UTF8.GetBytes($$$"""{"v":1,"k":"stage","s":{"Id":"tt1","Radius":30,"Sky":false,"At":{{{at}}},"Layers":null}}"""));
        TogetherPayload? Studio(string at) =>
            TogetherCodec.Decode(Encoding.UTF8.GetBytes($$$"""{"v":1,"k":"studio","s":{"Layout":"Paper","Choices":{},"Lights":true,"At":{{{at}}},"Yaw":0}}"""));
        foreach (var at in new[] { "[1e300,0,0]", "[0,-1e39,0]", "[0,0,1e30]", "[0,100001,0]" })
            Assertions.Check(Stage(at) == null && Studio(at) == null, $"a stage or studio at {at} is refused");
        Assertions.Check(Stage("[-99999,0.5,3000]") is StatePayload && Studio("[-99999,0.5,3000]") is StatePayload && Stage("null") is StatePayload, "one far off but in a float's range is read, and none");

        // A state the game holds that JSON can't: the rest still goes out, as the controller and as a follower.
        var endless = SceneStates.Write(new StageState("tt1", 30, false, null, new Vector3(float.PositiveInfinity, 0, 0)));
        long now = 1000;
        var logs = new List<string>();
        var states = new FakeStates();
        states.Now["stage"] = endless;
        var game = new StubScene();
        game.Live[(SceneKind.Light, 1)] = StubLight();
        var controller = new SceneSync(game, states, () => now, logs.Add);
        controller.Start(1, 1, false);
        var due = controller.Take(1);
        now += 200;
        controller.Take(1);
        Assertions.Check(due.Count(each => each.Payload is ScenePayload) == 1 && due.Count(each => each.Payload is StatePayload) == SceneKinds.States.Length - 1 && logs.Count == 1,
            $"the controller's stage can't be written: its light and every other state go out, logged once ({string.Join(" ", logs)})");

        states = new FakeStates();
        game = new StubScene();
        var follower = new SceneSync(game, states, () => now, logs.Add);
        follower.Start(2, 1, false);
        follower.Receive(new StatePayload("stage", SceneStates.Write(new StageState("tt1", 30, false, null, new Vector3(1, 0, 0)))), 50);
        follower.Tick(1);
        states.Now["stage"] = endless;
        game.Live[(SceneKind.Light, 1)] = StubLight();
        now += 200;
        Assertions.Check(follower.Take(1).Count(each => each.Payload is ScenePayload) == 1, "a follower's light still goes out");
        follower.Receive(new StatePayload("stage", endless), 60);
        follower.Tick(1);
        Assertions.Check(follower.Pending == 0, "and one applied that can't be read back is applied all the same");
    }

    /// <summary>A member whose payloads go out exactly as given (<see cref="Say(string)"/>), whatever they hold.</summary>
    sealed class Crafted(LoopbackRelay relay, string code)
    {
        private readonly Raw raw = new(relay, LobbyCode.Keys(LobbyCode.Parse(code)!).LobbyId);
        private readonly PayloadCrypto crypto = new(LobbyCode.Keys(LobbyCode.Parse(code)!).PayloadKey);

        public int Member => raw.Frames[0].Id;

        public void Say(string json) => Say(Encoding.UTF8.GetBytes(json));

        public void Say(byte[] utf8) => raw.Transport.SendData(crypto.Seal(utf8));

        public void Send(TogetherPayload payload) => Say(TogetherCodec.Encode(payload));
    }

    /// <summary>
    /// What JSON takes and nobody can read or hand on: text that isn't Unicode, as a value and as a key, a key twice, and lists so deep that a
    /// snapshot holding them is past the depth JSON is read to.
    /// </summary>
    static readonly string[] Crafts = ["\"\\ud800\"", "{\"\\ud800\":1}", "{\"A\":1,\"A\":2}", new string('[', 61) + new string(']', 61)];

    /// <summary>A light's record as the lists write it, with a member no reader looks at when <paramref name="extra"/> gives its JSON.</summary>
    static string LightJson(string? extra = null, float range = 3)
    {
        var rig = new SceneRig(new SyncIds(new Resolver()), () => 0, _ => { });
        var light = rig.AddLight();
        rig.SetRange(light, range);
        var record = rig.Objects.Read(SceneKind.Light, light)!.ToJsonString();
        return extra == null ? record : record[..^1] + ",\"Extra\":" + extra + "}";
    }

    static string SetLight(Guid id, string record) => $$"""{"v":1,"k":"light","id":"{{id:D}}","op":"set","owner":1,"rec":{{record}}}""";

    static void CraftedPayloadsRefused()
    {
        void Refused(string what, byte[] utf8)
        {
            string result;
            try
            {
                result = TogetherCodec.Decode(utf8) is { } read ? $"read as {read.Kind}" : "refused";
            }
            catch (Exception error)
            {
                result = $"threw {error.GetType().Name}";
            }
            Assertions.Check(result == "refused", $"{what}: {result}");
        }

        var id = Guid.NewGuid();
        Refused("a lock on half a surrogate pair", """{"v":1,"k":"lock","obj":"\ud800","on":true}"""u8.ToArray());
        Refused("a lock on a byte that isn't UTF-8", Encoding.Latin1.GetBytes("""{"v":1,"k":"lock","obj":"ÿ","on":true}"""));
        Refused("a pose of a bone named by half a surrogate pair",
            """{"v":1,"k":"pose","a":"00000000-0000-0000-0000-000000000001","b":{"0/0/\ud800":[0,0,0,0,0,0,1,1,1,1]}}"""u8.ToArray());
        Refused("a state with a key twice", """{"v":1,"k":"void","s":{"On":true,"On":true}}"""u8.ToArray());
        Assertions.Check(TogetherCodec.Decode(Encoding.UTF8.GetBytes(SetLight(id, LightJson("[1,{\"A\":\"\\ud83d\\ude00\"}]")))) is ScenePayload { Record: { } kept } &&
                         kept.ContainsKey("Extra"), "a light with a member this version doesn't know: read, the member kept");
        foreach (var craft in Crafts)
            Refused($"a light with one that is {craft[..Math.Min(craft.Length, 20)]}", Encoding.UTF8.GetBytes(SetLight(id, LightJson(craft))));
    }

    static void CraftedFrameKeepsTheTick()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1);
        a.Session.Create(a.Me);
        Tick([a], 1);
        var eve = new Crafted(relay, a.Session.Code!);
        eve.Send(new HelloPayload(a.Me.Plugin, "Eve", 40));
        eve.Say("""{"v":1,"k":"lock","obj":"\ud800","on":true}""");
        eve.Say("""{"v":1,"k":"env","s":{"A":1,"A":2}}""");
        eve.Send(new LockPayload("env", true));
        Tick([a], 1);
        Assertions.Check(a.Session.LockOwner("env") == eve.Member && a.Session.Dropped(DropReason.Unreadable) == 2,
            "two payloads that can't be read: dropped, and the one behind them taken in the same tick");
        a.Session.Dispose();
    }

    static void CraftedRecordKeepsSnapshots()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1, scene: true);
        a.Session.Create(a.Me);
        Tick([a], 1);
        var eve = new Crafted(relay, a.Session.Code!);
        eve.Send(new HelloPayload(a.Me.Plugin, "Eve", 40));
        eve.Say(SetLight(Guid.NewGuid(), LightJson()));
        foreach (var craft in Crafts)
            eve.Say(SetLight(Guid.NewGuid(), LightJson(craft)));
        Tick([a], 3);
        Assertions.Check(a.Rig().Sync.Count(SceneKind.Light) == 1 && a.Session.Dropped(DropReason.Unreadable) == Crafts.Length,
            $"a light is made, those that can't be handed on aren't ({a.Rig().Sync.Count(SceneKind.Light)} here, {a.Session.Dropped(DropReason.Unreadable)} dropped)");
        var c = new Player(relay, "Cid", 3, scene: true);
        c.Session.Join(a.Session.Code!, c.Me);
        Tick([a, c], 10);
        Assertions.Check(c.Rig().Sync is { Snapshots: 1, AwaitingSnapshot: false, Problem: null } && c.Rig().Sync.Count(SceneKind.Light) == 1,
            $"and the next newcomer gets the scene ({c.Rig().Sync.Count(SceneKind.Light)} lights, {c.Rig().Sync.Problem})");
        a.Session.Dispose();
        c.Session.Dispose();
    }

    /// <summary>A newcomer in a lobby whose controller is made up: its hello said, the newcomer's snapshot owed.</summary>
    static (Crafted Controller, Player Newcomer) CraftedLobby()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var code = LobbyCode.Display(LobbyCode.New());
        var eve = new Crafted(relay, code);
        var b = new Player(relay, "Bea", 2, scene: true);
        b.Session.Join(code, b.Me);
        Tick([b], 1);
        eve.Send(new HelloPayload(b.Me.Plugin, "Eve", 40));
        Tick([b], 1);
        Assertions.Require(b.Session.Controller == eve.Member && b.Rig().Sync.AwaitingSnapshot, "the newcomer waits for the controller's snapshot");
        return (eve, b);
    }

    static void CraftedSnapshotEntries()
    {
        var (eve, b) = CraftedLobby();
        var (good, second) = (Guid.NewGuid(), Guid.NewGuid());
        string Entry(Guid id, string record) => $$"""{"k":"light","id":"{{id:D}}","owner":1,"seq":5,"rec":{{record}}}""";
        // All but the deep one, which no snapshot holding it can be read with.
        string[] objects =
        [
            Entry(good, LightJson()), .. Crafts[..^1].Select(craft => Entry(Guid.NewGuid(), LightJson(craft))), """{"k":"\ud800","id":"x","seq":5,"rec":{}}""",
            """{"k":"light","k":"light"}""", "5", Entry(second, LightJson()),
        ];
        eve.Send(new SnapPayload(Guid.NewGuid(), 0, 1, """{"objects":[""" + string.Join(",", objects) +
                                                       """],"states":{"stage":{"seq":5,"seq":5},"fog":{"seq":5,"s":{"A":1,"A":1}},"void":{"seq":5,"s":{"On":true}}}}"""));
        Tick([b], 2);
        var sync = b.Rig().Sync;
        Assertions.Check(sync is { Snapshots: 1, AwaitingSnapshot: false, Problem: null } && sync.Count(SceneKind.Light) == 2 && sync.LocalOf(good) != null && sync.LocalOf(second) != null,
            $"a snapshot with entries that can't be read: the lights around them are taken ({sync.Count(SceneKind.Light)}, {sync.Problem})");
        Assertions.Check(SceneStates.ReadVoid(b.Rig().States.Now["void"]) is { On: true } && sync.Latest("fog") == null && sync.Latest("stage") == null,
            "and the state beside two that can't be");
        b.Session.Dispose();

        foreach (var whole in new[] { "[]", """{"objects":[],"objects":[],"states":{}}""" })
        {
            (eve, b) = CraftedLobby();
            eve.Send(new SnapPayload(Guid.NewGuid(), 0, 1, whole));
            Tick([b], 1);
            Assertions.Check(b.Rig().Sync is { Snapshots: 0, Problem: "The lobby's scene couldn't be read: its snapshot is damaged." },
                $"a snapshot that is {whole}: damaged, said ({b.Rig().Sync.Problem})");
            b.Session.Dispose();
        }
    }

    /// <summary>
    /// A snapshot's values are no newer than its first chunk to go through the relay: a seq past it counts as that one, so what comes after still
    /// lands, a change sent between two chunks too; one below it stays as it is.
    /// </summary>
    static void SnapshotSeqsBounded()
    {
        var (eve, b) = CraftedLobby();
        const long Ahead = 9_000_000_000_000_000_000;
        Guid[] ids = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        var (honest, ahead, crossed, deleted) = (ids[0], ids[1], ids[2], ids[3]);
        string Entry(Guid id, long seq) => $$"""{"k":"light","id":"{{id:D}}","owner":1,"seq":{{seq}},"rec":{{LightJson()}}}""";
        void Change(Guid id, float range) => eve.Say(SetLight(id, LightJson(range: range)));
        var text = """{"objects":[""" + string.Join(",", Entry(honest, 7), Entry(ahead, Ahead), Entry(crossed, Ahead)) +
                   $$""",{"k":"light","id":"{{deleted:D}}","owner":1,"seq":{{Ahead}},"del":true}],"states":{"void":{"seq":{{Ahead}},"s":{"On":true}""" + "}}}";
        var snap = Guid.NewGuid();
        // The chunks out of order: whichever went first bounds them.
        eve.Send(new SnapPayload(snap, 1, 2, text[50..]));
        Change(crossed, 11);
        eve.Send(new SnapPayload(snap, 0, 2, text[..50]));
        Tick([b], 2);
        var rig = b.Rig();
        Assertions.Require(rig.Sync.Snapshots == 1 && rig.Sync.Count(SceneKind.Light) == 3 && SceneStates.ReadVoid(rig.States.Now["void"]) is { On: true },
            $"the snapshot is taken, seqs ahead and all ({rig.Sync.Problem})");
        Assertions.Check(rig.Sync.SeqOf(honest) == 7 && rig.Range(rig.LightOf(ahead)) == 3, "a value keeps its own seq below the snapshot's");
        Assertions.Check(rig.Range(rig.LightOf(crossed)) == 11, $"a change sent between two chunks wins ({rig.Range(rig.LightOf(crossed))})");
        foreach (var id in ids)
            Change(id, 33);
        eve.Send(new StatePayload("void", SceneStates.Write(new VoidState(false))));
        Tick([b], 2);
        var ranges = ids.Select(id => rig.Sync.LocalOf(id) is { } local ? rig.Range(local) : 0).ToArray();
        Assertions.Check(ranges.All(range => range == 33), $"every later change lands, on the deleted one too ({string.Join(", ", ranges)})");
        Assertions.Check(SceneStates.ReadVoid(rig.States.Now["void"]) is { On: false }, "and the state's");
        b.Session.Dispose();
    }
}
