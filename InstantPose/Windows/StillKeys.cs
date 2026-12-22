using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;
using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// Escape stops a still being taken (one being saved goes on), with the game or one of our windows in front and nothing taking text, and does nothing else that press:
/// it stays away from the game until it is let go, or GPose would end on it, and the windows and the free camera leave it alone
/// (<see cref="StillRun.EscapeHeld"/>). On the framework tick, before the game's update reads the keys, as <see cref="FreeCameraKeys"/> does.
/// The photo is here too: its key, read on the same tick, and the main window's button take a still of one frame, and how it ended is told
/// in the still's own words, since the Effects page that shows them may not be open.
/// </summary>
/// <param name="folder">The folder stills go to.</param>
/// <param name="tell">Shows a photo's outcome, or why it was refused, and whether it went wrong.</param>
internal sealed class StillKeys(PoseSession session, PoseEditor editor, ShortcutKeys keys, Func<string> folder, Action<string, bool> tell)
{
    private bool photoKeyDown;
    private bool photo;

    /// <summary>One frame as it shows, our effects in it and the UI not: no shift, so no wait beyond the frame already on its way.</summary>
    public void TakePhoto()
    {
        if (session.Still.Start(new StillOptions(1, StillOptics.MinSettle, false, folder())) is { } refused)
            tell(refused, true);
        else
            photo = true;
    }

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
        if (photo && still is { State: StillState.Idle, Message: { } message })
        {
            photo = false;
            tell(message, still.Failed);
        }
        PhotoKey();
    }

    /// <summary>The photo's key this tick, taken from the game while held; a press takes one photo, however long it is held.</summary>
    private void PhotoKey()
    {
        var table = editor.HotkeyTable;
        var binding = Hotkeys.Of(table, HotkeyAction.TakePhoto);
        var wasDown = photoKeyDown;
        photoKeyDown = binding.IsBound && ShortcutKeys.Down((VirtualKey)binding.Key);
        if (!photoKeyDown || !Hotkeys.PhotoListens(table, ImGui.GetIO().WantTextInput, session.GPose.IsGPosing, FreeCameraKeys.GameInFront(), ShortcutKeys.GameTyping(),
                session.Cutscene.State == CutsceneState.Playing, session.CameraControl.Flight != null))
            return;
        if (Hotkeys.Matches(binding, ShortcutKeys.Down(VirtualKey.CONTROL), ShortcutKeys.Down(VirtualKey.SHIFT), ShortcutKeys.Down(VirtualKey.MENU)))
            keys.TakeFromGame((VirtualKey)binding.Key);
        if (Hotkeys.Pressed(binding, wasDown, key => ShortcutKeys.Down((VirtualKey)key)))
            TakePhoto();
    }
}
