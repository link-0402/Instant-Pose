using System.Collections.Immutable;
using System.Globalization;
using Dalamud.Plugin.Services;
using GameFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// The pose file panel's state: the file being read and the import's live preview (p2-map section 2), Ktisis's preview
/// (<c>Interface/KTK/PreviewNode.cs</c>) on Instant Pose's gestures. The preview is a group gesture on every body partial of the actor
/// left open: an option change sends the targets again, Apply ends it as one undo step, Cancel puts the actor back. It is cancelled
/// on every path that could strand it, checked once a tick in <see cref="Tick"/>: the panel not drawn (window closed, tab switched, panel
/// shut), another actor or slot picked, GPose ended, the actor gone, a partial rebuilt; another tool beginning cancels it in
/// <see cref="PoseGestures.Yield"/>; a new file and the plugin's unloading cancel it here. Export writes the actor's final pose. Framework
/// thread only, but for the file's reading, which runs on a task.
/// </summary>
internal sealed class ImportPreview(PoseSession session, PoseEditor editor, Configuration config, Action save, Func<bool> uiHidden, IPluginLog log)
    : IDisposable
{
    // The panel counts as shown while it was drawn within this many session frames.
    private const int SeenFrames = 2;

    // A member partial not copied for this many ticks strands the preview.
    private const int UncopiedFrames = 30;

    private sealed record Loaded(CancellationTokenSource Source, PoseFile? File, string? Error);

    // The partials this preview put a watch on, taken off when the panel goes.
    private readonly HashSet<PartialKey> watched = [];
    private CancellationTokenSource? loading;
    private Loaded? loaded;
    private GestureGroup? group;
    // A preview to begin once every partial has a fresh capture, and whether it applies at once (apply on select).
    private bool pending;
    private bool applyPending;
    // Whether the last send missed a partial, so the next tick sends again.
    private bool dirty;
    private long seen = -1;
    private int previewActor = -1;
    private SkeletonSlot previewSlot = SkeletonSlot.Body;
    private string[] previewSelection = [];
    private int uncopied;
    // Options set without saving them (the Bridge tool's), over the saved ones.
    private ImportOptions? unsaved;

    /// <summary>The file picked last, null before the first.</summary>
    public string? Path { get; private set; }

    /// <summary>The file read, null while reading or after an error.</summary>
    public PoseFile? File { get; private set; }

    public bool Loading => loading != null;

    /// <summary>Why the file couldn't be read, null when it could.</summary>
    public string? Error { get; private set; }

    public ImportOptions Options => unsaved ?? config.ImportOptions;

    /// <summary>The import worked out for the actor, its selection and the options, null without a file.</summary>
    public ImportPlan? Plan { get; private set; }

    /// <summary>Whether this panel's preview is open.</summary>
    public bool Previewing => group != null && session.Gestures.Group == group;

    /// <summary>Whether a preview waits for the pose to be copied before it begins.</summary>
    public bool Pending => pending;

    /// <summary>What happened last (applied, cancelled, saved, why not), null before anything.</summary>
    public string? Message { get; private set; }

    /// <summary>The folder the file dialogs start in: the last one used, else the plugin's default.</summary>
    public string? Folder => config.PoseFolder is { } folder && Directory.Exists(folder) ? folder : null;

    /// <summary>The panel is drawn this frame: keeps the preview alive and the body's partials watched for the next import or export.</summary>
    public void Seen()
    {
        seen = session.Frame;
        // Another actor picked: the last one's partials stop being copied.
        if (watched.Any(key => key.ObjectIndex != editor.ActorIndex))
            foreach (var key in watched.Where(key => key.ObjectIndex != editor.ActorIndex).ToArray())
            {
                session.Captures.Unwatch(key);
                watched.Remove(key);
            }
        if (editor.Actor is not { } actor)
            return;
        foreach (var partial in actor.Body.Model.Partials)
            if (partial is { Bones.Length: > 0 } && new PartialKey(actor.ObjectIndex, SkeletonSlot.Body, partial.Index) is var key &&
                session.Captures.Watch(key))
                watched.Add(key);
    }

    /// <summary>Reads <paramref name="path"/> on a task, cancelling the preview and any reading under way; the preview begins once it is read.</summary>
    public void Load(string path)
    {
        Cancel(null);
        loading?.Cancel();
        var source = new CancellationTokenSource();
        loading = source;
        Path = path;
        File = null;
        Plan = null;
        Error = null;
        Message = null;
        if (System.IO.Path.GetDirectoryName(path) is { Length: > 0 } folder && folder != config.PoseFolder)
        {
            config.PoseFolder = folder;
            save();
        }
        var token = source.Token;
        _ = Task.Run(() =>
        {
            PoseFile? file = null;
            string? error = null;
            try
            {
                if (new FileInfo(path).Length > PoseFiles.MaximumBytes)
                    throw new InvalidDataException("The file is too large for a pose.");
                var bytes = System.IO.File.ReadAllBytes(path);
                token.ThrowIfCancellationRequested();
                file = PoseFiles.Parse(bytes);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            // Any other failure is the file's: the reading must always end, or Open would stay disabled.
            catch (Exception e)
            {
                error = e.Message;
            }
            if (!token.IsCancellationRequested)
                Interlocked.Exchange(ref loaded, new Loaded(source, file, error));
        }, token);
    }

    /// <summary>Takes a file already read (the Bridge tool) as if it had been picked from <paramref name="path"/>.</summary>
    public void Take(string path, PoseFile file)
    {
        Cancel(null);
        loading?.Cancel();
        loading = null;
        Path = path;
        Error = null;
        Message = null;
        Opened(file);
    }

    /// <summary>
    /// New options for this import and the next: the plan worked out again and the preview sent again. Saved in the configuration with
    /// <paramref name="persist"/>; without (the Bridge tool), they hold until <see cref="DropUnsaved"/> or the next saved change.
    /// </summary>
    public void SetOptions(ImportOptions options, bool persist = true)
    {
        if (options == Options)
            return;
        if (persist)
        {
            unsaved = null;
            config.ImportOptions = options;
            save();
        }
        else
            unsaved = options;
        Replan();
        if (Previewing)
            Send();
    }

    /// <summary>Back to the saved options, dropping those set without saving.</summary>
    public void DropUnsaved()
    {
        if (unsaved == null)
            return;
        unsaved = null;
        Replan();
        if (Previewing)
            Send();
    }

    /// <summary>Opens the preview again after an apply or a cancel. False without a file.</summary>
    public bool Restart()
    {
        if (File == null || Previewing)
            return false;
        pending = true;
        applyPending = false;
        Message = null;
        return true;
    }

    /// <summary>Ends the preview as one undo step. False when none is open, or while its last send missed a partial (it is sent again next tick).</summary>
    public bool Apply()
    {
        if (!Previewing)
            return false;
        if (dirty)
        {
            Message = "The preview isn't up to date yet; apply again in a moment.";
            return false;
        }
        var changed = session.Gestures.EndGroup();
        Message = changed ? "Imported: one undo step." : "Imported: nothing changed.";
        group = null;
        return true;
    }

    /// <summary>Cancels the preview, putting the actor back, and a preview waiting to begin. False when neither was there.</summary>
    public bool Cancel() => Cancel("Cancelled.");

    private bool Cancel(string? message)
    {
        var was = pending || Previewing;
        pending = false;
        applyPending = false;
        if (Previewing)
            session.Gestures.CancelGroup();
        group = null;
        if (was && message != null)
            Message = message;
        return was;
    }

    /// <summary>The panel went (window closed): the preview and the reading are cancelled, the watches come off.</summary>
    public void Close()
    {
        Cancel(null);
        Unwatch();
    }

    /// <summary>Once a framework tick: takes a file read, ends a preview whose panel or actor went, and begins or sends a preview due.</summary>
    public void Tick(IFramework _)
    {
        try
        {
            if (Interlocked.Exchange(ref loaded, null) is { } done && done.Source == loading)
            {
                loading = null;
                done.Source.Dispose();
                Error = done.Error;
                if (done.File != null)
                    Opened(done.File);
            }
            // With the game's UI hidden (for a screenshot) the panel isn't drawn but hasn't closed: it counts as seen.
            if (seen >= 0 && uiHidden())
                seen = session.Frame;
            var shown = seen >= 0 && session.Frame - seen <= SeenFrames;
            if (group != null)
            {
                if (session.Gestures.Group != group)
                {
                    // Another tool, an undo, GPose's end or the actor's going ended it; its edits are already back.
                    group = null;
                    Message = "The preview ended.";
                }
                else if (Strands(shown) is { } why)
                    Cancel(why);
                else if (dirty || Options.SelectedBones && !Selected().SequenceEqual(previewSelection))
                    Send();
            }
            if (!shown)
            {
                pending = false;
                if (watched.Count > 0)
                    Unwatch();
                seen = -1;
            }
            else if (pending && File != null)
                Begin();
        }
        catch (Exception error)
        {
            log.Error(error, "The pose import failed.");
            Cancel(null);
            Message = $"The import failed: {error.Message}";
        }
    }

    /// <summary>Why the open preview must end now, or null while it can stay.</summary>
    private string? Strands(bool shown)
    {
        if (!shown)
            return "Cancelled: the panel closed.";
        if (!session.GPose.IsGPosing)
            return "Cancelled: GPose ended.";
        if (editor.ActorIndex != previewActor || editor.Actor == null)
            return "Cancelled: another actor was picked.";
        if (editor.Slot != previewSlot)
            return "Cancelled: another skeleton was picked.";
        var copied = true;
        foreach (var member in group!.Members)
        {
            var capture = session.Captures.Latest(member.Key);
            if (capture != null && capture.Partial != member.Partial)
                return "Cancelled: the character changed.";
            copied &= capture != null;
        }
        uncopied = copied ? 0 : uncopied + 1;
        if (uncopied > UncopiedFrames)
            return "Cancelled: the pose stopped being copied.";
        return null;
    }

    private void Opened(PoseFile file)
    {
        File = file;
        Replan();
        pending = true;
        applyPending = Options.ApplyOnSelect;
    }

    /// <summary>The body partials the import works on: every one with bones, a rest pose and parents before their children.</summary>
    private List<PartialKey> Keys(ActorPose actor)
    {
        var keys = new List<PartialKey>();
        foreach (var partial in actor.Body.Model.Partials)
            if (partial is { Bones.Length: > 0, Description: not null } && OffsetConverter.Fits(partial))
                keys.Add(new PartialKey(actor.ObjectIndex, SkeletonSlot.Body, partial.Index));
        return keys;
    }

    private string[] Selected() => editor.Slot == SkeletonSlot.Body ? [.. editor.Selection.Bones] : [];

    private void Replan()
    {
        Plan = File != null && editor.Actor is { } actor
            ? ImportChoice.Plan(File, Options, actor.Body.Model, Selected(), editor.Filter.Categories)
            : null;
    }

    /// <summary>Begins the preview once every partial has a fresh capture; with apply on select, applies it at once.</summary>
    private void Begin()
    {
        if (editor.Actor is not { } actor || !session.GPose.IsGPosing)
            return;
        var keys = Keys(actor);
        if (keys.Count == 0)
        {
            pending = false;
            Message = "This character has no pose to import onto.";
            return;
        }
        if (keys.Any(key => session.Captures.Latest(key) == null))
            return;
        // A gesture under way (a drag) finishes first; the preview begins after it.
        if (session.Gestures.Active != null || !session.Gestures.BeginGroup(keys, yields: !applyPending))
            return;
        group = session.Gestures.Group;
        uncopied = 0;
        previewActor = actor.ObjectIndex;
        previewSlot = editor.Slot;
        pending = false;
        Message = null;
        Send();
        if (!applyPending)
            return;
        applyPending = false;
        if (dirty)
        {
            session.Gestures.CancelGroup();
            group = null;
            Message = "The import was refused.";
            return;
        }
        Apply();
    }

    /// <summary>Sends every partial its target from the file, worked out on the pose it had before the preview.</summary>
    private void Send()
    {
        if (group == null || File == null || editor.Actor is not { } actor)
            return;
        previewSelection = Selected();
        Plan = ImportChoice.Plan(File, Options, actor.Body.Model, previewSelection, editor.Filter.Categories);
        var plan = Plan;
        var missed = false;
        foreach (var member in group.Members)
        {
            var partial = member.Partial;
            if (!session.Gestures.Update(member.Key, pose => ImportChoice.Target(plan, partial, pose)))
                missed = true;
        }
        dirty = missed;
    }

    private void Unwatch()
    {
        foreach (var key in watched)
            session.Captures.Unwatch(key);
        watched.Clear();
    }

    /// <summary>
    /// Saves the actor's final pose to <paramref name="path"/> in Brio's shape: the body, face and hair bones merged by name (a later
    /// partial's over an earlier one's, partial roots but the skeleton's own left out, as Brio exports), the actor's place as absolute
    /// values and as Brio's difference from where the game had it, and the metadata Brio writes. With <paramref name="remember"/> its folder
    /// is the dialogs' next start (not for the Bridge tool's saves). Null when saved, else why not.
    /// </summary>
    public unsafe string? Export(string path, bool remember = true)
    {
        if (Previewing || pending)
            return "Apply or cancel the preview first.";
        if (PoseFiles.NameProblem(System.IO.Path.GetFileNameWithoutExtension(path)) is { } problem)
            return problem;
        if (editor.Actor is not { } actor || session.Tracker.Validate(actor) is var character && character == null)
            return "No actor to save.";
        var bones = ImmutableDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);
        foreach (var partial in actor.Body.Model.Partials)
        {
            if (partial is not { Bones.Length: > 0 })
                continue;
            var capture = session.Captures.Latest(new PartialKey(actor.ObjectIndex, SkeletonSlot.Body, partial.Index));
            if (capture == null || capture.Partial != partial)
                return "The pose isn't copied yet; try again.";
            foreach (var bone in partial.Bones)
                if (!(bone.IsPartialRoot && !bone.IsSkeletonRoot))
                    bones[bone.Name] = capture.Final[bone.Index];
        }
        if (bones.Count == 0)
            return "The actor has no pose to save.";
        var absolute = editor.ModelNow() is { } now ? new MotionTransform(now.Position, now.Rotation, now.Scale) : (MotionTransform?)null;
        MotionTransform? difference = session.Transforms.Get(actor.ObjectIndex) is { } moved
            ? new MotionTransform(moved.Value.Position - moved.Original.Position,
                System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.Conjugate(moved.Original.Rotation) * moved.Value.Rotation),
                moved.Value.Scale - moved.Original.Scale)
            : null;
        var file = new PoseFile("Instant", bones.ToImmutable())
        {
            ModelDifference = difference,
            ModelAbsoluteValues = absolute,
            ModelId = character->ModelContainer.ModelCharaId,
            RaceSexId = RaceSexId(actor.Body.RaceCode),
            // Brio's FaceType: the customize data's sixth byte.
            FaceId = actor.Body.IsHuman ? ((byte*)&character->DrawData.CustomizeData)[5] : null,
            GameVersion = GameFramework.Instance() != null ? GameFramework.Instance()->GameVersionString : null,
        };
        try
        {
            PoseFiles.Save(path, PoseFiles.Write(file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            return $"The pose wasn't saved: {e.Message}";
        }
        if (remember && System.IO.Path.GetDirectoryName(path) is { Length: > 0 } folder && folder != config.PoseFolder)
        {
            config.PoseFolder = folder;
            save();
        }
        Message = $"Saved {System.IO.Path.GetFileName(path)}.";
        return null;
    }

    /// <summary>
    /// Brio's race and sex data path as text ("101", "1801") from the skeleton's race code ("c0101"), an NPC's variant ("c0104") read as
    /// the player's; null for anything not a human.
    /// </summary>
    private static string? RaceSexId(string raceCode)
    {
        if (raceCode.Length != 5 || !int.TryParse(raceCode.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            return null;
        return (id - id % 10 + 1).ToString(CultureInfo.InvariantCulture);
    }

    public void Dispose()
    {
        loading?.Cancel();
        loading = null;
        Close();
    }
}
