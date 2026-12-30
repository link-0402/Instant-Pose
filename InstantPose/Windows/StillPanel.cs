using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The high-quality still's part at the top of the Effects page (<see cref="StillRun"/>): how many frames, real depth of field, Take still, the
/// progress with Stop, and what would spoil it; and its Settings block, the folder and the frames to wait. The choices are saved.
/// </summary>
internal sealed class StillPanel(Configuration config, Action save, Action closeOnEscape)
{
    private readonly FileDialogManager dialogs = new();
    private string? folderProblem;

    /// <summary>The folder stills go to.</summary>
    public string Folder => config.StillFolder ?? PictureSaver.DefaultFolder;

    private int Frames => StillOptics.Counts.Contains(config.StillFrames) ? config.StillFrames : 64;

    private int Settle => Math.Clamp(config.StillSettleFrames, StillOptics.MinSettle, StillOptics.MaxSettle);

    public void Draw(PoseSession session)
    {
        // The Effects page says so itself.
        if (!session.GPose.IsGPosing)
            return;
        var still = session.Still;
        Ui.SectionHeader("High-quality still");
        if (still.Running)
        {
            var waiting = still.State == StillState.Waiting;
            ImGui.ProgressBar(still.Total > 0 ? (float)still.Taken / still.Total : 0, new Vector2(-1, 0),
                waiting ? "Waiting for a still camera" : $"{still.Taken} of {still.Total} frames");
            if (Ui.IconTextButton(FontAwesomeIcon.Stop, "Stop##still-stop", "Stop without saving (Escape)"))
                still.Cancel();
            DrawUnfrozen(still);
            return;
        }

        Ui.Label("Frames", "More frames give smoother edges and take longer.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##still-frames", $"{Frames}"))
        {
            closeOnEscape();
            foreach (var count in StillOptics.Counts)
                if (ImGui.Selectable($"{count}##still-frames-{count}", count == Frames))
                {
                    config.StillFrames = count;
                    save();
                }
            ImGui.EndCombo();
        }
        var realDof = config.StillRealDof;
        if (Ui.Checkbox("Real depth of field##still-dof", ref realDof))
        {
            config.StillRealDof = realDof;
            save();
        }
        Ui.Tooltip("Blur by moving the camera over a lens opening. Use 64 frames or more for strong blur.");
        if (realDof)
            Ui.HintWrapped($"Uses the focus and f/{session.PostFx.BokehDof.Aperture:F1} of Bokeh depth of field, which is off meanwhile.");

        var refusal = still.Refusal(realDof);
        if (Ui.IconTextButton(FontAwesomeIcon.Camera, "Take still##still-take", refusal ?? "Save a PNG without the UI. Don't move the camera meanwhile.", enabled: refusal == null))
            still.Start(new StillOptions(Frames, Settle, realDof, Folder));
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.FolderOpen, "Open folder"));
        DrawOpenFolder("still-open");

        DrawUnfrozen(still);
        if (still.State == StillState.Saving)
            Ui.Hint("Saving…");
        else if (still.Message is { } message)
        {
            if (still.Failed)
                Ui.Banner("still-failed", Severity.Warning, message);
            else
                Ui.HintWrapped(message);
        }
        Ui.HintWrapped(still.FindEffects?.Invoke() != null
            ? "Photos and stills include active ReShade effects. The game HUD and fitted preview pause during capture."
            : "To include ReShade effects in photos and stills, install or update the Instant Pose add-on in /ipose setup and restart the game.");
    }

    private static void DrawUnfrozen(StillRun still)
    {
        if (still.Unfrozen > 0)
            Ui.Banner("still-unfrozen", Severity.Warning, still.Unfrozen == 1
                ? "1 actor isn't frozen and may blur."
                : $"{still.Unfrozen} actors aren't frozen and may blur.");
    }

    /// <summary>The Settings block: the folder, chosen, reset and opened, and how many frames each shift waits.</summary>
    public void DrawSettings()
    {
        Ui.SectionHeader("High-quality stills");
        Ui.HintWrapped($"Saved to {Folder}");
        if (Ui.IconTextButton(FontAwesomeIcon.Folder, "Choose folder##still-choose"))
            dialogs.OpenFolderDialog("Choose a folder for stills", (ok, path) =>
            {
                if (!ok || string.IsNullOrEmpty(path))
                    return;
                config.StillFolder = path;
                save();
            }, Directory.Exists(Folder) ? Folder : null, false);
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.UndoAlt, "Default folder"));
        if (Ui.IconTextButton(FontAwesomeIcon.UndoAlt, "Default folder##still-default", "Save to Instant Pose in your Pictures folder.", enabled: config.StillFolder != null))
        {
            config.StillFolder = null;
            save();
        }
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.FolderOpen, "Open folder"));
        DrawOpenFolder("still-settings-open");
        var settle = Settle;
        Ui.Label("Frames to wait", "After each camera shift. Raise it if stills look smeared with DLSS or TAA.");
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        // Saved once when let go.
        if (ImGui.SliderInt("##still-settle", ref settle, StillOptics.MinSettle, StillOptics.MaxSettle, "%d", ImGuiSliderFlags.AlwaysClamp))
            config.StillSettleFrames = settle;
        if (ImGui.IsItemDeactivatedAfterEdit())
            save();
        dialogs.Draw();
    }

    private void DrawOpenFolder(string id)
    {
        if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, $"Open folder##{id}"))
        {
            folderProblem = null;
            try
            {
                Directory.CreateDirectory(Folder);
                Process.Start(new ProcessStartInfo { FileName = Folder, UseShellExecute = true });
            }
            catch (Exception error)
            {
                folderProblem = $"Couldn't open the folder: {error.Message}";
            }
        }
        if (folderProblem != null)
            Ui.Banner($"{id}-problem", Severity.Warning, folderProblem);
    }
}
