using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The lens rows, the camera's only FoV control (<see cref="CameraLens"/>): preset focal lengths, the current FoV as a full-frame focal length
/// (dragged or typed to set one), Keep framing, the dolly zoom, for orbit cameras, and the FoV offset's reset. A lens change goes through the
/// FoV offset's setter, so the reset and the camera's undo take it back; with Keep framing the distance changes in the same step.
/// </summary>
internal sealed partial class CameraPanel
{
    // Keep framing's box, and the last lens change's note (the nearest focal length reachable, a distance held at its limit).
    private bool keepFraming;
    private string? lensNote;

    private void DrawLens(CameraList list, CameraControl control, CameraValues live)
    {
        var refusal = CameraLens.FramingRefusal(control.Flight != null, control.Setup.Ortho, control.Setup.Fixed != null);
        var keep = keepFraming && refusal == null;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var presets = CameraLens.Presets;
        Ui.Label("Lens", "Full-frame focal lengths, in mm.");
        // As many equal buttons to a row as fit the widest label, so a narrow window wraps them rather than cutting their text.
        var widest = presets.Max(preset => UiHelpers.ButtonWidth(preset.ToString()));
        var perRow = Math.Clamp((int)((ImGui.GetContentRegionAvail().X + spacing) / (widest + spacing)), 1, presets.Length);
        var width = MathF.Max(widest, (ImGui.GetContentRegionAvail().X - spacing * (perRow - 1)) / perRow);
        for (var i = 0; i < presets.Length; i++)
        {
            if (i % perRow != 0)
                ImGui.SameLine();
            if (ImGui.Button($"{presets[i]}##lens-{presets[i]}", new Vector2(width, 0)))
                SetLens(list, presets[i], keep);
        }
        var focal = CameraLens.Focal(live.FoV + live.Zoom);
        Ui.Label("Focal", "The FoV as a full-frame focal length, matched on the view's height.");
        var button = ImGui.GetFrameHeight();
        ImGui.SetNextItemWidth(MathF.Max(40 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - button - spacing));
        if (ImGui.DragFloat("##lens-focal", ref focal, .5f, 1, 2000, "%.0f mm"))
            SetLens(list, focal, keep);
        ImGui.SameLine();
        if (Ui.IconButton($"camera-reset-{CameraProperty.Zoom}", FontAwesomeIcon.UndoAlt, "Reset lens", control.Changed(CameraProperty.Zoom)))
            problem = list.Edit(camera => camera.Reset(CameraProperty.Zoom), reset: true);
        // Its own line, so the focal field keeps the row's width.
        using (Ui.Disabled(refusal != null))
        {
            if (Ui.Checkbox("Keep framing##lens-keep", ref keep))
                keepFraming = keep;
        }
        Ui.Tooltip(refusal ?? "Moves the camera with each lens change, so the subject keeps its size.");
        if (lensNote != null)
            Ui.HintWrapped(lensNote);
    }

    /// <summary>One lens change on the current camera, as an edit of the camera list (a new camera from the default's view first).</summary>
    private void SetLens(CameraList list, float focal, bool keep)
    {
        string? note = null;
        problem = list.Edit(camera =>
        {
            var (why, said) = CameraLens.Apply(camera, focal, keep);
            note = said;
            return why;
        });
        lensNote = note;
    }
}
