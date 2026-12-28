using System.Collections.Immutable;
using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together's stand-ins (G3, gpose-together-map section 3.11) on a fake game: no clone before GPose nor before GPose's own actors, a retry a
/// second after a source not in view, a clone outside the tracked actors dropped with its source shown, the clone's link to a source that
/// unloads cut and made again where it comes back, nothing resolved before Ready and Settled
/// and frozen (or the freeze given up on, said "not frozen" until it takes), never un-resolved by a thaw, the freeze every tick, the source hidden while a clone stands and shown on every way it goes, conflicted and refused members left out, the
/// manual map, and over the loopback relay: a member's pose and model reaching the stand-in, kept and
/// applied again on a clone made again at the same index or on one that froze after the freeze was given up on, never sent back; and the ghost
/// member's payloads reaching it. The member's GPose copy the game makes at a crowded spot: adopted at entry with no clone, or in place of a
/// clone standing, never our own clone, resolved once its freeze settles (freezing until then), never toggled before its own freeze is read
/// and thawed only when read off, put back as it was on every way it stops standing in while there, back to the clone once gone, and refused
/// to another member's map.
/// </summary>
internal static partial class TogetherScenarios
{
    static void RunStandIns()
    {
        Scenarios.Run(StandInWaitsForGPose);
        Scenarios.Run(StandInSlotReused);
        Scenarios.Run(StandInSourceRetry);
        Scenarios.Run(StandInReadyAndFrozen);
        Scenarios.Run(StandInWaitsForFreeze);
        Scenarios.Run(StandInFreezeGivenUp);
        Scenarios.Run(StandInSourceShown);
        Scenarios.Run(StandInLinkKept);
        Scenarios.Run(StandInConflictRefused);
        Scenarios.Run(StandInManualMap);
        Scenarios.Run(StandInSceneLoadBusy);
        Scenarios.Run(StandInWaitsForGPoseActors);
        Scenarios.Run(StandInOutsideRangeDropped);
        Scenarios.Run(StandInDeleteThrows);
        Scenarios.Run(StandInReleased);
        Scenarios.Run(StandInFreezeAll);
        Scenarios.Run(StandInMadeAgainReapplies);
        Scenarios.Run(StandInEndToEnd);
        Scenarios.Run(StandInGhost);
        Scenarios.Run(StandInCopyAtEntry);
        Scenarios.Run(StandInCopyReplacesClone);
        Scenarios.Run(StandInOwnCloneNoCopy);
        Scenarios.Run(StandInCopyPutBack);
        Scenarios.Run(StandInCopyGone);
        Scenarios.Run(StandInCopyFreezeLate);
        Scenarios.Run(StandInCopyFreezeUnread);
        Scenarios.Run(StandInFrozenLateReapplies);
        Scenarios.Run(StandInFreezeWindow);
        Scenarios.Run(StandInWaitsForBody);
        Scenarios.Run(StandInBodyPoseWaits);
        Scenarios.Run(StandInBodyLateReapplies);
        Scenarios.Run(StandInRefreshDebounced);
        Scenarios.Run(StandInRefreshWaitsForSource);
        Scenarios.Run(StandInRefreshOnLook);
        Scenarios.Run(StandInRefreshSkipsCopy);
        Scenarios.Run(StandInRefreshReapplies);
    }

    /// <summary>A clone of Bea's source at 202, frozen and resolved, on a world whose clock is <paramref name="now"/>.</summary>
    static (StandInWorld World, StandIns StandIns, TogetherMember[] Bea, List<string> Logged) Refreshing(Func<long> now)
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        var logged = new List<string>();
        var standIns = new StandIns(world, now, logged.Add);
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        return (world, standIns, bea, logged);
    }

    const string Refreshed = "GPose Together: member 2's stand-in at 202 is made again: their look changed at its source here.";

    /// <summary>
    /// A burst of Penumbra redraws of the source (a sync plugin's) gives one clone made again, <see cref="StandIns.RefreshMilliseconds"/> after the
    /// last, in one tick: the old clone deleted and released, the source shown only to be found and hidden again before the tick ends; then none
    /// until the source changes again, never within the wait of the last.
    /// </summary>
    static void StandInRefreshDebounced()
    {
        long now = 0;
        var (world, standIns, bea, logged) = Refreshing(() => now);
        var first = world.Live.Single();
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && world.Clones == 1, "refresh: Bea's clone stands, resolved");
        for (var redraw = 0; redraw < 10; redraw++)
        {
            world.Redrawn.Add(BeaSource);
            now += 100;
            standIns.Reconcile(bea);
        }
        var last = now;
        now = last + StandIns.RefreshMilliseconds - 1;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 1 && world.Live.Contains(first) && standIns.Resolve("Bea", 40) == Other,
            "a burst of ten redraws over a second: no clone again within the wait after the last");
        now = last + StandIns.RefreshMilliseconds;
        standIns.Reconcile(bea);
        var second = world.Live.Single();
        Assertions.Check(world.Clones == 2 && second != first && world.Deleted.SequenceEqual([first]) && world.Released.Contains(first) &&
                         world.Shown.SequenceEqual([BeaSource]) && world.Hidden.SetEquals([BeaSource]) && standIns.IsStandIn(Other) && standIns.Resolve("Bea", 40) == null,
            "the wait over: the clone deleted and made again in the same tick, the source shown for the find and hidden again, not resolved yet");
        Assertions.Check(logged.Count(line => line == Refreshed) == 1, "one line for the refresh, by member id");
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other, "the new clone resolves once frozen with its body final, as any clone");
        for (var tick = 0; tick < 30; tick++)
        {
            now += 100;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Clones == 2, "no change at the source since: not made again");
        world.Redrawn.Add(BeaSource);
        standIns.Reconcile(bea);
        var redrawnAt = now;
        now = redrawnAt + StandIns.RefreshMilliseconds - 1;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 2, "another redraw: not made again before its wait is over");
        now = redrawnAt + StandIns.RefreshMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 3 && logged.Count(line => line == Refreshed) == 2, "made again once its wait is over");
    }

    /// <summary>A refresh due waits while the source is being redrawn (not settled) or a scene load runs, and goes in the first tick it may.</summary>
    static void StandInRefreshWaitsForSource()
    {
        long now = 0;
        var (world, standIns, bea, _) = Refreshing(() => now);
        world.Redrawn.Add(BeaSource);
        world.Loading.Add(BeaSource);
        standIns.Reconcile(bea);
        for (var tick = 0; tick < 40; tick++)
        {
            now += 100;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Clones == 1 && world.Deleted.Count == 0 && standIns.Resolve("Bea", 40) == Other,
            "the source still loading 4 s on: the clone stays, resolved, not made again");
        world.Loading.Clear();
        world.Busy = true;
        now += 100;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 1 && world.Deleted.Count == 0, "settled, but a scene load runs: still not made again (it couldn't be cloned now)");
        world.Busy = false;
        now += 100;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 2 && world.Deleted.Count == 1 && world.Hidden.SetEquals([BeaSource]), "the first tick it may: made again, the source hidden");
    }

    /// <summary>
    /// A look change at the source with no redraw (Glamourer in place), read by the second's check: the clone made again after the wait; none when
    /// the clone shows the same change (Glamourer put it on the linked clone too), and none for a look that reads as the clone copied it.
    /// </summary>
    static void StandInRefreshOnLook()
    {
        long now = 0;
        var (world, standIns, bea, _) = Refreshing(() => now);
        var first = world.Live.Single();
        // The second's check: the look read as the clone copied it.
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 1, "look: as the clone copied it, two seconds on: not made again");
        world.Looks[BeaSource] = "dyed";
        world.Looks[first] = "dyed";
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        now += StandIns.RefreshMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 1, "look: changed at the source and on the clone alike: not made again");
        world.Looks[BeaSource] = "new outfit";
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 1, "look: changed at the source only, read: made again only after the wait");
        now += StandIns.RefreshMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 2 && world.Deleted.SequenceEqual([first]), "look: the wait over: made again");
        for (var tick = 0; tick < 5; tick++)
        {
            now += StandIns.RetryMilliseconds;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Clones == 2, "look: the new clone copied the new outfit (the new one reads base, the source as copied): not made again");
    }

    /// <summary>An adopted GPose copy is never made again nor touched for a change at its overworld character: its look is the game's or another plugin's.</summary>
    static void StandInRefreshSkipsCopy()
    {
        long now = 0;
        var world = WithBeaCopy();
        var standIns = new StandIns(world, () => now);
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == BeaCopy.ObjectIndex, "copy: Bea's GPose copy stands in, resolved");
        world.Looks[BeaSource] = "new outfit";
        for (var tick = 0; tick < 40; tick++)
        {
            world.Redrawn.Add(BeaSource);
            now += 100;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Clones == 0 && world.Deleted.Count == 0 && world.Restored.Count == 0 && world.Adopted.Count == 1 &&
                         standIns.Resolve("Bea", 40) == BeaCopy.ObjectIndex,
            "copy: redraws and a new look at the source: no clone, nothing deleted or put back, the copy still stands in");
    }

    /// <summary>Over the loopback relay: the clone made again for a redraw at the source gets the member's kept pose and model transform again, nothing asked of them.</summary>
    static void StandInRefreshReapplies()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1);
        var (b, world) = WithStandIns(relay, "Bea", 2, sees: a);
        var players = Lobby(relay, a, b);
        a.Transforms.Set(You, Origin, new ActorTransform(new Vector3(4, 0, 2), Quaternion.Identity, Vector3.One));
        a.Frame();
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.6f);
        a.Gestures.End();
        Tick(players, 3);
        Assertions.Check(b.StandIns!.Resolve("Ada", 40) == Other && b.Recorder.Poses.Any(pose => pose.Index == Other) && b.Recorder.Models.Any(model => model.Index == Other),
            "refresh: Ada's pose and model transform landed on her stand-in");
        var sent = a.Wire!.Data;
        b.Recorder.Poses.Clear();
        b.Recorder.Models.Clear();
        world.Redrawn.Add(BeaSource);
        Tick(players, 20);
        Assertions.Check(world.Clones == 2 && b.StandIns.Resolve("Ada", 40) == Other && b.Recorder.Poses.Any(pose => pose.Index == Other) &&
                         b.Recorder.Models.Any(model => model.Index == Other) && a.Wire.Data == sent,
            "refresh: the clone made again for a redraw at the source gets the kept pose and model transform again, without Ada sending anything");
        var poses = b.Recorder.Poses.Count;
        Tick(players, 5);
        Assertions.Check(b.Recorder.Poses.Count == poses, "refresh: applied once, not again every tick");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>
    /// A clone or adopted copy frozen but its body not final (its animation not attached): unresolved until its body has read final for a tick,
    /// the clone made again after a Replace too; a body never final resolves 5 s after the freeze settled, logged once.
    /// </summary>
    static void StandInWaitsForBody()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true, NoBody = true };
        world.Sources[("Bea", 40)] = BeaSource;
        long now = 0;
        var logged = new List<string>();
        var standIns = new StandIns(world, () => now, logged.Add);
        var late = new List<(string Name, uint World)>();
        standIns.FrozeLate += (name, home) => late.Add((name, home));
        var bea = new[] { Member(2, "Bea") };
        void Step(int ticks)
        {
            for (var tick = 0; tick < ticks; tick++)
            {
                now += 100;
                standIns.Reconcile(bea);
            }
        }
        Step(6);
        Assertions.Check(world.Clones == 1 && world.Frozen.Count == 5 && standIns.Resolve("Bea", 40) == null && standIns.StatusOf(2)!.State == StandInState.Cloning,
            "body: Ready and frozen, its body not final: not resolved, still cloning");
        world.NoBody = false;
        Step(1);
        Assertions.Check(standIns.Resolve("Bea", 40) == null, "body: the tick its body first reads final: not resolved yet");
        Step(1);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && standIns.StatusOf(2)!.State == StandInState.Ready, "body: final a tick on: resolved");
        world.NoBody = true;
        Step(1);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other, "body: a redraw later (not final for a moment) never un-resolves it");

        // A scene's Replace deletes the clone: the one made again waits for its own body.
        world.Live.Clear();
        now += StandIns.RetryMilliseconds;
        Step(6);
        Assertions.Check(world.Clones == 2 && standIns.Resolve("Bea", 40) == null, "body: a clone made again, its body not final: not resolved");
        world.NoBody = false;
        Step(1);
        Assertions.Check(standIns.Resolve("Bea", 40) == null, "body: its first final read: not resolved yet");
        Step(1);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && logged.All(line => !line.Contains("no final body")), "body: final a tick on: resolved, no give-up logged");

        // A body never final: resolved 5 s after the freeze first settled (the tick after the clone is made: the third), logged once.
        world.NoBody = true;
        world.Live.Clear();
        now += StandIns.RetryMilliseconds;
        Step(3);
        Assertions.Require(world.Clones == 3 && standIns.Resolve("Bea", 40) == null, "body: a third clone, settled once");
        var settledAt = now;
        while (now < settledAt + StandInFreeze.BodyWait.GiveUpMilliseconds - 100)
            Step(1);
        Assertions.Check(standIns.Resolve("Bea", 40) == null, "body never final: not resolved 4.9 s after its freeze settled");
        Step(1);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && logged.Count(line => line == "GPose Together: Bea's stand-in at 202 has no final body 5 s after its freeze settled; it resolves anyway (a pose on it may land off).") == 1,
            $"body never final: resolved anyway 5 s after its freeze settled, logged ({string.Join(" | ", logged.Where(line => line.Contains("body")))})");
        Step(20);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && logged.Count(line => line.Contains("no final body")) == 1 && late.Count == 0,
            "body never final: logged once only, nothing re-applied (no body final before it resolved counted as late)");
        // Its body final after all: the member's pose goes on it again once it has held a tick.
        world.NoBody = false;
        Step(1);
        Assertions.Check(late.Count == 0, "body late: its first final read after the give-up: nothing yet");
        Step(1);
        Assertions.Check(late.SequenceEqual([("Bea", 40u)]) &&
                         logged.Count(line => line == "GPose Together: Bea's stand-in at 202 has its body final after all; their pose goes on it again.") == 1,
            "body late: final a tick on: the member's pose signalled to go on again, logged");
        Step(10);
        Assertions.Check(late.Count == 1 && standIns.Resolve("Bea", 40) == Other, "body late: signalled once only");

        // An adopted copy waits for its body too.
        var copies = WithBeaCopy();
        copies.NoBody = true;
        var adopted = new StandIns(copies, () => now);
        for (var tick = 0; tick < 4; tick++)
            adopted.Reconcile(bea);
        Assertions.Check(copies.Adopted.SequenceEqual([BeaCopy]) && adopted.Resolve("Bea", 40) == null && adopted.StatusOf(2) is { State: StandInState.Adopted, Settled: false },
            "body: the adopted copy frozen, its body not final: not resolved, still freezing");
        copies.NoBody = false;
        adopted.Reconcile(bea);
        Assertions.Check(adopted.Resolve("Bea", 40) == null, "body: the copy's first final read: not resolved yet");
        adopted.Reconcile(bea);
        Assertions.Check(adopted.Resolve("Bea", 40) == BeaCopy.ObjectIndex, "body: final a tick on: the copy resolves");
    }

    /// <summary>Over the loopback relay: the member's pose waits for the stand-in's body, then lands a tick after it first reads final.</summary>
    static void StandInBodyPoseWaits()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1);
        var (b, world) = WithStandIns(relay, "Bea", 2, sees: a);
        world.NoBody = true;
        var players = Lobby(relay, a, b);
        a.Frame();
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.6f);
        a.Gestures.End();
        Tick(players, 10);
        int Poses() => b.Recorder.Poses.Count(pose => pose.Index == Other);
        Assertions.Check(world.Live.Count == 1 && b.StandIns!.Resolve("Ada", 40) == null && Poses() == 0 && b.Apply.Pending > 0,
            "body pose: Bea's stand-in of Ada frozen, its body not final: Ada's pose waits");
        world.NoBody = false;
        Tick(players, 1);
        Assertions.Check(b.StandIns.Resolve("Ada", 40) == null && Poses() == 0, "body pose: its first final read: still waiting");
        Tick(players, 1);
        Assertions.Check(b.StandIns.Resolve("Ada", 40) == Other && Poses() == 1, "body pose: final a tick on: the pose lands, once");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>
    /// Over the loopback relay: a stand-in whose body never read final resolves at the give-up with the member's pose, which goes on again once
    /// its body holds final, once, nothing asked of the member.
    /// </summary>
    static void StandInBodyLateReapplies()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1);
        var (b, world) = WithStandIns(relay, "Bea", 2, sees: a);
        world.NoBody = true;
        var players = Lobby(relay, a, b);
        a.Frame();
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.6f);
        a.Gestures.End();
        Tick(players, 60);
        int Poses() => b.Recorder.Poses.Count(pose => pose.Index == Other);
        Assertions.Check(b.StandIns!.Resolve("Ada", 40) == Other && Poses() == 1 && b.Logs.Count(line => line.Contains("no final body")) == 1,
            "body late: given up on after 5 s: resolved, Ada's pose landed (on a body not final), logged");
        var sent = a.Wire!.Data;
        world.NoBody = false;
        Tick(players, 1);
        Assertions.Check(Poses() == 1, "body late: its first final read: nothing again yet");
        Tick(players, 2);
        Assertions.Check(Poses() == 2 && b.Logs.Count(line => line.Contains("has its body final after all")) == 1,
            "body late: final a tick on: Ada's kept pose put on it again, logged");
        Tick(players, 5);
        Assertions.Check(Poses() == 2 && a.Wire.Data == sent && b.Apply.Pending == 0, "body late: once only, nothing asked of Ada");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    /// <summary>
    /// StandInGame.KeepFrozen's decision (<see cref="StandInFreeze"/>), ticked every 100 ms on toggles that never take: a try each second, given
    /// up 20 s after the first try on a drawn body or 60 s after the first try at all, then tried again from 2 s apart doubling to 30 s; a freeze
    /// read on forgets it all; nothing toggled while a status add clears the marker, nor on an adopted copy before its own freeze is read.
    /// </summary>
    static void StandInFreezeWindow()
    {
        StandInFreeze.Tries? tries = null;
        var toggles = new List<long>();
        var gaveUp = new List<long>();
        StandInFreeze.Decision Step(long at, bool frozen = false, bool thawing = false, bool drawn = true, bool ownUnknown = false)
        {
            var decision = StandInFreeze.Decide(frozen, thawing, drawn, tries, at, ownUnknown);
            if (decision.Toggle)
                toggles.Add(at);
            if (decision.GaveUp)
                gaveUp.Add(at);
            tries = decision.State;
            return decision;
        }
        void Run(long from, long to, Func<long, bool> drawn)
        {
            for (var at = from; at <= to; at += 100)
                Step(at, drawn: drawn(at));
        }

        Run(0, 19900, _ => true);
        Assertions.Check(toggles.SequenceEqual(Enumerable.Range(0, 20).Select(second => second * 1000L)) && gaveUp.Count == 0 && tries is { GivenUp: false, FirstDrawn: 0 },
            "freeze window: a drawn body's toggle not taking is tried again each second, not given up within 20 s");
        Run(20000, 100000, _ => true);
        Assertions.Check(gaveUp.SequenceEqual([20000L]) && tries is { GivenUp: true } && toggles.Where(at => at > 20000).SequenceEqual([22000L, 26000, 34000, 50000, 80000]),
            "freeze window: given up 20 s after the first try, once; then tried again after 2, 4, 8, 16 and 30 s (the cap)");
        var froze = Step(100050, frozen: true);
        Assertions.Check(!froze.Toggle && froze.FrozeAfterAll && froze.State == null && tries == null, "freeze window: the freeze read on after giving up: frozen after all, the tries forgotten");
        toggles.Clear();
        var again = Step(100100);
        Assertions.Check(again.Toggle && tries is { GivenUp: false, Next: 101100 } && !Step(100200, frozen: true).FrozeAfterAll,
            "freeze window: freed later, tried again from scratch; frozen then is no freeze after all");

        // Undrawn for the first 30 s: the 20 s count from the first drawn try.
        tries = null;
        gaveUp.Clear();
        Run(0, 70000, at => at >= 30000);
        Assertions.Check(gaveUp.SequenceEqual([50000L]) && tries is { First: 0, FirstDrawn: 30000 }, "freeze window: a body loading for 30 s gives up 20 s after its first drawn try");
        // Never drawn: given up 60 s after the first try, so the copy resolves.
        tries = null;
        gaveUp.Clear();
        Run(0, 70000, _ => false);
        Assertions.Check(gaveUp.SequenceEqual([60000L]) && tries is { GivenUp: true, FirstDrawn: null }, "freeze window: a copy never drawn gives up 60 s after its first try");

        // A status add clears the marker: no toggle meanwhile, the tries kept.
        tries = null;
        toggles.Clear();
        Step(0);
        var kept = tries;
        var thawed = Step(1500, thawing: true);
        Assertions.Check(!thawed.Toggle && tries == kept && Step(1600).Toggle && toggles.SequenceEqual([0L, 1600]), "freeze window: no toggle while thawing, tried at the next tick after");
        // A toggle reading on at once: asked again frozen, the tries forgotten.
        Assertions.Check(StandInFreeze.Decide(true, false, true, tries, 1600) is { Toggle: false, State: null, FrozeAfterAll: false }, "freeze window: a toggle that takes at once forgets the tries");

        // An adopted copy whose own freeze isn't read yet: never toggled on a cleared marker, read once it can be trusted.
        tries = null;
        toggles.Clear();
        var unread = Step(0, thawing: true, ownUnknown: true);
        Assertions.Check(!unread.Toggle && unread.Own == null && tries == null && toggles.Count == 0, "freeze window: an adopted copy off on a cleared marker: not read, not toggled");
        var readOff = Step(100, ownUnknown: true);
        Assertions.Check(readOff is { Toggle: true, Own: false } && toggles.SequenceEqual([100L]), "freeze window: read off once trusted, kept, then toggled");
        tries = null;
        Assertions.Check(Step(200, frozen: true, thawing: true, ownUnknown: true) is { Toggle: false, Own: true } && Step(300) is { Own: null },
            "freeze window: read on (trusted even on a cleared marker): kept, nothing toggled; a copy read already keeps nothing more");
    }

    /// <summary>
    /// The game behind the stand-ins: sources in view by name and world, clones at <see cref="NextIndex"/> (202 unless set), Ready once in
    /// <see cref="Settled"/> or with <see cref="AutoReady"/>, the hides and shows, the freezes (taking at once unless <see cref="FreezeOff"/>), and
    /// the tracked actors a map may take.
    /// </summary>
    sealed class StandInWorld : IStandInGame
    {
        public bool InGPose { get; set; }
        public bool Busy { get; set; }
        public bool AutoReady;
        /// <summary>
        /// No freeze takes (a clone in GPose's first moments, or a thaw). The actors in <see cref="GivenUp"/> read settled but not frozen, until
        /// a freeze takes on them (the mark goes, as the game side's does).
        /// </summary>
        public bool FreezeOff;
        public readonly HashSet<StandInActor> GivenUp = [];
        /// <summary>No body reads final (its animation not attached yet, or never).</summary>
        public bool NoBody;
        /// <summary>A delete that throws (the spawn stays).</summary>
        public bool DeleteThrows;
        public readonly List<StandInActor> Released = [];
        public int NextIndex = Other;
        public string? CloneProblem;
        public readonly Dictionary<(string Name, uint World), StandInActor> Sources = [];
        public readonly HashSet<StandInActor> Live = [];
        public readonly HashSet<StandInActor> Settled = [];
        public readonly HashSet<StandInActor> Hidden = [];
        public readonly List<StandInActor> Deleted = [];
        public readonly List<StandInActor> Frozen = [];
        public readonly List<StandInActor> Shown = [];
        public readonly Dictionary<int, StandInActor> TrackedActors = [];
        /// <summary>Sources no longer at their index (unloaded): a hide there finds nothing.</summary>
        public readonly HashSet<StandInActor> Gone = [];
        public int Finds, Clones, DeleteCalls;
        private nint nextAddress = 0x10000;

        /// <summary>Sources whose draw object went to a GPose copy the game made of them: not found to clone, still there for a copy's parent.</summary>
        public readonly HashSet<StandInActor> Undrawn = [];
        /// <summary>Penumbra's cutscene parent by object index: the game's copies of players, and each clone's (it follows its source).</summary>
        public readonly Dictionary<int, int> Parents = [];
        public int CopySearches;

        public StandInActor? FindSource(string name, uint world)
        {
            Finds++;
            return Sources.TryGetValue((name, world), out var source) && !Hidden.Contains(source) && !Undrawn.Contains(source) ? source : null;
        }

        public (StandInActor? Spawned, string? Problem) Clone(StandInActor source, int? followParent = null)
        {
            if (CloneProblem != null)
                return (null, CloneProblem);
            Clones++;
            // Its own record, as ActorSpawns.Instance gives the game side's: a new spawn in the slot is another.
            var spawn = new StandInActor(NextIndex, nextAddress += 0x100, new object());
            Live.Add(spawn);
            Parents[spawn.ObjectIndex] = followParent ?? source.ObjectIndex;
            return (spawn, null);
        }

        /// <summary>Every tracked actor and clone whose parent is the member's source, ours included: the stand-ins must skip their own.</summary>
        public IEnumerable<(StandInActor Copy, int Source)> Copies(string name, uint world)
        {
            CopySearches++;
            if (!Sources.TryGetValue((name, world), out var source))
                return [];
            return TrackedActors.Values.Concat(Live).Where(actor => Parents.TryGetValue(actor.ObjectIndex, out var parent) && parent == source.ObjectIndex)
                .OrderBy(actor => actor.ObjectIndex).Select(actor => (actor, source.ObjectIndex)).ToArray();
        }

        /// <summary>
        /// What adopting and putting back did, as the game side does it: the copies frozen before adoption (<see cref="PreFrozen"/>) never thawed, the
        /// copies' edits (<see cref="Edited"/>) forgotten, their model transforms (the real store) back to what they had at adoption. A copy in
        /// <see cref="Unread"/> (GPose's first frame) is adopted with its freeze unknown, never toggled until it is read (once out of the set),
        /// and never thawed while still unknown.
        /// </summary>
        public readonly List<StandInActor> Adopted = [];
        public readonly List<StandInActor> Restored = [];
        public readonly List<StandInActor> Thawed = [];
        public readonly HashSet<StandInActor> PreFrozen = [];
        public readonly HashSet<StandInActor> Unread = [];
        public readonly HashSet<int> Edited = [];
        public readonly ActorTransforms Transforms = new();
        private readonly Dictionary<StandInActor, (bool? Frozen, ModelPose? Model)> kept = [];

        /// <summary>Adopted copies whose slot the game handed to another actor at the same index and address (the tracker's entry a new one).</summary>
        public readonly HashSet<StandInActor> Replaced = [];

        public StandInActor? CopyParent(StandInActor copy, string name, uint world) =>
            Sources.TryGetValue((name, world), out var source) && Parents.GetValueOrDefault(copy.ObjectIndex) == source.ObjectIndex ? source : null;

        public bool StillThere(StandInActor copy) => Tracked(copy.ObjectIndex) == copy && !Replaced.Contains(copy);

        public void Adopt(StandInActor copy)
        {
            Adopted.Add(copy);
            kept[copy] = (Unread.Contains(copy) ? null : PreFrozen.Contains(copy), Transforms.Get(copy.ObjectIndex));
        }

        public void Restore(StandInActor copy)
        {
            Restored.Add(copy);
            if (!kept.Remove(copy, out var was))
                return;
            Edited.Remove(copy.ObjectIndex);
            if (!ActorTransforms.SameValue(Transforms.Get(copy.ObjectIndex), was.Model))
                Transforms.Restore(copy.ObjectIndex, was.Model);
            if (was.Frozen == false)
                Thawed.Add(copy);
        }

        public bool Alive(StandInActor spawn) => Live.Contains(spawn);

        public bool Ready(StandInActor spawn) => Live.Contains(spawn) && (AutoReady || Settled.Contains(spawn));

        public void Delete(StandInActor spawn)
        {
            DeleteCalls++;
            if (DeleteThrows)
                throw new InvalidOperationException("delete failed");
            if (Live.Remove(spawn))
                Deleted.Add(spawn);
        }

        /// <summary>The freeze asked (<see cref="Frozen"/>), but on an adopted copy whose own freeze isn't read yet; it is read first.</summary>
        public void KeepFrozen(StandInActor actor)
        {
            if (kept.TryGetValue(actor, out var was) && was.Frozen == null)
            {
                if (Unread.Contains(actor))
                    return;
                kept[actor] = was with { Frozen = PreFrozen.Contains(actor) };
            }
            Frozen.Add(actor);
            if (!FreezeOff)
                GivenUp.Remove(actor);
        }

        public bool FreezeSettled(StandInActor actor) => !FreezeOff || GivenUp.Contains(actor);

        bool IStandInGame.Frozen(StandInActor actor) => !FreezeOff;

        public bool BodyFinal(StandInActor actor) => !NoBody;

        public void Release(StandInActor actor)
        {
            Released.Add(actor);
            kept.Remove(actor);
        }

        public bool Hide(StandInActor source, string name, uint world)
        {
            if (Gone.Contains(source))
            {
                Hidden.Remove(source);
                return false;
            }
            Hidden.Add(source);
            return true;
        }

        public void Show(StandInActor source)
        {
            if (Hidden.Remove(source))
                Shown.Add(source);
        }

        /// <summary>Each Penumbra link made (the source) or cut (null), in order.</summary>
        public readonly List<(StandInActor Spawn, StandInActor? Source)> Links = [];

        /// <summary>What a link answers: false as when Penumbra refuses it.</summary>
        public bool FollowAnswer = true;

        public bool Follow(StandInActor spawn, StandInActor source)
        {
            Links.Add((spawn, source));
            return FollowAnswer;
        }

        public void Unfollow(StandInActor spawn) => Links.Add((spawn, null));

        /// <summary>Sources Penumbra redrew, each taken once; the actors' drawn looks (a source's, a clone's), "base" for one not listed; sources not settled (being redrawn).</summary>
        public readonly HashSet<StandInActor> Redrawn = [];
        public readonly Dictionary<StandInActor, string> Looks = [];
        public readonly HashSet<StandInActor> Loading = [];

        public bool TakeRedrawn(StandInActor source) => Redrawn.Remove(source);

        public string? LookPrint(StandInActor actor) => Looks.GetValueOrDefault(actor, "base");

        public bool SourceSettled(StandInActor source) => !Loading.Contains(source);

        /// <summary>
        /// The stand-ins' drawn looks (<see cref="AppearanceScenarios.Look"/>, a human's, for one not listed), every put asked (<see cref="DressCalls"/>)
        /// and each that wrote, in order; with <see cref="DressSlips"/> a put writes but never shows (a redraw took it off at once); with
        /// <see cref="PenumbraOut"/>, or on an actor that isn't one of our clones, a put writes nothing, as the game side's.
        /// </summary>
        public readonly Dictionary<StandInActor, InstantPose.Game.ActorLook> Drawn = [];
        public readonly List<(StandInActor Actor, InstantPose.Game.LookFields Fields)> Dresses = [];
        public readonly List<StandInActor> DressCalls = [];
        public bool DressSlips, PenumbraOut;

        public InstantPose.Game.LookRead? ReadLook(StandInActor actor)
        {
            var look = Drawn.GetValueOrDefault(actor) ?? AppearanceScenarios.Look();
            return new InstantPose.Game.LookRead(look, look, true, 1, 0);
        }

        public (bool Written, InstantPose.Game.LookFields Skipped, string? Problem) Dress(StandInActor actor, InstantPose.Game.ActorLook look, InstantPose.Game.LookFields fields)
        {
            DressCalls.Add(actor);
            if (!Live.Contains(actor))
                return (false, InstantPose.Game.LookFields.None, "it isn't one of our clones.");
            if (PenumbraOut)
                return (false, InstantPose.Game.LookFields.None, "Penumbra isn't available.");
            Dresses.Add((actor, fields));
            if (!DressSlips)
            {
                Drawn[actor] = look;
                // Its look print reads the put too, as the game side's does.
                Looks[actor] = $"dressed {Dresses.Count}";
            }
            return (true, InstantPose.Game.LookFields.None, null);
        }
        public StandInActor? Tracked(int objectIndex) =>
            TrackedActors.TryGetValue(objectIndex, out var actor) ? actor : Live.Where(spawn => spawn.ObjectIndex == objectIndex).Select(spawn => (StandInActor?)spawn).FirstOrDefault();

        /// <summary>GPose ends: the game's (or the spawns') delete takes every clone, with no call from the stand-ins.</summary>
        public void EndGPose()
        {
            InGPose = false;
            Live.Clear();
        }
    }

    static readonly StandInActor BeaSource = new(12, 0x500);

    static TogetherMember Member(int id, string name, bool conflict = false, bool refused = false) =>
        new(id, id) { Hello = refused ? null : new HelloPayload("0.1.0.0", name, 40), Conflict = conflict, Refused = refused };

    static void StandInWaitsForGPose()
    {
        var world = new StandInWorld();
        world.Sources[("Bea", 40)] = BeaSource;
        var standIns = new StandIns(world, () => 0);
        var members = new[] { Member(2, "Bea") };
        standIns.Reconcile(members);
        standIns.Reconcile(members);
        Assertions.Check(world.Clones == 0 && world.Finds == 0 && standIns.StatusOf(2) is { State: StandInState.WaitingForGPose, Text: "waiting for you to enter GPose" } && standIns.Resolve("Bea", 40) == null,
            "a hello before GPose: no clone, no search, the status waits for GPose");
        world.InGPose = true;
        standIns.Reconcile(members);
        Assertions.Check(world.Clones == 1 && world.Hidden.SetEquals([BeaSource]) && standIns.IsStandIn(Other) && standIns.StatusOf(2) is { State: StandInState.Cloning, ObjectIndex: Other },
            "GPose entered: the source is cloned at once, hidden, and the clone counts as a stand-in from then on");
        Assertions.Check(standIns.MemberOf(Other) == ("Bea", 40u) && standIns.MemberOf(201) == null && standIns.MemberOf(BeaSource.ObjectIndex) == null,
            "the clone stands in for Bea of world 40 from then on (the actor list's name for it); your copy and the hidden source for no one");
        standIns.Clear();
        Assertions.Check(standIns.MemberOf(Other) == null, "Together stops: the clone stands in for no one");
    }

    /// <summary>
    /// The clone goes by itself and a new spawn of ours takes its slot at the same address before the next tick: that spawn stands in for no one
    /// (the list never shows it as the member's), and the tick that finds the clone gone leaves it alone.
    /// </summary>
    static void StandInSlotReused()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        var standIns = new StandIns(world, () => 0);
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        var clone = world.Live.Single();
        Assertions.Check(standIns.MemberOf(Other) == ("Bea", 40u), "the clone stands in for Bea");
        world.Live.Remove(clone);
        world.Parents.Remove(Other);
        var fresh = clone with { Instance = new object() };
        world.Live.Add(fresh);
        Assertions.Check(fresh.ObjectIndex == clone.ObjectIndex && fresh.Address == clone.Address && standIns.MemberOf(Other) == null && !standIns.IsStandIn(Other),
            "a new spawn in the gone clone's slot, same index and address, before the next tick: it stands in for no one");
        var deletes = world.DeleteCalls;
        standIns.Reconcile(bea);
        Assertions.Check(world.DeleteCalls == deletes && world.Live.Contains(fresh) && world.Released.Contains(clone) && standIns.MemberOf(Other) == null,
            "the tick finds the clone gone: the new spawn is left alone, never deleted nor taken as the stand-in");
    }

    static void StandInSourceRetry()
    {
        var world = new StandInWorld { InGPose = true };
        long now = 5000;
        var standIns = new StandIns(world, () => now);
        var members = new[] { Member(2, "Bea") };
        standIns.Reconcile(members);
        Assertions.Check(world.Finds == 1 && world.Clones == 0 && standIns.StatusOf(2) is { State: StandInState.NotInView, Text: "not in view" },
            "no source in view: the status says so");
        world.Sources[("Bea", 40)] = BeaSource;
        now += 500;
        standIns.Reconcile(members);
        now += 499;
        standIns.Reconcile(members);
        Assertions.Check(world.Finds == 1 && world.Clones == 0, "no new search within a second of the last");
        now += 1;
        standIns.Reconcile(members);
        Assertions.Check(world.Finds == 2 && world.Clones == 1 && standIns.StatusOf(2)!.State == StandInState.Cloning, "a second later: searched again, found, cloned");
        var world2 = new StandInWorld { InGPose = true, CloneProblem = "No free actor names left." };
        world2.Sources[("Bea", 40)] = BeaSource;
        var refused = new StandIns(world2, () => now);
        refused.Reconcile(members);
        refused.Reconcile(members);
        Assertions.Check(world2.Finds == 1 && refused.StatusOf(2) is { State: StandInState.Failed, Problem: "No free actor names left." } status && status.Text.Contains("No free actor names") &&
                         world2.Hidden.Count == 0, "a refused clone: said, nothing hidden, not tried again within the second");
        world2.CloneProblem = null;
        now += StandIns.RetryMilliseconds;
        refused.Reconcile(members);
        Assertions.Check(world2.Clones == 1 && refused.StatusOf(2)!.State == StandInState.Cloning, "and tried again a second later");
    }

    static void StandInReadyAndFrozen()
    {
        var world = new StandInWorld { InGPose = true };
        world.Sources[("Bea", 40)] = BeaSource;
        var standIns = new StandIns(world, () => 0);
        var members = new[] { Member(2, "Bea") };
        standIns.Reconcile(members);
        standIns.Reconcile(members);
        var spawn = world.Live.Single();
        Assertions.Check(standIns.Resolve("Bea", 40) == null && world.Frozen.Count == 0 && standIns.IsStandIn(Other), "drawing, not settled: nothing resolves, nothing frozen yet");
        world.Settled.Add(spawn);
        standIns.Reconcile(members);
        Assertions.Check(standIns.Resolve("Bea", 40) == null && world.Frozen.SequenceEqual([spawn]), "Ready and Settled: frozen, not resolved before its body has read final a tick");
        standIns.Reconcile(members);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && standIns.Resolve("Bea", 41) == null && standIns.Resolve("Ada", 40) == null &&
                         standIns.StatusOf(2) is { State: StandInState.Ready, Text: "ready (202)" } && world.Frozen.SequenceEqual([spawn, spawn]),
            "Ready and Settled, its body final a tick on: the character resolves to the stand-in, which is frozen");
        standIns.Reconcile(members);
        standIns.Reconcile(members);
        Assertions.Check(world.Frozen.Count == 4 && world.Frozen.All(frozen => frozen == spawn) && world.Hidden.Contains(BeaSource),
            "the freeze is asserted every tick, the source hidden again every tick");
    }

    static void StandInWaitsForFreeze()
    {
        // A clone made at GPose entry is Ready and Settled some 0.25 s after it is made, but its freeze takes only a second later: a pose applied
        // between the two is dragged by the animation.
        var world = new StandInWorld { InGPose = true, AutoReady = true, FreezeOff = true };
        world.Sources[("Bea", 40)] = BeaSource;
        long now = 0;
        var standIns = new StandIns(world, () => now);
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        var spawn = world.Live.Single();
        Assertions.Check(standIns.Resolve("Bea", 40) == null && world.Frozen.Count == 2 && world.Frozen.All(frozen => frozen == spawn) && standIns.IsStandIn(Other) &&
                         standIns.StatusOf(2) is { State: StandInState.Cloning, ObjectIndex: Other },
            "Ready and Settled, the freeze not taken: nothing resolves, the freeze asked every tick, the status still cloning");
        world.FreezeOff = false;
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == null, "the freeze taken: not resolved that tick (its body read final only from then)");
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && standIns.StatusOf(2) is { State: StandInState.Ready, Text: "ready (202)" },
            "the freeze taken, its body final a tick on: resolves");
        world.FreezeOff = true;
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && world.Frozen.Count == 5 && standIns.StatusOf(2) is { State: StandInState.Ready, Text: "ready (202)" },
            "a thaw later (a status add): still resolved, the freeze asked again, never said not frozen");
        // A scene's Replace deletes the clone: the one made again waits for its own freeze.
        world.Live.Clear();
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 2 && world.Live.Single() != spawn && standIns.Resolve("Bea", 40) == null && standIns.StatusOf(2)!.State == StandInState.Cloning,
            "a clone made again: not resolved until its own freeze takes");
        world.FreezeOff = false;
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other, "and resolved once it does (and its body a tick on)");
    }

    static void StandInFreezeGivenUp()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true, FreezeOff = true };
        world.Sources[("Bea", 40)] = BeaSource;
        var logged = new List<string>();
        var standIns = new StandIns(world, () => 0, logged.Add);
        var late = new List<(string Name, uint World)>();
        standIns.FrozeLate += (name, home) => late.Add((name, home));
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == null && standIns.StatusOf(2) is { State: StandInState.Cloning, Text: "cloning" }, "the freeze not taking: not resolved");
        var clone = world.Live.Single();
        world.GivenUp.Add(clone);
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && standIns.StatusOf(2) is { State: StandInState.Ready, NotFrozen: true, Text: "ready (202), not frozen" } && late.Count == 0,
            "the freeze given up on: resolves anyway, so poses still land (riding the animation), the status says it isn't frozen");
        world.FreezeOff = false;
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && standIns.StatusOf(2) is { State: StandInState.Ready, Text: "ready (202)" } && late.SequenceEqual([("Bea", 40u)]) &&
                         !world.GivenUp.Contains(clone) && logged.Contains("GPose Together: Bea's stand-in at 202 froze; their pose goes on it again."),
            "a toggle takes later: frozen, the status plain, the member's pose signalled to go on it again, logged");
        standIns.Reconcile(bea);
        world.FreezeOff = true;
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && standIns.StatusOf(2)!.Text == "ready (202)" && late.Count == 1,
            "signalled once; a thaw after (a status add) neither says not frozen nor signals again");
    }

    static void StandInSourceShown()
    {
        long now = 0;
        StandIns Made(StandInWorld world, TogetherMember[] members)
        {
            world.InGPose = true;
            world.AutoReady = true;
            world.Sources[("Bea", 40)] = BeaSource;
            var made = new StandIns(world, () => now);
            made.Reconcile(members);
            return made;
        }
        var bea = new[] { Member(2, "Bea") };

        var left = new StandInWorld();
        var standIns = Made(left, bea);
        Assertions.Check(left.Hidden.Contains(BeaSource), "the source is hidden while the stand-in stands");
        standIns.Reconcile([]);
        Assertions.Check(left.Deleted.Count == 1 && left.Hidden.Count == 0 && left.Shown.SequenceEqual([BeaSource]) && !standIns.IsStandIn(Other) &&
                         standIns.Resolve("Bea", 40) == null && standIns.Statuses.Count == 0, "the member leaves: the stand-in is deleted, the source shown");

        var stopped = new StandInWorld();
        standIns = Made(stopped, bea);
        standIns.Clear();
        Assertions.Check(stopped.Deleted.Count == 1 && stopped.Hidden.Count == 0 && !standIns.IsStandIn(Other), "Together stops: deleted and shown");

        var ended = new StandInWorld();
        standIns = Made(ended, bea);
        ended.EndGPose();
        standIns.Reconcile(bea);
        Assertions.Check(ended.Deleted.Count == 0 && ended.Hidden.Count == 0 && ended.Shown.Count == 1 && standIns.StatusOf(2)!.State == StandInState.WaitingForGPose &&
                         !standIns.IsStandIn(Other), "GPose ends, the clone taken with it: the source is shown though the stand-in is gone, nothing deleted twice");

        var late = new StandInWorld();
        standIns = Made(late, bea);
        late.InGPose = false;
        standIns.Reconcile(bea);
        Assertions.Check(late.Deleted.Count == 1 && late.Hidden.Count == 0, "GPose ends with the clone still there this tick: deleted and shown");

        var replaced = new StandInWorld();
        standIns = Made(replaced, bea);
        var first = replaced.Live.Single();
        replaced.Live.Clear();
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(replaced.Shown.SequenceEqual([BeaSource]) && replaced.Clones == 1 && replaced.Hidden.Count == 0 && !standIns.IsStandIn(Other) &&
                         replaced.Released.SequenceEqual([first]) && replaced.Links.Count == 0,
            "a scene's Replace deletes the clone: the source is shown, the clone released (no link call on a clone gone), and not made again in that tick");
        standIns.Reconcile(bea);
        Assertions.Check(replaced.Clones == 2 && replaced.Hidden.SetEquals([BeaSource]) && standIns.IsStandIn(Other),
            "the next tick: the source found again (it was shown), cloned again and hidden again");

        var reloaded = new StandInWorld();
        standIns = Made(reloaded, bea);
        // Frozen, its body read final once: it resolves at the next tick.
        standIns.Reconcile(bea);
        var findsBefore = reloaded.Finds;
        // Bea walks out of range and back: her character loads again at another index.
        var elsewhere = new StandInActor(40, 0x540);
        reloaded.Gone.Add(BeaSource);
        reloaded.Sources[("Bea", 40)] = elsewhere;
        var standing = reloaded.Live.Single();
        Assertions.Check(reloaded.Links.Count == 0, "the clone made: no link call from the stand-ins (the spawn links itself)");
        standIns.Reconcile(bea);
        Assertions.Check(reloaded.Hidden.Count == 0 && reloaded.Finds == findsBefore && reloaded.Live.Count == 1 && reloaded.Clones == 1 && standIns.Resolve("Bea", 40) == Other,
            "the source unloads: forgotten, nothing left to show; the stand-in stays and resolves; not looked for again within the second");
        Assertions.Check(reloaded.Links.SequenceEqual([(standing, (StandInActor?)null)]), "the source unloads: the clone's link to its index is cut");
        standIns.Reconcile(bea);
        Assertions.Check(reloaded.Links.Count == 1, "cut once only");
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(reloaded.Hidden.SetEquals([elsewhere]) && reloaded.Clones == 1, "a second later: found at its new index and hidden there, no new clone");
        Assertions.Check(reloaded.Links.SequenceEqual([(standing, (StandInActor?)null), (standing, elsewhere)]), "and the clone linked to it at its new index");
        standIns.Reconcile([]);
        Assertions.Check(reloaded.Hidden.Count == 0 && reloaded.Shown.SequenceEqual([elsewhere]) && reloaded.Links.Count == 2,
            "and that one is shown when the stand-in goes (its delete puts the link back, no call from here)");
    }

    /// <summary>
    /// The clone's link to its source: checked each second while the source stands (Penumbra may drop it by itself), and a source found again
    /// whose link Penumbra refuses left shown and looked for again a second later, taken back once the link takes.
    /// </summary>
    static void StandInLinkKept()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        long now = 0;
        var standIns = new StandIns(world, () => now);
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        var clone = world.Live.Single();
        standIns.Reconcile(bea);
        Assertions.Check(world.Links.Count == 0, "link: not checked within the clone's first second");
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(world.Links.SequenceEqual([(clone, (StandInActor?)BeaSource)]), "link: checked once a second on, against the source it stands for");
        now += StandIns.RetryMilliseconds;
        world.FollowAnswer = false;
        standIns.Reconcile(bea);
        Assertions.Check(world.Links.Count == 2 && world.Hidden.Contains(BeaSource) && standIns.Resolve("Bea", 40) == Other,
            "link: checked each second; a refusal there leaves the source hidden and the stand-in resolved, tried again next second");

        // Bea loads again at another index and Penumbra refuses the link there.
        var elsewhere = new StandInActor(40, 0x540);
        world.Gone.Add(BeaSource);
        world.Sources[("Bea", 40)] = elsewhere;
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        var finds = world.Finds;
        Assertions.Check(world.Links[^2] == (clone, null) && world.Links[^1] == (clone, elsewhere) && !world.Hidden.Contains(elsewhere),
            "link refused where the source came back: cut from the old index, and the source left shown");
        standIns.Reconcile(bea);
        Assertions.Check(world.Finds == finds && !world.Hidden.Contains(elsewhere), "not looked for again within the second");
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Finds == finds + 1 && !world.Hidden.Contains(elsewhere), "a second later: looked for and refused again, still shown");
        world.FollowAnswer = true;
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Hidden.SetEquals([elsewhere]) && world.Links[^1] == (clone, elsewhere) && world.Clones == 1,
            "the link takes: the source hidden at its new index, no new clone");
    }

    static void StandInConflictRefused()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        world.Sources[("Cid", 40)] = new StandInActor(13, 0x600);
        var standIns = new StandIns(world, () => 0);
        standIns.Reconcile([Member(2, "Bea", conflict: true), Member(3, "Cid", refused: true)]);
        Assertions.Check(world.Clones == 0 && world.Finds == 0 && standIns.StatusOf(2)!.State == StandInState.Conflict && standIns.StatusOf(3) == null &&
                         standIns.Resolve("Bea", 40) == null, "a conflicted or refused member gets no stand-in");
        standIns.Reconcile([Member(2, "Bea")]);
        standIns.Reconcile([Member(2, "Bea")]);
        standIns.Reconcile([Member(2, "Bea")]);
        Assertions.Check(world.Clones == 1 && standIns.Resolve("Bea", 40) == Other, "the conflict over: the stand-in comes (resolving once Ready and its body final, two ticks later)");
        standIns.Reconcile([Member(2, "Bea", conflict: true)]);
        Assertions.Check(world.Deleted.Count == 1 && world.Hidden.Count == 0 && standIns.Resolve("Bea", 40) == null, "a conflict after it came: deleted, the source shown");
    }

    static void StandInManualMap()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        world.Sources[("Cid", 40)] = new StandInActor(13, 0x600);
        var mine = new StandInActor(230, 0x9000);
        world.TrackedActors[230] = mine;
        world.TrackedActors[231] = new StandInActor(231, 0x9100);
        var standIns = new StandIns(world, () => 0);
        var members = new[] { Member(2, "Bea"), Member(3, "Cid") };
        world.NextIndex = Other;
        standIns.Reconcile([members[0]]);
        world.NextIndex = 203;
        standIns.Reconcile(members);
        var clone = world.Live.Single(spawn => spawn.ObjectIndex == Other);
        Assertions.Check(standIns.Map(2, 150) is { } low && low.Contains("200 to 439") && standIns.Map(2, 240) != null && standIns.Map(9, 230) != null &&
                         standIns.Map(2, 203) is { } taken && taken.Contains("Cid") && standIns.Map(2, Other) is { } own && own.Contains("own stand-in"),
            "a map is refused to an overworld index, an untracked one, an unknown member, another member's stand-in, the member's own");
        Assertions.Check(standIns.Map(2, 230) == null, "mapped by hand to the tracked actor at 230");
        standIns.Reconcile(members);
        Assertions.Check(world.Deleted.SequenceEqual([clone]) && !world.Hidden.Contains(BeaSource) && standIns.Resolve("Bea", 40) == 230 &&
                         standIns.IsStandIn(230) && !standIns.IsStandIn(Other) && world.Frozen.Contains(mine) && standIns.StatusOf(2) is { State: StandInState.Mapped, Text: "mapped (230)" },
            "the clone goes and its source shows; the character resolves to the mapped actor, which counts as a stand-in (never sent as yours) and is frozen");
        Assertions.Check(standIns.MemberOf(230) == ("Bea", 40u) && standIns.MemberOf(203) == ("Cid", 40u) && standIns.MemberOf(Other) == null,
            "the actor mapped by hand stands in for Bea, Cid's clone for Cid; Bea's deleted clone for no one");
        world.NextIndex = 204;
        Assertions.Check(standIns.Auto(2) == null, "back to auto");
        standIns.Reconcile(members);
        standIns.Reconcile(members);
        standIns.Reconcile(members);
        Assertions.Check(!world.Deleted.Contains(mine) && !standIns.IsStandIn(230) && world.Clones == 3 && standIns.Resolve("Bea", 40) is { } back && back != 230,
            "the mapped actor stays (yours) and is no stand-in any more; a new clone stands in");
        Assertions.Check(standIns.MemberOf(230) == null && standIns.MemberOf(204) == ("Bea", 40u), "back to auto: the actor mapped by hand stands in for no one, the new clone for Bea");
        standIns.Map(2, 231);
        standIns.Reconcile(members);
        world.TrackedActors.Remove(231);
        standIns.Reconcile(members);
        Assertions.Check(standIns.StatusOf(2)!.State == StandInState.Cloning || standIns.StatusOf(2)!.State == StandInState.Ready, "the mapped actor gone: back to the automatic clone");
        Assertions.Check(!world.Deleted.Any(deleted => deleted.ObjectIndex == 231), "never deleted by the stand-ins");
        // At a crowded spot 201 may hold another player's copy (yours at 200): it can be mapped. The game side never offers your copy.
        world.TrackedActors[201] = new StandInActor(201, 0x9200);
        Assertions.Check(standIns.Map(2, 201) == null, "another player's copy at 201 can be mapped");
    }

    static void StandInSceneLoadBusy()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true, Busy = true };
        world.Sources[("Bea", 40)] = BeaSource;
        long now = 0;
        var standIns = new StandIns(world, () => now);
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 0 && world.Hidden.Count == 0 && !standIns.IsStandIn(Other), "a scene load runs: no clone is made");
        world.Busy = false;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 1 && world.Hidden.SetEquals([BeaSource]), "the load done: the clone comes at the next tick");
        // A Replace deletes the clone with the load running, then waits for the slot to leave: nothing is cloned into it meanwhile.
        world.Busy = true;
        world.Live.Clear();
        for (var tick = 0; tick < 5; tick++)
        {
            now += StandIns.RetryMilliseconds;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Clones == 1 && world.Hidden.Count == 0 && standIns.Resolve("Bea", 40) == null, "the Replace's delete: the source shown, no clone while the load runs");
        world.Busy = false;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 2 && standIns.IsStandIn(Other), "the load done: made again");
    }

    static void StandInWaitsForGPoseActors()
    {
        // Bea is in view as you enter GPose: the game makes its own GPose actors (your copy at 201) some 600 ms after the start, and the game
        // side reads Busy until then.
        var world = new StandInWorld { AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        long now = 0;
        var standIns = new StandIns(world, () => now);
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        world.InGPose = true;
        world.Busy = true;
        for (var tick = 0; tick < 5; tick++)
        {
            now += 150;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Clones == 0 && world.Finds == 0 && world.Hidden.Count == 0 && !standIns.IsStandIn(Other) && standIns.Resolve("Bea", 40) == null &&
                         standIns.StatusOf(2)!.State == StandInState.NotInView, "the member there at GPose entry: no search, no clone, nothing hidden before GPose's own actors");
        world.Busy = false;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 1 && world.Hidden.SetEquals([BeaSource]) && standIns.StatusOf(2) is { State: StandInState.Cloning, ObjectIndex: Other },
            "GPose's actors there: cloned at that tick, with no second's wait");
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other, "and it resolves once Ready (and its body final a tick)");
    }

    static void StandInOutsideRangeDropped()
    {
        // A clone that lands at 199, below the GPose actors: never tracked, so never frozen nor posed.
        var world = new StandInWorld { InGPose = true, AutoReady = true, NextIndex = 199 };
        world.Sources[("Bea", 40)] = BeaSource;
        long now = 0;
        var logged = new List<string>();
        var standIns = new StandIns(world, () => now, logged.Add);
        var bea = new[] { Member(2, "Bea") };
        int Strays() => logged.Count(line => line.Contains("outside the tracked GPose actors"));
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 1 && world.Deleted is [{ ObjectIndex: 199 } stray] && world.Live.Count == 0 && world.Released.SequenceEqual([stray]) &&
                         world.Hidden.Count == 0 && world.Shown.Count == 0 && !standIns.IsStandIn(199) && standIns.Resolve("Bea", 40) == null && Strays() == 1 &&
                         standIns.StatusOf(2) is { State: StandInState.Failed, Problem: { } problem } && problem.Contains("199"),
            "a clone at 199: deleted at once, the source never hidden, the status failed and the log says why");
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 1, "not tried again within the second");
        for (var tick = 0; tick < 3; tick++)
        {
            now += StandIns.RetryMilliseconds;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Clones == 4 && world.Deleted.Count == 4 && world.Hidden.Count == 0 && Strays() == 1, "tried again each second, each deleted, logged once");
        world.NextIndex = Other;
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 5 && world.Hidden.SetEquals([BeaSource]) && standIns.Resolve("Bea", 40) == Other &&
                         standIns.StatusOf(2) is { State: StandInState.Ready, Problem: null }, "landing at 202: hidden, resolves, the problem cleared");

        // The delete of the stray clone throws: the clone stays a stand-in until it goes, and the source is never hidden behind it.
        var throws = new StandInWorld { InGPose = true, AutoReady = true, NextIndex = 199, DeleteThrows = true };
        throws.Sources[("Bea", 40)] = BeaSource;
        var failing = new StandIns(throws, () => now);
        failing.Reconcile(bea);
        Assertions.Check(throws.Live.Count == 1 && throws.Hidden.Count == 0 && failing.IsStandIn(199) && failing.Resolve("Bea", 40) == null,
            "a stray whose delete throws: kept as a stand-in, the source shown");
        now += StandIns.RetryMilliseconds;
        failing.Reconcile(bea);
        Assertions.Check(throws.Hidden.Count == 0 && throws.Frozen.Count == 0 && throws.Clones == 1, "still there a second later: tried again, still not hidden nor frozen, no new clone");
        throws.DeleteThrows = false;
        now += StandIns.RetryMilliseconds;
        failing.Reconcile(bea);
        Assertions.Check(throws.Live.Count == 0 && throws.Deleted.Count == 1 && throws.Hidden.Count == 0 && !failing.IsStandIn(199),
            "the delete works again: the stray goes, the source still shown");

        // A clone at 200 (a player character there is tracked; at a crowded spot your copy is elsewhere): kept and resolved like any other.
        var low = new StandInWorld { InGPose = true, AutoReady = true, NextIndex = 200 };
        low.Sources[("Bea", 40)] = BeaSource;
        var kept = new StandIns(low, () => now);
        kept.Reconcile(bea);
        kept.Reconcile(bea);
        kept.Reconcile(bea);
        Assertions.Check(low.Deleted.Count == 0 && low.Hidden.SetEquals([BeaSource]) && kept.Resolve("Bea", 40) == 200 && kept.IsStandIn(200),
            "a clone at 200: kept, its source hidden, and it resolves");
    }

    static void StandInDeleteThrows()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        var cidSource = new StandInActor(13, 0x600);
        world.Sources[("Cid", 40)] = cidSource;
        long now = 0;
        var logged = new List<string>();
        var standIns = new StandIns(world, () => now, logged.Add);
        var bea = Member(2, "Bea");
        var cid = Member(3, "Cid");
        var beaConflict = Member(2, "Bea", conflict: true);
        world.NextIndex = Other;
        standIns.Reconcile([bea]);
        world.NextIndex = 203;
        standIns.Reconcile([bea, cid]);
        // Cid's clone frozen, its body read final once: it resolves at the next tick.
        standIns.Reconcile([bea, cid]);
        var clone = world.Live.Single(spawn => spawn.ObjectIndex == Other);
        var cidClone = world.Live.Single(spawn => spawn.ObjectIndex == 203);
        int CidFreezes() => world.Frozen.Count(frozen => frozen == cidClone);
        int Failures() => logged.Count(line => line.Contains("failed to update"));
        world.DeleteThrows = true;
        var freezes = CidFreezes();
        standIns.Reconcile([beaConflict, cid]);
        Assertions.Check(standIns.IsStandIn(Other) && world.Hidden.SetEquals([cidSource]) && world.Shown.SequenceEqual([BeaSource]) && !world.Released.Contains(clone),
            "a delete that throws: the clone stays a stand-in (never sent as yours), its source is shown all the same");
        Assertions.Check(standIns.StatusOf(2) is { Error: "delete failed" } status && status.Text.EndsWith("(failed: delete failed)") && Failures() == 1,
            "the failure is logged and in the member's status");
        Assertions.Check(CidFreezes() == freezes + 1 && standIns.Resolve("Cid", 40) == 203, "the other member's stand-in still gets its update that tick");
        var deletes = world.DeleteCalls;
        for (var tick = 0; tick < 5; tick++)
        {
            now += 100;
            standIns.Reconcile([beaConflict, cid]);
        }
        Assertions.Check(world.DeleteCalls == deletes && CidFreezes() == freezes + 6 && Failures() == 1, "within the second: no new try, no new log, the other member updated every tick");
        now += 500;
        standIns.Reconcile([beaConflict, cid]);
        Assertions.Check(world.DeleteCalls == deletes + 1 && Failures() == 1 && standIns.StatusOf(2)!.Error != null, "a second later: tried again, still failing, not logged again");
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile([bea, cid]);
        standIns.Reconcile([bea, cid]);
        Assertions.Check(world.Clones == 2 && world.Live.SetEquals([clone, cidClone]) && standIns.Resolve("Bea", 40) == Other && standIns.StatusOf(2)!.Error == null &&
                         world.Hidden.SetEquals([BeaSource, cidSource]), "wanted again: the clone still there serves (hidden source again), no second one is made, the error cleared");
        freezes = CidFreezes();
        standIns.Reconcile([cid]);
        Assertions.Check(standIns.StatusOf(2)!.Error != null && standIns.IsStandIn(Other) && world.Hidden.SetEquals([cidSource]) && CidFreezes() == freezes + 1 && Failures() == 2,
            "Bea leaves with the delete failing: she stays listed with the error, her source shown, Cid updated; logged again as it had succeeded since");
        world.DeleteThrows = false;
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile([cid]);
        Assertions.Check(standIns.StatusOf(2) == null && world.Deleted.Contains(clone) && world.Released.Contains(clone) && !standIns.IsStandIn(Other) && Failures() == 2,
            "the delete works again a second later: her stand-in goes");
        world.DeleteThrows = true;
        var threw = false;
        try
        {
            standIns.Clear();
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }
        Assertions.Check(threw && world.Hidden.Count == 0 && world.Live.SetEquals([cidClone]), "Together stops with a delete that throws: the source is shown, the throw reaches the caller");
    }

    static void StandInReleased()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        var mine = new StandInActor(230, 0x9000);
        world.TrackedActors[230] = mine;
        long now = 0;
        var standIns = new StandIns(world, () => now);
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        var clone = world.Live.Single();
        standIns.Map(2, 230);
        standIns.Reconcile(bea);
        Assertions.Check(world.Released.SequenceEqual([clone]), "the clone deleted for a map: released (its slot's freeze record goes)");
        standIns.Auto(2);
        Assertions.Check(world.Released.SequenceEqual([clone, mine]), "the map ended: the mapped actor released");
        standIns.Reconcile(bea);
        var again = world.Live.Single();
        world.Live.Clear();
        standIns.Reconcile(bea);
        Assertions.Check(world.Released.SequenceEqual([clone, mine, again]), "a clone gone by itself: released");
        standIns.Map(2, 230);
        standIns.Reconcile([]);
        Assertions.Check(world.Released.SequenceEqual([clone, mine, again, mine]), "the member leaves while mapped: the mapped actor released");
    }

    static void StandInFreezeAll()
    {
        bool StandIn(int index) => index == Other;
        Assertions.Check(StandIns.FreezeAllToggles([(201, false), (Other, true), (230, true)], StandIn).SequenceEqual([201]),
            "freeze-all with a stand-in frozen and 201 running: only 201 is toggled (to frozen), the stand-in left alone");
        Assertions.Check(StandIns.FreezeAllToggles([(201, true), (Other, true), (230, true)], StandIn).SequenceEqual([201, 230]),
            "every other actor frozen: each is toggled free, the stand-in left frozen");
        Assertions.Check(StandIns.FreezeAllToggles([(201, false), (Other, false), (230, false)], StandIn).SequenceEqual([201, 230]),
            "none frozen: the others freeze, the stand-in never toggled");
        Assertions.Check(StandIns.FreezeAllToggles([(Other, true)], StandIn).Count == 0, "only stand-ins: nothing toggled");
    }

    /// <summary>A player whose stand-ins run on their own fake game, Ready at once, with the other player's source in view.</summary>
    static (Player Player, StandInWorld World) WithStandIns(LoopbackRelay relay, string name, int seed, Player? sees = null, bool realApply = false)
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        var player = new Player(relay, name, seed, realApply: realApply, standIns: world);
        if (sees != null)
        {
            world.Sources[(sees.Me.Name, sees.Me.World)] = BeaSource;
            player.Sees(sees);
            player.Resolver.Map.Clear();
        }
        return (player, world);
    }

    static void StandInMadeAgainReapplies()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1);
        var (b, world) = WithStandIns(relay, "Bea", 2, sees: a, realApply: true);
        var players = Lobby(relay, a, b);
        var moved = new ActorTransform(new Vector3(12, 0.5f, 9), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f), Vector3.One);
        a.Transforms.Set(You, Origin, moved);
        a.Frame();
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.6f);
        a.Gestures.End();
        Tick(players, 3);
        Assertions.Check(b.StandIns!.Resolve("Ada", 40) == Other && PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1 &&
                         b.Transforms.Get(Other) is { } first && first.Value.IsApproximately(moved) && world.Hidden.Contains(BeaSource),
            "Ada's pose and model transform land on Bea's stand-in at 202 through the real planning");
        var sent = a.Wire!.Data;
        var plans = b.PoseGame!.Plans;
        // A scene's Replace deletes the clone: the actor at 202 goes with its edits and model transform.
        world.Live.Clear();
        b.Store.ClearActor(Other);
        b.Transforms.Forget(Other);
        b.Frame();
        Assertions.Check(PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) != -1, "the stand-in gone, 202 shows the base frame again");
        // Made again once a second has passed since the last clone (every try is spaced a second apart).
        Tick(players, 12);
        Assertions.Check(world.Clones == 2 && b.StandIns.Resolve("Ada", 40) == Other && b.PoseGame.Plans > plans &&
                         PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1 && b.Transforms.Get(Other) is { } again && again.Value.IsApproximately(moved),
            "made again at the same index: the kept pose and model transform are applied again");
        Assertions.Check(a.Wire.Data == sent, "without Ada sending anything");
        world.EndGPose();
        b.Store.ClearActor(Other);
        b.Transforms.Forget(Other);
        Tick(players, 2);
        Assertions.Check(b.StandIns.Resolve("Ada", 40) == null && world.Hidden.Count == 0, "GPose ends: nothing resolves, the source is shown");
        plans = b.PoseGame.Plans;
        world.InGPose = true;
        Tick(players, 12);
        Assertions.Check(world.Clones == 3 && b.PoseGame.Plans > plans && PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1 &&
                         b.Transforms.Get(Other) is { } third && third.Value.IsApproximately(moved) && a.Wire.Data == sent,
            "the next GPose: a new stand-in with Ada's kept pose and place, still nothing asked of Ada");
        plans = b.PoseGame.Plans;
        Tick(players, 3);
        Assertions.Check(b.PoseGame.Plans == plans && b.Apply.Pending == 0, "applied once, not again every tick");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void StandInEndToEnd()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithStandIns(relay, "Ada", 1);
        var (b, bWorld) = WithStandIns(relay, "Bea", 2);
        aWorld.Sources[("Bea", 40)] = BeaSource;
        bWorld.Sources[("Ada", 40)] = new StandInActor(14, 0x700);
        var players = Lobby(relay, a, b);
        // The clones are spawns of each player's own: were they not excluded, each would be sent as theirs.
        a.Game.Owns.Add(Other);
        b.Game.Owns.Add(Other);
        Assertions.Check(a.StandIns!.Resolve("Bea", 40) == Other && b.StandIns!.Resolve("Ada", 40) == Other && !a.Game.Owned(Other) && a.Game.Owned(You),
            "each has the other's stand-in at 202, not owned");
        var sent = a.Wire!.Data;
        a.Recorder.Poses.Clear();
        b.Frame();
        b.Gestures.Begin(Key(You));
        b.TurnHand(0.5f);
        b.Gestures.End();
        Tick(players, 3);
        Assertions.Check(a.Recorder.Poses.Count > 0 && a.Recorder.Poses.All(pose => pose.Index == Other), "Bea's pose reaches Ada's stand-in of her at 202");
        Assertions.Check(a.Wire.Data == sent, $"Ada sends nothing back while Bea poses ({a.Wire.Data - sent} frames)");
        a.Feed.SendAll();
        Tick(players, 3);
        Assertions.Check(b.Apply.Pending == 0 && b.Session.Dropped(DropReason.NotOwner) == 0 && b.Session.Dropped(DropReason.Owned) == 0,
            "Ada sending all she owns (as for a newcomer): her character only, never her stand-in of Bea");
        a.Game.StandIn = null;
        a.Feed.SendAll();
        Tick(players, 3);
        Assertions.Check(b.Apply.Pending == 2, "the check can fail: with the stand-in not excluded, it goes out as an actor of Ada's, its pose and its place");
        a.Game.StandIn = a.StandIns.IsStandIn;
        var mine = new StandInActor(230, 0x9000);
        aWorld.TrackedActors[230] = mine;
        a.Game.Owns.Add(230);
        Assertions.Check(a.Game.Owned(230) && a.StandIns.Map(b.Session.You, 230) == null, "a spawn of Ada's at 230, mapped by hand to Bea");
        Tick(players, 1);
        Assertions.Check(!a.Game.Owned(230) && a.StandIns.Resolve("Bea", 40) == 230 && !aWorld.Live.Any(), "now a stand-in: no longer Ada's to send; the clone went");
        a.StandIns.Auto(b.Session.You);
        Tick(players, 2);
        Assertions.Check(a.Game.Owned(230) && !aWorld.Deleted.Contains(mine) && aWorld.Live.Count == 1, "back to auto: the spawn is Ada's again, never deleted; a clone again");
        b.Session.Leave();
        Tick([a], 2);
        Assertions.Check(aWorld.Live.Count == 1 && aWorld.Hidden.Count == 1 && a.StandIns.Statuses is [{ Held: true }],
            "Bea leaves: Ada's stand-in of her is held for her return");
        a.Now += StandIns.HoldMilliseconds;
        Tick([a], 2);
        Assertions.Check(aWorld.Live.Count == 0 && aWorld.Hidden.Count == 0 && a.StandIns.Statuses.Count == 0, "30 s on: Ada's stand-in of her goes, the source shown");
        var c = WithStandIns(relay, "Cid", 3);
        c.Player.Session.Join(a.Session.Code!, c.Player.Me);
        aWorld.Sources[("Cid", 40)] = new StandInActor(15, 0x800);
        Tick([a, c.Player], 3);
        Assertions.Check(aWorld.Live.Count == 1 && aWorld.Hidden.Count == 1, "Cid joins: his stand-in comes");
        a.Session.Leave();
        Tick([a], 1);
        Assertions.Check(aWorld.Live.Count == 0 && aWorld.Hidden.Count == 0, "Ada's lobby closes: every stand-in goes, every source shown");
        c.Player.Session.Dispose();
    }

    static void StandInGhost()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, world) = WithStandIns(relay, "Ada", 1);
        world.Sources[("Gus Ghost", 40)] = BeaSource;
        a.Session.Create(a.Me);
        Tick([a], 1);
        using var ghost = new TogetherGhost(relay.Connect(a.Session.LobbyId!), LobbyCode.Parse(a.Session.Code)!, new HelloPayload(a.Me.Plugin, "Gus Ghost", 40));
        Tick([a], 4);
        ghost.Pump();
        Assertions.Check(ghost.Joined && a.Session.Members.Count == 2 && a.Session.Members.Any(member => member.Hello?.Name == "Gus Ghost") &&
                         a.StandIns!.Resolve("Gus Ghost", 40) == Other && world.Hidden.Contains(BeaSource),
            "the ghost joins with its hello: a member here, its stand-in made");
        var bones = Enumerable.Range(0, 150).ToImmutableDictionary(i => $"j_x_{i:000}", i => new MotionTransform(new Vector3(i * 0.01f, 1, 0), Quaternion.Identity, Vector3.One));
        var pose = new PoseFile("Test", bones) { MainHand = ImmutableDictionary<string, MotionTransform>.Empty.Add("n_buki", MotionTransform.Identity) };
        a.Recorder.Poses.Clear();
        Assertions.Check(ghost.Pose(pose) == 151, "the ghost sends 151 bones");
        Tick([a], 2);
        Assertions.Check(a.Recorder.Poses is [{ Index: Other, Pose: var got }] && got.Bones.Count == 150 && got.MainHand.ContainsKey("n_buki") &&
                         PoseFixture.Near(got.Bones["j_x_042"], bones["j_x_042"]),
            "they reach the stand-in in one apply, in their slots, the values as sent (two payloads merged)");
        ghost.Model(new Vector3(3, 0, -4), 90);
        Tick([a], 2);
        Assertions.Check(a.Recorder.Models is [{ Index: Other, Value: var model }] && model.Position == new Vector3(3, 0, -4) &&
                         PoseFixture.Near(model.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)),
            "the model transform reaches it: the place, turned 90 degrees about up");
        ghost.Leave();
        Tick([a], 2);
        Assertions.Check(!ghost.Joined && a.Session.Members.Count == 1 && world.Deleted.Count == 0 && a.StandIns!.Statuses is [{ Held: true }],
            "the ghost leaves: its stand-in is held for its return");
        a.Now += StandIns.HoldMilliseconds;
        Tick([a], 2);
        Assertions.Check(world.Deleted.Count == 1 && world.Hidden.Count == 0, "30 s on: its stand-in goes, the source shown");
        a.Session.Dispose();
    }

    static readonly StandInActor BeaCopy = new(204, 0x9400);

    /// <summary>In GPose, with the game's copy of Bea at 204 (Penumbra's parent: her overworld index 12), whose draw object her overworld character lost.</summary>
    static StandInWorld WithBeaCopy()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        world.Undrawn.Add(BeaSource);
        world.TrackedActors[BeaCopy.ObjectIndex] = BeaCopy;
        world.Parents[BeaCopy.ObjectIndex] = BeaSource.ObjectIndex;
        return world;
    }

    static void StandInCopyAtEntry()
    {
        // GPose's own actors read as not there yet (Busy): that holds a clone up, not an adoption, which spawns nothing.
        var world = WithBeaCopy();
        world.Busy = true;
        var logged = new List<string>();
        var standIns = new StandIns(world, () => 0, logged.Add);
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        Assertions.Check(world.Adopted.SequenceEqual([BeaCopy]) && world.Clones == 0 && world.Finds == 0 && world.Hidden.Count == 0 && standIns.IsStandIn(BeaCopy.ObjectIndex) &&
                         standIns.Resolve("Bea", 40) == null && standIns.StatusOf(2) is { State: StandInState.Adopted, ObjectIndex: 204, Text: "copy (204), freezing" } &&
                         logged.Contains("GPose Together: Bea's GPose copy at 204 stands in (from overworld 12)."),
            "Bea's GPose copy there at entry: adopted and logged, no clone, nothing searched or hidden, a stand-in at once, not resolved before its freeze");
        world.Busy = false;
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == 204 && world.Frozen.SequenceEqual([BeaCopy, BeaCopy]) && world.Clones == 0 && world.Adopted.Count == 1 &&
                         standIns.StatusOf(2) is { State: StandInState.Adopted, Text: "copy (204)" },
            "the next ticks: frozen and settled, its body final a tick on, it resolves; no clone, adopted once");
        Assertions.Check(StandIns.FreezeAllToggles([(201, false), (204, true)], standIns.IsStandIn).SequenceEqual([201]), "freeze-all leaves the adopted copy alone");
        Assertions.Check(standIns.MemberOf(BeaCopy.ObjectIndex) == ("Bea", 40u), "the adopted copy stands in for Bea of world 40");
        world.TrackedActors.Remove(BeaCopy.ObjectIndex);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.MemberOf(BeaCopy.ObjectIndex) == null, "the copy gone: it stands in for no one");
    }

    static void StandInCopyReplacesClone()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        long now = 0;
        var standIns = new StandIns(world, () => now);
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        var clone = world.Live.Single();
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && world.Hidden.SetEquals([BeaSource]), "copy later: Bea's clone stands, resolved, her overworld character hidden");
        // The game copies her into GPose, her overworld character's draw object going to the copy; its freeze doesn't take at first.
        world.TrackedActors[BeaCopy.ObjectIndex] = BeaCopy;
        world.Parents[BeaCopy.ObjectIndex] = BeaSource.ObjectIndex;
        world.Undrawn.Add(BeaSource);
        world.FreezeOff = true;
        now += StandIns.RetryMilliseconds - 1;
        standIns.Reconcile(bea);
        Assertions.Check(world.Adopted.Count == 0 && world.Live.Contains(clone) && standIns.Resolve("Bea", 40) == Other, "within the second: no copy looked for, the clone stands");
        now += 1;
        standIns.Reconcile(bea);
        Assertions.Check(world.Deleted.SequenceEqual([clone]) && world.Released.SequenceEqual([clone]) && world.Shown.SequenceEqual([BeaSource]) && world.Hidden.Count == 0 &&
                         world.Adopted.SequenceEqual([BeaCopy]) && standIns.IsStandIn(BeaCopy.ObjectIndex) && !standIns.IsStandIn(Other) && standIns.Resolve("Bea", 40) == null,
            "a second on, the copy found: the clone deleted and released, her overworld character shown, the copy adopted, not resolved yet");
        for (var tick = 0; tick < 3; tick++)
            standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == null && world.Frozen.Count(frozen => frozen == BeaCopy) == 3 && world.Clones == 1 &&
                         standIns.StatusOf(2) is { State: StandInState.Adopted, Text: "copy (204), freezing" },
            "its freeze not taking: not resolved (the clone's settled freeze isn't carried over), the freeze asked every tick, no clone again");
        world.FreezeOff = false;
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == 204, "the freeze takes: the copy resolves (its body final a tick on)");
        world.FreezeOff = true;
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == 204 && standIns.StatusOf(2)!.Text == "copy (204)", "a thaw later (a status add): still resolved, never said not frozen");
    }

    static void StandInCopyFreezeLate()
    {
        // A venue copy adopted at GPose entry takes no toggle until its body loads (some 6 s in, measured), or not at all.
        var world = WithBeaCopy();
        world.FreezeOff = true;
        long now = 0;
        var logged = new List<string>();
        var standIns = new StandIns(world, () => now, logged.Add);
        var late = new List<(string Name, uint World)>();
        standIns.FrozeLate += (name, home) => late.Add((name, home));
        var bea = new[] { Member(2, "Bea") };
        for (var tick = 0; tick < 6; tick++)
        {
            now += 100;
            standIns.Reconcile(bea);
        }
        Assertions.Check(standIns.Resolve("Bea", 40) == null && world.Frozen.Count(frozen => frozen == BeaCopy) == 5 && world.Clones == 0 &&
                         standIns.StatusOf(2) is { State: StandInState.Adopted, Settled: false, Text: "copy (204), freezing" },
            "the copy's freeze not settling: not resolved, the freeze asked every tick, the status freezing");
        world.GivenUp.Add(BeaCopy);
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == 204 && standIns.StatusOf(2) is { State: StandInState.Adopted, Settled: true, NotFrozen: true, Text: "copy (204), not frozen" } &&
                         late.Count == 0, "given up on (its body final a tick on): resolves (poses ride its animation), the status not frozen, no clone");
        world.FreezeOff = false;
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == 204 && standIns.StatusOf(2)!.Text == "copy (204)" && late.SequenceEqual([("Bea", 40u)]) &&
                         logged.Count(line => line == "GPose Together: Bea's stand-in at 204 froze; their pose goes on it again.") == 1,
            "frozen after all: the status plain, the member's pose signalled once to go on it again");
        world.FreezeOff = true;
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == 204 && standIns.StatusOf(2)!.Text == "copy (204)" && late.Count == 1, "a thaw after: still resolved, nothing more");

        // A copy that freezes before it's given up on: resolved once frozen, nothing signalled.
        var settles = WithBeaCopy();
        settles.FreezeOff = true;
        var quiet = new StandIns(settles, () => now);
        var none = 0;
        quiet.FrozeLate += (_, _) => none++;
        quiet.Reconcile(bea);
        quiet.Reconcile(bea);
        quiet.Reconcile(bea);
        Assertions.Check(quiet.Resolve("Bea", 40) == null && quiet.StatusOf(2)!.Text == "copy (204), freezing", "freezing: not resolved");
        settles.FreezeOff = false;
        quiet.Reconcile(bea);
        quiet.Reconcile(bea);
        Assertions.Check(quiet.Resolve("Bea", 40) == 204 && quiet.StatusOf(2)!.Text == "copy (204)" && none == 0, "frozen in time: resolves, plain status, no re-apply signalled");
    }

    static void StandInCopyFreezeUnread()
    {
        var bea = new[] { Member(2, "Bea") };
        // Adopted in GPose's first frame, its own freeze unreadable: never toggled, so never thawed when put back.
        var world = WithBeaCopy();
        world.Unread.Add(BeaCopy);
        world.FreezeOff = true;
        var standIns = new StandIns(world, () => 0);
        for (var tick = 0; tick < 3; tick++)
            standIns.Reconcile(bea);
        Assertions.Check(world.Adopted.SequenceEqual([BeaCopy]) && !world.Frozen.Contains(BeaCopy) && standIns.Resolve("Bea", 40) == null &&
                         standIns.StatusOf(2)!.Text == "copy (204), freezing", "its freeze unread: not toggled, not resolved, freezing");
        standIns.Reconcile([]);
        Assertions.Check(world.Restored.SequenceEqual([BeaCopy]) && world.Thawed.Count == 0, "Bea leaves while it is still unread: put back, no thaw");

        // Read later, off: then frozen by us, so thawed when put back.
        var read = WithBeaCopy();
        read.Unread.Add(BeaCopy);
        read.FreezeOff = true;
        var later = new StandIns(read, () => 0);
        later.Reconcile(bea);
        later.Reconcile(bea);
        read.Unread.Remove(BeaCopy);
        later.Reconcile(bea);
        Assertions.Check(read.Frozen.SequenceEqual([BeaCopy]) && later.Resolve("Bea", 40) == null, "readable: its freeze read, then asked");
        read.FreezeOff = false;
        later.Reconcile(bea);
        later.Reconcile(bea);
        Assertions.Check(later.Resolve("Bea", 40) == 204, "frozen (its body final a tick on): resolves");
        later.Reconcile([]);
        Assertions.Check(read.Restored.SequenceEqual([BeaCopy]) && read.Thawed.SequenceEqual([BeaCopy]), "Bea leaves: read off before our freeze, so thawed");

        // Read later, already frozen by itself: left frozen.
        var own = WithBeaCopy();
        own.Unread.Add(BeaCopy);
        own.PreFrozen.Add(BeaCopy);
        var selfFrozen = new StandIns(own, () => 0);
        selfFrozen.Reconcile(bea);
        own.Unread.Remove(BeaCopy);
        selfFrozen.Reconcile(bea);
        selfFrozen.Reconcile([]);
        Assertions.Check(selfFrozen.Resolve("Bea", 40) == null && own.Restored.SequenceEqual([BeaCopy]) && own.Thawed.Count == 0, "read on by itself: put back still frozen");
    }

    static void StandInFrozenLateReapplies()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1);
        var (b, world) = WithStandIns(relay, "Bea", 2, sees: a);
        world.FreezeOff = true;
        var players = Lobby(relay, a, b);
        var clone = world.Live.Single();
        Assertions.Check(b.StandIns!.Resolve("Ada", 40) == null, "re-apply: the clone's freeze not taking, Ada not resolved");
        world.GivenUp.Add(clone);
        var moved = new ActorTransform(new Vector3(4, 0, 6), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f), Vector3.One);
        a.Transforms.Set(You, Origin, moved);
        a.Frame();
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.6f);
        a.Gestures.End();
        Tick(players, 3);
        Assertions.Check(b.StandIns.Resolve("Ada", 40) == Other && b.StandIns.StatusOf(a.Session.You)!.Text == "ready (202), not frozen" &&
                         b.Recorder.Poses.Count > 0 && b.Recorder.Poses.All(pose => pose.Index == Other) && b.Recorder.Models is [{ Index: Other }],
            "given up on: resolved, Ada's pose and model transform land on it (riding its animation)");
        var poses = b.Recorder.Poses.Count;
        var sent = a.Wire!.Data;
        world.FreezeOff = false;
        Tick(players, 1);
        Assertions.Check(b.Recorder.Poses.Count == poses + 1 && b.Recorder.Poses[^1].Index == Other && b.Recorder.Poses[^1].Pose.Bones.Count > 0 &&
                         b.Recorder.Models is [{ Index: Other }, { Index: Other, Value: var again }] && again.IsApproximately(moved) &&
                         b.StandIns.StatusOf(a.Session.You)!.Text == "ready (202)",
            "frozen later: Ada's kept pose and model transform applied again to the same stand-in, at once");
        Tick(players, 3);
        Assertions.Check(b.Recorder.Poses.Count == poses + 1 && b.Recorder.Models.Count == 2 && a.Wire.Data == sent && b.Apply.Pending == 0,
            "once only, and nothing asked of Ada");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void StandInOwnCloneNoCopy()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        world.Sources[("Cid", 40)] = new StandInActor(13, 0x600);
        long now = 0;
        var standIns = new StandIns(world, () => now);
        var members = new[] { Member(2, "Bea"), Member(3, "Cid") };
        world.NextIndex = Other;
        standIns.Reconcile([members[0]]);
        world.NextIndex = 203;
        standIns.Reconcile(members);
        var clone = world.Live.Single(spawn => spawn.ObjectIndex == Other);
        // A copy of Bea's that Cid is mapped to by hand.
        world.TrackedActors[230] = new StandInActor(230, 0x9000);
        world.Parents[230] = BeaSource.ObjectIndex;
        Assertions.Check(standIns.Map(3, 230) == null, "Cid mapped by hand to a copy of Bea's at 230");
        var searches = world.CopySearches;
        for (var tick = 0; tick < 5; tick++)
        {
            now += StandIns.RetryMilliseconds;
            standIns.Reconcile(members);
        }
        Assertions.Check(world.CopySearches >= searches + 5 && world.Adopted.Count == 0 && world.Live.Contains(clone) && !world.Deleted.Contains(clone) &&
                         standIns.Resolve("Bea", 40) == Other && standIns.Resolve("Cid", 40) == 230,
            "Bea's own clone (its parent her overworld index) and the actor mapped to Cid: looked for each second, neither taken for her copy");
    }

    static void StandInCopyPutBack()
    {
        long now = 0;
        var bea = new[] { Member(2, "Bea") };
        var start = new ActorTransform(new Vector3(1, 0, 2), Quaternion.Identity, Vector3.One);
        var moved = new ActorTransform(new Vector3(5, 0, 7), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f), Vector3.One);
        // Bea's copy adopted and settled, then her pose and model transform landed on it.
        (StandIns StandIns, StandInWorld World, List<string> Logged) Standing(bool frozenBefore = false)
        {
            var world = WithBeaCopy();
            if (frozenBefore)
                world.PreFrozen.Add(BeaCopy);
            var logged = new List<string>();
            var standIns = new StandIns(world, () => now, logged.Add);
            standIns.Reconcile(bea);
            standIns.Reconcile(bea);
            world.Edited.Add(BeaCopy.ObjectIndex);
            world.Transforms.Set(BeaCopy.ObjectIndex, start, moved);
            return (standIns, world, logged);
        }
        // Put back once (the model store's restores are taken).
        static bool PutBack(StandInWorld world, ActorTransform start) =>
            world.Restored.SequenceEqual([BeaCopy]) && world.Released.Contains(BeaCopy) && world.Edited.Count == 0 && world.Transforms.Get(BeaCopy.ObjectIndex) == null &&
            world.Transforms.TakeRestores() is [(204, var original)] && original == start;

        var left = Standing();
        left.StandIns.Reconcile([]);
        Assertions.Check(PutBack(left.World, start) && left.World.Thawed.SequenceEqual([BeaCopy]) && !left.StandIns.IsStandIn(204) && left.StandIns.Statuses.Count == 0 &&
                         left.Logged.Contains("GPose Together: Bea's GPose copy at 204 no longer stands in; put back as it was."),
            "Bea leaves: her copy's edits forgotten, its model transform back where it stood, the freeze we put on taken off, released, logged");
        var frozen = Standing(frozenBefore: true);
        frozen.StandIns.Reconcile([]);
        Assertions.Check(PutBack(frozen.World, start) && frozen.World.Thawed.Count == 0, "a copy frozen before adoption: put back the same, its freeze left on");
        var stopped = Standing();
        stopped.StandIns.Clear();
        Assertions.Check(PutBack(stopped.World, start) && stopped.World.Thawed.SequenceEqual([BeaCopy]) && stopped.StandIns.Statuses.Count == 0, "Together stops: put back");
        var conflicted = Standing();
        conflicted.StandIns.Reconcile([Member(2, "Bea", conflict: true)]);
        Assertions.Check(PutBack(conflicted.World, start) && conflicted.StandIns.StatusOf(2)!.State == StandInState.Conflict && conflicted.World.Clones == 0,
            "a conflict: put back, no clone");

        var (standIns, world, _) = Standing();
        var mine = new StandInActor(230, 0x9000);
        world.TrackedActors[230] = mine;
        world.Sources[("Cid", 40)] = new StandInActor(13, 0x600);
        var both = new[] { Member(2, "Bea"), Member(3, "Cid") };
        standIns.Reconcile(both);
        Assertions.Check(standIns.Map(3, 204) is { } taken && taken.Contains("stands in for Bea") && standIns.Map(2, 204) is { } own && own.Contains("own GPose copy") &&
                         world.Restored.Count == 0, "a map onto Bea's adopted copy: refused for Cid, and for Bea (it stands in already)");
        Assertions.Check(standIns.Auto(2) == null && world.Restored.Count == 0 && standIns.StatusOf(2)!.State == StandInState.Adopted, "auto on the adopted copy: it stays, nothing put back");
        Assertions.Check(standIns.Map(2, 230) == null && PutBack(world, start) && world.Thawed.SequenceEqual([BeaCopy]), "Bea mapped by hand elsewhere: her copy put back at once");
        standIns.Reconcile(both);
        Assertions.Check(standIns.Resolve("Bea", 40) == 230 && standIns.StatusOf(2)!.State == StandInState.Mapped && !standIns.IsStandIn(204) && world.Adopted.Count == 1,
            "the hand map stands in; the copy isn't adopted again meanwhile");
        standIns.Auto(2);
        standIns.Reconcile(both);
        Assertions.Check(world.Adopted.SequenceEqual([BeaCopy, BeaCopy]) && world.Restored.Count == 1 && !world.Deleted.Contains(mine) && world.Thawed.Count == 1 &&
                         standIns.StatusOf(2)!.State == StandInState.Adopted, "back to auto: the copy adopted again at once, the actor mapped by hand left as it is");
    }

    static void StandInCopyGone()
    {
        var world = WithBeaCopy();
        long now = 0;
        var logged = new List<string>();
        var standIns = new StandIns(world, () => now, logged.Add);
        var bea = new[] { Member(2, "Bea") };
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        // The copy deleted in GPose (by the plugin that made it, say): Bea's overworld character drawn again.
        world.TrackedActors.Remove(BeaCopy.ObjectIndex);
        world.Undrawn.Clear();
        now += 100;
        standIns.Reconcile(bea);
        Assertions.Check(world.Restored.Count == 0 && world.Released.SequenceEqual([BeaCopy]) && !standIns.IsStandIn(204) && world.Clones == 1 && world.Hidden.SetEquals([BeaSource]) &&
                         standIns.StatusOf(2)!.State == StandInState.Cloning && logged.Contains("GPose Together: Bea's GPose copy at 204 went; back to the clone."),
            "the copy gone: released with nothing put back, logged, and back on the clone at once");
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(standIns.Resolve("Bea", 40) == Other, "the clone resolves (its body final a tick on)");

        // GPose ends: the copy goes with GPose's actors.
        var ended = WithBeaCopy();
        var endLog = new List<string>();
        var gone = new StandIns(ended, () => now, endLog.Add);
        gone.Reconcile(bea);
        gone.Reconcile(bea);
        ended.EndGPose();
        ended.TrackedActors.Clear();
        gone.Reconcile(bea);
        Assertions.Check(ended.Restored.Count == 0 && ended.Released.SequenceEqual([BeaCopy]) && !gone.IsStandIn(204) && ended.Clones == 0 &&
                         gone.StatusOf(2)!.State == StandInState.WaitingForGPose && endLog.Contains("GPose Together: GPose ended; Bea's GPose copy at 204 no longer stands in.") &&
                         !endLog.Any(line => line.Contains("back to the clone")), "GPose ends: the copy released with nothing put back, waiting for GPose, logged as GPose's end");

        // The copy's slot handed to another actor at the same index and address (no copy of Bea's): the copy gone, its successor never put back.
        StandInWorld Replaced(out StandIns standing)
        {
            var world = WithBeaCopy();
            standing = new StandIns(world, () => now);
            standing.Reconcile(bea);
            standing.Reconcile(bea);
            world.Replaced.Add(BeaCopy);
            world.Parents.Remove(BeaCopy.ObjectIndex);
            world.Undrawn.Clear();
            return world;
        }
        var reused = Replaced(out var replacedStandIns);
        replacedStandIns.Reconcile(bea);
        Assertions.Check(reused.Restored.Count == 0 && reused.Released.SequenceEqual([BeaCopy]) && !replacedStandIns.IsStandIn(204) && reused.Clones == 1 &&
                         replacedStandIns.StatusOf(2)!.State == StandInState.Cloning, "the copy's slot reused at its address: released, nothing put back on the new occupant, back on the clone");
        var reusedLeft = Replaced(out var leftStandIns);
        leftStandIns.Reconcile([]);
        Assertions.Check(reusedLeft.Restored.Count == 0 && reusedLeft.Released.SequenceEqual([BeaCopy]) && leftStandIns.Statuses.Count == 0,
            "Bea leaves the tick her copy's slot was reused: released, nothing put back");
        var reusedMapped = Replaced(out var mappedStandIns);
        reusedMapped.TrackedActors[230] = new StandInActor(230, 0x9000);
        Assertions.Check(mappedStandIns.Map(2, 230) == null && reusedMapped.Restored.Count == 0 && reusedMapped.Released.SequenceEqual([BeaCopy]),
            "a map by hand elsewhere after the slot was reused: released, nothing put back");
    }
}
