using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The actor presets window (R1a), drawing the <see cref="PresetPanel"/> the <see cref="PosingWindow"/> owns. Presets are made and edited
/// anywhere, so it works outside GPose and with the main window closed; they spawn only in GPose. The Actors + menu and the main window's
/// outside-GPose state open it; its open state isn't saved. Framework thread only.
/// </summary>
internal sealed class PresetsWindow : ToolWindow
{
    private readonly PosingWindow posing;
    private readonly EscapeGuard escape;

    public PresetsWindow(PosingWindow posing, ShortcutKeys keys)
        : base("Actor presets###instantpose-presets")
    {
        this.posing = posing;
        escape = new EscapeGuard(keys, () => posing.EscapeRanThisFrame);
        Size = new Vector2(420, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    protected override void DrawContent()
    {
        // Escape that closes the preset editor or a picker, or whose action clears the selection at the frame's end, mustn't close the window or
        // reach the game (GPose would end).
        RespectCloseHotkey = escape.Respect(EscapeGuard.PopupFocused() || posing.EscapeStillToRun());
        posing.ShareKeyboard();
        if (posing.Editor is not { } editor || posing.Roster is not { } roster)
        {
            Ui.EmptyState(FontAwesomeIcon.Users, "Loading…");
            return;
        }
        posing.ActorPresets.Draw(editor.Session, roster);
    }
}
