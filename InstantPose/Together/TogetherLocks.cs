namespace InstantPose.Together;

/// <summary>Another member's soft lock on one of the scene's objects: the member, their name as the UI shows it, and how long they have held it, in milliseconds.</summary>
internal sealed record TogetherHolder(int Member, string Name, long Age);

/// <summary>
/// The soft locks as the editors and the GPose Together window show them (gpose-together-map section 3.14): who else holds the lock on a light,
/// prop or camera entry here, null when you aren't in a lobby, hold it yourself, or its holder went silent past
/// <see cref="TogetherSession.LockExpiry"/> (the tick drops it next); why an edit of it is refused then ("{member} is editing this light."), the
/// row's mark ("{member} editing"), and what each member is doing (presence: "editing Key light", "posing"). A member's name is their hello's,
/// "Member N" (their member id) while Hide player names is on (<paramref name="hideNames"/>), in the session's problem and note too (<see cref="Shown"/>). <paramref name="label"/> names a light, prop or
/// camera by its list id as its list shows it. No game access: the offline tests compile this file.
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

    /// <summary>The member's name as this UI shows it: their hello's, or "Member N" while Hide player names is on or before their hello.</summary>
    public string Name(int member) => session() is { } lobby ? Name(lobby, member) : $"Member {member}";

    /// <summary>What the member is doing now, by the locks they hold: "editing" each light, prop or camera by its name, the environment, or "posing".</summary>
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
        foreach (var ((name, world), member) in lobby.Named.OrderByDescending(entry => entry.Key.Name.Length))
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
    /// <summary>Why no lobby can be made or joined on the relay address: still the placeholder, or not a relay address; null when it reads.</summary>
    public static string? RelayProblem(string relay, string placeholder) =>
        string.IsNullOrWhiteSpace(relay) || relay.Trim() == placeholder
            ? "GPose Together isn't set up yet: it needs a relay address. Enter one below to create or join a lobby."
            : WebSocketTransport.LobbyUri(relay.Trim(), new string('0', 32)) == null
                ? "That isn't a relay address: it starts with wss:// (ws:// only for a relay on this PC)."
                : null;

    /// <summary>The session's state in a short line: joined, reconnecting with its try, or waiting for the controller's snapshot.</summary>
    public static string State(TogetherSession session) => session.State switch
    {
        TogetherState.Joined when session.Scene?.AwaitingSnapshot == true => "Joined, waiting for the scene",
        TogetherState.Joined => "Joined",
        TogetherState.Connecting => "Connecting…",
        TogetherState.Reconnecting => char.ToUpperInvariant(session.StateText[0]) + session.StateText[1..],
        TogetherState.Closed => "Closed",
        _ => "Not in a lobby",
    };

    /// <summary>A character named with their home world: by the world's name from <paramref name="worldName"/>, else its number.</summary>
    public static string Who(string name, uint world, Func<uint, string?>? worldName) =>
        worldName?.Invoke(world) is { Length: > 0 } named ? $"{name} ({named})" : $"{name} ({world})";

    /// <summary>A lobby code shown hidden: its groups kept, every character a dot.</summary>
    public static string Hidden(string code) => new([.. code.Select(character => character == '-' ? '-' : '•')]);
}
