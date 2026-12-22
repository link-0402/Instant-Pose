using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// Who the directory takes for a friend: the first knock from each always asks and Let in confirms them, someone else listed under a friend's tag
/// (anyone who knows the content id can be) gets no code by themselves, not with a copy of the friend's public key either, and can't take over
/// a prompt being answered or a knock's answer; an invite to someone not confirmed asks before it sends the code; and the keys kept on disk.
/// </summary>
internal static partial class TogetherDirectoryScenarios
{
    static void FirstKnockAsks()
    {
        var (_, _, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Strangers(ann, bea);
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        Assertions.Check(TogetherTexts.Flags(ann.Directory.Rows[0]) == "friend, not confirmed yet" && ann.Directory.Rows[0].Trust == PeerTrust.New, "a friend never confirmed: said on the row");
        bea.Directory.Join(ann.Tag);
        Wait(people, 300);
        const string Asked = "Bea asks to join your lobby. This is the first time, so check with them that it's really them.";
        Assertions.Check(ann.Directory.Prompts is [{ Kind: PromptKind.Knock, Trust: PeerTrust.New } prompt] && TogetherTexts.Prompt(prompt) == Asked && ann.Notices.SequenceEqual([Asked]) &&
                         !bea.Session.InLobby,
            "the first knock asks, though Ask before letting them in is off");
        ann.Directory.LetIn(bea.Tag);
        Wait(people, 300);
        Assertions.Check(bea.Session.LobbyId == ann.Session.LobbyId && bea.Session.State == TogetherState.Joined && TogetherTexts.Flags(ann.Directory.Rows[0]) == "friend, in a lobby",
            "Let in joins and confirms them");
        bea.Session.Leave();
        Wait(people, 5100);
        bea.Directory.Join(ann.Tag);
        Wait(people, 300);
        Assertions.Check(bea.Session.State == TogetherState.Joined && ann.Directory.Prompts.Count == 0 && ann.Notices.Count == 1, "the next knock is let in at once");
        Assertions.Check(bea.Directory.Rows[0].Trust == PeerTrust.New, "Bea never confirmed Ann: joining on your own knock doesn't");
        Done(people);
    }

    static void AnotherKeyAsks()
    {
        var (_, directory, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        using var other = new Impostor(directory, bea.Tag, ann);
        Wait(people, 200);
        Assertions.Check(bea.Directory.State == DirectoryState.Off && ann.Directory.Rows is [{ Trust: PeerTrust.Changed } row] && TogetherTexts.Flags(row) == "friend, not who you confirmed",
            "someone else listed under Bea's tag: the row says it isn't who was confirmed");
        other.Say(new DirectoryMessage(DirectoryMessage.Knock));
        Wait(people, 200);
        const string Asked = "Bea asks to join your lobby. This isn't the Instant Pose you confirmed as theirs: check with them that it's really them.";
        Assertions.Check(ann.Directory.Prompts is [{ Kind: PromptKind.Knock, Trust: PeerTrust.Changed }] && ann.Notices.SequenceEqual([Asked]) && other.Heard.Count == 0,
            "their knock asks and warns, and gets no code");
        ann.Directory.Decline(bea.Tag);
        Wait(people, 5100);
        Assertions.Check(other.Heard is [{ Kind: DirectoryMessage.No, Why: DirectoryMessage.Declined }], "declined, they are told so and nothing else");

        // The prompt still open, Bea is back: Let in was asked about someone else.
        other.Say(new DirectoryMessage(DirectoryMessage.Knock));
        Wait(people, 200);
        Return(bea, people);
        var sent = ann.Tap!.Sent.Count;
        ann.Directory.LetIn(bea.Tag);
        Wait(people, 300);
        Assertions.Check(ann.Directory.Problem == "Someone else goes by Bea's name since you were asked: nothing was sent." && ann.Directory.Prompts.Count == 0 && !bea.Session.InLobby &&
                         ann.Tap.Sent.Count == sent && ann.Directory.Rows is [{ Trust: PeerTrust.Confirmed }],
            "Let in once the key is another: nothing sent, nobody new confirmed, and it says why");
        Wait(people, 5100);
        bea.Directory.Join(ann.Tag);
        Wait(people, 300);
        Assertions.Check(bea.Session.LobbyId == ann.Session.LobbyId && bea.Session.State == TogetherState.Joined, "Bea herself is let in at once as before");
        Done(people);
    }

    static void CopiedKey()
    {
        var (_, directory, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        using var other = new Impostor(directory, bea.Tag, ann, bea.Key);
        Wait(people, 200);
        var sent = ann.Tap!.Sent.Count;
        other.Say(new DirectoryMessage(DirectoryMessage.Knock));
        Wait(people, 300);
        Assertions.Check(ann.Directory.Rows is [{ Trust: PeerTrust.Confirmed }] && ann.Directory.Dropped == 1 && ann.Tap.Sent.Count == sent && ann.Directory.Prompts.Count == 0,
            "Bea's public key shown by someone without her private one: their knock doesn't open, and gets no answer");
        ann.Directory.Invite(bea.Tag);
        Wait(people, 200);
        Assertions.Check(ann.Tap.Sent.Count == sent + 1 && other.Heard.Count == 0 && other.Unread.Count == 1, "an invite sent to it is one they can't read");
        // The pair's key is the same both ways: Ann's own invite sent back opens on her side.
        ann.Session.Leave();
        other.Return(other.Unread[0]);
        Wait(people, 200);
        Assertions.Check(ann.Directory.Dropped == 2 && ann.Directory.Prompts.Count == 0 && ann.Notices.Count == 0, "nor sent back to her as an invite from Bea");
        Done(people);
    }

    static void PromptKeepsItsKey()
    {
        foreach (var confirmed in new[] { false, true })
        {
            var (_, directory, people) = World("Ann", "Bea");
            var (ann, bea) = (people[0], people[1]);
            if (confirmed)
                Friends(ann, bea);
            else
                Strangers(ann, bea);
            ann.AskFirst = true;
            ann.Session.Create(ann.Me);
            Wait(people, 500);
            bea.Directory.Join(ann.Tag);
            Wait(people, 5100);
            // While Ann checks with Bea, who says yes, someone else takes Bea's place and knocks.
            using var other = new Impostor(directory, bea.Tag, ann);
            Wait(people, 200);
            other.Say(new DirectoryMessage(DirectoryMessage.Knock));
            Wait(people, 200);
            if (confirmed)
                Assertions.Check(ann.Directory.Prompts is [{ Trust: PeerTrust.Confirmed }] && ann.Directory.Dropped == 1 && ann.Notices.Count == 1, "a knock from another key doesn't take over a confirmed one's prompt");
            else
                Assertions.Check(ann.Directory.Prompts.Count == 0 && ann.Directory.Dropped == 1 &&
                                 ann.Directory.Problem == "Two different players asked under Bea's name, so both were turned away. Check with Bea, then have them ask again.",
                    "with neither confirmed, a knock from another key closes the prompt and says there are two");
            ann.Directory.LetIn(bea.Tag);
            Wait(people, 200);
            Assertions.Check(other.Heard.Count == 0 && ann.Book.Trust(bea.Tag, other.Key) != PeerTrust.Confirmed && !ann.Directory.IsOpen(PromptKind.Knock, bea.Tag), "and Let in sends them nothing");
            Done(people);
        }

        // The other way round: the confirmed one's knock does take over a prompt someone else opened.
        var (_, again, both) = World("Ann", "Bea");
        var (host, friend) = (both[0], both[1]);
        Friends(host, friend);
        host.AskFirst = true;
        host.Session.Create(host.Me);
        Wait(both, 500);
        using var first = new Impostor(again, friend.Tag, host);
        Wait(both, 200);
        first.Say(new DirectoryMessage(DirectoryMessage.Knock));
        Wait(both, 200);
        Return(friend, both);
        Wait(both, 5100);
        friend.Directory.Join(host.Tag);
        Wait(both, 300);
        host.Directory.LetIn(friend.Tag);
        Wait(both, 300);
        Assertions.Check(friend.Session.LobbyId == host.Session.LobbyId && friend.Session.State == TogetherState.Joined && first.Heard.Count == 0, "a confirmed friend's knock takes the prompt over, and Let in lets them in");
        Done(both);
    }

    static void InviteKeepsItsKey()
    {
        var theirs = LobbyCode.Display(LobbyCode.New());
        var (_, directory, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Strangers(ann, bea);
        Wait(people, 500);
        using var other = new Impostor(directory, bea.Tag, ann);
        Wait(people, 200);
        other.Say(new DirectoryMessage(DirectoryMessage.Invite, theirs));
        Wait(people, 200);
        Assertions.Check(ann.Directory.Prompts is [{ Kind: PromptKind.Invite, Trust: PeerTrust.New }], "an invite from someone else under Bea's tag, before Bea was ever confirmed: it says it's the first time");
        Return(bea, people);
        ann.Directory.AcceptInvite(bea.Tag);
        Wait(people, 300);
        Assertions.Check(ann.Session.State == TogetherState.Idle && ann.Directory.Problem == "Someone else goes by Bea's name since you were asked: you didn't join." &&
                         ann.Directory.Rows is [{ Trust: PeerTrust.New }] && ann.Book.Trust(bea.Tag, other.Key) == PeerTrust.New,
            "Join once Bea herself is listed again: not joined, and neither confirmed");
        Done(people);

        // A confirmed friend's invite is theirs, though someone else is listed under their tag by the time it is answered.
        (_, directory, people) = World("Ann", "Bea");
        (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        bea.Session.Create(bea.Me);
        Wait(people, 500);
        bea.Directory.Invite(ann.Tag);
        Wait(people, 200);
        using var later = new Impostor(directory, bea.Tag, ann);
        Wait(people, 200);
        later.Say(new DirectoryMessage(DirectoryMessage.Invite, theirs));
        Wait(people, 200);
        ann.Directory.AcceptInvite(bea.Tag);
        Wait(people, 300);
        Assertions.Check(ann.Session.LobbyId == bea.Session.LobbyId && ann.Session.State == TogetherState.Joined && ann.Book.Trust(bea.Tag, bea.Key) == PeerTrust.Confirmed,
            "a confirmed friend's invite still joins theirs, and they stay confirmed");
        Done(people);
    }

    static void AnswerFromAnotherKey()
    {
        var (_, directory, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Friends(ann, bea);
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        bea.Directory.Join(ann.Tag);
        // Ann's client hasn't answered when someone else takes her place and answers with a lobby of theirs.
        using var other = new Impostor(directory, ann.Tag, bea);
        Wait([bea], 200);
        other.Say(new DirectoryMessage(DirectoryMessage.Answer, LobbyCode.Display(LobbyCode.New())));
        other.Say(new DirectoryMessage(DirectoryMessage.No, Why: DirectoryMessage.Declined));
        Wait([bea], 200);
        Assertions.Check(bea.Session.State == TogetherState.Idle && bea.Directory.Dropped == 2 && bea.Directory.Problem == null, "an answer from another key than the one knocked on is dropped");
        Done(people);
    }

    static void InviteUnconfirmed()
    {
        var (_, _, people) = World("Ann", "Bea");
        var (ann, bea) = (people[0], people[1]);
        Strangers(ann, bea);
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        var sent = ann.Tap!.Sent.Count;
        ann.Directory.Invite(bea.Tag);
        Wait(people, 300);
        Assertions.Check(ann.Directory.Prompts is [{ Kind: PromptKind.Send, Trust: PeerTrust.New } prompt] && ann.Tap.Sent.Count == sent && ann.Notices.Count == 0 && bea.Directory.Prompts.Count == 0 &&
                         TogetherTexts.Prompt(prompt) == "Send Bea your lobby's code? This is the first time, so check with them that it's really them." && !Says(ann, ann.Session.Code!),
            "Invite on someone not confirmed asks first; nothing sent, no notification");
        ann.Directory.CancelInvite(bea.Tag);
        Assertions.Check(ann.Directory.Prompts.Count == 0 && ann.Directory.Rows is [{ Action: DirectoryAction.Invite, Trust: PeerTrust.New }], "Cancel sends nothing and confirms nobody");
        ann.Directory.Invite(bea.Tag);
        ann.Session.Leave();
        Wait(people, 200);
        Assertions.Check(ann.Directory.Prompts.Count == 0, "the lobby left, the question goes");
        ann.Session.Create(ann.Me);
        Wait(people, 500);
        ann.Directory.Invite(bea.Tag);
        ann.Directory.SendInvite(bea.Tag);
        Wait(people, 300);
        Assertions.Check(ann.Directory.Rows is [{ Action: DirectoryAction.Invited, Trust: PeerTrust.Confirmed }] && bea.Directory.Prompts is [{ Kind: PromptKind.Invite, Trust: PeerTrust.New }],
            "Send sends it and confirms them");
        bea.Directory.AcceptInvite(ann.Tag);
        Wait(people, 300);
        Assertions.Check(bea.Session.LobbyId == ann.Session.LobbyId && bea.Session.State == TogetherState.Joined && bea.Directory.Rows is [{ Trust: PeerTrust.Confirmed }], "Join on the invite confirms the one who sent it");
        bea.Session.Leave();
        Wait(people, 31_000);
        ann.Directory.Invite(bea.Tag);
        Wait(people, 300);
        Assertions.Check(ann.Directory.Prompts.Count == 0 && bea.Directory.Prompts is [{ Kind: PromptKind.Invite, Trust: PeerTrust.Confirmed }], "the next invite goes at once");
        Done(people);
    }

    static void KeysKept()
    {
        static string Key(PresenceBook book, string tag)
        {
            using var keys = book.Keys(tag);
            return keys.PublicKey;
        }

        var folder = Path.Combine(Path.GetTempPath(), $"instantpose-keys-{Guid.NewGuid():N}");
        var file = Path.Combine(folder, PresenceBook.FileName);
        var warned = new List<string>();
        try
        {
            var book = new PresenceBook(folder, warned.Add);
            var (a, b) = (Key(book, TagA), Key(book, TagB));
            book.Confirm(TagOne, "theirs");
            var later = new PresenceBook(folder, warned.Add);
            Assertions.Check(Key(book, TagA) == a && Key(later, TagA) == a && Key(later, TagB) == b && a != b && later.Trust(TagOne, "theirs") == PeerTrust.Confirmed &&
                             later.Trust(TagOne, "other") == PeerTrust.Changed && later.Trust(TagA, "theirs") == PeerTrust.New,
                "a key per character and each confirmed one, the same after a restart");
            using (var before = book.Keys(TagA))
            using (var after = later.Keys(TagA))
            using (var peer = new PresenceKeys())
                Assertions.Check(before.PairKey(TagA, TagB, peer.PublicKey) is { } pair && pair.SequenceEqual(after.PairKey(TagA, TagB, peer.PublicKey)!), "the kept key opens the same pairs");

            // Two games on one folder: each keeps what the other wrote.
            book.Confirm(TagA, "from one");
            later.Confirm(TagB, "from the other");
            var third = new PresenceBook(folder, warned.Add);
            Assertions.Check(third.Trust(TagA, "from one") == PeerTrust.Confirmed && third.Trust(TagB, "from the other") == PeerTrust.Confirmed && Key(third, TagA) == a && warned.Count == 0,
                "two games on the same folder don't undo each other");

            File.WriteAllText(file, "{ \"Own\": ");
            var damaged = new PresenceBook(folder, warned.Add);
            var made = Key(damaged, TagA);
            Assertions.Check(made != a && File.ReadAllText(file + ".bak") == "{ \"Own\": " && warned.Count > 0 && Key(new PresenceBook(folder), TagA) == made,
                "a damaged file is kept as .bak and said, and a new key made and kept");
            File.WriteAllText(file, $$"""{"Version":1,"Confirmed":{"{{TagOne}}":null},"Own":{"{{TagA}}":null,"{{TagB}}":"AAAA" } }""");
            var edited = new PresenceBook(folder);
            Assertions.Check(Key(edited, TagA).Length > 0 && Key(edited, TagB).Length > 0 && edited.Trust(TagOne, "theirs") == PeerTrust.New, "an entry that isn't a key is made anew");

            // A file held by another program is left alone: no write is even tried, which would drop what couldn't be read.
            var text = File.ReadAllText(file);
            warned.Clear();
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
                new PresenceBook(folder, warned.Add).Confirm(TagOne, "theirs");
            Assertions.Check(File.ReadAllText(file) == text && warned.Count > 0 && warned.All(line => line.Contains("couldn't be read")), "a file that can't be read now isn't written over");

            // Readable but not replaceable for a moment: the key confirmed then wins over the older one in the file, and is saved with the next.
            var owing = new PresenceBook(folder, warned.Add);
            owing.Confirm(TagOne, "old");
            warned.Clear();
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                owing.Confirm(TagOne, "new");
            Assertions.Require(warned.Any(line => line.Contains("couldn't be saved")), "the write failed");
            owing.Confirm(TagA, "another");
            Assertions.Check(owing.Trust(TagOne, "new") == PeerTrust.Confirmed && new PresenceBook(folder).Trust(TagOne, "new") == PeerTrust.Confirmed, "a key confirmed while the file couldn't be written isn't undone by it");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        var memory = new PresenceBook(null);
        Assertions.Check(Key(memory, TagA) == Key(memory, TagA), "without a folder a key stays for the run");
    }

    /// <summary>The person listed again after another connection took their tag: listing off and on.</summary>
    static void Return(Person person, Person[] people)
    {
        person.Listed = false;
        Wait(people, 200);
        person.Listed = true;
        Wait(people, 300);
    }

    /// <summary>Someone else on the directory under a player's tag, with their own key (or showing <c>shown</c>, a copy of the player's public one).</summary>
    sealed class Impostor : IDisposable
    {
        private readonly PresenceKeys keys = new();
        private readonly IDirectoryLink link;
        private readonly PayloadCrypto seal;
        private readonly string to;
        private readonly List<DirectoryMessage> heard = [];
        private readonly List<string> unread = [];

        public Impostor(LoopbackDirectory directory, string tag, Person victim, string? shown = null)
        {
            to = victim.Tag;
            seal = new PayloadCrypto(keys.PairKey(tag, to, victim.Key)!);
            link = directory.Connect();
            link.Received += frame =>
            {
                if (frame.Kind != DirectoryFrameKind.Message)
                    return;
                if (seal.Open(frame.Payload!) is { } plaintext && DirectoryMessages.Decode(plaintext) is { } message)
                    heard.Add(message);
                else
                    unread.Add(frame.Payload!);
            };
            link.Connect();
            link.Hello(tag, shown ?? keys.PublicKey, [to], false);
        }

        public string Key => keys.PublicKey;

        /// <summary>The messages to them they could open; <see cref="Unread"/> has the ones they couldn't, sealed.</summary>
        public IReadOnlyList<DirectoryMessage> Heard
        {
            get
            {
                link.Pump();
                return heard;
            }
        }

        public IReadOnlyList<string> Unread
        {
            get
            {
                link.Pump();
                return unread;
            }
        }

        public void Say(DirectoryMessage message) => link.SendTo(to, seal.Seal(DirectoryMessages.Encode(message)));

        /// <summary>A sealed message sent back as it came.</summary>
        public void Return(string payload) => link.SendTo(to, payload);

        public void Dispose()
        {
            link.Dispose();
            seal.Dispose();
            keys.Dispose();
        }
    }
}
