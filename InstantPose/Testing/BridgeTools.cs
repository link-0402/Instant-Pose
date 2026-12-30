using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Camera;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// Test tools for XIV Bridge, a separate dev plugin that lets Claude Code look inside the running game.
/// Registered over Dalamud IPC only when Instant Pose runs as a dev plugin; without the bridge nothing happens. The
/// bridge calls <c>InstantPose.XivBridge.Invoke</c> on a worker thread, and every tool hops to the framework thread,
/// where the posing core lives. The edit and pose tools change only Instant Pose's own edit store, undo steps, pose
/// captures and physics freeze. Follows Instant Edit's <c>Services/Testing/BridgeTools.cs</c>.
/// </summary>
internal sealed partial class BridgeTools : IDisposable
{
    private const string Owner = "InstantPose";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly PoseSession session;
    private readonly PoseEditor editor;
    private readonly PosingWindow window;
    private readonly PosingOverlay overlay;
    private readonly ImportPreview import;
    private readonly PoseBrowserWindow browser;
    private readonly PoseAutoSaver autoSaver;
    private readonly ActorRoster roster;
    private readonly FreeCameraKeys freeKeys;
    private readonly CutsceneKeys cutscene;
    private readonly SettingsHold<Configuration> settings;
    private readonly ReferenceImages references;
    private readonly ICallGateProvider<string, string, string> invoke;
    private readonly ICallGateSubscriber<object> ready;
    private readonly Dictionary<string, Func<JsonObject, JsonNode?>> tools;

    public BridgeTools(IDalamudPluginInterface pi, IFramework framework, IPluginLog log, PoseSession session, PoseEditor editor, PosingWindow window,
        PosingOverlay overlay, ImportPreview import, PoseBrowserWindow browser, PoseAutoSaver autoSaver,
        ActorRoster roster, FreeCameraKeys freeKeys, CutsceneKeys cutscene, SettingsHold<Configuration> settings, ReferenceImages references)
    {
        this.pi = pi;
        this.framework = framework;
        this.log = log;
        this.session = session;
        this.editor = editor;
        this.window = window;
        this.overlay = overlay;
        this.import = import;
        this.browser = browser;
        this.autoSaver = autoSaver;
        this.roster = roster;
        this.freeKeys = freeKeys;
        this.cutscene = cutscene;
        this.settings = settings;
        this.references = references;
        tools = new Dictionary<string, Func<JsonObject, JsonNode?>>(StringComparer.Ordinal)
        {
            ["instantpose_state"] = arguments => framework.RunOnFrameworkThread(State).GetAwaiter().GetResult(),
            ["instantpose_skeleton"] = arguments => framework.RunOnFrameworkThread(() => Skeleton(arguments)).GetAwaiter().GetResult(),
            ["instantpose_edit"] = arguments => framework.RunOnFrameworkThread(() => Edit(arguments)).GetAwaiter().GetResult(),
            // Waits for frames between its steps, so it hops to the framework thread itself.
            ["instantpose_pose"] = Pose,
            ["instantpose_ui"] = UiTool,
            ["instantpose_file"] = FileTool,
            ["instantpose_library"] = LibraryTool,
            ["instantpose_actors"] = ActorsTool,
            ["instantpose_gaze"] = GazeTool,
            ["instantpose_hints"] = HintsTool,
            ["instantpose_ground"] = GroundTool,
            // Builds on the thread pool between its framework-thread copies, so it stays on the bridge's worker thread.
            ["instantpose_surface"] = SurfaceTool,
            ["instantpose_expression"] = ExpressionTool,
            ["instantpose_faces"] = FacesTool,
            ["instantpose_status"] = StatusTool,
            ["instantpose_props"] = PropsTool,
            ["instantpose_camera"] = CameraTool,
            ["instantpose_framing"] = FramingTool,
            ["instantpose_world"] = WorldTool,
            ["instantpose_effects"] = EffectsTool,
            ["instantpose_still"] = StillTool,
            ["instantpose_studio"] = StudioTool,
            ["instantpose_lights"] = LightsTool,
            ["instantpose_lightsetup"] = LightSetupTool,
            ["instantpose_look"] = LookTool,
            ["instantpose_refs"] = RefsTool,
            ["instantpose_scene"] = SceneTool,
            ["instantpose_group"] = GroupPoseTool,
            ["instantpose_ipc"] = IpcTool,
            ["instantpose_together"] = TogetherTool,
            // Makes ONNX Runtime sessions, which takes a moment: stays on the bridge's worker thread.
            ["instantpose_imagepose"] = ImagePoseTool,
        };
        WatchIpcEvents();

        invoke = pi.GetIpcProvider<string, string, string>($"{Owner}.XivBridge.Invoke");
        invoke.RegisterFunc(Invoke);
        ready = pi.GetIpcSubscriber<object>("XivBridge.Ready");
        ready.Subscribe(Register);
        Register();
    }

    // guarded: the calls XIV Bridge refuses while another client holds the game, those that take or end the settings hold
    // (an older bridge ignores the key).
    private const string Tools = """
        [
          { "name": "instantpose_state",
            "description": "Everything Instant Pose's debug view shows: GPose state and its last change, the tracked index range and the indices seen, every hook (source, state, offset, calls per frame, thread, last call, errors), the tracked actors with their skeleton slots, partials (bones, resource id, file, pose present), type flags and root bone, and the camera check.",
            "inputSchema": { "type": "object", "properties": {} } },
          { "name": "instantpose_skeleton",
            "description": "The bones of one tracked actor's skeleton partial, read live from the current pose: index, name, parent, and model-space position, rotation and scale.",
            "inputSchema": { "type": "object", "properties": {
              "index": { "type": "integer", "description": "The actor's object index. Default: your GPose copy." },
              "slot": { "type": "string", "enum": ["Body", "MainHand", "OffHand", "Prop", "Ornament"], "description": "The skeleton slot. Default Body." },
              "partial": { "type": "integer", "description": "The partial skeleton's index. Default 0 (the body partial)." } } } },
          { "name": "instantpose_edit",
            "description": "Changes and measures bone edits. set stores a model-space offset for one bone (replacing its old one; all zero removes it), clear drops one bone's edit, clear_all drops every edit, freeze and unfreeze toggle the physics freeze, probe picks a bone to measure just before and just after the writer each frame (probe_off stops), report changes nothing. Every action returns the edits, the freeze state, the writer counters and the probe's last samples with the delta applied in each frame.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["set", "clear", "clear_all", "freeze", "unfreeze", "probe", "probe_off", "report"], "description": "Default report." },
              "index": { "type": "integer", "description": "The actor's object index. Default: your GPose copy." },
              "slot": { "type": "string", "enum": ["Body", "MainHand", "OffHand", "Prop", "Ornament"], "description": "Default Body." },
              "partial": { "type": "integer", "description": "The partial skeleton's index. Default 0." },
              "bone": { "type": "string", "description": "The bone's name, such as j_kubi. Needed by set, clear and probe." },
              "position": { "type": "array", "items": { "type": "number" }, "description": "Position delta [x, y, z] in model space. Default zero." },
              "rotation": { "type": "array", "items": { "type": "number" }, "description": "Rotation delta in degrees [x pitch, y yaw, z roll], applied on the right of the bone's rotation. Default zero." },
              "scale": { "type": "array", "items": { "type": "number" }, "description": "Scale delta [x, y, z], added. Default zero." },
              "samples": { "type": "integer", "description": "Probe samples to return, newest last. Default 60." } } } },
          { "name": "instantpose_pose",
            "description": "Drives the gesture API without a mouse and reads poses. watch makes the writer copy a partial's base pose (before the edits) and final pose (after the actor's writes) every frame until unwatch; begin and read watch for the moment and wait for the first copy, and leave no watch behind (a gesture watches its partial until it ends). begin starts a gesture on a partial; mode current (default) builds each update on this frame's pose (the newest base with the offsets from begin), so it rides along with running motion, mode start builds on the pose at begin and holds the changed bones there. update sends the whole change since begin for one bone: reset puts the bone at its reference local transform under its parent, rotation turns it by Euler degrees in model space, position moves it by a model-space vector (in that order; the bones below follow); bones it leaves alone keep their offsets exactly and the rest are converted against the newest base pose; update also reports how far the offsets, played back offline over that base, miss the target on the bones it converted (those it changed and the bones below them; the rest keep their offsets, so in start mode they sit off the target by however far the base moved since begin). end records one undo step if the edits changed, cancel puts them back. undo and redo work per actor. read reports, for one bone, the base, target and final model transforms of the writer's latest frame, the bone read live now (framework tick) and read live at the next UI draw next to the writer's final value of that same frame. Every action returns the active gesture, the actor's undo and redo counts and the partial's edit count.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["watch", "unwatch", "begin", "update", "end", "cancel", "undo", "redo", "read"], "description": "Default read." },
              "mode": { "type": "string", "enum": ["current", "start"], "description": "begin: what updates build on. Default current." },
              "index": { "type": "integer", "description": "The actor's object index. Default: your GPose copy." },
              "slot": { "type": "string", "enum": ["Body", "MainHand", "OffHand", "Prop", "Ornament"], "description": "Default Body." },
              "partial": { "type": "integer", "description": "The partial skeleton's index. Default 0." },
              "bone": { "type": "string", "description": "The bone's name, such as j_kubi. Needed by update and read." },
              "reset": { "type": "boolean", "description": "update: put the bone at its reference (rest) local transform first. Default false." },
              "rotation": { "type": "array", "items": { "type": "number" }, "description": "update: turn in degrees [x pitch, y yaw, z roll], in model space, since the gesture began." },
              "position": { "type": "array", "items": { "type": "number" }, "description": "update: move [x, y, z] in model space, since the gesture began." } } } },
          { "name": "instantpose_ui",
            "guarded": { "action": ["hold_settings", "release_settings"] },
            "description": "Drives the posing window and the overlay through the same handlers the mouse uses, and reports their state. Every call but close opens the main window and the posing window; close closes the main window (the plugin off). windowOpen is the main window's, posingWindowOpen the posing window's. actor picks the GPose actor; click clicks a bone as in the list or on the character (ctrl, shift); select sets the selection by names; siblings and descendants select those of a bone (default the primary), add keeps the selection; clear_selection empties it. overlay sets the dots mode (mode) and the areas whose bones get a dot (areas, any of body, face and hair; on the body slot only, and selected bones keep theirs); gizmo sets the operation, the axes (bone = ImGuizmo local, character = world), axis flip, hold snap (Ctrl snaps the mouse's drags) and ray snap (Shift during the mouse's move drops the gizmo onto the world); the tool's drags take neither. drag_begin starts a gizmo drag from the gizmo's matrix now, drag_step moves it (matrix: 16 numbers M11..M44 in model space; or turn in degrees about the bone's axes (turn_space bone) or the character's (model), move in model space, scale as a factor, each relative to where the drag has the gizmo now) through the exact function the ImGuizmo handler calls, drag_end ends it (one undo step); drag_begin needs the overlay drawing (not Off, window open, in GPose), and a drag ends when the overlay stops drawing. With the IK box on, a move drags with IK where the bone allows it (limb, strand, tongue, hips or head with the ticked Hold bones held) and a turn solves the joints, as the mouse's drag does. ik sets the IK box (enabled), the Bend slider (bend, degrees) and the Hold boxes the primary bone's drag shows (holds: bone name to true or false). ik_drag runs one whole gizmo drag (begin, steps, end) by move (model space) or turn (degrees, turn_space), the gizmo's operation allowing it. reach is the window's Reach to: the active bone moved once onto a body bone (bone) of any tracked actor (index, default the posed actor), stopped gap metres short (0 to 0.3, default the saved gap, which it doesn't change) on the line back towards the bone, through the same gizmo drag (IK, Bend, Hold, mirror modes and locks as in a drag; one undo step); refused while another edit is open (an import's open preview is kept first, as its own undo step); reachMiss is how far the bone ended from its aim, in metres. place_on_body is the Reach panel's Place on body for the active hand: pick begin starts the pick (the bodies read 1.5 m around the shoulder, the posed actor without that arm; the tool waits up to 10 s for them), cancel ends it as Escape does, place (default) starts it when none is under way and places the hand on the spot under screen ([x, y] pixels in the game window, the mouse's ray through the game camera), on a world ray (origin, direction), nearest a world point (point, within 10 cm), or on a measured place as the panel's list names it (place, on the actor index, default the posed one), through hand contact's full solve on that spot (limb, or Whole arm when ticked; Fit; one undo step); stay keeps the pick as Shift+click does. The reply's place is the pick (picking, hand, status, refusal: why the button is greyed, build, buildMs, triangles, actors, places: every measured place's name, actor, bone, point and normal, overlayWanted, hovered and last spots: point, normal, actor, bone, region, label) and contact the solve's result as ik.contact (outOfReach with miss, metres, when the hand stops short). map shows or hides the bone map (view) and picks its page (body or face); map_spot reports where the map last drew a bone's dots and which bone the mouse's hit test takes there, and with click clicks it (ctrl, shift) as the mouse does. categories sets the category filter: category with enabled (default toggles), all (true or false), only, reset (Brio's overlay default), nsfw (the NSFW switch), only_moved (the Only moved bones box: the list and the dots show only bones whose edit passes 0.5 degrees, 0.5 mm or 0.5 % scale, and the selected ones). reopen_button sets the reopen button's setting (enabled), the small button that opens the main window in GPose while it is closed; every call but close opens the window, so the button shows only after a close, from the next frame (a close with detail full and sections [reopenButton] reports it). preset_save, preset_apply and preset_delete work on named category presets (name). lock and unlock lock a bone (default the primary): locked bones are refused by the gizmo, ball and fields, skipped by edits of several bones and the resets, and an IK move that would bend one runs without IK. mirror_pose mirrors the body's pose left for right across the character's middle (one undo step; face and hair keep theirs; bones the game's physics drives, hair, ears, clothes and _phys bones by Brio's categories, keep their own). natural_joints brings every joint turned past its human range back to the range's edge (the IK's joint ranges, no margin), the bones below following, as one undo step: the selected body bones, or with none selected (or another slot chosen) the whole body but the wrists and fingers; locked bones keep their pose; it replies with how many joints it pulled back and the one most past its range, or Nothing past its range. mirror_mode sets a bone's mirror mode (bone, default the primary; mirror none, copy or mirror, default the next in turn): while on, an edit to the bone (or an IK solve's chain, taking the primary's mode) also changes its twin, copy as the same turn in its own axes and the same model move, mirror reflected across the body's middle. hand_shape sets a hand's fingers (side left, right or both; shape relaxed, flat, fist, point, grip, cupped or spread; curl and spread -1 to 1) as one undo step, locked fingers kept. pivot (enabled) makes a turn of several bones turn them together about the primary bone, without IK. ball turns a ring (axis 0 X, 1 Y, 2 Z of the ball's frame) by degrees in steps as one drag; wheel turns it by notches (fine: Shift). field types a value into position, rotation (degrees) or scale as the value fields do. reset drops edits (bones = selected, face, body, all) or puts the selected bones at the reference pose (reference). undo and redo. slot picks the skeleton to pose (slot: Body, MainHand, OffHand, Prop, Ornament; one the actor has out): the list, the overlay's dots and every bone action then work on it, the selection empties, and a weapon's root shows. actor_transform moves the whole actor (op read, set with actor_position, actor_rotation in degrees and actor_scale in the world, each kept when not given, one undo step; reset back to the original, one undo step); undo and redo take it back in order with the bone edits. attach reports the attachment updates the writer runs after each frame's writes (weapons, prop and ornament placed on their edited bones): runs, skips, errors. dot_offset sets a bone's dot offset (bone, offset [x, y, z] in the bone's axes; clear removes it; use_offsets switches them all) and lists them. hotkeys lists the bindings and their conflicts; hotkey_set binds one (hotkey: the action, key: a VirtualKey name such as Z or ESCAPE, none or default; ctrl, shift, alt); press runs a hotkey's action through the same dispatcher the keys use. Settings hold: every call of these tools that may change something (all but the reads: instantpose_state, instantpose_skeleton, instantpose_edit report, instantpose_pose read, this tool's state, hotkeys and attach, instantpose_file parse, state and presets, instantpose_library roots, list, tags and autosave_list, instantpose_actors list, world, presets, target_name and target_sync without a value, instantpose_gaze get, instantpose_props list and catalog, instantpose_camera get, probe and preset_list, instantpose_world get, instantpose_lights get and probe, instantpose_lightsetup list and get, instantpose_ipc list, instantpose_expression get) first holds the user's settings, so nothing is saved to InstantPose.json while held, whatever the test changes (the Settings window says so; settingsHeld in every reply). release_settings ends the hold: the settings as they were when it began back in memory, nothing saved, and the importer's and the library's unsaved changes dropped; instantpose_file reset_options and instantpose_library reset release it too. hold_settings takes the hold and changes nothing: start a test that changes poses through scripts with it. While the settings are held, the timed pose autosaves go to the test folder (AutoSaves-Test) and prune nothing. End every test run with release_settings. A begin refused on a locked primary bone says so. Begin-type actions wait for the writer to copy the primary bone's partial (mirror_pose, hand_shape and natural_joints the body's). Every action replies with its message and a summary (selection, primary, gesture, last gesture, undo and redo counts, edit count); detail full, or the state action, replies with the whole state, which sections (its top-level names) cuts down: the selection, the overlay, the gizmo (matrix, centre on screen at the last overlay draw and now), the IK row (box, whether IK applies and drags, tip, bend, holds, whether GPose's motion freeze holds the actor and Face Camera turns its head) with the last IK solve (solver, end bone, chain bones, held anchors, aim, aimMiss: how far the solve left the end from the aim, anchorMiss, finalMiss: the writer's final pose against the aim once it has run, turnShortDegrees for turns; for an IK drag whose bone has a mirror mode, twinEnd, twinAim and twinMiss: the twin's own solve; for a whole-arm reach, obstacle: what kept the arm out of the body, capsules or surface (the bodies' mesh following the solve's bones, once read), and armSurface: why, e.g. capsules: reading the bodies), the gesture, the primary bone's transform as the game shows it with its stored offset, whether it is locked and whether the category filter shows it (inFilter), the map (view, page, race, face picture, pictures and dots at the last draw), the categories (list, enabled, NSFW switch, Only moved bones and the moved count), the reopen button (setting, wanted: in GPose with the window closed and the setting on, drawnFrame, spot from the game window's top left), the presets, the actor's locked bones and mirror modes, the pivot toggle and the Select menu's groups. A refused action replies with error.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["state", "open", "close", "actor", "click", "select", "siblings", "descendants", "clear_selection", "overlay", "freeze_motion", "gizmo", "drag_begin", "drag_step", "drag_end", "ik", "ik_drag", "reach", "place_on_body", "ball", "wheel", "field", "reset", "map", "map_spot", "categories", "preset_save", "preset_apply", "preset_delete", "lock", "unlock", "mirror_pose", "mirror_mode", "hand_shape", "natural_joints", "pivot", "undo", "redo", "slot", "actor_transform", "attach", "dot_offset", "hotkeys", "hotkey_set", "press", "reopen_button", "hold_settings", "release_settings"], "description": "Default state." },
              "detail": { "type": "string", "enum": ["summary", "full"], "description": "The reply: summary (default) or the whole state." },
              "sections": { "type": "array", "items": { "type": "string" }, "description": "state or detail full: only these parts of the state (selection, primary, overlay, gizmo, ik, gesture, map, categories, presets, locks, mirrorModes, pivot, groups...)." },
              "mirror": { "type": "string", "enum": ["none", "copy", "mirror"], "description": "mirror_mode: the mode. Default the next in turn." },
              "shape": { "type": "string", "enum": ["relaxed", "flat", "fist", "point", "grip", "cupped", "spread"], "description": "hand_shape." },
              "side": { "type": "string", "enum": ["left", "right", "both"], "description": "hand_shape: the hand. Default both." },
              "curl": { "type": "number", "description": "hand_shape: -1 to 1. Default 0." },
              "spread": { "type": "number", "description": "hand_shape: -1 to 1 (below -0.3 applies as -0.3). Default 0." },
              "index": { "type": "integer", "description": "actor: the object index. reach: the target actor's. place_on_body: the actor place is on." },
              "gap": { "type": "number", "description": "reach: metres short of the target bone (0 to 0.3)." },
              "pick": { "type": "string", "enum": ["begin", "place", "cancel"], "description": "place_on_body: begin the pick, place (default) or cancel it." },
              "screen": { "type": "array", "items": { "type": "number" }, "description": "place_on_body: the screen point [x, y] in pixels, as the mouse." },
              "origin": { "type": "array", "items": { "type": "number" }, "description": "place_on_body: a world ray's origin [x, y, z]." },
              "direction": { "type": "array", "items": { "type": "number" }, "description": "place_on_body: a world ray's direction [x, y, z]." },
              "point": { "type": "array", "items": { "type": "number" }, "description": "place_on_body: a world point; the spot nearest it within 10 cm." },
              "place": { "type": "string", "description": "place_on_body: a measured place on the actor index, 'Left shoulder' say." },
              "stay": { "type": "boolean", "description": "place_on_body: keep the pick for another spot (Shift+click)." },
              "bone": { "type": "string", "description": "click, siblings, descendants, map_spot, lock, unlock, mirror_mode, dot_offset: the bone's name. reach: the target bone." },
              "bones": { "type": "array", "items": { "type": "string" }, "description": "select: bone names." },
              "primary": { "type": "string", "description": "select: the primary bone. Default the first." },
              "ctrl": { "type": "boolean", "description": "click, map_spot, hotkey_set: Ctrl held." },
              "shift": { "type": "boolean", "description": "click, map_spot, hotkey_set: Shift held." },
              "view": { "type": "boolean", "description": "map: show the map (true) or the bone list (false)." },
              "page": { "type": "string", "enum": ["body", "face", "hair"], "description": "map: the map's page (hair: the hair's chains)." },
              "click": { "type": "boolean", "description": "map_spot: click the dot the hit test takes." },
              "category": { "type": "string", "description": "categories: a category or group id (hair, face, ivcsPenis, bodyCategory...)." },
              "only": { "type": "string", "description": "categories: show only this category or group." },
              "all": { "type": "boolean", "description": "categories: every category on or off. freeze_motion: every GPose actor (any frozen: all run; else all freeze)." },
              "reset": { "type": "boolean", "description": "categories: back to Brio's overlay default." },
              "nsfw": { "type": "boolean", "description": "categories: the NSFW switch." },
              "only_moved": { "type": "boolean", "description": "categories: the Only moved bones box." },
              "name": { "type": "string", "description": "preset_save, preset_apply, preset_delete: the preset's name." },
              "add": { "type": "boolean", "description": "select, siblings, descendants: add to the selection." },
              "mode": { "type": "string", "enum": ["off", "selected", "all"], "description": "overlay." },
              "areas": { "type": "array", "items": { "type": "string", "enum": ["body", "face", "hair"] }, "description": "overlay: the areas whose bones get a dot; empty for none." },
              "operation": { "type": "string", "enum": ["translate", "rotate"], "description": "gizmo: the on-screen handles and the operation for drag_begin." },
              "axes": { "type": "string", "enum": ["bone", "character"], "description": "gizmo: the bone gizmo's axes." },
              "ball_axes": { "type": "string", "enum": ["bone", "character"], "description": "gizmo: the rotation ball's axes." },
              "axis_flip": { "type": "boolean", "description": "gizmo." },
              "hold_snap": { "type": "boolean", "description": "gizmo: Ctrl snaps a drag to steps." },
              "ray_snap": { "type": "boolean", "description": "gizmo: Shift during a move drops it onto the world under the mouse." },
              "matrix": { "type": "array", "items": { "type": "number" }, "description": "drag_step: the gizmo's new model-space matrix, 16 numbers row by row." },
              "turn": { "type": "array", "items": { "type": "number" }, "description": "drag_step, ik_drag: degrees [x, y, z]." },
              "turn_space": { "type": "string", "enum": ["bone", "model"], "description": "drag_step, ik_drag: whose axes turn uses. Default bone." },
              "move": { "type": "array", "items": { "type": "number" }, "description": "drag_step, ik_drag: model-space move [x, y, z]." },
              "enabled": { "type": "boolean", "description": "ik: the IK box. categories: the category's state. pivot: the toggle. reopen_button: the setting." },
              "bend": { "type": "number", "description": "ik: the Bend slider, degrees (-180 to 180)." },
              "keep_out": { "type": "boolean", "description": "ik: the Keep out of bodies box, saved (a dragged foot, a hip drag's held feet or a plain hand drag swings the knee or elbow out of bodies; ik.guard says surface or why not, ik.swings the degrees)." },
              "whole_arm": { "type": "boolean", "description": "ik: the Whole arm box (a hand's drag lets the clavicle and back help; solver 'whole arm: <stage>')." },
              "hold_head": { "type": "boolean", "description": "ik: the Hold head box beside Whole arm." },
              "hand_contact": { "type": "boolean", "description": "ik: the Hand contact box (a hand's drag settles its palm on a body near it; the result is ik.contact)." },
              "fit": { "type": "string", "enum": ["Loose", "Natural", "Snug", "Pressed"], "description": "ik: the Fit beside Hand contact (gap 2, 1.2, 0.5, -0.3 cm)." },
              "holds": { "type": "object", "additionalProperties": { "type": "boolean" }, "description": "ik: Hold boxes to tick or untick, by bone name (j_asi_d_l, j_te_r...)." },
              "scale": { "type": "array", "items": { "type": "number" }, "description": "drag_step: scale factor [x, y, z]." },
              "axis": { "type": "integer", "description": "ball, wheel: 0 X, 1 Y, 2 Z." },
              "degrees": { "type": "number", "description": "ball: the whole turn." },
              "steps": { "type": "integer", "description": "ball, ik_drag: drag steps. Default 1." },
              "notches": { "type": "number", "description": "wheel: wheel notches." },
              "fine": { "type": "boolean", "description": "wheel: Shift held." },
              "field": { "type": "string", "enum": ["position", "rotation", "scale"], "description": "field." },
              "value": { "type": "array", "items": { "type": "number" }, "description": "field: the three values typed." },
              "which": { "type": "string", "enum": ["bones", "face", "body", "all", "reference"], "description": "reset." },
              "slot": { "type": "string", "enum": ["Body", "MainHand", "OffHand", "Prop", "Ornament"], "description": "slot." },
              "op": { "type": "string", "enum": ["read", "set", "reset"], "description": "actor_transform. Default read." },
              "actor_position": { "type": "array", "items": { "type": "number" }, "description": "actor_transform set: world position [x, y, z]." },
              "actor_rotation": { "type": "array", "items": { "type": "number" }, "description": "actor_transform set: degrees [x, y, z] in the world." },
              "actor_scale": { "type": "array", "items": { "type": "number" }, "description": "actor_transform set: scale [x, y, z]." },
              "offset": { "type": "array", "items": { "type": "number" }, "description": "dot_offset: the nudge [x, y, z] in the bone's own axes." },
              "clear": { "type": "boolean", "description": "dot_offset: remove the bone's offset." },
              "use_offsets": { "type": "boolean", "description": "dot_offset: whether offsets apply at all." },
              "hotkey": { "type": "string", "enum": ["Undo", "Redo", "RedoAlternate", "GizmoTranslate", "GizmoRotate", "GizmoScale", "GizmoUniversal", "ToggleGizmoMode", "ToggleAxes", "ToggleOverlay", "ToggleIk", "CycleMirrorMode", "ClearSelection", "SelectParent", "CameraNext", "CameraPrevious", "FreeForward", "FreeBack", "FreeLeft", "FreeRight", "FreeUp", "FreeUpAlternate", "FreeDown", "FreeFaster", "FreeSlower", "CameraUndo", "CameraRedo", "SceneUndo", "SceneRedo", "RedrawActors"], "description": "hotkey_set, press: the action. CameraUndo and CameraRedo are the current camera's own undo and redo, SceneUndo and SceneRedo those of the lights, props, folders, world and effects, all unbound by default. The Free* actions are the free camera's held keys (any key, Shift, Ctrl or Alt for the Free* ones; press refuses them)." },
              "key": { "type": "string", "description": "hotkey_set: a VirtualKey name (Z, ESCAPE, F1...), none, or default." },
              "alt": { "type": "boolean", "description": "hotkey_set: Alt held. drag_begin, ik_drag: Alt held through the drag (switches Hand contact for it)." } } } },
          { "name": "instantpose_file",
            "guarded": { "action": ["reset_options"] },
            "description": "Pose files and other pose sources through the posing window's pose file panel (opened by every import, restart and export). parse reads a .pose, .cmp or .livepose (path) and reports what it holds: kind, tool, bone count and a sample, Brio's weapon and prop slots, the actor transform (difference and absolute), the metadata, a .livepose's adjusted bones and what reading left out. Sources, each through the same options and preview: import (a file), clipboard_import (text, never the real clipboard), builtin (Brio's A-pose or T-pose, rotations only on the body), character (another tracked actor's current pose), reapply (the actor's last applied import with its options). stash keeps the actor's edits in memory, unstash gives them back as one undo step. presets lists the importer presets (in state too); preset_apply, preset_save, preset_rename and preset_delete change them, never saved, dropped by reset_options. clipboard_export returns the actor's pose as Brio's clipboard text. import reads it and opens the live preview on the actor (every body partial as one group gesture), options first; preview false applies it at once (one undo step). options changes the import's options (each kept when not given), which the open preview takes at once; the tool's options are never saved, and reset_options goes back to the user's saved ones and releases the settings hold (instantpose_ui release_settings). state reports the panel: file, previewing or pending, the options, positions, otherProportions, faceGuarded, missing bones, the notes, the group, the weapon and prop slots the file poses (fileSlots), those the actor has out (liveSlots), those the import takes (slotsTaken) and the open group's (groupSlots), the actor transform the import applies (modelDifference) and why it couldn't (modelProblem), what the preview leaves out that the options ask for (leftOut: a slot not copied, the actor transform on a reapply), the actor's override (actorModel: original and value), undo and redo counts and the actor's edit count. With weapons, prop or ornament on, each slot the file poses that the actor has out is imported in the same preview and undo step; with actor_transform on, the file's ModelDifference moves the actor from where it stood, in the same undo step, and cancel puts it back. apply ends the preview as one undo step (refused while its last send missed a partial), cancel puts the actor back, restart previews the file again. The open preview is the pose applied: export, clipboard_export, the autosave and scene saves take it as it shows; a new source (reapply included) on the same actor and skeleton replaces it once it opens, beginning from the pose before it (one that can't be read leaves it open, with error); another actor or skeleton picked, the panel closing, stash, unstash, another tool beginning, or a body partial rebuilt or no longer copied keeps it as one undo step, even when its last send missed a partial; GPose ending, the actor going, an undo, a redo (when there is one to redo) and cancel put the actor back. The face bones it writes hold no expression weight while it is open. export saves the actor's final pose in Brio's shape to path, with its weapons, prop and ornament and its actor transform, and reports the saved file as parse does (writtenSlots: the slots written). A refused action replies with error.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["parse", "import", "clipboard_import", "builtin", "character", "reapply", "options", "reset_options", "state", "apply", "cancel", "restart", "stash", "unstash", "presets", "preset_apply", "preset_save", "preset_rename", "preset_delete", "export", "clipboard_export"], "description": "Default state." },
              "path": { "type": "string", "description": "parse, import, export: the file's full path (.pose, .cmp or .livepose for parse and import)." },
              "text": { "type": "string", "description": "clipboard_import: the clipboard's text (Brio's clipboard format or a .pose's JSON)." },
              "pose": { "type": "string", "enum": ["a", "t"], "description": "builtin: Brio's A-pose or T-pose." },
              "object_index": { "type": "integer", "description": "character: the tracked actor whose pose is the source." },
              "name": { "type": "string", "description": "preset_apply, preset_save, preset_rename, preset_delete: the preset." },
              "new_name": { "type": "string", "description": "preset_rename: the new name." },
              "metadata": { "type": "object", "description": "export: author, version, description, tags (array or comma separated), image (a PNG or JPEG's full path)." },
              "preview": { "type": "boolean", "description": "import, clipboard_import, builtin, character, reapply: leave the preview open (default true) or apply at once." },
              "options": { "type": "object", "description": "import, clipboard_import, builtin, character, options (reapply runs with the last import's own, but for actor_transform: the actor isn't moved again): rotation, position (true, false or null for automatic), scale, fit_to_body, mode (all, body, face), selected_bones, descendants, anchors, exclude_ears, face_guard, left_out (category ids), apply_on_select, weapons (main and off hand), prop, ornament, actor_transform." } } } },
          { "name": "instantpose_library",
            "guarded": { "action": ["reset"] },
            "description": "The pose library and the autosave. roots: the library's folders (the autosave folder first, read-only) and the favourites. add_root, remove_root: change the folders, in memory only. list: a folder's folders and poses (no folder: the library's own list), or with text what a search finds in and below it (names, and tags already read), or with favourites only the favourite poses; each with its favourite state and its tags once read. tags: reads a pose's tags through the library's cache and waits for them. favourite: makes a pose a favourite or not (toggles without on), in memory only. pick: picks a pose as a click in the library does (the posing window opens on the pose file panel) and waits for its preview, which is the pose applied while it stays open (another pick on the same actor replaces it; kept as one undo step when the user moves on); preview false ends it now, as Apply does. autosave_now: saves the edited actors' poses now as an autosave (changed ones, or every edited one with force) and waits for the write; it goes to the test folder beside the real AutoSaves (testRoot), prunes nothing and doesn't mark the actors saved; each pose is named for its actor's rename, else Actor N (201 is Actor 1), never a game name, and the whole scene goes beside them as scene.ipscene unless a scene loads (lastScene). autosave_list: the autosave folders, newest first, with their poses and whether each holds scene.ipscene (the test folder's with test). thumbnails (Make thumbnails, by op): count lists the poses with no thumbnail in and below path (none: every library folder; the autosaves never; with include_shared also those that only show their folder's image) and their count; start (path required: a folder added with add_root, never a saved library folder) counts the same and starts a run on them on the posed actor under fixed import options (every bone, rotations, no actor transform), the pose file panel's other sources, exports and scene saves refused meanwhile (wait: seconds for hair after each pose lands, default 0.5, at most 2), each pose a preview never kept (no undo step, apply on open ignored), shot from the main viewport before the plugin windows draw only while the game UI is hidden (else it waits, waiting says so), cropped square around the body bones and saved as <pose>.png beside it at most 512 px, never over an image there; refused (refused) out of GPose, with no actor, an edit open or a GPose Together lobby joined; status (default) reports running, done, total, made, current, waiting, message, refusal and skipped (name, why); stop stops the run and cancels its preview, files written stay. reset: back to the saved folders and favourites, the settings hold released (instantpose_ui release_settings) the test folder deleted, and the thumbnails this tool's runs saved deleted (a run of its still going stopped first; thumbnailsDeleted). Nothing this tool changes is saved to the user's configuration.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["roots", "add_root", "remove_root", "list", "tags", "favourite", "pick", "autosave_now", "autosave_list", "thumbnails", "reset"], "description": "Default roots." },
              "path": { "type": "string", "description": "add_root, remove_root: the folder. list, thumbnails count: the folder (none for the library's list, or every library folder). thumbnails start: an add_root folder, required. tags, favourite, pick: the pose file's full path." },
              "op": { "type": "string", "enum": ["count", "start", "status", "stop"], "description": "thumbnails: what to do. Default status." },
              "include_shared": { "type": "boolean", "description": "thumbnails count and start: also the poses that only show their folder's image. Default false." },
              "wait": { "type": "number", "description": "thumbnails start: seconds to wait for hair after each pose lands, 0 to 2. Default 0.5." },
              "text": { "type": "string", "description": "list: the search text." },
              "favourites": { "type": "boolean", "description": "list: only the favourite poses, in and below the folder." },
              "on": { "type": "boolean", "description": "favourite: the state wanted. Default the other way round." },
              "preview": { "type": "boolean", "description": "pick: leave the preview open (default true) or apply at once." },
              "options": { "type": "object", "description": "pick: the import options, as instantpose_file's." },
              "force": { "type": "boolean", "description": "autosave_now: every edited actor, changed or not. Default false." },
              "test": { "type": "boolean", "description": "autosave_list: list the test folder rather than the real one." } } } },
          { "name": "instantpose_actors",
            "description": "GPose actors: the actor list Instant Pose shows in its main window and the actors it spawns. list (read-only): whether in GPose, the HeightScaleUpdate guard hook (spawning is refused without it), whether Penumbra, Glamourer and Customize+ are available (penumbra, glamourer, customizePlus: loaded with an IPC version Instant Pose reads), the names whose Penumbra assignment a spawn of ours made and hasn't undone (ownedAssignments; kept in SpawnAssignments.json, and a name left behind is the next spawn's, which takes the assignment over unless the user changed it and clears it at its delete), the actor posed (posing), the GPose target when it is a tracked actor (gposeTarget), the target sync's two settings and hidePlayerNames (targetSync), the rows picked for the bulk clone and delete (picked), the tracked actors in the list's order (you, our spawns, then the others) with index, the game's name, the name shown (shownName, renamed), kind, whose (Yours, Ours or NotOurs), ours, stage, visible (null without a draw object), posing, picked, modelOverride (an actor transform of Instant Pose's holds it), refused (each row action the actor doesn't allow now and why) and Penumbra collection, and our spawns (index, client slot, address, name, source index, stage Waiting, Drawing or Ready, settled, tracked, the collection given, glamourer and customizePlus: the source's Glamourer state and Customize+ profile are on it now, notes (what didn't go as asked on it, a queued .chara file or NPC look that was dropped or refused included), world: the actor from the world it copies or null). world (read-only) lists the actors from the world a spawn can copy now (search: name or kind holds this), nearest first (Ktisis's overworld list): objects outside the GPose range (not 0, which is you, nor 200 to 439) that are characters of kind Pc, BattleNpc or EventNpc (minions and mounts are refused: the + menu's Minion and Mount entries spawn one from the NPC library), enabled and drawing (render flags all clear) with a visible draw object, our own spawns left out; each with index, address, name, kind, distance (metres from your GPose character 201, null when it can't be read) and copiesLook (the add_world default); with gposing and count; empty outside GPose. add_world (index, optional address) copies that actor into GPose through the same native spawn as a clone (CreateBattleCharacter, CopyFromCharacter from it, then onto itself, our free Pose N name, placed at its drawn spot with its turn, AddCharacterToGPose); the object table is read again at the call and once more by the spawn, refused when the index holds another object than address or no longer qualifies; refused outside GPose, without the guard hook, and for one of our own spawns. It gets the source's Penumbra collection as a clone does, and with copy_look (default: true for a player, false for an NPC, since whether Glamourer and Customize+ see an NPC's copy as Pose N or as the NPC is open check 3) its Glamourer state and Customize+ profile, read from the source's index. The source is never written. It waits to settle as spawn does and replies the same way; its spawn node has world {index, address, name, kind, distance, copiesLook} as it was at the spawn (source is then the world index). Its delete and every other delete path are a clone's. spawn clones a tracked actor (source, default your GPose copy, usually 201): a client battle character copied from it, named Pose One, Pose Two... (never the player's or a tracked actor's name), placed with its defaults and no draw offset, added to GPose, given the source's Penumbra collection (when Penumbra is loaded and doesn't tie it to another object), drawn two frames later; once drawn, with copy_look (default true), given the source's Glamourer state (applied unlocked under Instant Pose's key, so Glamourer's Actors tab can still edit it) and then its Customize+ profile as a temporary profile, both read at the spawn (Customize+ through the object Penumbra takes the source's identity from, so the player's own for 201; a source of ours gives the profile copied onto it); its Simple Heels draw offset cleared once it is drawn again after that (a body-changing state makes Glamourer redraw it); it waits up to 5 seconds for that (settled) unless wait is false. Before it is drawn, the Glamourer state and the Customize+ temporary profile left on its name by an earlier spawn are cleared, copy_look or not. A spawn is never picked or made the GPose target. Without Penumbra it spawns with the game's default look and says so; without Glamourer or Customize+ (or with an IPC version Instant Pose doesn't read) it spawns without that part and a note says so. delete deletes one of our spawns (refused for any other actor: Brio's, Ktisis's, the player's), undoing in reverse what the spawn changed: the temporary profile removed, Glamourer's state of its name dropped, the Penumbra assignment put back; an actor gone by itself is only forgotten, with no call; delete_all deletes every spawn of ours and nothing else. Our spawns are also deleted when GPose ends and when the plugin unloads. select makes the actor at index the one posed, as a click on its row (the GPose target follows when pick_sets_target is on). rename sets the name the list (and the actor picker) shows for the actor at index; name empty or missing goes back to the game's; the game object's name never changes, and the name is forgotten when the actor stops being tracked. hide and show flip the actor's draw object's visible flag, its weapons by each weapon slot's hide bit (DrawObjectData.IsHidden; never HideWeapons, which Glamourer hooks, nor the DrawData weapon-hidden flag, which stays the actor's own setting that its look reads and writes; set again every tick while hidden, put back to the actor's own slots on show, or to a weapons setting its look took meanwhile) and its ornament's draw object's visible flag (only one hidden here comes back); a redraw shows it again, its weapon slots back to its own. move_to_you puts the actor at index (not the player's own copy) where the player's copy is drawn, facing its way: its game object, its defaults and its draw object, with no draw offset; an actor transform of Instant Pose's on it moves there too, as one undo step. move_to_camera moves the actor at index under the GPose camera (its X and Z, the actor's own height, turn and scale kept) through its actor transform, one undo step as an actor_transform set. redraw loads the body of the actor at index again (DisableDraw, IsReadyToDraw, EnableDraw; no look written; refused while hidden, spawning or redrawing) and returns at once; as over any redraw, the actor keeps its drawn place, its draw offset and what it plays at the time it had. target_sync reads the two settings and hidePlayerNames, or sets them with pick_sets_target (picking an actor to pose sets the GPose target, default off), target_picks (a new GPose target becomes the actor posed, default on) and hide_player_names (the game's GPose target window shows a player character as Actor N, N counted from 201 as Actor 1, default off); a set takes the settings hold, a read doesn't. The sync follows a target only when it is a tracked actor. target_name (read-only) reports the GPose target window's name hook (Ktisis's signature; the game copies the target's name into a 64-byte UTF-8 buffer only when the target changes, and Instant Pose writes its text after the game's function, only while the game's cache holds the target, and clears that cache once when it stops so the game copies the real name again): hook (state, reason, offset, totalCalls, callsLastFrame, lastCallOnFrameworkThread, offThreadCalls, secondsSinceLastCall, errors), shown (the text the last call decided: the Actors list's name of a tracked target, else Actor N for a player character with hidePlayerNames on, else null for the game's), buffer (the buffer's text read in the detour after the last call on the framework thread), overriding (the buffer holds our text), cacheResets, layoutMisses (calls whose cache didn't hold the target after the game's function, so nothing was written), hidePlayerNames, gposeTarget (index, name, kind and listName of the target when tracked) and settingsHeld. Partner presets (Instant Edit's: a named actor with a Penumbra collection, a Glamourer design and a Customize+ profile, each optional; kept in PartnerPresets.json in the plugin's config folder): presets (read-only) lists them (unsaved: a test's changes are shown, not the file's) with each one's links (id and the name it had when picked) and its live spawn, and with lists true the collections, designs and profiles the plugins offer. preset_save makes a preset (no id) or changes one (id; fields not given are kept): name (a player's name, two capitalised words, 21 characters at most; never your own, another preset's or Pose One to Pose Ninetynine), collection, design and profile, each a name or id looked up in the plugin's list, null for none, or an object {id, name} taken as given (a link the plugin doesn't have, to test a missing one). preset_delete deletes one (id or name), its live spawn first. Both change only an unsaved copy of the presets, never the file; release_settings (and instantpose_file reset_options, instantpose_library reset) drops it. preset_spawn (id or name; copy_position and wait as spawn) spawns a copy of 201 named after the preset, refused for a preset spawned already, a name a spawn of ours or a tracked actor has, and when Penumbra would treat the actor as the player (it is deleted again with no other call); it gets the preset's collection (when Penumbra is loaded; none makes no assignment), and once drawn its design (Glamourer ApplyDesign, unlocked under Instant Pose's key) and its profile as a temporary one (read by id with GetByUniqueId); a link that no longer exists, or a plugin not loaded, is a note on the spawn and the rest still applies. Its delete, and every other delete path, undoes it as a clone's: temporary profile, Glamourer state of its name, collection assignment, then the actor. A refused action replies with error.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["list", "spawn", "world", "add_world", "delete", "delete_all", "select", "rename", "hide", "show", "move_to_you", "move_to_camera", "redraw", "target_sync", "target_name", "presets", "preset_save", "preset_delete", "preset_spawn"], "description": "Default list." },
              "id": { "type": ["string", "integer"], "description": "preset_save (to change one), preset_delete, preset_spawn: the preset's id." },
              "lists": { "type": "boolean", "description": "presets: add the plugins' collections, designs and profiles. Default false." },
              "search": { "type": "string", "description": "world: only actors whose name or kind (Player, Battle NPC, NPC) holds this." },
              "collection": { "type": ["string", "object", "null"], "description": "preset_save: the Penumbra collection, by name or id; null for none; or {id, name} as given." },
              "design": { "type": ["string", "object", "null"], "description": "preset_save: the Glamourer design, by name or id; null for none; or {id, name} as given." },
              "profile": { "type": ["string", "object", "null"], "description": "preset_save: the Customize+ profile, by name or id; null for none; or {id, name} as given." },
              "source": { "type": "integer", "description": "spawn: the tracked actor to clone. Default your GPose copy (usually 201)." },
              "copy_position": { "type": "boolean", "description": "spawn, preset_spawn: true places it at the source's drawn spot (Brio's CopyPosition), which carries any heels or seat offset of the source; false (default) at the source's game object spot, without them (Instant Edit's)." },
              "copy_look": { "type": "boolean", "description": "spawn: give the spawn the source's Glamourer state and Customize+ profile. Default true. add_world: the same; default true for a player (Pc), false for an NPC." },
              "wait": { "type": "boolean", "description": "spawn, preset_spawn, add_world: wait for the spawn to settle. Default true." },
              "index": { "type": "integer", "description": "delete, select, rename, hide, show, move_to_you, move_to_camera, redraw: the actor's object index. add_world: the object index of the actor from the world, as world lists it." },
              "address": { "type": ["string", "integer"], "description": "add_world: the address world gave for the actor (hex string such as 0x1A2B, or a number); refused when the index holds another object now. Default: whatever the index holds at the call." },
              "name": { "type": "string", "description": "rename: the name the list shows; empty or missing for the game's. preset_save: the preset's name. preset_delete, preset_spawn: the preset, when no id is given." },
              "pick_sets_target": { "type": "boolean", "description": "target_sync: picking an actor to pose makes it the GPose target." },
              "target_picks": { "type": "boolean", "description": "target_sync: a new GPose target becomes the actor posed." },
              "hide_player_names": { "type": "boolean", "description": "target_sync: the GPose target window shows a player character as Actor N." } } } },
          { "name": "instantpose_gaze",
            "description": "The look-at (gaze) editor on GPose actors, through the same calls as the Gaze section of the main window's actor details. No game look-at and no hook: each frame, in GPose, the pose writer turns an aimed actor's bones toward the spot before its base pose is copied and its edits are written, the edits adding on top; nothing is stored, so the turn holds whether motion is frozen or not and stops the frame the gaze goes. Body: the back (j_sebo_c) about its own up only, by 0.309 of the sideways angle to the spot eased into 54.6 degrees (the game's look-at group). Head: the neck (j_kubi) and head (j_kao) turn the head's forward toward the spot, shared as Instant Edit's look-at does, the spot first eased into 75 degrees sideways, 40 up and 50 down from where the head sits on the back at rest. Eyes: j_f_eye_l and j_f_eye_r each turn toward the spot, eased into 30 degrees from the head's forward. Edits on bones above the lowest turned bone are played first, so the aim holds under them. get (read-only, default): whether in GPose; overlay (writerFrame: the writer's frames, actorsLastFrame and actorsTotal: actors the gaze turned, skips: aimed actors skipped as changed or untracked); published: how many actors aim this frame; gazes: every actor's gaze (index, name, parts, mode none, camera, position or actor, position, target index, active, aim: the spot published this frame or null, applied: the overlay's last frame for it, with frame, ranLastFrame, wroteLastFrame (a bone turned in the writer's last frame), turns in degrees (body: the back's signed yaw, head: how far the head's facing turned, eyes: the larger eye turn; null for a part not turned) and problem, overlap: edited body bones the gaze also turns); with index, actor: tracked, refused (why its gaze can't be set: not in GPose, not tracked, its skeleton lacks j_sebo_c, j_kubi or j_kao or their reference pose), eyesRefused (the same with the eyes), its gaze. set (index) changes the actor's gaze, each field kept when not given: parts (a name or an array: body, head, eyes, all, none), mode, position ([x, y, z] in the world, for mode position), target (the object index of another tracked actor, for mode actor: aimed between its eyes, else at its head bone, else 1.5 above its feet, worked out each tick; the game's target is never changed). Any tracked actor whose skeleton has the bones takes a gaze; eyes need j_f_eye_l and j_f_eye_r under a j_kao. A gaze with no part or mode none is kept but aims nothing. clear clears the actor's gaze (index), or every gaze without index; the bones go back to the game's pose and the edits from the next frame. set and clear wait two frames and reply as get with a message. A gaze goes when its actor stops being tracked, a gaze at an actor goes with that actor, and all go when GPose ends and on unload. Gaze isn't a setting: nothing is saved. A refused action replies with error.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "set", "clear"], "description": "Default get." },
              "index": { "type": "integer", "description": "The actor's object index. get: add that actor's state. set: needed. clear: one actor, or every gaze without it." },
              "parts": { "type": ["string", "array"], "items": { "type": "string" }, "description": "set: body, head, eyes, all or none, or an array of them." },
              "mode": { "type": "string", "enum": ["none", "camera", "position", "actor"], "description": "set: what the parts look at." },
              "position": { "type": "array", "items": { "type": "number" }, "description": "set: the spot [x, y, z] in the world (mode position)." },
              "target": { "type": "integer", "description": "set: the object index of the actor to look at (mode actor)." } } } },
          { "name": "instantpose_hints",
            "description": "The pose hints of the posed actor (the one instantpose_ui actor picks), as the Posing window's Hints button and list show them. Each call waits for the writer to copy the body partial and works the hints out again first. A hint is one axis of a bone in the joint range table (the IK's and Natural joints' ranges; helpers and a custom skeleton's own bones never) past its range by more than 0.5 degrees: twist (about the bone's X), side (swing Y) or bend (swing Z), backwards true for an elbow or knee bent past straight; or head_tilt, the neck (j_kubi) and head (j_kao) bend summed past 59 degrees forward or 65 back. Only bones carrying an edit offset are flagged (head_tilt: either bone); a pose the game's animation alone makes never is. Severity warn, or bad when more than max(15, 0.3 x the axis's range width) past (head_tilt: 0.3 x its limit). Also inside: a hand (bone j_te_l or j_te_r) whose palm centre or a fingertip lies more than 1.5 cm under the outer layer of a body (its own without that arm, or another tracked actor near: owner names it), bad past 4 cm, centimetres in place of degrees, only when a bone of that arm or its fingers carries an edit; it reads the bodies off the frame, so it runs only after a change (never on the 15-frame recheck, mid-drag, under a preview or during Animation playback) and lands a few frames later: insidePending is true until then, and the list keeps the last one's meanwhile. Read from the body partial's base pose with the edits played over it (the pose a gesture builds on, without the gaze). In the window the hints are worked out again after every edit, undo, redo, reset, import and actor switch, never mid-drag, and every 15 frames otherwise (the base pose may move); this tool always reads them fresh, past a preview's wait. get (read-only, default): count, worst, insidePending, hints worst first [{bone, side, axis, degrees, centimetres (inside), owner (inside, null for the own body), severity, backwards, fixRefusal (why fix can't run, null when it can), text: the list's wording}], ignored (bone:axis keys), rings (the overlay's ring setting), lastGesture, undo and redo. fix (bone and axis, default the worst): that hint's bone brought inside its range on every axis (Natural joints' clamp on that bone only, the bones below following; head_tilt shrinks the neck and head bend together to 40), one undo step; locked bones keep their pose; inside selects the hand and places its palm on the nearest outer spot within 10 cm through Place on body's solve (needs IK on), one undo step. fix_all: every shown hint at once but inside ones, one undo step. ignore (bone and axis, default the worst): hidden on this actor until GPose ends or the actor goes. rings (enabled, default toggles): the Settings switch for the rings on hinted bones' dots, under the settings hold. Every action replies as get with message. A refused action replies with error.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "fix", "fix_all", "ignore", "rings"], "description": "Default get." },
              "bone": { "type": "string", "description": "fix, ignore: the hint's bone, such as j_ude_b_l (j_kubi for head_tilt). Default the worst hint's." },
              "axis": { "type": "string", "enum": ["twist", "side", "bend", "head_tilt", "inside"], "description": "fix, ignore: the hint's axis. Default the bone's worst." },
              "enabled": { "type": "boolean", "description": "rings: on or off." } } } },
          { "name": "instantpose_ground",
            "description": "Feet to ground and Sit on surface on the posed actor (the one instantpose_ui actor picks), as the Posing window's Ground menu runs them: one undo step, nothing follows the ground afterwards. The floor is the game's collision: of the surfaces under and over each heel and ball (2 m over the sole to 3 m under it) with at least 25 cm of room above them, the one nearest the sole's height, so feet under a bench stay there; a foot over nothing takes the other's height. feet: the hips move up or down so both legs reach, each foot turns onto the slope (at most 35 degrees) with its toes flat; one tipped more than 30 degrees (a kneel) keeps its angle; one more than 25 cm over the other stays lifted unless both_feet. a foot resting on its instep (sole up) lies on its ankle and toe joints. sit: the hips first go onto the first surface under them (looked for from 0.5 m over the thighs' underside), and the nearest surface is then counted from where that takes the soles; feet too near the hips for the knees to fold slide forward along the ground, one that can't reach the ground hangs as posed. Locked bones keep their pose. Every action replies with message, actor, bothFeet, heels (the shoes' height from the draw offset, metres), and the last run's hips (moved up, metres), changed and feet [{bone, state: placed, lifted, locked or hanging, before, after: the sole over the floor in metres, below 0 inside it}], lastGesture, undo, redo. To check a result, run feet again a few frames later: before is then about 0. A refused action replies with error.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "feet", "sit"], "description": "Default get (read-only)." },
              "both_feet": { "type": "boolean", "description": "Sets the Both feet box first; it stays set until the plugin unloads." } } } },
          { "name": "instantpose_surface",
            "description": "The body surface for hand contact (read-only). models lists the models an actor's body draws (slot, file, mod or game, game path, attribute and shape masks, hair, hidden by other gear, race). build skins them from the draw-time pose (racial deformer for other races' gear) into one surface for the actor and any others, trimmed to a sphere, and reports each body (reader: library for a person, read once per outfit, or plugin for a monster or a person the library can't copy; vertices, triangles, a person's meshes, skinned, used, and triangles dropped for a bone the skeleton lacks or an edge over 0.5 m), each model the plugin read itself (drawn vertices and triangles, placeholder, kept from the cache, scaling), the surface's counts, cell and outer layer, and each stage's milliseconds (framework copy, load, read, decode, deformer, skin, grid, outer, total). closest finds the last surface's closest spot to a bone or point (with the query's microseconds over repeats); ray casts from the camera through a screen point. Each hit reports point, normal, patch normal, distance, bone, actor, triangle, outer layer and hair. forget drops the bodies and decoded models (for a cold build).",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["models", "build", "closest", "ray", "forget"], "description": "Default models." },
              "index": { "type": "integer", "description": "models, build: the actor (build: the one whose bones are excluded); closest: the bone's actor. Default: your GPose copy." },
              "others": { "type": "array", "items": { "type": "integer" }, "description": "build: more actors to put in the surface." },
              "bone": { "type": "string", "description": "build: the sphere's centre bone (default j_sebo_c); closest: the bone to search from." },
              "point": { "type": "array", "items": { "type": "number" }, "description": "build, closest: a world point [x, y, z] instead of a bone." },
              "radius": { "type": "number", "description": "build: the sphere's radius in metres; 0 builds everything. Default 1.2." },
              "exclude": { "type": "array", "items": { "type": "string" }, "description": "build: bones of the main actor whose triangles stay out." },
              "exclude_below": { "type": "array", "items": { "type": "string" }, "description": "build: bones of the main actor left out with every bone below them, such as j_ude_a_r for a dragged arm." },
              "outer": { "type": "boolean", "description": "build: work out every triangle's outer layer in the build (default true); closest: outer layer only (default true)." },
              "cold": { "type": "boolean", "description": "build: forget the decoded models first." },
              "repeat": { "type": "integer", "description": "build: builds in a row (1-20, default 1), each total listed; closest: queries for the timing (default 200)." },
              "max": { "type": "number", "description": "closest: the search distance in metres (default 0.1); ray: the ray's length (default 50)." },
              "screen": { "type": "array", "items": { "type": "number" }, "description": "ray: the screen point [x, y] in pixels. Default the viewport's centre." } } } },
          { "name": "instantpose_status",
            "description": "Status effects on GPose actors, through the same calls as the Status effects section of the main window's actor details: Brio's Character.GetStatusManager(), StatusManager.AddStatus(id) and StatusManager.RemoveStatus(slot); the 60 slots are read from ClientStructs' Status array. Player characters and battle NPCs only (Brio's rule), in GPose only, with an id from the Status sheet; without the game's AddStatus or RemoveStatus every change is refused (problem). get (read-only, default): whether in GPose, problem, sheet (loaded, rows, problem), added: every actor with statuses Instant Pose added (index, name, statuses: id, name, slot, shown: the game has shown it, false while an add waits up to 30 ticks, waited); with index, actor: tracked, refused (why its statuses can't be changed), statuses: the slots as the game holds them (slot, id, name, param, remaining, source, ours); with lists true, lists: the Status sheet's picker rows (those with a status category; vfx_only, default true, keeps those with a visual effect, Brio's filter) whose name or id holds search, up to limit (default 50): id, name, icon, vfx. add (index, id) adds a status: refused when the actor has it already (it never becomes ours), and counted as ours only once the game shows it. remove (index, id, optional slot) removes a status the actor has, ours or the game's, as Brio's remove button; one of the game's isn't put back. clear takes off the statuses Instant Pose added to the actor at index, or to every actor without index; nothing else. add, remove and clear wait two frames and reply as get with a message. The statuses we added also come off when GPose ends and on unload; one the game took off stops being ours, and an actor that stops being tracked is forgotten with no game call. Only you see them, but in a GPose Together lobby the statuses added to an actor you own (your character, your spawns) reach every member, and theirs land here on their stand-ins and spawns as ours; one added to another member's actor stays local. Statuses aren't a setting: nothing is saved. A refused action replies with error.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "add", "remove", "clear"], "description": "Default get." },
              "index": { "type": "integer", "description": "The actor's object index. get: add that actor's statuses. add, remove: needed. clear: one actor, or every actor without it." },
              "id": { "type": "integer", "description": "add, remove: the status's row in the Status sheet." },
              "slot": { "type": "integer", "description": "remove: the slot (0 to 59) holding it, when the actor has it more than once." },
              "lists": { "type": "boolean", "description": "get: add the Status sheet's picker rows. Default false." },
              "search": { "type": "string", "description": "get with lists: only rows whose name or id holds this." },
              "vfx_only": { "type": "boolean", "description": "get with lists: only rows with a visual effect. Default true." },
              "limit": { "type": "integer", "description": "get with lists: rows to return, 1 to 500. Default 50." } } } },
          { "name": "instantpose_props",
            "description": "Props: weapon and tool models placed freely in the GPose scene, through the same calls as the prop editor (Brio's prop objects: Weapon.Create, World.AddChild and OnAddedToWorld; moved by writing the weapon object's position, rotation and scale with NotifyTransformChanged and UpdateTransforms(false); restained by building it again on the next frame (CleanupRender, Initialize, placed and added again); hidden by its transparency, 1 hides and 0 shows; destroyed by CleanupRender then Dtor(1)). There is no game object and no object table for a prop: Instant Pose touches an address only while it made it, the world's child list holds it (walked once a frame) and its virtual table is unchanged; one gone by itself is forgotten with no call. GPose only; at most 50 props. All are destroyed when GPose ends and on unload (not while the game shuts down, whose scene goes with them). Moving a prop isn't a pose edit: no undo step. list (read-only, default): gposing, count, max, props: each with id, label, model [set, secondary, variant], stains [{id, name}, {id, name}], hidden, reloading (a restain waits for the next frame), position, rotationDegrees and scale as Instant Pose set them, and game: address, made, inWorld, alive, and read back from the weapon object visible, transparency, model, stains, position, rotation (quaternion), rotationDegrees and scale (null when not alive). catalog (read-only): the catalog, read on first use (loaded, problem, total, items: from the Item sheet's main and off hand items, each item's ModelMain and its ModelSub when it has one; propList: Anamnesis's prop list as Brio ships it, the weapon ids only), the rows whose name holds search or whose ids start with it (\"9001\", \"9001, 269\"), found and up to limit (default 50, 1 to 500) entries: row (its place in the whole catalog, for add), name, model, source item or propList, itemId, description, favourite; favourites and recents (the props placed last, newest first), each {model, name}; with stains true, the Stain sheet's named rows {id, name, color}. add places a model at your GPose character's drawn spot (object 201) with no turn and scale 1: model [set, secondary, variant] (or \"set, secondary, variant\") or row (a catalog row), stains [first, second] (Stain sheet rows, 0 for none; default none), label (default the catalog's name, else the ids); it goes first in the recents. duplicate (id) places a new prop with the same model, stains, label and transform, shown (it sits on its source until moved). set (id) changes a prop, in this order: move (you: where your GPose character is drawn; camera: under the GPose camera at the prop's own height; turn and scale kept), position [x, y, z], rotation [x, y, z] in degrees and scale [x, y, z] (each kept when not given), hidden, stains [first, second] (built again on the next frame, its transform and hidden state put back). delete (id) destroys one, delete_all every prop. add, duplicate, set, delete and delete_all wait two frames and reply as list with a message (and prop: the prop changed). A refused action replies with error. attach (P9.5): puts the light or prop on an actor's bone where it is now, so it follows the bone (offset and turn taken now; a prop keeps its own scale, the bone's and actor's scale not applied); index and bone name the actor and body bone, default the posed actor and its active bone; again moves it to the new bone. detach: takes it off, where it is. Each reports link: actor {index, address}, bone, offset, turn, turnDegrees, waiting (the bone can't be read now, so it holds), lastWritten {position, rotation, rotationDegrees} and writes (the links' writes so far), or null. Deleting it, its actor going (a note) or GPose ending drops the link.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["list", "catalog", "add", "duplicate", "set", "delete", "delete_all", "attach", "detach"], "description": "Default list." },
              "id": { "type": "integer", "description": "duplicate, set, delete, attach, detach: the prop's id, as list gives it." },
              "search": { "type": "string", "description": "catalog: a name, or ids the model starts with." },
              "limit": { "type": "integer", "description": "catalog: entries to return, 1 to 500. Default 50." },
              "stains": { "type": ["array", "boolean"], "items": { "type": "integer" }, "description": "add, set: [first, second], each a Stain sheet row or 0 for none. catalog: true adds the Stain sheet's rows." },
              "model": { "type": ["array", "string"], "items": { "type": "integer" }, "description": "add: [set, secondary, variant]." },
              "row": { "type": "integer", "description": "add: a catalog row, as catalog gives it." },
              "label": { "type": "string", "description": "add: the name the list shows. Default the catalog's name." },
              "move": { "type": "string", "enum": ["you", "camera"], "description": "set: move to your GPose character or under the camera first." },
              "position": { "type": "array", "items": { "type": "number" }, "description": "set: [x, y, z] in the world." },
              "rotation": { "type": "array", "items": { "type": "number" }, "description": "set: degrees [x, y, z] in the world." },
              "scale": { "type": "array", "items": { "type": "number" }, "description": "set: [x, y, z]." },
              "hidden": { "type": "boolean", "description": "set: hide (true) or show (false)." },
              "index": { "type": "integer", "description": "attach: the actor's object index. Default the posed actor." },
              "bone": { "type": "string", "description": "attach: a bone of the actor's body by its name (j_te_r). Default the pose editor's active bone." } } } },
          { "name": "instantpose_camera",
            "description": "The GPose camera: read it (get), set or reset the current camera's properties (set, reset) and run the camera list (camera) through the same calls the camera editor uses. set, reset and camera reply with get's report two frames later, with message; a refusal (outside GPose, before the baseline, another camera active, a non-finite value, a locked camera for set and reset) is an error. The camera list (Brio's model): the default camera (id 0, kind Default) is the game's own, with nothing set; it can't be deleted, renamed, locked or cloned. set on it first makes a camera from the view, as camera op create, makes it current and sets the property there (a set refused there takes that camera back again); a later set lands on that same camera. reset on the default camera does nothing and succeeds. Each camera of kind Game holds its setup (offset, fixed, delimit_distance, delimit_pitch, collision, portrait, orbit) and its view (angle, pan, distance, zoom, roll without portrait's quarter turn). A switch (select, cycle, create, clone, delete of the current one) saves the camera left from the game camera unless it is locked, then writes the next one in one go: every touched field back to the baseline's first, then its lifted limits, its view held inside the limits it now has, collision and orbit, and one plan for the hooks, so nothing of the camera before is left; switching to the default camera puts every touched field back and every setting off (as reset with no property does on a camera that isn't free) and lands a free camera. camera takes op: create (a camera from the view now: angle, pan, distance, zoom, roll and portrait, nothing else set; made current), clone (id, default the current; a copy of its saved values, the current one's as shown unless locked; made current), select (id), delete (id, default the current; the current one hands over to the default first), rename (id, name: trimmed, 32 characters at most; empty gives Camera N back), lock (id; locked true or false, default the other way: a locked camera refuses set and reset and keeps its saved values when left; locking the current one saves the view shown; a locked game camera, while current, holds its angle, pan and distance against the game's mouse, WASD and arrow keys, control.plan.hold showing the view held and the updates it undid), cycle (direction next, the default, or previous, round the list's ends, the default camera included). Ids are never used again in a session. Cameras are kept until GPose ends. set takes property and value, in the game's units: angle [dirH, dirV] radians (dirH wrapped, dirV held inside dirVMin..dirVMax); pan [x, y] radians (wrapped); distance (held inside minDistance..maxDistance); zoom, the FoV offset in radians added to fov (held so fov + zoom stays 1 to 165 degrees, control.zoomRange); roll radians (the user's roll; portrait's quarter turn goes on top); portrait true or false (adds or takes off a quarter turn of the camera's roll); offset [x, y, z] metres in the camera's own axes (x the screen's right, y its up, z forward toward the target, from dirH - pi and dirV), turned by the angles the game has after each update and added to the camera's position and look-at then (the update hook, Brio's offset), so the camera still orbits its target (on a fixed camera it moves the fixed position along those axes instead and stays 0); fixed [x, y, z] (the camera stays there and turns in place, a fixed camera keeping no offset: one set already is added to the position, turned by the angles now, and goes to 0; Ktisis's fixed position), \"current\" (fixed where it is shown now, as the editor's lock) or null (follows the game's again); delimit_distance true (limits 0..500, Brio's) or false (the baseline's limits back, the distance brought inside them); delimit_pitch true (dirVMin..dirVMax -1.5..1.5, Ktisis's, held before each game update by the update hook) or false (the baseline's limits back, dirV brought inside); collision true (the game's) or false (the collision hook holds the camera at the distance the game wants plus 0.001, Ktisis's); orbit, a tracked actor's object index (the orbit hook at the active camera's Camera vtable slot 18, GetCameraTargetObject, hands the game that actor in place of its own target, Ktisis's design, only for the baseline's camera while active, on the framework thread, and only while the tracker still has the actor at its index and address, checked on every call) or null (the game's target); an actor that goes takes the orbit off every camera that had it, with list.note. Every field written is touched first in the baseline, so it goes back when GPose ends and on unload. reset puts one property back (property) or everything (no property): a field back to the baseline's value, a setting off. The update hook is on only while an offset, a fixed position or delimit_pitch is set, a free camera flies or a locked game camera is current, the collision hook only while collision is off, the orbit hook only while an orbit is set; all go off when GPose ends and on unload, before the restore. get: gposing; camera: the active camera (CameraManager.GetActiveCamera()) with activeIndex and previousIndex (CameraManager.ActiveCameraIndex, PreviousCameraIndex), address, values (distance, interpDistance, minDistance, maxDistance, fov, dirH, dirV, dirVMin, dirVMax from ClientStructs; zoom +0x13C, pan +0x160 [two floats], roll +0x170 and collide +0x218 [two floats] at Brio's and Ktisis's offsets, unmeasured; a value that isn't finite comes as text), minFoV, maxFoV, zoomMode, renderFoV and renderFoV2 (the render camera's FoV and FoV_2), virtualTable and update (its CameraBase table and that table's vf 3, Update), as offsets from the game module, scene (position and lookAt: SceneCamera.Object.Position and LookAtVector, after the update hook's move); null without a camera. control: problem (why nothing can be set now, or null), offset, fixed, delimitDistance, delimitPitch, collision, portrait, orbit (index, address, tracked, name; null for none), roll (the user's, portrait's quarter turn taken off), zoomRange, changed (the properties a reset would undo) and plan (what the detours follow: camera, needsUpdate, needsCollision, pitch, needsOrbit, orbit; updateOn, collisionOn and orbitOn: whether each hook is on now). list: current (the current camera's id), editRefusal (why set and reset are refused now: a locked camera; null when they are taken), note (the last orbit target that went), cameras (id, name, kind Default, Game or Free, current, locked, setup and view as saved, the current one's as shown unless locked; null for the default). orbit: activeVf18 (the active camera's GetCameraTargetObject as an offset), hooked (where the orbit hook was made, the first one seen in GPose) and activeIsHooked, on, redirected (calls answered with the orbit target), offThread (calls off the framework thread, left to the game) and target (the orbit actor's address while tracked). cameras: the camera manager's five slots that hold a camera (index, address, active, virtualTable, update). baseline: the camera as Instant Pose took it on the first tick in GPose with a camera (address, activeIsBaseline, values), null outside GPose; touched: the fields a camera property changed since (a reset puts them back and marks them untouched), the only ones put back, once, when GPose ends and on unload, and only while the active camera is the baseline's. update: the candidates for the camera's update function against the active camera's vf 3 (activeVf3; hooked: the vf 3 the update hook was made at, the first one seen in GPose, with activeIsHooked; brio and ktisis: where Brio's prologue signature and Ktisis's camera control call reach, with activeIsBrio and activeIsKtisis; activeCalls and otherCalls: the update hook's calls for the active camera and other cameras, counted only while it is on). hooks: the update, scene view (Ktisis's signature; on only while a cutscene plays), collision (Ktisis's signature) and orbit target hooks, each with state (Pending before it is made, Off once made, Installed while on, Unavailable when its signature reaches no function or several), reason, offset, matches (the signature's match count), totalCalls, callsLastFrame and errors. scans: every camera signature of Brio and Ktisis, scanned only (the first get runs them, a pass over the game's code each, then keeps them): name, source (file and line), signature, matches (raw match count), targets (the distinct functions the matches reach, a call followed to its target, as offsets), offset (the one function, null for none or several), expected (the offset the offline disassembly of 2026-12-03 found) and asExpected, problem. Free cameras (kind Free, P5.4; Brio's model with Instant Edit's input): camera op create_free makes one from the view (at the view matrix's eye, looking along the scene look-at, with the view's zoom, roll and portrait; the speed and the keys switch from Settings) and makes it current, so it flies: the update hook (refused while it is unavailable, not made, or made at another vf 3 than the active camera's) writes its position, look-at and up (roll by the up vector) into the scene camera after each game update, and before each puts the game's own scene view back, holds distance and interpDistance at least 3 above minDistance (the wheel never reaches first person) and sets dirVMin..dirVMax so the game's turn reaches the free camera's pitch limit (89 degrees) together with it; the game turns its own camera (mouse, gamepad) and the free camera follows the frame's dirH and dirV change. While one flies, set and reset take only zoom, roll, portrait and the free properties; the others are refused; create is refused (create_free is not). A switch away saves its pose, speed, move2d and moves (unless locked; a locked free camera neither moves nor turns) and puts the game's scene view back; Escape with the game window in front leaves it for the last camera that wasn't free. set free properties: speed (metres a second, 0.1 to 50), move2d (true: forward keeps level), moves (whether the keys move it), position [x, y, z], look [yaw, pitch] radians (yaw 0 looks along +Z; pitch held inside 89 degrees). fly runs the keys' step with a set input for a set time on real frames (direction: forward, back, left, right, up, down, or [forward, right, up] each -1..1 on the screen's axes, turned with portrait; seconds, default 1, at most 10; speed, default the camera's; fast, slow: the faster and slower keys' factors 4 and 0.25) and replies with before, after, moved (metres), expected (how far the same step from the pose before goes in the seconds done: speed x factor x seconds x the move's length up to 1; 0 on a locked camera or with moves off), seconds and frames. turn moves the game camera's dirH and dirV by yaw and pitch radians before its next update, as its mouse turn does, and replies two frames later with the pose before and after and the quarter turns the turn went through (1 portrait, 2 roll past 90 degrees with the flip setting). probe (frames, default 10, at most 300; reads only) compares, each frame, the view the free camera wrote (position, look-at, up) with the view matrix the game rendered: eyeError (metres between the written position and the view matrix's eye), forwardError and upError (radians between the written direction and up and the matrix's -(M13, M23, M33) and (M12, M22, M32)), requestedRoll and renderedRoll (radians, against the pose's unrolled up; open check 7), and replies with the maxima, the last frame and the frames that had a write. get's free (null unless one flies): pose (position, yaw, pitch), speed, move2d, moves, roll, portrait, locked, flip, quarters, held (the distance the zoom is held at), writes, written (the last view written), keysRunning (a fly under way), keysProblem (why the last Escape couldn't leave), flightProblem; control.plan.flight; list entries of kind Free carry free (pose, speed, move2d, moves). Camera undo (P5.5, row 110; apart from the pose's undo and its Ctrl+Z): each camera has its own history, at most undoLimit steps (the Settings window's camera undo size, 50 by default, 0 keeps none); every set and reset is one step (in the camera editor a drag is one step, ended once no widget is held), holding the camera's values before the change, read from the live camera, and after it; a step that changed nothing isn't kept, and a new step clears redo. undo and redo set only the fields the current camera's last step changed, through the same setters as set (limits and portrait first), so the game's own turns and a free camera's flight since stay; refused on a locked camera and with nothing to undo or redo (an error); they reply as get two frames later. A camera switch, create, clone, delete, rename, lock, a preset load and a free camera's flight are not steps; delete drops the camera's steps, an orbit target that goes is taken out of every step, and GPose end drops them all. get's list adds undo and redo (the current camera's counts) and undoLimit. Camera presets (P5.5, row 109; kept in CameraPresets.json in the plugin's config folder, written atomically, a file that didn't read whole backed up to .bak, .1.bak... first): a preset is a camera record (JSON: Version 2, the offset in the camera's own axes; Version 1, whose offset is the world's, still read, its offset turned into the camera's axes by its view angles or, on a fixed camera, added to the fixed position; Kind Game or Free, Name, Anchor Target, You or None, Setup {Offset, Fixed, DelimitDistance, DelimitPitch, Collision, Portrait, Orbit {You, Name} or null}, View {Angle, Pan, Distance, Zoom, Roll}, Free {Position, Yaw, Pitch, Speed, Move2D, Moves} or null), Fixed and the free Position relative to the anchor (the GPose target when tracked, else your GPose character 201, where each is drawn; positions only, the angles stay the world's); the orbit target by actor: You (201) or the name the Actors list shows. preset_list (read-only) lists them (unsaved: a test's changes are shown, not the file's; problem: the file's; anchor: kind, index, name and position a load or save would use now) with each record. preset_save (name) saves the current camera as shown (a locked one's saved values; the default camera's view as a Game camera with nothing set), replacing a preset of that name. preset_load (name) makes a new camera from it, named after it, current (a switch; a Free one flies), placed by the anchor now; an orbit target not found is left off with note; refused when the record has an anchor and there is none; replies as get two frames later with note and anchor. preset_rename (name, new_name) and preset_delete (name). preset_save, preset_rename and preset_delete change only an unsaved copy of the presets, never the file; instantpose_ui release_settings drops it. Cutscene camera (P5.6, rows 111 and 112; Brio's XAT .xcp playback): xcp takes op load (path: reads an .xcp, magic XCP1, a u32 keyframe count N, then N records of 32 bytes: position x y z, rotation quaternion x y z w, FoV radians, 30 keyframes a second; all N read, a file whose length isn't 8 + 32 N, with a non-finite value or a zero rotation refused with its reason; a playback under way stops first; the folder isn't remembered), play (from the start on the base actor now, read once: the picked base, else the GPose target when tracked, else your GPose character 201, where its draw object is and how it is turned; or on from a pause), pause (holds the time; the view stays), stop (the scene view hook off, so the game's view shows from the next frame, and the camera's zoom back as playback found it), seek (time in seconds, held inside 0..duration; stopped, it starts paused there), sample (time: the keyframes at that time with no playback: frame index and blend, the raw file-space position, rotation and fov, the base, the placed position and rotation, the view matrix as 16 numbers row by row, and the zoom playback would write). Any xcp op also takes loop, scale (a number or [x, y, z]), offset ([x, y, z] metres in the base actor's axes, added after the scale), fov (true: the camera's zoom set so fov + zoom is the keyframe's FoV, held inside 1..165 degrees; false: the camera keeps its own) and base (an object index, or null for the GPose target), applied first. While a cutscene plays or is paused, every tick samples the keyframes (position lerp, rotation slerp the short way, FoV lerp), places them (scale, offset, then the base's turn and position; the keyframe's rotation is the camera's own turn, the view its inverse: open check 11) and hands the view to the scene view hook, which writes it into the baseline camera's own scene camera after the game's calculation (only while it is the active one) and loads it into its render camera with the matrix load (Ktisis's signature; called, not hooked); without loop the end shows the last keyframe for a frame, then stops; with loop it wraps. A free camera must be left first; set, reset, camera, undo, redo and the presets are refused while it plays; GPose end and unload stop it (the baseline's restore puts the zoom back). get's cutscene: file, path, keyframes, duration, state (Stopped, Playing, Paused), time, frame, blend, settings, base, note (why the last playback ended), problem (the last refusal), problem of the hooks (cutsceneProblem), hiding (the windows hidden), sceneViewOn, matrixLoad (offset or problem), writes (the scene view hook's writes this playback), published (the last view matrix handed over) and rendered (the view matrix the game shows now, M44 set to 1). Flying a game camera: camera op fly flies the current camera as a free camera flies (from the view now, with the Settings speed and keys switch; on the default camera it first makes a camera from the view) while it stays kind Game and keeps its values from before (the list entry shows them, with flownFrom); fly, turn and the free set properties work on it; undo, redo and lock are refused. camera op return (or Escape) loads its values from before with the flight's zoom, roll and portrait and settles it at the flown pose over a few updates by feedback (control.placement: target, frames, yawError, pitchError, moved, offset, blocked, done, gaveUp), lifting delimit_pitch when the pitch needs it; then the offset holds the move and the whole flight is one undo step. The return reply waits for it to settle and adds settled (the placement's last numbers). Switching away while it flies or settles keeps the flown pose (placeAt) and settles there when selected again; list.flying says whether the current camera is a flying game camera.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "set", "reset", "camera", "fly", "turn", "probe", "undo", "redo", "preset_list", "preset_save", "preset_load", "preset_rename", "preset_delete", "xcp", "track", "ortho", "guides_get", "guides_set", "lens"], "description": "Default get. guides_get (read-only) and guides_set (guides) read and change the composition guides, a saved preference (changes held by the settings hold, released by instantpose_ui release_settings): show, thirds, golden (lines at 0.382 and 0.618), spiral, spiralOrientation (0 to 3: bit 0 mirrors left for right, bit 1 top for bottom), centre, diagonals, aspect (None, 1:1, 4:5, 3:2, 16:9, 21:9, 9:16: the largest centred frame of that ratio, the rest dimmed), colour, lineOpacity, maskOpacity, the toggle key (ToggleGuides, read on the framework tick in GPose, not by press), wanted (the overlay draws them: in GPose with show on, the posing window open or not), drawnFrame against frameNow, view, frame, maskBands, lines and spiralPoints. lens (focal in mm, keep_framing) sets the current camera's FoV offset so fov + zoom is a full-frame lens's vertical angle 2 atan(12 / focal), held inside 1 to 165 degrees (lens.note says so), through the same setter as set zoom; keep_framing multiplies the distance by tan(old / 2) / tan(new / 2), held inside minDistance..maxDistance (said in note), refused on a free camera and with a fixed position; the whole lens is refused in ortho; one undo step; the reply adds lens (requested, keepFraming, note, fovDegrees, focal, distance). track: the tracked bones (mode, index, bones); the reply's control.tracking and control.plan.tracking (the point, whether the last update wrote, the writes). ortho (P9.9, row 104): the orthographic view on or off (on) and its height in metres (height, held inside 0.2..30; on without a height starts from 2 x distance x tan((fov + zoom) / 2), the height the perspective view shows, so the framing doesn't jump; on already, no height keeps its own); written at once, touched in the baseline first, and held by the update hook after the game's update (control.plan.ortho, control.plan.orthoWrites); off puts the render camera's IsOrtho and OrthoHeight back as the baseline holds them, only when Instant Pose wrote them; refused on a free camera; one undo step; camera.values.isOrtho and orthoHeight are the render camera's now; a switch, the default camera, GPose end and unload put them back." },
              "property": { "type": "string", "enum": ["angle", "pan", "distance", "zoom", "roll", "portrait", "offset", "fixed", "delimit_distance", "delimit_pitch", "collision", "orbit", "tracking", "ortho", "speed", "move2d", "moves", "position", "look"], "description": "set: needed (tracking only by action track) (speed, move2d, moves, position and look only on a free camera). reset: the one property; none resets everything (on a free camera, its zoom, roll and portrait)." },
              "value": { "description": "set: a number, [two numbers], [three numbers], true or false as the property takes; fixed also \"current\" or null; orbit an object index or null; ortho true, false or a height in metres." },
              "op": { "type": "string", "enum": ["create", "create_free", "clone", "select", "delete", "rename", "lock", "cycle", "fly", "return", "load", "play", "pause", "stop", "seek", "sample"], "description": "camera: the list action (create to cycle). xcp: load, play, pause, stop, seek or sample." },
              "path": { "type": "string", "description": "xcp load: the .xcp file." },
              "time": { "type": "number", "description": "xcp seek and sample: seconds into the file." },
              "loop": { "type": "boolean", "description": "xcp: loop." },
              "scale": { "description": "xcp: a number or [x, y, z] multiplying the file's positions." },
              "offset": { "type": "array", "items": { "type": "number" }, "description": "xcp: [x, y, z] metres added after the scale." },
              "fov": { "type": "boolean", "description": "xcp: the FoV from the file (true) or the camera's own." },
              "base": { "description": "xcp: the base actor's object index, or null for the GPose target." },
              "id": { "type": "integer", "description": "camera clone, select, delete, rename, lock: the camera's id, as list gives it. Default the current one (select needs it)." },
              "name": { "type": "string", "description": "camera rename: the new name; empty or missing gives Camera N back. preset_save, preset_load, preset_rename, preset_delete: the preset (case ignored; preset_save replaces one of that name)." },
              "new_name": { "type": "string", "description": "preset_rename: the preset's new name (32 characters at most, not another preset's)." },
              "locked": { "type": "boolean", "description": "camera lock: lock (true) or unlock (false). Default the other way round." },
              "direction": { "description": "camera cycle: next (the default) or previous. fly: forward, back, left, right, up, down, or [forward, right, up] each -1..1." },
              "seconds": { "type": "number", "description": "fly: how long, default 1, at most 10." },
              "speed": { "type": "number", "description": "fly: metres a second, default the free camera's." },
              "fast": { "type": "boolean", "description": "fly: the faster key held." },
              "slow": { "type": "boolean", "description": "fly: the slower key held." },
              "yaw": { "type": "number", "description": "turn: radians added to the game camera's dirH." },
              "pitch": { "type": "number", "description": "turn: radians added to the game camera's dirV." },
              "frames": { "type": "integer", "description": "probe: frames to compare, default 10, at most 300." },
              "mode": { "type": "string", "enum": ["none", "aim", "follow", "clear"], "description": "track: aim the camera at the bones, follow them, keep them untracked (none), or clear them." },
              "index": { "type": "integer", "description": "track: the actor's object index. Default the posed actor." },
              "bones": { "type": "array", "items": { "type": "string" }, "description": "track: body bone names (at most 64). Default the pose editor's selected bones, else the bones tracked now." },
              "guides": { "type": "object", "description": "guides_set: any of show, thirds, golden, spiral, centre, diagonals (true or false), spiral_orientation (0 to 3 or \"next\"), aspect (None, 1:1, 4:5, 3:2, 16:9, 21:9, 9:16), colour ([r, g, b] 0 to 1), line_opacity, mask_opacity (0 to 1)." },
              "focal": { "type": "number", "description": "lens: the focal length in mm (full frame)." },
              "keep_framing": { "type": "boolean", "description": "lens: move the camera so the subject keeps its size. Default false." },
              "on": { "type": "boolean", "description": "ortho: the orthographic view on (true) or off (false). Default true when height is given." },
              "height": { "type": "number", "description": "ortho: the full height the picture shows, in metres (0.2..30)." } } } },
          { "name": "instantpose_framing",
            "description": "One-click framing: moves the current camera to a shot through the camera panel's own call, one undo step (instantpose_camera undo). Subject: the posed actor, else your character; Group is the picked actors, or every shown one with fewer than two picked. Replies with instantpose_camera get's report once a game camera has settled and the lens has eased in, plus framing: note (a distance limit, a skeleton without the bones, aiming stopped), the shot planned (position, yaw, pitch, distance, zoom), the view shown against it (offBy in metres, shownYaw, shownPitch), the frame filled (the view, or the aspect mask's while the guides show) and the shot's bones in it by the game's own projection (bounds: left, top, right, bottom as parts of the frame; inside). Refused on a locked camera, during a cutscene and while the camera settles.",
            "inputSchema": { "type": "object", "properties": {
              "shot": { "type": "string", "enum": ["Face", "Bust", "Half", "Full", "Group"], "description": "Default Face." },
              "from": { "type": "string", "enum": ["Front", "FrontLeft", "FrontRight", "Left", "Right", "Back"], "description": "The side the camera stands on, left and right the actor's own. Default Front." },
              "height": { "type": "string", "enum": ["Eye", "Low", "High"], "description": "Default Eye." },
              "set_lens": { "type": "boolean", "description": "85 mm for Face and Bust, 50 for Half and Full, 35 for Group; false keeps the camera's lens. Default true." } } } },
          { "name": "instantpose_world",
            "description": "The world (P6.1 foundation, P6.2 time and weather, P6.3 environment sections, P6.4a water and housing, P6.4b festivals, the World editor): read it (get, read-only, the default), lock, set and release the time (time) and the weather (weather), switch, set and release the environment sections (section), freeze the water (water), change the house's brightness and SSAO (housing) and the festivals (festival) as the World editor does, put back everything (release_all), probe the world hooks (probe) and run the world's exit path (restore_check). get: gposing; territory (GameMain.CurrentTerritoryTypeId); envManager, envState (&EnvManager->EnvState, the state copy's one destination that counts) and envScene, as addresses; time (ClientTime at Framework+0x1770: eorzeaTime, milliseconds, override and overridden (EorzeaTimeOverride +0x30, IsEorzeaTimeOverridden +0x38; with the flag clear a non-zero override is added to the clock), unnamedOverride and unnamedFlag (ClientTime+0x20 and +0x28, the pair the time function reads the same way, p6-map open check 2), dayTimeSeconds (EnvManager.DayTimeSeconds), shown (the time the game shows: the clock, then the unnamed pair, then the override pair, each replacing the time when flagged and added when not, the map's offline reading, open check 2; as eorzeaTime, minuteOfDay, text, day 1-32, month 1-12, year)); weather (active: EnvManager.ActiveWeather, transitionTime, activeTransitionTime, currentTransitionTime, transitionProgress; managerWeatherId, weatherOverride, individualWeatherId: WeatherManager's fields; individualFlag: WeatherManager+0x68, unnamed; current: WeatherManager.GetCurrentWeather(); zone: EnvScene.WeatherIds (+0x30), zeros and repeats left out, in the scene's order; zoneWeathers: the same with the Weather sheet's name and icon, null when not in the sheet; shownEntry: the active weather's); locks (timeLocked, heldTime (the override the lock wrote, broken down as shown), weatherLocked, heldWeather (the update hook writes it into EnvManager.ActiveWeather before each update; the time needs no hook, the game's own override flag holds it)); sections: EnvManager.EnvState's sections at the offsets Brio and Ktisis agree on (skyId +0x8, lighting +0x20, stars +0x98, fog +0xC0, clouds +0x148, rainfall +0x170 (Brio's and Ktisis's rain), dust +0x1A4, wind +0x1D8), named fields by Ktisis's names, the unnamed ones under unknown; rain is ClientStructs' EnvState.Rain (+0x12C), in no section; a value that isn't finite comes as text; housing (null outside a house; IndoorTerritory's territory address, invertedBrightness, brightnessCurrent, brightnessTarget, brightnessTransitionSpeed, isBrightnessTransitioning, ssaoEnable, savedInvertedBrightness, savedSSAOEnable; the saved fields are never written); festivals (active and queued: GameMain's eight slots, {id, phase}; layoutStatus: the active layout's FestivalStatus); plan: what the world hooks' detours follow (sections overridden, weather held, time held, waterFrozen, probe) and whether each hook is on (copyOn, updateOn, waterOn); baseline: touched (the parts a world feature changed: Time, Weather, Sky, Lighting, Stars, Fog, Clouds, Rain, Dust, Wind, Water, Brightness, Ssao, Festivals; P6.2 touches Time and Weather, P6.3 the sections, P6.4a Water, Brightness and Ssao, P6.4b Festivals), time and weather as found at their first touch, sectionTerritory and the touched sections as they would go back, by their named fields (read at the touch, then the game's fresh copy every frame); copy: the state copy detour's framework-thread calls into envState (ours) and into any other destination (other, lastOther), the copies it wrote the plan's sections into (writes), calls of the copy and update detours off the framework thread (offThread, left to the game), the update detour's weather writes and the water updates skipped; all counted only while a hook is on. hooks: the state copy (Ktisis's call signature, reaching the function Brio's prologue does), environment update and water update (Ktisis's signatures) hooks, each made only when its signature reaches one function and left off until the plan needs it: state (Pending, Off once made, Installed while on, Unavailable with reason), offset, matches, totalCalls, callsLastFrame, maxCallsPerFrame, offThreadCalls, lastCallOnFrameworkThread, errors. scans: every world signature of Brio and Ktisis this step looks at, scanned only (the first get runs them, a pass over the game's code each, then keeps them): name, source (file and line), signature, matches, targets (the distinct functions reached, a call followed to its target, as offsets), offset (the one function, null for none or several), expected (the functions the offline disassembly of 2026-12-04 found; Brio's Eorzea time matches two), asExpected (targets are exactly expected), problem. The world goes back, always and with no setting, when GPose ends, on unload, on a zone change and on logout: the world hooks let go first, then each touched part as the table says: time (override and flag written back as found only while still in GPose: a release, restore_check, unload in GPose; after GPose has ended (its end, a zone change, logout) left to the game, which owns the pair in GPose (it sets the flag with its own value on entry and clears it at the end), so it comes back in dropped), weather (hook off, then on GPose end, unload and release the zone's weather (WeatherManager.GetCurrentWeather(), or the weather shown at the lock when that is 0) written into EnvManager.ActiveWeather, since the game keeps a held id until GPose is entered again (measured 2026-12-04); a zone change and logout only let it go; on the IndividualWeather route WeatherManager's pick written back as found instead), water (hook off, nothing written), sections (the kept values written back on GPose end and unload while the zone is the touch's; dropped on a zone change, logout or in another zone), house (the brightness target and SSAO found at their first change, not the saved values, written back on GPose end, unload and release while the game's interior and zone are still the change's: the brightness by a transition, the SSAO through the game's function; dropped on a zone change, logout or in another interior; no saved field and no GroupPoseModule is ever written), festivals (the set found at the first change, slot for slot, handed to the festival queue on GPose end, unload and release while the zone is the change's: sent through GameMain.SetActiveFestivals once the active layout's FestivalStatus is 0 or 5, also after GPose has ended; on unload through the game's own GameMain.QueueActiveFestivals when the layout is busy; dropped on a zone change, logout or in another zone, and whatever set still waits is dropped then too). Nothing touched, nothing written; both locks are off after any restore. time (GPose only; op): lock (stops the clock at the time shown: the baseline keeps the override pair as found, then EorzeaTimeOverride is written with IsEorzeaTimeOverridden set; the clock itself is never written; locked already, nothing changes), set (eorzeaTime: Eorzea seconds; or minute 0-1439 and/or day 1-32, each keeping the rest of the shown or held time (minute drops the seconds); locks if unlocked), release (the override and its flag written back exactly as found: in GPose normally the game's own GPose override with its flag set). The lock writes once per change, never each frame, so the World editor warns, and get shows, when the game changed the override since. weather (op): list (replies as get; the zone's weathers are weather.zoneWeathers), set (GPose only; id 1-255, a row of the Weather sheet in the zone's list (weather.zone; another id is refused, since one outside the list went to 0 and turned the screen black in game, 2026-12-04): held through the environment update hook; locks if unlocked), release (out of the plan, the hook off, then the zone's weather written back into ActiveWeather). section (GPose only for on; section: sky, lighting, stars, fog, clouds, rain, dust or wind, or all for on, off and release; op): on (Ktisis's switch: the section is touched in the baseline, its values as found become the plan's, unknown fields included, and the state copy detour writes the plan's values over the game's fresh copy every frame, keeping the game's fresh values for the restore; on already, its values stay; values may follow, set as by set), set (values: {field: number, or [r, g, b] / [r, g, b, a] for a colour} into a section that is on, the plan's values only, the game never read again; every value checked first, any finite number taken, past the World editor's slider range too (open check 5); texture ids whole numbers 0-999), off or release (out of the plan first, then the game's latest values for it written back, the other sections stay on; in another zone dropped with a warning). Fields by name: sky: skyId; clouds: cloudTexture, cloudSideTexture, cloudColor, color2, gradient, sideHeight; lighting: sunLightColor, moonLightColor, ambient, ambientSaturation, temperature; fog: color, distance, thickness, opacity, skyVisibility; rain: intensity, size, color, weight, scatter, raindrops; dust: intensity, size, glow, color, weight, spread, speed, spin, textureId (1 is snow); stars: stars, starIntensity, constellations, constellationIntensity, galaxyIntensity, moonColor, moonBrightness; wind: direction and angle (radians, as the game stores them; the World editor shows degrees), speed. The unnamed fields are never set. sectionEdits (every reply): on (the sections switched on) and, per section that is on or named by section (get takes section too): on, plan (its held values, null while off), found (the values release writes back, null while untouched), game (the state now; while on, the plan's after a frame), named fields only. water (GPose only; op): freeze (the plan's waterFrozen set, the water update hook on, which skips the game's water update, as Brio and Ktisis do; refused while the hook is unavailable), unfreeze (out of the plan, the hook off, nothing written). housing (GPose only, and only inside a housing interior, refused elsewhere with the reason; op): brightness (value 0-1: IndoorTerritory.BrightnessTarget with BrightnessTransitionSpeed = value - BrightnessCurrent and IsBrightnessTransitioning set, both plugins' setter; the speed's sign is p6-map open check 7), ssao (value true or false: the game's housing SSAO function, Ktisis's signature, called and never hooked; refused when the scan found none or several), release (the house's brightness and SSAO put back as found). Each is touched before its first write, so the value found is kept. water and housingEdits (every reply): water: frozen, planFrozen, hook (state), hookReason, hookOn, skips (water updates skipped); housingEdits: inside, problem (why the house can't be changed now), game (the housing fields now), touched (Brightness, Ssao), found (interior, territory, brightnessTarget and ssaoEnable as they go back, null while untouched), ssaoFunction (its offset) and ssaoProblem. festival (GPose only for set, add and remove; op): list (Brio's festival list, unsafe entries and None left out, under festivalList: id, name, phases [{id, name}] or null, area {territory, reason} or null; search filters by name or id start), set (ids: [id or {id, phase}], the festivals to have on, at most 8, each once; an empty array takes every festival off; a bare id keeps the phase it has on, else phase 1), add (id, phase: puts it on in the first empty slot, default phase 1, or gives it that phase when it is on), remove (id), release (the set found put back). A festival still on keeps its slot, one taken off leaves its slot empty, a new one takes the first empty slot; the game's own festivals, unsafe or unlisted ones included, stay as they are. Refused (as error, nothing changed): outside GPose; a festival put on or re-phased that Brio's list lacks or marks unsafe; any festival the change puts on, takes off or re-phases whose interactive area (Brio's polygons, Moonfire Faire in territory 137) holds the player's X and Z in this zone, or when the player's position can't be read there. The set goes to GameMain.SetActiveFestivals with slot n as the n-th argument (the offline disassembly of 2026-12-04; Brio's interleaved order is not used) once the layout is idle (FestivalStatus 0 or 5), at once if it is; a later change replaces a set still waiting and builds on it. festivalEdits (every reply): problem (why festivals can't be changed now), changed, waiting (a set waits for the layout), layoutStatus, slots (as they are or are about to be), active (GameMain's now), pending ({territory, slots} waiting, or null), found and foundTerritory (the set that goes back, null while unchanged), each set as its taken slots {slot, id, phase, name}. compact (default false, but true for section, water, housing and festival): the reply is only message, gposing, territory, timeLocked, heldTime, weatherLocked, heldWeather, touched, copyHook (the state copy hook's state), copyOn, copyWrites, sectionEdits, water, housingEdits and festivalEdits, without the scans, hooks, time, weather, sections, housing and festivals. release_all: everything a world feature changed put back as when GPose ends (restore_check without the reads). A refusal (not in GPose, id 0, not in the sheet or not in the zone's list, an unreadable clock, not inside a house, a brightness outside 0-1, a festival refused) comes back as error. probe (GPose only; frames, default 10, at most 300): turns the state copy, update and water hooks on with nothing changed (the detours only count) for that many frames, then off again whatever happens, and replies as get with probe: frames, framesOn (the framework ticks the hooks were really on), hooks (name, offset, calls, perFrame (calls over framesOn), maxPerFrame, offThreadCalls, lastCallOnFrameworkThread), copyOurs and copyOther (the state copy's calls into envState and elsewhere), copyLastOther (the last other destination) with copyLastOtherFromEnvManager (as an offset from the environment manager), offThread (p6-map open check 1). restore_check reads the fields a restore writes or a world feature will (timeOverride, timeOverridden, activeWeather, weatherOverride, individualWeatherId, individualFlag, sections, housing, festivals; the running clock left out), runs the exit path GPose end runs (the baseline is then empty until the next touch), reads them again in the same tick and replies as get with restoreCheck: written, letGo, dropped, before, after and changed (the fields that differ). Environment records (P6.7, the World editor's Copy and Paste environment): env_record (read-only) replies with holdsAnything and record, the environment as held now as JSON: {Version: 1, Time: {Minute 0-1439, Day 1-32} while the time is locked, else null; Weather: the held id while the weather is locked, else null; Sections: {section: {field: number, or [r, g, b] / [r, g, b, a], texture ids whole}} for each section switched on, every named field (the names above); WaterFrozen: true or false}; the house and the festivals are left out (they belong to a place). env_apply (GPose only; record: that JSON as an object or as text) reads it strictly (refused as error, nothing set: another version, a missing key, a minute or day out of range, weather 0, an unknown section, a section without every one of its fields or with a field it lacks, names exact, a value its field refuses) and sets only what it holds, through the same calls as time, weather, section and water: a time locks at its minute then its day (the month and year kept); a weather is held (refused when it isn't in this zone's list); each section is switched on, then its fields set; WaterFrozen true freezes the water. A part it lacks (null, a section not listed, WaterFrozen false) is neither set nor released. A part refused goes into notes with why and the rest are still set; the reply is compact with applied (the parts set) and notes. Environment presets (the World editor's Environment presets section): preset_list (read-only) replies with file (EnvironmentPresets.json in the config folder), unsaved (true while this tool's changes are shown), problem (the file's), builtIn (the read-only list embedded as Resources/Data/EnvironmentPresets.json, shown first) and presets (the user's), each {name, record} with the record as env_record gives it; the two lists are apart, so a name may be in both. preset_save (name) saves the environment held now (what env_record gives) under that name, replacing a preset of that name; refused when it holds nothing. preset_rename (name, new_name) and preset_delete (name) change the user's list. preset_save, preset_rename and preset_delete go only to an unsaved copy, never the file; release_settings drops it. preset_apply (GPose only; name, builtin) replaces the environment: first it releases each section switched on that the preset doesn't list, the time lock when it holds no time, the weather lock when it holds no weather and the water freeze when its WaterFrozen is false (the house and festivals are left alone), then applies the record as env_apply does; a part the zone refuses goes into notes and whatever held it before stays, the rest is set; a release that couldn't write back adds a note. The reply is compact with applied and notes. Void mode (the World editor's Void section, WorldVoid; GPose only for void_on): void_on switches off, with ILayoutInstance.SetActive(false), every BG part and layout VFX instance that is active in LayoutWorld.ActiveLayout and GlobalLayout (InstancesByType), keeping each one's IsActive by address and map key (shared groups and lights are never touched), and, when all three game functions below matched once, re-submits each terrain and water plate's own culling bounds (the plate's pure bounds function) with Y at -10001..-10000 and X, Z kept through the culling handle bounds update (plate counts and terrain flags never written); while on, every 0.5 s in GPose, instances active again or streamed in are switched off and kept and new plates sunk. void_off (also release_all, the World editor's Reset all, GPose end, restore_check and unload when the game isn't shutting down) reads the maps again and writes back only instances still there (same address, kind and map key) whose IsActive differs from the one kept, then gives each sunk plate still there its own bounds again; a zone change, logout, or an off in another zone than the on's forget it unwritten. void_get (read-only), void_on and void_off reply with message, on, gposing, territory, voidTerritory (the on's zone), hidden {bgPart, vfx} (instances switched off and kept), sunk {terrain, water} (plates), plateProblem (once the scans are done; null while they run), platesReady (all scans done and usable: until then no plate is read or sunk, the sweep sinks them once ready), terrainTable (the Scene.Terrain virtual table learned from the constructor's load, as a module offset; only terrains with it are read) with offlineTerrainTable (0x217ABC0), and scans (the terrain plate bounds, water plate bounds, culling handle bounds update and terrain virtual table load signatures, scanned on a worker thread when the World editor first draws, the first void_on, or here on the first void call: name, source, signature, matches, targets, offset, expected (the offline offsets of 2026-12-14: 0x28F3E0, 0x2972C0, 0x17EF8A0, 0x45678D), asExpected, problem). Found on outside GPose (an exit path missed), the tick shows the scenery again at once; the sweep also forgets what was kept for instances no longer in the maps. Instances the stage owns are never switched off or kept (one switched off before it was owned is forgotten unwritten), and every void off removes the stage first. Stage (the World editor's Stage section, WorldStage; GPose only for stage_on, stage_move): a duty scene rebuilt client-side from its data file (Resources/Data/Stages/*.json; the one stage is u5e1, Beyond the Stars), moved by the translation that takes the duty's player start to the selected actor's draw object (the first picked actor, else the posed actor, else the GPose target, else your GPose actor 201). stage_on (stage: the id, default the picker's) turns the void on, makes the shared groups (the game's .sgb create, then SetTransformImpl), the BG models (BgObject.Create; placed and NotifyTransformChanged once their resource reaches load state 7) and the standalone VFX (VfxObject create in the static VFX pool, transform and layout fade written, run), plays the floor group's timeline once it has loaded (slot 0 ice floor, slot 2 dark floor), makes the two duty lights in the light list (labelled Stage overhead light and Stage side light) and locks the time at 00:00. stage_off removes it (lights deleted, floor timeline stopped, VFX, models and groups destroyed while the game still holds them: a group while it has its virtual table and its Layout is GlobalLayout (a root group made here is in no layout map, only its children are), a model while the world's child ring holds it with its virtual table and resource handle; the void goes off again when stage_on turned it on, and stays on when it was on already; the time goes back to how it was before stage_on unless it was changed since). stage_floor (ice: true or false) plays the ice or the dark floor. stage_move makes the pieces again around the GPose target and moves the stage's lights by as much. GPose end, the void's off, release_all, restore_check and unload (not while the game shuts down) remove it too; in another zone than stage_on's the groups are forgotten unwritten; a zone change and logout leave the lights to the light list's forget. stage_get (read-only) and the others reply with message, on, gposing, scene, selected, stages [{id, name, territory}], catalogProblem, offset, target, iceFloor, floorPending, floorPlayed {slot, returned (what the game returned, not proof it plays)}, dutyLights, lightIds, problem (a piece the game didn't make or load), stageTerritory, heldTime, groups [{key, address, inGlobalLayout (its virtual table its own and its Layout GlobalLayout), alive, loaded, instances}], models [{key, address, alive, loadState, placed}], vfx [{key, address, alive}], owned (the instances the void passes by), voidOn, voidExcluded, ready, gameProblem and scans (shared group create, destroy, play timeline, stop timeline, VFX object create, VFX object run: name, source, signature, matches, targets, offset, expected (offline 2026-12-14: 0x799BA0, 0x799DB0, 0x707920, 0x707A20, 0x79A150, 0x45DE30), asExpected, problem; scanned on a worker thread when the World editor first draws or here on the first stage call). Duty sky (the Stage section's Duty sky switch, on by default; StageSky): a stage whose file names an env (an .envb path and a default weather; u5e1: bgcommon/env/global/ex4_genv/genv_uvs_u5/genv_u5_evt/genv_u5e1.envb, weather 160) loads that file privately with the show (ClientStructs' ResourceHandle.GetAsync, ready once the handle's +0xA8 reads 2 and its instance at +0xC0 is there), finds the weather's section (the game's lookup (instance+0x10, weather), used only when it lies on the instance's section array) and, every frame inside the state copy detour, evaluates it at EnvManager.DayTimeSeconds and copies its state (section+0xD0, the 0x2F0 bytes after the virtual table) over EnvManager.EnvState before the plan's section overrides, so a section switched on still applies on top and the baseline keeps the duty's values; the plan's dutySky keeps the state copy hook on meanwhile. It goes with the stage on every removal (the detour's flag and the plan's sky cleared first, then the handle DecRef'd, also on a zone change and logout); stage_move keeps it. A failed scan, a file that didn't load in 15 s, a weather the file lacks or a throw in the detour turn only the sky off, with sky.problem; the stage stays. stage_sky (on and/or weather) switches it or shows another of the file's weathers (refused when the file has no section for it). Every stage reply adds sky: dutySky, state (Off, Waiting for the scans, Loading, Shown, Failed), path, weather, defaultWeather, weathers [{id, name, icon}], handle {address, readState, loadState, refCount}, loaded, section, sectionFound, active, planDutySky, copyOn, framesApplied, problem, ready, gameProblem and scans (environment section lookup, its call followed, and section evaluate: expected offline 2026-12-14 0x866B0 and 0x6D280). Scale (any-duty step 2): only pieces within radius (XZ, default 2000 m, 50-2000; stage_set radius, a change while shown builds the stage again as stage_move does) of the duty's start are spawned, through a queue drained nearest-first, at most 32 creations a tick (groups, models, plates and VFX all count); stage_on makes the first 32 at once, so a small stage like u5e1 is whole at once. Every removal drops what is still queued. A stage file may list terrain plates (plates: path and position, unturned at scale 1, spawned and placed like models; stage_set ground switches them, on by default), name a group's timeline slots (timelines: slot and name; nothing plays by itself; stage_timeline group, slot, play true or false plays one once its group has loaded or stops it; refused for a slot the group doesn't list; played again after a move), leave out its minute (the time is then left alone) and its floor, and give point lights besides spots (shape). At most the 16 lights nearest the start are made, marked as the stage's, so scene saves, autosaves, lighting setups and light presets leave them out. The groups are walked for the void's exclusion until the queue is empty, every group's file has loaded (or waited 15 s) and a walk found nothing new for 1 s; a move, a radius change and a timeline played or stopped walk again. Stage replies add failures (pieces that failed; problem lists the first 5), minute, radius, ground, made, queued, dropped (pieces a lenient check dropped), walking, timelines [{group, slots [{slot, name}], lastPlayed {slot, returned}, playing, pending}], plates [{key, address, alive, loadState, placed}] and each group's fileLoaded. Generated stages (any-duty step 3): stage_on with territory (a TerritoryType id) shows that duty's stage, its curated file when one exists (u5e1 for 1013), else one generated from the duty's layout, read from the game's files in the background the first time (until then it refuses with 'The stage is still getting ready'; ask again). A generated stage's id is tt<territory>; it spawns plain models, shared groups, standalone VFX and spot or point lights from layers on by default (not LVD_*, festival, culling, Obstruction, Position_Marker, EnvBox or Spot), never what exclude.json lists (arena markers, battle gimmicks), each duplicate once, its plates always listed, its start the duty's player pop range, its sky the level's envb at the likeliest weather, no minute and no floor. stage_layout (read only; territory, default the current zone) gives a duty's generated stage in summary: ready, problem, curated (the id that wins), name, bg, start, layers [{index, file, name, festival, instances, pieces, excluded, duplicates, defaultOn, on}], groups, models, vfx, lights, plates, plateSize, env, weathers, timelines {groups, slots}, dropped, layoutProblems. stage_layers (territory, default the shown stage's duty, else the current zone) gives a duty's generated stage's layers as stage_layout lists them, plus layersSaved (the enabled indices kept for the duty, null at the defaults) and layersProblem; with layer (an index, a layer's name when only one layer has it, or file:name) and on it turns that layer on or off; a duty with a hand-made stage is refused (it has no layer switches), with reset true it puts the builder's defaults back, as the Stage section's Layers do: kept for the duty in the plugin's settings, unsaved, and while that duty's stage is shown it is built again where it is, keeping its sky, and its lights unless they changed. Stage replies are short by default since step 3 (groups, models, plates and vfx as counts made, alive, loaded or placed; timelines as counts; scans as a count): compact false gives the lists as before. Nothing in this tool reaches the server or a saved setting (stage_layers changes the live settings unsaved; release_settings puts them back).",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "time", "weather", "section", "water", "housing", "festival", "release_all", "probe", "restore_check", "env_record", "env_apply", "preset_list", "preset_save", "preset_apply", "preset_rename", "preset_delete", "void_get", "void_on", "void_off", "stage_get", "stage_on", "stage_off", "stage_floor", "stage_move", "stage_sky", "stage_timeline", "stage_set", "stage_layout", "stage_layers"], "description": "Default get." },
              "stage": { "type": "string", "description": "stage_on: the stage's id (default the World editor's pick; u5e1 is Beyond the Stars; tt<territory> a generated one)." },
              "territory": { "type": "integer", "description": "stage_on: a duty's TerritoryType id, its curated stage or else its generated one (instead of stage). stage_layout: the duty (default the current zone). stage_layers: the duty (default the shown stage's, else the current zone)." },
              "ice": { "type": "boolean", "description": "stage_floor: true for the ice floor, false for the dark floor." },
              "on": { "type": "boolean", "description": "stage_sky: the Duty sky switch, true to show the duty's sky with the stage, false to remove it. stage_layers: the layer on (true) or off (false)." },
              "layer": { "type": ["integer", "string"], "description": "stage_layers: the layer, by its index (layers[].index), its name when only one layer has it, or file:name." },
              "reset": { "type": "boolean", "description": "stage_layers: true puts the duty's layers back to the builder's defaults." },
              "weather": { "type": "integer", "description": "stage_sky: the duty sky's weather, 1-255, one its file has a section for (sky.weathers)." },
              "group": { "type": "string", "description": "stage_timeline: the key of one of the stage's groups that lists timelines (timelines[].group)." },
              "slot": { "type": "integer", "description": "stage_timeline: the timeline slot, 0-15, one the group lists (timelines[].slots)." },
              "play": { "type": "boolean", "description": "stage_timeline: true to play the slot (once its group has loaded), false to stop it." },
              "radius": { "type": "number", "description": "stage_set: the stage's radius around the duty's start in metres, held to 50-2000 (default 2000); a change while shown builds the stage again." },
              "ground": { "type": "boolean", "description": "stage_set: the Ground switch, the stage's terrain plates spawned (true, the default) or destroyed (false)." },
              "op": { "type": "string", "enum": ["lock", "set", "release", "list", "on", "off", "freeze", "unfreeze", "brightness", "ssao", "add", "remove"], "description": "time: lock, set or release. weather: list, set or release. section: on, set, off or release. water: freeze or unfreeze. housing: brightness, ssao or release. festival: list, set, add, remove or release." },
              "value": { "description": "housing brightness: a number from 0 to 1. housing ssao: true or false." },
              "section": { "type": "string", "enum": ["sky", "lighting", "stars", "fog", "clouds", "rain", "dust", "wind", "all"], "description": "section: the section (all for on, off and release). get: a section whose values the reply's sectionEdits shows even while off." },
              "values": { "type": "object", "description": "section on and set: {field: number, or an array of 3 or 4 numbers for a colour}, by the fields' names in the description." },
              "compact": { "type": "boolean", "description": "The short reply (default false; true for section, water, housing, festival and the stage actions, whose false lists every piece)." },
              "ids": { "type": "array", "description": "festival set: the festivals to have on, each an id or {id, phase}; at most 8." },
              "phase": { "type": "integer", "description": "festival add: the phase, default 1 (Brio's list names the known ones)." },
              "search": { "type": "string", "description": "festival list: only festivals whose name holds it or whose id starts with it." },
              "eorzeaTime": { "type": "integer", "description": "time set: the Eorzea time in Eorzea seconds (ClientTime.EorzeaTime's unit)." },
              "minute": { "type": "integer", "description": "time set: the minute of the Eorzea day, 0-1439, keeping the day, month and year." },
              "day": { "type": "integer", "description": "time set: the day of the Eorzea month, 1-32, keeping the time of day, month and year." },
              "id": { "type": "integer", "description": "weather set: a Weather sheet row id, 1-255. festival add and remove: the festival's id." },
              "frames": { "type": "integer", "description": "probe: frames to keep the hooks on, default 10, at most 300." },
              "record": { "type": ["object", "string"], "description": "env_apply: an environment record as env_record gives it, a JSON object or its text." },
              "name": { "type": "string", "description": "preset_save, preset_apply, preset_rename, preset_delete: the environment preset's name (trimmed, case ignored, at most 32 characters)." },
              "new_name": { "type": "string", "description": "preset_rename: the new name." },
              "builtin": { "type": "boolean", "description": "preset_apply: apply the built-in preset of that name rather than the user's. Default false." } } } },
          { "name": "instantpose_lights",
            "description": "Lights (P6.5a, the game layer; P6.5b, the light editor, through the same LightList): the lights Instant Pose made (Light N) and GPose's three camera lights (Camera light 1 to 3). A light is made with ClientStructs' Scene.Light.Create(shape, null, null), its render light pointed at the scene light's transform, at the camera (the free camera's pose while one flies, else the view's eye and view direction; the light's -Z looks where the camera looks, Brio's free camera turn; refused with no GPose camera or while a cutscene plays) with Brio's values for its shape (LightFlags SpecularHighlights, Color 20, Intensity 1, FalloffType Quadratic, FalloffFactor 1, SpotLightAngleDegrees 45, AngularFalloffDegrees 0.5, FlatLightSkewAngleDegrees 0, CharacterShadowRange 110, ShadowPlaneNear 0.01, ShadowPlaneFar 17; Range 15 spot, 10 flat, 8 point, a world light's left as made). Shapes 1 to 4 only (WorldLight, PointLight, SpotLight, FlatLight); Line (5) and Specular (6) are refused until p6-map open check 12. An edit writes the render fields given, then the light's own UpdateCulling and UpdateMaterials (vtable slots 6 and 11), no per-frame UpdateRender. A light is destroyed by CleanupRender then Dtor(1). Ktisis's ObjectFlags or 2 is not set (ktisisObjectFlag). ClientStructs has no static light virtual table: it is learned from the first light made (virtualTable, as a module offset; offlineVirtualTable 0x2179808 for comparison), and every address, a light made or a camera slot's, is touched only while its first word (read with ReadProcessMemory) is that table; until a light has been made no camera light pointer is followed (note). A light made that fails the check is forgotten with no call. The camera lights are the three pointers at EventGPoseController+0xE0, polled once a tick, never hooked. Changing one takes a per-slot baseline of its values as found and the fields changed (baseline: address, touched); the changed fields go back only while the slot still holds that same light; the baseline is dropped unwritten once the slot holds another light or none, and before a turn off. GroupPoseModule (GPose's saved light settings) is never written; groupPose reports its hasChanges and isSavePending. On unload in GPose (not while the game shuts down) the camera lights' baselines go back first; when GPose ends they are dropped unwritten (the game takes its camera lights down); then every light made is destroyed; a zone change and logout forget both with no game call; out of GPose the frame step destroys any left. GPose only for every change. Actions: get (read-only, default): gposing, virtualTable, groupPose, lights (id, label, address, hidden: turned off by visible, made, alive, game), cameraLights (camera, label, address: the light when followed, slot: the raw pointer, baseline, game), offlineVirtualTable, note, world (Scene.World's address), ktisisObjectFlag, toggle (the toggle signature's scan, run by the first get: matches, offset, problem). game (null when the address fails the virtual table check): vtableMatches, objectFlags, flags, visible, parent, parentIsWorld (p6-map open check 9), position, rotation, rotationDegrees, scale, renderLight with every Render.Light field by ClientStructs' names (RefCount, LightFlags, LightShape, Transform and TransformIsLight, Color, Intensity, MaxRange, ShadowPlaneNear, ShadowPlaneFar, FalloffType, FlatLightSkewAngleDegrees, FalloffFactor, SpotLightAngleDegrees, AngularFalloffDegrees, Range, CharacterShadowRange, CullingBounds, RangeBounds, EnableSSAOMaybe, ShadowBiasMaybe, ShadowDepthNear, ShadowDepthFar, ShadowStartDist, ShadowEndDist, LightFade, LightFadeLength, LightSelect, ProjectedTexture). spawn (shape) makes a light. set (id or camera; values {field: value}) writes the fields given: LightFlags (a number or an array of ClientStructs' flag names), LightShape (1 to 4 or a name), Color [r, g, b], Intensity, ShadowPlaneNear, ShadowPlaneFar, FalloffType (0 to 2 or Linear, Quadratic, Cubic), FlatLightSkewAngleDegrees [x, y], FalloffFactor, SpotLightAngleDegrees, AngularFalloffDegrees, Range, CharacterShadowRange, Position [x, y, z], Rotation [x, y, z] degrees or a quaternion [x, y, z, w]; all checked first (finite numbers, a known flag, shape 1 to 4, a non-zero turn). clone (id or camera) makes a new light with every field of the source (LightFlags, FalloffType and FlatLightSkewAngleDegrees included, all checked as set checks them) at its Position and Rotation, switched on; the reply's light is the new one. move_to_camera (id) writes Position and Rotation only: the camera's place, looking where it looks, as spawn places a light. visible (id, visible true or false) turns a light made on or off by its draw object's visibility (DrawObject.IsVisible, written once, no update called; the intensity stays as set), remembered as hidden; a set keeps it, and delete and the exit destroy a light that is off all the same; a camera light has no on and off here. delete (id) destroys a light made. camera_light (camera; method disable, the default: ClientStructs' DisableCameraLight; or toggle: the function Brio calls, found by its signature and called, never hooked) turns a camera light off; the reply adds groupPoseBefore. spawn, set, clone, move_to_camera, visible, delete and camera_light wait two frames and reply compactly (message, gposing, virtualTable, groupPose, lights and cameraLights with shape and visible; light: the light changed, in full); compact false gives get's reply. probe (read-only; id or camera; frames, default 10, at most 300): the light's values, objectFlags and visible read once a frame: frames, framesRead, first, last and changes (frame and the fields that changed, or gone and back). World lights (P6.6a, p6-map decision 1, Ktisis's copy and hide): world (read-only, GPose only; limit, default 50) walks Scene.World's child ring and each object's, recursively, on demand (never each frame), at most 65536 objects and 8 levels (bounds), keeping objects whose GetObjectType() is a light and whose first word is the light virtual table; with no table yet the walk learns it when the lights by type with a render light all agree on one inside the game module (virtualTableFromWalk; a light made later with another table replaces it). Our lights and the camera lights are left out. Replies visited, lightsByVirtualTable, skippedByType (lights by type with another table or no render light), truncated, count and lights nearest the camera first (address, shape, position, distance, range, visible, importedBy: the copy's id). import (address, as world gives it; GPose only) finds the light again by a fresh walk, makes World light N with every field of it (refused as clone refuses: shapes 5 and 6, unnamed flags) and hides the original by DrawObject.IsVisible = false; the same world light is refused while its copy lives. While the copy lives, the frame step re-hides the original only when it reads visible again, and only while its address still holds the light virtual table at the position recorded at import; otherwise it is let go unwritten (import null on the copy, imported still true). Deleting the copy, a copy gone by itself, GPose exit and unload show the original again only if a fresh walk still finds a light at that address and position, and only if it was visible at import; a zone change and logout forget it unwritten; nothing is written while the game shuts down. world_visible (address, as world gives it; visible false or true; GPose only) turns a world light off without a copy (found again by a fresh walk; refused when it is off in the zone already or a copy hides it; hidden by DrawObject.IsVisible = false and kept hidden by the frame step under import's checks) or back on (only one turned off here, after a fresh walk finds it at the place recorded); GPose exit and unload turn every one back on the same way, a zone change and logout forget them; importing one turned off hands it to the copy. With addresses (an array) or all true instead of address, world_visible turns several at once after one fresh walk (SetWorldOnMany, the import list's selected and All buttons; all off: every light the walk finds, all on: every one turned off here), skipping those already as asked, off in the zone, hidden by a copy or not found, and replies with how many changed (refused only when none could). Every reply adds worldOff (address, position, rehides, visibleNow); world's lights add offHere. get's lights add imported and import (original, position, wasVisible, rehides: re-hides by the frame step, originalVisible and originalAtPosition: the original now). Presets (P6.7, the light editor's presets; kept in LightPresets.json in the plugin's config folder, written atomically, a file that didn't read whole backed up to .bak, .1.bak... first): a preset is a light record (JSON: Version 1, Name, Anchor Target, You or None, Visible, LightShape WorldLight, PointLight, SpotLight or FlatLight, LightFlags (a number, only ClientStructs' bits 1 to 32), Color [r, g, b], Intensity, ShadowPlaneNear, ShadowPlaneFar, FalloffType 0 to 2, FlatLightSkewAngleDegrees [x, y], FalloffFactor, SpotLightAngleDegrees, AngularFalloffDegrees, Range, CharacterShadowRange, Position [x, y, z], Rotation [x, y, z, w]), its Position relative to the anchor (the camera presets' anchor: the GPose target when tracked, else your GPose character 201, where each is drawn; None when neither: the world's), its Rotation the world's; a record that isn't whole or holds values a light can't take (shapes 5 and 6, unnamed flags, a falloff type past 2, a non-finite number, a zero turn) is refused. preset_list (read-only): file, unsaved (a test's changes shown, not the file's), problem (the file's), anchor (kind, index, name and position a save or load would use now) and presets (name, shape, anchor, visible, record). preset_save (name; id or camera, default the light picked in the list) saves that light's every value as the preset, replacing one of that name (case ignored); Visible is the light's own switch for one made, whether it is drawn for a camera light. preset_load (name; GPose only) makes a new light from it at the same place relative to the anchor now, turned off when saved off; refused when the record has an anchor and there is none; replies as spawn, with note (a turn off that failed) and anchor. preset_delete (name). preset_save and preset_delete change only an unsaved copy of the presets, never the file; instantpose_ui release_settings drops it. record (read-only; id or camera, default the light picked in the list; name, default the light's label) replies with anchor and the light's record as a preset would hold it. A refused action replies with error. attach (P9.5): puts the light or prop on an actor's bone where it is now, so it follows the bone (offset and turn taken now; a prop keeps its own scale, the bone's and actor's scale not applied); index and bone name the actor and body bone, default the posed actor and its active bone; again moves it to the new bone. detach: takes it off, where it is. Each reports link: actor {index, address}, bone, offset, turn, turnDegrees, waiting (the bone can't be read now, so it holds), lastWritten {position, rotation, rotationDegrees} and writes (the links' writes so far), or null. Deleting it, its actor going (a note) or GPose ending drops the link. Textures (P9.7, Ktisis's gobos; spot and flat lights Instant Pose made only): the game's scene light texture setter and the path's resource category, by Ktisis's signatures (offline 0x422DC0 and 0x2FE880), each called only when it matches exactly once; get's texture reports both scans (signature, matches, offset, offline, problem), unavailable, updateRenderAfterTexture and list (entries in Ktisis's gobos.csv). gobo_set (id, path: a game .tex path, printable ASCII, that the game has; update_render, default true) checks everything first, then releases any texture the light holds (the scene light's handle at +0x98 DecRef'd, the render light's ProjectedTexture at +0x120 released, both cleared, the state nibble at +0x89 set to 1) and only then sets the new one, which loads in the background (state 2 loading, 3 loaded, 4 failed); with update_render the light's UpdateRender (vtable slot 4) is called once right after while it is still loading, never each frame. gobo_clear (id) releases it the same way. gobo_update (id) calls UpdateRender once. gobo_list (read-only; search: name or path) lists Ktisis's textures (name, path, exists: whether the game has the file). A shape change to point or world releases the texture first. Each light made reports gobo (the path given) and texture (handle, handleRefCount, handleLoadState, handleFile, state, stateName, renderTexture); presets and scenes keep the path as the record's Gobo. Scale and fixtures (L1): set's values take Scale [x, y], the scene light's scale X and Y (its Z left as the game holds it; a flat light lights about 1 x 1 m per unit), and every light's game values report it; records keep it as Scale (missing reads as 1 by 1). fixtures (read-only) lists the fixture catalog (name, shape, values at the origin). spawn with fixture (a catalog name, case ignored) instead of shape makes that fixture at the camera; set with fixture (id only) writes the fixture's fields (shape, flags, colour, intensity, falloff type, angles, range, skew, scale; never the place), then any values given over them. Each light made reports fixture (the name it was made as or given) and fixtureShown (that name while its fields still match it, else Custom); records keep the name as Fixture while it matches.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "spawn", "set", "fixtures", "clone", "move_to_camera", "visible", "delete", "camera_light", "probe", "place_probe", "place_drag", "world", "import", "world_visible", "preset_list", "preset_save", "preset_load", "preset_delete", "record", "attach", "detach", "gobo_set", "gobo_clear", "gobo_update", "gobo_list"], "description": "Default get. place_probe reads a hit without moving the light. place_drag performs one click or drag. Give screen or a world ray for either." },
              "mode": { "type": "string", "enum": ["Key", "Highlight", "Rim"], "description": "place_probe and place_drag use Key by default." },
              "end": { "type": "object", "description": "place_drag release point with screen or origin and direction. Omit for a click." },
              "cancel": { "type": "boolean", "description": "place_drag restores the light instead of keeping the change." },
              "ignore_hair": { "type": "boolean", "description": "Skip hair triangles for this probe or drag. Default false." },
              "screen": { "type": "array", "items": { "type": "number" }, "description": "Place on actor at [x, y] in the displayed game view, including any fitted preview." },
              "origin": { "type": "array", "items": { "type": "number" }, "description": "Place on actor with a world ray from [x, y, z]." },
              "direction": { "type": "array", "items": { "type": "number" }, "description": "World ray direction [x, y, z] from origin." },
              "wheel": { "type": "number", "description": "Wheel steps during a placement drag to change edge softness." },
              "path": { "type": "string", "description": "gobo_set: the texture's game path (gobo_list lists Ktisis's)." },
              "update_render": { "type": "boolean", "description": "gobo_set: call the light's UpdateRender once right after, while the texture is still loading, then on each tick until its state no longer reads loading (at most 10 s). Default true; false (for that light) to see whether the game makes the call by itself." },
              "search": { "type": "string", "description": "gobo_list: only textures whose name or path holds this." },
              "shape": { "type": ["integer", "string"], "description": "spawn: 1 to 4 or WorldLight, PointLight, SpotLight, FlatLight." },
              "fixture": { "type": "string", "description": "spawn (instead of shape), set (id only): a fixture's name, as fixtures lists them (case ignored)." },
              "id": { "type": "integer", "description": "set, clone, move_to_camera, visible, delete, probe, place_probe, place_drag, attach, detach, gobo_set, gobo_clear, gobo_update: a light Instant Pose made, as get gives it. preset_save, record: the same, or none (with no camera) for the light picked in the list." },
              "camera": { "type": "integer", "description": "set, clone, camera_light, probe, preset_save, record: a camera light, 1 to 3 (preset_save and record: none, with no id, for the light picked in the list)." },
              "values": { "type": "object", "description": "set: {field: value} by ClientStructs' Render.Light names, with Position and Rotation." },
              "method": { "type": "string", "enum": ["disable", "toggle"], "description": "camera_light: how to turn it off. Default disable." },
              "visible": { "type": "boolean", "description": "visible, world_visible: on (true) or off (false)." },
              "compact": { "type": "boolean", "description": "The short reply (default true for spawn, set, clone, move_to_camera, visible, delete and camera_light, false for get)." },
              "frames": { "type": "integer", "description": "probe: frames to read, default 10, at most 300." },
              "address": { "type": ["integer", "string"], "description": "import, world_visible: a world light's address as world gives it, a number or a hex string such as 0x1A2B." },
              "addresses": { "type": "array", "items": { "type": ["integer", "string"] }, "description": "world_visible: several world lights' addresses, turned off or on at once." },
              "all": { "type": "boolean", "description": "world_visible: every world light (off: all a fresh walk finds; on: all turned off here)." },
              "limit": { "type": "integer", "description": "world: lights to list, nearest first, default 50." },
              "name": { "type": "string", "description": "preset_save, preset_load, preset_delete: the preset (case ignored; 32 characters at most). record: the record's name, default the light's label." },
              "index": { "type": "integer", "description": "attach, place_probe, place_drag: the actor's object index. Default the posed actor." },
              "bone": { "type": "string", "description": "attach: a bone of the actor's body by its name (j_te_r). Default the pose editor's active bone." } } } },
          { "name": "instantpose_lightsetup",
            "description": "Lighting setups (lighting-setups-map L1 to L5; the UI is the list's Lights + menu, Lighting setup..., and a Lights folder's panel in the main window): named sets of one to eight lights in a setup's own frame (+Z towards the camera, +Y up, +X the right of the shot as the camera sees it, Size 1), placed around an actor's head facing the camera as a Lights folder with a centre. A setup is JSON: Version 1, Name, Category (optional, up to 32 characters: Portrait, Cinematic or Scene for the built-in ones; null or missing is listed under Other), Description (optional), Lights (light records as instantpose_lights' presets, each with Anchor None and no Link; the light's Name is its label; Gobo and Fixture kept). Built-in setups are embedded (Resources/Data/LightSetups.json, read-only, empty until L6); yours are kept in LightSetups.json in the plugin's config folder (written atomically, a bad file backed up to .bak first); the two lists are apart, so a name may be in both. list (read-only, default; category and search optional: only the setups listed under that heading, trimmed and case ignored: a built-in category, Other for a built-in setup with none, Yours for every one of yours; blank is no filter; and whose name, description or heading holds the search, case ignored, as the Lighting setup list's search box filters): file, unsaved (a test's changes shown, not the file's), problem, builtInProblem, subject (the actor a place would use now: the GPose target when tracked, else 201) or subjectProblem, builtIn and yours (each setup's JSON with listedUnder: the heading the list shows it under, Yours for each of yours). get (read-only; folder optional): gposing, camera (position, right: the camera's level right in the world, where a setup's +X lands, yawDegrees) and every Lights folder (or the one named) with folder (its id), name, hidden, centre (null without one: position, yawDegrees, frontDegrees = yaw plus turn, size, turn in degrees, strength, subject {index, address, tracked}, headNow: the subject's head bone j_kao read live now) and lights (id, label, hidden, gobo, shape, position, rotationDegrees, range, intensity; with a centre also local and localRotationDegrees: the light in the group's frame at Size 1). place (name with built_in true for the built-in list, false or missing for yours; or setup: a setup's JSON given whole; index: the subject, default the GPose target when tracked, else 201; GPose only): reads the subject's head (refused, saying which, while its skeleton doesn't read yet or when its model has no j_kao: mounts, minions, monster models) and the camera (the free camera's pose while one flies, else the view's eye); the front is the horizontal direction from the head to the camera, or the actor's facing (its game object's yaw) when the camera is within 5 cm of straight above or below, with a note. Each light is made with LightList.Load at centre + yaw-turn(position), its turn pre-multiplied by the yaw, labelled with its name, off when saved off, given its texture; then a Lights folder named for the setup is made at the top level and every light moved into it. All or nothing: a light that can't be made (or a folder that can't be made or filled) deletes the lights made and the folder, and replies the reason as error; a light made with a problem (texture, turn off) stays, and the reply's message carries the note. set_centre (folder; index as place): any Lights folder gets a centre at the subject's head and the camera now, Size 1, Turn 0, Strength 1 (its lights stay where they are). size, turn, strength (folder, value: Size 0.25 to 4, Turn -180 to 180 degrees, Strength 0.05 to 10, each held to its range; the folder needs a centre): act on the lights the folder holds now (through its subfolders), read as they are, about the centre: size scales each position about the centre and its Range by the ratio to the size before and its intensity by the ratio squared (a world light has no range and keeps its intensity); turn turns position and rotation about the centre's vertical axis by the change; strength scales the intensity by the ratio. A light moved by hand keeps its offset; one dragged in joins, one dragged out leaves. turn_to_camera (folder): reads the camera again and turns the lights by the change of the front (overhead: the subject's facing, with a note). move_to_actor (folder; index optional, default the actor the centre was set on): reads the head again and shifts the lights by the change. Neither follows by itself. save (folder, name, description optional): the folder's lights as your setup, in the frame of the centre and its yaw plus turn, positions and ranges divided by size, intensities by size squared (strength kept in them); refused without a centre, with no lights or more than eight. save, rename (name, new_name) and delete (name) change only your list's unsaved copy, never the file; instantpose_ui release_settings drops it. folder: a folder's id as get gives it, or the name of a Lights folder (the first, case ignored). Changes wait two frames and reply as get for that folder with message. A centre is session only: dropped when its folder is deleted, on GPose end and on unload; a scene saves it with its folder (Setup) and a load gives it back, placed as the folder's lights are. A folder inside another that has its own centre has it moved, turned and scaled (its size by the same ratio) with the outer folder's controls. get also replies darken. darken (value optional: 0 to 100 percent; without value read-only): Darken surroundings, one slider for the scene, scales the Lighting section's sunLightColor, moonLightColor and ambient, the Fog section's color (not its alpha) and the Clouds section's cloudColor and color2 to (1 - value/100) of a base, only through the World editor's section switch and set (instantpose_world shows them switched on): leaving 0 takes the base (switching each section on when it was off); back at 0 releases the sections the slider switched on and writes the base back into the others. Inside a house it also takes the house's brightness target as a second base and sets the brightness to (1 - value/100) of it through the World editor's house brightness (SSAO never touched); back at 0 releases housing when the slider touched it first, else writes the brightness base back. The slider drops to 0, keeping nothing, when the section is off (GPose end, zone change, unload, Release all world) or holds colours it didn't write (a World editor edit wins), or indoors when the brightness target isn't what it wrote or the brightness is no longer touched (World editor Brightness, Restore house, leaving the house). Replies darken: percent, switchedOn (the Lighting section), switched (every section it switched on), lightingOn, sectionsOn, base and now ([sun, moon, ambient, fog, cloud, cloud shadow]; now null unless all three sections are on), brightnessBase and brightnessWritten (null outdoors). A refused action replies with error.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["list", "get", "place", "set_centre", "size", "turn", "strength", "turn_to_camera", "move_to_actor", "save", "rename", "delete", "darken"], "description": "Default list." },
              "name": { "type": "string", "description": "place: the setup's name. save: your setup's name (32 characters at most). rename, delete: your setup's name (case ignored)." },
              "new_name": { "type": "string", "description": "rename: the new name." },
              "description": { "type": "string", "description": "save: the setup's description." },
              "category": { "type": "string", "description": "list: only the setups listed under this heading (Portrait, Cinematic, Scene, Other, Yours; case ignored; blank: all)." },
              "search": { "type": "string", "description": "list: only the setups whose name, description or heading holds this (case ignored)." },
              "built_in": { "type": "boolean", "description": "place: take name from the built-in list. Default false (yours)." },
              "setup": { "type": "object", "description": "place: a setup's JSON given whole, instead of name." },
              "index": { "type": "integer", "description": "place, set_centre, move_to_actor: the subject's object index. Default: the GPose target when tracked, else 201 (move_to_actor: the actor the centre was set on)." },
              "folder": { "type": "string", "description": "get (optional), set_centre, size, turn, strength, turn_to_camera, move_to_actor, save: a Lights folder's id, or its name." },
              "value": { "type": "number", "description": "size, turn, strength: the new value (size and strength as multiples, turn in degrees). darken: 0 to 100 percent." } } } },
          { "name": "instantpose_look",
            "description": "An actor's look (P7.1, the appearance game layer; p7-map). Read from ClientStructs' fields twice: the drawn look (a human's draw object: Human.Customize and its gear slots; under Glamourer these hold its look while DrawData keeps the game's own) and DrawData (customize, gear, which a redraw rebuilds from); weapons (main and off hand: id, type, variant, stain0, stain1), glasses (Glasses sheet rows, DrawData.GlassesIds), hatHidden, visorToggled, weaponHidden, vieraEarsHidden (DrawData's flags), modelId (ModelContainer.ModelCharaId) and alpha (Character.Alpha) live on the character, the same in both. Customize bytes by ClientStructs' CustomizeData names: Race, Sex, BodyType, Height, Tribe, Face, Hairstyle, Highlights, SkinColor, EyeColorRight, HairColor, HighlightsColor, FacialFeatures, TattooColor, Eyebrows, EyeColorLeft, EyeShape, Nose, Jaw, Mouth, LipColorFurPattern, MuscleMass, TailShape, BustSize, FacePaint, FacePaintColor (raw bytes, flag bits included). Gear slots Head, Body, Hands, Legs, Feet, Ears, Neck, Wrists, RFinger, LFinger: [id, variant, stain0, stain1]. Every write is refused for an object index outside 200 to 439 (your real character 0 and the world never), for an actor that isn't tracked or no longer at its address, and out of GPose. No plugin's state is read or written (no Glamourer, Customize+ or Penumbra call), but for Penumbra's RedrawObject on unload, the P7.8 links actions below and set's toggles on an actor switched to the plugins route. Actions: get (read-only, default; index, default your GPose copy): writable and refused (the guard's answer), read (drawObject, renderFlags, human, look: the drawn look, dataDiffers: the parts DrawData holds otherwise), data (the DrawData look), baseline (address, touched, dataChanged: DrawData parts a redraw's write changed, firstDrawn, firstData: both reads at the first touch), redraw (the redraw under way: enabled, frames, totalFrames, timedOut), last (the last set on it), redrawsDone, redrawsTimedOut. set (index required; at least one field, or redraw true): customize ({name: byte} or the 26 bytes), gear ({slot: [id, variant] or [id, variant, stain0, stain1]}), weapons ({MainHand or OffHand: [id, type, variant] or [id, type, variant, stain0, stain1]}), glasses ([first, second]), hatHidden, visorToggled, weaponHidden, vieraEarsHidden (true or false), modelId, alpha (0 to 1), redraw (true: redraw even when in place would do, for p7-map open check 2), frames (the redraw's wait, default 150, at most 600). The look drawn now with those fields; Brio's sanitizer runs only when the set asks for Race, Sex, Tribe, BodyType or TailShape (a tribe fits its race, both sexes for every race, body types per tribe and sex: Normal 1 everywhere, Old 3 and Young 4 for Midlanders, Elezen and Au Ra, Young for Miqo'te women; Viera ears 1 to 4): a part not asked for is made to fit (fitted), one asked for that doesn't fit is refused. Plan: a change of Race, Sex, BodyType, Tribe, Face or modelId, or any customize or gear on a non-human draw object, redraws; the other customize bytes go in place by Human.UpdateDrawData (equipment skipped; refused by the game: the redraw instead), gear by SetEquipmentSlotModel (its answer per slot), weapons by LoadWeapon, glasses by SetGlasses, hat by HideHeadgear, visor by SetVisor, weaponHidden by HideWeapons, vieraEarsHidden by HideVieraEars, alpha by the field. A redraw writes the whole drawn look with the change into DrawData and the model id, then DisableDraw, waits at least 2 frames and for IsReadyToDraw (100 frames at most, then enables anyway), EnableDraw, and once the new draw object is there sets the toggles that read otherwise. The first touch of an actor takes its baseline (both reads). Replies with message, outcome (changed, fitted, redrawCause, path, updateDrawData, gear: setEquipmentSlotModel per slot, redrawing), drawObjectBefore, drawObjectAfter, redrawFrames, redrawFinished, redraw, look and dataDiffers after. probe (read-only; index; frames, default 10, at most 300): the read once a frame (drawObject, renderFlags, human, look, dataDiffers): frames, framesRead, first, last, changes (frame and the keys that changed, or gone and back). restore_check (exit: unload, the default, an unload in GPose: the touched parts put back, in place where the plan allows, else DrawData's changed parts as first read and Penumbra's RedrawObject when Penumbra is there; unload_no_penumbra: DisableDraw and EnableDraw back to back instead; gpose, GPose's end: every baseline and redraw forgotten with no game call, since the game takes the GPose actors down; frames to wait after, default 30, at most 300): every baseline's actor read, the exit path run on them all (here our spawns too; GPose's end and an unload leave theirs to the delete; an actor no longer at its address is left), then read again: per actor path, drawnWritten, dataWritten, touched, dataChanged, drawObjectBefore and After, drawnMismatch (touched parts that don't read as first drawn), dataMismatch (DrawData parts changed that don't read as first found), firstDrawn, firstData, before, after, afterData; baselinesLeft and redrawsLeft. The exit path ends the baselines. On GPose's end and on unload (not while the game shuts down) the same exit runs for every actor changed but our spawns; a zone change and logout forget the baselines and redraws with no game call; an actor that goes is forgotten, enabled first if a redraw had disabled it. P7.2, the redraw override: a set that redraws registers the parts it changed (customize bytes, gear slots with dyes, weapons, modelId) in the override table for that actor (index and address, 200 to 439 only); a later set updates the parts the table holds. Two hooks, made off and on only while the table holds an entry: Character enable draw (ClientStructs Character vtable vf 12) notes which table actor is being drawn, matched by index and address on the framework thread; Character base create (ClientStructs CharacterBase.Create) then writes the entry's modelId, customize bytes and gear over the create call's arguments, once per enable draw, the head left as the game passed it where that isn't DrawData's head; weapons are listed, not replayed (the create call doesn't carry them). Every exit empties the table first (hooks off), an actor that goes leaves it. A set whose customize has no face or hair model file for its tribe and sex (chara/human/c{id}/obj/face/f{face}/model/..._fac.mdl, or the face 100 above it below 100; .../hair/h{hair}/model/..._hir.mdl) is refused when it asks for Race, Sex, Tribe, Face or Hairstyle (model id 0 only). get adds override (this actor's entry or null) and overrideHooks (on, problem, create and enableDraw: state, source, offset, totalCalls, callsLastFrame, maxCallsPerFrame, lastThreadId, lastCallOnFrameworkThread, offThreadCalls, errors; enableDrawsMatched, replays, replaysChangingTheGame, furtherCreates, missingArguments, offThread, last: index, written, differed, headYielded). override (read-only): entries (index, address, fields, replayed, customize, gear, weapons, modelId: the parts held) and hooks as overrideHooks. revert (index required; frames as set; P7.3, the Appearance tab's Revert): the actor back to its first-touch look, in GPose, only while the baseline's actor (index and address) is the tracked one there: its override entry dropped first, then the touched parts in place where the plan allows, else DrawData as first read and a redraw as a set's (no sanitizer or file check); the baseline is forgotten. Replies as set. quick (index and state required; frames as set; P7.4, the Appearance tab's quick gear states, Brio's, for this actor in this GPose; nothing reaches the server): one set of exactly the state's parts on the look drawn now: none (every gear slot 0, the weapons Emperor's: MainHand [301, 31, 1], OffHand [351, 31, 1], both glasses 0), smallclothes (Head to Feet [9903, 1], the accessories 0, the Emperor's weapons, glasses 0), invisible (Head and Body [6121, 12], Hands, Legs, Feet [279, 1], the accessories [53, 1], glasses 0; the weapons left), emperors (Head to Feet [279, 1], the accessories [53, 1], the Emperor's weapons, glasses 0); stains 0. Replies as set. P7.5, held values (p7-map decisions 6 and 9; no hook): tints, wetness and shader colours set on a GPose actor are written again every framework tick while set, after the redraws step and before the game's update, only where the tick reads them changed; each held field keeps the value first found on its draw object, and a new draw object (a redraw, a weapon change) has its own value taken as the first found before ours is written on it. Fields by name (values: {field: value}; a number for one component, an array for more): extended: CharacterTint, MainHandTint, OffHandTint ([r, g, b, w]: ClientStructs' CharacterBase.Tint on the body and on each weapon's draw object, w the amount), WeatherWetness, SwimmingWetness, WetnessDepth, ForcedWetness (CharacterBase's fields of those names; Brio's Wetness is SwimmingWetness); shader, through Human.CustomizeParameterTypedCBuffer's buffer (TryGetBuffer, no upload asked for) by ClientStructs' CustomizeParameter fields: SkinColor ([r, g, b], SkinColor.XYZ), MuscleTone (SkinColor.W), LipColor ([r, g, b, a], LipColor), HairColor (MainColor), HighlightsColor (MeshColor), LeftEyeColor (LeftColor, +0x40, XYZ), RightEyeColor (RightColor, +0x50, XYZ; Brio has the two eyes swapped), FeatureColor (OptionColor); each field writes only its own components. extended_get and shader_get (read-only; index, default your GPose copy): writable, refused, entryAddress, drawObjects (body, mainHand, offHand), fields (per field: source, readable, value as read now, display for a shader colour: the square root per component as the editor shows it, Brio's transform with the sign kept; held: value, first, firstObject, rewrites: ticks that found it changed and wrote it again, for p7-map open checks 4 and 5), actorsHeld, rewritesTotal; extended_get adds alpha and modelId. extended_set and shader_set (index required): values (the group's fields only; shader colours as stored, or with display true as the editor shows them); extended_set also takes alpha (0 to 1) and modelId (redraws; a non-zero id allowed, p7-map open check 6), set through the same setter as set after the held values; every held value is checked first (finite, its draw object there: a weapon tint needs that weapon drawn, a shader colour a human with its buffer) and nothing is written when one fails. Waits two frames (or the model id's redraw, frames as set) and replies as the get with outcome and redrawFrames. extended_release and shader_release (index required; fields: [names], default the whole group): each field's first-found value put back once, only on the draw object it was found on, then no longer held. The exit paths: an unload in GPose puts every held field back the same way (our spawns left to their delete); GPose's end, a zone change, logout and an actor going forget them with no game call; restore_check runs the held exit first and adds held (index, address, path, written) and heldLeft. The Appearance tab's Revert lets go of every held field of the actor too. P7.6, the NPC library (npc_list and npc_apply: nothing persisted, no plugin IPC): battle NPCs (BNpcBase rows with a model, their BNpcCustomize bytes and NpcEquip row, named through LuminaSupplemental's BNpcLink list, else B:row), event NPCs (ENpcBase rows whose ENpcResident row has a map, Ktisis's filter: their customize columns, their NpcEquip row with their own equipment columns over it, a non-zero model replacing the slot's with dyes 0, non-zero dyes replacing the slot's; named by ENpcResident, else E:row), minions and ornaments (their model alone), mounts (their model and the Mount row's EquipHead, EquipBody, EquipLeg and EquipFoot as Head, Body, Legs and Feet, each the id in the low 16 bits and the variant above, dyes 0, every other slot empty, even when all four are 0). Customize all 0 or gear all 0 (but a mount's) counts as none. The list keeps one entry per kind, name and look. npc_list (read-only; search: name, row id or model id, case ignored; kind: battle, event, mount, minion, ornament or all, default all; limit, default 50, at most 500): rows (every row read), listed (after de-duplication), battleNamed, problem, matched, entries (kind, id, name, named, modelId, icon, customize, gear, weapons: whether the NPC has them). npc_apply (index, kind and id required, the row looked up among every row; mode: all (default), customize (hair, face, body), equipment, or part names joined by commas: gear (Head to Feet), accessories (Ears to LFinger), weapons, hair (Hairstyle, Highlights, HairColor, HighlightsColor), face (Face, EyeColorRight, EyeColorLeft, FacialFeatures, TattooColor, Eyebrows, EyeShape, Nose, Jaw, Mouth, LipColorFurPattern, FacePaint, FacePaintColor), body (Height, SkinColor, MuscleMass, TailShape, BustSize and modelId); Race, Sex, BodyType and Tribe with face or body; frames as set): one set through the setter asking for exactly the parts taken that the NPC has (a model id change redraws and goes into the override table as set's do; the sanitizer and face and hair checks judge the customize asked for, so an NPC whose body type or ears no player tribe allows is refused); refused when it has none of them. Replies as set, with npc (kind, id, name, modelId), parts and asked. npc_spawn (kind and id required, as npc_apply; wait, default true; frames): the NPC as its own actor, as the Actors + menu's Minion, Monster (battle), NPC (event), Mount and Ornament pickers spawn it: a copy of your GPose character with the New actor position option, given your Penumbra collection as every spawn is (instantpose_actors spawn), without your Glamourer state and Customize+ profile, named in the list after the NPC (its name, or with ' 2', ' 3' and on when another actor's list name has it; the game object keeps its Pose N name), and once it has settled every part the NPC has (model id, and customize, gear and weapons where it has them) applied as chara_spawn applies a file, with a redraw so they go into the override table; a part the NPC doesn't have stays yours, and a look the setter refuses leaves the spawn a copy of you. Replies with index, name (the list's), gameName, npc (kind, id, name, modelId), spawned, waiting, applied, problem, outcome, asked and actor (as get). P7.7, .chara files (Anamnesis's JSON, which Brio and Ktisis read and write; the Appearance tab's File section): read with keys by Anamnesis's names (Race, Gender, Age, Height, Tribe, Head, Hair, EnableHighlights, Skintone, REyeColor, HairTone, Highlights, FacialFeatures, LimbalEyes, Eyebrows, LEyeColor, Eyes, Nose, Jaw, Mouth, LipsToneFurPattern, EarMuscleTailSize, TailEarsType, Bust, FacePaint, FacePaintColor; HeadGear, Body, Hands, Legs, Feet, Ears, Neck, Wrists, RightRing, LeftRing as {ModelBase, ModelVariant, DyeId, DyeId2}; MainHand and OffHand as {ModelSet, ModelBase, ModelVariant, DyeId, DyeId2}; Glasses as {GlassesId} or a bare number; ModelType; Transparency; Brio's shader colours as 'x, y, z' strings: SkinColor, MouthColor, HairColor, HairHighlight, RightEyeColor (to LeftEyeColor, +0x40), LeftEyeColor (to RightEyeColor), LimbalRingColor, with MuscleTone), enums as names (Ktisis's spellings too) or numbers, a key missing or null left out. Refused: over 16 MB, a repeated key, race and model both 0, a number outside its field's range, an unknown name, a non-finite number. Race 0 (a monster model) has no customize or colours. Modes as npc_apply's; the colours go with hair (hair, highlights), face (lips, eyes, feature) and body (skin, muscle tone); transparency and model id with body; the first glasses with accessories, only when the file has a Glasses key (missing: the actor's glasses stay). chara_read (read-only; path): readable, problem, nickname, present (the parts the file has), modelId, look (only the present parts mean anything), colours (as stored). chara_apply (index, path required; mode; frames as set): one set asking for the parts taken that the file has, then its colours held (after the redraw ends when it redraws); replies as set (message only when the file gave colours alone) with parts, asked, colours (shader_get's fields) and problem. chara_export (index, path required): the drawn look (customize, gear, weapons, the first glasses, model id, transparency; every shader colour when one is held on the actor) written as a .chara file, refused unless path lies under the system temp folder; replies as chara_read on the file written, with path and bytes. chara_spawn (path required; mode; wait, default true; frames): a copy of your GPose character spawned with the New actor options, the file applied once the spawn has settled, with a redraw so every part taken goes into the override table and a later redraw keeps it; replies with spawned, waiting, applied, problem (the file didn't go on: the spawn stays a copy of you), outcome, parts, asked and actor (as get). P7.8, the plugin panels and the route (the Appearance tab's Plugins section; on 200 to 439 only, in GPose): on our spawns a Penumbra collection (a saved individual assignment on the spawn's name, recorded in SpawnAssignments, put back at its delete, then Penumbra's RedrawObject 2 frames later), a Glamourer design and a Customize+ profile (a temporary one), undone with the spawn; on any other actor, 201 included (which is you to the three plugins), no Penumbra change (refused: only a saved assignment on the player's name would do), a Glamourer design (ApplyDesign with Once, Equipment and Customization, no lock) and a Customize+ temporary profile, each recorded per plugin and player name with what puts it back: Glamourer's state read just before the first change (GetStateBase64), applied again (ApplyState, Once, no lock) by index while an actor changed is still the same one there, else by the player's name (ApplyStateName, existing states only); the temporary profile removed by its id. Put back newest first, each once, on GPose's end, an unload (not while the game shuts down), a zone change, logout, when the record's last actor goes, or by links_revert; a plugin gone or changed is a warning. The route: memory (default) or plugins; on plugins set's (and the Gear section's) hatHidden, visorToggled, weaponHidden and vieraEarsHidden go to Glamourer's SetMetaState (HatState, VisorState, WeaponState, EarState; Once, no lock), recorded as a design is, and every other field stays on memory. Switching to plugins is refused without Glamourer, for an actor Glamourer can't tie to a player, and while the actor has a baseline or a redraw of Instant Pose's (Revert first); back to memory while Glamourer holds toggles the route sent (links_revert first). links_get (read-only; index, default your GPose copy; no call that makes a plugin state): writable, refused, penumbra, glamourer, customizePlus (each available), spawn (collection, design, profile on our spawn), identity (name, you), route, records (this actor's: plugin, identity, you, picked, toggles, order), allRecords (every record: plugin, identity, actors), pendingRedraws, capabilities (edit, where, why). links_set (index and plugin required: collection, design or profile; pick: the item's name or id, or none for back to before; a collection only the test collection MCPTest): the panel's pick, then 2 frames; replies with message and links_get's fields. links_revert (index required; plugin: glamourer or customizeplus, default both): this actor's records put back; replies as links_set. route_set (index and route required: memory or plugins): replies as links_set. P7.9, MCDF files (Mare's character data format; the Appearance tab's File section; on Instant Pose's spawns only): one LZ4 legacy stream holding MCDF, version 1, an int32 header length (at most 16 MB), the JSON header (Description, GlamourerData, CustomizePlusData base64, ManipulationData, Files with GamePaths, Length and Hash, FileSwaps with GamePaths and FileSwapPath), then each file's bytes. Refused whole, with the reason: another mark or version, a header length that isn't positive or is over the cap, a file ending inside the header or a file's bytes, a field of the wrong type, more than 20000 files or swaps or 1000 game paths in one, a negative length, one file over 1 GB or all over 8 GB, a hash that isn't 40 or 64 hex digits, a game path or swap target that is empty, over 260 characters, has a character outside printable ASCII, a backslash, a colon, one of * ? \" < > |, a leading slash, an empty, '.' or '..' folder; Customize+ data that isn't base64 of UTF-8. Game paths are lower-cased; a later swap replaces an earlier redirect. The files are written under the system temp folder's InstantPose\\<process id>-<start time>\\mcdf-temp (each game process its own), one folder per import, each file by its position, never by its hash; the folder is emptied at load and unload. mcdf_read (read-only; path): readable, problem, description, glamourer, customizePlus, manipulations, files, paths, swaps, bytes, trailing (bytes after the last file). mcdf_apply (index and path required; frames, default 150): the file read and extracted, then on our spawn (any other actor refused, and a spawn not drawn yet or that Penumbra ties to another object): a Penumbra temporary collection 'Pose N MCDF' (identity InstantPose) with the files and swaps as the temporary mod 'InstantPose MCDF files' and the meta string as 'InstantPose MCDF meta' (priority 0), assigned with forceAssignment over the spawn's own Pose N assignment (kept, put back at the delete), the file's Glamourer state applied without the Lock flag (Equipment and Customization), its Customize+ profile as a temporary one only when the file has one, then Penumbra's RedrawObject 2 frames later; a file already on the spawn goes first. The temporary collection and folder are kept while the spawn lives and removed by the collection's id at its delete, its going by itself, GPose's end and the unload. Replies with applied, problem (Penumbra's raw codes), file (mcdf_read's summary), spawn (with mcdf: source, collection, folder, folderExists), pendingRedraws and importFolders. mcdf_spawn (path required; wait, default true; frames): a copy of your GPose character spawned with the New actor options without your Glamourer state and Customize+ profile, the file put on once it has settled; replies as mcdf_apply with waiting. A refused action replies with error.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "set", "revert", "quick", "probe", "restore_check", "override", "extended_get", "extended_set", "extended_release", "shader_get", "shader_set", "shader_release", "npc_list", "npc_apply", "npc_spawn", "chara_read", "chara_apply", "chara_export", "chara_spawn", "links_get", "links_set", "links_revert", "route_set", "mcdf_read", "mcdf_apply", "mcdf_spawn"], "description": "Default get." },
              "index": { "type": "integer", "description": "The actor's object index (200 to 439). get, probe, extended_get and shader_get: default your GPose copy; the others: required." },
              "search": { "type": "string", "description": "npc_list: name, row id or model id (case ignored). Default: every NPC." },
              "kind": { "type": "string", "enum": ["battle", "event", "mount", "minion", "ornament", "all"], "description": "npc_list: the kind to list, or all (the default). npc_apply and npc_spawn: the NPC's kind, required: battle, event, mount, minion or ornament (all is refused there)." },
              "limit": { "type": "integer", "description": "npc_list: entries to return, default 50, at most 500." },
              "id": { "type": "integer", "description": "npc_apply and npc_spawn: the NPC's row id in its kind's sheet." },
              "mode": { "type": "string", "description": "npc_apply, chara_apply and chara_spawn: all (default), customize, equipment, or part names joined by commas (gear, accessories, weapons, hair, face, body)." },
              "path": { "type": "string", "description": "chara_read, chara_apply, chara_spawn: the .chara file's full path. chara_export: where to write it, under the system temp folder only. mcdf_read, mcdf_apply, mcdf_spawn: the MCDF file's full path." },
              "wait": { "type": "boolean", "description": "chara_spawn, npc_spawn and mcdf_spawn: wait for the spawn to settle and the file or NPC to go on (default true)." },
              "values": { "type": "object", "description": "extended_set and shader_set: {field: number or [components]} by the field names above." },
              "display": { "type": "boolean", "description": "shader_set: the colours are given as the editor shows them (square roots), stored squared. Default false: as stored." },
              "fields": { "type": "array", "items": { "type": "string" }, "description": "extended_release and shader_release: the fields to let go. Default the whole group." },
              "state": { "type": "string", "enum": ["none", "smallclothes", "invisible", "emperors"], "description": "quick: the quick gear state." },
              "customize": { "type": ["object", "array"], "description": "set: {name: byte} by the names above, or the 26 bytes." },
              "gear": { "type": "object", "description": "set: {slot: [id, variant] or [id, variant, stain0, stain1]}." },
              "weapons": { "type": "object", "description": "set: {MainHand or OffHand: [id, type, variant] or [id, type, variant, stain0, stain1]}." },
              "glasses": { "type": "array", "items": { "type": "integer" }, "description": "set: [first, second], Glasses sheet rows (0 for none)." },
              "hatHidden": { "type": "boolean", "description": "set: the hat hidden." },
              "visorToggled": { "type": "boolean", "description": "set: the visor toggled." },
              "weaponHidden": { "type": "boolean", "description": "set: the weapons hidden." },
              "vieraEarsHidden": { "type": "boolean", "description": "set: the Viera ears hidden (DrawData.HideVieraEars)." },
              "modelId": { "type": "integer", "description": "set: the model id (ModelCharaId; 0 for a player race); redraws." },
              "alpha": { "type": "number", "description": "set: the alpha, 0 to 1." },
              "redraw": { "type": "boolean", "description": "set: redraw even when the change could go in place (default false)." },
              "plugin": { "type": "string", "enum": ["collection", "design", "profile", "glamourer", "customizeplus"], "description": "links_set: collection, design or profile. links_revert: glamourer or customizeplus (default both)." },
              "pick": { "type": "string", "description": "links_set: the collection's, design's or profile's name or id, or none for back to before." },
              "route": { "type": "string", "enum": ["memory", "plugins"], "description": "route_set: where the actor's look edits go." },
              "exit": { "type": "string", "enum": ["gpose", "unload", "unload_no_penumbra"], "description": "restore_check: which exit path to run. Default unload." },
              "frames": { "type": "integer", "description": "set, revert, quick, extended_set, npc_apply, npc_spawn, chara_apply and chara_spawn: frames to wait for the redraw (default 150). probe: frames to read (default 10). restore_check: frames to wait after the exit (default 30)." } } } },
          { "name": "instantpose_refs",
            "description": "Reference images (P7.10, the header's Reference images button; Brio's windows, kept for the session only: nothing is saved and no setting is added). Each image is its own borderless ImGui window over the game showing a picture loaded through Dalamud's texture provider (CreateFromImageAsync on the file's bytes, read off the framework thread), fitted inside the window at zoom 1, then zoomed, panned and turned about its centre. refs_list (read-only, default): gposing, maxOpen (16), maxBytes (64 MB), extensions (the formats taken: the texture provider's image decoders and .tex), problem (the last refusal or failed load, one line each), images (id, path, name, loading, width and height (null while loading), zoom (0.1 to 5), opacity (0.1 to 1), rotation (degrees, clockwise, 0 to 360), pan [x, y] (pixels from the window's centre), locked, area (the box around the person pose from picture reads, [x1, y1, x2, y2] as fractions of the picture as shown, null for the whole picture)). refs_open (path; GPose only): checks the file (GPose, fewer than 16 open, an extension listed, there, not empty, at most 64 MB; refused as error with the reason), then loads it and waits for the load (frames, default 300, at most 1200): a failed load comes back as error with the texture provider's reason and the image is gone; replies as refs_list with image (the new one) and waited (frames). refs_set (id required; zoom, opacity, rotation in degrees, locked, area; at least one): a number is clamped to its range (rotation wrapped), a value that isn't a finite number is refused; locked makes the window click-through, unmovable and unresizable (unlocked again only here or from the Reference images button). refs_close (id, or all true): the window closed and its texture disposed (a load still running is cancelled and its texture disposed when it arrives). Every image is closed and its texture disposed when GPose ends and on unload. A refused action replies with error.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["refs_list", "refs_open", "refs_set", "refs_close"], "description": "Default refs_list." },
              "path": { "type": "string", "description": "refs_open: the picture's full path." },
              "frames": { "type": "integer", "description": "refs_open: frames to wait for the load, default 300, at most 1200." },
              "id": { "type": "integer", "description": "refs_set, refs_close: the image's id, as refs_list gives it." },
              "all": { "type": "boolean", "description": "refs_close: close every image." },
              "zoom": { "type": "number", "description": "refs_set: 0.1 to 5." },
              "opacity": { "type": "number", "description": "refs_set: 0.1 to 1." },
              "rotation": { "type": "number", "description": "refs_set: degrees, clockwise on screen, wrapped into 0 to 360." },
              "locked": { "type": "boolean", "description": "refs_set: click-through and unmovable (true) or not." },
              "area": { "type": "array", "items": { "type": "number" }, "description": "refs_set: the box, [x1, y1, x2, y2] as fractions of the picture as shown (after rotation, when both are given); [] removes it." } } } },
          { "name": "instantpose_scene",
            "description": "Scene capture and save (P8.2, the Scene menu's Save as). capture (read-only, default): reads the live session as Save scene does (your GPose character 201 as You and Instant Pose's settled spawns; props, lights, cameras but the default one, the environment when it holds anything; positions in the frame of 201's grounded spot and yaw), waiting up to 30 frames for the saved actors' pose copies, and writes nothing to the game, a plugin or a file. Glamourer's state is read only off a settled spawn of ours that Glamourer ties to its own Pose name, never off 201 or another actor. Replies: captured, problem (why nothing was captured: 201 not tracked or not drawn), summary, territory, map, actors (name as saved: the rename, else Actor N, never a game name; you, spot and yaw in the frame, model, pose bone count, look, hidden, links with collection, design and profile names, glamourer present, mcdf name and size), props, lights, cameras, environment, leftOut (each part left out with why: other plugins' and the game's actors, spawns still drawing, parts a check refuses, links not kept) and bytes (the scene JSON's size). save (path): the same capture, written to path, which must be a .ipscene under the system temp folder; written whole (a temp file moved over it) only once the bytes read back with nothing left out; replies as capture with path, bytes and readBack (problem, leftOut, actors). read (read-only, P9.4; path, picks): reads the .ipscene at path (under the system temp folder only) and loads nothing; replies path, actors (count), leftOut and mcdfs: each spawn with an MCDF as a load with these picks would find it (id, name, mcdf and size as saved, status Found (beside the scene with the saved size), Missing, WrongSize, Picked (a picked file that is there, read whatever its name and size; note says when its size differs) or Ignored (picked \"\" and nothing beside the scene), path (the file a load reads, or null), problem (why none: the spawn takes its .chara look), note, pick). load (P8.3a; path, parts, replace, where, picks, wait, frames): reads the .ipscene at path (under the system temp folder only) and runs the staged loader in GPose: Replacing (replace only: deletes Instant Pose's own spawns, props, lights and cameras, never the default camera, nothing else), Spawning (each saved actor but You cloned from 201, then placed once settled), Linking (Penumbra collection, Glamourer state or design, Customize+ profile, MCDF, all onto the new spawns only, never onto 201), Looking (.chara looks; You's only with the YourLook part), Posing (poses and model transforms), Placing (props, lights, cameras with orbit remapped to the new actors, environment); each stage waits for redraws with a frame cap. With wait (default true) it waits until the load ends, at most frames (default 6000). An MCDF picked in picks is read before the one beside the scene. Replies: stage, running, stageFrames, actors (index, address), stages (stage, frames), done, leftOut (with why), warning (a load Here in another territory), problem, path, waited, mcdfs (as read replies them, checked before the load). status (read-only): the same reply for the load under way or the last one. cancel: stops a load between stages, leaving what is done in place; replies cancelled and report. restore_check (frames): stops any load, runs the exit path of what a load puts in (spawns, props, lights, cameras, looks, links, model transforms, MCDF folders) and replies the counts before and after. library (P8.5; op, path, name, replace): the scene library, whose test files go only into its test folder (SceneLibrary-Test in the plugin's configuration folder, testRoot), never into the user's scene folders. op list (default, read-only): the user's scene folders (roots), the autosave folder, current (the scene the Scene menu's Save writes over: the one opened or saved last, never an autosave's), and the .ipscene files of the test folder or of path (a folder in the scene library) newest first, each with name, path, folder, added, picture and scene (an autosave folder's scene file). op save (name, replace): the scene captured as capture does and written under name into the test folder, the name checked as the library's Save as checks it (as a pose name; a name already there is refused without replace); replies as capture with path and testRoot; the scene Save writes over is left as it was. op clear: the test folder deleted. instantpose_library autosave_list says which autosave folders hold scene.ipscene, the scene the autosave writes beside its poses (none while a scene loads).",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["capture", "save", "read", "load", "status", "cancel", "restore_check", "library"], "description": "Default capture." },
              "op": { "type": "string", "enum": ["list", "save", "clear"], "description": "library: default list." },
              "name": { "type": "string", "description": "library save: the scene's name, without .ipscene." },
              "path": { "type": "string", "description": "save, read and load: the .ipscene file's full path, under the system temp folder only. library list: a folder in the scene library (default the test folder)." },
              "picks": { "type": "object", "additionalProperties": { "type": "string" }, "description": "read and load: MCDF picks, scene actor (its id, or its saved name when unique among the spawns with an MCDF) to an MCDF file's full path (a .mcdf under the system temp folder, as the scene file is), or \"\" to ignore it (the spawn takes its .chara look)." },
              "parts": { "type": "array", "items": { "type": "string", "enum": ["Actors", "Looks", "YourLook", "Links", "Poses", "Props", "Lights", "Cameras", "Environment", "All"] }, "description": "load: the parts to load; default all but YourLook." },
              "replace": { "type": "boolean", "description": "load: delete Instant Pose's own spawns, props, lights and cameras first, never the default camera (default false: keep). library save: write over a test scene of that name." },
              "where": { "type": "string", "enum": ["here", "saved"], "description": "load: here (default; relative to 201) or saved (the saved world spots, same territory only)." },
              "wait": { "type": "boolean", "description": "load: wait until the load ends (default true)." },
              "frames": { "type": "integer", "description": "load: at most this many frames waited (default 6000); restore_check: frames waited after (default 30)." } } } },
          { "name": "instantpose_group",
            "description": "Group poses (.ipgroup): state (read-only, default) says whether a save or a load can run, what the last did, and each GPose actor's shown position, rotation and draw offset. save writes the poses, expressions and relative places of actors (object indexes, the first is the centre; 2 to 8) to path and reads it back. read reports a file. load puts it on actors in that order as one undo step for all of them (undo it with instantpose_pose undo on any). Paths only under the system temp folder.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["state", "save", "read", "load"], "description": "Default state." },
              "path": { "type": "string", "description": "save, read, load: the .ipgroup file's full path, under the system temp folder." },
              "actors": { "type": "array", "items": { "type": "integer" }, "description": "save, load: object indexes, one for each person in order." },
              "move": { "type": "boolean", "description": "load: move the actors around the first one. Default true." },
              "expressions": { "type": "boolean", "description": "load: take the faces. Default true." } } } },
          { "name": "instantpose_ipc",
            "description": "Instant Pose's own IPC (P8.6), for other plugins: functions InstantPose.ApiVersion () -> (int, int) = (1, 0), IsReady () -> bool, InGPose () -> bool, GetPoseJson (int index) -> (int code, string reason, string? json), LoadPoseJson (int index, string json, int parts: 1 rotation, 2 position, 4 scale) -> (int code, string reason), ResetPose (int index) -> (code, reason) (bone edits and model transform override, one undo step), GetModelTransform (int index) -> (code, reason, Vector3 position, Quaternion rotation, Vector3 scale), SetModelTransform (int index, Vector3, Quaternion, Vector3) -> (code, reason); events Initialized, Disposed, PosingChanged (bool inGPose). Codes: 0 Ok, 1 Disabled, 2 NotReady, 3 IndexRefused (below 200 or above 439), 4 NotInGPose, 5 NotTracked, 6 Busy (a drag, a typed value, an import preview waiting to begin, a model edit, a scene load: refused, never cancelled; an import's open preview is read as it shows and kept as its own undo step before a change), 7 InvalidArgument, 8 InvalidJson, 9 NotCopiedYet (the call put a watch on the actor's partials: call again a frame later), 10 Failed, 11 Timeout. Every change is one undo step, or none when nothing changed. list (read-only, default): the switch (allowed), whether the gates are registered, each gate's hasFunction as another plugin sees it, the actors the IPC watches, the codes, and the events this tool heard (initialized, disposed, posingChanged, lastPosing). call (gate, index default your GPose copy (usually 201), json for LoadPoseJson as text or an object, parts as a number or names default all three, position, rotation [x, y, z, w] and scale for SetModelTransform, include_json for GetPoseJson): invokes the gate through GetIpcSubscriber as another plugin would (GetPoseJson and LoadPoseJson sent again two frames later while they answer 9, up to 5 attempts, replied as attempts), from the bridge's worker thread (the gate hops to the framework thread), or from the framework thread with on_framework; replies code, codeName, reason, the result (bytes and bones of the JSON, the transform), notRegistered when the gate isn't registered, and the actor's undo count, edit count and model override before and after. allow (enabled): the Settings window's switch, under the settings hold (release_settings puts it back); off sends Disposed and unregisters the functions, on registers them and sends Initialized; replies as list two frames later. plugins (read-only, P8.7a): Penumbra's, Glamourer's and Customize+'s status (loaded and version by internal name, whether the IPC answers at a supported version, kept 1 s; allowed; last refusal by its switch, with its time; the Settings window's text), Brio's and Ktisis's presence, Ktisis's IsPosing (read at most once a second, only while loaded), and the main window's banner (text, warning) or null. allow_plugin (plugin, enabled): one of the three Allow switches, under the settings hold (release_settings puts it back); off refuses new calls to the plugin (applies, links, spawns' copied look and collection), never a put back; replies as plugins.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["list", "call", "allow", "plugins", "allow_plugin"], "description": "Default list." },
              "plugin": { "type": "string", "enum": ["penumbra", "glamourer", "customizeplus"], "description": "allow_plugin: the plugin whose Allow switch is set." },
              "gate": { "type": "string", "enum": ["ApiVersion", "IsReady", "InGPose", "GetPoseJson", "LoadPoseJson", "ResetPose", "GetModelTransform", "SetModelTransform"], "description": "call: the function gate, with or without InstantPose." },
              "index": { "type": "integer", "description": "call: the object index sent. Default your GPose copy (usually 201)." },
              "json": { "type": ["string", "object"], "description": "call LoadPoseJson: the pose file's JSON, as text or an object." },
              "parts": { "type": ["integer", "array"], "items": { "type": "string", "enum": ["rotation", "position", "scale"] }, "description": "call LoadPoseJson: a number sent as given, or names. Default 7 (all three)." },
              "position": { "type": "array", "items": { "type": "number" }, "description": "call SetModelTransform: world position [x, y, z]. Default zero." },
              "rotation": { "type": "array", "items": { "type": "number" }, "description": "call SetModelTransform: quaternion [x, y, z, w]. Default identity." },
              "scale": { "type": "array", "items": { "type": "number" }, "description": "call SetModelTransform: [x, y, z]. Default one." },
              "include_json": { "type": "boolean", "description": "call GetPoseJson: reply the JSON too. Default false." },
              "on_framework": { "type": "boolean", "description": "call: invoke from the framework thread rather than the bridge's worker. Default false." },
              "enabled": { "type": "boolean", "description": "allow and allow_plugin: the switch." } } } },
          { "name": "instantpose_expression",
            "description": "The pose editor's face expression sliders (Ktisis's 20, P9.8b) on the posed actor (index picks another; opens the main window). get (read-only, default): why they are off (no data for the race and sex, no Dawntrail face j_f_face, the face not read yet), raceSexId, the raw face byte and the face Blink's bones come from (the first one for a face byte the data doesn't list), the face partial, every weight by id (weights kept for another face read 0; storedFor says which), the sliders by priority with their pair and bone count, lastGesture and the undo and redo counts. set (id: a slider id or an array of them; pair adds each one's other side; weight 0 to 1): one slider drag through the editor's begin, move and end: the bones get delta(new) - delta(old), edits made since on the same bones stay, one undo step holding the weights (undo and redo through instantpose_ui move the sliders back). reset: every slider to 0, one undo step. A face import, a full import, the face reset, reset all and reset to reference on the face set the weights to 0 in their own step. set and reset wait for the writer to copy the face partial first.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "set", "reset"], "description": "Default get." },
              "index": { "type": "integer", "description": "The actor's object index. Default: the posed actor." },
              "id": { "type": ["string", "array"], "items": { "type": "string" }, "description": "set: the slider ids (BrowUpL ... LipPucker)." },
              "pair": { "type": "boolean", "description": "set: also move each slider's other side. Default false." },
              "weight": { "type": "number", "description": "set: the weight, clamped to 0 to 1." } } } },
          { "name": "instantpose_faces",
            "description": "The named expressions above the sliders, on the posed actor (index picks another). list (read-only): yours, the built-in ones and the favourites by id and name. get (read-only, default): why they are off, what the eyes and the mouth wear, combine, strength, how many bones hold a change. wear (name: a name, an id or none; mouth: for the mouth and cheeks, when combined), strength (value 0 to 1.5), combine (on), save (name: the whole face as it stands becomes one of yours and is worn, the sliders at 0) and delete (name): one undo step each but delete; the face's other edits stay. save and delete change only the unsaved copy, dropped by release_settings.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "list", "wear", "strength", "combine", "save", "delete"], "description": "Default get." },
              "index": { "type": "integer", "description": "The actor's object index. Default: the posed actor." },
              "name": { "type": "string", "description": "wear, save, delete: the expression." },
              "mouth": { "type": "boolean", "description": "wear: the mouth and cheeks. Default false." },
              "value": { "type": "number", "description": "strength: 0 to 1.5." },
              "on": { "type": "boolean", "description": "combine: on or off." } } } },
          { "name": "instantpose_imagepose",
            "description": "Pose from picture checks, both read-only (no import, no pose applied, no consent or download). probe (default): ONNX Runtime inside the game process; it makes its own runtime on the bridge's worker thread from models (a folder holding mhr-body.onnx), loading the plugin's own onnxruntime.dll by its full path first, runs the MHR body graph runs times on the parity fixture's fixed parameters (fixture: InstantPose.Tests\\Data\\ImagePoseFixture.json's full path) and disposes the runtime. Replies loaded (the module at the handle the runtime's imports resolve to), ours (true when that module is the one beside the plugin, the only onnxruntime.dll in the process, and runtimeVersion, asked through the imports, matches its fileVersion), fileVersion, runtimeVersion, modules (every onnxruntime.dll loaded in the process: Windows ships an older one in System32), onFrameworkThread (false), threads, describeMs (the native load), bodySessionMs, runMs (each run), maxDifference (metres, against the fixture's joints_3d from Python) and joints (70). picture: an open reference picture (name, default the first open one) read back through pose from picture's own readback (R8G8B8A8, longest side at most 1024, more with a small area set by instantpose_refs, which the estimate then reads as the feature does); replies name, rotation, width, height, dxgiFormat, pitch, rawBytes, readbackMs and means (the RGBA's byte mean per channel R, G, B, A); with models, a runtime of its own runs the whole chain on it as the feature does (the picture as shown, turned) but without the trunk calibration (the chest and head tipped back), as the fixture's bones were written, and replies estimateMs, notes and bones ({bone: [x, y, z, w]}); with fixture (ImagePoseFixture.json's full path), compares with its picture section (open InstantPose.Tests\\Data\\ImagePoseWide.png as the reference picture): fixtureSize, meansDifference, bonesNotInBoth, worstBone and worstBoneDegrees.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["probe", "picture"], "description": "Default probe." },
              "models": { "type": "string", "description": "The folder holding mhr-body.onnx (probe) or both model files (picture, optional)." },
              "fixture": { "type": "string", "description": "The parity fixture's full path (InstantPose.Tests\\Data\\ImagePoseFixture.json); optional for picture." },
              "name": { "type": "string", "description": "picture: the open reference picture's name. Default the first open one." },
              "runs": { "type": "integer", "description": "Body graph runs, 1 to 50. Default 5." } } } },
          { "name": "instantpose_effects",
            "description": "Native D3D11 Pre-UI post-processing effects (God rays, Bone-locked Bokeh DoF, and shared pipeline). Actions: get, set, off, trace, preset_list, preset_save, preset_apply, preset_delete.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "set", "off", "trace", "preset_list", "preset_save", "preset_apply", "preset_delete"], "description": "Default get." },
              "bypass": { "type": "boolean", "description": "set: temporarily bypass all effects." },
              "forcePresent": { "type": "boolean", "description": "set: diagnostic toggle to run pass at Present." },
              "request": { "type": "boolean", "description": "trace: capture the next frame's OMSetRenderTargets pass sequence." },
              "name": { "type": "string", "description": "preset_save/apply/delete: preset name." },
              "godrays": { "type": "object", "description": "set: God rays settings fields (or pass flat fields on root)." },
              "dof": { "type": "object", "description": "set: Bokeh DoF settings fields (enabled, focusMode, aperture, maxBlurRadius, etc.)." },
              "depthLight": { "type": "object", "description": "set: Depth lighting fields (enabled, aoEnabled, aoStrength, aoQuality, debugView, rimEnabled, etc.; aoMidFrame Off, Replace or Multiply is the debug prototype that writes the AO into the game's own AO texture before its lights read it). get reports them with aoMidFrameStatus {mode, frames, validated, mismatches, fellBack, gameAoWidth, gameAoHeight, gameAoFormat, latched, problem}." },
              "dropShadow": { "type": "object", "description": "set: Drop shadow fields (enabled, color [r,g,b] sRGB 0-1, opacity, angle degrees 0 right 90 down, distance, softness, outline (0-0.3; grows the shadow evenly around the actor, a crisp outline with distance and softness 0), margin, floorOffset metres, behindSubjectOnly, debugView Final or Matte). get reports them with boxCount (subject boxes the last tick resolved) and problem." } } } },
          { "name": "instantpose_still",
            "description": "High-quality still: many frames with the camera shifted a part of a pixel each, averaged and saved as a 16-bit PNG without the UI. Actions: get (read-only, default): state (Idle, Waiting for a still camera, Taking, Saving), taken, total, ended (how the last run ended), path, refusal and refusalRealDof (why a start is refused now, or null), unfrozen, focusMetres, hook, measured (loadsShifted; loadsCarried, second loads that already had the lens shift; loadsStale; viewKept/viewLost and shearKept/shearLost, whether the render camera still held the shift a frame later; gameAddedToShear), renderCamera {viewFromScene, shear} (both next to nothing outside a run: the camera is back), effects (the pre-UI hook's status). start (frames, settle, realDof, folder) starts a run and returns at once: ask get until state is Idle. stop ends it without saving.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["get", "start", "stop"], "description": "Default get." },
              "frames": { "type": "integer", "description": "start: 1 to 128. Default 16. Use 1 for an unshifted photo. All frame counts include active ReShade effects with the companion add-on." },
              "settle": { "type": "integer", "description": "start: frames to wait after each shift, 1 to 16. Default 2." },
              "realDof": { "type": "boolean", "description": "start: real depth of field from the Bokeh settings' focus and aperture. Default false." },
              "folder": { "type": "string", "description": "start: full path of the folder to save in. Default the one in Settings; give a scratch folder in tests." } } } },
          { "name": "instantpose_studio",
            "description": "Studio sets: a built-in layout of the plugin's own bg-format models (Resources/Studio/studio.json and files/) placed around your GPose character (object 201: its grounded drawn spot and its yaw) as world objects, BgObject.Create(path, \"\", null), the transform written at once with NotifyTransformChanged, destroyed by CleanupRender then Dtor(1); an address is touched only while the world's child list holds it with its virtual table and model handle unchanged. The files are served by a Penumbra temporary mod (InstantPose.Studio) on the Base (Default) collection, new paths under bg/ffxiv/zzz_instantpose/studio/ only, added before the pieces are made and removed after they are destroyed; while placed, every second, it follows a new Base collection and is added again after Penumbra's Initialized. Only names are taken, never a path. GPose only; removed when GPose ends, on a zone change and logout (guarded), and on unload. state (read-only, default): gposing, refusal (why place is refused now, or null), layout, modCollection, baseCollection, matchingLights, lights [{id, exists}], choices {group: option or null}, count, alive, loaded (model load state 7), drawn (draw state 3), failed (draw state 4), pieces: item, piece, variant, path, position, rotationDegrees, scale, game {address, made, inWorld, alive, modelLoadState, drawState, position}. list (read-only): the catalog: folder, problems, files, missing, pieces {name, default, variants, anchor}, groups {name, pieces, options}, layouts {name, description, items in game space relative to the subject}. place (layout) places it, removing a set placed; set_variant (group, option; no option = as in the set) makes the pieces it changes again at the new variant's path; lights (enabled) switches the matching lights (a spot light at each lit piece's emitter); clear removes the set; reload reads the catalog again from the plugin's Resources/Studio (removing a set placed). Each change waits two frames and replies as state with a message; a refused change replies with error.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["state", "list", "place", "set_variant", "lights", "clear", "reload"], "description": "Default state." },
              "layout": { "type": "string", "description": "place: the layout's name, as list gives it." },
              "group": { "type": "string", "description": "set_variant: the group's name, as list gives it." },
              "option": { "type": "string", "description": "set_variant: one of the group's options; leave out for the set's own variants." },
              "enabled": { "type": "boolean", "description": "lights: on or off." } } } },
          { "name": "instantpose_together",
            "description": "GPose Together's stand-ins (G3), testable on one client through a ghost member. Each other lobby member with a hello (no conflict, not refused) gets a stand-in while you are in GPose: an add_world clone of their overworld character (a player character at 1 to 199 with their name and home world, drawn), tried again a second later while none is found (not in view) or the clone is refused (failed), made again when it goes (GPose's end, a scene's Replace), deleted when the member leaves, the lobby closes or Together stops. While it stands, the overworld character is hidden locally (its draw object's visible flag, its weapons by each weapon slot's hide bit, never HideWeapons, put back to its own slots on show, and its ornament's visible flag, asserted again every tick) and shown again whenever the stand-in goes. A stand-in counts as theirs from its spawn on (never sent as yours), resolves for their poses and model transform only once Ready and Settled, and has GPose's motion freeze kept on every tick. Their last applied pose and model transform go again onto a stand-in made again. At a crowded spot the game copies nearby players into GPose itself (their overworld character loses its draw object, so no clone can be made): a member's copy there (a tracked GPose actor, not yours nor a spawn, whose Penumbra cutscene parent is their overworld character) is adopted instead, their clone deleted, looked for before each clone try and each second while a clone stands; it resolves once its freeze settles, goes back to the clone when it goes, and when it stops standing in while still there (the member leaves, a conflict, Together stops, a map by hand replaces it) its edits are forgotten, its model transform put back and its freeze taken off when it wasn't on at adoption. status (read-only, default): state, code, ghostLobby, you, controller, problem, members [{id, you, name, world, refused, conflict, standIn {state WaitingForGPose, NotInView, Cloning, Ready, Mapped, Adopted (text copy (N), and freezing until its freeze settles), Conflict or Failed, text, index, problem}}], hiddenSources, ghost {name, world, character, joined}, apply {pending, applied, failed, problem}. map (member, index 202 to 439 of a tracked GPose actor, or target auto): the member's stand-in by hand (frozen too, never deleted; no overworld character is hidden for it; refused onto a copy adopted for any member, and a map of the member elsewhere puts their adopted copy back first); auto goes back to the clone (a member on an adopted copy stays on it). ghost_start (index 1 to 199 of a player character, or name): leaves any lobby, makes a lobby on a relay in process (never the network) with you in it and a ghost member whose hello claims that character's name and home world. ghost_pose (path to a pose file, or json as text or an object): the ghost sends it as its character's whole pose (in model space, as a member's pose; 100 bones a payload). ghost_model (position [x, y, z] in the world, yaw degrees): the ghost sends its character's model transform. ghost_actor (name; path to a .chara file or index of a GPose actor for the look; player true to name it as a player character; actor to change one it made): the ghost makes a spawn of its own (G4b synced actors), replying with its id as actor; here it is cloned from your copy, named, dressed and frozen before it resolves (status remoteActors, stage Ready). ghost_pose and ghost_model with actor: for that spawn instead of the character. ghost_actor_delete (actor): the ghost deletes it. ghost_leave: the ghost leaves (you stay; its spawns stay, unposable). G5a: a member who leaves keeps their stand-in 30 s (standIn held, heldStandIns), and a hello naming the same character under a new member id takes it over with no new clone; a hello naming a character an older member names supersedes that member at once (superseded counts what it still sends). ghost_lock (obj: an actor id, env or fog; on, default true; heartbeat, default true, false to go silent): the ghost holds a soft lock, sent again every 2 s; a lock silent 5 s goes (status locks [{obj, holder, you, ageMs, silentMs}]). ghost_drop (linger, default true: the relay still lists it, half-open; false: the relay says it left; rejoin, default false): the ghost's connection drops without a close, rejoin bringing it straight back as a new member with the same character. ghost_rejoin: a dropped ghost comes back so. drop (code, default 4004; 1006 for a connection lost without a close; linger, default false): your own connection to the ghost lobby drops; the session reconnects (state Reconnecting, stateText reconnecting (try N, next in Xs), reconnect {tries, nextInMs, forMs, lost}), holding stand-ins and members' spawns, which stay unless not confirmed 10 s after the scene settles (heldActors); 4001 and 4003 close it instead. Status also gives stateText, note, swept (spawns of yours from before a reload that a snapshot brought, deleted everywhere). leave: you leave the lobby, a ghost lobby ending with its ghost. Animation sync: ghost_anim (body and overlay timeline ids, both 0 or left out to stop; speed, default 1; paused; time in seconds now, default 0; restart; actor for a spawn) tells what the ghost's Animation window plays, which plays on its stand-in here at the relay's stamp (status anims [{id, index, body, overlay, speed, paused, refusal, lastCorrectionMs, corrections}]; clock {offsetMs, ackSamples, frameSamples, lastAckAgeMs, rttMs, serverNowMs}). Every action replies as status, with message.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["status", "map", "ghost_start", "ghost_pose", "ghost_model", "ghost_actor", "ghost_actor_delete", "ghost_leave", "ghost_lock", "ghost_drop", "ghost_rejoin", "ghost_anim", "drop", "leave"], "description": "Default status." },
              "body": { "type": "integer", "description": "ghost_anim: the body clip's timeline id (0 for none)." },
              "overlay": { "type": "integer", "description": "ghost_anim: the overlay's timeline id (0 for none)." },
              "speed": { "type": "number", "description": "ghost_anim: playback speed, default 1." },
              "paused": { "type": "boolean", "description": "ghost_anim: paused." },
              "time": { "type": "number", "description": "ghost_anim: the clips' time in seconds now, default 0." },
              "restart": { "type": "boolean", "description": "ghost_anim: counts as a new play of the same clips." },
              "obj": { "type": "string", "description": "ghost_lock: the locked object, an actor's sync id, env or fog." },
              "on": { "type": "boolean", "description": "ghost_lock: take (default) or give back." },
              "heartbeat": { "type": "boolean", "description": "ghost_lock: sent again every 2 s (default); false leaves it silent, so it expires." },
              "linger": { "type": "boolean", "description": "ghost_drop: the relay still lists the ghost (default true). drop: the relay still lists your old member (default false)." },
              "rejoin": { "type": "boolean", "description": "ghost_drop: the ghost comes straight back as a new member with the same character." },
              "code": { "type": "integer", "description": "drop: the relay's close code (default 4004; 4001 and 4003 end the session; 1006 for a connection lost without a close)." },
              "member": { "type": "integer", "description": "map: the member id (status lists them)." },
              "index": { "type": "integer", "description": "map: the GPose actor's object index. ghost_start: the player character's object index (1 to 199). ghost_actor: the GPose actor whose look the spawn takes." },
              "target": { "type": "string", "description": "map: auto to go back to the automatic clone." },
              "name": { "type": "string", "description": "ghost_start: the player character's name, when no index is given. ghost_actor: the spawn's name." },
              "path": { "type": "string", "description": "ghost_pose: a pose file's full path. ghost_actor: a .chara file's full path for the look." },
              "json": { "type": ["string", "object"], "description": "ghost_pose: a pose file's JSON, as text or an object." },
              "position": { "type": "array", "items": { "type": "number" }, "description": "ghost_model: world position [x, y, z]." },
              "yaw": { "type": "number", "description": "ghost_model: degrees about the up axis. Default 0." },
              "actor": { "type": "string", "description": "ghost_pose, ghost_model, ghost_anim: the ghost's spawn to pose instead of its character. ghost_actor: the spawn to change. ghost_actor_delete: the spawn to delete." },
              "player": { "type": "boolean", "description": "ghost_actor: the name is a player character's (hidden under Hide player names)." } } } }
        ]
        """;

    private void Register()
    {
        try
        {
            pi.GetIpcSubscriber<string, string, object>("XivBridge.RegisterTools").InvokeAction(Owner, Tools);
            log.Debug("Registered the XIV Bridge test tools.");
        }
        catch (IpcNotReadyError)
        {
            // The bridge isn't loaded; XivBridge.Ready calls Register when it is.
        }
        catch (Exception error)
        {
            log.Warning(error, "Could not register the XIV Bridge test tools.");
        }
    }

    private string Invoke(string tool, string argumentsJson)
    {
        if (!tools.TryGetValue(tool, out var run))
            throw new ArgumentException($"Instant Pose has no test tool '{tool}'.");
        var arguments = (string.IsNullOrWhiteSpace(argumentsJson) ? null : JsonNode.Parse(argumentsJson)) as JsonObject ?? new JsonObject();
        try
        {
            if (TakesHold(tool, String(arguments, "action")))
                OnFramework(settings.Take);
            return run(arguments)?.ToJsonString(JsonOptions) ?? "null";
        }
        catch (Exception error)
        {
            // Dalamud's IPC hands the bridge a TargetInvocationException whose message hides the tool's own, so a refusal goes back as
            // the result, unwrapped, and the trace to the log.
            while (error is TargetInvocationException or AggregateException && error.InnerException is { } inner)
                error = inner;
            if (error is not ArgumentException)
                log.Warning(error, $"XIV Bridge: {tool} failed.");
            return new JsonObject { ["error"] = $"{error.GetType().Name}: {error.Message}" }.ToJsonString(JsonOptions);
        }
    }

    // ---- The settings hold ----

    /// <summary>The calls that only read, by tool or tool:action, and the ones that release the hold. Every tool's default action reads.</summary>
    private static readonly HashSet<string> HoldFree = new(StringComparer.Ordinal)
    {
        "instantpose_state", "instantpose_skeleton", "instantpose_edit:report", "instantpose_pose:read",
        "instantpose_ui:state", "instantpose_ui:hotkeys", "instantpose_ui:attach", "instantpose_ui:release_settings",
        "instantpose_file:parse", "instantpose_file:state", "instantpose_file:presets", "instantpose_file:reset_options",
        "instantpose_library:roots", "instantpose_library:list", "instantpose_library:tags", "instantpose_library:autosave_list", "instantpose_library:reset",
        "instantpose_actors:list", "instantpose_actors:world", "instantpose_actors:target_sync", "instantpose_actors:target_name", "instantpose_actors:presets",
        "instantpose_gaze:get", "instantpose_hints:get", "instantpose_status:get", "instantpose_props:list", "instantpose_props:catalog", "instantpose_camera:get", "instantpose_camera:probe", "instantpose_camera:preset_list",
        "instantpose_camera:guides_get", "instantpose_faces:get", "instantpose_faces:list",
        "instantpose_world:get", "instantpose_world:env_record", "instantpose_lights:get", "instantpose_lights:probe", "instantpose_lights:place_probe", "instantpose_lights:world",
        "instantpose_lights:preset_list", "instantpose_lights:record", "instantpose_lights:fixtures", "instantpose_look:get", "instantpose_look:probe", "instantpose_look:override",
        "instantpose_look:extended_get", "instantpose_look:shader_get", "instantpose_look:npc_list", "instantpose_look:chara_read", "instantpose_look:links_get",
        "instantpose_look:mcdf_read", "instantpose_refs:refs_list", "instantpose_scene:capture", "instantpose_scene:status", "instantpose_scene:library",
        "instantpose_ipc:list", "instantpose_ipc:plugins", "instantpose_expression:get", "instantpose_lightsetup:list", "instantpose_lightsetup:get",
        "instantpose_world:preset_list", "instantpose_world:void_get", "instantpose_world:stage_get", "instantpose_world:stage_layout", "instantpose_world:godrays_get", "instantpose_effects:get", "instantpose_effects:preset_list", "instantpose_still:get", "instantpose_imagepose", "instantpose_studio:state", "instantpose_studio:list",
        // Changes no setting, whatever the action.
        "instantpose_together", "instantpose_surface", "instantpose_ground",
    };

    /// <summary>Whether a call takes the settings hold (<see cref="SettingsHold{T}"/>): every one that may change something, so no setting it changes is saved.</summary>
    private static bool TakesHold(string tool, string? action) => action != null && !HoldFree.Contains(tool) && !HoldFree.Contains($"{tool}:{action}");

    /// <summary>
    /// Releases the settings hold: the user's settings back in memory as they were when the test began, nothing saved, and what is kept
    /// outside them (the NSFW switch's filter, the keys' bindings) following. The presets' unsaved copy goes too, held or not, as every
    /// release path comes here. False when they weren't held. Framework thread.
    /// </summary>
    private bool ReleaseSettings()
    {
        if (window.Lights.Placement is { Bridge: true } pick)
            pick.Cancel();
        session.EnvironmentPresets.DropUnsaved();
        session.Presets.DropUnsaved();
        session.CameraPresets.DropUnsaved();
        session.LightPresets.DropUnsaved();
        session.LightSetups.DropUnsaved();
        session.SavedFaces.DropUnsaved();
        session.PostFxPresets.DropUnsaved();
        if (!settings.Release())
            return false;
        editor.Filter.ShowNsfw = editor.ShowNsfw;
        window.HotkeysChanged();
        // A shown generated stage follows its duty's layer set as put back.
        session.Stage.ResyncLayers();
        return true;
    }

    // ---- Tools (framework thread) ----

    private JsonNode State()
    {
        var camera = GameCamera.Read();
        var viewport = ImGui.GetMainViewport();
        var cameraNode = new JsonObject { ["found"] = camera != null };
        if (camera is { } matrices)
        {
            cameraNode["position"] = GameCamera.Position(matrices.View) is { } eye ? Vector(eye) : null;
            cameraNode["viewport"] = new JsonObject { ["x"] = viewport.Pos.X, ["y"] = viewport.Pos.Y, ["width"] = viewport.Size.X, ["height"] = viewport.Size.Y };
        }

        var actors = new JsonArray();
        foreach (var actor in session.Tracker.Actors)
        {
            var root = new JsonObject { ["valid"] = actor.RootValid };
            if (actor.RootValid)
            {
                root["model"] = Vector(actor.RootModel);
                root["world"] = Vector(RootCheck.World(actor));
                root["skeletonPosition"] = Vector(actor.Position);
                root["skeletonRotation"] = Quaternion(actor.Rotation);
                root["skeletonScale"] = Vector(actor.Scale);
                if (camera is { } m)
                {
                    var onScreen = RootCheck.Screen(actor, m.View, m.Projection, viewport.Pos, viewport.Size, out var screen);
                    root["inFrontOfCamera"] = onScreen;
                    root["screen"] = onScreen ? new JsonArray(screen.X, screen.Y) : null;
                }
            }
            actors.Add(new JsonObject
            {
                ["index"] = actor.ObjectIndex,
                ["name"] = actor.Name,
                ["kind"] = actor.Kind,
                ["address"] = actor.AddressText,
                ["source"] = actor.Source,
                ["flags"] = actor.Flags.ToString(),
                ["flagsText"] = SkeletonMarkers.Describe(actor.Flags),
                ["root"] = root,
                ["slots"] = new JsonArray(actor.Slots.Where(slot => slot.DrawObject != 0).Select(slot => (JsonNode)new JsonObject
                {
                    ["slot"] = slot.SlotText,
                    ["drawObject"] = slot.DrawObjectText,
                    ["renderSkeleton"] = $"0x{slot.RenderSkeleton:X}",
                    ["modelType"] = slot.ModelType,
                    ["rebuilds"] = slot.Rebuilds,
                    ["boneCount"] = slot.Model.BoneCount,
                    ["partials"] = new JsonArray(slot.Model.Partials.Where(partial => partial != null).Select(partial => (JsonNode)new JsonObject
                    {
                        ["index"] = partial!.Index,
                        ["bones"] = partial.Bones.Length,
                        ["resourceId"] = partial.IdText,
                        ["havokSkeleton"] = $"0x{partial.Identity.HavokSkeleton:X}",
                        ["file"] = partial.FileName,
                        ["posePresent"] = partial.PosePresent,
                        ["referencePose"] = partial.Description != null,
                        ["roots"] = new JsonArray(partial.RootBones.Select(bone => (JsonNode)new JsonObject
                        {
                            ["name"] = bone.Name,
                            ["linkedTo"] = bone.Parent is { } parent ? $"{parent.PartialIndex}:{parent.Name}" : null,
                        }).ToArray()),
                    }).ToArray()),
                }).ToArray()),
            });
        }

        return new JsonObject
        {
            ["dev"] = pi.IsDev,
            ["frame"] = session.Frame,
            ["frameworkThreadId"] = HookStatus.FrameworkThreadId,
            ["gpose"] = new JsonObject
            {
                ["active"] = session.GPose.IsGPosing,
                ["lastChange"] = session.GPose.LastChange,
                ["range"] = new JsonObject { ["first"] = GPoseIndices.Special, ["last"] = GPoseIndices.Last },
                ["yourCopy"] = session.YourCopy.Index,
                ["yourCopyNamed"] = session.YourCopy.Named,
                ["indicesSeen"] = session.Tracker.SeenIndicesText,
            },
            ["hooks"] = new JsonArray(session.Hooks.Select(hook => (JsonNode)new JsonObject
            {
                ["name"] = hook.Name,
                ["source"] = hook.Source,
                ["state"] = hook.State.ToString(),
                ["reason"] = hook.Reason,
                ["offset"] = hook.Offset == 0 ? null : $"0x{hook.Offset:X}",
                ["totalCalls"] = hook.TotalCalls,
                ["callsLastFrame"] = hook.CallsLastFrame,
                ["maxCallsPerFrame"] = hook.MaxCallsPerFrame,
                ["lastThreadId"] = hook.LastThreadId,
                ["lastCallOnFrameworkThread"] = hook.LastCallOnFrameworkThread,
                ["offThreadCalls"] = hook.OffThreadCalls,
                ["secondsSinceLastCall"] = hook.SecondsSinceLastCall,
                ["errors"] = hook.ErrorCount,
            }).ToArray()),
            ["actors"] = actors,
            ["camera"] = cameraNode,
            ["edits"] = EditsNode(),
            ["physicsFreeze"] = PhysicsNode(),
            ["writer"] = WriterNode(),
        };
    }

    private JsonNode Edit(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "report";
        string? message = null;
        switch (action)
        {
            case "set":
            {
                var key = Key(arguments);
                var offset = BoneOffset.FromParts(Vector3Of(arguments, "position"), Vector3Of(arguments, "rotation"), Vector3Of(arguments, "scale"));
                if (!session.Edits.Set(key, offset))
                    throw new ArgumentException("The offset has a value that isn't a finite number.");
                message = BoneFound(key) ? $"Set {key.Bone}." : $"Set {key.Bone}, but the partial has no bone of that name now; it applies when one appears.";
                break;
            }
            case "clear":
                message = session.Edits.Clear(Key(arguments)) ? "Cleared." : "That bone had no edit.";
                break;
            case "clear_all":
                message = $"Cleared {session.Edits.ClearAll()} edits.";
                break;
            case "freeze":
                message = session.Physics.Enable(session.GPose.IsGPosing);
                break;
            case "unfreeze":
                message = session.Physics.Disable("turned off by a Bridge tool");
                break;
            case "probe":
            {
                var key = Key(arguments);
                session.Writer.SetProbe(key);
                message = BoneFound(key) ? $"Probing {key.Bone}." : $"Probing {key.Bone}, which the partial doesn't have now.";
                break;
            }
            case "probe_off":
                session.Writer.SetProbe(null);
                message = "Probe off.";
                break;
            case "report":
                break;
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
        return new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["frame"] = session.Frame,
            ["edits"] = EditsNode(),
            ["physicsFreeze"] = PhysicsNode(),
            ["writer"] = WriterNode(),
            ["probe"] = ProbeNode(Math.Clamp(Int(arguments, "samples") ?? PoseWriter.ProbeSamples, 0, PoseWriter.ProbeSamples)),
        };
    }

    /// <summary>The bone an edit or probe names: index (default your GPose copy), slot (Body), partial (0), bone.</summary>
    private BoneKey Key(JsonObject arguments)
    {
        var bone = String(arguments, "bone") ?? throw new ArgumentException("Name the bone.");
        var partial = PartialOf(arguments);
        return new BoneKey(partial.ObjectIndex, partial.Slot, partial.Partial, bone);
    }

    /// <summary>The partial a tool names: index (default your GPose copy), slot (Body), partial (0).</summary>
    private PartialKey PartialOf(JsonObject arguments)
    {
        var index = ActorIndex(arguments);
        var slotName = String(arguments, "slot") ?? nameof(SkeletonSlot.Body);
        if (!Enum.TryParse<SkeletonSlot>(slotName, true, out var slot) || !Enum.IsDefined(slot) || int.TryParse(slotName, out _))
            throw new ArgumentException($"Unknown slot '{slotName}'.");
        var key = new PartialKey(index, slot, Int(arguments, "partial") ?? 0);
        if (!EditStore.IsUsable(key))
            throw new ArgumentException("The partial index can't be negative.");
        return key;
    }

    /// <summary>The tracked actor a tool names, by default your GPose copy.</summary>
    private int ActorIndex(JsonObject arguments)
    {
        var index = Int(arguments, "index") ?? session.Tracker.Find(session.YourCopy.Index)?.ObjectIndex
            ?? throw new ArgumentException("Your GPose copy isn't tracked; give an index.");
        // An edit for an actor that isn't tracked would never be cleared and would land on the next actor at that index.
        if (session.Tracker.Find(index) == null)
            throw new ArgumentException($"No tracked actor at index {index}.");
        return index;
    }

    private bool BoneFound(BoneKey key) =>
        session.Tracker.Find(key.ObjectIndex)?.Slots[(int)key.Slot].Model.Partial(key.Partial)?.IndexOf(key.Bone) >= 0;

    private JsonArray EditsNode() => new(session.Edits.Snapshot.Select(edit => (JsonNode)new JsonObject
    {
        ["index"] = edit.Key.ObjectIndex,
        ["slot"] = edit.Key.Slot.ToString(),
        ["partial"] = edit.Key.Partial,
        ["bone"] = edit.Key.Bone,
        ["position"] = Vector(edit.Offset.Position),
        ["rotationDegrees"] = Vector(BoneOffset.ToEuler(edit.Offset.Rotation)),
        ["rotation"] = Quaternion(edit.Offset.Rotation),
        ["scale"] = Vector(edit.Offset.Scale),
        ["boneFound"] = BoneFound(edit.Key),
    }).ToArray());

    private JsonObject PhysicsNode() => new()
    {
        ["state"] = session.Physics.State.ToString(),
        ["detail"] = session.Physics.Detail,
        ["offset"] = session.Physics.Offset == 0 ? null : $"0x{session.Physics.Offset:X}",
    };

    private JsonObject WriterNode()
    {
        var writer = session.Writer;
        return new JsonObject
        {
            ["frames"] = writer.Frames,
            ["actorsWritten"] = writer.ActorsWritten,
            ["bonesWritten"] = writer.BonesWritten,
            ["skippedPartials"] = writer.SkippedPartials,
            ["skippedActors"] = writer.SkippedActors,
            ["missingBones"] = writer.MissingBones,
            ["absentSlotEdits"] = writer.AbsentSlotEdits,
            ["offThreadSkips"] = writer.OffThreadSkips,
            ["lastFrameActors"] = writer.LastFrameActors,
            ["lastFrameBones"] = writer.LastFrameBones,
            ["errors"] = session.Skeletons.UpdateBonePhysics.ErrorCount,
            ["lastError"] = session.Skeletons.UpdateBonePhysics.Reason,
        };
    }

    private JsonObject? ProbeNode(int samples)
    {
        if (session.Writer.Probe is not { } probe)
            return null;
        return new JsonObject
        {
            ["index"] = probe.ObjectIndex,
            ["slot"] = probe.Slot.ToString(),
            ["partial"] = probe.Partial,
            ["bone"] = probe.Bone,
            ["sampleCount"] = session.Writer.ProbeRing.Count,
            ["samples"] = new JsonArray(session.Writer.ProbeRing.Latest(samples).Select(sample => (JsonNode)new JsonObject
            {
                ["frame"] = sample.Frame,
                ["before"] = new JsonObject
                {
                    ["position"] = Vector(sample.BeforePosition),
                    ["rotation"] = Quaternion(sample.BeforeRotation),
                    ["scale"] = Vector(sample.BeforeScale),
                },
                ["after"] = new JsonObject
                {
                    ["position"] = Vector(sample.AfterPosition),
                    ["rotation"] = Quaternion(sample.AfterRotation),
                    ["scale"] = Vector(sample.AfterScale),
                },
                // after = before * turn, so the turn applied is before^-1 * after.
                ["applied"] = new JsonObject
                {
                    ["position"] = Vector(sample.AfterPosition - sample.BeforePosition),
                    ["rotationDegrees"] = Vector(BoneOffset.ToEuler(System.Numerics.Quaternion.Conjugate(sample.BeforeRotation) * sample.AfterRotation)),
                    ["scale"] = Vector(sample.AfterScale - sample.BeforeScale),
                },
            }).ToArray()),
        };
    }

    /// <summary>The gesture tool. Runs on the bridge's worker thread: it waits for the writer between steps.</summary>
    private JsonNode Pose(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "read";
        switch (action)
        {
            case "watch":
            case "begin":
            case "read":
            {
                var (key, bone, updated, added) = OnFramework(() =>
                {
                    var wanted = PartialOf(arguments);
                    BoneKey? named = action == "read" ? Key(arguments) : null;
                    if (action == "begin" && session.Gestures.Active != null)
                        throw new ArgumentException("A gesture is active; end or cancel it first.");
                    // Only the watch action leaves a watch behind; begin and read take off the one they put on.
                    var watchAdded = session.Captures.Watch(wanted);
                    // A read waits for a frame written after the last update, so its final pose shows that update.
                    var last = session.Gestures.Last;
                    return (wanted, named, named != null && last?.Key == wanted ? last.UpdatedFrame : -1, watchAdded && action != "watch");
                });
                var copied = AwaitCapture(key, updated);
                if (bone is { } read)
                {
                    try
                    {
                        var node = OnFramework(() => PoseReply(copied ? null : "The writer hasn't copied this partial's pose; is GPose on?", key, read, live: true));
                        node["atDraw"] = DrawRead(read);
                        node["watching"] = !added;
                        return node;
                    }
                    finally
                    {
                        if (added)
                            OnFramework(() => session.Captures.Unwatch(key));
                    }
                }
                return OnFramework(() =>
                {
                    string message;
                    if (action == "watch")
                        message = copied ? "Watching." : "Watching, but the writer hasn't copied the pose yet; is GPose on?";
                    else
                    {
                        // The gesture puts its own watch on and takes it off when it ends. The capture is from this frame either way.
                        if (added)
                            session.Captures.Unwatch(key);
                        var mode = String(arguments, "mode") ?? "current";
                        if (mode is not ("current" or "start"))
                            throw new ArgumentException($"Unknown mode '{mode}'.");
                        if (!session.Gestures.Begin(key, mode == "start" ? GestureMode.Start : GestureMode.Current))
                            throw new ArgumentException(copied ? "The partial has no bones or a bone comes before its parent." : "The writer hasn't copied this partial's pose; is GPose on?");
                        message = $"Began a gesture in {mode} mode on {key.Slot} partial {key.Partial} ({session.Gestures.Active!.Partial.Bones.Length} bones).";
                    }
                    return PoseReply(message, key, String(arguments, "bone") is { } name ? new BoneKey(key.ObjectIndex, key.Slot, key.Partial, name) : null);
                });
            }
            case "unwatch":
                return OnFramework(() =>
                {
                    var key = PartialOf(arguments);
                    if (session.Gestures.Active?.Key == key)
                        throw new ArgumentException("A gesture is active on this partial; end or cancel it first.");
                    return PoseReply(session.Captures.Unwatch(key) ? "No longer watching." : "That partial wasn't watched.", key, null);
                });
            case "update":
                return OnFramework(() => Update(arguments));
            case "end":
            case "cancel":
                return OnFramework(() =>
                {
                    var gesture = session.Gestures.Active ?? throw new ArgumentException("No gesture is active.");
                    var message = action == "cancel" ? (session.Gestures.Cancel() ? "Cancelled; the edits are back as they were." : "Nothing to cancel.")
                        : session.Gestures.End() ? "Ended; one undo step recorded." : "Ended; the edits didn't change, so no undo step.";
                    return PoseReply(message, gesture.Key, null);
                });
            case "undo":
            case "redo":
                return OnFramework(() =>
                {
                    var key = PartialOf(arguments);
                    var done = action == "undo" ? session.Gestures.Undo(key.ObjectIndex) : session.Gestures.Redo(key.ObjectIndex);
                    var message = done ? $"{(action == "undo" ? "Undone" : "Redone")}."
                        : session.Gestures.Active != null ? "A gesture is active; end or cancel it first." : $"Nothing to {action}.";
                    return PoseReply(message, key, null);
                });
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>update: the whole change since begin for one bone, built by the gesture on the pose its mode gives.</summary>
    private JsonObject Update(JsonObject arguments)
    {
        var gesture = session.Gestures.Active ?? throw new ArgumentException("No gesture is active; begin one.");
        var name = String(arguments, "bone") ?? throw new ArgumentException("Name the bone.");
        var index = gesture.Partial.IndexOf(name);
        if (index < 0)
            throw new ArgumentException($"The partial has no bone {name}.");
        var reset = arguments["reset"] is JsonValue value && value.TryGetValue<bool>(out var wanted) && wanted;
        if (reset && gesture.Partial.Description == null)
            throw new ArgumentException("The partial has no reference pose.");
        System.Numerics.Quaternion? turn = arguments["rotation"] is JsonArray ? BoneOffset.FromEuler(Vector3Of(arguments, "rotation")) : null;
        Vector3? move = arguments["position"] is JsonArray ? Vector3Of(arguments, "position") : null;
        MotionTransform[]? Change(MotionTransform[] pose)
        {
            var built = reset ? PoseTargets.AtRest(gesture.Partial, pose, index) : pose;
            if (built != null && turn is { } by)
                built = PoseTargets.Turned(gesture.Partial, built, index, by);
            if (built != null && move is { } delta)
                built = PoseTargets.Moved(gesture.Partial, built, index, delta);
            return built;
        }
        if (!session.Gestures.Update(Change))
            throw new ArgumentException("The update was refused: the partial's pose wasn't copied in the writer's latest frame, it was rebuilt since the gesture began, or the target isn't finite.");
        var target = gesture.Target!;

        var reply = PoseReply($"Updated {name}.", gesture.Key, new BoneKey(gesture.Key.ObjectIndex, gesture.Key.Slot, gesture.Key.Partial, name));
        // The converter checked offline on this frame's real base pose: the offsets played back the way the writer plays them. Only the
        // bones the update converted count, as PoseGestures.Update picks them: those it changed and the bones below them. The others keep
        // their start offsets, so in start mode they sit off the target by the base's drift since begin, not by the converter's error.
        if (session.Captures.Latest(gesture.Key) is { } capture && gesture.Offsets is { } offsets && gesture.Pose is { } pose)
        {
            var played = OffsetConverter.Apply(gesture.Partial, capture.Base, offsets);
            var converted = new bool[played.Length];
            float position = 0, angle = 0, scale = 0;
            var compared = 0;
            for (var b = 0; b < played.Length; b++)
            {
                var parent = gesture.Partial.Bones[b].ParentIndex;
                converted[b] = target[b] != pose[b] || parent >= 0 && converted[parent];
                if (!converted[b])
                    continue;
                compared++;
                position = MathF.Max(position, Vector3.Distance(played[b].Position, target[b].Position));
                angle = MathF.Max(angle, Angle(played[b].Rotation, target[b].Rotation));
                scale = MathF.Max(scale, Vector3.Distance(played[b].Scale, target[b].Scale));
            }
            reply["playedBack"] = new JsonObject
            {
                ["bonesCompared"] = compared,
                ["maxPositionError"] = Round(position),
                ["maxAngleDegrees"] = Round(angle),
                ["maxScaleError"] = Round(scale),
            };
        }
        return reply;
    }

    /// <summary>What every gesture action returns, with one bone's poses when <paramref name="bone"/> is given.</summary>
    private JsonObject PoseReply(string? message, PartialKey key, BoneKey? bone, bool live = false)
    {
        var active = session.Gestures.Active;
        var reply = new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["frame"] = session.Frame,
            ["writerFrame"] = session.Writer.Frames,
            ["gesture"] = active == null ? null : new JsonObject
            {
                ["index"] = active.Key.ObjectIndex,
                ["slot"] = active.Key.Slot.ToString(),
                ["partial"] = active.Key.Partial,
                ["mode"] = active.Mode.ToString(),
                ["updates"] = active.Updates,
                ["offsets"] = active.Offsets?.Count(offset => !offset.IsIdentity),
            },
            ["undo"] = session.History.UndoCount(key.ObjectIndex),
            ["redo"] = session.History.RedoCount(key.ObjectIndex),
            ["partialEdits"] = session.Edits.Snapshot.Count(edit => edit.Key.PartialKey == key),
            ["actorEdits"] = EditStore.ActorEdits(session.Edits.Snapshot, key.ObjectIndex).Length,
            ["watching"] = session.Captures.IsWatched(key),
        };
        if (bone is { } wanted)
            reply["bone"] = BoneRead(wanted, live);
        return reply;
    }

    /// <summary>One bone's base, target and final model transforms from the writer's latest frame, and its stored offset.</summary>
    private JsonObject BoneRead(BoneKey key, bool live)
    {
        var node = new JsonObject { ["name"] = key.Bone, ["readable"] = BoneNames.Readable(key.Bone) };
        var capture = session.Captures.Latest(key.PartialKey);
        var index = capture?.Partial.IndexOf(key.Bone) ?? -1;
        if (capture == null || index < 0)
        {
            node["error"] = capture == null ? "No copy of the partial's pose from the writer's latest frame." : "The partial has no bone of that name.";
            return node;
        }
        var final = capture.Final[index];
        node["frame"] = capture.Frame;
        node["base"] = Transform(capture.Base[index]);
        node["final"] = Transform(final);
        var stored = session.Edits.Get(key);
        node["offset"] = new JsonObject
        {
            ["position"] = Vector(stored.Position),
            ["rotationDegrees"] = Vector(BoneOffset.ToEuler(stored.Rotation)),
            ["scale"] = Vector(stored.Scale),
        };
        var gesture = session.Gestures.Last;
        if (gesture is { Target: { } target } && gesture.Key == key.PartialKey && gesture.Partial == capture.Partial)
        {
            node["target"] = Transform(target[index]);
            node["targetOf"] = gesture == session.Gestures.Active ? "the active gesture" : "the last gesture";
            // The final pose shows the last update only from the frame after the base it was converted against.
            if (capture.Frame > gesture.UpdatedFrame)
                node["finalVsTarget"] = Difference(final, target[index]);
            else
                node["finalVsTarget"] = "not yet: the writer hasn't run since the last update";
        }
        if (live)
        {
            if (session.Writer.ReadLive(key, out var now))
            {
                node["liveAtTick"] = Transform(now);
                node["liveAtTickVsFinal"] = Difference(now, final);
            }
            else
                node["liveAtTick"] = null;
        }
        return node;
    }

    /// <summary>
    /// The bone read live at the next UI draw, after the frame's writes, next to the writer's final value from that same
    /// frame: a difference means something changed the bone after the writer.
    /// </summary>
    private JsonNode DrawRead(BoneKey key)
    {
        var done = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnDraw()
        {
            pi.UiBuilder.Draw -= OnDraw;
            try { done.TrySetResult(DrawSample(key)); }
            catch (Exception error) { done.TrySetException(error); }
        }
        OnFramework(() =>
        {
            pi.UiBuilder.Draw += OnDraw;
            return true;
        });
        try
        {
            return done.Task.Wait(TimeSpan.FromSeconds(2)) ? done.Task.Result : new JsonObject { ["error"] = "No UI draw within 2 seconds." };
        }
        catch (AggregateException error)
        {
            return new JsonObject { ["error"] = error.InnerException?.Message ?? error.Message };
        }
        finally
        {
            OnFramework(() =>
            {
                pi.UiBuilder.Draw -= OnDraw;
                return true;
            });
        }
    }

    private JsonObject DrawSample(BoneKey key)
    {
        if (Environment.CurrentManagedThreadId != HookStatus.FrameworkThreadId)
            return new JsonObject { ["error"] = "The UI drew on another thread than the framework's; the bone wasn't read.", ["thread"] = Environment.CurrentManagedThreadId };
        var frame = session.Writer.Frames;
        var node = new JsonObject { ["writerFrame"] = frame };
        if (!session.Writer.ReadLive(key, out var live))
        {
            node["error"] = "The bone couldn't be read live.";
            return node;
        }
        node["live"] = Transform(live);
        var capture = session.Captures.Latest(key.PartialKey);
        var index = capture?.Partial.IndexOf(key.Bone) ?? -1;
        if (capture != null && index >= 0 && capture.Frame == frame)
        {
            node["writerFinal"] = Transform(capture.Final[index]);
            node["liveVsWriterFinal"] = Difference(live, capture.Final[index]);
        }
        else
            node["writerFinal"] = null;
        return node;
    }

    /// <summary>Waits up to ten frames for the writer to copy the partial's pose in a frame after <paramref name="after"/>; false when it didn't.</summary>
    private bool AwaitCapture(PartialKey key, long after = -1)
    {
        for (var tries = 0; tries < 10; tries++)
        {
            if (OnFramework(() => session.Captures.Latest(key)?.Frame > after))
                return true;
            framework.DelayTicks(1).GetAwaiter().GetResult();
        }
        return false;
    }

    private T OnFramework<T>(Func<T> run) => framework.RunOnFrameworkThread(run).GetAwaiter().GetResult();

    private static JsonObject Transform(MotionTransform value) => new()
    {
        ["position"] = Vector(value.Position),
        ["rotation"] = Quaternion(value.Rotation),
        ["rotationDegrees"] = Vector(BoneOffset.ToEuler(value.Rotation)),
        ["scale"] = Vector(value.Scale),
    };

    private static JsonObject Difference(MotionTransform a, MotionTransform b) => new()
    {
        ["position"] = Round(Vector3.Distance(a.Position, b.Position)),
        ["angleDegrees"] = Round(Angle(a.Rotation, b.Rotation)),
        ["scale"] = Round(Vector3.Distance(a.Scale, b.Scale)),
    };

    /// <summary>The angle between two rotations in degrees, q and -q being the same.</summary>
    private static float Angle(System.Numerics.Quaternion a, System.Numerics.Quaternion b)
    {
        var dot = MathF.Abs(System.Numerics.Quaternion.Dot(System.Numerics.Quaternion.Normalize(a), System.Numerics.Quaternion.Normalize(b)));
        return 2 * MathF.Acos(Math.Clamp(dot, 0f, 1f)) * 180f / MathF.PI;
    }

    private unsafe JsonNode Skeleton(JsonObject arguments)
    {
        var index = Int(arguments, "index");
        var actor = session.Tracker.Find(index ?? session.YourCopy.Index);
        if (actor == null)
            throw new ArgumentException(index is null ? "Your GPose copy isn't tracked; give an index." : $"No tracked actor at index {index}.");
        var slotName = String(arguments, "slot") ?? nameof(SkeletonSlot.Body);
        if (!Enum.TryParse<SkeletonSlot>(slotName, true, out var slot) || !Enum.IsDefined(slot))
            throw new ArgumentException($"Unknown slot '{slotName}'.");
        var partialIndex = Int(arguments, "partial") ?? 0;

        var character = session.Tracker.Validate(actor);
        if (character == null)
            throw new ArgumentException($"Actor {actor.ObjectIndex} no longer sits at its index.");
        var chara = ActorPose.ResolveSlot(character, slot);
        var skeleton = chara != null ? chara->Skeleton : null;
        var partialCount = SkeletonReader.PartialCount(skeleton);
        if ((uint)partialIndex >= (uint)partialCount)
            throw new ArgumentException($"The {slot} slot has {partialCount} partials; there is no partial {partialIndex}.");

        var partial = &skeleton->PartialSkeletons[partialIndex];
        var handle = partial->SkeletonResourceHandle;
        var pose = partial->GetHavokPose(0);
        var havok = SkeletonReader.Readable(pose);
        var model = SkeletonReader.ModelSpace(pose, out var modelCount);
        var known = actor.Slots[(int)slot].Model.Partial(partialIndex);
        var bones = new JsonArray();
        if (havok != null)
        {
            for (var i = 0; i < havok->Bones.Length; i++)
            {
                var bone = new JsonObject
                {
                    ["index"] = i,
                    ["name"] = havok->Bones[i].Name.String ?? string.Empty,
                    ["parent"] = (int)havok->ParentIndices[i],
                };
                if (model != null && i < modelCount)
                {
                    bone["position"] = Vector(SkeletonReader.Position(model[i]));
                    bone["rotation"] = Quaternion(SkeletonReader.Rotation(model[i]));
                    bone["scale"] = Vector(SkeletonReader.Scale(model[i]));
                }
                bones.Add(bone);
            }
        }
        return new JsonObject
        {
            ["index"] = actor.ObjectIndex,
            ["slot"] = slot.ToString(),
            ["partial"] = partialIndex,
            ["partialCount"] = partialCount,
            ["resourceId"] = handle != null ? $"0x{handle->Id:X8}" : null,
            ["file"] = SkeletonReader.FileName(handle),
            ["posePresent"] = havok != null,
            ["modelSpaceRead"] = model != null,
            ["trackedResourceId"] = known?.IdText,
            ["trackedBoneCount"] = known?.Bones.Length,
            ["bones"] = bones,
        };
    }

    // ---- Values and arguments ----

    private static JsonArray Vector(Vector3 value) => new(Round(value.X), Round(value.Y), Round(value.Z));

    private static JsonArray Quaternion(System.Numerics.Quaternion value) => new(Round(value.X), Round(value.Y), Round(value.Z), Round(value.W));

    private static double Round(float value) => Math.Round(value, 5);

    private static string? String(JsonObject arguments, string name)
        => arguments[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    /// <summary>An [x, y, z] argument; zero when it is missing.</summary>
    private static Vector3 Vector3Of(JsonObject arguments, string name)
    {
        if (arguments[name] is not JsonArray array)
            return Vector3.Zero;
        if (array.Count != 3)
            throw new ArgumentException($"{name} needs three numbers.");
        return new Vector3(array[0]!.GetValue<float>(), array[1]!.GetValue<float>(), array[2]!.GetValue<float>());
    }

    private static int? Int(JsonObject arguments, string name)
        => arguments[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    public void Dispose()
    {
        try { pi.GetIpcSubscriber<string, object>("XivBridge.UnregisterTools").InvokeAction(Owner); }
        catch (IpcNotReadyError) { }
        catch (Exception error) { log.Warning(error, "Could not unregister the XIV Bridge test tools."); }
        ready.Unsubscribe(Register);
        UnwatchIpcEvents();
        invoke.UnregisterFunc();
    }
}
