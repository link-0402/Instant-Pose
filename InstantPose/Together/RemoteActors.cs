using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Together;

/// <summary>The character of the member who made a synced actor: whoever's hello names it changes the actor, whatever their member id.</summary>
internal readonly record struct ActorMaker(string Name, uint World)
{
    public Guid Character => SyncIds.CharacterId(Name, World);
}

/// <summary>
/// A synced actor's record (G4b): its list name, whether that is a player character's (hidden under Hide player names), its look, and its
/// maker's character (null in a record not sent yet).
/// </summary>
internal sealed record ActorRecord(string Name, bool Player, CharaFile Look, ActorMaker? Maker = null);

/// <summary>
/// The <c>actor</c> scene record (G4b, gpose-together-map section 3.12): <c>Name</c> (the list's name, at most <see cref="ActorNames.MaxLength"/>
/// characters), <c>Player</c>, <c>Look</c>, the <c>.chara</c> file's JSON (<see cref="CharaFiles"/>) as an object, and <c>Maker</c>, the
/// character (<c>Name</c>, <c>World</c>) of the member who made it, so a maker who comes back under another member id still owns it. No pose or
/// model transform: those go by the actor's pose and model payloads.
/// </summary>
internal static class ActorRecords
{
    /// <summary>The record with its maker's character set.</summary>
    public static JsonObject WithMaker(JsonObject record, ActorMaker maker)
    {
        record["Maker"] = new JsonObject { ["Name"] = maker.Name, ["World"] = maker.World };
        return record;
    }

    /// <summary>The record's maker, or null when it names none (or none that reads).</summary>
    public static ActorMaker? MakerOf(JsonObject? record) =>
        record?["Maker"] is JsonObject maker && maker["Name"]?.GetValueKind() == JsonValueKind.String && maker["Name"]!.GetValue<string>() is { Length: > 0 and <= ActorNames.MaxLength } name &&
        maker["World"] is JsonValue world && world.TryGetValue<uint>(out var id)
            ? new ActorMaker(name, id)
            : null;

    /// <summary>The record, or null when the look can't be written (a number JSON can't hold).</summary>
    public static JsonObject? Write(string name, bool player, CharaFile look)
    {
        try
        {
            return JsonNode.Parse(CharaFiles.Write(look)) is JsonObject chara ? new JsonObject { ["Name"] = Name(name), ["Player"] = player, ["Look"] = chara } : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The record read, or null with why not: a name that is empty or too long, no Player flag, a look the <c>.chara</c> reader refuses.</summary>
    public static ActorRecord? Read(JsonObject record, out string? problem)
    {
        problem = null;
        if (record["Name"]?.GetValueKind() != JsonValueKind.String || record["Name"]!.GetValue<string>() is not { } name || name.Trim().Length == 0 ||
            name.Length > ActorNames.MaxLength)
            problem = "its name is missing or too long";
        else if (record["Player"]?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
            problem = "it has no Player flag";
        else if (record["Look"] is not JsonObject look)
            problem = "it has no look";
        else if (record["Maker"] != null && MakerOf(record) == null)
            problem = "its maker can't be read";
        else if (CharaFiles.Read(Encoding.UTF8.GetBytes(look.ToJsonString()), out var why) is not { } file)
            problem = $"its look can't be read: {why}";
        else
            return new ActorRecord(name.Trim(), record["Player"]!.GetValue<bool>(), file, MakerOf(record));
        return null;
    }

    private static string Name(string name)
    {
        name = name.Trim();
        return name.Length > ActorNames.MaxLength ? name[..ActorNames.MaxLength].TrimEnd() : name;
    }
}

/// <summary>The game calls the synced actors make (<c>RemoteActorGame</c>, or a test's). Framework thread only.</summary>
internal interface IRemoteActorGame
{
    bool InGPose { get; }

    /// <summary>Whether a scene load runs or your GPose copy isn't tracked yet: no clone is made meanwhile.</summary>
    bool Busy { get; }

    /// <summary>Clones your GPose copy at its spot without its look, as a scene load spawns an actor: the spawn, or null with why not.</summary>
    (StandInActor? Spawned, string? Problem) Clone();

    /// <summary>Whether our spawn is still there: that spawn (its <see cref="StandInActor.Instance"/>), not a new one in its slot.</summary>
    bool Alive(StandInActor spawn);

    /// <summary>Whether our spawn is Ready and Settled.</summary>
    bool Ready(StandInActor spawn);

    /// <summary>Gives the spawn its list name, a player character's when <paramref name="player"/>.</summary>
    void Name(StandInActor spawn, string name, bool player);

    /// <summary>Puts the look on the settled spawn (queued as a <c>.chara</c> file is for a spawn); why not, or null.</summary>
    string? Look(StandInActor spawn, CharaFile look);

    /// <summary>Whether the spawn's look is still going on: queued, redrawing, or its colours waiting.</summary>
    bool Dressing(StandInActor spawn);

    /// <summary>Deletes our spawn, only while it is still there.</summary>
    void Delete(StandInActor spawn);

    /// <summary>As <see cref="IStandInGame.KeepFrozen"/>.</summary>
    void KeepFrozen(StandInActor actor);

    /// <summary>As <see cref="IStandInGame.FreezeSettled"/>.</summary>
    bool FreezeSettled(StandInActor actor);

    /// <summary>As <see cref="IStandInGame.BodyFinal"/>.</summary>
    bool BodyFinal(StandInActor actor);

    /// <summary>What was kept for the spawn (its freeze tries) goes: its slot may hold another actor next.</summary>
    void Release(StandInActor actor);

    /// <summary>Your own spawns, by object index: ours, not a stand-in (whether it can be read now is <see cref="OwnRecord"/>'s: one missing here is deleted).</summary>
    IEnumerable<int> OwnSpawns { get; }

    /// <summary>Your spawn's record (<see cref="ActorRecords"/>): its list name, whether that is a player's, its drawn look; null when it can't be read now (settling, its look going on).</summary>
    JsonObject? OwnRecord(int objectIndex);
}

/// <summary>Where another member's spawn stands here.</summary>
internal enum RemoteActorStage
{
    /// <summary>Not made: waiting for GPose, a scene load, or the next try a second after a refused clone.</summary>
    Waiting,

    /// <summary>Cloned, being drawn.</summary>
    Spawning,

    /// <summary>Settled, its look going on.</summary>
    Dressing,

    /// <summary>Dressed, its motion freeze not on yet, or its body not final for a tick since (<see cref="StandInFreeze.BodyWait"/>).</summary>
    Freezing,

    /// <summary>Made, dressed and frozen: it resolves, and the member's pose lands on it.</summary>
    Ready,
}

/// <summary>Another member's spawn here, for the status.</summary>
internal sealed record RemoteActorStatus(Guid Id, int Creator, string Name, RemoteActorStage Stage, int? ObjectIndex, string? Problem);

/// <summary>
/// GPose Together's synced actors (G4b, gpose-together-map section 3.12), both sides of <see cref="ISceneActors"/>. Your own spawns (settled,
/// not a stand-in, not made here for another member) sync under the id their poses go by (<paramref name="idOf"/>), each one's record read at
/// most every <see cref="RecordEvery"/>. Another member's spawn is held by a handle from <see cref="FirstHandle"/> up that outlives its actor: a
/// clone of your GPose copy at its spot without its look, as a scene load spawns one, named (a player's name when the record says so, so Hide
/// player names hides it), its look put on once it has settled, then its motion frozen as a stand-in's is and its body final for a tick after
/// (<see cref="StandInFreeze.BodyWait"/>, read only from its freeze on, after the look's redraw; one resolved on a body given up on whose body
/// holds final later raises <see cref="BodyLate"/>); only then does its id resolve
/// (<see cref="IRemoteSpawns"/>), so a pose that came first waits for it, and a pose sent on it by anyone but its maker is not taken. A spawn that
/// goes (a Replace, GPose's end) is made again in the next GPose tick, a second after a refused try at the most; its id resolves to nothing
/// meanwhile, so what was applied to it lands again on the new one (<see cref="RemoteApply"/>). A changed look is put on again the same way. Out
/// of the lobby every one of them is deleted (not while its connection is being made again: <see cref="Tick"/>'s joined is then true); one whose
/// delete threw stays another member's (never sent as yours) and is deleted again each tick. Your records name you as their maker
/// (<paramref name="me"/>), and a record naming you is never made here. The log never names a spawn (its name may be a player's): its handle only.
/// Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class RemoteActors(IRemoteActorGame game, Func<int, Guid> idOf, Func<long>? clockMilliseconds = null, Action<string>? log = null,
    Func<ActorMaker?>? me = null)
    : ISceneActors, IRemoteSpawns
{
    /// <summary>The first handle another member's spawn is held by: above every object index.</summary>
    public const int FirstHandle = 100_000;

    /// <summary>How long one of your spawns' record is kept before it is read again, in milliseconds.</summary>
    public const long RecordEvery = 1000;

    /// <summary>How long after a refused clone it is tried again, in milliseconds.</summary>
    public const long RetryWait = 1000;

    private readonly Func<long> clock = clockMilliseconds ?? (() => Environment.TickCount64);
    private readonly Dictionary<int, Remote> handles = [];
    private readonly Dictionary<Guid, Remote> ids = [];
    private readonly Dictionary<int, (Guid Id, long At, JsonObject Record)> own = [];
    private int nextHandle = FirstHandle;
    // Clones whose delete threw: still never yours, deleted again each tick.
    private readonly List<StandInActor> leftover = [];

    private sealed class Remote(Guid id, int creator, int handle, JsonObject record, ActorRecord read)
    {
        public readonly Guid Id = id;
        public readonly int Creator = creator;
        public readonly int Handle = handle;
        public JsonObject Record = record;
        public ActorRecord Read = read;
        public StandInActor? Spawn;
        public RemoteActorStage Stage;
        // From Freezing on: the wait for its body, after the freeze settled.
        public StandInFreeze.BodyWait Body;
        public long TriedAt = long.MinValue / 2;
        public string? Problem;
    }

    /// <summary>
    /// A spawn (by its id) resolved on a body given up on (<see cref="StandInFreeze.BodyWait"/>) has its body final since: what was applied to it
    /// landed on a body not final, so the member's kept pose and model transform go on it again. Raised in <see cref="Tick"/>.
    /// </summary>
    public event Action<Guid>? BodyLate;

    /// <summary>Whether another member's clip plays on the actor at the index (<see cref="RemoteAnims.Animating"/>): a ready spawn's freeze isn't kept meanwhile.</summary>
    public Func<int, bool>? Animating { get; set; }

    /// <summary>Other members' spawns held here, made or waiting to be.</summary>
    public int Count => handles.Count;

    public IReadOnlyList<RemoteActorStatus> Statuses =>
    [
        .. handles.Values.OrderBy(remote => remote.Handle)
            .Select(remote => new RemoteActorStatus(remote.Id, remote.Creator, remote.Read.Name, remote.Stage, remote.Spawn?.ObjectIndex, remote.Problem)),
    ];

    /// <summary>Whether the actor at the index is another member's spawn made here (from its clone on, ready or not, or one whose delete threw).</summary>
    public bool IsRemote(int objectIndex) => At(objectIndex) != null || leftover.Any(spawn => spawn.ObjectIndex == objectIndex && game.Alive(spawn));

    /// <summary>The member who sent the spawn at the index (its maker, or the controller it passed to), or null for any other actor.</summary>
    public int? CreatorAt(int objectIndex) => At(objectIndex)?.Creator;

    /// <summary>The character who made the spawn at the index, as its record names it, or null.</summary>
    public ActorMaker? MakerAt(int objectIndex) => At(objectIndex)?.Read.Maker;

    /// <summary>Why the look of the actor at the index can't be changed here (another member's spawn, but while its own look goes on), or null.</summary>
    public string? LookRefusal(int objectIndex) => At(objectIndex) is { Stage: not (RemoteActorStage.Spawning or RemoteActorStage.Dressing) } ? ActorRules.RemoteSpawnLook : null;

    public int? Resolve(Guid id) => ids.TryGetValue(id, out var remote) && remote is { Stage: RemoteActorStage.Ready, Spawn: { } spawn } ? spawn.ObjectIndex : null;

    public int? Creator(Guid id) => ids.TryGetValue(id, out var remote) ? remote.Creator : null;

    public bool Held(Guid id) => ids.ContainsKey(id);

    public Guid? Maker(Guid id) => ids.TryGetValue(id, out var remote) ? remote.Read.Maker?.Character : null;

    // Any clone still there, ready or dressed again: a bone link on it keeps naming it.
    public Guid? IdAt(int objectIndex) => At(objectIndex)?.Id;

    public IEnumerable<int> Locals => game.OwnSpawns.Where(index => !IsRemote(index)).Concat(handles.Keys).ToArray();

    public Guid? Id(int local) => local >= FirstHandle ? null : idOf(local);

    public JsonObject? Read(int local)
    {
        if (local >= FirstHandle)
            return handles.TryGetValue(local, out var remote) ? remote.Record : null;
        // Read at most once a second, and again at once for another id (a new spawn in the slot).
        var id = idOf(local);
        var now = clock();
        if (own.TryGetValue(local, out var kept) && kept.Id == id && now - kept.At < RecordEvery)
            return kept.Record;
        if (game.OwnRecord(local) is not { } record)
            return kept.Id == id ? kept.Record : null;
        if (me?.Invoke() is { } maker)
            ActorRecords.WithMaker(record, maker);
        // The same record kept as it was: nothing to send.
        own[local] = (id, now, kept.Id == id && kept.Record?.ToJsonString() == record.ToJsonString() ? kept.Record : record);
        return own[local].Record;
    }

    public ApplyResult Apply(Guid id, int owner, int? local, JsonObject record, out int made)
    {
        made = local ?? 0;
        if (ActorRecords.Read(record, out var problem) is not { } read)
        {
            log?.Invoke($"GPose Together: a spawn of member {owner}'s couldn't be read: {problem}.");
            return ApplyResult.Failed;
        }
        if (ids.TryGetValue(id, out var remote))
        {
            // The look's nickname is its name again (a rename alone isn't dressed again).
            var looked = CharaFiles.Write(remote.Read.Look with { Nickname = null }) != CharaFiles.Write(read.Look with { Nickname = null });
            var named = remote.Read.Name != read.Name || remote.Read.Player != read.Player;
            remote.Record = record;
            remote.Read = read;
            if (remote.Spawn is { } spawn && named)
                game.Name(spawn, read.Name, read.Player);
            // Dressed again once settled: unresolved meanwhile, so the pose lands again after.
            if (looked && remote.Stage > RemoteActorStage.Spawning)
                remote.Stage = RemoteActorStage.Spawning;
            made = remote.Handle;
            return ApplyResult.Applied;
        }
        // A spawn of yours from before a reload (SceneSync sweeps those first): never made here as another member's.
        if (read.Maker is { } maker && me?.Invoke() is { } mine && maker.Character == mine.Character)
        {
            log?.Invoke($"GPose Together: a spawn of yours from an earlier session ({id:D}) isn't made here.");
            return ApplyResult.Failed;
        }
        remote = new Remote(id, owner, nextHandle++, record, read);
        handles[remote.Handle] = remote;
        ids[id] = remote;
        made = remote.Handle;
        return ApplyResult.Applied;
    }

    public ApplyResult Delete(int local)
    {
        // Your own spawns are deleted only by you.
        if (local < FirstHandle)
            return ApplyResult.Failed;
        // Forgotten only once its clone went: one whose delete threw stays another member's, and the delete is tried again.
        if (handles.TryGetValue(local, out var remote))
        {
            Drop(remote);
            handles.Remove(local);
            ids.Remove(remote.Id);
        }
        return ApplyResult.Applied;
    }

    /// <summary>
    /// Once a tick on the framework thread, before the session's: out of the lobby every spawn deleted and forgotten; out of GPose each one
    /// forgotten (GPose's end took it); in GPose each one made, dressed and frozen in turn, kept frozen, and made again when it went.
    /// </summary>
    public void Tick(bool joined)
    {
        foreach (var spawn in leftover.ToArray())
        {
            try
            {
                if (game.Alive(spawn))
                    game.Delete(spawn);
                if (!game.Alive(spawn))
                {
                    leftover.Remove(spawn);
                    game.Release(spawn);
                }
            }
            catch (Exception)
            {
                // Tried again next tick; said once, when it first threw.
            }
        }
        if (!joined)
        {
            Clear();
            return;
        }
        if (!game.InGPose)
        {
            own.Clear();
            foreach (var remote in handles.Values)
                Forget(remote);
            return;
        }
        var now = clock();
        foreach (var remote in handles.Values)
        {
            try
            {
                Step(remote, now);
            }
            catch (Exception error)
            {
                remote.Problem = error.Message;
            }
        }
    }

    /// <summary>Every spawn deleted and forgotten (the lobby left, Together stopped).</summary>
    public void Clear()
    {
        foreach (var remote in handles.Values)
        {
            try
            {
                Drop(remote);
            }
            catch (Exception error)
            {
                // Kept as another member's, deleted again each tick: never sent as yours.
                if (remote.Spawn is { } spawn)
                    leftover.Add(spawn);
                log?.Invoke($"GPose Together: member spawn {remote.Handle} couldn't be deleted ({error.Message}); tried again.");
            }
        }
        handles.Clear();
        ids.Clear();
        own.Clear();
    }

    private void Step(Remote remote, long now)
    {
        if (remote.Spawn is { } gone && !game.Alive(gone))
        {
            log?.Invoke($"GPose Together: member spawn {remote.Handle} went at {gone.ObjectIndex}; made again.");
            Forget(remote);
        }
        switch (remote.Stage)
        {
            case RemoteActorStage.Waiting:
                if (game.Busy || now - remote.TriedAt < RetryWait)
                    return;
                remote.TriedAt = now;
                var (spawned, problem) = game.Clone();
                if (spawned is not { } spawn)
                {
                    remote.Problem = problem;
                    return;
                }
                // Another member's from this moment, whatever the naming does.
                remote.Spawn = spawn;
                remote.Stage = RemoteActorStage.Spawning;
                remote.Problem = null;
                game.Name(spawn, remote.Read.Name, remote.Read.Player);
                return;
            case RemoteActorStage.Spawning:
                if (!game.Ready(remote.Spawn!.Value))
                    return;
                // A look refused leaves the clone as it is (your look): it still stands, posed, frozen.
                remote.Problem = game.Look(remote.Spawn.Value, remote.Read.Look);
                remote.Stage = RemoteActorStage.Dressing;
                return;
            case RemoteActorStage.Dressing:
                if (!game.Dressing(remote.Spawn!.Value))
                {
                    // The look's redraw made a new body: none read before counts.
                    remote.Stage = RemoteActorStage.Freezing;
                    remote.Body = default;
                }
                return;
            case RemoteActorStage.Freezing:
                game.KeepFrozen(remote.Spawn!.Value);
                if (!remote.Body.Passed(game.FreezeSettled(remote.Spawn.Value), game.BodyFinal(remote.Spawn.Value), now, out var gaveUp))
                    return;
                remote.Stage = RemoteActorStage.Ready;
                if (gaveUp)
                    log?.Invoke($"GPose Together: member spawn {remote.Handle} has no final body {StandInFreeze.BodyWait.GiveUpMilliseconds / 1000} s after its freeze settled; it resolves anyway (a pose on it may land off).");
                return;
            default:
                // Playing its member's clip: the freeze waits for the stop.
                if (Animating?.Invoke(remote.Spawn!.Value.ObjectIndex) == true)
                    return;
                game.KeepFrozen(remote.Spawn!.Value);
                if (remote.Body.CameLate(game.BodyFinal(remote.Spawn.Value)))
                {
                    log?.Invoke($"GPose Together: member spawn {remote.Handle} has its body final after all; its pose goes on it again.");
                    BodyLate?.Invoke(remote.Id);
                }
                return;
        }
    }

    // The spawn gone: its id resolves to nothing until it is made again.
    private void Forget(Remote remote)
    {
        if (remote.Spawn is { } spawn)
            game.Release(spawn);
        remote.Spawn = null;
        remote.Stage = RemoteActorStage.Waiting;
    }

    private void Drop(Remote remote)
    {
        if (remote.Spawn is { } spawn)
        {
            game.Delete(spawn);
            game.Release(spawn);
        }
        remote.Spawn = null;
        remote.Stage = RemoteActorStage.Waiting;
    }

    private Remote? At(int objectIndex) =>
        handles.Values.FirstOrDefault(remote => remote.Spawn is { } spawn && spawn.ObjectIndex == objectIndex && game.Alive(spawn));
}
