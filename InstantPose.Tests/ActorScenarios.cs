using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The spawns' bookkeeping (<see cref="ActorSpawns"/>) on a fake game and a fake Penumbra, in the style of Instant Edit's
/// <c>Tests/AnimationRegression/PartnerFixture.cs</c>: the frame steps, deletes of ours only, the GPose-end cleanup, a stale slot refused,
/// the collection given and put back, an assignment left behind taken over or left to the user, its file, no Penumbra, the guard hook
/// missing or held past GPose, the same slot and address handed out again, and the autosave marks, locks and mirror modes forgetting an
/// actor that went.
/// </summary>
internal static class ActorScenarios
{
    public static void Run()
    {
        Scenarios.Run(Names);
        Scenarios.Run(StepsWithCollection);
        Scenarios.Run(StepsWithoutAssignment);
        Scenarios.Run(DrawTimeout);
        Scenarios.Run(CompanionFlags);
        Scenarios.Run(OursOnlyDelete);
        Scenarios.Run(GPoseEndCleanup);
        Scenarios.Run(StaleSlotRefused);
        Scenarios.Run(TrackerDropsOurs);
        Scenarios.Run(CollectionPutBack);
        Scenarios.Run(CollectionNoneBefore);
        Scenarios.Run(CollectionAlreadySame);
        Scenarios.Run(CollectionRefused);
        Scenarios.Run(ParentNotSelf);
        Scenarios.Run(NoPenumbra);
        Scenarios.Run(GuardMissing);
        Scenarios.Run(RefusedOutsideGPose);
        Scenarios.Run(MarksForget);
        Scenarios.Run(GuardHeldWhileLive);
        Scenarios.Run(StepSweepsOutsideGPose);
        Scenarios.Run(SameSlotSameAddress);
        Scenarios.Run(LeftoverTakenOver);
        Scenarios.Run(LeftoverNameFirst);
        Scenarios.Run(LeftoverUserChanged);
        Scenarios.Run(LeftoverKept);
        Scenarios.Run(AssignmentsFile);
        Scenarios.Run(LocksAndMirrorsForget);
    }

    private static readonly Guid Users = Guid.NewGuid();
    private static readonly Guid Default = Guid.NewGuid();
    private static readonly Guid Old = Guid.NewGuid();

    /// <summary>
    /// A game with the player's copy at 201 and another tool's actor at 240, slots handed out from 2 (object 202), each slot always at the
    /// same address, as the game hands slot 2 out again at the same address (vault, 2026-12-02).
    /// </summary>
    private sealed class FakeGame(List<string> order) : ISpawnGame
    {
        public readonly List<string> Calls = [];
        // Client slot to address: what GetObjectByIndex finds now.
        public readonly Dictionary<uint, nint> Slots = [];
        public readonly Dictionary<int, SpawnSource> Sources = new() { [201] = new SpawnSource("Player One", false), [240] = new SpawnSource("Brio One", false) };
        public readonly HashSet<nint> Ready = [];
        public readonly HashSet<nint> Drawn = [];
        public readonly HashSet<string> Taken = new(StringComparer.OrdinalIgnoreCase) { "Player One", "Brio One" };
        public bool InGPose { get; set; } = true;
        public string? GuardProblem { get; set; }
        public bool ReadyAtOnce = true;
        public bool CompanionReady = true;
        // What ActorSpawns last said: a spawn of ours lives, so the guard keeps skipping.
        public bool Live;

        public static nint AddressOf(uint slot) => (nint)(0x1000 + slot * 0x10);

        public SpawnSource? Source(int objectIndex) => Sources.GetValueOrDefault(objectIndex);

        public bool NameTaken(string name) => Taken.Contains(name);

        public (SpawnedActor? Actor, string? Problem) Spawn(int sourceIndex, string name, bool reserveCompanion, bool copyCompanion, bool copyPosition)
        {
            Add($"spawn {sourceIndex} {name} reserve={reserveCompanion} companion={copyCompanion} position={copyPosition}");
            uint slot = 2;
            while (Slots.ContainsKey(slot))
                slot++;
            var address = AddressOf(slot);
            Slots[slot] = address;
            if (ReadyAtOnce)
                Ready.Add(address);
            return (new SpawnedActor(slot, (ushort)(200 + slot), address), null);
        }

        public bool Exists(SpawnedActor actor) => Slots.TryGetValue(actor.Slot, out var address) && address == actor.Address;

        public bool ReadyToDraw(SpawnedActor actor) => Exists(actor) && Ready.Contains(actor.Address);

        public void Draw(SpawnedActor actor)
        {
            Add($"draw {actor.ObjectIndex}");
            Drawn.Add(actor.Address);
        }

        public bool IsDrawn(SpawnedActor actor) => Exists(actor) && Drawn.Contains(actor.Address);

        public bool DrawCompanion(SpawnedActor actor)
        {
            Add($"companion {actor.ObjectIndex}");
            return CompanionReady;
        }

        public void ClearDrawOffset(SpawnedActor actor) => Add($"clear offset {actor.ObjectIndex}");

        public void Delete(SpawnedActor actor)
        {
            Add($"delete {actor.ObjectIndex}");
            if (!Exists(actor))
                return;
            Slots.Remove(actor.Slot);
            Drawn.Remove(actor.Address);
        }

        public void SpawnsLive(bool live) => Live = live;

        private void Add(string call)
        {
            Calls.Add(call);
            order.Add(call);
        }
    }

    private sealed class FakeCollections(List<string> order) : ISpawnCollections
    {
        public readonly List<string> Calls = [];
        public bool Available { get; set; } = true;
        public readonly Dictionary<int, CollectionInfo> Assigned = [];
        public readonly Dictionary<int, int> Parents = [];
        public AssignOutcome? Refuse;
        public CollectionInfo Fallback = new(false, Default, "Default");

        public int ParentOf(int objectIndex) => Parents.GetValueOrDefault(objectIndex, objectIndex);

        public CollectionInfo? Current(int objectIndex) => Assigned.TryGetValue(objectIndex, out var own) ? own : Fallback;

        public AssignOutcome Assign(int objectIndex, Guid? collection, bool allowCreate, bool allowDelete)
        {
            Calls.Add($"assign {objectIndex} {Label(collection)} create={allowCreate} delete={allowDelete}");
            order.Add(Calls[^1]);
            if (Refuse is { } refused)
                return refused;
            if (collection is { } id)
                Assigned[objectIndex] = new CollectionInfo(true, id, Label(id));
            else
                Assigned.Remove(objectIndex);
            return new AssignOutcome(AssignStatus.Applied);
        }

        public static string Label(Guid? id) => id == null ? "none" : id == Users ? "Users" : id == Default ? "Default" : id == Old ? "Old" : id.ToString()!;
    }

    // Every call either fake took, in order, and the assignments made, kept in memory.
    private static List<string> order = [];
    private static SpawnAssignments store = new(null);

    private static (ActorSpawns Spawns, FakeGame Game, FakeCollections Collections, List<string> Warnings) Make()
    {
        order = [];
        var game = new FakeGame(order);
        var collections = new FakeCollections(order);
        // The player's copy has the user's own collection.
        collections.Assigned[201] = new CollectionInfo(false, Users, "Users");
        var warnings = new List<string>();
        store = new SpawnAssignments(null);
        return (new ActorSpawns(game, collections, store, warnings.Add), game, collections, warnings);
    }

    static void Names()
    {
        Assertions.Check(ActorSpawns.Name(1) == "Pose One" && ActorSpawns.Name(19) == "Pose Nineteen" && ActorSpawns.Name(20) == "Pose Twenty" &&
                         ActorSpawns.Name(21) == "Pose Twentyone" && ActorSpawns.Name(99) == "Pose Ninetynine", "spawn names: Pose One to Pose Ninetynine, one word after Pose");
        var (spawns, game, _, _) = Make();
        game.Taken.Add("Pose One");
        var (first, _) = spawns.Clone(201, false, true);
        var (second, _) = spawns.Clone(201, false, true);
        Assertions.Check(first?.Name == "Pose Two" && second?.Name == "Pose Three", "spawn names: a name the player or a tracked actor has is skipped, and ours are never shared");
    }

    static void StepsWithCollection()
    {
        var (spawns, game, collections, _) = Make();
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(problem == null && spawned is { Stage: SpawnStage.Waiting, Collection: "Users", Actor.ObjectIndex: 202 },
            "steps: a clone of 201 lands at 202 waiting, with the source's collection");
        Assertions.Check(collections.Calls.SequenceEqual(["assign 202 Users create=True delete=True"]), "steps: the source's collection is assigned to the new index");
        spawns.Step();
        spawns.Step();
        Assertions.Check(!game.Calls.Contains("draw 202"), "steps: two frames pass without a draw while Penumbra builds the collection");
        spawns.Step();
        Assertions.Check(game.Calls.Contains("draw 202") && spawns.Views[0].Stage == SpawnStage.Drawing, "steps: the third frame draws it");
        spawns.Step();
        Assertions.Check(spawns.Views[0].Stage == SpawnStage.Ready && !game.Calls.Contains("clear offset 202"), "steps: drawn, it is Ready, the offset not cleared yet");
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call == "clear offset 202") == 1 && spawns.Views[0].Settled, "steps: the frame after Ready clears the Simple Heels offset");
        spawns.Step();
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call == "clear offset 202") == 1, "steps: the offset is cleared once only");
    }

    static void StepsWithoutAssignment()
    {
        var (spawns, game, collections, _) = Make();
        collections.Available = false;
        spawns.Clone(201, false, true);
        spawns.Step();
        Assertions.Check(game.Calls.Contains("draw 202"), "steps: with no collection assigned the first frame draws it");
    }

    static void DrawTimeout()
    {
        var (spawns, game, collections, _) = Make();
        collections.Available = false;
        game.ReadyAtOnce = false;
        spawns.Clone(201, false, true);
        for (var i = 0; i < ActorSpawns.DrawFrames; i++)
            spawns.Step();
        Assertions.Check(!game.Calls.Contains("draw 202"), "draw timeout: not drawn while the game isn't ready");
        spawns.Step();
        Assertions.Check(game.Calls.Contains("draw 202") && spawns.Views[0].Notes.Any(note => note.Contains("drawn anyway")),
            "draw timeout: drawn anyway after the wait, with a note");
    }

    static void CompanionFlags()
    {
        var (spawns, game, _, _) = Make();
        game.Sources[201] = new SpawnSource("Player One", true);
        spawns.Clone(201, false, true);
        spawns.Clone(201, true, false);
        game.Sources[201] = new SpawnSource("Player One", false);
        spawns.Clone(201, true, true);
        Assertions.Check(game.Calls.Contains("spawn 201 Pose One reserve=False companion=False position=True") &&
                         game.Calls.Contains("spawn 201 Pose Two reserve=True companion=True position=False") &&
                         game.Calls.Contains("spawn 201 Pose Three reserve=True companion=False position=True"),
            "companion: copied only into a reserved slot from a source that has one out" + Detail(game.Calls));
        game.CompanionReady = false;
        for (var i = 0; i < 10; i++)
            spawns.Step();
        Assertions.Check(game.Calls.Contains("companion 203") && !game.Calls.Contains("companion 202") && !game.Calls.Contains("companion 204") &&
                         !spawns.Views.Single(view => view.Actor.ObjectIndex == 203).Settled,
            "companion: only the spawn with a companion copied waits to draw it");
        game.CompanionReady = true;
        spawns.Step();
        Assertions.Check(spawns.Views.All(view => view.Settled), "companion: drawn, the spawn settles");
    }

    static void OursOnlyDelete()
    {
        var (spawns, game, collections, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Clone(201, false, true);
        var refused = spawns.Delete(240);
        Assertions.Check(refused != null && !game.Calls.Any(call => call.StartsWith("delete")), "ours only: another tool's actor is refused and never touched");
        Assertions.Check(spawns.Delete(201) != null && spawns.Count == 2, "ours only: the player's copy is refused");
        Assertions.Check(spawns.Delete(202) == null && spawns.Count == 1 && game.Calls.Contains("delete 202") && !spawns.Owns(202), "ours only: our spawn is deleted");
        Assertions.Check(spawns.Delete(202) != null, "ours only: a spawn deleted already is no longer ours");
        Assertions.Check(spawns.DeleteAll() == 1 && spawns.Count == 0 && game.Calls.Count(call => call.StartsWith("delete")) == 2 && !game.Calls.Contains("delete 240"),
            "ours only: delete all deletes the rest of ours and nothing else");
        var unassign = order.IndexOf("assign 203 none create=False delete=True");
        Assertions.Check(unassign >= 0 && order.IndexOf("delete 203") == unassign + 1,
            "ours only: each delete takes the collection assignment back first" + Detail(order));
    }

    static void GPoseEndCleanup()
    {
        var (spawns, game, _, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Clone(240, false, true);
        spawns.Step();
        // PoseSession.OnGPoseChanged(false): our spawns go, newest first.
        game.InGPose = false;
        Assertions.Check(spawns.DeleteAll() == 2 && spawns.Count == 0, "GPose end: every spawn of ours is deleted");
        var deletes = game.Calls.Where(call => call.StartsWith("delete")).ToArray();
        Assertions.Check(deletes.SequenceEqual(["delete 203", "delete 202"]), "GPose end: newest first, and only ours" + Detail(deletes));
        Assertions.Check(spawns.Clone(201, false, true).Problem == ActorSpawns.NotInGPose, "GPose end: no spawn outside GPose");
    }

    static void StaleSlotRefused()
    {
        var (spawns, game, collections, warnings) = Make();
        var (spawned, _) = spawns.Clone(201, false, true);
        var actor = spawned!.Actor;
        // Another tool deleted it and something else holds the slot now, at another address.
        game.Slots[actor.Slot] = 0x9990;
        collections.Calls.Clear();
        Assertions.Check(spawns.Delete(actor.ObjectIndex) == null && spawns.Count == 0, "stale slot: the spawn is forgotten");
        Assertions.Check(!game.Calls.Contains("delete 202") && collections.Calls.Count == 0 && game.Slots[actor.Slot] == 0x9990,
            "stale slot: no delete and no Penumbra call reach the slot's new object" + Detail(collections.Calls));
        Assertions.Check(warnings.Any(warning => warning.Contains("keeps its collection assignment")), "stale slot: the assignment left in Penumbra is reported");

        var (spawnsTwo, gameB, collectionsB, _) = Make();
        spawnsTwo.Clone(201, false, true);
        gameB.Slots.Remove(2);
        spawnsTwo.Step();
        Assertions.Check(spawnsTwo.Count == 0 && !gameB.Calls.Any(call => call.StartsWith("draw") || call.StartsWith("delete")) && collectionsB.Calls.Count == 1,
            "stale slot: a step forgets a spawn whose slot went, with no call");
    }

    static void TrackerDropsOurs()
    {
        var (spawns, game, collections, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Step();
        // Another tool deleted ours and made its own in the same slot at the same address; the tracker dropped ours.
        spawns.ActorGone(202);
        Assertions.Check(spawns.Count == 0, "tracker: an actor of ours the tracker dropped is forgotten, even when its slot holds the same address again");
        Assertions.Check(spawns.DeleteAll() == 0 && !game.Calls.Any(call => call.StartsWith("delete")) && collections.Calls.Count == 1,
            "tracker: the actor now in its slot is never deleted or unassigned");

        var (fresh, gameTwo, collectionsTwo, _) = Make();
        // Without Penumbra each spawn draws on its first step.
        collectionsTwo.Available = false;
        fresh.Clone(201, false, true);
        fresh.Step();
        fresh.Delete(202);
        // A new spawn takes the slot before the tracker's next tick drops the one deleted.
        fresh.Clone(201, false, true);
        fresh.ActorGone(202);
        Assertions.Check(fresh.Count == 1 && fresh.Owns(202), "tracker: a removal for the slot's old actor leaves a spawn made since the last step alone");
        fresh.Step();
        Assertions.Check(gameTwo.Calls.Count(call => call == "draw 202") == 2, "tracker: the new spawn goes on to its draw");
    }

    static void CollectionPutBack()
    {
        var (spawns, _, collections, _) = Make();
        // The user has an assignment for the spawn's name already.
        collections.Assigned[202] = new CollectionInfo(true, Old, "Old");
        spawns.Clone(201, false, true);
        spawns.Delete(202);
        Assertions.Check(collections.Calls.SequenceEqual(["assign 202 Users create=True delete=True", "assign 202 Old create=False delete=False"]) &&
                         collections.Assigned[202].Id == Old,
            "collection: the user's own assignment is put back as it was" + Detail(collections.Calls));
    }

    static void CollectionNoneBefore()
    {
        var (spawns, _, collections, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Last() == "assign 202 none create=False delete=True" && !collections.Assigned.ContainsKey(202),
            "collection: an assignment the spawn made is removed");
    }

    static void CollectionAlreadySame()
    {
        var (spawns, game, collections, _) = Make();
        collections.Assigned.Remove(201);
        var (spawned, _) = spawns.Clone(201, false, true);
        spawns.Step();
        Assertions.Check(collections.Calls.Count == 0 && spawned?.Collection == "Default" && game.Calls.Contains("draw 202"),
            "collection: a spawn that has the source's collection already isn't assigned and draws at once");
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Count == 0, "collection: nothing to put back");
    }

    static void CollectionRefused()
    {
        var (spawns, game, collections, warnings) = Make();
        collections.Refuse = new AssignOutcome(AssignStatus.Failed, 7);
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(problem == null && spawned!.Notes.Any(note => note.Contains("error 7")) && warnings.Count == 1,
            "collection: Penumbra's refusal is reported and the spawn stays");
        spawns.Step();
        Assertions.Check(game.Calls.Contains("draw 202"), "collection: not assigned, it draws without the wait");
        collections.Calls.Clear();
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Count == 0, "collection: nothing assigned, nothing taken back");
    }

    static void ParentNotSelf()
    {
        var (spawns, _, collections, _) = Make();
        collections.Parents[202] = 201;
        var (spawned, _) = spawns.Clone(201, false, true);
        Assertions.Check(collections.Calls.Count == 0 && spawned!.Notes.Any(note => note.Contains("object 201's identity")),
            "parent: a spawn Penumbra ties to another object gets no assignment, which would land on that object's");
        collections.Parents[203] = int.MinValue;
        var (unknown, _) = spawns.Clone(201, false, true);
        Assertions.Check(collections.Calls.Count == 0 && unknown!.Notes.Any(note => note.Contains("couldn't say")), "parent: an unknown parent gets none either");
        collections.Parents[204] = -1;
        spawns.Clone(201, false, true);
        Assertions.Check(collections.Calls.SequenceEqual(["assign 204 Users create=True delete=True"]), "parent: no parent (-1) is the spawn's own identity");
    }

    static void NoPenumbra()
    {
        var (spawns, game, collections, _) = Make();
        collections.Available = false;
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(problem == null && spawned!.Notes.Contains(ActorSpawns.DefaultLook) && spawned.Collection == null,
            "no Penumbra: it spawns and says it has the default look");
        spawns.Step();
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Count == 0 && game.Calls.Contains("draw 202") && game.Calls.Contains("delete 202"),
            "no Penumbra: no collection call at spawn or delete");
    }

    static void GuardMissing()
    {
        var (spawns, game, _, _) = Make();
        game.GuardProblem = "signature not found";
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(spawned == null && problem!.Contains("HeightScaleUpdate") && problem.Contains("signature not found") && game.Calls.Count == 0,
            "guard: without the HeightScaleUpdate hook no spawn is made, and why is said");
    }

    static void RefusedOutsideGPose()
    {
        var (spawns, game, _, _) = Make();
        game.InGPose = false;
        Assertions.Check(spawns.Clone(201, false, true).Problem == ActorSpawns.NotInGPose && game.Calls.Count == 0, "GPose: no spawn outside it");
        game.InGPose = true;
        Assertions.Check(spawns.Clone(205, false, true).Problem is { } why && why.Contains("205") && game.Calls.Count == 0, "source: an untracked index is refused");
    }

    static void MarksForget()
    {
        var marks = new AutoSaveMarks();
        var edit = new BoneEdit(new BoneKey(202, SkeletonSlot.Body, 0, "j_kubi"), BoneOffset.Identity);
        marks.Saved(202, [edit], null);
        Assertions.Check(!marks.Due(202, [edit], null), "autosave marks: a saved actor isn't due again");
        marks.Forget(202);
        Assertions.Check(marks.Due(202, [edit], null), "autosave marks: an actor that went is forgotten, so the next at its index is saved");
    }

    static void GuardHeldWhileLive()
    {
        var (spawns, game, _, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Clone(201, false, true);
        Assertions.Check(game.Live, "guard: held while a spawn of ours lives");
        spawns.Step();
        spawns.ActorGone(202);
        Assertions.Check(game.Live, "guard: still held while one is left");
        spawns.Delete(203);
        Assertions.Check(!game.Live, "guard: let go once the last one is gone");
    }

    static void StepSweepsOutsideGPose()
    {
        var (spawns, game, _, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Clone(201, false, true);
        // GPose ended and the session's delete didn't run (a throw before it): the next step deletes them.
        game.InGPose = false;
        spawns.Step();
        Assertions.Check(spawns.Count == 0 && game.Calls.Contains("delete 202") && game.Calls.Contains("delete 203") && !game.Live,
            "sweep: a step outside GPose deletes every spawn left and lets the guard go");
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call.StartsWith("delete")) == 2, "sweep: nothing more to do after");
    }

    static void SameSlotSameAddress()
    {
        var (spawns, game, collections, _) = Make();
        collections.Available = false;
        var (first, _) = spawns.Clone(201, false, true);
        spawns.Step();
        spawns.Delete(202);
        var (second, _) = spawns.Clone(201, false, true);
        Assertions.Check(first!.Actor == second!.Actor && second.Actor.Address == FakeGame.AddressOf(2),
            "same address: the respawn takes the same slot at the same address");
        // The tracker's tick drops the deleted one: the respawn made since the last step stays ours.
        spawns.ActorGone(202);
        spawns.Step();
        Assertions.Check(spawns.Owns(202) && game.Calls.Count(call => call == "draw 202") == 2, "same address: the respawn is kept and drawn");
        // Another tool deletes it and makes its own there, same address: Exists can't tell, the tracker's removal does.
        spawns.Step();
        spawns.ActorGone(202);
        Assertions.Check(!spawns.Owns(202) && spawns.DeleteAll() == 0 && game.Calls.Count(call => call == "delete 202") == 1,
            "same address: the other tool's actor at our old address is never deleted");
    }

    static void LeftoverTakenOver()
    {
        var (spawns, _, collections, _) = Make();
        // An earlier "Pose One" left the player's collection on the name, over the user's Old.
        store.Own("Pose One", Users, Old);
        collections.Assigned[202] = new CollectionInfo(true, Users, "Users");
        var (spawned, _) = spawns.Clone(201, false, true);
        Assertions.Check(spawned is { Name: "Pose One", Collection: "Users" } && collections.Calls.Count == 0 && spawned.Notes.Any(note => note.Contains("Took over")),
            "leftover: the respawn of the name takes the assignment over, already the source's, with no call");
        spawns.Delete(202);
        Assertions.Check(collections.Calls.SequenceEqual(["assign 202 Old create=False delete=False"]) && store.Owned("Pose One") == null,
            "leftover: its delete puts back what the name had before ours and forgets the name" + Detail(collections.Calls));

        var (again, _, collectionsTwo, _) = Make();
        store.Own("Pose One", Old, null);
        collectionsTwo.Assigned[202] = new CollectionInfo(true, Old, "Old");
        again.Clone(201, false, true);
        Assertions.Check(collectionsTwo.Calls.SequenceEqual(["assign 202 Users create=True delete=True"]) && store.Owned("Pose One") == (Users, null),
            "leftover: taken over with another collection, the new one is set and still recorded as ours with nothing before it");
        again.Delete(202);
        Assertions.Check(collectionsTwo.Calls.Last() == "assign 202 none create=False delete=True" && !collectionsTwo.Assigned.ContainsKey(202) && store.Names.Count == 0,
            "leftover: its delete removes it");
    }

    static void LeftoverNameFirst()
    {
        var (spawns, _, _, _) = Make();
        store.Own("Pose Seven", Users, null);
        var (spawned, _) = spawns.Clone(201, false, true);
        Assertions.Check(spawned?.Name == "Pose Seven", "leftover: a name left behind is the next spawn's, so it gets cleared");
        Assertions.Check(store.Owned("Pose Seven") == (Users, null), "leftover: gone from Penumbra already, the name is assigned afresh and recorded");
    }

    static void LeftoverUserChanged()
    {
        var (spawns, _, collections, _) = Make();
        store.Own("Pose One", Users, null);
        // The user set the name to Old since.
        collections.Assigned[202] = new CollectionInfo(true, Old, "Old");
        spawns.Clone(201, false, true);
        Assertions.Check(store.Owned("Pose One") == (Users, Old), "user changed: the assignment is the user's again, kept as the one to put back");
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Last() == "assign 202 Old create=False delete=False" && collections.Assigned[202].Id == Old && store.Names.Count == 0,
            "user changed: the user's assignment is left as they set it");
    }

    static void LeftoverKept()
    {
        var (spawns, game, collections, warnings) = Make();
        spawns.Clone(201, false, true);
        collections.Available = false;
        spawns.Delete(202);
        Assertions.Check(store.Owned("Pose One") == (Users, null) && game.Calls.Contains("delete 202") && collections.Calls.Count == 1 &&
                         warnings.Any(warning => warning.Contains("takes it over")),
            "kept: Penumbra away at the delete, the actor goes and the assignment stays recorded as ours");

        var (parented, _, collectionsTwo, _) = Make();
        parented.Clone(201, false, true);
        collectionsTwo.Parents[202] = 201;
        parented.Delete(202);
        Assertions.Check(collectionsTwo.Calls.Count == 1 && store.Owned("Pose One") != null,
            "kept: tied to another object at the delete, no restore lands on that object's identity; the name stays ours");

        var (refused, _, collectionsThree, _) = Make();
        refused.Clone(201, false, true);
        collectionsThree.Refuse = new AssignOutcome(AssignStatus.Failed, 3);
        refused.Delete(202);
        Assertions.Check(store.Owned("Pose One") != null, "kept: a restore Penumbra refuses keeps the name ours");

        var (lost, gameFour, _, _) = Make();
        lost.Clone(201, false, true);
        lost.Step();
        gameFour.Slots.Remove(2);
        lost.Step();
        Assertions.Check(lost.Count == 0 && store.Owned("Pose One") != null, "kept: a spawn gone by itself leaves its name ours for the next spawn");
    }

    static void AssignmentsFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ip-spawn-assignments-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var warnings = new List<string>();
            var file = Path.Combine(folder, SpawnAssignments.FileName);
            var saved = new SpawnAssignments(folder, warnings.Add);
            saved.Own("Pose One", Users, Old);
            saved.Own("Pose Two", Default, null);
            var read = new SpawnAssignments(folder, warnings.Add);
            Assertions.Check(read.Owned("pose one") == (Users, Old) && read.Owned("Pose Two") == (Default, null) && read.Names.Count == 2 && warnings.Count == 0,
                "file: the assignments are read back by a new store, case ignored");
            read.Forget("Pose One");
            Assertions.Check(new SpawnAssignments(folder).Names.SequenceEqual(["Pose Two"]), "file: a forgotten name is gone after a reload");
            Assertions.Check(Directory.GetFiles(folder).SequenceEqual([file]), "file: written atomically, no temporary file left");
            File.WriteAllText(file, "not json");
            var broken = new SpawnAssignments(folder, warnings.Add);
            Assertions.Check(broken.Names.Count == 0 && warnings.Count == 1 && File.ReadAllText(file + ".bak") == "not json",
                "file: one that isn't JSON loads empty, warns and is kept as .bak");
        }
        finally { Directory.Delete(folder, true); }
    }

    static void LocksAndMirrorsForget()
    {
        var locks = new BoneLocks();
        var mirrors = new MirrorModes();
        var gone = new BoneKey(202, SkeletonSlot.Body, 0, "j_kubi");
        var kept = new BoneKey(201, SkeletonSlot.Body, 0, "j_kubi");
        locks.Set(gone, true);
        locks.Set(kept, true);
        mirrors.Set(gone, MirrorMode.Mirror);
        mirrors.Set(kept, MirrorMode.Copy);
        var version = locks.Version;
        locks.ForgetActor(202);
        mirrors.ForgetActor(202);
        Assertions.Check(!locks.IsLocked(gone) && locks.IsLocked(kept) && locks.Version > version, "forget: an actor that went loses its locks, the others keep theirs");
        Assertions.Check(mirrors.Get(gone) == MirrorMode.None && mirrors.Get(kept) == MirrorMode.Copy, "forget: and its mirror modes");
    }

    private static string Detail(IEnumerable<string> calls) => $" ({string.Join(" | ", calls)})";
}
