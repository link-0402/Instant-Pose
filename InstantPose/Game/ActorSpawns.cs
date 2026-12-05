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

/// <summary>What fills a companion slot (Brio's <c>Game/Types/CompanionTypes.cs</c>, GPL-3.0): a minion, a mount or an ornament.</summary>
internal enum CompanionKind
{
    None,
    Companion,
    Mount,
    Ornament,
}

/// <summary>A minion, mount or ornament by its row id in its sheet; id 0 is none.</summary>
internal readonly record struct CompanionPick(CompanionKind Kind, ushort Id)
{
    public override string ToString() => Kind switch
    {
        CompanionKind.Companion => $"minion {Id}",
        CompanionKind.Mount => $"mount {Id}",
        CompanionKind.Ornament => $"ornament {Id}",
        _ => "none",
    };
}

/// <summary>The minion, mount and ornament an actor has out now, each by its row id, 0 for none.</summary>
internal readonly record struct CompanionsOut(ushort Companion, ushort Mount, ushort Ornament)
{
    public bool Any => Companion != 0 || Mount != 0 || Ornament != 0;

    public ushort Id(CompanionKind kind) => kind switch
    {
        CompanionKind.Companion => Companion,
        CompanionKind.Mount => Mount,
        CompanionKind.Ornament => Ornament,
        _ => 0,
    };

    /// <summary>The one a destroy takes next, in Brio's order (<c>GetCompanionInfo</c>): ornament, mount, then minion; null when none is out.</summary>
    public CompanionPick? Next =>
        Ornament != 0 ? new CompanionPick(CompanionKind.Ornament, Ornament)
        : Mount != 0 ? new CompanionPick(CompanionKind.Mount, Mount)
        : Companion != 0 ? new CompanionPick(CompanionKind.Companion, Companion)
        : null;

    /// <summary>Each one out, minion first.</summary>
    public IEnumerable<CompanionPick> Picks
    {
        get
        {
            if (Companion != 0)
                yield return new CompanionPick(CompanionKind.Companion, Companion);
            if (Mount != 0)
                yield return new CompanionPick(CompanionKind.Mount, Mount);
            if (Ornament != 0)
                yield return new CompanionPick(CompanionKind.Ornament, Ornament);
        }
    }

    public override string ToString() => Any ? string.Join(", ", Picks) : "none";
}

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

    /// <summary>Your character's name, or null when there is none.</summary>
    string? PlayerName { get; }

    /// <summary>The tracked GPose actor at the index with its draw object, or null.</summary>
    SpawnSource? Source(int objectIndex);

    /// <summary>
    /// The actor from the world at the index a spawn can copy (<see cref="WorldSources"/>), read from the object table now, while the index
    /// still holds <paramref name="address"/> (0: whatever it holds now); or why not.
    /// </summary>
    (WorldActor? Actor, string? Problem) WorldSource(int objectIndex, nint address);

    /// <summary>Whether a spawn named this would share its Penumbra identity: the player's name, or a tracked actor's.</summary>
    bool NameTaken(string name);

    /// <summary>
    /// Spawns a copy of the tracked actor at <paramref name="sourceIndex"/>, or with <paramref name="worldAddress"/> of the actor from the world
    /// there, checked again against that address and <see cref="WorldSource"/>'s rules at the spawn.
    /// </summary>
    (SpawnedActor? Actor, string? Problem) Spawn(int sourceIndex, string name, bool reserveCompanion, bool copyCompanion, bool copyPosition, nint worldAddress = 0);

    /// <summary>Whether the actor's client slot still holds its address.</summary>
    bool Exists(SpawnedActor actor);

    bool ReadyToDraw(SpawnedActor actor);

    void Draw(SpawnedActor actor);

    bool IsDrawn(SpawnedActor actor);

    /// <summary>The actor's draw object address, 0 without one: an identity key only, to tell a redraw's new draw object from the old.</summary>
    nint DrawObjectOf(SpawnedActor actor);

    /// <summary>Draws the actor's companion, mount or ornament once it is ready; true when it is drawn or there is none.</summary>
    bool DrawCompanion(SpawnedActor actor);

    /// <summary>The minion, mount and ornament the actor has out in its companion slot; none when it has no slot or its slot no longer holds it.</summary>
    CompanionsOut CompanionsOf(SpawnedActor actor);

    /// <summary>
    /// Sets up a minion, mount or ornament in the actor's companion slot; id 0 destroys the one of that kind. False, with no call made, when
    /// the actor's slot no longer holds it or it has no companion slot, which the game's setup doesn't check.
    /// </summary>
    bool SetupCompanion(SpawnedActor actor, CompanionKind kind, ushort id);

    /// <summary>Whether the object in the actor's companion slot is ready to draw.</summary>
    bool CompanionReadyToDraw(SpawnedActor actor);

    /// <summary>Whether the object in the actor's companion slot has its draw object already.</summary>
    bool CompanionDrawn(SpawnedActor actor);

    /// <summary>Draws the object in the actor's companion slot.</summary>
    void EnableCompanionDraw(SpawnedActor actor);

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

    /// <summary>A preset's design or profile no longer exists.</summary>
    Missing,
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

    /// <summary>Applies a saved design to the object without locking it; Missing when Glamourer has no such design.</summary>
    LinkOutcome ApplyDesign(int objectIndex, Guid design);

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

    /// <summary>A saved profile by its id, as Customize+'s profile JSON; Missing when Customize+ has no such profile.</summary>
    (LinkOutcome Outcome, string? Profile) ReadProfile(Guid profile);

    /// <summary>Puts a profile on the object as a temporary profile, which Customize+ never saves: its id, to remove it by.</summary>
    (LinkOutcome Outcome, Guid? Temporary) Apply(int objectIndex, string profile);

    LinkOutcome Remove(Guid temporary);

    /// <summary>Removes the temporary profile Customize+ holds for the object's identity, if any.</summary>
    LinkOutcome Clear(int objectIndex);
}

/// <summary>
/// A spawn as the list shows it. Settled: Ready, its draw offset cleared once it is drawn and its companion drawn or given up. Glamourer and
/// CustomizePlus: the source's Glamourer state (a preset's design), and its Customize+ profile (the preset's) as a temporary one, are on the
/// spawn now. Preset: the preset it was spawned from, null for a new actor or clone. CompanionSlot: spawned with one, so a minion, mount or
/// ornament can be set on it; Companions: what it had out at the last frame step or change; CompanionPending: one set up and waiting to draw.
/// World: the actor from the world it copies, as it was at the spawn; null for a copy of a GPose actor. Design and Profile: the Appearance
/// tab's last pick on it (<see cref="ActorSpawns.SetDesign"/>, <see cref="ActorSpawns.SetProfile"/>), by name; null for none. Mcdf: the MCDF
/// file on it now with its temporary collection and folder (<see cref="ActorSpawns.ApplyMcdf"/>); null for none. CollectionLink, DesignLink and
/// ProfileLink: the collection in effect, the design and the profile by id and name, as a scene keeps them (P8.2): the Appearance tab's pick,
/// else the preset's; null when none is known by id (a clone's copied Glamourer state and Customize+ profile have none). Parented: Penumbra
/// ties the spawn to another object's identity, so no plugin call goes to it.
/// </summary>
internal sealed record SpawnView(SpawnedActor Actor, string Name, int SourceIndex, SpawnStage Stage, bool Settled, string? Collection, IReadOnlyList<string> Notes,
    bool Glamourer, bool CustomizePlus, Guid? Preset = null, bool CompanionSlot = false, CompanionsOut Companions = default, CompanionPick? CompanionPending = null,
    WorldActor? World = null, string? Design = null, string? Profile = null, McdfOnSpawn? Mcdf = null, PartnerLink? CollectionLink = null, PartnerLink? DesignLink = null,
    PartnerLink? ProfileLink = null, bool Parented = false);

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
/// user changed it since) and its delete clears it. A preset spawn (Instant Edit's partner presets, <c>PartnerService.Spawn</c>) is a spawn
/// of your GPose character named after the preset, given the preset's collection, Glamourer design and Customize+ profile in place of the
/// source's, through the same steps and the same undo; it is refused, and its actor deleted with no other call, when Penumbra would give it
/// another object's identity. A spawn made with a companion slot can be given a minion, mount or ornament (Brio's
/// <c>CompanionCapability</c> and <c>ActorSpawnService.CreateCompanion</c>, GPL-3.0): what it has out is destroyed first, the new one set
/// up and drawn once the game shows it ready (left out undrawn when it isn't in time, cleaned up when it never shows); every delete path destroys what it has out (id 0)
/// before the rest of the undo. A spawn from the world (<see cref="AddWorld"/>) copies an actor outside the GPose range the same way; its
/// source index is read only at the spawn (its collection, its look), never after. An MCDF file on a spawn (P7.9, <see cref="ApplyMcdf"/>)
/// brings a temporary Penumbra collection and an extraction folder, removed by id and deleted first in every undo. A plugin switched off in
/// Settings (<see cref="PluginSwitches"/>, P8.7a) gets no new call: no collection, copied look, design, profile or MCDF goes on a spawn, each
/// left out with a note or refused with why; a "back to before" pick and every undo above still run. No game access: the offline tests
/// compile this file. Framework thread only.
/// </summary>
internal sealed partial class ActorSpawns(ISpawnGame game, ISpawnCollections collections, ISpawnLooks looks, ISpawnProfiles profiles, SpawnAssignments assignments,
    Action<string>? warn = null, Func<string, bool>? presetNamed = null, ISpawnTemporaryCollections? temporaries = null, McdfFolders? folders = null,
    PluginSwitches? switches = null) : ISpawnLinks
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

    /// <summary>Frames a minion, mount or ornament set up on a spawn is waited for to draw before it is left undrawn, or cleaned up when it never read back (Brio's 1000).</summary>
    public const int CompanionSetupFrames = 1000;

    public const string NotInGPose = "Enter GPose to spawn an actor.";
    public const string DefaultLook = "Penumbra isn't loaded: the actor uses the game's default look.";
    public const string NoGlamourer = "Glamourer isn't loaded, or its version isn't supported: the actor doesn't have the source's Glamourer look.";
    public const string NoCustomizePlus = "Customize+ isn't loaded, or its version isn't supported: the actor doesn't have the source's Customize+ profile.";
    public const string NoDesign = "Glamourer isn't loaded, or its version isn't supported: the actor doesn't have the preset's design.";
    public const string NoProfile = "Customize+ isn't loaded, or its version isn't supported: the actor doesn't have the preset's profile.";
    public const string TreatedAsYou = "Penumbra would treat this actor as you, so it wasn't spawned.";
    public const string AlreadySpawned = "This preset is spawned already.";
    public const string NoFreeName = "Instant Pose has no free actor name left; delete a spawn first.";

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
        // Spawned with a companion slot; what it had out at the last look; one set up that waits to draw, and the steps it waited.
        public bool Reserved;
        public CompanionsOut Out;
        public CompanionPick? Wanted;
        public int CompanionWaited;
        // The preset it was spawned from, as it was at the spawn; null for a new actor or clone.
        public PartnerPreset? Preset;
        // The actor from the world it copies, as it was at the spawn; null for a copy of a GPose actor.
        public WorldActor? World;
        // An assignment of ours stands on the name (made now or taken over), put back at the delete.
        public bool Assigned;
        // The name's own assignment before ours, null for none.
        public Guid? Previous;
        // The collection changed at the spawn, so the draw waits for Penumbra.
        public bool Changed;
        // The collection in effect, by id and name.
        public PartnerLink? Collection;
        // Penumbra ties the spawn to another object's identity (or couldn't say), which Glamourer and Customize+ follow too: no look call.
        public bool Parented;
        // The source's Glamourer state (a preset's design) and Customize+ profile (a preset's, read by its id), read at the spawn and
        // applied once it is drawn.
        public string? Look;
        public PartnerLink? Design;
        public string? Profile;
        // The state was applied, so the delete drops it; the temporary profile on the spawn, removed at the delete.
        public bool Looked;
        // Glamourer was asked for its state (a scene capture), which makes one for a name without: the delete drops it as for Looked.
        public bool StateRead;
        public Guid? Temporary;
        // The Appearance tab's picks (P7.8), by id and name; the Glamourer state and the profile it had before the first pick, for its "back to before".
        public PartnerLink? PickedDesign, PickedProfile;
        public bool DesignKept, ProfileKept;
        public string? DesignBefore, ProfileBefore;
        // The MCDF file on it (P7.9): its temporary collection, removed by id, and its extraction folder.
        public McdfOnSpawn? Mcdf;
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
            return (null, GuardOff(guard));
        if (game.Source(sourceIndex) is not { } source)
            return (null, $"Object {sourceIndex} isn't a loaded GPose actor.");
        if (FreeName() is not { } name)
            return (null, NoFreeName);
        var copyCompanion = reserveCompanion && source.HasCompanion;
        var (made, problem) = game.Spawn(sourceIndex, name, reserveCompanion, copyCompanion, copyPosition);
        if (made is not { } actor)
            return (null, problem ?? "Could not spawn the actor.");
        return (Start(new Spawn(actor, name, sourceIndex, steps) { CopyCompanion = copyCompanion, Reserved = reserveCompanion }, copyLook), null);
    }

    /// <summary>
    /// Copies an actor from the world (another player, a battle NPC or an event NPC: <see cref="WorldSources"/>) into GPose through the same
    /// native spawn as a clone: our free name, at its drawn spot, given its Penumbra collection, without a companion slot. The object at the
    /// index is read again now and must still hold <paramref name="address"/> (0 takes whatever it holds now), and is read once more by the
    /// spawn itself. With <paramref name="copyLook"/> unset it takes the source's Glamourer state and Customize+ profile only from a player
    /// (<see cref="WorldSources.CopiesLook"/>). The source is never changed. The spawn, or null with why not.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) AddWorld(int objectIndex, nint address = 0, bool? copyLook = null)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (game.GuardProblem is { } guard)
            return (null, GuardOff(guard));
        if (Owns(objectIndex))
            return (null, WorldSources.Ours);
        var (found, refused) = game.WorldSource(objectIndex, address);
        if (found is not { } source)
            return (null, refused ?? WorldSources.Empty(objectIndex));
        if (FreeName() is not { } name)
            return (null, NoFreeName);
        var (made, problem) = game.Spawn(objectIndex, name, false, false, true, source.Address);
        if (made is not { } actor)
            return (null, problem ?? "Could not spawn the actor.");
        return (Start(new Spawn(actor, name, objectIndex, steps) { World = source }, copyLook ?? WorldSources.CopiesLook(source.Kind)), null);
    }

    /// <summary>
    /// Keeps a spawn just made at once, so a failure below still finds it to delete, and gives it its collection and reads the look it takes;
    /// a step that throws is a note on the spawn. Its view.
    /// </summary>
    private SpawnView Start(Spawn spawn, bool copyLook)
    {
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
        return View(spawn);
    }

    /// <summary>
    /// Spawns the preset's actor (Instant Edit's <c>PartnerService.Spawn</c>): a copy of your GPose character named after the preset, with the
    /// New actor's options, given the preset's collection; the next frames draw it and give it the preset's Glamourer design and Customize+
    /// profile. Refused before any actor is made for a name that isn't a player's, is yours, is kept for new actors and clones, or is a spawn's
    /// of ours or a tracked actor's, and for a preset spawned already. Made, it is deleted again with no other call when Penumbra would give it
    /// another object's identity (or can't say), since its assignment would land on that object's. The spawn, or null with why not.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) SpawnPreset(PartnerPreset preset, bool reserveCompanion = false, bool copyPosition = false)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (game.GuardProblem is { } guard)
            return (null, GuardOff(guard));
        if (spawns.Any(spawn => spawn.Preset?.Id == preset.Id))
            return (null, AlreadySpawned);
        if (PartnerNames.Problem(preset.Name, [], preset.Id, game.PlayerName) is { } refused)
            return (null, refused);
        // A preset renamed while spawned leaves its old name on its actor.
        var name = preset.Name.Trim();
        if (spawns.Any(spawn => string.Equals(spawn.Name, name, StringComparison.OrdinalIgnoreCase)) || game.NameTaken(name))
            return (null, PartnerNames.Taken);
        var sourceIndex = GPoseIndices.First;
        if (game.Source(sourceIndex) is not { } source)
            return (null, "Your GPose character isn't loaded yet.");
        var copyCompanion = reserveCompanion && source.HasCompanion;
        var (made, problem) = game.Spawn(sourceIndex, name, reserveCompanion, copyCompanion, copyPosition);
        if (made is not { } actor)
            return (null, problem ?? "Could not spawn the actor.");
        if (collections.Available && collections.ParentOf(actor.ObjectIndex) is var parent && parent != actor.ObjectIndex && parent != -1)
        {
            if (reserveCompanion)
            {
                try
                {
                    DestroyCompanions(actor, name);
                }
                catch (Exception e)
                {
                    warn?.Invoke($"Spawn {name}: destroying its companion failed: {e.GetType().Name}: {e.Message}");
                }
            }
            game.Delete(actor);
            return (null, TreatedAsYou);
        }

        return (Start(new Spawn(actor, name, sourceIndex, steps) { CopyCompanion = copyCompanion, Reserved = reserveCompanion, Preset = preset }, true), null);
    }

    /// <summary>The live spawn of the preset, or null.</summary>
    public SpawnView? PresetSpawn(Guid presetId) => spawns.FirstOrDefault(spawn => spawn.Preset?.Id == presetId) is { } spawn ? View(spawn) : null;

    /// <summary>
    /// Gives our spawn at the index a minion, mount or ornament, or with <see cref="CompanionKind.None"/> or id 0 takes away what it has out
    /// (Brio's <c>ActorSpawnService.CreateCompanion</c>): only on a spawn of ours made with a companion slot and settled, as the game's setup
    /// calls aren't guarded otherwise. What it has out is destroyed first, as the slot holds one at a time; then the new one is set up, and the
    /// frame steps draw it once the game shows it ready (<see cref="CompanionSetupFrames"/>, then it is left undrawn, or cleaned up when it never read back). A setup that throws
    /// destroys what it left. The same one already out changes nothing. Why not, or null.
    /// </summary>
    public string? SetCompanion(int objectIndex, CompanionKind kind, ushort id)
    {
        if (!game.InGPose)
            return "Enter GPose to set a companion, mount or ornament.";
        if (Find(objectIndex) is not { } spawn)
            return ActorRules.NotOursCompanion;
        if (!spawn.Reserved)
            return ActorRules.NoCompanionSlot;
        if (spawn is not { Stage: SpawnStage.Ready, Grounded: true, CopyCompanion: false })
            return "Still being drawn.";
        if (!game.Exists(spawn.Actor))
            return $"Object {objectIndex} is no longer there.";
        var wanted = new CompanionPick(id == 0 ? CompanionKind.None : kind, kind == CompanionKind.None ? (ushort)0 : id);
        spawn.Out = game.CompanionsOf(spawn.Actor);
        if (wanted.Kind != CompanionKind.None && spawn.Wanted == null && spawn.Out.Id(wanted.Kind) == wanted.Id)
            return null;
        // A setup still waiting to draw is replaced too.
        spawn.Wanted = null;
        if (DestroyCompanions(spawn.Actor, spawn.Name) is { } stuck)
        {
            spawn.Out = game.CompanionsOf(spawn.Actor);
            return stuck;
        }
        if (wanted.Kind == CompanionKind.None)
        {
            spawn.Out = game.CompanionsOf(spawn.Actor);
            return null;
        }
        string? problem = null;
        try
        {
            if (!game.SetupCompanion(spawn.Actor, wanted.Kind, wanted.Id))
                problem = $"The game couldn't set up {wanted}: the actor has no companion slot.";
        }
        catch (Exception e)
        {
            problem = $"Setting up {wanted} failed: {e.GetType().Name}: {e.Message}";
            warn?.Invoke($"Spawn {spawn.Name}: {problem}");
            DestroyCompanions(spawn.Actor, spawn.Name);
        }
        spawn.Out = game.CompanionsOf(spawn.Actor);
        if (problem != null)
            return problem;
        spawn.Wanted = wanted;
        spawn.CompanionWaited = 0;
        return null;
    }

    /// <summary>
    /// The Appearance tab's collection on our spawn (P7.8): set as the spawn's own is (allowed to create and delete the individual collection,
    /// the name's assignment before ours kept to go back at the delete, recorded in <see cref="SpawnAssignments"/> first); null puts back what
    /// the name had before ours. Only on a drawn spawn that Penumbra gives its own identity. Whether the assignment changed (the caller has
    /// Penumbra redraw it), and why not.
    /// </summary>
    public (bool Changed, string? Problem) SetCollection(int objectIndex, PartnerLink? collection)
    {
        if (Find(objectIndex) is not { } spawn)
            return (false, NotOurs(objectIndex));
        if (LinkRefused(spawn, collections.Available, LinkPlugin.Penumbra, collection != null) is { } refused)
            return (false, refused);
        var parent = collections.ParentOf(objectIndex);
        if (parent != objectIndex && parent != -1)
            return (false, "Penumbra ties this spawn to another object's identity, so its collection isn't changed.");
        if (collection is { } link)
        {
            if (!spawn.Assigned)
                spawn.Previous = collections.Current(objectIndex) is { Individual: true } own ? own.Id : null;
            var outcome = collections.Assign(objectIndex, link.Id, true, true);
            if (outcome.Status != AssignStatus.Applied)
                return (false, $"Penumbra couldn't set the collection \"{link.Name}\" ({Describe(outcome)}).");
            assignments.Own(spawn.Name, link.Id, spawn.Previous);
            spawn.Assigned = true;
            spawn.Collection = link;
            return (true, null);
        }
        if (!spawn.Assigned)
            return (false, "This spawn has no collection assignment of Instant Pose's to take back.");
        var restored = spawn.Previous is { } previous ? collections.Assign(objectIndex, previous, false, false) : collections.Assign(objectIndex, null, false, true);
        if (restored.Status != AssignStatus.Applied)
            return (false, $"Penumbra couldn't take the collection assignment back ({Describe(restored)}).");
        assignments.Forget(spawn.Name);
        spawn.Assigned = false;
        spawn.Collection = Link(collections.Current(objectIndex));
        return (true, null);
    }

    /// <summary>
    /// The Appearance tab's design on our spawn (P7.8), unlocked as a preset's is; the spawn's state is read before the first pick, and null
    /// applies it again (drops the name's state when it had none). The draw offset clear waits for the redraw again, as after the spawn's
    /// own look. The delete drops the state by name as for any look. Why not, or null.
    /// </summary>
    public string? SetDesign(int objectIndex, PartnerLink? design)
    {
        if (Find(objectIndex) is not { } spawn)
            return NotOurs(objectIndex);
        if (LinkRefused(spawn, looks.Available, LinkPlugin.Glamourer, design != null) is { } refused)
            return refused;
        if (!spawn.DesignKept)
        {
            if (design == null)
                return "No design was picked for this spawn, so there is nothing to go back from.";
            var (read, state) = looks.Read(objectIndex);
            if (read.Status == LinkStatus.Locked)
                return "Another plugin locks this spawn's Glamourer state.";
            if (read.Status is not (LinkStatus.Done or LinkStatus.Nothing))
                return $"Glamourer couldn't read the spawn's state ({Describe(read, "Glamourer")}), so the design wasn't applied.";
            spawn.DesignBefore = state;
            spawn.DesignKept = true;
        }
        var drawObject = game.DrawObjectOf(spawn.Actor);
        var outcome = design is { } pick ? looks.ApplyDesign(objectIndex, pick.Id)
            : spawn.DesignBefore is { } before ? looks.Apply(objectIndex, before)
            : looks.Forget(spawn.Name);
        if (outcome.Status is not (LinkStatus.Done or LinkStatus.Nothing))
            return design != null && outcome.Status == LinkStatus.Missing
                ? $"Design \"{design.Name}\" no longer exists."
                : $"Glamourer couldn't {(design != null ? $"apply the design \"{design.Name}\"" : "put the spawn's look back")} ({Describe(outcome, "Glamourer")}).";
        // A body-changing design redraws the spawn, which brings Simple Heels' offset back: cleared again after the redraw, as at the spawn.
        spawn.Redraw = drawObject;
        spawn.Vanished = false;
        spawn.Grounded = false;
        spawn.Frames = 0;
        spawn.Looked = true;
        spawn.PickedDesign = design;
        if (design == null)
            spawn.DesignKept = false;
        return null;
    }

    /// <summary>
    /// A scene's saved Glamourer state on our spawn (P8.3a), applied unlocked as a copied state is and kept as the spawn's look, so the delete
    /// drops it by the name; the draw offset clear waits for its redraw again, as after a design. Only on a drawn spawn Penumbra gives its own
    /// identity. Why not, or null.
    /// </summary>
    public string? ApplyState(int objectIndex, string state)
    {
        if (Find(objectIndex) is not { } spawn)
            return NotOurs(objectIndex);
        if (LinkRefused(spawn, looks.Available, LinkPlugin.Glamourer, true) is { } refused)
            return refused;
        var drawObject = game.DrawObjectOf(spawn.Actor);
        var outcome = looks.Apply(objectIndex, state);
        if (outcome.Status != LinkStatus.Done)
            return $"Glamourer couldn't apply the saved state ({Describe(outcome, "Glamourer")}).";
        spawn.Redraw = drawObject;
        spawn.Vanished = false;
        spawn.Grounded = false;
        spawn.Frames = 0;
        spawn.Looked = true;
        spawn.PickedDesign = null;
        return null;
    }

    /// <summary>
    /// The Appearance tab's profile on our spawn (P7.8), as a temporary one that replaces the spawn's; null puts back the profile it had
    /// before the first pick (takes ours off when it had none). The delete removes the temporary profile by its id. Why not, or null.
    /// </summary>
    public string? SetProfile(int objectIndex, PartnerLink? profile)
    {
        if (Find(objectIndex) is not { } spawn)
            return NotOurs(objectIndex);
        if (LinkRefused(spawn, profiles.Available, LinkPlugin.CustomizePlus, profile != null) is { } refused)
            return refused;
        if (!spawn.ProfileKept && profile == null)
            return "No profile was picked for this spawn, so there is nothing to go back from.";
        var json = spawn.ProfileKept ? spawn.ProfileBefore : spawn.Temporary != null ? spawn.Profile : null;
        if (profile is { } pick)
        {
            var (read, picked) = profiles.ReadProfile(pick.Id);
            if (read.Status != LinkStatus.Done || picked == null)
                return read.Status is LinkStatus.Missing or LinkStatus.Nothing
                    ? $"Profile \"{pick.Name}\" no longer exists."
                    : $"Customize+ couldn't read the profile \"{pick.Name}\" ({Describe(read, "Customize+")}).";
            if (!spawn.ProfileKept)
            {
                spawn.ProfileBefore = json;
                spawn.ProfileKept = true;
            }
            json = picked;
        }
        var old = spawn.Temporary;
        if (json != null)
        {
            var (outcome, temporary) = profiles.Apply(objectIndex, json);
            if (temporary == null)
                return $"Customize+ couldn't apply {(profile != null ? $"the profile \"{profile.Name}\"" : "the spawn's profile again")} ({Describe(outcome, "Customize+")}).";
            spawn.Temporary = temporary;
            spawn.Profile = json;
        }
        else
        {
            spawn.Temporary = null;
            spawn.Profile = null;
        }
        // Customize+ replaced the one before when one was put on; removed by its id all the same.
        if (old is { } before && before != spawn.Temporary &&
            profiles.Remove(before) is { Status: not (LinkStatus.Done or LinkStatus.Nothing or LinkStatus.NotLoaded) } removed)
            warn?.Invoke($"Spawn {spawn.Name}: Customize+ couldn't remove its temporary profile ({Describe(removed, "Customize+")}).");
        spawn.PickedProfile = profile;
        if (profile == null)
            spawn.ProfileKept = false;
        return null;
    }

    private static string NotOurs(int objectIndex) => $"Object {objectIndex} isn't an actor Instant Pose spawned.";

    /// <summary>
    /// Why the Appearance tab's plugin panels can't change the spawn now, or null. A <paramref name="fresh"/> change (a pick, not "back to
    /// before") is refused too while the plugin's switch is off.
    /// </summary>
    private string? LinkRefused(Spawn spawn, bool available, LinkPlugin link, bool fresh)
    {
        var plugin = ActorLinks.Name(link);
        if (!available)
            return $"{plugin} isn't loaded, or its version isn't supported.";
        if (fresh && switches?.Refused(link) is { } off)
            return off;
        if (spawn.Stage != SpawnStage.Ready)
            return "The spawn isn't drawn yet; try again once it is.";
        return spawn.Parented ? $"Penumbra ties this spawn to another object, so a {plugin} change would land on that object." : null;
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
                if (spawn.Wanted != null)
                {
                    // A setup left waiting to draw isn't left behind.
                    spawn.Wanted = null;
                    try
                    {
                        if (game.Exists(spawn.Actor))
                            DestroyCompanions(spawn.Actor, spawn.Name);
                    }
                    catch (Exception destroy)
                    {
                        warn?.Invoke($"Spawn {spawn.Name}: destroying its companion failed: {destroy.GetType().Name}: {destroy.Message}");
                    }
                }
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
        if (spawn.Reserved)
            spawn.Out = game.CompanionsOf(spawn.Actor);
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
            if (spawn.Wanted != null)
                DrawWanted(spawn);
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
    /// The minion, mount or ornament set up on the spawn, drawn once the game shows it out and its object ready to draw (Brio's
    /// <c>CreateCompanion</c>, which starts looking a frame after the setup, as here: the first step only counts); one drawn already (as
    /// <c>DrawCompanion</c> counts it) needs no draw. Not drawn in time, it stays out with a note, as Brio leaves it; only a setup that never
    /// read back is cleaned up, so a failed setup leaves nothing behind.
    /// </summary>
    private void DrawWanted(Spawn spawn)
    {
        var wanted = spawn.Wanted!.Value;
        if (++spawn.CompanionWaited < 2)
            return;
        var readBack = spawn.Out.Id(wanted.Kind) == wanted.Id;
        if (readBack && game.CompanionDrawn(spawn.Actor))
        {
            spawn.Wanted = null;
            return;
        }
        if (readBack && game.CompanionReadyToDraw(spawn.Actor))
        {
            game.EnableCompanionDraw(spawn.Actor);
            spawn.Wanted = null;
            return;
        }
        if (spawn.CompanionWaited <= CompanionSetupFrames)
            return;
        spawn.Wanted = null;
        if (readBack)
        {
            Note(spawn, $"Its {wanted} wasn't ready to draw in time; it stays out undrawn.");
            return;
        }
        Note(spawn, $"The game didn't set up its {wanted}.");
        DestroyCompanions(spawn.Actor, spawn.Name);
        spawn.Out = game.CompanionsOf(spawn.Actor);
    }

    /// <summary>The destroys one call makes at most: one per kind.</summary>
    private const int DestroyRounds = 3;

    /// <summary>
    /// Destroys (id 0) the minion, mount and ornament the actor has out, one at a time as Brio's <c>DestroyCompanion</c> does for the one its
    /// <c>GetCompanionInfo</c> finds (ornament, mount, then minion), reading again after each, since the kinds share one slot object and a
    /// destroy may take more than its own; at most <see cref="DestroyRounds"/> rounds. Only on an actor spawned with a companion slot, and
    /// nothing is called when nothing is out. What failed, reported too, or null.
    /// </summary>
    private string? DestroyCompanions(SpawnedActor actor, string name)
    {
        string? problem = null;
        for (var round = 0; round < DestroyRounds && problem == null && game.CompanionsOf(actor).Next is { } pick; round++)
        {
            try
            {
                if (!game.SetupCompanion(actor, pick.Kind, 0))
                    problem = $"The game couldn't take away its {pick}.";
            }
            catch (Exception e)
            {
                problem = $"Taking away its {pick} failed: {e.GetType().Name}: {e.Message}";
            }
        }
        if (problem == null && game.CompanionsOf(actor) is { Any: true } left)
            problem = $"It still has {left} out after {DestroyRounds} destroys.";
        if (problem != null)
            warn?.Invoke($"Spawn {name}: {problem}");
        return problem;
    }

    /// <summary>
    /// Clears what Glamourer and Customize+ hold for the spawn's name and index (left by an earlier spawn of the name that went by itself, or an
    /// edit in Glamourer), which would show on its first draw, then, with <paramref name="copy"/>, reads the source's state and profile to
    /// apply once it is drawn. Customize+ is asked through the object Penumbra takes the source's identity from (the player for their GPose
    /// copy, which Customize+ answers for only by the player's own index); a source of ours gives the profile copied onto it, which Customize+
    /// doesn't return. A plugin that isn't there, or a source with nothing, leaves nothing to apply. A spawn Penumbra ties to another object
    /// gets no call at all: Glamourer and Customize+ take the same parent, so a clear or an apply on its index would land on that object.
    /// A preset spawn takes the preset's design (applied by its id once drawn) and its profile, read by its id now, in place of the source's.
    /// </summary>
    private void ReadLook(Spawn spawn, bool copy)
    {
        var source = spawn.Source;
        var preset = spawn.Preset;
        if (spawn.Parented)
        {
            if (copy)
                Note(spawn, "Its Glamourer look and Customize+ profile weren't copied: they would land on the object Penumbra ties it to.");
            return;
        }
        // Switched off, a plugin gets no call at all here, not even the clear of what it holds on the name.
        var lookOff = looks.Available && switches?.Allowed(LinkPlugin.Glamourer) == false;
        var profileOff = profiles.Available && switches?.Allowed(LinkPlugin.CustomizePlus) == false;
        if (looks.Available && !lookOff)
        {
            if (looks.Forget(spawn.Name) is { Status: not (LinkStatus.Done or LinkStatus.Nothing) } forgot)
                warn?.Invoke($"Spawn {spawn.Name}: Glamourer couldn't drop the state left on its name ({Describe(forgot, "Glamourer")}).");
            if (preset != null)
                spawn.Design = preset.Design;
            else if (copy)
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
        else if (preset != null)
        {
            if (preset.Design != null)
                Note(spawn, lookOff ? switches!.Refused(LinkPlugin.Glamourer, "the actor doesn't have the preset's design.")! : NoDesign);
        }
        else if (copy)
            Note(spawn, lookOff ? switches!.Refused(LinkPlugin.Glamourer, "the actor doesn't have the source's Glamourer look.")! : NoGlamourer);

        if (profiles.Available && !profileOff)
        {
            if (profiles.Clear(spawn.Actor.ObjectIndex) is { Status: not (LinkStatus.Done or LinkStatus.Nothing) } cleared)
                warn?.Invoke($"Spawn {spawn.Name}: Customize+ couldn't remove the temporary profile left on its name ({Describe(cleared, "Customize+")}).");
            if (preset != null)
            {
                if (preset.Profile is { } link)
                {
                    var (read, json) = profiles.ReadProfile(link.Id);
                    if (read.Status == LinkStatus.Done)
                        spawn.Profile = json;
                    else
                        Note(spawn, read.Status is LinkStatus.Missing or LinkStatus.Nothing
                            ? $"Profile \"{link.Name}\" no longer exists."
                            : $"Customize+ couldn't read the profile \"{link.Name}\" ({Describe(read, "Customize+")}).");
                }
                return;
            }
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
        else if (preset != null)
        {
            if (preset.Profile != null)
                Note(spawn, profileOff ? switches!.Refused(LinkPlugin.CustomizePlus, "the actor doesn't have the preset's profile.")! : NoProfile);
        }
        else if (copy)
            Note(spawn, profileOff ? switches!.Refused(LinkPlugin.CustomizePlus, "the actor doesn't have the source's Customize+ profile.")! : NoCustomizePlus);
    }

    /// <summary>
    /// Applies the state (a preset's design), then the profile, read at the spawn, each recorded the moment it applies so the delete undoes
    /// only that. A design applied drops the same way as a state: Glamourer keeps it as the name's state. A plugin switched off since the read
    /// gets no call: what it would have applied is left out with a note.
    /// </summary>
    private void ApplyLook(Spawn spawn)
    {
        var index = spawn.Actor.ObjectIndex;
        if ((spawn.Look != null || spawn.Design != null) &&
            switches?.Refused(LinkPlugin.Glamourer, $"the {(spawn.Look != null ? "source's look" : "preset's design")} wasn't applied.") is { } lookOff)
            Note(spawn, lookOff);
        else if (spawn.Look is { } state)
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
        else if (spawn.Design is { } design)
        {
            var drawObject = game.DrawObjectOf(spawn.Actor);
            var outcome = looks.ApplyDesign(index, design.Id);
            if (outcome.Status == LinkStatus.Done)
            {
                spawn.Looked = true;
                spawn.Redraw = drawObject;
            }
            else
                Note(spawn, outcome.Status == LinkStatus.Missing
                    ? $"Design \"{design.Name}\" no longer exists."
                    : $"Glamourer couldn't apply the design \"{design.Name}\" ({Describe(outcome, "Glamourer")}).");
        }
        if (spawn.Profile is { } profile)
        {
            if (switches?.Refused(LinkPlugin.CustomizePlus, $"the {(spawn.Preset != null ? "preset's" : "source's")} profile wasn't applied.") is { } profileOff)
            {
                Note(spawn, profileOff);
                return;
            }
            var (outcome, temporary) = profiles.Apply(index, profile);
            spawn.Temporary = temporary;
            if (temporary == null)
                Note(spawn, $"Customize+ couldn't apply the {(spawn.Preset != null ? "preset's" : "source's")} profile ({Describe(outcome, "Customize+")}).");
        }
    }

    /// <summary>
    /// Gives the spawn its source's collection, as Instant Edit's partner presets do: not when Penumbra ties the spawn to another object
    /// (the assignment would land on that object's identity). An assignment on the name that we left behind, still the collection we set,
    /// is taken over with what was there before it; one the user changed since is theirs again and only forgotten. The assignment is made
    /// unless the spawn has the source's collection already, and recorded as ours before anything else can go wrong. A preset spawn gets the
    /// preset's collection in place of the source's; a preset with none makes no assignment, and puts one of ours left on its name back at once.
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
        // Switched off: the parent read above still keeps Glamourer and Customize+ off another object's identity, but nothing is assigned.
        if (switches?.Refused(LinkPlugin.Penumbra, "the actor keeps its own collection.") is { } off)
        {
            Note(spawn, off);
            spawn.Collection = Link(collections.Current(index));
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
        (Guid Id, string Name) target;
        if (spawn.Preset is { } preset)
        {
            if (preset.Collection is not { } link)
            {
                if (spawn.Assigned)
                    PutBackNow(spawn);
                spawn.Collection = Link(spawn.Assigned ? current : collections.Current(index));
                return;
            }
            target = (link.Id, link.Name);
        }
        else if (collections.Current(spawn.Source) is { } source)
            target = (source.Id, source.Name);
        else
        {
            Note(spawn, "Penumbra couldn't read the source's collection; the actor keeps its own.");
            spawn.Collection = Link(current);
            return;
        }
        if (current?.Id == target.Id)
        {
            spawn.Collection = new PartnerLink(target.Id, target.Name);
            return;
        }
        var outcome = collections.Assign(index, target.Id, true, true);
        if (outcome.Status != AssignStatus.Applied)
        {
            Note(spawn, $"Penumbra couldn't set the collection \"{target.Name}\" ({Describe(outcome)}); the actor keeps its own.");
            spawn.Collection = Link(current);
            return;
        }
        assignments.Own(spawn.Name, target.Id, previous);
        spawn.Assigned = true;
        spawn.Changed = true;
        spawn.Collection = new PartnerLink(target.Id, target.Name);
    }

    /// <summary>
    /// A preset with no collection whose name still has one of ours (taken over above): what the name had before it goes back now, so the
    /// actor isn't drawn with a collection the preset doesn't name. Refused, it stays ours, put back at the delete.
    /// </summary>
    private void PutBackNow(Spawn spawn)
    {
        var index = spawn.Actor.ObjectIndex;
        var restored = spawn.Previous is { } previous ? collections.Assign(index, previous, false, false) : collections.Assign(index, null, false, true);
        if (restored.Status != AssignStatus.Applied)
        {
            Note(spawn, $"Penumbra couldn't take back the collection an earlier spawn of this name left behind ({Describe(restored)}).");
            return;
        }
        assignments.Forget(spawn.Name);
        spawn.Assigned = false;
        spawn.Changed = true;
    }

    /// <summary>
    /// Stops keeping the spawn first, then undoes what it changed in reverse (its minion, mount and ornament destroyed, its temporary profile,
    /// its Glamourer state, its collection assignment) and deletes it, each step reported when it fails; the guard hears of it last. The assignment is put back only while Penumbra still gives the spawn its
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
        // Set up last (a copied one or one set since), so destroyed first.
        if (spawn.Reserved)
        {
            try
            {
                DestroyCompanions(spawn.Actor, spawn.Name);
            }
            catch (Exception e)
            {
                warn?.Invoke($"Spawn {spawn.Name}: destroying its companion failed: {e.GetType().Name}: {e.Message}");
            }
        }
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
        // Only now: the guard keeps skipping HeightScaleUpdate past GPose's end while a dismount and the delete run.
        Live();
    }

    /// <summary>
    /// Removes the MCDF file's temporary collection by its id with its folder (the last thing put on), then the spawn's temporary profile by its
    /// id, then drops Glamourer's state of its name: no call names an object index, so they are safe for a spawn already gone too. A failure is
    /// reported; the next spawn of the name clears what is left.
    /// </summary>
    private void UndoLook(Spawn spawn)
    {
        try
        {
            DropMcdf(spawn);
        }
        catch (Exception e)
        {
            warn?.Invoke($"Spawn {spawn.Name}: the MCDF removal failed: {e.GetType().Name}: {e.Message}");
        }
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
        if (spawn.Looked || spawn.StateRead)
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
    /// spawn of the name to take over and clear. A minion, mount or ornament it had out gets no destroy call either (the setup takes the
    /// owner, which is gone); the warning names it.
    /// </summary>
    private void Lose(Spawn spawn, string why)
    {
        Remove(spawn);
        Live();
        UndoLook(spawn);
        var went =$"Spawn {spawn.Name} at object {spawn.Actor.ObjectIndex} went by itself ({why})";
        if (spawn.Assigned)
            went += "; Penumbra keeps its collection assignment until the next spawn of the name";
        if (spawn.Out.Any)
            went += $"; it had {spawn.Out} out, which went with it or is left to whatever removed it";
        warn?.Invoke(went + ".");
    }

    private void Remove(Spawn spawn) => spawns.Remove(spawn);

    /// <summary>Tells the guard whether a spawn of ours lives; after a delete has run, never before it.</summary>
    private void Live() => game.SpawnsLive(spawns.Count > 0);

    /// <summary>
    /// The name for a new spawn: first a "Pose" name whose assignment we left behind, so the spawn takes it over and its delete clears it,
    /// then any other name left behind that no preset has (its preset deleted, so no preset spawn would ever clear it), then "Pose One"
    /// onwards. A preset's name left behind waits for that preset's next spawn. Never one a spawn of ours, the player or a tracked actor has;
    /// null past the last.
    /// </summary>
    private string? FreeName()
    {
        var leftOver = assignments.Names.Where(PartnerNames.IsPoseName)
            .Concat(assignments.Names.Where(name => !PartnerNames.IsPoseName(name) && presetNamed?.Invoke(name) != true));
        foreach (var name in leftOver.Concat(Enumerable.Range(1, 99).Select(Name)))
            if (!spawns.Any(spawn => string.Equals(spawn.Name, name, StringComparison.OrdinalIgnoreCase)) && !game.NameTaken(name))
                return name;
        return null;
    }

    /// <summary>"Pose One" to "Pose Ninetynine".</summary>
    public static string Name(int number) =>
        "Pose " + (number < 20 ? Ones[number] : Tens[number / 10] + Ones[number % 10].ToLowerInvariant());

    private Spawn? Find(int objectIndex) => spawns.FirstOrDefault(spawn => spawn.Actor.ObjectIndex == objectIndex);

    /// <summary>Notes that Glamourer was asked for the spawn's state (a scene capture made one if it had none), so its delete drops that state.</summary>
    public void GlamourerStateRead(int objectIndex)
    {
        if (Find(objectIndex) is { } spawn)
            spawn.StateRead = true;
    }

    /// <summary>
    /// p7-map decision 2's fallback, for every set that redraws our spawn (<see cref="ActorAppearances.Set"/>: a <c>.chara</c> file, an NPC,
    /// a race or face change): the Glamourer state we put on it (the source's copied look or a design, applied without Once, which Glamourer
    /// records as fixed and puts back over the game's own look at every redraw: vault <c>Plugin IPC.md</c>) is dropped by its name, so the redraw draws <c>DrawData</c> and Glamourer starts
    /// a new state from it. Only on our spawn at the index and address with a look applied by us (never one Penumbra ties to another object,
    /// whose state is that object's). The delete still drops the name's state, the new one. Why it couldn't be dropped, or null.
    /// </summary>
    public string? DropLook(int objectIndex, nint address)
    {
        if (LookedSpawn(objectIndex, address) is not { } spawn)
            return null;
        var outcome = looks.Forget(spawn.Name);
        if (outcome.Status is not (LinkStatus.Done or LinkStatus.Nothing or LinkStatus.NotLoaded))
            return $"Glamourer couldn't drop the look copied onto it ({Describe(outcome, "Glamourer")}): a later redraw may put that look back.";
        spawn.Looked = false;
        // Glamourer makes a new state for the name at the redraw.
        spawn.StateRead = true;
        return null;
    }

    /// <summary>
    /// Whether <see cref="DropLook"/> has a state to drop on the actor: <see cref="ActorAppearances.Set"/> redraws such a spawn for any change,
    /// in place too, since Glamourer puts that state back over an in-place change (the recheck of ba99eae, check 3).
    /// </summary>
    public bool CarriesLook(int objectIndex, nint address) => LookedSpawn(objectIndex, address) != null;

    // Our spawn at the index and address with a look applied by us, not one Penumbra ties to another object.
    private Spawn? LookedSpawn(int objectIndex, nint address) =>
        Find(objectIndex) is { Parented: false, Looked: true } spawn && spawn.Actor.Address == address ? spawn : null;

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
        LinkStatus.Missing => "it no longer exists",
        _ => $"error {outcome.Code}",
    };

    private static string GuardOff(string guard) =>
        $"Spawning is off: the HeightScaleUpdate guard hook isn't installed ({guard}), and a spawn in water could crash the game.";

    private static PartnerLink? Link(CollectionInfo? info) => info is { } now ? new PartnerLink(now.Id, now.Name) : null;

    // The design and profile a scene keeps (P8.2): the Appearance tab's pick, else the preset's while its design or temporary profile stands.
    private static SpawnView View(Spawn spawn) =>
        new(spawn.Actor, spawn.Name, spawn.Source, spawn.Stage, spawn is { Stage: SpawnStage.Ready, Grounded: true, CopyCompanion: false }, spawn.Collection?.Name, [.. spawn.Notes],
            spawn.Looked, spawn.Temporary != null, spawn.Preset?.Id, spawn.Reserved, spawn.Out, spawn.Wanted, spawn.World, spawn.PickedDesign?.Name, spawn.PickedProfile?.Name,
            spawn.Mcdf, spawn.Collection, spawn.PickedDesign ?? spawn.Design, spawn.PickedProfile ?? (spawn.Temporary != null ? spawn.Preset?.Profile : null), spawn.Parented);
}
