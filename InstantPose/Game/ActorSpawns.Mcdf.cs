namespace InstantPose.Game;

/// <summary>Penumbra's temporary collection calls an MCDF on our spawn makes (<c>PenumbraCollections</c>). Nothing throws. Framework thread only.</summary>
internal interface ISpawnTemporaryCollections
{
    bool Available { get; }

    /// <summary>A new temporary collection, which lives only in Penumbra's memory; its id, or null with Penumbra's answer.</summary>
    (AssignOutcome Outcome, Guid? Collection) CreateTemporary(string name);

    /// <summary>A temporary mod (redirects and a meta string) on that temporary collection, by tag and priority.</summary>
    AssignOutcome AddTemporaryMod(Guid collection, string tag, IReadOnlyDictionary<string, string> paths, string manipulations, int priority);

    /// <summary>The temporary collection on the actor at the index, forced over what it has (Penumbra's <c>forceAssignment</c>).</summary>
    AssignOutcome AssignTemporary(Guid collection, int objectIndex);

    /// <summary>Deletes the temporary collection with its assignment and mods.</summary>
    AssignOutcome DeleteTemporary(Guid collection);
}

/// <summary>The MCDF file on our spawn: the file's full path (its name when the load had none), its temporary collection and the folder its files were extracted into.</summary>
internal sealed record McdfOnSpawn(string Source, Guid Collection, string Folder);

internal sealed partial class ActorSpawns
{
    /// <summary>The identity Instant Pose gives Penumbra for its temporary collections.</summary>
    public const string McdfIdentity = "InstantPose";

    /// <summary>The MCDF's temporary mods: its files and swaps, and its meta string, each under its own tag at one priority.</summary>
    public const string McdfFilesTag = "InstantPose MCDF files", McdfMetaTag = "InstantPose MCDF meta";

    public const int McdfPriority = 0;

    private static readonly Dictionary<string, string> NoPaths = [];

    /// <summary>
    /// An MCDF file on our spawn at the index (p7-map decision 3; Brio's <c>MCDFService.ApplyDataAsync</c> and Ktisis's
    /// <c>McdfManager.LoadAndApplyToAsync</c>, GPL-3.0): a temporary Penumbra collection named after the spawn with the file's files and swaps
    /// as one temporary mod and its meta string as another, put on the spawn forced over its "Pose N" assignment (which stays, put back at the
    /// delete as ever), then the file's Glamourer state applied without the Lock flag, then its Customize+ profile as a temporary one replacing
    /// the spawn's, only when the file has one (a file without leaves the spawn's profile as it is). The caller has Penumbra redraw it. Unlike
    /// both, the collection is kept while the spawn lives, recorded the moment Penumbra makes it, and removed by its id with the folder at the
    /// spawn's delete, its going by itself, GPose's end, the unload, a failure here, or the next file on the spawn. Refused before any call for
    /// any actor that isn't our spawn, one not drawn yet, one Penumbra ties to another object, or without Penumbra. The spawn takes the load's
    /// folder whatever happens: a refusal deletes it at once. Whether the file went on, and why not or what was left out.
    /// </summary>
    public (bool Applied, string? Problem) ApplyMcdf(int objectIndex, McdfLoad load)
    {
        if (McdfRefused(objectIndex) is { } refused)
        {
            DropFolder(load.Folder, $"Object {objectIndex}");
            return (false, refused);
        }
        var spawn = Find(objectIndex)!;
        DropMcdf(spawn);
        var (created, made) = temporaries!.CreateTemporary($"{spawn.Name} MCDF");
        if (made is not { } collection)
        {
            DropFolder(load.Folder, $"Spawn {spawn.Name}");
            return (false, $"Penumbra couldn't make a temporary collection ({DescribeTemporary(created)}).");
        }
        // Kept from here: a failure below, a delete or an exit removes it by its id.
        // The full path, so a scene capture can find the file and size it.
        spawn.Mcdf = new McdfOnSpawn(load.FullPath ?? load.Source, collection, load.Folder);
        if (load.Redirects.Count > 0 &&
            temporaries.AddTemporaryMod(collection, McdfFilesTag, load.Redirects, string.Empty, McdfPriority) is { Status: not AssignStatus.Applied } filed)
            return Abandon(spawn, $"Penumbra refused the MCDF's files ({DescribeTemporary(filed)}).");
        if (load.Header.Manipulations.Length > 0 &&
            temporaries.AddTemporaryMod(collection, McdfMetaTag, NoPaths, load.Header.Manipulations, McdfPriority) is { Status: not AssignStatus.Applied } meta)
            return Abandon(spawn, $"Penumbra refused the MCDF's meta changes ({DescribeTemporary(meta)}).");
        if (temporaries.AssignTemporary(collection, objectIndex) is { Status: not AssignStatus.Applied } assigned)
            return Abandon(spawn, $"Penumbra couldn't assign the temporary collection to the actor ({DescribeTemporary(assigned)}).");

        var left = new List<string>();
        if (load.Header.Glamourer.Length > 0)
        {
            if (!looks.Available)
                left.Add("Glamourer isn't loaded or its version isn't supported, so the file's Glamourer look wasn't applied.");
            else if (switches?.Refused(LinkPlugin.Glamourer, "the file's Glamourer look wasn't applied.") is { } off)
                left.Add(off);
            else
            {
                var drawObject = game.DrawObjectOf(spawn.Actor);
                var outcome = looks.Apply(objectIndex, load.Header.Glamourer);
                if (outcome.Status == LinkStatus.Done)
                {
                    // A body-changing state redraws the spawn, which brings Simple Heels' offset back: cleared again after it, as for a design.
                    spawn.Looked = true;
                    spawn.Redraw = drawObject;
                    spawn.Vanished = false;
                    spawn.Grounded = false;
                    spawn.Frames = 0;
                    spawn.PickedDesign = null;
                    // The next pick keeps the file's look for its "back to before".
                    spawn.DesignKept = false;
                    spawn.DesignBefore = null;
                    spawn.BaselineBefore = null;
                    spawn.FirstColours = spawn.FirstColoursBefore = null;
                    Baselines?.Put(objectIndex, null);
                }
                else
                    left.Add($"Glamourer couldn't apply the file's look ({Describe(outcome, "Glamourer")}).");
            }
        }
        if (load.Header.CustomizePlus is { } profile)
        {
            if (!profiles.Available)
                left.Add("Customize+ isn't loaded or its version isn't supported, so the file's profile wasn't applied.");
            else if (switches?.Refused(LinkPlugin.CustomizePlus, "the file's profile wasn't applied.") is { } off)
                left.Add(off);
            else
            {
                var (outcome, temporary) = profiles.Apply(objectIndex, profile);
                if (temporary == null)
                    left.Add($"Customize+ couldn't apply the file's profile ({Describe(outcome, "Customize+")}).");
                else
                {
                    var old = spawn.Temporary;
                    spawn.Temporary = temporary;
                    spawn.Profile = profile;
                    spawn.PickedProfile = null;
                    spawn.ProfileKept = false;
                    spawn.ProfileBefore = null;
                    // Customize+ replaced the one before; removed by its id all the same.
                    if (old is { } before && before != temporary &&
                        profiles.Remove(before) is { Status: not (LinkStatus.Done or LinkStatus.Nothing or LinkStatus.NotLoaded) } removed)
                        warn?.Invoke($"Spawn {spawn.Name}: Customize+ couldn't remove its temporary profile ({Describe(removed, "Customize+")}).");
                }
            }
        }
        foreach (var note in left)
            Note(spawn, note);
        return (true, left.Count > 0 ? string.Join(" ", left) : null);
    }

    public bool HasMcdf(int objectIndex) => Find(objectIndex)?.Mcdf != null;

    /// <summary>Why an MCDF can't go on the object now, or null.</summary>
    private string? McdfRefused(int objectIndex)
    {
        if (temporaries == null || folders == null)
            return "MCDF files aren't set up.";
        if (!game.InGPose)
            return "Enter GPose to load an MCDF file.";
        if (Find(objectIndex) is not { } spawn)
            return "MCDF files can only be loaded onto spawned actors.";
        if (!game.Exists(spawn.Actor))
            return $"{spawn.Name} is gone.";
        if (LinkRefused(spawn, temporaries.Available, LinkPlugin.Penumbra, true) is { } refused)
            return refused;
        var parent = collections.ParentOf(objectIndex);
        return parent != objectIndex && parent != -1
            ? "Penumbra links this actor to another actor, so the file's collection would affect that one instead."
            : null;
    }

    /// <summary>A failure after the collection was made: it and the folder go at once.</summary>
    private (bool Applied, string? Problem) Abandon(Spawn spawn, string why)
    {
        DropMcdf(spawn);
        return (false, why);
    }

    /// <summary>The spawn's MCDF forgotten first (so it is removed once), then its temporary collection deleted by id and its folder deleted.</summary>
    private void DropMcdf(Spawn spawn)
    {
        if (spawn.Mcdf is not { } mcdf)
            return;
        spawn.Mcdf = null;
        // Temporary collections live in Penumbra's memory only: without Penumbra there is nothing left.
        if (temporaries?.DeleteTemporary(mcdf.Collection) is { Status: not (AssignStatus.Applied or AssignStatus.Missing or AssignStatus.NotLoaded) } deleted)
            warn?.Invoke($"Spawn {spawn.Name}: Penumbra couldn't delete its MCDF collection ({DescribeTemporary(deleted)}).");
        DropFolder(mcdf.Folder, $"Spawn {spawn.Name}");
    }

    private void DropFolder(string folder, string who)
    {
        if (folders?.Drop(folder) is { } stuck)
            warn?.Invoke($"{who}: the MCDF files couldn't be deleted ({stuck}); the next load or unload clears them.");
    }

    /// <summary>Penumbra's answer with its raw code, for the Bridge's checks.</summary>
    private static string DescribeTemporary(AssignOutcome outcome) => outcome.Status switch
    {
        AssignStatus.NotLoaded => "Penumbra isn't loaded",
        AssignStatus.Missing => $"the collection no longer exists, code {outcome.Code}",
        _ => $"code {outcome.Code}",
    };
}
