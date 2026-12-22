using System.Numerics;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together's G5a (gpose-together-map section 3.13) over the loopback relay: a dropped connection made again, keeping the members' spawns
/// and the stand-ins as they are; given up after 5 minutes; the codes that end a session instead; a leave forgetting the code; a newer member with
/// the same character superseding the older one, the stand-in carried over; a stand-in held 30 s for its member's return; the soft locks' beat
/// and expiry; and a reload's spawns swept from the lobby.
/// </summary>
internal static partial class TogetherScenarios
{
    static void RunReconnect()
    {
        Scenarios.Run(ReconnectKeepsSpawnsAndStandIns);
        Scenarios.Run(ReconnectOldMemberLingers);
        Scenarios.Run(ReconnectGhostLobby);
        Scenarios.Run(ReconnectGivesUp);
        Scenarios.Run(ReconnectTerminalCodes);
        Scenarios.Run(ReconnectLeaveForgetsCode);
        Scenarios.Run(OtherCharacterLeaves);
        Scenarios.Run(SupersedeCarriesStandIn);
        Scenarios.Run(LeftAndBackCarriesStandIn);
        Scenarios.Run(LockBeatAndExpiry);
        Scenarios.Run(ReloadSweepsOwnSpawns);
        Scenarios.Run(ReconnectControllerCatchesUp);
        Scenarios.Run(ReconnectTwiceSupersedesBoth);
        Scenarios.Run(ReconnectKeepsGestureLock);
        Scenarios.Run(ReconnectIdsReused);
    }

    /// <summary>
    /// A relay reset (a deploy closes every socket): the lobby empties and its member ids start over, so Bea, back first, gets Ada's old id and
    /// Ada gets Bea's. Ada's welcome takes Bea for her own past connection by the id alone; Bea's hello names another character, so she is a
    /// member again, her poses land and her snapshot is asked for.
    /// </summary>
    static void ReconnectIdsReused()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        a.Sees(b);
        var players = Lobby(relay, a, b);
        var (aWas, bWas) = (a.Session.You, b.Session.You);
        DropWire(relay, a);
        DropWire(relay, b);
        Tick([b], 15);
        Assertions.Require(b.Session.State == TogetherState.Joined && b.Session.You == aWas && b.Session.IsController, "Bea back first, with Ada's old id, the controller");
        Tick(players, 15);
        Assertions.Check(a.Session.State == TogetherState.Joined && a.Session.You == bWas && a.Session.Member(b.Session.You) is { Hello.Name: "Bea" } &&
                         b.Session.Member(a.Session.You) is { Hello.Name: "Ada" } && a.Session.Controller == b.Session.You,
            $"Ada back with Bea's old id: Bea, on Ada's old id, is a member on Ada's side ({a.Session.Members.Count} members)");
        Assertions.Check(a.Rig().Sync.Snapshots >= 1 && !a.Rig().Sync.AwaitingSnapshot, $"the role isn't taken for Ada's own: Bea's snapshot asked and come ({a.Rig().Sync.Snapshots})");
        var landed = a.Recorder.Poses.Count;
        b.Frame();
        b.Gestures.Begin(Key(You));
        b.TurnHand(0.4f);
        b.Gestures.End();
        Tick(players, 3);
        Assertions.Check(a.Recorder.Poses.Count > landed, "Bea's poses land on Ada's side");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static readonly StandInActor AdaSource = new(14, 0x700);

    /// <summary>The player's connection drops as the relay drops it: closed with <paramref name="code"/>, or (null) without a word; with <paramref name="linger"/> still listed.</summary>
    static void DropWire(LoopbackRelay relay, Player player, int? code = LoopbackRelay.TimedOut, bool linger = false) =>
        relay.Drop(player.Wire!.Inner, code is { } close ? LoopbackRelay.CloseReason(close) : null, linger);

    /// <summary>Bea with a scene, spawns made on a fake game and stand-ins on another, Ada's character in view for hers.</summary>
    static (Player Player, ActorWorld Actors, StandInWorld StandIns) Watcher(Func<string, ITransport> connect, string name, int seed)
    {
        var actors = new ActorWorld();
        var standIns = new StandInWorld { InGPose = true, AutoReady = true };
        standIns.Sources[("Ada", 40)] = AdaSource;
        return (new Player(connect, name, seed, scene: true, standIns: standIns, actors: actors), actors, standIns);
    }

    static void ReconnectKeepsSpawnsAndStandIns()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld, standIns) = Watcher(relay.Connect, "Bea", 2);
        var players = Lobby(relay, a, b);
        var id = ReadySpawn(a, aWorld, players);
        var clone = bWorld.Single;
        Assertions.Require(b.Ids.Resolve(id) == clone.ObjectIndex && b.StandIns!.Resolve("Ada", 40) == Other && standIns.Clones == 1,
            "Bea has Ada's spawn and her stand-in");
        var (code, was, poses) = (b.Session.Code, b.Session.You, PosesAt(b, clone.ObjectIndex));
        DropWire(relay, b);
        Tick([b], 1);
        Assertions.Check(b.Session.State == TogetherState.Reconnecting && b.Session.InLobby && b.Session.Code == code && b.Session.Tries == 0 &&
                         b.Session.StateText == "reconnecting (try 1, next in 1s)" && b.Session.Lost is { } lost && lost.Contains("heard nothing"),
            $"the relay closes Bea's connection (4004): reconnecting, the code kept ({b.Session.StateText}; {b.Session.Lost})");
        Assertions.Check(bWorld.Live.SequenceEqual([clone]) && b.Actors!.Count == 1 && b.Rig().Sync.HeldActors == 1 && standIns.Live.Count == 1 &&
                         standIns.Hidden.Contains(AdaSource) && b.StandIns!.Statuses.Count == 1,
            "meanwhile Ada's spawn and her stand-in are held as they are");
        Tick(players, 4);
        Assertions.Check(a.Session.Members.Count == 1 && b.Session.State == TogetherState.Reconnecting, "Ada hears Bea left; no try before its second");
        Tick(players, 30);
        Assertions.Check(b.Session.State == TogetherState.Joined && b.Session.You != was && b.Session.Code == code && b.Session.Note == "Back in the lobby after 1 try." &&
                         b.Session.Tries == 0 && b.Session.Lost == null && a.Session.Members.Count == 2,
            $"the first try a second on: back in the lobby as member {b.Session.You} (was {was}); {b.Session.Note}");
        Assertions.Check(bWorld.Clones == 1 && bWorld.Live.SequenceEqual([clone]) && b.Ids.Resolve(id) == clone.ObjectIndex && b.Rig().Sync.HeldActors == 0 &&
                         standIns.Clones == 1 && standIns.Deleted.Count == 0 && b.StandIns!.Resolve("Ada", 40) == Other,
            "Ada's spawn confirmed by the snapshot, the stand-in kept: nothing made again");
        TurnSpawn(a, Spawn, 1.1f);
        Tick(players, 3);
        Assertions.Check(PosesAt(b, clone.ObjectIndex) > poses && b.Ids.Owner(id) == a.Session.You, "Ada's poses land on it again");

        // Dropped again; while Bea is away Ada deletes her spawn: the snapshot's tombstone deletes it once she is back.
        DropWire(relay, b);
        Tick([b], 1);
        Assertions.Check(b.Session.State == TogetherState.Reconnecting && b.Session.Note == null,
            $"dropped again: the last \"Back in the lobby\" note goes ({b.Session.Note})");
        aWorld.Own.Remove(Spawn);
        Tick([a], 3);
        Tick(players, 25);
        Assertions.Check(b.Session.State == TogetherState.Joined && bWorld.Live.Count == 0 && bWorld.Deleted.Contains(clone) && b.Actors!.Count == 0 &&
                         b.Rig().Sync.HeldActors == 0,
            "back: the spawn Ada deleted meanwhile goes by the snapshot");

        // Another spawn; Bea drops and everyone else leaves meanwhile: back alone (the relay forgot the lobby), her own table is the lobby's, so
        // the spawn of Ada's she holds is confirmed at once and stays (as the controller's adopted objects do).
        Spawned(a, aWorld, Spawn + 1, ActorRecord("Pod"));
        Tick(players, 8);
        Assertions.Require(bWorld.Live.Count == 1 && b.Actors!.Count == 1, "Ada's second spawn made on Bea's side");
        var pod = bWorld.Single;
        DropWire(relay, b);
        Tick([b], 1);
        a.Session.Leave();
        Tick([b], 25);
        Assertions.Check(b.Session is { State: TogetherState.Joined, IsController: true } && b.Session.Members.Count == 1 && bWorld.Live.SequenceEqual([pod]) &&
                         b.Rig().Sync.HeldActors == 0,
            $"back alone, the controller: Ada's spawn confirmed by her own table ({b.Session.State} controller {b.Session.IsController} members {b.Session.Members.Count} live {bWorld.Live.Count} held {b.Rig().Sync.HeldActors})");
        b.Now += SceneSync.SnapshotLimit + SceneSync.ConfirmGrace;
        Tick([b], 3);
        Assertions.Check(bWorld.Live.SequenceEqual([pod]) && b.Actors!.Count == 1 && b.Rig().Sync.Count(SceneKind.Actor) == 1,
            "40 s on: still there, never timed out");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>
    /// The relay still lists the dropped connection (half-open): back, it is superseded on every side. Not the controller: the live controller's
    /// snapshot confirms the held spawn. The controller: the role stays on the dead member, so the held spawn waits untimed, and once the relay
    /// lets the dead member go (its liveness check, here by hand) the new controller is asked for the snapshot.
    /// </summary>
    static void ReconnectOldMemberLingers()
    {
        foreach (var dropsController in new[] { false, true })
        {
            var relay = new LoopbackRelay(() => Epoch);
            var (a, aWorld) = WithActors(relay, "Ada", 1);
            var (b, bWorld, _) = Watcher(relay.Connect, "Bea", 2);
            var players = dropsController ? Lobby(relay, b, a) : Lobby(relay, a, b);
            var id = ReadySpawn(a, aWorld, players);
            var clone = bWorld.Single;
            var label = dropsController ? "the controller" : "not the controller";
            Assertions.Require(b.Session.IsController == dropsController && b.Ids.Resolve(id) == clone.ObjectIndex, $"{label}: Bea has Ada's spawn");
            var (old, oldWire) = (b.Session.You, b.Wire!.Inner);
            DropWire(relay, b, linger: true);
            Tick(players, 25);
            Assertions.Check(b.Session.State == TogetherState.Joined && b.Session.You != old && b.Session.Member(old) == null && a.Session.Member(old) == null &&
                             a.Session.Member(b.Session.You) is { Conflict: false } && a.Session.Problem == null,
                $"{label}: back as a new member; the old one, still listed by the relay, superseded on both sides");
            b.Now += SceneSync.SnapshotLimit + SceneSync.ConfirmGrace;
            Tick(players, 5);
            Assertions.Check(bWorld.Clones == 1 && bWorld.Live.SequenceEqual([clone]) && b.Ids.Resolve(id) == clone.ObjectIndex &&
                             b.Rig().Sync.HeldActors == (dropsController ? 1 : 0) && b.Session.Controller == (dropsController ? old : a.Session.You),
                $"{label}: 40 s on, Ada's spawn still there ({(dropsController ? "held: the role is still on the dead member, no snapshot owed by it" : "confirmed by Ada's snapshot")})");
            if (dropsController)
            {
                // The relay's liveness check lets the dead member go: the role moves to Ada, who is asked for the snapshot.
                relay.Drop(oldWire, null, false);
                Tick(players, 10);
                b.Now += SceneSync.ConfirmGrace;
                Tick(players, 3);
                Assertions.Check(a.Session.IsController && b.Rig().Sync.HeldActors == 0 && bWorld.Clones == 1 && bWorld.Live.SequenceEqual([clone]) && b.Rig().Sync.SnapshotRequests >= 1,
                    $"{label}: the role moves to Ada; asked, her snapshot confirms the spawn, nothing made again (requests {b.Rig().Sync.SnapshotRequests})");
            }
            TurnSpawn(a, Spawn, 0.7f);
            var poses = PosesAt(b, clone.ObjectIndex);
            Tick(players, 3);
            Assertions.Check(PosesAt(b, clone.ObjectIndex) > poses, $"{label}: Ada's poses land on it");
            a.Session.Dispose();
            b.Session.Dispose();
        }
    }

    /// <summary>
    /// A ghost lobby (dev and Bridge): your own connection drops; the role goes to the ghost, which hands it back once you are in again and says
    /// its spawn again; its stand-in, its spawn and its lock all as before.
    /// </summary>
    static void ReconnectGhostLobby()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld, standIns) = Watcher(relay.Connect, "Ada", 1);
        standIns.Sources[("Gus Ghost", 40)] = BeaSource;
        a.Session.Create(a.Me);
        Tick([a], 1);
        using var ghost = new TogetherGhost(relay.Connect(a.Session.LobbyId!), LobbyCode.Parse(a.Session.Code)!, new HelloPayload(a.Me.Plugin, "Gus Ghost", 40), () => a.Now);
        void Run(int rounds)
        {
            for (var i = 0; i < rounds; i++)
            {
                Tick([a], 1);
                ghost.Pump();
            }
        }
        Run(4);
        var spawn = ghost.Actor(ActorRecord("Gus's pal"));
        ghost.Lock("env", true);
        Run(10);
        Assertions.Require(a.StandIns!.Resolve("Gus Ghost", 40) == Other && aWorld.Live.Count == 1 && a.Ids.Resolve(spawn) == aWorld.Single.ObjectIndex &&
                           a.Session.LockOwner("env") == ghost.Member && a.Session.IsController,
            "the ghost's stand-in, spawn and lock here; you hold the role");
        var (clones, standInClones, made) = (aWorld.Clones, standIns.Clones, aWorld.Single);
        DropWire(relay, a);
        Run(30);
        Assertions.Check(a.Session.State == TogetherState.Joined && a.Session.IsController && a.Session.LockOwner("env") == ghost.Member,
            "back: the ghost handed the role back, its lock beat again");
        a.Now += SceneSync.ConfirmGrace;
        Run(5);
        Assertions.Check(aWorld.Clones == clones && aWorld.Live.SequenceEqual([made]) && a.Rig().Sync.HeldActors == 0 && standIns.Clones == standInClones &&
                         a.StandIns.Resolve("Gus Ghost", 40) == Other,
            $"its spawn confirmed by the records it said again, its stand-in kept: nothing made again (clones {aWorld.Clones}/{clones}, held {a.Rig().Sync.HeldActors})");
        a.Session.Dispose();
    }

    static void ReconnectGivesUp()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var down = false;
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld, standIns) = Watcher(lobby => down ? new ClosedTransport("The relay couldn't be reached: no route to it.") : relay.Connect(lobby), "Bea", 2);
        var players = Lobby(relay, a, b);
        ReadySpawn(a, aWorld, players);
        // The relay can't be reached any more: the connection is lost, and every try fails as it connects.
        down = true;
        relay.Drop(b.Wire!.Inner, "The relay couldn't be reached: the connection was lost.", false);
        var tries = new List<long>();
        var start = b.Now;
        do
        {
            var before = b.Session.Tries;
            Tick([b], 1);
            if (b.Session.Tries > before)
                tries.Add(b.Now - start);
            if (b.Now - start == 60_000)
                Assertions.Check(b.Session.State == TogetherState.Reconnecting && bWorld.Live.Count == 1 && standIns.Live.Count == 1 && b.Session.StateText.StartsWith("reconnecting (try ", StringComparison.Ordinal),
                    $"a minute on: still reconnecting ({b.Session.StateText}), the spawn and stand-in held");
        } while (b.Session.State == TogetherState.Reconnecting && b.Now - start < TogetherSession.ReconnectFor + 5000);
        var gaps = tries.Zip(tries.Skip(1), (first, next) => next - first).ToArray();
        Assertions.Check(tries.Count > 6 && tries[0] == 1100 && gaps.Take(5).SequenceEqual(TogetherSession.RetryDelays.Skip(1).Select(delay => delay + 100)) &&
                         gaps.Skip(5).All(gap => gap == 30_100),
            $"tries after 1 s, then 2, 4, 8, 15 and 30 s, then every 30 s (each failure heard a tick on): at {string.Join(", ", tries)}");
        Assertions.Check(b.Session.State == TogetherState.Closed && b.Session.Problem is { } problem && problem.Contains("within 5 minutes") && problem.Contains("couldn't be reached") &&
                         b.Session.Code != null && b.Session.Tries == 0,
            $"given up after 5 minutes: closed, said why, the code still shown ({b.Session.Problem})");
        Tick([b], 2);
        Assertions.Check(bWorld.Live.Count == 0 && b.Actors!.Count == 0 && standIns.Live.Count == 0 && standIns.Hidden.Count == 0,
            "and torn down as any close: Ada's spawn and stand-in deleted, her character shown");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ReconnectTerminalCodes()
    {
        foreach (var (code, says) in new[] { (LoopbackRelay.LobbyFull, "lobby is full"), (LoopbackRelay.RateLimited, "too many changes") })
        {
            var relay = new LoopbackRelay(() => Epoch);
            var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
            var players = Lobby(relay, a, b);
            DropWire(relay, b, code);
            Tick(players, 60);
            Assertions.Check(b.Session.State == TogetherState.Closed && b.Session.Tries == 0 && b.Session.Problem is { } problem && problem.Contains(says) &&
                             a.Session.Members.Count == 1,
                $"{code} ends the session: closed, never tried again ({b.Session.Problem})");
            a.Session.Dispose();
            b.Session.Dispose();
        }
        Assertions.Check(TogetherSession.Terminal(QueuedTransport.LeftReason) && TogetherSession.Terminal("The relay refused the connection: status code '404'") &&
                         !TogetherSession.Terminal(LoopbackRelay.CloseReason(LoopbackRelay.TimedOut)) && !TogetherSession.Terminal("The relay couldn't be reached: lost.") &&
                         !TogetherSession.Terminal(LoopbackRelay.CloseReason(1000)),
            "terminal: your own leave and an address refused; tried again: 4004, a lost connection, a plain close");

        // A version refusal: the newcomer leaves, never tries again.
        var versions = new LoopbackRelay(() => Epoch);
        var (ada, cid) = (new Player(versions, "Ada", 1), new Player(versions, "Cid", 3, plugin: "0.2.0.0"));
        Lobby(versions, ada, cid);
        Tick([ada, cid], 60);
        Assertions.Check(cid.Session.State == TogetherState.Closed && cid.Session.Tries == 0 && ada.Session.Members.Count == 1,
            "a version refused: the newcomer's session closes, never tried again");
        // A bad code: nothing joined.
        Assertions.Check(!cid.Session.Join("not a code", cid.Me) && cid.Session.State == TogetherState.Closed, "a bad code: refused, nothing tried");
        ada.Session.Dispose();
        cid.Session.Dispose();
    }

    static void ReconnectLeaveForgetsCode()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        var players = Lobby(relay, a, b);
        DropWire(relay, b);
        Tick([b], 1);
        Assertions.Require(b.Session.State == TogetherState.Reconnecting && b.Session.Code != null, "Bea reconnecting");
        b.Session.Join(b.Session.Code!, b.Me);
        Assertions.Check(b.Session.State == TogetherState.Reconnecting && b.Session.NextTry == 0, "joining the same lobby meanwhile: the next try goes now");
        Tick(players, 3);
        Assertions.Check(b.Session.State == TogetherState.Joined && a.Session.Members.Count == 2, "and she is back");
        b.Session.Join("not a code", b.Me);
        Assertions.Require(b.Session.Problem != null && b.Session.Note != null, "a problem and the last note showing");
        DropWire(relay, b);
        Tick([b], 1);
        Assertions.Check(b.Session.Note == null && b.Session.Problem != null, "dropped: the note goes, the problem stays for now");
        b.Session.Leave();
        Assertions.Check(b.Session.State == TogetherState.Idle && b.Session.Code == null && b.Session.LobbyId == null && b.Session.Lost == null,
            "her leave while reconnecting: idle, the code forgotten");
        Assertions.Check(b.Session.Problem == null && b.Session.Note == null,
            $"and the lobby's problem and note with it ({b.Session.Problem}; {b.Session.Note})");
        Tick(players, 60);
        Assertions.Check(b.Session.State == TogetherState.Idle && a.Session.Members.Count == 1, "no try after it");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>Another character logged in leaves the lobby and says so; the same one back, or none there yet (the title screen, loading), keeps it.</summary>
    static void OtherCharacterLeaves()
    {
        const ulong First = 0x004000001234ABCD, Alt = 0x0040000087654321;
        const string Said = "You left the lobby because you switched characters.";
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        Player[] players = [a, b];
        var code = a.Session.Create(a.Me);
        Tick(players, 1);
        var me = b.Me with { ContentId = First };
        Assertions.Check(!b.Session.LoggedInAs(First) && b.Session.Note == null, "in no lobby: nothing to leave");
        b.Session.Join(code, me);
        Tick(players);
        Assertions.Check(!b.Session.LoggedInAs(First) && !b.Session.LoggedInAs(0) && !b.Session.LoggedInAs(First) && b.Session.State == TogetherState.Joined,
            "out to the title screen and back as the same character: still in the lobby");
        Assertions.Check(b.Session.LoggedInAs(Alt) && b.Session.State == TogetherState.Idle && b.Session.Note == Said && b.Session.Problem == null,
            $"in as another character: the lobby left, said ({b.Session.Note})");
        Tick(players);
        Assertions.Check(a.Session.Members.Count == 1 && !b.Session.LoggedInAs(Alt) && b.Session.Note == Said, "the others see the first one leave; the note stays, nothing left twice");

        b.Session.Join(code, me);
        Tick(players);
        DropWire(relay, b);
        Tick([b], 1);
        Assertions.Check(b.Session.State == TogetherState.Reconnecting && b.Session.Note == null && b.Session.LoggedInAs(Alt) && b.Session.State == TogetherState.Idle && b.Session.Note == Said,
            "switched while the connection is made again: no more tries, said too");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void SupersedeCarriesStandIn()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1);
        var (b, _, standIns) = Watcher(relay.Connect, "Bea", 2);
        var players = Lobby(relay, a, b);
        var obj = a.Character.ToString("D");
        a.Session.Send(new LockPayload(obj, true));
        Tick(players, 2);
        var old = a.Session.You;
        Assertions.Require(b.StandIns!.Resolve("Ada", 40) == Other && standIns.Clones == 1 && b.Session.LockOwner(obj) == old, "Bea has Ada's stand-in; Ada holds her lock");
        // Ada's connection goes half-open (the relay still lists her); she comes back from another connection with the same character.
        DropWire(relay, a, null, linger: true);
        var a2 = new Player(relay, "Ada", 1);
        a2.Session.Join(b.Session.Code!, a2.Me);
        Tick([b, a2], 5);
        Assertions.Check(b.Session.Member(old) == null && b.Session.Member(a2.Session.You) is { Conflict: false, Hello.Name: "Ada" } && b.Session.Problem == null &&
                         b.Session.Ids.Owner(a2.Character) == a2.Session.You && b.Session.LockOwner(obj) == null,
            "the newer Ada supersedes the one left behind: gone here at once with her lock, no conflict");
        Assertions.Check(standIns.Clones == 1 && standIns.Deleted.Count == 0 && b.StandIns.StatusOf(a2.Session.You) is { State: StandInState.Ready, Held: false } &&
                         b.StandIns.StatusOf(old) == null && b.StandIns.Resolve("Ada", 40) == Other && standIns.Released.Count == 0 && standIns.Live.Count == 1,
            $"the stand-in carried over to the new member as it is: no clone again, no freeze again (clones {standIns.Clones} deleted {standIns.Deleted.Count} status {b.StandIns.StatusOf(a2.Session.You)?.State} held {b.StandIns.StatusOf(a2.Session.You)?.Held} old {b.StandIns.StatusOf(old)?.State} released {standIns.Released.Count})");
        b.Recorder.Poses.Clear();
        a2.Frame();
        a2.Gestures.Begin(Key(You));
        a2.TurnHand(0.4f);
        a2.Gestures.End();
        Tick([b, a2], 3);
        Assertions.Check(b.Recorder.Poses.Count > 0 && b.Recorder.Poses.All(pose => pose.Index == Other) && b.Session.Dropped(DropReason.Conflict) == 0,
            "the newer Ada's pose lands on it");
        a2.Session.Dispose();
        b.Session.Dispose();
    }

    static void LeftAndBackCarriesStandIn()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1);
        var (b, _, standIns) = Watcher(relay.Connect, "Bea", 2);
        Lobby(relay, b, a);
        Assertions.Require(b.StandIns!.Resolve("Ada", 40) == Other && standIns.Clones == 1, "Bea has Ada's stand-in");
        a.Session.Leave();
        Tick([b], 2);
        Assertions.Check(b.StandIns.Statuses is [{ Held: true } held] && held.Text.Contains("held") && standIns.Live.Count == 1 && standIns.Hidden.Contains(AdaSource),
            "Ada leaves: her stand-in is held, her character still hidden");
        b.Now += 20_000;
        var back = new Player(relay, "Ada", 1);
        back.Session.Join(b.Session.Code!, back.Me);
        Tick([b, back], 5);
        Assertions.Check(standIns.Clones == 1 && standIns.Deleted.Count == 0 && b.StandIns.StatusOf(back.Session.You) is { Held: false } && b.StandIns.Resolve("Ada", 40) == Other,
            "back within 30 s under a new member id: the same stand-in, no clone again");
        back.Session.Leave();
        Tick([b], 2);
        b.Now += StandIns.HoldMilliseconds;
        Tick([b], 2);
        Assertions.Check(standIns.Live.Count == 0 && standIns.Deleted.Count == 1 && standIns.Hidden.Count == 0 && b.StandIns.Statuses.Count == 0,
            "gone for 30 s: the stand-in deleted, her character shown");
        var later = new Player(relay, "Ada", 1);
        later.Session.Join(b.Session.Code!, later.Me);
        Tick([b, later], 5);
        Assertions.Check(standIns.Clones == 2 && b.StandIns.Resolve("Ada", 40) == Other, "back after that: cloned again");
        later.Session.Dispose();
        b.Session.Dispose();
    }

    static void LockBeatAndExpiry()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        var players = Lobby(relay, a, b);
        var obj = a.Character.ToString("D");
        a.Session.Send(new LockPayload(obj, true));
        Tick(players, 2);
        var sent = a.Wire!.Data;
        Tick(players, 100);
        Assertions.Check(b.Session.LockOf(obj) is { Holder: var holder, Age: >= 9_900, Silent: <= 2_100 } && holder == a.Session.You && a.Wire.Data - sent == 5,
            $"Ada holds a lock 10 s: sent again every 2 s ({a.Wire.Data - sent} frames), Bea keeps it, its age kept ({b.Session.LockOf(obj)})");
        Assertions.Check(a.Session.LockList is [{ Age: >= 9_900 } mine] && mine.Holder == a.Session.You, "Ada's own lock listed with its age too");
        // Ada goes silent without a word (her connection half-open).
        DropWire(relay, a, null, linger: true);
        Tick([b], 25);
        Assertions.Check(b.Session.LockOwner(obj) == a.Session.You, "silent 2.5 s: still hers");
        Tick([b], 30);
        Assertions.Check(b.Session.LockOwner(obj) == null && b.Session.LockList.Count == 0, "silent 5 s: dropped");

        // The ghost: a silent lock expires, a beating one stays; a frame on the object keeps a silent one too.
        var c = new Player(relay, "Cid", 3);
        c.Session.Create(c.Me);
        Tick([c], 1);
        using var ghost = new TogetherGhost(relay.Connect(c.Session.LobbyId!), LobbyCode.Parse(c.Session.Code)!, new HelloPayload(c.Me.Plugin, "Gus Ghost", 40), () => c.Now);
        ghost.Pump();
        Tick([c], 3);
        var gus = ghost.Character.ToString("D");
        ghost.Lock("env", true);
        ghost.Lock(gus, true, heartbeat: false);
        for (var i = 0; i < 70; i++)
        {
            Tick([c], 1);
            ghost.Pump();
            if (i is 0 or 30)
                ghost.Model(new Vector3(1, 0, 1), 0);
        }
        Assertions.Check(c.Session.LockOwner("env") == ghost.Member && c.Session.LockOwner(gus) == ghost.Member && c.Session.LockOf(gus) is { Silent: < TogetherSession.LockExpiry, Age: > TogetherSession.LockExpiry },
            $"the ghost's locks 7 s on: env beating, its character's never sent again but kept by its model sent at 3 s ({c.Session.LockOf(gus)})");
        for (var i = 0; i < 30; i++)
        {
            Tick([c], 1);
            ghost.Pump();
        }
        Assertions.Check(c.Session.LockOwner("env") == ghost.Member && c.Session.LockOwner(gus) == null && ghost.Locks.Count == 2,
            "10 s on: env still held by its beat, the silent one dropped here (the ghost still thinks it holds it)");
        ghost.Lock("env", false);
        Tick([c], 1);
        Assertions.Check(c.Session.LockOwner("env") == null, "given back: gone at once");
        c.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>
    /// The controller drops half-open and is back while its old connection still holds the role, with no spawn held; meanwhile Ada moved a
    /// light, deleted a prop and made a spawn. Once the role moves off the dead connection, the new controller's snapshot brings all three.
    /// </summary>
    static void ReconnectControllerCatchesUp()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld, _) = Watcher(relay.Connect, "Bea", 2);
        var players = Lobby(relay, b, a);
        var light = a.Rig().AddLight();
        var prop = a.Rig().AddProp();
        Tick(players, 15);
        var (lightId, propId) = (a.Rig().Sync.IdOf(SceneKind.Light, light)!.Value, a.Rig().Sync.IdOf(SceneKind.Prop, prop)!.Value);
        var bLight = b.Rig().LightOf(lightId);
        Assertions.Require(b.Session.IsController && b.Rig().Sync.LocalOf(propId) != null && bWorld.Live.Count == 0, "Bea, the controller, has Ada's light and prop, no spawn");
        var (old, oldWire) = (b.Session.You, b.Wire!.Inner);
        DropWire(relay, b, linger: true);
        a.Rig().SetRange(light, 7);
        a.Rig().Props.Delete(prop);
        Spawned(a, aWorld, Spawn, ActorRecord("Pod"));
        Tick([a], 15);
        Tick(players, 25);
        Assertions.Check(b.Session.State == TogetherState.Joined && b.Session.Controller == old && b.Rig().Sync.HeldActors == 0 && b.Rig().Range(bLight) != 7,
            "back with the role still on the dead connection: what Ada did meanwhile hasn't come yet");
        relay.Drop(oldWire, null, false);
        Tick(players, 20);
        Assertions.Check(a.Session.IsController && b.Rig().Range(bLight) == 7 && b.Rig().Props.Views.Count == 0 && bWorld.Live.Count == 1 && b.Rig().Sync.SnapshotRequests >= 1,
            $"the role moves to Ada: her snapshot brings the moved light, the deleted prop and the new spawn (range {b.Rig().Range(bLight)}, props {b.Rig().Props.Views.Count}, spawns {bWorld.Live.Count})");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>
    /// The controller drops half-open twice within the relay's liveness check: back, both old connections are superseded, the held spawn waits
    /// untimed for the role, and once the oldest connection lets go of it the new controller's snapshot confirms the spawn.
    /// </summary>
    static void ReconnectTwiceSupersedesBoth()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld, _) = Watcher(relay.Connect, "Bea", 2);
        var players = Lobby(relay, b, a);
        ReadySpawn(a, aWorld, players);
        var clone = bWorld.Single;
        var (first, firstWire) = (b.Session.You, b.Wire!.Inner);
        DropWire(relay, b, linger: true);
        Tick(players, 25);
        var second = b.Session.You;
        DropWire(relay, b, linger: true);
        Tick(players, 25);
        Assertions.Check(b.Session.State == TogetherState.Joined && b.Session.You != second && b.Session.Member(first) == null && b.Session.Member(second) == null &&
                         b.Session.Members.Count == 2 && a.Session.Member(first) == null && a.Session.Member(second) == null && b.Session.Controller == first,
            $"back twice: both old connections superseded on both sides, the role still on the first ({b.Session.Members.Count} members)");
        b.Now += SceneSync.SnapshotLimit + SceneSync.ConfirmGrace;
        Tick(players, 5);
        Assertions.Check(bWorld.Live.SequenceEqual([clone]) && b.Rig().Sync.HeldActors == 1, "40 s on: the spawn still held, waiting for the role");
        relay.Drop(firstWire, null, false);
        Tick(players, 20);
        Assertions.Check(b.Session.Controller != first && b.Rig().Sync.HeldActors == 0 && bWorld.Live.SequenceEqual([clone]) && bWorld.Clones == 1,
            $"the role moves off the first: the new controller's snapshot confirms the spawn, nothing made again (controller {b.Session.Controller})");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>A gesture open over a lost connection: its lock taken again under the new member id, beating, given back when it ends.</summary>
    static void ReconnectKeepsGestureLock()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        var players = Lobby(relay, a, b);
        var obj = b.Character.ToString("D");
        b.Frame();
        b.Gestures.Begin(Key(You));
        b.TurnHand(0.3f);
        Tick(players, 2);
        Assertions.Require(a.Session.LockOwner(obj) == b.Session.You, "Bea's gesture holds her character's lock");
        DropWire(relay, b);
        Tick(players, 25);
        Assertions.Check(b.Session.State == TogetherState.Joined && a.Session.LockOwner(obj) == b.Session.You && b.Session.LockOwner(obj) == b.Session.You,
            $"back with the gesture still open: the lock taken again as member {b.Session.You}");
        Tick(players, 80);
        Assertions.Check(a.Session.LockOwner(obj) == b.Session.You, "8 s on: kept by its beat");
        b.Gestures.End();
        Tick(players, 3);
        Assertions.Check(a.Session.LockOwner(obj) == null && b.Session.LockOwner(obj) == null, "the gesture ends: given back");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ReloadSweepsOwnSpawns()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        var id = ReadySpawn(a, aWorld, players);
        var clone = bWorld.Single;
        // Ada's plugin reloads: her connection goes (the relay says she left), and a new instance with nothing of the old one joins the same lobby,
        // her spawn still in her game.
        DropWire(relay, a, null);
        Tick([b], 3);
        var (a2, a2World) = WithActors(relay, "Ada", 1);
        Spawned(a2, a2World, Spawn, ActorRecord("Pip"));
        a2.Session.Join(b.Session.Code!, a2.Me);
        Tick([b, a2], 40);
        var renewed = a2.Ids.IdOf(Spawn);
        Assertions.Check(a2.Rig().Sync.Swept == 1 && a2World.Clones == 0 && a2.Actors!.Count == 0,
            "the new instance gets the snapshot naming her old spawn: swept, never made on her side");
        Assertions.Check(renewed != id && bWorld.Deleted.Contains(clone) && b.Ids.Resolve(id) == null && b.Actors!.Count == 1 && bWorld.Live.Count == 1 &&
                         b.Ids.Resolve(renewed) == bWorld.Live[0].ObjectIndex && b.Rig().Sync.Count(SceneKind.Actor) == 1,
            "on Bea's side the old one is deleted; the spawn comes again under its new id, one clone");
        // An in-process reconnect sweeps nothing (the count is per join): her spawn keeps its id.
        var clones = bWorld.Clones;
        DropWire(relay, a2);
        Tick([b, a2], 40);
        Assertions.Check(a2.Session.State == TogetherState.Joined && a2.Rig().Sync.Swept == 0 && a2.Ids.IdOf(Spawn) == renewed && bWorld.Clones == clones &&
                         b.Actors!.Count == 1 && b.Rig().Sync.Count(SceneKind.Actor) == 1,
            $"a lost connection made again: nothing swept, the same id, no clone again ({a2.Session.State} swept {a2.Rig().Sync.Swept} same {a2.Ids.IdOf(Spawn) == renewed} clones {bWorld.Clones}/{clones} actors {b.Actors!.Count} count {b.Rig().Sync.Count(SceneKind.Actor)})");
        a2.Session.Dispose();
        b.Session.Dispose();
    }
}
