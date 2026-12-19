using System.Text;

namespace InstantPose.Together;

/// <summary>
/// The party and friends directory in process (gpose-together-map section 3.15), for the offline tests, in relay/src/directory.ts's order of
/// refusals: the hello first (any other JSON object before it is <c>no-hello</c>, text that isn't one <c>bad-frame</c>), keys and messages in
/// canonical padded base64, its tag never changing on one socket (<c>bad-frame</c>), the allow list without your own tag or duplicates;
/// a new socket's hello with a tag another socket holds closes that one with 4005 <c>superseded</c>; two players are listed to each other only
/// when each allows the other; each client gets its <c>peers</c> (sorted by tag) after each of its hellos, and again only when someone else's
/// hello or leave changed it; a <c>send</c> goes only to a connected mutual player, stamped with its sender (<c>not-mutual</c> otherwise); a
/// frame over 32,768 bytes is <c>too-large</c>. Every frame goes through <see cref="DirectoryFrames"/> as JSON text both ways. Neither the rate
/// limit nor liveness is kept; a dropped connection is made by hand (<see cref="Drop"/>). Delivery is synchronous into the links' queues;
/// nothing is raised until each client pumps. No game access: the offline tests compile this file.
/// </summary>
internal sealed class LoopbackDirectory
{
    /// <summary>The directory's close codes: over the rate limit, silent for 75 s, a newer socket with the same tag.</summary>
    public const int RateLimited = 4003, TimedOut = 4004, Superseded = 4005;

    private readonly Lock gate = new();
    private readonly List<Client> clients = [];

    /// <summary>The hellos taken, every client.</summary>
    public int Hellos { get; private set; }

    /// <summary>The sends refused as <c>not-mutual</c>.</summary>
    public int NotMutual { get; private set; }

    /// <summary>The clients whose hello was taken.</summary>
    public int Listed
    {
        get { lock (gate) return clients.Count(client => client.Tag != null); }
    }

    /// <summary>A link to the directory, not yet connected.</summary>
    public IDirectoryLink Connect() => new Client(this);

    /// <summary>What a client hears when the directory closes its connection with <paramref name="code"/>, as the WebSocket link says it.</summary>
    public static string CloseReason(int code) => $"The relay closed the connection: {code} " + code switch
    {
        RateLimited => "rate-limited",
        TimedOut => "timed-out",
        Superseded => "superseded",
        _ => "closed",
    };

    /// <summary>The connection drops (tests): the directory forgets it as on a close, and the client hears <paramref name="reason"/>, or nothing when null.</summary>
    public void Drop(IDirectoryLink link, string? reason)
    {
        if (link is not Client client)
            return;
        Leave(client);
        client.Sever(reason);
    }

    private void Join(Client client)
    {
        lock (gate)
            clients.Add(client);
    }

    private void Leave(Client client)
    {
        lock (gate)
        {
            if (!clients.Remove(client))
                return;
            Changed(null);
        }
    }

    private void Receive(Client client, string text)
    {
        lock (gate)
        {
            if (!clients.Contains(client))
                return;
            if (text == RelayFrames.Ping)
            {
                client.Hear(RelayFrames.Pong);
                return;
            }
            if (Encoding.UTF8.GetByteCount(text) > DirectoryFrames.MaxFrameBytes)
            {
                Error(client, "too-large", "The frame is over 32,768 bytes.");
                return;
            }
            // As relay/src/directory.ts: a hello is read whole; anything else before one is no-hello, whatever it holds.
            var type = DirectoryFrames.Type(text);
            if (type == null || type == "hello" && DirectoryFrames.ReadClient(text) == null)
            {
                Error(client, "bad-frame", "The frame can't be read.");
                return;
            }
            if (type == "hello")
            {
                Hello(client, DirectoryFrames.ReadClient(text)!);
                return;
            }
            if (client.Tag == null)
            {
                Error(client, "no-hello", "The first frame must be a hello.");
                return;
            }
            if (type != "send" || DirectoryFrames.ReadClient(text) is not { } frame)
            {
                Error(client, "bad-frame", "The frame can't be read.");
                return;
            }
            if (clients.FirstOrDefault(other => other.Tag == frame.To) is not { } target || !Mutual(client, target))
            {
                NotMutual++;
                Error(client, "not-mutual", "That player isn't connected and mutual with you.");
                return;
            }
            target.Hear(DirectoryFrames.Write(new DirectoryFrame(DirectoryFrameKind.Message, From: client.Tag, Payload: frame.Payload)));
        }
    }

    private void Hello(Client client, DirectoryClientFrame frame)
    {
        if (client.Tag != null && client.Tag != frame.Tag)
        {
            Error(client, "bad-frame", "The tag can't change on one connection.");
            return;
        }
        if (client.Tag == null)
            foreach (var older in clients.Where(other => other != client && other.Tag == frame.Tag).ToArray())
            {
                clients.Remove(older);
                older.Kicked(CloseReason(Superseded));
            }
        client.Tag = frame.Tag;
        client.Key = frame.Key;
        client.Allow = [.. frame.Allow!.Where(tag => tag != frame.Tag)];
        client.Lobby = frame.Lobby;
        Hellos++;
        Peers(client, always: true);
        Changed(client);
    }

    private static bool Mutual(Client a, Client b) => a.Tag != null && b.Tag != null && a.Allow.Contains(b.Tag) && b.Allow.Contains(a.Tag);

    /// <summary>Every listed client but <paramref name="except"/> whose list changed hears it.</summary>
    private void Changed(Client? except)
    {
        foreach (var other in clients.Where(other => other != except && other.Tag != null).ToArray())
            Peers(other, always: false);
    }

    private void Peers(Client client, bool always)
    {
        var list = clients.Where(other => other != client && Mutual(client, other)).OrderBy(other => other.Tag, StringComparer.Ordinal)
            .Select(other => new DirectoryPeer(other.Tag!, other.Key!, other.Lobby)).ToList();
        var text = DirectoryFrames.Write(new DirectoryFrame(DirectoryFrameKind.Peers, list));
        if (!always && text == client.LastPeers)
            return;
        client.LastPeers = text;
        client.Hear(text);
    }

    private static void Error(Client client, string code, string message) =>
        client.Hear(DirectoryFrames.Write(new DirectoryFrame(DirectoryFrameKind.Error, Code: code, Message: message)));

    private sealed class Client(LoopbackDirectory directory) : QueuedDirectoryLink
    {
        private bool joined;
        // Dropped (Drop): nothing reaches either side any more.
        private bool severed;

        public string? Tag { get; set; }

        public string? Key { get; set; }

        public HashSet<string> Allow { get; set; } = [];

        public bool Lobby { get; set; }

        /// <summary>The peers text this client last heard.</summary>
        public string? LastPeers { get; set; }

        public override void Connect()
        {
            if (joined || severed)
                return;
            directory.Join(this);
            joined = true;
            Opened();
        }

        protected override void Send(string text)
        {
            if (joined)
                directory.Receive(this, text);
        }

        public override void Close()
        {
            if (!joined)
                return;
            joined = false;
            directory.Leave(this);
            Lost(LeftReason);
        }

        public void Hear(string text)
        {
            if (!severed)
                Deliver(text);
        }

        /// <summary>The directory closed the connection (already gone from its list).</summary>
        public void Kicked(string reason)
        {
            joined = false;
            Lost(reason);
        }

        public void Sever(string? reason)
        {
            joined = false;
            severed = true;
            if (reason != null)
                Lost(reason);
            else
                Gone();
        }
    }
}
