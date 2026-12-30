using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The camera editor, which the main window draws while a camera is picked in the Scene window (U2): the current camera's properties
/// (<see cref="CameraControl"/>). The camera list (<see cref="CameraList"/>: add, clone, rename, lock, delete, a click switches to it) is the
/// Scene window's Cameras group (<see cref="SceneWindow"/>). The properties are after Brio's camera editor (<c>UI/Controls/Editors/CameraEditor.cs</c>, <c>DrawBrioCam</c>, GPL-3.0) and
/// Ktisis's camera window (<c>Interface/Windows/CameraWindow.cs</c>, GPL-3.0). Top to bottom (U5): undo, redo and Reset all in one row; the
/// view (angle and pan in degrees, distance, the lens, roll, the portrait and orthographic toggles and the orthographic height, row
/// 104, the lens disabled while it is on); the position (the offset and the fixed position behind a lock, as Ktisis's, and the orbit target,
/// Ktisis's <c>DrawOrbitTarget</c>, here a pick of the tracked actors); lifted distance and pitch limits and collision; the tracked bones
/// (Ktisis's <c>DrawTracking</c>: aim at or follow the pose editor's selected bones, <see cref="DrawTracking"/>); then the presets and the
/// cutscene as folded headers. Each row has its reset, and Reset all puts the camera back as GPose began with it. The values are the game's,
/// read every frame, so the game's own turns and zoom show; a drag writes each frame it changes.
/// An edit on the default camera makes a new camera from the view and lands there; a locked camera shows its values and takes no edit. Not a
/// pose edit: the camera has its own undo and redo (Brio's camera editor's two buttons, <c>CameraEditor.cs</c> lines 54 to 66; <see cref="CameraList.Undo"/>),
/// a drag one step, ended once no widget is held. Everything goes back when GPose ends, and the saved cameras and their steps go with it. The
/// presets (Brio's camera presets, <c>Services/PresetSystem.cs</c> and <c>UI/Controls/Stateless/FileUIHelpers.cs</c>, here a list in a folded
/// header) save the current camera by name and load one as a new camera (<see cref="CameraPresetActions"/>). A free camera (Brio's free camera editor,
/// <c>CameraEditor.cs</c> lines 26 to 229: position, speed, Move2D, movement, FoV, roll, portrait) shows that it flies, its keys behind a help
/// mark, and its own rows in place of the game camera's; so does a game camera flown with Fly (<see cref="CameraList.Fly"/>) until Return
/// puts it back as a game camera where it was left. The cutscene header (<see cref="DrawCutscene"/>) plays an .xcp over the camera. The
/// presets and the cutscene draw whatever the camera above shows (blocked, free or not) and aren't disabled by a locked camera. The lens rows,
/// the only FoV control, are CameraPanel.Lens.cs, one-click framing, above the view's rows, CameraPanel.Framing.cs, and the composition guides' header comes before the presets (CameraPanel.Guides.cs).
/// </summary>
internal sealed partial class CameraPanel
{
    private const float Degrees = 180 / MathF.PI;
    private const string DeletePopup = "camera-preset-delete";

    private string? problem;
    // The posing window's place gizmo, as of the last draw (the cutscene's offset shows on it).
    private PlaceGizmos? places;
    // The presets: the name typed for Save, the one being renamed and its new name, the one asked about before a delete, the last load's note.
    private string presetName = string.Empty;
    private string? presetRenaming;
    private string presetRenameText = string.Empty;
    private string? presetDeleting;
    private string? presetNote;
    private CameraPresetActions? presets;

    public void Draw(PoseSession session, FreeCameraKeys? freeKeys, IReadOnlyDictionary<HotkeyAction, HotkeyBinding> hotkeys, ActorRoster? roster,
        CutsceneKeys? cutscene, FileDialogManager dialogs, PoseEditor? editor = null, PlaceGizmos? places = null)
    {
        this.places = places;
        // A gesture (a drag, a click) is one undo step: it ends on the first frame no widget is held.
        if (!ImGui.IsAnyItemActive())
            session.Cameras.Commit();
        SaveGuides(freeKeys?.Guides);
        if (!session.GPose.IsGPosing)
        {
            problem = null;
            Ui.EmptyState(FontAwesomeIcon.Video, "Not in GPose", "Enter GPose to set up the camera. Changes reset when you leave GPose.");
            return;
        }
        var list = session.Cameras;
        if (list.Note is { } note)
            Ui.Banner("camera-note", Severity.Info, note);
        if (problem != null)
            Ui.Banner("camera-problem", Severity.Warning, problem);
        if (freeKeys?.Problem is { } leave)
            Ui.Banner("camera-leave", Severity.Warning, leave);
        // The preset file's and a cutscene key's problems show here too: their headers may be folded.
        if (roster != null && session.CameraPresets.Problem is { } stored)
            Ui.Banner("camera-preset-store", Severity.Warning, stored);
        if (cutscene?.Problem is { } why)
            Ui.Banner("cutscene-problem", Severity.Warning, why);

        var control = session.CameraControl;
        // Null while the camera can't be set (no baseline yet, another camera active): the problem says why.
        if (control.Live is not { } live)
            Ui.Banner("camera-blocked", Severity.Warning, control.Problem ?? CameraControl.Unreadable);
        else if (control.Flight is { } flight)
            DrawFree(session, list, control, flight, live, freeKeys, hotkeys, roster, editor);
        else
            DrawView(session, list, control, live, freeKeys, hotkeys, editor);

        // Escape closes the preset popups, its key kept from the game (the same keys the posing window's popups use).
        Action closeOnEscape = () => freeKeys?.CloseOnEscape();
        ImGui.Spacing();
        if (freeKeys != null)
            DrawGuides(freeKeys.Guides, hotkeys);
        if (roster != null)
            DrawPresets(session, presets ??= new CameraPresetActions(session, roster), closeOnEscape);
        if (cutscene != null)
            DrawCutscene(session, cutscene, dialogs, hotkeys);
    }

    /// <summary>
    /// A game camera's rows: undo, redo, Reset all and Fly (the camera flies with the free camera's keys, at the free camera settings' speed, and
    /// comes back as a game camera where it was left), then the view, the position and orbit target, the limits and the tracked bones, all
    /// disabled while the camera refuses edits.
    /// </summary>
    private void DrawView(PoseSession session, CameraList list, CameraControl control, CameraValues live, FreeCameraKeys? freeKeys,
        IReadOnlyDictionary<HotkeyAction, HotkeyBinding> hotkeys, PoseEditor? editor)
    {
        var setup = control.Setup;
        var refusal = list.EditRefusal;
        // A shot settles within a few frames: a line for that long would only make the rows jump.
        if (refusal != null && !list.Framing)
            Ui.HintWrapped(refusal);
        else if (list.Current.Kind == CameraKind.Default)
            Ui.HintWrapped(CameraList.DefaultHint);
        using (Ui.Disabled(refusal != null))
        {
            DrawUndo(list, hotkeys);
            UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.UndoAlt, "Reset all"));
            if (Ui.IconTextButton(FontAwesomeIcon.UndoAlt, "Reset all", "Reset the camera to how GPose started, with every option off."))
                problem = list.Edit(camera => camera.ResetAll(), reset: true);
            UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Plane, "Fly"));
            if (Ui.IconTextButton(FontAwesomeIcon.Plane, "Fly",
                    "Fly this camera with the keys, then press Escape or Return to keep it where you left it."))
                problem = list.Fly(freeKeys?.Speed ?? FreeCameraMotion.DefaultSpeed, freeKeys?.Moves ?? true);
            Ui.HelpTip("Camera changes have their own undo, separate from the pose's. They reset when you leave GPose.");
        }

        // A locked camera still lets you unfold its settings. Keep any hook failures visible even when folded.
        DrawFraming(session, control, editor, freeKeys?.Guides, refusal != null);
        if (UiHelpers.Section("camera-view", "View", setup.Ortho ? "Orthographic" : null, defaultOpen: true))
            using (Ui.Disabled(refusal != null))
                DrawGameView(list, control, live);
        if (UiHelpers.Section("camera-position", "Position", setup.Fixed != null ? "Fixed" : null))
            using (Ui.Disabled(refusal != null))
                DrawPosition(session, list, control);
        if (session.CameraHooks.OrbitHook.State == HookState.Unavailable && control.Plan.NeedsOrbit)
            Ui.Banner("camera-orbit-hook", Severity.Warning, "Orbit target is unavailable, so the camera orbits the GPose target.");
        if (session.CameraHooks.UpdateHook.State == HookState.Unavailable && (control.Plan.NeedsUpdate || list.Current is { Kind: CameraKind.Game, Locked: true }))
            Ui.Banner("camera-update-hook", Severity.Warning,
                "Camera offset, fixed position, wider pitch range, bone tracking and camera lock aren't available.");

        if (UiHelpers.Section("camera-limits", "Limits", setup.NoCollision ? "Collision off" : null))
            using (Ui.Disabled(refusal != null))
                DrawLimits(list, setup);
        if (session.CameraHooks.CollisionHook.State == HookState.Unavailable && control.Plan.NeedsCollision)
            Ui.Banner("camera-collision-hook", Severity.Warning, "Collision can't be turned off right now.");

        var tracking = setup.Track?.Mode switch { CameraTrackMode.Aim => "Aim", CameraTrackMode.Follow => "Follow", _ => "Off" };
        if (UiHelpers.Section("camera-tracking", "Bone tracking", tracking))
            using (Ui.Disabled(refusal != null))
                DrawTracking(session, editor, list, control);
        if (control.Plan.Tracking is { Point: null } && session.CameraHooks.UpdateOn)
            Ui.HintWrapped("Waiting to read the tracked bones.");
    }

    private void DrawGameView(CameraList list, CameraControl control, CameraValues live)
    {
        var setup = control.Setup;
        var angle = new Vector2(live.DirH, live.DirV) * Degrees;
        if (Row("Angle", "Yaw and pitch around the target.", CameraProperty.Angle, list, control,
                () => ImGui.DragFloat2("##camera-angle", ref angle, .25f, 0, 0, "%.1f°")))
            Edit(list, camera => camera.SetAngle(angle / Degrees));
        var pan = live.Pan * Degrees;
        if (Row("Pan", "Aims the view away from the target, sideways and up.", CameraProperty.Pan, list, control,
                () => ImGui.DragFloat2("##camera-pan", ref pan, .25f, 0, 0, "%.1f°")))
            Edit(list, camera => camera.SetPan(pan / Degrees));
        var distance = live.Distance;
        if (Row("Distance", $"Distance from the target ({live.MinDistance:0.##} to {live.MaxDistance:0.##}).", CameraProperty.Distance, list, control,
                () => ImGui.SliderFloat("##camera-distance", ref distance, live.MinDistance, live.MaxDistance, "%.2f", ImGuiSliderFlags.AlwaysClamp)))
            Edit(list, camera => camera.SetDistance(distance));
        // An orthographic view has no field of view: its height is the zoom.
        using (Ui.Disabled(setup.Ortho))
            DrawLens(list, control, live);
        var roll = CameraMaths.UserRoll(live.Roll, setup.Portrait) * Degrees;
        if (Row("Roll", "Rotates the view around its centre.", CameraProperty.Roll, list, control,
                () => ImGui.SliderFloat("##camera-roll", ref roll, -180, 180, "%.1f°", ImGuiSliderFlags.AlwaysClamp)))
            Edit(list, camera => camera.SetRoll(roll / Degrees));
        var portrait = setup.Portrait;
        if (Ui.ToggleButton("Portrait##camera-portrait", ref portrait))
            Edit(list, camera => camera.SetPortrait(portrait));
        Ui.Tooltip("Rotates the view 90° for a tall shot.");
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Orthographic"));
        var ortho = setup.Ortho;
        if (Ui.ToggleButton("Orthographic##camera-ortho", ref ortho))
            Edit(list, camera => camera.SetOrtho(ortho));
        Ui.Tooltip("A flat view with no perspective. It starts at the current framing, so the view doesn't jump.");
        if (setup.Ortho)
        {
            var height = setup.OrthoHeight;
            Ui.Label("Height", $"How much the view shows from top to bottom ({CameraOrtho.MinHeight:0.#} to {CameraOrtho.MaxHeight:0} m).");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##camera-ortho-height", ref height, CameraOrtho.MinHeight, CameraOrtho.MaxHeight, "%.2f m", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp))
                Edit(list, camera => camera.SetOrtho(true, height));
            Ui.HintWrapped("Only Height zooms now. Lens, distance and the mouse wheel don't change the view.");
        }
    }

    private void DrawPosition(PoseSession session, CameraList list, CameraControl control)
    {
        var setup = control.Setup;
        var offset = setup.Offset;
        var isFixed = setup.Fixed != null;
        if (Row("Offset", "Moves the camera right, up and toward the target, along its orbit around the target (roll, portrait and pan aside). " +
                          "It turns with the camera, so the camera still circles the target.",
                CameraProperty.Offset, list, control, () => ImGui.DragFloat3("##camera-offset", ref offset, .01f, 0, 0, "%.3f m")))
            Edit(list, camera => camera.SetOffset(offset));
        if (isFixed)
            Ui.Hint("On a fixed camera, Offset moves the fixed position.");
        var scene = CameraState.Scene(CameraState.ActiveAddress());
        Ui.Label("Fixed", "Holds the camera at one position, turning in place there. Fixing takes the offset into that position.");
        var fixedOn = isFixed;
        if (UiHelpers.IconToggle("camera-fixed", FontAwesomeIcon.Lock, ref fixedOn,
                isFixed ? "Follow the game camera again." : "Fix the camera at its current position.", isFixed || scene != null))
            Edit(list, camera => isFixed ? camera.SetFixed(null) : camera.FixHere(scene!.Value.Position));
        ImGui.SameLine();
        var at = setup.Fixed ?? scene?.Position ?? Vector3.Zero;
        ImGui.SetNextItemWidth(-1);
        using (Ui.Disabled(!isFixed))
        {
            if (ImGui.DragFloat3("##camera-fixed", ref at, .01f, 0, 0, "%.3f m") && isFixed)
                Edit(list, camera => camera.SetFixed(at));
        }
        DrawOrbit(session, list, control);
    }

    private void DrawLimits(CameraList list, CameraSetup setup)
    {
        var delimitDistance = setup.DelimitDistance;
        if (Ui.Checkbox("Wider distance range##camera-delimit-distance", ref delimitDistance))
            Edit(list, camera => camera.SetDelimitDistance(delimitDistance));
        Ui.Tooltip($"Lets the camera go {CameraMaths.WideDistance.X:0} to {CameraMaths.WideDistance.Y:0} from the target.");
        var delimitPitch = setup.DelimitPitch;
        if (Ui.Checkbox("Wider pitch range##camera-delimit-pitch", ref delimitPitch))
            Edit(list, camera => camera.SetDelimitPitch(delimitPitch));
        Ui.Tooltip($"Lets the camera pitch from {CameraMaths.WidePitch.X * Degrees:0}° to {CameraMaths.WidePitch.Y * Degrees:0}°.");
        var collision = !setup.NoCollision;
        if (Ui.Checkbox("Collision##camera-collision", ref collision))
            Edit(list, camera => camera.SetCollision(collision));
        Ui.Tooltip("Walls and the ground push the camera in, as in normal play.");
    }

    /// <summary>
    /// A free camera's rows: a status row (flying, its keys behind a help mark, Leave, undo, redo, Reset all), then its flight (position, look,
    /// speed, Move 2D, keys move, Bring here: the picked actors or the posed one moved in front of it, <see cref="ActorRoster.BringToCamera"/>)
    /// and its view (FoV offset, roll, portrait); Reset all puts those three back. A flying game camera (<see cref="CameraList.Fly"/>) shows the
    /// same rows, with Return in place of Leave.
    /// </summary>
    private void DrawFree(PoseSession session, CameraList list, CameraControl control, FreeFlight flight, CameraValues live, FreeCameraKeys? freeKeys,
        IReadOnlyDictionary<HotkeyAction, HotkeyBinding> hotkeys, ActorRoster? roster, PoseEditor? editor)
    {
        var refusal = list.EditRefusal;
        if (refusal != null)
            Ui.HintWrapped(refusal);
        var flown = list.Flying;
        var leaveLabel = flown ? "Return" : "Leave";
        string Key(HotkeyAction action) => Hotkeys.Describe(Hotkeys.Of(hotkeys, action), key => ((VirtualKey)key).GetFancyName());
        if (session.CameraHooks.FlightProblem is { } blocked)
            Ui.Banner("camera-free-hook", Severity.Warning, blocked);
        else if (freeKeys?.Flying != true)
            Ui.Banner("camera-free-off", Severity.Warning, "The free camera can't fly right now.");
        else
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Flying");
            Ui.HelpTip((flight.Moves && !flight.Locked
                    ? $"Move: {Key(HotkeyAction.FreeForward)} {Key(HotkeyAction.FreeLeft)} {Key(HotkeyAction.FreeBack)} {Key(HotkeyAction.FreeRight)}\n" +
                      $"Up: {Key(HotkeyAction.FreeUp)} or {Key(HotkeyAction.FreeUpAlternate)}    Down: {Key(HotkeyAction.FreeDown)}\n" +
                      $"Faster: {Key(HotkeyAction.FreeFaster)}    Slower: {Key(HotkeyAction.FreeSlower)}\n" +
                      "Mouse wheel over the game: speed\n"
                    : "The keys don't move it.\n") +
                (flight.Locked ? "The camera is locked and can't rotate.\n" : "Drag over the game to rotate it.\n") +
                (flown ? "Escape with the game in front puts it back as a normal camera." : "Escape with the game in front leaves the free camera."));
            UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.SignOutAlt, leaveLabel));
        }
        if (Ui.IconTextButton(FontAwesomeIcon.SignOutAlt, leaveLabel, flown
                ? "Put the camera back as a normal camera here. Escape does the same."
                : "Return to the previous camera. Escape with the game in front does the same."))
            problem = list.Leave();
        // Undo and redo stay together.
        UiHelpers.SameLineIfFits(ImGui.GetFrameHeight() * 2 + ImGui.GetStyle().ItemSpacing.X);
        using (Ui.Disabled(refusal != null))
        {
            DrawUndo(list, hotkeys);
            UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.UndoAlt, "Reset all"));
            if (Ui.IconTextButton(FontAwesomeIcon.UndoAlt, "Reset all", "Reset lens, roll and portrait. The free camera stays where it is."))
                problem = list.Edit(camera => camera.ResetAll(), reset: true);
        }

        DrawFraming(session, control, editor, freeKeys?.Guides, refusal != null);
        if (UiHelpers.Section("camera-flight", "Flight", defaultOpen: true))
            using (Ui.Disabled(refusal != null))
                DrawFlight(list, flight, roster, Key(HotkeyAction.FreeFaster), Key(HotkeyAction.FreeSlower));
        if (!UiHelpers.Section("camera-free-view", "View"))
            return;
        using var disabled = Ui.Disabled(refusal != null);
        DrawLens(list, control, live);
        var roll = flight.Roll * Degrees;
        if (Row("Roll", "Rotates the view around its centre.", CameraProperty.Roll, list, control,
                () => ImGui.SliderFloat("##camera-roll", ref roll, -180, 180, "%.1f°", ImGuiSliderFlags.AlwaysClamp)))
            Edit(list, camera => camera.SetRoll(roll / Degrees));
        var portrait = control.Setup.Portrait;
        if (Ui.ToggleButton("Portrait##camera-portrait", ref portrait))
            Edit(list, camera => camera.SetPortrait(portrait));
        Ui.Tooltip("Rotates the view 90° for a tall shot. The keys and mouse follow it.");
    }

    private void DrawFlight(CameraList list, FreeFlight flight, ActorRoster? roster, string faster, string slower)
    {
        var pose = flight.Pose;
        var position = pose.Position;
        Ui.Label("Position");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat3("##free-position", ref position, .01f, 0, 0, "%.3f m"))
            Edit(list, camera => camera.SetFreePose(pose with { Position = position }));
        var look = new Vector2(pose.Yaw, pose.Pitch) * Degrees;
        Ui.Label("Look", "Yaw and pitch. Pitch stops short of straight up or down.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat2("##free-look", ref look, .25f, 0, 0, "%.1f°"))
            Edit(list, camera => camera.SetFreePose(pose with { Yaw = look.X / Degrees, Pitch = look.Y / Degrees }));
        var speed = flight.Speed;
        Ui.Label("Speed", $"Hold {faster} for {FreeCameraMotion.FastFactor:0.#}× faster, {slower} for {1 / FreeCameraMotion.SlowFactor:0.#}× slower.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##free-speed", ref speed, FreeCameraMotion.MinSpeed, FreeCameraMotion.MaxSpeed, "%.2f m/s", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp))
            Edit(list, camera => camera.SetFreeSpeed(speed));
        var move2D = flight.Move2D;
        if (Ui.ToggleButton("Move 2D##free-move2d", ref move2D))
            Edit(list, camera => camera.SetMove2D(move2D));
        Ui.Tooltip("Forward and back stay level, wherever it looks.");
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Keys move"));
        var moves = flight.Moves;
        if (Ui.ToggleButton("Keys move##free-moves", ref moves))
            Edit(list, camera => camera.SetFreeMoves(moves));
        Ui.Tooltip("Off, the movement keys stay the game's. Dragging over the game still rotates it.");
        var bring = roster?.BringCount ?? 0;
        if (Ui.IconTextButton(FontAwesomeIcon.StreetView, bring > 1 ? $"Bring {bring} here" : "Bring here",
                "Moves the picked actors, or the posed actor if none is picked, in a row in front of the camera, facing it, at their own height.\n" +
                "Ctrl+click or Shift+click actors in the actor list to pick several.",
                enabled: bring > 0))
            problem = roster!.BringToCamera(flight.Pose).Problem;
    }

    /// <summary>
    /// The current camera's undo and redo buttons (Brio's), with their keys: the pose's while the mouse is over this panel
    /// (<see cref="Hotkeys.Route"/>), and the camera's own from Settings, unbound by default.
    /// </summary>
    private void DrawUndo(CameraList list, IReadOnlyDictionary<HotkeyAction, HotkeyBinding> hotkeys)
    {
        string Name(HotkeyAction action) => Hotkeys.Describe(Hotkeys.Of(hotkeys, action), key => ((VirtualKey)key).GetFancyName());
        string Keys(HotkeyAction own, params HotkeyAction[] pose)
        {
            var parts = new List<string>();
            if (pose.Where(action => Hotkeys.Of(hotkeys, action).IsBound).Select(Name).ToList() is { Count: > 0 } bound)
                parts.Add($"{string.Join(" or ", bound)} with the mouse over this panel");
            if (Hotkeys.Of(hotkeys, own).IsBound)
                parts.Add(Name(own));
            return parts.Count > 0 ? $" ({string.Join(", or ", parts)})" : ". Set a key in Settings.";
        }
        if (Ui.IconButton("camera-undo", FontAwesomeIcon.Undo, $"Undo camera change{Keys(HotkeyAction.CameraUndo, HotkeyAction.Undo)}", list.CanUndo))
            problem = list.Undo();
        ImGui.SameLine();
        if (Ui.IconButton("camera-redo", FontAwesomeIcon.Redo,
                $"Redo camera change{Keys(HotkeyAction.CameraRedo, HotkeyAction.Redo, HotkeyAction.RedoAlternate)}", list.CanRedo))
            problem = list.Redo();
    }

    /// <summary>
    /// The presets, a folded header: a name and Save (the current camera as shown, replacing a preset of that name), then a row per preset with
    /// Load (a new camera, made current), Rename and Delete (confirmed). The file's problem, and a test's unsaved changes, show above.
    /// </summary>
    private void DrawPresets(PoseSession session, CameraPresetActions actions, Action closeOnEscape)
    {
        var store = session.CameraPresets;
        var records = store.Presets;
        if (!ImGui.CollapsingHeader($"Presets ({records.Count})###camera-presets"))
            return;
        if (store.Unsaved)
            Ui.Hint("Test changes, not saved.");
        if (presetNote != null)
            Ui.Banner("camera-preset-note", Severity.Info, presetNote);
        var buttonWidth = UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Save, "Replace");
        ImGui.SetNextItemWidth(MathF.Max(80 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - buttonWidth - ImGui.GetStyle().ItemSpacing.X));
        var enter = ImGui.InputTextWithHint("##camera-preset-name", "Preset name", ref presetName, CameraList.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
        UiHelpers.SameLineIfFits(buttonWidth);
        var nameProblem = CameraPresetStore.NameProblem(presetName);
        var replaces = nameProblem == null && store.Find(presetName) != null;
        if (Ui.IconTextButton(FontAwesomeIcon.Save, replaces ? "Replace" : "Save",
                nameProblem ?? $"{(replaces ? $"Replace {presetName.Trim()} with the current camera." : $"Save the current camera as {presetName.Trim()}.")} " +
                "Positions are kept relative to the GPose target, or your character.",
                enabled: nameProblem == null) || enter && nameProblem == null)
        {
            (_, problem) = actions.Save(presetName);
            presetNote = null;
        }
        if (records.Count == 0)
        {
            Ui.Hint("No camera presets yet.");
            return;
        }
        if (!ImGui.BeginTable("camera-presets", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        ImGui.TableSetupColumn("Preset", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
        var askDelete = false;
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
                CameraAnchor.Target => "Positioned relative to the GPose target.",
                CameraAnchor.You => "Positioned relative to your character.",
                _ => "Fixed position in the world.",
            } + (record.Orbit is { } orbit ? $"\nOrbits {(orbit.You ? "your character" : orbit.Name)}." : string.Empty)
              + (record.Track is { Actor: { } tracked } track
                  ? $"\nTracks {track.Bones.Count} {(track.Bones.Count == 1 ? "bone" : "bones")} of {(tracked.You ? "your character" : tracked.Name)} ({track.Mode switch { CameraTrackMode.Aim => "aim at bones", CameraTrackMode.Follow => "follow bones", _ => "not tracking" }})."
                  : string.Empty));
            ImGui.TableNextColumn();
            if (Ui.IconButton("load", FontAwesomeIcon.FolderOpen, "Load as a new camera, positioned relative to the GPose target."))
            {
                (problem, presetNote, _) = actions.Load(record.Name);
            }
            ImGui.SameLine();
            if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename"))
            {
                presetRenaming = record.Name;
                presetRenameText = record.Name;
                ImGui.OpenPopup("rename-preset");
            }
            if (presetRenaming == record.Name && UiHelpers.RenamePopup("rename-preset", record.Name, ref presetRenameText, CameraList.MaxName, closeOnEscape))
                problem = store.Rename(record.Name, presetRenameText);
            ImGui.SameLine();
            if (Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete", danger: true))
            {
                presetDeleting = record.Name;
                askDelete = true;
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
        // Opened and drawn outside the table and the rows' ids, so both are in one ID scope.
        if (askDelete)
            ImGui.OpenPopup(DeletePopup);
        if (presetDeleting is { } doomed && UiHelpers.ConfirmPopup(DeletePopup, $"Delete camera preset {doomed}?", "Delete", closeOnEscape))
        {
            if (store.Find(doomed) != null)
                problem = store.Delete(doomed);
            presetDeleting = null;
        }
    }

    /// <summary>
    /// The cutscene camera, a folded header (Brio's <c>CameraEditor.DrawBrioCutscene</c>, lines 507 to 631, GPL-3.0, without its animation and
    /// delay options): open an .xcp (its folder remembered), the base actor, scale, offset, loop and the FoV from the file, hiding the windows while
    /// it plays, play, pause and stop with their keys, and the time. While it plays or holds still, the camera rows above are refused. Its
    /// keys' refusal shows with the editor's banners.
    /// </summary>
    private void DrawCutscene(PoseSession session, CutsceneKeys cutscene, FileDialogManager dialogs, IReadOnlyDictionary<HotkeyAction, HotkeyBinding> hotkeys)
    {
        var player = session.Cutscene;
        var state = player.State switch
        {
            CutsceneState.Playing => " (playing)",
            CutsceneState.Paused => " (paused)",
            _ => string.Empty,
        };
        if (!ImGui.CollapsingHeader($"Cutscene{state}###camera-cutscene"))
            return;
        string Key(HotkeyAction action) => Hotkeys.Describe(Hotkeys.Of(hotkeys, action), key => ((VirtualKey)key).GetFancyName());
        Ui.Hint("Plays an XAT camera file (.xcp) on the camera.");
        if (session.CameraHooks.CutsceneProblem is { } blocked)
            Ui.Banner("cutscene-hook", Severity.Warning, blocked);
        if (cutscene.Problem == null && player.State == CutsceneState.Stopped && player.Note is { } note)
            Ui.Hint(note);
        if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, "Open .xcp", "Open an XAT camera file. A cutscene playing stops first."))
            dialogs.OpenFileDialog("Open an XAT camera file", "XAT camera files{.xcp}", (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    cutscene.Load(paths[0]);
            }, 1, cutscene.Folder, false);
        if (player.Path is not { } path)
        {
            Ui.Hint("No file loaded.");
            return;
        }
        ImGui.PushTextWrapPos(0f);
        ImGui.TextUnformatted($"{player.FileName}: {path.Keys.Count} keyframes, {path.Duration:0.00} s");
        ImGui.PopTextWrapPos();
        if (cutscene.FilePath is { } file)
            Ui.Tooltip(file);

        var actors = session.Tracker.Actors.ToList();
        string[] labels = ["GPose target", .. actors.Select(session.PickerLabel)];
        var index = cutscene.BaseActor is { } picked ? actors.FindIndex(actor => actor.ObjectIndex == picked.ObjectIndex && actor.Address == picked.Address) + 1 : 0;
        Ui.Label("Base", "The actor the file's positions are relative to, read on play. GPose target falls back to your character.");
        ImGui.SetNextItemWidth(-1);
        if (Ui.Combo("##cutscene-base", ref index, labels))
            cutscene.BaseActor = index > 0 && index <= actors.Count ? new ActorId(actors[index - 1].ObjectIndex, actors[index - 1].Address) : null;

        var settings = player.Settings;
        var scale = settings.Scale;
        Ui.Label("Scale", "Scales the file's positions along the base actor's axes, to fit a taller or shorter actor.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat3("##cutscene-scale", ref scale, .01f, 0, 0, "%.3f"))
            problem = player.SetSettings(settings with { Scale = scale });
        var offset = settings.Offset;
        Ui.Label("Offset", "Added to the file's positions after scaling, along the base actor's axes.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.DragFloat3("##cutscene-offset", ref offset, .01f, 0, 0, "%.3f m"))
            problem = player.SetSettings(settings with { Offset = offset });
        if (places != null)
        {
            // The offset as a point by the base actor: the file's origin, before its own positions.
            places.Toggle("cutscene-offset", () => new PlaceTarget
            {
                Id = "cutscene-offset",
                Read = () => cutscene.Base().Base is { } origin
                    ? (PoseGizmo.FromFrame(origin.Position, origin.Rotation, player.Settings.Offset), Quaternion.Identity)
                    : null,
                Write = (position, _) => cutscene.Base().Base is { } origin
                    ? player.SetSettings(player.Settings with { Offset = PoseGizmo.ToFrame(origin.Position, origin.Rotation, position) })
                    : "The base actor can't be read.",
                Live = () => player.Path != null,
            }, turns: false);
            UiHelpers.SameLineIfFits(ImGui.CalcTextSize("Offset on the game screen").X);
            ImGui.AlignTextToFramePadding();
            Ui.Hint("Offset on the game screen");
            if (places.Shows("cutscene-offset") && places.Problem is { } placeProblem)
                problem = placeProblem;
        }
        var loop = settings.Loop;
        if (Ui.Checkbox("Loop##cutscene-loop", ref loop))
            problem = player.SetSettings(settings with { Loop = loop });
        UiHelpers.SameLineIfFits(UiHelpers.CheckboxWidth("Use file FoV"));
        var fov = settings.FoV;
        if (Ui.Checkbox("Use file FoV##cutscene-fov", ref fov))
            problem = player.SetSettings(settings with { FoV = fov });
        Ui.Tooltip("Off keeps the camera's own FoV, which may suit a differently sized actor.");
        var hide = cutscene.HideWindows;
        if (Ui.Checkbox("Hide windows while playing##cutscene-hide", ref hide))
            cutscene.HideWindows = hide;
        Ui.Tooltip($"They come back when it stops. Stop key: {Key(HotkeyAction.CutsceneStop)}.");

        var playing = player.State == CutsceneState.Playing;
        if (Ui.PrimaryButton(player.State == CutsceneState.Paused ? "Resume" : "Play", FontAwesomeIcon.Play, enabled: !playing))
            cutscene.Play();
        Ui.Tooltip($"Play from the start, or resume a pause ({Key(HotkeyAction.CutscenePlayStop)}).");
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Pause, "Pause"));
        if (Ui.IconTextButton(FontAwesomeIcon.Pause, "Pause", "Holds the camera on the current frame.", enabled: playing))
            cutscene.Pause();
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Stop, "Stop"));
        if (Ui.IconTextButton(FontAwesomeIcon.Stop, "Stop", $"Restores the camera and its FoV ({Key(HotkeyAction.CutsceneStop)}).", enabled: player.State != CutsceneState.Stopped))
            cutscene.Stop();
        var time = (float)player.Time;
        Ui.Label("Time", "Moving it while stopped holds the camera at that frame.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##cutscene-time", ref time, 0, (float)path.Duration, "%.2f s", ImGuiSliderFlags.AlwaysClamp))
            cutscene.Seek(time);
        if (player.Frame is { } frame)
            Ui.Hint($"Keyframe {frame.Index + 1} of {path.Keys.Count}{(frame.Blend > 0 ? $", {frame.Blend:P0} toward the next" : string.Empty)}.");
    }

    /// <summary>The orbit target: none (the GPose target) or a tracked actor, by the name the actor list shows.</summary>
    private void DrawOrbit(PoseSession session, CameraList list, CameraControl control)
    {
        var actors = session.Tracker.Actors.ToList();
        string[] labels = ["GPose target", .. actors.Select(session.PickerLabel)];
        var index = control.Setup.Orbit is { } orbit ? actors.FindIndex(actor => actor.ObjectIndex == orbit.ObjectIndex && actor.Address == orbit.Address) + 1 : 0;
        if (Row("Orbit", "The actor the camera rotates around. Falls back to the GPose target if that actor leaves.",
                CameraProperty.Orbit, list, control, () => Ui.Combo("##camera-orbit", ref index, labels)))
            Edit(list, camera => camera.SetOrbit(index > 0 && index <= actors.Count ? new ActorId(actors[index - 1].ObjectIndex, actors[index - 1].Address) : null));
    }

    /// <summary>The pose editor's actor and selected body bones the camera would track, or null with why not.</summary>
    public static (ActorId Actor, string[] Bones)? TrackChoice(PoseEditor? editor, out string? refusal)
    {
        refusal = null;
        if (editor?.Actor is not { } actor)
            refusal = "No actor to pose yet.";
        else if (editor.Slot != SkeletonSlot.Body)
            refusal = "Select body bones. Weapon, prop and ornament bones can't be tracked.";
        else if (editor.Selection.Count == 0)
            refusal = "Select bones in the Posing window, or on the character while bones are shown.";
        else if (editor.Selection.Count > CameraTrack.MaxBones)
            refusal = $"Select at most {CameraTrack.MaxBones} bones to track.";
        else
            return (new ActorId(actor.ObjectIndex, actor.Address), [.. editor.Selection.Bones]);
        return null;
    }

    /// <summary>
    /// The tracked bones (row 106, after Ktisis's camera window, <c>CameraWindow.DrawTracking</c>, GPL-3.0): the mode, Use selected bones (the pose
    /// editor's actor and selected body bones, as Ktisis's button takes the selected bones), and the bones tracked with Clear.
    /// </summary>
    private void DrawTracking(PoseSession session, PoseEditor? editor, CameraList list, CameraControl control)
    {
        var track = control.Setup.Track;
        var choice = TrackChoice(editor, out var refusal);
        string[] modes = ["None", "Aim at bones", "Follow bones"];
        var mode = (int)(track?.Mode ?? CameraTrackMode.None);
        if (Row("Mode", "Aim looks at the bones' centre; Follow moves with them. None keeps the bones but stops tracking.",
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
        if (Ui.IconTextButton(FontAwesomeIcon.Crosshairs, "Use selected bones",
                refusal ?? $"Track {choice!.Value.Bones.Length} selected {(choice.Value.Bones.Length == 1 ? "bone" : "bones")} of {ActorName(session, choice.Value.Actor)}" +
                (track != null ? " instead." : ", in Aim mode."),
                enabled: choice != null))
            Edit(list, camera => camera.SetTracking(new CameraTrack(track?.Mode ?? CameraTrackMode.Aim, choice!.Value.Actor, choice.Value.Bones)));
        if (track == null)
        {
            Ui.Hint("No bones tracked.");
            return;
        }
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Times, "Clear"));
        if (Ui.IconTextButton(FontAwesomeIcon.Times, "Clear", "Stop tracking these bones."))
            Edit(list, camera => camera.SetTracking(null));
        Ui.HintWrapped($"{string.Join(", ", track.Bones.Select(BoneNames.Readable))} of {ActorName(session, track.Actor)}.");
    }

    /// <summary>The actor's shown name, or "a missing actor" while it isn't tracked.</summary>
    private static string ActorName(PoseSession session, ActorId actor) =>
        session.Tracker.Find(actor.ObjectIndex) is { } pose && pose.Address == actor.Address ? session.ShownName(pose) : "a missing actor";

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
        if (Ui.IconButton($"camera-reset-{property}", FontAwesomeIcon.UndoAlt, $"Reset {label.ToLowerInvariant()}", control.Changed(property)))
            problem = list.Edit(camera => camera.Reset(property), reset: true);
        return changed;
    }
}
