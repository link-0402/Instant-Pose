using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Together;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The GPose Together window (G5b, gpose-together-map section 3.14), opened from the main window's toolbar and <c>/ipose together</c>. Out of a
/// lobby: Create lobby, Join with a code, and the relay address (Create and Join greyed while it is still the placeholder or isn't one). In a
/// lobby: the code (hidden until shown, with Copy), Leave, the state, the members (you, the crown of whoever has control, the host, a version
/// refused or a conflict, their stand-in's state, what they are editing), control of the scene as a remote passed between the players (Request
/// control, granted at once; the host's Take back control; the holder's Give beside each member), and Follow. The session's
/// problem shows as a banner. A member's name is masked as "Member N" while Hide player names is on (<see cref="TogetherLocks.Name"/>). In and out of a
/// lobby, Party &amp; friends lists the party members and friends online with Instant Pose (G6, <see cref="TogetherDirectory"/>). Drawn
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
    private readonly Func<TogetherDirectory?>? directory;

    private string code = string.Empty;
    private bool showCode;
    // The session's state last drawn: a change of it (joined, closed, left) hides the code again and empties the join field.
    private TogetherState? drawnState;

    /// <param name="endGhost">Ends a dev ghost lobby, on Create, Join and Leave here as their dev commands do.</param>
    /// <param name="directory">The party and friends directory (G6), once the posing core started it.</param>
    public TogetherWindow(PosingWindow posing, Configuration config, Action save, ShortcutKeys keys, Func<TogetherSession?> session, Func<TogetherLocks?> locks,
        Func<StandIns?> standIns, Func<TogetherIdentity?> identity, Action? endGhost = null, Func<TogetherDirectory?>? directory = null)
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
        this.directory = directory;
        escape = new EscapeGuard(keys, () => posing.EscapeRanThisFrame);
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
            Ui.EmptyState(FontAwesomeIcon.Users, "Not running", "GPose Together starts with Instant Pose's posing core. If this stays, the Dalamud log says why.");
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
        if (lobby.Apply.Problem is { } applyProblem)
            Ui.Banner("together-apply-problem", Severity.Warning, applyProblem);
        if (view.Shown(lobby.Note) is { } note)
            Ui.Banner("together-note", Severity.Info, note);
        if (lobby.InLobby || lobby.State == TogetherState.Connecting)
            DrawLobby(lobby, view);
        else
            DrawOutside(lobby);
    }

    /// <summary>Create lobby and Join with a code. The relay is fixed (<see cref="Configuration.TogetherRelay"/>).</summary>
    private void DrawOutside(TogetherSession lobby)
    {
        var me = identity();
        if (me == null)
            Ui.HintWrapped("Log in to create or join a lobby.");
        var ready = me != null;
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
        DrawDirectory(lobby);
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
                Ui.Tooltip("Has control: sets the environment, fog, studio set, stage, void mode and shader lights for everyone who follows.");
            ImGui.SameLine();
            ImGui.TextUnformatted(view.Name(member.Id) + (you ? " (you)" : ""));
            var flags = new List<string>();
            if (member.Id == lobby.Host)
                flags.Add("host");
            if (member.Refused)
                flags.Add("other version");
            if (member.Conflict)
                flags.Add("conflict");
            if (!you && stands?.StatusOf(member.Id) is { } standIn)
                flags.Add(standIn.Text);
            if (!you && member.Hello == null && !member.Refused)
                flags.Add("joining");
            if (!you && TogetherTexts.InStep(lobby.InStep(member.Id)) is { } inStep)
                flags.Add(inStep);
            flags.AddRange(view.Doing(member.Id));
            if (flags.Count > 0)
            {
                ImGui.SameLine();
                Ui.Hint(string.Join(", ", flags));
            }
            if (!you && lobby.Anims?.RefusalOf(member.Id) is { } refusal)
                Ui.HintWrapped($"Their animation doesn't play here. {refusal}");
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
        // Control is a remote: whoever asks gets it at once; the host takes it back the same way.
        if (!lobby.IsController && lobby.State == TogetherState.Joined)
        {
            var host = lobby.You == lobby.Host;
            if (Ui.IconTextButton(FontAwesomeIcon.Crown, lobby.Asking ? "Asked for control" : host ? "Take back control" : "Request control",
                    host ? "As the host you get control back at once: the environment, fog, studio set, stage, void mode and shader lights follow you."
                        : "You get control at once: the environment, fog, studio set, stage, void mode and shader lights follow you.", enabled: !lobby.Asking))
                lobby.RequestControl();
        }
        if (lobby.Scene is { } scene)
        {
            var follow = scene.Follow;
            if (Ui.Checkbox("Follow the controller", ref follow))
                scene.Follow = follow;
            Ui.HintWrapped("Applies the environment, fog, studio set, stage, void mode and shader lights of whoever has control here. Off, you keep and change your own; nobody else sees them.");
        }
        if (lobby.Slappy is { } movement && (movement.Available || movement.Enabled))
        {
            var sync = movement.Enabled;
            if (Ui.Checkbox("Sync Slappy movement", ref sync))
                movement.Enabled = sync;
            Ui.HintWrapped("For this lobby, the scene controller shares Slappy links with everyone who turns this on. Both actors can move, including your character.");
            if (movement.Enabled && movement.Note is { } note)
                Ui.HintWrapped(note);
        }
        DrawDirectory(lobby);
    }

    /// <summary>
    /// Party &amp; friends (G6, section 3.15): the open prompts first (an invite's Join or Leave and join, Dismiss; a knock's Let in, Decline; your
    /// own invite's Send, Cancel to someone not confirmed yet), the two switches, the directory's problem, then a muted line while listing is off,
    /// logged out or (re)connecting, else a row per party member or friend within 20 m with Instant Pose (Join, Asking…, Invite, Invited) or the
    /// empty state.
    /// </summary>
    private void DrawDirectory(TogetherSession lobby)
    {
        if (directory?.Invoke() is not { } people)
            return;
        ImGui.Spacing();
        Ui.SectionHeader("Party & friends");
        var p = Theme.Current.Palette;
        foreach (var prompt in people.Prompts)
        {
            ImGui.PushID($"prompt-{prompt.Kind}-{prompt.Tag}");
            ImGui.AlignTextToFramePadding();
            Ui.Icon(prompt.Kind == PromptKind.Knock ? FontAwesomeIcon.DoorOpen : FontAwesomeIcon.Envelope, prompt.Trust == PeerTrust.Changed ? p.Warning : p.Accent);
            ImGui.SameLine();
            ImGui.PushTextWrapPos(0);
            ImGui.TextUnformatted(TogetherTexts.Prompt(prompt));
            ImGui.PopTextWrapPos();
            // The longer line for someone not confirmed wraps: its buttons go under it.
            var beside = prompt.Trust == PeerTrust.Confirmed;
            if (prompt.Kind == PromptKind.Invite)
            {
                var label = lobby.InLobby ? "Leave and join" : "Join";
                if (beside)
                    UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.SignInAlt, label));
                if (Ui.IconTextButton(FontAwesomeIcon.SignInAlt, label, lobby.InLobby ? "Leave your lobby and join theirs." : "Join their lobby."))
                {
                    endGhost?.Invoke();
                    people.AcceptInvite(prompt.Tag);
                    Forget();
                }
                ImGui.SameLine();
                if (Ui.IconTextButton(FontAwesomeIcon.Times, "Dismiss", "Don't join."))
                    people.Dismiss(prompt.Tag);
            }
            else if (prompt.Kind == PromptKind.Send)
            {
                if (Ui.IconTextButton(FontAwesomeIcon.Envelope, "Send", "Invite them. You aren't asked about them again."))
                    people.SendInvite(prompt.Tag);
                ImGui.SameLine();
                if (Ui.IconTextButton(FontAwesomeIcon.Times, "Cancel", "Don't invite them."))
                    people.CancelInvite(prompt.Tag);
            }
            else
            {
                if (beside)
                    UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Check, "Let in"));
                if (Ui.IconTextButton(FontAwesomeIcon.Check, "Let in", "Send them your lobby's code."))
                    people.LetIn(prompt.Tag);
                ImGui.SameLine();
                if (Ui.IconTextButton(FontAwesomeIcon.Times, "Decline", "Don't let them in."))
                    people.Decline(prompt.Tag);
            }
            ImGui.PopID();
        }
        var listed = config.TogetherListed;
        if (Ui.Checkbox("Show me to party and friends", ref listed))
        {
            config.TogetherListed = listed;
            save();
        }
        Ui.Tooltip(TogetherTexts.ListedTooltip);
        var ask = config.TogetherAskFirst;
        if (Ui.Checkbox("Ask before letting them in", ref ask))
        {
            config.TogetherAskFirst = ask;
            save();
        }
        Ui.Tooltip("When a party member or friend asks to join your lobby, ask you first instead of letting them in at once.\nYou're always asked the first time, and again if they don't seem to be the one you let in before (a new computer, say).");
        if (people.Shown(people.Problem) is { } why)
            Ui.Banner("together-directory-problem", Severity.Warning, why);
        if (people.Status is { } status)
        {
            Ui.HintWrapped(status);
            return;
        }
        var rows = people.Rows;
        if (rows.Count == 0 && people.State == DirectoryState.Connected)
            Ui.HintWrapped(TogetherTexts.NoPeople);
        foreach (var row in rows)
        {
            ImGui.PushID($"directory-{row.Tag}");
            ImGui.AlignTextToFramePadding();
            Ui.Icon(row.Kind == ContactKind.Party ? FontAwesomeIcon.Users : FontAwesomeIcon.UserFriends, p.Muted);
            ImGui.SameLine();
            ImGui.TextUnformatted(row.Name);
            ImGui.SameLine();
            Ui.Hint(TogetherTexts.Flags(row));
            if (row.Synced)
                Ui.Tooltip("A sync plugin handles them near you: their stand-in will look right.");
            if (TogetherTexts.Action(row.Action) is var (label, tooltip))
            {
                var icon = row.Action is DirectoryAction.Join or DirectoryAction.Asking ? FontAwesomeIcon.SignInAlt : FontAwesomeIcon.Envelope;
                UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(icon, label));
                var enabled = row.Action is DirectoryAction.Join or DirectoryAction.Invite;
                if (Ui.IconTextButton(icon, label, tooltip, enabled: enabled))
                {
                    if (row.Action == DirectoryAction.Join)
                        people.Join(row.Tag);
                    else
                        people.Invite(row.Tag);
                }
            }
            ImGui.PopID();
        }
    }

    /// <summary>The code hidden again and the join field emptied, so neither stays on screen past the lobby it was for.</summary>
    private void Forget()
    {
        showCode = false;
        code = string.Empty;
    }

    /// <summary>Beside a member, for whoever has control: Give (a request of theirs is granted at once, nothing to answer).</summary>
    private static void DrawRole(TogetherSession lobby, TogetherMember member, bool you)
    {
        if (you || !lobby.IsController || member.Refused || member.Hello == null)
            return;
        UiHelpers.SameLineIfFits(ImGui.GetFrameHeight());
        if (Ui.GhostIconButton("give", FontAwesomeIcon.Crown, "Give them control of the scene."))
            lobby.GiveControl(member.Id);
    }
}
