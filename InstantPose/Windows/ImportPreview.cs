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
/// the same options and preview. The preview is a group gesture on every body partial of the actor, and on the partials of the weapons and
/// props the import takes, left open: an option change sends the targets again (and begins the group again when the slots it takes
/// changed), Apply ends it as one undo step, Cancel puts the actor back. The file's actor transform, when taken, is set on the actor while
/// the group is open, so the group's undo step and every cancel hold it too (<see cref="PoseGestures"/>). The open preview is the pose
/// applied (the face bones it writes hold no expression weight, <see cref="SendWeights"/>): exports, autosaves and scene saves take it as it
/// shows, and when the user moves on it is kept as one undo step (<see cref="Commit"/>), as Apply keeps it: the panel not drawn (window
/// closed, another pick shown, panel shut), another actor or slot picked, the stash kept or loaded, another tool beginning
/// (<see cref="PoseGestures.Yield"/>), a body partial rebuilt (a redraw) or no longer copied. A new source on the same actor and slot
/// replaces it once it opens, beginning from the pose before it, as Reapply does; one that can't be read leaves it open (<see cref="Failed"/>).
/// It is cancelled where the actor is lost, checked once a tick in <see cref="Tick"/>: GPose ended, the actor gone; and by the import
/// failing, an undo, a redo and the plugin's unloading. A weapon or prop drawn, put away or rebuilt begins it again, one no longer copied is
/// left out (<see cref="SlotsChanged"/>).
/// The panel also keeps the actor's stash (its edits, given back as one undo step), the importer presets,
/// and exports the actor's final pose, its weapons and props and its transform to a file (with Brio's metadata when given) or to the
/// clipboard. Framework thread only, but for the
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
    // Whether the last send missed a partial, so the next tick sends again.
    private bool dirty;
    private long seen = -1;
    // The frame the body's watches were last kept (the panel or the details window drawn).
    private long watching = -1;
    private int previewActor = -1;
    private SkeletonSlot previewSlot = SkeletonSlot.Body;
    private string[] previewSelection = [];
    private int uncopied;
    // The weapon and prop slots the open preview was begun for, and how many ticks a preview due has waited for their copies.
    private SkeletonSlot[] previewSlots = [];
    private int slotWait;
    // The weapons and props the preview leaves out until it is opened again: not copied when it began, or no longer, for a while
    // (slotUncopied ticks of the open preview's).
    private readonly HashSet<SkeletonSlot> droppedSlots = [];
    private int slotUncopied;
    // A reapply of an import that moved the actor: the move isn't made again.
    private bool modelLeftOut;
    // Where the actor stood when the preview began (its override, or where the game had it): the file's actor transform is added to it.
    private ActorTransform? modelStart;
    // The session frame this panel last cancelled its preview in: a move it took back is written back to the game in the session's tick,
    // so the next preview reads where the actor stands only once the session has ticked since.
    private long cancelledFrame = -1;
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
    // Whether the source is Make thumbnails' (LoadPreviewOnly), and whether the open preview began from one: never kept, cancelled instead.
    private bool previewOnly;
    private bool groupPreviewOnly;

    /// <summary>The file picked last, null before the first and for a source that isn't a file.</summary>
    public string? Path { get; private set; }

    // The path of the source shown (Source), back in Path when a new source can't be read.
    private string? sourcePath;

    /// <summary>The pose to import and where it came from, null while reading or after an error.</summary>
    public ImportSource? Source { get; private set; }

    /// <summary>The pose read, null while reading or after an error (a .livepose's names only its adjusted bones).</summary>
    public PoseFile? File => Source?.File;

    /// <summary>What the source being read or shown is called: the file's name, "Clipboard", "A-pose", the actor's name.</summary>
    public string? Label { get; private set; }

    public bool Loading => loading != null || copyActor >= 0;

    /// <summary>Why the source couldn't be read, null when it could.</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// The options in use: while Make thumbnails runs its own (<see cref="ThumbnailOptions"/>), else those held without saving them (the
    /// Bridge tool's, a reapply's), else the saved ones.
    /// </summary>
    public ImportOptions Options => MakingThumbnails ? ThumbnailOptions : unsaved ?? config.ImportOptions;

    /// <summary>
    /// Make thumbnails' options, whatever the user's: every bone (no Face or Body only, no selected bones), rotations, the default categories
    /// left out, the actor transform not taken (the actor stays where it was framed) and never applied at once.
    /// </summary>
    public static readonly ImportOptions ThumbnailOptions = new();

    /// <summary>Whether a Make thumbnails run is under way (<see cref="BeginThumbnails"/>): every other source, export and stash is refused.</summary>
    public bool MakingThumbnails { get; private set; }

    /// <summary>
    /// How much of the source's pose the preview takes, 0 to 1 (<see cref="PoseBlend"/>), on the pose from before it. The actor's transform is
    /// taken whole. Back to 1 with a new source and once a preview is kept, so a pose never comes in weak unasked.
    /// </summary>
    public float Strength { get; private set; } = 1;

    /// <summary>Sets <see cref="Strength"/> and sends the open preview again.</summary>
    public void SetStrength(float strength)
    {
        strength = Math.Clamp(strength, 0, 1);
        if (MakingThumbnails || strength == Strength)
            return;
        Strength = strength;
        if (Previewing)
            Resend();
    }

    /// <summary>Whether the options are a reapply's: changes to them aren't saved.</summary>
    public bool Reapplied => reapplied;

    /// <summary>The import worked out for the actor, its selection and the options, null without a source.</summary>
    public ImportPlan? Plan { get; private set; }

    /// <summary>Whether this panel's preview is open.</summary>
    public bool Previewing => group != null && session.Gestures.Group == group;

    /// <summary>Whether a preview waits for the pose to be copied before it begins.</summary>
    public bool Pending => pending;

    /// <summary>Whether this panel's preview is open and its last send reached every partial.</summary>
    public bool Sent => Previewing && !dirty;

    /// <summary>Whether Make thumbnails' load is being read or previewed (<see cref="LoadPreviewOnly"/>): the pose shown isn't the actor's.</summary>
    public bool PreviewOnly => previewOnly || Previewing && groupPreviewOnly;

    /// <summary>What happened last (applied, cancelled, saved, why not), null before anything.</summary>
    public string? Message { get; private set; }

    /// <summary>Why the open preview couldn't move the actor by the file's transform, null when it could or wasn't asked to.</summary>
    public string? ModelProblem { get; private set; }

    /// <summary>
    /// What the preview leaves out that the options ask for: a weapon or prop not copied (<see cref="droppedSlots"/>), the actor transform
    /// on a reapply. Null when nothing.
    /// </summary>
    public string? LeftOut
    {
        get
        {
            var notes = new List<string>();
            if (droppedSlots.Count > 0)
                notes.Add($"The {string.Join(" and ", droppedSlots.Order().Select(slot => SlotChoice.Label(slot).ToLowerInvariant()))} " +
                          $"{(droppedSlots.Count == 1 ? "isn't" : "aren't")} ready, so the preview skips {(droppedSlots.Count == 1 ? "it" : "them")}.");
            if (reapplied && modelLeftOut && !Options.ModelTransform)
                notes.Add("The actor transform isn't applied again.");
            return notes.Count > 0 ? string.Join(" ", notes) : null;
        }
    }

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
    /// Whether every partial an export of <paramref name="actor"/> reads (<see cref="PoseKeys"/>) has its copy from the writer's latest frame,
    /// of the skeleton the actor has now.
    /// </summary>
    public static bool PoseCopied(PoseSession session, ActorPose actor) => PoseKeys(actor).All(key =>
        session.Captures.Latest(key) is { } capture && capture.Partial == actor.Slots[(int)key.Slot].Model.Partial(key.Partial));

    /// <summary>
    /// The partials an export of <paramref name="actor"/> reads (<see cref="PoseOf"/>), to watch: every body partial with bones and every
    /// partial with bones of a weapon, prop or ornament the actor has out now. The autosave and the Bridge tool watch the same.
    /// </summary>
    public static IEnumerable<PartialKey> PoseKeys(ActorPose actor)
    {
        foreach (var slot in actor.Slots)
        {
            if (slot.Slot != SkeletonSlot.Body && slot.DrawObject == 0)
                continue;
            foreach (var partial in slot.Model.Partials)
                if (partial is { Bones.Length: > 0 })
                    yield return new PartialKey(actor.ObjectIndex, slot.Slot, partial.Index);
        }
    }

    /// <summary>
    /// Something that exports is drawn this frame (the pose file panel, the details window): the body's partials and those of the weapons
    /// and props out stay watched (<see cref="PoseKeys"/>), so their copies are there for an export and an import's preview. Doesn't count as
    /// the panel shown: a preview still ends, and a pending one doesn't begin, without it.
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
        foreach (var key in PoseKeys(actor))
            if (session.Captures.Watch(key))
                watched.Add(key);
    }

    // ---- Sources ----

    /// <summary>
    /// Reads <paramref name="path"/> on a task (a .pose, a .cmp or a .livepose, by its extension), keeping the open preview and cancelling any
    /// reading under way; the preview begins once it is read. With <paramref name="remember"/> its folder is the file dialogs' next start (not for the library's picks).
    /// </summary>
    public void Load(string path, bool remember = true)
    {
        if (!Refused())
            ReadFile(path, remember);
    }

    private void ReadFile(string path, bool remember)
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

    /// <summary>
    /// A Make thumbnails run begins (<see cref="PoseThumbnailJob"/>): a preview of the user's open now is kept, as moving on keeps it, one
    /// waiting to begin is dropped, and until <see cref="EndThumbnails"/> the run's options are in use (<see cref="ThumbnailOptions"/>; the
    /// user's are set aside, untouched) and every other source, export and stash is refused.
    /// </summary>
    public void BeginThumbnails()
    {
        if (Previewing && !groupPreviewOnly)
            Commit();
        Cancel(null);
        // A reapply's options go with its source, as a new source's opening drops them.
        if (reapplied)
        {
            unsaved = beforeReapply;
            reapplied = false;
        }
        MakingThumbnails = true;
        Replan();
    }

    /// <summary>The run ended: its load cancelled (<see cref="CancelPreviewOnly"/>), the user's options back in use.</summary>
    public void EndThumbnails()
    {
        CancelPreviewOnly();
        if (!MakingThumbnails)
            return;
        MakingThumbnails = false;
        Replan();
    }

    /// <summary>
    /// Make thumbnails' load (<see cref="PoseThumbnailJob"/>, after <see cref="BeginThumbnails"/>): <paramref name="path"/> read as
    /// <see cref="Load"/> reads it, its folder not remembered, its preview never applied at once and never kept: what would keep it (moving
    /// on, another tool, Apply) cancels it, so no undo step and no reapply come of it.
    /// </summary>
    public void LoadPreviewOnly(string path)
    {
        if (Previewing && !groupPreviewOnly)
            Commit();
        Cancel(null);
        ReadFile(path, remember: false);
        previewOnly = true;
    }

    /// <summary>
    /// Ends Make thumbnails' load: its reading stops and its preview, open or waiting, is cancelled (the actor's edits and transform back as
    /// they were); its source stays, as a plain one. Nothing when the source and the open preview aren't one.
    /// </summary>
    public void CancelPreviewOnly()
    {
        if (previewOnly)
        {
            previewOnly = false;
            loading?.Cancel();
            loading = null;
            Cancel(null);
        }
        else if (Previewing && groupPreviewOnly)
            Cancel(null);
    }

    /// <summary>Whether a source, export or stash must be refused now, a Make thumbnails run being under way; the panel's message says so.</summary>
    private bool Refused()
    {
        if (!MakingThumbnails)
            return false;
        Message = PoseThumbnailPlan.Running;
        return true;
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
    public void Paste(string text)
    {
        if (!Refused())
            Read("Clipboard", null, _ => new ImportSource(SourceKind.Clipboard, "Clipboard", PoseClipboard.Decode(text)));
    }

    /// <summary>
    /// Estimates a pose from a reference picture on a task as the source (<see cref="SourceKind.Image"/>), as a file is read: a new source
    /// cancels it, and its failure is <see cref="Error"/>. <see cref="Working"/> says what runs meanwhile.
    /// </summary>
    public void LoadPicture(string label, Func<CancellationToken, ImportSource> estimate)
    {
        if (Refused())
            return;
        Read(label, null, estimate);
        Working = "Estimating the pose…";
    }

    /// <summary>What the source being read is doing, for the loading line; null for a plain read.</summary>
    public string? Working { get; private set; }

    /// <summary>How many sources began (<see cref="Begin(string?, string?)"/>): a picture waiting to be posed from is dropped once another begins.</summary>
    public int Begun { get; private set; }

    /// <summary>A source that can't start (a picture waiting, no actor picked): named, <paramref name="why"/> its <see cref="Error"/>, the source shown kept.</summary>
    public void Refuse(string label, string why)
    {
        if (Refused())
            return;
        Begin(label, null);
        Failed(why);
    }

    /// <summary>Takes Brio's A-pose or T-pose (<see cref="BuiltInPoses"/>).</summary>
    public void LoadBuiltIn(string name)
    {
        if (Refused())
            return;
        ImportSource source;
        try
        {
            source = BuiltInPoses.Load(name);
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentException)
        {
            Begin(null, null);
            Failed(e.Message);
            return;
        }
        Take(source);
    }

    /// <summary>Copies another tracked actor's pose as it shows now (its final pose, through the writer's copies) as the source. False when it isn't tracked.</summary>
    public bool LoadActor(int objectIndex)
    {
        if (Refused())
            return false;
        if (session.Tracker.Find(objectIndex) is not { } actor)
            return false;
        Begin(session.ShownName(actor), null);
        copyActor = objectIndex;
        copyTicks = 0;
        foreach (var partial in actor.Body.Model.Partials)
            if (partial is { Bones.Length: > 0 } && new PartialKey(objectIndex, SkeletonSlot.Body, partial.Index) is var key && session.Captures.Watch(key))
                copyWatched.Add(key);
        return true;
    }

    /// <summary>
    /// Imports the actor's last applied source again with the options it ran with (held without saving them), but for its actor transform:
    /// the actor already stands where it moved it, so the move isn't made again (said in <see cref="LeftOut"/>). An open preview on the actor
    /// and skeleton shown is the last import: it begins again from the pose before it, with its own options (<see cref="Restart"/>). False
    /// when there is none.
    /// </summary>
    public bool Reapply()
    {
        if (Refused())
            return false;
        if (Previewing && !MovedOn(true))
        {
            Cancel(null);
            return Restart();
        }
        if (!session.LastImports.TryGetValue(editor.ActorIndex, out var last))
            return false;
        Begin(last.Source.Label, null);
        Replace();
        // The options first: the preview queued next reads apply on open from them. Apply on open is the setting's, not the last import's.
        beforeReapply = unsaved;
        unsaved = last.Options with { ModelTransform = false, ApplyOnSelect = config.ImportOptions.ApplyOnSelect };
        modelLeftOut = last.Options.ModelTransform;
        reapplied = true;
        Opened(last.Source);
        return true;
    }

    /// <summary>Takes a source already read (a built-in pose, a reapply, the Bridge tool's file) as if it had been picked; <paramref name="path"/> for a file.</summary>
    public void Take(ImportSource source, string? path = null)
    {
        if (Refused())
            return;
        Begin(source.Label, path);
        Replace();
        Opened(source);
    }

    /// <summary>
    /// Starts on a new source: cancels any reading under way and another actor's copying, and names it. The open preview (or one waiting to
    /// begin) stays until the new source opens (<see cref="Replace"/>), so one that can't be read leaves it as it was (<see cref="Failed"/>).
    /// </summary>
    private void Begin(string? label, string? path)
    {
        loading?.Cancel();
        loading = null;
        StopCopy();
        Label = label;
        Path = path;
        Error = null;
        Message = null;
        Working = null;
        previewOnly = false;
        Begun++;
    }

    /// <summary>
    /// The new source opens: the open preview makes way, then the source's state starts afresh. A preview on the actor and skeleton shown is
    /// replaced: cancelled, so the next one begins from the pose before it and browsing pose after pose never stacks them or adds their moves
    /// up. One the user moved on from (another actor or skeleton picked) is kept (<see cref="Commit"/>) while its source and options are still
    /// its own. Options a reapply held go with it.
    /// </summary>
    private void Replace()
    {
        if (Previewing && MovedOn(true))
            Commit();
        Cancel(null);
        if (reapplied)
        {
            unsaved = beforeReapply;
            reapplied = false;
        }
        Source = null;
        Plan = null;
        Message = null;
        ModelProblem = null;
        modelLeftOut = false;
        droppedSlots.Clear();
        Strength = 1;
    }

    /// <summary>The new source couldn't be read or copied: the source shown (and its open preview) stays, with its name and path; <see cref="Error"/> says why.</summary>
    private void Failed(string error)
    {
        Error = error;
        if (Source == null)
            return;
        Label = Source.Label;
        Path = sourcePath;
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
        // A run's options are its own: the user's stay as they were, unchanged, for after it.
        if (Refused() || options == Options)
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
            Resend();
    }

    /// <summary>
    /// The Settings window's apply on open switch: saved at once, and taken by the options held without saving them (the Bridge tool's, a
    /// reapply's and those it set aside), so it holds whichever options are in use. It changes no plan.
    /// </summary>
    public void SetApplyOnOpen(bool on)
    {
        config.ImportOptions = config.ImportOptions with { ApplyOnSelect = on };
        save();
        if (unsaved != null)
            unsaved = unsaved with { ApplyOnSelect = on };
        if (beforeReapply != null)
            beforeReapply = beforeReapply with { ApplyOnSelect = on };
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
            Resend();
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
    public string SavePreset(string name, bool persist = true) => MakingThumbnails
        ? throw new ArgumentException(PoseThumbnailPlan.Running)
        : ChangePresets(presets => ImportPresets.Save(presets, name, Options), persist);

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
        if (Refused())
            return false;
        if (Source == null || Previewing)
            return false;
        pending = true;
        applyPending = false;
        slotWait = 0;
        droppedSlots.Clear();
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
            Message = "The preview is still updating. Apply again in a moment.";
            return false;
        }
        return Commit();
    }

    /// <summary>
    /// Ends the open preview as the pose applied, one undo step on its actor remembered for Reapply: Apply, and the user moving on (another
    /// actor or slot, the panel gone, another tool, the stash), which keeps what was sent even when the last send missed a partial. False when none is
    /// open, or GPose ended or the actor is gone: that one is cancelled instead (by whoever called, or the next tick).
    /// </summary>
    private bool Commit()
    {
        if (!Previewing || !session.GPose.IsGPosing || session.Tracker.Find(previewActor) == null)
            return false;
        // Make thumbnails' preview is never the pose applied: whatever would keep it cancels it.
        if (groupPreviewOnly)
        {
            Cancel(null);
            return false;
        }
        // The face bones the import writes already hold no expression weight (each send sets them, Send): the step keeps that. Only the
        // store's edits and the weights are pushed, so a group whose partials went stale (a redraw) ends all the same.
        var changed = session.Gestures.EndGroup();
        Message = changed ? "Pose applied." : "Applied. Nothing changed.";
        if (Source != null)
            session.LastImports[previewActor] = (Source, Options);
        Strength = 1;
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
        {
            session.Gestures.CancelGroup();
            cancelledFrame = session.Frame;
        }
        group = null;
        if (was && message != null)
            Message = message;
        return was;
    }

    /// <summary>
    /// The panel went (window closed): the preview is kept (<see cref="Commit"/>), one waiting to begin and another actor's copying are
    /// dropped, the watches come off.
    /// </summary>
    public void Close()
    {
        Commit();
        Cancel(null);
        StopCopy();
        Unwatch();
    }

    /// <summary>
    /// A tracked actor went (<see cref="ActorTracker.ActorRemoved"/>, after the session dropped its captures and ended its gestures): a copy of
    /// its pose as the source and a preview on it or waiting to begin on it end now, and its partials' watches are forgotten without
    /// unwatching, so the next actor at its index (a spawn takes the slot again at once) is never mistaken for it.
    /// </summary>
    public void ActorRemoved(int objectIndex)
    {
        watched.RemoveWhere(key => key.ObjectIndex == objectIndex);
        copyWatched.RemoveWhere(key => key.ObjectIndex == objectIndex);
        if (copyActor == objectIndex)
        {
            StopCopy();
            Error = "Couldn't copy the pose: the actor is gone.";
        }
        if (group != null && previewActor == objectIndex || pending && editor.ActorIndex == objectIndex)
        {
            // The session already ended the group, its edits gone with the actor's. GPose's end drops every actor.
            Cancel(null);
            Message = session.GPose.IsGPosing ? "Cancelled: the actor is gone." : "Cancelled: GPose ended.";
        }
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
                if (done.Read != null)
                {
                    Replace();
                    Opened(done.Read);
                }
                else
                    Failed(done.Error ?? "The source couldn't be read.");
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
                else if (Strands() is { } end)
                {
                    // A partial gone stale is never sent to again: what was sent is kept as it is, or the whole preview cancelled.
                    if (!end.Keep)
                        Cancel(end.Why);
                    else if (Commit())
                        Message = end.Why;
                }
                else if (MovedOn(shown))
                {
                    // A send that missed a partial goes once more while the editor still has the preview's actor.
                    if (dirty)
                        Send();
                    Commit();
                }
                else if (SlotsChanged())
                    Again();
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
            Message = $"Import failed: {error.Message}";
        }
    }

    /// <summary>
    /// Why the open preview must end now, and whether what was sent is kept, or null while it can stay. GPose ended or the actor gone cancel
    /// it; a body partial rebuilt (a redraw) or no longer copied keep it as sent, its edits being kept by bone name. The weapons and props are
    /// <see cref="SlotsChanged"/>'s.
    /// </summary>
    private (string Why, bool Keep)? Strands()
    {
        if (!session.GPose.IsGPosing)
            return ("Cancelled: GPose ended.", false);
        if (session.Tracker.Find(previewActor) == null)
            return ("Cancelled: the actor is gone.", false);
        var copied = true;
        foreach (var member in group!.Members)
        {
            if (member.Key.Slot != SkeletonSlot.Body)
                continue;
            var capture = session.Captures.Latest(member.Key);
            if (capture != null && capture.Partial != member.Partial)
                return ("Pose applied (the actor changed).", true);
            copied &= capture != null;
        }
        uncopied = copied ? 0 : uncopied + 1;
        if (uncopied > UncopiedFrames)
            return ("Pose applied (lost track of the actor's pose).", true);
        return null;
    }

    /// <summary>Whether the user moved on from the open preview, which is then kept: the panel not drawn, another actor or slot picked.</summary>
    private bool MovedOn(bool shown) => !shown || editor.ActorIndex != previewActor || editor.Actor == null || editor.Slot != previewSlot;

    /// <summary>
    /// Whether the open preview must begin again on other weapons and props (a group's partials are fixed when it begins): one drawn or put
    /// away since (<see cref="ImportChoice.TakenSlots"/> no longer the preview's), or one of the preview's rebuilt; or one that stopped being
    /// copied for a while, left out from then on (<see cref="droppedSlots"/>) rather than cancelling the body's preview with it.
    /// </summary>
    private bool SlotsChanged()
    {
        var late = new HashSet<SkeletonSlot>();
        foreach (var member in group!.Members)
        {
            if (member.Key.Slot == SkeletonSlot.Body)
                continue;
            var capture = session.Captures.Latest(member.Key);
            if (capture == null)
                late.Add(member.Key.Slot);
            else if (capture.Partial != member.Partial)
                return true;
        }
        slotUncopied = late.Count == 0 ? 0 : slotUncopied + 1;
        if (slotUncopied > UncopiedFrames)
        {
            droppedSlots.UnionWith(late);
            return true;
        }
        return Source != null && editor.Actor is { } actor &&
               !ImportChoice.TakenSlots(Source, Options, slot => LiveSlot(actor, slot)).Except(droppedSlots).SequenceEqual(previewSlots);
    }

    /// <summary>Cancels the open preview to begin it again next tick, with its options and the slots it leaves out.</summary>
    private void Again()
    {
        Cancel(null);
        pending = true;
        slotWait = 0;
    }

    private void Opened(ImportSource source)
    {
        Source = source;
        Label = source.Label;
        sourcePath = Path;
        droppedSlots.Clear();
        Replan();
        pending = true;
        slotWait = 0;
        applyPending = Options.ApplyOnSelect && !previewOnly;
    }

    /// <summary>Another actor's pose being copied: taken as the source once every body partial has a fresh copy, given up after a while or when the panel goes.</summary>
    private void Copy(bool shown)
    {
        var actor = session.Tracker.Find(copyActor);
        if (!shown || actor == null || !session.GPose.IsGPosing)
        {
            StopCopy();
            Failed("Couldn't copy the pose: the actor is gone or the panel closed.");
            return;
        }
        if (Bones(actor, out _) is { } bones)
        {
            StopCopy();
            var source = new ImportSource(SourceKind.Character, session.ShownName(actor), new PoseFile("Instant", bones) { RaceSexId = RaceSexId(actor.Body.RaceCode) });
            Replace();
            Opened(source);
            return;
        }
        if (++copyTicks > CopyFrames)
        {
            StopCopy();
            Failed("Couldn't copy the actor's pose.");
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

    /// <summary>
    /// The partials of <paramref name="slot"/> a pose goes on (the import's, the scene loader's, the IPC's): every one with bones, a rest
    /// pose and parents before their children.
    /// </summary>
    internal static List<PartialKey> Keys(ActorPose actor, SkeletonSlot slot)
    {
        var keys = new List<PartialKey>();
        foreach (var partial in actor.Slots[(int)slot].Model.Partials)
            if (partial is { Bones.Length: > 0, Description: not null } && OffsetConverter.Fits(partial))
                keys.Add(new PartialKey(actor.ObjectIndex, slot, partial.Index));
        return keys;
    }

    private string[] Selected() => editor.Slot == SkeletonSlot.Body ? [.. editor.Selection.Bones] : [];

    /// <summary>The slot's skeleton when the actor has something out there with bones (a weapon drawn or sheathed, a prop), else null.</summary>
    internal static Skeleton? LiveSlot(ActorPose actor, SkeletonSlot slot) =>
        actor.Slots[(int)slot] is { DrawObject: not 0 } live && live.Model.Partials.Any(partial => partial is { Bones.Length: > 0 }) ? live.Model : null;

    /// <summary>The import worked out for <paramref name="actor"/>: its body, its weapons and props out, and whether its transform can be set.</summary>
    private ImportPlan PlanFor(ImportSource source, ActorPose actor, string[] selection) =>
        ImportChoice.Plan(source, Options, actor.Body.Model, selection, editor.Filter.Categories, slot => LiveSlot(actor, slot),
            session.Models.SetPositionHook.State == HookState.Installed);

    private void Replan()
    {
        Plan = Source != null && editor.Actor is { } actor ? PlanFor(Source, actor, Selected()) : null;
    }

    /// <summary>
    /// Begins the preview once every body partial has a fresh capture, and those of the weapons and props it takes (left out when they
    /// aren't copied within a while); with apply on select, applies it at once.
    /// </summary>
    private void Begin()
    {
        if (editor.Actor is not { } actor || !session.GPose.IsGPosing || session.Frame <= cancelledFrame)
            return;
        var keys = Keys(actor, SkeletonSlot.Body);
        if (keys.Count == 0)
        {
            pending = false;
            Message = "This actor has no pose to import onto.";
            return;
        }
        if (keys.Any(key => session.Captures.Latest(key) == null))
            return;
        // The weapons and props out now: one drawn or put away since the source was read counts. One not copied within a while is left
        // out (until the preview is opened again) rather than holding the body's preview back.
        Replan();
        var slots = Plan?.Slots.Except(droppedSlots).ToList() ?? [];
        var late = slots.Where(slot => Keys(actor, slot).Any(key => session.Captures.Latest(key) == null)).ToArray();
        if (late.Length > 0 && ++slotWait <= UncopiedFrames)
            return;
        droppedSlots.UnionWith(late);
        slots.RemoveAll(late.Contains);
        keys.AddRange(slots.SelectMany(slot => Keys(actor, slot)));
        // A gesture under way (a drag, a change of the actor's transform) finishes first; the preview begins after it. Another tool
        // beginning keeps the preview as the pose applied.
        if (session.Gestures.Active != null || editor.ModelEditing ||
            !session.Gestures.BeginGroup(keys, yields: !applyPending, yieldCommit: () => Commit()))
            return;
        group = session.Gestures.Group;
        groupPreviewOnly = previewOnly;
        uncopied = 0;
        slotUncopied = 0;
        previewActor = actor.ObjectIndex;
        previewSlot = editor.Slot;
        previewSlots = [.. slots];
        // An override taken away this frame (by an undo) isn't back in the game yet: its original is where the actor stands.
        modelStart = session.Transforms.Get(actor.ObjectIndex)?.Value ?? session.Transforms.Waiting(actor.ObjectIndex) ?? session.Models.Read(actor);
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
            Message = "Couldn't apply the import.";
            return;
        }
        Apply();
    }

    /// <summary>
    /// Sends the open preview again; when the weapons and props it takes changed, cancels it and begins it again on theirs (a group's
    /// partials are fixed when it begins).
    /// </summary>
    private void Resend()
    {
        if (Plan is { } plan && !plan.Slots.Except(droppedSlots).SequenceEqual(previewSlots))
        {
            Again();
            return;
        }
        Send();
    }

    /// <summary>
    /// Sends every partial its target from the source, worked out on the pose it had before the preview: a .livepose's adjustments played
    /// on the newest base pose in place of the edits they replace (<see cref="ExpressionSliders.LiveTarget"/>), any other source's pose chosen bone
    /// by bone (<see cref="ExpressionSliders.ImportTarget"/>), both with the sliders' share off the face bones they write, the weapons and props
    /// from the file's slots. Then the face expression weights (<see cref="SendWeights"/>) and the actor's transform (<see cref="SendModel"/>).
    /// </summary>
    private void Send()
    {
        // Another actor picked: the group's actor isn't the editor's (the next tick keeps the preview as it is); nothing is sent to either.
        if (group == null || Source == null || editor.Actor is not { } actor || actor.ObjectIndex != group.ObjectIndex)
            return;
        previewSelection = Selected();
        Plan = PlanFor(Source, actor, previewSelection);
        var plan = Plan;
        var written = ExpressionSliders.ImportWrites(plan, actor.Body.Model);
        SendWeights(actor, written);
        var set = session.ExpressionData.Sets.GetValueOrDefault(actor.Body.RaceSexId);
        var missed = false;
        foreach (var member in group.Members)
        {
            var partial = member.Partial;
            var key = member.Key;
            var start = member.StartOffsets;
            var sent = plan.Source.Live != null && key.Slot == SkeletonSlot.Body
                ? session.Gestures.Update(key, pose => session.Captures.Latest(key) is { } capture
                    ? PoseBlend.At(partial, pose, ExpressionSliders.LiveTarget(plan, partial, capture.Base, start, pose, set, actor.Body.Face, group.WeightsStart, written), Strength)
                    : null)
                : session.Gestures.Update(key, pose =>
                    PoseBlend.At(partial, pose, ExpressionSliders.ImportTarget(plan, key.Slot, partial, pose, set, actor.Body.Face, group.WeightsStart, written), Strength));
            missed |= !sent;
        }
        dirty = missed;
        SendModel(actor, plan);
    }

    /// <summary>
    /// The face bones the import writes hold no expression weight while it is open (row 89), as its step keeps them: its edits replace those
    /// the sliders made, so what shows, an export or a scene saved now and the step all agree. The weights start again from the group's start
    /// each send, so a bone the import no longer writes (an option changed) gets its weight back; a cancel puts back all of them.
    /// </summary>
    private void SendWeights(ActorPose actor, IReadOnlySet<string> written)
    {
        session.Gestures.SetExpressions(actor.ObjectIndex, group!.WeightsStart);
        if (written.Count > 0)
            session.Gestures.ExpressionsReplaced(actor.ObjectIndex, written.Contains);
    }

    /// <summary>
    /// Moves the actor by the file's actor transform (Brio's <c>ImportModelPose</c>): added to where it stood when the preview began, so
    /// sending again never adds it twice; back where it began when the import doesn't take it. A refusal leaves the actor where it began and
    /// is said in <see cref="ModelProblem"/>; it never holds the bones back.
    /// </summary>
    private void SendModel(ActorPose actor, ImportPlan plan)
    {
        ModelProblem = null;
        if (plan.ModelDifference is not { } difference)
        {
            session.Gestures.RestoreGroupModel();
            return;
        }
        if (modelStart is not { } start)
        {
            session.Gestures.RestoreGroupModel();
            ModelProblem = "Couldn't read the actor's position.";
            return;
        }
        // A difference of none (within Brio's tolerance) sets nothing: no override, no undo step.
        if (ActorTransform.Imported(start, difference) is not { } moved)
        {
            session.Gestures.RestoreGroupModel();
            return;
        }
        if (!session.Models.Set(actor, moved))
        {
            session.Gestures.RestoreGroupModel();
            ModelProblem = "Couldn't apply the file's actor transform: invalid scale, or the actor's model changed.";
        }
    }

    private void Unwatch()
    {
        foreach (var key in watched)
            if (!copyWatched.Contains(key))
                session.Captures.Unwatch(key);
        watched.Clear();
    }

    // ---- The stash ----

    /// <summary>Keeps the actor's edits in its stash (Brio's "To Stash", as edits); an open preview is kept first, so the stash holds it.</summary>
    public bool StashEdits()
    {
        if (Refused())
            return false;
        if (editor.Actor is not { } actor)
            return false;
        Commit();
        var snapshot = session.Edits.Snapshot;
        session.Stash[actor.ObjectIndex] = snapshot;
        var count = EditStore.ActorEdits(snapshot, actor.ObjectIndex).Length;
        Message = $"Stashed {count} {(count == 1 ? "edit" : "edits")}.";
        return true;
    }

    /// <summary>Gives the actor its stashed edits back as one undo step (an open preview is kept first). False when there is no stash or nothing changed.</summary>
    public bool LoadStash()
    {
        if (Refused())
            return false;
        if (editor.Actor is not { } actor || !session.Stash.TryGetValue(actor.ObjectIndex, out var stash))
            return false;
        if (session.Gestures.Active != null || editor.ModelEditing)
        {
            Message = "Finish the current edit first.";
            return false;
        }
        Commit();
        Cancel(null);
        var changed = session.Gestures.Replace(actor.ObjectIndex, stash);
        Message = changed ? "Stash restored." : "The stash matches the current edits.";
        return changed;
    }

    // ---- Export ----

    /// <summary>
    /// The actor's final pose by bone name: the body, face and hair bones merged (a later partial's over an earlier one's, partial roots but
    /// the skeleton's own left out, as Brio exports). Null, with why in <paramref name="problem"/>, while a partial isn't copied.
    /// </summary>
    private ImmutableDictionary<string, MotionTransform>? Bones(ActorPose actor, out string? problem)
    {
        var bones = Copied(actor, SkeletonSlot.Body);
        problem = bones == null ? "The pose isn't ready yet. Try again." : bones.Count == 0 ? "The actor has no pose to save." : null;
        return problem == null ? bones : null;
    }

    /// <summary>
    /// The final pose of the actor's <paramref name="slot"/> by bone name, its partials merged as <see cref="Bones"/> merges the body's (a
    /// weapon's root is its skeleton's own, so it is written, as Brio writes it). Empty for a weapon, prop or ornament slot with nothing out
    /// (Brio's export leaves a missing skeleton's slot empty); null while a partial with bones isn't copied.
    /// </summary>
    private ImmutableDictionary<string, MotionTransform>? Copied(ActorPose actor, SkeletonSlot slot)
    {
        var live = actor.Slots[(int)slot];
        if (slot != SkeletonSlot.Body && live.DrawObject == 0)
            return ImmutableDictionary<string, MotionTransform>.Empty;
        var bones = ImmutableDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);
        foreach (var partial in live.Model.Partials)
        {
            if (partial is not { Bones.Length: > 0 })
                continue;
            var capture = session.Captures.Latest(new PartialKey(actor.ObjectIndex, slot, partial.Index));
            if (capture == null || capture.Partial != partial)
                return null;
            foreach (var bone in partial.Bones)
                if (!(bone.IsPartialRoot && !bone.IsSkeletonRoot))
                    bones[bone.Name] = capture.Final[bone.Index];
        }
        return bones.ToImmutable();
    }

    /// <summary>
    /// The actor's final pose as a file in Brio's shape: its bones (<see cref="Bones"/>), its weapons', prop's and ornament's
    /// (<see cref="Copied"/>), the actor's place as absolute values and as Brio's difference from where the game had it, and the metadata Brio
    /// writes. Null, with why in <paramref name="problem"/>, when it can't be made.
    /// </summary>
    private PoseFile? Exported(out string? problem)
    {
        // The pose shown during a Make thumbnails run is a library pose passing through, never the actor's.
        if (MakingThumbnails)
        {
            problem = PoseThumbnailPlan.Running;
            return null;
        }
        if (editor.Actor is not { } actor)
        {
            problem = "No actor to save.";
            return null;
        }
        return PoseOf(actor, out problem);
    }

    /// <summary>
    /// <paramref name="actor"/>'s final pose as a file in Brio's shape, any tracked actor (the autosave's): see <see cref="Exported"/>. Its
    /// partials (<see cref="PoseKeys"/>) must be watched, or have edits, for their copies to be there; a weapon or prop without its copies
    /// is left empty and named in <see cref="ExportNote"/>, the body's are needed. The actor transform is Brio's
    /// <c>ExportModelPose</c>: the absolute values are where the actor is (its override, else where the game has it), the difference is
    /// from its original (<see cref="ModelPose.Difference"/>), none when Instant Pose hasn't moved it. An open preview is the pose applied:
    /// it is saved as it shows. Null, with why in <paramref name="problem"/>, when it can't be made.
    /// </summary>
    public unsafe PoseFile? PoseOf(ActorPose actor, out string? problem)
    {
        if (session.Tracker.Validate(actor) is var character && character == null)
        {
            problem = "No actor to save.";
            return null;
        }
        if (Bones(actor, out problem) is not { } bones)
            return null;
        var moved = session.Transforms.Get(actor.ObjectIndex);
        var model = moved is { } pose ? pose.Value : session.Models.Read(actor);
        var file = new PoseFile("Instant", bones)
        {
            ModelDifference = moved?.Difference(),
            ModelAbsoluteValues = model?.AsMotion(),
            ModelId = character->ModelContainer.ModelCharaId,
            RaceSexId = RaceSexId(actor.Body.RaceCode),
            // Brio's FaceType: the customize data's sixth byte.
            FaceId = actor.Body.IsHuman ? ((byte*)&character->DrawData.CustomizeData)[5] : null,
            GameVersion = GameFramework.Instance() != null ? GameFramework.Instance()->GameVersionString : null,
        };
        // A weapon or prop not copied (yet) is left empty rather than holding the body's pose back; the export says so.
        var uncopied = new List<string>();
        foreach (var slot in ImportChoice.OtherSlots)
        {
            if (Copied(actor, slot) is { } slotBones)
                file = file.WithSlot(slot, slotBones);
            else
                uncopied.Add(SlotChoice.Label(slot).ToLowerInvariant());
        }
        ExportNote = uncopied.Count > 0 ? $"The {string.Join(" and ", uncopied)} wasn't ready, so it isn't in the file." : null;
        return file;
    }

    /// <summary>What the last pose made for an export left out (a weapon or a prop not copied), null when nothing.</summary>
    public string? ExportNote { get; private set; }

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
            return $"Couldn't save the pose: {e.Message}";
        }
        if (remember && System.IO.Path.GetDirectoryName(path) is { Length: > 0 } folder && folder != config.PoseFolder)
        {
            config.PoseFolder = folder;
            save();
        }
        Message = $"Saved {System.IO.Path.GetFileName(path)}.{(ExportNote is { } note ? $" {note}" : "")}";
        return null;
    }

    /// <summary>The actor's final pose as Brio's clipboard text (<see cref="PoseClipboard.Encode"/>); null, with why in <paramref name="problem"/>, when it can't be made.</summary>
    public string? ClipboardText(out string? problem)
    {
        if (Exported(out problem) is not { } file)
            return null;
        Message = $"Copied the pose to the clipboard.{(ExportNote is { } note ? $" {note}" : "")}";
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
        // Unloading cancels rather than keeps the preview: every edit goes with the plugin, so no undo step is pushed while it tears down.
        Cancel(null);
        StopCopy();
        Unwatch();
    }
}
