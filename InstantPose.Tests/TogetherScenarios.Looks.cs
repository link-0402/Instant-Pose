using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together's own looks (gpose-together-map section 3.11, own looks): the <c>look</c> payload's round trip and its withdrawal, your look
/// sent only when it changes, never from a read mid-redraw, after the welcome and to each newcomer alone, withdrawn out of GPose (no newcomer
/// gets it then) and sent again on the way back, a look on another member's character dropped; on the stand-ins, a member's look put on their
/// clone only where it differs, once per look and clone (an equal one sent again changes nothing), what needs a redraw left off and said once,
/// put again when the clone loses it, given up on after three puts that wrote (a Penumbra outage counts none), put on the new clone a refresh
/// makes, never a refresh for itself, on a separate clone for an adopted copy, and a withdrawn one taken off by making the clone again. And the refresh fixes:
/// none while the member is held or the connection is made again, a look change the clone caught up on called off, a redraw heard while the
/// source was away forgotten, and a light on a stand-in's bone kept on every client through a refresh.
/// </summary>
internal static partial class TogetherScenarios
{
    static void RunLooks()
    {
        Scenarios.Run(LookCodecRoundTrip);
        Scenarios.Run(LookFeedOnChange);
        Scenarios.Run(LookPlanInPlace);
        Scenarios.Run(LookJoinAndNewcomer);
        Scenarios.Run(LookWithdrawn);
        Scenarios.Run(LookPutOnce);
        Scenarios.Run(LookPutAgain);
        Scenarios.Run(LookPenumbraOut);
        Scenarios.Run(LookThroughRefresh);
        Scenarios.Run(LookNeverOnCopy);
        Scenarios.Run(LookOnCopyLifecycle);
        Scenarios.Run(StandInRefreshHeld);
        Scenarios.Run(StandInRefreshCaughtUp);
        Scenarios.Run(StandInRefreshSourceAway);
        Scenarios.Run(StandInRefreshKeepsLinks);
    }

    /// <summary>The typical look with gear slot <paramref name="slot"/> set to model <paramref name="id"/>, as an export writes it.</summary>
    static CharaFile LookWith(int slot, ushort id, string? nickname = null)
    {
        var look = AppearanceScenarios.Look();
        var gear = (LookGear[])look.Gear.Clone();
        gear[slot] = new LookGear(id, 1, 0, 0);
        return CharaFiles.From(look with { Gear = gear }, new Dictionary<HeldField, Vector4>(), nickname);
    }

    /// <summary>The look as another client gets it: a new object, through the codec.</summary>
    static CharaFile ViaCodec(CharaFile look) => ((LookPayload)TogetherCodec.Decode(TogetherCodec.Encode(new LookPayload(Guid.NewGuid(), look)))!).Look!;

    const string LookSent = "GPose Together: your look changed; sent to the lobby.";
    const string LookWithdrawnLine = "GPose Together: your look withdrawn (out of GPose).";

    static void LookCodecRoundTrip()
    {
        var id = Guid.NewGuid();
        var look = LookWith(1, 777);
        var bytes = TogetherCodec.Encode(new LookPayload(id, look));
        Assertions.Check(TogetherCodec.Decode(bytes) is LookPayload back && back.Actor == id && back.Look is { } file && CharaFiles.Write(file) == CharaFiles.Write(look),
            "look: the payload comes back with its actor and the same file");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new LookPayload(id, null))) is LookPayload { Look: null } gone && gone.Actor == id,
            "look: a withdrawal (no file) comes back as one");
        var broken = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("\"chara\":", "\"chara\":5,\"other\":"));
        Assertions.Check(TogetherCodec.Decode(broken) is not LookPayload, "look: one whose file isn't one is no look, nor a withdrawal");
    }

    static void LookFeedOnChange()
    {
        long now = 0;
        var away = false;
        CharaFile? mine = LookWith(1, 777, "Ada");
        var feed = new LookFeed(() => mine, () => away, () => now);
        CharaFile? Next() => feed.Take(out var look) ? look ?? throw new InvalidOperationException("a withdrawal") : null;
        Assertions.Check(Next() is { Nickname: null, Held.Count: 0 } first && feed.Current == first, "feed: the first read hands the look out, no nickname nor colours");
        Assertions.Check(!feed.Take(out _), "feed: not read again within the second");
        now += LookFeed.ReadMilliseconds;
        Assertions.Check(!feed.Take(out _), "feed: the same look a second on: nothing");
        mine = mine with { Nickname = "Someone" };
        now += LookFeed.ReadMilliseconds;
        Assertions.Check(!feed.Take(out _), "feed: only the nickname changed: nothing");
        mine = LookWith(1, 778);
        now += LookFeed.ReadMilliseconds;
        Assertions.Check(Next() is { } changed && changed.Look.Gear[1].Id == 778, "feed: a new look: handed out");
        feed.Reset();
        Assertions.Check(Next() is { } again && again.Look.Gear[1].Id == 778, "feed: after a reset (a welcome), the same look handed out once more at once");
        mine = null;
        now += LookFeed.ReadMilliseconds;
        Assertions.Check(!feed.Take(out _) && feed.Current?.Look.Gear[1].Id == 778, "feed: a read that can't be made (mid-redraw): skipped, nothing withdrawn");
        away = true;
        now += LookFeed.ReadMilliseconds;
        Assertions.Check(feed.Take(out var withdrawn) && withdrawn == null && feed.Current == null, "feed: away (out of GPose): withdrawn once, none kept for newcomers");
        now += LookFeed.ReadMilliseconds;
        Assertions.Check(!feed.Take(out _), "feed: still away: not withdrawn again");
        away = false;
        mine = LookWith(1, 778);
        now += LookFeed.ReadMilliseconds;
        Assertions.Check(Next() is { } back && back.Look.Gear[1].Id == 778 && feed.Current == back, "feed: back in GPose: the same look handed out again");
    }

    static void LookPlanInPlace()
    {
        var plain = AppearanceScenarios.Look();
        var drawn = new LookRead(plain, plain, true, 1, 0);
        var customize = (byte[])plain.Customize.Clone();
        customize[ActorLook.Face]++;
        customize[LookFiles.Hairstyle]++;
        var weapons = (LookWeapon[])plain.Weapons.Clone();
        weapons[0] = new LookWeapon(3001, 1, 1, 0, 0);
        var file = CharaFiles.From(plain with { Customize = customize, Weapons = weapons }, new Dictionary<HeldField, Vector4>(), null);
        var (put, skipped) = StandInLooks.Plan(file, drawn);
        Assertions.Check(put == LookBits.CustomizeByte(LookFiles.Hairstyle) && skipped == (LookBits.CustomizeByte(ActorLook.Face) | LookBits.WeaponSlot(0)),
            $"plan: the hairstyle goes in place, the face (a redraw) and the weapon (DrawData) left off ({ActorLook.Describe(put)} / {ActorLook.Describe(skipped)})");
        customize[ActorLook.Race] = (byte)(customize[ActorLook.Race] == 1 ? 2 : 1);
        (put, skipped) = StandInLooks.Plan(CharaFiles.From(plain with { Customize = customize }, new Dictionary<HeldField, Vector4>(), null), drawn);
        Assertions.Check(put == LookFields.None && (skipped & LookFields.Customize) == skipped && (skipped & LookBits.CustomizeByte(LookFiles.Hairstyle)) != 0,
            "plan: another race: the customize left off whole, its hairstyle too");
        (put, skipped) = StandInLooks.Plan(LookWith(3, 900), drawn with { Human = false });
        Assertions.Check(put == LookFields.None && skipped == LookBits.GearSlot(3), "plan: a stand-in not drawn as a human: nothing goes on");
    }

    static void LookJoinAndNewcomer()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var adaLook = LookWith(1, 777, "Ada");
        var a = new Player(relay, "Ada", 1, look: () => adaLook);
        var (b, bWorld) = WithStandIns(relay, "Bea", 2, sees: a);
        // The look payloads each player takes in.
        var heard = new Dictionary<string, int> { ["Bea"] = 0, ["Cat"] = 0 };
        b.Session.LookReceived += (_, _, _) => heard["Bea"]++;
        var players = Lobby(relay, a, b);
        Tick(players, 10);
        Assertions.Check(b.StandIns!.Resolve("Ada", 40) == Other && bWorld.Dresses.SequenceEqual([(bWorld.Live.Single(), LookBits.GearSlot(1))]),
            "join: Ada's look reaches Bea and goes on her stand-in, the one gear slot that differs");
        Assertions.Check(a.Logs.Count(line => line == LookSent) == 1, "join: Ada's look read and sent once");
        var bHeard = heard["Bea"];
        var (c, cWorld) = WithStandIns(relay, "Cat", 3, sees: a);
        c.Session.LookReceived += (_, _, _) => heard["Cat"]++;
        c.Session.Join(a.Session.Code!, c.Me);
        players = [a, b, c];
        Tick(players, 12);
        Assertions.Check(c.StandIns!.Resolve("Ada", 40) == Other && cWorld.Dresses.Count == 1 && heard["Cat"] == 1 && a.Logs.Count(line => line == LookSent) == 1,
            "newcomer: Cat gets Ada's look once, with no change of hers");
        Assertions.Check(heard["Bea"] == bHeard && bWorld.Dresses.Count == 1, $"newcomer: sent to Cat alone: Bea took no look meanwhile ({heard["Bea"] - bHeard})");
        adaLook = LookWith(1, 778);
        Tick(players, 12);
        Assertions.Check(a.Logs.Count(line => line == LookSent) == 2 && bWorld.Dresses.Count == 2 && cWorld.Dresses.Count == 2 && heard["Bea"] == bHeard + 1 && heard["Cat"] == 2,
            "a new look of Ada's: sent once to both, put on both stand-ins");
        var drops = a.Session.Dropped(DropReason.NotOwner);
        b.Session.Send(new LookPayload(a.Character, LookWith(2, 5)));
        Tick(players, 3);
        Assertions.Check(a.Session.Dropped(DropReason.NotOwner) == drops + 1 && cWorld.Dresses.Count == 2,
            "a look from Bea naming Ada's character: dropped, put on nothing");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>
    /// Ada leaves GPose: her look is withdrawn, Bea drops it and her clone is made again (back to the source's look); Cat, joining meanwhile,
    /// gets nothing stale; back in GPose, Ada's look goes to both again.
    /// </summary>
    static void LookWithdrawn()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var away = false;
        var adaLook = LookWith(1, 777);
        var a = new Player(relay, "Ada", 1, look: () => adaLook, away: () => away);
        var (b, bWorld) = WithStandIns(relay, "Bea", 2, sees: a);
        var players = Lobby(relay, a, b);
        Tick(players, 10);
        Assertions.Require(bWorld.Dresses.Count == 1 && bWorld.Clones == 1, "withdraw: Ada's look on Bea's stand-in");
        var first = bWorld.Live.Single();
        away = true;
        Tick(players, 10);
        Assertions.Check(a.Logs.Count(line => line == LookWithdrawnLine) == 1, "withdraw: Ada out of GPose: her look withdrawn once");
        Assertions.Check(bWorld.Clones == 2 && !bWorld.Live.Contains(first) && b.StandIns!.Resolve("Ada", 40) == Other && bWorld.Dresses.Count == 1,
            "withdraw: Bea's clone made again at once, back on its source's look, nothing put on it");
        var (c, cWorld) = WithStandIns(relay, "Cat", 3, sees: a);
        var catHeard = 0;
        c.Session.LookReceived += (_, _, _) => catHeard++;
        c.Session.Join(a.Session.Code!, c.Me);
        players = [a, b, c];
        Tick(players, 12);
        Assertions.Check(c.StandIns!.Resolve("Ada", 40) == Other && catHeard == 0 && cWorld.Dresses.Count == 0, "withdraw: Cat joins meanwhile: no stale look for her");
        away = false;
        Tick(players, 12);
        Assertions.Check(bWorld.Dresses.Count == 2 && bWorld.Dresses[1].Actor == bWorld.Live.Single() && cWorld.Dresses.Count == 1 &&
                         a.Logs.Count(line => line == LookSent) == 2 && bWorld.Clones == 2,
            "withdraw: Ada back in GPose: her look sent again, on both stand-ins, nothing made again");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void LookPutOnce()
    {
        long now = 0;
        var (world, standIns, bea, logged) = Refreshing(() => now);
        var clone = world.Live.Single();
        var look = LookWith(2, 900);
        standIns.Look("Bea", 40, look);
        standIns.Reconcile(bea);
        Assertions.Check(world.Dresses.SequenceEqual([(clone, LookBits.GearSlot(2))]) && world.Drawn[clone].Gear[2].Id == 900,
            "put: Bea's look goes on her resolved clone, only the slot that differs");
        Assertions.Check(logged.Count(line => line.StartsWith("GPose Together: member 2's look put on their stand-in at 202")) == 1, "put: one line, by member id");
        for (var tick = 0; tick < 50; tick++)
        {
            now += 100;
            standIns.Reconcile(bea);
        }
        standIns.Look("Bea", 40, ViaCodec(look));
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Dresses.Count == 1 && world.DressCalls.Count == 1,
            "put: once: the clone shows it, nothing put again (the same look sent again, a new object through the codec, neither)");
        standIns.Look("Bea", 40, CharaFiles.From(world.Drawn[clone], new Dictionary<HeldField, Vector4>(), null));
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Dresses.Count == 1, "put: a new look the clone already shows: nothing put");
        var odd = AppearanceScenarios.Look();
        var customize = (byte[])odd.Customize.Clone();
        customize[ActorLook.Race] = (byte)(customize[ActorLook.Race] == 1 ? 2 : 1);
        var weapons = (LookWeapon[])odd.Weapons.Clone();
        weapons[0] = new LookWeapon(3001, 1, 1, 0, 0);
        var gear = (LookGear[])odd.Gear.Clone();
        gear[4] = new LookGear(55, 1, 0, 0);
        standIns.Look("Bea", 40, CharaFiles.From(odd with { Customize = customize, Weapons = weapons, Gear = gear }, new Dictionary<HeldField, Vector4>(), null));
        for (var tick = 0; tick < 5; tick++)
        {
            now += StandIns.RetryMilliseconds;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Dresses.Count == 2 && world.Dresses[1].Fields == (LookBits.GearSlot(2) | LookBits.GearSlot(4)) &&
                         logged.Count(line => line.Contains("Race, MainHand left off their stand-in at 202")) == 1,
            $"put: another race and weapon: the gear put once, the race and weapon left off, said once ({string.Join(" | ", logged.Where(line => line.Contains("left off")))})");
    }

    static void LookPutAgain()
    {
        long now = 0;
        var (world, standIns, bea, logged) = Refreshing(() => now);
        var clone = world.Live.Single();
        var look = LookWith(2, 900);
        standIns.Look("Bea", 40, look);
        standIns.Reconcile(bea);
        Assertions.Require(world.Dresses.Count == 1, "again: put once");
        // A redraw gives the clone its source's look again.
        world.Drawn.Remove(clone);
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Dresses.Count == 2 && world.Drawn[clone].Gear[2].Id == 900, "again: the clone lost it (a redraw): put again at the next read");
        world.Drawn.Remove(clone);
        world.DressSlips = true;
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        // The same look sent again meanwhile (a reconnect's resend): the puts made stay counted.
        standIns.Look("Bea", 40, ViaCodec(look));
        for (var tick = 0; tick < 8; tick++)
        {
            now += StandIns.RetryMilliseconds;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Dresses.Count == StandIns.DressTries + 3 && logged.Count(line => line.Contains("didn't hold") && line.Contains("member 2")) == 1,
            $"slips: a put that never holds is tried {StandIns.DressTries} times a second apart (an equal look sent again resets nothing), then less often, said once ({world.Dresses.Count})");
        world.DressSlips = false;
        standIns.Look("Bea", 40, LookWith(3, 901));
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Dresses.Count == StandIns.DressTries + 4, "slips: a new look is tried at once");
        // Redraws a while apart: each time the look held in between, so none counts against the next.
        for (var redraw = 1; redraw <= 5; redraw++)
        {
            for (var held = 0L; held <= StandIns.DressHeldMilliseconds; held += StandIns.RetryMilliseconds)
            {
                now += StandIns.RetryMilliseconds;
                standIns.Reconcile(bea);
            }
            world.Drawn.Remove(clone);
            now += StandIns.RetryMilliseconds;
            standIns.Reconcile(bea);
            Assertions.Check(world.Dresses.Count == StandIns.DressTries + 4 + redraw && world.Drawn[clone].Gear[3].Id == 901, $"redraw {redraw}: the look goes on again at the next read");
        }
    }

    /// <summary>Penumbra out for 5 s: the puts write nothing and count no try, said once; back, the look goes on.</summary>
    static void LookPenumbraOut()
    {
        long now = 0;
        var (world, standIns, bea, logged) = Refreshing(() => now);
        var clone = world.Live.Single();
        world.PenumbraOut = true;
        standIns.Look("Bea", 40, LookWith(2, 900));
        standIns.Reconcile(bea);
        for (var tick = 0; tick < 5; tick++)
        {
            now += StandIns.RetryMilliseconds;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Dresses.Count == 0 && world.DressCalls.Count == 6 && logged.Count(line => line.Contains("couldn't be put on their stand-in at 202 yet")) == 1 &&
                         logged.All(line => !line.Contains("didn't hold")),
            $"outage: six tries over 5 s wrote nothing, said once, not given up on ({world.DressCalls.Count} tries)");
        world.PenumbraOut = false;
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        Assertions.Check(world.Dresses.Count == 1 && world.Drawn[clone].Gear[2].Id == 900, "outage over: the look goes on at the next read");
    }

    static void LookThroughRefresh()
    {
        long now = 0;
        var (world, standIns, bea, logged) = Refreshing(() => now);
        var first = world.Live.Single();
        standIns.Look("Bea", 40, LookWith(2, 900));
        standIns.Reconcile(bea);
        for (var tick = 0; tick < 50; tick++)
        {
            now += 100;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Clones == 1 && world.Dresses.Count == 1 && logged.All(line => line != Refreshed),
            "held look: the clone reads otherwise than its source now, but no refresh for it");
        world.Redrawn.Add(BeaSource);
        for (var tick = 0; tick < 25; tick++)
        {
            now += 100;
            standIns.Reconcile(bea);
        }
        var second = world.Live.Single();
        Assertions.Check(world.Clones == 2 && second != first && standIns.Resolve("Bea", 40) == Other && world.Dresses.Count == 2 && world.Dresses[1].Actor == second &&
                         world.Drawn[second].Gear[2].Id == 900,
            "refresh: the clone made again for a redraw at its source gets Bea's look once it resolves");
    }

    /// <summary>
    /// A clone of the adopted copy takes the look. When the copy goes, an overworld clone takes over.
    /// </summary>
    static void LookNeverOnCopy()
    {
        long now = 0;
        var world = WithBeaCopy();
        var logged = new List<string>();
        var standIns = new StandIns(world, () => now, logged.Add);
        var bea = new[] { Member(2, "Bea") };
        for (var tick = 0; tick < 3; tick++)
            standIns.Reconcile(bea);
        Assertions.Require(standIns.Resolve("Bea", 40) == BeaCopy.ObjectIndex, "copy: Bea's GPose copy stands in");
        standIns.Look("Bea", 40, LookWith(1, 777));
        for (var tick = 0; tick < 5; tick++)
        {
            now += StandIns.RetryMilliseconds;
            standIns.Reconcile(bea);
        }
        var first = world.Live.Single();
        Assertions.Check(world.Dresses.SequenceEqual([(first, LookBits.GearSlot(1))]) && world.Hidden.SetEquals([BeaCopy]) &&
                         world.Parents[first.ObjectIndex] == BeaSource.ObjectIndex && standIns.Resolve("Bea", 40) == first.ObjectIndex &&
                         standIns.CoveredCopy(BeaCopy.ObjectIndex) && standIns.IsStandIn(first.ObjectIndex),
            "copy: only the owned clone gets dressed and it follows Bea's overworld identity");
        // The copy goes, and her overworld character has its draw object back: a clone stands in again.
        world.TrackedActors.Remove(BeaCopy.ObjectIndex);
        world.Parents.Remove(BeaCopy.ObjectIndex);
        world.Undrawn.Remove(BeaSource);
        for (var tick = 0; tick < 5; tick++)
        {
            now += 100;
            standIns.Reconcile(bea);
        }
        Assertions.Check(standIns.Resolve("Bea", 40) == Other && world.Deleted.SequenceEqual([first]) && world.Hidden.SetEquals([BeaSource]) &&
                         world.Dresses.Count == 2 && world.Dresses[1].Actor == world.Live.Single() && world.DressCalls.All(actor => actor != BeaCopy),
            "copy: back on a clone, her look goes on it");
    }

    static void LookOnCopyLifecycle()
    {
        long now = 0;
        var world = WithBeaCopy();
        var standIns = new StandIns(world, () => now);
        var bea = new[] { Member(2, "Bea") };
        void Step()
        {
            now += StandIns.RetryMilliseconds;
            for (var tick = 0; tick < 5; tick++)
                standIns.Reconcile(bea);
        }
        var original = AppearanceScenarios.Look();
        var matching = CharaFiles.From(original, new Dictionary<HeldField, Vector4>(), null);
        standIns.Look("Bea", 40, matching);
        Step();
        Assertions.Check(world.Clones == 0 && standIns.Resolve("Bea", 40) == 204, "copy: no extra actor for matching looks");
        world.CloneProblem = "out of slots";
        standIns.Look("Bea", 40, LookWith(1, 777));
        Step();
        Assertions.Check(world.Hidden.Count == 0 && world.DressCalls.Count == 0 && standIns.Resolve("Bea", 40) == 204,
            "copy: no room, leave the original visible and untouched");
        world.CloneProblem = null;
        world.AutoReady = false;
        Step();
        var clone = world.Live.Single();
        Assertions.Check(world.Hidden.Count == 0 && world.DressCalls.Count == 0, "copy: visible until the clone draws");
        world.AutoReady = true;
        Step();
        standIns.Look("Bea", 40, ViaCodec(LookWith(1, 778)));
        Step();
        Assertions.Check(world.Clones == 1 && world.Dresses.Count == 2 && world.Drawn[clone].Gear[1].Id == 778 &&
                         world.DressCalls.All(actor => actor == clone), "copy: further edits update the same clone");
        standIns.Look("Bea", 40, matching);
        Step();
        Assertions.Check(world.Hidden.Count == 0 && world.Live.Count == 0 && standIns.Resolve("Bea", 40) == 204,
            "copy: a matching look gives the member back their original copy");
        standIns.Look("Bea", 40, LookWith(1, 779));
        Step();
        standIns.Look("Bea", 40, null);
        Step();
        Assertions.Check(world.Deleted.Count == 2 && world.Hidden.Count == 0 && standIns.Resolve("Bea", 40) == 204,
            "copy: withdrawal restores the copy without remaking anything");
        standIns.Look("Bea", 40, LookWith(1, 780));
        Step();
        world.Redrawn.Add(BeaSource);
        Step();
        Step();
        Step();
        Assertions.Check(world.Clones == 4 && world.Drawn[world.Live.Single()].Gear[1].Id == 780 && world.Hidden.SetEquals([BeaCopy]),
            "copy: a redraw on the synced parent loads the new files and keeps the member's gear");
        standIns.Clear();
        Assertions.Check(world.Deleted.Count == 4 && world.Hidden.Count == 0 && world.Restored.SequenceEqual([BeaCopy]),
            "copy: stopping restores the original adoption once and leaves no clone");
    }

    /// <summary>A refresh due while the member is held (they left, or the connection is being made again) waits until they are back.</summary>
    static void StandInRefreshHeld()
    {
        long now = 0;
        var (world, standIns, bea, _) = Refreshing(() => now);
        world.Redrawn.Add(BeaSource);
        for (var tick = 0; tick < 30; tick++)
        {
            now += 100;
            standIns.Reconcile([], hold: true);
        }
        Assertions.Check(world.Clones == 1 && standIns.StatusOf(2)!.Held, "held: Bea left, her stand-in held: not made again for the redraw");
        now += 100;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 2, "held: back: made again at once");
        world.Redrawn.Add(BeaSource);
        for (var tick = 0; tick < 30; tick++)
        {
            now += 100;
            standIns.Hold();
        }
        Assertions.Check(world.Clones == 2, "reconnecting: not made again meanwhile");
        now += 100;
        standIns.Reconcile(bea);
        Assertions.Check(world.Clones == 3, "reconnecting: back: made again");
    }

    /// <summary>A look change at the source that the clone shows too before the wait is over (Glamourer caught it up): called off.</summary>
    static void StandInRefreshCaughtUp()
    {
        long now = 0;
        var (world, standIns, bea, _) = Refreshing(() => now);
        var clone = world.Live.Single();
        world.Looks[BeaSource] = "new outfit";
        now += StandIns.RetryMilliseconds;
        standIns.Reconcile(bea);
        world.Looks[clone] = "new outfit";
        for (var tick = 0; tick < 40; tick++)
        {
            now += 100;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Clones == 1, "caught up: the clone shows the change too by the time it is due: not made again");
    }

    /// <summary>A redraw Penumbra heard at the source's index while the character was away is forgotten when it is found again.</summary>
    static void StandInRefreshSourceAway()
    {
        long now = 0;
        var (world, standIns, bea, _) = Refreshing(() => now);
        world.Gone.Add(BeaSource);
        now += 100;
        standIns.Reconcile(bea);
        world.Redrawn.Add(BeaSource);
        world.Gone.Remove(BeaSource);
        for (var tick = 0; tick < 40; tick++)
        {
            now += 100;
            standIns.Reconcile(bea);
        }
        Assertions.Check(world.Clones == 1 && world.Hidden.Contains(BeaSource), "away: found again and hidden, the redraw heard meanwhile not taken for its own");
    }

    /// <summary>
    /// Over the loopback relay, scenes on: Ada's light on her own hand, followed on Bea's stand-in of her; Bea's clone made again for a redraw at
    /// its source (its old actor's links dropped there): the link carried meanwhile, so nothing is sent and it stays on for Ada, and back on the
    /// new clone's hand once it resolves.
    /// </summary>
    static void StandInRefreshKeepsLinks()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1, scene: true);
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Ada", 40)] = BeaSource;
        var b = new Player(relay, "Bea", 2, scene: true, standIns: world);
        var players = Lobby(relay, a, b);
        Tick(players, 5);
        Assertions.Require(b.StandIns!.Resolve("Ada", 40) == Other, "links: Ada's stand-in resolved on Bea's side");
        var light = a.Rig().AddLight();
        Assertions.Require(a.Rig().Links.Attach(BoneLinkTarget.Light(light), SceneRig.Actor(You), "j_te_r") == null, "links: Ada's light on her hand");
        Tick(players, 15);
        var target = BoneLinkTarget.Light(b.Rig().LightOf(a.Rig().Sync.Owners(SceneKind.Light).Keys.Single()));
        Assertions.Require(b.Rig().Links.Find(target) is { } on && on.Link.Actor == SceneRig.Actor(Other), "links: on Bea's side, on her stand-in's hand");
        var sent = b.Wire!.Data;
        world.Redrawn.Add(BeaSource);
        var gone = false;
        for (var round = 0; round < 30; round++)
        {
            Tick(players, 1);
            // The tracker's word that the old clone went, as PoseSession passes it on.
            if (!gone && world.Deleted.Count == 1)
            {
                gone = true;
                b.Rig().Links.ActorGone(Other);
            }
        }
        Assertions.Check(gone && world.Clones == 2 && b.StandIns.Resolve("Ada", 40) == Other, "links: Bea's clone made again and resolved");
        Assertions.Check(a.Rig().Links.Find(BoneLinkTarget.Light(light)) != null && b.Wire.Data == sent,
            $"links: nothing sent for the light meanwhile, so it stays on Ada's hand ({b.Wire.Data - sent} frames)");
        Assertions.Check(b.Rig().Links.Find(target) is { } back && back.Link.Actor == SceneRig.Actor(Other) && back.Link.Bone == "j_te_r",
            "links: back on the new clone's hand on Bea's side");
        foreach (var player in players)
            player.Session.Dispose();
    }
}
