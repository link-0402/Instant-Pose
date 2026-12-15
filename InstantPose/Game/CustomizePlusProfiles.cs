using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;

namespace InstantPose.Game;

/// <summary>
/// The Customize+ calls a spawn makes, after Instant Edit's <c>Services/CustomizePlusProfiles.cs</c> (IPC major 6): the source's active
/// profile read by object index (<c>GetActiveProfileIdOnCharacter</c>, then <c>GetByUniqueId</c>, as Brio's
/// <c>IPC/CustomizePlusService.cs</c> <c>GetActiveProfile</c> does, GPL-3.0), put on the spawn by object index as a
/// temporary profile, which Customize+ never saves (<c>SetTemporaryProfileOnCharacter</c>), and removed by its id at the delete
/// (<c>DeleteTemporaryProfileByUniqueId</c>). Customize+ keys a temporary profile by the actor's identity (a spawn's player name), so
/// <see cref="Clear"/> removes one left on a spawn's name before it is drawn. A preset's profile, Instant Edit's
/// <c>Services/CustomizePlusProfiles.cs</c>: the profiles listed (<c>GetList</c>) and one read by its id (<c>GetByUniqueId</c>) to put on as a
/// temporary profile. Nothing throws: without Customize+ each call answers
/// NotLoaded, and any other error is logged and reported as a failure. The Appearance window's profile panel (P7.8, <see cref="ActorLinks"/>)
/// uses the same calls: a profile read by its id, put on as a temporary one and removed by its id. Framework thread only: Customize+ reads the object table.
/// </summary>
internal sealed class CustomizePlusProfiles : ISpawnProfiles, ILinkProfiles
{
    // Customize+ 2.x's IPC; a new breaking version may change these calls.
    private const int ApiVersion = 6;

    // Customize+'s ErrorCode.
    private const int Success = 0, InvalidCharacter = 1, ProfileNotFound = 3;

    private readonly IPluginLog log;
    private readonly ICallGateSubscriber<(int, int)> apiVersion;
    private readonly ICallGateSubscriber<ushort, (int, Guid?)> activeProfile;
    private readonly ICallGateSubscriber<Guid, (int, string?)> profileJson;
    private readonly ICallGateSubscriber<ushort, string, (int, Guid?)> setTemporaryProfile;
    private readonly ICallGateSubscriber<Guid, int> deleteTemporaryProfile;
    private readonly ICallGateSubscriber<ushort, int> deleteTemporaryProfileOn;
    private readonly ICallGateSubscriber<IList<(Guid, string, string, List<(string, ushort, byte, ushort)>, int, bool)>> profileList;

    public CustomizePlusProfiles(IDalamudPluginInterface pi, IPluginLog log)
    {
        this.log = log;
        profileList = pi.GetIpcSubscriber<IList<(Guid, string, string, List<(string, ushort, byte, ushort)>, int, bool)>>("CustomizePlus.Profile.GetList");
        apiVersion = pi.GetIpcSubscriber<(int, int)>("CustomizePlus.General.GetApiVersion");
        activeProfile = pi.GetIpcSubscriber<ushort, (int, Guid?)>("CustomizePlus.Profile.GetActiveProfileIdOnCharacter");
        profileJson = pi.GetIpcSubscriber<Guid, (int, string?)>("CustomizePlus.Profile.GetByUniqueId");
        setTemporaryProfile = pi.GetIpcSubscriber<ushort, string, (int, Guid?)>("CustomizePlus.Profile.SetTemporaryProfileOnCharacter");
        deleteTemporaryProfile = pi.GetIpcSubscriber<Guid, int>("CustomizePlus.Profile.DeleteTemporaryProfileByUniqueId");
        deleteTemporaryProfileOn = pi.GetIpcSubscriber<ushort, int>("CustomizePlus.Profile.DeleteTemporaryProfileOnCharacter");
        available = new ShortCache<bool>(ReadAvailable, () => Environment.TickCount64, PosingPlugins.CacheMilliseconds);
    }

    // The version gate's answer, kept a second (P8.7a).
    private readonly ShortCache<bool> available;

    /// <summary>Whether Customize+ is loaded with an IPC version this reads, read again after a second or after <see cref="Recheck"/>.</summary>
    public bool Available => available.Value;

    /// <summary>
    /// The next <see cref="Available"/> asks Customize+ again. Customize+ 2.2 has no Initialized or Disposed gate, so Dalamud's plugin list
    /// changing calls this; any thread.
    /// </summary>
    public void Recheck() => available.Invalidate();

    private bool ReadAvailable()
    {
        try { return apiVersion.HasFunction && apiVersion.InvokeFunc().Item1 == ApiVersion; }
        catch (IpcNotReadyError) { return false; }
        catch (Exception e)
        {
            log.Warning(e, "Could not read Customize+'s IPC version.");
            return false;
        }
    }

    /// <summary>The object's active profile, as JSON; Nothing for an object with none (or that isn't a character).</summary>
    public (LinkOutcome Outcome, string? Profile) Read(int objectIndex)
    {
        try
        {
            var (found, id) = activeProfile.InvokeFunc((ushort)objectIndex);
            if (found is ProfileNotFound or InvalidCharacter || found == Success && id == null)
                return (new LinkOutcome(LinkStatus.Nothing), null);
            if (found != Success)
                return (new LinkOutcome(LinkStatus.Failed, found), null);
            var (read, json) = profileJson.InvokeFunc(id!.Value);
            if (read == ProfileNotFound)
                return (new LinkOutcome(LinkStatus.Nothing), null);
            return read == Success && json is { Length: > 0 } ? (new LinkOutcome(LinkStatus.Done), json) : (new LinkOutcome(LinkStatus.Failed, read), null);
        }
        catch (IpcNotReadyError) { return (new LinkOutcome(LinkStatus.NotLoaded), null); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not read object {objectIndex}'s Customize+ profile.");
            return (new LinkOutcome(LinkStatus.Failed, -1), null);
        }
    }

    /// <summary>The saved profiles, by name; empty without Customize+.</summary>
    public IReadOnlyList<PartnerLink> List()
    {
        if (!Available)
            return [];
        try { return [.. profileList.InvokeFunc().Select(entry => new PartnerLink(entry.Item1, entry.Item2)).OrderBy(link => link.Name, StringComparer.OrdinalIgnoreCase)]; }
        catch (IpcNotReadyError) { return []; }
        catch (Exception e)
        {
            log.Warning(e, "Could not list Customize+'s profiles.");
            return [];
        }
    }

    public (LinkOutcome Outcome, string? Profile) ReadProfile(Guid profile)
    {
        try
        {
            var (read, json) = profileJson.InvokeFunc(profile);
            if (read == ProfileNotFound)
                return (new LinkOutcome(LinkStatus.Missing, read), null);
            return read == Success && json is { Length: > 0 } ? (new LinkOutcome(LinkStatus.Done), json) : (new LinkOutcome(LinkStatus.Failed, read), null);
        }
        catch (IpcNotReadyError) { return (new LinkOutcome(LinkStatus.NotLoaded), null); }
        catch (Exception e)
        {
            log.Warning(e, "Could not read a Customize+ profile.");
            return (new LinkOutcome(LinkStatus.Failed, -1), null);
        }
    }

    public (LinkOutcome Outcome, Guid? Temporary) Apply(int objectIndex, string profile)
    {
        try
        {
            var (result, temporary) = setTemporaryProfile.InvokeFunc((ushort)objectIndex, profile);
            if (result != Success)
                return (new LinkOutcome(LinkStatus.Failed, result), null);
            return temporary is { } id ? (new LinkOutcome(LinkStatus.Done), id) : (new LinkOutcome(LinkStatus.Failed, -1), null);
        }
        catch (IpcNotReadyError) { return (new LinkOutcome(LinkStatus.NotLoaded), null); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not put a Customize+ profile on object {objectIndex}.");
            return (new LinkOutcome(LinkStatus.Failed, -1), null);
        }
    }

    public LinkOutcome Remove(Guid temporary)
    {
        try { return Outcome(deleteTemporaryProfile.InvokeFunc(temporary)); }
        // Customize+ never saves temporary profiles, so without it there is nothing to remove.
        catch (IpcNotReadyError) { return new LinkOutcome(LinkStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, "Could not remove a spawn's temporary Customize+ profile.");
            return new LinkOutcome(LinkStatus.Failed, -1);
        }
    }

    public LinkOutcome Clear(int objectIndex)
    {
        try { return Outcome(deleteTemporaryProfileOn.InvokeFunc((ushort)objectIndex)); }
        catch (IpcNotReadyError) { return new LinkOutcome(LinkStatus.NotLoaded); }
        catch (Exception e)
        {
            log.Warning(e, $"Could not remove object {objectIndex}'s temporary Customize+ profile.");
            return new LinkOutcome(LinkStatus.Failed, -1);
        }
    }

    private static LinkOutcome Outcome(int code) => code switch
    {
        Success => new LinkOutcome(LinkStatus.Done),
        ProfileNotFound => new LinkOutcome(LinkStatus.Nothing),
        _ => new LinkOutcome(LinkStatus.Failed, code),
    };
}
