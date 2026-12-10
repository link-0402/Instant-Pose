using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The scene file window (R1a): a Save as's capture (<see cref="SceneSaver.DrawCapture"/>) and a load's options, progress and report
/// (<see cref="SceneLoadPanel.Draw"/>), or an empty state while there is none. The main window's Scene menu (Save as, Load) and a scene picked
/// in the scene library open it; its open state isn't saved. Framework thread only.
/// </summary>
internal sealed class SceneFileWindow : ToolWindow
{
    private readonly PosingWindow posing;
    private readonly EscapeGuard escape;
    private readonly FileDialogManager dialogs = new();

    public SceneFileWindow(PosingWindow posing, ShortcutKeys keys)
        : base("Scene file###instantpose-scene-file")
    {
        this.posing = posing;
        escape = new EscapeGuard(keys, () => posing.EscapeRanThisFrame);
        Size = new Vector2(420, 460);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>Opens the window, in front.</summary>
    public void Show()
    {
        IsOpen = true;
        BringToFront();
    }

    protected override void DrawContent()
    {
        DrawWindow();
        dialogs.Draw();
    }

    private void DrawWindow()
    {
        // Escape that closes a popup (a file dialog's list, the load's pickers), or whose action clears the selection at the frame's end, mustn't
        // close the window or reach the game (GPose would end).
        RespectCloseHotkey = escape.Respect(EscapeGuard.PopupFocused() || posing.EscapeStillToRun());
        posing.ShareKeyboard();
        var capture = posing.Scene?.HasCapture == true;
        var load = posing.SceneLoadPanel?.HasContent == true;
        if (!capture && !load)
        {
            Ui.EmptyState(FontAwesomeIcon.FileImport, "No scene file", "Save or load a scene from the Scene menu in the main window.");
            return;
        }
        if (posing.Editor?.Session.GPose.IsGPosing != true)
            Ui.Banner("scene-file-gpose", Severity.Info, "Scenes need GPose.");
        if (capture)
            posing.Scene!.DrawCapture(dialogs);
        if (load)
        {
            if (capture)
                ImGui.Spacing();
            posing.SceneLoadPanel!.Draw(dialogs);
        }
    }
}
