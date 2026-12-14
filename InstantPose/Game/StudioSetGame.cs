using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using PenumbraInitialized = Penumbra.Api.IpcSubscribers.Initialized;

namespace InstantPose.Game;

/// <summary>
/// The game and Penumbra calls behind <see cref="StudioSets"/>, after Brio's world objects (<c>Game/WorldObjects/Objects/BGOObject.cs</c> and
/// <c>Game/WorldObjects/Interop/BgObjectEx.cs</c>, GPL-3.0), as the Bridge spike of 2026-12-14 measured them (the vault's World Object
/// Spawning): a piece is <c>BgObject.Create(path, "", null)</c>, which makes it a direct child of the world, its position, rotation and scale
/// written at once (before its model has loaded, which is enough) and <c>NotifyTransformChanged</c> called; it is destroyed by
/// <c>CleanupRender</c> then <c>Dtor(1)</c>. Only our own model paths are ever made (<see cref="StudioPaths.IsOwn"/>, checked here again).
/// There is no object table for these, so an address is touched only while this game made it, the world's child list still holds it (walked
/// from the world once a frame, and again for every destroy, without reading our address first), and its virtual table and model handle pointer are the ones it had at the
/// create (addresses are handed out again). The files are served from a temporary mod on Penumbra's Base collection
/// (<see cref="PenumbraCollections.Default"/>); Penumbra's Initialized event marks a restart, which took the mod with it. Framework thread only,
/// but for that event.
/// </summary>
internal sealed unsafe class StudioSetGame : IStudioGame, IDisposable
{
    // A guard on the world's child list walk, far past any scene's size.
    private const int MaxWorldChildren = 1 << 16;

    private readonly PenumbraCollections collections;
    private readonly PluginSwitches switches;
    private readonly Func<bool> gposing;
    private readonly Func<bool> unloading;
    private readonly Func<long> frame;
    private readonly IPluginLog log;
    private readonly IDisposable initialized;
    private volatile bool restarted;

    // Each piece this game made, by address, with the virtual table and model handle it had at the create.
    private readonly Dictionary<nint, (nint Table, nint Handle)> made = [];
    // The world's children as walked in one frame, and that frame; dropped by every create and destroy.
    private HashSet<nint>? children;
    private long childrenFrame = -1;

    public StudioSetGame(IDalamudPluginInterface pi, PenumbraCollections collections, PluginSwitches switches, Func<bool> gposing, Func<bool> unloading,
        Func<long> frame, IPluginLog log)
    {
        this.collections = collections;
        this.switches = switches;
        this.gposing = gposing;
        this.unloading = unloading;
        this.frame = frame;
        this.log = log;
        initialized = PenumbraInitialized.Subscriber(pi, () => restarted = true);
    }

    public bool InGPose => gposing();

    public bool Unloading => unloading();

    public string? PenumbraProblem =>
        !collections.Available ? "Penumbra isn't loaded, so studio sets can't be placed."
        : switches.Allowed(LinkPlugin.Penumbra) ? null
        : PluginSwitches.Off(LinkPlugin.Penumbra);

    public Guid? DefaultCollection() => collections.Default();

    public bool TakeRestarted()
    {
        var was = restarted;
        restarted = false;
        return was;
    }

    public string? AddFiles(Guid collection, IReadOnlyDictionary<string, string> files)
    {
        // Only our own new paths: nothing the game ships is ever replaced.
        if (files.Keys.FirstOrDefault(path => !StudioPaths.IsOwn(path)) is { } foreign)
            return $"{foreign} isn't a studio path.";
        var outcome = collections.AddTemporaryMod(collection, StudioSets.ModTag, files, string.Empty, 0);
        return outcome.Status == AssignStatus.Applied ? null : $"Penumbra didn't take the studio files ({outcome.Status}, {outcome.Code}).";
    }

    public string? RemoveFiles(Guid collection)
    {
        // Gone with its collection, or with Penumbra (its temporary mods go when it unloads): nothing left to take off.
        var outcome = collections.RemoveTemporaryMod(collection, StudioSets.ModTag, 0);
        return outcome.Status is AssignStatus.Applied or AssignStatus.Missing or AssignStatus.NotLoaded ? null
            : $"Penumbra refused ({outcome.Status}, {outcome.Code}).";
    }

    public (nint Address, string? Problem) Create(string gamePath, StudioPlacement placement)
    {
        // The crash trap: never a path that isn't one of our own bg-format models.
        if (!StudioPaths.IsOwn(gamePath, model: true))
            return (0, $"{gamePath} isn't a studio model path.");
        if (World.Instance() == null)
            return (0, "The game world isn't ready.");
        var piece = BgObject.Create(gamePath, string.Empty, null);
        if (piece == null)
            return (0, $"The game couldn't make {gamePath}.");
        var address = (nint)piece;
        made[address] = (*(nint*)piece, (nint)piece->ModelResourceHandle);
        children = null;
        try
        {
            Place(piece, placement);
            // A piece the world's child list doesn't hold would read as gone and be forgotten while still drawn: refused instead.
            if (!Children().Contains(address))
                throw new InvalidOperationException("the world's child list doesn't hold the new piece");
            return (address, null);
        }
        catch (Exception e)
        {
            log.Warning(e, $"Studio piece create failed: {gamePath}");
            made.Remove(address);
            Free(piece);
            return (0, $"Couldn't place {gamePath}.");
        }
    }

    public bool Alive(nint address) =>
        made.TryGetValue(address, out var kept) && Children().Contains(address) && *(nint*)address == kept.Table
        && (nint)((BgObject*)address)->ModelResourceHandle == kept.Handle;

    public void Destroy(nint address)
    {
        // The world walked again first: a zone change or logout runs inline in a game hook, in a frame whose walk may be from before it.
        children = null;
        if (!Alive(address))
        {
            // Gone already, or no longer the piece we made: only forgotten.
            made.Remove(address);
            return;
        }
        made.Remove(address);
        children = null;
        Free((BgObject*)address);
    }

    public void Forget(nint address)
    {
        made.Remove(address);
        children = null;
    }

    public StudioObjectRead Read(nint address)
    {
        if (!Alive(address))
            return default;
        var piece = (BgObject*)address;
        var handle = piece->ModelResourceHandle;
        return new StudioObjectRead(true, handle != null ? (byte)handle->LoadState : (byte)0, piece->LoadState, piece->Position);
    }

    /// <summary>Whether this game made the address and hasn't destroyed it (for the Bridge).</summary>
    public bool Made(nint address) => made.ContainsKey(address);

    /// <summary>Whether the world's child list holds this game's piece at the address this frame (for the Bridge).</summary>
    public bool InWorld(nint address) => Children().Contains(address);

    private static void Place(BgObject* piece, StudioPlacement placement)
    {
        piece->Position = placement.Position;
        piece->Rotation = placement.Rotation;
        piece->Scale = placement.Scale;
        piece->NotifyTransformChanged();
    }

    private void Free(BgObject* piece)
    {
        try
        {
            piece->CleanupRender();
            piece->Dtor(1);
        }
        catch (Exception e)
        {
            log.Warning(e, "Studio piece destroy failed");
        }
    }

    /// <summary>Which of this game's pieces the world's children hold (a ring, as <c>PropGame</c> walks it), read once a frame; the walk stops once every piece is found.</summary>
    private HashSet<nint> Children()
    {
        var now = frame();
        if (children != null && childrenFrame == now)
            return children;
        var found = new HashSet<nint>();
        var world = World.Instance();
        if (world != null && made.Count > 0)
        {
            var first = world->ChildObject;
            var cursor = first;
            for (var count = 0; cursor != null && count < MaxWorldChildren && found.Count < made.Count; count++)
            {
                if (made.ContainsKey((nint)cursor))
                    found.Add((nint)cursor);
                cursor = cursor->NextSiblingObject;
                if (cursor == first)
                    break;
            }
        }
        childrenFrame = now;
        return children = found;
    }

    public void Dispose() => initialized.Dispose();
}

/// <summary>The studio set's lights through the light list: <see cref="LightList.Load"/> (marked as the set's) and <see cref="LightList.Delete"/>.</summary>
internal sealed class StudioLights(LightList list) : IStudioLights
{
    public (int? Id, string? Problem) Make(LightValues values, string label)
    {
        var (light, problem) = list.Load(values, true, label, studio: true);
        return (light?.Id, problem);
    }

    public bool Exists(int id) => list.Find(id) != null;

    public void Delete(int id)
    {
        if (list.Find(id) != null)
            list.Delete(id);
    }
}
