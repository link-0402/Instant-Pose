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
/// </summary>
internal sealed class ExportDetailsWindow : ToolWindow
{
    private readonly ITextureProvider textures;
    private readonly FileDialogManager dialogs = new();
    private string author = string.Empty;
    private string version = string.Empty;
    private string tags = string.Empty;
    private string description = string.Empty;
    // The picture's path (for its preview) and its bytes as Base64, null without one.
    private string? imagePath;
    private string? image;
    private string? problem;

    public ExportDetailsWindow(ITextureProvider textures)
        : base("Save the pose with details###instantpose-export-details")
    {
        this.textures = textures;
        Size = new Vector2(420, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>The pose file panel's import and export, once the posing core has started.</summary>
    public ImportPreview? Import { get; set; }

    protected override void DrawContent()
    {
        if (Import is not { } import)
        {
            Ui.EmptyState(FontAwesomeIcon.Child, "The posing core hasn't started.");
            return;
        }
        // The export reads the writer's copies of the body: the watches stay while this window is open (a preview doesn't).
        import.KeepWatching();
        Ui.Label("Author");
        ImGui.InputText("##author", ref author, 128);
        Ui.Label("Version");
        ImGui.InputText("##version", ref version, 64);
        Ui.Label("Tags", "Separated by commas.");
        ImGui.InputText("##tags", ref tags, 512);
        Ui.Label("Description");
        ImGui.InputTextMultiline("##description", ref description, 4096, new Vector2(-1, 80 * Theme.Current.Metrics.Scale));

        Ui.Label("Picture", $"A PNG or JPEG of up to {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB, saved in the file as Brio saves one.");
        if (ImGui.Button(image == null ? "Add a picture" : "Replace the picture"))
            dialogs.OpenFileDialog("Pick a picture", "Pictures{.png,.jpg,.jpeg}", (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    Pick(paths[0]);
            }, 1, import.Folder, false);
        if (image != null)
        {
            ImGui.SameLine();
            if (ImGui.Button("Remove the picture"))
                (image, imagePath) = (null, null);
        }
        if (imagePath != null && textures.GetFromFile(imagePath).GetWrapOrEmpty() is { Width: > 0 } wrap)
        {
            var width = Math.Min(ImGui.GetContentRegionAvail().X, 240 * Theme.Current.Metrics.Scale);
            ImGui.Image(wrap.Handle, new Vector2(width, width * wrap.Height / wrap.Width));
        }

        ImGui.Spacing();
        var previewing = import.Previewing || import.Pending;
        if (Ui.PrimaryButton("Save", FontAwesomeIcon.Save, !previewing))
            dialogs.SaveFileDialog("Save the pose", "Pose files{.pose}", "Pose", PoseFiles.Extension, (ok, file) =>
            {
                if (!ok)
                    return;
                var metadata = new PoseMetadata(author, version, description, PoseFiles.SplitTags(tags), image);
                problem = import.Export(file, metadata);
                if (problem == null)
                    IsOpen = false;
            }, import.Folder, false);
        Ui.Tooltip(previewing ? "Apply or cancel the preview first." : "Saves the actor's pose as it shows now, with these details.");
        if (problem != null)
            Ui.Banner("details-error", Severity.Error, problem);
        dialogs.Draw();
    }

    /// <summary>Reads the picked picture; refused when it isn't a PNG or JPEG or is too large.</summary>
    private void Pick(string path)
    {
        try
        {
            if (new FileInfo(path).Length > PoseFiles.MaximumImageBytes)
            {
                problem = $"The picture is larger than {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB.";
                return;
            }
            var bytes = File.ReadAllBytes(path);
            problem = PoseFiles.ImageProblem(bytes);
            if (problem == null)
                (image, imagePath) = (Convert.ToBase64String(bytes), path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"The picture couldn't be read: {e.Message}";
        }
    }
}
