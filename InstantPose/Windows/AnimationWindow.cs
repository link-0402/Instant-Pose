using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Animation window: game animations played on the ticked GPose actors (<see cref="AnimationPlayer"/>), with Pause, Stop, Restart
/// together, a speed and the list to play from (<see cref="AnimationControls"/>), and the way to the Slappy window. The ticks
/// start from the main window's picked actors each time the window opens. A GPose Together member's actor (a stand-in, their spawn) can't be
/// ticked: its member plays it. Its open state is saved. Framework thread only.
/// </summary>
internal sealed class AnimationWindow : ToolWindow
{

    private readonly PosingWindow posing;
    private readonly Configuration config;
    private readonly Action save;
    private readonly EscapeGuard escape;
    private readonly List<ActorId> ticked = [];
    private bool seed = true;
    private readonly AnimationControls controls = new("Tick an actor first.");

    /// <summary>Last frame's height of what follows the animation list, which the list leaves room for.</summary>
    private float belowListHeight;

    public AnimationWindow(PosingWindow posing, Configuration config, Action save, IDataManager data, ShortcutKeys keys)
        : base("Animation###instantpose-animation")
    {
        this.posing = posing;
        this.config = config;
        this.save = save;
        escape = new EscapeGuard(keys, () => posing.EscapeRanThisFrame);
        Size = new Vector2(340, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
        IsOpen = config.ShowAnimationWindow;
    }

    /// <summary>Drawn only while the main window is open, as the Posing window; what plays goes on either way.</summary>
    public override bool DrawConditions() => posing.MainOpen;

    public override void OnOpen()
    {
        seed = true;
        Remember(true);
    }

    public override void OnClose() => Remember(false);

    private void Remember(bool open)
    {
        if (config.ShowAnimationWindow == open)
            return;
        config.ShowAnimationWindow = open;
        save();
    }

    protected override void DrawContent()
    {
        RespectCloseHotkey = escape.Respect(EscapeGuard.PopupFocused() || posing.EscapeStillToRun());
        posing.ShareKeyboard();
        if (posing.Editor is not { } editor)
        {
            Ui.EmptyState(FontAwesomeIcon.Film, "Loading…");
            return;
        }
        var session = editor.Session;
        var actors = session.Tracker.Actors;
        // A member's actor is theirs to play: never ticked.
        ticked.RemoveAll(id => session.Tracker.Find(id.ObjectIndex)?.Address != id.Address || editor.Theirs(id.ObjectIndex));
        if (seed && actors.Count > 0)
        {
            seed = false;
            ticked.Clear();
            ticked.AddRange(session.Picks.Picked.Where(id => session.Tracker.Find(id.ObjectIndex)?.Address == id.Address && !editor.Theirs(id.ObjectIndex)));
        }
        var targets = actors.Where(actor => ticked.Contains(new ActorId(actor.ObjectIndex, actor.Address))).ToList();
        DrawActors(session, editor, actors);
        ImGui.Spacing();
        controls.DrawTransport(session.Animations, targets);
        ImGui.Spacing();
        controls.DrawPicker(session, targets, belowListHeight);
        var belowList = ImGui.GetCursorPosY();
        ImGui.Spacing();
        DrawSlappy(session);
        belowListHeight = ImGui.GetCursorPosY() - belowList;
    }

    /// <summary>The checklist of tracked actors, each with what it plays and why its last play was refused; a member's actor greyed, with who plays it.</summary>
    private void DrawActors(PoseSession session, PoseEditor editor, IReadOnlyList<ActorPose> actors)
    {
        Ui.SectionHeader("Actors");
        if (!session.GPose.IsGPosing)
        {
            Ui.HintWrapped(AnimationRules.NotInGPose);
            return;
        }
        if (actors.Count == 0)
        {
            Ui.HintWrapped("No actors in the scene.");
            return;
        }
        List<ActorRow>? rows = null;
        foreach (var actor in actors)
        {
            var id = new ActorId(actor.ObjectIndex, actor.Address);
            ImGui.PushID(actor.ObjectIndex);
            var theirs = editor.Theirs(actor.ObjectIndex);
            var on = ticked.Contains(id);
            using (Ui.Disabled(theirs))
                if (Ui.Checkbox($"{session.ShownName(actor)}##tick", ref on) && !theirs)
                {
                    if (on)
                        ticked.Add(id);
                    else
                        ticked.Remove(id);
                }
            ImGui.Indent();
            if (theirs)
            {
                rows ??= posing.Roster?.Rows();
                var row = rows?.FirstOrDefault(each => each.Index == actor.ObjectIndex);
                Ui.Muted(AnimationRules.PlayedBy(row?.Member != null ? row.Shown : row?.Creator));
            }
            AnimationControls.DrawStatus(session.Animations, actor);
            ImGui.Unindent();
            ImGui.PopID();
        }
    }

    /// <summary>The way to Slappy &amp; Grabby's links while it is installed.</summary>
    private void DrawSlappy(PoseSession session)
    {
        if (session.Slappy.Availability == SlappyAvailability.NotInstalled || posing.SlappyWindow is not { } window)
            return;
        Ui.HintWrapped("Link actors with Slappy & Grabby in its own window.");
        if (Ui.IconTextButton(FontAwesomeIcon.Link, "Open Slappy", "Show the Slappy window.", enabled: !window.IsOpen))
            window.IsOpen = true;
    }
}
