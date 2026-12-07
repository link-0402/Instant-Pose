using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;

namespace InstantPose.Windows;

/// <summary>
/// The composition guides (<see cref="CameraGuides"/>) hang off the camera keys, which the camera editor, the overlay and the Bridge already
/// hold, and their toggle key is read on the same tick as the free camera's: in GPose, with the game window in front and nothing taking text
/// (or the posing window having the keyboard), as the cutscene's keys are, so it works with the windows closed.
/// </summary>
internal sealed partial class FreeCameraKeys
{
    private CameraGuides? guides;

    public CameraGuides Guides => guides ??= new CameraGuides(config, save);

    /// <summary>The toggle key this tick, taken from the game while held; <paramref name="window"/>: the posing window has the keyboard.</summary>
    private void GuideKey(bool window)
    {
        var binding = Hotkeys.Of(editor.HotkeyTable, HotkeyAction.ToggleGuides);
        var io = ImGui.GetIO();
        var ours = binding.IsBound && session.GPose.IsGPosing && !io.WantTextInput && GameInFront() && !ShortcutKeys.GameTyping() &&
                   (!io.WantCaptureKeyboard || window);
        var down = ours && ShortcutKeys.Down((VirtualKey)binding.Key) &&
                   Hotkeys.Matches(binding, ShortcutKeys.Down(VirtualKey.CONTROL), ShortcutKeys.Down(VirtualKey.SHIFT), ShortcutKeys.Down(VirtualKey.MENU));
        if (down)
            keys.TakeFromGame((VirtualKey)binding.Key);
        Guides.Key(down);
    }
}
