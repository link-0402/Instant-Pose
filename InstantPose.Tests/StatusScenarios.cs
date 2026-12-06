using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The status effects Instant Pose adds (<see cref="ActorStatuses"/>) on a fake game: an add read back and marked as ours, a status the actor
/// had refused, only ours taken off when GPose ends, on unload and on Clear, one the game took off or never showed let go, an actor that went
/// forgotten with no call and no carry-over to the next actor at its slot and address, the refusals, the user's own removal of the game's
/// status, and a game call that throws.
/// </summary>
internal static class StatusScenarios
{
    public static void Run()
    {
        Scenarios.Run(AddAndRemove);
        Scenarios.Run(AlreadyThere);
        Scenarios.Run(OnlyOursAtGPoseEnd);
        Scenarios.Run(OnlyOursAtUnload);
        Scenarios.Run(ClearOneActor);
        Scenarios.Run(WentByItself);
        Scenarios.Run(WaitingForTheGame);
        Scenarios.Run(ForgetAndSlotReuse);
        Scenarios.Run(Refusals);
        Scenarios.Run(RemoveTheGames);
        Scenarios.Run(SameStatusTwice);
        Scenarios.Run(RemoveNotTaken);
        Scenarios.Run(OursOnlyAtItsSlot);
        Scenarios.Run(ForgetMakesNoCall);
        Scenarios.Run(GameCallThrows);
    }

    private static readonly ActorId You = new(201, 0x1000);
    private static readonly ActorId Spawn = new(202, 0x2000);
    private static readonly ActorId Minion = new(203, 0x3000);

    private const ushort Sprint = 50, Raise = 148, Medicated = 49, Weakness = 43;

    /// <summary>A game with you at 201 (Medicated on you), a spawn at 202 and a minion at 203, each with 60 empty slots but for that.</summary>
    private sealed class FakeGame : IStatusGame
    {
        private static readonly Dictionary<ushort, string> Names = new() { [Sprint] = "Sprint", [Raise] = "Raise", [Medicated] = "Medicated", [Weakness] = "Weakness" };

        public readonly HashSet<ActorId> Actors = [You, Spawn, Minion];
        public readonly Dictionary<ActorId, ushort[]> Slots = new() { [You] = new ushort[60], [Spawn] = new ushort[60], [Minion] = new ushort[60] };
        public readonly List<(ActorId Actor, ushort Id)> Adds = [];
        public readonly List<(ActorId Actor, int Slot, ushort Id)> Removes = [];
        public readonly List<(ActorId Actor, ushort Id)> Deferred = [];
        public readonly HashSet<ActorId> ThrowOnRemove = [];
        public bool InGPose { get; set; } = true;
        public string? Problem { get; set; }
        public bool AddsShow = true;
        public bool AddsTake = true;
        public bool RemovesTake = true;
        public bool ThrowOnAdd;
        public bool ThrowOnRead;

        public FakeGame() => Slots[You][0] = Medicated;

        public bool Tracked(ActorId actor) => Actors.Contains(actor);

        public string? Refusal(ActorId actor) => actor == Minion ? "Status effects work on player characters and battle NPCs only, as Brio offers them; this actor is a Companion." : null;

        public string? Name(ushort id) => Names.GetValueOrDefault(id);

        public IReadOnlyList<StatusSlot>? Read(ActorId actor)
        {
            if (ThrowOnRead)
                throw new InvalidOperationException("read failed");
            return Slots.TryGetValue(actor, out var slots) ? [.. slots.Select((id, slot) => new StatusSlot(slot, id)).Where(status => status.Id != 0)] : null;
        }

        public void Add(ActorId actor, ushort id)
        {
            if (ThrowOnAdd)
                throw new InvalidOperationException("Address for AddStatus is null.");
            Adds.Add((actor, id));
            if (!AddsTake)
                return;
            if (AddsShow)
                Put(actor, id);
            else
                Deferred.Add((actor, id));
        }

        public void Remove(ActorId actor, int slot)
        {
            if (ThrowOnRemove.Contains(actor))
                throw new InvalidOperationException("remove failed");
            Removes.Add((actor, slot, Slots[actor][slot]));
            if (RemovesTake)
                Slots[actor][slot] = 0;
        }

        /// <summary>The game (or another tool) puts a status in the first empty slot; the slot.</summary>
        public int Put(ActorId actor, ushort id)
        {
            var slots = Slots[actor];
            var slot = Array.IndexOf(slots, (ushort)0);
            slots[slot] = id;
            return slot;
        }

        public void ShowDeferred()
        {
            foreach (var (actor, id) in Deferred)
                Put(actor, id);
            Deferred.Clear();
        }

        public bool Has(ActorId actor, ushort id) => Slots[actor].Contains(id);
    }

    private static (FakeGame Game, ActorStatuses Statuses, List<string> Warnings) Fixture()
    {
        var game = new FakeGame();
        var warnings = new List<string>();
        return (game, new ActorStatuses(game, warnings.Add), warnings);
    }

    static void AddAndRemove()
    {
        var (game, statuses, _) = Fixture();
        var version = statuses.Version;
        Assertions.Check(statuses.Add(You, Sprint) == null, "a status is added to you");
        Assertions.Check(game.Adds is [(var actor, Sprint)] && actor == You && game.Has(You, Sprint), "the game's add ran once, on you");
        Assertions.Check(statuses.Ours(You) is [{ Id: Sprint, Slot: 1, Seen: true }], "it is ours, at the slot the game put it in");
        Assertions.Check(statuses.Version > version && statuses.Count == 1, "the store changed");
        Assertions.Check(statuses.List(You) is [{ Status.Id: Medicated, Ours: false }, { Status.Id: Sprint, Ours: true }],
            "the list shows both, only the added one marked");

        Assertions.Check(statuses.Remove(You, Sprint) == null, "the added status is removed");
        Assertions.Check(game.Removes is [(_, 1, Sprint)] && !game.Has(You, Sprint), "the game's remove ran on its slot");
        Assertions.Check(statuses.Ours(You).Count == 0 && statuses.Count == 0, "it is ours no longer");
        Assertions.Check(statuses.List(You) is [{ Status.Id: Medicated, Ours: false }], "the game's status is left");
        Assertions.Check(statuses.Remove(You, Sprint) is { } why && why.Contains("doesn't have"), "removing it again is refused");
    }

    static void AlreadyThere()
    {
        var (game, statuses, _) = Fixture();
        Assertions.Check(statuses.Add(You, Medicated) is { } why && why.Contains("already"), "a status the actor has is refused");
        Assertions.Check(game.Adds.Count == 0, "with no game call");
        Assertions.Check(statuses.Ours(You).Count == 0, "and it never becomes ours");
        statuses.RemoveOurs();
        Assertions.Check(game.Removes.Count == 0 && game.Has(You, Medicated), "so the cleanup leaves it on");
    }

    static void OnlyOursAtGPoseEnd()
    {
        var (game, statuses, _) = Fixture();
        statuses.Add(You, Sprint);
        statuses.Add(Spawn, Raise);
        statuses.Add(Spawn, Weakness);
        game.Put(Spawn, Medicated);
        statuses.Step();

        // The session's GPose end: the first frame without GPose, the actors still tracked.
        game.InGPose = false;
        // Weakness leaves its slot meanwhile: a tick in GPose would let the mark go, the tick outside it doesn't look.
        game.Slots[Spawn][1] = 0;
        statuses.Step();
        Assertions.Check(game.Removes.Count == 0 && statuses.Ours(Spawn).Any(own => own.Id == Weakness) && statuses.Count == 3,
            "the tick outside GPose touches nothing, not even a mark whose status went");
        game.Slots[Spawn][1] = Weakness;
        Assertions.Check(statuses.RemoveOurs() == 3, "the three added come off");
        Assertions.Check(game.Removes.Select(remove => remove.Id).Order().SequenceEqual(new[] { Weakness, Sprint, Raise }.Order()),
            "only ours were removed");
        Assertions.Check(game.Has(You, Medicated) && game.Has(Spawn, Medicated), "the game's statuses stay, on you and on the spawn");
        Assertions.Check(statuses.Count == 0, "nothing is kept");
        Assertions.Check(statuses.Add(You, Sprint) is { } why && why.Contains("GPose"), "outside GPose an add is refused");
        Assertions.Check(statuses.RemoveOurs() == 0 && game.Removes.Count == 3, "a second cleanup does nothing");
    }

    static void OnlyOursAtUnload()
    {
        var (game, statuses, _) = Fixture();
        statuses.Add(You, Sprint);
        statuses.Add(Spawn, Raise);
        // The spawn's statuses can't be read at unload (gone from its slot this frame): no call on it.
        game.Actors.Remove(Spawn);
        Assertions.Check(statuses.RemoveOurs() == 1, "on unload, in GPose, ours come off the actors still there");
        Assertions.Check(game.Removes is [(var actor, _, Sprint)] && actor == You, "the actor that isn't tracked gets no call");
        Assertions.Check(game.Has(You, Medicated), "the game's status stays");
        Assertions.Check(statuses.Count == 0, "nothing is kept after unload");
    }

    static void ClearOneActor()
    {
        var (game, statuses, _) = Fixture();
        statuses.Add(You, Sprint);
        statuses.Add(You, Raise);
        statuses.Add(Spawn, Raise);
        Assertions.Check(statuses.RemoveOurs(You) == 2, "Clear takes ours off you");
        Assertions.Check(game.Removes.All(remove => remove.Actor == You) && game.Has(You, Medicated), "only yours, and not the game's");
        Assertions.Check(statuses.Ours(Spawn) is [{ Id: Raise }] && game.Has(Spawn, Raise), "the spawn keeps its added status");
        Assertions.Check(statuses.RemoveOurs(You) == 0, "a second clear finds nothing");
    }

    static void WentByItself()
    {
        var (game, statuses, _) = Fixture();
        statuses.Add(Spawn, Raise);
        statuses.Step();
        // The game (or another tool) takes it off, then puts its own on: that one isn't ours.
        game.Slots[Spawn][0] = 0;
        statuses.Step();
        Assertions.Check(statuses.Ours(Spawn).Count == 0, "a status of ours the game took off stops being ours");
        game.Put(Spawn, Raise);
        statuses.Step();
        Assertions.Check(statuses.List(Spawn) is [{ Status.Id: Raise, Ours: false }], "the same status put on again is the game's");
        statuses.RemoveOurs();
        Assertions.Check(game.Removes.Count == 0 && game.Has(Spawn, Raise), "and the cleanup leaves it on");
    }

    static void WaitingForTheGame()
    {
        var (game, statuses, warnings) = Fixture();
        game.AddsShow = false;
        Assertions.Check(statuses.Add(You, Sprint) == null, "an add the game doesn't show at once is taken");
        Assertions.Check(statuses.Ours(You) is [{ Seen: false, Slot: -1 }], "it waits, not shown");
        Assertions.Check(statuses.Add(You, Sprint) is { } waiting && waiting.Contains("is being added"), "adding it again while it waits is refused");
        statuses.Step();
        game.ShowDeferred();
        statuses.Step();
        Assertions.Check(statuses.Ours(You) is [{ Seen: true, Slot: 1 }], "shown a tick later, it is ours at its slot");
        Assertions.Check(statuses.RemoveOurs() == 1 && !game.Has(You, Sprint), "and it comes off at the cleanup");

        // One the game never shows is let go: it is never taken for ours later.
        game.AddsTake = false;
        statuses.Add(Spawn, Raise);
        for (var i = 0; i < ActorStatuses.PendingTicks; i++)
            statuses.Step();
        Assertions.Check(statuses.Ours(Spawn).Count == 0 && warnings.Any(warning => warning.Contains("never showed")), "never shown, it is let go with a warning");
        game.Put(Spawn, Raise);
        statuses.RemoveOurs();
        Assertions.Check(game.Removes.Count == 1 && game.Has(Spawn, Raise), "the game's own later Raise is left on");
    }

    static void ForgetAndSlotReuse()
    {
        var (game, statuses, _) = Fixture();
        statuses.Add(Spawn, Raise);
        statuses.Add(You, Sprint);
        statuses.ForgetActor(Spawn.ObjectIndex);
        Assertions.Check(game.Removes.Count == 0, "forgetting an actor that went makes no game call");
        Assertions.Check(statuses.Ours(Spawn).Count == 0 && statuses.Ours(You).Count == 1, "only its statuses are forgotten");

        // A new actor at the same index and the same address (the game hands the slot out again), with Raise of its own.
        game.Slots[Spawn] = new ushort[60];
        game.Put(Spawn, Raise);
        statuses.Step();
        Assertions.Check(statuses.List(Spawn) is [{ Status.Id: Raise, Ours: false }], "the new actor's Raise isn't ours");
        Assertions.Check(!statuses.All.Any(pair => pair.Actor.ObjectIndex == Spawn.ObjectIndex), "nothing is kept for the index");
        Assertions.Check(statuses.RemoveOurs() == 1, "the cleanup removes only yours");
        Assertions.Check(game.Removes.All(remove => remove.Actor == You) && game.Has(Spawn, Raise), "the new actor gets no call");
    }

    static void Refusals()
    {
        var (game, statuses, _) = Fixture();
        Assertions.Check(statuses.Add(Minion, Sprint) is { } kind && kind.Contains("battle NPCs only") && kind.Contains("Companion"), "a minion is refused, saying what it is");
        Assertions.Check(statuses.List(Minion) == null, "and its statuses aren't listed");
        Assertions.Check(statuses.Add(new ActorId(250, 0x5000), Sprint) is { } untracked && untracked.Contains("The actor is gone"), "an actor that isn't tracked is refused");
        Assertions.Check(statuses.Add(You with { Address = 0x9999 }, Sprint) != null, "an actor at another address is refused");
        Assertions.Check(statuses.Add(You, 0) == "Pick a status.", "id 0 is refused");
        Assertions.Check(statuses.Add(You, 9999) is { } unknown && unknown.Contains("doesn't exist"), "an id the sheet doesn't have is refused");
        Assertions.Check(statuses.Remove(You, Sprint, 0) is { } wrongSlot && wrongSlot.Contains("Slot 0"), "a slot that doesn't hold the status is refused");
        game.Problem = "the game's AddStatus wasn't found";
        Assertions.Check(statuses.Add(You, Sprint) is { } off && off.Contains("unavailable"), "without the game's add every change is refused, saying why");
        Assertions.Check(statuses.Remove(You, Medicated) != null, "removes too");
        game.Problem = null;
        game.InGPose = false;
        Assertions.Check(statuses.Add(You, Sprint) is { } outside && outside.Contains("GPose"), "outside GPose an add is refused");
        Assertions.Check(game.Adds.Count == 0 && game.Removes.Count == 0 && statuses.Count == 0, "no refusal reached the game or kept anything");
    }

    static void RemoveTheGames()
    {
        var (game, statuses, _) = Fixture();
        statuses.Add(You, Sprint);
        // The user's own removal of the game's status, as Brio's remove button: it goes, and isn't put back.
        Assertions.Check(statuses.Remove(You, Medicated) == null, "the user may remove a status Instant Pose didn't add");
        Assertions.Check(game.Removes is [(_, 0, Medicated)] && !game.Has(You, Medicated), "the game's remove ran on its slot");
        Assertions.Check(statuses.Ours(You) is [{ Id: Sprint }], "ours is untouched");
        statuses.RemoveOurs();
        Assertions.Check(game.Adds.Count == 1 && !game.Has(You, Medicated), "nothing puts the game's status back");
    }

    static void SameStatusTwice()
    {
        var (game, statuses, _) = Fixture();
        statuses.Add(Spawn, Raise);
        // The game puts a second Raise on the spawn after ours (slot 1).
        game.Put(Spawn, Raise);
        statuses.Step();
        Assertions.Check(statuses.List(Spawn) is [{ Status.Slot: 0, Ours: true }, { Status.Slot: 1, Ours: false }], "only the slot ours sits in is marked");
        Assertions.Check(statuses.Remove(Spawn, Raise, 1) == null && statuses.Ours(Spawn).Count == 1, "removing the game's slot keeps ours");
        game.Put(Spawn, Raise);
        statuses.RemoveOurs();
        Assertions.Check(game.Removes is [(_, 1, Raise), (_, 0, Raise)] && game.Slots[Spawn][1] == Raise, "the cleanup takes off ours, at its own slot");
    }

    static void RemoveNotTaken()
    {
        var (game, statuses, warnings) = Fixture();
        statuses.Add(You, Sprint);
        statuses.Add(Spawn, Raise);
        // The game's remove returns without taking the status off.
        game.RemovesTake = false;
        Assertions.Check(statuses.Remove(You, Sprint) is { } why && why.Contains("hasn't removed"), "a remove that didn't take says so");
        Assertions.Check(statuses.Ours(You) is [{ Id: Sprint }], "and the status stays ours, for the cleanup");
        Assertions.Check(statuses.RemoveOurs(You) == 0, "Clear counts only what came off");
        Assertions.Check(statuses.Ours(You) is [{ Id: Sprint }] && warnings.Any(warning => warning.Contains("still on actor 201")),
            "one still on after Clear stays ours, with a warning");
        Assertions.Check(statuses.RemoveOurs() == 0 && statuses.Count == 0, "the GPose end counts none and keeps nothing");

        // Taken off a tick later: Step lets the mark go.
        var (late, lateStatuses, _) = Fixture();
        lateStatuses.Add(You, Sprint);
        late.RemovesTake = false;
        lateStatuses.Remove(You, Sprint);
        late.Slots[You][1] = 0;
        lateStatuses.Step();
        Assertions.Check(lateStatuses.Ours(You).Count == 0, "a remove the game does a tick later lets the mark go at the next tick");
    }

    static void OursOnlyAtItsSlot()
    {
        var (game, statuses, _) = Fixture();
        statuses.Add(Spawn, Raise);
        // Another Raise, the game's, in slot 1; then ours leaves slot 0.
        game.Put(Spawn, Raise);
        statuses.Step();
        game.Slots[Spawn][0] = 0;
        statuses.Step();
        Assertions.Check(statuses.Ours(Spawn).Count == 0, "ours gone from its slot stops being ours, though the same id sits in another");
        Assertions.Check(statuses.List(Spawn) is [{ Status.Slot: 1, Ours: false }], "the other one is listed as the game's");
        Assertions.Check(statuses.RemoveOurs(Spawn) == 0 && game.Removes.Count == 0 && game.Slots[Spawn][1] == Raise, "Clear removes nothing");
    }

    static void ForgetMakesNoCall()
    {
        var (game, statuses, _) = Fixture();
        statuses.Add(You, Sprint);
        statuses.Add(Spawn, Raise);
        var removes = game.Removes.Count;
        statuses.Forget();
        Assertions.Check(statuses.Count == 0 && game.Removes.Count == removes, "the session's last drop forgets everything with no game call");
        Assertions.Check(game.Has(You, Sprint) && game.Has(Spawn, Raise), "the statuses are left as they are");
    }

    static void GameCallThrows()
    {
        var (game, statuses, warnings) = Fixture();
        game.ThrowOnAdd = true;
        Assertions.Check(statuses.Add(You, Sprint) is { } add && add.Contains("Address for AddStatus is null"), "a throwing add is refused with the game's message");
        Assertions.Check(statuses.Count == 0, "and nothing becomes ours");
        game.ThrowOnAdd = false;

        statuses.Add(You, Sprint);
        statuses.Add(Spawn, Raise);
        game.ThrowOnRemove.Add(You);
        Assertions.Check(statuses.Remove(You, Sprint) is { } remove && remove.Contains("remove failed"), "a throwing remove is refused with why");
        Assertions.Check(statuses.Ours(You).Count == 1, "and the status stays ours");

        var removed = -1;
        var threw = false;
        try
        {
            removed = statuses.RemoveOurs();
        }
        catch
        {
            threw = true;
        }
        Assertions.Check(!threw, "the cleanup never throws");
        Assertions.Check(removed == 1 && !game.Has(Spawn, Raise), "the spawn's status still comes off after yours failed");
        Assertions.Check(statuses.Count == 0 && warnings.Any(warning => warning.Contains("Could not remove status")), "nothing is kept, and the failure is a warning");

        game.ThrowOnRemove.Clear();
        statuses.Add(Spawn, Weakness);
        game.ThrowOnRead = true;
        Assertions.Check(statuses.Add(You, Raise) is { } read && read.Contains("Couldn't read"), "a throwing read refuses the add");
        Assertions.Check(statuses.List(You) == null, "and lists nothing");
        var stepThrew = false;
        try
        {
            statuses.Step();
        }
        catch
        {
            stepThrew = true;
        }
        Assertions.Check(!stepThrew && statuses.Ours(Spawn) is [{ Id: Weakness, Seen: true }], "a tick whose read throws doesn't throw, and keeps what is ours");
        game.ThrowOnRead = false;
        game.Slots[Spawn][0] = 0;
        statuses.Step();
        Assertions.Check(statuses.Ours(Spawn).Count == 0, "the next tick carries on: the status the game took off stops being ours");
    }
}
