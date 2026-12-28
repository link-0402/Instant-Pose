using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// What a hotkey does (after Brio's <c>InputAction</c>, its posing actions and its <c>FreeCamera_*</c> keys). The free camera's are held, not
/// pressed (<see cref="Hotkeys.IsFlight"/>).
/// </summary>
public enum HotkeyAction
{
    Undo,
    Redo,

    /// <summary>Redo's second key: today's Ctrl+Y next to Ctrl+Shift+Z.</summary>
    RedoAlternate,

    /// <summary>Retired direct operation key (<see cref="Hotkeys.Retired"/>). Kept so saved tables still load.</summary>
    GizmoTranslate,

    /// <summary>Retired (<see cref="Hotkeys.Retired"/>).</summary>
    GizmoRotate,

    /// <summary>Retired (<see cref="Hotkeys.Retired"/>).</summary>
    GizmoScale,

    /// <summary>Retired (<see cref="Hotkeys.Retired"/>).</summary>
    GizmoUniversal,

    /// <summary>The gizmo's bone axes and actor axes, in turn.</summary>
    ToggleAxes,
    ToggleOverlay,
    ToggleIk,
    CycleMirrorMode,
    ClearSelection,
    SelectParent,

    /// <summary>The camera list's next camera, round the end (Ktisis's <c>Camera_SetNext</c>).</summary>
    CameraNext,

    /// <summary>The camera list's camera before, round the start (Ktisis's <c>Camera_SetPrevious</c>).</summary>
    CameraPrevious,

    /// <summary>The free camera's keys, held while it flies (Brio's <c>FreeCamera_Forward</c> and the rest).</summary>
    FreeForward,
    FreeBack,
    FreeLeft,
    FreeRight,
    FreeUp,

    /// <summary>Up's second key (Brio's <c>FreeCamera_UpAlt</c>, Space).</summary>
    FreeUpAlternate,
    FreeDown,
    FreeFaster,
    FreeSlower,

    /// <summary>
    /// The current camera's own undo, apart from the pose's (row 110): unbound by default. The pose's undo key runs it too while the mouse is
    /// over the camera's section (<see cref="Hotkeys.Route"/>).
    /// </summary>
    CameraUndo,

    /// <summary>The current camera's own redo: unbound by default; the pose's redo keys run it over the camera's section.</summary>
    CameraRedo,

    /// <summary>Plays the loaded .xcp cutscene, or stops it while it plays (row 112): unbound by default.</summary>
    CutscenePlayStop,

    /// <summary>Stops the cutscene playing (Brio's <c>Interface_StopCutscene</c>, Shift+B).</summary>
    CutsceneStop,

    /// <summary>The rotation ball's bone axes and actor axes, in turn (listed after <see cref="ToggleAxes"/>).</summary>
    ToggleBallAxes,

    /// <summary>Shows or hides the composition guides: read on the framework tick as the cutscene's keys (<see cref="Hotkeys.IsGuides"/>), unbound by default.</summary>
    ToggleGuides,

    /// <summary>
    /// The scene's own undo (lights, props, folders, world, effects), apart from the pose's: unbound by default. The pose's undo key runs it too
    /// while one of those is picked (<see cref="Hotkeys.Route"/>). Listed with the pose's keys.
    /// </summary>
    SceneUndo,

    /// <summary>The scene's own redo: unbound by default; the pose's redo keys run it while a light, a prop, the world or the effects are picked.</summary>
    SceneRedo,

    /// <summary>Takes a plain photo (<c>StillKeys.TakePhoto</c>): read on the framework tick (<see cref="Hotkeys.PhotoListens"/>), unbound by default.</summary>
    TakePhoto,

    /// <summary>Redraws the picked actors, or the posed one, in place and in their pose (<c>ActorRoster.RedrawPicked</c>): unbound by default.</summary>
    RedrawActors,

    /// <summary>Switch the on-screen bone gizmo between Move and Rotate.</summary>
    ToggleGizmoMode,
}

/// <summary>
/// A key the user bound, with the modifiers held with it (Brio's <c>KeyConfig</c>, Instant Edit's <c>KeyBinding</c>). The key is a
/// Windows virtual-key code, 0 for none, so the offline tests need no Dalamud type.
/// </summary>
[Serializable]
public sealed record HotkeyBinding(int Key, bool Ctrl = false, bool Shift = false, bool Alt = false)
{
    public static HotkeyBinding None { get; } = new(0);

    public bool IsBound => Key != 0;
}

/// <summary>
/// The hotkey table: Instant Pose's defaults, the exact-modifier match Instant Edit's <c>ShortcutKeys.Pressed(KeyBinding)</c> uses (a
/// binding fires only with exactly its Ctrl, Shift and Alt held, so Ctrl+Z and Ctrl+Shift+Z are two keys), the keys to poll and the
/// bindings two actions share. The free camera's keys are apart: held, not pressed, each counting while its key and at least its modifiers
/// are down (<see cref="FlightInput"/>), and never polled or matched as the pressed ones are. The cutscene's keys are apart too: pressed, but
/// read on the framework tick with the game or the posing window in front (<c>CutsceneKeys</c>), so they work with the windows hidden,
/// and never by the window's own key handling. The pressed ones run while the posing window is open and has the keyboard, or the game
/// has it in GPose (<see cref="Listening"/>). Undo, redo and the visible bone gizmo's mode switch also listen with the main window
/// in front (<see cref="Runs"/>). The offline tests compile this file.
/// </summary>
internal static class Hotkeys
{
    public const int B = 0x42;
    public const int Escape = 0x1B;
    public const int M = 0x4D;
    public const int O = 0x4F;
    public const int Y = 0x59;
    public const int Z = 0x5A;

    /// <summary>The [ and ] keys (VK_OEM_4, VK_OEM_6).</summary>
    public const int OpenBracket = 0xDB;
    public const int CloseBracket = 0xDD;

    /// <summary>The free camera's default keys, and the modifiers as keys (VK_SHIFT, VK_CONTROL, VK_MENU).</summary>
    public const int W = 0x57, A = 0x41, S = 0x53, D = 0x44, Q = 0x51, E = 0x45, Space = 0x20;
    public const int ShiftKey = 0x10, ControlKey = 0x11, AltKey = 0x12;

    /// <summary>
    /// The old separate operation keys stay inactive even if a saved table has bindings for them.
    /// </summary>
    public static readonly HotkeyAction[] Retired = [HotkeyAction.GizmoTranslate, HotkeyAction.GizmoRotate, HotkeyAction.GizmoScale, HotkeyAction.GizmoUniversal];

    /// <summary>Every live action in the order the settings list them: the enum's, with the scene's undo keys after the pose's and the ball's axes key after the gizmo's.</summary>
    public static readonly HotkeyAction[] Order =
    [
        .. Enum.GetValues<HotkeyAction>().Where(action => !Retired.Contains(action) &&
            action is not (HotkeyAction.ToggleGizmoMode or HotkeyAction.ToggleBallAxes or HotkeyAction.SceneUndo or HotkeyAction.SceneRedo))
            .SelectMany(action => action switch
            {
                HotkeyAction.RedoAlternate => [action, HotkeyAction.SceneUndo, HotkeyAction.SceneRedo],
                HotkeyAction.ToggleAxes => [HotkeyAction.ToggleGizmoMode, action, HotkeyAction.ToggleBallAxes],
                _ => new[] { action },
            }),
    ];

    /// <summary>The actions a key press runs while the posing window listens (<see cref="Listening"/>), in <see cref="Order"/>.</summary>
    public static readonly HotkeyAction[] Pressing = [.. Order.Where(action => !IsFlight(action) && !IsCutscene(action) && !IsGuides(action) && !IsPhoto(action))];

    /// <summary>The free camera's keys, held while it flies.</summary>
    public static readonly HotkeyAction[] Flight = [.. Order.Where(IsFlight)];

    /// <summary>The cutscene's keys, pressed, read on the framework tick.</summary>
    public static readonly HotkeyAction[] Cutscene = [.. Order.Where(IsCutscene)];

    /// <summary>
    /// The defaults: undo and redo as before, Ctrl+M for the mirror mode (Brio's toggle-link key, here with Ctrl so a plain M stays the
    /// game's), Ctrl+O for the overlay (Brio's), Escape to clear the selection (Brio's <c>Posing_Esc</c>), and ] and [ for the next and the
    /// camera before (Ktisis's <c>CameraNextAction</c> and <c>CameraPreviousAction</c>; Brio has no camera cycle key). The camera's own undo and redo are unbound:
    /// Brio's camera editor reuses its pose undo key, and here the pose's keys undo and redo the camera while the mouse is over its section
    /// (<see cref="Route"/>; Ctrl+Z, first in the order, would win a shared key). Plain Z switches the bone gizmo between Move and Rotate.
    /// The axes toggles are unbound. The free camera flies on
    /// W A S D, E and Space up, Q down (Instant Edit's; Brio has Q up and E down), Shift faster (Instant Edit's) and Ctrl slower (Brio's Alt is
    /// left to the game's own shortcuts). The cutscene stops on Shift+B (Brio's <c>Interface_StopCutscene</c>); its play key is unbound, as
    /// Brio has none.
    /// </summary>
    public static IReadOnlyDictionary<HotkeyAction, HotkeyBinding> Defaults { get; } = new Dictionary<HotkeyAction, HotkeyBinding>
    {
        [HotkeyAction.Undo] = new(Z, Ctrl: true),
        [HotkeyAction.Redo] = new(Z, Ctrl: true, Shift: true),
        [HotkeyAction.RedoAlternate] = new(Y, Ctrl: true),
        [HotkeyAction.ToggleGizmoMode] = new(Z),
        [HotkeyAction.CycleMirrorMode] = new(M, Ctrl: true),
        [HotkeyAction.ToggleOverlay] = new(O, Ctrl: true),
        [HotkeyAction.ClearSelection] = new(Escape),
        [HotkeyAction.CameraNext] = new(CloseBracket),
        [HotkeyAction.CameraPrevious] = new(OpenBracket),
        [HotkeyAction.FreeForward] = new(W),
        [HotkeyAction.FreeBack] = new(S),
        [HotkeyAction.FreeLeft] = new(A),
        [HotkeyAction.FreeRight] = new(D),
        [HotkeyAction.FreeUp] = new(E),
        [HotkeyAction.FreeUpAlternate] = new(Space),
        [HotkeyAction.FreeDown] = new(Q),
        [HotkeyAction.FreeFaster] = new(ShiftKey),
        [HotkeyAction.FreeSlower] = new(ControlKey),
        [HotkeyAction.CutsceneStop] = new(B, Shift: true),
    };

    /// <summary>Whether the action is one of the free camera's held keys.</summary>
    public static bool IsFlight(HotkeyAction action) => action is >= HotkeyAction.FreeForward and <= HotkeyAction.FreeSlower;

    /// <summary>Whether the action is one of the cutscene's keys.</summary>
    public static bool IsCutscene(HotkeyAction action) => action is HotkeyAction.CutscenePlayStop or HotkeyAction.CutsceneStop;

    /// <summary>Whether the action is the guides' toggle, pressed but read on the framework tick (<c>FreeCameraKeys.GuideKey</c>), never by the window.</summary>
    public static bool IsGuides(HotkeyAction action) => action == HotkeyAction.ToggleGuides;

    /// <summary>Whether the action is the photo's key, pressed but read on the framework tick (<c>StillKeys</c>), never by the window.</summary>
    public static bool IsPhoto(HotkeyAction action) => action == HotkeyAction.TakePhoto;

    /// <summary>
    /// Whether the photo's key is ours now: in GPose with the game or any of its windows in front, whichever has the keyboard, and nothing taking
    /// text. While a cutscene plays it stays the game's, and a <paramref name="flying"/> free camera keeps its own keys (<see cref="YieldsToCamera"/>).
    /// </summary>
    public static bool PhotoListens(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table, bool wantText, bool gposing, bool gameInFront, bool gameTyping,
        bool cutscenePlaying, bool flying) =>
        gposing && gameInFront && !wantText && !gameTyping && !cutscenePlaying && !YieldsToCamera(table, Of(table, HotkeyAction.TakePhoto).Key, false, flying, false);

    /// <summary>
    /// Whether a cutscene key, or the photo's, went down this tick: bound, its key down now and not on the tick before (<paramref name="wasDown"/>), with exactly
    /// its modifiers held.
    /// </summary>
    public static bool Pressed(HotkeyBinding binding, bool wasDown, Func<int, bool> down) =>
        binding.IsBound && !wasDown && down(binding.Key) && Matches(binding, down(ControlKey), down(ShiftKey), down(AltKey));

    /// <summary>Whether the key is Shift, Ctrl or Alt, which only the free camera's keys may be bound to.</summary>
    public static bool IsModifier(int key) => key is ShiftKey or ControlKey or AltKey;

    /// <summary>Whether a free camera key counts now: bound, its key down and at least its modifiers held.</summary>
    public static bool Held(HotkeyBinding binding, Func<int, bool> down) =>
        binding.IsBound && down(binding.Key) && (!binding.Ctrl || down(ControlKey)) && (!binding.Shift || down(ShiftKey)) && (!binding.Alt || down(AltKey));

    /// <summary>
    /// The free camera's keys held now (<paramref name="down"/> by virtual key), as one frame's input: forward minus back, right minus left, up
    /// (or its second key) minus down, faster and slower. Nothing while a modifier is held that no free camera key uses
    /// (<see cref="FlightBlocked"/>), so the game's own shortcuts with it work.
    /// </summary>
    public static FreeInput FlightInput(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table, Func<int, bool> down)
    {
        if (FlightBlocked(table, down(ControlKey), down(ShiftKey), down(AltKey)))
            return default;
        float Axis(HotkeyAction plus, HotkeyAction minus) => (Held(Of(table, plus), down) ? 1 : 0) - (Held(Of(table, minus), down) ? 1 : 0);
        var up = (Held(Of(table, HotkeyAction.FreeUp), down) || Held(Of(table, HotkeyAction.FreeUpAlternate), down) ? 1 : 0) -
                 (Held(Of(table, HotkeyAction.FreeDown), down) ? 1 : 0);
        return new FreeInput(Axis(HotkeyAction.FreeForward, HotkeyAction.FreeBack), Axis(HotkeyAction.FreeRight, HotkeyAction.FreeLeft), up,
            Held(Of(table, HotkeyAction.FreeFaster), down), Held(Of(table, HotkeyAction.FreeSlower), down));
    }

    /// <summary>Whether a modifier is held that no free camera key is bound to or needs: the keys stay the game's then (Instant Edit's Ctrl and Alt rule).</summary>
    public static bool FlightBlocked(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table, bool ctrl, bool shift, bool alt)
    {
        bool Used(int key, Func<HotkeyBinding, bool> needs) => Flight.Select(action => Of(table, action)).Any(binding => binding.IsBound && (binding.Key == key || needs(binding)));
        return ctrl && !Used(ControlKey, binding => binding.Ctrl) || shift && !Used(ShiftKey, binding => binding.Shift) || alt && !Used(AltKey, binding => binding.Alt);
    }

    /// <summary>The free camera's keys other than the modifiers, once each: taken from the game while held, so it doesn't also act on them.</summary>
    public static int[] FlightKeys(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table) =>
        [.. Flight.Select(action => Of(table, action)).Where(binding => binding.IsBound && !IsModifier(binding.Key)).Select(binding => binding.Key).Distinct()];

    /// <summary>The action's binding in <paramref name="table"/>, else its default, else none.</summary>
    public static HotkeyBinding Of(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table, HotkeyAction action) =>
        table.TryGetValue(action, out var binding) && binding != null ? binding : Defaults.GetValueOrDefault(action) ?? HotkeyBinding.None;

    /// <summary>Whether <paramref name="binding"/> is bound and exactly its modifiers are held.</summary>
    public static bool Matches(HotkeyBinding binding, bool ctrl, bool shift, bool alt) =>
        binding.IsBound && binding.Ctrl == ctrl && binding.Shift == shift && binding.Alt == alt;

    /// <summary>The first pressed action (in <see cref="Order"/>) bound to <paramref name="key"/> with exactly these modifiers, or null.</summary>
    public static HotkeyAction? Match(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table, int key, bool ctrl, bool shift, bool alt)
    {
        foreach (var action in Pressing)
        {
            var binding = Of(table, action);
            if (binding.Key == key && Matches(binding, ctrl, shift, alt))
                return action;
        }
        return null;
    }

    /// <summary>Every key a pressed action is bound to, once each, to poll.</summary>
    public static int[] Keys(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table) =>
        [.. Pressing.Select(action => Of(table, action)).Where(binding => binding.IsBound).Select(binding => binding.Key).Distinct()];

    /// <summary>
    /// The pairs of pressed actions (the cutscene's among them), or of free camera keys, bound to the same key with the same modifiers: only the
    /// first of each pair fires. A free camera key and a pressed action aren't listed: with the game in front, a flying camera's key is the
    /// camera's (<see cref="YieldsToCamera"/>), and with the posing window in front, both run.
    /// </summary>
    public static List<(HotkeyAction First, HotkeyAction Second)> Conflicts(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table)
    {
        var conflicts = new List<(HotkeyAction, HotkeyAction)>();
        foreach (var group in new HotkeyAction[][] { [.. Pressing, .. Cutscene, HotkeyAction.ToggleGuides, HotkeyAction.TakePhoto], Flight })
            for (var i = 0; i < group.Length; i++)
            for (var j = i + 1; j < group.Length; j++)
            {
                var a = Of(table, group[i]);
                if (a.IsBound && a == Of(table, group[j]))
                    conflicts.Add((group[i], group[j]));
            }
        return conflicts;
    }

    /// <summary>Whether a pressed action is bound to a key with no modifiers on Escape, which also closes windows and popups.</summary>
    public static bool UsesPlainEscape(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table) =>
        Pressing.Any(action => Of(table, action) is { Key: Escape, Ctrl: false, Shift: false, Alt: false });

    /// <summary>
    /// Whether a plain Escape runs an action now: the action bound to it, Clear selection only while bones are
    /// <paramref name="selected"/>. On those frames Escape mustn't close the window too.
    /// </summary>
    public static bool EscapeFires(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table, bool selected) =>
        Match(table, Escape, false, false, false) is { } action && (action != HotkeyAction.ClearSelection || selected);

    /// <summary>
    /// The binding the window must stop taking from the game now: Clear selection's while no bone is <paramref name="selected"/> (and it is
    /// the action its key and modifiers run), so its key, once asked about, goes back to the game until bones are selected again. Null when
    /// none.
    /// </summary>
    public static HotkeyBinding? Unasked(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table, bool selected)
    {
        var binding = Of(table, HotkeyAction.ClearSelection);
        return !selected && binding.IsBound && Match(table, binding.Key, binding.Ctrl, binding.Shift, binding.Alt) == HotkeyAction.ClearSelection
            ? binding
            : null;
    }

    /// <summary>The modifiers held, as one number: Ctrl 1, Shift 2, Alt 4.</summary>
    public static int Modifiers(bool ctrl, bool shift, bool alt) => (ctrl ? 1 : 0) | (shift ? 2 : 0) | (alt ? 4 : 0);

    /// <summary>
    /// Whether the posing window takes <paramref name="key"/> from the game with <paramref name="held"/> (<see cref="Modifiers"/>) down: only
    /// when a shortcut asked about it with exactly those modifiers (<paramref name="asked"/>), so a Shift+Z binding leaves a plain Z to the
    /// game. A plain Escape is never taken this way: it closes windows, and is taken only on the frames it closes a popup or runs its
    /// action (<see cref="EscapeFires"/>).
    /// </summary>
    public static bool Takes(int key, IReadOnlySet<int> asked, int held) => !(key == Escape && held == 0) && asked.Contains(held);

    /// <summary>
    /// The keyboard half of the hotkeys' rule (<see cref="BonesListening"/> adds the pick): never while a field takes text
    /// (<paramref name="wantText"/>); with the Posing window in front (<paramref name="windowFocused"/>, itself or a child), or with the game
    /// in front in GPose when no other window or field wants the keyboard and no game text field has it (as the cutscene's keys are read).
    /// Outside GPose the game keeps its plain keys, such as [ and ].
    /// </summary>
    public static bool Listening(bool windowFocused, bool wantText, bool gposing, bool gameInFront, bool wantKeyboard, bool gameTyping) =>
        !wantText && (windowFocused || gposing && gameInFront && !wantKeyboard && !gameTyping);

    /// <summary>
    /// Whether the bone hotkeys, Escape's action among them, run now (R1b): as <see cref="Listening"/>, and with the game in front only while
    /// the main window has an actor picked (<paramref name="actorPicked"/>). With the Posing window in front they run whatever is picked, so
    /// its keys work while the prop, light or camera editor stays open; with the game in front a key left for another editor's handles
    /// doesn't move the bones.
    /// </summary>
    public static bool BonesListening(bool windowFocused, bool actorPicked, bool wantText, bool gposing, bool gameInFront, bool wantKeyboard, bool gameTyping) =>
        (windowFocused || actorPicked) && Listening(windowFocused, wantText, gposing, gameInFront, wantKeyboard, gameTyping);

    /// <summary>Whether the action is one of the undo keys: the pose's undo and redo, the camera's own and the scene's own.</summary>
    public static bool IsUndoKey(HotkeyAction action) =>
        action is HotkeyAction.Undo or HotkeyAction.Redo or HotkeyAction.RedoAlternate or HotkeyAction.CameraUndo or HotkeyAction.CameraRedo
            or HotkeyAction.SceneUndo or HotkeyAction.SceneRedo;

    /// <summary>
    /// The action a pressed key runs: with the mouse over the camera's section (<paramref name="cameraHovered"/>), the pose's undo undoes the
    /// camera and its redo keys redo it; else, while a light, a prop, the world or the effects are picked and the Posing window isn't in front
    /// (<paramref name="scene"/>), they act on the scene; anything else runs as bound.
    /// </summary>
    public static HotkeyAction Route(HotkeyAction action, bool cameraHovered, bool scene = false) => !cameraHovered && !scene ? action : action switch
    {
        HotkeyAction.Undo => cameraHovered ? HotkeyAction.CameraUndo : HotkeyAction.SceneUndo,
        HotkeyAction.Redo or HotkeyAction.RedoAlternate => cameraHovered ? HotkeyAction.CameraRedo : HotkeyAction.SceneRedo,
        _ => action,
    };

    /// <summary>
    /// The main window's pick can stay on World even after a bone is clicked. While its gizmo is visible, the mode switch listens
    /// with either window or the game in front regardless of the pick, like undo. Other bone keys keep <see cref="BonesListening"/>.
    /// </summary>
    public static bool Runs(HotkeyAction action, bool posingFocused, bool mainFocused, bool actorPicked, bool wantText, bool gposing, bool gameInFront,
        bool wantKeyboard, bool gameTyping, bool boneGizmoShown = false)
    {
        if (action == HotkeyAction.ToggleGizmoMode && boneGizmoShown)
            return gposing && !gameTyping && Listening(posingFocused || mainFocused, wantText, gposing, gameInFront, wantKeyboard, gameTyping);
        return IsUndoKey(action)
            ? Listening(posingFocused || mainFocused, wantText, gposing, gameInFront, wantKeyboard, gameTyping)
            : BonesListening(posingFocused, actorPicked, wantText, gposing, gameInFront, wantKeyboard, gameTyping);
    }

    /// <summary>
    /// Whether a pressed action on <paramref name="key"/> stands aside for the free camera: only with the game in front (not
    /// <paramref name="windowFocused"/>), while the camera is <paramref name="flying"/> and the key is one of its held keys
    /// (<see cref="FlightKeys"/>), or on the Escape that just left it (<paramref name="leftOnEscape"/>), so one press doesn't do both.
    /// </summary>
    public static bool YieldsToCamera(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table, int key, bool windowFocused, bool flying, bool leftOnEscape) =>
        !windowFocused && (flying && FlightKeys(table).Contains(key) || leftOnEscape && key == Escape);

    public static string Name(HotkeyAction action) => action switch
    {
        HotkeyAction.Undo => "Undo",
        HotkeyAction.Redo => "Redo",
        HotkeyAction.RedoAlternate => "Redo (second key)",
        HotkeyAction.SceneUndo => "Scene: undo",
        HotkeyAction.SceneRedo => "Scene: redo",
        HotkeyAction.ToggleGizmoMode => "Gizmo: Move / Rotate",
        HotkeyAction.ToggleAxes => "Switch gizmo axes",
        HotkeyAction.ToggleBallAxes => "Switch ball axes",
        HotkeyAction.ToggleOverlay => "Bone overlay",
        HotkeyAction.ToggleIk => "Toggle IK",
        HotkeyAction.CycleMirrorMode => "Mirror mode",
        HotkeyAction.ClearSelection => "Clear selection",
        HotkeyAction.SelectParent => "Select parent",
        HotkeyAction.CameraNext => "Camera: next",
        HotkeyAction.CameraPrevious => "Camera: previous",
        HotkeyAction.FreeForward => "Free camera: forward",
        HotkeyAction.FreeBack => "Free camera: back",
        HotkeyAction.FreeLeft => "Free camera: left",
        HotkeyAction.FreeRight => "Free camera: right",
        HotkeyAction.FreeUp => "Free camera: up",
        HotkeyAction.FreeUpAlternate => "Free camera: up (second key)",
        HotkeyAction.FreeDown => "Free camera: down",
        HotkeyAction.FreeFaster => "Free camera: faster",
        HotkeyAction.FreeSlower => "Free camera: slower",
        HotkeyAction.CameraUndo => "Camera: undo",
        HotkeyAction.CameraRedo => "Camera: redo",
        HotkeyAction.CutscenePlayStop => "Cutscene: play or stop",
        HotkeyAction.CutsceneStop => "Cutscene: stop",
        HotkeyAction.ToggleGuides => "Toggle guides",
        HotkeyAction.TakePhoto => "Take a photo",
        HotkeyAction.RedrawActors => "Redraw actors",
        _ => action.ToString(),
    };

    /// <summary>"Ctrl+Shift+Z", the key named by <paramref name="keyName"/>; "None" when unbound.</summary>
    public static string Describe(HotkeyBinding binding, Func<int, string> keyName) =>
        !binding.IsBound ? "None" : (binding.Ctrl ? "Ctrl+" : "") + (binding.Shift ? "Shift+" : "") + (binding.Alt ? "Alt+" : "") + keyName(binding.Key);
}
