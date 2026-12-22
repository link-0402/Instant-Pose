using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// Group poses in the game: saving the picked actors' poses and places into one file (<see cref="GroupPoses"/>), and the loader's game side
/// (<see cref="GroupPoseLoader"/>). A pose is read as an export reads it (<see cref="ImportPreview.PoseOf"/>) and put on as a scene's is
/// (<see cref="SceneLoading.ApplyPose(ActorId, ScenePose, ImportOptions)"/>), so undo, the change feed and the expression sliders follow. Both wait for
/// the actors' pose copies through the scene loader's watches, which is why neither runs while a scene loads. Another GPose Together member's
/// actor can be saved but is never changed. Framework thread only, but for the file write, which runs on a task.
/// </summary>
internal sealed class GroupPoseActions : IGroupPoseGame, IDisposable
{
    private sealed record Capture(string Path, ActorId[] Actors, string? Image);

    private readonly PoseSession session;
    private readonly PoseEditor editor;
    private readonly ImportPreview import;
    private readonly SceneLoading scenes;
    private Capture? capture;
    private int frames;
    private Task<string?>? writing;
    private string writingPath = string.Empty;

    public GroupPoseActions(PoseSession session, PoseEditor editor, ImportPreview import, SceneLoading scenes)
    {
        this.session = session;
        this.editor = editor;
        this.import = import;
        this.scenes = scenes;
        Loader = new GroupPoseLoader(this);
        session.Gestures.Barred = editor.Theirs;
    }

    public PoseSession Session => session;

    public GroupPoseLoader Loader { get; }

    /// <summary>Whether a save is under way.</summary>
    public bool Saving => capture != null || writing != null;

    /// <summary>What the last save did, or null.</summary>
    public string? Message { get; private set; }

    /// <summary>Why the last save failed, or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The file saved last, and how many were saved, so the library reads its folder again.</summary>
    public (string? Path, int Count) Saved { get; private set; }

    public bool InGPose => session.GPose.IsGPosing;

    public string? Refusal =>
        !InGPose ? "Enter GPose first."
        : import.MakingThumbnails ? PoseThumbnailPlan.Running
        : scenes.Loader.Running ? "A scene is loading. Wait for it or cancel it."
        : editor.ModelBlocked;

    /// <summary>The picked actors still there, in the order they were picked.</summary>
    public List<ActorId> Picked() => [.. session.Picks.Picked.Where(Tracked)];

    /// <summary>The actor's name as the lists show it.</summary>
    public string Name(ActorId actor) => Find(actor) is { } found ? session.ShownName(found) : "Gone";

    /// <summary>Why <paramref name="actors"/> can't be saved as a group pose now, or null.</summary>
    public string? SaveRefusal(IReadOnlyList<ActorId> actors) =>
        Saving ? "Still saving the group pose."
        : Loader.Running ? "Still loading a group pose."
        : Refusal ?? (actors.Count < GroupPoses.MinPeople ? "Pick two or more actors in the actor list first."
        : actors.Count > GroupPoses.MaxPeople ? $"Pick at most {GroupPoses.MaxPeople} actors."
        : null);

    /// <summary>Saves the actors, the first the group's centre, to <paramref name="path"/> with a thumbnail in base64 or none; the ticks finish it. Why not, or null.</summary>
    public string? Save(string path, IReadOnlyList<ActorId> actors, string? image)
    {
        if (SaveRefusal(actors) is { } refused)
            return refused;
        Message = Problem = null;
        capture = new Capture(path, [.. actors], image);
        frames = 0;
        return null;
    }

    public void Tick(IFramework _)
    {
        if (writing is { IsCompleted: true } done)
        {
            writing = null;
            Problem = done.IsCompletedSuccessfully ? done.Result : $"The group pose can't be saved: {done.Exception?.InnerException?.Message}";
            if (Problem == null)
            {
                Message = $"Saved {Path.GetFileNameWithoutExtension(writingPath)}.";
                Saved = (writingPath, Saved.Count + 1);
            }
        }
        if (capture is { } now)
            TickSave(now);
        Loader.Tick();
    }

    private void TickSave(Capture now)
    {
        if (!InGPose)
        {
            EndSave(null);
            return;
        }
        if (!now.Actors.All(Tracked))
        {
            EndSave("An actor is gone, so nothing was saved.");
            return;
        }
        // Everyone asked each time, so all are being copied.
        var ready = now.Actors.Count(PoseReady) == now.Actors.Length;
        if ((!ready || Refusal != null) && ++frames <= GroupPoseLoader.WaitFrames)
            return;
        if (Refusal is { } refused)
        {
            EndSave(refused);
            return;
        }
        var people = new List<(PoseFile, ExpressionWeights?, IReadOnlyDictionary<int, string>?, GroupStand)>();
        foreach (var id in now.Actors)
        {
            string? why = null;
            if (Find(id) is not { } actor || import.PoseOf(actor, out why) is not { } pose || Stand(id) is not { } stand)
            {
                EndSave($"{Name(id)}: {why ?? "The position can't be read right now."}");
                return;
            }
            people.Add((pose, session.Expressions.Get(id.ObjectIndex), actor.Body.Model.Rests(), stand));
        }
        EndSave(null);
        var group = GroupPoses.Of(people, now.Image);
        writingPath = now.Path;
        writing = Task.Run(() => GroupPoses.Save(now.Path, group));
    }

    private void EndSave(string? problem)
    {
        capture = null;
        Problem = problem;
        StopWatching();
    }

    public bool Tracked(ActorId actor) => Find(actor) != null;

    public bool Theirs(ActorId actor) => editor.Theirs(actor.ObjectIndex);

    public GroupStand? Stand(ActorId id)
    {
        if (Find(id) is not { } actor || session.Actions.Place(id.ObjectIndex) is not { } place)
            return null;
        return (session.Transforms.Get(id.ObjectIndex)?.Value ?? session.Transforms.Waiting(id.ObjectIndex) ?? session.Models.Read(actor)) is { IsValid: true } drawn
            ? new GroupStand(drawn.Normalized(), place.DrawOffset)
            : null;
    }

    public Skeleton? Body(ActorId actor) => Find(actor)?.Body.Model;

    public bool PoseReady(ActorId actor) => scenes.PoseReady(actor);

    public (bool Retry, string? Problem) ApplyPose(ActorId actor, ScenePose pose, ImportOptions options) => scenes.ApplyPose(actor, pose, options);

    public bool Joint(Func<bool> change)
    {
        var done = false;
        try
        {
            return done = session.Gestures.Joint(change);
        }
        finally
        {
            // Actors moved and put back go back in the game now, not with the session's next tick: nobody is drawn out of place.
            if (!done)
                session.Models.Tick();
        }
    }

    public void StopWatching()
    {
        // A scene load started meanwhile uses the same watches and ends them itself.
        if (!scenes.Loader.Running)
            scenes.StopWatching();
    }

    private ActorPose? Find(ActorId id) => session.Tracker.Find(id.ObjectIndex) is { } actor && actor.Address == id.Address ? actor : null;

    /// <summary>Stops a load or a save's capture under way; a file being written is finished by its task.</summary>
    public void Dispose()
    {
        Loader.Stop();
        if (capture != null)
            EndSave(null);
        session.Gestures.Barred = null;
    }
}
