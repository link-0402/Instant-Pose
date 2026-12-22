using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// The party and friends directory against the real relay (relay/ under <c>wrangler dev</c>), only when given its address, as the lobby's live
/// scenarios (<c>--live-relay ws://127.0.0.1:8787</c> or <c>INSTANTPOSE_LIVE_RELAY</c>); without one nothing here runs. Players on real
/// <see cref="WebSocketDirectoryLink"/>s and <see cref="WebSocketTransport"/>s with random content ids (so random tags) and real time: the
/// relay's frames and refusals read raw, mutual peers listed and a one-sided one not, a lobby flag change pushing peers, a knock let in at once
/// into the same real lobby, an invite joined from its prompt, a newer connection superseding with 4005, and the keep-alive's pong skipped.
/// </summary>
internal static partial class TogetherDirectoryScenarios
{
    static string? live;

    static void RunLive()
    {
        live = TogetherScenarios.LiveRelayAddress();
        if (live == null)
            return;
        Console.WriteLine($"Live directory: {live}");
        Scenarios.Run(LiveDirectoryFrames);
        Scenarios.Run(LiveDirectoryPeers);
        Scenarios.Run(LiveDirectoryKnock);
        Scenarios.Run(LiveDirectoryInvite);
        Scenarios.Run(LiveDirectorySupersede);
        Scenarios.Run(LiveDirectoryKeepAlive);
    }

    static Person LivePerson(string name, ulong? self = null, PresenceBook? book = null) =>
        new(lobbyId => new WebSocketTransport(WebSocketTransport.LobbyUri(live!, lobbyId)!), () => new WebSocketDirectoryLink(WebSocketTransport.PresenceUri(live!)!),
            name, self ?? (ulong)Random.Shared.NextInt64(1, long.MaxValue), () => Environment.TickCount64, book);

    /// <summary>Ticks every person (the session, then the directory) every 10 ms until <paramref name="done"/> or <paramref name="seconds"/> pass; whether it came.</summary>
    static bool Until(Person[] people, Func<bool> done, double seconds = 5)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            foreach (var person in people)
            {
                person.Session.Tick();
                person.Directory.Tick();
            }
            if (done())
                return true;
            if (watch.Elapsed.TotalSeconds > seconds)
                return false;
            Thread.Sleep(10);
        }
    }

    static void Settle(Person[] people, double seconds = 0.5) => Until(people, () => false, seconds);

    static bool Sees(Person person, Person other) => person.Directory.Rows.Any(row => row.Tag == other.Tag);

    static string Describe(params Person[] people) => string.Join(" | ", people.Select(person =>
        $"{person.Name}: {person.Directory.State}, rows [{string.Join(" ", person.Directory.Rows.Select(row => $"{row.Name}/{row.Action}{(row.InLobby ? "/lobby" : "")}"))}], " +
        $"prompts {person.Directory.Prompts.Count}, session {person.Session.State}, problem {person.Directory.Problem ?? person.Session.Problem ?? "none"}, lost {person.Directory.Lost ?? "-"}, " +
        $"closed {person.Tap?.ClosedWith ?? "-"}"));

    /// <summary>A bare socket to the directory: every text frame and the close kept as they come.</summary>
    sealed class RawPresence : IDisposable
    {
        readonly ClientWebSocket socket = new();
        public readonly ConcurrentQueue<string> Texts = new();
        public volatile string? Closed;

        public RawPresence()
        {
            socket.Options.KeepAliveInterval = TimeSpan.Zero;
            // Bounded, so a relay that stopped answering fails the scenario instead of hanging the run.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            socket.ConnectAsync(WebSocketTransport.PresenceUri(live!)!, timeout.Token).GetAwaiter().GetResult();
            _ = Task.Run(Receive);
        }

        public void Send(string text)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, timeout.Token).GetAwaiter().GetResult();
        }

        /// <summary>Waits for the <paramref name="count"/>th text frame; the texts so far.</summary>
        public List<string> Await(int count, double seconds = 5)
        {
            var watch = Stopwatch.StartNew();
            while (Texts.Count < count && Closed == null && watch.Elapsed.TotalSeconds < seconds)
                Thread.Sleep(10);
            return [.. Texts];
        }

        async Task Receive()
        {
            var buffer = new byte[256 * 1024];
            try
            {
                while (true)
                {
                    var count = 0;
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer, count, buffer.Length - count), CancellationToken.None);
                        count += result.Count;
                    }
                    while (!result.EndOfMessage && result.MessageType != WebSocketMessageType.Close);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        Closed = $"{(int?)socket.CloseStatus} {socket.CloseStatusDescription}";
                        return;
                    }
                    Texts.Enqueue(Encoding.UTF8.GetString(buffer, 0, count));
                }
            }
            catch (Exception error)
            {
                Closed ??= $"dropped: {error.Message}";
            }
        }

        public void Dispose()
        {
            try
            {
                if (socket.State == WebSocketState.Open)
                    socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "leave", CancellationToken.None).Wait(2000);
            }
            catch (Exception error) when (error is WebSocketException or AggregateException or ObjectDisposedException)
            {
            }
            socket.Dispose();
        }
    }

    /// <summary>The relay's own frames, read raw: its refusals in its order, the pong, the first peers, the tag fixed per socket, the size limit and a supersede.</summary>
    static void LiveDirectoryFrames()
    {
        var tag = PresenceTags.Tag((ulong)Random.Shared.NextInt64(1, long.MaxValue));
        using var raw = new RawPresence();
        raw.Send(DirectoryFrames.Send(TagB, "AAAA"));
        raw.Send("""{"t":"wave"}""");
        raw.Send(RelayFrames.Ping);
        raw.Send(DirectoryFrames.Hello(tag, "a+b/c=", [], false));
        using var keys = new PresenceKeys();
        raw.Send(DirectoryFrames.Hello(tag, keys.PublicKey, [TagB, tag, TagB], false));
        raw.Send(DirectoryFrames.Hello(TagA, keys.PublicKey, [], false));
        raw.Send(DirectoryFrames.Send(TagB, "AAAA"));
        raw.Send(DirectoryFrames.Send(TagB, new string('A', 32_768)));
        var texts = raw.Await(8);
        var frames = texts.Select(text => text == RelayFrames.Pong ? null : DirectoryFrames.Read(text)).ToList();
        Assertions.Check(texts.Count == 8 && frames is [{ Code: "no-hello" }, { Code: "no-hello" }, null, { Code: "bad-frame" }, { Kind: DirectoryFrameKind.Peers, Peers.Count: 0 },
                             { Code: "bad-frame" }, { Code: "not-mutual" }, { Code: "too-large" }] && texts[2] == RelayFrames.Pong,
            $"the relay: no-hello for a send and an unknown type before a hello, pong to ping, bad-frame for a key not canonical base64, an empty peers list " +
            $"after the hello, bad-frame for a new tag, not-mutual, too-large; every one read by the client ({string.Join(" ", texts)})");
        Assertions.Check(texts.Where(text => text.Contains("\"error\"", StringComparison.Ordinal)).All(text => !text.Contains("\"seq\"", StringComparison.Ordinal)),
            "error frames carry no seq");
        using var again = new RawPresence();
        again.Send(DirectoryFrames.Hello(tag, keys.PublicKey, [], false));
        again.Await(1);
        var watch = Stopwatch.StartNew();
        while (raw.Closed == null && watch.Elapsed.TotalSeconds < 5)
            Thread.Sleep(10);
        Assertions.Check(raw.Closed == "4005 superseded" && again.Closed == null && again.Texts.TryPeek(out var first) && DirectoryFrames.Read(first) is { Kind: DirectoryFrameKind.Peers },
            $"a second socket's hello with the same tag closes the first with 4005 superseded ({raw.Closed})");
    }

    static void LiveDirectoryPeers()
    {
        Person[] people = [LivePerson("Ann"), LivePerson("Bea"), LivePerson("Cid")];
        var (ann, bea, cid) = (people[0], people[1], people[2]);
        Friends(ann, bea);
        cid.Knows(ann);
        Assertions.Check(Until(people, () => people.All(person => person.Directory.State == DirectoryState.Connected) && Sees(ann, bea) && Sees(bea, ann)),
            $"two who list each other see each other through the real directory ({Describe(people)})");
        Settle(people, 1);
        Assertions.Check(!Sees(cid, ann) && !Sees(ann, cid) && ann.Directory.Rows.Count == 1 && cid.Directory.Rows.Count == 0 && ann.Directory.Rows[0].Name == "Bea (Alpha)",
            $"one listing the other alone isn't listed either way ({Describe(people)})");
        ann.Session.Create(ann.Me);
        Assertions.Check(Until(people, () => bea.Directory.Rows is [{ InLobby: true, Action: DirectoryAction.Join }], 8) && ann.Session.State == TogetherState.Joined &&
                         ann.Directory.Hellos == 2,
            $"a lobby joined on the real relay: one more hello, and the peer's list pushed with the flag ({Describe(ann, bea)})");
        ann.Listed = false;
        Assertions.Check(Until(people, () => bea.Directory.Rows.Count == 0), $"listing off: gone from the other's list ({Describe(ann, bea)})");
        Done(people);
    }

    static void LiveDirectoryKnock()
    {
        Person[] people = [LivePerson("Ann"), LivePerson("Bea")];
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        ann.Session.Create(ann.Me);
        Assertions.Check(Until(people, () => bea.Directory.Rows is [{ Action: DirectoryAction.Join }], 8), $"the host in a real lobby shows Join ({Describe(people)})");
        bea.Directory.Join(ann.Tag);
        Assertions.Check(bea.Directory.Rows is [{ Action: DirectoryAction.Asking }], "Asking…");
        Assertions.Check(Until(people, () => bea.Session.State == TogetherState.Joined && ann.Session.Members.Count == 2 && ann.Session.Members.All(member => member.Hello != null), 10) &&
                         bea.Session.LobbyId == ann.Session.LobbyId && bea.Directory.Problem == null && ann.Directory.Prompts.Count == 0,
            $"knock, code at once, and both in the same real relay lobby ({Describe(people)})");
        Assertions.Check(Until(people, () => bea.Directory.Rows is [{ InLobby: true, Action: DirectoryAction.None }] && ann.Directory.Rows is [{ InLobby: true }], 5),
            $"both in a lobby now, both lists say so ({Describe(people)})");
        Done(people);
    }

    static void LiveDirectoryInvite()
    {
        Person[] people = [LivePerson("Ann"), LivePerson("Cid")];
        var (ann, cid) = (people[0], people[1]);
        Friends(ann, cid);
        ann.Session.Create(ann.Me);
        Assertions.Check(Until(people, () => ann.Session.State == TogetherState.Joined && ann.Directory.Rows is [{ Action: DirectoryAction.Invite }], 8),
            $"in a real lobby, Invite on the peer ({Describe(people)})");
        ann.Directory.Invite(cid.Tag);
        Assertions.Check(Until(people, () => cid.Directory.Prompts.Count == 1) && cid.Directory.Prompts[0] is { Kind: PromptKind.Invite, Name: "Ann" } &&
                         cid.Notices is ["Ann invites you to their lobby."] && ann.Directory.Rows is [{ Action: DirectoryAction.Invited }],
            $"the invite arrives as a prompt and a notification; Invited on the inviter's side ({Describe(people)})");
        cid.Directory.AcceptInvite(ann.Tag);
        Assertions.Check(Until(people, () => cid.Session.State == TogetherState.Joined && ann.Session.Members.Count == 2, 10) && cid.Session.LobbyId == ann.Session.LobbyId,
            $"Join from the prompt: in the inviter's real lobby ({Describe(people)})");
        Done(people);
    }

    static void LiveDirectorySupersede()
    {
        Person[] people = [LivePerson("Ann"), LivePerson("Bea")];
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        Assertions.Check(Until(people, () => Sees(ann, bea) && Sees(bea, ann)), $"connected ({Describe(people)})");
        var again = LivePerson("Ann", ann.Self, ann.Book);
        again.Knows(bea);
        Person[] all = [.. people, again];
        Assertions.Check(Until(all, () => again.Directory.State == DirectoryState.Connected && ann.Directory.State == DirectoryState.Off) &&
                         ann.Tap!.ClosedWith == "The relay closed the connection: 4005 superseded" &&
                         ann.Directory.Problem?.StartsWith("Another Instant Pose took over your listing", StringComparison.Ordinal) == true,
            $"the same character again: the relay closes the older with 4005, which stops and says so ({Describe(all)})");
        Settle(all, 3);
        Assertions.Check(ann.Directory.State == DirectoryState.Off && again.Directory.State == DirectoryState.Connected && Sees(bea, again) && Sees(again, bea),
            $"and doesn't come back to fight the newer one ({Describe(all)})");
        Done(all);
    }

    static void LiveDirectoryKeepAlive()
    {
        Person[] people = [LivePerson("Ann"), LivePerson("Bea")];
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        Assertions.Check(Until(people, () => Sees(ann, bea) && Sees(bea, ann)), $"connected ({Describe(people)})");
        Console.WriteLine("Live directory: idling 32 s for the keep-alive.");
        var watch = Stopwatch.StartNew();
        Until(people, () => watch.Elapsed.TotalSeconds >= 32 || people.Any(person => person.Directory.State != DirectoryState.Connected), 40);
        Assertions.Check(people.All(person => person.Directory.State == DirectoryState.Connected && person.Directory.Hellos == 1 && person.Tap!.Inner is QueuedLink<DirectoryFrame> { Unreadable: 0 }) &&
                         Sees(ann, bea) && Sees(bea, ann) && watch.Elapsed.TotalSeconds >= 32,
            $"past the 30 s ping: still connected and listed, the relay's pong skipped, nothing unreadable ({Describe(people)})");
        Done(people);
    }
}
