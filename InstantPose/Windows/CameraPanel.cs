using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Camera tab: the camera list (<see cref="CameraList"/>) above the current camera's properties (<see cref="CameraControl"/>). The list is
/// Brio's camera list and lifetime buttons (<c>UI/Widgets/Camera/CameraLifetimeWidet.cs</c>, GPL-3.0: add, clone, rename, lock, delete) and
/// Ktisis's camera selector (<c>Interface/Components/Workspace/CameraSelector.cs</c>, GPL-3.0: previous and next as its keys); a click on a row
/// switches to it. The properties are after Brio's camera editor (<c>UI/Controls/Editors/CameraEditor.cs</c>, <c>DrawBrioCam</c>, GPL-3.0) and
/// Ktisis's camera window (<c>Interface/Windows/CameraWindow.cs</c>, GPL-3.0): angle and pan in degrees, distance, FoV offset in degrees, roll and
/// portrait; the position offset and the fixed position behind a lock, as Ktisis's; lifted distance and pitch limits and collision; the orbit
/// target (Ktisis's <c>DrawOrbitTarget</c>, here a pick of the tracked actors). Each row has its reset, and Reset all puts the camera back as
/// GPose began with it. The values are the game's, read every frame, so the game's own turns and zoom show; a drag writes each frame it changes.
/// An edit on the default camera makes a new camera from the view and lands there; a locked camera shows its values and takes no edit. Not a pose edit: no undo step. Everything goes back when GPose ends,
/// and the saved cameras go with it.
/// </summary>
internal sealed class CameraPanel
{
    private const float Degrees = 180 / MathF.PI;

    private string? problem;
    // The camera whose name is being typed and the text.
    private int renaming = -1;
    private string renameText = string.Empty;

    public void Draw(PoseSession session)
    {
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Video, "Not in GPose", "Enter GPose to set the camera. It goes back as it was when GPose ends.");
            return;
        }
        var list = session.Cameras;
        DrawList(list);
        if (list.Note is { } note)
            Ui.Banner("camera-note", Severity.Info, note);
        if (problem != null)
            Ui.Banner("camera-problem", Severity.Warning, problem);

        var control = session.CameraControl;
        // Null while the camera can't be set (no baseline yet, another camera active): the problem says why. Read after the list's clicks.
        if (control.Live is not { } live)
        {
            Ui.Banner("camera-blocked", Severity.Warning, control.Problem ?? CameraControl.Unreadable);
            return;
        }
        var setup = control.Setup;
        var refusal = list.EditRefusal;

        Ui.SectionHeader(list.Current.Name, list.Current.Kind == CameraKind.Default ? "The game's own camera" : list.Current.Locked ? "Locked" : null);
        if (refusal != null)
            Ui.HintWrapped(refusal);
        else if (list.Current.Kind == CameraKind.Default)
            Ui.HintWrapped(CameraList.DefaultHint);
        using var disabled = Ui.Disabled(refusal != null);
        if (Ui.IconTextButton(FontAwesomeIcon.Undo, "Reset all", "Puts the camera back as GPose began with it and turns every setting here off."))
            problem = list.Edit(camera => camera.ResetAll(), reset: true);
        Ui.HintWrapped("The camera goes back as it was when GPose ends. Changing it isn't an undo step.");

        Ui.SectionHeader("View");
        var angle = new Vector2(live.DirH, live.DirV) * Degrees;
        if (Row("Angle", "Turn and tilt about the target, in degrees: the game's own camera angles.", CameraProperty.Angle, list, control,
                () => ImGui.DragFloat2("##camera-angle", ref angle, .25f, 0, 0, "%.1f°")))
            Edit(list, camera => camera.SetAngle(angle / Degrees));
        var pan = live.Pan * Degrees;
        if (Row("Pan", "Turns the view away from the target, in degrees, sideways and up.", CameraProperty.Pan, list, control,
                () => ImGui.DragFloat2("##camera-pan", ref pan, .25f, 0, 0, "%.1f°")))
            Edit(list, camera => camera.SetPan(pan / Degrees));
        var distance = live.Distance;
        if (Row("Distance", $"How far the camera is from the target, {live.MinDistance:0.##} to {live.MaxDistance:0.##}.", CameraProperty.Distance, list, control,
                () => ImGui.SliderFloat("##camera-distance", ref distance, live.MinDistance, live.MaxDistance, "%.2f", ImGuiSliderFlags.AlwaysClamp)))
            Edit(list, camera => camera.SetDistance(distance));
        var (zoomMin, zoomMax) = CameraMaths.ZoomRange(live.FoV);
        var zoom = live.Zoom * Degrees;
        if (Row("FoV", $"Degrees added to the camera's field of view ({live.FoV * Degrees:0.#}° by the game).", CameraProperty.Zoom, list, control,
                () => ImGui.SliderFloat("##camera-zoom", ref zoom, zoomMin * Degrees, zoomMax * Degrees, "%.1f°", ImGuiSliderFlags.AlwaysClamp)))
            Edit(list, camera => camera.SetZoom(zoom / Degrees));
        var roll = CameraMaths.UserRoll(live.Roll, setup.Portrait) * Degrees;
        if (Row("Roll", "Tilts the picture about the view, in degrees.", CameraProperty.Roll, list, control,
                () => ImGui.SliderFloat("##camera-roll", ref roll, -180, 180, "%.1f°", ImGuiSliderFlags.AlwaysClamp)))
            Edit(list, camera => camera.SetRoll(roll / Degrees));
        var portrait = setup.Portrait;
        if (ImGui.Checkbox("Portrait##camera-portrait", ref portrait))
            Edit(list, camera => camera.SetPortrait(portrait));
        Ui.Tooltip("Turns the picture a quarter turn, for a tall shot.");

        Ui.SectionHeader("Position");
        var offset = setup.Offset;
        if (Row("Offset", "Moves the camera by this much in the world, metres along X, Y and Z, keeping its view.", CameraProperty.Offset, list, control,
                () => ImGui.DragFloat3("##camera-offset", ref offset, .01f, 0, 0, "%.3f")))
            Edit(list, camera => camera.SetOffset(offset));
        var scene = CameraState.Scene(CameraState.ActiveAddress());
        var isFixed = setup.Fixed != null;
        Ui.Label("Fixed", "Keeps the camera at one place in the world while you turn it; the offset still adds on.");
        if (Ui.IconButton("camera-lock", isFixed ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen,
                isFixed ? "Fixed. Click to follow the game's camera again." : "Click to fix the camera where it is now.", isFixed || scene != null))
            Edit(list, camera => isFixed ? camera.SetFixed(null) : camera.FixHere(scene!.Value.Position));
        ImGui.SameLine();
        var at = setup.Fixed ?? (scene is { } now ? CameraMaths.FixedFrom(now.Position, setup.Offset) : Vector3.Zero);
        ImGui.SetNextItemWidth(-1);
        using (Ui.Disabled(!isFixed))
        {
            if (ImGui.DragFloat3("##camera-fixed", ref at, .01f, 0, 0, "%.3f") && isFixed)
                Edit(list, camera => camera.SetFixed(at));
        }
        if (session.CameraHooks.UpdateHook.State == HookState.Unavailable && control.Plan.NeedsUpdate)
            Ui.Banner("camera-update-hook", Severity.Warning, $"The camera's update hook is unavailable ({session.CameraHooks.UpdateHook.Reason}): the offset, the fixed position and the lifted pitch limits don't apply.");

        Ui.SectionHeader("Orbit");
        DrawOrbit(session, list, control);

        Ui.SectionHeader("Limits");
        var delimitDistance = setup.DelimitDistance;
        if (ImGui.Checkbox("Lift distance limits##camera-delimit-distance", ref delimitDistance))
            Edit(list, camera => camera.SetDelimitDistance(delimitDistance));
        Ui.Tooltip($"Lets the camera go from {CameraMaths.WideDistance.X:0} to {CameraMaths.WideDistance.Y:0} away. Off puts the game's limits back.");
        var delimitPitch = setup.DelimitPitch;
        if (ImGui.Checkbox("Lift pitch limits##camera-delimit-pitch", ref delimitPitch))
            Edit(list, camera => camera.SetDelimitPitch(delimitPitch));
        Ui.Tooltip($"Lets the camera tilt from {CameraMaths.WidePitch.X * Degrees:0}° to {CameraMaths.WidePitch.Y * Degrees:0}°. Off puts the game's limits back.");
        var collision = !setup.NoCollision;
        if (ImGui.Checkbox("Camera collision##camera-collision", ref collision))
            Edit(list, camera => camera.SetCollision(collision));
        Ui.Tooltip("On, walls and the ground push the camera in, as the game does. Off, it stays at its distance.");
        if (session.CameraHooks.CollisionHook.State == HookState.Unavailable && control.Plan.NeedsCollision)
            Ui.Banner("camera-collision-hook", Severity.Warning, $"The collision hook is unavailable ({session.CameraHooks.CollisionHook.Reason}): collision stays on.");
    }

    /// <summary>
    /// The camera list: Add (from the view now), previous and next, then a row per camera, the default first; a click switches to it. Each
    /// saved camera locks, clones, renames and deletes.
    /// </summary>
    private void DrawList(CameraList list)
    {
        Ui.SectionHeader("Cameras", "The default camera is the game's own");
        if (Ui.PrimaryButton("Add camera", FontAwesomeIcon.Plus))
            problem = list.Create();
        Ui.Tooltip("A new camera from the view now: angle, pan, distance, FoV, roll and portrait. It becomes the current one.");
        ImGui.SameLine();
        if (Ui.IconButton("camera-previous", FontAwesomeIcon.ChevronLeft, "The camera before (a key in Settings, [ by default).", list.Cameras.Count > 1))
            problem = list.Cycle(-1);
        ImGui.SameLine();
        if (Ui.IconButton("camera-next", FontAwesomeIcon.ChevronRight, "The next camera (a key in Settings, ] by default).", list.Cameras.Count > 1))
            problem = list.Cycle(1);

        if (!ImGui.BeginTable("camera-list", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        ImGui.TableSetupColumn("Camera", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
        // A copy: a click may add or delete a camera.
        foreach (var camera in list.Cameras.ToList())
        {
            ImGui.PushID(camera.Id);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            var saved = camera.Kind != CameraKind.Default;
            if (ImGui.Selectable($"{camera.Name}{(camera.Locked ? " (locked)" : string.Empty)}##camera-row", camera == list.Current))
                problem = list.Select(camera.Id);
            Ui.Tooltip(saved ? "Click to switch to it." : "The game's own camera, as GPose began with it. Click to switch to it.");
            ImGui.TableNextColumn();
            if (Ui.IconButton("lock", camera.Locked ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen,
                    camera.Locked ? "Locked: edits are refused and it keeps its view. Click to unlock it." : "Click to lock it: edits are refused and it keeps the view it has now.", saved))
                problem = list.SetLocked(camera.Id, !camera.Locked);
            ImGui.SameLine();
            if (Ui.IconButton("clone", FontAwesomeIcon.Clone, "Clone: a copy of its values, made current.", saved))
                problem = list.Clone(camera.Id);
            ImGui.SameLine();
            if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename it.", saved))
            {
                renaming = camera.Id;
                renameText = camera.Name;
                ImGui.OpenPopup("rename");
            }
            if (renaming == camera.Id && ImGui.BeginPopup("rename"))
            {
                if (ImGui.IsWindowAppearing())
                    ImGui.SetKeyboardFocusHere();
                ImGui.SetNextItemWidth(200 * Theme.Current.Metrics.Scale);
                var enter = ImGui.InputTextWithHint("##rename-text", $"Camera {camera.Id}", ref renameText, CameraList.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
                if (ImGui.Button("Rename##rename-apply") || enter)
                {
                    problem = list.Rename(camera.Id, renameText);
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            ImGui.SameLine();
            if (Ui.IconButton("delete", FontAwesomeIcon.Trash, camera == list.Current ? "Delete it; the default camera takes over." : "Delete it.", saved, danger: true))
                problem = list.Delete(camera.Id);
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>The orbit target: none (the game's target) or a tracked actor, by the name the actor list shows.</summary>
    private void DrawOrbit(PoseSession session, CameraList list, CameraControl control)
    {
        var actors = session.Tracker.Actors.ToList();
        string[] labels = ["None (the game's target)", .. actors.Select(actor => $"{session.Names.Shown(new ActorId(actor.ObjectIndex, actor.Address), actor.Name)} ({actor.IndexText})")];
        var index = control.Setup.Orbit is { } orbit ? actors.FindIndex(actor => actor.ObjectIndex == orbit.ObjectIndex && actor.Address == orbit.Address) + 1 : 0;
        if (Row("Target", "The actor the camera turns about, in place of the GPose target. It goes back to the game's target when the actor goes.",
                CameraProperty.Orbit, list, control, () => Ui.Combo("##camera-orbit", ref index, labels)))
            Edit(list, camera => camera.SetOrbit(index > 0 && index <= actors.Count ? new ActorId(actors[index - 1].ObjectIndex, actors[index - 1].Address) : null));
        if (session.CameraHooks.OrbitHook.State == HookState.Unavailable && control.Plan.NeedsOrbit)
            Ui.Banner("camera-orbit-hook", Severity.Warning, $"The orbit hook is unavailable ({session.CameraHooks.OrbitHook.Reason}): the camera orbits the game's target.");
    }

    /// <summary>An edit of the current camera, refused on a locked one; on the default camera it makes a new camera from the view first.</summary>
    private void Edit(CameraList list, Func<CameraControl, string?> change) => problem = list.Edit(change);

    /// <summary>A labelled row: the widget, then its reset button, enabled while the property is changed. True when the widget changed.</summary>
    private bool Row(string label, string help, CameraProperty property, CameraList list, CameraControl control, Func<bool> widget)
    {
        Ui.Label(label, help);
        var button = ImGui.GetFrameHeight();
        ImGui.SetNextItemWidth(MathF.Max(40 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - button - ImGui.GetStyle().ItemSpacing.X));
        var changed = widget();
        ImGui.SameLine();
        if (Ui.IconButton($"camera-reset-{property}", FontAwesomeIcon.Undo, $"Put the {label.ToLowerInvariant()} back as GPose began with it.", control.Changed(property)))
            problem = list.Edit(camera => camera.Reset(property), reset: true);
        return changed;
    }
}
