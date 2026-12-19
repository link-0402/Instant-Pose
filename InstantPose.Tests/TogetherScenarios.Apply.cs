using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// Another player's pose and model transform land at once beside whatever is open on your own actors (a drag, an import's preview), outside the
/// gesture slots: the preview stays open and untouched, and cancelling it, ending your drag or undoing your step never touches the stand-in. A
/// gesture or group open on the stand-in itself still holds them up, a preview there included, which they don't end. The posing window's edits
/// (a typed value, a model edit, an import waiting) hold back only the actor they are on; a scene load holds back every one. The apply outside
/// the gesture slots is all or nothing.
/// </summary>
internal static partial class TogetherScenarios
{
    static void RunApply()
    {
        Scenarios.Run(ApplyBesidePreview);
        Scenarios.Run(ApplyBesideDrag);
        Scenarios.Run(ApplyWaitsForPreviewOnStandIn);
        Scenarios.Run(ModelBesidePreview);
        Scenarios.Run(ApplyBesideEditing);
        Scenarios.Run(ApplyOutsideAllOrNothing);
    }

    static MotionTransform[] Turned(MotionTransform[] current, float radians)
    {
        var target = (MotionTransform[])current.Clone();
        target[PoseFixture.Hand] = target[PoseFixture.Hand] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, radians) * target[PoseFixture.Hand].Rotation };
        return target;
    }

    static BoneEdit[] EditsOf(Player player, int objectIndex) => [.. player.Store.Snapshot.Where(edit => edit.Key.ObjectIndex == objectIndex)];

    /// <summary>Ada turns her hand and ends the drag, then everyone ticks: her pose (the update and the whole pose after it) goes to Bea.</summary>
    static void AdaTurns(Player[] players, Player a, float radians)
    {
        a.Frame();
        a.Gestures.Begin(Key(You));
        a.TurnHand(radians);
        a.Gestures.End();
        Tick(players);
    }

    static void ApplyBesidePreview()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2, realApply: true));
        b.Sees(a);
        var players = Lobby(relay, a, b);
        b.Frame();
        Assertions.Check(b.Gestures.BeginGroup([Key(You)], yields: true) && b.Gestures.Update(Key(You), current => Turned(current, 0.4f)),
            "Bea previews a pose on her own character");
        var (preview, last, yours, applied) = (b.Gestures.Group, b.Gestures.Last, EditsOf(b, You), b.Apply.Applied);
        AdaTurns(players, a, 1);
        Assertions.Check(b.Apply.Pending == 0 && b.Apply.Applied > applied && PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1,
            "Ada's pose lands on her stand-in at once, the preview open on Bea's character");
        Assertions.Check(b.Gestures.Group == preview && b.Gestures.Last == last && b.Gestures.Active == null && EditsOf(b, You).SequenceEqual(yours) &&
                         b.History.UndoCount(Other) == 0 && b.History.UndoCount(You) == 0,
            "the preview is still open and untouched (never made to yield), no undo step anywhere");
        var standIn = EditsOf(b, Other);
        Assertions.Check(b.Gestures.CancelGroup() && EditsOf(b, You).Length == 0 && EditsOf(b, Other).SequenceEqual(standIn), "cancelling the preview puts back only Bea's character");
        b.Frame();
        Assertions.Check(PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1 && b.History.UndoCount(You) == 0, "the stand-in keeps Ada's pose");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ApplyBesideDrag()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2, realApply: true));
        b.Sees(a);
        var players = Lobby(relay, a, b);
        b.Frame();
        Assertions.Check(b.Gestures.Begin(Key(You)) && b.TurnHand(0.4f), "Bea drags her own character's hand");
        var drag = b.Gestures.Active;
        AdaTurns(players, a, 1);
        Assertions.Check(b.Apply.Pending == 0 && PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1 && b.Gestures.Active == drag,
            "Ada's pose lands on her stand-in mid-drag, the drag still open");
        var standIn = EditsOf(b, Other);
        Assertions.Check(b.TurnHand(0.7f) && EditsOf(b, Other).SequenceEqual(standIn), "the drag goes on, the stand-in untouched");
        Assertions.Check(b.Gestures.End() && b.History.UndoCount(You) == 1 && b.History.UndoCount(Other) == 0, "the drag's end: one undo step, on Bea's character only");
        Assertions.Check(b.Gestures.Undo(You) && EditsOf(b, You).Length == 0 && EditsOf(b, Other).SequenceEqual(standIn),
            "undoing Bea's step, which began before Ada's pose landed, leaves the stand-in as Ada's pose put it");
        Assertions.Check(b.Gestures.Redo(You) && EditsOf(b, You).Length > 0 && EditsOf(b, Other).SequenceEqual(standIn), "and so does redoing it");
        b.Frame();
        Assertions.Check(PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1, "the stand-in shows Ada's pose");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ApplyWaitsForPreviewOnStandIn()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2, realApply: true));
        b.Sees(a);
        var players = Lobby(relay, a, b);
        b.Frame();
        Assertions.Check(b.Gestures.BeginGroup([Key(Other)], yields: true), "a preview open on Ada's stand-in on Bea's side");
        var (preview, standIn) = (b.Gestures.Group, EditsOf(b, Other));
        AdaTurns(players, a, 1);
        Assertions.Check(b.Apply.Pending == 1 && b.Gestures.Group == preview && EditsOf(b, Other).SequenceEqual(standIn),
            "Ada's pose waits, and doesn't end the preview on her stand-in");
        Assertions.Check(!b.Gestures.ApplyOutside([Key(Other)], (_, _, current) => current, out var built) && !built && b.Gestures.Group == preview,
            "applying outside the slots on the actor the preview is on: refused, nothing built, the preview open");
        Assertions.Check(!b.Gestures.ApplyOutside([], (_, _, current) => current, out _) && !b.Gestures.ApplyOutside([Key(You), Key(Other)], (_, _, current) => current, out _) &&
                         !b.Gestures.ApplyOutside([Key(You), Key(You)], (_, _, current) => current, out _) && EditsOf(b, You).Length == 0,
            "no keys, keys spanning actors or repeating: refused");
        b.Gestures.CancelGroup();
        Tick(players, 2);
        Assertions.Check(b.Apply.Pending == 0 && PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1 && b.History.UndoCount(Other) == 0,
            "the preview gone, it lands, no undo step");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ModelBesidePreview()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2, realApply: true));
        b.Sees(a);
        var players = Lobby(relay, a, b);
        b.Frame();
        Assertions.Check(b.Gestures.BeginGroup([Key(You)], yields: true), "Bea previews a pose on her own character");
        var preview = b.Gestures.Group;
        var moved = new ActorTransform(new Vector3(12, 0.5f, 9), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f), new Vector3(1.1f));
        a.Transforms.Set(You, Origin, moved);
        Tick(players, 2);
        Assertions.Check(b.Transforms.Get(Other) is { } landed && landed.Value.IsApproximately(moved.Normalized()) && b.Gestures.Group == preview && b.History.UndoCount(Other) == 0,
            "Ada's model transform lands on her stand-in at once, the preview still open, no undo step");
        Assertions.Check(b.Gestures.CancelGroup() && b.Transforms.Get(Other) is { } kept && kept.Value.IsApproximately(moved.Normalized()) && b.Transforms.Get(You) == null,
            "cancelling the preview puts back only Bea's character's transform");
        b.Frame();
        Assertions.Check(b.Gestures.BeginGroup([Key(Other)], yields: true), "a preview open on Ada's stand-in");
        var again = moved with { Position = new Vector3(14, 0, 9) };
        a.Transforms.Set(You, Origin, again);
        Tick(players, 2);
        Assertions.Check(b.Apply.Pending == 1 && b.Transforms.Get(Other) is { } held && held.Value.IsApproximately(moved.Normalized()), "a model transform for the stand-in waits for it");
        b.Gestures.CancelGroup();
        Tick(players, 2);
        Assertions.Check(b.Apply.Pending == 0 && b.Transforms.Get(Other) is { } after && after.Value.IsApproximately(again.Normalized()), "and lands once it is gone");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ApplyBesideEditing()
    {
        Assertions.Check(new PoseBusy(You, FieldEditing: true).Any == "A value is being typed in the Posing window: try again later." &&
                         new PoseBusy(You, ModelEditing: true).On(Other) == null && new PoseBusy(You, ImportPending: true).On(You) != null &&
                         new PoseBusy(You, ModelEditing: true, SceneLoading: true).On(Other) == "A scene is loading: try again once it ends.",
            "the IPC's busy text as before; narrowed to an actor, the window's edits hold back only its own, a scene load every one");
        var relay = new LoopbackRelay(() => Epoch);
        var (a, b) = (new Player(relay, "Ada", 1), new Player(relay, "Bea", 2, realApply: true));
        b.Sees(a);
        var players = Lobby(relay, a, b);
        var moved = new ActorTransform(new Vector3(12, 0.5f, 9), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f), new Vector3(1.1f));
        foreach (var state in new[] { new PoseBusy(You, FieldEditing: true), new PoseBusy(You, ModelEditing: true), new PoseBusy(You, ImportPending: true) })
        {
            b.PoseGame!.State = state;
            moved = moved with { Position = moved.Position + Vector3.UnitX };
            a.Transforms.Set(You, Origin, moved);
            AdaTurns(players, a, moved.Position.X * 0.1f);
            Assertions.Check(b.Apply.Pending == 0 && PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1 &&
                             b.Transforms.Get(Other) is { } landed && landed.Value.IsApproximately(moved.Normalized()),
                $"Bea's posing window busy on her own character ({state.Any}): Ada's pose and model transform land on her stand-in at once");
        }
        b.PoseGame!.State = new PoseBusy(Other, ModelEditing: true);
        var held = moved;
        moved = moved with { Position = moved.Position + Vector3.UnitX };
        a.Transforms.Set(You, Origin, moved);
        AdaTurns(players, a, -0.6f);
        Assertions.Check(b.Apply.Pending == 2 && b.Transforms.Get(Other) is { } waiting && waiting.Value.IsApproximately(held.Normalized()),
            "the same edit on the stand-in itself: its pose and model transform wait");
        b.PoseGame.State = default;
        Tick(players, 2);
        Assertions.Check(b.Apply.Pending == 0 && PoseFixture.FirstDifference(b.Final(Other), a.Final(You)) == -1 &&
                         b.Transforms.Get(Other) is { } after && after.Value.IsApproximately(moved.Normalized()), "and land once it ends");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void ApplyOutsideAllOrNothing()
    {
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var gestures = new PoseGestures(store, history, captures);
        var (body, face) = (PoseFixture.Partial(), FacePartial());
        FaceSkeleton(body, face);
        var bodyBase = PoseFixture.Model(PoseFixture.Locals(1));
        var faceBase = FaceOn(bodyBase[PoseFixture.Head]);
        store.Set(new BoneKey(You, SkeletonSlot.Body, 0, "j_kosi"), new BoneOffset(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f), Vector3.Zero));
        WriteFace(captures, store, body, bodyBase, face, faceBase);
        var events = new List<GestureEvent>();
        gestures.Changed += events.Add;
        var before = store.Snapshot;
        PartialKey[] keys = [Key(You), Key(You) with { Partial = 1 }];
        BoneEdit[]? midway = null;
        MotionTransform[]? Target(PartialKey key, MotionTransform[] current, bool throws)
        {
            if (key.Partial == 0)
                return Turned(current, 0.5f);
            midway = store.Snapshot;
            if (throws)
                throw new InvalidOperationException("the face's target");
            return null;
        }

        bool Untouched() => EditStore.SameActor(store.Snapshot, before, You) && captures.Watched.Count == 0 && events.Count == 0 &&
                            history.UndoCount(You) == 0 && gestures.Active == null && gestures.Group == null && gestures.Last == null;

        Assertions.Check(!gestures.ApplyOutside(keys, (key, _, current) => Target(key, current, false), out var built) && built &&
                         midway != null && !EditStore.SameActor(midway, before, You) && Untouched(),
            "the body applied, then the face's target refused: false, built, the body's edits back as before, watches off, nothing raised, no undo step");
        midway = null;
        var thrown = false;
        try
        {
            gestures.ApplyOutside(keys, (key, _, current) => Target(key, current, true), out _);
        }
        catch (InvalidOperationException)
        {
            thrown = true;
        }
        Assertions.Check(thrown && midway != null && !EditStore.SameActor(midway, before, You) && Untouched(),
            "the face's target throwing: the throw goes on, the body's edits back as before, watches off, nothing raised");
        var reached = 0;
        Assertions.Check(!gestures.ApplyOutside([Key(You), Key(You) with { Partial = 2 }], (_, _, current) => { reached++; return current; }, out built) && !built &&
                         reached == 0 && Untouched(),
            "a partial with no copy: refused before any target is built, nothing changed");
        Assertions.Check(gestures.ApplyOutside(keys, (key, _, current) => key.Partial == 0 ? Turned(current, 0.5f) : current, out _) &&
                         !EditStore.SameActor(store.Snapshot, before, You) && captures.Watched.Count == 0 && events is [{ Change: GestureChange.Replaced, ObjectIndex: You }] &&
                         history.UndoCount(You) == 0,
            "both accepted: the edits stored, watches off, one Replaced raised, no undo step");
    }
}
