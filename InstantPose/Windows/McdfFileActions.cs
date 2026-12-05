using Dalamud.Plugin.Services;
using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// The MCDF file actions (p7-map row P7.9), shared by the Appearance tab's File section and the Bridge tool: a file read and extracted off the
/// framework thread (<see cref="McdfFiles.Load"/>), then on it put on our spawn (<see cref="ActorLinks.ApplyMcdf"/>) or on a new spawn of your
/// GPose character, cloned without your Glamourer state and Customize+ profile and given the file once it has settled (<see cref="McdfQueue"/>),
/// after Brio's <c>MCDFService</c> and Ktisis's <c>McdfManager</c> (GPL-3.0) as P7.7's <see cref="CharaFileActions"/> spawns from a .chara file.
/// One read at a time; the folder is remembered for this session only.
/// </summary>
internal sealed class McdfFileActions(PoseSession session, ActorRoster roster, IFramework framework, IPluginLog log)
{
    private Task? reading;

    /// <summary>What the last read is doing or did, for the Appearance tab.</summary>
    public string? Status { get; private set; }

    /// <summary>Whether a file is being read and extracted.</summary>
    public bool Busy => reading is { IsCompleted: false };

    /// <summary>The folder an MCDF file was last opened from, this session.</summary>
    public string? Folder { get; private set; }

    /// <summary>Reads the file and puts it on our spawn at the index while it still holds <paramref name="address"/>. Why it couldn't start, or null.</summary>
    public string? Apply(int objectIndex, nint address, string path) =>
        Start(path, load => ApplyLoaded(objectIndex, address, load) is { } why ? why : $"{load.Source} is on spawn {objectIndex}; it redraws once Penumbra has the files.");

    /// <summary>Reads the file, then spawns a copy of your GPose character that takes it once it has settled. Why it couldn't start, or null.</summary>
    public string? Spawn(string path) =>
        Start(path, load =>
        {
            var (spawned, why) = SpawnLoaded(load);
            return spawned != null ? $"Spawned actor {spawned.Actor.ObjectIndex}; {load.Source} goes on once it is drawn." : why;
        });

    /// <summary>
    /// The file read on our spawn at the index while it holds the address; the spawn takes the load's folder whatever happens. Why not, or what
    /// was left out, or null. Framework thread.
    /// </summary>
    public string? ApplyLoaded(int objectIndex, nint address, McdfLoad load)
    {
        if (!session.Spawns.Views.Any(view => view.Actor.ObjectIndex == objectIndex && view.Actor.Address == address))
        {
            session.McdfFolders.Drop(load.Folder);
            return $"Actor {objectIndex} isn't the spawn of Instant Pose's it was: an MCDF file goes only on Instant Pose's spawns.";
        }
        var (applied, problem) = session.Links.ApplyMcdf(objectIndex, load);
        session.Mcdf.Record(new McdfResult(new LookActor(objectIndex, address), load.Source, applied, problem));
        return problem;
    }

    /// <summary>
    /// Clones your GPose character with the New actor options but without your Glamourer state and Customize+ profile, and queues the file for
    /// it. The spawn, or null with why (the load's folder dropped). Framework thread.
    /// </summary>
    public (SpawnView? Spawned, string? Problem) SpawnLoaded(McdfLoad load)
    {
        string? problem = null;
        SpawnView? spawned = null;
        if (!session.GPose.IsGPosing)
            problem = "Spawning needs GPose.";
        else if (roster.Rows().FirstOrDefault(row => row.Kind == ActorKind.Yours) is not { } you)
            problem = "Your GPose character isn't tracked.";
        else if (roster.Refusal(you, ActorAction.Clone) is { } refused)
            problem = refused;
        else
            (spawned, problem) = session.Spawns.Clone(you.Index, roster.ReserveCompanion, roster.CopyPosition, false);
        if (spawned == null)
        {
            session.McdfFolders.Drop(load.Folder);
            return (null, problem ?? "Could not spawn the actor.");
        }
        session.Mcdf.Queue(new LookActor(spawned.Actor.ObjectIndex, spawned.Actor.Address), load);
        return (spawned, null);
    }

    /// <summary>The read and extraction on a task, then <paramref name="finish"/> on the framework thread, whose text is the status.</summary>
    private string? Start(string path, Func<McdfLoad, string?> finish)
    {
        if (Busy)
            return "An MCDF file is still being read.";
        Folder = Path.GetDirectoryName(path);
        var name = Path.GetFileName(path);
        Status = $"Reading {name}...";
        var stopping = session.McdfStopping;
        reading = Task.Run(async () =>
        {
            var load = McdfFiles.Load(path, session.McdfFolders, stopping, out var problem);
            await framework.RunOnFrameworkThread(() =>
            {
                if (stopping.IsCancellationRequested)
                {
                    if (load != null)
                        session.McdfFolders.Drop(load.Folder);
                    return;
                }
                Status = load == null ? $"{name}: {problem}" : finish(load);
            });
        }).ContinueWith(task =>
        {
            if (task.Exception is { } error)
            {
                log.Warning(error, $"The MCDF file {name} couldn't be applied.");
                Status = $"{name}: {error.InnerException?.Message ?? error.Message}";
            }
        }, TaskScheduler.Default);
        return null;
    }
}
