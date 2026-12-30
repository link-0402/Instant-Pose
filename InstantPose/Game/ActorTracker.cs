using System.Collections.Concurrent;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using InstantPose.Posing;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace InstantPose.Game;

/// <summary>
/// The GPose actors and their <see cref="ActorPose"/>s. Brio's <c>EntityActorManager</c> rules decide what is
/// tracked (<see cref="GPoseIndices"/>); actors come from a walk of the index range when tracking starts and from the
/// character init hook one tick after the game creates them (Brio waits that tick too). The init, destructor and
/// terminate hooks are FFXIVClientStructs <c>Character</c> vtable members, as Ktisis hooks them (<c>ActorModule</c>);
/// their detours only queue the address. Every tick checks each actor still sits at its index before reading it, so a
/// destroy the hooks miss drops the actor too. Framework thread only, apart from the detours.
/// </summary>
internal sealed unsafe class ActorTracker : IDisposable
{
    private readonly IObjectTable objects;
    private readonly IPluginLog log;
    private readonly Hook<Character.Delegates.OnInitialize>? initHook;
    private readonly Hook<Character.Delegates.Dtor>? dtorHook;
    private readonly Hook<Character.Delegates.Terminate>? terminateHook;
    private readonly ConcurrentQueue<nint> created = new();
    private readonly ConcurrentQueue<(nint Address, string Hook)> destroyed = new();
    private readonly List<ActorPose> actors = [];
    // Characters in range left out only for want of a name, looked at again each tick: a plugin may name its spawn later than it makes it.
    private readonly List<(int Index, nint Address)> nameless = [];
    private readonly SortedSet<int> seenIndices = [];
    private readonly List<string> changes = [];
    private readonly HookStatus refreshErrors = new("Actor refresh", "framework tick");

    public ActorTracker(IObjectTable objects, HookFactory hooks, IPluginLog log)
    {
        this.objects = objects;
        this.log = log;
        var vtable = Character.StaticVirtualTablePointer;
        if (vtable == null)
        {
            InitHook.MarkUnavailable("no Character vtable");
            DtorHook.MarkUnavailable("no Character vtable");
            TerminateHook.MarkUnavailable("no Character vtable");
            return;
        }
        initHook = hooks.FromAddress<Character.Delegates.OnInitialize>(InitHook, (nint)vtable->OnInitialize, InitDetour);
        dtorHook = hooks.FromAddress<Character.Delegates.Dtor>(DtorHook, (nint)vtable->Dtor, DtorDetour);
        terminateHook = hooks.FromAddress<Character.Delegates.Terminate>(TerminateHook, (nint)vtable->Terminate, TerminateDetour);
        hooks.Enable(InitHook, initHook);
        hooks.Enable(DtorHook, dtorHook);
        hooks.Enable(TerminateHook, terminateHook);
    }

    public HookStatus InitHook { get; } = new("Character OnInitialize", "ClientStructs Character vtable");

    public HookStatus DtorHook { get; } = new("Character Dtor", "ClientStructs Character vtable");

    public HookStatus TerminateHook { get; } = new("Character Terminate", "ClientStructs Character vtable");

    /// <summary>Raised on the framework thread with the object index of an actor that stopped being tracked.</summary>
    public event Action<int>? ActorRemoved;

    /// <summary>A private client character drawing a minion prop must never become a poseable actor or a Together stand-in.</summary>
    public Func<int, nint, bool>? IsProp { get; set; }

    /// <summary>The tracked actors, by object index.</summary>
    public IReadOnlyList<ActorPose> Actors => actors;

    /// <summary>Goes up whenever an actor starts or stops being tracked, for what is worked out from the tracked set (<see cref="YourCopy"/>).</summary>
    public int Version { get; private set; }

    /// <summary>Every index that has held a tracked actor since the plugin started, for the range question.</summary>
    public string SeenIndicesText { get; private set; } = "none yet";

    /// <summary>Attaches every actor in the GPose range that passes the rules.</summary>
    public void Walk(string source)
    {
        for (var index = GPoseIndices.Special; index <= GPoseIndices.Last; index++)
            TryAttach(index, objects.GetObjectAddress(index), source);
    }

    /// <summary>Called every framework tick: applies queued creates and destroys, then reads every actor.</summary>
    public void Tick(bool gposing)
    {
        while (destroyed.TryDequeue(out var gone))
        {
            for (var i = actors.Count - 1; i >= 0; i--)
                if (actors[i].Address == gone.Address)
                    Remove(i, gone.Hook);
        }
        while (created.TryDequeue(out var address))
        {
            if (gposing && IndexOf(address) is var index and >= 0)
                TryAttach(index, address, "init hook");
        }
        for (var i = nameless.Count - 1; i >= 0; i--)
        {
            var (index, address) = nameless[i];
            var there = objects.GetObjectAddress(index) == address;
            if (there && !Named((GameObject*)address))
                continue;
            nameless.RemoveAt(i);
            if (there && gposing)
                TryAttach(index, address, "name it was given");
        }
        for (var i = actors.Count - 1; i >= 0; i--)
        {
            var actor = actors[i];
            var gameObject = (GameObject*)objects.GetObjectAddress(actor.ObjectIndex);
            if ((nint)gameObject != actor.Address || !gameObject->IsCharacter())
            {
                Remove(i, "the object slot changed");
                continue;
            }
            // 200 is tracked only while it holds a player character: the game hands slots out again at the same address.
            if (actor.ObjectIndex == GPoseIndices.Special && gameObject->ObjectKind != FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind.Pc)
            {
                Remove(i, "the object at 200 isn't a player character any more");
                continue;
            }
            try
            {
                actor.Refresh((Character*)gameObject, changes, log);
            }
            catch (Exception error)
            {
                refreshErrors.Fail(error, log);
            }
        }
    }

    /// <summary>
    /// The actor's character when it still sits at its index, else null. Framework thread only; the pointer is good
    /// for this tick.
    /// </summary>
    public Character* Validate(ActorPose actor)
    {
        var gameObject = (GameObject*)objects.GetObjectAddress(actor.ObjectIndex);
        return (nint)gameObject == actor.Address && gameObject->IsCharacter() ? (Character*)gameObject : null;
    }

    public ActorPose? Find(int objectIndex)
    {
        foreach (var actor in actors)
            if (actor.ObjectIndex == objectIndex)
                return actor;
        return null;
    }

    /// <summary>The tracked actor at <paramref name="address"/> when it still sits at its index, else null. Never follows the address otherwise.</summary>
    public ActorPose? FindAddress(nint address)
    {
        if (address == 0)
            return null;
        foreach (var actor in actors)
            if (actor.Address == address)
                return Validate(actor) != null ? actor : null;
        return null;
    }

    /// <summary>
    /// The address of the tracked actor <paramref name="id"/> names while it is still tracked at its index and address and still sits there,
    /// else 0. Framework thread only.
    /// </summary>
    public nint Resolve(ActorId id) => Find(id.ObjectIndex) is { } actor && actor.Address == id.Address && Validate(actor) != null ? actor.Address : 0;

    /// <summary>Drops every actor, as when GPose ends.</summary>
    public void Clear(string reason)
    {
        nameless.Clear();
        for (var i = actors.Count - 1; i >= 0; i--)
            Remove(i, reason);
    }

    private void TryAttach(int index, nint address, string source)
    {
        if (address == 0 || !GPoseIndices.InRange(index))
            return;
        var prop = IsProp?.Invoke(index, address) == true;
        if (Find(index) is { } existing)
        {
            if (!prop && existing.Address == address)
                return;
            Remove(actors.IndexOf(existing), "another object took its slot");
        }
        if (prop)
            return;
        var gameObject = (GameObject*)address;
        var reference = objects[index];
        if (reference == null || reference.Address != address)
            return;
        bool Tracks(bool named) => GPoseIndices.ShouldTrack(index, ((GameObject*)address)->IsCharacter(), reference.ObjectKind == ObjectKind.Ornament,
            reference.ObjectKind == ObjectKind.Pc, named, reference.ObjectKind is ObjectKind.Mount or ObjectKind.Companion);
        if (!Tracks(Named(gameObject)))
        {
            if (Tracks(true) && !nameless.Contains((index, address)))
                nameless.Add((index, address));
            return;
        }
        var kind = reference.ObjectKind.ToString();
        var actor = new ActorPose(index, address, reference.Name.TextValue, kind, source);
        var at = actors.FindIndex(other => other.ObjectIndex > index);
        actors.Insert(at < 0 ? actors.Count : at, actor);
        Version++;
        log.Information($"Tracking actor {index} ({kind}) from the {source}.");
        if (seenIndices.Add(index))
        {
            SeenIndicesText = string.Join(", ", seenIndices);
            log.Information($"GPose indices that have held actors: {SeenIndicesText} (tracked range {GPoseIndices.RangeText}).");
        }
    }

    private static bool Named(GameObject* gameObject) => gameObject->Name[0] != 0;

    private void Remove(int position, string reason)
    {
        var actor = actors[position];
        actors.RemoveAt(position);
        Version++;
        log.Information($"Stopped tracking actor {actor.ObjectIndex}: {reason}.");
        ActorRemoved?.Invoke(actor.ObjectIndex);
    }

    /// <summary>The object index holding <paramref name="address"/> in the GPose range, or -1. Never follows the address.</summary>
    private int IndexOf(nint address)
    {
        for (var index = GPoseIndices.Special; index <= GPoseIndices.Last; index++)
            if (objects.GetObjectAddress(index) == address)
                return index;
        return -1;
    }

    private void InitDetour(Character* character)
    {
        initHook!.OriginalDisposeSafe(character);
        try
        {
            InitHook.Record();
            created.Enqueue((nint)character);
        }
        catch (Exception error)
        {
            InitHook.Fail(error, log);
        }
    }

    private GameObject* DtorDetour(Character* character, byte freeFlags)
    {
        try
        {
            DtorHook.Record();
            destroyed.Enqueue(((nint)character, "destructor hook"));
        }
        catch (Exception error)
        {
            DtorHook.Fail(error, log);
        }
        return dtorHook!.OriginalDisposeSafe(character, freeFlags);
    }

    private void TerminateDetour(Character* character)
    {
        try
        {
            TerminateHook.Record();
            destroyed.Enqueue(((nint)character, "terminate hook"));
        }
        catch (Exception error)
        {
            TerminateHook.Fail(error, log);
        }
        terminateHook!.OriginalDisposeSafe(character);
    }

    public void Dispose()
    {
        initHook?.Dispose();
        dtorHook?.Dispose();
        terminateHook?.Dispose();
        InitHook.MarkDisposed();
        DtorHook.MarkDisposed();
        TerminateHook.MarkDisposed();
        actors.Clear();
    }
}
