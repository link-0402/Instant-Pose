using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Together;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The GPose Together window (G5b, gpose-together-map section 3.14), opened from the main window's toolbar and <c>/ipose together</c>. Out of a
/// lobby: Create lobby, Join with a code, and the relay address (Create and Join greyed while it is still the placeholder or isn't one). In a
/// lobby: the code (hidden until shown, with Copy), Leave, the state, the members (you, the controller's crown, a version refused or a
/// conflict, their stand-in's state, what they are editing), the controller role's request, give, accept and decline, and Follow. The session's
/// problem shows as a banner. A member's name is masked as "Member N" while Hide player names is on (<see cref="TogetherLocks.Name"/>). Drawn
/// only while the main window is open, as the Appearance window; its open state is saved. Framework thread only.
/// </summary>
internal sealed class TogetherWindow : ToolWindow
{
    private readonly PosingWindow posing;
    private readonly Configuration config;
    private readonly Action save;
    private readonly EscapeGuard escape;
    private readonly Func<TogetherSession?> session;
    private readonly Func<TogetherLocks?> locks;
    private readonly Func<StandIns?> standIns;
    private readonly Func<TogetherIdentity?> identity;
    private readonly Action? endGhost;

    private string code = string.Empty;
    private string relay;
    private bool showCode;
    // The session's state last drawn: a change of it (joined, closed, left) hides the code again and empties the join field.
    private TogetherState? drawnState;

    /// <param name="endGhost">Ends a dev ghost lobby, on Create, Join and Leave here as their dev commands do.</param>
    public TogetherWindow(PosingWindow posing, Configuration config, Action save, ShortcutKeys keys, Func<TogetherSession?> session, Func<TogetherLocks?> locks,
        Func<StandIns?> standIns, Func<TogetherIdentity?> identity, Action? endGhost = null)
        : base("GPose Together###instantpose-together")
    {
        this.posing = posing;
        this.config = config;
        this.save = save;
        this.session = session;
        this.locks = locks;
        this.standIns = standIns;
        this.identity = identity;
        this.endGhost = endGhost;
        escape = new EscapeGuard(keys, () => posing.EscapeRanThisFrame);
        relay = config.TogetherRelay;
        Size = new Vector2(360, 480);
        SizeCondition = ImGuiCond.FirstUseEver;
        IsOpen = config.ShowTogetherWindow;
    }

    /// <summary>Drawn only while the main window is open, as the Appearance window.</summary>
    public override bool DrawConditions() => posing.MainOpen;

    public override void OnOpen() => Remember(true);

    public override void OnClose() => Remember(false);

    private void Remember(bool open)
    {
        if (config.ShowTogetherWindow == open)
            return;
        config.ShowTogetherWindow = open;
        save();
    }

    protected override void DrawContent()
    {
        RespectCloseHotkey = escape.Respect(EscapeGuard.PopupFocused() || posing.EscapeStillToRun());
        posing.ShareKeyboard();
        if (session() is not { } lobby || locks() is not { } view)
        {
            Ui.EmptyState(FontAwesomeIcon.Users, "Not running", "GPose Together starts with Instant Pose's posing core.");
            return;
        }
        if (lobby.State != drawnState)
        {
            drawnState = lobby.State;
            Forget();
        }
        // Masked under Hide player names: a supersede or a declined request names the member.
        if (view.Shown(lobby.Problem) is { } why)
            Ui.Banner("together-problem", lobby.State == TogetherState.Closed ? Severity.Error : Severity.Warning, why);
        if (lobby.Scene?.Problem is { } sceneProblem)
            Ui.Banner("together-scene-problem", Severity.Warning, sceneProblem);
        if (view.Shown(lobby.Note) is { } note)
            Ui.Banner("together-note", Severity.Info, note);
        if (lobby.InLobby || lobby.State == TogetherState.Connecting)
            DrawLobby(lobby, view);
        else
            DrawOutside(lobby);
    }

    /// <summary>Create lobby, Join with a code, and the relay's address.</summary>
    private void DrawOutside(TogetherSession lobby)
    {
        var relayProblem = TogetherTexts.RelayProblem(config.TogetherRelay, Configuration.DefaultTogetherRelay);
        var me = identity();
        if (relayProblem != null)
            Ui.HintWrapped(relayProblem);
        else if (me == null)
            Ui.HintWrapped("Log in to create or join a lobby.");
        var ready = relayProblem == null && me != null;
        Ui.SectionHeader("Lobby");
        if (Ui.PrimaryButton("Create lobby", FontAwesomeIcon.Plus, ready))
        {
            endGhost?.Invoke();
            lobby.Create(me!);
            Forget();
        }
        Ui.Tooltip("Make a lobby and get its code to share.");
        ImGui.Spacing();
        ImGui.SetNextItemWidth(MathF.Max(120 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - UiHelpers.IconTextButtonWidth(FontAwesomeIcon.SignInAlt, "Join") -
                                                                         ImGui.GetStyle().ItemSpacing.X));
        var enter = ImGui.InputTextWithHint("##together-code", "Lobby code", ref code, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        Ui.Tooltip("Paste the code someone shared. Dashes and spaces don't matter.");
        ImGui.SameLine();
        var join = Ui.IconTextButton(FontAwesomeIcon.SignInAlt, "Join", "Join the lobby with this code.", enabled: ready && code.Trim().Length > 0);
        if ((join || enter && ready && code.Trim().Length > 0) && me != null)
        {
            endGhost?.Invoke();
            // A code that doesn't read: the session's problem says so above.
            lobby.Join(code, me);
            Forget();
        }

        ImGui.Spacing();
        Ui.SectionHeader("Relay");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##together-relay", Configuration.DefaultTogetherRelay, ref relay, 256, ImGuiInputTextFlags.EnterReturnsTrue) ||
            ImGui.IsItemDeactivatedAfterEdit())
        {
            config.TogetherRelay = relay.Trim().Length == 0 ? Configuration.DefaultTogetherRelay : relay.Trim();
            relay = config.TogetherRelay;
            save();
        }
        Ui.Tooltip("The server that passes changes between the players in a lobby. It sees only encrypted data.");
    }

    /// <summary>The code, Leave, the state, the members, the controller role and Follow.</summary>
    private void DrawLobby(TogetherSession lobby, TogetherLocks view)
    {
        Ui.Muted(TogetherTexts.State(lobby));
        if (lobby.Code is { } shown)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(showCode ? shown : TogetherTexts.Hidden(shown));
            ImGui.SameLine();
            if (Ui.GhostIconButton("together-show-code", showCode ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye, showCode ? "Hide the code." : "Show the code."))
                showCode = !showCode;
            ImGui.SameLine();
            if (Ui.GhostIconButton("together-copy-code", FontAwesomeIcon.Copy, "Copy the code to share it."))
                ImGui.SetClipboardText(shown);
        }
        if (Ui.IconTextButton(FontAwesomeIcon.SignOutAlt, "Leave",
                "Leave the lobby. The others' spawns and stand-ins go at once; their lights, props and cameras stay until you leave GPose."))
        {
            lobby.Leave();
            endGhost?.Invoke();
            Forget();
            return;
        }

        ImGui.Spacing();
        Ui.SectionHeader("Members");
        var stands = standIns();
        var p = Theme.Current.Palette;
        foreach (var member in lobby.Members)
        {
            ImGui.PushID($"member-{member.Id}");
            var you = member.Id == lobby.You;
            var controller = member.Id == lobby.Controller;
            ImGui.AlignTextToFramePadding();
            Ui.Icon(controller ? FontAwesomeIcon.Crown : FontAwesomeIcon.User, controller ? p.Accent : p.Muted);
            if (controller)
                Ui.Tooltip("Controller: sets the environment, studio set, stage and void mode for everyone.");
            ImGui.SameLine();
            ImGui.TextUnformatted(view.Name(member.Id) + (you ? " (you)" : ""));
            var flags = new List<string>();
            if (member.Refused)
                flags.Add("other version");
            if (member.Conflict)
                flags.Add("conflict");
            if (!you && stands?.StatusOf(member.Id) is { } standIn)
                flags.Add(standIn.Text);
            if (!you && member.Hello == null && !member.Refused)
                flags.Add("joining");
            flags.AddRange(view.Doing(member.Id));
            if (flags.Count > 0)
            {
                ImGui.SameLine();
                Ui.Hint(string.Join(", ", flags));
            }
            DrawRole(lobby, member, you);
            ImGui.PopID();
        }
        // The relay lists the members again only once you are back; meanwhile the stand-ins stay, listed below.
        if (lobby.State == TogetherState.Reconnecting)
            Ui.HintWrapped("The members show again once you're back in the lobby.");
        // A stand-in whose member isn't in the lobby now: kept for their return (or until you are back).
        foreach (var held in stands?.Statuses.Where(standIn => lobby.Member(standIn.Member) == null) ?? [])
        {
            ImGui.PushID($"held-{held.Member}");
            ImGui.AlignTextToFramePadding();
            Ui.Icon(FontAwesomeIcon.UserClock, p.Muted);
            ImGui.SameLine();
            Ui.Muted(view.Name(held.Member, held.Name));
            ImGui.SameLine();
            Ui.Hint(held.Text);
            if (held.Held)
                Ui.Tooltip($"Kept for {StandIns.HoldMilliseconds / 1000} s for them to come back.");
            ImGui.PopID();
        }

        ImGui.Spacing();
        if (!lobby.IsController && lobby.State == TogetherState.Joined)
        {
            if (Ui.IconTextButton(FontAwesomeIcon.Crown, lobby.Asking ? "Asked for control" : "Request control",
                    "Ask the controller for the role: the environment, studio set, stage and void mode follow you then.", enabled: !lobby.Asking))
                lobby.RequestControl();
        }
        if (lobby.Scene is { } scene)
        {
            var follow = scene.Follow;
            if (Ui.Checkbox("Follow the controller", ref follow))
                scene.Follow = follow;
            Ui.HintWrapped("Applies the controller's environment, studio set, stage and void mode here.");
        }
    }

    /// <summary>The code hidden again and the join field emptied, so neither stays on screen past the lobby it was for.</summary>
    private void Forget()
    {
        showCode = false;
        code = string.Empty;
    }

    /// <summary>Beside a member, for the controller: Give, and Accept or Decline a request of theirs.</summary>
    private static void DrawRole(TogetherSession lobby, TogetherMember member, bool you)
    {
        if (you || !lobby.IsController || member.Refused || member.Hello == null)
            return;
        if (lobby.ControlRequests.Contains(member.Id))
        {
            ImGui.SameLine();
            if (Ui.IconTextButton(FontAwesomeIcon.Check, "Accept", "Give them the controller role they asked for."))
                lobby.AnswerControl(member.Id, true);
            ImGui.SameLine();
            if (Ui.IconTextButton(FontAwesomeIcon.Times, "Decline", "Keep the role."))
                lobby.AnswerControl(member.Id, false);
            return;
        }
        UiHelpers.SameLineIfFits(ImGui.GetFrameHeight());
        if (Ui.GhostIconButton("give", FontAwesomeIcon.Crown, "Give them the controller role."))
            lobby.GiveControl(member.Id);
    }
}
