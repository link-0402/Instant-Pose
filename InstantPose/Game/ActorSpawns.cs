namespace InstantPose.Game;

/// <summary>An actor Instant Pose spawned: its client slot, object index and address. The address is an identity key only, never followed.</summary>
internal readonly record struct SpawnedActor(uint Slot, ushort ObjectIndex, nint Address);

/// <summary>A tracked GPose actor a spawn copies: its name and whether it has a companion, mount or ornament out.</summary>
internal sealed record SpawnSource(string Name, bool HasCompanion);

/// <summary>An object's Penumbra collection: whether it is the object's own (individual) assignment, and the collection in effect.</summary>
internal readonly record struct CollectionInfo(bool Individual, Guid Id, string Name);

internal enum AssignStatus
{
    Applied,
    NotLoaded,
    Missing,
    Failed,
}

/// <summary>What Penumbra answered to an assignment, with its error code when it failed.</summary>
internal readonly record struct AssignOutcome(AssignStatus Status, int Code = 0);

internal enum SpawnStage
{
    /// <summary>Spawned, not drawn yet: waiting for Penumbra's collection or for the game to be ready to draw it.</summary>
    Waiting,

    /// <summary>Asked to draw; waiting for its draw object.</summary>
    Drawing,

    Ready,
}

/// <summary>The game calls a spawn makes (<c>ActorSpawner</c>). Each checks the actor's slot still holds its address first. Framework thread only.</summary>
internal interface ISpawnGame
{
    bool InGPose { get; }

    /// <summary>Why spawning is off, or null: the <c>HeightScaleUpdate</c> guard hook isn't installed.</summary>
    string? GuardProblem { get; }

    /// <summary>The tracked GPose actor at the index with its draw object, or null.</summary>
    SpawnSource? Source(int objectIndex);

    /// <summary>Whether a spawn named this would share its Penumbra identity: the player's name, or a tracked actor's.</summary>
    bool NameTaken(string name);

    (SpawnedActor? Actor, string? Problem) Spawn(int sourceIndex, string name, bool reserveCompanion, bool copyCompanion, bool copyPosition);

    /// <summary>Whether the actor's client slot still holds its address.</summary>
    bool Exists(SpawnedActor actor);

    bool ReadyToDraw(SpawnedActor actor);

    void Draw(SpawnedActor actor);

    bool IsDrawn(SpawnedActor actor);

    /// <summary>Draws the actor's companion, mount or ornament once it is ready; true when it is drawn or there is none.</summary>
    bool DrawCompanion(SpawnedActor actor);

    /// <summary>Zeroes the draw offset Simple Heels copied onto the spawn.</summary>
    void ClearDrawOffset(SpawnedActor actor);

    /// <summary>Takes the actor out of GPose and deletes it, only while its slot still holds it.</summary>
    void Delete(SpawnedActor actor);

    /// <summary>Whether any spawn of ours lives: the guard hook keeps skipping until the last one is gone, GPose or not.</summary>
    void SpawnsLive(bool live);
}

/// <summary>Penumbra's collection calls (<c>PenumbraCollections</c>). Nothing throws. Framework thread only.</summary>
internal interface ISpawnCollections
{
    bool Available { get; }

    /// <summary>The object Penumbra takes this one's identity from: -1 for none, <see cref="int.MinValue"/> when it couldn't be read.</summary>
    int ParentOf(int objectIndex);

    /// <summary>The object's collection, or null when Penumbra has no identity for it or couldn't answer.</summary>
    CollectionInfo? Current(int objectIndex);

    /// <summary>Sets the object's individual collection, or removes it with a null <paramref name="collection"/>.</summary>
    AssignOutcome Assign(int objectIndex, Guid? collection, bool allowCreate, bool allowDelete);
}

/// <summary>A spawn as the list shows it. Settled: Ready, its draw offset cleared and its companion drawn or given up.</summary>
internal sealed record SpawnView(SpawnedActor Actor, string Name, int SourceIndex, SpawnStage Stage, bool Settled, string? Collection, IReadOnlyList<string> Notes);

/// <summary>
/// The actors Instant Pose spawned and their frame steps, after Instant Edit's <c>PartnerService</c>: a clone of any tracked GPose actor,
/// given its source's Penumbra collection, drawn two frames later (Penumbra builds a collection's file list in its next update), and its
/// Simple Heels draw offset cleared the step after it is drawn. Only actors in this set are ever deleted; a delete puts back the
/// collection assignment the spawn changed, then deletes the actor. One gone by itself (its slot holds something else, or the tracker
/// dropped it) is forgotten without a call, as its index may hold another tool's actor now. The assignments made are kept in
/// <see cref="SpawnAssignments"/> until they are undone, so one left behind is known as ours: the next spawn takes its name first, takes the
/// assignment over (unless the user changed it since) and its delete clears it. No game access: the offline tests compile this file.
/// Framework thread only.
/// </summary>
internal sealed class ActorSpawns(ISpawnGame game, ISpawnCollections collections, SpawnAssignments assignments, Action<string>? warn = null)
{
    /// <summary>
    /// Frames a spawn whose collection was assigned waits before its draw (Instant Edit's <c>PartnerService.CollectionFrames</c>): drawn
    /// before Penumbra's next update, it loads the game's own files and keeps them until a redraw.
    /// </summary>
    public const int CollectionFrames = 2;

    /// <summary>Frames a spawn waits for the game to be ready to draw it, or for its draw object, before going on anyway.</summary>
    public const int DrawFrames = 60;

    /// <summary>Frames a spawn's companion, mount or ornament is waited for before it is left undrawn.</summary>
    public const int CompanionFrames = 60;

    public const string NotInGPose = "Enter GPose to spawn an actor.";
    public const string DefaultLook = "Penumbra isn't loaded: the actor uses the game's default look.";

    // The spawn names, "Pose One" to "Pose Ninetynine": player-shaped, which Penumbra needs to tell the actor apart.
    private static readonly string[] Ones =
        ["", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten", "Eleven", "Twelve", "Thirteen", "Fourteen", "Fifteen",
         "Sixteen", "Seventeen", "Eighteen", "Nineteen"];
    private static readonly string[] Tens = ["", "", "Twenty", "Thirty", "Forty", "Fifty", "Sixty", "Seventy", "Eighty", "Ninety"];

    private readonly List<Spawn> spawns = [];
    // Frame steps run so far: a spawn made since the last one was never seen by the tracker.
    private long steps;

    private sealed class Spawn(SpawnedActor actor, string name, int source, long born)
    {
        public readonly SpawnedActor Actor = actor;
        public readonly string Name = name;
        public readonly int Source = source;
        public readonly long Born = born;
        public readonly List<string> Notes = [];
        public SpawnStage Stage = SpawnStage.Waiting;
        public bool CopyCompanion;
        // An assignment of ours stands on the name (made now or taken over), put back at the delete.
        public bool Assigned;
        // The name's own assignment before ours, null for none.
        public Guid? Previous;
        // The collection changed at the spawn, so the draw waits for Penumbra.
        public bool Changed;
        public string? Collection;
        public bool Grounded;
        public int Waited;
        public int Frames;
    }

    public int Count => spawns.Count;

    public IReadOnlyList<SpawnView> Views => [.. spawns.Select(View)];

    public bool Owns(int objectIndex) => Find(objectIndex) != null;

    /// <summary>
    /// Clones the tracked actor at <paramref name="sourceIndex"/>, with a companion slot when <paramref name="reserveCompanion"/> (its companion,
    /// mount or ornament copied too when it has one) and at its drawn spot with <paramref name="copyPosition"/>, and gives the clone the source's
    /// collection; the next frames draw it. The spawn, or null with why not.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) Clone(int sourceIndex, bool reserveCompanion, bool copyPosition)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (game.GuardProblem is { } guard)
            return (null, $"Spawning is off: the HeightScaleUpdate guard hook isn't installed ({guard}), and a spawn in water could crash the game.");
        if (game.Source(sourceIndex) is not { } source)
            return (null, $"Object {sourceIndex} isn't a loaded GPose actor.");
        if (FreeName() is not { } name)
            return (null, "Instant Pose has no free actor name left; delete a spawn first.");
        var copyCompanion = reserveCompanion && source.HasCompanion;
        var (made, problem) = game.Spawn(sourceIndex, name, reserveCompanion, copyCompanion, copyPosition);
        if (made is not { } actor)
            return (null, problem ?? "Could not spawn the actor.");

        // Kept at once, so a failure below still finds it to delete.
        var spawn = new Spawn(actor, name, sourceIndex, steps) { CopyCompanion = copyCompanion };
        spawns.Add(spawn);
        game.SpawnsLive(true);
        try
        {
            AssignCollection(spawn);
        }
        catch (Exception e)
        {
            Note(spawn, $"The collection step failed: {e.GetType().Name}: {e.Message}");
        }
        return (View(spawn), null);
    }

    /// <summary>Deletes our actor at the index: why not, or null. Another tool's actor is never touched.</summary>
    public string? Delete(int objectIndex)
    {
        if (Find(objectIndex) is not { } spawn)
            return $"Object {objectIndex} isn't an actor Instant Pose spawned; it is left alone.";
        Undo(spawn);
        return null;
    }

    /// <summary>Deletes every actor we spawned, newest first, and only those: GPose ended, the plugin unloads, or delete all. How many.</summary>
    public int DeleteAll()
    {
        var count = spawns.Count;
        while (spawns.Count > 0)
            Undo(spawns[^1]);
        return count;
    }

    /// <summary>
    /// The tracker stopped tracking the actor at the index (<c>ActorTracker.ActorRemoved</c>): ours there is forgotten without a call,
    /// unless it was spawned since the last step, which the tracker never saw (the removal is of the actor the slot held before).
    /// </summary>
    public void ActorGone(int objectIndex)
    {
        if (Find(objectIndex) is { } spawn && spawn.Born < steps)
            Lose(spawn, "the tracker dropped it");
    }

    /// <summary>
    /// Each frame, after the tracker's tick. Out of GPose, deletes every spawn left (Instant Edit's sweep: the GPose-end delete may not have
    /// run). In GPose, forgets spawns gone by themselves and moves each on a step; the Simple Heels clear comes first, so it lands the step
    /// after the spawn is Ready. A step that throws marks the spawn Ready with a note and isn't tried again.
    /// </summary>
    public void Step()
    {
        steps++;
        if (!game.InGPose)
        {
            if (spawns.Count > 0)
                DeleteAll();
            return;
        }
        for (var i = spawns.Count - 1; i >= 0; i--)
        {
            var spawn = spawns[i];
            try
            {
                Advance(spawn);
            }
            catch (Exception e)
            {
                Note(spawn, $"A frame step failed: {e.GetType().Name}: {e.Message}");
                spawn.Stage = SpawnStage.Ready;
                spawn.Grounded = true;
                spawn.CopyCompanion = false;
            }
        }
    }

    private void Advance(Spawn spawn)
    {
        if (!game.Exists(spawn.Actor))
        {
            Lose(spawn, "its slot no longer holds it");
            return;
        }
        if (spawn.Stage == SpawnStage.Ready)
        {
            if (!spawn.Grounded)
            {
                spawn.Grounded = true;
                game.ClearDrawOffset(spawn.Actor);
            }
            else if (spawn.CopyCompanion && (game.DrawCompanion(spawn.Actor) || ++spawn.Frames > CompanionFrames))
            {
                if (spawn.Frames > CompanionFrames)
                    Note(spawn, "Its companion, mount or ornament wasn't ready to draw in time.");
                spawn.CopyCompanion = false;
            }
        }
        if (spawn.Stage == SpawnStage.Waiting && (!spawn.Changed || ++spawn.Waited > CollectionFrames))
        {
            var ready = game.ReadyToDraw(spawn.Actor);
            if (ready || ++spawn.Frames > DrawFrames)
            {
                if (!ready)
                    Note(spawn, "It wasn't ready to draw in time; drawn anyway.");
                game.Draw(spawn.Actor);
                spawn.Stage = SpawnStage.Drawing;
                spawn.Frames = 0;
            }
        }
        else if (spawn.Stage == SpawnStage.Drawing)
        {
            var drawn = game.IsDrawn(spawn.Actor);
            if (drawn || ++spawn.Frames > DrawFrames)
            {
                if (!drawn)
                    Note(spawn, "It has no draw object yet.");
                spawn.Stage = SpawnStage.Ready;
                spawn.Frames = 0;
            }
        }
    }

    /// <summary>
    /// Gives the spawn its source's collection, as Instant Edit's partner presets do: not when Penumbra ties the spawn to another object
    /// (the assignment would land on that object's identity). An assignment on the name that we left behind, still the collection we set,
    /// is taken over with what was there before it; one the user changed since is theirs again and only forgotten. The assignment is made
    /// unless the spawn has the source's collection already, and recorded as ours before anything else can go wrong.
    /// </summary>
    private void AssignCollection(Spawn spawn)
    {
        var index = spawn.Actor.ObjectIndex;
        if (!collections.Available)
        {
            Note(spawn, DefaultLook);
            return;
        }
        var parent = collections.ParentOf(index);
        if (parent != index && parent != -1)
        {
            Note(spawn, parent == int.MinValue
                ? "Penumbra couldn't say whose identity the actor has, so its collection wasn't set."
                : $"Penumbra gives the actor object {parent}'s identity, so its collection wasn't set.");
            return;
        }
        var current = collections.Current(index);
        var previous = current is { Individual: true } own ? own.Id : (Guid?)null;
        if (assignments.Owned(spawn.Name) is { } left)
        {
            if (current is { Individual: true } still && still.Id == left.Set)
            {
                // Ours, left behind: what the name had before it goes back at the delete.
                spawn.Assigned = true;
                previous = left.Previous;
                Note(spawn, "Took over the collection assignment an earlier spawn of this name left behind.");
            }
            else
                assignments.Forget(spawn.Name);
        }
        spawn.Previous = previous;
        if (collections.Current(spawn.Source) is not { } source)
        {
            Note(spawn, "Penumbra couldn't read the source's collection; the actor keeps its own.");
            spawn.Collection = current?.Name;
            return;
        }
        if (current?.Id == source.Id)
        {
            spawn.Collection = source.Name;
            return;
        }
        var outcome = collections.Assign(index, source.Id, true, true);
        if (outcome.Status != AssignStatus.Applied)
        {
            Note(spawn, $"Penumbra couldn't set the collection \"{source.Name}\" ({Describe(outcome)}); the actor keeps its own.");
            spawn.Collection = current?.Name;
            return;
        }
        assignments.Own(spawn.Name, source.Id, previous);
        spawn.Assigned = true;
        spawn.Changed = true;
        spawn.Collection = source.Name;
    }

    /// <summary>
    /// Stops keeping the spawn first, then puts its collection assignment back and deletes it, each step reported when it fails. The
    /// assignment is put back only while Penumbra still gives the spawn its own identity; otherwise, or when Penumbra refuses, it stays
    /// recorded as ours for the next spawn of the name to take over.
    /// </summary>
    private void Undo(Spawn spawn)
    {
        Remove(spawn);
        if (!game.Exists(spawn.Actor))
        {
            Lose(spawn, "its slot no longer held it at the delete");
            return;
        }
        var index = spawn.Actor.ObjectIndex;
        if (spawn.Assigned)
        {
            try
            {
                var parent = collections.Available ? collections.ParentOf(index) : int.MinValue;
                if (!collections.Available)
                    warn?.Invoke($"Spawn {spawn.Name}: Penumbra isn't available to put its collection assignment back; the next spawn of the name takes it over.");
                else if (parent != index && parent != -1)
                    warn?.Invoke($"Spawn {spawn.Name}: Penumbra no longer gives it its own identity (parent {parent}), so its assignment wasn't put back; " +
                                 "the next spawn of the name takes it over.");
                else
                {
                    var restored = spawn.Previous is { } previous ? collections.Assign(index, previous, false, false) : collections.Assign(index, null, false, true);
                    if (restored.Status == AssignStatus.Applied)
                        assignments.Forget(spawn.Name);
                    else
                        warn?.Invoke($"Spawn {spawn.Name}: Penumbra couldn't put its collection assignment back ({Describe(restored)}); " +
                                     "the next spawn of the name takes it over.");
                }
            }
            catch (Exception e)
            {
                warn?.Invoke($"Spawn {spawn.Name}: the collection restore failed: {e.GetType().Name}: {e.Message}");
            }
        }
        try
        {
            game.Delete(spawn.Actor);
        }
        catch (Exception e)
        {
            warn?.Invoke($"Spawn {spawn.Name}: the delete failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// A spawn gone by itself: forgotten. Its collection assignment, made by name, stays in Penumbra (the index may hold another actor now)
    /// and recorded as ours, for the next spawn of the name to take over and clear.
    /// </summary>
    private void Lose(Spawn spawn, string why)
    {
        Remove(spawn);
        warn?.Invoke(spawn.Assigned
            ? $"Spawn {spawn.Name} at object {spawn.Actor.ObjectIndex} went by itself ({why}); Penumbra keeps its collection assignment until the next spawn of the name."
            : $"Spawn {spawn.Name} at object {spawn.Actor.ObjectIndex} went by itself ({why}).");
    }

    private void Remove(Spawn spawn)
    {
        spawns.Remove(spawn);
        game.SpawnsLive(spawns.Count > 0);
    }

    /// <summary>
    /// The name for a new spawn: first a name whose assignment we left behind, so the spawn takes it over and its delete clears it, then
    /// "Pose One" onwards. Never one a spawn of ours, the player or a tracked actor has; null past the last.
    /// </summary>
    private string? FreeName()
    {
        foreach (var name in assignments.Names.Concat(Enumerable.Range(1, 99).Select(Name)))
            if (!spawns.Any(spawn => string.Equals(spawn.Name, name, StringComparison.OrdinalIgnoreCase)) && !game.NameTaken(name))
                return name;
        return null;
    }

    /// <summary>"Pose One" to "Pose Ninetynine".</summary>
    public static string Name(int number) =>
        "Pose " + (number < 20 ? Ones[number] : Tens[number / 10] + Ones[number % 10].ToLowerInvariant());

    private Spawn? Find(int objectIndex) => spawns.FirstOrDefault(spawn => spawn.Actor.ObjectIndex == objectIndex);

    private void Note(Spawn spawn, string text)
    {
        spawn.Notes.Add(text);
        warn?.Invoke($"Spawn {spawn.Name}: {text}");
    }

    private static string Describe(AssignOutcome outcome) => outcome.Status switch
    {
        AssignStatus.NotLoaded => "Penumbra isn't loaded",
        AssignStatus.Missing => "the collection no longer exists",
        _ => $"error {outcome.Code}",
    };

    private static SpawnView View(Spawn spawn) =>
        new(spawn.Actor, spawn.Name, spawn.Source, spawn.Stage, spawn is { Stage: SpawnStage.Ready, Grounded: true, CopyCompanion: false }, spawn.Collection, [.. spawn.Notes]);
}
