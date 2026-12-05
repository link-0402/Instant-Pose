using System.Collections.Immutable;
using System.Numerics;
using Dalamud.Bindings.ImGui;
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
/// pose reads it as a file source of the pose file panel (<see cref="ImportPreview"/>): the posing window opens on that panel, whose Apply
/// and Cancel the preview needs shown (its <see cref="ImportPreview.Seen"/> rule), and a double click or apply on open applies it at once.
/// The library is a window of its own because a tile grid doesn't fit the posing window's right pane; this one only offers Apply and Cancel
/// again in its footer. A heart marks favourites (Brio's), and a filter shows only them; a pose's tags (read for the tiles shown, never at
/// scan time) show in its tooltip and the search finds them. Save pose here saves the actor's pose in the folder shown, asking before it
/// replaces one; a pose can be moved to the Recycle Bin or have its details edited. The autosave folder shows first and is read-only; an
/// autosave folder that holds the scene offers "Load scene" on its right-click menu.
/// The scene library (p8-map decision 6(b), P8.5) is the same window over the scene folders the user adds (a second
/// <see cref="PoseLibraryState"/>), always newest first: a click opens a scene through the load panel (<see cref="SceneLoadPanel.Open"/>) and
/// shows the Scene tab with its options; Save scene here saves the scene under a name checked as a pose's, asking before it replaces one. No
/// favourites, tags or details there. Folders, poses and tags are read on tasks, so the draw path never reads files.
/// </summary>
internal sealed class PoseBrowserWindow : ToolWindow, IDisposable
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
    // Tile names broken into lines, by name and width.
    private readonly Dictionary<(string Name, float Width), List<string>> nameLines = new();
    // The pose clicked last, which a double click applies, and the one whose click is the end of a double click.
    private string? pressed;
    private string? swallow;
    private string? note;
    private bool noteWarns;
    private float footerHeight;
    // Save pose here: the name typed and the file of that name waiting for Replace it?
    private string saveName = string.Empty;
    private string? confirmReplace;
    // Brio's and Anamnesis's pose folders that exist and aren't listed, looked for once per opening.
    private string[]? known;
    // Whether the scene library shows; the other library's folder, kept while this one shows; the scene saves the tiles were read after.
    private bool scenes;
    private string? otherFolder;
    private int sceneSaves;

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

    /// <summary>Opens the window on the scene library (the Scene tab's button).</summary>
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
        (folder, otherFolder) = (otherFolder, folder);
        WindowName = scenes ? SceneTitle : PoseTitle;
        filter = string.Empty;
        favouritesOnly = false;
        resetScroll = true;
        pressed = null;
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
        known = null;
        thumbnails.Clear();
    }

    public void Dispose()
    {
        listCancel?.Cancel();
        thumbnails.Dispose();
    }

    protected override void DrawContent()
    {
        PollList();
        PollDelete();
        // A details save that ended with its window closed still reads the folder again.
        details.PollWrite();
        known ??= poseLibrary.KnownFolders();
        var blocked = PickBlocked();
        DrawBar();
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
    private string? PickBlocked() => scenes ? SceneLoad is { } load ? load.Refusal : "The posing core hasn't started." : PoseBlocked();

    /// <summary>Why a pose can't be picked now (no posing core, not in GPose, no actor), whichever library shows; null when it can.</summary>
    private string? PoseBlocked()
    {
        if (Import == null || Editor is not { } editor)
            return "The posing core hasn't started.";
        // Only while the posing window is open: a refresh takes back the watches its closing let go (PoseEditor.Release). A pick opens it.
        if (posing.IsOpen)
            editor.Refresh();
        if (!editor.Session.GPose.IsGPosing)
            return "Enter GPose to pose a character.";
        return editor.Actor == null ? "No GPose actor is tracked yet." : null;
    }

    /// <summary>
    /// Reads the pose at <paramref name="path"/> as the pose file panel's source, the posing window opened on that panel so its preview
    /// shows with Apply and Cancel; with <paramref name="apply"/> it applies at once. A pick of the pose being read or previewed keeps its
    /// preview (and applies it with <paramref name="apply"/>). Null when picked, else why not.
    /// </summary>
    public string? Pick(string path, bool apply = false)
    {
        if (PoseBlocked() is { } blocked)
            return blocked;
        var import = Import!;
        if (string.Equals(import.Path, path, StringComparison.OrdinalIgnoreCase) && (import.Loading || import.Pending || import.Previewing))
        {
            if (apply)
                import.ApplyWhenOpen();
            return null;
        }
        posing.ShowImport();
        // Seen now, so a tick before the panel's first draw doesn't drop the import as unshown.
        import.Seen();
        import.Load(path, remember: false);
        if (apply)
            import.ApplyWhenOpen();
        return null;
    }

    /// <summary>Opens the scene at <paramref name="path"/> through the load panel and shows the Scene tab with its options. Null when opened, else why not.</summary>
    private string? OpenScene(string path)
    {
        if (SceneLoad is not { } load)
            return "The posing core hasn't started.";
        if (load.Open(path) is { } refused)
            return refused;
        posing.ShowScene();
        return null;
    }

    // ---- Folders ----

    private void Open(string? next)
    {
        folder = next;
        filter = string.Empty;
        resetScroll = true;
        pressed = null;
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
            Note($"{done.Entry.Name} is in the Recycle Bin.", false);
        }
        else
            Note($"{done.Entry.Name}: {ErrorText(done.Moving.Exception)}", true);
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
        var key = (folder, text, favouritesOnly, library.Version, text.Length > 0 ? tagged : 0);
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
        entries = PoseLibrary.Sorted(task.Result, scenes || config.PoseLibraryNewestFirst);
        listError = null;
    }

    private void Note(string? text, bool warns = true)
    {
        note = text;
        noteWarns = warns;
    }

    private static string ErrorText(Exception? error)
    {
        while (error is AggregateException { InnerException: { } inner })
            error = inner;
        return error?.Message ?? "Something went wrong.";
    }

    // ---- Saving ----

    /// <summary>Why the actor's pose can't be saved in the folder shown now; null when it can.</summary>
    private string? SaveBlocked(string? blocked)
    {
        if (blocked != null)
            return blocked;
        return Import!.Previewing || Import.Pending ? "Apply or cancel the preview first." : null;
    }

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
    }

    /// <summary>Save pose here: a name, then Save, or Replace it? when a pose of that name is in the folder.</summary>
    private void DrawSave(string? pickBlocked)
    {
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        // The export reads the writer's copies of the body: they are watched while Save is offered.
        if (pickBlocked == null)
            Import!.KeepWatching();
        var blocked = SaveBlocked(pickBlocked);
        DrawSaveLabel("Save pose here");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(220 * scale);
        var enter = ImGui.InputTextWithHint("##library-save-name", "Name", ref saveName, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.IsItemEdited())
            confirmReplace = null;
        ImGui.SameLine();
        if (confirmReplace != null)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(palette.Warning, "Replace it?");
            ImGui.SameLine();
            using (Ui.Disabled(blocked != null))
                if (ImGui.Button("Yes##library-save-replace"))
                    StartSave(true);
            ImGui.SameLine(0, 2 * scale);
            if (ImGui.Button("No##library-save-keep"))
                confirmReplace = null;
        }
        else
        {
            var ready = blocked == null && saveName.Trim().Length > 0;
            using (Ui.Disabled(!ready))
                if (ImGui.Button("Save##library-save") || enter && ready)
                    StartSave(false);
            Ui.Tooltip(blocked ?? "Saves the actor's pose as it shows now as a .pose file in this folder.");
        }
    }

    private static void DrawSaveLabel(string label)
    {
        Ui.Icon(FontAwesomeIcon.Save, Theme.Current.Palette.Muted);
        ImGui.SameLine(0, 4 * Theme.Current.Metrics.Scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.Current.Palette.Text, label);
    }

    /// <summary>Why the scene can't be saved in the folder shown now; null when it can.</summary>
    private string? SceneSaveBlocked() => Scenes is not { } saver ? "The posing core hasn't started." : saver.Busy ? "A scene is being saved." : saver.Refusal;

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
        Note($"Saving {name}...", false);
    }

    /// <summary>Save scene here: a name, then Save, or Replace it? when a scene of that name is in the folder; then what the save did.</summary>
    private void DrawSceneSave()
    {
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        var blocked = SceneSaveBlocked();
        DrawSaveLabel("Save scene here");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(220 * scale);
        var enter = ImGui.InputTextWithHint("##library-scene-name", "Name", ref saveName, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.IsItemEdited())
            confirmReplace = null;
        ImGui.SameLine();
        if (confirmReplace != null)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(palette.Warning, "Replace it?");
            ImGui.SameLine();
            using (Ui.Disabled(blocked != null))
                if (ImGui.Button("Yes##library-scene-replace"))
                    StartSceneSave(true);
            ImGui.SameLine(0, 2 * scale);
            if (ImGui.Button("No##library-scene-keep"))
                confirmReplace = null;
        }
        else
        {
            var ready = blocked == null && saveName.Trim().Length > 0;
            using (Ui.Disabled(!ready))
                if (ImGui.Button("Save##library-scene-save") || enter && ready)
                    StartSceneSave(false);
            Ui.Tooltip(blocked ?? "Saves the whole scene as it is now as an .ipscene file in this folder.");
        }
        if (Scenes is { } saver && (saver.Busy || saver.Problem != null || saver.Message != null))
        {
            ImGui.SameLine();
            if (saver.Busy)
                Ui.Spinner();
            else
            {
                ImGui.AlignTextToFramePadding();
                ImGui.TextColored(saver.Problem != null ? palette.Warning : palette.Muted, saver.Problem ?? saver.Message!);
            }
        }
    }

    // ---- Drawing ----

    /// <summary>Up, the path from the library to the folder shown, the favourites switch and the search.</summary>
    private void DrawBar()
    {
        var scale = Theme.Current.Metrics.Scale;
        if (Ui.IconButton("library-up", FontAwesomeIcon.ArrowUp, "Up one folder", folder != null) && folder != null)
            Open(library.RootOf(folder) is { } root && string.Equals(root, folder, StringComparison.OrdinalIgnoreCase) ? null : Path.GetDirectoryName(folder));
        ImGui.SameLine(0, 4 * scale);
        // The two libraries, each opening on its own folders.
        if (Crumb("Poses", "poses", !scenes && folder == null))
            Show(false);
        if (Crumb("Scenes", "scenes", scenes && folder == null))
            Show(true);
        if (folder != null && library.RootOf(folder) is { } at)
        {
            var path = at;
            Separator();
            if (Crumb(PoseLibrary.RootName(at), "root", string.Equals(at, folder, StringComparison.OrdinalIgnoreCase)))
                Open(at);
            var parts = Path.GetRelativePath(at, folder).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i] == ".")
                    continue;
                path = Path.Combine(path, parts[i]);
                Separator();
                if (Crumb(parts[i], $"part{i}", i == parts.Length - 1))
                    Open(path);
            }
        }

        var searchWidth = 220 * scale;
        var after = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + 16 * scale;
        var right = ImGui.GetContentRegionMax().X - searchWidth - ImGui.GetFrameHeight() * 2 - ImGui.GetStyle().ItemSpacing.X * 2;
        ImGui.SameLine(Math.Max(after, right));
        if (listing != null)
            Ui.Spinner();
        else if (Ui.IconButton("library-refresh", FontAwesomeIcon.Sync, "Read the folder again"))
            listed = null;
        ImGui.SameLine();
        // No favourites among the scenes.
        if (!scenes)
            DrawFavouritesSwitch();
        ImGui.SetNextItemWidth(searchWidth);
        if (ImGui.InputTextWithHint("##library-filter", folder == null ? $"Search every folder ({Searched})" : $"Search this folder ({Searched})", ref filter, 128))
            resetScroll = true;
    }

    private string Searched => scenes ? "names" : "names, tags";

    /// <summary>Shows the other library where it was left, or this one's own folders.</summary>
    private void Show(bool showScenes)
    {
        if (scenes == showScenes)
            Open(null);
        else
            SetMode(showScenes);
    }

    private void DrawFavouritesSwitch()
    {
        ImGui.PushStyleColor(ImGuiCol.Text, favouritesOnly ? Theme.Current.Palette.Error : Theme.Current.Palette.Muted);
        if (Ui.IconButton("library-favourites", FontAwesomeIcon.Heart, favouritesOnly ? "Show every pose" : "Show only the favourites, in and below this folder"))
        {
            favouritesOnly = !favouritesOnly;
            resetScroll = true;
        }
        ImGui.PopStyleColor();
        ImGui.SameLine();
    }

    private static bool Crumb(string label, string id, bool current)
    {
        var palette = Theme.Current.Palette;
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.Text, current ? palette.Text : palette.Muted);
        ImGui.SameLine(0, 2 * Theme.Current.Metrics.Scale);
        var clicked = ImGui.Button($"{label}##crumb-{id}") && !current;
        ImGui.PopStyleColor(2);
        return clicked;
    }

    private static void Separator()
    {
        ImGui.SameLine(0, 2 * Theme.Current.Metrics.Scale);
        Ui.Icon(FontAwesomeIcon.CaretRight, Theme.Current.Palette.Disabled);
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
                scenes ? "Add a folder for your .ipscene files below." : "Add a folder of .pose files from Brio, Ktisis or Anamnesis below.");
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
            DrawGlyph(draw, entry.Folder ? FontAwesomeIcon.Folder : scenes ? FontAwesomeIcon.Sitemap : FontAwesomeIcon.Running, boxMin, box,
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
            // Tags are read for the tiles drawn only.
            tags = library.Tags.Get(entry.Path, entry.Written);
            if (tags == null)
                library.Tags.Request(entry.Path, entry.Written);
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

        if (hovered)
            ImGui.SetTooltip(overHeart ? favourite ? "Not a favourite" : "Make it a favourite" : TileTooltip(entry, blocked, tags));
        DrawMenu(entry, favourite);

        if (clicked && swallow == entry.Path)
            swallow = null;
        else if (clicked && overHeart)
            ToggleFavourite(entry);
        else if (doubled && !scenes && !entry.Folder && !overHeart && enabled && pressed == entry.Path)
        {
            // The click that ends the double click mustn't pick it again; with apply on open the first click applied it already.
            swallow = entry.Path;
            if (Import?.Options.ApplyOnSelect != true)
                Note(Pick(entry.Path, true));
        }
        else if (clicked && enabled)
        {
            if (entry.Folder)
                Open(entry.Path);
            else if (scenes)
                Note(OpenScene(entry.Path));
            else
            {
                pressed = entry.Path;
                Note(Pick(entry.Path));
            }
        }
        ImGui.PopID();
    }

    /// <summary>The tile's right-click menu: a library folder taken off the list; a pose made a favourite or not, its details edited, moved to the Recycle Bin.</summary>
    private void DrawMenu(PoseLibraryEntry entry, bool favourite)
    {
        var listingRoots = folder == null && filter.Trim().Length == 0 && !favouritesOnly;
        if (entry.Folder && !listingRoots && entry.Scene == null)
            return;
        if (!ImGui.BeginPopupContextItem("##tile-menu"))
            return;
        if (entry.Folder)
        {
            // An autosave folder that holds the scene: it opens through the load panel, as a scene of the library does.
            if (entry.Scene is { } scene)
            {
                var blocked = SceneLoad is { } load ? load.Refusal : "The posing core hasn't started.";
                if (ImGui.MenuItem("Load scene", "", false, blocked == null))
                    Note(OpenScene(scene));
                if (blocked != null)
                    Ui.Hint(blocked);
            }
            else if (library.ReadOnly(entry.Path))
                Ui.Hint("The autosaves stay on the list.");
            else if (ImGui.MenuItem("Remove from the list"))
                RemoveFolder(entry.Path);
        }
        else
        {
            var readOnly = library.ReadOnly(entry.Path);
            if (!scenes && ImGui.MenuItem(favourite ? "Not a favourite" : "Make it a favourite"))
                ToggleFavourite(entry);
            if (!scenes && ImGui.MenuItem("Edit details...", "", false, !readOnly))
                details.Edit(entry.Path, path =>
                {
                    listed = null;
                    thumbnails.Forget(path);
                    Note($"Saved {entry.Name}'s details.", false);
                });
            if (ImGui.MenuItem("Move to the Recycle Bin", "", false, deleting == null && !readOnly))
                deleting = (entry, RecycleBin.MoveAsync(entry.Path));
            if (readOnly)
                Ui.Hint("An autosave can't be changed or deleted here.");
        }
        ImGui.EndPopup();
    }

    private void ToggleFavourite(PoseLibraryEntry entry)
    {
        if (library.SetFavourite(entry.Path) == false && favouritesOnly)
            entries = [.. entries.Where(shown => shown != entry)];
    }

    private string TileTooltip(PoseLibraryEntry entry, string? blocked, ImmutableArray<string>? tags)
    {
        var text = entry.Name;
        // A search finds poses in folders below; say which.
        if ((filter.Trim().Length > 0 || favouritesOnly) && Path.GetDirectoryName(entry.Path) is { } parent &&
            (folder ?? library.RootOf(entry.Path)) is { } from && !string.Equals(parent, from, StringComparison.OrdinalIgnoreCase))
            text += "\n" + Path.GetRelativePath(from, parent);
        if (entry.Folder)
            return entry.Scene != null ? $"{text}\nRight-click to load the scene saved with it."
                : folder == null && filter.Trim().Length == 0 && !favouritesOnly && !library.ReadOnly(entry.Path)
                ? $"{text}\n{entry.Path}\nRight-click to take it off the list."
                : text;
        if (tags is { Length: > 0 } read)
            text += "\nTags: " + string.Join(", ", read);
        text += blocked != null ? "\n" + blocked
            : scenes ? "\nClick to open it: what it holds and how to load it show in the Scene tab."
            : "\nClick to preview it on the actor; double-click applies it.";
        return text + "\nRight-click for more.";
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

    /// <summary>The order the tiles are in and their size, kept in the settings.</summary>
    private void DrawView()
    {
        var scale = Theme.Current.Metrics.Scale;
        // The scenes are always newest first.
        var sortWidth = scenes ? 0 : 120 * scale;
        var sizeWidth = 160 * scale;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var after = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + 16 * scale;
        var right = ImGui.GetContentRegionMax().X - sortWidth - sizeWidth - ImGui.GetFrameHeight() - spacing * 2;
        ImGui.SameLine(Math.Max(after, right));
        if (!scenes)
        {
            ImGui.SetNextItemWidth(sortWidth);
            var newest = config.PoseLibraryNewestFirst;
            if (ImGui.BeginCombo("##library-sort", newest ? "Newest first" : "By name"))
            {
                if (ImGui.Selectable("By name", !newest))
                    Sort(false);
                if (ImGui.Selectable("Newest first", newest))
                    Sort(true);
                ImGui.EndCombo();
            }
            Ui.Tooltip("Folders come first either way. Newest is when it was added to its folder.");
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
        Ui.Tooltip("Picture size");
    }

    private void Sort(bool newest)
    {
        if (config.PoseLibraryNewestFirst == newest)
            return;
        config.PoseLibraryNewestFirst = newest;
        save();
        entries = PoseLibrary.Sorted(entries, newest);
        resetScroll = true;
    }

    /// <summary>The preview's Apply and Cancel, the last note, Save pose here, the folders to add, the count, the order and the size.</summary>
    private void DrawFooter(string? blocked)
    {
        var palette = Theme.Current.Palette;
        var scale = Theme.Current.Metrics.Scale;
        ImGui.Separator();
        // The pose preview's Apply and Cancel show with the poses only.
        var import = scenes ? null : Import;
        var noted = false;
        if (import is { Previewing: true })
        {
            Ui.Icon(FontAwesomeIcon.Running, palette.Accent);
            ImGui.SameLine(0, 4 * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(palette.Text, $"Previewing {import.Label}");
            ImGui.SameLine();
            if (Ui.PrimaryButton("Apply##library-apply", FontAwesomeIcon.Check))
                import.Apply();
            Ui.Tooltip("Keeps the imported pose, as one undo step.");
            ImGui.SameLine();
            if (ImGui.Button("Cancel##library-cancel"))
                import.Cancel();
            Ui.Tooltip("Puts the pose back as it was.");
            noted = true;
        }
        else if (import is { Loading: true } or { Pending: true })
        {
            Ui.Spinner();
            ImGui.SameLine(0, 4 * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(palette.Muted, $"Reading {import.Label}");
            noted = true;
        }
        if (note != null)
        {
            if (noted)
                ImGui.SameLine(0, 12 * scale);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(noteWarns ? palette.Warning : palette.Muted, note);
            noted = true;
        }
        else if (import?.Error is { } error && !noted)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(palette.Warning, error);
            noted = true;
        }
        if (!noted && blocked != null)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(palette.Muted, blocked);
        }

        if (folder != null && !library.ReadOnly(folder))
        {
            if (scenes)
                DrawSceneSave();
            else
                DrawSave(blocked);
        }

        if (Ui.IconTextButton(FontAwesomeIcon.FolderPlus, "Add folder", scenes ? "Add a folder for .ipscene files to the list." : "Add a folder of .pose files to the list."))
            AddFolder();
        if (!scenes && known is { Length: > 0 } found)
        {
            ImGui.SameLine();
            if (Ui.IconTextButton(FontAwesomeIcon.FolderPlus, "Add Brio/Anamnesis folders", string.Join("\n", found)))
            {
                foreach (var path in found)
                    poseLibrary.AddRoot(path);
                known = null;
            }
        }
        var count = entries.Count >= PoseLibraryState.SearchLimit && (filter.Trim().Length > 0 || favouritesOnly)
            ? $"The first {PoseLibraryState.SearchLimit} found"
            : entries.Count == 1 ? "1 item" : $"{entries.Count} items";
        ImGui.SameLine(0, 16 * scale);
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(palette.Hint, count);
        DrawView();
    }
}
