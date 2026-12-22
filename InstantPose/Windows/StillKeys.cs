using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;
using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// Escape stops a still being taken (one being saved goes on), with the game or one of our windows in front and nothing taking text, and does nothing else that press:
/// it stays away from the game until it is let go, or GPose would end on it, and the windows and the free camera leave it alone
/// (<see cref="StillRun.EscapeHeld"/>). On the framework tick, before the game's update reads the keys, as <see cref="FreeCameraKeys"/> does.
/// </summary>
internal sealed class StillKeys(PoseSession session, ShortcutKeys keys)
{
    public void Tick(IFramework framework)
    {
        var still = session.Still;
        if (still.EscapeHeld)
            still.EscapeHeld = ShortcutKeys.Down(VirtualKey.ESCAPE);
        else if ((still.Running || still.State == StillState.Saving) && ShortcutKeys.Down(VirtualKey.ESCAPE) && FreeCameraKeys.GameInFront() && !ImGui.GetIO().WantTextInput && !ShortcutKeys.GameTyping())
        {
            still.Cancel();
            still.EscapeHeld = true;
        }
        if (still.EscapeHeld)
            keys.TakeFromGame(VirtualKey.ESCAPE);
    }
}
