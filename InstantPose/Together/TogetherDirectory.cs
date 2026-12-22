namespace InstantPose.Together;

/// <summary>Where the party and friends directory stands.</summary>
internal enum DirectoryState
{
    /// <summary>Not connected: listing is off, you aren't logged in, or another connection took your tag over.</summary>
    Off,

    /// <summary>The first connection is being made: the directory's peers haven't come yet.</summary>
    Connecting,

    Connected,

    /// <summary>The connection was lost and is made again (<see cref="TogetherDirectory.Status"/> says which try is next).</summary>
    Reconnecting,
}

/// <summary>How a contact is known: in your party (main or cross-world), or on your friend list.</summary>
internal enum ContactKind
{
    Party,
    Friend,
}

/// <summary>A party member or friend as the game lists them: content id, name, home world, the zone they are in (0 when unknown) and whether a sync plugin handles them near you.</summary>
internal sealed record DirectoryContact(ulong ContentId, string Name, uint World, ContactKind Kind, uint Zone = 0, bool Synced = false);

/// <summary>
/// Your character's content id, your zone, and your party members and friends: null while the game can't read them (a loading screen), when
/// the last read for the same character stands.
/// </summary>
internal sealed record DirectoryContacts(ulong Self, uint Zone, IReadOnlyList<DirectoryContact>? List);

/// <summary>What a row's button does: nothing, Join (knock), Asking… (greyed), Invite, Invited (greyed).</summary>
internal enum DirectoryAction
{
    None,
    Join,
    Asking,
    Invite,
    Invited,
}

/// <summary>
/// A mutual peer shown by its contact: the tag, the name as shown (with the world, or "Party member N" / "Friend N" under Hide player names), how
/// you know them, whether they are in a lobby, whether a sync plugin handles them near you, their zone's name when it isn't yours, the button, and
/// whether you confirmed it is them.
/// </summary>
internal sealed record DirectoryRow(string Tag, string Name, ContactKind Kind, bool InLobby, bool Synced, string? Zone, DirectoryAction Action, PeerTrust Trust);

/// <summary>What a prompt asks: an invite to their lobby (Join / Dismiss), a knock on yours (Let in / Decline), or your own invite to someone you haven't confirmed (Send / Cancel).</summary>
internal enum PromptKind
{
    Invite,
    Knock,
    Send,
}

/// <summary>A prompt as the window shows it: its kind, the tag, the name as shown, how long until it expires, in milliseconds, and whether you confirmed the one it came from.</summary>
internal sealed record DirectoryPrompt(PromptKind Kind, string Tag, string Name, long Left, PeerTrust Trust);

/// <summary>
/// GPose Together's party and friends directory (gpose-together-map section 3.15). Connected while you are logged in and
/// <paramref name="listed"/> is on: a hello with your tag (<see cref="PresenceTags"/>), your character's public key (<paramref name="book"/>), the
/// tags of your party members and friends (at most 300, party first) and whether you are in a lobby, sent again only when the allow set or the
/// lobby flag changed; a character change reconnects with the new tag, and listing off disconnects (you see no one either). The contacts are read
/// every <see cref="ReadEvery"/> through <paramref name="contacts"/> (null while logged out; a loading screen keeps the last read). A lost connection is made again after 1, 2, 4, 8,
/// 15 and 30 s, then every 60 s, without end; a newer connection taking your tag (4005) stops it until listing or the character changes. Each
/// mutual peer the directory lists is matched to its contact by tag and shown by the contact's local name, never by anything the relay sent.
/// Join knocks on a peer's lobby: "Asking…" until their <c>code</c> (joined through <paramref name="session"/>), their <c>no</c>, or no answer
/// within <see cref="KnockWait"/> (a code that comes later, while a host asked first could still be letting you in, still joins, unless you
/// are in or on your way to a lobby by then). A knock on your lobby (at most one from a peer each <see cref="KnockQuiet"/>) is answered at once with its code, or, with <paramref name="askFirst"/>, by a Let in /
/// Decline prompt (and a notification) that answers <c>no declined</c> after <see cref="KnockPromptFor"/>; out of a lobby it answers
/// <c>not-in-lobby</c>, with 8 members <c>full</c>. Invite sends your lobby's code ("Invited" for <see cref="InvitedFor"/>); an invite received
/// is a Join / Dismiss prompt (and a notification) for <see cref="InvitePromptFor"/>, whose Join leaves your lobby first when you are in one.
/// Anyone who knows a contact's content id can be listed under their tag, so a tag is the contact only with the key you confirmed as theirs
/// (<see cref="PresenceBook"/>): from any other key a knock always asks, your invite asks before it sends the code (<see cref="PromptKind.Send"/>),
/// and rows and prompts say so. Let in, Send, and Join on their invite confirm the key the prompt came with, and the code goes to that key alone;
/// your knock is answered only by the key you knocked on.
/// Messages are sealed per pair; one from a tag that isn't a contact now, one that doesn't open, and one of a kind this version doesn't know are
/// dropped. A code from a message is never shown. Names in rows, prompts, problems and notifications read "Party member N" or "Friend N" under
/// Hide player names (<paramref name="hideNames"/>). Everything happens on the framework thread in <see cref="Tick"/> and the actions. No game
/// access: the offline tests compile this file. A prompt opened goes to <paramref name="prompted"/> (its kind, the peer's tag, the notice and how
/// long it lasts, for a toast that answers it) when given, else its notice to <paramref name="notify"/>.
/// </summary>
internal sealed class TogetherDirectory(Func<IDirectoryLink> connect, TogetherSession session, Func<DirectoryContacts?> contacts, Func<TogetherIdentity?> identity,
    Func<bool> listed, Func<bool> askFirst, PresenceBook book, Func<long>? clockMilliseconds = null, Action<string>? notify = null, Func<bool>? hideNames = null,
    Func<uint, string?>? worldName = null, Func<uint, string?>? zoneName = null, Action<PromptKind, string, string, long>? prompted = null) : IDisposable
{
    /// <summary>How often the contacts are read; how long a knock waits for its answer; how long Invite stays greyed; how long a knock and an invite prompt last, in milliseconds.</summary>
    public const long ReadEvery = 2000, KnockWait = 20_000, InvitedFor = 30_000, KnockPromptFor = 60_000, InvitePromptFor = 120_000;

    /// <summary>How long one try may go without the directory's peers before it counts as failed, in milliseconds.</summary>
    public const long AttemptWait = 15_000;

    /// <summary>How long after answering a peer's knock another from them is ignored, in milliseconds (the relay closes a socket over 10 frames a second).</summary>
    public const long KnockQuiet = 5000;

    /// <summary>The problem when Let in or Decline can't go out because the directory isn't connected.</summary>
    public const string NotConnected = "Not connected to the directory; try again in a moment.";

    /// <summary>The waits before each try to connect again, the last repeated.</summary>
    public static readonly long[] RetryDelays = [1000, 2000, 4000, 8000, 15_000, 30_000, 60_000];

    private readonly Func<long> clock = clockMilliseconds ?? (() => Environment.TickCount64);
    // Your character's, from the book, while its tag is connected (or being connected again).
    private PresenceKeys? keys;
    // The contacts read last (null while logged out), when, and each by its tag with its number among its kind (for "Party member N").
    private DirectoryContacts? read;
    private long readAt;
    private bool everRead;
    private readonly Dictionary<string, (DirectoryContact Contact, int Number)> byTag = new(StringComparer.Ordinal);
    // Every contact seen since this character's connection began, so a prompt or problem still names someone who left the list.
    private readonly Dictionary<string, (DirectoryContact Contact, int Number)> known = new(StringComparer.Ordinal);
    private List<string> allow = [];
    private string? tag;
    private IDirectoryLink? link;
    // The tag this connection's hellos carry; the allow set and lobby flag the last hello sent.
    private string? linkTag;
    private HashSet<string>? helloAllow;
    private bool helloLobby;
    // Stopped by a newer connection with this tag (4005): not tried again until listing or the character changes.
    private string? haltedTag;
    private IReadOnlyList<DirectoryPeer> peers = [];
    private readonly Dictionary<string, (string Key, PayloadCrypto Crypto)> pairs = new(StringComparer.Ordinal);
    // Your knocks waiting for an answer and your invites shown greyed, each until when; and each knock's code still taken until when (a host asked first may let you in after your wait), from the key knocked on.
    private readonly Dictionary<string, long> asking = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (long Until, string Key)> knocked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> invited = new(StringComparer.Ordinal);
    // When each peer's last knock was answered, for KnockQuiet.
    private readonly Dictionary<string, long> answered = new(StringComparer.Ordinal);
    // Each with the key of the one it is about.
    private readonly List<(PromptKind Kind, string Tag, string? Code, long Until, string Key)> prompts = [];
    private long retryAt, attemptAt;

    public DirectoryState State { get; private set; }

    /// <summary>Why the last action failed or the directory stopped; null when all is well.</summary>
    public string? Problem { get; private set; }

    /// <summary>Why the connection was lost, while it is made again; null otherwise.</summary>
    public string? Lost { get; private set; }

    /// <summary>The tries to connect again since the connection was lost (the one running included); 0 when not reconnecting.</summary>
    public int Tries { get; private set; }

    /// <summary>How long until the next try, in milliseconds, while reconnecting with none running; null otherwise.</summary>
    public long? NextTry => State == DirectoryState.Reconnecting && link == null ? Math.Max(0, retryAt - clock()) : null;

    /// <summary>Your tag, from the contacts read last; null while logged out.</summary>
    public string? Tag => tag;

    /// <summary>Whether the last contacts read found you logged in.</summary>
    public bool LoggedIn => read != null;

    /// <summary>The hellos sent since this directory was made.</summary>
    public int Hellos { get; private set; }

    /// <summary>
    /// Messages dropped: from a tag that isn't a contact, that didn't open or didn't read, an answer to nothing you asked or from another key than
    /// asked, your own sent back to you, a knock within <see cref="KnockQuiet"/> of the last answered, or a knock or invite while another key's
    /// prompt is open.
    /// </summary>
    public int Dropped { get; private set; }

    /// <summary>The mutual peers the directory lists now, as it sent them (tests and dev).</summary>
    public IReadOnlyList<DirectoryPeer> Peers => peers;

    /// <summary>
    /// A muted line on the directory when it shows no rows for a reason other than nobody being there: listing off, logged out, connecting,
    /// reconnecting with its try; null when connected (or stopped with a <see cref="Problem"/>).
    /// </summary>
    public string? Status => !listed() ? "Listing is off: your party members and friends don't see you, and you don't see them."
        : !LoggedIn ? "Log in to see your party members and friends."
        : State switch
        {
            DirectoryState.Connecting => "Connecting to the directory…",
            DirectoryState.Reconnecting when NextTry is { } next => $"Reconnecting to the directory (try {Tries + 1}, next in {(next + 999) / 1000}s)…",
            DirectoryState.Reconnecting => $"Reconnecting to the directory (try {Tries})…",
            _ => null,
        };

    /// <summary>Each mutual peer that is one of your contacts, party first, then in the game's order.</summary>
    public IReadOnlyList<DirectoryRow> Rows
    {
        get
        {
            if (State != DirectoryState.Connected)
                return [];
            var rows = new List<(DirectoryRow Row, int Number)>();
            foreach (var peer in peers)
            {
                if (!byTag.TryGetValue(peer.Tag, out var entry))
                    continue;
                var contact = entry.Contact;
                var zone = contact.Zone != 0 && contact.Zone != read?.Zone ? zoneName?.Invoke(contact.Zone) : null;
                rows.Add((new DirectoryRow(peer.Tag, Label(peer.Tag, true), contact.Kind, peer.Lobby, contact.Synced, zone, ActionOf(peer), book.Trust(peer.Tag, peer.Key)), entry.Number));
            }
            return [.. rows.OrderBy(row => row.Row.Kind).ThenBy(row => row.Number).Select(row => row.Row)];
        }
    }

    /// <summary>The prompts open now, oldest first.</summary>
    public IReadOnlyList<DirectoryPrompt> Prompts
    {
        get
        {
            var now = clock();
            return [.. prompts.Select(prompt => new DirectoryPrompt(prompt.Kind, prompt.Tag, Label(prompt.Tag, false), Math.Max(0, prompt.Until - now), book.Trust(prompt.Tag, prompt.Key)))];
        }
    }

    /// <summary>
    /// Once a tick on the framework thread: the directory's frames; the contacts every <see cref="ReadEvery"/>; connected, disconnected or
    /// connected anew as listing, login and your character say; the next try when due; a hello when the allow set or the lobby flag changed;
    /// knocks, invites and prompts past their time.
    /// </summary>
    public void Tick()
    {
        link?.Pump();
        var now = clock();
        if (!everRead || now - readAt >= ReadEvery)
        {
            everRead = true;
            readAt = now;
            Index(contacts());
        }
        if (!listed())
            haltedTag = null;
        if (!listed() || tag == null || tag == haltedTag)
        {
            if (State != DirectoryState.Off || link != null)
                Stop();
            return;
        }
        // Another character: what belonged to the last one goes, and the new tag connects at once.
        if (linkTag != null && linkTag != tag)
            Stop();
        switch (State)
        {
            case DirectoryState.Off:
                State = DirectoryState.Connecting;
                Open(now);
                break;
            case DirectoryState.Connecting or DirectoryState.Reconnecting when link != null && now - attemptAt >= AttemptWait:
                Suspend("The directory didn't answer.");
                break;
            case DirectoryState.Reconnecting when link == null && now >= retryAt:
                Tries++;
                Open(now);
                break;
            case DirectoryState.Connected when helloAllow == null || !helloAllow.SetEquals(allow) || helloLobby != session.InLobby:
                SendHello();
                break;
        }
        Expire(now);
    }

    /// <summary>Knocks on the peer's lobby (Join on their row): "Asking…" until they answer or <see cref="KnockWait"/> passes.</summary>
    public void Join(string peerTag)
    {
        if (Peer(peerTag) is not { Lobby: true } peer || Busy || asking.ContainsKey(peerTag))
            return;
        if (Send(peerTag, new DirectoryMessage(DirectoryMessage.Knock), quiet: false))
        {
            asking[peerTag] = clock() + KnockWait;
            knocked[peerTag] = (clock() + KnockPromptFor, peer.Key);
            Problem = null;
        }
    }

    /// <summary>Invites the peer to your lobby (Invite on their row): at once when you confirmed them, else a Send / Cancel prompt asks first.</summary>
    public void Invite(string peerTag)
    {
        if (Peer(peerTag) is not { Lobby: false } peer || !session.InLobby || invited.ContainsKey(peerTag))
            return;
        if (book.Trust(peerTag, peer.Key) == PeerTrust.Confirmed)
            SendCode(peerTag);
        else
            Prompt(PromptKind.Send, peerTag, null, InvitePromptFor);
    }

    /// <summary>Sends the invite to the peer you hadn't confirmed (the prompt's Send), and confirms them; as Let in, the prompt stays while the directory isn't connected.</summary>
    public void SendInvite(string peerTag)
    {
        if (!Answerable(PromptKind.Send, peerTag))
            return;
        if (Confirm(peerTag, TakePrompt(PromptKind.Send, peerTag)!.Value.Key, "nothing was sent."))
            SendCode(peerTag);
    }

    /// <summary>Sends no invite after all (the prompt's Cancel).</summary>
    public void CancelInvite(string peerTag) => TakePrompt(PromptKind.Send, peerTag);

    /// <summary>Your lobby's code sent as an invite: "Invited" for <see cref="InvitedFor"/>.</summary>
    private void SendCode(string peerTag)
    {
        if (!session.InLobby || session.Code is not { } code)
            return;
        if (Send(peerTag, new DirectoryMessage(DirectoryMessage.Invite, code), quiet: false))
        {
            invited[peerTag] = clock() + InvitedFor;
            Problem = null;
        }
    }

    /// <summary>
    /// Lets the knocking peer in (the prompt's Let in) and confirms them: your lobby's code, or why not when you left it or it filled meanwhile.
    /// While the directory isn't connected the prompt stays, and <see cref="NotConnected"/> says why.
    /// </summary>
    public void LetIn(string peerTag)
    {
        if (!Answerable(PromptKind.Knock, peerTag))
            return;
        if (Confirm(peerTag, TakePrompt(PromptKind.Knock, peerTag)!.Value.Key, "nothing was sent."))
            Answer(peerTag, ask: false, quiet: false);
    }

    /// <summary>Declines the knocking peer (the prompt's Decline); as Let in, the prompt stays while the directory isn't connected.</summary>
    public void Decline(string peerTag)
    {
        if (!Answerable(PromptKind.Knock, peerTag))
            return;
        TakePrompt(PromptKind.Knock, peerTag);
        Send(peerTag, new DirectoryMessage(DirectoryMessage.No, Why: DirectoryMessage.Declined), quiet: true);
    }

    /// <summary>Whether the peer's prompt is open and can be answered now; one that can't for want of a connection says so.</summary>
    private bool Answerable(PromptKind kind, string peerTag)
    {
        if (!IsOpen(kind, peerTag))
            return false;
        if (State == DirectoryState.Connected && link != null)
            return true;
        Problem = NotConnected;
        return false;
    }

    /// <summary>
    /// The key a prompt was about confirmed as the peer's: the next knock from it is let in at once. False, said with <paramref name="outcome"/>,
    /// when the peer goes by another key by now: you can't have checked with both, and your lobby's code isn't for one you weren't asked about.
    /// </summary>
    private bool Confirm(string peerTag, string key, string outcome)
    {
        if (Peer(peerTag) is { } peer && peer.Key != key)
        {
            Problem = $"Someone else goes by {Name(peerTag)}'s name since you were asked: {outcome}";
            return false;
        }
        book.Confirm(peerTag, key);
        return true;
    }

    /// <summary>Joins the lobby the peer invited you to (the prompt's Join, or Leave and join while you are in a lobby: yours is left first), and confirms them.</summary>
    public void AcceptInvite(string peerTag)
    {
        if (TakePrompt(PromptKind.Invite, peerTag) is not { Code: { } code } invite)
            return;
        if (identity() is not { } me)
        {
            Problem = "Log in to join.";
            return;
        }
        // One from the key confirmed already is theirs, whoever is listed under their tag by now.
        if (book.Trust(peerTag, invite.Key) != PeerTrust.Confirmed && !Confirm(peerTag, invite.Key, "you didn't join."))
            return;
        if (session.InLobby)
            session.Leave();
        session.Join(code, me);
    }

    /// <summary>Dismisses the peer's invite.</summary>
    public void Dismiss(string peerTag) => TakePrompt(PromptKind.Invite, peerTag);

    /// <summary>The problem as this UI shows it: under Hide player names every contact's name (with its world) replaced by "Party member N" or "Friend N".</summary>
    public string? Shown(string? text)
    {
        if (text == null || hideNames?.Invoke() != true)
            return text;
        foreach (var entry in known.Values.OrderByDescending(entry => entry.Contact.Name.Length))
            text = text.Replace(Who(entry.Contact), Masked(entry), StringComparison.Ordinal).Replace(entry.Contact.Name, Masked(entry), StringComparison.Ordinal);
        return text;
    }

    /// <summary>The tag's contact as shown: "Name (World)" with <paramref name="world"/>, else the name; "Party member N" or "Friend N" under Hide player names.</summary>
    public string Label(string peerTag, bool world)
    {
        if (!known.TryGetValue(peerTag, out var entry))
            return "Someone";
        if (hideNames?.Invoke() == true)
            return Masked(entry);
        return world ? Who(entry.Contact) : entry.Contact.Name;
    }

    private static string Masked((DirectoryContact Contact, int Number) entry) => entry.Contact.Kind == ContactKind.Party ? $"Party member {entry.Number}" : $"Friend {entry.Number}";

    private string Who(DirectoryContact contact) => TogetherTexts.Who(contact.Name, contact.World, worldName);

    private string Name(string peerTag) => known.TryGetValue(peerTag, out var entry) ? entry.Contact.Name : "Someone";

    /// <summary>Whether the session is in a lobby or on its way to one (connecting): no knock goes, and no code is taken.</summary>
    private bool Busy => session.State is not (TogetherState.Idle or TogetherState.Closed);

    private DirectoryAction ActionOf(DirectoryPeer peer) => peer.Lobby && !Busy ? asking.ContainsKey(peer.Tag) ? DirectoryAction.Asking : DirectoryAction.Join
        : !peer.Lobby && session.InLobby ? invited.ContainsKey(peer.Tag) ? DirectoryAction.Invited : DirectoryAction.Invite
        : DirectoryAction.None;

    private DirectoryPeer? Peer(string peerTag) => State == DirectoryState.Connected ? peers.FirstOrDefault(peer => peer.Tag == peerTag) : null;

    /// <summary>The contacts read now: your tag, the allow list (party first, at most 300, never yours) and each contact by tag.</summary>
    private void Index(DirectoryContacts? now)
    {
        // A loading screen: the same character, its lists not readable now; what was read last stands.
        if (now is { List: null } && read?.Self == now.Self)
            return;
        read = now;
        byTag.Clear();
        tag = now != null ? PresenceTags.Tag(now.Self) : null;
        if (now == null)
        {
            allow = [];
            return;
        }
        var seen = new HashSet<ulong> { now.Self };
        var numbers = new Dictionary<ContactKind, int>();
        foreach (var contact in (now.List ?? []).OrderBy(contact => contact.Kind))
        {
            if (contact.ContentId == 0 || !seen.Add(contact.ContentId))
                continue;
            var number = numbers[contact.Kind] = numbers.GetValueOrDefault(contact.Kind) + 1;
            byTag[PresenceTags.Tag(contact.ContentId)] = (contact, number);
        }
        foreach (var (peerTag, entry) in byTag)
            known[peerTag] = entry;
        allow = [.. byTag.Keys.Take(DirectoryFrames.MaxAllow)];
    }

    private void Open(long now)
    {
        link = connect();
        link.Received += OnFrame;
        link.Closed += OnClosed;
        linkTag = tag;
        keys ??= book.Keys(tag!);
        attemptAt = now;
        link.Connect();
        SendHello();
    }

    private void SendHello()
    {
        if (link == null || linkTag == null || keys == null)
            return;
        helloAllow = [.. allow];
        helloLobby = session.InLobby;
        link.Hello(linkTag, keys.PublicKey, allow, helloLobby);
        Hellos++;
    }

    /// <summary>The connection let go, its events with it.</summary>
    private void Disconnect()
    {
        if (link == null)
            return;
        link.Received -= OnFrame;
        link.Closed -= OnClosed;
        link.Dispose();
        link = null;
        helloAllow = null;
        peers = [];
    }

    /// <summary>Off: the connection closed, and everything about the people of this character gone (rows, knocks, invites, prompts).</summary>
    private void Stop()
    {
        Disconnect();
        State = DirectoryState.Off;
        linkTag = null;
        Tries = 0;
        Lost = null;
        Problem = null;
        asking.Clear();
        knocked.Clear();
        invited.Clear();
        answered.Clear();
        prompts.Clear();
        known.Clear();
        foreach (var (peerTag, entry) in byTag)
            known[peerTag] = entry;
        foreach (var pair in pairs.Values)
            pair.Crypto.Dispose();
        pairs.Clear();
        keys?.Dispose();
        keys = null;
    }

    /// <summary>The connection was lost: made again on its schedule; your knocks, invites and prompts stay (your key and tag don't change).</summary>
    private void Suspend(string why)
    {
        var now = clock();
        if (State != DirectoryState.Reconnecting)
            Tries = 0;
        Disconnect();
        Lost = why;
        State = DirectoryState.Reconnecting;
        retryAt = now + RetryDelays[Math.Min(Tries, RetryDelays.Length - 1)];
    }

    private void OnClosed(string reason)
    {
        if (reason.Contains($": {LoopbackDirectory.Superseded}", StringComparison.Ordinal))
        {
            var halted = linkTag;
            Stop();
            haltedTag = halted;
            Problem = "Another Instant Pose took over your listing (a second game, or this plugin loaded again): this one stopped. Turn listing off and on to take it back.";
            return;
        }
        Suspend(reason);
    }

    private void OnFrame(DirectoryFrame frame)
    {
        switch (frame.Kind)
        {
            case DirectoryFrameKind.Peers:
                peers = frame.Peers ?? [];
                if (State != DirectoryState.Connected)
                {
                    State = DirectoryState.Connected;
                    Tries = 0;
                    Lost = null;
                    if (Problem == NotConnected)
                        Problem = null;
                }
                break;
            case DirectoryFrameKind.Message:
                Receive(frame.From!, frame.Payload!);
                break;
            case DirectoryFrameKind.Error:
                // A peer gone between its listing and your send, or a burst over the limit: nothing to tell beyond what times out.
                if (frame.Code is not ("not-mutual" or "rate-limited"))
                    Problem = $"The directory refused a frame: {frame.Code} ({frame.Message})";
                break;
        }
    }

    private void Receive(string from, string sealedMessage)
    {
        if (!byTag.ContainsKey(from) || Pair(from) is not { } crypto || crypto.Open(sealedMessage) is not { } plaintext ||
            DirectoryMessages.Decode(plaintext) is not { } message || message.From is { } sender && sender != from)
        {
            Dropped++;
            return;
        }
        switch (message.Kind)
        {
            case DirectoryMessage.Knock:
                // A peer knocking again and again gets an answer once each KnockQuiet: replying to each would get your socket closed (4003).
                if (answered.TryGetValue(from, out var at) && clock() - at < KnockQuiet)
                {
                    Dropped++;
                    return;
                }
                answered[from] = clock();
                Answer(from, ask: askFirst() || book.Trust(from, Peer(from)!.Key) != PeerTrust.Confirmed);
                break;
            // Not from the one you knocked on: someone else goes by their tag since.
            case DirectoryMessage.Answer or DirectoryMessage.No when knocked.TryGetValue(from, out var asked) && asked.Key != Peer(from)!.Key:
                Dropped++;
                break;
            case DirectoryMessage.Answer:
                // Taken late too, while the host's prompt could still be open: they let you in after your wait ran out.
                asking.Remove(from);
                if (!knocked.Remove(from))
                {
                    Dropped++;
                    return;
                }
                Admitted(from, message.Code!);
                break;
            case DirectoryMessage.Invite:
                Invited(from, message.Code!);
                break;
            case DirectoryMessage.No:
                if (!asking.Remove(from))
                {
                    // After the wait ran out, said already as no answer.
                    Dropped++;
                    return;
                }
                Problem = message.Why switch
                {
                    DirectoryMessage.NotInLobby => $"{Name(from)} isn't in a lobby any more.",
                    DirectoryMessage.Full => $"{Name(from)}'s lobby is full.",
                    _ => $"{Name(from)} didn't let you in.",
                };
                break;
        }
    }

    /// <summary>
    /// A knock on your lobby: answered now (its code, or why not), or with <paramref name="ask"/> a Let in / Decline prompt and a notification;
    /// a peer gone meanwhile said as the <see cref="Problem"/> unless <paramref name="quiet"/>.
    /// </summary>
    private void Answer(string from, bool ask, bool quiet = true)
    {
        if (!session.InLobby || session.Code is not { } code)
            Send(from, new DirectoryMessage(DirectoryMessage.No, Why: DirectoryMessage.NotInLobby), quiet);
        else if (session.Members.Count >= LoopbackRelay.MaxMembers)
            Send(from, new DirectoryMessage(DirectoryMessage.No, Why: DirectoryMessage.Full), quiet);
        else if (ask)
            Prompt(PromptKind.Knock, from, null, KnockPromptFor);
        else
            Send(from, new DirectoryMessage(DirectoryMessage.Answer, code), quiet);
    }

    /// <summary>
    /// The code your knock was let in with: joined, unless you are in a lobby or on your way to one by now. The first taken ends your other
    /// knocks (a code from them later is dropped) and the problem of one that went unanswered.
    /// </summary>
    private void Admitted(string from, string code)
    {
        if (Busy)
        {
            Problem = $"{Name(from)} let you in, but you're in a lobby now: leave it and ask again to join theirs.";
            return;
        }
        if (identity() is not { } me)
        {
            Problem = "Log in to join.";
            return;
        }
        asking.Clear();
        knocked.Clear();
        Problem = null;
        session.Join(code, me);
    }

    /// <summary>An invite: a Join / Dismiss prompt and a notification, unless it is to the lobby you are in.</summary>
    private void Invited(string from, string code)
    {
        if (session.InLobby && LobbyCode.Parse(code) is { } bytes && LobbyCode.Display(bytes) == session.Code)
            return;
        Prompt(PromptKind.Invite, from, code, InvitePromptFor);
    }

    /// <summary>
    /// A prompt about the peer opened, or one open already renewed (its code the newest, no second notification). Another key's knock or invite
    /// takes an open one over only when it is the confirmed one. With neither confirmed the prompt closes and says so: their yes to "was that
    /// you?" can't tell you which of the two it was. Your own invite's Send has no notification: you just pressed Invite.
    /// </summary>
    private void Prompt(PromptKind kind, string from, string? code, long lasts)
    {
        var key = Peer(from)!.Key;
        var trust = book.Trust(from, key);
        var until = clock() + lasts;
        var index = prompts.FindIndex(prompt => prompt.Kind == kind && prompt.Tag == from);
        if (index >= 0)
        {
            var open = prompts[index].Key;
            if (kind == PromptKind.Send || key == open || trust == PeerTrust.Confirmed)
            {
                prompts[index] = (kind, from, code, until, key);
                return;
            }
            Dropped++;
            if (book.Trust(from, open) != PeerTrust.Confirmed)
            {
                prompts.RemoveAt(index);
                Problem = $"Two different players asked under {Name(from)}'s name, so both were turned away. Check with {Name(from)}, then have them ask again.";
            }
            return;
        }
        prompts.Add((kind, from, code, until, key));
        if (kind == PromptKind.Send)
            return;
        var shown = TogetherTexts.Prompt(new DirectoryPrompt(kind, from, Label(from, false), lasts, trust));
        if (prompted != null)
            prompted(kind, from, shown, lasts);
        else
            notify?.Invoke(shown);
    }

    /// <summary>Whether the peer's prompt of <paramref name="kind"/> is still open (not answered, dismissed or expired).</summary>
    public bool IsOpen(PromptKind kind, string peerTag) => prompts.Any(prompt => prompt.Kind == kind && prompt.Tag == peerTag);

    /// <summary>The peer's prompt of <paramref name="kind"/> closed; its code (an invite's) and the key it was about, or null when none was open.</summary>
    private (string? Code, string Key)? TakePrompt(PromptKind kind, string from)
    {
        var index = prompts.FindIndex(prompt => prompt.Kind == kind && prompt.Tag == from);
        if (index < 0)
            return null;
        var taken = prompts[index];
        prompts.RemoveAt(index);
        return (taken.Code, taken.Key);
    }

    /// <summary>Knocks unanswered past their wait, invites greyed past theirs, prompts past theirs (a knock prompt answers declined) or, your own invites', out of a lobby.</summary>
    private void Expire(long now)
    {
        foreach (var (peerTag, until) in asking.ToArray())
            if (now >= until)
            {
                asking.Remove(peerTag);
                Problem = $"No answer from {Name(peerTag)}.";
            }
        foreach (var (peerTag, until) in invited.ToArray())
            if (now >= until)
                invited.Remove(peerTag);
        foreach (var (peerTag, knock) in knocked.ToArray())
            if (now >= knock.Until)
                knocked.Remove(peerTag);
        foreach (var (peerTag, at) in answered.ToArray())
            if (now - at >= KnockQuiet)
                answered.Remove(peerTag);
        foreach (var prompt in prompts.Where(prompt => now >= prompt.Until || prompt.Kind == PromptKind.Send && !session.InLobby).ToArray())
        {
            prompts.Remove(prompt);
            if (prompt.Kind == PromptKind.Knock)
                Send(prompt.Tag, new DirectoryMessage(DirectoryMessage.No, Why: DirectoryMessage.Declined), quiet: true);
        }
    }

    /// <summary>
    /// The message sealed with the pair's key and sent; false when the peer isn't listed (not connected, not mutual) or you aren't connected,
    /// said as the <see cref="Problem"/> unless <paramref name="quiet"/> (an answer nobody here asked for).
    /// </summary>
    private bool Send(string to, DirectoryMessage message, bool quiet)
    {
        if (link == null || Peer(to) == null || Pair(to) is not { } crypto)
        {
            if (!quiet)
                Problem = $"{Name(to)} isn't online with Instant Pose now.";
            return false;
        }
        link.SendTo(to, crypto.Seal(DirectoryMessages.Encode(message with { From = tag })));
        return true;
    }

    /// <summary>The pair's seal with the peer as the directory lists them now (made again when their key changed), or null.</summary>
    private PayloadCrypto? Pair(string peerTag)
    {
        if (tag == null || keys == null || peers.FirstOrDefault(peer => peer.Tag == peerTag) is not { } peer)
            return null;
        if (pairs.TryGetValue(peerTag, out var pair) && pair.Key == peer.Key)
            return pair.Crypto;
        if (pairs.Remove(peerTag, out var old))
            old.Crypto.Dispose();
        if (keys.PairKey(tag, peerTag, peer.Key) is not { } key)
            return null;
        var crypto = new PayloadCrypto(key);
        pairs[peerTag] = (peer.Key, crypto);
        return crypto;
    }

    public void Dispose() => Stop();
}
