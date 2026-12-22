using System.Collections.Immutable;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The pose library (p2-map section 6): your pose folders as tiles with their pictures, browsed like Brio's library, after Instant Edit's
/// pose browser (<c>Ui/Timeline/PoseBrowser.cs</c> and <c>Ui/PoseBrowserWindow.cs</c>, f0de8cf7) without its timeline half. A click on a
/// pose applies it: it is read as a file source of the pose file panel (<see cref="ImportPreview"/>), the posing window opened on that panel,
/// which its preview needs shown (its <see cref="ImportPreview.Seen"/> rule). The open preview is the pose applied, still following the
/// panel's options: another pose clicked replaces it, from the pose before it, and it is kept as one undo step when the user moves on
/// (another actor or tool, the panel closed); there is no Apply to press. The library is a window of its own because a tile grid doesn't fit the posing window's right pane. A heart marks favourites
/// (Brio's), and a filter shows only them; a folder's menu pins it to the top of the folders listed with it, a thumbtack marking it; a pose's tags (read for the tiles shown, never at
/// scan time) show in its tooltip and the search finds them. The dice loads a random pose from the folder shown and below, skipping the race
/// folders below it that don't name the actor's race (<see cref="PoseRaceFolders"/>). Save pose here saves the actor's pose in the folder shown, asking before it
/// replaces one; a pose can be moved to the Recycle Bin, its thumbnail with it, or have its details edited. The autosave folder shows first and is read-only; an
/// autosave folder that holds the scene offers "Load scene" on its menu (a right-click, or the ⋯ the tile under the mouse shows).
/// The scene library (p8-map decision 6(b), P8.5) is the same window over the scene folders the user adds (a second
/// <see cref="PoseLibraryState"/>), always newest first: a click opens a scene through the load panel (<see cref="SceneLoadPanel.Open"/>) and
/// shows the scene file view with its options; Save scene here saves the scene under a name checked as a pose's, asking before it replaces one. No
/// favourites, tags or details there. Group poses show beside the poses (<c>PoseBrowserWindow.Groups.cs</c>). Folders, poses and tags are read on tasks, so the draw path never reads files.
/// </summary>
internal sealed partial class PoseBrowserWindow : ToolWindow, IDisposable
{
    private const string PoseTitle = "Pose library###instantpose-library", SceneTitle = "Scene library###instantpose-library";

    private readonly Configuration config;
    private readonly Action save;
    private readonly PoseLibraryState poseLibrary;
    private readonly PoseLibraryState sceneLibrary;
    private readonly PoseThumbnails thumbnails;
    private readonly PosingWindow posing;
    private readonly ExportDetailsWindow details;
    private readonly FileDialogManager dialogs = new();

    // The folder shown; null for the library's own folders.
    private string? folder;
    private string filter = string.Empty;
    private bool favouritesOnly;
    private bool resetScroll;
    // What the tiles show or are being read for: the folder, the filter, the favourites switch, the folders' version and the tag matches.
    private (string? Folder, string Filter, bool Favourites, int Roots, int Tagged)? listed;
    private Task<List<PoseLibraryEntry>>? listing;
    private CancellationTokenSource? listCancel;
    private List<PoseLibraryEntry> entries = [];
    private string? listError;
    // The poses whose tags hold the filter, counted again when more tags are read.
    private int tagged;
    private int taggedVersion = -1;
    private string taggedFor = string.Empty;
    // A pose being moved to the Recycle Bin.
    private (PoseLibraryEntry Entry, Task Moving)? deleting;
    // The images of poses deleted, or (Saved) saved over, being moved to the Recycle Bin.
    private readonly List<(string Name, bool Saved, Task<(List<string> Moved, string? Problem)> Moving)> recycling = [];
    // Tile names broken into lines, by name and width.
    private readonly Dictionary<(string Name, float Width), List<string>> nameLines = new();
    // The pose whose click is the end of a double click: the first click picked it already.
    private string? swallow;
    private string? note;
    private bool noteWarns;
    private float footerHeight;
    // Save pose here: the name typed and the file of that name waiting for Replace it?
    private string saveName = string.Empty;
    private string? confirmReplace;
    // Whether that pose has a thumbnail of its own beside it, and whether overwriting the pose removes it.
    private bool replaceHasThumbnail;
    private bool removeThumbnail;
    // Brio's and Anamnesis's pose folders that exist and aren't listed, looked for once per opening.
    private string[]? known;
    // Whether the scene library shows; the other library's folder, kept while this one shows; the scene saves the tiles were read after.
    private bool scenes;
    private string? otherFolder;
    private int sceneSaves;
    // Escape held since it closed a popup: the window stays open until it is let go.
    private bool escapeHeld;
    // The note's tooltip (why Make thumbnails skipped poses), null for none.
    private string? noteTooltip;
    // Make thumbnails: the poses counted for its popup (folder shown, include option), and the job's writes and runs the tiles were read after.
    private Task<List<string>>? thumbnailCount;
    private CancellationTokenSource? thumbnailCountCancel;
    private (string? Folder, bool Shared)? thumbnailCounted;
    private int thumbnailWrites;
    private int thumbnailRuns;
    private DateTime thumbnailListed;
    // Random pose: the poses in and below the folder shown that it picks from, being read, and the actor's race they were read for (null: any).
    private Task<List<string>>? randomScan;
    private CancellationTokenSource? randomCancel;
    private string? randomRace;
    private (int Actor, ushort Race, string? Folder) randomFor;

    private static readonly string[] Modes = ["Poses", "Scenes"];
    private const string NotStarted = "Loading…";

    public PoseBrowserWindow(Configuration config, Action save, PoseLibraryState library, PoseLibraryState sceneLibrary, ITextureProvider textures,
        PosingWindow posing, ExportDetailsWindow details)
        : base(PoseTitle, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.config = config;
        this.save = save;
        poseLibrary = library;
        this.sceneLibrary = sceneLibrary;
        this.posing = posing;
        this.details = details;
        thumbnails = new PoseThumbnails(textures);
        Size = new Vector2(900, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(520, 360), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
        var last = config.PoseLibraryFolder;
        folder = last.Length > 0 && library.RootOf(last) != null && Directory.Exists(last) ? last : null;
    }

    /// <summary>The pose file panel's import, once the posing core has started.</summary>
    public ImportPreview? Import { get; set; }

    /// <summary>The posing core's editor, once it has started.</summary>
    public PoseEditor? Editor { get; set; }

    /// <summary>Make thumbnails' job, once the posing core has started.</summary>
    public PoseThumbnailJob? Thumbnails { get; set; }

    public PoseLibraryState Library => poseLibrary;

    /// <summary>The scene library's folders (P8.5).</summary>
    public PoseLibraryState SceneLibrary => sceneLibrary;

    /// <summary>The scene capture the scene library saves with, once the posing core has started.</summary>
    public SceneSaver? Scenes { get; set; }

    /// <summary>The load panel a scene opens through, once the posing core has started.</summary>
    public SceneLoadPanel? SceneLoad { get; set; }

    // The library shown: the poses' or the scenes'.
    private PoseLibraryState library => scenes ? sceneLibrary : poseLibrary;

    /// <summary>Opens the window on the pose library (the pose file panel's button).</summary>
    public void ShowPoses()
    {
        IsOpen = true;
        SetMode(false);
    }

    /// <summary>Opens the window on the scene library (the Scene window's button).</summary>
    public void ShowScenes()
    {
        IsOpen = true;
        SetMode(true);
    }

    /// <summary>Shows the scene library or the pose library, each where it was left.</summary>
    private void SetMode(bool showScenes)
    {
        if (scenes == showScenes)
            return;
        scenes = showScenes;
        CancelRandom();
        (folder, otherFolder) = (otherFolder, folder);
        WindowName = scenes ? SceneTitle : PoseTitle;
        filter = string.Empty;
        favouritesOnly = false;
        resetScroll = true;
        confirmReplace = null;
        saveName = string.Empty;
        note = null;
        listed = null;
        entries = [];
        listError = null;
    }

    public override void OnClose()
    {
        listCancel?.Cancel();
        listing = null;
        listed = null;
        CancelRandom();
        known = null;
        thumbnails.Clear();
    }

    public void Dispose()
    {
        listCancel?.Cancel();
        thumbnailCountCancel?.Cancel();
        randomCancel?.Cancel();
        thumbnails.Dispose();
    }

    protected override void DrawContent()
    {
        // As the Scene window: the Escape that closes a tile's menu mustn't close the window too.
        var guarded = ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel);
        escapeHeld = ShortcutKeys.Down(VirtualKey.ESCAPE) && (escapeHeld || guarded);
        RespectCloseHotkey = !(guarded || escapeHeld);
        PollList();
        PollDelete();
        PollRecycling();
        PollRandom();
        // A details save that ended with its window closed still reads the folder again.
        details.PollWrite();
        known ??= poseLibrary.KnownFolders();
        var blocked = PickBlocked();
        DrawBar(blocked);
        var scale = Theme.Current.Metrics.Scale;
        var height = Math.Max(120 * scale, ImGui.GetContentRegionAvail().Y - footerHeight - ImGui.GetStyle().ItemSpacing.Y);
        if (ImGui.BeginChild("##library-grid", new Vector2(0, height), false))
            DrawGrid(blocked);
        ImGui.EndChild();
        var start = ImGui.GetCursorPosY();
        DrawFooter(blocked);
        footerHeight = Math.Max(1, ImGui.GetCursorPosY() - start);
        dialogs.Draw();
    }

    // ---- Picking ----

    /// <summary>Why a pose can't be picked now (no posing core, not in GPose, no actor), or a scene opened (the load panel's refusal), or null when it can.</summary>
    private string? PickBlocked() => scenes ? SceneLoad is { } load ? load.Refusal : NotStarted : PoseBlocked();

    /// <summary>Why a pose can't be picked now (no posing core, not in GPose, no actor), whichever library shows; null when it can.</summary>
    private string? PoseBlocked()
    {
        if (Import == null || Editor is not { } editor)
            return NotStarted;
        // Only while the main window is open (the plugin on): a refresh takes back the watches its closing let go (PoseEditor.Release). A pick
        // opens it.
        if (posing.MainOpen)
            editor.Refresh();
        if (!editor.Session.GPose.IsGPosing)
            return "Enter GPose to pose an actor.";
        if (Thumbnails is { Running: true })
            return PoseThumbnailPlan.Running;
        return editor.Actor == null ? "No actor to pose yet." : null;
    }

    /// <summary>
    /// Reads the pose at <paramref name="path"/> as the pose file panel's source, the posing window opened on that panel so its preview can
    /// begin: the pose applied, replacing a preview open on the same actor, kept as one undo step when the user moves on
    /// (<see cref="ImportPreview"/>). A pick of the pose being read or previewed keeps it; one applied before is read again. Null when picked,
    /// else why not.
    /// </summary>
    public string? Pick(string path)
    {
        if (PoseBlocked() is { } blocked)
            return blocked;
        var import = Import!;
        if (string.Equals(import.Path, path, StringComparison.OrdinalIgnoreCase) && (import.Loading || import.Pending || import.Previewing))
            return null;
        posing.ShowImport();
        // Seen now, so a tick before the panel's first draw doesn't drop the import as unshown.
        import.Seen();
        import.Load(path, remember: false);
        return null;
    }

    /// <summary>Opens the scene at <paramref name="path"/> through the load panel and shows the scene file view with its options. Null when opened, else why not.</summary>
    private string? OpenScene(string path)
    {
        if (SceneLoad is not { } load)
            return NotStarted;
        if (load.Open(path) is { } refused)
            return refused;
        posing.ShowScene();
        return null;
    }

    // ---- Folders ----

    private void Open(string? next)
    {
        CancelRandom();
        folder = next;
        filter = string.Empty;
        resetScroll = true;
        // A "Replace it?" asked about the old folder's pose.
        confirmReplace = null;
        // A folder only in one the Bridge tool added is shown, never saved; the scene library's isn't remembered.
        if (scenes || next != null && !library.IsSaved(next))
            return;
        config.PoseLibraryFolder = next ?? string.Empty;
        save();
    }

    private void AddFolder()
    {
        var start = folder ?? library.Roots.LastOrDefault();
        dialogs.OpenFolderDialog(scenes ? "Choose a scene folder" : "Choose a pose folder", (success, path) =>
        {
            if (!success || string.IsNullOrEmpty(path))
                return;
            library.AddRoot(path);
            Open(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        }, start is { } at && Directory.Exists(at) ? at : null, false);
    }

    private void RemoveFolder(string root)
    {
        library.RemoveRoot(root);
        if (folder != null && library.RootOf(folder) == null)
            Open(null);
    }

    /// <summary>Takes a pose moved to the Recycle Bin off the tiles, or says why it is still there.</summary>
    private void PollDelete()
    {
        if (deleting is not { Moving.IsCompleted: true } done)
            return;
        deleting = null;
        if (done.Moving.IsCompletedSuccessfully)
        {
            entries = [.. entries.Where(entry => !string.Equals(entry.Path, done.Entry.Path, StringComparison.OrdinalIgnoreCase))];
            Note($"Moved {done.Entry.Name} to the Recycle Bin.", false);
            recycling.Add((done.Entry.Name, false, RecycleImages(done.Entry.Path)));
        }
        else
            Note($"{done.Entry.Name}: {ErrorText(done.Moving.Exception)}", true);
    }

    /// <summary>
    /// Moves the images that go with the file at <paramref name="path"/> (<see cref="PoseLibrary.ImagesOf"/>) to the Recycle Bin: those moved, and
    /// why one is still there.
    /// </summary>
    private static async Task<(List<string> Moved, string? Problem)> RecycleImages(string path)
    {
        var moved = new List<string>();
        string? problem = null;
        foreach (var image in await Task.Run(() => PoseLibrary.ImagesOf(path)).ConfigureAwait(false))
            try
            {
                await RecycleBin.MoveAsync(image).ConfigureAwait(false);
                moved.Add(image);
            }
            catch (Exception e)
            {
                problem = e.Message;
            }
        return (moved, problem);
    }

    /// <summary>Says which thumbnails went to the Recycle Bin, or why one is still there, and shows the tiles without them.</summary>
    private void PollRecycling()
    {
        foreach (var done in recycling.Where(done => done.Moving.IsCompleted).ToList())
        {
            recycling.Remove(done);
            var (moved, problem) = done.Moving.Result;
            if (moved.Count > 0)
            {
                // A thumbnail made later has the same path, so the old picture is forgotten, and no tile asks for it before the folder is read again:
                // a file that isn't there would be kept as having no picture.
                string? Left(string? image) => image != null && moved.Contains(image, StringComparer.OrdinalIgnoreCase) ? null : image;
                foreach (var image in moved)
                    thumbnails.Forget(image);
                entries = [.. entries.Select(entry => entry with { Own = Left(entry.Own), Shared = Left(entry.Shared) })];
                listed = null;
            }
            if (problem != null)
                Note($"{(done.Saved ? $"Saved {done.Name}" : $"Moved {done.Name} to the Recycle Bin")}, but its thumbnail is still there: {problem}");
            else if (moved.Count > 0)
                Note(done.Saved ? $"Saved {done.Name}. Its old thumbnail is in the Recycle Bin." : $"Moved {done.Name} and its thumbnail to the Recycle Bin.", false);
        }
    }

    /// <summary>Reads the folder shown, or what the filter or the favourites find in and below it, when any of them changed.</summary>
    private void PollList()
    {
        // A folder taken off the list (by the Bridge tool too) goes back to the library's own list, without saving it.
        if (folder != null && library.RootOf(folder) == null)
            folder = null;
        var text = filter.Trim();
        if (text.Length > 0 && (library.Tags.Version != taggedVersion || text != taggedFor))
        {
            taggedVersion = library.Tags.Version;
            taggedFor = text;
            tagged = library.Tags.Matching(text).Count;
        }
        // A scene saved since: the folder is read again and the scene's picture loads again.
        if (scenes && Scenes is { } saver && saver.Saves != sceneSaves)
        {
            sceneSaves = saver.Saves;
            if (saver.Target.Current is { } saved)
                thumbnails.Forget(saved);
            listed = null;
        }
        PollGroups();
        // Thumbnails made since: the folder is read again at most once a second while they are written, and once at the end. Each new image
        // is a new picture to load, so nothing is forgotten.
        if (Thumbnails is { } job && job.Written != thumbnailWrites && (!job.Running || DateTime.UtcNow - thumbnailListed >= TimeSpan.FromSeconds(1)))
        {
            thumbnailWrites = job.Written;
            thumbnailListed = DateTime.UtcNow;
            if (!scenes)
                listed = null;
        }
        var key =(folder, text, favouritesOnly, library.Version, text.Length > 0 ? tagged : 0);
        if (!listed.Equals(key))
        {
            listed = key;
            listCancel?.Cancel();
            listCancel?.Dispose();
            listCancel = new CancellationTokenSource();
            var token = listCancel.Token;
            var work = library.Listing(folder, text, favouritesOnly);
            listing = Task.Run(() => work(token), token);
        }
        if (listing is not { IsCompleted: true } task)
            return;
        listing = null;
        if (task.IsCanceled)
            return;
        if (task.IsFaulted)
        {
            entries = [];
            listError = task.Exception?.InnerException is DirectoryNotFoundException ? "The folder is gone." : ErrorText(task.Exception);
            return;
        }
        entries = Sorted(task.Result, scenes || config.PoseLibraryNewestFirst);
        listError = null;
    }

    // Whether the library's own folders show (the roots view), which keeps its order: no pins there.
    private bool ShowingRoots => folder == null && filter.Trim().Length == 0 && !favouritesOnly;

    /// <summary>The tiles in their order: folders first, the pinned ones before the others (but on the roots view), then poses.</summary>
    private List<PoseLibraryEntry> Sorted(IEnumerable<PoseLibraryEntry> shown, bool newest) =>
        PoseLibrary.Sorted(shown, newest, ShowingRoots ? null : entry => library.IsPinned(entry.Path));

    private void Note(string? text, bool warns = true, string? tooltip = null)
    {
        note = text;
        noteWarns = warns;
        noteTooltip = tooltip;
    }

    private static string ErrorText(Exception? error)
    {
        while (error is AggregateException { InnerException: { } inner })
            error = inner;
        return error?.Message ?? "Something went wrong.";
    }

    // ---- Saving ----

    /// <summary>Saves the actor's pose in the folder shown, under the name typed; asks first when the file is there.</summary>
    private void StartSave(bool replace)
    {
        var name = saveName.Trim();
        if (PoseFiles.NameProblem(name) is { } problem)
        {
            Note(problem);
            return;
        }
        var path = PoseFiles.PathFor(folder!, name);
        if (!replace && File.Exists(path))
        {
            confirmReplace = path;
            replaceHasThumbnail = PoseLibrary.ImagesOf(path).Count > 0;
            removeThumbnail = true;
            return;
        }
        confirmReplace = null;
        problem = Import!.Export(path, remember: false);
        if (problem != null)
        {
            Note(problem);
            return;
        }
        listed = null;
        thumbnails.Forget(path);
        saveName = string.Empty;
        Note($"Saved {name}.", false);
        if (replace && replaceHasThumbnail && removeThumbnail)
            recycling.Add((name, true, RecycleImages(path)));
    }

    /// <summary>
    /// Save pose here: a name, then Save, or Overwrite and Cancel when a pose of that name is in the folder, with a checkbox to remove the
    /// thumbnail it has. An open preview is saved as it shows; <paramref name="blocked"/> says why nothing can be saved now.
    /// </summary>
    private void DrawSave(string? blocked)
    {
        var scale = Theme.Current.Metrics.Scale;
        // The export reads the writer's copies of the body: they are watched while Save is offered.
        if (blocked == null)
            Import!.KeepWatching();
        DrawSaveLabel("Save pose here");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(180 * scale);
        var enter = ImGui.InputTextWithHint("##library-save-name", "Name", ref saveName, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.IsItemEdited())
            confirmReplace = null;
        ImGui.SameLine();
        if (confirmReplace != null)
        {
            if (Ui.DangerButton("Overwrite##library-save-replace", blocked == null))
                StartSave(true);
            Ui.Tooltip(blocked ?? "A pose of this name is already here.");
            ImGui.SameLine(0, 2 * scale);
            if (ImGui.Button("Cancel##library-save-keep"))
                confirmReplace = null;
            if (replaceHasThumbnail)
            {
                // On the next line when it doesn't fit beside the buttons.
                const string label = "Remove old thumbnail";
                var width = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(label).X;
                var lineEnd = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
                if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + width <= lineEnd)
                    ImGui.SameLine();
                Ui.Checkbox($"{label}##library-save-thumbnail", ref removeThumbnail);
                Ui.Tooltip("Its thumbnail shows the old pose. It goes to the Recycle Bin, and Make thumbnails can take a new one.");
            }
        }
        else
        {
            var ready = blocked == null && saveName.Trim().Length > 0;
            using (Ui.Disabled(!ready))
                if (ImGui.Button("Save##library-save") || enter && ready)
                    StartSave(false);
            Ui.Tooltip(blocked ?? "Save the actor's current pose to this folder.");
        }
        DrawSaveGroup();
    }

    private static void DrawSaveLabel(string label)
    {
        Ui.Icon(FontAwesomeIcon.Save, Theme.Current.Palette.Muted);
        ImGui.SameLine(0, 4 * Theme.Current.Metrics.Scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.Current.Palette.Text, label);
    }

    /// <summary>Why the scene can't be saved in the folder shown now; null when it can.</summary>
    private string? SceneSaveBlocked() => Scenes is not { } saver ? NotStarted : saver.Busy ? "Still saving the scene." : saver.Refusal;

    /// <summary>Save as (P8.5): the scene saved in the folder shown under the name typed, checked as a pose's name; asks first when the file is there.</summary>
    private void StartSceneSave(bool replace)
    {
        var name = saveName.Trim();
        var (path, problem, exists) = Game.SceneLibrary.SaveAs(folder!, name, replace, File.Exists);
        if (problem != null)
        {
            Note(problem);
            return;
        }
        if (exists)
        {
            confirmReplace = Game.SceneLibrary.PathFor(folder!, name);
            return;
        }
        confirmReplace = null;
        if (Scenes!.SaveTo(path!, false) is { } refused)
        {
            Note(refused);
            return;
        }
        saveName = string.Empty;
        Note($"Saving {name}…", false);
    }

    /// <summary>Save scene here: a name, then Save, or Overwrite and Cancel when a scene of that name is in the folder; then what the save did.</summary>
    private void DrawSceneSave()
    {
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        var blocked = SceneSaveBlocked();
        DrawSaveLabel("Save scene here");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(180 * scale);
        var enter = ImGui.InputTextWithHint("##library-scene-name", "Name", ref saveName, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.IsItemEdited())
            confirmReplace = null;
        ImGui.SameLine();
        if (confirmReplace != null)
        {
            if (Ui.DangerButton("Overwrite##library-scene-replace", blocked == null))
                StartSceneSave(true);
            Ui.Tooltip(blocked ?? "A scene of this name is already here.");
            ImGui.SameLine(0, 2 * scale);
            if (ImGui.Button("Cancel##library-scene-keep"))
                confirmReplace = null;
        }
        else
        {
            var ready = blocked == null && saveName.Trim().Length > 0;
            using (Ui.Disabled(!ready))
                if (ImGui.Button("Save##library-scene-save") || enter && ready)
                    StartSceneSave(false);
            Ui.Tooltip(blocked ?? "Save the whole scene to this folder.");
        }
        // What the save did, on its own line: the save row stays inside a narrow window.
        if (Scenes is { } saver && (saver.Busy || saver.Problem != null || saver.Message != null))
        {
            if (saver.Busy)
                Ui.Spinner();
            else
            {
                ImGui.PushTextWrapPos(0);
                ImGui.TextColored(saver.Problem != null ? palette.Warning : palette.Muted, saver.Problem ?? saver.Message!);
                ImGui.PopTextWrapPos();
            }
        }
    }

    // ---- Drawing ----

    /// <summary>
    /// The bar: the Poses/Scenes switch with refresh, the favourites switch and the search at the row's end (the next row when they don't
    /// fit), then Up and the path from the library's folder list to the folder shown, on a row of its own. <paramref name="blocked"/> says
    /// why no pose can be picked now.
    /// </summary>
    private void DrawBar(string? blocked)
    {
        var scale = Theme.Current.Metrics.Scale;
        // The two libraries, each where it was left: a switch apart from the path, so a folder never looks nested under "Scenes".
        var mode = scenes ? 1 : 0;
        if (Ui.TabStrip("library-mode", Modes, ref mode))
            SetMode(mode == 1);

        var searchWidth = 200 * scale;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        // No random pick, favourites or thumbnails to make among the scenes.
        var buttons = scenes ? 1 : 4;
        Ui.AlignRight(searchWidth + (ImGui.GetFrameHeight() + spacing) * buttons);
        if (listing != null)
            Ui.Spinner();
        else if (Ui.IconButton("library-refresh", FontAwesomeIcon.Sync, "Refresh"))
            listed = null;
        ImGui.SameLine();
        if (!scenes)
        {
            DrawRandomButton(blocked);
            DrawThumbnailsButton();
            DrawFavouritesSwitch();
        }
        ImGui.SetNextItemWidth(searchWidth);
        if (ImGui.InputTextWithHint("##library-filter", folder == null ? "Search all folders" : "Search this folder", ref filter, 128))
            resetScroll = true;
        Ui.Tooltip(scenes ? "Finds scene names here and in subfolders." : "Finds pose names and tags here and in subfolders.");

        if (Ui.IconButton("library-up", FontAwesomeIcon.ArrowUp, "Up one folder", folder != null) && folder != null)
            Open(library.RootOf(folder) is { } root && string.Equals(root, folder, StringComparison.OrdinalIgnoreCase) ? null : Path.GetDirectoryName(folder));
        // The library's own folder list starts the path.
        if (Crumb("All folders", "folders", folder == null, false))
            Open(null);
        if (folder != null && library.RootOf(folder) is { } at)
        {
            var path = at;
            if (Crumb(PoseLibrary.RootName(at), "root", string.Equals(at, folder, StringComparison.OrdinalIgnoreCase)))
                Open(at);
            var parts = Path.GetRelativePath(at, folder).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i] == ".")
                    continue;
                path = Path.Combine(path, parts[i]);
                if (Crumb(parts[i], $"part{i}", i == parts.Length - 1))
                    Open(path);
            }
        }
    }

    private void DrawFavouritesSwitch()
    {
        if (UiHelpers.IconToggle("library-favourites", FontAwesomeIcon.Heart, ref favouritesOnly,
                favouritesOnly ? "Showing favourites only. Click to show all poses." : "Show only favourites, here and in subfolders"))
            resetScroll = true;
        ImGui.SameLine();
    }

    // ---- Random pose ----

    /// <summary>The dice button: picks a pose at random in and below the folder shown, as a tile click does; a spinner in its place while it reads.</summary>
    private void DrawRandomButton(string? blocked)
    {
        if (randomScan != null)
            Ui.Spinner();
        else if (Ui.IconButton("library-random", FontAwesomeIcon.Dice, blocked ?? "Load a random pose from this folder and below", blocked == null) &&
                 blocked == null)
            StartRandom();
        ImGui.SameLine();
    }

    // The actor (its index and RaceSexId, 0 for none) and the folder shown a random pick was started for.
    private (int Actor, ushort Race, string? Folder) RandomFor()
    {
        var actor = Editor?.Actor;
        return (actor?.ObjectIndex ?? -1, actor?.Body.RaceSexId ?? 0, folder);
    }

    /// <summary>
    /// Reads, on a task, the poses in and below the folder shown (the library's own list: every folder the user added, the autosaves left
    /// out), skipping the race folders below it that don't name the actor's race (<see cref="PoseRaceFolders.Poses"/>); a non-human actor or
    /// one of no playable race walks them all.
    /// </summary>
    private void StartRandom()
    {
        var body = Editor?.Actor?.Body;
        var race = body is { IsHuman: true, RaceCode.Length: > 0 } ? PoseRaceFolders.Race(body.RaceSexId) : null;
        randomRace = race?.Name;
        randomFor = RandomFor();
        var keys = race?.Keys;
        var shown = folder;
        string[] roots = [.. poseLibrary.Roots];
        randomCancel?.Dispose();
        randomCancel = new CancellationTokenSource();
        var token = randomCancel.Token;
        randomScan = Task.Run(() => PoseRaceFolders.Poses(shown, roots, keys, token), token);
    }

    /// <summary>Drops a random pick being read (another folder or library shown, the window closed).</summary>
    private void CancelRandom()
    {
        randomCancel?.Cancel();
        randomScan = null;
    }

    /// <summary>
    /// Once the poses are read, picks one at random (another than the pose loaded, when there is one) and loads it as a tile click does; a
    /// read for another actor or folder than now is dropped without a word.
    /// </summary>
    private void PollRandom()
    {
        if (randomScan is not { IsCompleted: true } task)
            return;
        randomScan = null;
        if (task.IsCanceled || scenes || !RandomFor().Equals(randomFor))
            return;
        if (task.IsFaulted)
        {
            Note(ErrorText(task.Exception));
            return;
        }
        var poses = task.Result;
        if (poses.Count > 1 && Import?.Path is { } current)
            poses = [.. poses.Where(pose => !string.Equals(pose, current, StringComparison.OrdinalIgnoreCase))];
        if (poses.Count == 0)
        {
            Note(randomRace is { } race ? $"No poses here for {race}." : "No poses here.");
            return;
        }
        var picked = poses[Random.Shared.Next(poses.Count)];
        if (Pick(picked) is { } refused)
            Note(refused);
        else
            Note($"Loaded {Path.GetFileNameWithoutExtension(picked)}.", false, picked);
    }

    // ---- Make thumbnails ----

    /// <summary>
    /// The poses without a thumbnail in and below <paramref name="shown"/> (null: every library folder), the autosaves left out
    /// (<see cref="PoseThumbnailPlan.Missing"/>): the work to run on a task, over copies of the folders taken now.
    /// </summary>
    public Func<CancellationToken, List<string>> ThumbnailCounting(string? shown, bool includeShared)
    {
        string[] folders = shown != null ? [shown] : [.. poseLibrary.AllRoots];
        var library = poseLibrary;
        return token => PoseThumbnailPlan.Missing(folders, includeShared, library.ReadOnly, token);
    }

    /// <summary>Counts again, on a task, the poses the popup's run would cover: the folder shown, with the include option as set.</summary>
    private void CountThumbnails()
    {
        thumbnailCountCancel?.Cancel();
        thumbnailCountCancel?.Dispose();
        thumbnailCountCancel = new CancellationTokenSource();
        var token = thumbnailCountCancel.Token;
        thumbnailCounted = (folder, config.PoseThumbnailsIncludeShared);
        var work = ThumbnailCounting(folder, config.PoseThumbnailsIncludeShared);
        thumbnailCount = Task.Run(() => work(token), token);
    }

    /// <summary>The camera button: opens the popup that counts the poses without a thumbnail here and starts a run on them.</summary>
    private void DrawThumbnailsButton()
    {
        var blocked = Thumbnails is not { } job ? NotStarted
            : job.Running ? PoseThumbnailPlan.Running
            : folder != null && poseLibrary.ReadOnly(folder) ? "Autosaves are read-only."
            : null;
        if (Ui.IconButton("library-thumbnails", FontAwesomeIcon.Camera, blocked ?? "Make thumbnails for poses without one", blocked == null))
        {
            CountThumbnails();
            ImGui.OpenPopup("##library-thumbnails");
        }
        DrawThumbnailsPopup();
        ImGui.SameLine();
    }

    /// <summary>The popup: how many poses have no thumbnail here and in subfolders, the two options, then Start and Cancel.</summary>
    private void DrawThumbnailsPopup()
    {
        if (!ImGui.BeginPopup("##library-thumbnails"))
            return;
        posing.CloseOnEscape();
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        ImGui.TextColored(palette.Text, "Make thumbnails");
        // Another folder opened, or the option changed: counted again.
        if (!thumbnailCounted.Equals((folder, config.PoseThumbnailsIncludeShared)))
            CountThumbnails();
        var counted = thumbnailCount is { IsCompletedSuccessfully: true } done ? done.Result : null;
        if (thumbnailCount is { IsCompleted: false })
        {
            Ui.Spinner();
            ImGui.SameLine(0, 4 * scale);
            ImGui.TextColored(palette.Muted, "Counting…");
        }
        else if (counted == null)
            ImGui.TextColored(palette.Warning, $"Couldn't count the poses: {ErrorText(thumbnailCount?.Exception)}");
        else
            ImGui.TextColored(palette.Muted, counted.Count == 0 ? "Every pose here has a thumbnail."
                : $"{(counted.Count == 1 ? "1 pose" : $"{counted.Count} poses")} {(folder == null ? "in your library" : "here and in subfolders")} " +
                  $"{(counted.Count == 1 ? "has" : "have")} no thumbnail.");

        var include = config.PoseThumbnailsIncludeShared;
        if (Ui.Checkbox("Include folder thumbnails", ref include))
        {
            config.PoseThumbnailsIncludeShared = include;
            save();
        }
        Ui.Tooltip("Also give poses that show their folder's thumbnail one of their own.");
        ImGui.SetNextItemWidth(160 * scale);
        var wait = PoseThumbnailPlan.ClampHairWait(config.PoseThumbnailsHairWait);
        if (ImGui.SliderFloat("Wait for hair##library-thumbnails-wait", ref wait, 0, PoseThumbnailPlan.MaxHairWait, "%.1f s", ImGuiSliderFlags.AlwaysClamp))
            config.PoseThumbnailsHairWait = wait;
        if (ImGui.IsItemDeactivatedAfterEdit())
            save();
        Ui.Tooltip("Time for hair and cloth to settle after each pose.");
        Ui.Hint("Frame the actor first. The camera doesn't move.");

        var refusal = Thumbnails is { } job ? job.Refusal : NotStarted;
        if (Ui.PrimaryButton("Start##library-thumbnails-start", enabled: refusal == null && counted is { Count: > 0 }) && counted != null)
        {
            Note(Thumbnails!.Start(counted, wait));
            thumbnailRuns = Thumbnails.Runs;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel##library-thumbnails-cancel"))
            ImGui.CloseCurrentPopup();
        if (refusal != null)
            Ui.Hint(refusal);
        ImGui.EndPopup();
    }

    /// <summary>
    /// The run's progress line with its Stop button, and what it waits for; once it ends, what it made and skipped as the note, the skipped
    /// poses with why in its tooltip.
    /// </summary>
    private void DrawThumbnailsProgress()
    {
        if (Thumbnails is not { } job)
            return;
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        if (!job.Running)
        {
            // A run ended since this window last drew (it may end while the game's UI is hidden, which hides this window too).
            if (job.Runs != thumbnailRuns)
            {
                thumbnailRuns = job.Runs;
                Note(job.Message, job.Skipped.Count > 0,
                    job.Skipped.Count > 0 ? string.Join("\n", job.Skipped.Select(skip => $"{skip.Name}: {skip.Why}")) : null);
            }
            return;
        }
        Ui.Spinner();
        ImGui.SameLine(0, 4 * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(palette.Muted, $"Thumbnails {Math.Min(job.Done + 1, job.Total)} of {job.Total}");
        if (job.Current is { } current)
            Ui.Tooltip(Path.GetFileNameWithoutExtension(current));
        ImGui.SameLine();
        if (ImGui.Button("Stop##library-thumbnails-stop"))
            job.Stop();
        if (job.Waiting is { } waiting)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(palette.Warning, waiting);
        }
    }

    /// <summary>
    /// One step of the path, after a separator caret unless it is the first: on this line when it fits, else at the next line's start, so a
    /// deep path wraps instead of running past a narrow window. True when a step that isn't the current folder was clicked.
    /// </summary>
    private static bool Crumb(string label, string id, bool current, bool separated = true)
    {
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        var gap = 2 * scale;
        var caret = separated ? ImGui.GetFrameHeight() * .5f + gap : 0;
        var width = caret + ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2 + gap;
        // The line's right end, from the start of the line below the last item.
        var lineEnd = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X + width <= lineEnd)
            ImGui.SameLine(0, gap);
        if (separated)
        {
            Ui.Icon(FontAwesomeIcon.CaretRight, palette.Disabled);
            ImGui.SameLine(0, gap);
        }
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.Text, current ? palette.Text : palette.Muted);
        var clicked = ImGui.Button($"{label}##crumb-{id}") && !current;
        ImGui.PopStyleColor(2);
        return clicked;
    }

    private void DrawGrid(string? blocked)
    {
        if (resetScroll)
        {
            ImGui.SetScrollY(0);
            resetScroll = false;
        }
        if (library.Roots.Count == 0 && folder == null && filter.Trim().Length == 0 && !favouritesOnly && entries.Count == 0)
        {
            Ui.EmptyState(FontAwesomeIcon.FolderOpen, scenes ? "No scene folders" : "No pose folders",
                scenes ? "Add a folder for your .ipscene files below." : "Add a folder of .pose files (Brio, Ktisis or Anamnesis) below.");
            return;
        }
        if (listError != null)
        {
            Ui.EmptyState(FontAwesomeIcon.ExclamationTriangle, "This folder can't be read", listError);
            return;
        }
        if (entries.Count == 0)
        {
            if (listing == null)
                Ui.EmptyState(filter.Trim().Length > 0 ? FontAwesomeIcon.Search : favouritesOnly ? FontAwesomeIcon.Heart : FontAwesomeIcon.FolderOpen,
                    filter.Trim().Length > 0 ? "Nothing found" : favouritesOnly ? "No favourites here" : scenes ? "No scenes here" : "No poses here");
            return;
        }

        var scale = Theme.Current.Metrics.Scale;
        var picture = scale * Math.Clamp(config.PoseLibraryTile, Configuration.MinPoseLibraryTile, Configuration.MaxPoseLibraryTile);
        var tile = new Vector2(picture + 8 * scale, picture + 10 * scale + ImGui.GetTextLineHeight() * 2);
        var spacing = ImGui.GetStyle().ItemSpacing;
        var columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + spacing.X) / (tile.X + spacing.X)));
        var rows = (entries.Count + columns - 1) / columns;
        // A tile drawn may change the list (a favourite taken out): the rows drawn work on this frame's.
        var shown = entries;
        var clipper = ImGui.ImGuiListClipper();
        try
        {
            clipper.Begin(rows, tile.Y + spacing.Y);
            while (clipper.Step())
                for (var row = clipper.DisplayStart; row < clipper.DisplayEnd; row++)
                    for (var column = 0; column < columns && row * columns + column < shown.Count; column++)
                    {
                        if (column > 0)
                            ImGui.SameLine();
                        var index = row * columns + column;
                        DrawTile(shown[index], index, tile, blocked);
                    }
            clipper.End();
        }
        finally
        {
            clipper.Destroy();
        }
    }

    /// <summary>A folder or pose: its picture or an icon, a pose's heart, and its name in up to two lines.</summary>
    private void DrawTile(PoseLibraryEntry entry, int index, Vector2 size, string? blocked)
    {
        ImGui.PushID(index);
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        var enabled = entry.Folder || blocked == null;
        var min = ImGui.GetCursorScreenPos();
        var clicked = ImGui.InvisibleButton("##tile", size);
        var hovered = ImGui.IsItemHovered();
        var doubled = hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
        var draw = ImGui.GetWindowDrawList();
        var rounding = 4 * scale;
        var shown = !entry.Folder && Import is { } import && string.Equals(import.Path, entry.Path, StringComparison.OrdinalIgnoreCase) &&
                    (import.Loading || import.Pending || import.Previewing);
        if (shown)
            draw.AddRectFilled(min, min + size, ImGui.GetColorU32(palette.Selection), rounding);
        else if (hovered && enabled)
            draw.AddRectFilled(min, min + size, ImGui.GetColorU32(Alpha(palette.Selection, .5f)), rounding);
        if (shown)
            draw.AddRect(min, min + size, ImGui.GetColorU32(palette.Accent), rounding, ImDrawFlags.None, 2 * scale);

        var pad = 4 * scale;
        var box = new Vector2(size.X - pad * 2);
        var boxMin = min + new Vector2(pad);
        var alpha = enabled ? 1f : .4f;
        if (thumbnails.Get(entry) is { } wrap)
        {
            var fit = Math.Min(box.X / Math.Max(1, wrap.Width), box.Y / Math.Max(1, wrap.Height));
            var picture = new Vector2(wrap.Width * fit, wrap.Height * fit);
            var at = boxMin + (box - picture) / 2;
            draw.AddImage(wrap.Handle, at, at + picture, Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1, 1, 1, alpha)));
            if (entry.Folder)
                DrawGlyph(draw, FontAwesomeIcon.Folder, boxMin + new Vector2(pad), new Vector2(18 * scale), Alpha(palette.Text, alpha));
        }
        else
            DrawGlyph(draw, entry.Folder ? FontAwesomeIcon.Folder : scenes ? FontAwesomeIcon.Sitemap : entry.Group ? FontAwesomeIcon.UserFriends : FontAwesomeIcon.Running, boxMin, box,
                Alpha(entry.Folder ? palette.Accent : palette.Text, alpha * .7f), box.X * .45f);

        // A pose's heart, at the picture's top right: shown on a favourite, and on any pose under the mouse.
        var favourite = false;
        var overHeart = false;
        ImmutableArray<string>? tags = null;
        // A scene has no heart and no tags.
        if (!entry.Folder && !scenes)
        {
            favourite = library.IsFavourite(entry.Path);
            var heart = new Vector2(20 * scale);
            var heartMin = new Vector2(min.X + size.X - pad - heart.X, min.Y + pad);
            overHeart = hovered && ImGui.IsMouseHoveringRect(heartMin, heartMin + heart);
            if (favourite || hovered)
                DrawGlyph(draw, FontAwesomeIcon.Heart, heartMin, heart, favourite ? palette.Error : Alpha(palette.Text, overHeart ? .9f : .45f));
            // Tags are read for the tiles drawn only; a group pose has none.
            if (entry.Group)
                DrawPeople(draw, entry, new Vector2(boxMin.X, boxMin.Y + box.Y), alpha);
            else if ((tags = library.Tags.Get(entry.Path, entry.Written)) == null)
                library.Tags.Request(entry.Path, entry.Written);
        }
        // A pinned folder's thumbtack, where a pose's heart goes.
        var pinned = entry.Folder && !ShowingRoots && library.IsPinned(entry.Path);
        if (pinned)
        {
            var tack = new Vector2(20 * scale);
            DrawGlyph(draw, FontAwesomeIcon.Thumbtack, new Vector2(min.X + size.X - pad - tack.X, min.Y + pad), tack, palette.Accent);
        }

        // The name under the picture, in up to two lines; the tooltip has all of it.
        var textTop = boxMin.Y + box.Y + 4 * scale;
        var colour = ImGui.GetColorU32(Alpha(shown ? palette.Text : palette.Muted, enabled ? 1 : .6f));
        draw.PushClipRect(new Vector2(min.X, textTop), min + size, true);
        if (!nameLines.TryGetValue((entry.Name, size.X), out var lines))
        {
            if (nameLines.Count >= 4096)
                nameLines.Clear();
            nameLines[(entry.Name, size.X)] = lines = Lines(entry.Name, size.X - pad, 2);
        }
        foreach (var line in lines)
        {
            var width = ImGui.CalcTextSize(line).X;
            draw.AddText(new Vector2(min.X + Math.Max(0, (size.X - width) / 2), textTop), colour, line);
            textTop += ImGui.GetTextLineHeight();
        }
        draw.PopClipRect();

        // The menu's ⋯, at the picture's bottom right on the tile under the mouse: what the right-click menu holds, for those who don't right-click.
        var hasMenu = HasMenu(entry);
        var overMore = false;
        if (hasMenu && hovered)
        {
            var more = new Vector2(20 * scale);
            var moreMin = boxMin + box - more;
            overMore = ImGui.IsMouseHoveringRect(moreMin, moreMin + more);
            draw.AddRectFilled(moreMin, moreMin + more, ImGui.GetColorU32(Alpha(palette.Panel, overMore ? .95f : .75f)), rounding);
            DrawGlyph(draw, FontAwesomeIcon.EllipsisH, moreMin, more, Alpha(palette.Text, overMore ? 1f : .7f));
        }

        if (hovered)
            ImGui.SetTooltip(overMore ? "More actions" : overHeart ? favourite ? "Remove from favourites" : "Add to favourites" : TileTooltip(entry, blocked, tags, pinned));
        if (hasMenu)
            DrawMenu(entry, favourite, pinned);

        if (clicked && swallow == entry.Path)
            swallow = null;
        else if (clicked && overMore)
            ImGui.OpenPopup("##tile-menu");
        else if (clicked && overHeart)
            ToggleFavourite(entry);
        // The click that ends a double click mustn't pick the pose again: with apply on open the first click applied it and ended its
        // preview, so a second pick would read and apply it twice.
        else if (doubled && !scenes && !entry.Folder && !overHeart && !overMore && enabled)
            swallow = entry.Path;
        else if (clicked && enabled)
        {
            if (entry.Folder)
                Open(entry.Path);
            else if (scenes)
                Note(OpenScene(entry.Path));
            else if (entry.Group)
                Note(OpenGroup(entry.Path));
            else
                Note(Pick(entry.Path));
        }
        ImGui.PopID();
    }

    /// <summary>
    /// Whether the tile has a menu: every pose or scene; an autosave folder holding a scene; a folder the user added, on the library's folder
    /// list (the autosave folder itself has nothing to offer); a folder that can be pinned, anywhere else.
    /// </summary>
    private bool HasMenu(PoseLibraryEntry entry) =>
        !entry.Folder || entry.Scene != null || (ShowingRoots ? !library.ReadOnly(entry.Path) : library.CanPin(entry.Path));

    /// <summary>
    /// The tile's menu, opened by a right-click or its ⋯: a library folder taken off the list, an autosave's scene loaded, a folder pinned to
    /// the top or unpinned; a pose made a favourite or not, its details edited, moved to the Recycle Bin. Escape closes it.
    /// </summary>
    private void DrawMenu(PoseLibraryEntry entry, bool favourite, bool pinned)
    {
        if (!ImGui.BeginPopupContextItem("##tile-menu"))
            return;
        posing.CloseOnEscape();
        if (entry.Folder)
        {
            // An autosave folder that holds the scene: it opens through the load panel, as a scene of the library does.
            if (entry.Scene is { } scene)
            {
                var blocked = SceneLoad is { } load ? load.Refusal : NotStarted;
                if (ImGui.MenuItem("Load scene", "", false, blocked == null))
                    Note(OpenScene(scene));
                if (blocked != null)
                    Ui.Hint(blocked);
            }
            else if (ShowingRoots)
            {
                if (ImGui.MenuItem("Remove from library"))
                    RemoveFolder(entry.Path);
                else
                    Ui.Tooltip("Its files stay where they are.");
            }
            else if (library.CanPin(entry.Path) && ImGui.MenuItem(pinned ? "Unpin" : "Pin to top"))
                TogglePin(entry);
        }
        else
        {
            var readOnly = library.ReadOnly(entry.Path);
            if (!scenes && ImGui.MenuItem(favourite ? "Remove from favourites" : "Add to favourites"))
                ToggleFavourite(entry);
            if (!scenes && !entry.Group && ImGui.MenuItem("Edit details…", "", false, !readOnly))
                details.Edit(entry.Path, path =>
                {
                    listed = null;
                    thumbnails.Forget(path);
                    Note($"Saved the details of {entry.Name}.", false);
                });
            if (ImGui.MenuItem("Move to Recycle Bin", "", false, deleting == null && !readOnly))
                deleting = (entry, RecycleBin.MoveAsync(entry.Path));
            if (readOnly)
                Ui.Hint("Autosaves are read-only.");
        }
        ImGui.EndPopup();
    }

    private void ToggleFavourite(PoseLibraryEntry entry)
    {
        if (library.SetFavourite(entry.Path) == false && favouritesOnly)
            entries = [.. entries.Where(shown => shown != entry)];
    }

    /// <summary>Pins the folder to the top or unpins it, and puts the tiles in their new order at once.</summary>
    private void TogglePin(PoseLibraryEntry entry)
    {
        if (library.SetPinned(entry.Path) != null)
            entries = Sorted(entries, scenes || config.PoseLibraryNewestFirst);
    }

    private string TileTooltip(PoseLibraryEntry entry, string? blocked, ImmutableArray<string>? tags, bool pinned)
    {
        var text = entry.Name;
        // A search finds poses in folders below; say which.
        if ((filter.Trim().Length > 0 || favouritesOnly) && Path.GetDirectoryName(entry.Path) is { } parent &&
            (folder ?? library.RootOf(entry.Path)) is { } from && !string.Equals(parent, from, StringComparison.OrdinalIgnoreCase))
            text += "\n" + Path.GetRelativePath(from, parent);
        if (pinned)
            text += "\nPinned to the top";
        if (entry.Folder)
            return entry.Scene != null ? $"{text}\nHas a saved scene. Right-click or use the … button to load it."
                : folder == null && filter.Trim().Length == 0 && !favouritesOnly && !library.ReadOnly(entry.Path)
                ? $"{text}\n{entry.Path}"
                : text;
        if (tags is { Length: > 0 } read)
            text += "\nTags: " + string.Join(", ", read);
        if (entry.Group && People(entry) is { } people)
            text += $"\n{people} people";
        return text + (blocked != null ? "\n" + blocked
            : entry.Group ? "\nClick to choose who takes which pose."
            : scenes ? "\nClick to choose what to load."
            : "\nClick to apply.");
    }

    private static Vector4 Alpha(Vector4 colour, float alpha) => colour with { W = colour.W * alpha };

    private static void DrawGlyph(ImDrawListPtr draw, FontAwesomeIcon icon, Vector2 at, Vector2 box, Vector4 colour, float? fontSize = null)
    {
        var glyph = icon.ToIconString();
        using var icons = Fonts.Icons();
        var size = ImGui.CalcTextSize(glyph);
        var baseSize = ImGui.GetFontSize();
        var wanted = fontSize ?? baseSize;
        draw.AddText(ImGui.GetFont(), wanted, at + (box - size * (wanted / baseSize)) / 2, ImGui.GetColorU32(colour), glyph);
    }

    /// <summary>
    /// <paramref name="text"/> broken into at most <paramref name="count"/> lines of <paramref name="width"/>: at a space
    /// when there is one in the line, else where it fills. What doesn't fit is cut off.
    /// </summary>
    private static List<string> Lines(string text, float width, int count)
    {
        var lines = new List<string>(count);
        var rest = text.Trim();
        while (rest.Length > 0 && lines.Count < count)
        {
            var fits = 1;
            while (fits < rest.Length && ImGui.CalcTextSize(rest[..(fits + 1)]).X <= width)
                fits++;
            if (fits < rest.Length && lines.Count < count - 1 && rest.LastIndexOf(' ', fits) is var space and > 0)
                fits = space;
            lines.Add(lines.Count == count - 1 ? rest : rest[..fits].TrimEnd());
            rest = rest[Math.Min(rest.Length, fits)..].TrimStart();
        }
        return lines;
    }

    /// <summary>
    /// The count, then the order the tiles are in and their size (kept in the settings), at the row's end, or at the next row's start when they
    /// don't fit beside the folder buttons.
    /// </summary>
    private void DrawView(string count)
    {
        var scale = Theme.Current.Metrics.Scale;
        // The scenes are always newest first.
        var sortWidth = scenes ? 0 : 110 * scale;
        var sizeWidth = 110 * scale;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        Ui.AlignRight(ImGui.CalcTextSize(count).X + sortWidth + ImGui.GetFrameHeight() + sizeWidth + spacing * (scenes ? 2 : 3));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.Current.Palette.Hint, count);
        ImGui.SameLine();
        if (!scenes)
        {
            ImGui.SetNextItemWidth(sortWidth);
            var newest = config.PoseLibraryNewestFirst;
            if (ImGui.BeginCombo("##library-sort", newest ? "Newest first" : "By name"))
            {
                posing.CloseOnEscape();
                if (ImGui.Selectable("By name", !newest))
                    Sort(false);
                if (ImGui.Selectable("Newest first", newest))
                    Sort(true);
                ImGui.EndCombo();
            }
            Ui.Tooltip("Folders always come first. Newest goes by when a file was added to its folder.");
            ImGui.SameLine();
        }
        Ui.Icon(FontAwesomeIcon.Image, Theme.Current.Palette.Muted);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(sizeWidth);
        var size = Math.Clamp(config.PoseLibraryTile, Configuration.MinPoseLibraryTile, Configuration.MaxPoseLibraryTile);
        if (ImGui.SliderInt("##library-size", ref size, Configuration.MinPoseLibraryTile, Configuration.MaxPoseLibraryTile, ""))
            config.PoseLibraryTile = size;
        if (ImGui.IsItemDeactivatedAfterEdit())
            save();
        Ui.Tooltip("Thumbnail size");
    }

    private void Sort(bool newest)
    {
        if (config.PoseLibraryNewestFirst == newest)
            return;
        config.PoseLibraryNewestFirst = newest;
        save();
        entries = Sorted(entries, newest);
        resetScroll = true;
    }

    /// <summary>
    /// The footer, a row each: the pose being read, then the last note; Save pose (or scene) here; the folder buttons with the count, the
    /// order and the size at the row's end.
    /// </summary>
    private void DrawFooter(string? blocked)
    {
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        ImGui.Separator();
        // The pose being read shows with the poses only; while thumbnails are made, the run's line instead.
        if (!scenes)
            DrawThumbnailsProgress();
        var making = !scenes && Thumbnails is { Running: true };
        var import = scenes || making ? null : Import;
        // The run's line says why picks are blocked; the import's errors are the run's to skip.
        var noted = making;
        if (import is { Loading: true } or { Pending: true })
        {
            Ui.Spinner();
            ImGui.SameLine(0, 4 * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(palette.Muted, $"Loading {import.Label}…");
            noted = true;
        }
        // The note under the loading row, wrapped: the two rarely fit on one line of a narrow window.
        var message = note != null ? (note, noteWarns) : !noted && import?.Error is { } error ? (error, true) : !noted && blocked != null ? (blocked, false) : default;
        if (message.Item1 is { } text)
        {
            ImGui.PushTextWrapPos(0);
            ImGui.TextColored(message.Item2 ? palette.Warning : palette.Muted, text);
            ImGui.PopTextWrapPos();
            if (text == note && noteTooltip != null)
                Ui.Tooltip(noteTooltip);
        }

        if (folder != null && !library.ReadOnly(folder))
        {
            if (scenes)
                DrawSceneSave();
            else
                DrawSave(blocked);
        }

        if (Ui.IconTextButton(FontAwesomeIcon.FolderPlus, "Add folder", scenes ? "Add a folder of .ipscene files." : "Add a folder of .pose files."))
            AddFolder();
        if (!scenes && known is { Length: > 0 } found)
        {
            ImGui.SameLine();
            if (Ui.IconTextButton(FontAwesomeIcon.FolderPlus, "Add Brio/Anamnesis", string.Join("\n", found)))
            {
                foreach (var path in found)
                    poseLibrary.AddRoot(path);
                known = null;
            }
        }
        DrawView(entries.Count >= PoseLibraryState.SearchLimit && (filter.Trim().Length > 0 || favouritesOnly)
            ? $"First {PoseLibraryState.SearchLimit} results"
            : entries.Count == 1 ? "1 item" : $"{entries.Count} items");
    }
}
