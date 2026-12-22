namespace InstantPose.Together;

/// <summary>Another member's soft lock on one of the scene's objects: the member, their name as the UI shows it, and how long they have held it, in milliseconds.</summary>
internal sealed record TogetherHolder(int Member, string Name, long Age);

/// <summary>
/// The soft locks as the editors and the GPose Together window show them (gpose-together-map section 3.14): who else holds the lock on a light,
/// prop or camera entry here, null when you aren't in a lobby, hold it yourself, or its holder went silent past
/// <see cref="TogetherSession.LockExpiry"/> (the tick drops it next); why an edit of it is refused then ("{member} is editing this light."), the
/// row's mark ("{member} editing"), and what each member is doing (presence: "editing Key light", "posing"). A member's name is their hello's,
/// "Member N" (their member id) while Hide player names is on (<paramref name="hideNames"/>), in the session's problem and note too (<see cref="Shown"/>). <paramref name="label"/> names a light, prop or
/// camera by its list id as its list shows it. The scene's shared states (the environment, the fog, void mode, the studio set and the stage) follow the
/// controller role, a remote passed between the players: while another member has it and you follow the scene, every change of them is
/// refused (<see cref="SceneRefusal"/>). No game access: the offline tests compile this file.
/// </summary>
internal sealed class TogetherLocks(Func<TogetherSession?> session, Func<bool> hideNames, Func<SceneKind, int, string?>? label = null)
{
    /// <summary>Another member holding the lock on the object at the list id, or null.</summary>
    public TogetherHolder? Holder(SceneKind kind, int local)
    {
        if (session() is not { State: TogetherState.Joined, Locks.Count: > 0 } lobby || lobby.Scene?.IdOf(kind, local) is not { } id)
            return null;
        if (lobby.LockOf(id.ToString("D")) is not { } held || held.Holder == lobby.You || held.Silent >= TogetherSession.LockExpiry)
            return null;
        return new TogetherHolder(held.Holder, Name(lobby, held.Holder), held.Age);
    }

    /// <summary>Why an edit of the object at the list id is refused (another member is editing it), or null.</summary>
    public string? Refusal(SceneKind kind, int local) => Holder(kind, local) is { } who ? $"{who.Name} is editing this {Noun(kind)}." : null;

    /// <summary>The list row's mark for the object at the list id while another member edits it, or null.</summary>
    public string? Mark(SceneKind kind, int local) => Holder(kind, local) is { } who ? $"{who.Name} editing" : null;

    /// <summary>
    /// Who has control of the scene's shared states (the environment, the fog, void mode, the studio set, the stage) while a change of them is refused
    /// here, by name as this UI shows it: in a lobby, another member holding the role while the scene is followed (Follow on); null otherwise
    /// (not joined, the role yours or still on your own connection from before a drop, Follow off: then your own stay yours).
    /// </summary>
    public string? SceneHolder() =>
        session() is { State: TogetherState.Joined, IsController: false, ControllerIsPastYou: false, Scene.Follow: true } lobby && lobby.Controller != 0
            ? Name(lobby, lobby.Controller)
            : null;

    /// <summary>Whether you hold the controller role in a lobby now.</summary>
    public bool HasControl => session()?.IsController == true;

    /// <summary>Why a change of the environment, the fog, void mode, the studio set or the stage is refused (another member has control of the scene), or null.</summary>
    public string? SceneRefusal() =>
        SceneHolder() is { } who ? $"{who} has control of the scene. Request control in the GPose Together window to change it." : null;

    /// <summary>Asks for control of the scene (<see cref="TogetherSession.RequestControl"/>): it comes at once.</summary>
    public void RequestControl() => session()?.RequestControl();

    /// <summary>Whether you asked for control and it hasn't come yet.</summary>
    public bool Asking => session()?.Asking == true;

    /// <summary>The member's name as this UI shows it: their hello's, or "Member N" while Hide player names is on or before their hello.</summary>
    public string Name(int member) => session() is { } lobby ? Name(lobby, member) : $"Member {member}";

    /// <summary>What the member is doing now, by the locks they hold: "editing" each light, prop or camera by its name, the environment or the fog, or "posing".</summary>
    public IReadOnlyList<string> Doing(int member)
    {
        if (session() is not { State: TogetherState.Joined } lobby)
            return [];
        var doing = new List<string>();
        foreach (var held in lobby.LockList.Where(held => held.Holder == member && held.Silent < TogetherSession.LockExpiry).OrderBy(held => held.Object, StringComparer.Ordinal))
        {
            var line = held.Object switch
            {
                "env" => "editing the environment",
                "fog" => "editing the fog",
                _ when Guid.TryParse(held.Object, out var id) && lobby.Scene?.KindOf(id) is { } kind && kind != SceneKind.Actor =>
                    $"editing {(lobby.Scene.LocalOf(id) is { } local ? label?.Invoke(kind, local) : null) ?? $"a {Noun(kind)}"}",
                _ when Guid.TryParse(held.Object, out _) => "posing",
                var other => $"editing the {other}",
            };
            if (!doing.Contains(line))
                doing.Add(line);
        }
        return doing;
    }

    /// <summary>
    /// The session's problem or note as this UI shows it: while Hide player names is on, every name (with its world) a hello brought since the
    /// lobby was opened (<see cref="TogetherSession.Named"/>, refused members' too, kept past a close) replaced by "Member N".
    /// </summary>
    public string? Shown(string? text)
    {
        if (text == null || !hideNames() || session() is not { } lobby)
            return text;
        foreach (var ((name, world), member) in lobby.Named.Where(entry => entry.Key.Name.Length > 0).OrderByDescending(entry => entry.Key.Name.Length))
            text = text.Replace(lobby.Who(name, world), $"Member {member}", StringComparison.Ordinal).Replace(name, $"Member {member}", StringComparison.Ordinal);
        return text;
    }

    /// <summary>A name for a member who may have left (a stand-in held for their return): <paramref name="name"/>, or "Member N" while Hide player names is on.</summary>
    public string Name(int member, string name) => hideNames() ? $"Member {member}" : name;

    private string Name(TogetherSession lobby, int member) => !hideNames() && lobby.Member(member)?.Hello is { } hello ? hello.Name : $"Member {member}";

    private static string Noun(SceneKind kind) => kind switch
    {
        SceneKind.Light => "light",
        SceneKind.Prop => "prop",
        SceneKind.Camera => "camera",
        _ => "actor",
    };
}

/// <summary>The GPose Together window's words, kept here so the offline tests reach them. No game access.</summary>
internal static class TogetherTexts
{
    /// <summary>The session's state in a short line: joined, reconnecting with its try, or waiting for the controller's snapshot.</summary>
    public static string State(TogetherSession session) => session.State switch
    {
        TogetherState.Joined when session.Scene?.AwaitingSnapshot == true => "Joined, waiting for the scene",
        TogetherState.Joined when session.SceneInStep == false => "Joined, catching up with the scene",
        TogetherState.Joined => "Joined",
        TogetherState.Connecting => "Connecting…",
        TogetherState.Reconnecting => char.ToUpperInvariant(session.StateText[0]) + session.StateText[1..],
        TogetherState.Closed => "Closed",
        _ => "Not in a lobby",
    };

    /// <summary>Whether a member's actors here are as they have them, in words; null before that is known.</summary>
    public static string? InStep(bool? inStep) => inStep switch
    {
        true => "in sync",
        false => "catching up",
        _ => null,
    };

    /// <summary>A character named with their home world: by the world's name from <paramref name="worldName"/>, else its number.</summary>
    public static string Who(string name, uint world, Func<uint, string?>? worldName) =>
        worldName?.Invoke(world) is { Length: > 0 } named ? $"{name} ({named})" : $"{name} ({world})";

    /// <summary>A lobby code shown hidden: its groups kept, every character a dot.</summary>
    public static string Hidden(string code) => new([.. code.Select(character => character == '-' ? '-' : '•')]);

    /// <summary>
    /// "Show me to party and friends"'s tooltip: what the relay learns (gpose-together-map section 3.15). Broken into lines by hand, as
    /// <c>Ui.Tooltip</c> doesn't wrap.
    /// </summary>
    public const string ListedTooltip = "The relay learns a keyed hash of your character and of your party members and friends,\n" +
                                        "whether you're in a lobby, and who lists whom.\n" +
                                        "It never sees names, lobby codes or what you send each other.";

    /// <summary>The directory's empty state: connected, and none of your party members or friends is there.</summary>
    public const string NoPeople = "No party members or friends online with Instant Pose.";

    /// <summary>
    /// A prompt's line: "{name} invites you to their lobby.", "{name} asks to join your lobby." or "Send {name} your lobby's code?", and for someone
    /// you haven't confirmed, that you should check.
    /// </summary>
    public static string Prompt(DirectoryPrompt prompt) => prompt.Kind switch
    {
        PromptKind.Invite => $"{prompt.Name} invites you to their lobby.",
        PromptKind.Knock => $"{prompt.Name} asks to join your lobby.",
        _ => $"Send {prompt.Name} your lobby's code?",
    } + prompt.Trust switch
    {
        PeerTrust.New => " This is the first time, so check with them that it's really them.",
        PeerTrust.Changed => " This isn't the Instant Pose you confirmed as theirs: check with them that it's really them.",
        _ => "",
    };

    /// <summary>A directory row's hint after the name: "party" or "friend", whether you haven't confirmed them, "in a lobby", "synced", and their zone when it isn't yours.</summary>
    public static string Flags(DirectoryRow row)
    {
        var flags = new List<string> { row.Kind == ContactKind.Party ? "party" : "friend" };
        if (row.Trust != PeerTrust.Confirmed)
            flags.Add(row.Trust == PeerTrust.New ? "not confirmed yet" : "not who you confirmed");
        if (row.InLobby)
            flags.Add("in a lobby");
        if (row.Synced)
            flags.Add("synced");
        if (row.Zone != null)
            flags.Add(row.Zone);
        return string.Join(", ", flags);
    }

    /// <summary>A directory row's button: its label and tooltip, or null for none.</summary>
    public static (string Label, string Tooltip)? Action(DirectoryAction action) => action switch
    {
        DirectoryAction.Join => ("Join", "Ask to join their lobby. They let you in at once unless it's your first time or they chose to be asked."),
        DirectoryAction.Asking => ("Asking…", "Waiting for their answer."),
        DirectoryAction.Invite => ("Invite", "Invite them to your lobby."),
        DirectoryAction.Invited => ("Invited", "They got your invite."),
        _ => null,
    };
}
