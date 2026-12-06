using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Camera tab: the camera list (<see cref="CameraList"/>) above the current camera's properties (<see cref="CameraControl"/>). The list is
/// Brio's camera list and lifetime buttons (<c>UI/Widgets/Camera/CameraLifetimeWidet.cs</c>, GPL-3.0: add, clone, rename, lock, delete) and
/// Ktisis's camera selector (<c>Interface/Components/Workspace/CameraSelector.cs</c>, GPL-3.0: previous and next as its keys); a click on a row
/// switches to it. The properties are after Brio's camera editor (<c>UI/Controls/Editors/CameraEditor.cs</c>, <c>DrawBrioCam</c>, GPL-3.0) and
/// Ktisis's camera window (<c>Interface/Windows/CameraWindow.cs</c>, GPL-3.0): angle and pan in degrees, distance, FoV offset in degrees, roll and
/// portrait; the position offset and the fixed position behind a lock, as Ktisis's; lifted distance and pitch limits and collision; the orbit
/// target (Ktisis's <c>DrawOrbitTarget</c>, here a pick of the tracked actors); the tracked bones (Ktisis's <c>DrawTracking</c>: aim at or follow
/// the Pose tab's selected bones, <see cref="DrawTracking"/>); the orthographic view and its height (row 104, the FoV row disabled while it is on). Each row has its reset, and Reset all puts the camera back as
/// GPose began with it. The values are the game's, read every frame, so the game's own turns and zoom show; a drag writes each frame it changes.
/// An edit on the default camera makes a new camera from the view and lands there; a locked camera shows its values and takes no edit. Not a
/// pose edit: the camera has its own undo and redo (Brio's camera editor's two buttons, <c>CameraEditor.cs</c> lines 54 to 66; <see cref="CameraList.Undo"/>),
/// a drag one step, ended once no widget is held. Everything goes back when GPose ends, and the saved cameras and their steps go with it. The
/// presets (Brio's camera presets, <c>Services/PresetSystem.cs</c> and <c>UI/Controls/Stateless/FileUIHelpers.cs</c>, here a list in the tab)
/// save the current camera by name and load one as a new camera (<see cref="CameraPresetActions"/>). A free camera (Brio's free camera editor,
/// <c>CameraEditor.cs</c> lines 26 to 229: position, speed, Move2D, movement, FoV, roll, portrait) shows that it flies, its keys, and its own
/// rows in place of the game camera's. The cutscene section (<see cref="DrawCutscene"/>) plays an .xcp over the camera.
/// </summary>
internal sealed class CameraPanel
{
    private const float Degrees = 180 / MathF.PI;

    private string? problem;
    // The camera whose name is being typed and the text.
    private int renaming = -1;
    private string renameText = string.Empty;
    // The presets: the name typed for Save, the one being renamed and its new name, the one asked about before a delete, the last load's note.
    private string presetName = string.Empty;
    private string? presetRenaming;
    private string presetRenameText = string.Empty;
    private string? presetDeleting;
    private string? presetNote;
    private CameraPresetActions? presets;

    public void Draw(PoseSession session, FreeCameraKeys? freeKeys, IReadOnlyDictionary<HotkeyAction, HotkeyBinding> hotkeys, ActorRoster? roster,
        CutsceneKeys? cutscene, FileDialogManager dialogs, PoseEditor? editor = null)
    {
        // A gesture (a drag, a click) is one undo step: it ends on the first frame no widget is held.
        if (!ImGui.IsAnyItemActive())
            session.Cameras.Commit();
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Video, "Not in GPose", "Enter GPose to set the camera. It goes back as it was when GPose ends.");
            return;
        }
        var list = session.Cameras;
        DrawList(list, freeKeys);
        if (list.Note is { } note)
            Ui.Banner("camera-note", Severity.Info, note);
        if (problem != null)
            Ui.Banner("camera-problem", Severity.Warning, problem);
        if (freeKeys?.Problem is { } leave)
            Ui.Banner("camera-leave", Severity.Warning, leave);
        if (roster != null)
            DrawPresets(session, presets ??= new CameraPresetActions(session, roster));
        if (cutscene != null)
            DrawCutscene(session, cutscene, dialogs, hotkeys);

        var control = session.CameraControl;
        // Null while the camera can't be set (no baseline yet, another camera active): the problem says why. Read after the list's clicks.
        if (control.Live is not { } live)
        {
            Ui.Banner("camera-blocked", Severity.Warning, control.Problem ?? CameraControl.Unreadable);
            return;
        }
        if (control.Flight is { } flight)
        {
            DrawFree(session, list, control, flight, live, freeKeys, hotkeys);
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
        ImGui.SameLine();
        DrawUndo(list, hotkeys);
        Ui.HintWrapped("The camera goes back as it was when GPose ends. Its changes have their own undo, apart from the pose's.");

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
        // An orthographic view has no field of view: its height is the zoom.
        using (Ui.Disabled(setup.Ortho))
        {
            if (Row("FoV", $"Degrees added to the camera's field of view ({live.FoV * Degrees:0.#}° by the game).", CameraProperty.Zoom, list, control,
                    () => ImGui.SliderFloat("##camera-zoom", ref zoom, zoomMin * Degrees, zoomMax * Degrees, "%.1f°", ImGuiSliderFlags.AlwaysClamp)))
                Edit(list, camera => camera.SetZoom(zoom / Degrees));
        }
        var roll = CameraMaths.UserRoll(live.Roll, setup.Portrait) * Degrees;
        if (Row("Roll", "Tilts the picture about the view, in degrees.", CameraProperty.Roll, list, control,
                () => ImGui.SliderFloat("##camera-roll", ref roll, -180, 180, "%.1f°", ImGuiSliderFlags.AlwaysClamp)))
            Edit(list, camera => camera.SetRoll(roll / Degrees));
        var portrait = setup.Portrait;
        if (ImGui.Checkbox("Portrait##camera-portrait", ref portrait))
            Edit(list, camera => camera.SetPortrait(portrait));
        Ui.Tooltip("Turns the picture a quarter turn, for a tall shot.");
        ImGui.SameLine();
        var ortho = setup.Ortho;
        if (ImGui.Checkbox("Orthographic##camera-ortho", ref ortho))
            Edit(list, camera => camera.SetOrtho(ortho));
        Ui.Tooltip("A flat view with no perspective, as a plan or an elevation shows it. On, it starts at the height the view shows now, so the picture doesn't jump. Off puts the game's view back.");
        if (setup.Ortho)
        {
            var height = setup.OrthoHeight;
            Ui.Label("Height", $"How many metres the picture shows from top to bottom, {CameraOrtho.MinHeight:0.#} to {CameraOrtho.MaxHeight:0}: the orthographic zoom.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##camera-ortho-height", ref height, CameraOrtho.MinHeight, CameraOrtho.MaxHeight, "%.2f m", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp))
                Edit(list, camera => camera.SetOrtho(true, height));
            Ui.HintWrapped("Orthographic: the FoV, the distance and the mouse wheel don't change the picture; the height does.");
        }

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
            Ui.Banner("camera-update-hook", Severity.Warning, $"The camera's update hook is unavailable ({session.CameraHooks.UpdateHook.Reason}): the offset, the fixed position, the lifted pitch limits and the tracking don't apply.");

        Ui.SectionHeader("Orbit");
        DrawOrbit(session, list, control);

        Ui.SectionHeader("Tracking", "Aim at or follow bones");
        DrawTracking(session, editor, list, control);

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
    /// A free camera's rows: that it flies and on which keys, then its position and look, speed, Move2D and movement, and its FoV offset, roll and
    /// portrait; Reset all puts those three back.
    /// </summary>
    private void DrawFree(PoseSession session, CameraList list, CameraControl control, FreeFlight flight, CameraValues live, FreeCameraKeys? freeKeys,
        IReadOnlyDictionary<HotkeyAction, HotkeyBinding> hotkeys)
    {
        var refusal = list.EditRefusal;
        Ui.SectionHeader(list.Current.Name, list.Current.Locked ? "Free camera, locked" : "Free camera");
        if (refusal != null)
            Ui.HintWrapped(refusal);
        string Key(HotkeyAction action) => Hotkeys.Describe(Hotkeys.Of(hotkeys, action), key => ((VirtualKey)key).GetFancyName());
        if (session.CameraHooks.FlightProblem is { } blocked)
            Ui.Banner("camera-free-hook", Severity.Warning, blocked);
        else if (freeKeys?.Flying == true)
            Ui.Banner("camera-flying", Severity.Info,
                $"Flying. {(flight.Moves && !flight.Locked ? $"{Key(HotkeyAction.FreeForward)} {Key(HotkeyAction.FreeLeft)} {Key(HotkeyAction.FreeBack)} {Key(HotkeyAction.FreeRight)} move, " +
                    $"{Key(HotkeyAction.FreeUp)} or {Key(HotkeyAction.FreeUpAlternate)} up, {Key(HotkeyAction.FreeDown)} down, {Key(HotkeyAction.FreeFaster)} faster, " +
                    $"{Key(HotkeyAction.FreeSlower)} slower, the wheel sets the speed. " : "The keys don't move it. ")}" +
                $"{(flight.Locked ? "Locked, it doesn't turn either. " : "Turn it with the game's camera (drag over the game). ")}Escape with the game in front leaves it.");
        else
            Ui.Banner("camera-free-off", Severity.Warning, "The camera's update hook is off: the free camera doesn't fly.");
        if (Ui.IconTextButton(FontAwesomeIcon.SignOutAlt, "Leave", "Back to the camera before (Escape with the game in front does the same)."))
            problem = list.Leave();
        ImGui.SameLine();
        using var disabled = Ui.Disabled(refusal != null);
        if (Ui.IconTextButton(FontAwesomeIcon.Undo, "Reset all", "Puts the FoV, roll and portrait back; the free camera stays where it is."))
            problem = list.Edit(camera => camera.ResetAll(), reset: true);
        ImGui.SameLine();
        DrawUndo(list, hotkeys);

        Ui.SectionHeader("Free camera");
        var pose = flight.Pose;
        var position = pose.Position;
        Ui.Label("Position", "Where it is in the world, metres along X, Y and Z.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat3("##free-position", ref position, .01f, 0, 0, "%.3f"))
            Edit(list, camera => camera.SetFreePose(pose with { Position = position }));
        var look = new Vector2(pose.Yaw, pose.Pitch) * Degrees;
        Ui.Label("Look", "Which way it looks, in degrees: turn about up (yaw) and up or down (pitch, short of straight up or down).");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat2("##free-look", ref look, .25f, 0, 0, "%.1f°"))
            Edit(list, camera => camera.SetFreePose(pose with { Yaw = look.X / Degrees, Pitch = look.Y / Degrees }));
        var speed = flight.Speed;
        Ui.Label("Speed", $"Metres a second; {Key(HotkeyAction.FreeFaster)} goes {FreeCameraMotion.FastFactor:0.#} times faster, {Key(HotkeyAction.FreeSlower)} {1 / FreeCameraMotion.SlowFactor:0.#} times slower.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##free-speed", ref speed, FreeCameraMotion.MinSpeed, FreeCameraMotion.MaxSpeed, "%.2f m/s", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp))
            Edit(list, camera => camera.SetFreeSpeed(speed));
        var move2D = flight.Move2D;
        if (ImGui.Checkbox("Move2D##free-move2d", ref move2D))
            Edit(list, camera => camera.SetMove2D(move2D));
        Ui.Tooltip("Forward and back keep level, whatever way it looks up or down.");
        ImGui.SameLine();
        var moves = flight.Moves;
        if (ImGui.Checkbox("Keys move it##free-moves", ref moves))
            Edit(list, camera => camera.SetFreeMoves(moves));
        Ui.Tooltip("Off, its keys stay the game's; the game's camera still turns it.");

        Ui.SectionHeader("View");
        var (zoomMin, zoomMax) = CameraMaths.ZoomRange(live.FoV);
        var zoom = live.Zoom * Degrees;
        if (Row("FoV", $"Degrees added to the camera's field of view ({live.FoV * Degrees:0.#}° by the game).", CameraProperty.Zoom, list, control,
                () => ImGui.SliderFloat("##camera-zoom", ref zoom, zoomMin * Degrees, zoomMax * Degrees, "%.1f°", ImGuiSliderFlags.AlwaysClamp)))
            Edit(list, camera => camera.SetZoom(zoom / Degrees));
        var roll = flight.Roll * Degrees;
        if (Row("Roll", "Tilts the picture about the view, in degrees.", CameraProperty.Roll, list, control,
                () => ImGui.SliderFloat("##camera-roll", ref roll, -180, 180, "%.1f°", ImGuiSliderFlags.AlwaysClamp)))
            Edit(list, camera => camera.SetRoll(roll / Degrees));
        var portrait = control.Setup.Portrait;
        if (ImGui.Checkbox("Portrait##camera-portrait", ref portrait))
            Edit(list, camera => camera.SetPortrait(portrait));
        Ui.Tooltip("Turns the picture a quarter turn, for a tall shot; the keys and the turn follow it.");
    }

    /// <summary>The current camera's undo and redo buttons (Brio's), with their keys from Settings, unbound by default.</summary>
    private void DrawUndo(CameraList list, IReadOnlyDictionary<HotkeyAction, HotkeyBinding> hotkeys)
    {
        string Key(HotkeyAction action) => Hotkeys.Of(hotkeys, action) is { IsBound: true } binding
            ? $" ({Hotkeys.Describe(binding, key => ((VirtualKey)key).GetFancyName())})"
            : " (no key by default: Ctrl+Z stays the pose's; bind one in Settings)";
        var history = list.History;
        if (Ui.IconButton("camera-undo", FontAwesomeIcon.Reply,
                $"Undo this camera's last change{Key(HotkeyAction.CameraUndo)}. {history.UndoCount(list.Current.Id)} of at most {history.Limit} kept.", list.CanUndo))
            problem = list.Undo();
        ImGui.SameLine();
        if (Ui.IconButton("camera-redo", FontAwesomeIcon.Share, $"Redo this camera's last undone change{Key(HotkeyAction.CameraRedo)}.", list.CanRedo))
            problem = list.Redo();
    }

    /// <summary>
    /// The presets: a name and Save (the current camera as shown, replacing a preset of that name), then a row per preset with Load (a new camera,
    /// made current), Rename and Delete (after a Yes). The file's problem, and a test's unsaved changes, show above.
    /// </summary>
    private void DrawPresets(PoseSession session, CameraPresetActions actions)
    {
        var store = session.CameraPresets;
        Ui.SectionHeader("Presets", "Saved cameras, kept between sessions");
        if (store.Unsaved)
            Ui.Hint("A test's changes, not saved.");
        if (store.Problem is { } stored)
            Ui.Banner("camera-preset-store", Severity.Warning, stored);
        if (presetNote != null)
            Ui.Banner("camera-preset-note", Severity.Info, presetNote);
        var buttonWidth = 90 * Theme.Current.Metrics.Scale;
        ImGui.SetNextItemWidth(MathF.Max(80 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - buttonWidth - ImGui.GetStyle().ItemSpacing.X));
        var enter = ImGui.InputTextWithHint("##camera-preset-name", "Preset name", ref presetName, CameraList.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        var nameProblem = CameraPresetStore.NameProblem(presetName);
        var replaces = nameProblem == null && store.Find(presetName) != null;
        if (Ui.IconTextButton(FontAwesomeIcon.Save, replaces ? "Replace" : "Save",
                nameProblem ?? $"Saves the current camera as {presetName.Trim()}{(replaces ? ", replacing the preset of that name" : "")}: its view and settings, positions relative to the GPose target (else your GPose character).",
                enabled: nameProblem == null) || enter && nameProblem == null)
        {
            (_, problem) = actions.Save(presetName);
            presetNote = null;
        }
        var records = store.Presets;
        if (records.Count == 0)
        {
            Ui.Hint("No camera presets yet.");
            return;
        }
        if (presetDeleting is { } doomed && store.Find(doomed) != null)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.Current.Palette.Warning, $"Delete the camera preset {doomed}?");
            ImGui.SameLine();
            if (ImGui.Button("Yes##camera-preset-delete"))
            {
                problem = store.Delete(doomed);
                presetDeleting = null;
            }
            ImGui.SameLine();
            if (ImGui.Button("No##camera-preset-keep"))
                presetDeleting = null;
        }
        if (!ImGui.BeginTable("camera-presets", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        ImGui.TableSetupColumn("Preset", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
        // A copy: a click may rename or delete one.
        foreach (var record in records.ToArray())
        {
            ImGui.PushID(record.Name);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{record.Name}{(record.Kind == CameraKind.Free ? " (free)" : string.Empty)}");
            Ui.Tooltip(record.Anchor switch
            {
                CameraAnchor.Target => "Placed relative to the GPose target.",
                CameraAnchor.You => "Placed relative to your GPose character.",
                _ => "Placed in the world as it was saved.",
            } + (record.Orbit is { } orbit ? $"\nOrbits {(orbit.You ? "your GPose character" : orbit.Name)}." : string.Empty)
              + (record.Track is { Actor: { } tracked } track
                  ? $"\nTracks {track.Bones.Count} {(track.Bones.Count == 1 ? "bone" : "bones")} of {(tracked.You ? "your GPose character" : tracked.Name)} ({track.Mode})."
                  : string.Empty));
            ImGui.TableNextColumn();
            if (Ui.IconButton("load", FontAwesomeIcon.FolderOpen, "Load it as a new camera, made current, placed relative to the GPose target (else your GPose character)."))
            {
                (problem, presetNote, _) = actions.Load(record.Name);
            }
            ImGui.SameLine();
            if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename it."))
            {
                presetRenaming = record.Name;
                presetRenameText = record.Name;
                ImGui.OpenPopup("rename-preset");
            }
            if (presetRenaming == record.Name && ImGui.BeginPopup("rename-preset"))
            {
                if (ImGui.IsWindowAppearing())
                    ImGui.SetKeyboardFocusHere();
                ImGui.SetNextItemWidth(200 * Theme.Current.Metrics.Scale);
                var done = ImGui.InputTextWithHint("##rename-preset-text", record.Name, ref presetRenameText, CameraList.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
                if (ImGui.Button("Rename##rename-preset-apply") || done)
                {
                    problem = store.Rename(record.Name, presetRenameText);
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            ImGui.SameLine();
            if (Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete it, after a Yes.", danger: true))
                presetDeleting = record.Name;
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>
    /// The cutscene camera (Brio's <c>CameraEditor.DrawBrioCutscene</c>, lines 507 to 631, GPL-3.0, without its animation and delay options): open
    /// an .xcp (its folder remembered), the base actor, scale, offset, loop and the FoV from the file, hiding the windows while it plays, play,
    /// pause and stop with their keys, and the time. While it plays or holds still, the cameras and properties below are refused.
    /// </summary>
    private void DrawCutscene(PoseSession session, CutsceneKeys cutscene, FileDialogManager dialogs, IReadOnlyDictionary<HotkeyAction, HotkeyBinding> hotkeys)
    {
        var player = session.Cutscene;
        string Key(HotkeyAction action) => Hotkeys.Describe(Hotkeys.Of(hotkeys, action), key => ((VirtualKey)key).GetFancyName());
        Ui.SectionHeader("Cutscene", "An XAT camera file (.xcp) played on the camera");
        if (session.CameraHooks.CutsceneProblem is { } blocked)
            Ui.Banner("cutscene-hook", Severity.Warning, blocked);
        if (cutscene.Problem is { } why)
            Ui.Banner("cutscene-problem", Severity.Warning, why);
        else if (player.State == CutsceneState.Stopped && player.Note is { } note)
            Ui.Hint(note);
        if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, "Open .xcp", "Pick an XAT camera file; a cutscene playing stops first."))
            dialogs.OpenFileDialog("Open an XAT camera file", "XAT camera files{.xcp}", (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    cutscene.Load(paths[0]);
            }, 1, cutscene.Folder, false);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        if (player.Path is not { } path)
        {
            ImGui.TextUnformatted("No file loaded.");
            return;
        }
        ImGui.TextUnformatted($"{player.FileName}: {path.Keys.Count} keyframes, {path.Duration:0.00} s");
        if (cutscene.FilePath is { } file)
            Ui.Tooltip(file);

        var actors = session.Tracker.Actors.ToList();
        string[] labels = ["The GPose target", .. actors.Select(session.PickerLabel)];
        var index = cutscene.BaseActor is { } picked ? actors.FindIndex(actor => actor.ObjectIndex == picked.ObjectIndex && actor.Address == picked.Address) + 1 : 0;
        Ui.Label("Base", "The actor the file's positions and turns are relative to, read when it starts: the GPose target (else your GPose character), or the one picked.");
        ImGui.SetNextItemWidth(-1);
        if (Ui.Combo("##cutscene-base", ref index, labels))
            cutscene.BaseActor = index > 0 && index <= actors.Count ? new ActorId(actors[index - 1].ObjectIndex, actors[index - 1].Address) : null;

        var settings = player.Settings;
        var scale = settings.Scale;
        Ui.Label("Scale", "Multiplies the file's positions along the base actor's X, Y and Z, to fit a taller or shorter actor.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat3("##cutscene-scale", ref scale, .01f, 0, 0, "%.3f"))
            problem = player.SetSettings(settings with { Scale = scale });
        var offset = settings.Offset;
        Ui.Label("Offset", "Metres added to the file's positions after the scale, along the base actor's X, Y and Z.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat3("##cutscene-offset", ref offset, .01f, 0, 0, "%.3f"))
            problem = player.SetSettings(settings with { Offset = offset });
        var loop = settings.Loop;
        if (ImGui.Checkbox("Loop##cutscene-loop", ref loop))
            problem = player.SetSettings(settings with { Loop = loop });
        Ui.Tooltip("Starts again from the first keyframe after the last.");
        ImGui.SameLine();
        var fov = settings.FoV;
        if (ImGui.Checkbox("FoV from the file##cutscene-fov", ref fov))
            problem = player.SetSettings(settings with { FoV = fov });
        Ui.Tooltip("On, the camera's field of view follows the file's. Off, it keeps its own: less like the file, but it may fit another actor's size without a scale.");
        var hide = cutscene.HideWindows;
        if (ImGui.Checkbox("Hide Instant Pose while it plays##cutscene-hide", ref hide))
            cutscene.HideWindows = hide;
        Ui.Tooltip($"Its windows come back when the cutscene stops or ends. {Key(HotkeyAction.CutsceneStop)} stops it (Settings, Hotkeys).");

        var playing = player.State == CutsceneState.Playing;
        if (Ui.PrimaryButton(player.State == CutsceneState.Paused ? "Resume" : "Play", FontAwesomeIcon.Play, enabled: !playing))
            cutscene.Play();
        Ui.Tooltip($"Plays the file on the camera from the start, or on from a pause. Play or stop key: {Key(HotkeyAction.CutscenePlayStop)}.");
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Pause, "Pause", "Holds the cutscene where it is; the camera stays on it.", enabled: playing))
            cutscene.Pause();
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Stop, "Stop", $"Stops it ({Key(HotkeyAction.CutsceneStop)}): the camera and its FoV as they were.", enabled: player.State != CutsceneState.Stopped))
            cutscene.Stop();
        var time = (float)player.Time;
        Ui.Label("Time", "Seconds into the file. Moving it while stopped holds the cutscene still there.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##cutscene-time", ref time, 0, (float)path.Duration, "%.2f s", ImGuiSliderFlags.AlwaysClamp))
            cutscene.Seek(time);
        if (player.Frame is { } frame)
            Ui.Hint($"Keyframe {frame.Index + 1} of {path.Keys.Count}{(frame.Blend > 0 ? $", {frame.Blend:P0} toward the next" : string.Empty)}.");
    }

    /// <summary>
    /// The camera list: Add (from the view now), Add free camera, previous and next, then a row per camera, the default first; a click switches
    /// to it. Each saved camera locks, clones, renames and deletes.
    /// </summary>
    private void DrawList(CameraList list, FreeCameraKeys? freeKeys)
    {
        Ui.SectionHeader("Cameras", "The default camera is the game's own");
        var flying = list.Current.Kind == CameraKind.Free;
        if (Ui.PrimaryButton("Add camera", FontAwesomeIcon.Plus, enabled: !flying))
            problem = list.Create();
        Ui.Tooltip(flying ? CameraList.FlyingRefused : "A new camera from the view now: angle, pan, distance, FoV, roll and portrait. It becomes the current one.");
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Plane, "Add free camera", "A free camera where the view is now, with its FoV, roll and portrait. It becomes the current one and flies."))
            problem = list.CreateFree(freeKeys?.Speed ?? FreeCameraMotion.DefaultSpeed, freeKeys?.Moves ?? true);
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
            if (ImGui.Selectable($"{camera.Name}{(camera.Kind == CameraKind.Free ? " (free)" : string.Empty)}{(camera.Locked ? " (locked)" : string.Empty)}##camera-row", camera == list.Current))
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
        string[] labels = ["None (the game's target)", .. actors.Select(session.PickerLabel)];
        var index = control.Setup.Orbit is { } orbit ? actors.FindIndex(actor => actor.ObjectIndex == orbit.ObjectIndex && actor.Address == orbit.Address) + 1 : 0;
        if (Row("Target", "The actor the camera turns about, in place of the GPose target. It goes back to the game's target when the actor goes.",
                CameraProperty.Orbit, list, control, () => Ui.Combo("##camera-orbit", ref index, labels)))
            Edit(list, camera => camera.SetOrbit(index > 0 && index <= actors.Count ? new ActorId(actors[index - 1].ObjectIndex, actors[index - 1].Address) : null));
        if (session.CameraHooks.OrbitHook.State == HookState.Unavailable && control.Plan.NeedsOrbit)
            Ui.Banner("camera-orbit-hook", Severity.Warning, $"The orbit hook is unavailable ({session.CameraHooks.OrbitHook.Reason}): the camera orbits the game's target.");
    }

    /// <summary>The Pose tab's actor and selected body bones the camera would track, or null with why not.</summary>
    public static (ActorId Actor, string[] Bones)? TrackChoice(PoseEditor? editor, out string? refusal)
    {
        refusal = null;
        if (editor?.Actor is not { } actor)
            refusal = "Pick an actor and some of its bones in the Pose tab first.";
        else if (editor.Slot != SkeletonSlot.Body)
            refusal = "Pick bones of the actor's body in the Pose tab: a weapon's, prop's or ornament's can't be tracked.";
        else if (editor.Selection.Count == 0)
            refusal = "Pick some bones in the Pose tab first.";
        else if (editor.Selection.Count > CameraTrack.MaxBones)
            refusal = $"Pick at most {CameraTrack.MaxBones} bones to track.";
        else
            return (new ActorId(actor.ObjectIndex, actor.Address), [.. editor.Selection.Bones]);
        return null;
    }

    /// <summary>
    /// The tracked bones (row 106, after Ktisis's camera window, <c>CameraWindow.DrawTracking</c>, GPL-3.0): the mode, Use selected bones (the Pose
    /// tab's actor and selected body bones, as Ktisis's button takes the selected bones), and the bones tracked with Clear.
    /// </summary>
    private void DrawTracking(PoseSession session, PoseEditor? editor, CameraList list, CameraControl control)
    {
        var track = control.Setup.Track;
        var choice = TrackChoice(editor, out var refusal);
        string[] modes = ["None", "Aim at the bones", "Follow the bones"];
        var mode = (int)(track?.Mode ?? CameraTrackMode.None);
        if (Row("Mode", "Aim keeps the camera looking at the middle of the bones while it turns about its target. Follow moves the camera with the bones, so it keeps its place beside them. None keeps the bones without tracking them.",
                CameraProperty.Tracking, list, control, () => Ui.Combo("##camera-track-mode", ref mode, modes)))
        {
            var next = (CameraTrackMode)mode;
            if (track != null)
                Edit(list, camera => camera.SetTracking(track with { Mode = next }));
            else if (next != CameraTrackMode.None && choice is { } chosen)
                Edit(list, camera => camera.SetTracking(new CameraTrack(next, chosen.Actor, chosen.Bones)));
            else if (next != CameraTrackMode.None)
                problem = refusal;
        }
        if (Ui.IconTextButton(FontAwesomeIcon.Crosshairs, track != null ? "Use selected bones instead" : "Use selected bones",
                refusal ?? $"Tracks {choice!.Value.Bones.Length} {(choice.Value.Bones.Length == 1 ? "bone" : "bones")} of {ActorName(session, choice.Value.Actor)}: the Pose tab's actor and selected bones, {(track != null ? "in the mode above" : "aimed at")}.",
                enabled: choice != null))
            Edit(list, camera => camera.SetTracking(new CameraTrack(track?.Mode ?? CameraTrackMode.Aim, choice!.Value.Actor, choice.Value.Bones)));
        if (track == null)
        {
            Ui.Hint("No bones tracked.");
            return;
        }
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Times, "Clear", "Tracks no bones any more."))
            Edit(list, camera => camera.SetTracking(null));
        Ui.HintWrapped($"{string.Join(", ", track.Bones.Select(BoneNames.Readable))} of {ActorName(session, track.Actor)}.");
        if (control.Plan.Tracking is { Point: null } && session.CameraHooks.UpdateOn)
            Ui.HintWrapped("The bones can't be read now (a redraw?): the camera isn't moved until they can.");
    }

    /// <summary>The actor's shown name, or its object index while it isn't tracked.</summary>
    private static string ActorName(PoseSession session, ActorId actor) =>
        session.Tracker.Find(actor.ObjectIndex) is { } pose && pose.Address == actor.Address ? session.ShownName(pose) : $"object {actor.ObjectIndex}";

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
