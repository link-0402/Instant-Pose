using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Windowing;
using Dalamud.Utility;
using InstantPose.ImagePose;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// Pose from picture's consent, shown the first time the feature is used while its model files are missing (and again from Settings): what
/// it does, what is downloaded and from where, the licence as the model card states it, and Download, "Use files I already have..." or
/// Cancel. A picture that opened it starts by itself once the files are ready, and the window closes then; closing it first drops the picture.
/// </summary>
internal sealed class ImagePoseConsentWindow : ToolWindow
{
    public const string Purpose = "Pose from picture estimates a body pose from a reference picture with the InstantHMR model. " +
                                  "The picture is processed on this PC; nothing is uploaded.";

    public const string Licence = "The model files are under the SAM License. The model card says: " +
                                  "\"the nano, tiny, small and medium weights are for non-commercial use only\".";

    private readonly FileDialogManager dialogs = new();
    // Opened for a picture waiting on it: closed once the files are ready.
    private bool forPicture;
    // Closed by itself, the files ready: the picture waiting goes on.
    private bool closedReady;

    public ImagePoseConsentWindow()
        : base("Pose from picture###instantpose-imagepose-consent", ImGuiWindowFlags.NoCollapse)
    {
        Size = new Vector2(520, 360);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(420, 300), MaximumSize = new Vector2(900, 900) };
    }

    /// <summary>The posing core's pose from picture; null until it starts.</summary>
    public ImagePoseService? Service { get; set; }

    public void Open(bool picture)
    {
        forPicture = picture;
        closedReady = false;
        IsOpen = true;
        BringToFront();
    }

    /// <summary>Closed by the user (Cancel, Close, its close button), the picture waiting on it is dropped; closed by itself, it goes on.</summary>
    public override void OnClose()
    {
        if (!closedReady)
            Service?.Declined();
        forPicture = false;
        closedReady = false;
    }

    protected override void DrawContent()
    {
        if (Service is not { } service)
        {
            Ui.HintWrapped("Instant Pose hasn't started yet.");
            return;
        }
        var status = service.Models.Status;
        if (forPicture && status.State == ModelState.Ready && service.Accepted && !service.Checking && !service.Deleting)
        {
            closedReady = true;
            IsOpen = false;
            return;
        }
        ImGui.TextWrapped(Purpose);
        ImGui.Spacing();
        ImGui.TextWrapped($"It needs two model files, {ImagePoseUi.Megabytes(ImagePoseModels.ModelBytes)}, downloaded from huggingface.co/momolesang/InstantHMR into this folder:");
        Ui.HintWrapped(service.Models.Folder);
        ImGui.Spacing();
        ImGui.TextWrapped(Licence);
        ImagePoseUi.LicenceLinks();
        ImGui.Separator();
        ImagePoseUi.DrawStatus(service);
        ImGui.Spacing();
        if (status.State == ModelState.Downloading)
        {
            if (Ui.IconTextButton(FontAwesomeIcon.Times, "Cancel download"))
                service.CancelDownload();
        }
        else if (status.State == ModelState.Ready && service.Accepted)
        {
            if (ImGui.Button("Close"))
                IsOpen = false;
        }
        else
        {
            using (Ui.Disabled(service.Checking))
            {
                if (Ui.PrimaryButton($"Download ({ImagePoseUi.Megabytes(ImagePoseModels.ModelBytes)})", FontAwesomeIcon.Download, service.Models.UserFolder == null))
                    service.Download();
                if (service.Models.UserFolder != null)
                    Ui.Tooltip("Your own model folder is in use. Switch back to the plugin's folder in Settings to download.");
                ImGui.SameLine();
                if (ImGui.Button("Use files I already have..."))
                    ImagePoseUi.PickFolder(dialogs, service);
                ImGui.SameLine();
            }
            if (ImGui.Button("Cancel"))
                IsOpen = false;
        }
        dialogs.Draw();
    }
}

/// <summary>Pose from picture's pieces in other windows: the Settings block, the "From picture" menu, the reference picture's button.</summary>
internal static class ImagePoseUi
{
    public static string Megabytes(long bytes) => $"{bytes / 1_000_000.0:0} MB";

    /// <summary>Buttons that open the model card and the licence text in the browser.</summary>
    public static void LicenceLinks()
    {
        if (Ui.IconTextButton(FontAwesomeIcon.ExternalLinkAlt, "Model card", ImagePoseModels.ModelCard))
            Util.OpenLink(ImagePoseModels.ModelCard);
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.ExternalLinkAlt, "Licence text", ImagePoseModels.LicenceUrl))
            Util.OpenLink(ImagePoseModels.LicenceUrl);
    }

    /// <summary>The model files' state: missing, the download's progress, checking, ready, or why they failed.</summary>
    public static void DrawStatus(ImagePoseService service)
    {
        var status = service.Models.Status;
        if (service.Checking)
        {
            Ui.Hint("Checking the files…");
            return;
        }
        switch (status.State)
        {
            case ModelState.Downloading:
                var fraction = status.Total > 0 ? (float)status.Done / status.Total : 0f;
                ImGui.ProgressBar(fraction, new Vector2(-1, 0), $"{Megabytes(status.Done)} of {Megabytes(status.Total)}");
                break;
            case ModelState.Ready:
                Ui.HintWrapped("The model files are ready.");
                break;
            case ModelState.Failed:
                Ui.Banner("imagepose-failed", Severity.Warning, status.Problem ?? "The model files can't be used.");
                break;
            default:
                Ui.HintWrapped("The model files aren't downloaded yet.");
                break;
        }
    }

    public static void PickFolder(FileDialogManager dialogs, ImagePoseService service)
    {
        var start = service.Models.UserFolder is { } folder && Directory.Exists(folder) ? folder : null;
        dialogs.OpenFolderDialog("Choose the folder with the model files", (ok, path) =>
        {
            if (ok && !string.IsNullOrEmpty(path))
                service.UseFolder(path);
        }, start, false);
    }

    /// <summary>
    /// The Settings block: the files' state and folder, Download, "Use files I already have...", back to the plugin's folder, "Delete downloaded
    /// files" and "Show licence". Download and the folder pick ask for the consent first, until it was given.
    /// </summary>
    public static void DrawSettings(ImagePoseService service, FileDialogManager dialogs, Action<bool> showConsent, Action closeOnEscape)
    {
        Ui.SectionHeader("Pose from picture");
        DrawStatus(service);
        Ui.HintWrapped($"Model folder: {service.Models.Folder}");
        var status = service.Models.Status.State;
        var busy = status == ModelState.Downloading || service.Checking || service.Deleting;
        if (status == ModelState.Downloading)
        {
            if (Ui.IconTextButton(FontAwesomeIcon.Times, "Cancel download"))
                service.CancelDownload();
        }
        else if (Ui.IconTextButton(FontAwesomeIcon.Download, "Download", service.Models.UserFolder == null
                         ? $"Download the two model files ({Megabytes(ImagePoseModels.ModelBytes)}) into the plugin's folder."
                         : "Your own model folder is in use.",
                     enabled: !busy && service.Models.UserFolder == null && status != ModelState.Ready))
        {
            if (service.Accepted)
                service.Download();
            else
                showConsent(false);
        }
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, "Use files I already have...", "Pick a folder that has instanthmr-medium.onnx and mhr-body.onnx. They are checked, never changed.",
                enabled: !busy))
        {
            if (service.Accepted)
                PickFolder(dialogs, service);
            else
                showConsent(false);
        }
        if (service.Models.UserFolder != null)
        {
            if (Ui.IconTextButton(FontAwesomeIcon.UndoAlt, "Use the plugin's folder", "Read the model files from the plugin's own folder again.", enabled: !busy))
                service.UsePluginFolder();
            ImGui.SameLine();
        }
        if (Ui.IconTextButton(FontAwesomeIcon.Trash, "Delete downloaded files", "Delete the model files downloaded into the plugin's folder. Your own folder is never touched.",
                enabled: !busy && service.Models.HasDownloaded))
            ImGui.OpenPopup("delete-model-files");
        if (UiHelpers.ConfirmPopup("delete-model-files", $"Delete the downloaded model files ({Megabytes(ImagePoseModels.ModelBytes)})?", "Delete", closeOnEscape))
            service.DeleteDownloaded();
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.FileContract, "Show licence", "What pose from picture does, what it downloads, and the model files' licence."))
            showConsent(false);
        if (service.Message is { } message)
            Ui.HintWrapped(message);
        dialogs.Draw();
    }

    /// <summary>
    /// The "From picture" entry of the pose file panel's other sources: a submenu of each open reference picture by name, or with none open
    /// an item that opens the image picker, shows the pick as a reference picture and poses from it.
    /// </summary>
    public static void DrawMenu(ImagePoseService? service, ReferenceImageWindows? references, FileDialogManager dialogs)
    {
        var open = references?.Images.Images ?? [];
        if (open.Count == 0)
        {
            var refusal = service == null || references == null ? "Instant Pose hasn't started yet." : service.Refusal;
            if (ImGui.MenuItem("From picture...", false, refusal == null))
                dialogs.OpenFileDialog("Pose from picture", references!.Images.Filter, (ok, paths) =>
                {
                    if (ok && paths.Count > 0)
                        service!.FromFile(paths[0]);
                }, 1, null, false);
            Ui.Tooltip(refusal ?? "Pick a picture: it opens as a reference picture and its pose is estimated, as it shows.");
            return;
        }
        if (!ImGui.BeginMenu("From picture"))
            return;
        if (service == null)
            Ui.Hint("Instant Pose hasn't started yet.");
        else
            foreach (var image in open.ToArray())
            {
                if (ImGui.MenuItem($"{image.Name}##picture-{image.Id}", false, !image.Loading && service.Refusal == null))
                    service.FromPicture(image);
                Ui.Tooltip(service.Refusal ?? (image.Loading ? "Still loading."
                    : image.Area != null ? "Estimate the pose of the person in the box, as the picture shows (turned)."
                    : "Estimate the pose in this picture, as it shows (turned)."));
            }
        ImGui.EndMenu();
    }

    /// <summary>The reference picture toolbar's button: "Pose from this picture", or why not on hover.</summary>
    public static void DrawToolbarButton(ImagePoseService? service, ReferenceImage image)
    {
        if (service == null)
            return;
        var refusal = service.Refusal;
        if (Ui.IconButton("reference-pose", FontAwesomeIcon.Child, refusal ?? (image.Area != null
                    ? "Pose from the box: estimate that person's pose and preview it on the selected actor."
                    : "Pose from this picture: estimate the pose and preview it on the selected actor."),
                refusal == null && !image.Loading))
            service.FromPicture(image);
    }
}
