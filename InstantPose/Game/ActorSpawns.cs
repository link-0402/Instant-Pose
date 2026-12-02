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

    /// <summary>The actor's draw object address, 0 without one: an identity key only, to tell a redraw's new draw object from the old.</summary>
    nint DrawObjectOf(SpawnedActor actor);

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

internal enum LinkStatus
{
    Done,
    NotLoaded,

    /// <summary>Nothing there: no state or profile to read, none to remove.</summary>
    Nothing,

    /// <summary>Glamourer: the state is locked under another plugin's key.</summary>
    Locked,
    Failed,
}

/// <summary>What Glamourer or Customize+ answered, with its error code when it failed.</summary>
internal readonly record struct LinkOutcome(LinkStatus Status, int Code = 0);

/// <summary>Glamourer's state calls (<c>GlamourerStates</c>). Nothing throws. Framework thread only.</summary>
internal interface ISpawnLooks
{
    /// <summary>Whether Glamourer is loaded with an IPC version this reads.</summary>
    bool Available { get; }

    /// <summary>The object's Glamourer state, in Glamourer's own base64.</summary>
    (LinkOutcome Outcome, string? State) Read(int objectIndex);

    /// <summary>Applies a state to the object without locking it, so Glamourer's Actors tab can still edit it.</summary>
    LinkOutcome Apply(int objectIndex, string state);

    /// <summary>Drops Glamourer's state for a player name, so the next actor of the name starts from its game look.</summary>
    LinkOutcome Forget(string name);
}

/// <summary>Customize+'s profile calls (<c>CustomizePlusProfiles</c>). Nothing throws. Framework thread only.</summary>
internal interface ISpawnProfiles
{
    /// <summary>Whether Customize+ is loaded with an IPC version this reads.</summary>
    bool Available { get; }

    /// <summary>The profile active on the object, as Customize+'s profile JSON. Customize+ never returns a temporary profile.</summary>
    (LinkOutcome Outcome, string? Profile) Read(int objectIndex);

    /// <summary>Puts a profile on the object as a temporary profile, which Customize+ never saves: its id, to remove it by.</summary>
    (LinkOutcome Outcome, Guid? Temporary) Apply(int objectIndex, string profile);

    LinkOutcome Remove(Guid temporary);

    /// <summary>Removes the temporary profile Customize+ holds for the object's identity, if any.</summary>
    LinkOutcome Clear(int objectIndex);
}

/// <summary>
/// A spawn as the list shows it. Settled: Ready, its draw offset cleared once it is drawn and its companion drawn or given up. Glamourer and
/// CustomizePlus: the source's Glamourer state, and its Customize+ profile as a temporary one, are on the spawn now.
/// </summary>
internal sealed record SpawnView(SpawnedActor Actor, string Name, int SourceIndex, SpawnStage Stage, bool Settled, string? Collection, IReadOnlyList<string> Notes,
    bool Glamourer, bool CustomizePlus);

/// <summary>
/// The actors Instant Pose spawned and their frame steps, after Instant Edit's <c>PartnerService</c>: a clone of any tracked GPose actor,
/// given its source's Penumbra collection, drawn two frames later (Penumbra builds a collection's file list in its next update), then,
/// once drawn, given the source's Glamourer state and Customize+ profile (read at the spawn, as <c>ApplyLinks</c> applies a partner's
/// links), and its Simple Heels draw offset cleared once it is drawn again (a body-changing state makes Glamourer redraw it). Only actors in
/// this set are ever deleted; a delete undoes what the spawn changed in reverse (the temporary profile, the Glamourer state, the collection
/// assignment), then deletes the actor. One gone by itself (its slot holds something else, or the tracker dropped it) is forgotten without
/// a call on its index, as that may hold another tool's actor now; only its temporary profile (by id) and Glamourer state (by name) go.
/// Glamourer and Customize+ key what they hold by the player name, which outlives the actor, so every spawn first clears what they hold for
/// its name, unless Penumbra ties it to another object, whose identity they would then use. The assignments made are kept in <see cref="SpawnAssignments"/>
/// until they are undone, so one left behind is known as ours: the next spawn takes its name first, takes the assignment over (unless the
/// user changed it since) and its delete clears it. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class ActorSpawns(ISpawnGame game, ISpawnCollections collections, ISpawnLooks looks, ISpawnProfiles profiles, SpawnAssignments assignments,
    Action<string>? warn = null)
{
    /// <summary>
    /// Frames a spawn whose collection was assigned waits before its draw (Instant Edit's <c>PartnerService.CollectionFrames</c>): drawn
    /// before Penumbra's next update, it loads the game's own files and keeps them until a redraw.
    /// </summary>
    public const int CollectionFrames = 2;

    /// <summary>Frames a spawn waits for the game to be ready to draw it, or for its draw object, before going on anyway.</summary>
    public const int DrawFrames = 60;

    /// <summary>
    /// Frames the heels clear waits for Glamourer's redraw after a state is applied, while the old draw object stays: most states change
    /// nothing that needs one, and Penumbra starts a redraw within a frame or two of the request.
    /// </summary>
    public const int RedrawFrames = 10;

    /// <summary>Frames a spawn's companion, mount or ornament is waited for before it is left undrawn.</summary>
    public const int CompanionFrames = 60;

    public const string NotInGPose = "Enter GPose to spawn an actor.";
    public const string DefaultLook = "Penumbra isn't loaded: the actor uses the game's default look.";
    public const string NoGlamourer = "Glamourer isn't loaded, or its version isn't supported: the actor doesn't have the source's Glamourer look.";
    public const string NoCustomizePlus = "Customize+ isn't loaded, or its version isn't supported: the actor doesn't have the source's Customize+ profile.";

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
        // Penumbra ties the spawn to another object's identity (or couldn't say), which Glamourer and Customize+ follow too: no look call.
        public bool Parented;
        // The source's Glamourer state and Customize+ profile, read at the spawn and applied once it is drawn.
        public string? Look;
        public string? Profile;
        // The state was applied, so the delete drops it; the temporary profile on the spawn, removed at the delete.
        public bool Looked;
        public Guid? Temporary;
        // The draw object the state was applied on, whose redraw the heels clear waits for, and whether it went since.
        public nint? Redraw;
        public bool Vanished;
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
    /// collection; the next frames draw it and, with <paramref name="copyLook"/>, give it the source's Glamourer state and Customize+ profile.
    /// The spawn, or null with why not.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) Clone(int sourceIndex, bool reserveCompanion, bool copyPosition, bool copyLook = true)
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
        try
        {
            ReadLook(spawn, copyLook);
        }
        catch (Exception e)
        {
            Note(spawn, $"The look step failed: {e.GetType().Name}: {e.Message}");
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
    /// The tracker stopped tracking the actor at the index (<c>ActorTracker.ActorRemoved</c>): ours there is forgotten without a call on the
    /// index (<see cref="Lose"/>), unless it was spawned since the last step, which the tracker never saw (the removal is of the actor the slot held before).
    /// </summary>
    public void ActorGone(int objectIndex)
    {
        if (Find(objectIndex) is { } spawn && spawn.Born < steps)
            Lose(spawn, "the tracker dropped it");
    }

    /// <summary>
    /// Each frame, after the tracker's tick. Out of GPose, deletes every spawn left (Instant Edit's sweep: the GPose-end delete may not have
    /// run). In GPose, forgets spawns gone by themselves and moves each on a step; the Simple Heels clear comes first, so it lands at the
    /// earliest the step after the spawn is Ready and its look applied. A step that throws marks the spawn Ready with a note and isn't
    /// tried again.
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
                // A body-changing Glamourer state redraws the spawn, which may start a frame or two after the apply: the clear waits for a new
                // draw object (another address, or one back after none, as the allocator may hand the same address out again), or for
                // RedrawFrames with the old one still there, as a state that needs no redraw leaves it.
                spawn.Frames++;
                var drawObject = game.DrawObjectOf(spawn.Actor);
                if (drawObject == 0 && spawn.Redraw != null)
                    spawn.Vanished = true;
                var drawn = drawObject != 0 &&
                            (spawn.Redraw is not { } old || drawObject != old || spawn.Vanished || spawn.Frames > RedrawFrames);
                if (drawn || spawn.Frames > DrawFrames)
                {
                    if (!drawn)
                        Note(spawn, "It had no draw object in time to clear its draw offset.");
                    spawn.Grounded = true;
                    spawn.Frames = 0;
                    game.ClearDrawOffset(spawn.Actor);
                }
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
                // Glamourer can't find an actor without its draw object, so the look waits for it (Instant Edit's ApplyLinks).
                ApplyLook(spawn);
            }
        }
    }

    /// <summary>
    /// Clears what Glamourer and Customize+ hold for the spawn's name and index (left by an earlier spawn of the name that went by itself, or an
    /// edit in Glamourer), which would show on its first draw, then, with <paramref name="copy"/>, reads the source's state and profile to
    /// apply once it is drawn. Customize+ is asked through the object Penumbra takes the source's identity from (the player for their GPose
    /// copy, which Customize+ answers for only by the player's own index); a source of ours gives the profile copied onto it, which Customize+
    /// doesn't return. A plugin that isn't there, or a source with nothing, leaves nothing to apply. A spawn Penumbra ties to another object
    /// gets no call at all: Glamourer and Customize+ take the same parent, so a clear or an apply on its index would land on that object.
    /// </summary>
    private void ReadLook(Spawn spawn, bool copy)
    {
        var source = spawn.Source;
        if (spawn.Parented)
        {
            if (copy)
                Note(spawn, "Its Glamourer look and Customize+ profile weren't copied: they would land on the object Penumbra ties it to.");
            return;
        }
        if (looks.Available)
        {
            if (looks.Forget(spawn.Name) is { Status: not (LinkStatus.Done or LinkStatus.Nothing) } forgot)
                warn?.Invoke($"Spawn {spawn.Name}: Glamourer couldn't drop the state left on its name ({Describe(forgot, "Glamourer")}).");
            if (copy)
            {
                var (outcome, state) = looks.Read(source);
                if (outcome.Status == LinkStatus.Done)
                    spawn.Look = state;
                else if (outcome.Status == LinkStatus.Locked)
                    Note(spawn, "Another plugin locks the source's Glamourer state, so it wasn't copied.");
                else if (outcome.Status != LinkStatus.Nothing)
                    Note(spawn, $"Glamourer couldn't read the source's look ({Describe(outcome, "Glamourer")}).");
            }
        }
        else if (copy)
            Note(spawn, NoGlamourer);

        if (profiles.Available)
        {
            if (profiles.Clear(spawn.Actor.ObjectIndex) is { Status: not (LinkStatus.Done or LinkStatus.Nothing) } cleared)
                warn?.Invoke($"Spawn {spawn.Name}: Customize+ couldn't remove the temporary profile left on its name ({Describe(cleared, "Customize+")}).");
            if (!copy)
                return;
            if (Find(source) is { Temporary: not null, Profile: { } ours })
            {
                spawn.Profile = ours;
                return;
            }
            // Without Penumbra's answer the player's GPose copy is still asked through the player (object 0).
            var parent = collections.Available ? collections.ParentOf(source) : -1;
            var (outcome, profile) = profiles.Read(parent >= 0 ? parent : source == GPoseIndices.First ? 0 : source);
            if (outcome.Status == LinkStatus.Done)
                spawn.Profile = profile;
            else if (outcome.Status != LinkStatus.Nothing)
                Note(spawn, $"Customize+ couldn't read the source's profile ({Describe(outcome, "Customize+")}).");
        }
        else if (copy)
            Note(spawn, NoCustomizePlus);
    }

    /// <summary>Applies the state, then the profile, read at the spawn, each recorded the moment it applies so the delete undoes only that.</summary>
    private void ApplyLook(Spawn spawn)
    {
        var index = spawn.Actor.ObjectIndex;
        if (spawn.Look is { } state)
        {
            var drawObject = game.DrawObjectOf(spawn.Actor);
            var outcome = looks.Apply(index, state);
            if (outcome.Status == LinkStatus.Done)
            {
                spawn.Looked = true;
                spawn.Redraw = drawObject;
            }
            else
                Note(spawn, $"Glamourer couldn't apply the source's look ({Describe(outcome, "Glamourer")}).");
        }
        if (spawn.Profile is { } profile)
        {
            var (outcome, temporary) = profiles.Apply(index, profile);
            spawn.Temporary = temporary;
            if (temporary == null)
                Note(spawn, $"Customize+ couldn't apply the source's profile ({Describe(outcome, "Customize+")}).");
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
            spawn.Parented = true;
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
    /// Stops keeping the spawn first, then undoes what it changed in reverse (its temporary profile, its Glamourer state, its collection
    /// assignment) and deletes it, each step reported when it fails. The assignment is put back only while Penumbra still gives the spawn its
    /// own identity; otherwise, or when Penumbra refuses, it stays recorded as ours for the next spawn of the name to take over.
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
        UndoLook(spawn);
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
    /// Removes the spawn's temporary profile by its id, then drops Glamourer's state of its name: neither call names an object index, so
    /// they are safe for a spawn already gone too. A failure is reported; the next spawn of the name clears what is left.
    /// </summary>
    private void UndoLook(Spawn spawn)
    {
        if (spawn.Temporary is { } temporary)
        {
            try
            {
                // Customize+ never saves a temporary profile and Glamourer keeps states in memory only: without them nothing is left.
                if (profiles.Remove(temporary) is { Status: not (LinkStatus.Done or LinkStatus.Nothing or LinkStatus.NotLoaded) } removed)
                    warn?.Invoke($"Spawn {spawn.Name}: Customize+ couldn't remove its temporary profile ({Describe(removed, "Customize+")}); the next spawn of the name removes it.");
            }
            catch (Exception e)
            {
                warn?.Invoke($"Spawn {spawn.Name}: the profile removal failed: {e.GetType().Name}: {e.Message}");
            }
        }
        if (spawn.Looked)
        {
            try
            {
                if (looks.Forget(spawn.Name) is { Status: not (LinkStatus.Done or LinkStatus.Nothing or LinkStatus.NotLoaded) } forgot)
                    warn?.Invoke($"Spawn {spawn.Name}: Glamourer couldn't drop its state ({Describe(forgot, "Glamourer")}); the next spawn of the name drops it.");
            }
            catch (Exception e)
            {
                warn?.Invoke($"Spawn {spawn.Name}: the Glamourer state drop failed: {e.GetType().Name}: {e.Message}");
            }
        }
    }

    /// <summary>
    /// A spawn gone by itself: forgotten, with no Penumbra or game call, as its index may hold another actor now. Its temporary profile and
    /// Glamourer state go (by id and by name). Its collection assignment, made by name, stays in Penumbra and recorded as ours, for the next
    /// spawn of the name to take over and clear.
    /// </summary>
    private void Lose(Spawn spawn, string why)
    {
        Remove(spawn);
        UndoLook(spawn);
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

    private static string Describe(LinkOutcome outcome, string plugin) => outcome.Status switch
    {
        LinkStatus.NotLoaded => $"{plugin} isn't loaded",
        LinkStatus.Locked => "locked by another plugin",
        _ => $"error {outcome.Code}",
    };

    private static SpawnView View(Spawn spawn) =>
        new(spawn.Actor, spawn.Name, spawn.Source, spawn.Stage, spawn is { Stage: SpawnStage.Ready, Grounded: true, CopyCompanion: false }, spawn.Collection, [.. spawn.Notes],
            spawn.Looked, spawn.Temporary != null);
}
