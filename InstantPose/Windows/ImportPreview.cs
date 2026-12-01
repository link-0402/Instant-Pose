using System.Collections.Immutable;
using System.Globalization;
using Dalamud.Plugin.Services;
using GameFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// The pose file panel's state: the pose being read and the import's live preview (p2-map section 2), Ktisis's preview
/// (<c>Interface/KTK/PreviewNode.cs</c>) on Instant Pose's gestures. The pose comes from a source (p2-map section 5): a .pose, .cmp or
/// .livepose file, the clipboard, Brio's A-pose or T-pose, another actor's pose, or the actor's last import again; every one goes through
/// the same options and preview. The preview is a group gesture on every body partial of the actor left open: an option change sends the
/// targets again, Apply ends it as one undo step, Cancel puts the actor back. It is cancelled on every path that could strand it, checked
/// once a tick in <see cref="Tick"/>: the panel not drawn (window closed, tab switched, panel shut), another actor or slot picked, GPose
/// ended, the actor gone, a partial rebuilt; another tool beginning cancels it in <see cref="PoseGestures.Yield"/>; a new source and the
/// plugin's unloading cancel it here. The panel also keeps the actor's stash (its edits, given back as one undo step), the importer presets,
/// and exports the actor's final pose to a file (with Brio's metadata when given) or to the clipboard. Framework thread only, but for the
/// reading of a file or the clipboard, which runs on a task.
/// </summary>
internal sealed class ImportPreview(PoseSession session, PoseEditor editor, Configuration config, Action save, Func<bool> uiHidden, IPluginLog log)
    : IDisposable
{
    // The panel counts as shown while it was drawn within this many session frames.
    private const int SeenFrames = 2;

    // A member partial not copied for this many ticks strands the preview.
    private const int UncopiedFrames = 30;

    // Another actor's pose not copied within this many ticks is given up.
    private const int CopyFrames = 30;

    private sealed record Loaded(CancellationTokenSource Source, ImportSource? Read, string? Error);

    // The partials this preview put a watch on, taken off when the panel goes.
    private readonly HashSet<PartialKey> watched = [];
    // Another actor's partials watched while its pose is copied as a source.
    private readonly HashSet<PartialKey> copyWatched = [];
    private CancellationTokenSource? loading;
    private Loaded? loaded;
    private GestureGroup? group;
    // A preview to begin once every partial has a fresh capture, and whether it applies at once (apply on select).
    private bool pending;
    private bool applyPending;
    // The source being read applies at once when its preview begins (a double click in the library).
    private bool applyNext;
    // Whether the last send missed a partial, so the next tick sends again.
    private bool dirty;
    private long seen = -1;
    // The frame the body's watches were last kept (the panel or the details window drawn).
    private long watching = -1;
    private int previewActor = -1;
    private SkeletonSlot previewSlot = SkeletonSlot.Body;
    private string[] previewSelection = [];
    private int uncopied;
    // The actor whose pose is being copied as a source, -1 for none, and for how many ticks.
    private int copyActor = -1;
    private int copyTicks;
    // Options set without saving them (the Bridge tool's, or a reapply's), over the saved ones; whether a reapply set them.
    private ImportOptions? unsaved;
    private bool reapplied;
    // The unsaved options a reapply set aside, back when its options go with it.
    private ImportOptions? beforeReapply;
    // Presets changed without saving them (the Bridge tool's), over the saved ones.
    private Dictionary<string, ImportOptions>? unsavedPresets;

    /// <summary>The file picked last, null before the first and for a source that isn't a file.</summary>
    public string? Path { get; private set; }

    /// <summary>The pose to import and where it came from, null while reading or after an error.</summary>
    public ImportSource? Source { get; private set; }

    /// <summary>The pose read, null while reading or after an error (a .livepose's names only its adjusted bones).</summary>
    public PoseFile? File => Source?.File;

    /// <summary>What the source being read or shown is called: the file's name, "Clipboard", "A-pose", the actor's name.</summary>
    public string? Label { get; private set; }

    public bool Loading => loading != null || copyActor >= 0;

    /// <summary>Why the source couldn't be read, null when it could.</summary>
    public string? Error { get; private set; }

    public ImportOptions Options => unsaved ?? config.ImportOptions;

    /// <summary>Whether the options are a reapply's: changes to them aren't saved.</summary>
    public bool Reapplied => reapplied;

    /// <summary>The import worked out for the actor, its selection and the options, null without a source.</summary>
    public ImportPlan? Plan { get; private set; }

    /// <summary>Whether this panel's preview is open.</summary>
    public bool Previewing => group != null && session.Gestures.Group == group;

    /// <summary>Whether a preview waits for the pose to be copied before it begins.</summary>
    public bool Pending => pending;

    /// <summary>What happened last (applied, cancelled, saved, why not), null before anything.</summary>
    public string? Message { get; private set; }

    /// <summary>The folder the file dialogs start in: the last one used, else the plugin's default.</summary>
    public string? Folder => config.PoseFolder is { } folder && Directory.Exists(folder) ? folder : null;

    /// <summary>The importer presets: the saved ones, or the Bridge tool's changes to them until <see cref="DropUnsaved"/>.</summary>
    public IDictionary<string, ImportOptions> Presets => unsavedPresets ?? config.ImportPresets;

    /// <summary>Whether the chosen actor has an import to reapply.</summary>
    public bool CanReapply => editor.ActorIndex >= 0 && session.LastImports.ContainsKey(editor.ActorIndex);

    /// <summary>Whether the chosen actor has a stash to load.</summary>
    public bool HasStash => editor.ActorIndex >= 0 && session.Stash.ContainsKey(editor.ActorIndex);

    /// <summary>The pose file panel is drawn this frame: keeps the preview alive, lets a pending one begin, and keeps the body watched (<see cref="KeepWatching"/>).</summary>
    public void Seen()
    {
        seen = session.Frame;
        KeepWatching();
    }

    /// <summary>
    /// Something that exports is drawn this frame (the pose file panel, the details window): the body's partials stay watched, so their
    /// copies are there for an export. Doesn't count as the panel shown: a preview still ends, and a pending one doesn't begin, without it.
    /// </summary>
    public void KeepWatching()
    {
        watching = session.Frame;
        // Another actor picked: the last one's partials stop being copied.
        if (watched.Any(key => key.ObjectIndex != editor.ActorIndex))
            foreach (var key in watched.Where(key => key.ObjectIndex != editor.ActorIndex).ToArray())
            {
                // Still needed while that actor's pose is copied as a source: the copy takes the watch over.
                if (copyActor == key.ObjectIndex)
                    copyWatched.Add(key);
                else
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

    // ---- Sources ----

    /// <summary>
    /// Reads <paramref name="path"/> on a task (a .pose, a .cmp or a .livepose, by its extension), cancelling the preview and any reading under
    /// way; the preview begins once it is read. With <paramref name="remember"/> its folder is the file dialogs' next start (not for the library's picks).
    /// </summary>
    public void Load(string path, bool remember = true)
    {
        if (remember && System.IO.Path.GetDirectoryName(path) is { Length: > 0 } folder && folder != config.PoseFolder)
        {
            config.PoseFolder = folder;
            save();
        }
        var name = System.IO.Path.GetFileName(path);
        Read(name, path, token =>
        {
            if (new FileInfo(path).Length > PoseFiles.MaximumBytes)
                throw new InvalidDataException("The file is too large for a pose.");
            var bytes = System.IO.File.ReadAllBytes(path);
            token.ThrowIfCancellationRequested();
            return Parse(name, bytes);
        });
    }

    /// <summary>A file's bytes as a source, by its extension: a .cmp, a .livepose, or else a .pose.</summary>
    public static ImportSource Parse(string name, byte[] bytes)
    {
        var extension = System.IO.Path.GetExtension(name);
        if (extension.Equals(CmpFiles.Extension, StringComparison.OrdinalIgnoreCase))
            return new ImportSource(SourceKind.Cmp, name, CmpFiles.Parse(bytes));
        if (extension.Equals(LivePoses.Extension, StringComparison.OrdinalIgnoreCase))
            return LivePoses.Source(name, LivePoses.Parse(bytes));
        return ImportSource.Of(PoseFiles.Parse(bytes), name);
    }

    /// <summary>Reads <paramref name="text"/> (the clipboard's) on a task: Brio's clipboard format or a .pose file's text.</summary>
    public void Paste(string text) =>
        Read("Clipboard", null, _ => new ImportSource(SourceKind.Clipboard, "Clipboard", PoseClipboard.Decode(text)));

    /// <summary>Takes Brio's A-pose or T-pose (<see cref="BuiltInPoses"/>).</summary>
    public void LoadBuiltIn(string name)
    {
        ImportSource source;
        try
        {
            source = BuiltInPoses.Load(name);
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException)
        {
            Begin(null, null);
            Error = e.Message;
            return;
        }
        Take(source);
    }

    /// <summary>Copies another tracked actor's pose as it shows now (its final pose, through the writer's copies) as the source. False when it isn't tracked.</summary>
    public bool LoadActor(int objectIndex)
    {
        if (session.Tracker.Find(objectIndex) is not { } actor)
            return false;
        Begin(actor.Name, null);
        copyActor = objectIndex;
        copyTicks = 0;
        foreach (var partial in actor.Body.Model.Partials)
            if (partial is { Bones.Length: > 0 } && new PartialKey(objectIndex, SkeletonSlot.Body, partial.Index) is var key && session.Captures.Watch(key))
                copyWatched.Add(key);
        return true;
    }

    /// <summary>Imports the actor's last applied source again with the options it ran with (held without saving them). False when there is none.</summary>
    public bool Reapply()
    {
        if (!session.LastImports.TryGetValue(editor.ActorIndex, out var last))
            return false;
        Begin(last.Source.Label, null);
        // The options first: the preview queued next reads apply on open from them.
        beforeReapply = unsaved;
        unsaved = last.Options;
        reapplied = true;
        Opened(last.Source);
        return true;
    }

    /// <summary>Takes a source already read (a built-in pose, a reapply, the Bridge tool's file) as if it had been picked; <paramref name="path"/> for a file.</summary>
    public void Take(ImportSource source, string? path = null)
    {
        Begin(source.Label, path);
        Opened(source);
    }

    /// <summary>
    /// The source picked applies at once, as apply on select does (a double click in the library): now when its preview is open, else as it
    /// begins. False when there is no source being read, waiting or previewed.
    /// </summary>
    public bool ApplyWhenOpen()
    {
        if (Previewing)
            return Apply();
        if (pending)
            applyPending = true;
        else if (Loading)
            applyNext = true;
        else
            return false;
        return true;
    }

    /// <summary>Cancels the preview, any reading under way and another actor's copying, and starts on a new source.</summary>
    private void Begin(string? label, string? path)
    {
        Cancel(null);
        loading?.Cancel();
        loading = null;
        applyNext = false;
        StopCopy();
        // Options a reapply held go with it.
        if (reapplied)
        {
            unsaved = beforeReapply;
            reapplied = false;
        }
        Label = label;
        Path = path;
        Source = null;
        Plan = null;
        Error = null;
        Message = null;
    }

    /// <summary>Runs <paramref name="read"/> on a task; the preview begins once it has read the source.</summary>
    private void Read(string label, string? path, Func<CancellationToken, ImportSource> read)
    {
        Begin(label, path);
        var source = new CancellationTokenSource();
        loading = source;
        var token = source.Token;
        _ = Task.Run(() =>
        {
            ImportSource? result = null;
            string? error = null;
            try
            {
                result = read(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            // Any other failure is the source's: the reading must always end, or Open would stay disabled.
            catch (Exception e)
            {
                error = e.Message;
            }
            if (!token.IsCancellationRequested)
                Interlocked.Exchange(ref loaded, new Loaded(source, result, error));
        }, token);
    }

    // ---- Options and presets ----

    /// <summary>
    /// New options for this import and the next: the plan worked out again and the preview sent again. Saved in the configuration with
    /// <paramref name="persist"/>; without (the Bridge tool), they hold until <see cref="DropUnsaved"/> or the next saved change. While a
    /// reapply's options are in use they change those alone, never saved, and go with them when the next source is picked.
    /// </summary>
    public void SetOptions(ImportOptions options, bool persist = true)
    {
        if (options == Options)
            return;
        if (persist && !reapplied)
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

    /// <summary>Back to the saved options and presets, dropping those changed without saving.</summary>
    public void DropUnsaved()
    {
        unsavedPresets = null;
        reapplied = false;
        if (unsaved == null)
            return;
        unsaved = null;
        Replan();
        if (Previewing)
            Send();
    }

    /// <summary>Applies a preset's options (the apply-on-open switch kept). False when there is no such preset.</summary>
    public bool ApplyPreset(string name, bool persist = true)
    {
        if (ImportPresets.Find(Presets, name, editor.Filter.Categories) is not { } preset)
            return false;
        SetOptions(ImportPresets.Applied(preset, Options), persist);
        Message = $"Preset '{name}' applied.";
        return true;
    }

    /// <summary>Saves the options as a preset; the name saved. <see cref="ArgumentException"/> for a bad name.</summary>
    public string SavePreset(string name, bool persist = true) => ChangePresets(presets => ImportPresets.Save(presets, name, Options), persist);

    /// <summary>Renames a saved preset. Null when renamed, else why not.</summary>
    public string? RenamePreset(string from, string to, bool persist = true) => ChangePresets(presets => ImportPresets.Rename(presets, from, to), persist);

    /// <summary>Deletes a saved preset; false for a built-in or a name not saved.</summary>
    public bool DeletePreset(string name, bool persist = true) => ChangePresets(presets => ImportPresets.Delete(presets, name), persist);

    /// <summary>A change to the presets: to the saved ones with <paramref name="persist"/>, else to a copy that holds until <see cref="DropUnsaved"/>.</summary>
    private T ChangePresets<T>(Func<IDictionary<string, ImportOptions>, T> change, bool persist)
    {
        if (!persist)
            return change(unsavedPresets ??= new Dictionary<string, ImportOptions>(config.ImportPresets));
        unsavedPresets = null;
        var result = change(config.ImportPresets);
        save();
        return result;
    }

    // ---- The preview ----

    /// <summary>Opens the preview again after an apply or a cancel. False without a source.</summary>
    public bool Restart()
    {
        if (Source == null || Previewing)
            return false;
        pending = true;
        applyPending = false;
        Message = null;
        return true;
    }

    /// <summary>Ends the preview as one undo step, remembered for Reapply. False when none is open, or while its last send missed a partial (it is sent again next tick).</summary>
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
        if (Source != null)
            session.LastImports[previewActor] = (Source, Options);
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

    /// <summary>The panel went (window closed): the preview, the reading and another actor's copying are cancelled, the watches come off.</summary>
    public void Close()
    {
        Cancel(null);
        StopCopy();
        Unwatch();
    }

    /// <summary>Once a framework tick: takes a source read, ends a preview whose panel or actor went, and begins or sends a preview due.</summary>
    public void Tick(IFramework _)
    {
        try
        {
            if (Interlocked.Exchange(ref loaded, null) is { } done && done.Source == loading)
            {
                loading = null;
                done.Source.Dispose();
                Error = done.Error;
                if (done.Read != null)
                    Opened(done.Read);
            }
            // With the game's UI hidden (for a screenshot) the panel isn't drawn but hasn't closed: it counts as seen.
            if (uiHidden())
            {
                if (seen >= 0)
                    seen = session.Frame;
                if (watching >= 0)
                    watching = session.Frame;
            }
            var shown = seen >= 0 && session.Frame - seen <= SeenFrames;
            var kept = watching >= 0 && session.Frame - watching <= SeenFrames;
            if (copyActor >= 0)
                Copy(shown);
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
            if (!kept)
            {
                if (watched.Count > 0)
                    Unwatch();
                watching = -1;
            }
            if (!shown)
            {
                pending = false;
                seen = -1;
            }
            else if (pending && Source != null)
                Begin();
        }
        catch (Exception error)
        {
            log.Error(error, "The pose import failed.");
            Cancel(null);
            StopCopy();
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

    private void Opened(ImportSource source)
    {
        Source = source;
        Label = source.Label;
        Replan();
        pending = true;
        applyPending = Options.ApplyOnSelect || applyNext;
        applyNext = false;
    }

    /// <summary>Another actor's pose being copied: taken as the source once every body partial has a fresh copy, given up after a while or when the panel goes.</summary>
    private void Copy(bool shown)
    {
        var actor = session.Tracker.Find(copyActor);
        if (!shown || actor == null || !session.GPose.IsGPosing)
        {
            StopCopy();
            Error = "The actor's pose couldn't be copied: it went, or the panel closed.";
            return;
        }
        if (Bones(actor, out _) is { } bones)
        {
            StopCopy();
            Opened(new ImportSource(SourceKind.Character, actor.Name, new PoseFile("Instant", bones) { RaceSexId = RaceSexId(actor.Body.RaceCode) }));
            return;
        }
        if (++copyTicks > CopyFrames)
        {
            StopCopy();
            Error = "The actor's pose couldn't be copied.";
        }
    }

    private void StopCopy()
    {
        copyActor = -1;
        foreach (var key in copyWatched)
            if (!watched.Contains(key))
                session.Captures.Unwatch(key);
        copyWatched.Clear();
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
        Plan = Source != null && editor.Actor is { } actor
            ? ImportChoice.Plan(Source, Options, actor.Body.Model, Selected(), editor.Filter.Categories)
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

    /// <summary>
    /// Sends every partial its target from the source, worked out on the pose it had before the preview: a .livepose's adjustments played
    /// on the newest base pose in place of the edits they replace (<see cref="LivePoses.Target"/>), any other source's pose chosen bone by
    /// bone (<see cref="ImportChoice.Target"/>).
    /// </summary>
    private void Send()
    {
        if (group == null || Source == null || editor.Actor is not { } actor)
            return;
        previewSelection = Selected();
        Plan = ImportChoice.Plan(Source, Options, actor.Body.Model, previewSelection, editor.Filter.Categories);
        var plan = Plan;
        var missed = false;
        foreach (var member in group.Members)
        {
            var partial = member.Partial;
            var key = member.Key;
            var start = member.StartOffsets;
            var sent = plan.Source.Live != null
                ? session.Gestures.Update(key, pose => session.Captures.Latest(key) is { } capture ? LivePoses.Target(plan, partial, capture.Base, start, pose) : null)
                : session.Gestures.Update(key, pose => ImportChoice.Target(plan, partial, pose));
            missed |= !sent;
        }
        dirty = missed;
    }

    private void Unwatch()
    {
        foreach (var key in watched)
            if (!copyWatched.Contains(key))
                session.Captures.Unwatch(key);
        watched.Clear();
    }

    // ---- The stash ----

    /// <summary>Keeps the actor's edits in its stash (Brio's "To Stash", as edits). Refused while a preview is open, whose edits aren't the pose's yet.</summary>
    public bool StashEdits()
    {
        if (editor.Actor is not { } actor)
            return false;
        if (Previewing || pending)
        {
            Message = "Apply or cancel the preview first.";
            return false;
        }
        var snapshot = session.Edits.Snapshot;
        session.Stash[actor.ObjectIndex] = snapshot;
        var count = EditStore.ActorEdits(snapshot, actor.ObjectIndex).Length;
        Message = $"Stashed {count} {(count == 1 ? "edit" : "edits")}.";
        return true;
    }

    /// <summary>Gives the actor its stashed edits back as one undo step (an open preview is cancelled first). False when there is no stash or nothing changed.</summary>
    public bool LoadStash()
    {
        if (editor.Actor is not { } actor || !session.Stash.TryGetValue(actor.ObjectIndex, out var stash))
            return false;
        if (session.Gestures.Active != null || editor.ModelEditing)
        {
            Message = "Finish the edit under way first.";
            return false;
        }
        Cancel(null);
        var changed = session.Gestures.Replace(actor.ObjectIndex, stash);
        Message = changed ? "Loaded the stash: one undo step." : "The stash holds the edits the actor has.";
        return changed;
    }

    // ---- Export ----

    /// <summary>
    /// The actor's final pose by bone name: the body, face and hair bones merged (a later partial's over an earlier one's, partial roots but
    /// the skeleton's own left out, as Brio exports). Null, with why in <paramref name="problem"/>, while a partial isn't copied.
    /// </summary>
    private ImmutableDictionary<string, MotionTransform>? Bones(ActorPose actor, out string? problem)
    {
        var bones = ImmutableDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);
        foreach (var partial in actor.Body.Model.Partials)
        {
            if (partial is not { Bones.Length: > 0 })
                continue;
            var capture = session.Captures.Latest(new PartialKey(actor.ObjectIndex, SkeletonSlot.Body, partial.Index));
            if (capture == null || capture.Partial != partial)
            {
                problem = "The pose isn't copied yet; try again.";
                return null;
            }
            foreach (var bone in partial.Bones)
                if (!(bone.IsPartialRoot && !bone.IsSkeletonRoot))
                    bones[bone.Name] = capture.Final[bone.Index];
        }
        problem = bones.Count == 0 ? "The actor has no pose to save." : null;
        return problem == null ? bones.ToImmutable() : null;
    }

    /// <summary>
    /// The actor's final pose as a file in Brio's shape: its bones (<see cref="Bones"/>), the actor's place as absolute values and as Brio's
    /// difference from where the game had it, and the metadata Brio writes. Null, with why in <paramref name="problem"/>, when it can't be made.
    /// </summary>
    private PoseFile? Exported(out string? problem)
    {
        if (editor.Actor is not { } actor)
        {
            problem = "No actor to save.";
            return null;
        }
        return PoseOf(actor, out problem);
    }

    /// <summary>
    /// <paramref name="actor"/>'s final pose as a file in Brio's shape, any tracked actor (the autosave's): see <see cref="Exported"/>. Its
    /// body partials must be watched, or have edits, for their copies to be there. Null, with why in <paramref name="problem"/>, when it can't be made.
    /// </summary>
    public unsafe PoseFile? PoseOf(ActorPose actor, out string? problem)
    {
        // A preview's edits aren't the pose's yet, whichever actor is asked for.
        if (Previewing || pending)
        {
            problem = "Apply or cancel the preview first.";
            return null;
        }
        if (session.Tracker.Validate(actor) is var character && character == null)
        {
            problem = "No actor to save.";
            return null;
        }
        if (Bones(actor, out problem) is not { } bones)
            return null;
        var model = session.Transforms.Get(actor.ObjectIndex) is { } pose ? pose.Value : session.Models.Read(actor);
        var absolute = model is { } now ? new MotionTransform(now.Position, now.Rotation, now.Scale) : (MotionTransform?)null;
        MotionTransform? difference = session.Transforms.Get(actor.ObjectIndex) is { } moved
            ? new MotionTransform(moved.Value.Position - moved.Original.Position,
                System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.Conjugate(moved.Original.Rotation) * moved.Value.Rotation),
                moved.Value.Scale - moved.Original.Scale)
            : null;
        return new PoseFile("Instant", bones)
        {
            ModelDifference = difference,
            ModelAbsoluteValues = absolute,
            ModelId = character->ModelContainer.ModelCharaId,
            RaceSexId = RaceSexId(actor.Body.RaceCode),
            // Brio's FaceType: the customize data's sixth byte.
            FaceId = actor.Body.IsHuman ? ((byte*)&character->DrawData.CustomizeData)[5] : null,
            GameVersion = GameFramework.Instance() != null ? GameFramework.Instance()->GameVersionString : null,
        };
    }

    /// <summary>
    /// Saves the actor's final pose to <paramref name="path"/> in Brio's shape (<see cref="Exported"/>), with <paramref name="metadata"/> when
    /// given (Brio's export with metadata). With <paramref name="remember"/> its folder is the dialogs' next start (not for the Bridge tool's
    /// saves). Null when saved, else why not.
    /// </summary>
    public string? Export(string path, PoseMetadata? metadata = null, bool remember = true)
    {
        if (PoseFiles.NameProblem(System.IO.Path.GetFileNameWithoutExtension(path)) is { } problem)
            return problem;
        if (Exported(out problem) is not { } file)
            return problem;
        if (metadata != null)
            file = metadata.ApplyTo(file);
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

    /// <summary>The actor's final pose as Brio's clipboard text (<see cref="PoseClipboard.Encode"/>); null, with why in <paramref name="problem"/>, when it can't be made.</summary>
    public string? ClipboardText(out string? problem)
    {
        if (Exported(out problem) is not { } file)
            return null;
        Message = "Copied the pose to the clipboard.";
        return PoseClipboard.Encode(file);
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
