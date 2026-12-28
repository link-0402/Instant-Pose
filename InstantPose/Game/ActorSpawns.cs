namespace InstantPose.Game;

/// <summary>An actor Instant Pose spawned: its client slot, object index and address. The address is an identity key only, never followed.</summary>
internal readonly record struct SpawnedActor(uint Slot, ushort ObjectIndex, nint Address);

/// <summary>A tracked GPose actor a spawn copies: its name.</summary>
internal sealed record SpawnSource(string Name);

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
    (SpawnedActor? Actor, string? Problem) Spawn(int sourceIndex, string name, bool copyPosition, nint worldAddress = 0);

    /// <summary>Whether the actor's client slot still holds its address.</summary>
    bool Exists(SpawnedActor actor);

    bool ReadyToDraw(SpawnedActor actor);

    void Draw(SpawnedActor actor);

    bool IsDrawn(SpawnedActor actor);

    /// <summary>The actor's draw object address, 0 without one: an identity key only, to tell a redraw's new draw object from the old.</summary>
    nint DrawObjectOf(SpawnedActor actor);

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

    /// <summary>
    /// Sets the object Penumbra takes this one's identity from (<see cref="ParentOf"/>), as for GPose's own copies: Penumbra and Glamourer then
    /// treat it as a copy of <paramref name="parentIndex"/>.
    /// </summary>
    AssignOutcome SetParent(int objectIndex, int parentIndex);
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
/// A spawn as the list shows it. Settled: Ready, its draw offset cleared once it is drawn. Glamourer and CustomizePlus: the source's Glamourer
/// state (a preset's design), and its Customize+ profile (the preset's) as a temporary one, are on the spawn now. Preset: the preset it was
/// spawned from, null for a new actor or clone. World: the actor from the world it copies, as it was at the spawn; null for a copy of a GPose actor. Design and Profile: the Appearance
/// tab's last pick on it (<see cref="ActorSpawns.SetDesign"/>, <see cref="ActorSpawns.SetProfile"/>), by name; null for none. Mcdf: the MCDF
/// file on it now with its temporary collection and folder (<see cref="ActorSpawns.ApplyMcdf"/>); null for none. CollectionLink, DesignLink and
/// ProfileLink: the collection in effect, the design and the profile by id and name, as a scene keeps them (P8.2): the Appearance window's pick,
/// else the preset's; null when none is known by id (a clone's copied Glamourer state and Customize+ profile have none). Parented: Penumbra
/// ties the spawn to another object's identity, so no plugin call goes to it.
/// </summary>
internal sealed record SpawnView(SpawnedActor Actor, string Name, int SourceIndex, SpawnStage Stage, bool Settled, string? Collection, IReadOnlyList<string> Notes,
    bool Glamourer, bool CustomizePlus, Guid? Preset = null, WorldActor? World = null, string? Design = null, string? Profile = null, McdfOnSpawn? Mcdf = null, PartnerLink? CollectionLink = null, PartnerLink? DesignLink = null,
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
/// another object's identity. No spawn has a companion slot: a minion, mount or ornament spawns as its own actor from the NPC library
/// (<c>CharaFileActions.SpawnNpc</c>). A spawn from the world (<see cref="AddWorld"/>) copies an actor outside the GPose range the same way; its
/// source index is read only at the spawn (its collection, its look), never after, but for a GPose Together stand-in that follows its source
/// (<see cref="Follow"/>, <see cref="Unfollow"/>): Penumbra's parent link to it is cut and made again as the stand-ins find it. An MCDF file on a spawn (P7.9, <see cref="ApplyMcdf"/>)
/// brings a temporary Penumbra collection and an extraction folder, removed by id and deleted first in every undo. A plugin switched off in
/// Settings (<see cref="PluginSwitches"/>, P8.7a) gets no new call: no collection, copied look, design, profile or MCDF goes on a spawn, each
/// left out with a note or refused with why; a "back to before" pick and every undo above still run. No game access: the offline tests
/// compile this file. Framework thread only.
/// </summary>
internal sealed partial class ActorSpawns(ISpawnGame game, ISpawnCollections collections, ISpawnLooks looks, ISpawnProfiles profiles, SpawnAssignments assignments,
    Action<string>? warn = null, Func<string, bool>? presetNamed = null, ISpawnTemporaryCollections? temporaries = null, McdfFolders? folders = null,
    PluginSwitches? switches = null, Func<int>? yourCopy = null, Func<CustomizePalette, byte, byte, byte, uint?>? drawnColour = null) : ISpawnLinks
{
    // Your GPose copy's object index (YourCopy); 201 without one given.
    private readonly Func<int> yourIndex = yourCopy ?? (() => GPoseIndices.First);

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

    public const string NotInGPose = "Enter GPose to spawn an actor.";
    public const string DefaultLook = "Penumbra isn't loaded: the actor uses the game's default look.";
    public const string NoGlamourer = "Glamourer isn't loaded or its version isn't supported, so the Glamourer look wasn't copied.";
    public const string NoCustomizePlus = "Customize+ isn't loaded or its version isn't supported, so the Customize+ profile wasn't copied.";
    public const string NoDesign = "Glamourer isn't loaded or its version isn't supported, so the preset's design wasn't applied.";
    public const string NoProfile = "Customize+ isn't loaded or its version isn't supported, so the preset's profile wasn't applied.";
    public const string TreatedAsYou = "Penumbra would treat this actor as you, so it wasn't spawned.";
    public const string AlreadySpawned = "This preset is spawned already.";
    public const string NoFreeName = "No free actor names left. Delete a spawned actor first.";

    /// <summary>
    /// What the spawns' look edits go back to. A whole look put on a spawn (a design, a saved state, an MCDF's) has its own from the next edit on,
    /// and the look from before a design comes back with the one it had.
    /// </summary>
    public AppearanceBaseline? Baselines { get; set; }

    /// <summary>Told the index of a spawn whose Glamourer state <see cref="DropLook"/> dropped: the toggles the plugins route sent went with it.</summary>
    public Action<int>? LookDropped { get; set; }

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
        // A stand-in that follows its source (FollowAtSpawn): the clone's own parent before the first link, put back at each unlink, and the
        // index it follows now, null while unlinked. Both null for any other spawn. Parented stays set while unlinked too.
        public int? ParentBefore;
        public int? Followed;
        // A link Penumbra refused was warned of; again only after one takes.
        public bool LinkWarned;
        // The source's Glamourer state (a preset's design) and Customize+ profile (a preset's, read by its id), read at the spawn and
        // applied once it is drawn.
        public string? Look;
        public PartnerLink? Design;
        public string? Profile;
        // The state was applied, so the delete drops it; the temporary profile on the spawn, removed at the delete.
        public bool Looked;
        // Glamourer was asked for its state (a scene capture), which makes one for a name without: the delete drops it as for Looked.
        public bool StateRead;
        // Once a look edit dropped that state: the user's own colours of it still on the spawn, and all it had, for the revert. Both mean
        // nothing while Looked, when the whole state is on.
        public LookColours? Colours, FirstColours;
        public Guid? Temporary;
        // The Appearance window's picks (P7.8), by id and name; the Glamourer state and the profile it had before the first pick, for its "back to before".
        public PartnerLink? PickedDesign, PickedProfile;
        public bool DesignKept, ProfileKept;
        public string? DesignBefore, ProfileBefore;
        // What the look edits on DesignBefore go back to, and the colours that go with it.
        public LookBaseline? BaselineBefore;
        public LookColours? FirstColoursBefore;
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
    /// Our spawn at the index as an identity, compared by reference: the same object from its spawn to its delete, another for a new spawn in
    /// the same slot at the same address (GPose Together's stand-ins key their clones on it). Null when none of ours is there.
    /// </summary>
    public object? Instance(int objectIndex) => Find(objectIndex);

    // Linked at the spawn, whether linked now or not: unlinked, its look still shows the player's until a redraw.
    public bool FollowsSource(int objectIndex) => Find(objectIndex)?.ParentBefore != null;

    /// <summary>
    /// Clones the tracked actor at <paramref name="sourceIndex"/>, at its drawn spot with <paramref name="copyPosition"/>, and gives the clone
    /// the source's collection; the next frames draw it and, with <paramref name="copyLook"/>, give it the source's Glamourer state and
    /// Customize+ profile. The spawn, or null with why not.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) Clone(int sourceIndex, bool copyPosition, bool copyLook = true, int? followParent = null)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (game.GuardProblem is { } guard)
            return (null, GuardOff(guard));
        if (game.Source(sourceIndex) == null)
            return (null, "That actor isn't loaded in GPose.");
        if (followParent != null && (!collections.Available || switches?.Allowed(LinkPlugin.Penumbra) == false))
            return (null, "Penumbra is unavailable or disabled.");
        if (FreeName() is not { } name)
            return (null, NoFreeName);
        var (made, problem) = game.Spawn(sourceIndex, name, copyPosition);
        if (made is not { } actor)
            return (null, problem ?? "Couldn't spawn the actor.");
        // A venue copy has the body, but its overworld parent owns the synced collection. Link before the first draw.
        var spawn = new Spawn(actor, name, followParent ?? sourceIndex, steps);
        var view = Start(spawn, copyLook, followParent != null);
        if (followParent == null || spawn.ParentBefore != null)
            return (view, null);
        Undo(spawn);
        return (null, "Couldn't link the clone to the player's collection.");
    }

    /// <summary>
    /// Copies an actor from the world (another player, a battle NPC or an event NPC: <see cref="WorldSources"/>) into GPose through the same
    /// native spawn as a clone: our free name, at its drawn spot, given its Penumbra collection. The object at the
    /// index is read again now and must still hold <paramref name="address"/> (0 takes whatever it holds now), and is read once more by the
    /// spawn itself. With <paramref name="copyLook"/> unset it takes the source's Glamourer state and Customize+ profile only from a player
    /// (<see cref="WorldSources.CopiesLook"/>). With <paramref name="follow"/> (GPose Together's stand-ins) Penumbra is told the copy is a GPose
    /// copy of the source instead, and nothing is copied (<see cref="FollowAtSpawn"/>). The source is never changed. The spawn, or null with why not.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) AddWorld(int objectIndex, nint address = 0, bool? copyLook = null, bool follow = false)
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
        var (made, problem) = game.Spawn(objectIndex, name, true, source.Address);
        if (made is not { } actor)
            return (null, problem ?? "Couldn't spawn the actor.");
        return (Start(new Spawn(actor, name, objectIndex, steps) { World = source }, copyLook ?? WorldSources.CopiesLook(source.Kind), follow), null);
    }

    /// <summary>
    /// Keeps a spawn just made at once, so a failure below still finds it to delete, links it to its source with <paramref name="follow"/>, and
    /// gives it its collection and reads the look it takes; a step that throws is a note on the spawn. Its view.
    /// </summary>
    private SpawnView Start(Spawn spawn, bool copyLook, bool follow = false)
    {
        spawns.Add(spawn);
        game.SpawnsLive(true);
        if (follow)
        {
            try
            {
                FollowAtSpawn(spawn);
            }
            catch (Exception e)
            {
                Note(spawn, $"Couldn't link it to its source: {e.Message}");
            }
            // The caller discards a venue clone on failure. Don't assign a collection or touch any plugin state.
            if (spawn.World == null && spawn.ParentBefore == null)
                return View(spawn);
        }
        try
        {
            AssignCollection(spawn);
        }
        catch (Exception e)
        {
            Note(spawn, $"Couldn't set the collection: {e.Message}");
        }
        try
        {
            ReadLook(spawn, copyLook);
        }
        catch (Exception e)
        {
            Note(spawn, $"Couldn't copy the look: {e.Message}");
        }
        return View(spawn);
    }

    /// <summary>
    /// A GPose Together stand-in, before its first draw: Penumbra is told the clone is a copy of its source (<c>SetCutsceneParentIndex</c>), as
    /// GPose's own copies are, so it draws with the source's mods and Glamourer look wherever they come from. A player synced by a Mare-style
    /// plugin has a temporary collection no assignment can name (Penumbra answers CollectionMissing) and a Glamourer state that plugin locks;
    /// linked, the clone resolved all the source's files and its outfit on its first draw, with the source unchanged (measured 2026-12-16).
    /// Customize+ doesn't follow the link, and a Customize+ or Glamourer call on the clone's index would land on the source's identity, so the
    /// spawn counts as <see cref="Spawn.Parented"/> from here: no assignment, no look call. The clone's parent before (its own index, measured)
    /// is kept to put back. Not without Penumbra, with it switched off, or when the parent can't be read (nothing known to put back); refused,
    /// the spawn gets its collection and look copied as any other, with a note.
    /// </summary>
    private void FollowAtSpawn(Spawn spawn)
    {
        var index = spawn.Actor.ObjectIndex;
        if (!collections.Available || switches?.Allowed(LinkPlugin.Penumbra) == false)
            return;
        var before = collections.ParentOf(index);
        if (before == int.MinValue)
            return;
        var outcome = collections.SetParent(index, spawn.Source);
        if (outcome.Status != AssignStatus.Applied)
        {
            Note(spawn, $"Penumbra couldn't make it a copy of the player it stands in for ({Describe(outcome)}), so their collection and look are copied instead.");
            return;
        }
        spawn.ParentBefore = before;
        spawn.Followed = spawn.Source;
        spawn.Parented = true;
        // Not a failure: shown with the spawn, not warned of. The player's name stays out of it, as the list may hide player names.
        spawn.Notes.Add("Its mods and Glamourer look follow the player it stands in for. Customize+ scaling isn't copied.");
    }

    /// <summary>
    /// Keeps our stand-in at the index and address, one that followed its source at the spawn, linked to its source at
    /// <paramref name="sourceIndex"/>: found again (it unloaded and came back, maybe at another index), or checked each second, as Penumbra may
    /// drop the link by itself (a Penumbra reload in GPose resets a spawn's parent, its <c>RecoverGPoseActors</c>). Penumbra's own parent is
    /// asked, so a link in place costs one read and no call; a lost one is made again with no redraw. False only when the spawn isn't ours
    /// there or Penumbra refused the link (warned of once until a link takes), so the caller tries again later. A spawn that fell back to a
    /// copied collection and look (those stand on its own name) needs no link; nor can one be made without Penumbra or with it switched off
    /// (the next check links it once Penumbra is back): true for those, with no call.
    /// </summary>
    public bool Follow(int objectIndex, nint address, int sourceIndex)
    {
        if (Find(objectIndex) is not { } spawn || spawn.Actor.Address != address || !game.Exists(spawn.Actor))
            return false;
        if (spawn.ParentBefore == null || !collections.Available || switches?.Allowed(LinkPlugin.Penumbra) == false)
            return true;
        if (collections.ParentOf(objectIndex) == sourceIndex)
        {
            spawn.Followed = sourceIndex;
            return true;
        }
        var outcome = collections.SetParent(objectIndex, sourceIndex);
        if (outcome.Status == AssignStatus.NotLoaded)
            return true;
        if (outcome.Status != AssignStatus.Applied)
        {
            if (!spawn.LinkWarned)
                warn?.Invoke($"Spawn {spawn.Name}: Penumbra couldn't link it to its source ({Describe(outcome)}); tried again each second.");
            spawn.LinkWarned = true;
            return false;
        }
        spawn.LinkWarned = false;
        spawn.Followed = sourceIndex;
        spawn.Collection = Link(collections.Current(objectIndex));
        return true;
    }

    /// <summary>
    /// Cuts our stand-in's link to its source (it unloaded, or another character took its index, whose look the clone would take at its next
    /// redraw): the clone's parent from before the link goes back. Its drawn look stays until a redraw. False only when Penumbra refused.
    /// </summary>
    public bool Unfollow(int objectIndex, nint address) =>
        Linkable(objectIndex, address) is not { Followed: not null } spawn || Unlink(spawn, "when its source went");

    // Our spawn at the index and address, still in its slot, that followed its source at the spawn.
    private Spawn? Linkable(int objectIndex, nint address) =>
        Find(objectIndex) is { ParentBefore: not null } spawn && spawn.Actor.Address == address && game.Exists(spawn.Actor) ? spawn : null;

    /// <summary>
    /// Puts the spawn's parent from before its link back, whatever the Penumbra switch says (a put back). Without Penumbra no link is left.
    /// A refusal is a warning; the link stays for the delete to try again. Whether it is unlinked.
    /// </summary>
    private bool Unlink(Spawn spawn, string when)
    {
        var index = spawn.Actor.ObjectIndex;
        var outcome = collections.SetParent(index, spawn.ParentBefore!.Value);
        if (outcome.Status is not (AssignStatus.Applied or AssignStatus.NotLoaded))
        {
            warn?.Invoke($"Spawn {spawn.Name}: Penumbra couldn't put its parent back {when} ({Describe(outcome)}).");
            return false;
        }
        spawn.Followed = null;
        spawn.Collection = Link(collections.Current(index));
        return true;
    }

    /// <summary>
    /// Spawns the preset's actor (Instant Edit's <c>PartnerService.Spawn</c>): a copy of your GPose character named after the preset, with the
    /// New actor's options, given the preset's collection; the next frames draw it and give it the preset's Glamourer design and Customize+
    /// profile. Refused before any actor is made for a name that isn't a player's, is yours, is kept for new actors and clones, or is a spawn's
    /// of ours or a tracked actor's, and for a preset spawned already. Made, it is deleted again with no other call when Penumbra would give it
    /// another object's identity (or can't say), since its assignment would land on that object's. The spawn, or null with why not.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) SpawnPreset(PartnerPreset preset, bool copyPosition = false)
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
        var sourceIndex = yourIndex();
        if (game.Source(sourceIndex) == null)
            return (null, "Your GPose character isn't loaded yet.");
        var (made, problem) = game.Spawn(sourceIndex, name, copyPosition);
        if (made is not { } actor)
            return (null, problem ?? "Couldn't spawn the actor.");
        if (collections.Available && collections.ParentOf(actor.ObjectIndex) is var parent && parent != actor.ObjectIndex && parent != -1)
        {
            game.Delete(actor);
            return (null, TreatedAsYou);
        }

        return (Start(new Spawn(actor, name, sourceIndex, steps) { Preset = preset }, true), null);
    }

    /// <summary>The live spawn of the preset, or null.</summary>
    public SpawnView? PresetSpawn(Guid presetId) => spawns.FirstOrDefault(spawn => spawn.Preset?.Id == presetId) is { } spawn ? View(spawn) : null;

    /// <summary>
    /// The Appearance window's collection on our spawn (P7.8): set as the spawn's own is (allowed to create and delete the individual collection,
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
            return (false, "Penumbra links this actor to another actor, so its collection can't be changed.");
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
            return (false, "No collection was assigned to this actor, so there's nothing to restore.");
        var restored = spawn.Previous is { } previous ? collections.Assign(objectIndex, previous, false, false) : collections.Assign(objectIndex, null, false, true);
        if (restored.Status != AssignStatus.Applied)
            return (false, $"Penumbra couldn't restore the previous collection ({Describe(restored)}).");
        assignments.Forget(spawn.Name);
        spawn.Assigned = false;
        spawn.Collection = Link(collections.Current(objectIndex));
        return (true, null);
    }

    /// <summary>
    /// The Appearance window's design on our spawn (P7.8), unlocked as a preset's is; the spawn's state is read before the first pick, and null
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
                return "No design was picked for this actor, so there's nothing to reset.";
            var (read, state) = looks.Read(objectIndex);
            if (read.Status == LinkStatus.Locked)
                return "Another plugin has locked this actor's Glamourer state.";
            if (read.Status is not (LinkStatus.Done or LinkStatus.Nothing))
                return $"Glamourer couldn't read the actor's state ({Describe(read, "Glamourer")}), so the design wasn't applied.";
            spawn.DesignBefore = state;
            spawn.BaselineBefore = Baselines?.Find(objectIndex);
            spawn.FirstColoursBefore = spawn.FirstColours;
            spawn.DesignKept = true;
        }
        var drawObject = game.DrawObjectOf(spawn.Actor);
        var outcome = design is { } pick ? looks.ApplyDesign(objectIndex, pick.Id)
            : spawn.DesignBefore is { } before ? looks.Apply(objectIndex, before)
            : looks.Forget(spawn.Name);
        if (outcome.Status is not (LinkStatus.Done or LinkStatus.Nothing))
            return design != null && outcome.Status == LinkStatus.Missing
                ? $"Design \"{design.Name}\" no longer exists."
                : $"Glamourer couldn't {(design != null ? $"apply the design \"{design.Name}\"" : "restore the actor's look")} ({Describe(outcome, "Glamourer")}).";
        // A body-changing design redraws the spawn, which brings Simple Heels' offset back: cleared again after the redraw, as at the spawn.
        spawn.Redraw = drawObject;
        spawn.Vanished = false;
        spawn.Grounded = false;
        spawn.Frames = 0;
        spawn.Looked = true;
        spawn.PickedDesign = design;
        Baselines?.Put(objectIndex, design == null ? spawn.BaselineBefore : null);
        spawn.FirstColours = design == null ? spawn.FirstColoursBefore : null;
        if (design == null)
            spawn.DesignKept = false;
        return null;
    }

    public bool HasDesign(int objectIndex) => Find(objectIndex)?.DesignKept == true;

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
        Baselines?.Put(objectIndex, null);
        spawn.FirstColours = null;
        return null;
    }

    /// <summary>
    /// The saved state again after the scene's look, whose redraw dropped it: only what the look, drawn with <paramref name="customize"/>, doesn't
    /// hold (<see cref="LookColours.Beyond"/>). Whether any of it went on, and why it couldn't.
    /// </summary>
    public (bool Applied, string? Problem) ApplyStateOver(int objectIndex, string state, byte[] customize)
    {
        var (readable, beyond) = LookColours.Beyond(state, customize, drawnColour);
        if (!readable)
            return (false, "This Glamourer version's state can't be read.");
        if (beyond == null)
            return (false, null);
        var problem = ApplyState(objectIndex, beyond);
        return (problem == null, problem);
    }

    /// <summary>
    /// The Appearance window's profile on our spawn (P7.8), as a temporary one that replaces the spawn's; null puts back the profile it had
    /// before the first pick (takes ours off when it had none). The delete removes the temporary profile by its id. Why not, or null.
    /// </summary>
    public string? SetProfile(int objectIndex, PartnerLink? profile)
    {
        if (Find(objectIndex) is not { } spawn)
            return NotOurs(objectIndex);
        if (LinkRefused(spawn, profiles.Available, LinkPlugin.CustomizePlus, profile != null) is { } refused)
            return refused;
        if (!spawn.ProfileKept && profile == null)
            return "No profile was picked for this actor, so there's nothing to reset.";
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
                return $"Customize+ couldn't apply {(profile != null ? $"the profile \"{profile.Name}\"" : "the actor's previous profile")} ({Describe(outcome, "Customize+")}).";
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

    private static string NotOurs(int objectIndex) => "That isn't a spawned actor.";

    /// <summary>
    /// Why the Appearance window's plugin panels can't change the spawn now, or null. A <paramref name="fresh"/> change (a pick, not "back to
    /// before") is refused too while the plugin's switch is off.
    /// </summary>
    private string? LinkRefused(Spawn spawn, bool available, LinkPlugin link, bool fresh)
    {
        var plugin = ActorLinks.Name(link);
        if (!available)
            return $"{plugin} isn't loaded or its version isn't supported.";
        if (fresh && switches?.Refused(link) is { } off)
            return off;
        if (spawn.Stage != SpawnStage.Ready)
            return "The actor is still loading. Try again in a moment.";
        return spawn.Parented ? $"Penumbra links this actor to another actor, so a {plugin} change would affect that one instead." : null;
    }

    /// <summary>Deletes our actor at the index: why not, or null. Another tool's actor is never touched.</summary>
    public string? Delete(int objectIndex)
    {
        if (Find(objectIndex) is not { } spawn)
            return "That isn't a spawned actor, so it wasn't deleted.";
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
                Note(spawn, $"Couldn't update the actor: {e.Message}");
                spawn.Stage = SpawnStage.Ready;
                spawn.Grounded = true;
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
        if (spawn is { Stage: SpawnStage.Ready, Grounded: false })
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
                    Note(spawn, "It loaded too late to clear its height offset.");
                spawn.Grounded = true;
                spawn.Frames = 0;
                game.ClearDrawOffset(spawn.Actor);
            }
        }
        if (spawn.Stage == SpawnStage.Waiting && (!spawn.Changed || ++spawn.Waited > CollectionFrames))
        {
            var ready = game.ReadyToDraw(spawn.Actor);
            if (ready || ++spawn.Frames > DrawFrames)
            {
                if (!ready)
                    Note(spawn, "It took too long to load, so it was shown anyway.");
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
                    Note(spawn, "It isn't visible yet.");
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
    /// A preset spawn takes the preset's design (applied by its id once drawn) and its profile, read by its id now, in place of the source's.
    /// </summary>
    private void ReadLook(Spawn spawn, bool copy)
    {
        var source = spawn.Source;
        var preset = spawn.Preset;
        if (spawn.Parented)
        {
            // A stand-in that follows its source has its own note (FollowAtSpawn).
            if (copy && spawn.ParentBefore == null)
                Note(spawn, "Its Glamourer look and Customize+ profile weren't copied, because Penumbra links it to another actor.");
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
                    Note(spawn, "Another plugin has locked the source's Glamourer state, so it wasn't copied.");
                else if (outcome.Status != LinkStatus.Nothing)
                    Note(spawn, $"Glamourer couldn't read the source's look ({Describe(outcome, "Glamourer")}).");
            }
        }
        else if (preset != null)
        {
            if (preset.Design != null)
                Note(spawn, lookOff ? switches!.Refused(LinkPlugin.Glamourer, "the preset's design wasn't applied.")! : NoDesign);
        }
        else if (copy)
            Note(spawn, lookOff ? switches!.Refused(LinkPlugin.Glamourer, "the Glamourer look wasn't copied.")! : NoGlamourer);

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
            var (outcome, profile) = profiles.Read(parent >= 0 ? parent : source == yourIndex() ? 0 : source);
            if (outcome.Status == LinkStatus.Done)
                spawn.Profile = profile;
            else if (outcome.Status != LinkStatus.Nothing)
                Note(spawn, $"Customize+ couldn't read the source's profile ({Describe(outcome, "Customize+")}).");
        }
        else if (preset != null)
        {
            if (preset.Profile != null)
                Note(spawn, profileOff ? switches!.Refused(LinkPlugin.CustomizePlus, "the preset's profile wasn't applied.")! : NoProfile);
        }
        else if (copy)
            Note(spawn, profileOff ? switches!.Refused(LinkPlugin.CustomizePlus, "the Customize+ profile wasn't copied.")! : NoCustomizePlus);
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
        // A stand-in that follows its source has the source's identity: an assignment would land on the source's, and it needs none.
        if (spawn.ParentBefore != null)
        {
            spawn.Collection = Link(collections.Current(index));
            return;
        }
        var parent = collections.ParentOf(index);
        if (parent != index && parent != -1)
        {
            spawn.Parented = true;
            Note(spawn, parent == int.MinValue
                ? "Penumbra couldn't identify the actor, so its collection wasn't set."
                : "Penumbra links the actor to another actor, so its collection wasn't set.");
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
                Note(spawn, "Reused the collection assignment left by an earlier actor with this name.");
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
            Note(spawn, $"Penumbra couldn't remove the collection left by an earlier actor with this name ({Describe(restored)}).");
            return;
        }
        assignments.Forget(spawn.Name);
        spawn.Assigned = false;
        spawn.Changed = true;
    }

    /// <summary>
    /// Stops keeping the spawn first, then undoes what it changed in reverse (its temporary profile, its Glamourer state, a stand-in's parent
    /// link, its collection assignment) and deletes it, each step reported when it fails; the guard hears of it last. The assignment is put back only while Penumbra still gives the spawn its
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
        // A stand-in still linked to its source: its parent from before goes back first, as the assignment below needs its own identity.
        if (spawn.Followed != null)
        {
            try
            {
                Unlink(spawn, "at the delete");
            }
            catch (Exception e)
            {
                warn?.Invoke($"Spawn {spawn.Name}: putting its parent back failed: {e.GetType().Name}: {e.Message}");
            }
        }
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
    /// spawn of the name to take over and clear.
    /// </summary>
    private void Lose(Spawn spawn, string why)
    {
        Remove(spawn);
        Live();
        UndoLook(spawn);
        var went =$"Spawn {spawn.Name} at object {spawn.Actor.ObjectIndex} went by itself ({why})";
        if (spawn.Assigned)
            went += "; Penumbra keeps its collection assignment until the next spawn of the name";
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
    /// whose state is that object's). The delete still drops the name's state, the new one. The colours of its advanced customization that
    /// <paramref name="edit"/> doesn't change go straight on again as a state of their own (<see cref="LookColours"/>), before the actor is
    /// drawn, so it never shows without them; a later edit that changes one of them comes here again. Why it couldn't be dropped, or null.
    /// </summary>
    public string? DropLook(int objectIndex, nint address, LookEdit edit)
    {
        if (OwnSpawn(objectIndex, address) is not { } spawn || !spawn.Looked && spawn.Colours?.ChangedBy(edit) != true)
            return null;
        // Read now rather than kept from the copy: the user may have changed a colour in Glamourer since.
        var colours = ReadColours(objectIndex, edit);
        var outcome = looks.Forget(spawn.Name);
        if (outcome.Status is not (LinkStatus.Done or LinkStatus.Nothing or LinkStatus.NotLoaded))
            return $"Glamourer couldn't clear the copied look ({Describe(outcome, "Glamourer")}), so it may come back when the actor redraws.";
        spawn.FirstColours ??= colours;
        spawn.Looked = false;
        // Glamourer makes a new state for the name at the redraw.
        spawn.StateRead = true;
        spawn.Colours = colours?.Without(edit);
        if (spawn.Colours is { } kept && looks.Apply(objectIndex, kept.State()) is { Status: not LinkStatus.Done } refused)
        {
            spawn.Colours = null;
            warn?.Invoke($"Spawn {spawn.Name}: Glamourer couldn't keep the colours set in it ({Describe(refused, "Glamourer")}).");
        }
        LookDropped?.Invoke(objectIndex);
        return null;
    }

    private LookColours? ReadColours(int objectIndex, LookEdit edit) =>
        switches?.Allowed(LinkPlugin.Glamourer) != false && looks.Read(objectIndex).State is { } state
            ? LookColours.Read(state, edit.Before.Customize, drawnColour) : null;

    /// <summary>
    /// Whether <paramref name="edit"/> changes a colour set in Glamourer that is on the actor, in the look still on it or kept by
    /// <see cref="DropLook"/>: Glamourer draws it over the edit, so <see cref="ActorAppearances.Set"/> redraws for it and drops it. Any other
    /// edit goes in place.
    /// </summary>
    public bool ChangesColours(int objectIndex, nint address, LookEdit edit) =>
        OwnSpawn(objectIndex, address) is { } spawn && (spawn.Looked ? ReadColours(objectIndex, edit) : spawn.Colours)?.ChangedBy(edit) == true;

    /// <summary>
    /// For the revert of our spawn's look: the Glamourer colours it had at its first change, put on again when an edit since dropped one, or
    /// when a design taken off since brought a state back that may miss one. Why they couldn't be, or null.
    /// </summary>
    public string? PutColoursBack(int objectIndex, nint address)
    {
        if (OwnSpawn(objectIndex, address) is not { FirstColours: { } first } spawn)
            return null;
        spawn.FirstColours = null;
        if (!spawn.Looked && spawn.Colours is { } on && first.Names.IsSubsetOf(on.Names))
            return null;
        var outcome = looks.Apply(objectIndex, first.State());
        if (outcome.Status != LinkStatus.Done)
            return $"Glamourer couldn't put back the colours set in it ({Describe(outcome, "Glamourer")}).";
        spawn.Colours = first;
        return null;
    }

    /// <summary>
    /// Whether <see cref="DropLook"/> has a state to drop on the actor: <see cref="ActorAppearances.Set"/> redraws such a spawn for any change,
    /// in place too, since Glamourer puts that state back over an in-place change (the recheck of ba99eae, check 3).
    /// </summary>
    public bool CarriesLook(int objectIndex, nint address) => OwnSpawn(objectIndex, address) is { Looked: true };

    // Our spawn at the index and address, not one Penumbra ties to another object.
    private Spawn? OwnSpawn(int objectIndex, nint address) =>
        Find(objectIndex) is { Parented: false } spawn && spawn.Actor.Address == address ? spawn : null;

    private void Note(Spawn spawn, string text)
    {
        spawn.Notes.Add(text);
        warn?.Invoke($"Spawn {spawn.Name}: {text}");
    }

    /// <summary>
    /// A note from outside on our spawn at the index while it still holds <paramref name="address"/> (a queued look that didn't go on, which
    /// its caller has warned of already): shown with the spawn's other notes. Whether the spawn was there.
    /// </summary>
    public bool AddNote(int objectIndex, nint address, string text)
    {
        if (Find(objectIndex) is not { } spawn || spawn.Actor.Address != address)
            return false;
        spawn.Notes.Add(text);
        return true;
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
        "Spawning is unavailable: a safety check didn't load, and spawning in water could crash the game.";

    private static PartnerLink? Link(CollectionInfo? info) => info is { } now ? new PartnerLink(now.Id, now.Name) : null;

    // The design and profile a scene keeps (P8.2): the Appearance window's pick, else the preset's while its design or temporary profile stands.
    private static SpawnView View(Spawn spawn) =>
        new(spawn.Actor, spawn.Name, spawn.Source, spawn.Stage, spawn is { Stage: SpawnStage.Ready, Grounded: true }, spawn.Collection?.Name, [.. spawn.Notes],
            spawn.Looked, spawn.Temporary != null, spawn.Preset?.Id, spawn.World, spawn.PickedDesign?.Name, spawn.PickedProfile?.Name,
            spawn.Mcdf, spawn.Collection, spawn.PickedDesign ?? spawn.Design, spawn.PickedProfile ?? (spawn.Temporary != null ? spawn.Preset?.Profile : null), spawn.Parented);
}
