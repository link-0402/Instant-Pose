using System.Security.Cryptography;
using System.Text;
using InstantPose.Game;

namespace InstantPose.Together;

/// <summary>Finds the local actor that shows another player's character, by the character's name and home world id.</summary>
internal interface IActorResolver
{
    /// <summary>The object index of the GPose actor showing the character, or null when this client has none.</summary>
    int? Resolve(string name, uint world);
}

/// <summary>Resolves nothing: mapping other players' characters to GPose actors in game comes with G3 (gpose-together-map section 4).</summary>
internal sealed class NoActorResolver : IActorResolver
{
    public int? Resolve(string name, uint world) => null;
}

/// <summary>Other members' spawns made here (G4b, <see cref="RemoteActors"/>): each one's id, who made it, and its actor once it is ready.</summary>
internal interface IRemoteSpawns
{
    /// <summary>The local actor showing another member's spawn once it is ready (made, dressed, frozen); null before, and for any other id.</summary>
    int? Resolve(Guid id);

    /// <summary>The member who made the spawn of the id held here (made or waiting to be), or null for an id that isn't one.</summary>
    int? Creator(Guid id);

    /// <summary>The character of the member who made the spawn of the id (<see cref="ActorMaker.Character"/>), or null when its record names none.</summary>
    Guid? Maker(Guid id);

    /// <summary>The id of the ready spawn of another member's at the index, or null.</summary>
    Guid? IdAt(int objectIndex);
}

/// <summary>
/// GPose Together's ids for synced actors (gpose-together-map sections 3.2 and 3.8). Object indices are this client's own, so every synced actor
/// has a <see cref="Guid"/>: a player's own character has one worked out from its name and home world (<see cref="CharacterId"/>), so every client
/// knows whose character an id is from the members' hellos alone; any other actor this player owns (a spawn) gets a random one the first time it
/// is sent, kept until it stops being tracked. Another member's id is theirs once their hello names the character, or, for any other id, once
/// they are the first to send it (the relay stamps the sender); a payload on that id from anyone else is not theirs to send. Two hellos naming
/// one character put its id in conflict: no one's until one of them leaves. Another member's spawn made here (<see cref="Remote"/>, G4b) is
/// theirs alone, whoever sent first: it resolves once ready, and it stays theirs after they leave (nothing for it is taken from anyone then, and
/// what was applied to it is kept). It is never one of yours. Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class SyncIds(IActorResolver resolver, Func<int>? yourCopy = null)
{
    /// <summary>
    /// The most ids one member holds by being the first to send them: an actor at every GPose index made anew ten times over, as the id of a spawn
    /// since deleted stays theirs until they leave. Their character and their spawns made here are theirs past it too.
    /// </summary>
    public const int MaxClaims = 10 * GPoseIndices.Count;

    /// <summary>Other members' spawns made here, or null while none are synced.</summary>
    public IRemoteSpawns? Remote { get; set; }

    // Your GPose copy's object index (YourCopy); 201 without one given.
    private readonly Func<int> yourIndex = yourCopy ?? (() => GPoseIndices.First);

    private readonly Dictionary<int, Guid> spawns = [];
    // The lobby and character the spawns' ids were given in: a join of the same lobby as the same character keeps them.
    private (string? Lobby, Guid Character) spawnsFor;
    private readonly Dictionary<Guid, int> owners = [];
    private readonly Dictionary<int, (string Name, uint World)> members = [];
    private readonly HashSet<Guid> conflicts = [];

    /// <summary>Your own character's id, null before a lobby is joined.</summary>
    public Guid? Self { get; private set; }

    /// <summary>Your character's name and home world id in the lobby, or null outside one.</summary>
    public (string Name, uint World)? Character { get; private set; }

    /// <summary>The id of the character <paramref name="name"/> on home world <paramref name="world"/>: the same on every client.</summary>
    public static Guid CharacterId(string name, uint world)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"InstantPose.Together.v1/character/{name}@{world}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>
    /// A lobby joined as <paramref name="name"/> of <paramref name="world"/>: every other member's id is forgotten; your spawns' ids are kept for a
    /// join of the same lobby (<paramref name="lobbyId"/>) as the same character, so a spawn keeps its id over a lost connection, and forgotten
    /// for any other.
    /// </summary>
    public void Start(string name, uint world, string? lobbyId = null)
    {
        Clear();
        Self = CharacterId(name, world);
        Character = (name, world);
        if (lobbyId == null || spawnsFor != (lobbyId, Self.Value))
            spawns.Clear();
        spawnsFor = (lobbyId, Self.Value);
    }

    /// <summary>Out of the lobby: every id forgotten but your spawns' (<see cref="Start"/>).</summary>
    public void Clear()
    {
        Self = null;
        Character = null;
        owners.Clear();
        members.Clear();
        conflicts.Clear();
    }

    /// <summary>The lobby left for good (your own leave): your spawns' ids go too, so a join after gives them new ones.</summary>
    public void ForgetSpawns()
    {
        spawns.Clear();
        spawnsFor = default;
    }

    /// <summary>The id of an actor you own: your GPose character (201) is <see cref="Self"/>, any other gets its own the first time.</summary>
    public Guid IdOf(int objectIndex)
    {
        if (objectIndex == yourIndex() && Self is { } self)
            return self;
        if (!spawns.TryGetValue(objectIndex, out var id))
            spawns[objectIndex] = id = Guid.NewGuid();
        return id;
    }

    /// <summary>Whether the id is one of yours: your character or an actor you sent.</summary>
    public bool IsLocal(Guid id) => id == Self || spawns.ContainsValue(id);

    /// <summary>The actor stopped being tracked: its id goes, and the next actor at its index gets a new one.</summary>
    public void Forget(int objectIndex) => spawns.Remove(objectIndex);

    /// <summary>
    /// A member's hello named their character: its id is theirs, over a first sender's claim. When another member here (or you) names the same
    /// character, the id is in conflict: no one owns it and nothing for it is taken until one of them leaves. The ids whose owner changed, so
    /// what waited for them from the one before can go.
    /// </summary>
    public List<Guid> AddMember(int member, string name, uint world)
    {
        var id = CharacterId(name, world);
        members[member] = (name, world);
        var moved = new List<Guid>();
        if (id == Self || Naming(id).Count > 1)
        {
            conflicts.Add(id);
            if (owners.Remove(id))
                moved.Add(id);
            return moved;
        }
        if (owners.TryGetValue(id, out var owner) && owner != member)
            moved.Add(id);
        owners[id] = member;
        return moved;
    }

    /// <summary>
    /// A member left: the ids they owned go, and a conflict they were part of ends (the one member left naming the character owns it). The ids
    /// whose owner went or changed, so what waited for them can go too.
    /// </summary>
    public List<Guid> RemoveMember(int member)
    {
        members.Remove(member);
        // Their spawns made here stay, unposable: still theirs, with what was applied to them.
        var gone = owners.Where(owner => owner.Value == member && Remote?.Creator(owner.Key) == null).Select(owner => owner.Key).ToList();
        foreach (var id in gone)
            owners.Remove(id);
        foreach (var id in conflicts.ToArray())
        {
            var naming = Naming(id);
            if (naming.Count + (id == Self ? 1 : 0) > 1)
                continue;
            conflicts.Remove(id);
            if (naming is [var only])
            {
                owners[id] = only;
                gone.Add(id);
            }
        }
        return gone;
    }

    /// <summary>Whether two members (or a member and you) name the character of the id.</summary>
    public bool Conflicted(Guid id) => conflicts.Contains(id);

    /// <summary>Whether the member's hello names a character someone else here names too.</summary>
    public bool InConflict(int member) => members.TryGetValue(member, out var character) && conflicts.Contains(CharacterId(character.Name, character.World));

    /// <summary>Whether a member names your own character.</summary>
    public bool SelfConflicted => Self is { } self && conflicts.Contains(self);

    private List<int> Naming(Guid id) => [.. members.Where(member => CharacterId(member.Value.Name, member.Value.World) == id).Select(member => member.Key)];

    /// <summary>The member who owns the id, or null when no one has claimed it.</summary>
    public int? Owner(Guid id) => owners.TryGetValue(id, out var member) ? member : null;

    /// <summary>
    /// Whether <paramref name="member"/> may send changes of the id: theirs already, or claimed now as the first to send it. False for yours or
    /// another member's, and for a new one past <see cref="MaxClaims"/>.
    /// </summary>
    public bool Claim(Guid id, int member)
    {
        if (IsLocal(id) || conflicts.Contains(id))
            return false;
        // Another member's spawn is its maker's, over any first sender: the member whose hello names its maker's character now (after a lost
        // connection too), no one while none does; the member who made it when its record names no maker.
        if (Remote?.Creator(id) is { } creator)
        {
            int? maker = Remote.Maker(id) is not { } character ? creator
                : conflicts.Contains(character) ? null
                : members.Where(named => CharacterId(named.Value.Name, named.Value.World) == character).Select(named => (int?)named.Key).FirstOrDefault();
            if (maker is { } now)
                owners[id] = now;
            return maker == member;
        }
        if (owners.TryGetValue(id, out var owner))
            return owner == member;
        if (owners.Values.Count(holder => holder == member) >= MaxClaims)
            return false;
        owners[id] = member;
        return true;
    }

    /// <summary>
    /// The id a bone link names the actor by (gpose-together-map section 3.10): one you own by its id (<see cref="IdOf"/>), another member's
    /// spawn by its own, else the character of the member the resolver shows there; null for any other actor.
    /// </summary>
    public Guid? LinkId(int objectIndex, bool owned)
    {
        if (owned)
            return IdOf(objectIndex);
        if (Remote?.IdAt(objectIndex) is { } spawn)
            return spawn;
        foreach (var (member, character) in members)
            if (owners.TryGetValue(CharacterId(character.Name, character.World), out var owner) && owner == member &&
                resolver.Resolve(character.Name, character.World) == objectIndex)
                return CharacterId(character.Name, character.World);
        return null;
    }

    /// <summary>The local actor a bone link's id names: your character, an actor you sent, or a member's character the resolver shows; null for none.</summary>
    public int? LinkActor(Guid id)
    {
        if (id == Self)
            return yourIndex() is var you and >= 0 ? you : null;
        foreach (var (objectIndex, spawn) in spawns)
            if (spawn == id)
                return objectIndex;
        return Resolve(id);
    }

    /// <summary>
    /// The local actor a remote id shows, or null: another member's spawn once it is ready here (<see cref="Remote"/>), a member's character
    /// through the resolver.
    /// </summary>
    public int? Resolve(Guid id)
    {
        if (Remote is { } remote && remote.Creator(id) != null)
            return remote.Resolve(id);
        if (!owners.TryGetValue(id, out var member) || !members.TryGetValue(member, out var character) || CharacterId(character.Name, character.World) != id)
            return null;
        return resolver.Resolve(character.Name, character.World);
    }
}
