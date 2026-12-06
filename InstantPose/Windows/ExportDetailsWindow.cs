using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// Saving the actor's pose with details, after Brio's metadata dialog (<c>UI/Modals/MetadataModal.cs</c>): an author, a version, tags,
/// a description and a picture (a PNG or JPEG, kept as its bytes in Base64, as Brio's <c>GetNewPreviewImage</c> keeps one), then the save
/// dialog and the pose file panel's export (<see cref="ImportPreview.Export"/>). The details stay for the next save while the plugin runs.
/// The library's "Edit details" opens it on a pose file instead (<see cref="Edit"/>): the file's details to change, saved into it with
/// its bones and every other field untouched (<see cref="PoseFiles.WithMetadata"/>), read and written on tasks.
/// </summary>
internal sealed class ExportDetailsWindow : ToolWindow
{
    private const string ExportTitle = "Save pose with details###instantpose-export-details";
    private const string EditTitle = "Edit pose details###instantpose-export-details";

    private readonly ITextureProvider textures;
    private readonly FileDialogManager dialogs = new();
    private string author = string.Empty;
    private string version = string.Empty;
    private string tags = string.Empty;
    private string description = string.Empty;
    // The picture's path (for its preview) and its bytes as Base64, null without one; a file's own picture has no path.
    private string? imagePath;
    private string? image;
    private string? problem;
    // The pose file whose details are edited, null for an export; the export's details, kept while a file's are edited.
    private string? editing;
    private (string Author, string Version, string Tags, string Description, string? ImagePath, string? Image)? exportDetails;
    private Task<PoseFile>? reading;
    private bool unreadable;
    // A save of a file's details under way: the file and what to tell when it is in, whatever the window shows by then.
    private (Task Task, string Path, Action<string>? Done)? writing;
    private Action<string>? edited;

    public ExportDetailsWindow(ITextureProvider textures)
        : base(ExportTitle)
    {
        this.textures = textures;
        Size = new Vector2(420, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>The pose file panel's import and export, once the posing core has started.</summary>
    public ImportPreview? Import { get; set; }

    /// <summary>The pose file whose details are edited, null while it saves the actor's pose.</summary>
    public string? Editing => editing;

    /// <summary>Opens the window to save the actor's pose, with the details typed for the last save.</summary>
    public void ShowExport()
    {
        // A save that ended while the window was closed is taken first: its library is told, or its failure stays shown.
        var failed = PollWrite();
        if (editing != null && exportDetails is { } kept)
            (author, version, tags, description, imagePath, image) = kept;
        editing = null;
        exportDetails = null;
        reading = null;
        unreadable = false;
        problem = failed;
        WindowName = ExportTitle;
        IsOpen = true;
    }

    /// <summary>Opens the window on <paramref name="path"/>'s details, read on a task; <paramref name="done"/> runs once they are saved into it.</summary>
    public void Edit(string path, Action<string> done)
    {
        // A save that ended while the window was closed is taken first; one still under way keeps the window on its file, shown.
        var failed = PollWrite();
        if (writing is { Task.IsCompleted: false })
        {
            IsOpen = true;
            BringToFront();
            return;
        }
        if (editing == null)
            exportDetails = (author, version, tags, description, imagePath, image);
        editing = path;
        edited = done;
        unreadable = false;
        (author, version, tags, description, imagePath, image, problem) = (string.Empty, string.Empty, string.Empty, string.Empty, null, null, failed);
        reading = Task.Run(() =>
        {
            if (new FileInfo(path).Length > PoseFiles.MaximumBytes)
                throw new InvalidDataException("The file is too large for a pose.");
            return PoseFiles.Parse(File.ReadAllBytes(path));
        });
        WindowName = EditTitle;
        IsOpen = true;
    }

    protected override void DrawContent()
    {
        PollWrite();
        if (editing != null)
        {
            if (!PollEdit())
                return;
        }
        else if (Import is { } import)
            // The export reads the writer's copies of the body: the watches stay while this window is open (a preview doesn't).
            import.KeepWatching();
        else
        {
            Ui.EmptyState(FontAwesomeIcon.Child, "Loading…");
            return;
        }
        if (editing != null)
            Ui.SectionHeader(Path.GetFileName(editing));
        Ui.Label("Author");
        ImGui.InputText("##author", ref author, 128);
        Ui.Label("Version");
        ImGui.InputText("##version", ref version, 64);
        Ui.Label("Tags");
        ImGui.InputTextWithHint("##tags", "Separated by commas", ref tags, 512);
        Ui.Label("Description");
        ImGui.InputTextMultiline("##description", ref description, 4096, new Vector2(-1, 80 * Theme.Current.Metrics.Scale));

        Ui.Label("Thumbnail", $"A PNG or JPEG up to {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB, saved in the pose file.");
        if (ImGui.Button(image == null ? "Add…##details-thumbnail" : "Replace…##details-thumbnail"))
            dialogs.OpenFileDialog("Choose a thumbnail", "Images{.png,.jpg,.jpeg}", (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    Pick(paths[0]);
            }, 1, editing != null ? Path.GetDirectoryName(editing) : Import?.Folder, false);
        if (image != null)
        {
            ImGui.SameLine();
            if (ImGui.Button("Remove##details-thumbnail-remove"))
                (image, imagePath) = (null, null);
            if (imagePath == null)
            {
                ImGui.SameLine();
                Ui.Hint("The file's current one.");
            }
        }
        if (imagePath != null && textures.GetFromFile(imagePath).GetWrapOrEmpty() is { Width: > 0 } wrap)
        {
            // Under the buttons, in the value column.
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Theme.Current.Metrics.PropertyGutter);
            var width = Math.Min(ImGui.GetContentRegionAvail().X, 240 * Theme.Current.Metrics.Scale);
            ImGui.Image(wrap.Handle, new Vector2(width, width * wrap.Height / wrap.Width));
        }

        ImGui.Spacing();
        var metadata = new PoseMetadata(author, version, description, PoseFiles.SplitTags(tags), image);
        if (editing is { } path)
        {
            if (Ui.PrimaryButton("Save details", FontAwesomeIcon.Save, writing == null))
                Write(path, metadata);
            Ui.Tooltip("The pose itself doesn't change.");
            if (writing != null)
            {
                ImGui.SameLine();
                Ui.Spinner();
            }
        }
        else
        {
            var import = Import!;
            var previewing = import.Previewing || import.Pending;
            if (Ui.PrimaryButton("Save…", FontAwesomeIcon.Save, !previewing))
                dialogs.SaveFileDialog("Save the pose", "Pose files{.pose}", "Pose", PoseFiles.Extension, (ok, file) =>
                {
                    if (!ok)
                        return;
                    problem = import.Export(file, metadata);
                    if (problem == null)
                        IsOpen = false;
                }, import.Folder, false);
            Ui.Tooltip(previewing ? "Apply or cancel the preview first." : "Save the actor's current pose with these details.");
        }
        if (problem != null)
            Ui.Banner("details-error", Severity.Error, problem);
        dialogs.Draw();
    }

    /// <summary>Takes the file's details once read; false while there is nothing to edit yet.</summary>
    private bool PollEdit()
    {
        if (reading is { IsCompleted: true } read)
        {
            reading = null;
            if (read.IsCompletedSuccessfully)
            {
                var file = read.Result;
                (author, version, description) = (file.Author ?? string.Empty, file.Version ?? string.Empty, file.Description ?? string.Empty);
                tags = string.Join(", ", file.Tags);
                (image, imagePath) = (file.Base64Image, null);
            }
            else
            {
                problem = $"Couldn't read the pose: {read.Exception?.InnerException?.Message}";
                unreadable = true;
            }
        }
        if (reading != null)
        {
            Ui.Hint("Reading the pose…");
            return false;
        }
        if (unreadable)
        {
            Ui.Banner("details-error", Severity.Error, problem ?? "No pose to edit.");
            return false;
        }
        return true;
    }

    /// <summary>
    /// Takes the end of a save, whenever it is called (this window's draw, the library's, the next Edit or export): the library told (it
    /// reads the folder again) and the window closed if it still shows that file, or why it failed, shown in the window (opened again if
    /// it was closed) and returned.
    /// </summary>
    public string? PollWrite()
    {
        if (writing is not { Task.IsCompleted: true } written)
            return null;
        writing = null;
        if (written.Task.IsCompletedSuccessfully)
        {
            written.Done?.Invoke(written.Path);
            if (editing == written.Path)
                IsOpen = false;
            return null;
        }
        problem = $"Couldn't save the details of {Path.GetFileName(written.Path)}: {written.Task.Exception?.InnerException?.Message}";
        IsOpen = true;
        return problem;
    }

    /// <summary>Saves <paramref name="metadata"/> into <paramref name="path"/> on a task: read, the details changed, written whole.</summary>
    private void Write(string path, PoseMetadata metadata)
    {
        problem = null;
        writing = (Task.Run(() =>
        {
            if (new FileInfo(path).Length > PoseFiles.MaximumBytes)
                throw new InvalidDataException("The file is too large for a pose.");
            PoseFiles.Save(path, PoseFiles.WithMetadata(File.ReadAllBytes(path), metadata));
        }), path, edited);
    }

    /// <summary>Reads the picked picture; refused when it isn't a PNG or JPEG or is too large.</summary>
    private void Pick(string path)
    {
        try
        {
            if (new FileInfo(path).Length > PoseFiles.MaximumImageBytes)
            {
                problem = $"The image is larger than {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB.";
                return;
            }
            var bytes = File.ReadAllBytes(path);
            problem = PoseFiles.ImageProblem(bytes);
            if (problem == null)
                (image, imagePath) = (Convert.ToBase64String(bytes), path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"Couldn't read the image: {e.Message}";
        }
    }
}
