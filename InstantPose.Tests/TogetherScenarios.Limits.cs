using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// What the scene sync takes from a member who sends too much or what no game holds: snapshot chunks nobody asked for or of ever new snapshots,
/// lights without end (each naming you as its owner, deleted and brought back, or in a snapshot), deletes of what was never there, and a stage or
/// studio place past a float's range, whose state can't be written back.
/// </summary>
internal static partial class TogetherScenarios
{
    static JsonObject StubLight(int range = 3) => new() { ["Name"] = "Key", ["Range"] = range };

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
        settled.Receive(Part(one, 0), [1, 2]);
        settled.Receive(Part(one, 1), [1, 2]);
        Assertions.Check(settled.Snapshots == 0 && settled.Latest("void") == null, "a snapshot nobody asked for isn't read");

        var newcomer = new SceneSync(new StubScene(), new FakeStates(), () => 1000);
        newcomer.Start(2, 1, true);
        newcomer.Receive(Part(one, 0), [1, 2]);
        newcomer.Receive(Part(two, 0), [1, 2]);
        newcomer.Receive(Part(one, 1), [1, 2]);
        Assertions.Check(newcomer.Snapshots == 0 && newcomer.AwaitingSnapshot, "one at a time: another snapshot's chunk drops what came of the one before");
        newcomer.Receive(Part(one, 0), [1, 2]);
        Assertions.Check(newcomer.Snapshots == 1 && !newcomer.AwaitingSnapshot && newcomer.Latest("void") != null, "a snapshot whole is read, its chunks in any order");
        newcomer.Receive(Part(two, 0), [1, 2]);
        newcomer.Receive(Part(two, 1), [1, 2]);
        Assertions.Check(newcomer.Snapshots == 1, "and a second answer after it isn't");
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
                         sync.Problem == $"The other players have more than {SceneSync.MaxTheirs} lights: the rest aren't shown here. Once there are fewer, join again to see them all." &&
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
        newcomer.Receive(new SnapPayload(Guid.NewGuid(), 0, 1, text), [1, 2]);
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
}
