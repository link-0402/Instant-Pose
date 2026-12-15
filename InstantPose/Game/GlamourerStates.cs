using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;

namespace InstantPose.Game;

/// <summary>
/// The Glamourer calls a spawn makes, after Instant Edit's <c>Services/GlamourerIpc.cs</c>: the source's state read by object index
/// (<c>GetStateBase64</c>), put on the spawn by object index without the Lock flag (<c>ApplyState</c>), so Glamourer's Actors tab can still
/// edit it, and dropped by name at the delete (<c>DeletePlayerState</c>). Glamourer keys a state by the actor's identity, which for a spawn
/// that is its own Penumbra parent is a player: its name and home world. The state outlives the actor in Glamourer's memory and is put on
/// the next actor of that identity when it is drawn, so it is dropped rather than reverted. The copy, a state read and applied without a
/// lock so the user can still edit it, is Ktisis's <c>Interop/Ipc/GlamourerIpcProvider.cs</c> (<c>CopyState</c>, GPL-3.0). A preset's
/// design, Instant Edit's <c>Services/GlamourerIpc.cs</c>: the designs listed (<c>GetDesignList.V2</c>) and one put on an object by its id
/// without the Lock flag (<c>ApplyDesign</c>), dropped by name at the delete as a state is. Gates and
/// argument types as Glamourer.Api 2.8.2 declares them. The Appearance window's panels and route (P7.8, <see cref="ActorLinks"/>): a design, a
/// state put back and a meta state, each applied once (Glamourer.Api's <c>ApplyFlagEx.DesignDefault</c>, Once with equipment and
/// customization, as Brio's <c>IPC/GlamourerService.cs</c> applies a design, GPL-3.0) and never locked; a state put back by the player's name
/// (<c>ApplyStateName</c>, which Glamourer runs only on states it holds already, any world) once no actor of the record is left.
/// Nothing throws: without Glamourer each call answers NotLoaded, and any other error is logged and reported as a failure.
/// Framework thread only.
/// </summary>
internal sealed class GlamourerStates : ISpawnLooks, ILinkLooks
{
    /// <summary>The key Instant Pose's calls pass ("IPOS"). Nothing is ever locked under it.</summary>
    public const uint Key = 0x49504F53;

    // Glamourer's IPC major version 1 (Glamourer.ApiVersion.V2); a new major version may change these calls.
    private const int ApiMajor = 1;
    // ApplyFlag: Equipment 2, Customization 4 (no Once 1, no Lock 8).
    private const ulong ApplyFlags = 6;
    // ApplyFlag: Once 1, Equipment 2, Customization 4 (no Lock 8): the panels' and the route's changes. Glamourer 1.7.1.3's apply helpers
    // (StateApi and DesignsApi ApplyDesign) record Once as IpcManual, a manual change; without it IpcFixed, which holds against the game's
    // own changes. SetMetaState records Manual whatever the flags, which then only decide the lock.
    private const ulong OnceFlags = 7;
    // DeletePlayerState's world: every world.
    private const ushort AnyWorld = ushort.MaxValue;

    // GlamourerApiEc.
    private const int Success = 0, NothingDone = 1, ActorNotFound = 2, ActorNotHuman = 3, DesignNotFound = 4, InvalidKey = 6;

    private readonly IPluginLog log;
    private readonly ICallGateSubscriber<(int, int)> apiVersion;
    private readonly ICallGateSubscriber<int, uint, (int, string?)> getState;
    private readonly ICallGateSubscriber<object, int, uint, ulong, int> applyState;
    private readonly ICallGateSubscriber<string, ushort, uint, int> deleteState;
    private readonly ICallGateSubscriber<Dictionary<Guid, string>> designList;
    private readonly ICallGateSubscriber<Guid, int, uint, ulong, int> applyDesign;
    private readonly ICallGateSubscriber<object, string, uint, ulong, int> applyStateName;
    private readonly ICallGateSubscriber<int, ulong, bool, uint, ulong, int> setMetaState;

    public GlamourerStates(IDalamudPluginInterface pi, IPluginLog log)
    {
        applyStateName = pi.GetIpcSubscriber<object, string, uint, ulong, int>("Glamourer.ApplyStateName");
        setMetaState = pi.GetIpcSubscriber<int, ulong, bool, uint, ulong, int>("Glamourer.SetMetaState");
        this.log = log;
        apiVersion = pi.GetIpcSubscriber<(int, int)>("Glamourer.ApiVersion.V2");
        getState = pi.GetIpcSubscriber<int, uint, (int, string?)>("Glamourer.GetStateBase64");
        applyState = pi.GetIpcSubscriber<object, int, uint, ulong, int>("Glamourer.ApplyState");
        deleteState = pi.GetIpcSubscriber<string, ushort, uint, int>("Glamourer.DeletePlayerState");
        designList = pi.GetIpcSubscriber<Dictionary<Guid, string>>("Glamourer.GetDesignList.V2");
        applyDesign = pi.GetIpcSubscriber<Guid, int, uint, ulong, int>("Glamourer.ApplyDesign");
        available = new ShortCache<bool>(ReadAvailable, () => Environment.TickCount64, PosingPlugins.CacheMilliseconds);
    }

    // The version gate's answer, kept a second (P8.7a): a panel drawing many rows asked it many times a frame.
    private readonly ShortCache<bool> available;

    /// <summary>Whether Glamourer is loaded with an IPC version this reads, read again after a second or after <see cref="Recheck"/>.</summary>
    public bool Available => available.Value;

    /// <summary>The next <see cref="Available"/> asks Glamourer again (its Initialized and Disposed events, Dalamud's plugin list changing); any thread.</summary>
    public void Recheck() => available.Invalidate();

    private bool ReadAvailable()
    {
        try { return apiVersion.HasFunction && apiVersion.InvokeFunc().Item1 == ApiMajor; }
        catch (IpcNotReadyError) { return false; }
        catch (Exception e)
        {
            log.Warning(e, "Could not read Glamourer's IPC version.");
            return false;
        }
    }

    /// <summary>
    /// The object's state. Glamourer makes one from the actor when it has none, so any human actor it identifies has one; an actor it can't
    /// identify, or one that isn't human, is Nothing.
    /// </summary>
    public (LinkOutcome Outcome, string? State) Read(int objectIndex)
    {
        try
        {
            var (code, state) = getState.InvokeFunc(objectIndex, Key);
            return code switch
            {
                Success when state is { Length: > 0 } => (new LinkOutcome(LinkStatus.Done), state),
                Success or ActorNotFound or ActorNotHuman => (new LinkOutcome(LinkStatus.Nothing), null),
                _ => (Outcome(code), null),
            };
        }
        catch (IpcNotReadyError) { return (new LinkOutcome(LinkStatus.NotLoaded), null); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not read object {objectIndex}'s Glamourer state.");
            return (new LinkOutcome(LinkStatus.Failed, -1), null);
        }
    }

    public LinkOutcome Apply(int objectIndex, string state)
    {
        try { return Outcome(applyState.InvokeFunc(state, objectIndex, Key, ApplyFlags)); }
        catch (IpcNotReadyError) { return new LinkOutcome(LinkStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not apply a Glamourer state to object {objectIndex}.");
            return new LinkOutcome(LinkStatus.Failed, -1);
        }
    }

    /// <summary>The saved designs, by name; empty without Glamourer.</summary>
    public IReadOnlyList<PartnerLink> Designs()
    {
        if (!Available)
            return [];
        try { return [.. designList.InvokeFunc().Select(pair => new PartnerLink(pair.Key, pair.Value)).OrderBy(link => link.Name, StringComparer.OrdinalIgnoreCase)]; }
        catch (IpcNotReadyError) { return []; }
        catch (Exception e)
        {
            log.Warning(e, "Could not list Glamourer's designs.");
            return [];
        }
    }

    /// <summary>Applies the design without locking it. Nothing done counts as applied, as Instant Edit's <c>GlamourerIpc.Outcome</c> has it.</summary>
    public LinkOutcome ApplyDesign(int objectIndex, Guid design)
    {
        try
        {
            return applyDesign.InvokeFunc(design, objectIndex, Key, ApplyFlags) switch
            {
                NothingDone => new LinkOutcome(LinkStatus.Done),
                DesignNotFound => new LinkOutcome(LinkStatus.Missing, DesignNotFound),
                var code => Outcome(code),
            };
        }
        catch (IpcNotReadyError) { return new LinkOutcome(LinkStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not apply a Glamourer design to object {objectIndex}.");
            return new LinkOutcome(LinkStatus.Failed, -1);
        }
    }

    /// <summary>
    /// Removes Glamourer's state of every player of the name (Glamourer ignores the world here); touches no actor. A real player nearby who
    /// has a spawn's name ("Pose One") loses their Glamourer state too, which Glamourer then rebuilds from the game.
    /// </summary>
    public LinkOutcome Forget(string name)
    {
        try { return Outcome(deleteState.InvokeFunc(name, AnyWorld, Key)); }
        // Glamourer keeps its states in memory only, so without it there is nothing left to drop.
        catch (IpcNotReadyError) { return new LinkOutcome(LinkStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not drop Glamourer's state of {name}.");
            return new LinkOutcome(LinkStatus.Failed, -1);
        }
    }

    public LinkOutcome ApplyDesignOnce(int objectIndex, Guid design)
    {
        try
        {
            var code = applyDesign.InvokeFunc(design, objectIndex, Key, OnceFlags);
            return code == DesignNotFound ? new LinkOutcome(LinkStatus.Missing, code) : Outcome(code);
        }
        catch (IpcNotReadyError) { return new LinkOutcome(LinkStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not apply a Glamourer design to object {objectIndex}.");
            return new LinkOutcome(LinkStatus.Failed, -1);
        }
    }

    public LinkOutcome Restore(int objectIndex, string state)
    {
        try { return Outcome(applyState.InvokeFunc(state, objectIndex, Key, OnceFlags)); }
        catch (IpcNotReadyError) { return new LinkOutcome(LinkStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not put object {objectIndex}'s Glamourer state back.");
            return new LinkOutcome(LinkStatus.Failed, -1);
        }
    }

    public LinkOutcome RestoreByName(string name, string state)
    {
        try { return Outcome(applyStateName.InvokeFunc(state, name, Key, OnceFlags)); }
        catch (IpcNotReadyError) { return new LinkOutcome(LinkStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not put {name}'s Glamourer state back.");
            return new LinkOutcome(LinkStatus.Failed, -1);
        }
    }

    public LinkOutcome SetMeta(int objectIndex, ulong flag, bool value)
    {
        try { return Outcome(setMetaState.InvokeFunc(objectIndex, flag, value, Key, OnceFlags)); }
        catch (IpcNotReadyError) { return new LinkOutcome(LinkStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not set a Glamourer meta state on object {objectIndex}.");
            return new LinkOutcome(LinkStatus.Failed, -1);
        }
    }

    private static LinkOutcome Outcome(int code) => code switch
    {
        Success => new LinkOutcome(LinkStatus.Done),
        NothingDone => new LinkOutcome(LinkStatus.Nothing),
        InvalidKey => new LinkOutcome(LinkStatus.Locked, code),
        _ => new LinkOutcome(LinkStatus.Failed, code),
    };
}
