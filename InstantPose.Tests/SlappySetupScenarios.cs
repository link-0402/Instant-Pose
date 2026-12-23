using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The Slappy window's setup over IPC v2: links added, replaced, refused and removed, the reads kept for a frame, the settings schemas, who has
/// the animations' timing, a Slappy with IPC v1 alone, the adult-only guard on links, and a scene's links saved by actor and put back.
/// </summary>
internal static class SlappySetupScenarios
{
    public static void Run()
    {
        Scenarios.Run(Links);
        Scenarios.Run(ReadsOnceAFrame);
        Scenarios.Run(Schemas);
        Scenarios.Run(ActorStates);
        Scenarios.Run(Timing);
        Scenarios.Run(AlignStatusIsTheLinks);
        Scenarios.Run(VersionOne);
        Scenarios.Run(LinksWithAChildGo);
        Scenarios.Run(SceneRoundTrip);
        Scenarios.Run(SceneLeavesOut);
        Scenarios.Run(RestoreWaits);
        Scenarios.Run(RestoreGivesUp);
        Scenarios.Run(RestoreRetriesOnlyWhatIsMissing);
        Scenarios.Run(RestoreDropped);
        Scenarios.Run(SharedOptionsStayOut);
    }

    private static readonly SlappyActor You = new(new ActorId(201, 0x1000), "Your character"), One = new(new ActorId(202, 0x2000), "Partner One");

    private sealed class Rig
    {
        public readonly FakeSlappy Slappy = new() { Availability = SlappyAvailability.Setup };
        public readonly SlappySetup Setup;
        public bool GPose = true;
        public long Frame;

        public Rig() => Setup = new SlappySetup(Slappy, () => GPose, () => Frame, index => index == 240 ? "Brio Actor" : null);

        public void Tick(int count = 1)
        {
            for (var i = 0; i < count; i++)
            {
                Frame++;
                Setup.Step();
            }
        }
    }

    static void Links()
    {
        var rig = new Rig();
        var (setup, slappy) = (rig.Setup, rig.Slappy);
        IReadOnlyList<SlappyActor> offered = [You, One];
        Assertions.Require(setup.Form(offered) is { Doer: null, Other: null, AddBlocked: not null }, "slappy links: Add waits for a doer and a partner");
        setup.Prefill([One.Id, You.Id], offered);
        setup.PickAction(2);
        setup.PickKind(1);
        var form = setup.Form(offered);
        Assertions.Require(form is { Doer.Index: 202, Other.Index: 201, Action: 2, Kind: 1, AddBlocked: null } && form.Kinds.SequenceEqual(["Front", "Back"]),
            "slappy links: the picked actors, the action and its kind fill the form");
        setup.Add(form);
        Assertions.Require(slappy.On.SequenceEqual([new SlappyLink(202, 201, 2, 1)]) && setup.Problem == null, "slappy links: Add hands Slappy the link");
        Assertions.Require(setup.Rows(offered) is [{ Actors: "Partner One → Your character", Action: "DPS, Back" }], "slappy links: a row names the actors, the action and the kind");

        setup.PickKind(0);
        setup.Add(setup.Form(offered));
        Assertions.Require(setup.Rows(offered) is [{ Action: "DPS, Front" }], "slappy links: a link Slappy replaced shows once, as it is now");
        setup.PickAction(0);
        Assertions.Require(setup.Form(offered) is { Kinds.Length: 0, Kind: 0 }, "slappy links: an action without kinds has no kind to pick");

        slappy.Answers.Enqueue(SlappyAdded.Full);
        setup.Add(setup.Form(offered));
        Assertions.Require(setup.Problem == SlappySetup.Refusal(SlappyAdded.Full) && setup.Links.Count == 1, "slappy links: a refusal says why");
        setup.PickAction(1);
        Assertions.Require(setup.Problem == null, "slappy links: a new pick forgets the refusal");
        foreach (var added in Enum.GetValues<SlappyAdded>())
            Assertions.Require(SlappySetup.Refusal(added) == null == (added == SlappyAdded.Ok), $"slappy links: {added} {(added == SlappyAdded.Ok ? "is no refusal" : "has a message")}");

        // Another actor at the picked one's index.
        Assertions.Require(setup.Form([You, One with { Id = new ActorId(202, 0x3000) }]).Doer == null, "slappy links: a later actor at the picked actor's index isn't picked");

        slappy.On.Add(new SlappyLink(240, 250, 9, 4));
        rig.Tick();
        Assertions.Require(setup.Rows(offered)[1] is { Actors: "Brio Actor → " + SlappyPairs.Unnamed, Action: "Other action" }, "slappy links: actors and actions not known are named plainly");
        Assertions.Require(setup.Linked.SequenceEqual([202, 201, 240, 250]), "slappy links: the linked actors, each once");
        Assertions.Require(setup.Alignable(slappy.On[0]) && !setup.Alignable(slappy.On[1]), "slappy links: only a link with both ends known lines up");
        setup.Remove(slappy.On[0]);
        Assertions.Require(setup.Links.Count == 1, "slappy links: a row's remove takes the link out");
        setup.Clear();
        Assertions.Require(setup.Links.Count == 0, "slappy links: Clear all empties them");
    }

    static void ReadsOnceAFrame()
    {
        var rig = new Rig();
        for (var i = 0; i < 5; i++)
            _ = (rig.Setup.Links, rig.Setup.Actions);
        Assertions.Require(rig.Slappy is { LinkReads: 1, ActionReads: 1 }, "slappy reads: each asked once a frame");
        rig.Tick();
        _ = (rig.Setup.Links, rig.Setup.Actions);
        Assertions.Require(rig.Slappy is { LinkReads: 2, ActionReads: 1 }, "slappy reads: the next frame asks for the links again, the action names are kept");
        rig.Slappy.Changes++;
        _ = rig.Setup.Links;
        Assertions.Require(rig.Slappy.LinkReads == 3, "slappy reads: a change in Slappy is read in the same frame");
        rig.Slappy.Availability = SlappyAvailability.NoIpc;
        rig.Tick();
        rig.Slappy.Availability = SlappyAvailability.Setup;
        rig.Tick();
        _ = rig.Setup.Actions;
        Assertions.Require(rig.Slappy.ActionReads == 2, "slappy reads: another Slappy is asked for its actions again");
    }

    static void Schemas()
    {
        foreach (var bad in new[] { "", "  ", "{", "null", "{}", "3", "[1, null, \"a\", []]" })
            Assertions.Require(SlappyFields.Parse(bad).Count == 0, $"slappy schema: '{bad}' has no fields and doesn't throw");
        foreach (var bad in new[] { "", "{", "[]", "null" })
            Assertions.Require(SlappyFields.Values(bad).Count == 0, $"slappy values: '{bad}' has none and doesn't throw");

        var fields = SlappyFields.Parse("""
            [
              {"key":"depth","label":"Depth","type":"float","min":0,"max":1,"step":0.05,"choices":[],"group":"Penis"},
              {"key":"count","type":"int","min":1,"max":5},
              {"key":"on","label":"On","type":"bool"},
              {"key":"side","label":"Side","type":"choice","choices":["Left","Right"]},
              {"key":"colour","label":"Colour","type":"colour"},
              {"label":"No key","type":"bool"},
              {"key":"empty","type":"choice","choices":[]},
              {"key":"noRange","type":"float"},
              {"key":"backwards","type":"float","min":2,"max":1},
              {"key":"wordy","type":"float","min":"0","max":"1"},
              {"key":"on","label":"Again","type":"bool"}
            ]
            """);
        Assertions.Require(fields.Select(field => field.Key).SequenceEqual(["depth", "count", "on", "side"]), "slappy schema: unknown types and unusable fields are left out, the rest kept in order");
        var (depth, count, on, side) = (fields[0], fields[1], fields[2], fields[3]);
        Assertions.Require(count.Label == "count" && depth.Format == "0.00" && count.Format == "0", "slappy schema: a field without a label shows its key");
        Assertions.Require(depth.Group == "Penis" && count.Group.Length == 0, "slappy schema: a field's heading, none for one without");

        var values = SlappyFields.Values("""{"depth":0.5,"count":3,"on":true,"side":"Right"}""");
        Assertions.Require(SlappyFields.Value(depth, values) == .5f && SlappyFields.Value(count, values) == 3 && SlappyFields.Value(on, values) == 1 && SlappyFields.Value(side, values) == 1,
            "slappy values: each type reads");
        var wrong = SlappyFields.Values("""{"depth":"deep","count":null,"on":0,"side":"Up"}""");
        Assertions.Require(SlappyFields.Value(depth, wrong) == 0 && SlappyFields.Value(count, wrong) == 1 && SlappyFields.Value(on, wrong) == 0 && SlappyFields.Value(side, wrong) == 0,
            "slappy values: a missing value or one of another type reads as the least");
        Assertions.Require(MathF.Abs(SlappyFields.Snap(depth, .52f) - .5f) < 1e-5f && SlappyFields.Snap(count, 9) == 5 && SlappyFields.Snap(count, 2.6f) == 3, "slappy values: a drag stays on the steps and in range");

        Assertions.Require(SlappyFields.Change(on, 0, values) == """{"on":false}""" && SlappyFields.Change(count, 4, values) == """{"count":4}""" && SlappyFields.Change(depth, .25f, values) == """{"depth":0.25}""",
            "slappy values: a change names only its own setting");
        Assertions.Require(SlappyFields.Change(side, 0, values) == """{"side":"Left"}""" && SlappyFields.Change(side, 1, SlappyFields.Values("""{"side":0}""")) == """{"side":1}""",
            "slappy values: a list's value goes back as it came, by name or by number");
    }

    static void ActorStates()
    {
        var state = SlappyActorState.Parse("""{"offered":true,"hasPenis":false,"holes":["mouth","rear",3],"crouch":1.5,"canCrouch":true}""");
        Assertions.Require(state is { Offered: true, HasPenis: false, Crouch: 1.5f, CanCrouch: true } && state.Holes.SequenceEqual(["mouth", "rear"]), "slappy state: read");
        Assertions.Require(SlappyActorState.Parse("[]") == null && SlappyActorState.Parse("{") == null, "slappy state: none when it can't be read");
        Assertions.Require(SlappyActorState.Parse("{}") is { Offered: false, Crouch: 0, Holes.Count: 0 }, "slappy state: missing parts are off");
    }

    /// <summary>The timing is taken while a link made here is on, the window open or not, and while the window shows any link.</summary>
    static void Timing()
    {
        static void AddOne(Rig rig, int action)
        {
            rig.Setup.Prefill([One.Id, You.Id], [You, One]);
            rig.Setup.PickAction(action);
            rig.Setup.Add(rig.Setup.Form([You, One]));
        }

        var rig = new Rig();
        var (setup, told) = (rig.Setup, rig.Slappy.Timing);
        setup.Shown(() => true);
        rig.Tick(3);
        Assertions.Require(told.Count == 0, "slappy timing: a window without links takes nothing");
        rig.Slappy.OnAdd = () => Assertions.Require(told.SequenceEqual([true]), "slappy timing: taken before the link goes on");
        AddOne(rig, 0);
        rig.Slappy.OnAdd = null;
        AddOne(rig, 1);
        setup.Close();
        rig.Tick(3);
        Assertions.Require(told.SequenceEqual([true]), "slappy timing: kept once the window closes, while the links made here are on");
        setup.Remove(setup.Links[0]);
        rig.Tick();
        Assertions.Require(told.SequenceEqual([true]), "slappy timing: kept while one of them is left");
        // The last one taken off in Slappy's own window.
        rig.Slappy.On.Clear();
        rig.Tick();
        Assertions.Require(told.SequenceEqual([true, false]), "slappy timing: given back with the last one, whoever takes it off");

        rig.Slappy.On.Add(new SlappyLink(202, 201, 2, 0));
        rig.Tick();
        Assertions.Require(told.Count == 2, "slappy timing: a link made elsewhere takes nothing with the window closed");
        setup.Shown(() => true);
        Assertions.Require(told.SequenceEqual([true, false, true]), "slappy timing: taken while the window shows it");
        setup.Close();
        Assertions.Require(told.SequenceEqual([true, false, true, false]), "slappy timing: given back as the window closes, with no link made here");

        // Undrawn (collapsed, the UI hidden for a screenshot) isn't closed; closed with the main window, no close is heard.
        var hidden = new Rig();
        var open = true;
        hidden.Slappy.On.Add(new SlappyLink(202, 201, 2, 0));
        hidden.Setup.Shown(() => open);
        hidden.Tick(600);
        Assertions.Require(hidden.Slappy.Timing.SequenceEqual([true]), "slappy timing: kept while the window is open but not drawn");
        open = false;
        hidden.Tick();
        Assertions.Require(hidden.Slappy.Timing.SequenceEqual([true, false]), "slappy timing: given back once it or the main window is closed");
        open = true;
        hidden.Tick();
        Assertions.Require(hidden.Slappy.Timing.Count == 2, "slappy timing: not taken again before it is drawn");
        hidden.Setup.Shown(() => open);
        Assertions.Require(hidden.Slappy.Timing.SequenceEqual([true, false, true]), "slappy timing: taken again as it is drawn again");

        var refused = new Rig();
        refused.Slappy.Answers.Enqueue(SlappyAdded.RuleRefused);
        AddOne(refused, 0);
        Assertions.Require(refused.Slappy.Timing.SequenceEqual([true, false]), "slappy timing: a refused link gives it back");

        var ended = new Rig();
        AddOne(ended, 0);
        ended.GPose = false;
        ended.Tick(2);
        ended.Setup.Shown(() => true);
        Assertions.Require(ended.Slappy.Timing.SequenceEqual([true, false]), "slappy timing: given back when GPose ends, and not taken outside it");
        ended.GPose = true;
        ended.Tick();
        Assertions.Require(ended.Slappy.Timing.Count == 2, "slappy timing: the next GPose starts without the last one's links");

        var unloaded = new Rig();
        AddOne(unloaded, 0);
        unloaded.Setup.Unload();
        Assertions.Require(unloaded.Slappy.Timing.SequenceEqual([true, false]) && unloaded.Slappy.On.Count == 1, "slappy timing: given back as the plugin unloads, the links left");

        var preset = new Rig();
        preset.Slappy.PresetNames.Add("Duo");
        preset.Slappy.PresetLinks.Add(new SlappyLink(202, 201, 0, 0));
        preset.Setup.LoadPreset("Duo");
        preset.Tick(2);
        Assertions.Require(preset.Slappy.Timing.SequenceEqual([true]), "slappy timing: a preset's links are made here too");
        preset.Slappy.On.Clear();
        preset.Slappy.On.Add(new SlappyLink(201, 202, 1, 0));
        preset.Tick();
        preset.Setup.LoadPreset("Duo");
        preset.Setup.Remove(new SlappyLink(202, 201, 0, 0));
        preset.Tick();
        Assertions.Require(preset.Slappy.On.Count == 1 && !preset.Slappy.Timing[^1], "slappy timing: a link on before the preset isn't made here");

        var scene = new Rig();
        scene.Setup.Restore(Scene().Slappy!, Live, _ => true);
        scene.Tick(3);
        Assertions.Require(!scene.Setup.Restoring && scene.Slappy.Timing.SequenceEqual([true]), "slappy timing: a scene's links keep it with the window closed");
        scene.Slappy.On.Clear();
        scene.Tick();
        Assertions.Require(scene.Slappy.Timing.SequenceEqual([true, false]), "slappy timing: given back when a scene's links are gone");

        // Slappy reloads: its links are gone and it starts with it off, so the next link tells it again.
        var reloaded = new Rig();
        AddOne(reloaded, 0);
        reloaded.Slappy.Availability = SlappyAvailability.NotInstalled;
        reloaded.Slappy.On.Clear();
        reloaded.Tick();
        reloaded.Slappy.Availability = SlappyAvailability.Setup;
        reloaded.Tick();
        AddOne(reloaded, 0);
        Assertions.Require(reloaded.Slappy.Timing.SequenceEqual([true, true]), "slappy timing: told again after Slappy reloads");

        var late = new Rig();
        late.Slappy.TimingFails = true;
        AddOne(late, 0);
        late.Slappy.TimingFails = false;
        late.Tick();
        Assertions.Require(late.Slappy.Timing.SequenceEqual([true]), "slappy timing: a call that failed is tried again");

        var old = new Rig();
        old.Slappy.Availability = SlappyAvailability.Ready;
        old.Setup.Shown(() => true);
        old.Tick();
        old.Setup.Close();
        Assertions.Require(old.Slappy.Timing.Count == 0, "slappy timing: never asked of IPC v1");
    }

    private sealed class FakeAligner : ISlappyAligner
    {
        public readonly List<string> Calls = [];
        public bool Busy { get; set; }
        public string? Status { get; set; }

        public void Align(int doer, int other, int action) => Said($"align {doer} {other} {action}", "Lined up.");

        public void Nudge(int actor, Vector3 move, float yaw) => Said($"nudge {actor}", "Nudged.");

        public void Cancel() => Status = null;

        private void Said(string call, string status)
        {
            Calls.Add(call);
            Status = status;
        }
    }

    /// <summary>What the aligner says shows on the link it was asked for, not on another one, nor on one made again later.</summary>
    static void AlignStatusIsTheLinks()
    {
        var rig = new Rig();
        var setup = rig.Setup;
        var aligner = new FakeAligner();
        SlappyLink first = new(202, 201, 0, 0), second = new(202, 201, 1, 0);
        rig.Slappy.On.AddRange([first, second]);
        rig.Tick();
        setup.Align(aligner, first);
        rig.Tick();
        Assertions.Require(setup.AlignStatus(aligner, first) == "Lined up." && setup.AlignStatus(aligner, second) == null, "slappy align status: only on the link that was lined up");
        Assertions.Require(setup.AlignStatus(aligner, first with { Kind = 1 }) == "Lined up.", "slappy align status: its kind doesn't make it another link");
        setup.Nudge(aligner, second, true, Vector3.UnitX, 0);
        Assertions.Require(setup.AlignStatus(aligner, first) == null && setup.AlignStatus(aligner, second) == "Nudged." && aligner.Calls.SequenceEqual(["align 202 201 0", "nudge 201"]),
            "slappy align status: a nudge's is on the link it was made from, on its partner when picked");
        aligner.Busy = true;
        setup.Align(aligner, first);
        setup.Nudge(aligner, first, false, Vector3.UnitX, 0);
        Assertions.Require(aligner.Calls.Count == 2 && setup.AlignStatus(aligner, second) == "Nudged.", "slappy align status: stays while one is under way");
        aligner.Busy = false;
        rig.Slappy.On.Remove(second);
        rig.Tick();
        rig.Slappy.On.Add(second);
        rig.Tick();
        Assertions.Require(setup.AlignStatus(aligner, second) == null, "slappy align status: a link made again starts without one");
    }

    static void VersionOne()
    {
        var slappy = new FakeSlappy { Availability = SlappyAvailability.Ready };
        IReadOnlyList<SlappyActor> offered = [You, One];
        Assertions.Require(SlappyPairs.Stage(slappy, true) == SlappyStage.Form, "slappy v1: the pair form shows");
        var pairs = new SlappyPairs(slappy, () => true, () => offered, _ => null);
        pairs.Prefill([You.Id, One.Id], offered);
        pairs.Add(pairs.View());
        Assertions.Require(slappy.Current.SequenceEqual([new SlappyPair(201, 202, 0)]) && slappy.Asked.Count == 0, "slappy v1: a pair goes through the pair calls");
        var setup = new SlappySetup(slappy, () => true, () => 1, _ => null);
        Assertions.Require(setup.Capture([You.Id, One.Id], _ => null) == null && slappy.LinkReads == 0, "slappy v1: a scene keeps nothing of it");
        var why = setup.Restore(Scene().Slappy!, Live, _ => true);
        setup.Step();
        Assertions.Require(why == "it needs an update" && !setup.Restoring && setup.SceneNote == null && slappy.Asked.Count == 0,
            "slappy v1: a scene's links are skipped, the load told why and the window nothing");
        slappy.Availability = SlappyAvailability.NotInstalled;
        Assertions.Require(setup.Restore(Scene().Slappy!, Live, _ => true) == "it isn't installed or turned on" && !setup.Restoring, "slappy gone: the load is told why its links are skipped");
        slappy.Availability = SlappyAvailability.Ready;
        foreach (var (availability, stage) in new[] { (SlappyAvailability.NotInstalled, SlappyStage.Hidden), (SlappyAvailability.NoIpc, SlappyStage.Greyed), (SlappyAvailability.Setup, SlappyStage.Form) })
        {
            slappy.Availability = availability;
            Assertions.Require(SlappyPairs.Stage(slappy, true) == stage, $"slappy: {availability} shows {stage}");
        }
        Assertions.Require(SlappyPairs.Stage(slappy, false) == SlappyStage.OutsideGPose, "slappy v2: outside GPose a note");
        slappy.Enabled = false;
        Assertions.Require(SlappyPairs.Stage(slappy, true) == SlappyStage.Off, "slappy v2: switched off a note");
    }

    static void LinksWithAChildGo()
    {
        var slappy = new FakeSlappy { Availability = SlappyAvailability.Setup };
        var barred = new HashSet<int>();
        var guard = new SlappyGuard(slappy, barred.Contains);
        SlappyLink first = new(201, 202, 0, 0), second = new(203, 204, 2, 1), third = new(204, 201, 1, 0);
        slappy.On.AddRange([first, second, third]);
        guard.Step(true);
        Assertions.Require(slappy.On.Count == 3 && !guard.Removed, "slappy links: links of adults stay");
        barred.Add(204);
        guard.Step(true);
        Assertions.Require(slappy.On.SequenceEqual([first]) && guard.Removed, "slappy links: an actor that becomes a child takes every link it is in out");
    }

    // ---- Scenes ----

    private static readonly Guid YouScene = new("a2222222-0000-0000-0000-000000000001"), OneScene = new("a2222222-0000-0000-0000-000000000002");

    private static readonly Dictionary<Guid, ActorId> Live = new() { [YouScene] = new ActorId(201, 0x5000), [OneScene] = new ActorId(207, 0x7000) };

    private static SceneRecord Scene(SceneSlappy? slappy = null) => new(new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc), 132, 2, new SceneOrigin(Vector3.Zero, 0),
        [new SceneActor(YouScene, true, "Hero", Vector3.Zero, 0, null, null, null), new SceneActor(OneScene, false, "Actor 2", Vector3.UnitX, 0, null, null, null)], [], [], [], null, [],
        Slappy: slappy ?? new SceneSlappy([new SceneSlappyLink(OneScene, YouScene, "DPS", "Back", """{"depth":0.5}""")],
            [new SceneSlappyActor(OneScene, """{"size":2}""", 1.25f, new SceneAnimation([new SceneClip(3112, 1.5f), new SceneClip(4001, 0)], .8f, true))]));

    /// <summary>Links captured by actor go through the file and onto other object indices.</summary>
    static void SceneRoundTrip()
    {
        var from = new Rig();
        from.Slappy.On.Add(new SlappyLink(202, 201, 2, 1));
        from.Slappy.Options[(202, 201, 2)] = """{"depth":0.5}""";
        from.Slappy.Settings[202] = """{"size":2}""";
        from.Slappy.Crouches[202] = 1.25f;
        var animation = new SceneAnimation([new SceneClip(3112, 1.5f)], .8f, false);
        var left = new List<string>();
        var kept = SceneSlappies.Capture(from.Setup.Capture([You.Id, One.Id], actor => actor == One.Id ? animation : null),
            new Dictionary<ActorId, Guid> { [You.Id] = YouScene, [One.Id] = OneScene }, left);
        Assertions.Require(left.Count == 0 && kept is { Links: [{ Action: "DPS", Kind: "Back" }], Actors.Count: 2 } && kept.Links[0].Doer == OneScene && kept.Links[0].Other == YouScene,
            "slappy scene: a link is kept by the scene's actors and the action's name");

        var bytes = SceneRecords.Write(Scene(kept), out var problem);
        Assertions.Require(bytes != null && problem == null, $"slappy scene: written ({problem})");
        if (bytes == null)
            return;
        var read = SceneRecords.Read(bytes);
        Assertions.Require(read is { Scene.Slappy: not null, LeftOut.Count: 0 }, $"slappy scene: read back with nothing left out ({read.Problem} {string.Join(" ", read.LeftOut)})");
        if (read.Scene?.Slappy is not { } slappy)
            return;
        Assertions.Require(slappy.Links.SequenceEqual(kept!.Links) && slappy.Actors[1].Animation is { Speed: .8f, Paused: false, Clips: [{ Timeline: 3112, Time: 1.5f }] },
            "slappy scene: the links and the animation come back as they were");

        // Another Slappy, whose actions stand in another order.
        var to = new Rig();
        to.Slappy.ActionNames.Insert(0, "Hug");
        to.Slappy.KindNames.Clear();
        to.Slappy.KindNames[3] = ["Front", "Back"];
        Assertions.Require(to.Setup.Restore(slappy, Live, _ => true) == null, "slappy scene: the restore starts");
        to.Tick();
        Assertions.Require(to.Slappy.On.SequenceEqual([new SlappyLink(207, 201, 3, 1)]) && to.Slappy.Options[(207, 201, 3)] == """{"depth":0.5}""",
            "slappy scene: the link goes on the actors loaded for it, its action found by name, with its options");
        Assertions.Require(to.Slappy.Settings[207] == """{"size":2}""" && to.Slappy.Crouches[207] == 1.25f, "slappy scene: the actor's settings and crouch go back");
        Assertions.Require(!to.Setup.Restoring && to.Setup is { SceneNote: null, RestoreLost: false } && to.Slappy.Timing.SequenceEqual([true]), "slappy scene: done with no note, and the timing is taken");

        var root = JsonNode.Parse(bytes)!.AsObject();
        root.Remove("Slappy");
        Assertions.Require(SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString())) is { Scene.Slappy: null, LeftOut.Count: 0 }, "slappy scene: an older file loads with none");
        Assertions.Require(!Encoding.UTF8.GetString(SceneRecords.Write(Scene() with { Slappy = null }, out _)!).Contains("Slappy", StringComparison.Ordinal),
            "slappy scene: a scene without any is written as before");
    }

    static void SceneLeavesOut()
    {
        var rig = new Rig();
        rig.Slappy.On.AddRange([new SlappyLink(202, 201, 0, 0), new SlappyLink(240, 201, 0, 0)]);
        var left = new List<string>();
        var kept = SceneSlappies.Capture(rig.Setup.Capture([You.Id, One.Id], _ => null), new Dictionary<ActorId, Guid> { [You.Id] = YouScene, [One.Id] = OneScene }, left);
        Assertions.Require(kept?.Links.Count == 1 && left.Count == 1, "slappy scene: a link with an actor the scene leaves out isn't saved, and is listed");
        Assertions.Require(new Rig().Setup.Capture([You.Id], _ => null) == null, "slappy scene: nothing set up keeps nothing");

        var root = JsonNode.Parse(SceneRecords.Write(Scene(), out _)!)!.AsObject();
        SceneRead With(Action<JsonObject> change)
        {
            var copy = root.DeepClone().AsObject();
            change(copy);
            return SceneRecords.Read(Encoding.UTF8.GetBytes(copy.ToJsonString()));
        }
        Assertions.Require(With(_ => { }) is { Scene.Slappy: { Links.Count: 1, Actors.Count: 1 }, LeftOut.Count: 0 }, "slappy scene: the file as it is reads whole");
        foreach (var (what, change) in new (string, Action<JsonObject>)[]
        {
            ("a link to an actor not there", file => file["Slappy"]!["Links"]![0]!["Doer"] = Guid.NewGuid().ToString("D")),
            ("options that aren't JSON", file => file["Slappy"]!["Links"]![0]!["Options"] = "{"),
            ("a link without an action", file => file["Slappy"]!["Links"]![0]!["Action"] = " "),
            ("a link that isn't an object", file => file["Slappy"]!["Links"]![0] = 3),
        })
            Assertions.Require(With(change) is { Scene.Slappy: { Links.Count: 0, Actors.Count: 1 }, LeftOut.Count: 1 }, $"slappy scene: {what} is left out with a note, the scene loads");
        foreach (var (what, change) in new (string, Action<JsonObject>)[]
        {
            ("a crouch out of range", file => file["Slappy"]!["Actors"]![0]!["Crouch"] = -1),
            ("an animation without clips", file => file["Slappy"]!["Actors"]![0]!["Animation"]!["Clips"] = new JsonArray()),
            ("a clip that isn't a timeline", file => file["Slappy"]!["Actors"]![0]!["Animation"]!["Clips"]![0]!["Timeline"] = 70000),
        })
            Assertions.Require(With(change) is { Scene.Slappy: { Links.Count: 1, Actors.Count: 0 }, LeftOut.Count: 1 }, $"slappy scene: {what} is left out with a note, the scene loads");
        Assertions.Require(With(file => file["Slappy"] = "x") is { Scene: { Slappy: null }, LeftOut.Count: 1 }, "slappy scene: a part that isn't an object is left out with a note");
    }

    /// <summary>A link waits for its actors to be drawn as adults, and is tried again while Slappy hasn't seen them yet.</summary>
    static void RestoreWaits()
    {
        var rig = new Rig();
        var drawn = new HashSet<ActorId> { Live[YouScene] };
        rig.Setup.Restore(Scene().Slappy!, Live, drawn.Contains);
        rig.Tick(5);
        Assertions.Require(rig.Setup.Restoring && rig.Slappy.Asked.Count == 0 && rig.Slappy.Settings.Count == 0, "slappy restore: nothing is asked for an actor that isn't drawn as an adult yet");
        drawn.Add(Live[OneScene]);
        rig.Slappy.Answers.Enqueue(SlappyAdded.ActorRefused);
        rig.Slappy.Answers.Enqueue(SlappyAdded.NotInGPose);
        rig.Tick(2);
        Assertions.Require(rig.Setup.Restoring && rig.Slappy is { Asked.Count: 2, On.Count: 0 }, "slappy restore: a link Slappy can't take yet is tried again");
        rig.Tick();
        Assertions.Require(!rig.Setup.Restoring && rig.Slappy.On.Count == 1 && rig.Setup.SceneNote == null, "slappy restore: on once Slappy has seen the actors");
        rig.Tick(5);
        Assertions.Require(rig.Slappy.Asked.Count == 3, "slappy restore: added once");
    }

    /// <summary>A crouch Slappy won't take is asked for again, the settings it took aren't.</summary>
    static void RestoreRetriesOnlyWhatIsMissing()
    {
        var rig = new Rig();
        rig.Slappy.RefuseCrouch = true;
        rig.Setup.Restore(Scene().Slappy!, Live, _ => true);
        rig.Tick(10);
        Assertions.Require(rig.Setup.Restoring && rig.Slappy is { SettingsSets: 1, CrouchSets: 10 }, "slappy restore: settings taken once aren't written again while the crouch is refused");
        rig.Slappy.Settings[207] = "changed";
        rig.Slappy.RefuseCrouch = false;
        rig.Tick();
        Assertions.Require(!rig.Setup.Restoring && rig.Slappy.Crouches[207] == 1.25f && rig.Slappy.Settings[207] == "changed" && rig.Setup.SceneNote == null,
            "slappy restore: the crouch goes on once it is taken, a change made meanwhile kept");
    }

    static void RestoreDropped()
    {
        var rig = new Rig();
        rig.Setup.Restore(Scene().Slappy!, Live, _ => false);
        rig.Tick();
        rig.Setup.StopRestore();
        Assertions.Require(!rig.Setup.Restoring && rig.Setup.SceneNote == null && rig.Slappy.Timing.SequenceEqual([true, false]), "slappy restore: another load drops it, the timing given back");
        rig.Tick(5);
        Assertions.Require(rig.Slappy.Asked.Count == 0 && rig.Slappy.Settings.Count == 0, "slappy restore: nothing of a dropped one goes on later");
    }

    /// <summary>The leash and balloon options Slappy keeps for all of them, in the user's settings, are neither saved nor set.</summary>
    static void SharedOptionsStayOut()
    {
        var from = new Rig();
        from.Slappy.On.AddRange([new SlappyLink(202, 201, 0, 0), new SlappyLink(201, 202, 1, 0)]);
        from.Slappy.Options[(202, 201, 0)] = """{"length":0.5,"chainScale":1.5,"hand":1,"clearance":0.1}""";
        from.Slappy.Options[(201, 202, 1)] = """{"chainScale":1.5}""";
        var live = from.Setup.Capture([You.Id, One.Id], _ => null);
        Assertions.Require(live?.Links[0].Options == """{"length":0.5,"hand":1}""" && live.Links[1].Options.Length == 0, "slappy scene: the options every leash shares aren't saved");

        var to = new Rig();
        to.Setup.Restore(new SceneSlappy([new SceneSlappyLink(OneScene, YouScene, "Hold", "", """{"length":0.5,"chainScale":1.5}"""),
            new SceneSlappyLink(YouScene, OneScene, "Kiss", "", """{"clearance":0.1}""")], []), Live, _ => true);
        to.Tick();
        Assertions.Require(!to.Setup.Restoring && to.Slappy.On.Count == 2 && to.Slappy.Options.Count == 1 && to.Slappy.Options[(207, 201, 0)] == """{"length":0.5}""",
            "slappy scene: a scene that holds them doesn't set them");
        Assertions.Require(SlappyFields.OwnOptions("""{ "depth": 0.5 }""") == """{ "depth": 0.5 }""" && SlappyFields.OwnOptions("") == "" && SlappyFields.OwnOptions("{") == "{",
            "slappy scene: options without any are kept as they are");
    }

    static void RestoreGivesUp()
    {
        var rig = new Rig();
        rig.Setup.Restore(Scene().Slappy!, Live, actor => actor == Live[YouScene]);
        rig.Tick(SlappyRestore.MaxTicks + 1);
        Assertions.Require(!rig.Setup.Restoring && rig.Setup is { SceneNote: not null, RestoreLost: true } && rig.Slappy.Asked.Count == 0 && rig.Slappy.Settings.Count == 0,
            "slappy restore: an actor that is never an adult's body gets nothing, noted at the end");
        rig.Setup.DeletePreset("None");
        Assertions.Require(rig.Setup is { SceneNote: null, RestoreLost: true }, "slappy restore: a change made here clears the note, not that something is missing");
        rig.Setup.StopRestore();
        Assertions.Require(!rig.Setup.RestoreLost, "slappy restore: another load starts afresh");

        var refused = new Rig();
        refused.Slappy.Answers.Enqueue(SlappyAdded.RuleRefused);
        refused.Setup.Restore(Scene().Slappy!, Live, _ => true);
        refused.Tick();
        Assertions.Require(!refused.Setup.Restoring && refused.Slappy.Asked.Count == 1 && refused.Setup.SceneNote != null, "slappy restore: a link refused for good isn't tried again, and is noted");

        var gone = new Rig();
        gone.Setup.Restore(Scene().Slappy!, new Dictionary<Guid, ActorId> { [YouScene] = Live[YouScene] }, _ => true);
        gone.Tick();
        Assertions.Require(gone.Slappy.Asked.Count == 0 && gone.Setup.SceneNote != null, "slappy restore: a link with an actor that wasn't loaded is noted");

        var ended = new Rig();
        ended.Setup.Restore(Scene().Slappy!, Live, _ => false);
        ended.GPose = false;
        ended.Tick();
        Assertions.Require(!ended.Setup.Restoring && ended.Setup is { SceneNote: null, RestoreLost: true }, "slappy restore: GPose's end stops it, what it still had to put back missing");
    }
}
