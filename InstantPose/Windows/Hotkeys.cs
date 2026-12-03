namespace InstantPose.Windows;

/// <summary>What a hotkey does (after Brio's <c>InputAction</c>, its posing actions).</summary>
public enum HotkeyAction
{
    Undo,
    Redo,

    /// <summary>Redo's second key: today's Ctrl+Y next to Ctrl+Shift+Z.</summary>
    RedoAlternate,
    GizmoTranslate,
    GizmoRotate,
    GizmoScale,
    GizmoUniversal,

    /// <summary>Bone axes and character axes, in turn.</summary>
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
/// bindings two actions share. Pure; the offline tests compile this file.
/// </summary>
internal static class Hotkeys
{
    public const int Escape = 0x1B;
    public const int M = 0x4D;
    public const int O = 0x4F;
    public const int Y = 0x59;
    public const int Z = 0x5A;

    /// <summary>The [ and ] keys (VK_OEM_4, VK_OEM_6).</summary>
    public const int OpenBracket = 0xDB;
    public const int CloseBracket = 0xDD;

    public static readonly HotkeyAction[] Order = Enum.GetValues<HotkeyAction>();

    /// <summary>
    /// The defaults: undo and redo as before, Ctrl+M for the mirror mode (Brio's toggle-link key, here with Ctrl so a plain M stays the
    /// game's), Ctrl+O for the overlay (Brio's), Escape to clear the selection (Brio's <c>Posing_Esc</c>), and ] and [ for the next and the
    /// camera before (Ktisis's <c>CameraNextAction</c> and <c>CameraPreviousAction</c>; Brio has no camera cycle key). The gizmo and the other
    /// toggles are unbound, as Brio leaves its tool keys: plain letters are the game's movement and camera keys.
    /// </summary>
    public static IReadOnlyDictionary<HotkeyAction, HotkeyBinding> Defaults { get; } = new Dictionary<HotkeyAction, HotkeyBinding>
    {
        [HotkeyAction.Undo] = new(Z, Ctrl: true),
        [HotkeyAction.Redo] = new(Z, Ctrl: true, Shift: true),
        [HotkeyAction.RedoAlternate] = new(Y, Ctrl: true),
        [HotkeyAction.CycleMirrorMode] = new(M, Ctrl: true),
        [HotkeyAction.ToggleOverlay] = new(O, Ctrl: true),
        [HotkeyAction.ClearSelection] = new(Escape),
        [HotkeyAction.CameraNext] = new(CloseBracket),
        [HotkeyAction.CameraPrevious] = new(OpenBracket),
    };

    /// <summary>The action's binding in <paramref name="table"/>, else its default, else none.</summary>
    public static HotkeyBinding Of(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table, HotkeyAction action) =>
        table.TryGetValue(action, out var binding) && binding != null ? binding : Defaults.GetValueOrDefault(action) ?? HotkeyBinding.None;

    /// <summary>Whether <paramref name="binding"/> is bound and exactly its modifiers are held.</summary>
    public static bool Matches(HotkeyBinding binding, bool ctrl, bool shift, bool alt) =>
        binding.IsBound && binding.Ctrl == ctrl && binding.Shift == shift && binding.Alt == alt;

    /// <summary>The first action (in <see cref="Order"/>) bound to <paramref name="key"/> with exactly these modifiers, or null.</summary>
    public static HotkeyAction? Match(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table, int key, bool ctrl, bool shift, bool alt)
    {
        foreach (var action in Order)
        {
            var binding = Of(table, action);
            if (binding.Key == key && Matches(binding, ctrl, shift, alt))
                return action;
        }
        return null;
    }

    /// <summary>Every bound key, once each, to poll.</summary>
    public static int[] Keys(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table) =>
        [.. Order.Select(action => Of(table, action)).Where(binding => binding.IsBound).Select(binding => binding.Key).Distinct()];

    /// <summary>The pairs of actions bound to the same key with the same modifiers: only the first of each pair fires.</summary>
    public static List<(HotkeyAction First, HotkeyAction Second)> Conflicts(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table)
    {
        var conflicts = new List<(HotkeyAction, HotkeyAction)>();
        for (var i = 0; i < Order.Length; i++)
        for (var j = i + 1; j < Order.Length; j++)
        {
            var a = Of(table, Order[i]);
            if (a.IsBound && a == Of(table, Order[j]))
                conflicts.Add((Order[i], Order[j]));
        }
        return conflicts;
    }

    /// <summary>Whether an action already bound to a key with no modifiers uses Escape, which also closes windows and popups.</summary>
    public static bool UsesPlainEscape(IReadOnlyDictionary<HotkeyAction, HotkeyBinding> table) =>
        Order.Any(action => Of(table, action) is { Key: Escape, Ctrl: false, Shift: false, Alt: false });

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

    public static string Name(HotkeyAction action) => action switch
    {
        HotkeyAction.Undo => "Undo",
        HotkeyAction.Redo => "Redo",
        HotkeyAction.RedoAlternate => "Redo (second key)",
        HotkeyAction.GizmoTranslate => "Gizmo: move",
        HotkeyAction.GizmoRotate => "Gizmo: turn",
        HotkeyAction.GizmoScale => "Gizmo: scale",
        HotkeyAction.GizmoUniversal => "Gizmo: move + turn",
        HotkeyAction.ToggleAxes => "Bone or character axes",
        HotkeyAction.ToggleOverlay => "Bones on the character",
        HotkeyAction.ToggleIk => "IK box",
        HotkeyAction.CycleMirrorMode => "Mirror mode",
        HotkeyAction.ClearSelection => "Clear selection",
        HotkeyAction.SelectParent => "Select parent",
        HotkeyAction.CameraNext => "Camera: next",
        HotkeyAction.CameraPrevious => "Camera: previous",
        _ => action.ToString(),
    };

    /// <summary>"Ctrl+Shift+Z", the key named by <paramref name="keyName"/>; "None" when unbound.</summary>
    public static string Describe(HotkeyBinding binding, Func<int, string> keyName) =>
        !binding.IsBound ? "None" : (binding.Ctrl ? "Ctrl+" : "") + (binding.Shift ? "Shift+" : "") + (binding.Alt ? "Alt+" : "") + keyName(binding.Key);
}
