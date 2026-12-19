using System.Text;
using InstantPose.Game;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together's status effects (<see cref="StatusPayload"/>, <see cref="StatusSync"/>): the owner's whole list by id, strictly checked on
/// the wire; an add on your character reaching the other player's stand-in, its removal too; a list for an actor the sender doesn't own
/// dropped; a status the receiver added there kept through every reconcile; a stand-in made again given the list afresh; a newcomer given
/// the lists already there; leaving taking off only what the sync added.
/// </summary>
internal static partial class TogetherScenarios
{
    static void RunStatus()
    {
        Scenarios.Run(StatusCodec);
        Scenarios.Run(StatusReachesStandIn);
        Scenarios.Run(StatusFromNonOwnerDropped);
        Scenarios.Run(StatusOfYoursSurvives);
        Scenarios.Run(StatusOnRemadeStandIn);
        Scenarios.Run(StatusForNewcomer);
        Scenarios.Run(StatusOffOnLeave);
        Scenarios.Run(StatusOwnerBackAsNewMember);
        Scenarios.Run(StatusWhileUnresolved);
        Scenarios.Run(StatusRemovedWhileReceiverAway);
        Scenarios.Run(StatusRemovedWhileOwnerAway);
        Scenarios.Run(StatusReAddedByYou);
    }

    /// <summary>Ada's Sprint on Bea's stand-in for her, in a lobby of the two.</summary>
    static (Player A, Player B, Player[] Players) SprintOnStandIn(LoopbackRelay? relay = null)
    {
        relay ??= new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, statuses: true), new Player(relay, "Bea", 2, statuses: true));
        b.Sees(a);
        var players = Lobby(relay, a, b);
        Assertions.Require(a.Statuses!.Add(YouOn(a), Sprint) == null, "Ada adds Sprint");
        Tick(players, 6);
        Assertions.Require(b.StatusGame!.On(Other).SequenceEqual([Sprint]) && b.Apply.Statuses!.AppliedOf(a.Character).SequenceEqual([Sprint]),
            "Bea's stand-in has it, added by the sync");
        return (a, b, players);
    }

    static void StatusOwnerBackAsNewMember()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b, players) = SprintOnStandIn(relay);
        var old = a.Session.You;
        // Ada's connection goes half-open (the relay still lists her): she is back as a new member, the old one superseded, her list dropped.
        DropWire(relay, a, linger: true);
        Tick(players, 25);
        Assertions.Require(a.Session.State == TogetherState.Joined && a.Session.You != old && b.Session.Member(old) == null, "Ada is back as a new member");
        Assertions.Check(b.StatusGame!.On(Other).SequenceEqual([Sprint]) && b.Apply.Statuses!.AppliedOf(a.Character).SequenceEqual([Sprint]) && b.StatusGame.Adds.Count == 1,
            "her list again takes up the Sprint already on the stand-in as the sync's, not added twice");
        Assertions.Require(a.Statuses!.Remove(YouOn(a), Sprint) == null, "Ada removes Sprint");
        Tick(players, 6);
        Assertions.Check(b.StatusGame.On(Other).Length == 0, "the removal reaches the stand-in");
    }

    static void StatusWhileUnresolved()
    {
        var (a, b, players) = SprintOnStandIn();
        // Ada's actor doesn't resolve for a while (as a spawn being dressed again): Ada removes Sprint meanwhile.
        b.Resolver.Map.Remove(("Ada", 40));
        Tick(players, 6);
        Assertions.Require(a.Statuses!.Remove(YouOn(a), Sprint) == null, "Ada removes Sprint");
        Tick(players, 6);
        Assertions.Require(b.StatusGame!.On(Other).SequenceEqual([Sprint]), "Bea's stand-in, not shown for her now, keeps it meanwhile");
        b.Sees(a);
        Tick(players, 6);
        Assertions.Check(b.StatusGame.On(Other).Length == 0 && b.Apply.Statuses!.Placed == 0, "shown again, the Sprint the sync added comes off");
    }

    static void StatusRemovedWhileReceiverAway()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b, players) = SprintOnStandIn(relay);
        DropWire(relay, b);
        Assertions.Require(a.Statuses!.Remove(YouOn(a), Sprint) == null, "Bea's connection drops; Ada removes Sprint meanwhile");
        Tick(players, 25);
        Assertions.Require(b.Session.State == TogetherState.Joined, "Bea is back");
        Assertions.Check(b.StatusGame!.On(Other).Length == 0, "Ada's empty list reaches her once she is back: the Sprint comes off");
    }

    static void StatusRemovedWhileOwnerAway()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b, players) = SprintOnStandIn(relay);
        DropWire(relay, a);
        Tick([a], 1);
        Assertions.Require(a.Statuses!.Remove(YouOn(a), Sprint) == null, "Ada's connection drops; she removes Sprint meanwhile");
        Tick(players, 25);
        Assertions.Require(a.Session.State == TogetherState.Joined, "Ada is back");
        Assertions.Check(b.StatusGame!.On(Other).Length == 0, "her empty list goes out once she is back: the Sprint comes off Bea's stand-in");
    }

    static void StatusReAddedByYou()
    {
        var (a, b, players) = SprintOnStandIn();
        // Within one reconcile: Bea takes the Sprint off and puts it on again herself.
        Assertions.Require(b.Statuses!.Remove(StandInOn(b), Sprint) == null && b.Statuses.Add(StandInOn(b), Sprint) == null, "Bea removes Sprint and adds it again");
        Assertions.Require(a.Statuses!.Remove(YouOn(a), Sprint) == null, "Ada removes hers");
        Tick(players, 6);
        Assertions.Check(b.StatusGame!.On(Other).SequenceEqual([Sprint]) && b.Apply.Statuses!.AppliedOf(a.Character).Count == 0,
            "the Sprint Bea added again is hers: Ada's removal leaves it");
    }

    const ushort Sprint = 50, Raise = 148, Weakness = 43;

    /// <summary>A status game with your character at 201 and the other player's stand-in at 202, each with 60 empty slots; the add shows at once.</summary>
    sealed class StatusFake : IStatusGame
    {
        public readonly Dictionary<int, nint> Addresses = new() { [You] = 0x1000, [Other] = 0x2000 };
        public readonly Dictionary<ActorId, ushort[]> Slots = [];
        public readonly List<(ActorId Actor, ushort Id)> Adds = [];
        public readonly List<(ActorId Actor, ushort Id)> Removes = [];

        public bool InGPose { get; set; } = true;

        public string? Problem => null;

        public ActorId? At(int objectIndex) => Addresses.TryGetValue(objectIndex, out var address) ? new ActorId(objectIndex, address) : null;

        /// <summary>The ids on the actor at the index now.</summary>
        public ushort[] On(int objectIndex) => At(objectIndex) is { } actor && Slots.TryGetValue(actor, out var slots) ? [.. slots.Where(id => id != 0)] : [];

        /// <summary>The actor at the index made again at another address, with no statuses.</summary>
        public void Remake(int objectIndex) => Addresses[objectIndex] += 0x100;

        public bool Tracked(ActorId actor) => At(actor.ObjectIndex) == actor;

        public string? Refusal(ActorId actor) => null;

        public string? Name(ushort id) => id is Sprint or Raise or Weakness ? $"Status {id}" : null;

        public IReadOnlyList<StatusSlot>? Read(ActorId actor) =>
            [.. SlotsOf(actor).Select((id, slot) => new StatusSlot(slot, id)).Where(status => status.Id != 0)];

        public void Add(ActorId actor, ushort id)
        {
            Adds.Add((actor, id));
            var slots = SlotsOf(actor);
            slots[Array.IndexOf(slots, (ushort)0)] = id;
        }

        public void Remove(ActorId actor, int slot)
        {
            var slots = SlotsOf(actor);
            Removes.Add((actor, slots[slot]));
            slots[slot] = 0;
        }

        private ushort[] SlotsOf(ActorId actor) => Slots.TryGetValue(actor, out var slots) ? slots : Slots[actor] = new ushort[60];
    }

    /// <summary>Ada and Bea with status games, each seeing the other's character at 202, in one lobby.</summary>
    static (Player A, Player B, Player[] Players) StatusLobby()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, statuses: true), new Player(relay, "Bea", 2, statuses: true));
        a.Sees(b);
        b.Sees(a);
        return (a, b, Lobby(relay, a, b));
    }

    static ActorId YouOn(Player player) => player.StatusGame!.At(You)!.Value;

    static ActorId StandInOn(Player player) => player.StatusGame!.At(Other)!.Value;

    static void StatusCodec()
    {
        var id = Guid.Parse("6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new StatusPayload(id, [Weakness, Sprint, Raise]))) is StatusPayload { } back &&
                         back.Actor == id && back.Ids.SequenceEqual([Weakness, Sprint, Raise]),
            "a status list round-trips, id by id");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new StatusPayload(id, []))) is StatusPayload { Ids.Count: 0 },
            "an empty status list round-trips (every status removed)");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new StatusPayload(id, [.. Enumerable.Range(1, TogetherCodec.MaxStatuses).Select(n => (ushort)n)])))
                is StatusPayload { Ids.Count: TogetherCodec.MaxStatuses },
            "a full status list round-trips");
        string[] broken =
        [
            """{"v":1,"k":"status","a":"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21"}""",
            """{"v":1,"k":"status","a":"x","s":[50]}""",
            """{"v":1,"k":"status","s":[50]}""",
            """{"v":1,"k":"status","a":"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21","s":50}""",
            """{"v":1,"k":"status","a":"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21","s":[148,50]}""",
            """{"v":1,"k":"status","a":"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21","s":[50,50]}""",
            """{"v":1,"k":"status","a":"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21","s":[0]}""",
            """{"v":1,"k":"status","a":"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21","s":[-1]}""",
            """{"v":1,"k":"status","a":"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21","s":[65536]}""",
            """{"v":1,"k":"status","a":"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21","s":[1.5]}""",
            """{"v":1,"k":"status","a":"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21","s":["50"]}""",
            $$"""{"v":1,"k":"status","a":"6f1c2b0e-3d4a-4e5f-9a8b-7c6d5e4f3a21","s":[{{string.Join(",", Enumerable.Range(1, TogetherCodec.MaxStatuses + 1))}}]}""",
        ];
        Assertions.Check(broken.All(text => TogetherCodec.Decode(Encoding.UTF8.GetBytes(text)) == null),
            "a status list without an actor or ids, with ids out of order, twice, 0, outside 1-65535, not whole numbers or past the cap is refused");
    }

    static void StatusReachesStandIn()
    {
        var (a, b, players) = StatusLobby();
        Assertions.Require(a.Statuses!.Add(YouOn(a), Sprint) == null && a.Statuses.Add(YouOn(a), Raise) == null, "Ada adds Sprint and Raise to her character");
        Tick(players, 6);
        Assertions.Check(b.StatusGame!.On(Other).Order().SequenceEqual([Sprint, Raise]) && b.Statuses!.Ours(StandInOn(b)).Count == 2,
            "Bea's stand-in for Ada gets both, as statuses of Bea's own (they come off when her GPose ends)");
        Assertions.Check(a.StatusGame!.On(Other).Length == 0 && b.StatusGame.On(You).Length == 0,
            "nothing lands on Bea's character, and nothing comes back to Ada's stand-in for Bea");
        Assertions.Require(a.Statuses.Remove(YouOn(a), Sprint) == null, "Ada removes Sprint");
        Tick(players, 6);
        Assertions.Check(b.StatusGame.On(Other).SequenceEqual([Raise]) && b.StatusGame.Removes.SequenceEqual([(StandInOn(b), Sprint)]),
            "the removal reaches Bea's stand-in: Sprint goes, Raise stays");
        Assertions.Check(b.StatusGame.Adds.Count == 2, $"nothing is added twice ({b.StatusGame.Adds.Count} adds)");
    }

    static void StatusFromNonOwnerDropped()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b, c) = (new Player(relay, "Ada", 1, statuses: true), new Player(relay, "Bea", 2, statuses: true), new Player(relay, "Cid", 3, statuses: true));
        a.Sees(b);
        var players = Lobby(relay, a, b, c);
        b.Session.Send(new StatusPayload(a.Character, [Weakness]));
        c.Session.Send(new StatusPayload(b.Character, [Weakness]));
        Tick(players, 6);
        Assertions.Check(a.StatusGame!.Adds.Count == 0 && a.Apply.Statuses!.Count == 0,
            "a status list from Bea for Ada's own character, or from Cid for Bea's, is dropped: nothing lands on Ada's actors");
        b.Session.Send(new StatusPayload(b.Character, [Weakness]));
        Tick(players, 6);
        Assertions.Check(a.StatusGame.On(Other).SequenceEqual([Weakness]), "Bea's own list for her character lands on Ada's stand-in for her");
    }

    static void StatusOfYoursSurvives()
    {
        var (a, b, players) = StatusLobby();
        Assertions.Require(b.Statuses!.Add(StandInOn(b), Weakness) == null && b.Statuses.Add(StandInOn(b), Raise) == null,
            "Bea adds Weakness and Raise to her stand-in for Ada, which only she sees");
        Assertions.Require(a.Statuses!.Add(YouOn(a), Sprint) == null && a.Statuses.Add(YouOn(a), Raise) == null, "Ada adds Sprint and Raise to her character");
        Tick(players, 6);
        Assertions.Check(b.StatusGame!.On(Other).Order().SequenceEqual([Weakness, Sprint, Raise]) && b.Apply.Statuses!.AppliedOf(a.Character).SequenceEqual([Sprint]),
            "Bea's stand-in has her own two and Ada's Sprint; Raise, Bea's already, is left as hers");
        Assertions.Require(a.Statuses.RemoveOurs(YouOn(a)) == 2, "Ada clears hers");
        Tick(players, 6);
        Assertions.Check(b.StatusGame.On(Other).Order().SequenceEqual([Weakness, Raise]) && b.Statuses.Ours(StandInOn(b)).Count == 2,
            "only Ada's Sprint comes off: Bea's Weakness and Raise stay");
        Assertions.Check(a.StatusGame!.On(Other).Length == 0, "Bea's own statuses on her stand-in never reach Ada");
        b.Session.Leave();
        Assertions.Check(b.StatusGame.On(Other).Order().SequenceEqual([Weakness, Raise]), "leaving the lobby keeps Bea's own statuses on the stand-in");
    }

    static void StatusOnRemadeStandIn()
    {
        var (a, b, players) = StatusLobby();
        Assertions.Require(a.Statuses!.Add(YouOn(a), Sprint) == null, "Ada adds Sprint");
        Tick(players, 6);
        Assertions.Require(b.StatusGame!.On(Other).SequenceEqual([Sprint]), "Bea's stand-in has it");
        b.StatusGame.Remake(Other);
        b.Statuses!.ForgetActor(Other);
        b.Session.ActorRemoved(Other);
        Tick(players, 6);
        Assertions.Check(b.StatusGame.On(Other).SequenceEqual([Sprint]) && b.StatusGame.Adds.Count(add => add.Actor == StandInOn(b)) == 1 &&
                         b.Statuses.Ours(StandInOn(b)).Count == 1,
            "the stand-in made again gets Sprint again, once");
        // Made again without the tracker saying it went: another actor under the id is enough.
        b.StatusGame.Remake(Other);
        Tick(players, 6);
        Assertions.Check(b.StatusGame.On(Other).SequenceEqual([Sprint]), "a stand-in swapped under the id gets the list too");
    }

    static void StatusForNewcomer()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b, c) = (new Player(relay, "Ada", 1, statuses: true), new Player(relay, "Bea", 2, statuses: true), new Player(relay, "Cid", 3, statuses: true));
        b.Sees(a);
        c.Sees(a);
        var players = Lobby(relay, a, b);
        Assertions.Require(a.Statuses!.Add(YouOn(a), Raise) == null, "Ada adds Raise");
        Tick(players, 6);
        Assertions.Require(b.StatusGame!.On(Other).SequenceEqual([Raise]), "Bea's stand-in has it");
        c.Session.Join(a.Session.Code!, c.Me);
        Player[] all = [a, b, c];
        Tick(all, 8);
        Assertions.Check(c.StatusGame!.On(Other).SequenceEqual([Raise]), "Cid, joining after, gets Ada's Raise on his stand-in");
        Assertions.Check(b.StatusGame.Adds.Count == 1, "Bea, who had it, isn't given it twice");
    }

    static void StatusOffOnLeave()
    {
        var (a, b, players) = StatusLobby();
        Assertions.Require(a.Statuses!.Add(YouOn(a), Sprint) == null, "Ada adds Sprint");
        Tick(players, 6);
        Assertions.Require(b.StatusGame!.On(Other).SequenceEqual([Sprint]), "Bea's stand-in has it");
        b.Session.Leave();
        Assertions.Check(b.StatusGame.On(Other).Length == 0 && b.Statuses!.Count == 0 && b.Apply.Statuses!.Count == 0,
            "Bea leaving takes Ada's Sprint off her stand-in");
        Assertions.Check(a.StatusGame!.On(You).SequenceEqual([Sprint]), "Ada keeps hers");

        // GPose ending on the receiver already took ours off: leaving after it calls nothing and warns about nothing.
        var (c, d, others) = StatusLobby();
        Assertions.Require(c.Statuses!.Add(YouOn(c), Sprint) == null, "Ada adds Sprint");
        Tick(others, 6);
        Assertions.Require(d.StatusGame!.On(Other).SequenceEqual([Sprint]), "Bea's stand-in has it");
        Assertions.Require(d.Statuses!.RemoveOurs() == 1 && d.StatusGame.On(Other).Length == 0, "Bea's GPose ends: ours come off, Ada's Sprint with them");
        d.StatusGame.InGPose = false;
        var (removes, logs) = (d.StatusGame.Removes.Count, d.Logs.Count);
        Tick(others, 6);
        d.Session.Leave();
        Assertions.Check(d.StatusGame.Removes.Count == removes && d.StatusGame.Adds.Count == 1 && d.Logs.Count == logs,
            $"after it nothing is added, removed again or warned about ({string.Join("; ", d.Logs.Skip(logs))})");
    }
}
