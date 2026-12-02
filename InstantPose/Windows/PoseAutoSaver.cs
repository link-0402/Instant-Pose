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
/// gesture or a preview is open, whose edits aren't the pose's yet. Framework thread only.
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
    private Task<string>? writing;
    private int writingCount;
    private bool writingTest;

    /// <summary>Where the autosaves go.</summary>
    public string Root => root;

    /// <summary>Where the Bridge tool's autosaves go: beside <see cref="Root"/>, never in it, and not a library folder.</summary>
    public string TestRoot => PoseAutoSaves.TestRoot(root);

    /// <summary>Whether an autosave is being copied or written.</summary>
    public bool Busy => capturing != null || writing != null;

    /// <summary>What the last autosave did, null before the first.</summary>
    public string? Message { get; private set; }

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

    /// <summary>The Settings tab's Save now: every edited actor, pruned as a timed autosave is; why not in <see cref="Message"/>.</summary>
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
                last = DateTime.UtcNow;
                return;
            }
            if (capturing != null)
                Capture();
            // A drag or a preview open: the autosave waits for it to end.
            else if (writing == null && config.AutoSave && DateTime.UtcNow - last >= TimeSpan.FromSeconds(Seconds) &&
                     session.Gestures.Active == null && session.Gestures.Group == null)
            {
                last = DateTime.UtcNow;
                Start(false);
            }
        }
        catch (Exception error)
        {
            log.Error(error, "The pose autosave failed.");
            StopCapture();
            Message = $"The autosave failed: {error.Message}";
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
            return "An autosave is under way.";
        if (!session.GPose.IsGPosing)
            return "Not in GPose.";
        // A drag or a preview under way: its edits aren't the pose's yet. The autosave runs once it ends.
        if (session.Gestures.Active != null || session.Gestures.Group != null)
            return "A gesture or a preview is open.";
        marks.Keep(session.Tracker.Actors.Select(actor => actor.ObjectIndex));
        var snapshot = session.Edits.Snapshot;
        var due = session.Tracker.Actors.Where(actor =>
        {
            var edits = EditStore.ActorEdits(snapshot, actor.ObjectIndex);
            var model = session.Transforms.Get(actor.ObjectIndex);
            return force ? AutoSaveMarks.Edited(edits, model) : marks.Due(actor.ObjectIndex, edits, model);
        }).Select(actor => actor.ObjectIndex).ToArray();
        if (due.Length == 0)
            return "No actor's pose changed since the last autosave.";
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
    }

    /// <summary>Builds the poses once every actor is copied (or after a while, without the ones that aren't), then writes them on a task.</summary>
    private void Capture()
    {
        // A drag or a preview begun since: its edits aren't the pose's yet. Nothing is kept; the next autosave tries again.
        if (session.Gestures.Active != null || session.Gestures.Group != null)
        {
            StopCapture();
            Message = "An autosave was put off: a gesture or a preview began.";
            return;
        }
        Watch();
        var ready = capturing!.All(index => session.Tracker.Find(index) is not { } actor || ImportPreview.PoseKeys(actor).All(key =>
            session.Captures.Latest(key) is { } capture && capture.Partial == actor.Slots[(int)key.Slot].Model.Partial(key.Partial)));
        if (!ready && ++captureTicks <= CaptureFrames)
            return;
        var snapshot = session.Edits.Snapshot;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var poses = new List<(string Name, PoseFile File)>();
        foreach (var index in capturing!)
        {
            if (session.Tracker.Find(index) is not { } actor || import.PoseOf(actor, out _) is not { } file)
                continue;
            poses.Add((PoseAutoSaves.FileName(actor.Name, used), file));
            // Marked saved only when the pose written is the one it began with: one changed while it was copied is saved again next time.
            var model = session.Transforms.Get(index);
            if (!test && EditStore.SameActor(startEdits, snapshot, index) && model == startModels.GetValueOrDefault(index))
                marks.Saved(index, EditStore.ActorEdits(snapshot, index), model);
        }
        StopCapture();
        if (poses.Count == 0)
        {
            Message = "The autosave found no pose copied; it tries again next time.";
            return;
        }
        var keep = test ? (int?)null : Keep;
        var folder = test ? TestRoot : root;
        var time = DateTime.Now;
        writingCount = poses.Count;
        writingTest = test;
        writing = Task.Run(() => PoseAutoSaves.Write(folder, time, poses, keep));
    }

    /// <summary>Takes the result of a write that ended.</summary>
    private void Finish()
    {
        if (writing is not { IsCompleted: true } done)
            return;
        writing = null;
        if (done.IsCompletedSuccessfully)
        {
            LastFolder = done.Result;
            Message = $"{(writingTest ? "Test autosave: saved" : "Autosaved")} {writingCount} {(writingCount == 1 ? "pose" : "poses")} at {DateTime.Now:HH:mm:ss}.";
        }
        else
        {
            var error = done.Exception?.InnerException ?? done.Exception;
            log.Error(error, "The pose autosave couldn't write.");
            // Nothing was kept: the next autosave saves every edited actor again.
            if (!writingTest)
                marks.Clear();
            Message = $"The autosave couldn't write: {error?.Message}";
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
        startEdits = [];
        startModels.Clear();
        foreach (var key in watched)
            session.Captures.Unwatch(key);
        watched.Clear();
    }

    public void Dispose() => StopCapture();
}
