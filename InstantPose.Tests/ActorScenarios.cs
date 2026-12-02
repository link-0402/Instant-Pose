using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The spawns' bookkeeping (<see cref="ActorSpawns"/>) on a fake game, a fake Penumbra, a fake Glamourer and a fake Customize+, in the style
/// of Instant Edit's <c>Tests/AnimationRegression/PartnerFixture.cs</c>: the frame steps, deletes of ours only, the GPose-end cleanup, a
/// stale slot refused, the collection given and put back, an assignment left behind taken over or left to the user, its file, no Penumbra,
/// the guard hook missing or held past GPose, the same slot and address handed out again, the autosave marks, locks and mirror modes
/// forgetting an actor that went, and the source's look: applied after Ready, undone in reverse on every delete path, missing plugins,
/// nothing to copy, a redraw during the apply or a frame after it, an actor gone with no Penumbra or game call, a clone of a clone, the copy
/// off, refusals, a spawn tied to another object with no look call, and failed clears and undos reported.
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
        Scenarios.Run(LookAppliedAfterReady);
        Scenarios.Run(LookUndoneInReverse);
        Scenarios.Run(LookPluginsMissing);
        Scenarios.Run(LookNothingToCopy);
        Scenarios.Run(LookRedraw);
        Scenarios.Run(LookActorGone);
        Scenarios.Run(LookCloneOfOurs);
        Scenarios.Run(LookNotCopied);
        Scenarios.Run(LookRefused);
        Scenarios.Run(LookParented);
        Scenarios.Run(LookRedrawLate);
        Scenarios.Run(LookUndoFailed);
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
        public string? PlayerName => "Player One";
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

        // A redraw that builds its draw object at another address bumps the actor's generation.
        public readonly Dictionary<nint, int> Generations = [];

        public nint DrawObjectOf(SpawnedActor actor) =>
            IsDrawn(actor) ? 0x100000 + actor.Address * 16 + Generations.GetValueOrDefault(actor.Address) : 0;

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

    /// <summary>Glamourer: a state per object (none means nothing to copy); the apply puts it on the object.</summary>
    private sealed class FakeLooks(List<string> order) : ISpawnLooks
    {
        public readonly List<string> Calls = [];
        public readonly Dictionary<int, string> States = [];
        public bool Available { get; set; } = true;
        public LinkOutcome? ReadAnswer;
        public LinkOutcome ApplyAnswer = new(LinkStatus.Done);
        public LinkOutcome ForgetAnswer = new(LinkStatus.Done);
        // Runs inside the apply, as Glamourer's redraw of a body-changing state would start.
        public Action<int>? Applying;

        public (LinkOutcome Outcome, string? State) Read(int objectIndex)
        {
            Add($"glamourer read {objectIndex}");
            if (ReadAnswer is { } answer)
                return (answer, null);
            return States.TryGetValue(objectIndex, out var state) ? (new LinkOutcome(LinkStatus.Done), state) : (new LinkOutcome(LinkStatus.Nothing), null);
        }

        public LinkOutcome Apply(int objectIndex, string state)
        {
            Add($"glamourer apply {objectIndex} {state}");
            Applying?.Invoke(objectIndex);
            if (ApplyAnswer.Status == LinkStatus.Done)
                States[objectIndex] = state;
            return ApplyAnswer;
        }

        public LinkOutcome Forget(string name)
        {
            Add($"glamourer forget {name}");
            return ForgetAnswer;
        }

        // Presets: PresetScenarios.
        public LinkOutcome ApplyDesign(int objectIndex, Guid design)
        {
            Add($"glamourer design {objectIndex}");
            return ApplyAnswer;
        }

        private void Add(string call)
        {
            Calls.Add(call);
            order.Add(call);
        }
    }

    /// <summary>Customize+: an active profile per object (none means nothing to copy); temporary profiles labelled t1, t2...</summary>
    private sealed class FakeProfiles(List<string> order) : ISpawnProfiles
    {
        public readonly List<string> Calls = [];
        public readonly Dictionary<int, string> Active = [];
        public readonly List<Guid> Made = [];
        public bool Available { get; set; } = true;
        public LinkOutcome? ApplyAnswer;
        public LinkOutcome RemoveAnswer = new(LinkStatus.Done);
        public LinkOutcome ClearAnswer = new(LinkStatus.Nothing);

        public (LinkOutcome Outcome, string? Profile) Read(int objectIndex)
        {
            Add($"profile read {objectIndex}");
            return Active.TryGetValue(objectIndex, out var profile) ? (new LinkOutcome(LinkStatus.Done), profile) : (new LinkOutcome(LinkStatus.Nothing), null);
        }

        public (LinkOutcome Outcome, Guid? Temporary) Apply(int objectIndex, string profile)
        {
            Add($"profile apply {objectIndex} {profile}");
            if (ApplyAnswer is { } answer)
                return (answer, null);
            Made.Add(Guid.NewGuid());
            return (new LinkOutcome(LinkStatus.Done), Made[^1]);
        }

        public LinkOutcome Remove(Guid temporary)
        {
            Add($"profile remove t{Made.IndexOf(temporary) + 1}");
            return RemoveAnswer;
        }

        public LinkOutcome Clear(int objectIndex)
        {
            Add($"profile clear {objectIndex}");
            return ClearAnswer;
        }

        // Presets: PresetScenarios.
        public (LinkOutcome Outcome, string? Profile) ReadProfile(Guid profile)
        {
            Add("profile read by id");
            return (new LinkOutcome(LinkStatus.Missing), null);
        }

        private void Add(string call)
        {
            Calls.Add(call);
            order.Add(call);
        }
    }

    // Every call any fake took, in order, the assignments made, kept in memory, and the fake Glamourer and Customize+ of the last Make.
    private static List<string> order = [];
    private static SpawnAssignments store = new(null);
    private static FakeLooks looks = new([]);
    private static FakeProfiles profiles = new([]);

    private static (ActorSpawns Spawns, FakeGame Game, FakeCollections Collections, List<string> Warnings) Make()
    {
        order = [];
        var game = new FakeGame(order);
        var collections = new FakeCollections(order);
        // The player's copy has the user's own collection.
        collections.Assigned[201] = new CollectionInfo(false, Users, "Users");
        var warnings = new List<string>();
        store = new SpawnAssignments(null);
        looks = new FakeLooks(order);
        profiles = new FakeProfiles(order);
        return (new ActorSpawns(game, collections, looks, profiles, store, warnings.Add), game, collections, warnings);
    }

    /// <summary>
    /// A game whose source has a look to copy: Glamourer has the player's state on 201, Customize+ the player's profile on object 0, which
    /// Penumbra gives 201 the identity of (Customize+ answers none for 201 itself, measured 2026-11-21).
    /// </summary>
    private static (ActorSpawns Spawns, FakeGame Game, FakeCollections Collections, List<string> Warnings) MakeLooked()
    {
        var made = Make();
        looks.States[201] = "G201";
        profiles.Active[0] = "P0";
        made.Collections.Parents[201] = 0;
        return made;
    }

    // Past the draw, the apply and the wait for its redraw.
    private static void Settle(ActorSpawns spawns)
    {
        for (var i = 0; i < 8 + ActorSpawns.RedrawFrames; i++)
            spawns.Step();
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

    static void LookAppliedAfterReady()
    {
        var (spawns, game, _, warnings) = MakeLooked();
        var (spawned, _) = spawns.Clone(201, false, true);
        Assertions.Check(order.SequenceEqual(["spawn 201 Pose One reserve=False companion=False position=True", "assign 202 Users create=True delete=True",
                "glamourer forget Pose One", "glamourer read 201", "profile clear 202", "profile read 0"]),
            "look: the spawn clears what its name holds, then reads the source's state and the profile of the object it takes its identity from" + Detail(order));
        Assertions.Check(spawned is { Glamourer: false, CustomizePlus: false }, "look: nothing applied before the draw");
        for (var i = 0; i < 3; i++)
            spawns.Step();
        Assertions.Check(!order.Any(call => call.Contains("apply")) && game.Calls.Contains("draw 202"), "look: drawn, the look waits for its draw object");
        spawns.Step();
        var draw = order.IndexOf("draw 202");
        var state = order.IndexOf("glamourer apply 202 G201");
        var profile = order.IndexOf("profile apply 202 P0");
        Assertions.Check(draw >= 0 && state > draw && profile == state + 1 && spawns.Views[0] is { Stage: SpawnStage.Ready, Glamourer: true, CustomizePlus: true },
            "look: once drawn it is Ready with the state, then the profile, applied" + Detail(order));
        Assertions.Check(!game.Calls.Contains("clear offset 202"), "look: the offset isn't cleared in the apply's step");
        for (var i = 0; i < ActorSpawns.RedrawFrames; i++)
            spawns.Step();
        Assertions.Check(!game.Calls.Contains("clear offset 202") && !spawns.Views[0].Settled,
            "look: with the draw object from before the apply, the clear waits for a redraw that may start late");
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call == "clear offset 202") == 1 && spawns.Views[0].Settled && order.Last() == "clear offset 202",
            "look: no redraw came, so the offset is cleared after the wait and it settles" + Detail(order));
        Settle(spawns);
        Assertions.Check(order.Count(call => call.Contains("apply")) == 2 && warnings.Count == 0 && spawns.Views[0].Notes.Count == 0,
            "look: applied once, with no note");

        var (unparented, _, collections, _) = MakeLooked();
        collections.Available = false;
        unparented.Clone(201, false, true);
        Assertions.Check(profiles.Calls.SequenceEqual(["profile clear 202", "profile read 0"]),
            "look: without Penumbra's answer the player's copy still takes the player's profile" + Detail(profiles.Calls));
    }

    static void LookUndoneInReverse()
    {
        string[] undo = ["profile remove t1", "glamourer forget Pose One", "assign 202 none create=False delete=True", "delete 202"];
        foreach (var (path, delete) in new (string, Action<ActorSpawns, FakeGame>)[]
                 {
                     ("delete", (spawns, _) => spawns.Delete(202)),
                     // Also GPose's end (PoseSession.OnGPoseChanged(false)) and the unload or hot reload (PoseSession.Dispose): both call this
                     // DeleteAll, which doesn't look at GPose, so neither has a case of its own.
                     ("delete all", (spawns, _) => spawns.DeleteAll()),
                     // Out of GPose, the step's own sweep when that delete didn't run.
                     ("sweep", (spawns, game) => { game.InGPose = false; spawns.Step(); }),
                 })
        {
            var (spawns, game, _, warnings) = MakeLooked();
            spawns.Clone(201, false, true);
            Settle(spawns);
            var before = order.Count;
            delete(spawns, game);
            var calls = order.Skip(before).ToArray();
            Assertions.Check(calls.SequenceEqual(undo) && spawns.Count == 0 && warnings.Count == 0,
                $"undo, {path}: the temporary profile, the Glamourer state, the collection assignment, then the actor" + Detail(calls));
        }
    }

    static void LookPluginsMissing()
    {
        var (spawns, game, _, warnings) = MakeLooked();
        looks.Available = false;
        profiles.Available = false;
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(problem == null && spawned!.Notes.SequenceEqual([ActorSpawns.NoGlamourer, ActorSpawns.NoCustomizePlus]),
            "missing: without Glamourer or Customize+ it still spawns, with a note saying what it lacks");
        Settle(spawns);
        spawns.Delete(202);
        Assertions.Check(looks.Calls.Count == 0 && profiles.Calls.Count == 0 && game.Calls.Contains("draw 202") && game.Calls.Contains("delete 202") &&
                         spawns.Views.Count == 0 && warnings.Count == 2,
            "missing: no call to either at the spawn, the steps or the delete" + Detail(order));

        var (only, _, _, _) = MakeLooked();
        profiles.Available = false;
        only.Clone(201, false, true);
        Settle(only);
        Assertions.Check(only.Views[0] is { Glamourer: true, CustomizePlus: false } view && view.Notes.SequenceEqual([ActorSpawns.NoCustomizePlus]),
            "missing: Glamourer's part still applies without Customize+");
    }

    static void LookNothingToCopy()
    {
        var (spawns, _, _, warnings) = Make();
        spawns.Clone(201, false, true);
        Settle(spawns);
        Assertions.Check(spawns.Views[0] is { Settled: true, Glamourer: false, CustomizePlus: false, Notes.Count: 0 } && warnings.Count == 0,
            "nothing: a source with no state or profile spawns with no note");
        spawns.Delete(202);
        Assertions.Check(looks.Calls.SequenceEqual(["glamourer forget Pose One", "glamourer read 201"]) &&
                         profiles.Calls.SequenceEqual(["profile clear 202", "profile read 201"]),
            "nothing: nothing applied and nothing undone, only the name cleared and the source read" + Detail(order));
    }

    static void LookRedraw()
    {
        var (spawns, game, _, _) = MakeLooked();
        var address = FakeGame.AddressOf(2);
        // A body-changing state: Glamourer redraws the actor, which has no draw object for a while.
        looks.Applying = _ => game.Drawn.Remove(address);
        spawns.Clone(201, false, true);
        for (var i = 0; i < 4; i++)
            spawns.Step();
        Assertions.Check(order.Contains("glamourer apply 202 G201") && !game.IsDrawn(spawns.Views[0].Actor), "redraw: the apply starts a redraw");
        for (var i = 0; i < 5; i++)
            spawns.Step();
        Assertions.Check(!game.Calls.Contains("clear offset 202") && spawns.Views[0] is { Stage: SpawnStage.Ready, Settled: false, CustomizePlus: true },
            "redraw: while it has no draw object the offset clear waits and it isn't settled");
        game.Drawn.Add(address);
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call == "clear offset 202") == 1 && spawns.Views[0].Settled && game.Calls.Count(call => call == "draw 202") == 1,
            "redraw: drawn again, the offset is cleared once and it settles; Instant Pose doesn't draw it again itself");

        var (stuck, gameTwo, _, _) = MakeLooked();
        looks.Applying = _ => gameTwo.Drawn.Remove(FakeGame.AddressOf(2));
        stuck.Clone(201, false, true);
        for (var i = 0; i < 4 + ActorSpawns.DrawFrames; i++)
            stuck.Step();
        Assertions.Check(!gameTwo.Calls.Contains("clear offset 202"), "redraw: not cleared while the wait lasts");
        stuck.Step();
        Assertions.Check(gameTwo.Calls.Contains("clear offset 202") && stuck.Views[0].Settled && stuck.Views[0].Notes.Any(note => note.Contains("clear its draw offset")),
            "redraw: never drawn again, the offset is cleared after the wait, with a note");
    }

    static void LookActorGone()
    {
        var (spawns, _, _, warnings) = MakeLooked();
        spawns.Clone(201, false, true);
        Settle(spawns);
        var before = order.Count;
        spawns.ActorGone(202);
        Assertions.Check(spawns.Count == 0 && order.Skip(before).SequenceEqual(["profile remove t1", "glamourer forget Pose One"]),
            "gone: an actor the tracker dropped is forgotten, its profile removed by id and its state by name, with no Penumbra or game call" +
            Detail(order.Skip(before)));
        Assertions.Check(warnings.Count == 1 && warnings[0].Contains("Penumbra keeps its collection assignment"), "gone: the assignment left on its name is reported");
        before = order.Count;
        // Its slot still holds an actor, so the respawn lands at 203 under the same name.
        spawns.Clone(201, false, true);
        var calls = order.Skip(before).ToArray();
        Assertions.Check(calls.Contains("glamourer forget Pose One") && calls.Contains("profile clear 203") &&
                         Array.IndexOf(calls, "glamourer forget Pose One") < Array.IndexOf(calls, "glamourer read 201"),
            "gone: the next spawn of the name clears what Glamourer and Customize+ kept for it before reading" + Detail(calls));
    }

    static void LookCloneOfOurs()
    {
        var (spawns, game, _, _) = MakeLooked();
        spawns.Clone(201, false, true);
        Settle(spawns);
        game.Sources[202] = new SpawnSource("Pose One", false);
        spawns.Clone(202, false, true);
        Settle(spawns);
        Assertions.Check(order.Contains("glamourer read 202") && !order.Contains("profile read 202") && order.Contains("profile apply 203 P0") &&
                         order.Contains("glamourer apply 203 G201") && spawns.Views[1] is { Glamourer: true, CustomizePlus: true },
            "clone of ours: Glamourer's state is read from it, the profile it wears comes from the spawn, as Customize+ returns no temporary profile" +
            Detail(order));
        spawns.DeleteAll();
        Assertions.Check(order.IndexOf("profile remove t2") < order.IndexOf("delete 203") && order.IndexOf("delete 203") < order.IndexOf("profile remove t1"),
            "clone of ours: delete all undoes the newest first" + Detail(order));
    }

    static void LookNotCopied()
    {
        var (spawns, _, _, _) = MakeLooked();
        var (spawned, _) = spawns.Clone(201, false, true, copyLook: false);
        Settle(spawns);
        spawns.Delete(202);
        Assertions.Check(looks.Calls.SequenceEqual(["glamourer forget Pose One"]) && profiles.Calls.SequenceEqual(["profile clear 202"]) && spawned!.Notes.Count == 0,
            "copy off: only the name is cleared, nothing read, applied or undone" + Detail(order));

        var (missing, _, _, _) = Make();
        looks.Available = false;
        profiles.Available = false;
        Assertions.Check(missing.Clone(201, false, true, copyLook: false).Spawned!.Notes.Count == 0, "copy off: missing plugins need no note");
    }

    static void LookRefused()
    {
        var (spawns, _, _, _) = MakeLooked();
        looks.ReadAnswer = new LinkOutcome(LinkStatus.Locked, 6);
        var (spawned, _) = spawns.Clone(201, false, true);
        Assertions.Check(spawned!.Notes.Any(note => note.Contains("locks the source's Glamourer state")), "refused: a source locked by another plugin is said");
        Settle(spawns);
        Assertions.Check(!looks.Calls.Any(call => call.StartsWith("glamourer apply")) && spawns.Views[0] is { Glamourer: false, CustomizePlus: true },
            "refused: no state to apply, the profile still is");

        var (failed, _, _, _) = MakeLooked();
        looks.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 7);
        profiles.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 2);
        failed.Clone(201, false, true);
        Settle(failed);
        var before = order.Count;
        failed.Delete(202);
        Assertions.Check(failed.Count == 0 && order.Skip(before).SequenceEqual(["assign 202 none create=False delete=True", "delete 202"]),
            "refused: an apply either plugin refused is noted and has nothing to undo" + Detail(order.Skip(before)));
    }

    static void LookParented()
    {
        var (spawns, game, collections, _) = MakeLooked();
        collections.Parents[202] = 201;
        var (spawned, _) = spawns.Clone(201, false, true);
        Settle(spawns);
        spawns.Delete(202);
        Assertions.Check(looks.Calls.Count == 0 && profiles.Calls.Count == 0 && game.Calls.Contains("delete 202") && spawns.Count == 0,
            "parented: a spawn Penumbra ties to another object makes no Glamourer or Customize+ call, at the spawn or the delete" + Detail(order));
        Assertions.Check(spawned!.Notes.Any(note => note.Contains("weren't copied")), "parented: the look not copied is said");

        var (off, _, offCollections, _) = MakeLooked();
        offCollections.Parents[202] = 201;
        var (plain, _) = off.Clone(201, false, true, copyLook: false);
        Assertions.Check(looks.Calls.Count == 0 && profiles.Calls.Count == 0 && !plain!.Notes.Any(note => note.Contains("weren't copied")),
            "parented: with the copy off it needs no note either");
    }

    static void LookRedrawLate()
    {
        var (spawns, game, _, warnings) = MakeLooked();
        var address = FakeGame.AddressOf(2);
        spawns.Clone(201, false, true);
        for (var i = 0; i < 4; i++)
            spawns.Step();
        Assertions.Check(order.Contains("glamourer apply 202 G201") && game.IsDrawn(spawns.Views[0].Actor), "late redraw: applied, the old draw object still there");
        spawns.Step();
        Assertions.Check(!game.Calls.Contains("clear offset 202"), "late redraw: the old draw object doesn't clear the offset");
        game.Drawn.Remove(address);
        spawns.Step();
        Assertions.Check(!game.Calls.Contains("clear offset 202"), "late redraw: the redraw starts a frame after the apply, and the clear waits");
        game.Generations[address] = 1;
        game.Drawn.Add(address);
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call == "clear offset 202") == 1 && spawns.Views[0] is { Settled: true, Notes.Count: 0 } && warnings.Count == 0,
            "late redraw: the new draw object clears the offset once, before the wait for a redraw ends, with no note");

        var (moved, movedGame, _, _) = MakeLooked();
        moved.Clone(201, false, true);
        for (var i = 0; i < 5; i++)
            moved.Step();
        Assertions.Check(!movedGame.Calls.Contains("clear offset 202"), "late redraw: not cleared on the old draw object");
        movedGame.Generations[address] = 1;
        moved.Step();
        Assertions.Check(movedGame.Calls.Count(call => call == "clear offset 202") == 1 && moved.Views[0].Settled,
            "late redraw: a draw object at another address with no gap between also clears it");
    }

    static void LookUndoFailed()
    {
        var (spawns, game, _, warnings) = MakeLooked();
        looks.ForgetAnswer = new LinkOutcome(LinkStatus.Failed, 5);
        profiles.ClearAnswer = new LinkOutcome(LinkStatus.Failed, 4);
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(problem == null && warnings.Count == 2 &&
                         warnings.Any(warning => warning.Contains("Glamourer couldn't drop the state left on its name")) &&
                         warnings.Any(warning => warning.Contains("Customize+ couldn't remove the temporary profile left on its name")),
            "undo failed: a clear before the draw that fails is reported and the spawn goes on" + Detail(warnings));
        Settle(spawns);
        Assertions.Check(spawns.Views[0] is { Glamourer: true, CustomizePlus: true }, "undo failed: the look still applies");
        profiles.RemoveAnswer = new LinkOutcome(LinkStatus.Failed, 9);
        spawns.Delete(202);
        Assertions.Check(warnings.Count == 4 &&
                         warnings.Any(warning => warning.Contains("Customize+ couldn't remove its temporary profile")) &&
                         warnings.Any(warning => warning.Contains("Glamourer couldn't drop its state")),
            "undo failed: a profile removal or state drop that fails at the delete is reported" + Detail(warnings));
        Assertions.Check(spawns.Count == 0 && order.Skip(order.IndexOf("profile remove t1")).SequenceEqual(
                             ["profile remove t1", "glamourer forget Pose One", "assign 202 none create=False delete=True", "delete 202"]) &&
                         !game.Exists(spawned!.Actor),
            "undo failed: the collection is still put back and the actor deleted" + Detail(order));
    }

    private static string Detail(IEnumerable<string> calls) => $" ({string.Join(" | ", calls)})";
}
