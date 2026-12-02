using Dalamud.Plugin;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace InstantPose.Game;

/// <summary>
/// The Penumbra calls a spawn makes (API 5: <c>GetCollectionForObject</c>, <c>SetCollectionForObject</c>, <c>GetCutsceneParentIndex</c>),
/// and the collections a preset can pick (<c>GetCollections</c>), after Instant Edit's <c>Services/Actors/PartnerCollections.cs</c>. Nothing throws: without Penumbra each call answers as if nothing is
/// there (NotLoaded for <see cref="Assign"/>, an unknown parent, no collection), and any other error is logged and reported as a failure.
/// An assignment is saved by Penumbra, by the actor's name. Framework thread only.
/// </summary>
internal sealed class PenumbraCollections(IDalamudPluginInterface pi, IPluginLog log) : ISpawnCollections
{
    private const int BreakingVersion = 5;

    private readonly ApiVersion apiVersion = new(pi);
    private readonly GetCollectionForObject getCollection = new(pi);
    private readonly SetCollectionForObject setCollection = new(pi);
    private readonly GetCutsceneParentIndex getParent = new(pi);
    private readonly GetCollections getCollections = new(pi);

    public bool Available
    {
        get
        {
            try { return apiVersion.Invoke().Breaking == BreakingVersion; }
            catch (IpcNotReadyError) { return false; }
            catch (Exception e)
            {
                log.Warning(e, "Could not check whether Penumbra is available.");
                return false;
            }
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
