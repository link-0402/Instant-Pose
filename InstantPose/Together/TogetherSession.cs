using System.Text;
using System.Text.RegularExpressions;
using InstantPose.Game;

namespace InstantPose.Together;

/// <summary>Where a GPose Together session stands.</summary>
internal enum TogetherState
{
    /// <summary>In no lobby.</summary>
    Idle,

    /// <summary>Connecting: the relay's welcome hasn't come yet.</summary>
    Connecting,

    Joined,

    /// <summary>
    /// The connection was lost for a reason that doesn't end the session: it is made again, the lobby and what came from it held meanwhile
    /// (<see cref="TogetherSession.StateText"/> says which try is next).
    /// </summary>
    Reconnecting,

    /// <summary>The lobby was left for a reason other than your own leave (<see cref="TogetherSession.Problem"/> says which).</summary>
    Closed,
}

/// <summary>
/// Who you are in a lobby: Instant Pose's version, your character's name and home world id, and its content id (0 when unknown), never sent: by it
/// another character logged in is told apart (<see cref="TogetherSession.LoggedInAs"/>).
/// </summary>
internal sealed record TogetherIdentity(string Plugin, string Name, uint World, ulong ContentId = 0);

/// <summary>A lobby member: the relay's id and join order, their hello once it came, and whether their version was refused here.</summary>
internal sealed class TogetherMember(int id, long order)
{
    public int Id { get; } = id;

    public long Order { get; } = order;

    public HelloPayload? Hello { get; set; }

    /// <summary>Their Instant Pose or protocol version differs from yours: nothing they send is taken.</summary>
    public bool Refused { get; set; }

    /// <summary>Their hello names a character another member (or you) names too: that character isn't synced until one of them leaves.</summary>
    public bool Conflict { get; set; }
}

/// <summary>A soft lock as the UI shows it: the object, the member holding it, how long it has been held and how long since its holder was last heard on it, in milliseconds.</summary>
internal sealed record TogetherLock(string Object, int Holder, long Age, long Silent);

/// <summary>Why a received payload was dropped.</summary>
internal enum DropReason
{
    /// <summary>It didn't open with the lobby's key or isn't a version 1 payload.</summary>
    Unreadable,

    /// <summary>Held for its sender's hello and dropped: more came before the hello than is held (<see cref="TogetherSession.EarlyFrames"/>, <see cref="TogetherSession.EarlyBytes"/>).</summary>
    NoHello,

    /// <summary>Its sender's version was refused.</summary>
    Refused,

    /// <summary>It changes an actor you own: only you edit those.</summary>
    Owned,

    /// <summary>It changes an actor another member owns.</summary>
    NotOwner,

    /// <summary>A kind only the scene controller sends, from someone else.</summary>
    ControllerOnly,

    /// <summary>It changes a character two members' hellos name.</summary>
    Conflict,

    /// <summary>Its sender is a connection left behind: its character came back as a newer member.</summary>
    Superseded,
}

/// <summary>
/// One player's GPose Together session (gpose-together-map sections 3.2, 3.8, 3.9 and 3.13): create or join a lobby by its code, leave it; the
/// members and their hellos (Instant Pose's version, the character, the protocol), a different version refused here with a clear message (the
/// newcomer leaves); a hello naming a character an older member names too supersedes that one (a connection left behind by a drop, which the
/// relay notices only later): it is treated as left here at once and what it still sends is dropped; an older session of yours hearing it
/// says so and goes on (never kicked by a hello); the scene controller role as the relay's <c>controller</c> frames say, a remote passed between
/// the players: the lobby's host (<see cref="Host"/>) holds it at first, anyone who asks for it gets it at once (the holder grants every request
/// unasked, no approval), the host takes it back the same way, and the holder may give it; the soft locks each member's
/// gestures hold, yours included, yours sent again every <see cref="LockBeat"/> and another member's dropped after <see cref="LockExpiry"/>
/// without a word from its holder on it; and the pose, model transform and status effect changes of the actors each member owns, sent from
/// the <see cref="ChangeFeed"/> and applied through <see cref="RemoteApply"/>. A change of an actor you own, or of one another member owns, is
/// dropped; a kind only the controller sends is dropped from anyone else; a kind this version doesn't apply is ignored. What a member sends before
/// their hello comes is held (at most <see cref="EarlyFrames"/> payloads and <see cref="EarlyBytes"/>, the oldest dropped past that) and taken in
/// order once it does; it goes if they leave or are refused. Every payload is sealed
/// with the lobby's key. Frames go out under the relay's rate limit (<see cref="SendRate"/> a second, bursts of <see cref="SendBurst"/>, a little
/// under the relay's 60 and 120): one that can't go yet is held and sent on a later tick, in order, never dropped, and the feed isn't asked for
/// more while any is held (what it holds is absolute, so it only merges). A connection lost after the welcome for a reason that isn't
/// <see cref="Terminal"/> is made again (<see cref="TogetherState.Reconnecting"/>): a try after 1, 2, 4, 8, 15 and 30 s, then every 30 s, for
/// <see cref="ReconnectFor"/>, then the session closes; meanwhile the lobby's code, your spawns' ids and the scene's table (other members' spawns
/// too) are kept, and the join goes as any join does. Everything happens on the framework thread in <see cref="Tick"/>: the transport's frames,
/// the feed's payloads and the applies. Owns the feed. With a <see cref="SceneSync"/> (G1b, section 3.10) it also carries the
/// scene: the lights, props and cameras anyone changes, the controller's environment, fog, studio set, stage, void mode and shader lights, and a
/// snapshot from the controller to each newcomer; without one those kinds are ignored. With a <see cref="LookFeed"/> it sends your own character's
/// look when it changes (withdrawn out of GPose), after each welcome and to each newcomer, and hands each member's look on their own character to
/// <see cref="LookReceived"/>. The relay's stamps on its acks and on other members' frames time a shared clock (<see cref="RelayClock"/>); with a
/// <see cref="RemoteAnims"/> (together-animation-sync-plan) the Animation window's clips go out stamped with it and the others' play here, a
/// <c>clock</c> payload going out once a second while they show and no recent ack timed it; without one those kinds are ignored. What went
/// missing on the way is found by the members' checks and sent again (TogetherSession.Checks.cs). No game access: the offline tests compile this
/// file.
/// </summary>
internal sealed partial class TogetherSession(Func<string, ITransport> connect, SyncIds ids, ChangeFeed feed, RemoteApply apply, Func<long>? clockMilliseconds = null,
    SceneSync? scene = null, Func<uint, string?>? worldName = null, LookFeed? looks = null, RemoteAnims? anims = null)
    : IDisposable
{
    /// <summary>A member's look on their own character (its name and home world), as they sent it, or null when they withdrew it; raised in <see cref="Tick"/>.</summary>
    public event Action<string, uint, CharaFile?>? LookReceived;

    /// <summary>How often a <c>clock</c> payload may go while another member's clip plays here and the clock is stale, in milliseconds.</summary>
    public const long ClockAskInterval = 1000;

    private readonly RelayClock relayClock = new();
    private long clockAskAt = long.MinValue / 2;

    /// <summary>The frames a second sent at most, and the most sent at once after a quiet spell.</summary>
    public const double SendRate = 50, SendBurst = 100;

    /// <summary>What is held per member before their hello: payloads, and their sealed size in all.</summary>
    public const int EarlyFrames = 256, EarlyBytes = 1 << 20;

    /// <summary>How often each lock you hold is sent again, and how long another member's lock lasts here with no word from them on it, in milliseconds.</summary>
    public const long LockBeat = 2000, LockExpiry = 5000;

    /// <summary>How long a lost connection is tried again before the session closes, and how long one try may go without a welcome, in milliseconds.</summary>
    public const long ReconnectFor = 300_000, AttemptWait = 15_000;

    /// <summary>The waits before each try to connect again, the last repeated.</summary>
    public static readonly long[] RetryDelays = [1000, 2000, 4000, 8000, 15_000, 30_000];

    private readonly Func<long> clock = clockMilliseconds ?? (() => Environment.TickCount64);
    private readonly Queue<Action<ITransport>> outbox = [];
    private double tokens = SendBurst;
    private long tokensAt;
    private readonly Dictionary<int, TogetherMember> members = [];
    // The member a request for the role was granted to, until the role moves (0: none): one grant at a time, since a second answer would come
    // from a controller who no longer holds the role (the relay drops the other requests on the move; their askers ask the new holder at once).
    private int granted;
    // When your request for the role last went (asked again every AskAgain while no answer comes).
    private long askedAt;
    private readonly Dictionary<string, int> locks = new(StringComparer.Ordinal);
    // When each lock was taken by its holder, and when its holder was last heard on it (yours: last sent).
    private readonly Dictionary<string, (long Since, long Heard)> lockTimes = new(StringComparer.Ordinal);
    // The relay seq of the lock-on that began each hold (yours: its ack's; 0 until that comes): of two grabs crossing, the earlier wins.
    private readonly Dictionary<string, long> lockSeqs = new(StringComparer.Ordinal);
    private readonly Dictionary<DropReason, int> drops = [];
    // Each member's payloads that came before their hello, in order, with their seq, hash (an actor's) and sealed size, and that size in all.
    private readonly Dictionary<int, (Queue<(TogetherPayload Payload, long Seq, ulong Hash, int Bytes)> Frames, int Bytes)> early = [];
    // Each data frame sent and not yet answered, by its ref (from 1, increasing per connection), with what hears the relay's answer: the relay's
    // ack and any error it sends for a data frame carry the frame's ref; errors to control frames carry none and answer nothing here.
    private readonly Dictionary<long, Action<long>?> unacked = [];
    // Members superseded by a newer one naming the same character (your own connection from before a drop too): dropped until the relay says left.
    private readonly HashSet<int> superseded = [];
    // Every name and world a hello brought since the lobby was opened, with the member id that sent it last: what a problem or note may name.
    private readonly Dictionary<(string Name, uint World), int> named = [];
    private long lastRef;
    private ITransport? transport;
    private PayloadCrypto? crypto;
    private TogetherIdentity? me;
    // Welcomed into this lobby since it was opened: a connection lost after that is made again.
    private bool welcomed;
    // Your member ids from before each drop in this lobby (cleared when it closes), the drop's time, when the next try may go, and when the
    // try now running went.
    private readonly HashSet<int> pastYou = [];
    // The welcome's members taken for your own past connections by their id alone, with their join order: an id the relay gave out again
    // (member ids start over once a lobby empties) shows itself by a hello naming another character, and is a member again then.
    private readonly Dictionary<int, long> pastListed = [];
    private long reconnectSince, retryAt, attemptAt;
    // Back after a drop with the role still on your old connection: the scene's held spawns wait for it to move.
    private bool awaitingRole;

    public TogetherState State { get; private set; }

    /// <summary>Why the session can't go on, or why the last action failed; null when all is well.</summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// Every character a hello named since the lobby was opened (refused ones too), with the member id that named it last, kept past a close:
    /// what <see cref="Problem"/> and <see cref="Note"/> may name, so the UI can mask them under Hide player names.
    /// </summary>
    public IReadOnlyDictionary<(string Name, uint World), int> Named => named;

    /// <summary>Something to tell the player that isn't a problem (a request declined), or null.</summary>
    public string? Note { get; private set; }

    /// <summary>The lobby's code as shown, while in one, and after it closed for a reason other than your own leave.</summary>
    public string? Code { get; private set; }

    /// <summary>The id the relay knows the lobby by, as long as <see cref="Code"/>.</summary>
    public string? LobbyId { get; private set; }

    /// <summary>Your member id, 0 before the welcome.</summary>
    public int You { get; private set; }

    /// <summary>The scene controller's member id, 0 before the welcome.</summary>
    public int Controller { get; private set; }

    public bool IsController => State == TogetherState.Joined && You == Controller;

    public SlappySync? Slappy { get; set; }

    /// <summary>
    /// The lobby's host: the member there longest (the lowest join order, you included), who holds the controller role by default and may take it
    /// back at any time (<see cref="RequestControl"/>, granted at once like anyone's). The relay passes the role to the same member when its
    /// holder leaves. 0 before the welcome. A host whose connection was made again joined anew, so the role's default passes on with it.
    /// </summary>
    public int Host => members.Count == 0 ? 0 : members.Values.MinBy(member => (member.Order, member.Id))!.Id;

    /// <summary>Whether the session is in a lobby: joined, or its connection being made again (what came from the lobby is held).</summary>
    public bool InLobby => State is TogetherState.Joined or TogetherState.Reconnecting;

    /// <summary>The tries to connect again made since the connection was lost (the one running included); 0 when not reconnecting.</summary>
    public int Tries { get; private set; }

    /// <summary>Why the connection was lost, while it is made again; null otherwise.</summary>
    public string? Lost { get; private set; }

    /// <summary>How long until the next try, in milliseconds, while reconnecting with none running; null otherwise.</summary>
    public long? NextTry => State == TogetherState.Reconnecting && transport == null ? Math.Max(0, retryAt - clock()) : null;

    /// <summary>How long the connection has been lost, in milliseconds, while reconnecting; 0 otherwise.</summary>
    public long ReconnectingFor => State == TogetherState.Reconnecting ? clock() - reconnectSince : 0;

    /// <summary>The state in words, reconnecting with its try: "reconnecting (try 2, next in 4s)", or "(try 2)" while it runs.</summary>
    public string StateText => State switch
    {
        TogetherState.Reconnecting when NextTry is { } next => $"reconnecting (try {Tries + 1}, next in {(next + 999) / 1000}s)",
        TogetherState.Reconnecting => $"reconnecting (try {Tries})",
        _ => State.ToString().ToLowerInvariant(),
    };

    /// <summary>The members, you included, by join order.</summary>
    public IReadOnlyList<TogetherMember> Members => [.. members.Values.OrderBy(member => member.Order)];

    public TogetherMember? Member(int id) => members.GetValueOrDefault(id);

    /// <summary>A character as the session's texts name it: "Name (World)", the home world by its name where the game's data gives one.</summary>
    public string Who(string name, uint world) => TogetherTexts.Who(name, world, worldName);

    /// <summary>The soft locks held now: the object (an actor's sync id, or <c>env</c>) to the member whose gesture holds it.</summary>
    public IReadOnlyDictionary<string, int> Locks => locks;

    /// <summary>Who holds the lock on <paramref name="obj"/>, or null.</summary>
    public int? LockOwner(string obj) => locks.TryGetValue(obj, out var member) ? member : null;

    /// <summary>The soft locks held now with their holders and ages, for the UI.</summary>
    public IReadOnlyList<TogetherLock> LockList => [.. locks.Keys.Select(LockOf).OfType<TogetherLock>()];

    /// <summary>The lock on <paramref name="obj"/>: its holder, how long it has been held and how long since its holder was heard on it; null when free.</summary>
    public TogetherLock? LockOf(string obj)
    {
        if (!locks.TryGetValue(obj, out var holder))
            return null;
        var now = clock();
        var (since, heard) = lockTimes.GetValueOrDefault(obj, (now, now));
        return new TogetherLock(obj, holder, now - since, now - heard);
    }

    /// <summary>Payloads dropped for <paramref name="reason"/> since the lobby was joined.</summary>
    public int Dropped(DropReason reason) => drops.GetValueOrDefault(reason);

    /// <summary>Payloads of a kind this version doesn't apply, ignored since the lobby was joined.</summary>
    public int Ignored { get; private set; }

    public SyncIds Ids => ids;

    public RemoteApply Apply => apply;

    /// <summary>The scene sync, or null when this session carries poses only.</summary>
    public SceneSync? Scene => scene;

    /// <summary>Your data frames the relay hasn't answered yet (its <c>ack</c>, or its error for a refused one).</summary>
    public int Unacked => unacked.Count;

    /// <summary>The shared clock's estimate from the relay's stamps.</summary>
    public RelayClock Clock => relayClock;

    /// <summary>Other members' clips playing here, or null when this session doesn't carry animations.</summary>
    public RemoteAnims? Anims => anims;

    /// <summary>The relay's time now in milliseconds, or null before any stamp was heard.</summary>
    public double? ServerNow => relayClock.ServerNow(clock());

    /// <summary>How long ago the clock's newest ack sample came, in milliseconds; null before any.</summary>
    public long? LastAckAge => relayClock.LastAck is { } at ? clock() - at : null;

    /// <summary>The relay's time now in microseconds, as its stamps count, or null before any stamp was heard.</summary>
    public long? ServerMicros => ServerNow is { } now ? (long)Math.Round(now * 1000) : null;

    /// <summary>Creates a lobby with a new code and joins it; the code as shown.</summary>
    public string Create(TogetherIdentity identity)
    {
        var code = LobbyCode.New();
        Open(code, identity);
        return Code!;
    }

    /// <summary>
    /// Joins the lobby of <paramref name="code"/> as typed; false, with <see cref="Problem"/> saying why, when it isn't a code. The lobby being
    /// reconnected to, as the same character: its next try goes now.
    /// </summary>
    public bool Join(string code, TogetherIdentity identity)
    {
        if (LobbyCode.Parse(code) is not { } bytes)
        {
            Problem = $"That isn't a lobby code: a code is {LobbyCode.Characters} letters and digits, such as XXXXX-XXXXX-XXXXX-XXXXX-XXXXXX.";
            return false;
        }
        if (State == TogetherState.Reconnecting && LobbyCode.Keys(bytes).LobbyId == LobbyId && identity == me)
        {
            retryAt = clock();
            return true;
        }
        Open(bytes, identity);
        return true;
    }

    /// <summary>Leaves the lobby, if in one, or stops reconnecting to it; its code, problem and note are forgotten.</summary>
    public void Leave()
    {
        Close(null);
        Problem = Note = null;
        // Left for good: your spawns get new ids on the next join (a lost connection keeps them for a join of the same lobby).
        ids.ForgetSpawns();
    }

    /// <summary>
    /// The character logged in now by its content id, 0 while there is none (the title screen, loading). One other than the lobby was opened as
    /// leaves it, said in <see cref="Note"/>: its changes would go out as the first one's. Whether it was left.
    /// </summary>
    public bool LoggedInAs(ulong contentId)
    {
        if (State is TogetherState.Idle or TogetherState.Closed || contentId == 0 || me is not { ContentId: not 0 } opened || opened.ContentId == contentId)
            return false;
        Leave();
        Note = "You left the lobby because you switched characters.";
        return true;
    }

    /// <summary>
    /// Whether you asked for the controller role and it hasn't come yet: until the role comes to you, or a decline (an older version's). A move
    /// to someone else drops every open request at the relay, so one that crossed another's grant is asked of the new holder at once; one with
    /// no answer is asked again every <see cref="AskAgain"/> (a holder whose connection is half-open never answers, and each request has the
    /// relay check its members' liveness, which passes the role on once the dead connection is found).
    /// </summary>
    public bool Asking { get; private set; }

    /// <summary>How long a request for the role waits for its answer before it is sent again, in milliseconds.</summary>
    public const long AskAgain = 10_000;

    /// <summary>Whether the role is on one of your own connections from before a drop (the relay hasn't noticed it went): nobody else holds it.</summary>
    public bool ControllerIsPastYou => Controller != 0 && Controller != You && pastYou.Contains(Controller);

    /// <summary>Frames held back by the rate limit, to go on later ticks.</summary>
    public int Held => outbox.Count;

    /// <summary>Asks for the role: the holder grants it at once (the host taking it back too).</summary>
    public void RequestControl()
    {
        if (State != TogetherState.Joined || IsController)
            return;
        Asking = true;
        Ask();
    }

    private void Ask()
    {
        askedAt = clock();
        Queue(wire => wire.SendControl(ControlOp.Request));
    }

    /// <summary>Hands the role over to <paramref name="member"/> unasked.</summary>
    public void GiveControl(int member)
    {
        if (State == TogetherState.Joined)
            Queue(wire => wire.SendControl(ControlOp.Give, member));
    }

    /// <summary>
    /// A tracked actor went: what the feed held for it goes (its lock given back), the status effects synced onto it are forgotten (put on again
    /// wherever its id shows next), and its sync id goes with it.
    /// </summary>
    public void ActorRemoved(int objectIndex)
    {
        feed.Forget(objectIndex);
        apply.ActorRemoved(objectIndex);
        ids.Forget(objectIndex);
    }

    /// <summary>
    /// Once a tick on the framework thread: the relay's frames, then, while reconnecting, the next try when it is due; out of the lobby, only
    /// GPose's end seen by the scene; joined, the locks gone
    /// silent dropped, the frames held back, then your changes out (only once nothing is held; a clip's playback stamped with the relay's
    /// time), your locks sent again when due, your check and what is missing here asked for (TogetherSession.Checks.cs), then the others' applied
    /// and their clips played.
    /// </summary>
    public void Tick()
    {
        transport?.Pump();
        if (State == TogetherState.Reconnecting)
        {
            Reconnect();
            // GPose may end meanwhile: the scene still sees it, so nothing kept is taken for deleted once back.
            scene?.Away();
            return;
        }
        if (State != TogetherState.Joined)
        {
            // Out of the lobby too: the scene's table stays for a join of the same lobby.
            scene?.Away();
            return;
        }
        var now = clock();
        ExpireLocks(now);
        if (Asking && !IsController && now - askedAt >= AskAgain)
            Ask();
        Flush();
        if (outbox.Count == 0)
        {
            foreach (var payload in feed.Take())
                Send(payload is AnimPayload { At: 0 } anim && ServerMicros is { } at ? anim with { At = at } : payload);
            if (ids.Self is { } wearer && looks != null && looks.Take(out var look))
                Send(new LookPayload(wearer, look));
            foreach (var due in scene?.Take(Controller, ControllerIsPastYou) ?? [])
                Send(due.Payload, due.To, due.Sent);
        }
        // Not while frames are held: a backlog holds the locks' own gives back too, and beats would only add to it.
        if (outbox.Count == 0)
            Beat(now);
        // Another member's clip is placed by the shared clock: an ack times it again when none came lately.
        if (outbox.Count == 0 && anims?.Showing == true && relayClock.Stale(now) && now - clockAskAt >= ClockAskInterval)
        {
            clockAskAt = now;
            Send(new ClockPayload());
        }
        if (outbox.Count == 0)
            Checks(now);
        PutBack(now);
        apply.Tick();
        // What a clip does to an actor here (its edits put on and taken off) is its member's, not a change made here.
        using (feed.Remote())
            anims?.Tick(ServerNow);
        scene?.Tick(Controller);
        Slappy?.Tick(this, now, outbox.Count == 0);
    }

    /// <summary>
    /// Seals <paramref name="payload"/> and sends it to every other member, or to <paramref name="to"/>, now or, past the rate limit, on a later
    /// tick; your own lock is noted here at once (a delete of a scene object gives its lock back). <paramref name="sent"/> hears the relay's
    /// answer for the frame: the seq it went out with (its <c>ack</c>), or 0 when the relay refused it or it couldn't be sent (too large, no lobby).
    /// </summary>
    public void Send(TogetherPayload payload, int? to = null, Action<long>? sent = null)
    {
        if (State != TogetherState.Joined || transport == null || crypto == null)
        {
            sent?.Invoke(0);
            return;
        }
        byte[] bytes;
        try
        {
            bytes = TogetherCodec.Encode(payload);
        }
        catch (ArgumentException)
        {
            // A number JSON can't hold: nobody could take it, and what goes out after it still does.
            Problem = $"A {payload.Kind} change held a value that can't be sent.";
            sent?.Invoke(0);
            return;
        }
        var sealedPayload = crypto.Seal(bytes);
        var reference = ++lastRef;
        // The whole frame must stay within the relay's limit; the feed splits poses well below it, the scene its snapshots.
        if (Encoding.UTF8.GetByteCount(RelayFrames.Data(sealedPayload, to, reference)) > RelayFrames.MaxFrameBytes)
        {
            Problem = $"A {payload.Kind} change was too large for the relay and wasn't sent.";
            sent?.Invoke(0);
            return;
        }
        // Whatever becomes of the frame now: a member who doesn't get it has another number, and asks.
        if (to == null && ActorSums.Counts(payload))
            mine.Note(payload, ActorSums.Hash(bytes));
        if (to == null && (ActorSums.Counts(payload) || payload is ScenePayload or StatePayload))
            Changed();
        if (payload is LockPayload held && to == null)
        {
            var fresh = held.On && LockOwner(held.Object) != You;
            Lock(held, You, 0);
            // A hold of yours begun: its seq is the relay's ack of this frame.
            if (fresh)
            {
                var answer = sent;
                sent = seq =>
                {
                    if (seq > 0 && LockOwner(held.Object) == You && lockSeqs.GetValueOrDefault(held.Object) == 0)
                        lockSeqs[held.Object] = seq;
                    answer?.Invoke(seq);
                };
            }
        }
        if (payload is ScenePayload { Delete: true } gone && to == null)
            Unlock(gone.Id.ToString("D"));
        Queue(wire =>
        {
            unacked[reference] = sent;
            relayClock.Sent(reference, clock());
            wire.SendData(sealedPayload, to, reference);
        });
    }

    /// <summary>A frame for the relay, behind any held back; sent at once when the rate limit allows.</summary>
    private void Queue(Action<ITransport> send)
    {
        outbox.Enqueue(send);
        Flush();
    }

    /// <summary>The held frames sent, oldest first, while the token bucket has tokens.</summary>
    private void Flush()
    {
        var now = clock();
        tokens = Math.Min(SendBurst, tokens + (now - tokensAt) * SendRate / 1000);
        tokensAt = now;
        while (outbox.Count > 0 && tokens >= 1 && transport != null)
        {
            tokens--;
            outbox.Dequeue()(transport);
        }
    }

    private void Open(byte[] code, TogetherIdentity identity)
    {
        Close(null);
        var keys = LobbyCode.Keys(code);
        me = identity;
        Code = LobbyCode.Display(code);
        LobbyId = keys.LobbyId;
        crypto = new PayloadCrypto(keys.PayloadKey);
        ids.Start(identity.Name, identity.World, keys.LobbyId);
        Problem = Note = null;
        named.Clear();
        drops.Clear();
        Ignored = 0;
        tokens = SendBurst;
        tokensAt = clock();
        State = TogetherState.Connecting;
        Connect();
    }

    /// <summary>A connection to the lobby, its frames heard from the next pump.</summary>
    private void Connect()
    {
        transport = connect(LobbyId!);
        transport.Received += OnFrame;
        transport.Closed += OnClosed;
        transport.Connect();
    }

    /// <summary>The connection let go, its events with it.</summary>
    private void Disconnect()
    {
        if (transport == null)
            return;
        transport.Received -= OnFrame;
        transport.Closed -= OnClosed;
        transport.Dispose();
        transport = null;
    }

    /// <summary>
    /// Leaves the lobby: <paramref name="why"/> null for your own leave (back to idle, the code forgotten), else the reason it closed (the code
    /// kept to show).
    /// </summary>
    private void Close(string? why)
    {
        if (Slappy != null)
            Slappy.Enabled = false;
        Disconnect();
        crypto?.Dispose();
        crypto = null;
        apply.Clear();
        anims?.Clear();
        relayClock.Clear();
        feed.ForgetPlays();
        // The scene's table stays for a join of the same lobby: what came from it keeps its ids.
        scene?.Leave();
        Reset();
        ids.Clear();
        welcomed = false;
        pastYou.Clear();
        pastListed.Clear();
        Tries = 0;
        Lost = null;
        if (why == null)
            Code = LobbyId = null;
        else
            Problem = why;
        if (State != TogetherState.Idle)
            State = why == null ? TogetherState.Idle : TogetherState.Closed;
    }

    /// <summary>What belongs to one connection: the members, the locks, the frames in flight and held, the feed's interest.</summary>
    private void Reset()
    {
        Slappy?.Reset();
        feed.Active = false;
        unacked.Clear();
        relayClock.Reset();
        early.Clear();
        lastRef = 0;
        members.Clear();
        granted = 0;
        locks.Clear();
        lockTimes.Clear();
        lockSeqs.Clear();
        outbox.Clear();
        superseded.Clear();
        pastListed.Clear();
        awaitingRole = false;
        Asking = false;
        You = Controller = 0;
        ResetChecks();
    }

    /// <summary>
    /// The connection was lost and will be made again: what belonged to it goes, the lobby's code and key, your spawns' ids, what was applied and
    /// the scene's table (other members' spawns held) stay; the next try waits its turn. A try that failed comes here too.
    /// </summary>
    private void Suspend(string why)
    {
        var now = clock();
        if (State != TogetherState.Reconnecting)
        {
            reconnectSince = now;
            Tries = 0;
            // A note from the connection lost ("Back in the lobby", a declined request) is past: the state line says what goes on now.
            Note = null;
        }
        // Each connection of yours the relay may still list (a second drop within its liveness check leaves two).
        if (You != 0)
            pastYou.Add(You);
        Disconnect();
        scene?.Leave(hold: true);
        Reset();
        Lost = why;
        State = TogetherState.Reconnecting;
        retryAt = now + Delay();
    }

    private long Delay() => RetryDelays[Math.Min(Tries, RetryDelays.Length - 1)];

    /// <summary>While reconnecting: given up past <see cref="ReconnectFor"/>; a try with no welcome past <see cref="AttemptWait"/> dropped; the next try once due.</summary>
    private void Reconnect()
    {
        var now = clock();
        if (now - reconnectSince >= ReconnectFor)
        {
            Close($"The connection to the lobby was lost and couldn't be made again within {ReconnectFor / 60_000} minutes: {Lost}");
            return;
        }
        if (transport != null)
        {
            if (now - attemptAt < AttemptWait)
                return;
            Disconnect();
            retryAt = now + Delay();
            return;
        }
        if (now < retryAt)
            return;
        Tries++;
        attemptAt = now;
        // Every other member's id is forgotten; your spawns keep theirs (the same lobby, the same character).
        ids.Start(me!.Name, me.World, LobbyId);
        tokens = SendBurst;
        tokensAt = now;
        Connect();
    }

    /// <summary>
    /// Whether a lost connection ends the session rather than being made again: the lobby full (4001), the relay's rate limit (4003: what
    /// overran it would again), the transport closed by its own leave, a frame from the relay over the protocol's limit, and a relay refusing
    /// the address (HTTP 400, 404 or 426). A close before the first welcome ends it too (<see cref="OnClosed"/>).
    /// </summary>
    public static bool Terminal(string reason) =>
        reason.Contains($": {LoopbackRelay.LobbyFull}", StringComparison.Ordinal) || reason.Contains($": {LoopbackRelay.RateLimited}", StringComparison.Ordinal) ||
        reason == QueuedTransport.LeftReason || reason.Contains("sent a frame over", StringComparison.Ordinal) || RefusedStatus().IsMatch(reason);

    [GeneratedRegex("status code '(400|404|426)'")]
    private static partial Regex RefusedStatus();

    // The relay's close codes said in words: 4001 a ninth member, 4003 too many frames, 4004 nothing heard for 75 s.
    private static string Words(string reason) =>
        reason.Contains($": {LoopbackRelay.LobbyFull}", StringComparison.Ordinal) ? $"The lobby is full: at most {LoopbackRelay.MaxMembers} players."
            : reason.Contains($": {LoopbackRelay.RateLimited}", StringComparison.Ordinal) ? "The relay closed the connection: too many changes were sent too fast."
            : reason.Contains($": {LoopbackRelay.TimedOut}", StringComparison.Ordinal) ? "The relay closed the connection: it heard nothing from you for over a minute."
            : reason;

    // Lost after a welcome for a reason that isn't terminal: made again; else closed. A full lobby while reconnecting is tried again too: your
    // own connection from before the drop may hold the slot until the relay's liveness check frees it.
    private void OnClosed(string reason)
    {
        if (welcomed && (!Terminal(reason) || State == TogetherState.Reconnecting && reason.Contains($": {LoopbackRelay.LobbyFull}", StringComparison.Ordinal)))
            Suspend(Words(reason));
        else
            Close(Words(reason));
    }

    private void OnFrame(RelayFrame frame)
    {
        switch (frame.Kind)
        {
            case RelayFrameKind.Welcome:
                Welcome(frame);
                break;
            case RelayFrameKind.Joined:
                members.TryAdd(frame.Id, new TogetherMember(frame.Id, frame.Order));
                // Each newcomer gets your hello; they answer with theirs.
                SendHello(frame.Id);
                break;
            case RelayFrameKind.Left:
                // A member superseded here already went; the relay's word of it only ends dropping what it sends.
                pastListed.Remove(frame.Id);
                if (!superseded.Remove(frame.Id))
                    Left(frame.Id);
                break;
            case RelayFrameKind.Controller:
                // The relay drops every open request when the role moves: yours, still unanswered, is asked of the new holder at once.
                if (Controller != frame.Id)
                    Slappy?.Reset();
                Controller = frame.Id;
                granted = 0;
                // The scene is the new controller's to tell; yours is the lobby's when that is you.
                sceneThere = null;
                sceneTries = 0;
                SceneInStep = null;
                if (IsController)
                {
                    Asking = false;
                    Changed();
                }
                else if (Asking)
                    Ask();
                // A controller who left hands its objects on here: the left frame came before this one.
                scene?.Adopt(Controller, members.Keys);
                // The role moved off your own connections from before a drop: the scene asks the new controller for the snapshot now.
                if (awaitingRole && !pastYou.Contains(Controller))
                {
                    awaitingRole = false;
                    scene?.Resettle();
                }
                break;
            case RelayFrameKind.ControlRequest:
                // The role is a remote: whoever asks gets it at once, no approval. One grant until the role moves (the relay sends a repeated
                // request again; another asker's answer would come from a controller who no longer holds it).
                if (IsController && granted == 0)
                {
                    var asker = granted = frame.Id;
                    Queue(wire => wire.SendControl(ControlOp.Answer, asker, true));
                }
                break;
            // Kept for an older version that still declines.
            case RelayFrameKind.ControlDeclined:
                Asking = false;
                Note = $"{Name(frame.Id)} declined your request for the controller role.";
                break;
            case RelayFrameKind.Data:
                Data(frame.Id, frame.Payload!, frame.Seq);
                heard = Math.Max(heard, frame.Seq);
                break;
            case RelayFrameKind.Ack:
                heard = Math.Max(heard, frame.Seq);
                relayClock.Acked(frame.Ref, frame.Seq, clock());
                if (unacked.Remove(frame.Ref, out var acked))
                    acked?.Invoke(frame.Seq);
                break;
            case RelayFrameKind.Error:
                Problem = $"The relay refused a change: {frame.Code} ({frame.Message})";
                // A data frame the relay refused gets this error instead of its ack, under its ref; an error without one answers a control frame.
                // Rate-limited is a refusal for now (-1: sent again), the others for good (0).
                if (frame.Ref > 0)
                    relayClock.Forget(frame.Ref);
                if (frame.Ref > 0 && unacked.Remove(frame.Ref, out var refused))
                    refused?.Invoke(frame.Code == "rate-limited" ? -1 : 0);
                // One without answers a control frame: a grant refused (its asker gone) doesn't hold the next request up.
                else if (frame.Ref == 0)
                    granted = 0;
                break;
        }
    }

    private void Welcome(RelayFrame frame)
    {
        var back = State == TogetherState.Reconnecting;
        You = frame.Id;
        Controller = frame.Controller;
        members.Clear();
        foreach (var member in frame.Members ?? [])
            members[member.Id] = new TogetherMember(member.Id, member.Order);
        // Your connections from before a drop, still listed (the relay hasn't noticed they went): gone here, what they send never yours. By id
        // alone: one whose hello names another character is someone else with that id given out again (Reclaim).
        foreach (var past in pastYou)
            if (past != You && members.Remove(past, out var listed))
            {
                superseded.Add(past);
                pastListed[past] = listed.Order;
            }
        // The relay lists you too; should it not, you are the newest.
        if (!members.ContainsKey(You))
            members[You] = new TogetherMember(You, members.Count == 0 ? 0 : members.Values.Max(member => member.Order) + 1);
        members[You].Hello = Hello();
        State = TogetherState.Joined;
        welcomed = true;
        if (back)
        {
            Note = $"Back in the lobby after {Tries} {(Tries == 1 ? "try" : "tries")}.";
            Lost = null;
            Tries = 0;
        }
        feed.Active = true;
        // Members there before you: the controller sends you the scene. Not a controller left behind by your own drop, who never will: what was
        // held over the drop then waits for the role to move (the relay's liveness check), and a snapshot is asked of the next controller.
        awaitingRole = Controller != You && pastYou.Contains(Controller);
        scene?.Start(You, Controller, members.Count > 1 && Controller != You && !awaitingRole, LobbyId!, ids.Self, awaitingRole);
        scene?.Adopt(Controller, members.Keys);
        SendHello();
        // Your look goes to everyone once more at the next read: those there before you have none of yours yet.
        looks?.Reset();
    }

    /// <summary>Your hello, again until the relay takes it: what you send is held or dropped by whoever hasn't got it.</summary>
    private void SendHello(int? to = null) => Send(Hello(), to, seq =>
    {
        if (seq < 0)
            SendHello(to);
    });

    /// <summary>
    /// A member the welcome took for your own past connection by its id, whose hello names another character: the relay gave the id out again
    /// (ids start over once a lobby empties). A member again, its hello taken next; when it holds the role, the scene's snapshot is asked of it
    /// now instead of waiting for the role to move.
    /// </summary>
    private void Reclaim(int id, long order)
    {
        pastListed.Remove(id);
        superseded.Remove(id);
        pastYou.Remove(id);
        members[id] = new TogetherMember(id, order);
        scene?.Adopt(Controller, members.Keys);
        if (awaitingRole && Controller == id)
        {
            awaitingRole = false;
            scene?.Resettle();
        }
    }

    private void Left(int id)
    {
        Slappy?.Follow(id, false);
        members.Remove(id);
        early.Remove(id);
        ForgetChecks(id);
        if (granted == id)
            granted = 0;
        foreach (var obj in locks.Where(held => held.Value == id).Select(held => held.Key).ToArray())
            Unlock(obj);
        // While the ids still say whose their character and spawns were.
        anims?.DropMember(id);
        var gone = ids.RemoveMember(id);
        apply.Drop(gone);
        anims?.Drop(gone);
        ForgetNoted(gone);
        scene?.Adopt(Controller, members.Keys);
        Conflicts();
        // Their last changes may have reached the others alone, and nobody else says so.
        if (IsController)
            Changed();
    }

    /// <summary>
    /// A member whose character came back as a newer member (or is yours, from before a drop): treated as left here at once (its locks, what it
    /// sent before its hello and what waited for it go, its objects pass on), and what it still sends dropped until the relay says it left.
    /// </summary>
    private void Supersede(int id)
    {
        superseded.Add(id);
        if (early.Remove(id, out var held))
            for (var i = 0; i < held.Frames.Count; i++)
                Drop(DropReason.Superseded);
        Left(id);
    }

    // Which of two members naming one character joined later: the relay's order, then its id.
    private static bool Newer(TogetherMember member, TogetherMember than) => member.Order != than.Order ? member.Order > than.Order : member.Id > than.Id;

    /// <summary>Who names a character someone else names too, as the ids say now; told once when a conflict comes.</summary>
    private void Conflicts()
    {
        foreach (var member in members.Values)
        {
            var conflict = member.Id == You ? ids.SelfConflicted : ids.InConflict(member.Id);
            if (conflict && !member.Conflict && member.Id != You && member.Hello is { } hello)
                Problem = $"{Who(hello.Name, hello.World)} is in the lobby twice, or someone uses that name: that character isn't synced until one of them leaves.";
            // What was dropped meanwhile is found by the next checks.
            if (conflict != member.Conflict)
                Changed();
            member.Conflict = conflict;
        }
    }

    private void Data(int from, string sealedPayload, long seq)
    {
        // Stamped by the relay as it went on to you: a bound on the shared clock.
        if (from != You)
            relayClock.Heard(seq, clock());
        // A past id of yours may be someone else's now: its hello is read to tell.
        if (superseded.Contains(from) && !pastListed.ContainsKey(from))
        {
            Drop(DropReason.Superseded);
            return;
        }
        if (crypto!.Open(sealedPayload) is not { } plaintext || TogetherCodec.Decode(plaintext) is not { } payload)
        {
            Drop(DropReason.Unreadable);
            return;
        }
        if (pastListed.TryGetValue(from, out var order))
        {
            if (payload is not HelloPayload claim || SyncIds.CharacterId(claim.Name, claim.World) == ids.Self)
            {
                // Yours after all (or nothing to tell by yet): dropped as before; a hello naming you settles it.
                if (payload is HelloPayload)
                    pastListed.Remove(from);
                Drop(DropReason.Superseded);
                return;
            }
            Reclaim(from, order);
        }
        if (!members.TryGetValue(from, out var member))
            members[from] = member = new TogetherMember(from, long.MaxValue);
        if (payload is HelloPayload hello)
        {
            Hello(member, hello);
            return;
        }
        if (member.Refused)
        {
            Drop(DropReason.Refused);
            return;
        }
        var hash = ActorSums.Counts(payload) ? ActorSums.Hash(plaintext) : 0;
        if (member.Hello == null)
        {
            HoldEarly(member, payload, seq, hash, sealedPayload.Length);
            return;
        }
        Take(from, payload, seq, hash);
    }

    /// <summary>A payload from a member before their hello, held for it; past the limits the oldest held goes, counted and said.</summary>
    private void HoldEarly(TogetherMember member, TogetherPayload payload, long seq, ulong hash, int bytes)
    {
        var (frames, held) = early.TryGetValue(member.Id, out var kept) ? kept : (new Queue<(TogetherPayload Payload, long Seq, ulong Hash, int Bytes)>(), 0);
        frames.Enqueue((payload, seq, hash, bytes));
        held += bytes;
        while (frames.Count > EarlyFrames || held > EarlyBytes)
        {
            held -= frames.Dequeue().Bytes;
            Drop(DropReason.NoHello);
            Problem = $"{Name(member.Id)} sent more before their hello than is held: the oldest of it was dropped.";
        }
        early[member.Id] = (frames, held);
    }

    /// <summary>
    /// A payload from a member whose hello came: applied, routed or dropped by its kind; its holder heard on the object it names. One of an
    /// actor's that is taken is counted by its <paramref name="hash"/> (<see cref="ActorSums"/>).
    /// </summary>
    private void Take(int from, TogetherPayload payload, long seq, ulong hash)
    {
        if (locks.Count > 0 && payload switch
            {
                PosePayload pose => pose.Actor.ToString("D"),
                ModelPayload model => model.Actor.ToString("D"),
                AnimPayload anim => anim.Actor.ToString("D"),
                OffsetsPayload offsets => offsets.Actor.ToString("D"),
                ScenePayload change => change.Id.ToString("D"),
                StatePayload state => state.StateKind,
                _ => null,
            } is { } obj)
            Heard(from, obj);
        switch (payload)
        {
            case PosePayload pose when Owns(from, pose.Actor):
                // Sent only while the actor plays nothing there: a clip told playing before it stopped.
                Count(from, payload, hash);
                anims?.Posed(pose.Actor, seq);
                apply.Enqueue(pose);
                break;
            case ModelPayload model when Owns(from, model.Actor):
                Count(from, payload, hash);
                apply.Enqueue(model);
                break;
            case StatusPayload status when Owns(from, status.Actor):
                Count(from, payload, hash);
                apply.Enqueue(status);
                break;
            case PosePayload or ModelPayload or StatusPayload:
                break;
            // Only on the sender's own character, as their hello names it.
            case LookPayload look:
                if (members.TryGetValue(from, out var wearer) && wearer.Hello is { } worn && SyncIds.CharacterId(worn.Name, worn.World) == look.Actor)
                {
                    if (Owns(from, look.Actor))
                    {
                        Count(from, payload, hash);
                        LookReceived?.Invoke(worn.Name, worn.World, look.Look);
                    }
                }
                else
                    Drop(DropReason.NotOwner);
                break;
            case AnimPayload anim when anims != null:
                if (Owns(from, anim.Actor))
                {
                    Count(from, payload, hash);
                    anims.Enqueue(anim, seq);
                }
                break;
            case OffsetsPayload offsets when anims != null:
                if (Owns(from, offsets.Actor))
                {
                    Count(from, payload, hash);
                    anims.Enqueue(offsets);
                }
                break;
            case CheckPayload check:
                Checked(from, check);
                break;
            case AgainPayload again:
                SendAgain(again);
                break;
            case ClockPayload:
                // Sent only for its ack.
                break;
            case LockPayload held:
                Lock(held, from, seq);
                break;
            case { } when TogetherCodec.ControllerOnly.Contains(payload.Kind) && from != Controller:
                Drop(DropReason.ControllerOnly);
                break;
            case SlappyFollowPayload follow when IsController:
                Slappy?.Follow(from, follow.On);
                break;
            case SlappyPayload movement:
                Slappy?.Receive(movement);
                break;
            case ScenePayload change when scene != null:
                // A delete gives the object's lock back, whoever held it.
                if (change.Delete)
                    Unlock(change.Id.ToString("D"));
                scene.Receive(change, from, seq, members.Keys, members.TryGetValue(from, out var sender) && sender is { Hello: { } named, Conflict: false } ? SyncIds.CharacterId(named.Name, named.World) : null);
                break;
            case StatePayload state when scene != null:
                scene.Receive(state, seq);
                break;
            case SnapPayload snap when scene != null:
                scene.Receive(snap, seq, members.Keys);
                break;
            case SnapRequestPayload when scene != null:
                // Asked of the controller alone; one asked again within a second isn't sent twice.
                if (IsController)
                    foreach (var chunk in scene.Answer(from, HeardTo))
                        Send(chunk.Payload, chunk.To);
                break;
            default:
                // Not played here, counted all the same: nothing is missing.
                if (payload is AnimPayload or OffsetsPayload)
                    Count(from, payload, hash);
                Ignored++;
                break;
        }
    }

    /// <summary>
    /// A member's hello: a version that differs is refused (and you leave when they were here first); one naming a character an older member
    /// names supersedes that member (one naming yours is ignored here and said when it is newer), one older than such a member is
    /// superseded itself; a first good one gets them your actors' poses and your locks.
    /// </summary>
    private void Hello(TogetherMember member, HelloPayload hello)
    {
        if (member.Hello != null || member.Refused)
            return;
        // Before anything could name them (a refusal, a supersede): the UI masks what does.
        named[(hello.Name, hello.World)] = member.Id;
        if (hello.Plugin != me!.Plugin || hello.Protocol != TogetherCodec.Protocol)
        {
            member.Refused = true;
            if (early.Remove(member.Id, out var refused))
                for (var i = 0; i < refused.Frames.Count; i++)
                    Drop(DropReason.Refused);
            var problem = hello.Protocol != TogetherCodec.Protocol
                ? $"{hello.Name} uses GPose Together protocol {hello.Protocol}, you use {TogetherCodec.Protocol}: everyone in a lobby needs the same Instant Pose version."
                : $"{hello.Name} uses Instant Pose {hello.Plugin}, you use {me.Plugin}: everyone in a lobby needs the same version.";
            if (members.TryGetValue(You, out var self) && member.Order < self.Order)
                Close(problem);
            else
                Problem = problem;
            return;
        }
        if (member.Id != You && Superseding(member, hello))
            return;
        member.Hello = hello;
        // What another member sent on this character's id before the hello came isn't theirs to land.
        var moved = ids.AddMember(member.Id, hello.Name, hello.World);
        apply.Drop(moved);
        anims?.Drop(moved);
        ForgetNoted(moved);
        Conflicts();
        feed.SendAll();
        // The newcomer hears what they should have by now.
        Changed();
        foreach (var (obj, holder) in locks)
            if (holder == You)
                Send(new LockPayload(obj, true), member.Id);
        if (member.Id != You && ids.Self is { } wearer && looks?.Current is { } look)
            Send(new LookPayload(wearer, look), member.Id);
        // The newcomer gets the scene from the controller, in chunks through the rate limit.
        if (IsController && member.Id != You && scene != null)
            foreach (var chunk in scene.Answer(member.Id, HeardTo))
                Send(chunk.Payload, chunk.To);
        // What they sent before the hello, in order.
        if (early.Remove(member.Id, out var held))
            foreach (var (payload, seq, hash, _) in held.Frames)
                Take(member.Id, payload, seq, hash);
    }

    /// <summary>
    /// The hello names a character another member names too (a connection left behind by a drop): the older of the two is superseded. Naming
    /// yours, it is never taken here: an older one is your own connection from before a drop; a newer one is said (the others take it as you
    /// now) and ignored, but this session goes on (a hello could kick anyone otherwise, and a character can't be logged in twice). Whether the
    /// hello's own member went (superseded here).
    /// </summary>
    private bool Superseding(TogetherMember member, HelloPayload hello)
    {
        var character = SyncIds.CharacterId(hello.Name, hello.World);
        if (character == ids.Self && members.TryGetValue(You, out var self))
        {
            if (Newer(member, self))
                Problem = $"Another connection in this lobby claims your character, {Who(hello.Name, hello.World)}: the others take that one as you now, so your " +
                          "changes don't reach them. If that isn't you, leave and join again.";
            Supersede(member.Id);
            return true;
        }
        foreach (var other in members.Values.Where(other => other.Id != You && other.Id != member.Id && other.Hello is { } named &&
                                                            SyncIds.CharacterId(named.Name, named.World) == character).ToArray())
        {
            if (!Newer(member, other))
            {
                Supersede(member.Id);
                return true;
            }
            Supersede(other.Id);
        }
        return false;
    }

    /// <summary>Whether <paramref name="from"/> may change the actor; the drop counted when not.</summary>
    private bool Owns(int from, Guid actor)
    {
        if (ids.IsLocal(actor))
        {
            Drop(DropReason.Owned);
            return false;
        }
        if (ids.Conflicted(actor))
        {
            Drop(DropReason.Conflict);
            return false;
        }
        if (ids.Claim(actor, from))
            return true;
        Drop(DropReason.NotOwner);
        return false;
    }

    /// <summary>
    /// A lock taken (its holder heard, its age and seq kept while the same holder holds it) or given back by its holder. A lock-on from another
    /// member while someone holds it takes it only when it went through the relay first (its <paramref name="seq"/> below the hold's), so two
    /// grabs crossing end with the same holder on every client: your own hold not yet acked came later than any lock-on heard before its ack.
    /// </summary>
    private void Lock(LockPayload held, int member, long seq)
    {
        if (held.On)
        {
            var now = clock();
            var same = locks.TryGetValue(held.Object, out var was) && was == member;
            if (!same && locks.ContainsKey(held.Object) && member != You && lockSeqs.GetValueOrDefault(held.Object) is > 0 and var holding && holding < seq)
                return;
            var since = same && lockTimes.TryGetValue(held.Object, out var times) ? times.Since : now;
            if (!same)
                lockSeqs[held.Object] = seq;
            locks[held.Object] = member;
            lockTimes[held.Object] = (since, now);
        }
        else if (locks.TryGetValue(held.Object, out var holder) && holder == member)
            Unlock(held.Object);
    }

    private void Unlock(string obj)
    {
        locks.Remove(obj);
        lockTimes.Remove(obj);
        lockSeqs.Remove(obj);
    }

    /// <summary>A frame on the object from the member holding its lock: the lock is still theirs.</summary>
    private void Heard(int from, string obj)
    {
        if (locks.TryGetValue(obj, out var holder) && holder == from && lockTimes.TryGetValue(obj, out var times))
            lockTimes[obj] = (times.Since, clock());
    }

    /// <summary>Another member's locks with no word from them on it for <see cref="LockExpiry"/> go (a holder gone without giving them back); yours never do.</summary>
    private void ExpireLocks(long now)
    {
        foreach (var (obj, holder) in locks.ToArray())
            if (holder != You && lockTimes.TryGetValue(obj, out var times) && now - times.Heard >= LockExpiry)
                Unlock(obj);
    }

    /// <summary>Each lock you hold is sent again <see cref="LockBeat"/> after it last went, so the others keep it (a gesture's short lock never is).</summary>
    private void Beat(long now)
    {
        foreach (var (obj, holder) in locks.ToArray())
            if (holder == You && lockTimes.TryGetValue(obj, out var times) && now - times.Heard >= LockBeat)
                Send(new LockPayload(obj, true));
    }

    private HelloPayload Hello() => new(me!.Plugin, me.Name, me.World);

    private string Name(int id) => members.TryGetValue(id, out var member) && member.Hello is { } hello ? hello.Name : $"Member {id}";

    private void Drop(DropReason reason) => drops[reason] = drops.GetValueOrDefault(reason) + 1;

    public void Dispose()
    {
        Close(null);
        feed.Dispose();
    }
}
