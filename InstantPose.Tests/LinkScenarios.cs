using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.Assertions;

namespace InstantPose.Tests;

/// <summary>
/// The plugin panels and the route (P7.8, <see cref="ActorLinks"/>) on a fake game, a fake Glamourer, a fake Customize+ and fake spawns: the
/// 201 guard (0, 200, 440, untracked, out of GPose: refused with no call); Penumbra refused off our spawns and a spawn's collection redrawn by
/// Penumbra after its frames and after a redraw of ours; a record per plugin and player, Glamourer's state read once before the first change;
/// refusals before any change (a plugin missing, a state locked or unreadable, an actor that isn't a player, an apply that failed); the put
/// back newest first and once, by index only through the same actor, else by name, on each exit and on revert; a plugin gone or a call
/// throwing reported, the rest still put back; an actor going; the route's gating, split and meta values; the step outside GPose.
/// </summary>
internal static class LinkScenarios
{
    public static void Run()
    {
        Scenarios.Run(GuardRefuses);
        Scenarios.Run(PenumbraOffSpawns);
        Scenarios.Run(SpawnRedraw);
        Scenarios.Run(SpawnsGoThroughTheirOwn);
        Scenarios.Run(DesignRecorded);
        Scenarios.Run(PluginMissingRefused);
        Scenarios.Run(LockedOrUnreadable);
        Scenarios.Run(NotAPlayer);
        Scenarios.Run(FailedApplyLeavesNothing);
        Scenarios.Run(ProfileReplaced);
        Scenarios.Run(ExitOrder);
        Scenarios.Run(ExitByIndexWhileSame);
        Scenarios.Run(ChangedActor);
        Scenarios.Run(EveryExit);
        Scenarios.Run(PluginGoneWarns);
        Scenarios.Run(ThrowingCall);
        Scenarios.Run(ActorGoing);
        Scenarios.Run(RevertOnePlugin);
        Scenarios.Run(RouteGating);
        Scenarios.Run(RouteToggles);
        Scenarios.Run(TogglesReadAsSent);
        Scenarios.Run(HatKeptUnder);
        Scenarios.Run(TogglesThroughDesign);
        Scenarios.Run(TogglesAfterDesign);
        Scenarios.Run(TogglesSentAgain);
        Scenarios.Run(LookPutTold);
        Scenarios.Run(SplitAndMeta);
        Scenarios.Run(StepOutsideGPose);
        Scenarios.Run(McdfRedraw);
        Scenarios.Run(SwitchedOffRefusesNewOnly);
        Scenarios.Run(LinkedSpawnRefused);
    }

    /// <summary>
    /// A GPose Together stand-in following its source (our spawn Penumbra ties to that player): the route to plugins and the toggles refused with
    /// no Glamourer call, so nothing lands on the real player; the memory route still works; a plain spawn, your copy and a spawn tied to you
    /// (parented, not a stand-in) as before.
    /// </summary>
    static void LinkedSpawnRefused()
    {
        var rig = Make();
        rig.Game.Actors[StandIn] = 0x6000;
        rig.Game.Identities[StandIn] = new LinkIdentity("Synced Player", false);
        rig.Looks.States[StandIn] = "Q0";
        rig.Spawns.Owned.Add(StandIn);
        rig.Spawns.Linked.Add(StandIn);
        Check(rig.Links.SetRoute(StandIn, LookRoute.Plugins) == ActorLinks.LinkedSpawn && rig.Links.RouteOf(StandIn) == LookRoute.Memory &&
              rig.Links.SetToggles(StandIn, Look(true), LookFields.HatHidden) == ActorLinks.LinkedSpawn,
            "stand-in: the route to plugins and the toggles refused, saying Penumbra links it to the player");
        Check(rig.Order.Count == 0 && rig.Links.Records.Count == 0, "stand-in: no Glamourer call, nothing recorded under the player" + Detail(rig.Order));
        Check(rig.Links.SetRoute(StandIn, LookRoute.Memory) == null && rig.Links.RouteOf(StandIn) == LookRoute.Memory &&
              ActorLinks.Split(LookFields.HatHidden | LookFields.Customize, rig.Links.RouteOf(StandIn)) == (LookFields.None, LookFields.HatHidden | LookFields.Customize),
            "stand-in: the memory route still takes every edit");
        Check(rig.Links.SetRoute(Spawn, LookRoute.Plugins) == null && rig.Links.SetToggles(Spawn, Look(true), LookFields.HatHidden) == null &&
              rig.Links.SetRoute(You, LookRoute.Plugins) == null && rig.Links.SetToggles(You, Look(true), LookFields.HatHidden) == null &&
              rig.Order.SequenceEqual(["glamourer read 220", "glamourer meta 220 2 False", "glamourer read 201", "glamourer meta 201 2 False"]),
            "a plain spawn and your copy: their route and toggles as before" + Detail(rig.Order));

        // A spawn of ours Penumbra ties to you, not a stand-in: its route and toggles go on, recorded under your name to be put back.
        rig.Game.Actors[TiedToYou] = 0x6800;
        rig.Game.Identities[TiedToYou] = new LinkIdentity("Your Name", true);
        rig.Looks.States[TiedToYou] = "Y0";
        rig.Spawns.Owned.Add(TiedToYou);
        rig.Order.Clear();
        Check(rig.Links.SetRoute(TiedToYou, LookRoute.Plugins) == null && rig.Links.SetToggles(TiedToYou, Look(true), LookFields.HatHidden) == null &&
              rig.Order.SequenceEqual(["glamourer meta 225 2 False"]) && rig.Links.Records.Any(record => record.Identity.Name == "Your Name" && record.Actors.Any(actor => actor.ObjectIndex == TiedToYou)),
            "a parented spawn that isn't a stand-in: its route and toggles go on, under the identity it is tied to" + Detail(rig.Order));
    }

    /// <summary>
    /// P8.7a: records live, Glamourer and Customize+ switched off: a design, a profile, toggles and the route to plugins refused with no call,
    /// saying so; a revert, an actor going and the exit still put everything back.
    /// </summary>
    static void SwitchedOffRefusesNewOnly()
    {
        var allowed = new Dictionary<LinkPlugin, bool> { [LinkPlugin.Penumbra] = true, [LinkPlugin.Glamourer] = true, [LinkPlugin.CustomizePlus] = true };
        var switches = new PluginSwitches(plugin => allowed[plugin]);
        var rig = Make(switches);
        Check(rig.Links.SetDesign(Other, Dress) == null && rig.Links.SetProfile(You, Tall) == null && rig.Links.SetDesign(Twin, Dress) == null &&
              rig.Links.SetProfile(Npc, Tall) != null, "switched: the changes on");
        allowed[LinkPlugin.Glamourer] = false;
        allowed[LinkPlugin.CustomizePlus] = false;
        rig.Order.Clear();
        Check(rig.Links.SetDesign(Other, Suit) == PluginSwitches.Off(LinkPlugin.Glamourer) && rig.Links.SetDesign(You, Suit) == PluginSwitches.Off(LinkPlugin.Glamourer) &&
              rig.Links.SetProfile(Other, Tall) == PluginSwitches.Off(LinkPlugin.CustomizePlus) &&
              rig.Links.SetToggles(Other, Look(true), LookFields.HatHidden) == PluginSwitches.Off(LinkPlugin.Glamourer) &&
              rig.Links.SetRoute(You, LookRoute.Plugins) == "Glamourer is switched off in Settings, so the toggles stay on memory.",
            "switched off: every new change refused, saying why");
        Check(rig.Order.Count == 0 && rig.Links.RouteOf(You) == LookRoute.Memory, "switched off: no call" + Detail(rig.Order));
        Check(switches.LastRefusal(LinkPlugin.Glamourer)?.Text == "Glamourer is switched off in Settings, so the toggles stay on memory." &&
              switches.LastRefusal(LinkPlugin.CustomizePlus)?.Text == PluginSwitches.Off(LinkPlugin.CustomizePlus) && switches.LastRefusal(LinkPlugin.Penumbra) == null,
            "switched off: the last refusal kept per plugin");
        Check(rig.Links.SetDesign(Other, null) == null && rig.Order.SequenceEqual(["glamourer restore 202 T0"]), "switched off: a design's back to before still puts back" + Detail(rig.Order));
        rig.Game.Actors.Remove(Twin);
        rig.Links.ActorGone(Twin);
        Check(rig.Order.Count == 1, "switched off: the twin's record went with the other's put back" + Detail(rig.Order));
        rig.Links.Exit(LookExit.GPoseEnded);
        Check(rig.Order.Contains("profile remove t1") && rig.Links.Records.Count == 0 && rig.Warnings.Count == 0,
            "switched off: the exit still removes the profile" + Detail(rig.Order) + Detail(rig.Warnings));
    }

    private const int You = 201, Other = 202, Twin = 203, Npc = 210, Spawn = 220, TiedToYou = 225, StandIn = 230;
    private static readonly PartnerLink Dress = new(Guid.NewGuid(), "Dress"), Suit = new(Guid.NewGuid(), "Suit"), Tall = new(Guid.NewGuid(), "Tall");

    private sealed class FakeGame(List<string> order) : ILinkGame
    {
        public bool InGPose { get; set; } = true;
        public readonly Dictionary<int, nint> Actors = new() { [You] = 0x1000, [Other] = 0x2000, [Twin] = 0x3000, [Npc] = 0x4000, [Spawn] = 0x5000 };
        public readonly Dictionary<int, LinkIdentity> Identities = new()
        {
            [You] = new LinkIdentity("Your Name", true), [Other] = new LinkIdentity("Other Player", false), [Twin] = new LinkIdentity("Other Player", false),
            [Spawn] = new LinkIdentity("Pose One", false),
        };
        public bool RedrawWorks = true;

        public LookActor? Tracked(int objectIndex) => Actors.TryGetValue(objectIndex, out var address) ? new LookActor(objectIndex, address) : null;

        public bool Exists(LookActor actor) => Actors.TryGetValue(actor.ObjectIndex, out var address) && address == actor.Address;

        public LinkIdentity? Identity(LookActor actor) => Identities.TryGetValue(actor.ObjectIndex, out var identity) ? identity : null;

        public bool Redraw(LookActor actor)
        {
            order.Add($"redraw {actor.ObjectIndex}");
            return RedrawWorks;
        }
    }

    private sealed class FakeLooks(List<string> order) : ILinkLooks
    {
        public bool Available { get; set; } = true;
        public readonly Dictionary<int, string> States = new() { [You] = "S0", [Other] = "T0", [Twin] = "T0", [Spawn] = "P0" };
        public LinkOutcome? ReadAnswer;
        public LinkOutcome ApplyAnswer = new(LinkStatus.Done);
        public ulong FailFlag;
        public bool RestoreThrows;

        public (LinkOutcome Outcome, string? State) Read(int objectIndex)
        {
            order.Add($"glamourer read {objectIndex}");
            if (ReadAnswer is { } answer)
                return (answer, null);
            return States.TryGetValue(objectIndex, out var state) ? (new LinkOutcome(LinkStatus.Done), state) : (new LinkOutcome(LinkStatus.Nothing), null);
        }

        public LinkOutcome ApplyDesignOnce(int objectIndex, Guid design)
        {
            order.Add($"glamourer design {objectIndex} {(design == Dress.Id ? "Dress" : "Suit")}");
            return ApplyAnswer;
        }

        public LinkOutcome Restore(int objectIndex, string state)
        {
            order.Add($"glamourer restore {objectIndex} {state}");
            return RestoreThrows ? throw new InvalidOperationException("restore broke") : new LinkOutcome(LinkStatus.Done);
        }

        public LinkOutcome RestoreByName(string name, string state)
        {
            order.Add($"glamourer restore {name} {state}");
            return RestoreThrows ? throw new InvalidOperationException("restore broke") : new LinkOutcome(LinkStatus.Done);
        }

        public LinkOutcome SetMeta(int objectIndex, ulong flag, bool value)
        {
            order.Add($"glamourer meta {objectIndex} {flag} {value}");
            return flag == FailFlag ? new LinkOutcome(LinkStatus.Failed, 7) : new LinkOutcome(LinkStatus.Done);
        }
    }

    private sealed class FakeProfiles(List<string> order) : ILinkProfiles
    {
        public bool Available { get; set; } = true;
        public readonly List<Guid> Made = [];
        public string? ById = "PX";
        public LinkOutcome RemoveAnswer = new(LinkStatus.Done);

        public (LinkOutcome Outcome, string? Profile) ReadProfile(Guid profile)
        {
            order.Add("profile read");
            return ById is { } json ? (new LinkOutcome(LinkStatus.Done), json) : (new LinkOutcome(LinkStatus.Missing), null);
        }

        public (LinkOutcome Outcome, Guid? Temporary) Apply(int objectIndex, string profile)
        {
            order.Add($"profile apply {objectIndex} {profile}");
            Made.Add(Guid.NewGuid());
            return (new LinkOutcome(LinkStatus.Done), Made[^1]);
        }

        public LinkOutcome Remove(Guid temporary)
        {
            order.Add($"profile remove t{Made.IndexOf(temporary) + 1}");
            return RemoveAnswer;
        }
    }

    private sealed class FakeSpawns(List<string> order) : ISpawnLinks
    {
        public readonly HashSet<int> Owned = [Spawn];
        // Our stand-ins that follow their source.
        public readonly HashSet<int> Linked = [];
        public bool Changes = true;
        public bool Mcdf;

        public bool HasMcdf(int objectIndex) => Mcdf && Owned.Contains(objectIndex);

        // Kept from the first pick on, one that fails included, as ActorSpawns does.
        public readonly HashSet<int> Kept = [];
        public string? DesignAnswer;

        public bool HasDesign(int objectIndex) => Kept.Contains(objectIndex);

        public bool Owns(int objectIndex) => Owned.Contains(objectIndex);

        public bool FollowsSource(int objectIndex) => Owned.Contains(objectIndex) && Linked.Contains(objectIndex);

        public (bool Changed, string? Problem) SetCollection(int objectIndex, PartnerLink? collection)
        {
            order.Add($"spawn collection {objectIndex} {collection?.Name ?? "none"}");
            return (Changes, null);
        }

        public string? SetDesign(int objectIndex, PartnerLink? design)
        {
            order.Add($"spawn design {objectIndex} {design?.Name ?? "none"}");
            if (design != null)
                Kept.Add(objectIndex);
            else if (DesignAnswer == null)
                Kept.Remove(objectIndex);
            return DesignAnswer;
        }

        public string? SetProfile(int objectIndex, PartnerLink? profile)
        {
            order.Add($"spawn profile {objectIndex} {profile?.Name ?? "none"}");
            return null;
        }

        public (bool Applied, string? Problem) ApplyMcdf(int objectIndex, McdfLoad load)
        {
            order.Add($"spawn mcdf {objectIndex} {load.Source}");
            return Owned.Contains(objectIndex) ? (Changes, null) : (false, "not ours");
        }
    }

    /// <summary>P7.9: an MCDF on our spawn goes through the spawns and waits for Penumbra's redraw as a collection change does; refused, none waits.</summary>
    static void McdfRedraw()
    {
        var rig = Make();
        var load = new McdfLoad("look.mcdf", new McdfHeader("", "", null, "", [], []), "folder", new Dictionary<string, string>());
        Check(rig.Links.ApplyMcdf(Other, load) is { Applied: false, Problem: not null } && rig.Links.PendingRedraws == 0, "mcdf: refused off our spawns, no redraw waits");
        Check(rig.Links.ApplyMcdf(Spawn, load) is { Applied: true, Problem: null } && rig.Links.PendingRedraws == 1, "mcdf: on our spawn a redraw waits");
        for (var i = 0; i < ActorSpawns.CollectionFrames; i++)
            rig.Links.Step();
        Check(rig.Order.Count(call => call == "redraw 220") == 1 && rig.Links.PendingRedraws == 0, "mcdf: Penumbra redraws it once its frames ran out" + Detail(rig.Order));

        // A second file that fails after the first was dropped: still redrawn, so the first file's look doesn't stay.
        var again = Make();
        again.Spawns.Mcdf = true;
        again.Spawns.Changes = false;
        Check(again.Links.ApplyMcdf(Spawn, load) is { Applied: false } && again.Links.PendingRedraws == 1, "mcdf: a failed file after an earlier one still waits for a redraw");
        var fresh = Make();
        fresh.Spawns.Changes = false;
        Check(fresh.Links.ApplyMcdf(Spawn, load) is { Applied: false } && fresh.Links.PendingRedraws == 0, "mcdf: a failed first file waits for no redraw");
    }

    private sealed record Rig(ActorLinks Links, FakeGame Game, FakeLooks Looks, FakeProfiles Profiles, FakeSpawns Spawns, List<string> Order, List<string> Warnings);

    // What the route's gate and the redraw wait read: Instant Pose's own changes and redraws, by index.
    private static readonly HashSet<int> Changed = [], Redrawing = [];

    // The actors told that a whole Glamourer look went on them.
    private static readonly List<int> LookPut = [];

    private static Rig Make(PluginSwitches? switches = null, LookGear? own = null)
    {
        Changed.Clear();
        Redrawing.Clear();
        LookPut.Clear();
        var order = new List<string>();
        var warnings = new List<string>();
        var game = new FakeGame(order);
        var looks = new FakeLooks(order);
        var profiles = new FakeProfiles(order);
        var spawns = new FakeSpawns(order);
        return new Rig(new ActorLinks(game, looks, profiles, spawns, warnings.Add, Changed.Contains, Redrawing.Contains, switches, LookPut.Add,
            (index, hat) => order.Add($"draw hat {index} {hat.Id}"), (_, hat) => hat == own), game, looks, profiles, spawns, order, warnings);
    }

    private static ActorLook Look(bool hatHidden = false, bool visor = false, bool weaponHidden = false, bool earsHidden = false) => new()
    {
        Customize = new byte[ActorLook.CustomizeSize],
        Gear = new LookGear[ActorLook.GearSlots],
        Weapons = new LookWeapon[ActorLook.WeaponSlots],
        Glasses = new ushort[ActorLook.GlassesSlots],
        HatHidden = hatHidden,
        VisorToggled = visor,
        WeaponHidden = weaponHidden,
        VieraEarsHidden = earsHidden,
    };

    private static string Detail(IEnumerable<string> calls) => $" ({string.Join(" | ", calls)})";

    static void GuardRefuses()
    {
        var rig = Make();
        foreach (var index in new[] { 0, 1, 199, 440, 500 })
        {
            Check(rig.Links.Resolve(index).Problem is { } why && why.Contains("Only GPose actors"), $"guard: object {index} is outside 200 to 439");
            Check(rig.Links.SetDesign(index, Dress) != null && rig.Links.SetProfile(index, Tall) != null && rig.Links.SetCollection(index, Dress) != null &&
                  rig.Links.SetToggles(index, Look(true), LookFields.HatHidden) != null && rig.Links.SetRoute(index, LookRoute.Plugins) != null &&
                  rig.Links.Revert(index) != null,
                $"guard: every change on object {index} refused");
        }
        Check(rig.Links.SetDesign(205, Dress) is { } untracked && untracked.Contains("The actor is gone"), "guard: an untracked index refused");
        Check(rig.Links.SetDesign(200, Dress) is { } eventNpc && eventNpc.Contains("The actor is gone"), "guard: an untracked 200 (the usual EventNpc) refused");
        rig.Game.InGPose = false;
        Check(rig.Links.SetDesign(You, Dress) == ActorLinks.NotGPosing, "guard: out of GPose refused");
        Check(rig.Order.Count == 0 && rig.Links.Records.Count == 0, "guard: no call, no record" + Detail(rig.Order));
    }

    static void PenumbraOffSpawns()
    {
        var rig = Make();
        Check(rig.Links.SetCollection(You, Dress) == ActorLinks.PenumbraRefused && rig.Links.SetCollection(Other, null) == ActorLinks.PenumbraRefused,
            "penumbra: refused on your GPose character and any other actor not ours");
        Check(rig.Order.Count == 0 && rig.Links.PendingRedraws == 0, "penumbra: no call");
        Check(rig.Links.SetCollection(Spawn, Dress) == null && rig.Order.SequenceEqual(["spawn collection 220 Dress"]) && rig.Links.PendingRedraws == 1,
            "penumbra: our spawn's collection goes through the spawns, a redraw waits");
        Check(rig.Links.Records.Count == 0, "penumbra: a spawn's change isn't recorded here (its delete undoes it)");
    }

    static void SpawnRedraw()
    {
        var rig = Make();
        rig.Links.SetCollection(Spawn, Dress);
        for (var i = 1; i < ActorSpawns.CollectionFrames; i++)
            rig.Links.Step();
        Check(!rig.Order.Contains("redraw 220"), "redraw: waits for Penumbra to build the collection");
        rig.Links.Step();
        Check(rig.Order.Count(call => call == "redraw 220") == 1 && rig.Links.PendingRedraws == 0, "redraw: Penumbra redraws it once its frames ran out" + Detail(rig.Order));

        rig.Links.SetCollection(Spawn, null);
        Redrawing.Add(Spawn);
        for (var i = 0; i < ActorSpawns.CollectionFrames + 5; i++)
            rig.Links.Step();
        Check(rig.Order.Count(call => call == "redraw 220") == 1, "redraw: waits behind a redraw of ours");
        Redrawing.Clear();
        rig.Links.Step();
        Check(rig.Order.Count(call => call == "redraw 220") == 2, "redraw: then goes");

        rig.Links.SetCollection(Spawn, Dress);
        Redrawing.Add(Spawn);
        for (var i = 0; i < ActorSpawns.CollectionFrames + ActorLinks.RedrawWaitFrames + 1; i++)
            rig.Links.Step();
        Check(rig.Order.Count(call => call == "redraw 220") == 3 && rig.Links.PendingRedraws == 0, "redraw: a redraw of ours that never ends doesn't hold it forever");

        rig.Game.RedrawWorks = false;
        rig.Links.SetCollection(Spawn, Dress);
        rig.Game.Actors[Spawn] = 0x9000;
        for (var i = 0; i < 5; i++)
            rig.Links.Step();
        Check(rig.Order.Count(call => call == "redraw 220") == 3 && rig.Links.PendingRedraws == 0, "redraw: another actor at the index isn't redrawn");
        rig.Spawns.Changes = false;
        rig.Game.Actors[Spawn] = 0x5000;
        rig.Links.SetCollection(Spawn, null);
        Check(rig.Links.PendingRedraws == 0, "redraw: none when the assignment didn't change");
    }

    static void SpawnsGoThroughTheirOwn()
    {
        var rig = Make();
        Check(rig.Links.SetDesign(Spawn, Dress) == null && rig.Links.SetProfile(Spawn, Tall) == null && rig.Links.SetDesign(Spawn, null) == null,
            "spawn: design and profile accepted");
        Check(rig.Order.SequenceEqual(["spawn design 220 Dress", "spawn profile 220 Tall", "spawn design 220 none"]) && rig.Links.Records.Count == 0,
            "spawn: through the spawns, nothing recorded here" + Detail(rig.Order));
        rig.Order.Clear();
        Check(rig.Links.SetRoute(Spawn, LookRoute.Plugins) == null && rig.Links.SetToggles(Spawn, Look(true), LookFields.HatHidden) == null &&
              rig.Order.SequenceEqual(["glamourer read 220", "glamourer meta 220 2 False"]) && rig.Links.Records is [{ Identity.Name: "Pose One", Prior: "P0" }],
            "spawn: the route's toggles are recorded under the player the game gives it" + Detail(rig.Order));
        rig.Game.Identities[Spawn] = new LinkIdentity("Your Name", true);
        rig.Links.Revert(Spawn);
        rig.Order.Clear();
        rig.Links.SetToggles(Spawn, Look(true), LookFields.HatHidden);
        rig.Game.Actors.Clear();
        rig.Links.Exit(LookExit.GPoseEnded);
        Check(rig.Order.SequenceEqual(["glamourer read 220", "glamourer meta 220 2 False", "glamourer restore Your Name P0"]),
            "spawn: one tied to you is put back under your name" + Detail(rig.Order));
    }

    static void DesignRecorded()
    {
        var rig = Make();
        Check(rig.Links.SetDesign(You, Dress) == null && rig.Order.SequenceEqual(["glamourer read 201", "glamourer design 201 Dress"]),
            "design: the state read before the first change, then the design" + Detail(rig.Order));
        Check(rig.Links.Records is [{ Plugin: LinkPlugin.Glamourer, Prior: "S0", Picked: "Dress", Identity.You: true } record] && record.Actors.SequenceEqual([new LookActor(You, 0x1000)]),
            "design: one record, your state before kept");
        rig.Links.SetDesign(You, Suit);
        Check(rig.Order.Count(call => call.StartsWith("glamourer read")) == 1 && rig.Links.Records.Count == 1 && rig.Links.Records[0].Picked == "Suit",
            "design: a later change goes into the same record, no second read");
        Check(rig.Links.RecordsOf(You).Count == 1 && rig.Links.RecordsOf(Other).Count == 0, "design: the record is this actor's only");
    }

    static void PluginMissingRefused()
    {
        var rig = Make();
        rig.Looks.Available = false;
        rig.Profiles.Available = false;
        Check(rig.Links.SetDesign(You, Dress) == ActorLinks.NoGlamourer && rig.Links.SetToggles(You, Look(true), LookFields.HatHidden) == ActorLinks.NoGlamourer,
            "missing: Glamourer's changes refused");
        Check(rig.Links.SetProfile(You, Tall) == ActorLinks.NoCustomizePlus, "missing: Customize+'s refused");
        Check(rig.Order.Count == 0 && rig.Links.Records.Count == 0, "missing: no call, no record" + Detail(rig.Order));
    }

    static void LockedOrUnreadable()
    {
        var rig = Make();
        rig.Looks.ReadAnswer = new LinkOutcome(LinkStatus.Locked, 6);
        Check(rig.Links.SetDesign(You, Dress) is { } locked && locked.Contains("has locked") && rig.Order.SequenceEqual(["glamourer read 201"]),
            "locked: refused after the read, no apply");
        rig.Looks.ReadAnswer = new LinkOutcome(LinkStatus.Failed, 2);
        Check(rig.Links.SetToggles(You, Look(true), LookFields.HatHidden) is { } unread && unread.Contains("couldn't read") && !rig.Order.Any(call => call.Contains("meta")),
            "unreadable: refused, no change");
        Check(rig.Links.Records.Count == 0, "locked: nothing recorded");
        rig.Looks.ReadAnswer = null;
        rig.Order.Clear();
        Changed.Add(You);
        Check(rig.Links.SetDesign(You, Dress) is { } own && own.Contains("Restore them first") && rig.Order.Count == 0 && rig.Links.Records.Count == 0,
            "own changes: Glamourer's state isn't read while Instant Pose's memory changes stand");
        Check(rig.Links.SetProfile(You, Tall) == null, "own changes: Customize+ isn't held back by them");
    }

    static void NotAPlayer()
    {
        var rig = Make();
        Check(rig.Links.SetDesign(Npc, Dress) != null && rig.Links.SetProfile(Npc, Tall) != null && rig.Links.SetRoute(Npc, LookRoute.Plugins) != null,
            "not a player: refused");
        Check(!rig.Order.Any(call => call.Contains("210")) && rig.Links.Records.Count == 0, "not a player: no call on it" + Detail(rig.Order));
    }

    static void FailedApplyLeavesNothing()
    {
        var rig = Make();
        rig.Looks.ApplyAnswer = new LinkOutcome(LinkStatus.Missing, 4);
        Check(rig.Links.SetDesign(You, Dress) is { } gone && gone.Contains("no longer exists") && rig.Links.Records.Count == 0,
            "failed: a design gone leaves no record");
        rig.Looks.ApplyAnswer = new LinkOutcome(LinkStatus.Done);
        rig.Links.SetDesign(You, Dress);
        rig.Looks.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 7);
        Check(rig.Links.SetDesign(You, Suit) != null && rig.Links.Records is [{ Picked: "Dress" }], "failed: a later failure keeps the record of the earlier change");
        rig.Profiles.ById = null;
        Check(rig.Links.SetProfile(You, Tall) is { } missing && missing.Contains("no longer exists") && !rig.Order.Any(call => call.StartsWith("profile apply")),
            "failed: a profile gone isn't applied");
        Check(rig.Links.Records.Count == 1, "failed: no Customize+ record");
    }

    static void ProfileReplaced()
    {
        var rig = Make();
        rig.Links.SetProfile(Other, Tall);
        rig.Links.SetProfile(Other, Tall);
        Check(rig.Order.SequenceEqual(["profile read", "profile apply 202 PX", "profile read", "profile apply 202 PX", "profile remove t1"]),
            "profile: the second replaces the first, removed by its id" + Detail(rig.Order));
        rig.Order.Clear();
        Check(rig.Links.SetProfile(Other, null) == null && rig.Order.SequenceEqual(["profile remove t2"]) && rig.Links.Records.Count == 0,
            "profile: none removes ours" + Detail(rig.Order));
        Check(rig.Links.SetProfile(Other, null) is { } nothing && nothing.Contains("There's no"), "profile: none again has nothing to put back");
    }

    static void ExitOrder()
    {
        var rig = Make();
        rig.Links.SetDesign(You, Dress);
        rig.Links.SetProfile(You, Tall);
        rig.Links.SetToggles(Other, Look(weaponHidden: true), LookFields.WeaponHidden);
        rig.Order.Clear();
        // GPose's end: the actors are gone.
        rig.Game.InGPose = false;
        rig.Game.Actors.Clear();
        Check(rig.Links.Exit(LookExit.GPoseEnded) == 3, "exit: three records put back");
        Check(rig.Order.SequenceEqual(["glamourer restore Other Player T0", "profile remove t1", "glamourer restore Your Name S0"]),
            "exit: newest first, by name with no index" + Detail(rig.Order));
        Check(rig.Links.Records.Count == 0 && rig.Links.Exit(LookExit.Unload) == 0 && rig.Order.Count == 3, "exit: each put back once");
        Check(rig.Warnings.Count == 0, "exit: no warning");
    }

    static void ExitByIndexWhileSame()
    {
        var rig = Make();
        rig.Links.SetDesign(You, Dress);
        rig.Order.Clear();
        rig.Links.Exit(LookExit.Unload);
        Check(rig.Order.SequenceEqual(["glamourer restore 201 S0"]), "unload in GPose: by index, the actor is still the same" + Detail(rig.Order));
    }

    static void ChangedActor()
    {
        var rig = Make();
        rig.Links.SetDesign(You, Dress);
        rig.Game.Actors[You] = 0x7000;
        rig.Order.Clear();
        Check(rig.Links.Revert(You) is { } none && none.Contains("There's no") && rig.Order.Count == 0, "changed: another actor at the index has nothing to revert");
        Check(rig.Links.SetRoute(You, LookRoute.Plugins) == null && rig.Links.RouteOf(You) == LookRoute.Plugins, "changed: the new actor's route");
        rig.Game.Actors[You] = 0x8000;
        Check(rig.Links.RouteOf(You) == LookRoute.Memory, "changed: a route isn't inherited by the next actor at the index");
        rig.Links.Exit(LookExit.Unload);
        Check(rig.Order.SequenceEqual(["glamourer restore Your Name S0"]), "changed: put back by name, never through the index" + Detail(rig.Order));
    }

    static void EveryExit()
    {
        foreach (var exit in Enum.GetValues<LookExit>())
        {
            var rig = Make();
            rig.Links.SetDesign(Other, Dress);
            rig.Links.SetProfile(Other, Tall);
            rig.Links.SetRoute(Other, LookRoute.Plugins);
            rig.Links.SetCollection(Spawn, Dress);
            rig.Order.Clear();
            Check(rig.Links.Exit(exit) == 2 && rig.Order.Count == 2 && rig.Links.Records.Count == 0 && rig.Links.PendingRedraws == 0 &&
                  rig.Links.RouteOf(Other) == LookRoute.Memory,
                $"exit {exit}: every record put back, routes and redraws forgotten" + Detail(rig.Order));
        }
    }

    static void PluginGoneWarns()
    {
        var rig = Make();
        rig.Links.SetDesign(You, Dress);
        rig.Links.SetProfile(You, Tall);
        rig.Looks.Available = false;
        rig.Profiles.Available = false;
        rig.Order.Clear();
        Check(rig.Links.Exit(LookExit.GPoseEnded) == 2 && rig.Order.Count == 0 && rig.Links.Records.Count == 0, "gone: no call, records dropped");
        Check(rig.Warnings.Count(warning => warning.Contains("isn't loaded or its version changed")) == 2, "gone: one warning per plugin" + Detail(rig.Warnings));

        var removed = Make();
        removed.Links.SetProfile(You, Tall);
        removed.Profiles.RemoveAnswer = new LinkOutcome(LinkStatus.Failed, 9);
        Check(removed.Links.Revert(You) is { } failed && failed.Contains("couldn't remove") && removed.Links.Records.Count == 0,
            "gone: a refused removal is reported and not tried again");
    }

    static void ThrowingCall()
    {
        var rig = Make();
        rig.Links.SetProfile(Other, Tall);
        rig.Links.SetDesign(Other, Dress);
        rig.Looks.RestoreThrows = true;
        rig.Order.Clear();
        rig.Links.Exit(LookExit.Unload);
        Check(rig.Order.SequenceEqual(["glamourer restore 202 T0", "profile remove t1"]) && rig.Links.Records.Count == 0,
            "throw: the next record still goes back" + Detail(rig.Order));
        Check(rig.Warnings.Any(warning => warning.Contains("restore broke")), "throw: reported" + Detail(rig.Warnings));
    }

    static void ActorGoing()
    {
        var rig = Make();
        rig.Links.SetDesign(Other, Dress);
        rig.Links.SetDesign(Twin, Suit);
        rig.Links.SetRoute(Other, LookRoute.Plugins);
        Check(rig.Links.Records is [{ Actors.Count: 2 }], "going: one record for two actors of one player");
        rig.Order.Clear();
        rig.Game.Actors.Remove(Other);
        rig.Links.ActorGone(Other);
        Check(rig.Order.Count == 0 && rig.Links.Records is [{ Actors.Count: 1 }], "going: an actor left, nothing put back yet");
        rig.Game.Actors[Other] = 0x2000;
        Check(rig.Links.RouteOf(Other) == LookRoute.Memory, "going: its route forgotten");
        rig.Game.Actors.Remove(Twin);
        rig.Links.ActorGone(Twin);
        Check(rig.Order.SequenceEqual(["glamourer restore Other Player T0"]) && rig.Links.Records.Count == 0, "going: the last actor gone, put back by name" + Detail(rig.Order));
        rig.Links.ActorGone(Twin);
        Check(rig.Order.Count == 1, "going: once");
    }

    static void RevertOnePlugin()
    {
        var rig = Make();
        rig.Links.SetDesign(You, Dress);
        rig.Links.SetProfile(You, Tall);
        rig.Order.Clear();
        Check(rig.Links.Revert(You, LinkPlugin.Glamourer) == null && rig.Order.SequenceEqual(["glamourer restore 201 S0"]) &&
              rig.Links.Records is [{ Plugin: LinkPlugin.CustomizePlus }],
            "revert: Glamourer only, Customize+ kept" + Detail(rig.Order));
        Check(rig.Links.SetDesign(You, null) is { } nothing && nothing.Contains("There's no") && rig.Order.Count == 1, "revert: none with nothing left");
    }

    static void RouteGating()
    {
        var rig = Make();
        Check(rig.Links.RouteOf(You) == LookRoute.Memory, "route: memory by default");
        Changed.Add(You);
        Check(rig.Links.SetRoute(You, LookRoute.Plugins) is { } own && own.Contains("Restore them first") && rig.Links.RouteOf(You) == LookRoute.Memory,
            "route: refused while Instant Pose's own changes stand");
        Changed.Clear();
        rig.Looks.Available = false;
        Check(rig.Links.SetRoute(You, LookRoute.Plugins) == ActorLinks.NoGlamourer, "route: refused without Glamourer");
        rig.Looks.Available = true;
        Check(rig.Links.SetRoute(You, LookRoute.Plugins) == null && rig.Links.RouteOf(You) == LookRoute.Plugins, "route: switched to plugins");
        rig.Links.SetToggles(You, Look(true), LookFields.HatHidden);
        Check(rig.Links.SetRoute(You, LookRoute.Memory) is { } held && held.Contains("Restore Glamourer first") && rig.Links.RouteOf(You) == LookRoute.Plugins,
            "route: back to memory refused while Glamourer holds the route's toggles");
        rig.Links.Revert(You);
        Check(rig.Links.SetRoute(You, LookRoute.Memory) == null && rig.Links.RouteOf(You) == LookRoute.Memory, "route: back to memory once put back");
        rig.Links.SetRoute(Other, LookRoute.Plugins);
        rig.Links.SetDesign(Other, Dress);
        Check(rig.Links.SetRoute(Other, LookRoute.Memory) == null, "route: a design alone doesn't hold the route");
        Check(rig.Order.Count(call => call.StartsWith("glamourer meta")) == 1, "route: switching makes no call");
    }

    static void RouteToggles()
    {
        var rig = Make();
        Check(rig.Links.SetToggles(Other, Look(), LookFields.Customize) == null && rig.Order.Count == 0, "toggles: nothing to send without a toggle");
        Check(rig.Links.SetToggles(Other, Look(true, true, true, true), LookFields.Toggles | LookFields.Alpha) == null &&
              rig.Order.SequenceEqual(["glamourer read 202", "glamourer meta 202 2 False", "glamourer meta 202 4 True", "glamourer meta 202 8 False", "glamourer meta 202 16 False"]),
            "toggles: the state read, then each toggle as Glamourer's meta state" + Detail(rig.Order));
        Check(rig.Links.Records is [{ Toggles: LookFields.Toggles, Picked: null }], "toggles: recorded");

        var partial = Make();
        partial.Looks.FailFlag = 4;
        Check(partial.Links.SetToggles(You, Look(false, false), LookFields.HatHidden | LookFields.VisorToggled) is { } refused && refused.Contains("VisorToggled") &&
              partial.Links.Records is [{ Toggles: LookFields.HatHidden }],
            "toggles: one refused is reported, the one taken stays recorded");
        var none = Make();
        none.Looks.FailFlag = 2;
        none.Links.SetToggles(You, Look(), LookFields.HatHidden);
        Check(none.Links.Records.Count == 0, "toggles: none taken, no record");
    }

    /// <summary>Glamourer hides without the game's flag: the toggles read as last sent, so a second click shows the hat again.</summary>
    static void TogglesReadAsSent()
    {
        var rig = Make();
        var read = Look();
        rig.Links.SetRoute(You, LookRoute.Plugins);
        Check(ReferenceEquals(rig.Links.AsSent(You, read), read), "sent: nothing sent yet, the look as read");
        rig.Links.SetToggles(You, Look(hatHidden: true, visor: true, weaponHidden: true), LookFields.HatHidden | LookFields.VisorToggled | LookFields.WeaponHidden);
        Check(rig.Links.AsSent(You, read) is { HatHidden: true, VisorToggled: true, WeaponHidden: true, VieraEarsHidden: false }, "sent: hidden as sent though the game says shown");
        Check(rig.Links.AsSent(You, Look(earsHidden: true)).VieraEarsHidden, "sent: a toggle not sent stays as read");
        rig.Links.SetToggles(You, Look(), LookFields.HatHidden);
        Check(rig.Links.AsSent(You, Look(hatHidden: true)) is { HatHidden: false, WeaponHidden: true }, "sent: shown again on the second click, the rest kept");
        Check(!rig.Links.AsSent(Other, read).WeaponHidden, "sent: not another actor's");
        rig.Links.SetDesign(You, Dress);
        Check(ReferenceEquals(rig.Links.AsSent(You, read), read), "sent: a design may hold its own toggles, so what was sent before is forgotten");
        rig.Links.SetRoute(Spawn, LookRoute.Plugins);
        rig.Links.SetToggles(Spawn, Look(hatHidden: true), LookFields.HatHidden);
        var hidden = rig.Links.AsSent(Spawn, read).HatHidden;
        rig.Links.SetDesign(Spawn, Dress);
        Check(hidden && !rig.Links.AsSent(Spawn, read).HatHidden, "sent: a design on our own spawn makes it forget too");
        rig.Links.SetToggles(You, Look(hatHidden: true), LookFields.HatHidden);
        rig.Links.Revert(You);
        Check(!rig.Links.AsSent(You, read).HatHidden, "sent: gone once Glamourer is put back");
        rig.Looks.FailFlag = 2;
        rig.Links.SetToggles(You, Look(hatHidden: true, visor: true), LookFields.HatHidden | LookFields.VisorToggled);
        Check(rig.Links.AsSent(You, read) is { HatHidden: false, VisorToggled: true }, "sent: a toggle Glamourer refused isn't shown as sent");
    }

    /// <summary>
    /// The hat under one Glamourer hides: the one worn at the hide, or as changed since, which goes on again as it shows (Glamourer has the one
    /// from before). Hidden again while hidden, it stays.
    /// </summary>
    static void HatKeptUnder()
    {
        LookGear worn = new(11, 1, 0, 0), changed = new(22, 1, 0, 0);
        var rig = Make();
        rig.Links.SetRoute(You, LookRoute.Plugins);
        rig.Links.HatUnder(You, changed);
        Check(rig.Links.HiddenHat(You) == null, "hat under: none hidden, none kept");
        rig.Links.SetToggles(You, Look(hatHidden: true), LookFields.HatHidden, worn);
        Check(rig.Links.HiddenHat(You) == worn && rig.Links.HiddenHat(Other) == null, "hat under: the one worn at the hide");
        rig.Links.SetToggles(You, Look(), LookFields.HatHidden);
        Check(rig.Links.HiddenHat(You) == null && !rig.Order.Any(call => call.StartsWith("draw hat")), "hat under: shown again, Glamourer draws its own" + Detail(rig.Order));
        rig.Links.SetToggles(You, Look(hatHidden: true), LookFields.HatHidden, worn);
        rig.Links.HatUnder(You, changed);
        rig.Links.SetToggles(You, Look(hatHidden: true), LookFields.HatHidden, worn);
        Check(rig.Links.HiddenHat(You) == changed, "hat under: changed since, and hidden once more");
        rig.Links.SetToggles(You, Look(), LookFields.HatHidden);
        Check(rig.Order[^2..].SequenceEqual(["glamourer meta 201 2 True", "draw hat 201 22"]), "hat under: the changed one drawn as it shows" + Detail(rig.Order));
        var picked = Make(own: changed);
        picked.Links.SetRoute(You, LookRoute.Plugins);
        picked.Links.SetToggles(You, Look(hatHidden: true), LookFields.HatHidden, changed);
        picked.Links.SetToggles(You, Look(), LookFields.HatHidden);
        Check(picked.Order[^1] == "draw hat 201 22", "hat under: one put on here before the hide is drawn as it shows, Glamourer has the one from before" + Detail(picked.Order));
    }

    /// <summary>
    /// Toggles sent for our spawn before a design: the state put back as the design comes off holds them, so they read as sent again and are sent
    /// again after an edit. Those sent while it was on go with it, a design that fails forgets none, and an MCDF leaves none.
    /// </summary>
    static void TogglesThroughDesign()
    {
        LookGear worn = new(11, 1, 0, 0);
        var rig = Make();
        rig.Links.SetRoute(Spawn, LookRoute.Plugins);
        rig.Links.SetToggles(Spawn, Look(hatHidden: true), LookFields.HatHidden, worn);
        rig.Spawns.DesignAnswer = "Glamourer couldn't";
        rig.Links.SetDesign(Spawn, Dress);
        Check(rig.Links.HiddenHat(Spawn) == worn, "through a design: one that failed changes nothing");
        rig.Spawns.DesignAnswer = null;
        rig.Links.SetDesign(Spawn, Dress);
        rig.Links.SetToggles(Spawn, Look(weaponHidden: true), LookFields.WeaponHidden);
        rig.Links.SetDesign(Spawn, Suit);
        Check(rig.Links.AsSent(Spawn, Look()) is { HatHidden: false, WeaponHidden: false }, "through a design: with it on, none from before it");
        rig.Links.SetToggles(Spawn, Look(visor: true), LookFields.VisorToggled);
        rig.Links.SetDesign(Spawn, null);
        Check(rig.Links.AsSent(Spawn, Look()) is { HatHidden: true, WeaponHidden: false, VisorToggled: false } && rig.Links.HiddenHat(Spawn) == worn,
            "through a design: taken off, the hat hidden as before it, the rest gone");
        rig.Order.Clear();
        rig.Links.SendAgain(Spawn);
        Check(rig.Order.SequenceEqual(["glamourer meta 220 2 False"]), "through a design: and sent again after an edit" + Detail(rig.Order));
        rig.Links.SetDesign(Spawn, Dress);
        rig.Links.ApplyMcdf(Spawn, new McdfLoad("look.mcdf", new McdfHeader("", "", null, "", [], []), "folder", new Dictionary<string, string>()));
        rig.Links.SetDesign(Spawn, null);
        Check(!rig.Links.AsSent(Spawn, Look()).HatHidden, "through a design: an MCDF put on since leaves none");
        var late = Make();
        late.Links.SetRoute(Spawn, LookRoute.Plugins);
        late.Links.SetDesign(Spawn, Dress);
        late.Links.SetToggles(Spawn, Look(hatHidden: true), LookFields.HatHidden);
        late.Links.SetDesign(Spawn, Suit);
        late.Links.SetDesign(Spawn, null);
        Check(!late.Links.AsSent(Spawn, Look()).HatHidden, "through a design: sent first while it was on, gone with it");
    }

    /// <summary>A design sets only the toggles it applies: those sent before read as Glamourer's state holds them then, the hidden hat still known.</summary>
    static void TogglesAfterDesign()
    {
        LookGear worn = new(11, 1, 0, 0);
        foreach (var index in new[] { You, Spawn })
            foreach (var hatShown in new[] { false, true })
            {
                var rig = Make();
                rig.Links.SetRoute(index, LookRoute.Plugins);
                rig.Links.SetToggles(index, Look(hatHidden: true, visor: true), LookFields.HatHidden | LookFields.VisorToggled, worn);
                rig.Looks.States[index] = ActorScenarios.State(new JsonObject
                {
                    ["Equipment"] = new JsonObject
                    {
                        ["Hat"] = new JsonObject { ["Show"] = hatShown }, ["Visor"] = new JsonObject { ["IsToggled"] = true }, ["Weapon"] = new JsonObject { ["Show"] = false },
                    },
                });
                rig.Links.SetDesign(index, Dress);
                Check(rig.Links.AsSent(index, Look()) is { VisorToggled: true, WeaponHidden: false } after && after.HatHidden == !hatShown && rig.Links.HiddenHat(index) == (hatShown ? null : worn),
                    $"after a design: the toggles sent, as its state has them (object {index}, the hat shown {hatShown})");
            }
    }

    /// <summary>The state the toggles were sent into was dropped for a look edit: they are sent again as they stand, or forgotten with Glamourer switched off since.</summary>
    static void TogglesSentAgain()
    {
        var allowed = true;
        var rig = Make(new PluginSwitches(_ => allowed));
        rig.Links.SendAgain(Spawn);
        rig.Links.SetRoute(Spawn, LookRoute.Plugins);
        rig.Links.SetToggles(Spawn, Look(hatHidden: true, visor: true, weaponHidden: true), LookFields.HatHidden | LookFields.VisorToggled | LookFields.WeaponHidden);
        rig.Links.SetToggles(Spawn, Look(), LookFields.WeaponHidden);
        rig.Order.Clear();
        rig.Links.SendAgain(Other);
        Check(rig.Order.Count == 0, "sent again: nothing was sent for that actor");
        rig.Links.SendAgain(Spawn);
        Check(rig.Order.SequenceEqual(["glamourer meta 220 2 False", "glamourer meta 220 4 True", "glamourer meta 220 8 True"]) && rig.Links.AsSent(Spawn, Look()).HatHidden,
            "sent again: each as last sent, the buttons as before" + Detail(rig.Order));
        rig.Looks.FailFlag = 4;
        rig.Links.SendAgain(Spawn);
        Check(rig.Warnings.Count == 1 && rig.Warnings[0].Contains("VisorToggled"), "sent again: one Glamourer refuses is warned of" + Detail(rig.Warnings));
        allowed = false;
        rig.Order.Clear();
        rig.Links.SendAgain(Spawn);
        Check(rig.Order.Count == 0 && !rig.Links.AsSent(Spawn, Look()).HatHidden, "sent again: switched off since, no call, and the buttons no longer say hidden" + Detail(rig.Order));
    }

    /// <summary>
    /// A whole Glamourer look on an actor that isn't our spawn says so, for the parts edited before it: a design, and the user's put back. Not a
    /// design that failed, toggles, a profile, our spawn (which keeps its own), or an exit, which puts the edits back after this.
    /// </summary>
    static void LookPutTold()
    {
        var rig = Make();
        rig.Links.SetToggles(You, Look(true), LookFields.HatHidden);
        rig.Links.SetProfile(You, Tall);
        rig.Links.SetDesign(Spawn, Dress);
        Check(LookPut.Count == 0, "look put: not for toggles, a profile or a design on our spawn");
        rig.Links.SetDesign(You, Dress);
        Changed.Add(You);
        rig.Links.SetDesign(You, Suit);
        Check(LookPut.SequenceEqual([You, You]), "look put: each design, one over an edit too");
        rig.Looks.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 7);
        rig.Links.SetDesign(You, Dress);
        Check(LookPut.Count == 2, "look put: not one that failed");
        rig.Links.Revert(You, LinkPlugin.CustomizePlus);
        Check(LookPut.Count == 2, "look put: not a profile taken off");
        rig.Links.SetDesign(You, null);
        Check(LookPut.SequenceEqual([You, You, You]), "look put: the state from before put back");
        Changed.Clear();
        rig.Looks.ApplyAnswer = new LinkOutcome(LinkStatus.Done);
        rig.Links.SetDesign(You, Dress);
        LookPut.Clear();
        rig.Links.Exit(LookExit.Unload);
        Check(LookPut.Count == 0 && rig.Links.Records.Count == 0, "look put: not at an exit");
    }

    static void SplitAndMeta()
    {
        var asked = LookFields.HatHidden | LookFields.WeaponHidden | LookFields.Customize | LookFields.Alpha;
        Check(ActorLinks.Split(asked, LookRoute.Memory) == (LookFields.None, asked), "split: memory takes everything");
        Check(ActorLinks.Split(asked, LookRoute.Plugins) == (LookFields.HatHidden | LookFields.WeaponHidden, LookFields.Customize | LookFields.Alpha),
            "split: plugins take only the toggles");
        Check(ActorLinks.Split(LookFields.Toggles, LookRoute.Plugins) == (LookFields.Toggles, LookFields.None), "split: all four toggles");
        Check(ActorLinks.GlamourerMeta(LookFields.HatHidden, Look(true)) == (2UL, false) && ActorLinks.GlamourerMeta(LookFields.HatHidden, Look()) == (2UL, true) &&
              ActorLinks.GlamourerMeta(LookFields.VisorToggled, Look(visor: true)) == (4UL, true) && ActorLinks.GlamourerMeta(LookFields.VisorToggled, Look()) == (4UL, false) &&
              ActorLinks.GlamourerMeta(LookFields.WeaponHidden, Look(weaponHidden: true)) == (8UL, false) && ActorLinks.GlamourerMeta(LookFields.WeaponHidden, Look()) == (8UL, true) &&
              ActorLinks.GlamourerMeta(LookFields.VieraEarsHidden, Look(earsHidden: true)) == (16UL, false) && ActorLinks.GlamourerMeta(LookFields.VieraEarsHidden, Look()) == (16UL, true),
            "meta: Glamourer's flags, shown for the hat, weapon and ears, toggled for the visor");
        var threw = false;
        try
        {
            ActorLinks.GlamourerMeta(LookFields.Alpha, Look());
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }
        Check(threw, "meta: not a toggle throws");
        Check(ActorLinks.Capabilities.Count(row => row.Where == "Glamourer") == 1 && ActorLinks.Capabilities.All(row => row.Why.Length > 0),
            "capabilities: only the toggles go to Glamourer, each row says why");
    }

    static void StepOutsideGPose()
    {
        var rig = Make();
        rig.Links.SetDesign(You, Dress);
        rig.Links.SetCollection(Spawn, Dress);
        rig.Order.Clear();
        rig.Game.InGPose = false;
        rig.Links.Step();
        Check(rig.Order.SequenceEqual(["glamourer restore Your Name S0"]) && rig.Links.Records.Count == 0 && rig.Links.PendingRedraws == 0,
            "step: out of GPose the exit runs for what is left, no redraw" + Detail(rig.Order));
        rig.Links.Step();
        Check(rig.Order.Count == 1, "step: nothing more");
    }
}
