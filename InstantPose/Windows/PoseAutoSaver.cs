using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// Saves each edited actor's pose now and then (p2-map section 6; Brio's <c>Game/Core/AutoSaveService.cs</c>, its per-actor poses
/// only): every <see cref="Configuration.AutoSaveSeconds"/> in GPose, the actors whose edits or model transform changed since their last
/// autosave (<see cref="AutoSaveMarks"/>) are saved in Brio's shape to <c>AutoSaves\&lt;yyyy-MM-dd-HH-mm-ss&gt;\&lt;actor&gt;.pose</c>, and
/// the newest <see cref="Configuration.AutoSaveKeep"/> folders kept (<see cref="PoseAutoSaves"/>). The pose is built on the framework
/// thread from the writer's copies of the body, the weapons and the props (watched for a few frames, as the export's are), and written on a task. Waits while a
/// gesture is open, whose edits aren't the pose's yet; an import's open preview is the pose applied and is saved as it shows. Each pose is filed under its actor's rename, else "Actor N", never a game
/// name (p8-map decision 9, <see cref="PoseAutoSaves.ActorName"/>). The whole scene goes beside the poses as <c>scene.ipscene</c> (decision 7),
/// captured as Save scene captures it (<see cref="SceneSaver.Capture"/>, its actors watched with the poses', the World editor's own capture left
/// alone) and written on the same task, unless a scene load runs (open check 7) or the capture is refused; the poses are written either way.
/// Lights, props, the world or effects changed (<see cref="SceneHistory.Edits"/>) with no pose changed save the scene by itself. Framework
/// thread only.
/// </summary>
internal sealed class PoseAutoSaver(PoseSession session, ImportPreview import, Configuration config, Action save, string root, IPluginLog log) : IDisposable
{
    // The body's copies not all there within this many ticks: the actors without them are left for the next autosave.
    private const int CaptureFrames = 30;

    private readonly AutoSaveMarks marks = new();
    // The partials this autosave put a watch on, taken off when it has its copies.
    private readonly HashSet<PartialKey> watched = [];
    private DateTime last = DateTime.UtcNow;
    // The actors being copied for an autosave, for how many ticks, the edits and model transforms they had when it began, and whether
    // it is the Bridge tool's (written to the test folder, never pruned or marked).
    private int[]? capturing;
    private int captureTicks;
    private BoneEdit[] startEdits = [];
    private readonly Dictionary<int, ModelPose?> startModels = [];
    private bool test;
    // Whether this autosave captures the scene too, and if not why.
    private string? sceneSkipped;
    private Task<(string Folder, string? SceneProblem)>? writing;
    private int writingCount;
    private bool writingTest;
    private string? writingSkipped;
    // The scene's changes (SceneHistory.Edits) when an autosave last held them, and when the one being copied and the one being written began.
    private int sceneSaved;
    private int startSceneEdits;
    private int writingEdits;

    /// <summary>The Save scene capture the scene is taken with; null until the posing core has it, when no scene is written.</summary>
    public SceneSaver? Scene { get; set; }

    /// <summary>The scene loader: no scene is autosaved while it runs.</summary>
    public SceneLoader? SceneLoader { get; set; }

    /// <summary>
    /// Whether a test drove this GPose visit: its timed autosaves then go to <see cref="TestRoot"/> as the Bridge tool's do, so a test's poses
    /// never prune the user's autosaves. Save now still goes to <see cref="Root"/>, pruning nothing.
    /// </summary>
    public AutoSaveTesting? Testing { get; set; }

    /// <summary>Where the autosaves go.</summary>
    public string Root => root;

    /// <summary>Where the Bridge tool's autosaves go: beside <see cref="Root"/>, never in it, and not a library folder.</summary>
    public string TestRoot => PoseAutoSaves.TestRoot(root);

    /// <summary>Whether an autosave is being copied or written.</summary>
    public bool Busy => capturing != null || writing != null;

    /// <summary>What the last autosave did, null before the first.</summary>
    public string? Message { get; private set; }

    /// <summary>Why the last autosave failed, for the main window; null once one works.</summary>
    public string? Failure { get; private set; }

    /// <summary>The folder the last autosave wrote, null before the first.</summary>
    public string? LastFolder { get; private set; }

    public bool Enabled
    {
        get => config.AutoSave;
        set
        {
            config.AutoSave = value;
            save();
        }
    }

    /// <summary>Seconds between autosaves, as saved.</summary>
    public int Seconds => PoseAutoSaves.ClampSeconds(config.AutoSaveSeconds);

    /// <summary>How many autosave folders are kept, as saved: what the pruning reads.</summary>
    public int Keep => PoseAutoSaves.ClampKeep(config.AutoSaveKeep);

    /// <summary>Seconds between autosaves, saved (a slider let go: one being dragged changes nothing).</summary>
    public void SetSeconds(int seconds)
    {
        config.AutoSaveSeconds = PoseAutoSaves.ClampSeconds(seconds);
        save();
    }

    /// <summary>How many autosave folders are kept, saved (a slider let go: one being dragged prunes nothing).</summary>
    public void SetKeep(int keep)
    {
        config.AutoSaveKeep = PoseAutoSaves.ClampKeep(keep);
        save();
    }

    /// <summary>The Settings window's Save now: every edited actor, pruned as a timed autosave is, but not in a GPose visit a test drove; why not in <see cref="Message"/>.</summary>
    public void SaveNow()
    {
        if (Start(true) is { } why)
            Message = why;
    }

    /// <summary>Deletes the Bridge tool's test folder; false while an autosave is under way or when it couldn't be deleted.</summary>
    public bool ClearTest()
    {
        if (Busy)
            return false;
        try
        {
            if (Directory.Exists(TestRoot))
                Directory.Delete(TestRoot, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Tick(IFramework _)
    {
        try
        {
            Finish();
            if (!session.GPose.IsGPosing)
            {
                // Object indices are handed out again in the next GPose session.
                StopCapture();
                marks.Clear();
                sceneSaved = session.SceneHistory.Edits;
                Failure = null;
                last = DateTime.UtcNow;
                Testing?.Ended();
                return;
            }
            Testing?.Watch(Environment.TickCount64);
            if (capturing != null)
                Capture();
            // A drag open: the autosave waits for it to end. An import's open preview doesn't hold it back.
            else if (writing == null && config.AutoSave && DateTime.UtcNow - last >= TimeSpan.FromSeconds(Seconds) &&
                     session.Gestures.Active == null && session.Gestures.Group is not { Yields: false })
            {
                last = DateTime.UtcNow;
                Start(false, Testing?.Read() == true);
            }
        }
        catch (Exception error)
        {
            log.Error(error, "The pose autosave failed.");
            StopCapture();
            Message = Failure = $"Autosave failed: {error.Message}";
        }
    }

    /// <summary>
    /// Starts an autosave of the edited actors whose pose changed since their last one, or of every edited actor with <paramref name="force"/>.
    /// With <paramref name="testing"/> (the Bridge tool's) it writes to <see cref="TestRoot"/>, prunes nothing and leaves the actors' marks as
    /// they were. Null when it started, else why not (one under way, a gesture open, nothing to save).
    /// </summary>
    public string? Start(bool force, bool testing = false)
    {
        if (Busy)
            return "An autosave is running.";
        if (!session.GPose.IsGPosing)
            return "Not in GPose.";
        // A drag under way: its edits aren't the pose's yet. The autosave runs once it ends. An import's open preview is saved as it shows.
        if (session.Gestures.Active != null || session.Gestures.Group is { Yields: false })
            return "Finish the current edit first.";
        // Make thumbnails' preview is a pose passing through, never the actor's: the autosave waits for the run.
        if (import.MakingThumbnails || import.PreviewOnly)
            return PoseThumbnailPlan.Running;
        marks.Keep(session.Tracker.Actors.Select(actor => actor.ObjectIndex));
        var snapshot = session.Edits.Snapshot;
        var due = session.Tracker.Actors.Where(actor =>
        {
            var edits = EditStore.ActorEdits(snapshot, actor.ObjectIndex);
            var model = session.Transforms.Get(actor.ObjectIndex);
            return force ? AutoSaveMarks.Edited(edits, model) : marks.Due(actor.ObjectIndex, edits, model);
        }).Select(actor => actor.ObjectIndex).ToArray();
        sceneSkipped = SceneSkipped();
        // Lights, props, the world or effects changed with no pose: the scene is saved by itself.
        // A change still under way isn't counted as saved: it may go on after the capture.
        startSceneEdits = session.SceneHistory.Steps;
        var sceneDue = sceneSkipped == null && (session.SceneHistory.Edits != sceneSaved || force && session.SceneHistory.CanUndo);
        if (due.Length == 0 && !sceneDue)
        {
            sceneSkipped = null;
            return "Nothing changed since the last autosave.";
        }
        capturing = due;
        captureTicks = 0;
        test = testing;
        startEdits = snapshot;
        startModels.Clear();
        foreach (var index in due)
            startModels[index] = session.Transforms.Get(index);
        Watch();
        return null;
    }

    /// <summary>
    /// Keeps every partial an export of the actors being saved reads watched (their bodies, weapons and props, <see cref="ImportPreview.PoseKeys"/>):
    /// another tool's unwatching one is undone the next tick.
    /// </summary>
    private void Watch()
    {
        foreach (var index in capturing!)
            if (session.Tracker.Find(index) is { } actor)
                foreach (var key in ImportPreview.PoseKeys(actor))
                    if (session.Captures.Watch(key))
                        watched.Add(key);
        // The scene's actors too, edited or not: each one's pose goes in the scene.
        if (sceneSkipped == null)
            Scene?.Watch(watched);
    }

    /// <summary>Why this autosave takes no scene now, or null (<see cref="PoseAutoSaves.SceneSkipped"/>).</summary>
    private string? SceneSkipped() => Scene is not { } scene ? "scene saving hasn't started yet" : PoseAutoSaves.SceneSkipped(SceneLoader?.Settled == false, scene.Refusal);

    /// <summary>Builds the poses once every actor is copied (or after a while, without the ones that aren't), then writes them on a task.</summary>
    private void Capture()
    {
        // A drag begun since: its edits aren't the pose's yet. Nothing is kept; the next autosave tries again. An import's preview begun
        // since is saved as it shows (a pose changed while copied is marked unsaved, below).
        if (session.Gestures.Active != null || session.Gestures.Group is { Yields: false } || import.MakingThumbnails || import.PreviewOnly)
        {
            StopCapture();
            Message = "Autosave postponed: an edit started.";
            return;
        }
        Watch();
        var ready = capturing!.All(index => session.Tracker.Find(index) is not { } actor || ImportPreview.PoseKeys(actor).All(key =>
            session.Captures.Latest(key) is { } capture && capture.Partial == actor.Slots[(int)key.Slot].Model.Partial(key.Partial))) &&
            (sceneSkipped != null || Scene?.CopiesReady() != false);
        if (!ready && ++captureTicks <= CaptureFrames)
            return;
        var snapshot = session.Edits.Snapshot;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var gameNames = session.Tracker.Actors.Select(actor => actor.Name.Trim()).Where(name => name.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var poses = new List<(string Name, PoseFile File)>();
        foreach (var index in capturing!)
        {
            if (session.Tracker.Find(index) is not { } actor || import.PoseOf(actor, out _) is not { } file)
                continue;
            var rename = session.Names.Get(new ActorId(actor.ObjectIndex, actor.Address), session.HidePlayerNames);
            poses.Add((PoseAutoSaves.FileName(PoseAutoSaves.ActorName(rename, actor.Name, index, gameNames), used), file));
            // Marked saved only when the pose written is the one it began with: one changed while it was copied is saved again next time.
            var model = session.Transforms.Get(index);
            if (!test && EditStore.SameActor(startEdits, snapshot, index) && model == startModels.GetValueOrDefault(index))
                marks.Saved(index, EditStore.ActorEdits(snapshot, index), model);
        }
        // A load begun since the autosave started: no scene either (check 7).
        var skipped = sceneSkipped ?? SceneSkipped();
        SceneRecord? scene = null;
        if (skipped == null)
        {
            // A capture that fails costs the scene, never the poses.
            try
            {
                var captured = Scene!.Capture();
                scene = captured.Scene;
                skipped = scene == null ? captured.Problem ?? "nothing was captured" : null;
            }
            catch (Exception error)
            {
                log.Error(error, "The autosave's scene capture failed.");
                skipped = $"couldn't read the scene: {error.Message}";
            }
        }
        StopCapture();
        if (poses.Count == 0 && scene == null)
        {
            Message = "Autosave found nothing to save. It tries again next time.";
            return;
        }
        var (folder, keep) = PoseAutoSaves.Target(root, Keep, test, Testing?.Read() == true);
        var time = DateTime.Now;
        writingCount = poses.Count;
        writingTest = test;
        writingSkipped = skipped;
        writingEdits = startSceneEdits;
        writing = Task.Run(() =>
        {
            var written = PoseAutoSaves.Write(folder, time, poses, keep, Discard, scene, out var sceneProblem);
            return (written, sceneProblem);
        });
    }

    /// <summary>Moves an old autosave to the Recycle Bin (<see cref="PoseAutoSaves.Discard"/>). On the write's task.</summary>
    private void Discard(string folder) => PoseAutoSaves.Discard(folder, RecycleBin.MoveFolder,
        error => log.Warning(error, "Could not move the old autosave {Folder} to the Recycle Bin, so it was deleted.", Path.GetFileName(folder)));

    /// <summary>Takes the result of a write that ended.</summary>
    private void Finish()
    {
        if (writing is not { IsCompleted: true } done)
            return;
        writing = null;
        if (done.IsCompletedSuccessfully)
        {
            var (folder, sceneProblem) = done.Result;
            LastFolder = folder;
            Failure = sceneProblem != null ? $"Autosave couldn't save the scene: {sceneProblem}" : null;
            if (!writingTest && sceneProblem == null && writingSkipped == null)
                sceneSaved = writingEdits;
            if (sceneProblem != null)
                log.Warning($"The autosave's scene wasn't written: {sceneProblem}");
            var scene = sceneProblem != null ? $" (scene not saved: {sceneProblem})"
                : writingSkipped != null ? $" (no scene: {writingSkipped})"
                : " and the scene";
            var saved = writingCount == 0 && scene == " and the scene" ? "the scene" : $"{writingCount} {(writingCount == 1 ? "pose" : "poses")}{scene}";
            Message = $"{(writingTest ? "Test autosave: saved" : "Autosaved")} {saved} at {DateTime.Now:HH:mm:ss}.";
        }
        else
        {
            var error = done.Exception?.InnerException ?? done.Exception;
            log.Error(error, "The pose autosave couldn't write.");
            // Nothing was kept: the next autosave saves every edited actor again.
            if (!writingTest)
                marks.Clear();
            Message = Failure = $"Autosave failed: {error?.Message}";
        }
    }

    /// <summary>
    /// A tracked actor went (<see cref="ActorTracker.ActorRemoved"/>, after the session dropped its captures): its saved mark, its place in an
    /// autosave being copied and its partials' watches are forgotten, without unwatching, so the next actor at its index starts afresh.
    /// </summary>
    public void ActorRemoved(int objectIndex)
    {
        marks.Forget(objectIndex);
        watched.RemoveWhere(key => key.ObjectIndex == objectIndex);
        if (capturing == null || !capturing.Contains(objectIndex))
            return;
        capturing = [.. capturing.Where(index => index != objectIndex)];
        startModels.Remove(objectIndex);
        if (capturing.Length == 0)
            StopCapture();
    }

    private void StopCapture()
    {
        capturing = null;
        sceneSkipped = null;
        startEdits = [];
        startModels.Clear();
        foreach (var key in watched)
            session.Captures.Unwatch(key);
        watched.Clear();
    }

    public void Dispose() => StopCapture();
}
