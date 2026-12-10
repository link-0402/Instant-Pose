using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace InstantPose.Windows;

/// <summary>
/// The posing window's shortcut keys. Real key presses don't always reach ImGui: in GPose the game's key state had C and
/// Q down while ImGui never saw them, and Q lowered the camera instead. So a key also counts when the game's key state has
/// it, and a key taken from there is cleared so the game doesn't act on it as well. Clearing it while drawing is too late,
/// though: the game has already acted on it that frame. So while the window listens for them (<see cref="Claim"/>: it has the
/// keyboard, or the game has it in GPose), the
/// shortcut keys are taken from the game's state at the start of the next game frame, before the camera reads them, and
/// kept for the draw. Copied from Instant Edit's <c>Ui/Timeline/ShortcutKeys.cs</c>, with its exact-modifier key bindings
/// (<see cref="Pressed(HotkeyBinding)"/>) and its <c>ClaimOnly</c> as <see cref="Withhold"/> (one key, whatever has the keyboard),
/// and without the keys it takes for the posed character.
/// </summary>
internal sealed partial class ShortcutKeys : IDisposable
{
    private readonly IKeyState keys;
    private readonly IFramework framework;
    // Keys a shortcut has asked about: the ones taken from the game while the window listens (Claim), each only
    // with exactly the modifiers one of its shortcuts needs held (Hotkeys.Modifiers, Hotkeys.Takes).
    private readonly Dictionary<VirtualKey, HashSet<int>> watched = [];
    // Keys the next game frame takes whatever has the keyboard (Withhold).
    private readonly HashSet<VirtualKey> withheld = [];
    // Keys taken from the game's state at the start of this game frame, for this frame's draw.
    private readonly HashSet<VirtualKey> taken = [];
    // Keys that were pressed and are still held down: their key repeats aren't new presses.
    private readonly HashSet<VirtualKey> held = [];
    private int frame = -1;
    private bool claimed;

    public ShortcutKeys(IKeyState keys, IFramework framework)
    {
        this.keys = keys;
        this.framework = framework;
        framework.Update += Take;
    }

    public bool Ctrl => ImGui.GetIO().KeyCtrl || Down(VirtualKey.CONTROL);
    public bool Shift => ImGui.GetIO().KeyShift || Down(VirtualKey.SHIFT);
    public bool Alt => ImGui.GetIO().KeyAlt || Down(VirtualKey.MENU);

    public void Dispose() => framework.Update -= Take;

    /// <summary>
    /// The window listens for its shortcut keys this frame (it has the keyboard, or the game has it in GPose); the next game frame
    /// takes the shortcut keys from the game. Key handlers call it each frame they listen.
    /// </summary>
    public void Claim() => claimed = true;

    /// <summary>
    /// The next game frame takes <paramref name="key"/> from the game whatever has the keyboard, even a text field (Instant Edit's
    /// <c>ClaimOnly</c>, without its modifier rule): Escape on the frames it closes a popup or clears the selection, so GPose doesn't end too.
    /// </summary>
    public void Withhold(VirtualKey key) => withheld.Add(key);

    /// <summary>
    /// Takes a key held down from the game's key state now, so the game doesn't act on it this frame (Instant Edit's <c>FreeCamera.Take</c>):
    /// the free camera's keys, on the framework tick before the game's update reads them.
    /// </summary>
    public void TakeFromGame(VirtualKey key)
    {
        if (keys.IsVirtualKeyValid(key) && keys[key])
            keys[key] = false;
    }

    /// <summary>Whether <paramref name="binding"/> went down this frame, with exactly its modifiers held (Instant Edit's <c>Pressed(KeyBinding)</c>).</summary>
    public bool Pressed(HotkeyBinding binding) =>
        Hotkeys.Matches(binding, Ctrl, Shift, Alt) &&
        Pressed(Dalamud.Interface.Utility.ImGuiHelpers.VirtualKeyToImGuiKey((VirtualKey)binding.Key), (VirtualKey)binding.Key,
            Hotkeys.Modifiers(binding.Ctrl, binding.Shift, binding.Alt));

    /// <summary>Forgets the keys the shortcuts asked about, as when a hotkey is bound again: a key no binding uses any more stays the game's.</summary>
    public void Forget()
    {
        watched.Clear();
        taken.Clear();
    }

    /// <summary>
    /// Stops taking <paramref name="binding"/>'s key with its modifiers from the game, until a shortcut asks about it again (Clear
    /// selection with nothing selected, <see cref="Hotkeys.Unasked"/>).
    /// </summary>
    public void Unask(HotkeyBinding binding)
    {
        if (binding.IsBound && watched.TryGetValue((VirtualKey)binding.Key, out var asked))
            asked.Remove(Hotkeys.Modifiers(binding.Ctrl, binding.Shift, binding.Alt));
    }

    /// <summary>Forgets released keys, once a frame.</summary>
    public void Refresh()
    {
        var now = ImGui.GetFrameCount();
        if (now == frame)
            return;
        frame = now;
        held.RemoveWhere(key => !Down(key));
    }

    /// <summary>
    /// Whether the key went down this frame (with <paramref name="repeat"/>, also its key repeats). <paramref name="modifiers"/>
    /// (<see cref="Hotkeys.Modifiers"/>) are the ones its shortcut needs held: the game's key is taken only with exactly those.
    /// </summary>
    public bool Pressed(ImGuiKey key, VirtualKey virtualKey, int modifiers, bool repeat = false)
    {
        Refresh();
        if (!watched.TryGetValue(virtualKey, out var asked))
            watched[virtualKey] = asked = [];
        asked.Add(modifiers);
        // A virtual key ImGui has no name for is read from the game's state alone.
        if (key != ImGuiKey.None && ImGui.IsKeyPressed(key, repeat))
        {
            // The game's own repeats of this held key aren't new presses.
            held.Add(virtualKey);
            return true;
        }
        if (!taken.Remove(virtualKey))
        {
            // Keys typed into the game's chat are the game's, not shortcuts.
            if (!keys.IsVirtualKeyValid(virtualKey) || !keys[virtualKey] || GameTyping())
                return false;
            keys[virtualKey] = false;
        }
        // The game sets the key again on each key repeat, so clearing it never hides a new press.
        return held.Add(virtualKey) || repeat;
    }

    // Runs before the game's own update, which is where the GPose camera reads the keys.
    private void Take(IFramework _)
    {
        taken.Clear();
        foreach (var key in withheld)
        {
            if (!keys.IsVirtualKeyValid(key) || !keys[key])
                continue;
            keys[key] = false;
            taken.Add(key);
        }
        withheld.Clear();
        if (!claimed)
            return;
        claimed = false;
        if (GameTyping())
            return;
        var held = Hotkeys.Modifiers(Down(VirtualKey.CONTROL), Down(VirtualKey.SHIFT), Down(VirtualKey.MENU));
        foreach (var (key, asked) in watched)
        {
            // A key no shortcut fires with these modifiers is the game's (a plain Z in GPose, or a Z bound only with Shift).
            if (!Hotkeys.Takes((int)key, asked, held) || !keys.IsVirtualKeyValid(key) || !keys[key])
                continue;
            keys[key] = false;
            taken.Add(key);
        }
    }

    /// <summary>Whether the key is held down now, wherever the keyboard is.</summary>
    internal static bool Down(VirtualKey key) => (GetAsyncKeyState((int)key) & 0x8000) != 0;

    /// <summary>A game text field (chat, a search box) has the keyboard. Game thread only.</summary>
    internal static unsafe bool GameTyping()
    {
        var module = RaptureAtkModule.Instance();
        return module != null && module->AtkModule.IsTextInputActive();
    }

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int key);
}
