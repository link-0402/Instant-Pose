using System.Text;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together's party and friends directory (G6, gpose-together-map section 3.15): the tags and the pair key against vectors worked out apart
/// (Node's crypto), the public keys' symmetry, the sealed messages and the frames, then players on the loopback directory and the loopback relay:
/// mutual listing, hellos only on a change, a knock let in at once or asked first (let in, declined, expired), the not-in-lobby and full
/// answers, a knock without an answer, invites (join, dismiss, expiry, leave and join) and the Invited grey, a message from a non-contact
/// dropped, listing off, a reconnect after a drop and its schedule, a newer connection superseding, a character change, and the masked names.
/// Who is confirmed, and someone else under a friend's tag: TogetherDirectoryScenarios.Trust.cs.
/// </summary>
internal static partial class TogetherDirectoryScenarios
{
    public static void Run()
    {
        Scenarios.Run(TagVectors);
        Scenarios.Run(PairKeys);
        Scenarios.Run(SealedMessages);
        Scenarios.Run(Frames);
        Scenarios.Run(MutualListing);
        Scenarios.Run(OnlyNearListed);
        Scenarios.Run(HelloOnlyOnChange);
        Scenarios.Run(KnockLetsIn);
        Scenarios.Run(AskFirst);
        Scenarios.Run(NotInLobbyAndFull);
        Scenarios.Run(KnockTimeout);
        Scenarios.Run(Invites);
        Scenarios.Run(InvitedGrey);
        Scenarios.Run(StrangerDropped);
        Scenarios.Run(ListedOff);
        Scenarios.Run(Reconnects);
        Scenarios.Run(Supersede);
        Scenarios.Run(CharacterChange);
        Scenarios.Run(Masking);
        Scenarios.Run(LoadingScreen);
        Scenarios.Run(TwoAdmissions);
        Scenarios.Run(LateCodeWhileConnecting);
        Scenarios.Run(KnockFlood);
        Scenarios.Run(AnswerWhileReconnecting);
        Scenarios.Run(FirstKnockAsks);
        Scenarios.Run(AnotherKeyAsks);
        Scenarios.Run(CopiedKey);
        Scenarios.Run(PromptKeepsItsKey);
        Scenarios.Run(InviteKeepsItsKey);
        Scenarios.Run(AnswerFromAnotherKey);
        Scenarios.Run(InviteUnconfirmed);
        Scenarios.Run(KeysKept);
        RunLive();
    }

    // Worked out with Node's crypto (createHmac, hkdfSync), not with this code.
    const ulong IdA = 0x004000001234ABCD, IdB = 0x0040000087654321;
    const string TagA = "b775e0564a193adb66cad1e939488272", TagB = "4643b02cfa9b23025a920a9049378c86", TagOne = "1eec0688909ece6bd425d7bf2c8a8a03";
    // HKDF-SHA256 over the secret 00 01 .. 1f, info pair:<TagB>:<TagA>.
    const string PairVector = "9131ea3d0354888253449fe89e21b159579aacf440a762b668eb7b6e69fca6e9";

    const long Epoch = 1_765_000_000_000;

    static void TagVectors()
    {
        Assertions.Check(PresenceTags.Tag(IdA) == TagA && PresenceTags.Tag(IdB) == TagB && PresenceTags.Tag(1) == TagOne,
            "a tag is HMAC-SHA256 over the content id little-endian, keyed InstantPose.Together.presence.v1, its first 16 bytes in hex, as Node gives it");
        var secret = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        Assertions.Check(Convert.ToHexStringLower(PresenceKeys.PairKey(secret, TagA, TagB)) == PairVector &&
                         Convert.ToHexStringLower(PresenceKeys.PairKey(secret, TagB, TagA)) == PairVector,
            "a pair key is HKDF-SHA256 over the raw secret, info pair:<lower>:<higher>, whichever side works it out");
    }

    static void PairKeys()
    {
        using var a = new PresenceKeys();
        using var b = new PresenceKeys();
        using var c = new PresenceKeys();
        var ab = a.PairKey(TagA, TagB, b.PublicKey);
        var ba = b.PairKey(TagB, TagA, a.PublicKey);
        Assertions.Check(ab != null && ba != null && ab.Length == 32 && ab.SequenceEqual(ba), "the pair key is the same on both sides (ECDH P-256, then HKDF)");
        Assertions.Check(Convert.FromBase64String(a.PublicKey).Length == 91 && a.PublicKey.Length <= DirectoryFrames.MaxKeyChars && a.PublicKey != b.PublicKey,
            "a public key is P-256 SubjectPublicKeyInfo DER in base64, within the relay's 256 characters, fresh each time");
        Assertions.Check(a.PairKey(TagA, TagB, c.PublicKey) is { } ac && !ac.SequenceEqual(ab!), "another key gives another pair key");
        Assertions.Check(a.PairKey(TagA, TagB, "AAAA") == null && a.PairKey(TagA, TagB, "not base64!") == null, "a key that isn't one gives none, nothing thrown");
    }

    static void SealedMessages()
    {
        var code = LobbyCode.Display(LobbyCode.New());
        foreach (var message in new[]
                 {
                     new DirectoryMessage(DirectoryMessage.Knock), new DirectoryMessage(DirectoryMessage.Answer, code), new DirectoryMessage(DirectoryMessage.Invite, code),
                     new DirectoryMessage(DirectoryMessage.No, Why: DirectoryMessage.Full),
                 })
            Assertions.Check(DirectoryMessages.Decode(DirectoryMessages.Encode(message)) == message, $"a {message.Kind} message round-trips");
        Assertions.Check(Encoding.UTF8.GetString(DirectoryMessages.Encode(new DirectoryMessage(DirectoryMessage.Knock))) == """{"v":1,"k":"knock"}""" &&
                         Encoding.UTF8.GetString(DirectoryMessages.Encode(new DirectoryMessage(DirectoryMessage.No, Why: "declined"))) == """{"v":1,"k":"no","why":"declined"}""",
            "the wire shape: v, k, and code or why");
        Assertions.Check(Encoding.UTF8.GetString(DirectoryMessages.Encode(new DirectoryMessage(DirectoryMessage.Knock, From: TagA))) == $$"""{"v":1,"k":"knock","from":"{{TagA}}"}""" &&
                         DirectoryMessages.Decode(Encoding.UTF8.GetBytes($$"""{"v":1,"k":"no","why":"full","from":"{{TagA}}"}""")) == new DirectoryMessage(DirectoryMessage.No, Why: "full", From: TagA),
            "and from, the sender's tag");
        Assertions.Check(DirectoryMessages.Decode("""{"v":2,"k":"knock"}"""u8) == null && DirectoryMessages.Decode("""{"v":1,"k":"wave"}"""u8) == null &&
                         DirectoryMessages.Decode("""{"v":1,"k":"code","code":"nope"}"""u8) == null && DirectoryMessages.Decode("""{"v":1,"k":"no","why":"bored"}"""u8) == null &&
                         DirectoryMessages.Decode("not json"u8) == null,
            "refused: version 2, an unknown kind, a code that isn't a lobby code, an unknown reason, not JSON");
        Assertions.Check(DirectoryMessages.Decode("""{"v":1,"k":"\ud800"}"""u8) == null && DirectoryMessages.Decode("""{"v":1,"k":"knock","from":"\ud800"}"""u8) == null,
            "and text that isn't Unicode");
        using var a = new PresenceKeys();
        using var b = new PresenceKeys();
        using var c = new PresenceKeys();
        using var sealer = new PayloadCrypto(a.PairKey(TagA, TagB, b.PublicKey)!);
        using var opener = new PayloadCrypto(b.PairKey(TagB, TagA, a.PublicKey)!);
        using var stranger = new PayloadCrypto(c.PairKey(PresenceTags.Tag(9), TagB, b.PublicKey)!);
        var sealedText = sealer.Seal(DirectoryMessages.Encode(new DirectoryMessage(DirectoryMessage.Invite, code)));
        Assertions.Check(opener.Open(sealedText) is { } opened && DirectoryMessages.Decode(opened) is { Kind: DirectoryMessage.Invite } invite && invite.Code == code,
            "a message sealed with the pair's key opens on the other side");
        Assertions.Check(stranger.Open(sealedText) == null, "a third player's pair key doesn't open it");
    }

    static void Frames()
    {
        var hello = DirectoryFrames.Hello(TagA, "a+b/cw==", [TagB], true);
        Assertions.Check(hello == $$"""{"t":"hello","tag":"{{TagA}}","key":"a+b/cw==","allow":["{{TagB}}"],"lobby":true}""", $"the hello's shape ({hello})");
        Assertions.Check(DirectoryFrames.ReadClient(hello) is { IsHello: true, Tag: TagA, Key: "a+b/cw==", Lobby: true, Allow: [TagB] } &&
                         DirectoryFrames.ReadClient(DirectoryFrames.Send(TagB, "cA==")) is { IsHello: false, To: TagB, Payload: "cA==" },
            "the directory reads a hello and a send back");
        Assertions.Check(DirectoryFrames.ReadClient(DirectoryFrames.Hello("ABC", "AAAA", [], false)) == null &&
                         DirectoryFrames.ReadClient(DirectoryFrames.Hello(TagA, new string('A', 260), [], false)) == null &&
                         DirectoryFrames.ReadClient(DirectoryFrames.Hello(TagA, "a+b/c=", [], false)) == null && DirectoryFrames.ReadClient(DirectoryFrames.Send(TagB, "cA")) == null &&
                         DirectoryFrames.ReadClient(DirectoryFrames.Hello(TagA, "AAAA", Enumerable.Range(0, 301).Select(i => PresenceTags.Tag((ulong)i)), false)) == null &&
                         DirectoryFrames.ReadClient(DirectoryFrames.Hello(TagA, "AAAA", ["nope"], false)) == null &&
                         DirectoryFrames.ReadClient(DirectoryFrames.Send(TagB, new string('A', 4100))) == null && DirectoryFrames.ReadClient("""{"t":"wave"}""") == null,
            "bad-frame: a tag that isn't one, a key over 256, base64 that isn't canonical and padded, over 300 tags or one that isn't a tag, a message over 4,096, an unknown type");
        var peers = DirectoryFrames.Read(DirectoryFrames.Write(new DirectoryFrame(DirectoryFrameKind.Peers, [new DirectoryPeer(TagB, "key", true), new DirectoryPeer(TagA, "k2", false)])));
        Assertions.Check(peers is { Kind: DirectoryFrameKind.Peers, Peers: [{ Tag: TagB, Key: "key", Lobby: true }, { Tag: TagA, Lobby: false }] },
            "a peers list reads back in order");
        Assertions.Check(DirectoryFrames.Read($$"""{"t":"msg","from":"{{TagB}}","p":"x"}""") is { Kind: DirectoryFrameKind.Message, From: TagB, Payload: "x" } &&
                         DirectoryFrames.Read("""{"t":"error","code":"not-mutual","message":"m"}""") is { Kind: DirectoryFrameKind.Error, Code: "not-mutual" } &&
                         DirectoryFrames.Read("""{"t":"later"}""") == null && DirectoryFrames.Read("pong") == null,
            "a message and an error read; an unknown type and a bare pong don't");
        const string Craft = """{"t":"\ud800"}""";
        Assertions.Check(DirectoryFrames.Read(Craft) == null && DirectoryFrames.ReadClient(Craft) == null && DirectoryFrames.Type(Craft) == null &&
                         DirectoryFrames.Read("""{"t":"peers","list":[{"tag":"\ud800","key":"k"}]}""") == null,
            "nor does text that isn't Unicode, on either side");
        Assertions.Check(WebSocketTransport.PresenceUri("wss://relay.example.workers.dev")?.ToString() == "wss://relay.example.workers.dev/v1/presence" &&
                         WebSocketTransport.PresenceUri("http://localhost:8787/")?.ToString() == "ws://localhost:8787/v1/presence" &&
                         WebSocketTransport.PresenceUri("ws://relay.example.net") == null &&
                         WebSocketTransport.LobbyUri("wss://relay.example.workers.dev", TagA)?.ToString() == $"wss://relay.example.workers.dev/v1/lobby/{TagA}",
            "the directory's address is /v1/presence on the relay, read as a lobby's is (which stays as it was)");
        var fake = new LoopbackDirectory();
        using var raw = fake.Connect();
        var heard = new List<DirectoryFrame>();
        raw.Received += heard.Add;
        raw.Connect();
        raw.SendTo(TagB, "not base64!");
        raw.Hello(TagA, "a+b/c=", [], false);
        raw.Hello(TagA, "AAAA", [], false);
        raw.Hello(TagB, "AAAA", [], false);
        raw.Pump();
        Assertions.Check(heard is [{ Code: "no-hello" }, { Code: "bad-frame" }, { Kind: DirectoryFrameKind.Peers }, { Code: "bad-frame" }],
            $"the loopback directory refuses as the relay does: anything before a hello no-hello, a key not canonical base64 bad-frame, a new tag on one socket bad-frame ({string.Join(", ", heard.Select(frame => frame.Code ?? frame.Kind.ToString()))})");
    }

    static void MutualListing()
    {
        var (_, directory, people) = World("Ann", "Bea", "Cid");
        var (ann, bea, cid) = (people[0], people[1], people[2]);
        ann.Knows(bea);
        bea.Knows(ann, ContactKind.Party);
        cid.Knows(ann);
        Wait(people, 500);
        Assertions.Check(people.All(person => person.Directory.State == DirectoryState.Connected) && directory.Listed == 3, "all three connected and listed");
        Assertions.Check(ann.Directory.Rows is [{ Name: "Bea (Alpha)", Kind: ContactKind.Friend, InLobby: false, Action: DirectoryAction.None } row] && row.Tag == bea.Tag &&
                         bea.Directory.Rows is [{ Name: "Ann (Alpha)", Kind: ContactKind.Party }],
            "two who list each other see each other, by their own contact's name and kind");
        Assertions.Check(cid.Directory.Rows.Count == 0 && ann.Directory.Rows.All(shown => shown.Tag != cid.Tag) && cid.Directory.Status == null,
            "one listing the other alone sees nothing, and isn't seen (not mutual)");
        cid.Directory.Join(ann.Tag);
        Assertions.Check(directory.NotMutual == 0 && cid.Tap!.Sent.Count == 1 && cid.Directory.Problem == null, "Join on someone not listed does nothing");
        ann.Knows(cid);
        Wait(people, 2100);
        Assertions.Check(cid.Directory.Rows is [{ Name: "Ann (Alpha)" }] && ann.Directory.Rows.Count == 2 && ann.Directory.Rows[0].Tag == bea.Tag,
            "once both list each other, they see each other; rows in the game's order");
        Done(people);
    }

    static void OnlyNearListed()
    {
        var (_, _, people) = World("Ann", "Bea", "Cid");
        var (ann, bea, cid) = (people[0], people[1], people[2]);
        ann.Knows(bea, near: false);
        ann.Knows(cid, ContactKind.Party, near: false);
        bea.Knows(ann);
        cid.Knows(ann);
        Wait(people, 500);
        Assertions.Check(ann.Directory.Peers.Count == 2 && ann.Directory.Rows.Count == 0 && ann.Directory.Status == null, "a friend and a party member far away: no rows");
        ann.Trusts(bea);
        ann.Session.Create(ann.Me);
        Wait(people, 300);
        bea.Directory.Join(ann.Tag);
        Wait(people, 500);
        Assertions.Check(bea.Session.InLobby, "a knock from someone not near is still answered");
        ann.Contacts[0] = ann.Contacts[0] with { Near = true };
        Wait(people, 2100);
        Assertions.Check(ann.Directory.Rows is [{ Name: "Bea (Alpha)" }], "a friend comes near: listed at the next read, the party member still far isn't");
        ann.Contacts[0] = ann.Contacts[0] with { Near = false };
        Wait(people, 2100);
        Assertions.Check(ann.Directory.Rows.Count == 0, "walked off: gone at the next read");
        Done(people);
    }

    static void HelloOnlyOnChange()
    {
        var (_, directory, people) = World("Ann", "Bea", "Cid");
        var (ann, bea, cid) = (people[0], people[1], people[2]);
        ann.Knows(bea);
        bea.Knows(ann);
        Wait(people, 500);
        var hellos = ann.Directory.Hellos;
        Wait(people, 10_000);
        Assertions.Check(hellos == 1 && ann.Directory.Hellos == 1, $"one hello on connecting, none while nothing changes ({ann.Directory.Hellos})");
        ann.Contacts[0] = ann.Contacts[0] with { Near = false, Synced = true };
        Wait(people, 2100);
        Assertions.Check(ann.Directory.Hellos == 1, "the same contacts read again (walked off, now synced) send nothing");
        ann.Knows(cid);
        Wait(people, 2100);
        Assertions.Check(ann.Directory.Hellos == 2, "a new contact: one hello with the new allow list at the next read (every 2 s)");
        ann.Session.Create(ann.Me);
        Wait(people, 300);
        Assertions.Check(ann.Directory.Hellos == 3 && bea.Directory.Rows is [{ InLobby: true, Action: DirectoryAction.Join }],
            "joining a lobby sends one hello with the flag; the other sees them in a lobby with Join");
        ann.Session.Leave();
        Wait(people, 300);
        Assertions.Check(ann.Directory.Hellos == 4 && bea.Directory.Rows is [{ InLobby: false, Action: DirectoryAction.None }], "leaving it sends one more");
        Assertions.Check(directory.Hellos == people.Sum(person => person.Directory.Hellos), "every hello reached the directory");
        Done(people);
    }

    static void KnockLetsIn()
    {
        var (_, _, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        bea.Directory.Join(ann.Tag);
        Assertions.Check(bea.Directory.Rows is [{ Action: DirectoryAction.Asking }], "Join knocks and shows Asking…");
        Wait(people, 500);
        Assertions.Check(bea.Session.State == TogetherState.Joined && bea.Session.LobbyId == ann.Session.LobbyId && ann.Session.Members.Count == 2,
            "the host let them in at once with the code, and they joined the host's lobby");
        Assertions.Check(bea.Directory.Problem == null && ann.Directory.Prompts.Count == 0 && ann.Notices.Count == 0 && bea.Notices.Count == 0,
            "no prompt, no notification, no problem");
        Assertions.Check(!Says(bea, ann.Session.Code!) && !Says(ann, ann.Session.Code!), "the code is never in a problem, note, prompt or notification");
        Assertions.Check(bea.Directory.Rows is [{ InLobby: true, Action: DirectoryAction.None }] && ann.Directory.Rows is [{ InLobby: true, Action: DirectoryAction.None }],
            "both in a lobby now: no button either side");
        Done(people);
    }

    static void AskFirst()
    {
        var (_, _, people) = World("Ann", "Bea", "Cid", "Dee");
        var (ann, bea, cid, dee) = (people[0], people[1], people[2], people[3]);
        Friends(ann, bea, cid, dee);
        ann.AskFirst = true;
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        bea.Directory.Join(ann.Tag);
        Wait(people, 300);
        Assertions.Check(ann.Directory.Prompts is [{ Kind: PromptKind.Knock, Name: "Bea", Left: > 59_000 } prompt] && prompt.Tag == bea.Tag &&
                         TogetherTexts.Prompt(prompt) == "Bea asks to join your lobby." && ann.Notices is ["Bea asks to join your lobby."],
            "asked first: a Let in / Decline prompt and a notification");
        bea.Directory.Join(ann.Tag);
        Wait(people, 300);
        Assertions.Check(bea.Directory.Rows is [{ Action: DirectoryAction.Asking }] && !bea.Session.InLobby, "the knocker waits, Asking…");
        // Past the knocker's own 20 s: the host's Let in still joins them.
        Wait(people, 25_000);
        Assertions.Check(bea.Directory.Problem == "No answer from Ann." && bea.Directory.Rows is [{ Action: DirectoryAction.Join }], "after 20 s the knocker hears no answer");
        ann.Directory.LetIn(bea.Tag);
        Wait(people, 300);
        Assertions.Check(bea.Session.State == TogetherState.Joined && bea.Session.LobbyId == ann.Session.LobbyId && ann.Directory.Prompts.Count == 0,
            "Let in sends the code, taken while the host's prompt could still be open");
        cid.Directory.Join(ann.Tag);
        Wait(people, 300);
        ann.Directory.Decline(cid.Tag);
        Wait(people, 300);
        Assertions.Check(cid.Directory.Problem == "Ann didn't let you in." && !cid.Session.InLobby && cid.Directory.Rows is [{ Action: DirectoryAction.Join }],
            "Decline answers no: the knocker is told");
        dee.Directory.Join(ann.Tag);
        Wait(people, 300);
        Assertions.Check(ann.Directory.Prompts is [{ Kind: PromptKind.Knock, Name: "Dee" }], "a third knock opens a prompt");
        Wait(people, 61_000);
        Assertions.Check(ann.Directory.Prompts.Count == 0 && !dee.Session.InLobby && dee.Directory.Problem == "No answer from Ann.",
            "unanswered, the prompt expires after 60 s with no declined; the knocker never got in");
        Done(people);
    }

    static void NotInLobbyAndFull()
    {
        var (relay, _, people) = World("Ann", "Bea", "Cid");
        var (ann, bea, cid) = (people[0], people[1], people[2]);
        Friends(ann, bea, cid);
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        // The host leaves while the knock is on its way.
        ann.Session.Leave();
        bea.Directory.Join(ann.Tag);
        Wait(people, 300);
        Assertions.Check(bea.Directory.Problem == "Ann isn't in a lobby any more." && !bea.Session.InLobby, "a host out of a lobby answers not-in-lobby");
        var code = ann.Session.Create(ann.Me);
        var fillers = Enumerable.Range(0, 7).Select(i => new Person(relay, new LoopbackDirectory(), $"Fill {i}", 900 + (ulong)i) { Listed = false }).ToArray();
        foreach (var filler in fillers)
        {
            filler.Session.Join(code, filler.Me);
            Wait([.. people, .. fillers], 200);
        }
        Wait([.. people, .. fillers], 300);
        Assertions.Check(ann.Session.Members.Count == 8, $"the lobby holds 8 ({ann.Session.Members.Count})");
        cid.Directory.Join(ann.Tag);
        Wait([.. people, .. fillers], 300);
        Assertions.Check(cid.Directory.Problem == "Ann's lobby is full." && !cid.Session.InLobby, "with 8 members the host answers full");
        Done([.. people, .. fillers]);
    }

    static void KnockTimeout()
    {
        var (_, _, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        bea.Directory.Join(ann.Tag);
        // The host's client stops answering (frozen): only the knocker ticks.
        Wait([bea], 19_900);
        Assertions.Check(bea.Directory.Rows is [{ Action: DirectoryAction.Asking }] && bea.Directory.Problem == null, "still asking just before 20 s");
        Wait([bea], 200);
        Assertions.Check(bea.Directory.Problem == "No answer from Ann." && bea.Directory.Rows is [{ Action: DirectoryAction.Join }], "no answer after 20 s: said, and Join again");
        Done(people);
    }

    static void Invites()
    {
        var (_, _, people) = World("Ann", "Bea", "Cid", "Dee", "Eve");
        var (ann, bea, cid, dee, eve) = (people[0], people[1], people[2], people[3], people[4]);
        Friends(ann, bea, cid, dee, eve);
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        Assertions.Check(ann.Directory.Rows.All(row => row.Action == DirectoryAction.Invite) && ann.Directory.Rows.Count == 4, "in a lobby, each peer out of one gets Invite");
        ann.Directory.Invite(bea.Tag);
        Wait(people, 300);
        Assertions.Check(bea.Directory.Prompts is [{ Kind: PromptKind.Invite, Name: "Ann", Left: > 119_000 } prompt] && TogetherTexts.Prompt(prompt) == "Ann invites you to their lobby." &&
                         bea.Notices is ["Ann invites you to their lobby."],
            "the invited get a Join / Dismiss prompt and a notification");
        Assertions.Check(!Says(bea, ann.Session.Code!), "the code isn't shown anywhere");
        bea.Directory.AcceptInvite(bea.Directory.Prompts[0].Tag);
        Wait(people, 300);
        Assertions.Check(bea.Session.State == TogetherState.Joined && bea.Session.LobbyId == ann.Session.LobbyId && bea.Directory.Prompts.Count == 0, "Join joins the inviter's lobby");
        ann.Directory.Invite(cid.Tag);
        Wait(people, 300);
        cid.Directory.Dismiss(ann.Tag);
        Assertions.Check(cid.Directory.Prompts.Count == 0 && !cid.Session.InLobby, "Dismiss closes the prompt, nothing joined");
        ann.Directory.Invite(dee.Tag);
        Wait(people, 300);
        Wait(people, 119_000);
        Assertions.Check(dee.Directory.Prompts.Count == 1, "the invite is still open before 120 s");
        Wait(people, 1000);
        Assertions.Check(dee.Directory.Prompts.Count == 0 && !dee.Session.InLobby, "and expires after 120 s");
        ann.Directory.Invite(eve.Tag);
        Wait(people, 300);
        // Eve made her own lobby since: the invite's Join reads Leave and join, and leaves hers first.
        eve.Session.Create(eve.Me);
        Wait(people, 300);
        var own = eve.Session.LobbyId;
        Assertions.Check(eve.Directory.Prompts.Count == 1 && eve.Session.InLobby, "an invite open while in a lobby (the window's button reads Leave and join)");
        eve.Directory.AcceptInvite(ann.Tag);
        Wait(people, 300);
        Assertions.Check(eve.Session.State == TogetherState.Joined && eve.Session.LobbyId == ann.Session.LobbyId && own != ann.Session.LobbyId,
            "Leave and join leaves your lobby, then joins theirs");
        var sent = ann.Tap!.Sent.Count;
        ann.Directory.Invite(bea.Tag);
        Assertions.Check(ann.Tap.Sent.Count == sent, "no Invite to someone already in a lobby");
        Done(people);
    }

    static void InvitedGrey()
    {
        var (_, _, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        ann.Directory.Invite(bea.Tag);
        Assertions.Check(ann.Directory.Rows is [{ Action: DirectoryAction.Invited }], "Invite greys as Invited");
        ann.Directory.Invite(bea.Tag);
        Wait(people, 29_800);
        Assertions.Check(ann.Directory.Rows is [{ Action: DirectoryAction.Invited }] && bea.Notices.Count == 1, "for 30 s, a second click sending nothing");
        Wait(people, 300);
        Assertions.Check(ann.Directory.Rows is [{ Action: DirectoryAction.Invite }], "then Invite again");
        Done(people);
    }

    static void StrangerDropped()
    {
        var (_, _, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        var annKey = bea.Directory.Peers.Single(peer => peer.Tag == ann.Tag).Key;
        using var strangerKeys = new PresenceKeys();
        var strangerTag = PresenceTags.Tag(4242);
        using var seal = new PayloadCrypto(strangerKeys.PairKey(strangerTag, ann.Tag, annKey)!);
        // A relay that lists a stranger to Ann and passes on their knock: Ann's own contacts still decide.
        ann.Tap!.Inject(new DirectoryFrame(DirectoryFrameKind.Peers, [.. ann.Directory.Peers, new DirectoryPeer(strangerTag, strangerKeys.PublicKey, false)]));
        ann.Tap.Inject(new DirectoryFrame(DirectoryFrameKind.Message, From: strangerTag, Payload: seal.Seal(DirectoryMessages.Encode(new DirectoryMessage(DirectoryMessage.Knock)))));
        var sent = ann.Tap.Sent.Count;
        Wait(people, 300);
        Assertions.Check(ann.Directory.Dropped == 1 && ann.Tap.Sent.Count == sent && ann.Directory.Rows.All(row => row.Tag != strangerTag),
            "a sealed knock from a tag that isn't a contact is dropped unanswered, and the tag gets no row");
        ann.Tap.Inject(new DirectoryFrame(DirectoryFrameKind.Message, From: bea.Tag, Payload: "bm90IHNlYWxlZA=="));
        Wait(people, 300);
        Assertions.Check(ann.Directory.Dropped == 2, "a contact's message that doesn't open is dropped too");
        Done(people);
    }

    static void ListedOff()
    {
        var (_, directory, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        Wait(people, 500);
        ann.Listed = false;
        Wait(people, 300);
        Assertions.Check(ann.Directory.State == DirectoryState.Off && directory.Listed == 1 && bea.Directory.Rows.Count == 0 && ann.Directory.Rows.Count == 0,
            "listing off disconnects: they no longer see you, and you see no one");
        Assertions.Check(ann.Directory.Status == "Listing is off: your party members and friends don't see you, and you don't see them.", "a muted line says so");
        ann.Listed = true;
        Wait(people, 300);
        Assertions.Check(ann.Directory.State == DirectoryState.Connected && bea.Directory.Rows.Count == 1 && ann.Directory.Hellos == 2, "on again: connected again with a hello");
        ann.LoggedIn = false;
        Wait(people, 2100);
        Assertions.Check(ann.Directory.State == DirectoryState.Off && !ann.Directory.LoggedIn && ann.Directory.Status == "Log in to see your party members and friends." &&
                         directory.Listed == 1,
            "logged out: disconnected");
        Done(people);
    }

    static void Reconnects()
    {
        var (_, directory, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        Wait(people, 500);
        directory.Drop(ann.Tap!.Inner, LoopbackDirectory.CloseReason(LoopbackDirectory.TimedOut));
        Wait(people, 100);
        Assertions.Check(ann.Directory.State == DirectoryState.Reconnecting && ann.Directory.Rows.Count == 0 && bea.Directory.Rows.Count == 0 &&
                         ann.Directory.Status == "Reconnecting to the directory (try 1, next in 1s)…",
            "a dropped connection: reconnecting, the try and its wait said");
        Wait(people, 1200);
        Assertions.Check(ann.Directory.State == DirectoryState.Connected && ann.Directory.Tries == 0 && bea.Directory.Rows.Count == 1 && ann.Directory.Rows.Count == 1,
            "back after 1 s, listed again");
        ann.Broken = true;
        directory.Drop(ann.Tap!.Inner, LoopbackDirectory.CloseReason(LoopbackDirectory.TimedOut));
        // The wait set after each failed try, read on the tick it failed.
        var waits = new List<long>();
        string? first = null;
        for (var failure = 0; failure < 8; failure++)
        {
            var tries = ann.Directory.Tries;
            for (var ticks = 0; ticks < 1000 && !(ann.Directory.Tries > tries && ann.Directory.NextTry != null); ticks++)
                Wait(people, 100);
            waits.Add(ann.Directory.NextTry ?? -1);
            first ??= ann.Directory.Status;
        }
        Assertions.Check(first == "Reconnecting to the directory (try 2, next in 2s)…", $"a try that fails is said with the next ({first})");
        Assertions.Check(waits.SequenceEqual([2000, 4000, 8000, 15_000, 30_000, 60_000, 60_000, 60_000]), $"tries after 1, 2, 4, 8, 15, 30 s, then every 60 s ({string.Join(", ", waits)})");
        Assertions.Check(ann.Directory.Tries == 8 && ann.Directory.State == DirectoryState.Reconnecting, "without end");
        ann.Broken = false;
        Wait(people, 60_200);
        Assertions.Check(ann.Directory.State == DirectoryState.Connected && bea.Directory.Rows.Count == 1, "back once the relay answers");
        Done(people);
    }

    static void Supersede()
    {
        var (relay, directory, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        Wait(people, 500);
        // A second game (or the plugin loaded again) with the same character, and so the same key.
        var again = new Person(relay, directory, "Ann", ann.Self, ann.Book);
        again.Knows(bea);
        Wait([.. people, again], 300);
        Assertions.Check(again.Directory.State == DirectoryState.Connected && ann.Directory.State == DirectoryState.Off && directory.Listed == 2 &&
                         ann.Directory.Problem?.StartsWith("Another Instant Pose took over your listing", StringComparison.Ordinal) == true,
            "the newer connection with your tag supersedes the older (4005), which stops and says so");
        Wait([.. people, again], 10_000);
        Assertions.Check(ann.Directory.State == DirectoryState.Off && again.Directory.State == DirectoryState.Connected && bea.Directory.Rows is [{ Trust: PeerTrust.Confirmed }],
            "the superseded one doesn't come back to fight it, and Bea still knows the newer one");
        Done([.. people, again]);
    }

    static void CharacterChange()
    {
        var (_, directory, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        Wait(people, 500);
        var old = ann.Directory.Tag;
        ann.Self = 777;
        Wait(people, 2100);
        Assertions.Check(ann.Directory.Tag == PresenceTags.Tag(777) && ann.Directory.Tag != old && ann.Directory.State == DirectoryState.Connected &&
                         directory.Listed == 2 && ann.Directory.Hellos == 2,
            "another character reconnects with the new tag");
        Assertions.Check(bea.Directory.Rows.Count == 0 && ann.Directory.Rows.Count == 0, "Bea knows the old character only: neither sees the other now");
        Done(people);
    }

    static void Masking()
    {
        var (_, _, people) = World("Ann", "Bea", "Cid");
        var (ann, bea, cid) = (people[0], people[1], people[2]);
        ann.Knows(cid);
        ann.Knows(bea, ContactKind.Party);
        ann.Contacts[^1] = ann.Contacts[^1] with { Synced = true };
        bea.Knows(ann);
        cid.Knows(ann);
        ann.Trusts(bea);
        ann.Trusts(cid);
        bea.Trusts(ann);
        ann.Hide = true;
        bea.Session.Create(bea.Me);
        Wait(people, 500);
        Assertions.Check(ann.Directory.Rows is [{ Name: "Party member 1", Kind: ContactKind.Party } party, { Name: "Friend 1", Kind: ContactKind.Friend } friend] &&
                         TogetherTexts.Flags(party) == "party, in a lobby, synced" && TogetherTexts.Flags(friend) == "friend",
            "Hide player names: Party member N and Friend N, party first; the hints: in a lobby, synced");
        bea.Directory.Invite(ann.Tag);
        Wait(people, 300);
        Assertions.Check(ann.Directory.Prompts is [{ Name: "Party member 1" } prompt] && TogetherTexts.Prompt(prompt) == "Party member 1 invites you to their lobby." &&
                         ann.Notices is ["Party member 1 invites you to their lobby."],
            "a prompt and its notification masked");
        ann.Directory.Join(bea.Tag);
        Wait([ann], 20_100);
        Assertions.Check(ann.Directory.Problem == "No answer from Bea." && ann.Directory.Shown(ann.Directory.Problem) == "No answer from Party member 1.",
            "a problem masked as the window shows it");
        ann.Hide = false;
        Assertions.Check(ann.Directory.Rows[0].Name == "Bea (Alpha)" && ann.Directory.Shown(ann.Directory.Problem) == "No answer from Bea.", "read live: shown again when off");
        Assertions.Check(TogetherTexts.Action(DirectoryAction.Asking)?.Label == "Asking…" && TogetherTexts.Action(DirectoryAction.Invited)?.Label == "Invited" &&
                         TogetherTexts.Action(DirectoryAction.None) == null,
            "the buttons' labels");
        Done(people);
    }

    static void LoadingScreen()
    {
        var (_, directory, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        ann.AskFirst = true;
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        bea.Directory.Join(ann.Tag);
        Wait(people, 300);
        var hellos = ann.Directory.Hellos;
        // A zone load: still logged in as Ann, the character and the lists not readable for a while.
        ann.Loading = true;
        Wait(people, 6000);
        Assertions.Check(ann.Directory.State == DirectoryState.Connected && ann.Directory.LoggedIn && ann.Directory.Prompts is [{ Kind: PromptKind.Knock, Name: "Bea" }] &&
                         ann.Directory.Rows is [{ Name: "Bea (Alpha)" }] && ann.Directory.Hellos == hellos && directory.Listed == 2 && bea.Directory.Rows.Count == 1,
            "a loading screen keeps the last contacts: still connected and listed, the prompt open, no hello sent");
        ann.Loading = false;
        Wait(people, 2100);
        ann.Directory.LetIn(bea.Tag);
        Wait(people, 300);
        Assertions.Check(bea.Session.State == TogetherState.Joined && bea.Session.LobbyId == ann.Session.LobbyId && ann.Directory.Hellos == hellos,
            "after it, the prompt still lets them in, and the same lists send nothing");
        ann.Loading = true;
        ann.Self = 777;
        Wait(people, 2100);
        Assertions.Check(ann.Directory.Tag == PresenceTags.Tag(777) && ann.Directory.State == DirectoryState.Connected && ann.Directory.Rows.Count == 0 &&
                         bea.Directory.Rows.Count == 0,
            "a loading screen as another character isn't the last read: the new tag connects");
        ann.LoggedIn = false;
        Wait(people, 2100);
        Assertions.Check(ann.Directory.State == DirectoryState.Off && !ann.Directory.LoggedIn, "a real logout still disconnects");
        Done(people);
    }

    static void TwoAdmissions()
    {
        var (_, _, people) = World("Ann", "Bea", "Cid", "Dee");
        var (ann, bea, cid, dee) = (people[0], people[1], people[2], people[3]);
        Friends(bea, ann, cid, dee);
        ann.Session.Create(ann.Me);
        cid.Session.Create(cid.Me);
        Wait(people, 500);
        bea.Directory.Join(ann.Tag);
        bea.Directory.Join(cid.Tag);
        Assertions.Check(bea.Directory.Rows.Count(row => row.Action == DirectoryAction.Asking) == 2, "two knocks at once");
        Wait(people, 500);
        Assertions.Check(bea.Session.State == TogetherState.Joined && bea.Session.LobbyId == ann.Session.LobbyId && ann.Session.Members.Count == 2 &&
                         cid.Session.Members.Count == 1 && bea.Directory.Problem == null && bea.Directory.Dropped == 1,
            $"both let in at once: the first code joins, the second is dropped, no second join closing the first ({bea.Directory.Dropped} dropped)");
        Done(people);

        (_, _, people) = World("Ann", "Bea", "Dee");
        (ann, bea, dee) = (people[0], people[1], people[2]);
        Friends(bea, ann, dee);
        ann.AskFirst = true;
        ann.Session.Create(ann.Me);
        dee.Session.Create(dee.Me);
        Wait(people, 500);
        // Dee's client freezes with the knock on its way; Ann asks first.
        bea.Directory.Join(dee.Tag);
        Wait([ann, bea], 10_000);
        bea.Directory.Join(ann.Tag);
        Wait([ann, bea], 10_100);
        Assertions.Check(bea.Directory.Problem == "No answer from Dee." && bea.Directory.Rows.Any(row => row.Tag == ann.Tag && row.Action == DirectoryAction.Asking),
            "one knock unanswered, the other still asking");
        ann.Directory.LetIn(bea.Tag);
        Wait([ann, bea], 300);
        Assertions.Check(bea.Session.State == TogetherState.Joined && bea.Session.LobbyId == ann.Session.LobbyId && bea.Directory.Problem == null,
            "let in: joined, and the unanswered knock's problem cleared");
        var dropped = bea.Directory.Dropped;
        Wait(people, 500);
        Assertions.Check(bea.Session.LobbyId == ann.Session.LobbyId && dee.Session.Members.Count == 1 && bea.Directory.Dropped == dropped + 1 && bea.Directory.Problem == null,
            "the frozen host's code, late: dropped (the knock ended with the first admission), still in the first lobby");
        Done(people);
    }

    static void LateCodeWhileConnecting()
    {
        var (_, _, people) = World("Ann", "Bea", "Cid");
        var (ann, bea, cid) = (people[0], people[1], people[2]);
        Friends(bea, ann, cid);
        ann.AskFirst = true;
        ann.Session.Create(ann.Me);
        cid.Session.Create(cid.Me);
        Wait(people, 500);
        bea.Directory.Join(ann.Tag);
        Wait(people, 20_100);
        Assertions.Check(bea.Directory.Problem == "No answer from Ann." && ann.Directory.Prompts.Count == 1, "the knock's wait ran out, the host's prompt still open");
        // Bea types Cid's code; Ann's Let in lands before Bea's session hears the relay's welcome.
        bea.Session.Join(cid.Session.Code!, bea.Me);
        Assertions.Check(bea.Session.State == TogetherState.Connecting && bea.Directory.Rows.Single(row => row.Tag == ann.Tag).Action == DirectoryAction.None,
            $"connecting to a typed code: no Join on the rows ({bea.Session.State})");
        ann.Directory.LetIn(bea.Tag);
        bea.Directory.Tick();
        Assertions.Check(bea.Session.State == TogetherState.Connecting &&
                         bea.Directory.Problem == "Ann let you in, but you're in a lobby now: leave it and ask again to join theirs.",
            $"a code while connecting is refused as being in a lobby ({bea.Directory.Problem})");
        Wait(people, 500);
        Assertions.Check(bea.Session.State == TogetherState.Joined && bea.Session.LobbyId == cid.Session.LobbyId && ann.Session.Members.Count == 1,
            "and the typed lobby stays joined");
        Done(people);
    }

    static void KnockFlood()
    {
        var (_, directory, people) = World("Ann");
        var ann = people[0];
        const ulong rawId = 4242;
        var rawTag = PresenceTags.Tag(rawId);
        ann.Contacts.Add(new DirectoryContact(rawId, "Raw", 40, ContactKind.Friend, true));
        ann.Session.Create(ann.Me);
        // A peer's client knocking ten times a second, straight on the directory.
        using var keys = new PresenceKeys();
        ann.Book.Confirm(rawTag, keys.PublicKey);
        using var raw = directory.Connect();
        var heard = new List<DirectoryFrame>();
        raw.Received += heard.Add;
        raw.Connect();
        raw.Hello(rawTag, keys.PublicKey, [ann.Tag], false);
        Wait(people, 500);
        raw.Pump();
        var annKey = heard.Last(frame => frame.Kind == DirectoryFrameKind.Peers).Peers!.Single().Key;
        using var seal = new PayloadCrypto(keys.PairKey(rawTag, ann.Tag, annKey)!);
        string Knock() => seal.Seal(DirectoryMessages.Encode(new DirectoryMessage(DirectoryMessage.Knock)));
        for (var i = 0; i < 10; i++)
        {
            raw.SendTo(ann.Tag, Knock());
            Wait(people, 100);
        }
        raw.Pump();
        var answers = heard.Where(frame => frame.Kind == DirectoryFrameKind.Message).ToList();
        Assertions.Check(answers.Count == 1 && ann.Directory.Dropped == 9 && seal.Open(answers[0].Payload!) is { } text &&
                         DirectoryMessages.Decode(text) is { Kind: DirectoryMessage.Answer },
            $"ten knocks in a second: one code back, nine ignored ({answers.Count} answers, {ann.Directory.Dropped} dropped)");
        Wait(people, 5000);
        raw.SendTo(ann.Tag, Knock());
        Wait(people, 100);
        raw.Pump();
        Assertions.Check(heard.Count(frame => frame.Kind == DirectoryFrameKind.Message) == 2, "past 5 s a knock is answered again");
        Done(people);
    }

    static void AnswerWhileReconnecting()
    {
        var (_, directory, people) = World("Ann", "Bea", "Cid");
        var (ann, bea, cid) = (people[0], people[1], people[2]);
        Friends(ann, bea, cid);
        ann.AskFirst = true;
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        bea.Directory.Join(ann.Tag);
        cid.Directory.Join(ann.Tag);
        Wait(people, 300);
        directory.Drop(ann.Tap!.Inner, LoopbackDirectory.CloseReason(LoopbackDirectory.TimedOut));
        Wait(people, 100);
        ann.Directory.LetIn(bea.Tag);
        ann.Directory.Decline(cid.Tag);
        Assertions.Check(ann.Directory.State == DirectoryState.Reconnecting && ann.Directory.Prompts.Count == 2 && ann.Directory.Problem == TogetherDirectory.NotConnected,
            $"Let in and Decline while reconnecting: both prompts stay, and why is said ({ann.Directory.Problem})");
        Wait(people, 1200);
        Assertions.Check(ann.Directory.State == DirectoryState.Connected && ann.Directory.Problem == null, "connected again, the problem goes");
        ann.Directory.LetIn(bea.Tag);
        ann.Directory.Decline(cid.Tag);
        Wait(people, 300);
        Assertions.Check(bea.Session.State == TogetherState.Joined && bea.Session.LobbyId == ann.Session.LobbyId && cid.Directory.Problem == "Ann didn't let you in." &&
                         ann.Directory.Prompts.Count == 0,
            "then both answers go");
        Done(people);
    }

    // ---- The rig ----

    /// <summary>A relay, a directory and a player per name (content ids 1, 2, …), none knowing anyone yet.</summary>
    static (LoopbackRelay Relay, LoopbackDirectory Directory, Person[] People) World(params string[] names)
    {
        var relay = new LoopbackRelay(() => Epoch);
        var directory = new LoopbackDirectory();
        return (relay, directory, [.. names.Select((name, i) => new Person(relay, directory, name, (ulong)i + 1))]);
    }

    /// <summary>The first person and every other know each other as friends, confirmed on both sides.</summary>
    static void Friends(Person first, params Person[] others)
    {
        Strangers(first, others);
        foreach (var other in others)
        {
            first.Trusts(other);
            other.Trusts(first);
        }
    }

    /// <summary>The first person and every other are on each other's friend list, not confirmed yet.</summary>
    static void Strangers(Person first, params Person[] others)
    {
        foreach (var other in others)
        {
            first.Knows(other);
            other.Knows(first);
        }
    }

    /// <summary><paramref name="milliseconds"/> of ticks, 100 ms apart, each person's session then directory, as in game.</summary>
    static void Wait(Person[] people, long milliseconds)
    {
        for (long passed = 0; passed < milliseconds; passed += 100)
            foreach (var person in people)
            {
                person.Now += 100;
                person.Session.Tick();
                person.Directory.Tick();
            }
    }

    static bool Says(Person person, string text) =>
        new[] { person.Directory.Problem, person.Session.Problem, person.Session.Note }.Concat(person.Notices)
            .Concat(person.Directory.Prompts.Select(TogetherTexts.Prompt)).Any(line => line?.Contains(text, StringComparison.Ordinal) == true);

    static void Done(Person[] people)
    {
        foreach (var person in people)
        {
            person.Directory.Dispose();
            person.Session.Dispose();
        }
    }

    /// <summary>One player: a session on the relay (poses never sent), and a directory reading their contacts, with their own clock.</summary>
    sealed class Person
    {
        public long Now = 1000;
        public readonly string Name;
        public ulong Self;
        public readonly List<DirectoryContact> Contacts = [];
        public bool Listed = true, AskFirst, LoggedIn = true, Hide, Broken, Loading;
        public readonly List<string> Notices = [];
        public readonly TogetherIdentity Me;
        public readonly TogetherSession Session;
        public readonly TogetherDirectory Directory;
        public readonly PresenceBook Book;
        public Tap? Tap;

        public Person(LoopbackRelay relay, LoopbackDirectory directory, string name, ulong self, PresenceBook? book = null)
            : this(relay.Connect, directory.Connect, name, self, book: book)
        {
        }

        /// <summary>A player on any relay and directory; <paramref name="clock"/> instead of <see cref="Now"/> (the live relay's real time).</summary>
        public Person(Func<string, ITransport> lobby, Func<IDirectoryLink> directory, string name, ulong self, Func<long>? clock = null, PresenceBook? book = null)
        {
            clock ??= () => Now;
            Book = book ?? new PresenceBook(null);
            Name = name;
            Self = self;
            Me = new TogetherIdentity("0.1.0.0", name, 40);
            var transforms = new ActorTransforms();
            var captures = new PoseCaptures();
            var gestures = new PoseGestures(new EditStore(), new PoseHistory(transforms), captures, transforms);
            var ids = new SyncIds(new NoActorResolver());
            var feed = new ChangeFeed(gestures, transforms, captures, new NoGame(), ids, clock);
            Session = new TogetherSession(lobby, ids, feed, new RemoteApply(new NoTarget(), ids, feed), clock);
            Directory = new TogetherDirectory(() => Broken ? new ClosedDirectoryLink("The relay couldn't be reached: test") : Tap = new Tap(directory()), Session,
                () => LoggedIn ? new DirectoryContacts(Self, Loading ? null : Contacts) : null, () => LoggedIn ? Me : null, () => Listed, () => AskFirst, Book, clock, Notices.Add,
                () => Hide, world => world == 40 ? "Alpha" : null);
        }

        public string Tag => PresenceTags.Tag(Self);

        public void Knows(Person other, ContactKind kind = ContactKind.Friend, bool near = true) => Contacts.Add(new DirectoryContact(other.Self, other.Name, 40, kind, near));

        public string Key
        {
            get
            {
                using var keys = Book.Keys(Tag);
                return keys.PublicKey;
            }
        }

        public void Trusts(Person other) => Book.Confirm(other.Tag, other.Key);
    }

    /// <summary>A link that passes everything on, records what was sent, and raises frames a test injects (a relay that misbehaves).</summary>
    sealed class Tap : IDirectoryLink
    {
        private readonly Queue<DirectoryFrame> injected = [];

        public Tap(IDirectoryLink inner)
        {
            Inner = inner;
            inner.Received += frame => Received?.Invoke(frame);
            inner.Closed += reason =>
            {
                ClosedWith = reason;
                Closed?.Invoke(reason);
            };
        }

        public IDirectoryLink Inner { get; }

        /// <summary>Why the connection closed, as the link said it.</summary>
        public string? ClosedWith { get; private set; }

        public readonly List<string> Sent = [];

        public event Action<DirectoryFrame>? Received;

        public event Action<string>? Closed;

        public bool IsOpen => Inner.IsOpen;

        public void Inject(DirectoryFrame frame) => injected.Enqueue(frame);

        public void Connect() => Inner.Connect();

        public void Hello(string tag, string key, IReadOnlyCollection<string> allow, bool lobby)
        {
            Sent.Add("hello");
            Inner.Hello(tag, key, allow, lobby);
        }

        public void SendTo(string to, string payload)
        {
            Sent.Add(to);
            Inner.SendTo(to, payload);
        }

        public void Pump()
        {
            Inner.Pump();
            while (injected.TryDequeue(out var frame))
                Received?.Invoke(frame);
        }

        public void Close() => Inner.Close();

        public void Dispose() => Inner.Dispose();
    }

    sealed class NoGame : ITogetherGame
    {
        public bool Owned(int objectIndex) => false;

        public IEnumerable<int> OwnedActors => [];

        public IReadOnlyDictionary<string, MotionTransform>? FullPose(int objectIndex) => null;

        public ActorTransform? ModelNow(int objectIndex) => null;

        public bool ModelSet(int objectIndex) => false;
    }

    sealed class NoTarget : IRemoteApplyTarget
    {
        public ApplyResult ApplyPose(int objectIndex, PoseFile pose) => ApplyResult.Applied;

        public ApplyResult ApplyModel(int objectIndex, ActorTransform value) => ApplyResult.Applied;
    }
}
