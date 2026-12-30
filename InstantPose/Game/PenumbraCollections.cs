using Dalamud.Plugin;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace InstantPose.Game;

/// <summary>
/// The Penumbra calls a spawn makes (API 5: <c>GetCollectionForObject</c>, <c>SetCollectionForObject</c>, <c>GetCutsceneParentIndex</c>,
/// <c>SetCutsceneParentIndex</c> for a GPose Together stand-in),
/// and the collections a preset can pick (<c>GetCollections</c>), after Instant Edit's <c>Services/Actors/PartnerCollections.cs</c>. Nothing throws: without Penumbra each call answers as if nothing is
/// there (NotLoaded for <see cref="Assign"/>, an unknown parent, no collection), and any other error is logged and reported as a failure.
/// An assignment is saved by Penumbra, by the actor's name. An MCDF on our spawn (P7.9) uses Penumbra's temporary collections, which live only
/// in its memory (<c>CreateTemporaryCollection</c>, <c>AddTemporaryMod</c>, <c>AssignTemporaryCollection</c> forced, <c>DeleteTemporaryCollection</c>,
/// as Brio's <c>IPC/PenumbraService.cs</c> and Ktisis's <c>Interop/Ipc/PenumbraIpcProvider.cs</c> call them, GPL-3.0); a temporary mod goes
/// only on a temporary collection made here, never a permanent one, with one deliberate exception: the studio sets' files
/// (<see cref="StudioSets"/>) go on the Base (Default) collection (<see cref="Default"/>), the only one <c>bg/</c> paths resolve through. That
/// mod serves only new paths under <see cref="StudioPaths.Prefix"/> (never a game file), lives in Penumbra's memory only, and is removed when
/// the set is removed and on unload (<see cref="RemoveTemporaryMod"/>). Framework thread only.
/// </summary>
/// <param name="tracked">Whether the object at an index is a tracked actor: only those are asked for their resources (<see cref="ResourcePaths"/>).</param>
internal sealed class PenumbraCollections(IDalamudPluginInterface pi, IPluginLog log, Func<int, bool> tracked) : ISpawnCollections, ISpawnTemporaryCollections
{
    private const int BreakingVersion = 5;

    private readonly ApiVersion apiVersion = new(pi);
    private readonly GetCollectionForObject getCollection = new(pi);
    private readonly SetCollectionForObject setCollection = new(pi);
    private readonly GetCutsceneParentIndex getParent = new(pi);
    private readonly SetCutsceneParentIndex setParent = new(pi);
    private readonly GetCollections getCollections = new(pi);
    private readonly CreateTemporaryCollection createTemporary = new(pi);
    private readonly AddTemporaryMod addTemporaryMod = new(pi);
    private readonly AssignTemporaryCollection assignTemporary = new(pi);
    private readonly DeleteTemporaryCollection deleteTemporary = new(pi);

    public (AssignOutcome Outcome, Guid? Collection) CreateTemporary(string name)
    {
        try
        {
            var code = createTemporary.Invoke(ActorSpawns.McdfIdentity, name, out var id);
            return code == PenumbraApiEc.Success && id != Guid.Empty ? (new AssignOutcome(AssignStatus.Applied, (int)code), id) : (new AssignOutcome(AssignStatus.Failed, (int)code), null);
        }
        catch (IpcNotReadyError) { return (new AssignOutcome(AssignStatus.NotLoaded), null); }
        catch (Exception e)
        {
            log.Warning(e, "Could not make a Penumbra temporary collection.");
            return (new AssignOutcome(AssignStatus.Failed, -1), null);
        }
    }

    public AssignOutcome AddTemporaryMod(Guid collection, string tag, IReadOnlyDictionary<string, string> paths, string manipulations, int priority) =>
        Temporary(() => addTemporaryMod.Invoke(tag, collection, new Dictionary<string, string>(paths, StringComparer.Ordinal), manipulations, priority),
            $"add the temporary mod {tag}");

    /// <summary>Takes the temporary mod <paramref name="tag"/> off the collection (the studio sets' only; MCDF collections go whole).</summary>
    public AssignOutcome RemoveTemporaryMod(Guid collection, string tag, int priority) =>
        Temporary(() => (removeTemporaryMod ??= new RemoveTemporaryMod(pi)).Invoke(tag, collection, priority), $"remove the temporary mod {tag}");

    private RemoveTemporaryMod? removeTemporaryMod;

    /// <summary>
    /// Opens Penumbra's main window on its Mods tab (<c>OpenMainWindow</c>), for the Appearance window's Open Penumbra. It changes nothing, so the
    /// Allow switch doesn't gate it. Why it didn't open, or null.
    /// </summary>
    public string? OpenWindow()
    {
        try
        {
            var code = (openMainWindow ??= new OpenMainWindow(pi)).Invoke(TabType.Mods, string.Empty, string.Empty);
            return code == PenumbraApiEc.Success ? null : $"Penumbra didn't open its window ({code}).";
        }
        catch (IpcNotReadyError) { return "Penumbra isn't loaded."; }
        catch (Exception e)
        {
            log.Warning(e, "Could not open Penumbra's main window.");
            return $"Couldn't open Penumbra: {e.Message}";
        }
    }

    private OpenMainWindow? openMainWindow;

    /// <summary>
    /// The Base (Default) collection's id, through which Penumbra resolves every <c>bg/</c> path: <see cref="Guid.Empty"/> when it is set to
    /// None (Penumbra's empty collection), null without Penumbra or when it can't be read.
    /// </summary>
    public Guid? Default()
    {
        if (!Available)
            return null;
        try { return (getByType ??= new GetCollection(pi)).Invoke(ApiCollectionType.Default) is { } found ? found.Id : null; }
        catch (IpcNotReadyError) { return null; }
        catch (Exception e)
        {
            log.Warning(e, "Could not read Penumbra's Base collection.");
            return null;
        }
    }

    private GetCollection? getByType;

    public AssignOutcome AssignTemporary(Guid collection, int objectIndex) =>
        Temporary(() => assignTemporary.Invoke(collection, objectIndex, true), $"put a temporary collection on object {objectIndex}");

    // A prop has its own generated identity. Never displace an existing assignment in case of a name collision.
    public AssignOutcome AssignProp(Guid collection, int objectIndex) =>
        Temporary(() => assignTemporary.Invoke(collection, objectIndex, false), $"put a prop collection on object {objectIndex}");

    public AssignOutcome DeleteTemporary(Guid collection) => Temporary(() => deleteTemporary.Invoke(collection), "delete a temporary collection");

    /// <summary>A temporary collection call's answer with Penumbra's raw code.</summary>
    private AssignOutcome Temporary(Func<PenumbraApiEc> call, string what)
    {
        try
        {
            var code = call();
            return code switch
            {
                PenumbraApiEc.Success or PenumbraApiEc.NothingChanged => new AssignOutcome(AssignStatus.Applied, (int)code),
                PenumbraApiEc.CollectionMissing => new AssignOutcome(AssignStatus.Missing, (int)code),
                _ => new AssignOutcome(AssignStatus.Failed, (int)code),
            };
        }
        catch (IpcNotReadyError) { return new AssignOutcome(AssignStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not {what} in Penumbra.");
            return new AssignOutcome(AssignStatus.Failed, -1);
        }
    }

    // The version gate's answer, kept a second (P8.7a).
    // Made at the first read (a field initializer can't name this instance's members).
    private ShortCache<bool>? available;

    /// <summary>Whether Penumbra is loaded with the breaking version this reads, read again after a second or after <see cref="Recheck"/>.</summary>
    public bool Available => (available ??= new ShortCache<bool>(ReadAvailable, () => Environment.TickCount64, PosingPlugins.CacheMilliseconds)).Value;

    /// <summary>The next <see cref="Available"/> asks Penumbra again (its Initialized and Disposed events, Dalamud's plugin list changing); any thread.</summary>
    public void Recheck() => available?.Invalidate();

    private bool ReadAvailable()
    {
        try { return apiVersion.Invoke().Breaking == BreakingVersion; }
        catch (IpcNotReadyError) { return false; }
        catch (Exception e)
        {
            log.Warning(e, "Could not check whether Penumbra is available.");
            return false;
        }
    }

    /// <summary>The collections, by name; empty without Penumbra.</summary>
    public IReadOnlyList<PartnerLink> List()
    {
        if (!Available)
            return [];
        try { return [.. getCollections.Invoke().Select(pair => new PartnerLink(pair.Key, pair.Value)).OrderBy(link => link.Name, StringComparer.OrdinalIgnoreCase)]; }
        catch (IpcNotReadyError) { return []; }
        catch (Exception e)
        {
            log.Warning(e, "Could not list Penumbra's collections.");
            return [];
        }
    }

    public int ParentOf(int objectIndex)
    {
        try { return getParent.Invoke(objectIndex); }
        catch (IpcNotReadyError) { return int.MinValue; }
        catch (Exception e)
        {
            log.Warning(e, $"Could not read Penumbra's parent of object {objectIndex}.");
            return int.MinValue;
        }
    }

    public AssignOutcome SetParent(int objectIndex, int parentIndex)
    {
        try
        {
            var code = setParent.Invoke(objectIndex, parentIndex);
            return code is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged
                ? new AssignOutcome(AssignStatus.Applied, (int)code)
                : new AssignOutcome(AssignStatus.Failed, (int)code);
        }
        catch (IpcNotReadyError) { return new AssignOutcome(AssignStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not set Penumbra's parent of object {objectIndex} to {parentIndex}.");
            return new AssignOutcome(AssignStatus.Failed, -1);
        }
    }

    public CollectionInfo? Current(int objectIndex)
    {
        try
        {
            var (valid, individual, (id, name)) = getCollection.Invoke(objectIndex);
            return valid ? new CollectionInfo(individual, id, name ?? string.Empty) : null;
        }
        catch (IpcNotReadyError) { return null; }
        catch (Exception e)
        {
            log.Warning(e, $"Could not read Penumbra's collection of object {objectIndex}.");
            return null;
        }
    }

    /// <summary>
    /// The file <paramref name="collection"/>, the collection of the actor at <paramref name="objectIndex"/>, loads for <paramref name="gamePath"/>
    /// (a path on disk, or a game path), for the Animation window's skeleton check, after Instant Edit's
    /// <c>Services/PenumbraMods/AnimationModService.cs</c> (<c>ResolveAnimationPathOnFramework</c>): <c>ResolvePath</c> in the collection,
    /// and through the actor when Penumbra doesn't know the collection by id (a temporary one). Throws <see cref="IOException"/> when it can't
    /// be told.
    /// </summary>
    public string Resolve(Guid collection, int objectIndex, string gamePath)
    {
        try
        {
            var code = (resolvePath ??= new ResolvePath(pi)).Invoke(collection, gamePath, out var resolved);
            if (code == PenumbraApiEc.CollectionMissing &&
                (resolveThroughObject ??= new ResolveGameObjectPath(pi)).Invoke(gamePath, objectIndex) is { Length: > 0 } through &&
                !string.IsNullOrWhiteSpace(through))
                return through;
            if (code != PenumbraApiEc.Success || string.IsNullOrWhiteSpace(resolved))
                throw new IOException($"Penumbra could not resolve {gamePath} ({code}).");
            return resolved;
        }
        catch (IpcNotReadyError e)
        {
            throw new IOException("Penumbra isn't ready.", e);
        }
    }

    private ResolvePath? resolvePath;
    private ResolveGameObjectPath? resolveThroughObject;

    /// <summary>
    /// The resources the actor at <paramref name="objectIndex"/> has loaded, each file (a disk path for a mod's redirect, else a game path) with
    /// the game paths it was loaded under (<c>GetGameObjectResourcePaths</c>), for the body surface to tell which race a mod's model was made
    /// for, as Instant Edit's look picker does. Null without Penumbra, when it can't be read, and for an object that isn't a tracked actor:
    /// Penumbra fails on other plugins' nameless ones.
    /// </summary>
    public IReadOnlyDictionary<string, HashSet<string>>? ResourcePaths(ushort objectIndex)
    {
        if (!tracked(objectIndex))
            return null;
        try { return (resourcePaths ??= new GetGameObjectResourcePaths(pi)).Invoke(objectIndex) is [{ } paths, ..] ? paths : null; }
        catch (IpcNotReadyError) { return null; }
        catch (Exception e)
        {
            log.Warning(e, $"Could not read Penumbra's resources of object {objectIndex}.");
            return null;
        }
    }

    private GetGameObjectResourcePaths? resourcePaths;

    public AssignOutcome Assign(int objectIndex, Guid? collection, bool allowCreate, bool allowDelete)
    {
        try { return Outcome(setCollection.Invoke(objectIndex, collection, allowCreate, allowDelete).Item1); }
        catch (IpcNotReadyError) { return new AssignOutcome(AssignStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not set Penumbra's collection of object {objectIndex}.");
            return new AssignOutcome(AssignStatus.Failed, -1);
        }
    }

    /// <summary>What Penumbra's answer to an assignment means (Instant Edit's <c>PartnerCollections.Outcome</c>).</summary>
    private static AssignOutcome Outcome(PenumbraApiEc code) => code switch
    {
        PenumbraApiEc.Success or PenumbraApiEc.NothingChanged => new AssignOutcome(AssignStatus.Applied),
        PenumbraApiEc.CollectionMissing => new AssignOutcome(AssignStatus.Missing),
        _ => new AssignOutcome(AssignStatus.Failed, (int)code),
    };
}
