using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together's offline core (G1a, gpose-together-map sections 3.2, 3.3, 3.8 and 3.9): the lobby code and its keys against a vector worked out
/// apart (Node's crypto), the payload seal, the payload and relay frame codecs, the loopback relay's protocol, and two or three sessions over it on
/// the real gestures, edit stores and model transforms with the fixture's partial: hellos and the version check, the controller role, the locks,
/// a gesture streamed and applied on the other side through the load planning with no undo step and nothing sent back, ownership, controller-only
/// kinds, and an apply waiting while a gesture is open on the same actor.
/// </summary>
internal static partial class TogetherScenarios
{
    public static void Run()
    {
        Scenarios.Run(CodeRoundTrip);
        Scenarios.Run(CodeKnownAnswer);
        Scenarios.Run(PayloadSeal);
        Scenarios.Run(PayloadCodec);
        Scenarios.Run(RelayAddress);
        Scenarios.Run(RelayProtocol);
        Scenarios.Run(RelayLimits);
        Scenarios.Run(HellosAndVersions);
        Scenarios.Run(ControllerRole);
        Scenarios.Run(GhostGrantsControl);
        Scenarios.Run(LocksShow);
        Scenarios.Run(GestureStreams);
        Scenarios.Run(RealApplyNoEcho);
        Scenarios.Run(ModelStreams);
        Scenarios.Run(OwnershipDrops);
        Scenarios.Run(ControllerOnlyKinds);
        Scenarios.Run(ApplyWaitsForGesture);
        Scenarios.Run(FeedThrottleAndSplit);
        Scenarios.Run(CancelInWindow);
        Scenarios.Run(RateLimitHolds);
        Scenarios.Run(GPoseEndsMidGesture);
        Scenarios.Run(ApplyWaitsForSkeleton);
        Scenarios.Run(BadPoseTriedOn);
        Scenarios.Run(SameCharacterTwice);
        Scenarios.Run(ClaimMovesDropQueued);
        RunScene();
        RunStandIns();
        RunLooks();
        RunLive();
        RunActors();
        RunReconnect();
        RunLocks();
        RunFace();
        RunStatus();
        RunApply();
        RunAnim();
        RunChecks();
    }

    // Worked out with Node's crypto (hkdfSync, aes-256-gcm), not with this code: the code 00 01 .. 0f.
    const string VectorText = "000G40R40M30E209185GR38E1W";
    const string VectorLobbyId = "51481536d98570c9296940cd757de3f4";
    const string VectorKey = "48a77607298a18134d50967e03032d471ba033d872831f0d67f15cc3d0a65888";
    // {"v":1,"k":"lock","obj":"env","on":true} sealed with the nonce a0 a1 .. ab.
    const string VectorSealed = "oKGio6Slpqeoqaqrl5zaBUFDbtLxWamrfhvLUal/qH41OXJPLeJYIhdkcsOuhRl4GZYAR4yV8HrukwY1QnfQaGDIuGo=";

    static readonly byte[] VectorCode = [.. Enumerable.Range(0, 16).Select(i => (byte)i)];

    const long Epoch = 1_765_000_000_000;

    static void CodeRoundTrip()
    {
        var random = new Random(5);
        var all = true;
        for (var i = 0; i < 200; i++)
        {
            var code = new byte[16];
            random.NextBytes(code);
            var text = LobbyCode.Encode(code);
            var shown = LobbyCode.Display(code);
            all &= text.Length == 26 && shown.Length == 30 && LobbyCode.Parse(text) is { } back && back.SequenceEqual(code) &&
                   LobbyCode.Parse(shown) is { } back2 && back2.SequenceEqual(code) && LobbyCode.Parse(shown.ToLowerInvariant()) is { } back3 && back3.SequenceEqual(code);
        }
        Assertions.Check(all, "200 random codes: 26 characters, shown as 30 with dashes, read back from either and in lower case");
        var made = LobbyCode.New();
        Assertions.Check(made.Length == 16 && !made.SequenceEqual(LobbyCode.New()), "a new code is 16 random bytes");
        Assertions.Check(LobbyCode.Display(VectorCode) == "000G4-0R40M-30E20-9185G-R38E1W", "grouped 5-5-5-5-6");
        var typed = " ooog4 0r4om-3oe2o 9l85g r38eiw ";
        Assertions.Check(LobbyCode.Parse(typed) is { } lenient && lenient.SequenceEqual(VectorCode),
            "read leniently: spaces and dashes ignored, any case, O as 0, I and L as 1");
        Assertions.Check(LobbyCode.Parse(VectorText[..25]) == null && LobbyCode.Parse(VectorText + "0") == null && LobbyCode.Parse(VectorText[..25] + "U") == null &&
                         LobbyCode.Parse(null) == null && LobbyCode.Parse("") == null && LobbyCode.Parse(VectorText[..20] + "!" + VectorText[21..]) == null,
            "refused: 25 or 27 characters, U, a sign, nothing");
        Assertions.Check(LobbyCode.Parse(VectorText[..25] + "X") == null && LobbyCode.Parse(VectorText[..25] + "Z") == null &&
                         LobbyCode.Parse(VectorText[..25] + "Y") == null && LobbyCode.Parse(VectorText[..25] + "R") is { } padded && padded[15] == 0x0E,
            "the last character's two spare bits must be zero: X (11101), Y (11110) and Z (11111) refused, R (11000) read as ...110");
    }

    static void CodeKnownAnswer()
    {
        Assertions.Check(LobbyCode.Encode(VectorCode) == VectorText, $"the code 00..0f reads {VectorText}, as Node's base32 gives it");
        var keys = LobbyCode.Keys(VectorCode);
        Assertions.Check(keys.LobbyId == VectorLobbyId, $"HKDF-SHA256 lobby-id: {keys.LobbyId}");
        Assertions.Check(Convert.ToHexStringLower(keys.PayloadKey) == VectorKey, "HKDF-SHA256 payload-key: Node's 48a77607…");
        Assertions.Check(LobbyCode.Keys(LobbyCode.New()).LobbyId is { Length: 32 } id && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'),
            "a lobby id is 32 lowercase hex characters");
    }

    static void PayloadSeal()
    {
        using var crypto = new PayloadCrypto(Convert.FromHexString(VectorKey));
        Assertions.Check(crypto.Open(VectorSealed) is { } opened && Encoding.UTF8.GetString(opened) == """{"v":1,"k":"lock","obj":"env","on":true}""",
            "a payload Node sealed opens: nonce, ciphertext, tag, base64");
        var sealedText = crypto.Seal("hello"u8);
        var raw = Convert.FromBase64String(sealedText);
        Assertions.Check(raw.Length == 12 + 5 + 16 && crypto.Open(sealedText) is { } back && Encoding.UTF8.GetString(back) == "hello" && crypto.Seal("hello"u8) != sealedText,
            "a seal is 12 + n + 16 bytes, opens back, and a fresh nonce each time");
        raw[14] ^= 1;
        using var other = new PayloadCrypto(new byte[32]);
        Assertions.Check(crypto.Open(Convert.ToBase64String(raw)) == null && other.Open(sealedText) == null && crypto.Open("not base64!") == null && crypto.Open("AAAA") == null,
            "tampered, another key, not base64, too short: null, nothing thrown");
    }

    static void PayloadCodec()
    {
        var id = Guid.NewGuid();
        var bones = new Dictionary<string, MotionTransform>
        {
            [TogetherCodec.BoneKey(SkeletonSlot.Body, 0, "j_kosi")] = new(new Vector3(0.1f, 1.2f, -0.3f), Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f)), new Vector3(1, 1.1f, 0.9f)),
            [TogetherCodec.BoneKey(SkeletonSlot.MainHand, 1, "n_buki")] = MotionTransform.Identity,
        };
        var pose = TogetherCodec.Decode(TogetherCodec.Encode(new PosePayload(id, true, bones, true))) as PosePayload;
        Assertions.Check(pose != null && pose.Actor == id && pose.Full && pose.End && pose.Bones.Count == 2 &&
                         pose.Bones.All(bone => PoseFixture.Near(bone.Value, bones[bone.Key])), "a pose round-trips: id, flags, bones by slot/partial/bone");
        var json = Encoding.UTF8.GetString(TogetherCodec.Encode(new PosePayload(id, false, bones, false)));
        Assertions.Check(json.StartsWith("""{"v":1,"k":"pose","a":""", StringComparison.Ordinal) && json.Contains("\"0/0/j_kosi\":[", StringComparison.Ordinal) &&
                         json.Contains("\"1/1/n_buki\":[0,0,0,0,0,0,1,1,1,1]", StringComparison.Ordinal), "the wire shape: v, k, a, b keyed slot/partial/bone with 10 numbers");
        Assertions.Check(!json.Contains("more", StringComparison.Ordinal) &&
                         TogetherCodec.Decode(TogetherCodec.Encode(new PosePayload(id, true, bones, false, true))) is PosePayload { More: true, End: false },
            "more goes on the wire only when set, and round-trips");
        var file = TogetherCodec.ToPoseFile(bones);
        Assertions.Check(file.Bones.ContainsKey("j_kosi") && file.MainHand.ContainsKey("n_buki") && file.Bones.Count == 1, "a pose payload becomes a pose file by slot");
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f);
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new ModelPayload(id, new ActorTransform(new Vector3(100, 2, -40), turn, new Vector3(1.5f))))) is ModelPayload
                         { Value: var value } model && model.Actor == id && value.Position == new Vector3(100, 2, -40) && PoseFixture.Near(value.Rotation, turn),
            "a model transform round-trips");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new HelloPayload("0.1.0.0", "Some One", 73))) is HelloPayload { Plugin: "0.1.0.0", Name: "Some One", World: 73, Protocol: 1 },
            "a hello round-trips with protocol 1");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new LockPayload("env", true))) is LockPayload { Object: "env", On: true }, "a lock round-trips");
        Assertions.Check(TogetherCodec.Decode("""{"v":1,"k":"sparkle","x":1}"""u8) is OtherPayload { Kind: "sparkle" } && TogetherCodec.Decode("""{"v":1,"k":"light"}"""u8) == null,
            "an unknown kind is kept as such, to be ignored; a scene kind with nothing in it is refused (its codec: TogetherScenarios.Scene)");
        Assertions.Check(TogetherCodec.Decode("""{"v":2,"k":"pose"}"""u8) == null && TogetherCodec.Decode("not json"u8) == null &&
                         TogetherCodec.Decode("""{"v":1,"k":"model","a":"x"}"""u8) == null && TogetherCodec.Decode("""{"v":1,"k":"model","a":"00000000-0000-0000-0000-000000000001","p":[0,0,0],"r":[0,0,0,1],"s":[0,1,1]}"""u8) == null,
            "refused: version 2, not JSON, a model without a valid id or with a zero scale");
        Assertions.Check(TogetherCodec.Decode("""{"v":1,"k":"pose","a":"00000000-0000-0000-0000-000000000001","b":{"0/0/a":[1,2,3],"9/0/b":[0,0,0,0,0,0,1,1,1,1],"0/0/c":[0,0,0,0,0,0,0,1,1,1]}}"""u8)
                         is PosePayload { Bones: var read } && read.Count == 1 && read["0/0/c"].Rotation == Quaternion.Identity,
            "a short bone and an unknown slot are skipped; a rotation of no length reads as none");
        Assertions.Check(TogetherCodec.Decode("""{"v":1,"k":"pose","a":"00000000-0000-0000-0000-000000000001","b":{"0/0/a":[1001,0,0,0,0,0,1,1,1,1],"0/0/b":[0,0,0,0,0,0,1,1,-101,1],"0/0/c":[0,0,1e39,0,0,0,1,1,1,1],"0/0/d":[-999,0,0,0,0,0,1,100,1,1]}}"""u8)
                         is PosePayload { Bones: var bounded } && bounded.Keys.SequenceEqual(["0/0/d"]),
            "a bone placed past 1000, scaled past 100 or not finite is skipped; one within them is read");
        Assertions.Check(TogetherCodec.Decode("""{"v":1,"k":"model","a":"00000000-0000-0000-0000-000000000001","p":[0,0,0],"r":[0,0,0,1],"s":[101,1,1]}"""u8) == null &&
                         TogetherCodec.Decode("""{"v":1,"k":"model","a":"00000000-0000-0000-0000-000000000001","p":[5000,0,-3000],"r":[0,0,0,1],"s":[1,1,1]}"""u8) is ModelPayload,
            "a model scaled past 100 is refused; a world position far out is still a place");
    }

    static void RelayAddress()
    {
        const string id = VectorLobbyId;
        Assertions.Check(WebSocketTransport.LobbyUri("wss://relay.example.workers.dev", id)?.ToString() == $"wss://relay.example.workers.dev/v1/lobby/{id}" &&
                         WebSocketTransport.LobbyUri("https://relay.example.workers.dev/", id)?.ToString() == $"wss://relay.example.workers.dev/v1/lobby/{id}" &&
                         WebSocketTransport.LobbyUri("http://localhost:8787", id)?.ToString() == $"ws://localhost:8787/v1/lobby/{id}" &&
                         WebSocketTransport.LobbyUri(" wss://host/base ", id)?.ToString() == $"wss://host/base/v1/lobby/{id}",
            "the lobby's address: wss, https read as wss, a local http relay as ws, a base path kept");
        Assertions.Check(WebSocketTransport.LobbyUri("ftp://host", id) == null && WebSocketTransport.LobbyUri("relay", id) == null && WebSocketTransport.LobbyUri("", id) == null,
            "not a relay address: null");
        Assertions.Check(WebSocketTransport.LobbyUri("ws://127.0.0.1:8787", id) != null && WebSocketTransport.LobbyUri("ws://127.4.5.6", id) != null &&
                         WebSocketTransport.LobbyUri("ws://[::1]:8787", id) != null && WebSocketTransport.LobbyUri("ws://relay.example.net", id) == null &&
                         WebSocketTransport.LobbyUri("http://192.168.1.20:8787", id) == null,
            "ws and http only to a relay on this machine (localhost, 127.0.0.0/8, ::1), never across the network");
        Assertions.Check(WebSocketTransport.LobbyUri(Configuration.TogetherRelay, id)?.ToString() ==
                         $"wss://instantpose-together.instantpose-together-relay.workers.dev/v1/lobby/{id}",
            $"the fixed relay is the deployed Cloudflare one, over wss ({WebSocketTransport.LobbyUri(Configuration.TogetherRelay, id)})");
        var saved = System.Text.Json.JsonSerializer.Deserialize<Configuration>("{\"TogetherRelay\":\"wss://relay.example.net\"}");
        Assertions.Check(saved != null && !System.Text.Json.JsonSerializer.Serialize(saved).Contains("TogetherRelay", StringComparison.Ordinal),
            "a relay an earlier build saved is no longer read, and no longer saved");
    }

    /// <summary>A raw client of the loopback relay: what it received, in order.</summary>
    sealed class Raw
    {
        public readonly ITransport Transport;
        public readonly List<RelayFrame> Frames = [];
        public string? Closed;

        public Raw(LoopbackRelay relay, string lobbyId)
        {
            Transport = relay.Connect(lobbyId);
            Transport.Received += Frames.Add;
            Transport.Closed += reason => Closed = reason;
            Transport.Connect();
            Transport.Pump();
        }

        public List<RelayFrame> Take()
        {
            Transport.Pump();
            var taken = Frames.ToList();
            Frames.Clear();
            return taken;
        }
    }

    static void RelayProtocol()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Raw(relay, VectorLobbyId);
        var welcome = a.Frames.Single();
        Assertions.Check(welcome is { Kind: RelayFrameKind.Welcome, Id: 1, Controller: 1 } && welcome.Members!.Single() == new RelayMember(1, 1) && welcome.Seq >= Epoch * 1000,
            "the first member: welcome, id 1, in the members, the controller; seq about Date.now() * 1000, past an int");
        a.Frames.Clear();
        var b = new Raw(relay, VectorLobbyId);
        var bWelcome = b.Take().Single();
        var joined = a.Take().Single();
        Assertions.Check(bWelcome.Id == 2 && bWelcome.Members!.Select(member => member.Id).SequenceEqual([1, 2]) && bWelcome.Controller == 1 &&
                         joined is { Kind: RelayFrameKind.Joined, Id: 2, Order: 2 } && joined.Seq == bWelcome.Seq,
            "the second: welcome with both members by order, the controller kept; the first hears joined, with the welcome's seq");
        var c = new Raw(relay, VectorLobbyId);
        c.Take();
        a.Take();
        b.Take();
        b.Transport.SendData("abc");
        var aData = a.Take().Single();
        var cData = c.Take().Single();
        Assertions.Check(aData is { Kind: RelayFrameKind.Data, Id: 2, Payload: "abc" } && cData.Seq == aData.Seq &&
                         b.Take() is [{ Kind: RelayFrameKind.Ack } ack] && ack.Seq == aData.Seq,
            "data goes to every other member, stamped with its sender, one seq for every copy; its sender hears only an ack with that seq");
        a.Transport.SendData("only", 3);
        var only = c.Take().Single();
        Assertions.Check(only is { Id: 1, Payload: "only" } && b.Take().Count == 0 && a.Take() is [{ Kind: RelayFrameKind.Ack } toAck] && toAck.Seq == only.Seq,
            "data with to goes to that one member only, acked to its sender with the same seq");
        a.Transport.SendData("me", 1);
        a.Transport.SendData("nobody", 9);
        Assertions.Check(a.Take() is [{ Kind: RelayFrameKind.Error, Code: "no-such-member" }, { Code: "no-such-member" } second] && second.Seq > 0,
            "data to yourself or a member not there: no-such-member, with a seq");
        a.Transport.SendData("refd", null, 7);
        a.Transport.SendData("refd", 9, 8);
        b.Take();
        a.Transport.SendControl(ControlOp.Give, 42);
        var refs = a.Take();
        Assertions.Check(refs is [{ Kind: RelayFrameKind.Ack, Ref: 7 }, { Kind: RelayFrameKind.Error, Code: "no-such-member", Ref: 8 }, { Kind: RelayFrameKind.Error, Ref: 0 }] &&
                         c.Take().Single().Seq == refs[0].Seq,
            "a data frame's ref comes back on its ack and its error; a control frame's error has none");
        Assertions.Check(RelayFrames.DataRef("""{"t":"data","ref":9}""") == 9 && RelayFrames.DataRef("""{"t":"control","op":"give","ref":9}""") == 0,
            "data that can't be read (no p) with a good ref: its bad-frame carries the ref; a control frame's never");
        foreach (var bad in new[] { "0", "-1", "1.5", "\"1\"", "null", "true", "9007199254740992" })
            Assertions.Check(RelayFrames.ReadClient($$"""{"t":"data","p":"x","ref":{{bad}}}""") == null && RelayFrames.DataRef($$"""{"t":"data","p":"x","ref":{{bad}}}""") == 0,
                $"a ref of {bad}: bad-frame, no ref echoed");
        Assertions.Check(RelayFrames.ReadClient("""{"t":"data","p":"x","ref":9007199254740991}""") is { Ref: 9_007_199_254_740_991 } &&
                         RelayFrames.ReadClient("""{"t":"data","p":"x"}""") is { Ref: 0 } &&
                         RelayFrames.Read(RelayFrames.Write(new RelayFrame(RelayFrameKind.Ack, 5, Ref: 3))) is { Kind: RelayFrameKind.Ack, Seq: 5, Ref: 3 } &&
                         RelayFrames.Write(new RelayFrame(RelayFrameKind.Ack, 5, Ref: 3)) == """{"t":"ack","ref":3,"seq":5}""" &&
                         RelayFrames.Write(new RelayFrame(RelayFrameKind.Error, 6, Code: "too-large", Message: "m", Ref: 4)) == """{"t":"error","code":"too-large","message":"m","ref":4,"seq":6}""" &&
                         RelayFrames.Write(new RelayFrame(RelayFrameKind.Error, 6, Code: "bad-frame", Message: "m")) == """{"t":"error","code":"bad-frame","message":"m","seq":6}""" &&
                         RelayFrames.Data("p", 2, 11) == """{"t":"data","ref":11,"p":"p","to":2}""",
            "refs on the wire: up to 2^53 - 1, none when left out; the ack and error shapes, a data frame's");
        Assertions.Check(RelayFrames.Data("a+b/c=") == """{"t":"data","p":"a+b/c="}""" &&
                         RelayFrames.PrefixRef(RelayFrames.Data(new string('A', 100_000), 3, 12)) == 12 && RelayFrames.PrefixRef("""{"t":"data","p":"x","ref":5}""") == 5 &&
                         RelayFrames.PrefixRef("{\"t\":\"data\",\"p\":\"" + new string('A', 80) + "\",\"ref\":5}") == 0 && RelayFrames.PrefixRef("""{"t":"control","ref":5}""") == 0 &&
                         RelayFrames.PrefixRef("""{"t":"data","ref":0,"p":"x"}""") == 0,
            "a data frame's base64 written as it is (+ not escaped); a refused frame's ref read from its first 64 characters only, as the relay does");
        b.Transport.SendControl(ControlOp.Answer, 3, true);
        b.Transport.SendControl(ControlOp.Give, 9);
        Assertions.Check(b.Take() is [{ Code: "not-controller" }, { Code: "not-controller" }], "an answer or a give from a non-controller: not-controller first");
        a.Transport.SendControl(ControlOp.Answer, 2, true);
        a.Transport.SendControl(ControlOp.Give, 9);
        Assertions.Check(a.Take() is [{ Code: "bad-frame" }, { Code: "no-such-member" }], "the controller: an answer with no request open is bad-frame, a give to no one no-such-member");
        a.Transport.SendControl(ControlOp.Request);
        a.Transport.SendControl(ControlOp.Give, 1);
        Assertions.Check(a.Take().Count == 0 && b.Take().Count == 0, "the controller asking, or giving to itself: nothing");
        b.Transport.SendControl(ControlOp.Request);
        b.Transport.SendControl(ControlOp.Request);
        Assertions.Check(a.Take() is [{ Kind: RelayFrameKind.ControlRequest, Id: 2 }, { Kind: RelayFrameKind.ControlRequest, Id: 2 }] && c.Take().Count == 0,
            "a request goes to the controller only, a repeated one again");
        a.Transport.SendControl(ControlOp.Answer, 2, false);
        Assertions.Check(b.Take().Single() is { Kind: RelayFrameKind.ControlDeclined, Id: 1 } && a.Take().Count == 0, "declined: the asker hears control-declined by the controller");
        c.Transport.SendControl(ControlOp.Request);
        a.Take();
        a.Transport.SendControl(ControlOp.Answer, 3, true);
        Assertions.Check(new[] { a, b, c }.All(raw => raw.Take().Single() is { Kind: RelayFrameKind.Controller, Id: 3 }), "accepted: every member hears the role went to 3");
        b.Transport.SendControl(ControlOp.Request);
        c.Take();
        c.Transport.SendControl(ControlOp.Give, 1);
        new[] { a, b, c }.ToList().ForEach(raw => raw.Take());
        a.Transport.SendControl(ControlOp.Answer, 2, true);
        Assertions.Check(a.Take() is [{ Code: "bad-frame" }], "a request made to the last controller is gone once the role moved");
        b.Transport.Close();
        var aLeft = a.Take();
        Assertions.Check(aLeft is [{ Kind: RelayFrameKind.Left, Id: 2 }] && c.Take() is [{ Kind: RelayFrameKind.Left, Id: 2 }], "a member leaving: the others hear left");
        a.Transport.Close();
        Assertions.Check(c.Take() is [{ Kind: RelayFrameKind.Left, Id: 1 }, { Kind: RelayFrameKind.Controller, Id: 3 }], "the controller leaving: the role to the earliest member left");
        var d = new Raw(relay, VectorLobbyId);
        Assertions.Check(d.Frames.Single() is { Kind: RelayFrameKind.Welcome, Id: 4, Controller: 3 } welcome4 && welcome4.Members!.Select(member => member.Id).SequenceEqual([3, 4]),
            "ids come from the lobby's counter, never reused");
        var seqs = new List<long>();
        c.Take();
        for (var i = 0; i < 5; i++)
        {
            d.Transport.SendData($"{i}");
            seqs.Add(c.Take().Single().Seq);
        }
        Assertions.Check(seqs.Zip(seqs.Skip(1)).All(pair => pair.Second > pair.First), "seq only grows within a lobby, the clock standing still");
        c.Transport.Close();
        d.Transport.Close();
        Assertions.Check(relay.LobbyCount == 0, "the last member gone: the lobby is forgotten");
    }

    static void RelayLimits()
    {
        var relay = new LoopbackRelay(() => Epoch);
        Assertions.Check(new Raw(relay, "ABC").Closed is { } refused && refused.Contains("400") && relay.LobbyCount == 0, "a lobby id that isn't 32 lowercase hex: refused, 400");
        var members = Enumerable.Range(0, 8).Select(_ => new Raw(relay, VectorLobbyId)).ToList();
        var ninth = new Raw(relay, VectorLobbyId);
        Assertions.Check(members.All(member => member.Closed == null) && ninth.Closed is { } full && full.Contains("4001 lobby-full") && ninth.Frames.Count == 0,
            "eight members join; the ninth is closed with 4001 lobby-full, no welcome");
        members[0].Take();
        members[0].Transport.SendData(new string('x', RelayFrames.MaxFrameBytes));
        Assertions.Check(members[0].Take() is [{ Code: "too-large" }] && members[1].Take().All(frame => frame.Kind != RelayFrameKind.Data), "a frame over 64 KB: too-large, sent to no one");
        Assertions.Check(RelayFrames.ReadClient("{not json") == null && RelayFrames.ReadClient("""{"t":"control","op":"answer","to":2}""") == null &&
                         RelayFrames.ReadClient("""{"t":"control","op":"give"}""") == null && RelayFrames.ReadClient("""{"t":"data"}""") == null &&
                         RelayFrames.ReadClient("""{"t":"data","p":"x","to":"2"}""") == null, "frames the relay calls bad-frame: not JSON, an answer without accept, a give without to, data without p, a to that isn't a number");
        Assertions.Check(RelayFrames.ReadClient("""{"t":"data","p":"x","to":0}""") == null && RelayFrames.ReadClient("""{"t":"data","p":"x","to":-2}""") == null &&
                         RelayFrames.ReadClient("""{"t":"data","p":"x","to":null}""") == null && RelayFrames.ReadClient("""{"t":"control","op":"give","to":0}""") == null &&
                         RelayFrames.ReadClient("""{"t":"control","op":"answer","to":-1,"accept":true}""") == null,
            "a to of 0, below 0 or null: bad-frame, as lobby.ts's isId");
        Assertions.Check(RelayFrames.ReadClient("""{"t":"control","op":"request","to":"x","accept":"yes","extra":[1]}""") is { Op: ControlOp.Request, To: null },
            "a request reads nothing but its op: extra fields, a bad to, ignored");
        foreach (var craft in new[] { """{"t":"\ud800","seq":1}""", """{"t":"data","from":1,"p":"\ud800","seq":1}""", """{"t":"error","code":"\ud800","seq":1}""" })
            Assertions.Check(RelayFrames.Read(craft) == null && RelayFrames.ReadClient(craft) == null && RelayFrames.DataRef(craft) == 0,
                $"text that isn't Unicode: {craft} read on neither side");
        members[0].Transport.SendData("ok");
        Assertions.Check(RelayFrames.Read("""{"t":"welcome","you":1,"members":[{"id":1,"order":1}],"controller":1,"seq":1800000000000000}""") is { Seq: 1_800_000_000_000_000 } &&
                         RelayFrames.Read("""{"t":"future","seq":1}""") == null && RelayFrames.Read("pong") == null, "a client reads a seq of 1.8e15; an unknown frame type is skipped");
        foreach (var member in members)
            member.Transport.Close();

        var limited = new LoopbackRelay(() => Epoch, rateLimit: true);
        var (fast, other) = (new Raw(limited, VectorLobbyId), new Raw(limited, VectorLobbyId));
        fast.Take();
        for (var i = 0; i < LoopbackRelay.RateBurst + 5; i++)
            fast.Transport.SendData($"{i}");
        Assertions.Check(other.Take().Count(frame => frame.Kind == RelayFrameKind.Data) == LoopbackRelay.RateBurst &&
                         fast.Take().Count(frame => frame.Code == "rate-limited") == 5 && fast.Closed == null,
            "the relay's bucket, the clock standing still: 120 frames go, the next 5 are dropped as rate-limited");
        for (var i = 0; i < LoopbackRelay.RateStrikes - 4; i++)
            fast.Transport.SendData("more");
        fast.Transport.Pump();
        Assertions.Check(fast.Closed is { } kicked && kicked.Contains($"{LoopbackRelay.RateLimited} rate-limited") && other.Take().Any(frame => frame.Kind == RelayFrameKind.Left),
            "more than 10 rate-limited frames in 10 s: closed with 4003, the others told it left");
        other.Transport.Close();
    }

    // ---- Sessions ----

    sealed class Counting(ITransport inner, Func<string, string?> kindOf) : ITransport
    {
        /// <summary>The data frames sent, the members' checks (TogetherSession.Checks.cs) counted on their own.</summary>
        public int Data, Checks;

        /// <summary>
        /// By a payload's kind: the frames sent to this player that are dropped as they arrive (their seq is heard, as the connection itself loses
        /// nothing), and those of theirs the relay refuses for now.
        /// </summary>
        public Func<string, bool>? Miss, Refuse;

        /// <summary>The relay's transport under it (for <see cref="LoopbackRelay.Drop"/>).</summary>
        public ITransport Inner => inner;

        private Action<RelayFrame>? received;
        private readonly Queue<RelayFrame> refused = [];

        public event Action<RelayFrame>? Received
        {
            add
            {
                if (received == null)
                    inner.Received += Hear;
                received += value;
            }
            remove
            {
                received -= value;
                if (received == null)
                    inner.Received -= Hear;
            }
        }

        private void Hear(RelayFrame frame)
        {
            var missed = Miss != null && frame.Kind == RelayFrameKind.Data && kindOf(frame.Payload!) is { } kind && Miss(kind);
            received?.Invoke(missed ? frame with { Payload = "" } : frame);
        }

        public event Action<string>? Closed
        {
            add => inner.Closed += value;
            remove => inner.Closed -= value;
        }

        public bool IsOpen => inner.IsOpen;

        public void Connect() => inner.Connect();

        /// <summary>How many of the next data frames are lost on the way to the relay (never stamped, sent on or acked).</summary>
        public int LoseNext;

        public void SendData(string payload, int? to = null, long reference = 0)
        {
            var kind = kindOf(payload);
            if (kind == "check")
                Checks++;
            else
                Data++;
            if (LoseNext > 0 && kind != "check")
            {
                LoseNext--;
                return;
            }
            if (Refuse != null && kind != null && Refuse(kind))
            {
                refused.Enqueue(new RelayFrame(RelayFrameKind.Error, Code: "rate-limited", Message: "too many", Ref: reference));
                return;
            }
            inner.SendData(payload, to, reference);
        }

        /// <summary>The requests for the role sent.</summary>
        public int Requests;

        public void SendControl(ControlOp op, int? to = null, bool? accept = null)
        {
            if (op == ControlOp.Request)
                Requests++;
            inner.SendControl(op, to, accept);
        }

        /// <summary>While set, what the relay sent stays queued, unread: frames in flight toward this player.</summary>
        public bool Paused;

        public void Pump()
        {
            if (Paused)
                return;
            inner.Pump();
            while (refused.TryDequeue(out var frame))
                received?.Invoke(frame);
        }

        public void Close() => inner.Close();

        public void Dispose() => inner.Dispose();
    }

    sealed class Resolver : IActorResolver
    {
        public readonly Dictionary<(string, uint), int> Map = [];

        public int? Resolve(string name, uint world) => Map.TryGetValue((name, world), out var index) ? index : null;
    }

    sealed class Game(Player player) : ITogetherGame
    {
        public readonly HashSet<int> Owns = [You];
        public Func<int, IReadOnlyDictionary<string, MotionTransform>?>? Pose;

        /// <summary>The stand-ins, never owned (as <c>TogetherGame</c> excludes them), when set.</summary>
        public Func<int, bool>? StandIn;

        public bool Owned(int objectIndex) => Owns.Contains(objectIndex) && StandIn?.Invoke(objectIndex) != true;

        public IEnumerable<int> OwnedActors => Owns.Where(Owned).ToArray();

        public IReadOnlyDictionary<string, MotionTransform>? FullPose(int objectIndex) =>
            Pose != null ? Pose(objectIndex) : TogetherCodec.FromCaptures(player.Captures, [Key(objectIndex)]);

        public ActorTransform? Place = Origin;

        public ActorTransform? ModelNow(int objectIndex) => player.Transforms.Get(objectIndex)?.Value ?? Place;

        // The statuses ours the game shows, as TogetherGame reads them; none without a status game.
        public IReadOnlyList<ushort> Statuses(int objectIndex) =>
            player.Statuses != null && player.StatusGame!.At(objectIndex) is { } actor
                ? [.. player.Statuses.Ours(actor).Where(own => own.Seen).Select(own => own.Id)]
                : [];

        public int StatusVersion => player.Statuses?.Version ?? 0;

        /// <summary>What the Animation window plays on each actor, when set (animation sync); nothing otherwise.</summary>
        public Func<int, TogetherAnimation?>? Anim;

        /// <summary>The actors GPose's motion freeze holds, even if the local player still has a clip.</summary>
        public readonly HashSet<int> MotionFrozen = [];

        public bool Still(int objectIndex) => MotionFrozen.Contains(objectIndex);

        public TogetherAnimation? Animation(int objectIndex) => Anim?.Invoke(objectIndex);

        public IReadOnlyDictionary<string, BoneOffset> Offsets(int objectIndex)
        {
            var offsets = new Dictionary<string, BoneOffset>(StringComparer.Ordinal);
            foreach (var edit in EditStore.ActorEdits(player.Store.Snapshot, objectIndex))
                offsets[TogetherCodec.BoneKey(edit.Key.Slot, edit.Key.Partial, edit.Key.Bone)] = edit.Offset;
            return offsets;
        }
    }

    sealed class Recorder : IRemoteApplyTarget
    {
        public readonly List<(int Index, PoseFile Pose)> Poses = [];
        public readonly List<(int Index, ActorTransform Value)> Models = [];
        public ApplyResult Result = ApplyResult.Applied;

        public ApplyResult ApplyPose(int objectIndex, PoseFile pose)
        {
            if (Result == ApplyResult.Applied)
                Poses.Add((objectIndex, pose));
            return Result;
        }

        public ApplyResult ApplyModel(int objectIndex, ActorTransform value)
        {
            if (Result == ApplyResult.Applied)
                Models.Add((objectIndex, value));
            return Result;
        }
    }

    static readonly ImmutableArray<BoneCategory> Categories = BoneCategories.Load();

    /// <summary>
    /// The IPC's game side with its real load planning, as <c>PoseIpc.PlanLoad</c> makes it: the body's partial, <see cref="ImportChoice.Plan"/>
    /// for the file on the actor's skeleton with no selection and no weapon out, <see cref="ImportChoice.Target"/> for each partial, and the face
    /// bones it writes. <see cref="NoSkeleton"/> answers as for an actor whose body isn't there yet; <see cref="Poison"/> builds a target that
    /// isn't finite.
    /// </summary>
    sealed class PoseGame(Player player) : IPoseApiGame
    {
        public int Plans;
        public ImportOptions? Options;
        public bool NoSkeleton, Poison;

        public bool Ready => true;

        public bool InGPose => true;

        public bool Tracked(int objectIndex) => objectIndex is You or Other;

        /// <summary>What holds changes back, as <c>PoseIpc</c> reads it from the posing window and the scene loader.</summary>
        public PoseBusy State;

        public string? Busy => State.Any;

        public string? BusyOn(int objectIndex) => State.On(objectIndex);

        public bool Copied(int objectIndex) => true;

        public string? PoseJson(int objectIndex, out string? problem)
        {
            problem = "not here";
            return null;
        }

        public PoseLoadPlan? PlanLoad(int objectIndex, PoseFile pose, ImportOptions options, out string? problem)
        {
            problem = null;
            Plans++;
            Options = options;
            if (NoSkeleton)
            {
                problem = "The actor has no skeleton to pose.";
                return null;
            }
            var plan = ImportChoice.Plan(ImportSource.Of(pose, "IPC"), options, player.Skeleton, [], Categories, _ => null, true);
            return new PoseLoadPlan([Key(objectIndex)], (key, partial, current) =>
            {
                var target = ImportChoice.Target(plan, key.Slot, partial, current);
                if (Poison)
                    target[PoseFixture.Hand] = target[PoseFixture.Hand] with { Position = new Vector3(float.NaN) };
                return target;
            }, ExpressionSliders.ImportWrites(plan, player.Skeleton));
        }

        public ActorTransform? ModelNow(int objectIndex) => player.Transforms.Get(objectIndex)?.Value ?? Origin;

        public bool SetModel(int objectIndex, ActorTransform value) => player.Transforms.Set(objectIndex, Origin, value);
    }

    const int You = GPoseIndices.First, Other = 202;

    static readonly ActorTransform Origin = new(new Vector3(10, 0, 10), Quaternion.Identity, Vector3.One);

    static PartialKey Key(int objectIndex) => new(objectIndex, SkeletonSlot.Body, 0);

    /// <summary>
    /// One player: their own character at 201 and, at 202, the stand-in for the other player's character (each client froze another animation
    /// frame, so each has its own base pose), the real posing core, and a session on the loopback relay.
    /// </summary>
    sealed class Player
    {
        public long Now = 1000;
        public readonly EditStore Store = new();
        public readonly PoseCaptures Captures = new();
        public readonly ActorTransforms Transforms = new();
        public readonly PoseHistory History;
        public readonly PoseGestures Gestures;
        public readonly PartialSkeleton Partial = PoseFixture.Partial();
        public readonly Skeleton Skeleton = new();
        public readonly int Seed;
        public readonly List<string> Logs = [];
        public readonly Dictionary<int, MotionTransform[]> Bases;
        public readonly Game Game;
        public readonly Resolver Resolver = new();
        public readonly SyncIds Ids;
        public readonly ChangeFeed Feed;
        public readonly Recorder Recorder = new();
        public readonly PoseGame? PoseGame;
        public readonly RemoteApply Apply;
        public readonly TogetherSession Session;
        public readonly TogetherIdentity Me;
        public readonly SceneRig? Scene;
        public readonly StandIns? StandIns;
        public readonly RemoteActors? Actors;
        public readonly StatusFake? StatusGame;
        public readonly ActorStatuses? Statuses;
        public readonly AnimTarget AnimTarget = new();
        public readonly RemoteAnims? Anims;
        public Counting? Wire;

        public Player(LoopbackRelay relay, string name, int seed, string plugin = "0.1.0.0", bool realApply = false, bool scene = false,
            IStandInGame? standIns = null, IRemoteActorGame? actors = null, Func<CharaFile?>? look = null, Func<bool>? away = null, bool statuses = false,
            bool anims = true)
            : this(relay.Connect, name, seed, plugin, realApply, scene: scene, standIns: standIns, actors: actors, look: look, away: away, statuses: statuses,
                anims: anims)
        {
        }

        /// <summary>
        /// A player on any relay; <paramref name="clock"/> for the session and the feed instead of <see cref="Now"/> (the live relay's real time);
        /// with <paramref name="scene"/>, a scene sync on its own lists (<see cref="SceneRig"/>); with <paramref name="standIns"/>, the other
        /// members' characters resolve to stand-ins on that game (G3), reconciled before each session tick, never owned; with <paramref name="actors"/>
        /// (and a scene), the members' spawns are made on that game and yours sync (G4b), stepped before each session tick, never owned; with
        /// <paramref name="look"/>, your own look read from it and sent (<see cref="LookFeed"/>; withdrawn while <paramref name="away"/>), and the members' looks put on your stand-ins;
        /// with <paramref name="statuses"/>, status effects on a fake status game at 201 and 202, synced as in game (<see cref="StatusSync"/>);
        /// with <paramref name="anims"/> (the default), the others' Animation window clips play on <see cref="AnimTarget"/>, as the plugin wires it.
        /// </summary>
        public Player(Func<string, ITransport> connect, string name, int seed, string plugin = "0.1.0.0", bool realApply = false, Func<long>? clock = null,
            bool scene = false, IStandInGame? standIns = null, IRemoteActorGame? actors = null, Func<CharaFile?>? look = null, Func<bool>? away = null,
            bool statuses = false, bool anims = true)
        {
            clock ??= () => Now;
            Me = new TogetherIdentity(plugin, name, 40);
            Seed = seed;
            Skeleton.Set(Partial);
            Skeleton.Link();
            History = new PoseHistory(Transforms);
            Gestures = new PoseGestures(Store, History, Captures, Transforms);
            Bases = new() { [You] = PoseFixture.Model(PoseFixture.Locals(seed)), [Other] = PoseFixture.Model(PoseFixture.Locals(seed + 100)) };
            Game = new Game(this);
            if (standIns != null)
            {
                StandIns = new StandIns(standIns, clock, Logs.Add);
                Game.StandIn = StandIns.IsStandIn;
            }
            Ids = new SyncIds(StandIns ?? (IActorResolver)Resolver);
            if (actors != null)
            {
                var remote = Actors = new RemoteActors(actors, Ids.IdOf, clock, Logs.Add, () => Ids.Character is { } me ? new ActorMaker(me.Name, me.World) : null);
                Ids.Remote = remote;
                var stands = StandIns;
                Game.StandIn = index => stands?.IsStandIn(index) == true || remote.IsRemote(index);
            }
            Feed = new ChangeFeed(Gestures, Transforms, Captures, Game, Ids, clock);
            if (realApply)
                PoseGame = new PoseGame(this);
            StatusSync? statusSync = null;
            if (statuses)
            {
                var statusGame = StatusGame = new StatusFake();
                Statuses = new ActorStatuses(statusGame, Logs.Add);
                statusSync = new StatusSync(new ActorStatusesTarget(Statuses, statusGame.At), Ids, clock, Logs.Add);
            }
            Apply = new RemoteApply(PoseGame != null ? new PoseApiRemoteTarget(PoseGame, Gestures) : Recorder, Ids, Feed, Logs.Add, statusSync, clock);
            if (StandIns != null)
                StandIns.FrozeLate += (name, world) => Apply.Reapply(SyncIds.CharacterId(name, world));
            if (StandIns != null && statusSync != null)
                StandIns.GivingBack += statusSync.Release;
            if (Actors != null)
                Actors.BodyLate += Apply.Reapply;
            if (scene)
                Scene = new SceneRig(Ids, clock, Logs.Add, Actors, Game.Owned, StandIns != null ? StandIns.Keeps : null);
            if (look != null)
                Looks = new LookFeed(look, away ?? (() => false), clock, Logs.Add);
            if (anims)
            {
                var playing = Anims = new RemoteAnims(AnimTarget, Ids, Apply, clock, Logs.Add);
                Apply.Hold = playing.Holds;
                if (StandIns != null)
                    StandIns.Animating = playing.Animating;
                if (Actors != null)
                    Actors.Animating = playing.Animating;
            }
            Session = new TogetherSession(lobbyId => Wire = new Counting(connect(lobbyId), KindOf), Ids, Feed, Apply, clock, Scene?.Sync, looks: Looks, anims: Anims);
            if (StandIns != null)
                Session.LookReceived += StandIns.Look;
        }

        public readonly LookFeed? Looks;

        // The lobby's key, by the code it is for.
        private (string Code, PayloadCrypto Crypto)? opener;

        /// <summary>The kind of a sealed payload of the session's lobby, by its name (a scene object's: light, prop, camera, actor; a whole state's: state).</summary>
        private string? KindOf(string payload)
        {
            if (Session.Code is not { } code)
                return null;
            if (opener?.Code != code)
                opener = (code, new PayloadCrypto(LobbyCode.Keys(LobbyCode.Parse(code)!).PayloadKey));
            return opener.Value.Crypto.Open(payload) is not { } plain ? null : TogetherCodec.Decode(plain) is StatePayload ? "state" : TogetherCodec.Decode(plain)?.Kind;
        }

        public Guid Character => SyncIds.CharacterId(Me.Name, Me.World);

        /// <summary>
        /// Shows <paramref name="other"/>'s character at 202: the same body (its bones' lengths and scales), frozen on another animation frame
        /// (its own turns).
        /// </summary>
        public void Sees(Player other)
        {
            Resolver.Map[(other.Me.Name, other.Me.World)] = Other;
            var body = PoseFixture.Locals(other.Seed);
            var frame = PoseFixture.Locals(Seed + 100);
            Bases[Other] = PoseFixture.Model([.. body.Select((bone, b) => bone with { Rotation = frame[b].Rotation })]);
        }

        /// <summary>One writer frame of both partials.</summary>
        public void Frame()
        {
            Captures.Frame++;
            foreach (var (objectIndex, basePose) in Bases)
            {
                var key = Key(objectIndex);
                var capture = Captures.For(key, Partial);
                basePose.CopyTo(capture.Base, 0);
                OffsetConverter.Apply(Partial, basePose, PoseFixture.Stored(Store, key, Partial)).CopyTo(capture.Final, 0);
                capture.Frame = Captures.Frame;
            }
        }

        public MotionTransform[] Final(int objectIndex) => (MotionTransform[])Captures.Latest(Key(objectIndex))!.Final.Clone();

        public bool TurnHand(float radians) => Gestures.Update(current =>
        {
            var target = (MotionTransform[])current.Clone();
            target[PoseFixture.Hand] = target[PoseFixture.Hand] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, radians) * target[PoseFixture.Hand].Rotation };
            return target;
        });
    }

    /// <summary>
    /// <paramref name="rounds"/> ticks of every player, 100 ms apart, each followed by a writer frame, as in game (the framework's update runs
    /// before the frame's write); a scene's bone links step after the session, as PoseSession's update steps them.
    /// </summary>
    static void Tick(Player[] players, int rounds = 3)
    {
        for (var round = 0; round < rounds; round++)
            foreach (var player in players)
            {
                player.Now += 100;
                player.StandIns?.Tick(player.Session);
                player.Actors?.Tick(player.Session.InLobby);
                player.Session.Tick();
                player.Scene?.Links.Step();
                player.Statuses?.Step();
                player.Frame();
            }
    }

    /// <summary>A lobby made by the first player, the others joining in order, everyone ticked till the hellos are through.</summary>
    static Player[] Lobby(LoopbackRelay relay, params Player[] players)
    {
        var code = players[0].Session.Create(players[0].Me);
        Tick(players[..1], 1);
        foreach (var player in players[1..])
        {
            player.Session.Join(code, player.Me);
            Tick(players, 2);
        }
        Tick(players);
        return players;
    }

    static void HellosAndVersions()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada Ace", 1), new Player(relay, "Bea Bee", 2));
        var players = Lobby(relay, a, b);
        Assertions.Check(a.Session.State == TogetherState.Joined && b.Session.State == TogetherState.Joined && a.Session.LobbyId == b.Session.LobbyId &&
                         a.Session.Code == b.Session.Code, "both joined the same lobby by its code");
        Assertions.Check(a.Session.Members.Select(member => member.Hello?.Name).SequenceEqual(["Ada Ace", "Bea Bee"]) &&
                         b.Session.Members.Select(member => member.Hello?.Name).SequenceEqual(["Ada Ace", "Bea Bee"]) && a.Session.Members.All(member => member.Hello!.World == 40),
            "each sees both members' hellos, by join order");
        Assertions.Check(a.Session.Ids.Owner(b.Character) == b.Session.You && b.Session.Ids.Owner(a.Character) == a.Session.You && a.Session.Problem == null,
            "each member's character id is theirs from the hello alone");

        var c = new Player(relay, "Cid Old", 3, plugin: "0.0.9.0");
        c.Session.Join(a.Session.Code!, c.Me);
        Tick([a, b, c]);
        Assertions.Check(c.Session.State == TogetherState.Closed && c.Session.Problem is { } why && why.Contains("0.1.0.0") && why.Contains("0.0.9.0") && why.Contains("same version"),
            $"the newcomer with another version leaves, saying why: {c.Session.Problem}");
        Assertions.Check(a.Session.Problem is { } seen && seen.Contains("Cid Old") && a.Session.Members.Count == 2 && b.Session.Members.Count == 2,
            "the members already there say it too, and the newcomer is gone from their lists");
        Assertions.Check(!b.Session.Join("not a code", b.Me) && b.Session.Problem!.Contains("isn't a lobby code") && b.Session.State == TogetherState.Joined,
            "a mistyped code is refused before anything is left or sent");
        a.Session.Leave();
        Tick(players);
        Assertions.Check(a.Session.State == TogetherState.Idle && a.Session.Code == null && b.Session.Members.Count == 1 && b.Session.IsController,
            "a leave: back to idle; the other is alone and holds the role");
        b.Session.Leave();
        Assertions.Check(relay.LobbyCount == 0, "both gone: no lobby left");
    }

    static void ControllerRole()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b, c) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2), new Player(relay, "Cid", 3));
        var players = Lobby(relay, a, b, c);
        Assertions.Check(players.All(player => player.Session.Controller == a.Session.You && player.Session.Host == a.Session.You) && a.Session.IsController &&
                         !b.Session.IsController, "the lobby's creator is its host and holds the role, as everyone sees");
        b.Session.RequestControl();
        b.Session.RequestControl();
        Assertions.Check(b.Session.Asking, "the asker shows asking");
        Tick(players);
        Assertions.Check(players.All(player => player.Session.Controller == b.Session.You) && b.Session.IsController && !a.Session.IsController && !b.Session.Asking &&
                         b.Session.Note == null && a.Session.Problem == null && b.Session.Problem == null,
            "a request reaching the controller is granted at once, once though asked twice: the role went to the asker, no relay error, everyone agrees");
        // The host and Cid ask at once: the holder grants the host's (sent first), Cid's goes with the move and is asked of the host at once.
        var cAsked = c.Wire!.Requests;
        a.Session.RequestControl();
        c.Session.RequestControl();
        Tick(players, 1);
        Assertions.Check(c.Session.Controller == a.Session.You && c.Session.Asking && c.Wire.Requests == cAsked + 2,
            $"the host takes control back the same way; Cid's request crossing it is sent again at once, still asking ({c.Wire.Requests - cAsked} sent)");
        Tick(players);
        Assertions.Check(players.All(player => player.Session.Controller == c.Session.You) && !a.Session.Asking && !c.Session.Asking && c.Session.Note == null &&
                         players.All(player => player.Session.Problem == null) && a.Session.Host == a.Session.You && c.Session.Host == a.Session.You,
            "asked again: Cid gets it from the host, no decline, no relay error; the host stays the host");
        a.Session.RequestControl();
        Tick(players);
        Assertions.Require(players.All(player => player.Session.Controller == a.Session.You), "the host takes it back");
        b.Session.GiveControl(c.Session.You);
        Tick(players);
        Assertions.Check(b.Session.Problem is { } refused && refused.Contains("not-controller") && players.All(player => player.Session.Controller == a.Session.You),
            "a give from someone without the role: the relay refuses it, the role stays");
        a.Session.GiveControl(b.Session.You);
        Tick(players);
        Assertions.Check(players.All(player => player.Session.Controller == b.Session.You), "given unasked: everyone sees the new controller");
        a.Session.Leave();
        Tick(players);
        Assertions.Check(b.Session.Host == b.Session.You && c.Session.Host == b.Session.You && b.Session.IsController,
            "the host left: the member there longest is the host now, the role stays with its holder");
        b.Session.GiveControl(c.Session.You);
        Tick(players);
        b.Session.Leave();
        Tick(players);
        Assertions.Check(c.Session.Host == c.Session.You && c.Session.IsController, "alone: host and holder");
        c.Session.Dispose();
    }

    /// <summary>A ghost member holding the role grants a request for it at once, as a session does.</summary>
    static void GhostGrantsControl()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1);
        a.Session.Create(a.Me);
        Tick([a], 1);
        using var ghost = new TogetherGhost(relay.Connect(a.Session.LobbyId!), LobbyCode.Parse(a.Session.Code)!, new HelloPayload(a.Me.Plugin, "Gus Ghost", 40));
        Tick([a], 3);
        ghost.Pump();
        a.Session.GiveControl(ghost.Member);
        Tick([a], 2);
        ghost.Pump();
        Assertions.Require(a.Session.Controller == ghost.Member && !a.Session.IsController, "the ghost holds the role");
        a.Session.RequestControl();
        ghost.Pump();
        Tick([a], 2);
        Assertions.Check(a.Session.IsController && !a.Session.Asking && a.Session.Host == a.Session.You, "asked of the ghost: granted at once, back to the host");
        a.Session.Dispose();
    }

    static void LocksShow()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        var players = Lobby(relay, a, b);
        var lockId = a.Character.ToString("D");
        a.Frame();
        Assertions.Check(a.Gestures.Begin(Key(You)), "Ada begins a drag on her character");
        Tick(players);
        Assertions.Check(a.Session.LockOwner(lockId) == a.Session.You && b.Session.LockOwner(lockId) == a.Session.You,
            "the lock shows on both sides, held by Ada");
        var c = new Player(relay, "Cid", 3);
        c.Session.Join(a.Session.Code!, c.Me);
        Tick([a, b, c]);
        Assertions.Check(c.Session.LockOwner(lockId) == a.Session.You, "a newcomer is told the locks held when their hello comes");
        a.Gestures.End();
        Tick([a, b, c]);
        Assertions.Check(a.Session.Locks.Count == 0 && b.Session.Locks.Count == 0 && c.Session.Locks.Count == 0, "the gesture's end gives the lock back everywhere");
        b.Session.Send(new LockPayload("env", true));
        Tick([a, b, c]);
        b.Session.Leave();
        Tick([a, c]);
        Assertions.Check(a.Session.LockOwner("env") == null && c.Session.LockOwner("env") == null, "a member leaving lets go of their locks");
        a.Session.Dispose();
        c.Session.Dispose();
    }

    static void GestureStreams()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        b.Sees(a);
        var players = Lobby(relay, a, b);
        b.Recorder.Poses.Clear();
        a.Frame();
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.3f);
        Tick(players, 1);
        Assertions.Check(b.Recorder.Poses.Count == 1 && b.Recorder.Poses[0].Index == Other && b.Recorder.Poses[0].Pose.Bones.ContainsKey("j_te_l"),
            "a drag's update reaches the other side, the changed bone over the pose kept for Ada, on their stand-in at 202");
        var target = a.Gestures.Active!.Target![PoseFixture.Hand];
        Assertions.Check(PoseFixture.Near(b.Recorder.Poses[0].Pose.Bones["j_te_l"], target), "in absolute model space: Ada's target, not her offset");
        a.TurnHand(0.4f);
        a.TurnHand(0.5f);
        b.Recorder.Poses.Clear();
        Tick(players, 1);
        Assertions.Check(b.Recorder.Poses.Count == 1 && PoseFixture.Near(b.Recorder.Poses[0].Pose.Bones["j_te_l"], a.Gestures.Active!.Target![PoseFixture.Hand]),
            "two updates between ticks: one payload with the newest value");
        a.TurnHand(0);
        b.Recorder.Poses.Clear();
        Tick(players, 1);
        Assertions.Check(b.Recorder.Poses.Count == 1 && PoseFixture.Near(b.Recorder.Poses[0].Pose.Bones["j_te_l"], a.Bases[You][PoseFixture.Hand]),
            "a bone turned back to where it began is still sent");
        a.TurnHand(0.6f);
        a.Gestures.End();
        b.Recorder.Poses.Clear();
        Tick(players, 2);
        Assertions.Check(b.Recorder.Poses.Count == 1 && b.Recorder.Poses[0].Pose.Bones.Count == PoseFixture.Names.Length &&
                         PoseFixture.FirstDifference([.. PoseFixture.Names.Select(name => b.Recorder.Poses[0].Pose.Bones[name])], a.Final(You)) == -1,
            "the gesture's end: Ada's whole final pose, every bone");
        Assertions.Check(a.Gestures.Undo(You), "Ada undoes");
        b.Recorder.Poses.Clear();
        Tick(players, 2);
        Assertions.Check(b.Recorder.Poses.Count == 1 && PoseFixture.Near(b.Recorder.Poses[0].Pose.Bones["j_te_l"], a.Bases[You][PoseFixture.Hand]),
            "an undo is sent as an ordinary edit: the whole pose as it is after it");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void RealApplyNoEcho()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2, realApply: true));
        b.Sees(a);
        var players = Lobby(relay, a, b);
        Assertions.Check(b.Apply.Applied >= 1 && b.Apply.Pending == 0 && b.PoseGame!.Plans >= 1 &&
                         b.PoseGame.Options is { Rotation: true, Position: true, Scale: true, ModelTransform: false, FaceGuard: false } &&
                         PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1,
            "on the hellos Bea's stand-in takes Ada's whole pose through the real import planning (every part, no actor transform, the face guard " +
            "off), bone for bone, though Bea froze another animation frame");
        // Were the stand-in Bea's own, a change applied on it unmarked would go straight back out.
        b.Game.Owns.Add(Other);
        // Owned now, it goes out once as an actor of hers, like any that comes late.
        Tick(players, 2);
        a.Session.Tick();
        var sent = b.Wire!.Data;
        var waiting = a.Apply.Pending;
        var plans = b.PoseGame!.Plans;
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.8f);
        Tick(players, 1);
        Assertions.Check(b.PoseGame.Plans == plans + 1 && PoseFixture.Near(b.Final(Other)[PoseFixture.Hand], a.Final(You)[PoseFixture.Hand]) &&
                         PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1,
            "mid-drag, the payload of the hand alone goes through the planning: the hand where Ada's is now, every other bone as it was");
        a.TurnHand(-0.5f);
        a.Gestures.End();
        Tick(players, 2);
        Assertions.Check(PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1, "the gesture's end: the whole pose matches again");
        Assertions.Check(b.History.UndoCount(Other) == 0 && b.Gestures.Group == null && b.Store.Count > 0, "no undo step on Bea's side, no group left open, the edits stored");
        Assertions.Check(b.Wire.Data == sent, "nothing went back out from Bea: the change was marked as remote");
        Tick(players);
        // Ada doesn't show Bea's character, so what Bea sent so far waits on her side, unresolved; nothing else may come.
        Assertions.Check(a.Apply.Pending == waiting && a.Session.Ids.Owner(b.Character) == b.Session.You && a.Session.Dropped(DropReason.Owned) == 0 && b.Wire.Data == sent,
            $"and nothing more reached Ada, later ticks included ({a.Apply.Pending} of {waiting}, {b.Wire.Data - sent})");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ModelStreams()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2, realApply: true));
        b.Sees(a);
        var players = Lobby(relay, a, b);
        var moved = new ActorTransform(new Vector3(12, 0.5f, 9), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f), new Vector3(1.1f));
        var sent = b.Wire!.Data;
        a.Transforms.Set(You, Origin, moved with { Position = new Vector3(11, 0, 9) });
        a.Transforms.Set(You, Origin, moved);
        Tick(players, 2);
        Assertions.Check(b.Transforms.Get(Other) is { } pose && pose.Value.IsApproximately(moved.Normalized()) && b.History.UndoCount(Other) == 0,
            "Ada's model transform lands on Bea's stand-in, the newest value, no undo step");
        Assertions.Check(b.Wire.Data == sent, "and Bea sends nothing back");
        a.Transforms.Reset(You);
        Tick(players, 2);
        Assertions.Check(b.Transforms.Get(Other) is { } back && back.Value.IsApproximately(Origin), "a reset goes out as where the actor stands again");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void OwnershipDrops()
    {
        var table = new SyncIds(new NoActorResolver());
        var (ada, bea) = (SyncIds.CharacterId("Ada", 40), SyncIds.CharacterId("Bea", 40));
        Assertions.Check(table.Claim(bea, 3), "a character's id sent before its hello: claimed by its sender for now");
        Assertions.Check(table.AddMember(4, "Bea", 40).SequenceEqual([bea]) && table.Owner(bea) == 4,
            "a hello takes its character's id over a sender's claim, the id named as moved (what the sender queued goes)");
        Assertions.Check(table.AddMember(1, "Ada", 40).Count == 0 && table.AddMember(2, "Ada", 40).SequenceEqual([ada]) && table.Owner(ada) == null &&
                         table.Conflicted(ada) && table.InConflict(1) && table.InConflict(2) && !table.InConflict(4) && !table.Claim(ada, 1) && table.Resolve(ada) == null,
            "two hellos naming one character: a conflict, both members in it, the id no one's and not to be claimed");
        Assertions.Check(table.RemoveMember(1).SequenceEqual([ada]) && table.Owner(ada) == 2 && !table.Conflicted(ada),
            "once one of them left, the other owns it");
        table.Start("Eve", 40);
        Assertions.Check(table.AddMember(5, "Eve", 40).Count == 0 && table.SelfConflicted && table.InConflict(5) && table.Owner(table.Self!.Value) == null,
            "a hello naming your own character: in conflict with you");

        var relay = new LoopbackRelay(() => Epoch);
        var (a, b, c) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2), new Player(relay, "Cid", 3));
        b.Sees(a);
        var players = Lobby(relay, a, b, c);
        b.Recorder.Poses.Clear();
        b.Recorder.Models.Clear();
        var bones = new Dictionary<string, MotionTransform> { [TogetherCodec.BoneKey(SkeletonSlot.Body, 0, "j_kao")] = MotionTransform.Identity };
        c.Session.Send(new PosePayload(a.Character, false, bones, false));
        c.Session.Send(new ModelPayload(a.Character, Origin));
        Tick(players);
        Assertions.Check(b.Session.Dropped(DropReason.NotOwner) == 2 && b.Recorder.Poses.Count == 0 && b.Recorder.Models.Count == 0,
            "Cid sending Ada's character's pose and model: Bea drops both, Ada owns it");
        Assertions.Check(a.Session.Dropped(DropReason.Owned) == 2 && a.Recorder.Poses.Count == 0, "Ada drops edits to her own character");
        var spawn = Guid.NewGuid();
        c.Session.Send(new PosePayload(spawn, true, bones, true));
        Tick(players);
        b.Session.Send(new PosePayload(spawn, true, bones, true));
        Tick(players);
        Assertions.Check(a.Session.Ids.Owner(spawn) == c.Session.You && a.Session.Dropped(DropReason.NotOwner) == 1,
            "another id is claimed by the first to send it; anyone else's change of it is dropped");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void ControllerOnlyKinds()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b, c) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2), new Player(relay, "Cid", 3));
        var players = Lobby(relay, a, b, c);
        var env = new StatePayload("env", EnvironmentRecords.Write(new EnvironmentRecord(null, 3, [], false)));
        foreach (var payload in new TogetherPayload[]
                 {
                     env, new StatePayload("studio", SceneStates.Write(new StudioState(null, new Dictionary<string, string>(), false))),
                     new StatePayload("stage", SceneStates.Write(new StageState(null, 30, false, null))), new StatePayload("void", SceneStates.Write(new VoidState(true))),
                     new StatePayload("fxlights", SceneStates.WriteShaderLights(ShaderLightsSettings.Default)),
                     new SnapPayload(Guid.NewGuid(), 0, 1, "{}"),
                 })
            b.Session.Send(payload);
        Tick(players);
        Assertions.Check(a.Session.Dropped(DropReason.ControllerOnly) == 6 && c.Session.Dropped(DropReason.ControllerOnly) == 6 && a.Session.Ignored == 0,
            "env, studio, stage, void, fxlights and snap from a member without the role: dropped");
        a.Session.Send(env);
        a.Session.Send(new ScenePayload(SceneKind.Prop, Guid.NewGuid(), true, a.Session.You, null));
        b.Session.Send(new OtherPayload("sparkle"));
        Tick(players);
        Assertions.Check(b.Session.Dropped(DropReason.ControllerOnly) == 0 && b.Session.Ignored == 2 && c.Session.Ignored == 3 && a.Session.Ignored == 1,
            "from the controller they pass (no scene sync here to apply them: ignored), and an unknown kind is ignored from anyone");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void ApplyWaitsForGesture()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2, realApply: true));
        b.Sees(a);
        var players = Lobby(relay, a, b);
        b.Frame();
        Assertions.Check(b.Gestures.Begin(Key(Other)), "a gesture open on Ada's stand-in on Bea's side");
        var applied = b.Apply.Applied;
        var standIn = b.Store.Snapshot.Where(edit => edit.Key.ObjectIndex == Other).ToArray();
        a.Frame();
        a.Gestures.Begin(Key(You));
        a.TurnHand(1);
        a.Gestures.End();
        Tick(players);
        Assertions.Check(b.Apply.Pending == 1 && b.Apply.Applied == applied && b.Gestures.Active?.Key == Key(Other) &&
                         b.Store.Snapshot.Where(edit => edit.Key.ObjectIndex == Other).SequenceEqual(standIn),
            "Ada's pose waits while a gesture is open on her stand-in (merged into one), the gesture untouched");
        b.PoseGame!.State = new PoseBusy(You, SceneLoading: true);
        b.Gestures.Cancel();
        Tick(players, 1);
        Assertions.Check(b.Apply.Pending == 2 && b.Apply.Applied == applied,
            "cancelling the gesture queues the owner's transform again with the pose, both wait for the scene load");
        b.PoseGame.State = default;
        Tick(players, 2);
        Assertions.Check(b.Apply.Pending == 0 && b.Apply.Applied == applied + 2 && b.Transforms.Get(Other)?.Value == Origin &&
                         PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1, "the pose and transform both land after the scene load");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void FeedThrottleAndSplit()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1);
        a.Feed.Active = true;
        a.Frame();
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.2f);
        var first = a.Feed.Take();
        a.TurnHand(0.3f);
        a.Now += 20;
        var early = a.Feed.Take();
        a.Now += 40;
        var due = a.Feed.Take();
        Assertions.Check(first is [LockPayload { On: true }, PosePayload { Full: false }] && early.Count == 0 && due is [PosePayload],
            "the lock first, then the bones; another update 20 ms later waits until 50 ms have passed");
        using (a.Feed.Remote())
        {
            a.TurnHand(0.9f);
            a.Transforms.Set(You, Origin, Origin with { Position = Vector3.One });
        }
        a.Now += 100;
        Assertions.Check(a.Feed.Take().Count == 0, "changes made inside Remote are never sent");
        a.Now += ChangeFeed.KeyframeInterval;
        Assertions.Check(a.Feed.Take().Count == 0, "a gesture open past the keyframe interval asks for the whole pose, read once the writer wrote a frame");
        a.Frame();
        Assertions.Check(a.Feed.Take() is [PosePayload { Full: true, End: false }], "and then sends it");
        var many = Enumerable.Range(0, 250).ToDictionary(i => TogetherCodec.BoneKey(SkeletonSlot.Body, 1, $"j_f_{i:000}"), _ => MotionTransform.Identity);
        a.Game.Pose = _ => many;
        a.Gestures.End();
        Assertions.Check(a.Feed.Take() is [LockPayload { On: false }], "the end: the lock back at once; this frame's copies don't show the last update yet");
        a.Frame();
        var end = a.Feed.Take();
        Assertions.Check(end is [PosePayload { Full: true, End: false, More: true, Bones.Count: 100 }, PosePayload { End: false, More: true, Bones.Count: 100 },
                             PosePayload { End: true, More: false, Bones.Count: 50 }],
            "a frame later, 250 bones split 100, 100, 50, only the last marked end, every other more");
        a.Game.Pose = _ => null;
        a.Gestures.Begin(Key(You));
        a.Gestures.End();
        a.Feed.Take();
        a.Frame();
        Assertions.Check(a.Feed.Take().Count == 0, "a whole pose not copied yet waits for a later tick");
        a.Game.Pose = _ => many;
        Assertions.Check(a.Feed.Take() is [_, _, PosePayload { End: true }], "and goes once it is there");
        a.Game.Owns.Clear();
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.1f);
        a.Gestures.End();
        Assertions.Check(a.Feed.Take().Count == 0, "an actor you don't own: nothing sent");
        a.Session.Dispose();
    }

    static void CancelInWindow()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        b.Sees(a);
        var players = Lobby(relay, a, b);
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.3f);
        Tick(players, 1);
        a.TurnHand(0.7f);
        a.Gestures.Cancel();
        b.Recorder.Poses.Clear();
        Tick(players, 3);
        Assertions.Check(b.Recorder.Poses is [{ Pose.Bones: var bones }] && bones.Count == PoseFixture.Names.Length &&
                         PoseFixture.Near(bones["j_te_l"], a.Bases[You][PoseFixture.Hand]) && PoseFixture.Near(a.Final(You)[PoseFixture.Hand], a.Bases[You][PoseFixture.Hand]),
            "a drag cancelled inside the send window: the whole pose as restored goes, and the cancelled update never follows it");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void RateLimitHolds()
    {
        Player? a = null;
        var relay = new LoopbackRelay(() => Epoch + a!.Now, rateLimit: true);
        a = new Player(relay, "Ada", 1);
        var b = new Player(relay, "Bea", 2);
        var many = Enumerable.Range(0, 150).ToDictionary(i => TogetherCodec.BoneKey(SkeletonSlot.Body, 0, $"j_x_{i:000}"), _ => MotionTransform.Identity);
        a.Game.Pose = _ => many;
        for (var index = Other; index < Other + 70; index++)
            a.Game.Owns.Add(index);
        var code = a.Session.Create(a.Me);
        Tick([a], 1);
        b.Session.Join(code, b.Me);
        var received = 0;
        b.Wire!.Received += frame => received += frame.Kind == RelayFrameKind.Data ? 1 : 0;
        var held = 0;
        for (var round = 0; round < 40; round++)
        {
            Tick([a, b], 1);
            held = Math.Max(held, a.Session.Held);
        }
        Assertions.Check(held > 0 && a.Session.Held == 0 && relay.RateLimitedFrames == 0 && a.Session.Problem == null && a.Session.State == TogetherState.Joined,
            $"71 owned actors' whole poses (142 frames) and 71 places for a newcomer: held back past the bucket ({held} at most) and sent on later ticks, the relay never limiting");
        Assertions.Check(b.Apply.Pending == 142 && received == 214, $"and every frame arrived, in order: Ada's hello, both halves of each pose and where each actor stands ({received})");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void GPoseEndsMidGesture()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        var players = Lobby(relay, a, b);
        var lockId = a.Character.ToString("D");
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.2f);
        Tick(players, 1);
        Assertions.Check(b.Session.LockOwner(lockId) == a.Session.You, "Ada drags: Bea sees the lock");
        a.Game.Owns.Clear();
        Tick(players, 2);
        Assertions.Check(b.Session.LockOwner(lockId) == null && a.Session.Locks.Count == 0, "GPose ends with the drag open: the next tick gives the lock back");
        a.Gestures.End();
        a.Game.Owns.Add(You);
        a.Gestures.Begin(Key(You));
        a.TurnHand(0.4f);
        Tick(players, 1);
        a.Game.Owns.Clear();
        a.Gestures.Cancel();
        Assertions.Check(!a.Feed.Locked.Any(), "a gesture ending on an actor no longer yours gives its lock back at once");
        Tick(players, 2);
        Assertions.Check(b.Session.LockOwner(lockId) == null && b.Session.Locks.Count == 0, "and Bea sees it let go");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ApplyWaitsForSkeleton()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2, realApply: true));
        b.Sees(a);
        b.PoseGame!.NoSkeleton = true;
        var players = Lobby(relay, a, b);
        Tick(players);
        Assertions.Check(b.Apply.Pending == 1 && b.Apply.Failed == 0 && b.PoseGame.Plans > RemoteApply.Attempts,
            $"a tracked actor with no skeleton to pose yet: Ada's pose waits, asked again each tick ({b.PoseGame.Plans}), never dropped");
        b.PoseGame.NoSkeleton = false;
        Tick(players, 2);
        Assertions.Check(b.Apply.Pending == 0 && PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1, "its body there: the pose lands");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void BadPoseTriedOn()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2, realApply: true));
        b.Sees(a);
        b.PoseGame!.Poison = true;
        var players = Lobby(relay, a, b);
        Tick(players);
        Assertions.Check(b.Apply.Failed == 1 && b.Apply.Pending == 1 && b.PoseGame.Plans == RemoteApply.Attempts && b.Captures.Watched.Count == 0 &&
                         b.Store.Snapshot.All(edit => edit.Key.ObjectIndex != Other),
            "a pose whose target isn't finite once built: tried 3 times, then kept waiting, no watch left on, nothing stored");
        Tick(players, 30);
        Assertions.Check(b.PoseGame.Plans - RemoteApply.Attempts is 2 && b.Logs is [var line] && line.Contains("couldn't be applied 3 times") && b.Apply.Problem != null,
            $"3 s on: tried twice more, logged once ({b.PoseGame.Plans}): {string.Join(" | ", b.Logs)}");
        b.PoseGame.Poison = false;
        Tick(players, 50);
        Assertions.Check(b.Apply.Pending == 0 && b.Apply.Problem == null && PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1, "finite again: it lands, the problem goes");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void SameCharacterTwice()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b, c) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2), new Player(relay, "Ada", 3));
        b.Sees(a);
        Lobby(relay, a, b);
        var was = a.Session.You;
        c.Session.Join(a.Session.Code!, c.Me);
        Tick([a, b, c], 5);
        // G5a: the newer hello naming one character supersedes the older member (a connection left behind by a drop), never a conflict.
        // Naming yours, never a kick: the older session goes on and says it; the newer one is ignored here.
        Assertions.Check(a.Session.State == TogetherState.Joined && a.Session.Problem is { } problem && problem.Contains("claims your character") &&
                         a.Session.Member(c.Session.You) == null && a.Session.Member(b.Session.You) != null,
            $"the older Ada hears the newer one's hello naming her: she stays, said, the newer one ignored on her side ({a.Session.Problem})");
        Assertions.Check(b.Session.Member(was) == null && b.Session.Member(c.Session.You) is { Conflict: false } && b.Session.Ids.Owner(c.Character) == c.Session.You &&
                         b.Session.Problem == null && c.Session.Member(was) == null && c.Session.State == TogetherState.Joined,
            "Bea and the newer Ada: the older one gone at once, the character the newer one's, no conflict");
        var landed = b.Recorder.Poses.Count;
        c.Frame();
        c.Gestures.Begin(Key(You));
        c.TurnHand(0.5f);
        c.Gestures.End();
        Tick([b, c]);
        Assertions.Check(b.Recorder.Poses.Count > landed && b.Session.Dropped(DropReason.Conflict) == 0, "the newer Ada's changes land on Bea's side");
        a.Session.Dispose();
        b.Session.Dispose();
        c.Session.Dispose();
    }

    static void ClaimMovesDropQueued()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b, c, d) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2), new Player(relay, "Cid", 3), new Player(relay, "Dee", 4));
        b.Sees(d);
        var players = Lobby(relay, a, b, c);
        d.Session.Join(a.Session.Code!, d.Me);
        c.Session.Tick();
        var fake = new Dictionary<string, MotionTransform> { [TogetherCodec.BoneKey(SkeletonSlot.Body, 0, "j_from_cid")] = MotionTransform.Identity };
        c.Session.Send(new PosePayload(d.Character, true, fake, true));
        b.Session.Tick();
        Assertions.Check(b.Session.Ids.Owner(d.Character) == c.Session.You, "Cid sends a pose on Dee's character before Dee's hello: his for now, waiting unresolved");
        b.Recorder.Poses.Clear();
        Tick([a, b, c, d], 4);
        Assertions.Check(b.Session.Ids.Owner(d.Character) == d.Session.You && b.Recorder.Poses.Any(pose => pose.Index == Other && pose.Pose.Bones.ContainsKey("j_kosi")) &&
                         b.Recorder.Poses.All(pose => !pose.Pose.Bones.ContainsKey("j_from_cid")),
            "Dee's hello takes the id: what Cid queued on it is dropped, and only Dee's own pose lands on her stand-in");
        foreach (var player in new[] { a, b, c, d })
            player.Session.Dispose();
    }
}
