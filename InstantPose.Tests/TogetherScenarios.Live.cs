using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Numerics;
using System.Text;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together against the real relay (relay/ under <c>wrangler dev</c>), only when given its address: <c>--live-relay ws://127.0.0.1:8787</c>
/// or the <c>INSTANTPOSE_LIVE_RELAY</c> environment variable; without one nothing here runs and nothing is printed. The fixture's players on real
/// <see cref="WebSocketTransport"/>s and real time, each scenario in a fresh lobby of a new random code, ticked as the framework would until what
/// is awaited comes: welcome, joined and left with the member lists, hellos and a version refused, a sealed pose round trip the relay forwards
/// unread, targeted data, the controller role, the frame size limit both ways, the ninth member, the rate limit (the session's own and the
/// relay's), a scene change crossing another and converging, three members ending on the same after their connections were cut and frames went
/// missing, with nothing sent afterwards (four minutes), and the keep-alive over an idle 80 s.
/// </summary>
internal static partial class TogetherScenarios
{
    static string? liveRelay;

    static void RunLive()
    {
        liveRelay = LiveRelayAddress();
        if (liveRelay == null)
            return;
        Console.WriteLine($"Live relay: {liveRelay}");
        Scenarios.Run(LiveLobby);
        Scenarios.Run(LiveVersions);
        Scenarios.Run(LiveData);
        Scenarios.Run(LiveController);
        Scenarios.Run(LiveFrameLimit);
        Scenarios.Run(LiveLobbyFull);
        Scenarios.Run(LiveRateLimit);
        Scenarios.Run(LiveSceneCrossing);
        Scenarios.Run(LiveConverges);
        Scenarios.Run(LiveKeepAlive);
    }

    /// <summary>The live relay's address, from <c>--live-relay</c> or <c>INSTANTPOSE_LIVE_RELAY</c> (the directory's live scenarios read it too); null without one.</summary>
    internal static string? LiveRelayAddress()
    {
        var args = Environment.GetCommandLineArgs();
        var at = Array.IndexOf(args, "--live-relay");
        if (at >= 0 && at + 1 < args.Length)
            return args[at + 1];
        return Environment.GetEnvironmentVariable("INSTANTPOSE_LIVE_RELAY") is { Length: > 0 } address ? address : null;
    }

    static Uri LiveUri(string lobbyId) => WebSocketTransport.LobbyUri(liveRelay!, lobbyId)!;

    static Player LivePlayer(string name, int seed, string plugin = "0.1.0.0", bool scene = false) =>
        new(lobbyId => new WebSocketTransport(LiveUri(lobbyId)), name, seed, plugin, clock: () => Environment.TickCount64, scene: scene);

    /// <summary>Ticks every player (the session, then a writer frame) every 10 ms until <paramref name="done"/> or <paramref name="seconds"/> pass; whether it came.</summary>
    static bool Until(Player[] players, Func<bool> done, double seconds = 5)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            foreach (var player in players)
            {
                player.Session.Tick();
                player.Frame();
            }
            if (done())
                return true;
            if (watch.Elapsed.TotalSeconds > seconds)
                return false;
            Thread.Sleep(10);
        }
    }

    /// <summary>Ticks for a while awaiting nothing, so what shouldn't come has had the time to.</summary>
    static void Settle(Player[] players, double seconds = 0.5) => Until(players, () => false, seconds);

    /// <summary>Every player joined, each listing every one of them with their hello.</summary>
    static bool Settled(Player[] players) =>
        players.All(player => player.Session.State == TogetherState.Joined && player.Session.Members.Count == players.Length &&
                              player.Session.Members.All(member => member.Hello != null));

    /// <summary>A fresh lobby made by the first player, the others joining one at a time, each waited for till the hellos and the poses they ask for are through.</summary>
    static bool JoinLive(params Player[] players)
    {
        players[0].Session.Create(players[0].Me);
        var all = Until(players[..1], () => Settled(players[..1]));
        for (var i = 1; i < players.Length; i++)
            all &= Enter(players[..i], players[i]);
        // The whole poses each hello asks for go out on the ticks after it.
        Settle(players, 0.3);
        return all;
    }

    static bool Enter(Player[] inside, Player newcomer)
    {
        newcomer.Session.Join(inside[0].Session.Code!, newcomer.Me);
        Player[] everyone = [.. inside, newcomer];
        return Until(everyone, () => Settled(everyone));
    }

    static string Describe(params Player[] players) => string.Join(" | ", players.Select(player =>
        $"{player.Me.Name}: {player.Session.State}, you {player.Session.You}, controller {player.Session.Controller}, members " +
        $"[{string.Join(" ", player.Session.Members.Select(member => $"{member.Id}/{member.Order}{(member.Hello != null ? "+hello" : "")}"))}], " +
        $"problem {player.Session.Problem ?? "none"}"));

    /// <summary>The relay's error codes to the player's connection now, as they are pumped.</summary>
    static List<string> Errors(Player player)
    {
        var codes = new List<string>();
        player.Wire!.Received += frame =>
        {
            if (frame.Kind == RelayFrameKind.Error)
                codes.Add(frame.Code!);
        };
        return codes;
    }

    /// <summary>
    /// A bare <see cref="ClientWebSocket"/> member: no keep-alive of any kind (no <c>ping</c> text, no WebSocket ping), every text frame and the
    /// close kept as they come, on its own receive loop.
    /// </summary>
    sealed class RawSocket : IDisposable
    {
        readonly ClientWebSocket socket = new();
        readonly Stopwatch since = Stopwatch.StartNew();
        public readonly ConcurrentQueue<string> Texts = new();
        public volatile string? Closed;
        public double ClosedAfter;

        public RawSocket(string lobbyId)
        {
            socket.Options.KeepAliveInterval = TimeSpan.Zero;
            socket.ConnectAsync(LiveUri(lobbyId), CancellationToken.None).GetAwaiter().GetResult();
            _ = Task.Run(Receive);
        }

        public IEnumerable<RelayFrame> Frames => Texts.Select(RelayFrames.Read).OfType<RelayFrame>();

        async Task Receive()
        {
            var buffer = new byte[128 * 1024];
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
                        ClosedAfter = since.Elapsed.TotalSeconds;
                        Closed = $"{(int?)socket.CloseStatus} {socket.CloseStatusDescription}";
                        return;
                    }
                    Texts.Enqueue(Encoding.UTF8.GetString(buffer, 0, count));
                }
            }
            catch (Exception error)
            {
                ClosedAfter = since.Elapsed.TotalSeconds;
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

    /// <summary>
    /// Scene sync over the real relay: a light made on one side has the seq of its ack on both; then both change it at once with the frames truly
    /// crossing (the second side sends before reading the first's, held unread), and both end on the frame the relay stamped last.
    /// </summary>
    static void LiveSceneCrossing()
    {
        Player[] players = [LivePlayer("Ada Ace", 1, scene: true), LivePlayer("Bea Bee", 2, scene: true)];
        var (a, b) = (players[0], players[1]);
        Assertions.Check(JoinLive(players), $"two scene players in a fresh lobby ({Describe(players)})");
        var light = a.Rig().AddLight();
        var made = Until(players, () => b.Rig().Lights.Views.Count == 1 && a.Session.Unacked == 0 && b.Session.Unacked == 0);
        var id = a.Rig().Sync.IdOf(SceneKind.Light, light);
        Assertions.Check(made && id is { } synced && a.Rig().Sync.SeqOf(synced) is > 0 && b.Rig().Sync.SeqOf(synced) == a.Rig().Sync.SeqOf(synced),
            "a light made over the live relay: on both sides, held with the seq its ack gave");
        var bLight = b.Rig().Lights.Views.Single().Id;
        var before = a.Rig().Sync.SeqOf(id!.Value);
        // The maker's lock goes after a second without changes.
        Settle(players, 1.3);

        var (aSent, bSent) = (a.Wire!.Data, b.Wire!.Data);
        b.Wire.Paused = true;
        a.Rig().SetRange(light, 8);
        b.Rig().SetRange(bLight, 9);
        var crossed = Until(players, () => a.Wire.Data > aSent && b.Wire.Data > bSent, 3);
        // Ada's change reaches Bea's connection, unread.
        Settle(players, 0.3);
        b.Wire.Paused = false;
        var converged = Until(players, () => a.Rig().Range(light) == b.Rig().Range(bLight) && a.Rig().Sync.Pending == 0 && b.Rig().Sync.Pending == 0 &&
                                             a.Session.Unacked == 0 && b.Session.Unacked == 0 && a.Rig().Sync.SeqOf(id.Value) == b.Rig().Sync.SeqOf(id.Value), 8);
        Assertions.Check(crossed && converged && a.Rig().Range(light) is 8 or 9 && a.Rig().Sync.SeqOf(id.Value) > before,
            $"crossing on the live relay: both end on one value with the same, newer seq ({a.Rig().Range(light)} / {b.Rig().Range(bLight)}, seq {a.Rig().Sync.SeqOf(id.Value)} / {b.Rig().Sync.SeqOf(id.Value)})");
        Leave(players);
    }

    /// <summary>A line to the live relay that can be cut: a local port whose connections are passed on to it byte by byte.</summary>
    sealed class Line : IDisposable
    {
        readonly TcpListener listener = new(IPAddress.Loopback, 0);
        readonly ConcurrentBag<TcpClient> ends = [];

        public Line()
        {
            listener.Start();
            _ = Task.Run(Accept);
        }

        public string Address => $"ws://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";

        async Task Accept()
        {
            var relay = new Uri(liveRelay!);
            try
            {
                while (true)
                {
                    var near = await listener.AcceptTcpClientAsync();
                    var far = new TcpClient();
                    await far.ConnectAsync(relay.Host, relay.Port);
                    ends.Add(near);
                    ends.Add(far);
                    _ = Pass(near, far);
                    _ = Pass(far, near);
                }
            }
            catch (Exception error) when (error is SocketException or ObjectDisposedException or OperationCanceledException)
            {
            }
        }

        static async Task Pass(TcpClient from, TcpClient to)
        {
            try
            {
                await from.GetStream().CopyToAsync(to.GetStream());
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
            {
            }
            from.Dispose();
            to.Dispose();
        }

        /// <summary>Every connection on the line is gone, what was on its way too; the next one goes through.</summary>
        public void Cut()
        {
            while (ends.TryTake(out var end))
                end.Dispose();
        }

        public void Dispose()
        {
            listener.Stop();
            Cut();
        }
    }

    /// <summary>
    /// The checks over the real relay: three members posing, moving, lighting and switching the void for 40 s while frames go missing, some are
    /// refused, the role moves and real connections are cut; then all show the same, say so, and send nothing more.
    /// </summary>
    static void LiveConverges()
    {
        var random = new Random(7);
        Line[] lines = [new(), new(), new()];
        var names = new[] { "Ada Ace", "Bea Bee", "Cid Cee" };
        Player[] players = [.. names.Select((name, i) => new Player(lobbyId => new WebSocketTransport(WebSocketTransport.LobbyUri(lines[i].Address, lobbyId)!), name, i + 1,
            clock: () => Environment.TickCount64, scene: true))];
        SeeEachOther(players);
        Assertions.Check(JoinLive(players), $"three scene players in a fresh lobby ({Describe(players)})");
        Console.WriteLine("Live relay: 40 s of changes over bad lines, then three minutes of rest.");
        void Lossy(bool on)
        {
            foreach (var wire in players.Select(player => player.Wire).OfType<Counting>())
            {
                wire.Miss = on ? kind => kind != "hello" && random.Next(5) == 0 : null;
                wire.Refuse = on ? kind => kind != "hello" && random.Next(10) == 0 : null;
            }
        }
        var cuts = 0;
        for (var watch = Stopwatch.StartNew(); watch.Elapsed.TotalSeconds < 40;)
        {
            var i = random.Next(players.Length);
            var (player, rig) = (players[i], players[i].Rig());
            Lossy(true);
            if (player.Session.State == TogetherState.Joined)
            {
                var lights = rig.Lights.Views.Select(view => view.Id).ToArray();
                switch (random.Next(10))
                {
                    case 0 or 1 or 2:
                        Turn(player, (float)random.NextDouble());
                        break;
                    case 3:
                        player.Transforms.Set(You, Origin, new ActorTransform(new Vector3(random.Next(50), 0, 0), Quaternion.Identity, Vector3.One));
                        break;
                    case 4 when lights.Length < 8:
                        rig.AddLight();
                        break;
                    case 5 or 6 when lights.Length > 0:
                        rig.SetRange(lights[random.Next(lights.Length)], random.Next(1, 100));
                        break;
                    case 7 when lights.Length > 0:
                        rig.Lights.Delete(lights[random.Next(lights.Length)]);
                        break;
                    case 8:
                        if (player.Session.IsController)
                            rig.States.Now["void"] = SceneStates.Write(new VoidState(random.Next(2) == 0));
                        else
                            player.Session.RequestControl();
                        break;
                    case 9 when random.Next(3) == 0:
                        lines[i].Cut();
                        cuts++;
                        break;
                }
            }
            Settle(players, 0.1);
        }
        Lossy(false);
        var rest = Stopwatch.StartNew();

        var same = Until(players, () => Apart(players) == null && players.All(player => player.Session.SceneInStep != false), 90);
        Assertions.Check(cuts > 0 && same, $"{cuts} connections cut: all three show the same {rest.Elapsed.TotalSeconds:0.0} s after the lines were good again ({Apart(players)}; {Describe(players)})");
        // Each member's last check is said again after 10 and 60 s, and the controller's own once more after the last of theirs.
        Settle(players, 160);
        var sent = players.Sum(player => player.Wire!.Data + player.Wire.Checks);
        Settle(players, 10);
        Assertions.Check(players.Sum(player => player.Wire!.Data + player.Wire.Checks) == sent && Apart(players) == null &&
                         players.All(player => player.Session.SceneInStep != false && players.All(other => other == player || player.Session.InStep(other.Session.You) == true)),
            $"160 s later still, everyone told they are in step, and nothing is sent any more ({players.Sum(player => player.Wire!.Data + player.Wire.Checks) - sent} frames; {Apart(players)}; {Describe(players)})");
        Leave(players);
        foreach (var line in lines)
            line.Dispose();
    }

    static void Leave(params Player[] players)
    {
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void LiveLobby()
    {
        var (a, b, c) = (LivePlayer("Ada Ace", 1), LivePlayer("Bea Bee", 2), LivePlayer("Cid Cee", 3));
        Assertions.Check(JoinLive(a, b), $"two sessions on the live relay: both joined, each with both hellos ({Describe(a, b)})");
        Assertions.Check(a.Session.LobbyId == b.Session.LobbyId && a.Session.You == 1 && b.Session.You == 2 && a.Session.IsController && b.Session.Controller == 1,
            "a fresh lobby: ids 1 and 2 from its counter, the creator the controller with no controller frame");
        Assertions.Check(Enter([a, b], c), $"a third joins: everyone lists all three with their hellos ({Describe(a, b, c)})");
        Player[] players = [a, b, c];
        Assertions.Check(players.All(player => player.Session.Members.Select(member => (member.Id, member.Order)).SequenceEqual([(1, 1L), (2, 2L), (3, 3L)]) &&
                                               player.Session.Members.Select(member => member.Hello!.Name).SequenceEqual(["Ada Ace", "Bea Bee", "Cid Cee"]) &&
                                               player.Session.Problem == null),
            "the same member list everywhere: ids and orders 1, 2, 3, the hellos by join order, no problem");
        Assertions.Check(a.Session.Ids.Owner(c.Character) == 3 && c.Session.Ids.Owner(a.Character) == 1 && b.Session.Ids.Owner(c.Character) == 3,
            "each character's id belongs to its member from the hello");
        b.Session.Leave();
        Assertions.Check(Until(players, () => a.Session.Members.Count == 2 && c.Session.Members.Count == 2) && b.Session.State == TogetherState.Idle &&
                         a.Session.Members.Select(member => member.Id).SequenceEqual([1, 3]) && c.Session.Members.Select(member => member.Id).SequenceEqual([1, 3]),
            $"Bea leaves: back to idle, the others hear left ({Describe(a, c)})");
        a.Session.Leave();
        Assertions.Check(Until(players, () => c.Session.Members.Count == 1 && c.Session.IsController), $"the controller leaves: Cid alone holds the role ({Describe(c)})");
        Leave(players);
    }

    static void LiveVersions()
    {
        var (a, b) = (LivePlayer("Ada", 1), LivePlayer("Bea", 2));
        Assertions.Check(JoinLive(a, b), $"two in a fresh lobby ({Describe(a, b)})");
        var c = LivePlayer("Cid Old", 3, plugin: "0.0.9.0");
        c.Session.Join(a.Session.Code!, c.Me);
        Player[] players = [a, b, c];
        var done = Until(players, () => c.Session.State == TogetherState.Closed && a.Session.Members.Count == 2 && b.Session.Members.Count == 2 && b.Session.Problem != null);
        Assertions.Check(done && c.Session.Problem is { } why && why.Contains("0.1.0.0") && why.Contains("0.0.9.0") && why.Contains("same version"),
            $"a newcomer with another version leaves, saying why: {c.Session.Problem}");
        Assertions.Check(a.Session.Problem is { } seen && seen.Contains("Cid Old") && b.Session.Problem!.Contains("Cid Old") && a.Session.State == TogetherState.Joined,
            $"those already there say it too, stay joined, and the newcomer is gone from their lists ({Describe(a, b)})");
        Leave(players);
    }

    static void LiveData()
    {
        var (a, b, c) = (LivePlayer("Ada", 1), LivePlayer("Bea", 2), LivePlayer("Cid", 3));
        b.Sees(a);
        Player[] players = [a, b, c];
        Assertions.Check(JoinLive(players), $"three in a fresh lobby ({Describe(players)})");
        using var listener = new RawSocket(a.Session.LobbyId!);
        Until(players, () => players.All(player => player.Session.Members.Count == 4));
        Settle(players);
        b.Recorder.Poses.Clear();
        a.Frame();
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.3f);
        var moving = Until(players, () => b.Recorder.Poses.Count > 0);
        Assertions.Check(moving && b.Recorder.Poses[0] is { Index: Other } first &&
                         PoseFixture.Near(first.Pose.Bones["j_te_l"], a.Gestures.Active!.Target![PoseFixture.Hand]),
            "Ada's drag reaches Bea through the relay: the hand at Ada's target, on the stand-in");
        a.Gestures.End();
        var ended = Until(players, () => b.Recorder.Poses.Any(pose => pose.Pose.Bones.Count == PoseFixture.Names.Length));
        Assertions.Check(ended && PoseFixture.FirstDifference([.. PoseFixture.Names.Select(name => b.Recorder.Poses[^1].Pose.Bones[name])], a.Final(You)) == -1,
            "the gesture's end: Ada's whole final pose, bone for bone");
        using var key = new PayloadCrypto(LobbyCode.Keys(LobbyCode.Parse(a.Session.Code)!).PayloadKey);
        string? Opened(RelayFrame frame) => key.Open(frame.Payload!) is { } plain ? Encoding.UTF8.GetString(plain) : null;
        var fromAda = listener.Frames.Where(frame => frame is { Kind: RelayFrameKind.Data, Id: 1 }).ToList();
        var opened = fromAda.Select(Opened).ToList();
        Assertions.Check(fromAda.Count >= 3 && opened.All(text => text != null) && opened.Any(text => text!.Contains("\"full\":false") && text.Contains("j_te_l") && !text.Contains("j_kao")) &&
                         fromAda.All(frame => !frame.Payload!.Contains("j_te_l") && !Encoding.Latin1.GetString(Convert.FromBase64String(frame.Payload)).Contains("j_te_l")),
            $"a member listening raw gets Ada's frames as sealed base64 ({fromAda.Count}): only the lobby's key opens them to the pose, the dragged hand alone; the relay forwards them unread");
        a.Session.Send(new LockPayload("env", true), b.Session.You);
        var targeted = Until(players, () => b.Session.LockOwner("env") == a.Session.You);
        Settle(players);
        Assertions.Check(targeted && c.Session.LockOwner("env") == null && !listener.Frames.Any(frame => frame.Kind == RelayFrameKind.Data && Opened(frame)?.Contains("\"env\"") == true) &&
                         a.Session.LockOwner("env") == null,
            "data with to reaches that member alone: Bea sees Ada's lock, Cid and the listener get nothing");
        a.Wire!.SendData("x", 99);
        Assertions.Check(Until(players, () => a.Session.Problem != null) && a.Session.Problem!.Contains("no-such-member") && a.Session.State == TogetherState.Joined,
            $"data to a member not there: the relay's no-such-member said, the connection kept ({a.Session.Problem})");
        Leave(players);
    }

    static void LiveController()
    {
        var (a, b, c) = (LivePlayer("Ada", 1), LivePlayer("Bea", 2), LivePlayer("Cid", 3));
        Player[] players = [a, b, c];
        Assertions.Check(JoinLive(players) && players.All(player => player.Session.Controller == 1), $"three in a fresh lobby, Ada the controller ({Describe(players)})");
        b.Session.RequestControl();
        b.Session.RequestControl();
        Assertions.Check(Until(players, () => players.All(player => player.Session.Controller == 2)) && b.Session.IsController && !a.Session.IsController &&
                         !b.Session.Asking && b.Session.Note == null,
            $"a request is granted at once, once though asked twice: the role goes to Bea everywhere ({Describe(players)})");
        Settle(players);
        Assertions.Check(a.Session.Problem == null && b.Session.Problem == null, $"no relay error from the repeated request ({a.Session.Problem ?? b.Session.Problem})");
        a.Session.RequestControl();
        Assertions.Check(Until(players, () => players.All(player => player.Session.Controller == 1)) && players.All(player => player.Session.Host == 1),
            $"the host takes it back the same way ({Describe(players)})");
        c.Session.RequestControl();
        Assertions.Check(Until(players, () => players.All(player => player.Session.Controller == 3)), $"Cid asks: granted at once ({Describe(players)})");
        c.Session.GiveControl(2);
        Until(players, () => players.All(player => player.Session.Controller == 2));
        a.Session.GiveControl(3);
        Assertions.Check(Until(players, () => a.Session.Problem != null) && a.Session.Problem!.Contains("not-controller") && players.All(player => player.Session.Controller == 2),
            $"a give from someone without the role: not-controller, the role stays ({a.Session.Problem})");
        b.Session.GiveControl(3);
        Assertions.Check(Until(players, () => players.All(player => player.Session.Controller == 3)), "given unasked: everyone sees Cid hold it");
        c.Session.Leave();
        Assertions.Check(Until(players, () => a.Session.Members.Count == 2 && b.Session.Members.Count == 2 && a.Session.Controller == 1 && b.Session.Controller == 1),
            $"the controller leaves: the role to the lowest order left, Ada ({Describe(a, b)})");
        a.Session.Leave();
        Assertions.Check(Until(players, () => b.Session.Members.Count == 1 && b.Session.IsController), $"and from her to Bea ({Describe(b)})");
        Leave(players);
    }

    /// <summary>A pose of <paramref name="actor"/> with as many bones as keep its sealed frame (base64, written unescaped) safely within the limit.</summary>
    static Dictionary<string, MotionTransform> NearLimitPose(Guid actor)
    {
        var overhead = Encoding.UTF8.GetByteCount(RelayFrames.Data(""));
        var bones = new Dictionary<string, MotionTransform>();
        for (var i = 0; ; i += 10)
        {
            var more = new Dictionary<string, MotionTransform>(bones);
            for (var j = i; j < i + 10; j++)
                more[TogetherCodec.BoneKey(SkeletonSlot.Body, 0, $"j_x_{j:0000}")] = MotionTransform.Identity;
            var base64 = (TogetherCodec.Encode(new PosePayload(actor, true, more, true)).Length + 28 + 2) / 3 * 4;
            // Base64 is written as it is (a '+' not escaped); 600 bytes kept for the ref and the pose's own size spread.
            if (overhead + base64 > RelayFrames.MaxFrameBytes - 600)
                return bones;
            bones = more;
        }
    }

    static void LiveFrameLimit()
    {
        var (a, b) = (LivePlayer("Ada", 1), LivePlayer("Bea", 2));
        b.Sees(a);
        Player[] players = [a, b];
        Assertions.Check(JoinLive(players), $"two in a fresh lobby ({Describe(players)})");
        var errors = Errors(a);
        var got = new List<string>();
        b.Wire!.Received += frame =>
        {
            if (frame is { Kind: RelayFrameKind.Data, Id: 1 })
                got.Add(frame.Payload!);
        };
        var random = new Random(9);
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        var overhead = Encoding.UTF8.GetByteCount(RelayFrames.Data(""));
        var payload = new string([.. Enumerable.Range(0, RelayFrames.MaxFrameBytes - overhead).Select(_ => letters[random.Next(letters.Length)])]);
        Assertions.Check(Encoding.UTF8.GetByteCount(RelayFrames.Data(payload)) == RelayFrames.MaxFrameBytes, "a data frame of exactly 65,536 bytes");
        a.Wire!.SendData(payload);
        var arrived = Until(players, () => got.Count > 0, 10);
        Assertions.Check(arrived && got[0] == payload && errors.Count == 0 && b.Session.State == TogetherState.Joined && b.Session.Dropped(DropReason.Unreadable) == 1,
            $"sent and received intact, its forwarded copy over 65,536 with from and seq read whole (Bea's session drops it as unsealed, stays joined; errors {string.Join(",", errors)})");
        a.Wire.SendData(payload + "x");
        var refused = Until(players, () => errors.Count > 0, 10);
        Settle(players);
        Assertions.Check(refused && errors.SequenceEqual(["too-large"]) && got.Count == 1 && a.Session.State == TogetherState.Joined,
            $"one byte over: the relay's too-large, sent to no one, the connection kept ({string.Join(",", errors)}; refused {refused}, Bea got {got.Count}, {Describe(a)})");

        errors.Clear();
        var bones = NearLimitPose(a.Character);
        b.Recorder.Poses.Clear();
        a.Session.Send(new PosePayload(a.Character, true, bones, true));
        var landed = Until(players, () => b.Recorder.Poses.Count > 0, 10);
        var bytes = got.Count > 1 ? Encoding.UTF8.GetByteCount(RelayFrames.Data(got[^1])) : 0;
        Assertions.Check(landed && b.Recorder.Poses[^1].Pose.Bones.Keys.Count(name => name.StartsWith("j_x_", StringComparison.Ordinal)) == bones.Count &&
                         bytes > RelayFrames.MaxFrameBytes - 2000 && errors.Count == 0,
            $"a sealed pose of {bones.Count} bones in a {bytes}-byte frame: through the relay, opened and applied on Bea's side (landed {landed}, Bea got {got.Count}, errors {string.Join(",", errors)}, {Describe(a)})");
        var sent = a.Wire.Data;
        var over = new Dictionary<string, MotionTransform>(bones);
        for (var i = 0; i < 200; i++)
            over[TogetherCodec.BoneKey(SkeletonSlot.Body, 0, $"j_y_{i:0000}")] = MotionTransform.Identity;
        a.Session.Send(new PosePayload(a.Character, true, over, true));
        Settle(players);
        Assertions.Check(a.Wire.Data == sent && a.Session.Problem is { } problem && problem.Contains("too large") && errors.Count == 0 && got.Count == 2,
            $"a pose sealed past the limit: refused by the client, nothing sent ({a.Session.Problem}; sent {a.Wire.Data - sent}, Bea got {got.Count}, errors {string.Join(",", errors)})");
        Leave(players);
    }

    static void LiveLobbyFull()
    {
        var a = LivePlayer("Ada", 1);
        Assertions.Check(JoinLive(a), $"a fresh lobby ({Describe(a)})");
        var raws = Enumerable.Range(0, 7).Select(_ => new RawSocket(a.Session.LobbyId!)).ToList();
        Assertions.Check(Until([a], () => a.Session.Members.Count == 8), $"seven more join: eight members ({Describe(a)})");
        var ninth = LivePlayer("Ivy", 9);
        ninth.Session.Join(a.Session.Code!, ninth.Me);
        var closed = Until([a, ninth], () => ninth.Session.State == TogetherState.Closed, 10);
        Assertions.Check(closed && ninth.Session.Problem == $"The lobby is full: at most {LoopbackRelay.MaxMembers} players." && ninth.Session.You == 0,
            $"the ninth session: closed with 4001 before any welcome, told the lobby is full ({ninth.Session.Problem})");
        using var tenth = new RawSocket(a.Session.LobbyId!);
        Until([a], () => tenth.Closed != null);
        Settle([a]);
        Assertions.Check(tenth.Closed == "4001 lobby-full" && tenth.Texts.IsEmpty && a.Session.Members.Count == 8 && raws.All(raw => raw.Closed == null),
            $"a raw ninth: closed 4001 lobby-full, no frame; the eight stay ({tenth.Closed})");
        foreach (var raw in raws)
            raw.Dispose();
        Leave(a, ninth);
    }

    static void LiveRateLimit()
    {
        var (a, b) = (LivePlayer("Ada", 1), LivePlayer("Bea", 2));
        Player[] players = [a, b];
        Assertions.Check(JoinLive(players), $"two in a fresh lobby ({Describe(players)})");
        var errors = Errors(a);
        var ignored = b.Session.Ignored;
        for (var i = 0; i < 300; i++)
            a.Session.Send(new OtherPayload("sparkle"));
        var held = a.Session.Held;
        var watch = Stopwatch.StartNew();
        // A check of Ada's may be waiting behind them.
        var all = Until(players, () => b.Session.Ignored - ignored == 300 && a.Session.Held == 0, 20);
        Assertions.Check(all && held >= 150 && a.Session.Held == 0 && errors.Count == 0 && a.Session.Problem == null && a.Session.State == TogetherState.Joined,
            $"a 300-frame burst from a session: {held} held back by its own bucket, all 300 arrive in {watch.Elapsed.TotalSeconds:0.0} s, no rate-limited error " +
            $"({string.Join(",", errors)}; all {all}, held now {a.Session.Held}, {Describe(a)})");
        var bErrors = Errors(b);
        for (var i = 0; i < 300; i++)
            b.Wire!.SendData("x");
        var kicked = Until(players, () => b.Session.State == TogetherState.Closed && a.Session.Members.Count == 1, 10);
        Assertions.Check(kicked && bErrors.Count(code => code == "rate-limited") > LoopbackRelay.RateStrikes &&
                         b.Session.Problem == "The relay closed the connection: too many changes were sent too fast.",
            $"300 frames bursting past the bucket from under the session: rate-limited ({bErrors.Count}), then closed with 4003, said as such ({b.Session.Problem})");
        Assertions.Check(a.Session.State == TogetherState.Joined && a.Session.IsController && b.Session.State == TogetherState.Closed,
            $"the other hears it left and stays ({Describe(a)})");
        Leave(players);
    }

    static void LiveKeepAlive()
    {
        var (a, b) = (LivePlayer("Ada", 1), LivePlayer("Bea", 2));
        Player[] players = [a, b];
        Assertions.Check(JoinLive(players), $"two in a fresh lobby ({Describe(players)})");
        using var ghost = new RawSocket(a.Session.LobbyId!);
        Until(players, () => players.All(player => player.Session.Members.Count == 3));
        Settle(players, 1);
        var sent = (a.Wire!.Data, b.Wire!.Data);
        var watch = Stopwatch.StartNew();
        Console.WriteLine("Live relay: idling 80 s for the keep-alive.");
        Until(players, () => watch.Elapsed.TotalSeconds >= 80 || players.Any(player => player.Session.State != TogetherState.Joined) || ghost.Closed != null, 90);
        Assertions.Check(players.All(player => player.Session.State == TogetherState.Joined && player.Session.Members.Count == 3) && (a.Wire.Data, b.Wire.Data) == sent &&
                         ghost.Closed == null && watch.Elapsed.TotalSeconds >= 80,
            $"80 s idle: both sessions still joined having sent no frame but their pings; the silent member is still there, nothing having checked ({Describe(players)}; ghost {ghost.Closed})");
        var c = LivePlayer("Cid", 3);
        var entered = Enter(players, c);
        var purged = Until([a, b, c], () => ghost.Closed != null, 5);
        Assertions.Check(entered && purged && ghost.Closed == "4004 timed-out" && ghost.ClosedAfter >= 75,
            $"a join runs the check: the member silent for {ghost.ClosedAfter:0} s is closed with 4004 timed-out ({ghost.Closed})");
        Assertions.Check(c.Session.Members.Select(member => member.Id).SequenceEqual([1, 2, 4]) && a.Session.Members.Select(member => member.Id).SequenceEqual([1, 2, 4]) &&
                         b.Session.Members.Select(member => member.Id).SequenceEqual([1, 2, 4]) && a.Session.IsController,
            $"the newcomer's welcome lists the two that pinged and not the ghost; they hear it left ({Describe(a, b, c)})");
        Leave(a, b, c);
    }
}
