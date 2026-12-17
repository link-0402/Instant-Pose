using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together's G5b (gpose-together-map section 3.14): the lock view the editors read (<see cref="TogetherLocks"/>) over the loopback relay,
/// another member's lock on a light, prop or camera shown with their name (masked under Hide player names), nothing for your own, cleared on
/// expiry and on leave; the camera list refusing edits on it as the panel and the Bridge's undo do; what each member is doing; and the
/// window's words (<see cref="TogetherTexts"/>).
/// </summary>
internal static partial class TogetherScenarios
{
    static void RunLocks()
    {
        Scenarios.Run(LocksShowHolder);
        Scenarios.Run(LocksExpireAndLeave);
        Scenarios.Run(LocksRefuseCameraEdits);
        Scenarios.Run(LocksPresence);
        Scenarios.Run(TogetherWindowTexts);
        Scenarios.Run(LocksCrossingGrabs);
        Scenarios.Run(MaskedWithoutTheWindow);
    }

    /// <summary>Two grabs of one light crossing in flight: the one the relay took first wins on both sides, so only one of them is refused.</summary>
    static void LocksCrossingGrabs()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        var players = Lobby(relay, a, b);
        var light = a.Rig().AddLight();
        Tick(players, 30);
        var id = a.Rig().Sync.IdOf(SceneKind.Light, light)!.Value;
        var (obj, bLight) = (id.ToString("D"), b.Rig().LightOf(id));
        Assertions.Require(a.Session.Locks.Count == 0 && b.Session.Locks.Count == 0, "nobody holds the light");
        // Bea grabs it before she has read Ada's grab (held in flight toward her); Ada's went through the relay first.
        b.Wire!.Paused = true;
        a.Rig().SetRange(light, 3);
        b.Rig().SetRange(bLight, 5);
        Tick(players, 1);
        b.Wire.Paused = false;
        Tick(players, 2);
        Assertions.Check(a.Session.LockOwner(obj) == a.Session.You && b.Session.LockOwner(obj) == a.Session.You,
            $"crossing grabs: both say Ada holds it (Ada's side {a.Session.LockOwner(obj)}, Bea's {b.Session.LockOwner(obj)}, Ada is {a.Session.You})");
        Assertions.Check(Locks(a).Refusal(SceneKind.Light, light) == null && Locks(b).Refusal(SceneKind.Light, bLight) == "Ada is editing this light.",
            "so only Bea is refused");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>Hide player names masks a refusal's and a declined request's names from the session's own record, with no window ever drawn.</summary>
    static void MaskedWithoutTheWindow()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2, plugin: "0.2.0.0"));
        Lobby(relay, a, b);
        var (aView, bView) = (new TogetherLocks(() => a.Session, () => true), new TogetherLocks(() => b.Session, () => true));
        Assertions.Check(a.Session.Problem is { } refused && refused.Contains("Bea") && aView.Shown(refused) is { } masked && !masked.Contains("Bea") &&
                         masked.Contains($"Member {a.Session.Named[("Bea", 40)]}"),
            $"a refused version: the problem names Bea; masked from the session's names ({aView.Shown(a.Session.Problem)})");
        Assertions.Check(b.Session.State == TogetherState.Closed && b.Session.Problem is { } closed && closed.Contains("Ada") && bView.Shown(closed) is { } shut && !shut.Contains("Ada"),
            $"the newer side closed by it: masked after the close too ({bView.Shown(b.Session.Problem)})");
        a.Session.Dispose();
        b.Session.Dispose();

        var (c, d) = (new Player(relay, "Cid", 3), new Player(relay, "Dee", 4));
        var players = Lobby(relay, c, d);
        d.Session.RequestControl();
        Tick(players, 2);
        c.Session.AnswerControl(d.Session.You, false);
        Tick(players, 2);
        var dView = new TogetherLocks(() => d.Session, () => true);
        Assertions.Check(d.Session.Note is { } note && note.Contains("Cid") && dView.Shown(note) == $"Member {c.Session.You} declined your request for the controller role.",
            $"a declined request: masked ({dView.Shown(d.Session.Note)})");
        foreach (var player in players)
            player.Session.Dispose();
    }

    /// <summary>The lock view on the player's session, with Hide player names as <paramref name="hide"/> says, naming lights "Lamp N".</summary>
    static TogetherLocks Locks(Player player, Func<bool>? hide = null) =>
        new(() => player.Session, hide ?? (() => false), (kind, local) => kind == SceneKind.Light ? $"Lamp {local}" : null);

    static void LocksShowHolder()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        var players = Lobby(relay, a, b);
        var light = a.Rig().AddLight();
        var prop = a.Rig().AddProp();
        Tick(players, 15);
        var bLight = b.Rig().LightOf(a.Rig().Sync.IdOf(SceneKind.Light, light)!.Value);
        var bProp = b.Rig().Sync.LocalOf(a.Rig().Sync.IdOf(SceneKind.Prop, prop)!.Value)!.Value;
        var (aView, bView) = (Locks(a), Locks(b));
        Assertions.Check(bView.Holder(SceneKind.Light, bLight) == null && bView.Refusal(SceneKind.Prop, bProp) == null, "idle: nobody editing");

        a.Rig().SetRange(light, 3);
        Tick(players, 2);
        Assertions.Check(bView.Holder(SceneKind.Light, bLight) is { Name: "Ada" } who && who.Member == a.Session.You,
            $"Ada changes the light: Bea sees her editing it ({bView.Holder(SceneKind.Light, bLight)})");
        Assertions.Check(bView.Refusal(SceneKind.Light, bLight) == "Ada is editing this light." && bView.Mark(SceneKind.Light, bLight) == "Ada editing",
            $"the refusal and the row's mark name her ({bView.Refusal(SceneKind.Light, bLight)} / {bView.Mark(SceneKind.Light, bLight)})");
        Assertions.Check(bView.Holder(SceneKind.Prop, bProp) == null, "the prop she didn't touch stays free");
        Assertions.Check(aView.Holder(SceneKind.Light, light) == null && aView.Refusal(SceneKind.Light, light) == null,
            "Ada herself: nothing shown or refused on her own lock");

        var hide = true;
        var masked = Locks(b, () => hide);
        Assertions.Check(masked.Refusal(SceneKind.Light, bLight) == $"Member {a.Session.You} is editing this light." &&
                         masked.Mark(SceneKind.Light, bLight) == $"Member {a.Session.You} editing" && masked.Name(a.Session.You) == $"Member {a.Session.You}",
            $"Hide player names: masked as Member N ({masked.Refusal(SceneKind.Light, bLight)})");
        Assertions.Check(masked.Shown("Another connection in this lobby claims your character, Ada (40): leave and join again.") == $"Another connection in this lobby claims your character, Member {a.Session.You}: leave and join again." &&
                         masked.Shown("Ada declined your request for the controller role.") == $"Member {a.Session.You} declined your request for the controller role.",
            "Hide player names: the session's problem and note masked too");
        Assertions.Check(masked.Name(99, "Cid") == "Member 99", "a member who left (a held stand-in): masked as Member N");
        hide = false;
        Assertions.Check(masked.Name(99, "Cid") == "Cid", "and named when names show");
        Assertions.Check(masked.Mark(SceneKind.Light, bLight) == "Ada editing", "the setting read live: turned off, her name again");
        Assertions.Check(masked.Shown("Ada declined your request for the controller role.") == "Ada declined your request for the controller role.", "and the note unmasked");

        a.Rig().Props.SetHidden(prop, true);
        Tick(players, 2);
        Assertions.Check(bView.Refusal(SceneKind.Prop, bProp) == "Ada is editing this prop.", "the prop she hides: refused too");
        Tick(players, 20);
        Assertions.Check(bView.Holder(SceneKind.Light, bLight) == null && bView.Holder(SceneKind.Prop, bProp) == null, "a second idle: she let go, both free again");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void LocksExpireAndLeave()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        var players = Lobby(relay, a, b);
        var light = a.Rig().AddLight();
        Tick(players, 15);
        var bLight = b.Rig().LightOf(a.Rig().Sync.IdOf(SceneKind.Light, light)!.Value);
        var bView = Locks(b);
        a.Rig().SetRange(light, 3);
        Tick(players, 2);
        // Ada goes silent holding it (her connection half-open): no give-back comes.
        DropWire(relay, a, null, linger: true);
        Tick([b], 20);
        Assertions.Check(bView.Mark(SceneKind.Light, bLight) == "Ada editing", "silent 2 s: still hers");
        b.Now += TogetherSession.LockExpiry;
        Assertions.Check(b.Session.LockOwner(a.Rig().Sync.IdOf(SceneKind.Light, light)!.Value.ToString("D")) == a.Session.You && bView.Holder(SceneKind.Light, bLight) == null,
            "silent past the expiry, before the tick drops it: shown free already");
        Tick([b], 1);
        Assertions.Check(b.Session.Locks.Count == 0 && bView.Refusal(SceneKind.Light, bLight) == null, "the tick dropped it: free");

        b.Session.Dispose();

        // In another lobby Cid edits Dee's light, then Dee leaves: nothing shown out of a lobby.
        var (c, d) = (new Player(relay, "Cid", 3, scene: true), new Player(relay, "Dee", 4, scene: true));
        var others = Lobby(relay, c, d);
        var cLight = c.Rig().AddLight();
        Tick(others, 15);
        var dLight = d.Rig().LightOf(c.Rig().Sync.IdOf(SceneKind.Light, cLight)!.Value);
        var dView = Locks(d);
        c.Rig().SetRange(cLight, 4);
        Tick(others, 2);
        Assertions.Check(dView.Mark(SceneKind.Light, dLight) == "Cid editing" && dView.Doing(c.Session.You).Count == 1, "Cid edits it: Dee sees him");
        d.Session.Leave();
        Assertions.Check(dView.Holder(SceneKind.Light, dLight) == null && dView.Doing(c.Session.You).Count == 0, "Dee left: nothing shown");
        Assertions.Check(new TogetherLocks(() => null, () => false).Holder(SceneKind.Light, dLight) == null, "no session (Together not running): nothing");
        foreach (var player in others)
            player.Session.Dispose();
    }

    /// <summary>The camera list refuses an edit, undo and redo on the camera another member is editing; the panel greys on the same refusal and the Bridge's undo returns it.</summary>
    static void LocksRefuseCameraEdits()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        var players = Lobby(relay, a, b);
        var camera = a.Rig().AddCamera();
        Tick(players, 15);
        var bCamera = b.Rig().Sync.LocalOf(a.Rig().Sync.IdOf(SceneKind.Camera, camera)!.Value)!.Value;
        var bView = Locks(b);
        var cameras = b.Rig().Cameras;
        cameras.HeldBy = id => bView.Refusal(SceneKind.Camera, id);
        cameras.Select(bCamera);
        Tick(players, 15);
        Assertions.Check(cameras.Current.Id == bCamera && cameras.EditRefusal == null, "Bea on the shared camera: free to edit");

        a.Rig().Cameras.Rename(camera, "Wide");
        Tick(players, 2);
        Assertions.Check(cameras.EditRefusal == "Ada is editing this camera." && !cameras.CanUndo && !cameras.CanRedo &&
                         cameras.Undo() == "Ada is editing this camera." && cameras.Edit(_ => null) == "Ada is editing this camera.",
            $"Ada renames it: Bea's edits, undo and redo refused with her name ({cameras.EditRefusal})");
        // The camera Bea looks through takes another's change once she switches away (3.10); the refusal doesn't hold it up.
        cameras.Select(cameras.Cameras.First(other => other.Id != bCamera).Id);
        Tick(players, 2);
        Assertions.Check(cameras.Find(bCamera)!.Name == "Wide" && bView.Refusal(SceneKind.Camera, bCamera) != null,
            $"her rename reached Bea's camera while it is held (the lobby's applies skip the refusal): {cameras.Find(bCamera)!.Name}");
        Assertions.Check(a.Rig().Cameras.EditRefusal == null, "Ada's own camera list: no refusal (no lock view set, as without Together)");
        Tick(players, 20);
        Assertions.Check(cameras.EditRefusal == null, "she let go: Bea may edit again");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void LocksPresence()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1, scene: true), new Player(relay, "Bea", 2, scene: true));
        var players = Lobby(relay, a, b);
        var light = a.Rig().AddLight();
        var camera = a.Rig().AddCamera();
        Tick(players, 15);
        var bLight = b.Rig().LightOf(a.Rig().Sync.IdOf(SceneKind.Light, light)!.Value);
        var bView = Locks(b);
        Assertions.Check(bView.Doing(a.Session.You).Count == 0, "idle: Ada doing nothing");
        a.Rig().SetRange(light, 3);
        a.Rig().Cameras.Rename(camera, "Wide");
        a.Session.Send(new LockPayload(a.Character.ToString("D"), true));
        Tick(players, 2);
        var doing = bView.Doing(a.Session.You);
        Assertions.Check(doing.Contains($"editing Lamp {bLight}") && doing.Contains("editing a camera") && doing.Contains("posing") && doing.Count == 3,
            $"Ada edits a light and a camera and poses: each said, by its name where the list gives one ({string.Join(" | ", doing)})");
        Assertions.Check(Locks(a).Doing(b.Session.You).Count == 0, "Bea does nothing");
        foreach (var player in players)
            player.Session.Dispose();
    }

    static void TogetherWindowTexts()
    {
        const string placeholder = "wss://instantpose-together.example.workers.dev";
        Assertions.Check(TogetherTexts.RelayProblem(placeholder, placeholder)?.StartsWith("GPose Together isn't set up yet", StringComparison.Ordinal) == true &&
                         TogetherTexts.RelayProblem("  ", placeholder) != null,
            "the placeholder or nothing: not set up yet, Create and Join greyed");
        Assertions.Check(TogetherTexts.RelayProblem("not an address", placeholder) is { } bad && bad.Contains("wss://", StringComparison.Ordinal),
            "not a relay address: said");
        Assertions.Check(TogetherTexts.RelayProblem("wss://relay.example.net", placeholder) == null && TogetherTexts.RelayProblem("https://relay.example.net/", placeholder) == null,
            "a wss:// (or https://) address reads");
        Assertions.Check(TogetherTexts.Hidden("ABCD-EFGH-1234") == "••••-••••-••••", $"the code hidden: dots, its dashes kept ({TogetherTexts.Hidden("ABCD-EFGH-1234")})");
        Func<uint, string?> worlds = world => world == 402 ? "Alpha" : null;
        Assertions.Check(TogetherTexts.Who("Ada", 402, worlds) == "Ada (Alpha)" && TogetherTexts.Who("Ada", 9999, worlds) == "Ada (9999)" &&
                         TogetherTexts.Who("Ada", 402, null) == "Ada (402)",
            $"a character with their home world by name, its number when no name is known ({TogetherTexts.Who("Ada", 402, worlds)})");

        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2));
        Assertions.Check(TogetherTexts.State(a.Session) == "Not in a lobby", "before a lobby");
        var players = Lobby(relay, a, b);
        Assertions.Check(TogetherTexts.State(b.Session) == "Joined", $"joined ({TogetherTexts.State(b.Session)})");
        DropWire(relay, b);
        Tick([a, b], 1);
        Assertions.Check(TogetherTexts.State(b.Session).StartsWith("Reconnecting (try ", StringComparison.Ordinal), $"dropped: reconnecting with its try ({TogetherTexts.State(b.Session)})");
        foreach (var player in players)
            player.Session.Dispose();
    }
}
