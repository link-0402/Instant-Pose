using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// The members' checks (TogetherSession.Checks.cs): the numbers over what was sent and taken, frames lost on the way to one member, to the
/// controller or to everyone found and sent again, a refused apply that lands late, another member's actor changed by hand put back, an actor
/// that comes or freezes late sent whole, and four members changing everything at once over a lossy line who all end on the same.
/// </summary>
internal static partial class TogetherScenarios
{
    static void RunChecks()
    {
        Scenarios.Run(CheckCodec);
        Scenarios.Run(SumsFollowFrames);
        Scenarios.Run(SceneSumRules);
        Scenarios.Run(CheckQuietLobby);
        Scenarios.Run(LostCheckSaidAgain);
        Scenarios.Run(AllDroppedAtOnce);
        Scenarios.Run(UnwritableChangeAlone);
        Scenarios.Run(MissedActorFramesSentAgain);
        Scenarios.Run(RefusedFrameSentAgain);
        Scenarios.Run(RefusedLookReachesAll);
        Scenarios.Run(EndedActorKeepsNothing);
        Scenarios.Run(MissedSceneRepaired);
        Scenarios.Run(ControllerMissedRepaired);
        Scenarios.Run(SenderGoneStillRepaired);
        Scenarios.Run(SenderHasNothingToSend);
        Scenarios.Run(SenderCannotSend);
        Scenarios.Run(CrossedStateRepaired);
        Scenarios.Run(OwedOutOfGPose);
        Scenarios.Run(OwedOverDropAndGPose);
        Scenarios.Run(OwedStateOverDrop);
        Scenarios.Run(LastingDifferenceQuiet);
        Scenarios.Run(RefusedPoseLandsLate);
        Scenarios.Run(HandChangePutBack);
        Scenarios.Run(LateActorSentWhole);
        Scenarios.Run(StillActorDrift);
        Scenarios.Run(RestlessActorBounded);
        Scenarios.Run(EveryoneConverges);
    }

    static void CheckCodec()
    {
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        var check = new CheckPayload(new Dictionary<Guid, ulong> { [one] = 0, [two] = ulong.MaxValue - 4 }, new SceneSum(3, 0xF00000000000000D, 1_765_000_000_000_123), [two, one]);
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(check)) is CheckPayload back && back.Scene == check.Scene && back.Actors.Count == 2 &&
                         back.Actors[one] == 0 && back.Actors[two] == ulong.MaxValue - 4 && back.Ended.SequenceEqual([two, one]), "a check round-trips, all 64 bits of each number");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new CheckPayload(new Dictionary<Guid, ulong>(), null, []))) is CheckPayload { Scene: null, Actors.Count: 0, Ended.Count: 0 },
            "a check of nothing round-trips");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new AgainPayload([one, two]))) is AgainPayload again && again.Actors.SequenceEqual([one, two]),
            "a request for actors round-trips");
        string[] broken =
        [
            """{"v":1,"k":"check"}""",
            """{"v":1,"k":"check","actors":[]}""",
            """{"v":1,"k":"check","actors":{"x":"0000000000000001"}}""",
            """{"v":1,"k":"check","actors":{"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21":1}}""",
            """{"v":1,"k":"check","actors":{"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21":"no"}}""",
            """{"v":1,"k":"check","actors":{},"scene":{"n":-1,"sum":"01","to":1}}""",
            """{"v":1,"k":"check","actors":{},"scene":{"n":1,"to":1}}""",
            """{"v":1,"k":"check","actors":{},"ended":3}""",
            """{"v":1,"k":"again"}""",
            """{"v":1,"k":"again","ids":"x"}""",
        ];
        Assertions.Check(broken.All(text => TogetherCodec.Decode(Encoding.UTF8.GetBytes(text)) == null), "a check or request that isn't whole is refused");
    }

    static void SumsFollowFrames()
    {
        var id = Guid.NewGuid();
        var bones = OneBone();
        PosePayload Pose(float x, bool full, bool more = false) =>
            new(id, full, new Dictionary<string, MotionTransform> { [bones.Keys.Single()] = MotionTransform.Identity with { Position = new Vector3(x, 0, 0) } }, true, more);
        static ActorSums Of(params TogetherPayload[] payloads)
        {
            var sums = new ActorSums();
            foreach (var payload in payloads)
                sums.Note(payload, ActorSums.Hash(TogetherCodec.Encode(payload)));
            return sums;
        }
        ulong Sum(params TogetherPayload[] payloads) => Of(payloads).Of(id);

        Assertions.Check(Sum(Pose(1, true), Pose(2, false), Pose(3, false)) == Sum(Pose(1, true), Pose(2, false), Pose(3, false)) &&
                         Sum(Pose(1, true), Pose(2, false), Pose(3, false)) != Sum(Pose(1, true), Pose(3, false)),
            "the same frames give the same number, one lost another");
        Assertions.Check(Sum(Pose(1, true), Pose(2, false), Pose(4, true)) == Sum(Pose(4, true)), "a whole pose starts afresh: a member who came after agrees");
        Assertions.Check(Sum(Pose(9, true), Pose(1, true, more: true), Pose(2, true)) == Sum(Pose(1, true, more: true), Pose(2, true)) &&
                         Sum(Pose(1, true, more: true), Pose(2, true)) != Sum(Pose(2, true)),
            "a whole pose in parts counts every part, and only them");
        var play = new AnimPayload(id, 1, 10, 0, 1, false, 1, 0, 0, 5);
        var stop = play with { Version = 2, Body = 0 };
        var edits = new OffsetsPayload(id, new Dictionary<string, BoneOffset>(), true);
        Assertions.Check(Sum(Pose(1, true), play, edits, stop, Pose(2, true)) == Sum(Pose(2, true)) && Sum(play, stop) == Sum() && Sum(play) != 0,
            "a clip stopped and posed over counts as the pose alone; a stop as nothing");
        Assertions.Check(Sum(play, edits, edits) == Sum(play, edits), "a set of edits takes the last one's place");
        Assertions.Check(Sum(new StatusPayload(id, [Sprint]), new StatusPayload(id, [])) == 0 && Sum(new LookPayload(id, LookWith(2, 900)), new LookPayload(id, null)) == 0,
            "no status left and a look withdrawn count as nothing");
        var model = new ModelPayload(id, Origin);
        var open = Of(Pose(1, true, more: true));
        open.Restart(id);
        foreach (var part in new[] { Pose(1, true, more: true), Pose(2, true) })
            open.Note(part, ActorSums.Hash(TogetherCodec.Encode(part)));
        Assertions.Check(open.Of(id) == Sum(Pose(1, true, more: true), Pose(2, true)), "a split whose last part was lost, asked for: the whole one that comes counts on its own");
        var worn = Of(model, play, new StatusPayload(id, [Sprint]));
        Assertions.Check(!worn.Ended.Any() && worn.End(id, out var look) && !look && worn.Ended.SequenceEqual([id]) && worn.Of(id) == Sum(model) && !worn.End(id, out _) &&
                         !Of(model, stop).Ended.Any(), "an actor that ended: its clip and statuses gone, its place kept; one that never had any isn't listed");
        Assertions.Check(Sum(model, Pose(1, true)) == Sum(Pose(1, true), model) && Sum(model) != Sum(Pose(1, true)), "the parts don't mix: a transform before or after a pose is the same");
    }

    /// <summary>The scene's number on its own: the same whatever the order, nothing told while something is on its way, snapshots asked for at growing waits.</summary>
    static void SceneSumRules()
    {
        long now = 0;
        var (one, two) = (Guid.NewGuid(), Guid.NewGuid());
        SceneSync With(params (Guid Id, long Seq)[] lights)
        {
            var made = new SceneSync(new StubScene(), new FakeStates(), () => now);
            made.Start(2, 1, false);
            foreach (var (id, seq) in lights)
                made.Receive(new ScenePayload(SceneKind.Light, id, false, 1, StubLight()), 1, seq, [1, 2, 3]);
            return made;
        }
        var sum = With((one, 10), (two, 20)).Sum(50);
        Assertions.Check(sum is { Count: 2 } && sum == With((two, 20), (one, 10)).Sum(50) && sum != With((one, 10)).Sum(50) && sum != With((one, 10), (two, 21)).Sum(50),
            "the same objects at the same seqs give the same number in any order, one missing or older another");
        Assertions.Check(With((one, 10), (two, 20)).Sum(15) == null, "something newer than the controller had heard: nothing told");
        var applied = With((one, 10), (two, 20));
        applied.Tick(1);
        Assertions.Check(applied.Sum(50) == sum, "a value waiting counts as one applied");

        applied.Repair();
        Assertions.Check(applied.Sum(50) == null && applied.AwaitingSnapshot, "a snapshot owed: nothing told");
        var asked = new List<long>();
        for (var second = 0; second < 180; second++)
        {
            if (applied.Take(1).Any(due => due.Payload is SnapRequestPayload && due.To == 1))
                asked.Add(second);
            now += 1000;
        }
        Assertions.Check(asked.SequenceEqual([0L, 5, 15, 35, 75, 135]), $"asked at once, then at growing waits, a minute at most ({string.Join(", ", asked)})");
    }

    static void CheckQuietLobby()
    {
        var players = SceneLobby(3);
        players[0].Rig().AddLight();
        Tick(players, 120);
        Assertions.Check(players.All(player => player.Session.SceneInStep is null or true) && players.All(player => player.Session.Missed == 0) &&
                         players.All(player => players.All(other => other == player || player.Session.InStep(other.Session.You) == true)),
            "nothing lost: everyone finds the others' actors and the scene in step, nothing asked for");
        Assertions.Check(players[1].Session.SceneInStep == true, "the controller's word on the scene was heard");
        Tick(players, 1400);
        var before = players.Sum(player => player.Wire!.Data + player.Wire.Checks);
        Assertions.Check(players.Sum(player => player.Wire!.Checks) <= 20, $"the last checks said again and no more ({players.Sum(player => player.Wire!.Checks)})");
        Tick(players, 1200);
        Assertions.Check(players.Sum(player => player.Wire!.Data + player.Wire.Checks) == before, "two minutes with no change: nobody sends anything");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>The last change and the check after it both dropped by Bea, with nothing changing afterwards: the check said again finds it.</summary>
    static void LostCheckSaidAgain()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        Tick(players, 50);
        b.Wire!.Miss = _ => true;
        a.Rig().AddLight();
        Tick(players, 40);
        b.Wire.Miss = null;
        Assertions.Check(SceneText(a) != SceneText(b) && b.Session.SceneInStep == true, "Bea hears neither the light nor the check: she can't know");
        Tick(players, 120);
        Assertions.Check(SceneText(a) == SceneText(b) && b.Session.SceneInStep == true, "ten seconds later Ada says it again, and the light comes");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>Every member's connection lost in the same moment, a light changed meanwhile: back together, the same scene and told so.</summary>
    static void AllDroppedAtOnce()
    {
        Player? first = null;
        var relay = new LoopbackRelay(() => Epoch + (first?.Now ?? 0));
        var players = SceneLobby(3, relay);
        first = players[0];
        players[0].Rig().AddLight();
        Tick(players, 60);
        foreach (var player in players)
            DropWire(relay, player);
        players[1].Rig().AddLight();
        Tick(players, 300);
        Assertions.Check(players.All(player => player.Session.State == TogetherState.Joined && SceneText(player) == SceneText(first)) &&
                         players.Where(player => !player.Session.IsController).All(player => player.Session.SceneInStep == true),
            "all back, with both lights, and the controller's word on the scene heard");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>A pose holding a number JSON has no word for is left out alone: what is due with it goes.</summary>
    static void UnwritableChangeAlone()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        Tick(players, 50);
        var answered = -5L;
        a.Session.Send(new ModelPayload(a.Character, new ActorTransform(new Vector3(float.NaN, 0, 0), Quaternion.Identity, Vector3.One)), sent: seq => answered = seq);
        a.Rig().AddLight();
        Tick(players, 40);
        Assertions.Check(answered == 0 && a.Session.Problem?.Contains("can't be sent") == true && SceneText(a) == SceneText(b) && b.Session.InStep(a.Session.You) == true,
            "a value that can't be written is said and left out; the light with it arrives, and nobody asks for ever");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>Three members who all show each other's characters, at 202 and up by their place in <paramref name="players"/>.</summary>
    static void SeeEachOther(params Player[] players)
    {
        foreach (var player in players)
            for (var i = 0; i < players.Length; i++)
                if (players[i] != player)
                    player.Resolver.Map[(players[i].Me.Name, players[i].Me.World)] = Other + i;
    }

    /// <summary>The first bone of the owner's pose another member shows elsewhere, or null when the last pose applied there is the owner's now.</summary>
    static string? PoseDifference(Player owner, Player viewer, int shownAt)
    {
        var shown = viewer.Recorder.Poses.LastOrDefault(pose => pose.Index == shownAt).Pose;
        if (shown == null)
            return "nothing";
        var final = owner.Final(You);
        for (var bone = 0; bone < PoseFixture.Names.Length; bone++)
            if (!shown.Bones.TryGetValue(PoseFixture.Names[bone], out var here) || !PoseFixture.Near(here, final[bone]))
                return PoseFixture.Names[bone];
        return null;
    }

    static void Turn(Player player, float radians)
    {
        player.Frame();
        player.Gestures.Begin(Key(You));
        player.TurnHand(radians);
        player.Gestures.End();
        player.Frame();
    }

    static void MissedActorFramesSentAgain()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var look = LookWith(2, 900);
        var a = new Player(relay, "Ada", 1, statuses: true, look: () => look);
        var b = new Player(relay, "Bea", 2, statuses: true);
        var c = new Player(relay, "Cid", 3, statuses: true);
        SeeEachOther(a, b, c);
        // Bea and Cid show Ada at 202, where their status games have an actor.
        b.Resolver.Map[("Ada", 40)] = c.Resolver.Map[("Ada", 40)] = Other;
        var players = Lobby(relay, a, b, c);
        Tick(players, 50);
        CharaFile? shown = null;
        b.Session.LookReceived += (_, _, received) => shown = received;
        var id = a.Character;

        b.Recorder.Models.Clear();
        // Everything Ada changes now is lost on its way to Bea alone.
        b.Wire!.Miss = kind => kind is "pose" or "model" or "status" or "look";
        Turn(a, 0.7f);
        var moved = new ActorTransform(new Vector3(4, 0, 2), Quaternion.Identity, Vector3.One);
        a.Transforms.Set(You, Origin, moved);
        Assertions.Require(a.Statuses!.Add(YouOn(a), Sprint) == null, "Ada adds Sprint");
        look = LookWith(3, 901);
        Tick(players, 15);
        Assertions.Check(PoseDifference(a, b, Other) != null && b.Recorder.Models.Count == 0 && b.StatusGame!.On(Other).Length == 0 && shown == null &&
                         PoseDifference(a, c, Other) == null && c.StatusGame!.On(Other).SequenceEqual([Sprint]),
            "Ada's pose, transform, status and look never reach Bea; Cid has them");
        b.Wire.Miss = null;
        Tick(players, 40);
        Assertions.Check(PoseDifference(a, b, Other) == null && b.Recorder.Models.LastOrDefault() is var model && model.Index == Other && model.Value.IsApproximately(moved) &&
                         b.StatusGame!.On(Other).SequenceEqual([Sprint]) && shown?.Look.Gear[3].Id == 901,
            "Ada's next check tells Bea, who asks: all four come");
        Tick(players, 40);
        Assertions.Check(b.Session.InStep(a.Session.You) == true && c.Session.InStep(a.Session.You) == true && b.Session.Missed == 1 && c.Session.Missed == 0,
            $"asked once, in step again, Cid with them ({b.Session.Missed}, {c.Session.Missed})");

        // A removal lost: the empty list is asked for as well.
        b.Wire.Miss = kind => kind == "status";
        Assertions.Require(a.Statuses.Remove(YouOn(a), Sprint) == null, "Ada removes Sprint");
        Tick(players, 10);
        b.Wire.Miss = null;
        Tick(players, 60);
        Assertions.Check(b.StatusGame!.On(Other).Length == 0 && b.Session.InStep(a.Session.You) == true, "a status effect's removal lost: it goes too");

        // The request itself lost: asked again.
        b.Wire.Miss = kind => kind == "pose";
        Turn(a, -0.4f);
        Tick(players, 10);
        b.Wire.Miss = null;
        var lost = false;
        a.Wire!.Miss = kind => kind == "again" && !lost && (lost = true);
        Tick(players, 30);
        Assertions.Check(lost && b.Session.InStep(a.Session.You) == false && PoseDifference(a, b, Other) != null, "Bea's request lost: she says she is catching up");
        Tick(players, 70);
        Assertions.Check(PoseDifference(a, b, Other) == null && b.Session.InStep(a.Session.You) == true, "asked again a few seconds later: the pose comes");

        // A stop lost, with the pose after it: the clip goes and the pose lands.
        a.Game.Anim = _ => Walk;
        Tick(players, 10);
        Assertions.Require(b.AnimTarget.Clips.Count > 0, "Ada's clip plays on Bea's side");
        b.Wire.Miss = kind => kind is "anim" or "pose" or "offsets";
        a.Game.Anim = null;
        Tick(players, 10);
        b.Wire.Miss = null;
        Tick(players, 70);
        Assertions.Check(b.AnimTarget.Clips.Count == 0 && b.Session.InStep(a.Session.You) == true, "a clip's stop lost: it stops here too");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static readonly TogetherAnimation Walk = new(10, 0, 1, false, 1, 0, 0);

    static void RefusedFrameSentAgain()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        SeeEachOther(a, b);
        var players = Lobby(relay, a, b);
        Tick(players, 50);
        a.Wire!.Refuse = kind => kind == "pose";
        Turn(a, 0.9f);
        Tick(players, 10);
        a.Wire.Refuse = null;
        Assertions.Check(PoseDifference(a, b, Other) != null, "the relay refuses Ada's pose for now (rate-limited): nobody gets it");
        Tick(players, 50);
        Assertions.Check(PoseDifference(a, b, Other) == null && b.Session.InStep(a.Session.You) == true, "her check says what they should have: it is asked for and comes");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>The relay refuses Ada's new look: all seven others miss it and ask at once, and one answer serves them all.</summary>
    static void RefusedLookReachesAll()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var look = LookWith(2, 900);
        var a = new Player(relay, "Ada", 1, look: () => look);
        Player[] others = [.. new[] { "Bea", "Cid", "Dee", "Eve", "Fay", "Gus", "Hal" }.Select((name, i) => new Player(relay, name, i + 2))];
        Player[] players = [a, .. others];
        SeeEachOther(players);
        Lobby(relay, players);
        Tick(players, 60);
        var got = new HashSet<string>();
        foreach (var other in others)
            other.Session.LookReceived += (_, _, received) =>
            {
                if (received?.Look.Gear[3].Id == 901)
                    got.Add(other.Me.Name);
            };
        a.Wire!.Refuse = kind => kind == "look";
        look = LookWith(3, 901);
        Tick(players, 15);
        a.Wire.Refuse = null;
        Assertions.Require(got.Count == 0, "nobody has the look");
        var sent = a.Wire.Data;
        Tick(players, 50);
        Assertions.Check(got.Count == others.Length && a.Wire.Data - sent <= 4 && others.All(other => other.Session.InStep(a.Session.You) == true),
            $"every member has it a few seconds later, sent once for all ({got.Count}, {a.Wire.Data - sent} frames)");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>GPose ends with a clip playing, a status and a look on, and what says so is lost: the check ends all three.</summary>
    static void EndedActorKeepsNothing()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var look = LookWith(2, 900);
        var away = false;
        var a = new Player(relay, "Ada", 1, statuses: true, look: () => look, away: () => away);
        var b = new Player(relay, "Bea", 2, statuses: true);
        SeeEachOther(a, b);
        b.Resolver.Map[("Ada", 40)] = Other;
        var players = Lobby(relay, a, b);
        a.Game.Anim = _ => Walk;
        Assertions.Require(a.Statuses!.Add(YouOn(a), Sprint) == null, "Ada adds Sprint");
        Tick(players, 60);
        Assertions.Require(b.AnimTarget.Clips.Count > 0 && b.StatusGame!.On(Other).SequenceEqual([Sprint]), "Ada's clip and status show on Bea's side");
        var withdrawn = 0;
        b.Session.LookReceived += (_, _, received) => withdrawn += received == null ? 1 : 0;
        b.Wire!.Miss = kind => kind is "anim" or "status" or "look";
        a.Game.Anim = null;
        a.Session.ActorRemoved(You);
        a.Game.Owns.Clear();
        away = true;
        Tick(players, 12);
        b.Wire.Miss = null;
        Assertions.Check(b.AnimTarget.Clips.Count > 0 && b.StatusGame!.On(Other).Length == 1 && withdrawn == 0, "Ada leaves GPose, and Bea hears none of it");
        Tick(players, 60);
        Assertions.Check(b.AnimTarget.Clips.Count == 0 && b.StatusGame!.On(Other).Length == 0 && withdrawn == 1 && b.Session.Missed == 0,
            $"Ada's check: the clip, the status and the look end, nothing asked for ({b.AnimTarget.Clips.Count}, {b.StatusGame!.On(Other).Length}, {withdrawn}, {b.Session.Missed})");
        a.Game.Owns.Add(You);
        away = false;
        Tick(players, 80);
        Assertions.Check(b.Session.InStep(a.Session.You) == true && PoseDifference(a, b, Other) == null, "back in GPose: in step again");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>What the player's scene holds: each light by its sync id with its range, and the void state shown.</summary>
    static string SceneText(Player player) =>
        string.Join(";", player.Rig().Sync.Owners(SceneKind.Light).Keys.Order()
            .Select(id => player.Rig().Sync.LocalOf(id) is { } local ? $"{id:N}={player.Rig().Range(local)}" : $"{id:N}=?")) +
        $"|{player.Rig().Lights.Views.Count}|{player.Rig().States.Now["void"].ToJsonString()}";

    static void MissedSceneRepaired()
    {
        var players = SceneLobby(3);
        var (a, b, c) = (players[0], players[1], players[2]);
        var (kept, gone) = (a.Rig().AddLight(), a.Rig().AddLight());
        Tick(players, 50);
        b.Wire!.Miss = kind => kind is "light" or "state";
        a.Rig().SetRange(kept, 7);
        a.Rig().Lights.Delete(gone);
        a.Rig().AddLight();
        a.Rig().States.Now["void"] = SceneStates.Write(new VoidState(true));
        Tick(players, 15);
        Assertions.Check(SceneText(b) != SceneText(a) && SceneText(c) == SceneText(a), "Bea misses a change, a delete, a new light and void mode; Cid has them");
        b.Wire.Miss = null;
        Tick(players, 60);
        Assertions.Check(SceneText(b) == SceneText(a) && b.Session.SceneInStep == true && b.Session.Missed == 1 && b.Rig().Sync.Snapshots >= 1,
            $"the controller's check: a snapshot asked for, everything as Ada has it ({SceneText(b)} / {SceneText(a)})");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void ControllerMissedRepaired()
    {
        var players = SceneLobby(3);
        var (a, b, c) = (players[0], players[1], players[2]);
        var (changed, deleted) = (a.Rig().AddLight(), a.Rig().AddLight());
        Tick(players, 50);
        var (changedId, deletedId) = (a.Rig().Sync.IdOf(SceneKind.Light, changed)!.Value, a.Rig().Sync.IdOf(SceneKind.Light, deleted)!.Value);
        // What Bea does never reaches the controller, whose scene the others are measured by.
        a.Wire!.Miss = kind => kind == "light";
        b.Rig().SetRange(b.Rig().LightOf(changedId), 9);
        b.Rig().Lights.Delete(b.Rig().LightOf(deletedId));
        var made = b.Rig().AddLight();
        Tick(players, 15);
        var madeId = b.Rig().Sync.IdOf(SceneKind.Light, made)!.Value;
        Assertions.Check(SceneText(a) != SceneText(b) && SceneText(c) == SceneText(b), "Bea's change, delete and new light reach Cid, not Ada, the controller");
        a.Wire.Miss = null;
        Tick(players, 120);
        Assertions.Check(SceneText(a) == SceneText(b) && SceneText(c) == SceneText(b) && a.Rig().Range(a.Rig().LightOf(changedId)) == 9 &&
                         a.Rig().Sync.LocalOf(deletedId) == null && a.Rig().Sync.LocalOf(madeId) != null,
            "Bea sends again what the lobby lacks: nothing of hers is undone, everyone ends on it");
        Assertions.Check(b.Session.SceneInStep == true && c.Session.SceneInStep == true, "both in step");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void SenderGoneStillRepaired()
    {
        var players = SceneLobby(3);
        var (a, b, c) = (players[0], players[1], players[2]);
        Tick(players, 50);
        a.Wire!.Miss = kind => kind == "light";
        b.Rig().AddLight();
        Tick(players, 5);
        b.Session.Leave();
        Tick([a, c], 5);
        a.Wire.Miss = null;
        Assertions.Check(a.Rig().Lights.Views.Count == 0 && c.Rig().Lights.Views.Count == 1, "Bea's light reached Cid alone, and Bea is gone");
        Tick([a, c], 120);
        Assertions.Check(SceneText(a) == SceneText(c) && a.Rig().Lights.Views.Count == 1 && c.Session.SceneInStep == true, "her leaving has the controller say what it holds: Cid hands it on in her place");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>A light the controller never heard of, and its delete that Cid missed: Bea, who made and deleted it, has nothing to send again.</summary>
    static void SenderHasNothingToSend()
    {
        var players = SceneLobby(3);
        var (a, b, c) = (players[0], players[1], players[2]);
        Tick(players, 50);
        a.Wire!.Miss = kind => kind == "light";
        var light = b.Rig().AddLight();
        Tick(players, 5);
        c.Wire!.Miss = kind => kind == "light";
        b.Rig().Lights.Delete(light);
        Tick(players, 5);
        a.Wire.Miss = c.Wire.Miss = null;
        Assertions.Check(a.Rig().Lights.Views.Count == 0 && b.Rig().Lights.Views.Count == 0 && c.Rig().Lights.Views.Count == 1, "only Cid still shows it");
        Tick(players, 150);
        Assertions.Check(players.All(player => player.Rig().Lights.Views.Count == 0) && c.Session.SceneInStep == true, "it goes there too, and comes back nowhere");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>A delete the controller missed, while the relay refuses whatever Bea, who sent it, sends of lights: Cid hands it on.</summary>
    static void SenderCannotSend()
    {
        var players = SceneLobby(3);
        var (a, b, c) = (players[0], players[1], players[2]);
        var light = b.Rig().AddLight();
        Tick(players, 50);
        a.Wire!.Miss = kind => kind == "light";
        b.Rig().Lights.Delete(light);
        Tick(players, 5);
        a.Wire.Miss = null;
        b.Wire!.Refuse = kind => kind == "light";
        Assertions.Check(a.Rig().Lights.Views.Count == 1 && c.Rig().Lights.Views.Count == 0, "Ada still shows the light Bea deleted");
        Tick(players, 150);
        Assertions.Check(players.All(player => player.Rig().Lights.Views.Count == 0) && c.Session.SceneInStep == true, "Cid, who heard the delete, hands it on");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>A state sent by a controller while the role moves away is refused by everyone, though its relay seq is the highest: the new controller's word stands.</summary>
    static void CrossedStateRepaired()
    {
        var players = SceneLobby(2);
        var (a, b) = (players[0], players[1]);
        Tick(players, 50);
        a.Session.GiveControl(b.Session.You);
        // Ada has given it but hasn't heard the role move: her change goes out as the controller's.
        a.Wire!.Paused = true;
        a.Rig().States.Now["void"] = SceneStates.Write(new VoidState(true));
        Tick(players, 3);
        a.Wire.Paused = false;
        Tick(players, 3);
        Assertions.Require(b.Session.IsController, "Bea has control");
        Assertions.Check(b.Session.Dropped(DropReason.ControllerOnly) > 0 && a.Rig().Sync.Latest("void")!.ToJsonString() != b.Rig().Sync.Latest("void")!.ToJsonString(),
            $"Ada's void mode crossed the move: Bea refused it, Ada took it for the lobby's ({b.Session.Dropped(DropReason.ControllerOnly)})");
        Tick(players, 100);
        Assertions.Check(SceneText(a) == SceneText(b) && a.Session.SceneInStep == true && a.Rig().Sync.Latest("void")!.ToJsonString() == b.Rig().Sync.Latest("void")!.ToJsonString(),
            "Bea's check: Ada takes the lobby's state again, though hers has the higher seq");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>The one who holds what the lobby lacks is out of GPose: it goes from the record kept, a value never made there too.</summary>
    static void OwedOutOfGPose()
    {
        var players = SceneLobby(3);
        var (a, b, c) = (players[0], players[1], players[2]);
        Tick(players, 50);
        a.Wire!.Miss = kind => kind == "light";
        c.Rig().EndGPose();
        b.Rig().AddLight();
        Tick(players, 5);
        a.Wire.Miss = null;
        b.Rig().EndGPose();
        Tick(players, 60);
        Assertions.Check(a.Rig().Lights.Views.Count == 1, "Ada missed Bea's light, Bea left GPose: it comes from there");
        a.Wire.Miss = kind => kind == "light";
        b.Rig().StartGPose();
        Tick(players, 10);
        b.Rig().AddLight();
        Tick(players, 5);
        b.Session.Leave();
        a.Wire.Miss = null;
        Tick([a, c], 100);
        Assertions.Check(a.Rig().Lights.Views.Count == 2 && c.Rig().Lights.Views.Count == 0, "Bea gone, Cid out of GPose with her second light still waiting to be made: Cid hands it on");
        c.Rig().StartGPose();
        Tick([a, c], 20);
        Assertions.Check(SceneText(a) == SceneText(c) && c.Session.SceneInStep == true, "and shows the same once back");
        Tick([a, c], 1400);
        var sent = a.Wire.Data + a.Wire.Checks + c.Wire!.Data + c.Wire.Checks;
        Tick([a, c], 600);
        Assertions.Check(a.Wire.Data + a.Wire.Checks + c.Wire.Data + c.Wire.Checks == sent, "then nothing more is sent");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>Changes made on a connection already dead, GPose left and entered around its loss: a new light, another's range and a delete.</summary>
    static void OwedOverDropAndGPose()
    {
        foreach (var gpose in new[] { false, true })
        {
            var relay = new LoopbackRelay(() => Epoch);
            var players = SceneLobby(2, relay);
            var (a, b) = (players[0], players[1]);
            var (changed, deleted) = (b.Rig().AddLight(), b.Rig().AddLight());
            Tick(players, 60);
            b.Wire!.LoseNext = 1000;
            b.Rig().AddLight();
            b.Rig().SetRange(changed, 77);
            b.Rig().Lights.Delete(deleted);
            Tick(players, 5);
            if (gpose)
                b.Rig().EndGPose();
            Tick(players, 5);
            DropWire(relay, b);
            Tick(players, 60);
            if (gpose)
                b.Rig().StartGPose();
            Tick(players, 100);
            Assertions.Check(SceneText(a) == SceneText(b) && a.Rig().Lights.Views.Count == 2 && a.Rig().Lights.Views.Any(view => a.Rig().Range(view.Id) == 77) &&
                             b.Session.SceneInStep == true, $"back{(gpose ? ", GPose left and entered meanwhile" : "")}: all three reach Ada ({SceneText(a)} / {SceneText(b)})");
            foreach (var player in players)
                player.Session.Dispose();
        }
    }

    /// <summary>The controller switches void mode on over a connection already dead, and comes back without the role: the lobby's stands.</summary>
    static void OwedStateOverDrop()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var players = SceneLobby(2, relay);
        var (a, b) = (players[0], players[1]);
        Tick(players, 60);
        a.Wire!.LoseNext = 1000;
        a.Rig().States.Now["void"] = SceneStates.Write(new VoidState(true));
        Tick(players, 5);
        DropWire(relay, a);
        Tick(players, 100);
        Assertions.Require(a.Session.State == TogetherState.Joined && b.Session.IsController, "Ada is back, Bea has the role");
        Assertions.Check(SceneText(a) == SceneText(b) && a.Session.SceneInStep == true, $"void mode as Bea has it, on both sides ({SceneText(a)} / {SceneText(b)})");

        // The relay refuses her state and the role moves before she sends it again.
        a.Session.RequestControl();
        Tick(players, 5);
        Assertions.Require(a.Session.IsController, "Ada has the role again");
        a.Wire!.Refuse = kind => kind == "state";
        a.Rig().States.Now["void"] = SceneStates.Write(new VoidState(true));
        Tick(players, 3);
        b.Session.RequestControl();
        Tick(players, 5);
        a.Wire.Refuse = null;
        Assertions.Require(b.Session.IsController, "and Bea after her");
        Tick(players, 60);
        Assertions.Check(SceneText(a) == SceneText(b) && a.Session.SceneInStep == true, $"a refused state, the role gone: the lobby's again ({SceneText(a)} / {SceneText(b)})");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>A difference nothing can mend (the snapshots never come): asked about less and less, never on and on.</summary>
    static void LastingDifferenceQuiet()
    {
        var players = SceneLobby(3);
        var (a, b) = (players[0], players[1]);
        Tick(players, 50);
        b.Wire!.Miss = kind => kind is "light" or "state";
        a.Rig().AddLight();
        Tick(players, 15);
        b.Wire.Miss = kind => kind == "snap";
        Tick(players, 6000);
        int Sent() => players.Sum(player => player.Wire!.Data + player.Wire.Checks);
        var (before, checks) = (Sent(), players.Sum(player => player.Wire!.Checks));
        Tick(players, 6000);
        Assertions.Check(b.Session.SceneInStep == false && Sent() - before <= 24 && players.Sum(player => player.Wire!.Checks) == checks,
            $"ten more minutes with nobody touching anything: {Sent() - before} frames, no checks, Bea told she is catching up");
        b.Wire.Miss = null;
        Tick(players, 700);
        Assertions.Check(SceneText(a) == SceneText(b) && b.Session.SceneInStep == true, "the line good again: it comes by itself");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void RefusedPoseLandsLate()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        SeeEachOther(a, b);
        var players = Lobby(relay, a, b);
        b.Recorder.Models.Clear();
        b.Recorder.Result = ApplyResult.Failed;
        Turn(a, 0.6f);
        a.Transforms.Set(You, Origin, new ActorTransform(new Vector3(1, 0, 0), Quaternion.Identity, Vector3.One));
        Tick(players, 100);
        Assertions.Check(b.Apply.Failed == 2 && b.Apply.Refused == 2 && b.Apply.Pending == 2 && b.Apply.Problem != null && b.Logs.Count == 2,
            $"Ada's pose and transform refused for 10 s: both kept, each said once ({b.Apply.Failed}, {b.Logs.Count})");
        b.Recorder.Result = ApplyResult.Applied;
        Tick(players, 100);
        Assertions.Check(PoseDifference(a, b, Other) == null && b.Recorder.Models.Count == 1 && b.Apply is { Pending: 0, Refused: 0, Problem: null }, "taken again: they land, the problem goes");
        long[] waits = [.. Enumerable.Range(0, 12).Select(RemoteApply.RetryWait)];
        Assertions.Check(waits.SequenceEqual([1000L, 1000, 1000, 1000, 2000, 4000, 8000, 16_000, 30_000, 30_000, 30_000, 30_000]), $"the waits grow to 30 s ({string.Join(", ", waits)})");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void HandChangePutBack()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        SeeEachOther(a, b);
        var players = Lobby(relay, a, b);
        Turn(a, 0.6f);
        a.Transforms.Set(You, Origin, new ActorTransform(new Vector3(1, 0, 0), Quaternion.Identity, Vector3.One));
        Tick(players, 40);
        var (poses, models) = (b.Recorder.Poses.Count, b.Recorder.Models.Count);
        var sent = b.Wire!.Data;
        for (var i = 0; i < 5; i++)
        {
            b.Frame();
            b.Gestures.Begin(Key(Other));
            b.TurnHand(0.1f);
            b.Gestures.End();
            Tick(players, 1);
        }
        Assertions.Check(b.Recorder.Poses.Count == poses + 1 && PoseDifference(a, b, Other) == null, "Ada's actor turned by hand on Bea's side: Ada's pose goes on again, once a second at most");
        Tick(players, 15);
        Assertions.Check(b.Recorder.Poses.Count == poses + 2, "the changes since put back after that second");
        b.Transforms.Set(Other, Origin, new ActorTransform(new Vector3(5, 5, 5), Quaternion.Identity, Vector3.One));
        Tick(players, 15);
        Assertions.Check(b.Recorder.Models.Count > models && b.Recorder.Models[^1].Value.Position == new Vector3(1, 0, 0) && b.Wire.Data == sent, "moved by hand: put back too, nothing sent");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void LateActorSentWhole()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        SeeEachOther(a, b);
        a.Game.Owns.Clear();
        var players = Lobby(relay, a, b);
        Tick(players, 30);
        Assertions.Check(b.Recorder.Poses.Count == 0 && b.Recorder.Models.Count == 0, "Ada out of GPose: nothing of hers");
        var rail = Origin with { Position = Origin.Position + Vector3.UnitY };
        a.Game.Place = rail;
        a.Game.Owns.Add(You);
        Tick(players, 3);
        Assertions.Check(PoseDifference(a, b, Other) == null && b.Recorder.Models is [(Other, var first)] && first == rail,
            "Ada enters GPose on the rail: her whole pose and height go without any edits");
        // Bea stays in GPose while Ada jumps down and enters again. The draw object isn't readable immediately.
        a.Session.ActorRemoved(You);
        a.Game.Owns.Clear();
        Tick(players, 3);
        a.Bases[You] = PoseFixture.Model(PoseFixture.Locals(77));
        a.Game.Place = null;
        a.Game.Owns.Add(You);
        Tick(players, 4);
        a.Game.Place = Origin;
        Tick(players, 2);
        Assertions.Check(PoseDifference(a, b, Other) == null && b.Recorder.Models.Count == 2 && b.Recorder.Models[^1] == (Other, Origin),
            "Ada's new pose and ground height replace the rail without a gizmo edit");
        b.Session.ActorRemoved(Other);
        Tick(players, 2);
        Assertions.Check(b.Recorder.Models.Count == 3 && b.Recorder.Models[^1] == (Other, Origin) && b.Recorder.Poses.Count == 3,
            "a stand-in remade at the same index between ticks gets both again");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void StillActorDrift()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        SeeEachOther(a, b);
        var players = Lobby(relay, a, b);
        Tick(players, 40);
        var sent = a.Wire!.Data;
        a.Bases[You] = PoseFixture.Model(PoseFixture.Locals(55));
        Tick(players, 40);
        Assertions.Check(a.Wire.Data == sent && PoseDifference(a, b, Other) != null, "an actor that moves by itself isn't followed (its motion runs)");
        b.Recorder.Models.Clear();
        a.Game.MotionFrozen.Add(You);
        Tick(players, 30);
        Assertions.Check(a.Wire.Data == sent + 2 && PoseDifference(a, b, Other) == null && b.Recorder.Models is [(Other, var at)] && at == Origin,
            "a freeze sends the actual pose and world transform once, even without a model override");
        sent = a.Wire.Data;
        // Something that never holds still under the freeze.
        for (var i = 0; i < 40; i++)
        {
            a.Bases[You] = PoseFixture.Model(PoseFixture.Locals(200 + i));
            Tick(players, 1);
        }
        Assertions.Check(a.Wire.Data == sent, "while it still moves nothing goes");
        Tick(players, 30);
        Assertions.Check(a.Wire.Data == sent + 1 && PoseDifference(a, b, Other) == null, "settled: once more");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>A frozen actor something keeps turning, stopping for a moment each time (a gaze after the camera): sent now and then, not at every stop.</summary>
    static void RestlessActorBounded()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        SeeEachOther(a, b);
        var players = Lobby(relay, a, b);
        a.Game.MotionFrozen.Add(You);
        Tick(players, 60);
        var sent = a.Wire!.Data;
        for (var stop = 0; stop < 60; stop++)
        {
            a.Bases[You] = PoseFixture.Model(PoseFixture.Locals(300 + stop));
            Tick(players, 25);
        }
        Assertions.Check(a.Wire.Data - sent is >= 8 and <= 20, $"60 stops in two and a half minutes: {a.Wire.Data - sent} poses sent");
        Tick(players, 120);
        Assertions.Check(PoseDifference(a, b, Other) == null, "at rest: Bea has the last one within ten seconds");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>The first thing two of the players (<see cref="SeeEachOther"/>) show differently, in words; null when all show the same.</summary>
    static string? Apart(Player[] players)
    {
        foreach (var viewer in players)
        {
            if (viewer.Session.State != TogetherState.Joined)
                return $"{viewer.Me.Name} isn't back";
            if (SceneText(viewer) != SceneText(players[0]))
                return $"{viewer.Me.Name}'s scene {SceneText(viewer)} isn't {SceneText(players[0])}";
            for (var i = 0; i < players.Length; i++)
            {
                var owner = players[i];
                if (owner == viewer)
                    continue;
                if (PoseDifference(owner, viewer, Other + i) is { } bone)
                    return $"{viewer.Me.Name} shows {owner.Me.Name}'s {bone} elsewhere";
                if (owner.Transforms.Get(You)?.Value is { } stands && !(viewer.Recorder.Models.LastOrDefault(model => model.Index == Other + i).Value is { } at && at.IsApproximately(stands)))
                    return $"{viewer.Me.Name} shows {owner.Me.Name} standing elsewhere";
            }
        }
        return null;
    }

    /// <summary>
    /// Four members posing, moving, lighting and switching the scene at random for 40 s while one frame in five goes missing on its way to each of
    /// them, one in ten is refused by the relay, applies fail for a while, the role moves, connections drop and GPose is left and entered; then the
    /// line is good again, and everyone has to end on the same, with nothing sent any more.
    /// </summary>
    static void EveryoneConverges()
    {
        var worst = 0;
        for (var seed = 1; seed <= 24; seed++)
        {
            var random = new Random(seed);
            // Its time runs, as the real one's: a lobby everyone dropped from at once goes on above the seqs they hold.
            Player? first = null;
            var relay = new LoopbackRelay(() => Epoch + (first?.Now ?? 0));
            var names = new[] { "Ada", "Bea", "Cid", "Dee" };
            Player[] players = [.. names.Select((name, i) => new Player(relay, name, i + 1, scene: true))];
            first = players[0];
            SeeEachOther(players);
            Lobby(relay, players);
            Tick(players, 30);
            void Lossy(Player player, bool on)
            {
                if (player.Wire is not { } wire)
                    return;
                // The checks and what is asked for over them go missing too; a hello, said once, is held to arrive.
                wire.Miss = on ? kind => kind != "hello" && random.Next(5) == 0 : null;
                wire.Refuse = on ? kind => kind != "hello" && random.Next(10) == 0 : null;
            }
            for (var round = 0; round < 400; round++)
            {
                var player = players[random.Next(players.Length)];
                if (player.Session.State != TogetherState.Joined)
                {
                    Tick(players, 1);
                    continue;
                }
                Lossy(player, true);
                var rig = player.Rig();
                var lights = rig.Lights.Views.Select(view => view.Id).ToArray();
                switch (random.Next(13))
                {
                    case 0 or 1 or 2:
                        Turn(player, (float)random.NextDouble());
                        break;
                    case 3:
                        player.Transforms.Set(You, Origin, new ActorTransform(new Vector3(random.Next(50), 0, 0), Quaternion.Identity, Vector3.One));
                        break;
                    case 4 or 5 when lights.Length < 8 && rig.InGPose:
                        rig.AddLight();
                        break;
                    case 6 or 7 when lights.Length > 0:
                        rig.SetRange(lights[random.Next(lights.Length)], random.Next(1, 100));
                        break;
                    case 8 when lights.Length > 0:
                        rig.Lights.Delete(lights[random.Next(lights.Length)]);
                        break;
                    case 9 when player.Session.IsController && rig.InGPose:
                        rig.States.Now["void"] = SceneStates.Write(new VoidState(random.Next(2) == 0));
                        break;
                    case 10:
                        player.Recorder.Result = random.Next(2) == 0 ? ApplyResult.Failed : ApplyResult.Applied;
                        player.Session.RequestControl();
                        break;
                    case 11 when random.Next(4) == 0:
                        DropWire(relay, player);
                        break;
                    case 12 when random.Next(2) == 0:
                        if (rig.InGPose)
                            rig.EndGPose();
                        else
                            rig.StartGPose();
                        break;
                }
                Tick(players, 1);
            }
            foreach (var player in players)
            {
                Lossy(player, false);
                player.Recorder.Result = ApplyResult.Applied;
                if (!player.Rig().InGPose)
                    player.Rig().StartGPose();
            }

            var seconds = 0;
            while (Apart(players) != null && seconds < 180)
            {
                Tick(players, 10);
                seconds++;
            }
            worst = Math.Max(worst, seconds);
            Assertions.Check(Apart(players) == null, $"seed {seed}: everyone ends on the same poses, places, lights and void mode ({Apart(players) ?? $"after {seconds} s"})");
            Tick(players, 1500);
            var sent = players.Sum(player => player.Wire!.Data + player.Wire.Checks);
            Tick(players, 600);
            Assertions.Check(players.Sum(player => player.Wire!.Data + player.Wire.Checks) == sent, $"seed {seed}: and then nobody sends anything");
            Assertions.Check(Apart(players) == null && players.All(player => player.Session.SceneInStep != false && players.All(other => other == player || player.Session.InStep(other.Session.You) != false)),
                $"seed {seed}: and stays there, everyone told they are in step ({Apart(players)})");
            foreach (var player in players)
                player.Session.Dispose();
        }
        Assertions.Check(worst <= 120, $"the slowest of them took {worst} s after the line was good again");
    }
}
