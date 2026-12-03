using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Camera tab: the GPose camera's properties (<see cref="CameraControl"/>), after Brio's camera editor (<c>UI/Controls/Editors/CameraEditor.cs</c>,
/// <c>DrawBrioCam</c>, GPL-3.0) and Ktisis's camera window (<c>Interface/Windows/CameraWindow.cs</c>, GPL-3.0): angle and pan in degrees, distance,
/// FoV offset in degrees, roll and portrait; the position offset and the fixed position behind a lock, as Ktisis's; lifted distance and pitch
/// limits and collision. Each row has its reset, and Reset all puts the camera back as GPose began with it. The values are the game's, read every
/// frame, so the game's own turns and zoom show; a drag writes each frame it changes. Not a pose edit: no undo step. Everything goes back when
/// GPose ends.
/// </summary>
internal sealed class CameraPanel
{
    private const float Degrees = 180 / MathF.PI;

    private string? problem;

    public void Draw(PoseSession session)
    {
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Video, "Not in GPose", "Enter GPose to set the camera. It goes back as it was when GPose ends.");
            return;
        }
        var control = session.CameraControl;
        // Null while the camera can't be set (no baseline yet, another camera active): the problem says why.
        if (control.Live is not { } live)
        {
            Ui.Banner("camera-blocked", Severity.Warning, control.Problem ?? CameraControl.Unreadable);
            return;
        }
        var setup = control.Setup;

        if (Ui.IconTextButton(FontAwesomeIcon.Undo, "Reset all", "Puts the camera back as GPose began with it and turns every setting here off."))
            problem = control.ResetAll();
        Ui.HintWrapped("The camera goes back as it was when GPose ends. Changing it isn't an undo step.");
        if (problem != null)
            Ui.Banner("camera-problem", Severity.Warning, problem);

        Ui.SectionHeader("View");
        var angle = new Vector2(live.DirH, live.DirV) * Degrees;
        if (Row("Angle", "Turn and tilt about the target, in degrees: the game's own camera angles.", CameraProperty.Angle, control,
                () => ImGui.DragFloat2("##camera-angle", ref angle, .25f, 0, 0, "%.1f°")))
            problem = control.SetAngle(angle / Degrees);
        var pan = live.Pan * Degrees;
        if (Row("Pan", "Turns the view away from the target, in degrees, sideways and up.", CameraProperty.Pan, control,
                () => ImGui.DragFloat2("##camera-pan", ref pan, .25f, 0, 0, "%.1f°")))
            problem = control.SetPan(pan / Degrees);
        var distance = live.Distance;
        if (Row("Distance", $"How far the camera is from the target, {live.MinDistance:0.##} to {live.MaxDistance:0.##}.", CameraProperty.Distance, control,
                () => ImGui.SliderFloat("##camera-distance", ref distance, live.MinDistance, live.MaxDistance, "%.2f", ImGuiSliderFlags.AlwaysClamp)))
            problem = control.SetDistance(distance);
        var (zoomMin, zoomMax) = CameraMaths.ZoomRange(live.FoV);
        var zoom = live.Zoom * Degrees;
        if (Row("FoV", $"Degrees added to the camera's field of view ({live.FoV * Degrees:0.#}° by the game).", CameraProperty.Zoom, control,
                () => ImGui.SliderFloat("##camera-zoom", ref zoom, zoomMin * Degrees, zoomMax * Degrees, "%.1f°", ImGuiSliderFlags.AlwaysClamp)))
            problem = control.SetZoom(zoom / Degrees);
        var roll = CameraMaths.UserRoll(live.Roll, setup.Portrait) * Degrees;
        if (Row("Roll", "Tilts the picture about the view, in degrees.", CameraProperty.Roll, control,
                () => ImGui.SliderFloat("##camera-roll", ref roll, -180, 180, "%.1f°", ImGuiSliderFlags.AlwaysClamp)))
            problem = control.SetRoll(roll / Degrees);
        var portrait = setup.Portrait;
        if (ImGui.Checkbox("Portrait##camera-portrait", ref portrait))
            problem = control.SetPortrait(portrait);
        Ui.Tooltip("Turns the picture a quarter turn, for a tall shot.");

        Ui.SectionHeader("Position");
        var offset = setup.Offset;
        if (Row("Offset", "Moves the camera by this much in the world, metres along X, Y and Z, keeping its view.", CameraProperty.Offset, control,
                () => ImGui.DragFloat3("##camera-offset", ref offset, .01f, 0, 0, "%.3f")))
            problem = control.SetOffset(offset);
        var scene = CameraState.Scene(CameraState.ActiveAddress());
        var isFixed = setup.Fixed != null;
        Ui.Label("Fixed", "Keeps the camera at one place in the world while you turn it; the offset still adds on.");
        if (Ui.IconButton("camera-lock", isFixed ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen,
                isFixed ? "Fixed. Click to follow the game's camera again." : "Click to fix the camera where it is now.", isFixed || scene != null))
            problem = isFixed ? control.SetFixed(null) : control.FixHere(scene!.Value.Position);
        ImGui.SameLine();
        var at = setup.Fixed ?? (scene is { } now ? CameraMaths.FixedFrom(now.Position, setup.Offset) : Vector3.Zero);
        ImGui.SetNextItemWidth(-1);
        using (Ui.Disabled(!isFixed))
        {
            if (ImGui.DragFloat3("##camera-fixed", ref at, .01f, 0, 0, "%.3f") && isFixed)
                problem = control.SetFixed(at);
        }
        if (session.CameraHooks.UpdateHook.State == HookState.Unavailable && control.Plan.NeedsUpdate)
            Ui.Banner("camera-update-hook", Severity.Warning, $"The camera's update hook is unavailable ({session.CameraHooks.UpdateHook.Reason}): the offset, the fixed position and the lifted pitch limits don't apply.");

        Ui.SectionHeader("Limits");
        var delimitDistance = setup.DelimitDistance;
        if (ImGui.Checkbox("Lift distance limits##camera-delimit-distance", ref delimitDistance))
            problem = control.SetDelimitDistance(delimitDistance);
        Ui.Tooltip($"Lets the camera go from {CameraMaths.WideDistance.X:0} to {CameraMaths.WideDistance.Y:0} away. Off puts the game's limits back.");
        var delimitPitch = setup.DelimitPitch;
        if (ImGui.Checkbox("Lift pitch limits##camera-delimit-pitch", ref delimitPitch))
            problem = control.SetDelimitPitch(delimitPitch);
        Ui.Tooltip($"Lets the camera tilt from {CameraMaths.WidePitch.X * Degrees:0}° to {CameraMaths.WidePitch.Y * Degrees:0}°. Off puts the game's limits back.");
        var collision = !setup.NoCollision;
        if (ImGui.Checkbox("Camera collision##camera-collision", ref collision))
            problem = control.SetCollision(collision);
        Ui.Tooltip("On, walls and the ground push the camera in, as the game does. Off, it stays at its distance.");
        if (session.CameraHooks.CollisionHook.State == HookState.Unavailable && control.Plan.NeedsCollision)
            Ui.Banner("camera-collision-hook", Severity.Warning, $"The collision hook is unavailable ({session.CameraHooks.CollisionHook.Reason}): collision stays on.");
    }

    /// <summary>A labelled row: the widget, then its reset button, enabled while the property is changed. True when the widget changed.</summary>
    private bool Row(string label, string help, CameraProperty property, CameraControl control, Func<bool> widget)
    {
        Ui.Label(label, help);
        var button = ImGui.GetFrameHeight();
        ImGui.SetNextItemWidth(MathF.Max(40 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - button - ImGui.GetStyle().ItemSpacing.X));
        var changed = widget();
        ImGui.SameLine();
        if (Ui.IconButton($"camera-reset-{property}", FontAwesomeIcon.Undo, $"Put the {label.ToLowerInvariant()} back as GPose began with it.", control.Changed(property)))
            problem = control.Reset(property);
        return changed;
    }
}
