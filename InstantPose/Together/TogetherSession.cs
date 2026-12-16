using System.Text;

namespace InstantPose.Together;

/// <summary>Where a GPose Together session stands.</summary>
internal enum TogetherState
{
    /// <summary>In no lobby.</summary>
    Idle,

    /// <summary>Connecting: the relay's welcome hasn't come yet.</summary>
    Connecting,

    Joined,

    /// <summary>The lobby was left for a reason other than your own leave (<see cref="TogetherSession.Problem"/> says which).</summary>
    Closed,
}

/// <summary>Who you are in a lobby: Instant Pose's version and your character's name and home world id.</summary>
internal sealed record TogetherIdentity(string Plugin, string Name, uint World);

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
}

/// <summary>
/// One player's GPose Together session (gpose-together-map sections 3.2, 3.8 and 3.9): create or join a lobby by its code, leave it; the members
/// and their hellos (Instant Pose's version, the character, the protocol), a different version refused here with a clear message (the newcomer
/// leaves); the scene controller role as the relay's <c>controller</c> frames say, asked for, answered and given; the soft locks each member's
/// gestures hold, yours included; and the pose and model transform changes of the actors each member owns, sent from the
/// <see cref="ChangeFeed"/> and applied through <see cref="RemoteApply"/>. A change of an actor you own, or of one another member owns, is
/// dropped; a kind only the controller sends is dropped from anyone else; a kind this version doesn't apply is ignored. What a member sends before
/// their hello comes is held (at most <see cref="EarlyFrames"/> payloads and <see cref="EarlyBytes"/>, the oldest dropped past that) and taken in
/// order once it does; it goes if they leave or are refused. Every payload is sealed
/// with the lobby's key. Frames go out under the relay's rate limit (<see cref="SendRate"/> a second, bursts of <see cref="SendBurst"/>, a little
/// under the relay's 60 and 120): one that can't go yet is held and sent on a later tick, in order, never dropped, and the feed isn't asked for
/// more while any is held (what it holds is absolute, so it only merges). Everything happens on the framework thread in <see cref="Tick"/>: the
/// transport's frames, the feed's payloads and the applies. Owns the feed. With a <see cref="SceneSync"/> (G1b, section 3.10) it also carries the
/// scene: the lights, props and cameras anyone changes, the controller's environment, studio set, stage and void mode, and a snapshot from the
/// controller to each newcomer; without one those kinds are ignored. No game access: the offline tests compile this file.
/// </summary>
internal sealed class TogetherSession(Func<string, ITransport> connect, SyncIds ids, ChangeFeed feed, RemoteApply apply, Func<long>? clockMilliseconds = null,
    SceneSync? scene = null)
    : IDisposable
{
    /// <summary>The frames a second sent at most, and the most sent at once after a quiet spell.</summary>
    public const double SendRate = 50, SendBurst = 100;

    /// <summary>What is held per member before their hello: payloads, and their sealed size in all.</summary>
    public const int EarlyFrames = 256, EarlyBytes = 1 << 20;

    private readonly Func<long> clock = clockMilliseconds ?? (() => Environment.TickCount64);
    private readonly Queue<Action<ITransport>> outbox = [];
    private double tokens = SendBurst;
    private long tokensAt;
    private readonly Dictionary<int, TogetherMember> members = [];
    private readonly List<int> requests = [];
    private readonly Dictionary<string, int> locks = new(StringComparer.Ordinal);
    private readonly Dictionary<DropReason, int> drops = [];
    // Each member's payloads that came before their hello, in order, with their seq and sealed size, and that size in all.
    private readonly Dictionary<int, (Queue<(TogetherPayload Payload, long Seq, int Bytes)> Frames, int Bytes)> early = [];
    // Each data frame sent and not yet answered, by its ref (from 1, increasing per connection), with what hears the relay's answer: the relay's
    // ack and any error it sends for a data frame carry the frame's ref; errors to control frames carry none and answer nothing here.
    private readonly Dictionary<long, Action<long>?> unacked = [];
    private long lastRef;
    private ITransport? transport;
    private PayloadCrypto? crypto;
    private TogetherIdentity? me;

    public TogetherState State { get; private set; }

    /// <summary>Why the session can't go on, or why the last action failed; null when all is well.</summary>
    public string? Problem { get; private set; }

    /// <summary>Something to tell the player that isn't a problem (a request declined), or null.</summary>
    public string? Note { get; private set; }

    /// <summary>The lobby's code as shown, while in one.</summary>
    public string? Code { get; private set; }

    /// <summary>The id the relay knows the lobby by, while in one.</summary>
    public string? LobbyId { get; private set; }

    /// <summary>Your member id, 0 before the welcome.</summary>
    public int You { get; private set; }

    /// <summary>The scene controller's member id, 0 before the welcome.</summary>
    public int Controller { get; private set; }

    public bool IsController => State == TogetherState.Joined && You == Controller;

    /// <summary>The members, you included, by join order.</summary>
    public IReadOnlyList<TogetherMember> Members => [.. members.Values.OrderBy(member => member.Order)];

    public TogetherMember? Member(int id) => members.GetValueOrDefault(id);

    /// <summary>The members asking you for the controller role, oldest first; only while you hold it.</summary>
    public IReadOnlyList<int> ControlRequests => requests;

    /// <summary>The soft locks held now: the object (an actor's sync id, or <c>env</c>) to the member whose gesture holds it.</summary>
    public IReadOnlyDictionary<string, int> Locks => locks;

    /// <summary>Who holds the lock on <paramref name="obj"/>, or null.</summary>
    public int? LockOwner(string obj) => locks.TryGetValue(obj, out var member) ? member : null;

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

    /// <summary>Creates a lobby with a new code and joins it; the code as shown.</summary>
    public string Create(TogetherIdentity identity)
    {
        var code = LobbyCode.New();
        Open(code, identity);
        return Code!;
    }

    /// <summary>Joins the lobby of <paramref name="code"/> as typed; false, with <see cref="Problem"/> saying why, when it isn't a code.</summary>
    public bool Join(string code, TogetherIdentity identity)
    {
        if (LobbyCode.Parse(code) is not { } bytes)
        {
            Problem = $"That isn't a lobby code: a code is {LobbyCode.Characters} letters and digits, such as XXXXX-XXXXX-XXXXX-XXXXX-XXXXXX.";
            return false;
        }
        Open(bytes, identity);
        return true;
    }

    /// <summary>Leaves the lobby, if in one.</summary>
    public void Leave()
    {
        Close(null);
        // Left for good: your spawns get new ids on the next join (a lost connection keeps them for a join of the same lobby).
        ids.ForgetSpawns();
    }

    /// <summary>
    /// Whether you asked for the controller role and no answer came yet: a decline, or any move of the role (the relay drops every open request
    /// then, without a decline).
    /// </summary>
    public bool Asking { get; private set; }

    /// <summary>Frames held back by the rate limit, to go on later ticks.</summary>
    public int Held => outbox.Count;

    /// <summary>Asks the controller for the role.</summary>
    public void RequestControl()
    {
        if (State != TogetherState.Joined || IsController)
            return;
        Queue(wire => wire.SendControl(ControlOp.Request));
        Asking = true;
    }

    /// <summary>Hands the role over to <paramref name="member"/>, who asked for it, or declines.</summary>
    public void AnswerControl(int member, bool accept)
    {
        if (!IsController || !requests.Remove(member))
            return;
        Queue(wire => wire.SendControl(ControlOp.Answer, member, accept));
    }

    /// <summary>Hands the role over to <paramref name="member"/> unasked.</summary>
    public void GiveControl(int member)
    {
        if (State == TogetherState.Joined)
            Queue(wire => wire.SendControl(ControlOp.Give, member));
    }

    /// <summary>A tracked actor went: what the feed held for it goes (its lock given back), and its sync id with it.</summary>
    public void ActorRemoved(int objectIndex)
    {
        feed.Forget(objectIndex);
        ids.Forget(objectIndex);
    }

    /// <summary>
    /// Once a tick on the framework thread: the relay's frames, then the frames held back, then your changes out (only once nothing is held),
    /// then the others' applied.
    /// </summary>
    public void Tick()
    {
        transport?.Pump();
        if (State != TogetherState.Joined)
            return;
        Flush();
        if (outbox.Count == 0)
        {
            foreach (var payload in feed.Take())
                Send(payload);
            foreach (var due in scene?.Take(Controller) ?? [])
                Send(due.Payload, due.To, due.Sent);
        }
        apply.Tick();
        scene?.Tick(Controller);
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
        var sealedPayload = crypto.Seal(TogetherCodec.Encode(payload));
        var reference = ++lastRef;
        // The whole frame must stay within the relay's limit; the feed splits poses well below it, the scene its snapshots.
        if (Encoding.UTF8.GetByteCount(RelayFrames.Data(sealedPayload, to, reference)) > RelayFrames.MaxFrameBytes)
        {
            Problem = $"A {payload.Kind} change was too large for the relay and wasn't sent.";
            sent?.Invoke(0);
            return;
        }
        if (payload is LockPayload held && to == null)
            Lock(held, You);
        if (payload is ScenePayload { Delete: true } gone && to == null)
            locks.Remove(gone.Id.ToString("D"));
        Queue(wire =>
        {
            unacked[reference] = sent;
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
        drops.Clear();
        Ignored = 0;
        tokens = SendBurst;
        tokensAt = clock();
        State = TogetherState.Connecting;
        transport = connect(keys.LobbyId);
        transport.Received += OnFrame;
        transport.Closed += OnClosed;
        transport.Connect();
    }

    /// <summary>Leaves the lobby: <paramref name="why"/> null for your own leave (back to idle), else the reason it closed.</summary>
    private void Close(string? why)
    {
        if (transport != null)
        {
            transport.Received -= OnFrame;
            transport.Closed -= OnClosed;
            transport.Dispose();
            transport = null;
        }
        crypto?.Dispose();
        crypto = null;
        feed.Active = false;
        apply.Clear();
        // The scene's table stays for a join of the same lobby: what came from it keeps its ids.
        scene?.Leave();
        unacked.Clear();
        early.Clear();
        lastRef = 0;
        ids.Clear();
        members.Clear();
        requests.Clear();
        locks.Clear();
        outbox.Clear();
        Asking = false;
        You = Controller = 0;
        Code = LobbyId = null;
        if (why != null)
            Problem = why;
        if (State != TogetherState.Idle)
            State = why == null ? TogetherState.Idle : TogetherState.Closed;
    }

    // The relay's close codes said in words: 4001 a ninth member, 4003 too many frames, 4004 nothing heard for 75 s.
    private void OnClosed(string reason) =>
        Close(reason.Contains($": {LoopbackRelay.LobbyFull}", StringComparison.Ordinal) ? $"The lobby is full: at most {LoopbackRelay.MaxMembers} players."
            : reason.Contains($": {LoopbackRelay.RateLimited}", StringComparison.Ordinal) ? "The relay closed the connection: too many changes were sent too fast."
            : reason.Contains($": {LoopbackRelay.TimedOut}", StringComparison.Ordinal) ? "The relay closed the connection: it heard nothing from you for over a minute."
            : reason);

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
                Send(Hello(), frame.Id);
                break;
            case RelayFrameKind.Left:
                Left(frame.Id);
                break;
            case RelayFrameKind.Controller:
                // The relay drops every open request when the role moves.
                Controller = frame.Id;
                requests.Clear();
                Asking = false;
                // A controller who left hands its objects on here: the left frame came before this one.
                scene?.Adopt(Controller, members.Keys);
                break;
            case RelayFrameKind.ControlRequest:
                // A repeated request is sent again by the relay: listed once.
                if (IsController && !requests.Contains(frame.Id))
                    requests.Add(frame.Id);
                break;
            case RelayFrameKind.ControlDeclined:
                Asking = false;
                Note = $"{Name(frame.Id)} declined your request for the controller role.";
                break;
            case RelayFrameKind.Data:
                Data(frame.Id, frame.Payload!, frame.Seq);
                break;
            case RelayFrameKind.Ack:
                if (unacked.Remove(frame.Ref, out var acked))
                    acked?.Invoke(frame.Seq);
                break;
            case RelayFrameKind.Error:
                Problem = $"The relay refused a change: {frame.Code} ({frame.Message})";
                // A data frame the relay refused gets this error instead of its ack, under its ref; an error without one answers a control frame.
                // Rate-limited is a refusal for now (-1: sent again), the others for good (0).
                if (frame.Ref > 0 && unacked.Remove(frame.Ref, out var refused))
                    refused?.Invoke(frame.Code == "rate-limited" ? -1 : 0);
                break;
        }
    }

    private void Welcome(RelayFrame frame)
    {
        You = frame.Id;
        Controller = frame.Controller;
        members.Clear();
        foreach (var member in frame.Members ?? [])
            members[member.Id] = new TogetherMember(member.Id, member.Order);
        // The relay lists you too; should it not, you are the newest.
        if (!members.ContainsKey(You))
            members[You] = new TogetherMember(You, members.Count == 0 ? 0 : members.Values.Max(member => member.Order) + 1);
        members[You].Hello = Hello();
        State = TogetherState.Joined;
        feed.Active = true;
        // Members there before you: the controller sends you the scene.
        scene?.Start(You, Controller, members.Count > 1 && Controller != You, LobbyId!);
        scene?.Adopt(Controller, members.Keys);
        Send(Hello());
    }

    private void Left(int id)
    {
        members.Remove(id);
        early.Remove(id);
        requests.Remove(id);
        foreach (var obj in locks.Where(held => held.Value == id).Select(held => held.Key).ToArray())
            locks.Remove(obj);
        apply.Drop(ids.RemoveMember(id));
        scene?.Adopt(Controller, members.Keys);
        Conflicts();
    }

    /// <summary>Who names a character someone else names too, as the ids say now; told once when a conflict comes.</summary>
    private void Conflicts()
    {
        foreach (var member in members.Values)
        {
            var conflict = member.Id == You ? ids.SelfConflicted : ids.InConflict(member.Id);
            if (conflict && !member.Conflict && member.Id != You && member.Hello is { } hello)
                Problem = $"{hello.Name} ({hello.World}) is in the lobby twice, or someone uses that name: that character isn't synced until one of them leaves.";
            member.Conflict = conflict;
        }
    }

    private void Data(int from, string sealedPayload, long seq)
    {
        if (crypto!.Open(sealedPayload) is not { } plaintext || TogetherCodec.Decode(plaintext) is not { } payload)
        {
            Drop(DropReason.Unreadable);
            return;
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
        if (member.Hello == null)
        {
            HoldEarly(member, payload, seq, sealedPayload.Length);
            return;
        }
        Take(from, payload, seq);
    }

    /// <summary>A payload from a member before their hello, held for it; past the limits the oldest held goes, counted and said.</summary>
    private void HoldEarly(TogetherMember member, TogetherPayload payload, long seq, int bytes)
    {
        var (frames, held) = early.TryGetValue(member.Id, out var kept) ? kept : (new Queue<(TogetherPayload Payload, long Seq, int Bytes)>(), 0);
        frames.Enqueue((payload, seq, bytes));
        held += bytes;
        while (frames.Count > EarlyFrames || held > EarlyBytes)
        {
            held -= frames.Dequeue().Bytes;
            Drop(DropReason.NoHello);
            Problem = $"{Name(member.Id)} sent more before their hello than is held: the oldest of it was dropped.";
        }
        early[member.Id] = (frames, held);
    }

    /// <summary>A payload from a member whose hello came: applied, routed or dropped by its kind.</summary>
    private void Take(int from, TogetherPayload payload, long seq)
    {
        switch (payload)
        {
            case PosePayload pose when Owns(from, pose.Actor):
                apply.Enqueue(pose);
                break;
            case ModelPayload model when Owns(from, model.Actor):
                apply.Enqueue(model);
                break;
            case PosePayload or ModelPayload:
                break;
            case LockPayload held:
                Lock(held, from);
                break;
            case { } when TogetherCodec.ControllerOnly.Contains(payload.Kind) && from != Controller:
                Drop(DropReason.ControllerOnly);
                break;
            case ScenePayload change when scene != null:
                // A delete gives the object's lock back, whoever held it.
                if (change.Delete)
                    locks.Remove(change.Id.ToString("D"));
                scene.Receive(change, from, seq, members.Keys, members.TryGetValue(from, out var sender) && sender is { Hello: { } named, Conflict: false } ? SyncIds.CharacterId(named.Name, named.World) : null);
                break;
            case StatePayload state when scene != null:
                scene.Receive(state, seq);
                break;
            case SnapPayload snap when scene != null:
                scene.Receive(snap, members.Keys);
                break;
            case SnapRequestPayload when scene != null:
                // Asked of the controller alone; one asked again within a second isn't sent twice.
                if (IsController)
                    foreach (var chunk in scene.Answer(from))
                        Send(chunk.Payload, chunk.To);
                break;
            default:
                Ignored++;
                break;
        }
    }

    /// <summary>A member's hello: a version that differs is refused (and you leave when they were here first); a first good one gets them your actors' poses and your locks.</summary>
    private void Hello(TogetherMember member, HelloPayload hello)
    {
        if (member.Hello != null || member.Refused)
            return;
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
        member.Hello = hello;
        // What another member sent on this character's id before the hello came isn't theirs to land.
        apply.Drop(ids.AddMember(member.Id, hello.Name, hello.World));
        Conflicts();
        feed.SendAll();
        foreach (var (obj, holder) in locks)
            if (holder == You)
                Send(new LockPayload(obj, true), member.Id);
        // The newcomer gets the scene from the controller, in chunks through the rate limit.
        if (IsController && member.Id != You && scene != null)
            foreach (var chunk in scene.Answer(member.Id))
                Send(chunk.Payload, chunk.To);
        // What they sent before the hello, in order.
        if (early.Remove(member.Id, out var held))
            foreach (var (payload, seq, _) in held.Frames)
                Take(member.Id, payload, seq);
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

    private void Lock(LockPayload held, int member)
    {
        if (held.On)
            locks[held.Object] = member;
        else if (locks.TryGetValue(held.Object, out var holder) && holder == member)
            locks.Remove(held.Object);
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
