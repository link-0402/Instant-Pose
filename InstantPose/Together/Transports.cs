using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace InstantPose.Together;

/// <summary>
/// A connection to one lobby on the relay (gpose-together-map section 3.9). Sends go out from any thread without blocking; what arrives waits in
/// a queue until <see cref="Pump"/>, called on the framework thread, raises <see cref="Received"/> and <see cref="Closed"/> there, so no handler
/// ever runs on the network's thread.
/// </summary>
internal interface ITransport : IDisposable
{
    /// <summary>A frame from the relay, raised only by <see cref="Pump"/>.</summary>
    event Action<RelayFrame>? Received;

    /// <summary>The connection ended (refused, lost or closed by the relay), with why; raised once, only by <see cref="Pump"/>.</summary>
    event Action<string>? Closed;

    /// <summary>Whether the connection is up (the welcome may not have come yet).</summary>
    bool IsOpen { get; }

    /// <summary>Opens the connection; what the relay answers arrives through <see cref="Pump"/>.</summary>
    void Connect();

    /// <summary>
    /// A sealed payload to every other member, or with <paramref name="to"/> to that one; <paramref name="reference"/> (from 1, 0 for none) comes back
    /// on the relay's ack or error for it.
    /// </summary>
    void SendData(string payload, int? to = null, long reference = 0);

    void SendControl(ControlOp op, int? to = null, bool? accept = null);

    /// <summary>Raises the events for everything that arrived since the last call.</summary>
    void Pump();

    /// <summary>Leaves the lobby; nothing more is sent.</summary>
    void Close();
}

/// <summary>
/// What every relay connection shares (a lobby's and the directory's): the relay's text frames queued as they arrive (from any thread) and read
/// with <see cref="Read"/> on <see cref="Pump"/>; the relay's <c>pong</c> and frames no client knows are skipped. No game access: the offline
/// tests compile this file.
/// </summary>
internal abstract class QueuedLink<TFrame> : IDisposable
    where TFrame : class
{
    /// <summary>Why a connection closed by its own <see cref="Close"/> ended.</summary>
    public const string LeftReason = "You left the lobby.";

    private readonly ConcurrentQueue<(string? Text, string? Reason)> incoming = new();
    private volatile bool open;
    private bool closedRaised;

    public event Action<TFrame>? Received;

    public event Action<string>? Closed;

    public bool IsOpen => open;

    /// <summary>Frames that arrived and couldn't be read, since the connection opened.</summary>
    public int Unreadable { get; private set; }

    public abstract void Connect();

    public void Pump()
    {
        while (incoming.TryDequeue(out var item))
        {
            if (closedRaised)
                continue;
            if (item.Reason is { } reason)
            {
                closedRaised = true;
                Closed?.Invoke(reason);
                continue;
            }
            if (item.Text == RelayFrames.Pong)
                continue;
            if (Read(item.Text!) is { } frame)
                Received?.Invoke(frame);
            else
                Unreadable++;
        }
    }

    public abstract void Close();

    public virtual void Dispose() => Close();

    /// <summary>A text frame from the relay as this connection reads it, or null for one it can't.</summary>
    protected abstract TFrame? Read(string text);

    /// <summary>Sends one text frame, or drops it when the connection isn't up.</summary>
    protected abstract void Send(string text);

    protected void Opened() => open = true;

    /// <summary>A text frame from the relay; any thread.</summary>
    protected void Deliver(string text) => incoming.Enqueue((text, null));

    /// <summary>The connection ended; any thread. Only the first reason is raised.</summary>
    protected void Lost(string reason)
    {
        open = false;
        incoming.Enqueue((null, reason));
    }

    /// <summary>The connection is gone with nothing raised: a client that went away without a word.</summary>
    protected void Gone() => open = false;
}

/// <summary>A lobby's connection, queued as <see cref="QueuedLink{TFrame}"/> and read with <see cref="RelayFrames.Read"/>. No game access.</summary>
internal abstract class QueuedTransport : QueuedLink<RelayFrame>, ITransport
{
    public void SendData(string payload, int? to = null, long reference = 0) => Send(RelayFrames.Data(payload, to, reference));

    public void SendControl(ControlOp op, int? to = null, bool? accept = null) => Send(RelayFrames.Control(op, to, accept));

    protected override RelayFrame? Read(string text) => RelayFrames.Read(text);
}

/// <summary>A connection that can't be made (the relay's address isn't one): it closes as it connects, with why.</summary>
internal sealed class ClosedTransport(string reason) : QueuedTransport
{
    public override void Connect() => Lost(reason);

    public override void Close()
    {
    }

    protected override void Send(string text)
    {
    }
}

/// <summary>
/// The relay in process (gpose-together-map section 3.9), for the offline tests: lobbies by id, member ids from a counter per lobby (a member's join
/// order is its id), the welcome (every member, the new one included, by order) and joined, left, controller, control-request and control-declined
/// frames, data stamped with its sender and sent to every other member or to one other, its sender answered with an <c>ack</c> carrying the same
/// seq and the frame's <c>ref</c> (a data frame refused gets its error instead, with the ref; a ref that isn't a positive whole number is
/// bad-frame, without one; errors to control frames carry none), one <c>seq</c> per event that only grows (a welcome and its
/// joined share it, as every copy of a broadcast does; errors carry one too), the controller rules (the first member, told by its welcome alone; a
/// request from the controller ignored and a repeated one sent again; answers and gives only from the controller, an answer only to a request still
/// open, a give to yourself doing nothing, every open request cleared when the role moves; the earliest member left when the controller leaves),
/// the error order (bad-frame for the shape, then not-controller, then no-such-member), the frame size limit, the ninth member closed with 4001 and
/// the lobby forgotten when its last member leaves, as relay/src/lobby.ts has them (a <c>to</c> that isn't a member id from 1 is bad-frame, a
/// request reads nothing but its op and records nothing while the controller is gone). Every frame goes through <see cref="RelayFrames"/> as
/// JSON text both ways, as on the wire. The rate limit is kept only when asked for (<paramref name="rateLimit"/>; with a clock standing still it
/// would never refill), and liveness (4004) not at all; a dropped connection is made by hand (<see cref="Drop"/>: half-open, or closed by the
/// relay with a code). Delivery is synchronous into the transports' queues; nothing is raised until each client pumps. No game access: the
/// offline tests compile this file.
/// </summary>
internal sealed partial class LoopbackRelay(Func<long>? clockMilliseconds = null, bool rateLimit = false)
{
    public const int MaxMembers = 8;

    /// <summary>The relay's close codes: a ninth member, a member over the rate limit, a member silent for 75 s (no frame, no ping).</summary>
    public const int LobbyFull = 4001, RateLimited = 4003, TimedOut = 4004;

    /// <summary>The relay's rate limit per member: frames a second, the burst, and the rate-limited errors in 10 s past which it closes.</summary>
    public const int RatePerSecond = 60, RateBurst = 120, RateStrikes = 10;

    /// <summary>Frames dropped as <c>rate-limited</c>, every lobby.</summary>
    public int RateLimitedFrames { get; private set; }

    private readonly Func<long> clock = clockMilliseconds ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    private readonly Lock gate = new();
    private readonly Dictionary<string, Lobby> lobbies = [];

    private sealed class Lobby
    {
        public readonly List<(int Id, long Order, LoopbackTransport Transport)> Members = [];
        public readonly HashSet<int> Requests = [];
        public readonly Dictionary<int, (double Tokens, long At, List<long> Strikes)> Buckets = [];
        public int NextId = 1;
        public int Controller;
        public long LastSeq;
    }

    /// <summary>The lobbies with at least one member.</summary>
    public int LobbyCount
    {
        get { lock (gate) return lobbies.Count; }
    }

    /// <summary>A transport to the lobby, not yet connected.</summary>
    public ITransport Connect(string lobbyId) => new LoopbackTransport(this, lobbyId);

    /// <summary>What a client hears when the relay closes its connection with <paramref name="code"/>, as the WebSocket transport says it.</summary>
    public static string CloseReason(int code) => $"The relay closed the connection: {code} " + code switch
    {
        LobbyFull => "lobby-full",
        RateLimited => "rate-limited",
        TimedOut => "timed-out",
        _ => "closed",
    };

    /// <summary>
    /// The connection drops (dev and tests). With <paramref name="linger"/> it is half-open: the relay keeps the member, as it keeps a socket
    /// dropped without a close until its liveness check, and what it sends goes nowhere; else the relay closes it and the others hear it left.
    /// The client hears <paramref name="reason"/> as its close, or nothing when null (a client gone without a word). Closing the transport after
    /// tells the relay nothing more.
    /// </summary>
    public void Drop(ITransport transport, string? reason, bool linger)
    {
        if (transport is not LoopbackTransport loopback)
            return;
        if (!linger)
            Leave(loopback);
        loopback.Sever(reason);
    }

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex LobbyIdPattern();

    private string? Join(LoopbackTransport transport)
    {
        lock (gate)
        {
            if (!LobbyIdPattern().IsMatch(transport.LobbyId))
                return "The relay couldn't be reached: 400 The lobby id isn't 32 lowercase hex characters.";
            if (!lobbies.TryGetValue(transport.LobbyId, out var lobby))
                lobbies[transport.LobbyId] = lobby = new Lobby();
            // The relay accepts the ninth and closes it at once, without a welcome.
            if (lobby.Members.Count >= MaxMembers)
                return $"The relay closed the connection: {LobbyFull} lobby-full";
            var id = lobby.NextId++;
            long order = id;
            lobby.Members.Add((id, order, transport));
            transport.Member = id;
            if (lobby.Members.Count == 1)
                lobby.Controller = id;
            var seq = Seq(lobby);
            transport.Deliver(RelayFrames.Write(new RelayFrame(RelayFrameKind.Welcome, seq, id,
                Members: [.. lobby.Members.OrderBy(member => member.Order).Select(member => new RelayMember(member.Id, member.Order))], Controller: lobby.Controller)));
            Others(lobby, id, new RelayFrame(RelayFrameKind.Joined, seq, id, order));
            return null;
        }
    }

    private void Receive(LoopbackTransport transport, string text)
    {
        lock (gate)
        {
            if (!lobbies.TryGetValue(transport.LobbyId, out var lobby) || lobby.Members.All(member => member.Id != transport.Member))
                return;
            var from = transport.Member;
            if (text == RelayFrames.Ping)
            {
                transport.Deliver(RelayFrames.Pong);
                return;
            }
            if (rateLimit && !Token(lobby, transport, text))
                return;
            if (Encoding.UTF8.GetByteCount(text) > RelayFrames.MaxFrameBytes)
            {
                Error(lobby, transport, "too-large", "The frame is over 65,536 bytes.", RelayFrames.PrefixRef(text));
                return;
            }
            if (RelayFrames.ReadClient(text) is not { } frame)
            {
                Error(lobby, transport, "bad-frame", "The frame can't be read.", RelayFrames.DataRef(text));
                return;
            }
            if (frame.Data)
            {
                var data = new RelayFrame(RelayFrameKind.Data, 0, from, Payload: frame.Payload);
                long seq;
                if (frame.To is not { } one)
                    Others(lobby, from, data with { Seq = seq = Seq(lobby) });
                else if (one == from || Find(lobby, one) is not { } target)
                {
                    Error(lobby, transport, "no-such-member", $"No other member {one} is in the lobby.", frame.Ref);
                    return;
                }
                else
                    target.Deliver(RelayFrames.Write(data with { Seq = seq = Seq(lobby) }));
                // The sender hears the seq its frame went out with, under the frame's ref.
                transport.Deliver(RelayFrames.Write(new RelayFrame(RelayFrameKind.Ack, seq, Ref: frame.Ref)));
                return;
            }
            if (frame.Op == ControlOp.Request)
            {
                // The controller asking for its own role is ignored; a repeated request is sent again.
                if (from == lobby.Controller || Find(lobby, lobby.Controller) is not { } holder)
                    return;
                lobby.Requests.Add(from);
                holder.Deliver(RelayFrames.Write(new RelayFrame(RelayFrameKind.ControlRequest, Seq(lobby), from)));
                return;
            }
            if (from != lobby.Controller)
            {
                Error(lobby, transport, "not-controller", "Only the controller answers a request or gives the role.");
                return;
            }
            var to = frame.To!.Value;
            if (Find(lobby, to) is not { } member)
            {
                Error(lobby, transport, "no-such-member", $"No member {to} is in the lobby.");
                return;
            }
            if (frame.Op == ControlOp.Give)
            {
                if (to != from)
                    Move(lobby, to);
                return;
            }
            if (!lobby.Requests.Remove(to))
            {
                Error(lobby, transport, "bad-frame", $"Member {to} has no request open.");
                return;
            }
            if (frame.Accept == true)
                Move(lobby, to);
            else
                member.Deliver(RelayFrames.Write(new RelayFrame(RelayFrameKind.ControlDeclined, Seq(lobby), from)));
        }
    }

    /// <summary>
    /// The relay's token bucket for the frame (<see cref="RatePerSecond"/>, <see cref="RateBurst"/>): false when it is dropped with
    /// <c>rate-limited</c>, the sender closed with 4003 after more than <see cref="RateStrikes"/> of those in 10 s.
    /// </summary>
    private bool Token(Lobby lobby, LoopbackTransport transport, string text)
    {
        var now = clock();
        if (!lobby.Buckets.TryGetValue(transport.Member, out var bucket))
            bucket = (RateBurst, now, []);
        bucket.Tokens = Math.Min(RateBurst, bucket.Tokens + (now - bucket.At) * RatePerSecond / 1000.0);
        bucket.At = now;
        if (bucket.Tokens >= 1)
        {
            bucket.Tokens--;
            lobby.Buckets[transport.Member] = bucket;
            return true;
        }
        bucket.Strikes.RemoveAll(at => now - at >= 10_000);
        bucket.Strikes.Add(now);
        lobby.Buckets[transport.Member] = bucket;
        RateLimitedFrames++;
        Error(lobby, transport, "rate-limited", $"Over {RatePerSecond} frames a second.", RelayFrames.PrefixRef(text));
        if (bucket.Strikes.Count > RateStrikes)
        {
            Leave(transport);
            transport.Kicked($"The relay closed the connection: {RateLimited} rate-limited");
        }
        return false;
    }

    private void Leave(LoopbackTransport transport)
    {
        lock (gate)
        {
            if (!lobbies.TryGetValue(transport.LobbyId, out var lobby))
                return;
            lobby.Buckets.Remove(transport.Member);
            var index = lobby.Members.FindIndex(member => member.Id == transport.Member);
            if (index < 0)
                return;
            var id = lobby.Members[index].Id;
            lobby.Members.RemoveAt(index);
            lobby.Requests.Remove(id);
            if (lobby.Members.Count == 0)
            {
                lobbies.Remove(transport.LobbyId);
                return;
            }
            Others(lobby, id, new RelayFrame(RelayFrameKind.Left, Seq(lobby), id));
            if (lobby.Controller == id)
                Move(lobby, lobby.Members.MinBy(member => member.Order).Id);
        }
    }

    /// <summary>The role to <paramref name="id"/>, told to every member; the requests made to the last controller go.</summary>
    private void Move(Lobby lobby, int id)
    {
        lobby.Controller = id;
        lobby.Requests.Clear();
        var frame = RelayFrames.Write(new RelayFrame(RelayFrameKind.Controller, Seq(lobby), id));
        foreach (var member in lobby.Members)
            member.Transport.Deliver(frame);
    }

    private void Others(Lobby lobby, int except, RelayFrame frame)
    {
        var text = RelayFrames.Write(frame);
        foreach (var member in lobby.Members)
            if (member.Id != except)
                member.Transport.Deliver(text);
    }

    private static LoopbackTransport? Find(Lobby lobby, int id) => lobby.Members.FirstOrDefault(member => member.Id == id).Transport;

    private void Error(Lobby lobby, LoopbackTransport transport, string code, string message, long reference = 0) =>
        transport.Deliver(RelayFrames.Write(new RelayFrame(RelayFrameKind.Error, Seq(lobby), Code: code, Message: message, Ref: reference)));

    // As the relay: unique, only growing, never written to storage.
    private long Seq(Lobby lobby) => lobby.LastSeq = Math.Max(lobby.LastSeq + 1, clock() * 1000);

    private sealed class LoopbackTransport(LoopbackRelay relay, string lobbyId) : QueuedTransport
    {
        private bool joined;
        // Dropped (Drop): nothing it sends reaches the relay, nothing the relay sends reaches it.
        private bool severed;

        public string LobbyId { get; } = lobbyId;

        public int Member { get; set; }

        public override void Connect()
        {
            if (joined)
                return;
            if (relay.Join(this) is { } refused)
            {
                Lost(refused);
                return;
            }
            joined = true;
            Opened();
        }

        protected override void Send(string text)
        {
            if (joined)
                relay.Receive(this, text);
        }

        public override void Close()
        {
            if (!joined)
                return;
            joined = false;
            relay.Leave(this);
            Lost(LeftReason);
        }

        /// <summary>The relay closed the connection (the member already gone from its lobby).</summary>
        public void Kicked(string reason)
        {
            joined = false;
            Lost(reason);
        }

        /// <summary>Dropped (<see cref="LoopbackRelay.Drop"/>): cut off both ways, the close heard as <paramref name="reason"/>, or nothing.</summary>
        public void Sever(string? reason)
        {
            joined = false;
            severed = true;
            if (reason != null)
                Lost(reason);
            else
                Gone();
        }

        public new void Deliver(string text)
        {
            if (!severed)
                base.Deliver(text);
        }
    }
}

/// <summary>
/// The relay over a WebSocket (gpose-together-map sections 3.8 and 3.9): <c>ClientWebSocket</c> on a background task, JSON text frames, a bare
/// <c>ping</c> text every <see cref="KeepAlive"/> (required: the relay closes a member it hears nothing from for 75 s with 4004; it answers the
/// ping without waking a hibernated lobby, so the socket's own keep-alive is off). A frame from the relay larger than a client's limit plus its
/// envelope drops the connection.
/// Sends are queued and written one at a time (<see cref="WebSocketLoop"/>); what arrives is queued for <see cref="QueuedLink{TFrame}.Pump"/>. It
/// never touches game state. No game access: the offline tests compile this file.
/// </summary>
internal sealed class WebSocketTransport : QueuedTransport
{
    public static readonly TimeSpan KeepAlive = WebSocketLoop.KeepAlive;

    // A frame the relay forwards is a client's frame (at most 64 KB) with its sender and seq added; anything larger breaks the protocol.
    private const int MaxIncomingBytes = RelayFrames.MaxFrameBytes + 1024;

    private readonly WebSocketLoop loop;

    public WebSocketTransport(Uri uri)
    {
        Uri = uri;
        loop = new WebSocketLoop(uri, MaxIncomingBytes, Opened, Deliver, Lost);
    }

    public Uri Uri { get; }

    /// <summary>
    /// The lobby's address on <paramref name="relay"/> (<c>wss://</c>, <c>https://</c> read as <c>wss://</c>, <c>ws://</c> or <c>http://</c> only for a
    /// relay on this machine: localhost, 127.0.0.0/8 or ::1): its path with <c>/v1/lobby/&lt;lobbyId&gt;</c> added. Null when the relay isn't such an address.
    /// </summary>
    public static Uri? LobbyUri(string relay, string lobbyId) => RelayUri(relay, "/v1/lobby/" + lobbyId);

    /// <summary>The party and friends directory's address on <paramref name="relay"/> (section 3.15), read as <see cref="LobbyUri"/>: <c>/v1/presence</c>.</summary>
    public static Uri? PresenceUri(string relay) => RelayUri(relay, "/v1/presence");

    private static Uri? RelayUri(string relay, string path)
    {
        if (!Uri.TryCreate(relay.Trim(), UriKind.Absolute, out var parsed))
            return null;
        var scheme = parsed.Scheme switch
        {
            "wss" or "https" => "wss",
            // Unencrypted only to a relay on this machine (a dev relay): anywhere else the lobby's traffic would cross the network bare.
            "ws" or "http" when parsed.IsLoopback => "ws",
            _ => null,
        };
        if (scheme == null || parsed.Host.Length == 0)
            return null;
        return new UriBuilder(parsed)
        {
            Scheme = scheme,
            Port = parsed.IsDefaultPort ? -1 : parsed.Port,
            Path = parsed.AbsolutePath.TrimEnd('/') + path,
            Query = "",
            Fragment = "",
        }.Uri;
    }

    public override void Connect() => loop.Connect();

    protected override void Send(string text) => loop.Send(text);

    /// <summary>Leaves: what was queued goes out, then the socket closes normally (or is dropped after a short wait).</summary>
    public override void Close() => loop.Close();

    public override void Dispose()
    {
        Close();
        // The task ends on its own within the close wait; the source stays for it until then.
    }
}

/// <summary>
/// The WebSocket every relay connection runs (a lobby's, <see cref="WebSocketTransport"/>, and the directory's): <c>ClientWebSocket</c> on a
/// background task, sends queued and written one at a time, a bare <c>ping</c> every <see cref="KeepAlive"/>, each text message read to its
/// end and handed to <paramref name="deliver"/> (one over <paramref name="maxIncomingBytes"/> drops the connection), and the close said once to
/// <paramref name="lost"/>. Every callback runs on the network's thread. No game access: the offline tests compile this file.
/// </summary>
internal sealed class WebSocketLoop(Uri uri, int maxIncomingBytes, Action opened, Action<string> deliver, Action<string> lost)
{
    public static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(30);

    /// <summary>How long a leave waits for the close handshake before the socket is dropped.</summary>
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(2);

    private readonly Channel<string> outgoing = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource stop = new();
    private Task? run;

    public void Connect() => run ??= Task.Run(Run);

    public void Send(string text) => outgoing.Writer.TryWrite(text);

    /// <summary>Leaves: what was queued goes out, then the socket closes normally (or is dropped after <see cref="CloseWait"/>).</summary>
    public void Close()
    {
        if (!outgoing.Writer.TryComplete())
            return;
        if (run == null)
            stop.Cancel();
        else
            stop.CancelAfter(CloseWait);
    }

    private async Task Run()
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.Zero;
        try
        {
            await socket.ConnectAsync(uri, stop.Token).ConfigureAwait(false);
            opened();
            using var pings = new CancellationTokenSource();
            var sending = SendAll(socket);
            var pinging = Ping(pings.Token);
            var receiving = ReceiveAll(socket);
            // Either ends the connection: the relay closing it, or a leave once the last frame went out.
            await Task.WhenAny(sending, receiving).ConfigureAwait(false);
            await pings.CancelAsync().ConfigureAwait(false);
            if (receiving.IsCompleted)
            {
                lost(await receiving.ConfigureAwait(false));
                return;
            }
            await sending.ConfigureAwait(false);
            if (socket.State == WebSocketState.Open)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "leave", stop.Token).ConfigureAwait(false);
            lost(QueuedTransport.LeftReason);
            await pinging.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            lost(QueuedTransport.LeftReason);
        }
        catch (Exception error) when (error is WebSocketException or IOException or InvalidOperationException or ArgumentException or UriFormatException)
        {
            lost($"The relay couldn't be reached: {error.Message}");
        }
        finally
        {
            // Whatever ended it, the loops still waiting end too.
            await stop.CancelAsync().ConfigureAwait(false);
        }
    }

    private async Task SendAll(ClientWebSocket socket)
    {
        await foreach (var text in outgoing.Reader.ReadAllAsync(stop.Token).ConfigureAwait(false))
            await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, stop.Token).ConfigureAwait(false);
    }

    private async Task Ping(CancellationToken token)
    {
        using var timer = new PeriodicTimer(KeepAlive);
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                outgoing.Writer.TryWrite(RelayFrames.Ping);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Queues every text frame until the relay closes the socket; why it closed.</summary>
    private async Task<string> ReceiveAll(ClientWebSocket socket)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, stop.Token).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                return socket.CloseStatus is { } status
                    ? $"The relay closed the connection: {(int)status} {socket.CloseStatusDescription}".TrimEnd()
                    : "The relay closed the connection.";
            if (message.Length + result.Count > maxIncomingBytes)
                return $"The relay sent a frame over {maxIncomingBytes} bytes: the connection was dropped.";
            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
                continue;
            if (result.MessageType == WebSocketMessageType.Text)
                deliver(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
            message.SetLength(0);
        }
    }
}
