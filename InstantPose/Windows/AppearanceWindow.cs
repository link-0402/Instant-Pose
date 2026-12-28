using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Appearance window: Open Penumbra (Penumbra's own window, through its IPC), then the look editor (<see cref="AppearancePanel"/>, the
/// Posing window's Appearance tab until f765501) on the actor picked in the main window's list, the one the Posing window poses; its name is
/// the subtitle. With no actor picked it edits your GPose copy. Drawn only while the main window is open, as the Animation window; its open state is saved.
/// The .chara and MCDF actions are the posing core's (<see cref="PosingWindow.Charas"/>, <see cref="PosingWindow.Mcdf"/>), shared with the
/// Bridge. Framework thread only.
/// </summary>
internal sealed class AppearanceWindow : ToolWindow
{
    private readonly PosingWindow posing;
    private readonly Configuration config;
    private readonly Action save;
    private readonly EscapeGuard escape;
    private readonly AppearancePanel panel;
    private readonly FileDialogManager dialogs = new();

    // Why Open Penumbra last failed, until it next works.
    private string? penumbraProblem;

    public AppearanceWindow(PosingWindow posing, Configuration config, Action save, ITextureProvider textures, ShortcutKeys keys)
        : base("Appearance###instantpose-appearance")
    {
        this.posing = posing;
        this.config = config;
        this.save = save;
        escape = new EscapeGuard(keys, () => posing.EscapeRanThisFrame);
        panel = new AppearancePanel(textures, posing.CloseOnEscape);
        Size = new Vector2(460, 660);
        SizeCondition = ImGuiCond.FirstUseEver;
        IsOpen = config.ShowAppearanceWindow;
    }

    /// <summary>Drawn only while the main window is open, as the Posing and Animation windows.</summary>
    public override bool DrawConditions() => posing.MainOpen;

    public override void OnOpen() => Remember(true);

    public override void OnClose() => Remember(false);

    private void Remember(bool open)
    {
        if (config.ShowAppearanceWindow == open)
            return;
        config.ShowAppearanceWindow = open;
        save();
    }

    protected override void DrawContent()
    {
        DrawWindow();
        dialogs.Draw();
    }

    private void DrawWindow()
    {
        // Escape that closes a picker or a colour popup, or whose action clears the selection at the frame's end, mustn't close the window or
        // reach the game (GPose would end).
        RespectCloseHotkey = escape.Respect(EscapeGuard.PopupFocused() || posing.EscapeStillToRun());
        posing.ShareKeyboard();
        Subtitle = null;
        if (posing.Editor is not { } editor)
        {
            Ui.EmptyState(FontAwesomeIcon.UserEdit, "Loading…");
            return;
        }
        // The picked actor as the session has it now, as the Posing window reads it.
        editor.Refresh();
        var session = editor.Session;
        DrawOpenPenumbra(session);
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.UserEdit, "Not in GPose", "Enter GPose to change an actor's look.");
            return;
        }
        var index = ScenePicks.AppearanceActor(posing.Pick, editor.Actor?.ObjectIndex, session.YourCopy.Index);
        if (session.Tracker.Find(index) is not { } actor || editor.Theirs(index))
        {
            Ui.Hint("Pick an actor in the list to change its look.");
            return;
        }
        Subtitle = posing.Roster?.Row(actor.ObjectIndex)?.Shown;
        panel.Draw(session, actor, posing.Charas, posing.Mcdf, dialogs);
    }

    /// <summary>
    /// Open Penumbra, on the row the editor's Revert follows: no actor or GPose needed, and not gated by the Allow switch, since opening a
    /// window changes nothing. Why the last click failed shows over it while Penumbra is there; it goes when Penumbra does, as the button's
    /// tooltip then says why.
    /// </summary>
    private void DrawOpenPenumbra(PoseSession session)
    {
        var available = session.Collections.Available;
        if (!available)
            penumbraProblem = null;
        if (penumbraProblem != null)
            Ui.Banner("appearance-penumbra-problem", Severity.Warning, penumbraProblem);
        if (Ui.IconTextButton(FontAwesomeIcon.ExternalLinkAlt, "Open Penumbra",
                available ? "Open Penumbra's window on its Mods tab." : "Penumbra isn't loaded or its version isn't supported.", enabled: available))
            penumbraProblem = session.Collections.OpenWindow();
    }
}
