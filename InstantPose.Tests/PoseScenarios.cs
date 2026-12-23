using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.PoseFixture;

namespace InstantPose.Tests;

/// <summary>The target-pose converter, the edit store's whole-partial writes, gestures and undo.</summary>
internal static class PoseScenarios
{
    public static void Run()
    {
        Scenarios.Run(ConverterRoundTrip);
        Scenarios.Run(ConverterLeavesBaseAlone);
        Scenarios.Run(OneBoneOneOffset);
        Scenarios.Run(ScaleOnTheBoneAlone);
        Scenarios.Run(DuplicateName);
        Scenarios.Run(ParentTurnedAfterChildMoved);
        Scenarios.Run(ReplacePartial);
        Scenarios.Run(RestoreActor);
        Scenarios.Run(GestureHistory);
        Scenarios.Run(HistoryTrim);
        Scenarios.Run(CancelAndEmptyGestures);
        Scenarios.Run(BeginInTheFrameOneEnded);
        Scenarios.Run(GestureRefusals);
        Scenarios.Run(GestureKeepsItsWatch);
        Scenarios.Run(RidesAlongWithMotion);
        Scenarios.Run(StartModeHoldsTheChange);
        Scenarios.Run(NoiseLeavesNoOffsets);
        Scenarios.Run(ClearPicks);
    }

    static (PoseCaptures Captures, EditStore Store, PoseHistory History, PoseGestures Gestures) Session()
    {
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        return (captures, store, history, new PoseGestures(store, history, captures));
    }

    static int Count(BoneOffset[] offsets) => offsets.Count(offset => !offset.IsIdentity);

    static void ConverterRoundTrip()
    {
        var partial = Partial();
        var basePose = Model(Locals());
        for (var seed = 0; seed < 20; seed++)
        {
            // A target with every bone moved, turned and scaled, parents' scales included.
            var random = new Random(seed);
            var local = Locals(100 + seed);
            for (var b = 0; b < local.Length; b++)
                local[b] = local[b] with { Scale = local[b].Scale * PoseFixture.Between(random, 0.6f, 1.6f) };
            var target = Model(local);
            var offsets = OffsetConverter.ToOffsets(partial, basePose, target);
            var landed = OffsetConverter.Apply(partial, basePose, offsets);
            var miss = FirstDifference(landed, target);
            Assertions.Check(miss < 0, $"seed {seed}: the offsets played over the base land on the target{(miss < 0 ? "" : $" (bone {miss} misses)")}");
        }
    }

    static void ConverterLeavesBaseAlone()
    {
        var partial = Partial();
        var basePose = Model(Locals());
        Assertions.Check(Count(OffsetConverter.ToOffsets(partial, basePose, basePose)) == 0, "the base as target needs no offset");
        Assertions.Reject(() => OffsetConverter.ToOffsets(partial, basePose, basePose.AsSpan(1)), "a target of another length is refused");
        var backwards = PartialSkeleton.Build(0, default, "", ["a", "b"], [1, -1], -1, -1);
        Assertions.Check(!OffsetConverter.Fits(backwards) && OffsetConverter.Fits(partial), "a bone before its parent doesn't fit");
    }

    static void OneBoneOneOffset()
    {
        var partial = Partial();
        var basePose = Model(Locals());
        var turned = PoseTargets.Turned(partial, basePose, Arm, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.9f));
        var offsets = OffsetConverter.ToOffsets(partial, basePose, turned);
        Assertions.Check(Count(offsets) == 1 && offsets[Arm].Position == Vector3.Zero && offsets[Arm].Scale == Vector3.Zero,
            "turning one bone with its children following is one turn offset");
        var moved = PoseTargets.Moved(partial, basePose, Spine, new Vector3(0, 0.1f, 0));
        offsets = OffsetConverter.ToOffsets(partial, basePose, moved);
        Assertions.Check(Count(offsets) == 1 && offsets[Spine].Rotation == Quaternion.Identity && Near(offsets[Spine].Position, new Vector3(0, 0.1f, 0)),
            "moving one bone with its children following is one move offset");
    }

    static void ScaleOnTheBoneAlone()
    {
        var partial = Partial();
        var basePose = Model(Locals());
        var target = (MotionTransform[])basePose.Clone();
        target[Spine] = target[Spine] with { Scale = target[Spine].Scale * 1.5f };
        var offsets = OffsetConverter.ToOffsets(partial, basePose, target);
        Assertions.Check(Count(offsets) == 1 && Near(offsets[Spine].Scale, basePose[Spine].Scale * 0.5f), "a parent's scale is one scale offset; its children keep theirs");
        Assertions.Check(FirstDifference(OffsetConverter.Apply(partial, basePose, offsets), target) < 0, "and lands");
        // The children scaled with it as well: each needs its own scale offset, from its base scale.
        var withChildren = (MotionTransform[])target.Clone();
        foreach (var b in new[] { Arm, Hand, Head })
            withChildren[b] = withChildren[b] with { Scale = basePose[b].Scale * 1.5f };
        offsets = OffsetConverter.ToOffsets(partial, basePose, withChildren);
        Assertions.Check(Count(offsets) == 4 && Near(offsets[Hand].Scale, basePose[Hand].Scale * 0.5f)
            && FirstDifference(OffsetConverter.Apply(partial, basePose, offsets), withChildren) < 0, "scaled children get their own offsets and land");
    }

    static void DuplicateName()
    {
        string[] names = [.. PoseFixture.Names];
        names[Head] = names[Spine];
        var partial = Partial(names: names);
        var basePose = Model(Locals());
        var target = PoseTargets.Moved(partial, basePose, Head, new Vector3(0.2f, 0, 0));
        target = PoseTargets.Turned(partial, target, Arm, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f));
        var offsets = OffsetConverter.ToOffsets(partial, basePose, target);
        Assertions.Check(offsets[Head].IsIdentity && !OffsetConverter.Keyable(partial, Head), "a bone the store can't key gets no offset");
        Assertions.Check(FirstDifference(OffsetConverter.Apply(partial, basePose, offsets), target, skip: Head) < 0, "the others still land");
    }

    /// <summary>
    /// The case that rules out merging per-bone deltas: a child given a position offset, then its parent turned by a
    /// second gesture. The child must follow the turn; keeping its old model-space move would leave it behind.
    /// </summary>
    static void ParentTurnedAfterChildMoved()
    {
        var (captures, store, history, gestures) = Session();
        var partial = Partial();
        var basePose = Model(Locals());

        Frame(captures, store, partial, basePose);
        Assertions.Check(gestures.Begin(Key), "begin on a captured partial");
        Assertions.Check(gestures.Update(pose => PoseTargets.Moved(partial, pose, Hand, new Vector3(0.1f, 0.05f, -0.08f))) && gestures.End(), "move the hand");
        var moved = gestures.Last!.Target!;
        var afterMove = Frame(captures, store, partial, basePose);
        Assertions.Check(FirstDifference(afterMove.Final, moved) < 0, "the hand landed where it was moved");
        var moveOffsets = Stored(store, Key, partial);

        Assertions.Check(gestures.Begin(Key), "begin again");
        var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, 1, 0)), 1.1f);
        Assertions.Check(gestures.Update(pose => PoseTargets.Turned(partial, pose, Arm, turn)) && gestures.End(), "turn the arm");
        var turned = gestures.Last!.Target!;
        var afterTurn = Frame(captures, store, partial, basePose);
        var miss = FirstDifference(afterTurn.Final, turned);
        Assertions.Check(miss < 0, $"every bone lands, the moved hand following the arm{(miss < 0 ? "" : $" (bone {miss} misses)")}");
        Assertions.Check(Near(MotionMath.Relative(afterTurn.Final[Arm], afterTurn.Final[Hand]), MotionMath.Relative(afterMove.Final[Arm], afterMove.Final[Hand])),
            "the hand keeps its place relative to the arm");

        // Merging instead: keep the hand's old move and add only the arm's new turn.
        var merged = (BoneOffset[])moveOffsets.Clone();
        merged[Arm] = moveOffsets[Arm].Then(Stored(store, Key, partial)[Arm]);
        var mergedPose = OffsetConverter.Apply(partial, basePose, merged);
        Assertions.Check(Near(mergedPose[Arm], turned[Arm]) && Vector3.Distance(mergedPose[Hand].Position, turned[Hand].Position) > 1e-2f,
            "merging lands the arm but leaves the hand behind");
        Assertions.Check(history.UndoCount(Key.ObjectIndex) == 2, "two gestures, two undo steps");
    }

    static void ReplacePartial()
    {
        var store = new EditStore();
        var move = BoneOffset.Identity with { Position = Vector3.UnitY };
        var turn = BoneOffset.Identity with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f) };
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "a"), move);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "b"), move);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 1, "c"), move);
        store.Set(new BoneKey(201, SkeletonSlot.MainHand, 0, "a"), move);
        store.Set(new BoneKey(202, SkeletonSlot.Body, 0, "a"), move);
        var before = store.Snapshot;
        Assertions.Check(store.ReplacePartial(Key, [("a", turn), ("d", BoneOffset.Identity), ("e", move)]), "replace a partial");
        var keys = store.Snapshot.Select(edit => edit.Key).ToArray();
        Assertions.Check(store.Get(new BoneKey(201, SkeletonSlot.Body, 0, "a")) == turn && store.Get(new BoneKey(201, SkeletonSlot.Body, 0, "b")).IsIdentity
            && store.Get(new BoneKey(201, SkeletonSlot.Body, 0, "e")) == move, "its old edits go, the new ones stand");
        Assertions.Check(!keys.Contains(new BoneKey(201, SkeletonSlot.Body, 0, "d")), "an identity offset is left out");
        Assertions.Check(keys.Length == 5 && keys.Contains(new BoneKey(201, SkeletonSlot.Body, 1, "c")) && keys.Contains(new BoneKey(201, SkeletonSlot.MainHand, 0, "a"))
            && keys.Contains(new BoneKey(202, SkeletonSlot.Body, 0, "a")), "other partials, slots and actors keep theirs");
        Assertions.Check(before.Length == 5 && before.Any(edit => edit.Key.Bone == "b"), "the old snapshot is untouched");
        var published = store.Snapshot;
        Assertions.Check(!store.ReplacePartial(Key, [("a", move), ("b", BoneOffset.Identity with { Position = new Vector3(float.NaN) })]) && store.Snapshot == published,
            "an invalid offset changes nothing");
        Assertions.Check(!store.ReplacePartial(Key, [("", move)]) && !store.ReplacePartial(Key with { Partial = -1 }, []) && store.Snapshot == published,
            "a nameless bone or an unusable partial changes nothing");
        Assertions.Check(store.ReplacePartial(Key, []) && store.Snapshot.Count(edit => edit.Key.PartialKey == Key) == 0 && store.Count == 3, "an empty set clears the partial");
    }

    static void RestoreActor()
    {
        var store = new EditStore();
        var move = BoneOffset.Identity with { Position = Vector3.UnitX };
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "a"), move);
        store.Set(new BoneKey(203, SkeletonSlot.Body, 0, "a"), move);
        var saved = store.Snapshot;
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "b"), move);
        store.Set(new BoneKey(202, SkeletonSlot.Body, 0, "a"), move);
        store.ClearActor(203);
        Assertions.Check(!EditStore.SameActor(saved, store.Snapshot, 201) && EditStore.ActorEdits(store.Snapshot, 201).Length == 2, "the actor's edits changed");
        store.RestoreActor(201, saved);
        Assertions.Check(EditStore.SameActor(saved, store.Snapshot, 201), "restoring puts the actor's edits back");
        Assertions.Check(store.Get(new BoneKey(202, SkeletonSlot.Body, 0, "a")) == move && store.Get(new BoneKey(203, SkeletonSlot.Body, 0, "a")).IsIdentity,
            "other actors keep theirs");
        Assertions.Check(EditStore.ActorEdits(saved, 202).Length == 0 && EditStore.ActorEdits([], 201).Length == 0, "an actor with no edits has an empty run");
    }

    static void GestureHistory()
    {
        var (captures, store, history, gestures) = Session();
        var partial = Partial();
        var basePose = Model(Locals());
        var actor = Key.ObjectIndex;

        Frame(captures, store, partial, basePose);
        gestures.Begin(Key);
        gestures.Update(pose => PoseTargets.Turned(partial, pose, Spine, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f)));
        gestures.Update(pose => PoseTargets.Turned(partial, pose, Spine, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f)));
        Assertions.Check(gestures.End() && history.UndoCount(actor) == 1, "a gesture with several updates is one step");
        var first = store.Snapshot;

        Frame(captures, store, partial, basePose);
        gestures.Begin(Key);
        gestures.Update(pose => PoseTargets.Moved(partial, pose, Head, new Vector3(0, 0.2f, 0)));
        gestures.End();
        var second = store.Snapshot;
        Assertions.Check(history.UndoCount(actor) == 2 && store.Count == 2, "a second step");

        Assertions.Check(gestures.Undo(actor) && EditStore.SameActor(store.Snapshot, first, actor) && history.RedoCount(actor) == 1, "undo goes back one step");
        Assertions.Check(gestures.Undo(actor) && store.Count == 0 && !gestures.Undo(actor), "undo to nothing, then no more");
        Assertions.Check(gestures.Redo(actor) && EditStore.SameActor(store.Snapshot, first, actor), "redo");
        Assertions.Check(gestures.Redo(actor) && EditStore.SameActor(store.Snapshot, second, actor) && !gestures.Redo(actor), "redo to the end");

        gestures.Undo(actor);
        Frame(captures, store, partial, basePose);
        gestures.Begin(Key);
        gestures.Update(pose => PoseTargets.Moved(partial, pose, Leg, new Vector3(0.1f, 0, 0)));
        gestures.End();
        Assertions.Check(history.RedoCount(actor) == 0 && history.UndoCount(actor) == 2, "a new step drops the redo steps");

        var other = Key with { ObjectIndex = 202 };
        Frame(captures, store, partial, basePose, other);
        gestures.Begin(other);
        gestures.Update(pose => PoseTargets.Moved(partial, pose, Leg, new Vector3(0.1f, 0, 0)));
        gestures.End();
        var mine = store.Snapshot;
        Assertions.Check(gestures.Undo(202) && EditStore.SameActor(store.Snapshot, mine, actor) && EditStore.ActorEdits(store.Snapshot, 202).Length == 0,
            "undo works per actor");
        history.Clear(actor);
        Assertions.Check(history.UndoCount(actor) == 0 && history.RedoCount(202) == 1, "clearing one actor's history keeps the others'");
        history.ClearAll();
        Assertions.Check(history.RedoCount(202) == 0, "clear all");
    }

    static void HistoryTrim()
    {
        var (captures, store, history, gestures) = Session();
        var partial = Partial();
        var basePose = Model(Locals());
        for (var i = 1; i <= PoseHistory.Limit + 5; i++)
        {
            Frame(captures, store, partial, basePose);
            gestures.Begin(Key);
            gestures.Update(_ => PoseTargets.Moved(partial, basePose, Head, new Vector3(0, 0.01f * i, 0)));
            gestures.End();
        }
        Assertions.Check(history.UndoCount(Key.ObjectIndex) == PoseHistory.Limit, "trimmed to the limit");
        while (gestures.Undo(Key.ObjectIndex)) { }
        var head = new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, PoseFixture.Names[Head]);
        Assertions.Check(Near(store.Get(head).Position, new Vector3(0, 0.05f, 0)), "the oldest steps were dropped: undo stops at the fifth");
    }

    static void CancelAndEmptyGestures()
    {
        var (captures, store, history, gestures) = Session();
        var partial = Partial();
        var basePose = Model(Locals());
        Frame(captures, store, partial, basePose);
        gestures.Begin(Key);
        gestures.Update(pose => PoseTargets.Moved(partial, pose, Head, new Vector3(0, 0.1f, 0)));
        gestures.End();
        var before = store.Snapshot;

        Frame(captures, store, partial, basePose);
        gestures.Begin(Key);
        gestures.Update(pose => PoseTargets.Turned(partial, pose, Hips, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f)));
        Assertions.Check(!EditStore.SameActor(before, store.Snapshot, Key.ObjectIndex), "an update changes the edits at once");
        Assertions.Check(!gestures.Undo(Key.ObjectIndex), "no undo while a gesture is active");
        Assertions.Check(gestures.Cancel() && gestures.Active == null && EditStore.SameActor(before, store.Snapshot, Key.ObjectIndex)
            && history.UndoCount(Key.ObjectIndex) == 1, "cancel puts the edits back and leaves no step");

        Frame(captures, store, partial, basePose);
        gestures.Begin(Key);
        Assertions.Check(!gestures.End() && history.UndoCount(Key.ObjectIndex) == 1, "a gesture without updates leaves no step");
        Assertions.Check(!gestures.End() && !gestures.Cancel(), "nothing to end or cancel");
    }

    static void BeginInTheFrameOneEnded()
    {
        var (captures, store, history, gestures) = Session();
        var partial = Partial();
        var basePose = Model(Locals());
        var before = store.Snapshot;
        Frame(captures, store, partial, basePose);
        gestures.Begin(Key, GestureMode.Start);
        MotionTransform[] target = [];
        // On over the frames after the mouse let go, until another edit begins.
        for (var i = 1; i <= 3; i++)
        {
            Frame(captures, store, partial, basePose);
            gestures.Update(pose => target = PoseTargets.Turned(partial, pose, Spine, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.2f * i)));
        }
        gestures.End();
        gestures.Begin(Key, GestureMode.Start);
        Assertions.Check(FirstDifference(gestures.Active!.Start, target) < 0, "a gesture begun in the frame another ended in starts from its last update");
        gestures.Cancel();
        // What is drawn is still the update before: held against that start it looks as if the game drew the bones elsewhere.
        Assertions.Check(!gestures.Shown && FirstDifference(captures.Latest(Key)!.Final, target) >= 0, "that frame doesn't show it yet");
        Frame(captures, store, partial, basePose);
        Assertions.Check(gestures.Shown && gestures.Begin(Key, GestureMode.Start) && FirstDifference(gestures.Active!.Start, captures.Latest(Key)!.Final) < 0 &&
            FirstDifference(gestures.Active!.Start, target) < 0, "the next one does, and a gesture begun then starts from the pose drawn");
        gestures.Cancel();
        Assertions.Check(history.UndoCount(Key.ObjectIndex) == 1 && gestures.Undo(Key.ObjectIndex) && EditStore.SameActor(before, store.Snapshot, Key.ObjectIndex),
            "a gesture over several frames is one step, undone exactly");
    }

    static void GestureRefusals()
    {
        var (captures, store, _, gestures) = Session();
        var partial = Partial();
        var basePose = Model(Locals());
        Assertions.Check(!gestures.Begin(Key), "no capture, no gesture");
        Frame(captures, store, partial, basePose);
        Assertions.Check(gestures.Begin(Key) && !gestures.Begin(Key), "one gesture at a time");
        Assertions.Check(!gestures.Update(_ => basePose[..3]), "a target of another length is refused");
        captures.Frame++;
        Assertions.Check(!gestures.Update(_ => basePose), "a stale capture is refused");
        Frame(captures, store, Partial(), basePose);
        Assertions.Check(!gestures.Update(_ => basePose), "a rebuilt partial is refused");
        Assertions.Check(store.Count == 0, "refused updates change nothing");
        gestures.Drop(Key.ObjectIndex);
        Assertions.Check(gestures.Active == null && gestures.Last == null, "dropping the actor forgets its gesture");
    }

    /// <summary>An update that leaves the partial no offsets must not stop the writer copying it for the next update.</summary>
    static void GestureKeepsItsWatch()
    {
        var (captures, store, _, gestures) = Session();
        var partial = Partial();
        var basePose = Model(Locals());
        store.Set(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, PoseFixture.Names[Head]), BoneOffset.Identity with { Position = Vector3.UnitY });
        Assertions.Check(WriterFrame(captures, store, partial, basePose) != null, "an edited partial is copied without a watch");
        Assertions.Check(gestures.Begin(Key) && captures.IsWatched(Key), "the gesture watches its partial");
        Assertions.Check(gestures.Update(_ => basePose) && store.Count == 0, "back to the base: no offsets left");
        Assertions.Check(WriterFrame(captures, store, partial, basePose) != null, "still copied, being watched");
        Assertions.Check(gestures.Update(pose => PoseTargets.Moved(partial, pose, Head, new Vector3(0, 0.3f, 0))), "so the next update is taken");
        Assertions.Check(gestures.End() && !captures.IsWatched(Key), "ending takes the gesture's watch off");
        Assertions.Check(WriterFrame(captures, store, partial, basePose) is { } capture && gestures.Last!.UpdatedFrame < capture.Frame, "the update's frame is before the next copy");

        captures.Watch(Key);
        gestures.Begin(Key);
        gestures.Cancel();
        Assertions.Check(captures.IsWatched(Key), "a watch put on before the gesture stays");
    }

    /// <summary>Earlier edits on the head and the leg, and the base pose the game makes at gesture start and a frame later.</summary>
    static (EditStore Store, PoseCaptures Captures, PoseGestures Gestures, PartialSkeleton Partial, MotionTransform[] Moving, BoneOffset Head, BoneOffset Leg)
        Moving(GestureMode mode)
    {
        var (captures, store, _, gestures) = Session();
        var partial = Partial();
        var head = BoneOffset.Identity with { Position = new Vector3(0.02f, 0.03f, -0.01f) };
        var leg = BoneOffset.Identity with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.35f), Scale = new Vector3(0.1f) };
        store.Set(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, PoseFixture.Names[Head]), head);
        store.Set(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, PoseFixture.Names[Leg]), leg);
        Frame(captures, store, partial, Model(Locals()));
        gestures.Begin(Key, mode);
        // The game's motion moves every bone before the first update.
        var moving = Model(Locals(42));
        Frame(captures, store, partial, moving);
        return (store, captures, gestures, partial, moving, head, leg);
    }

    /// <summary>With the game's motion running, a gesture changes its bones on top of this frame's pose and leaves the rest riding along.</summary>
    static void RidesAlongWithMotion()
    {
        var (store, captures, gestures, partial, moving, head, leg) = Moving(GestureMode.Current);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(0, 1, 1)), 0.8f);
        Assertions.Check(gestures.Update(pose => PoseTargets.Turned(partial, pose, Arm, turn)), "turn the arm while the base moves");
        BoneOffset Stored(int bone) => store.Get(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, PoseFixture.Names[bone]));
        Assertions.Check(Stored(Head) == head && Stored(Leg) == leg, "untouched bones keep their start offsets exactly");
        Assertions.Check(store.Count == 3 && !Stored(Arm).IsIdentity && Stored(Hand).IsIdentity, "the arm gets one new offset; its hand needs none");

        // This frame's pose with the start offsets, as the writer shows it.
        var current = OffsetConverter.Apply(partial, moving, gestures.Active!.StartOffsets);
        var final = Frame(captures, store, partial, moving).Final;
        Assertions.Check(Near(final[Arm].Position, current[Arm].Position) && Near(final[Arm].Rotation, turn * current[Arm].Rotation),
            "the arm lands on this frame's pose turned");
        Assertions.Check(Near(MotionMath.Relative(final[Arm], final[Hand]), MotionMath.Relative(current[Arm], current[Hand])), "its hand follows from where it is now");
        Assertions.Check(Near(final[Head], current[Head]) && Near(final[Leg], current[Leg]) && Near(final[Hips], current[Hips]),
            "the other bones ride along as before");
        Assertions.Check(FirstDifference(OffsetConverter.Placed(partial, moving, gestures.Active!.StartOffsets), current) < 0,
            "worked out parent by parent, the writer's pose is the same");
        gestures.End();
    }

    /// <summary>The start-pose mode for solvers: the changed bones are held where the start pose put them, the rest ride along.</summary>
    static void StartModeHoldsTheChange()
    {
        var (store, captures, gestures, partial, moving, head, leg) = Moving(GestureMode.Start);
        var start = gestures.Active!.Start;
        Assertions.Check(gestures.Update(pose => PoseTargets.Moved(partial, pose, Spine, new Vector3(0, 0.1f, 0))), "move the spine from the start pose");
        var final = Frame(captures, store, partial, moving).Final;
        var target = gestures.Active!.Target!;
        Assertions.Check(Near(target[Spine].Position, start[Spine].Position + new Vector3(0, 0.1f, 0)) && Near(final[Spine], target[Spine])
            && Near(final[Head], target[Head]) && Near(final[Hand], target[Hand]), "the spine and the bones below it land where the start pose moved puts them");
        Assertions.Check(store.Get(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, PoseFixture.Names[Leg])) == leg, "an untouched bone keeps its start offset");
        Assertions.Check(Near(final[Leg], OffsetConverter.Apply(partial, moving, gestures.Active!.StartOffsets)[Leg]), "and rides along");
        gestures.Cancel();
        Assertions.Check(store.Count == 2 && store.Get(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, PoseFixture.Names[Head])) == head, "cancel");
    }

    /// <summary>
    /// A parent turned by less than <see cref="OffsetConverter.TurnNoise"/> stays put, and the bones below it, which only follow
    /// it, get no offset either: measured in model space they would have got moves of a few micrometres (the zero-value edits a
    /// reset to reference left on the hair and ears).
    /// </summary>
    static void NoiseLeavesNoOffsets()
    {
        for (var seed = 0; seed < 50; seed++)
        {
            var random = new Random(seed);
            var locals = Locals(seed);
            locals[Root] = locals[Root] with { Position = new Vector3(0.3f, 1.2f, -0.4f) };
            var partial = Partial(Locals(seed + 1000));
            var basePose = Model(locals);
            var target = PoseTargets.Turned(partial, basePose, Spine, RandomTurn(random, 2e-4f));
            Assertions.Check(Count(OffsetConverter.ToOffsets(partial, basePose, target)) == 0, $"seed {seed}: a turn below the noise leaves no offset");
        }

        var (captures, store, _, gestures) = Session();
        var moved = Locals();
        moved[Root] = moved[Root] with { Position = new Vector3(0.3f, 1.2f, -0.4f) };
        var body = Partial();
        Frame(captures, store, body, Model(moved));
        gestures.Begin(Key);
        Assertions.Check(gestures.Update(pose => PoseTargets.Turned(body, pose, Spine, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1e-4f))) && store.Count == 0,
            "a gesture's nudge below the noise stores nothing");
        Assertions.Check(gestures.Update(pose => PoseTargets.Turned(body, pose, Spine, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f)))
            && store.Count == 1 && !store.Get(new BoneKey(Key.ObjectIndex, Key.Slot, Key.Partial, PoseFixture.Names[Spine])).IsIdentity,
            "a real turn is one offset; the bones below follow it");
        gestures.End();
    }

    static void ClearPicks()
    {
        var (_, store, history, gestures) = Session();
        var skeleton = new Skeleton();
        skeleton.Set(PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, 6), "body.sklb",
            ["n_root", "j_kosi", "j_sebo_a", "j_kubi", "j_kao", "j_mimi_l"], [-1, 0, 1, 2, 3, 4], -1, -1));
        skeleton.Set(PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, 3), "face.sklb", ["j_kao", "j_f_face", "j_f_bero_01"], [-1, 0, 1], 4, 0));
        skeleton.Link();
        var move = BoneOffset.Identity with { Position = Vector3.UnitZ };
        BoneKey Body(string bone) => new(201, SkeletonSlot.Body, 0, bone);
        BoneKey FaceBone(string bone) => new(201, SkeletonSlot.Body, 1, bone);
        foreach (var key in new[] { Body("j_kubi"), Body("j_kao"), Body("j_mimi_l"), FaceBone("j_kao"), FaceBone("j_f_face"), FaceBone("j_f_bero_01"),
            new BoneKey(201, SkeletonSlot.MainHand, 0, "j_kao"), new BoneKey(202, SkeletonSlot.Body, 0, "j_kao") })
            store.Set(key, move);
        var start = store.Snapshot;

        Assertions.Check(gestures.Clear(201, PoseTargets.Face(skeleton)) == 5, "the face: j_kao and everything below it, across partials");
        Assertions.Check(store.Get(Body("j_kubi")) == move && store.Get(new BoneKey(201, SkeletonSlot.MainHand, 0, "j_kao")) == move
            && store.Get(new BoneKey(202, SkeletonSlot.Body, 0, "j_kao")) == move, "the neck, another slot and another actor keep theirs");
        Assertions.Check(history.UndoCount(201) == 1 && gestures.Undo(201) && EditStore.SameActor(start, store.Snapshot, 201), "one undo step, undone");
        Assertions.Check(gestures.Clear(201, PoseTargets.OneBone(Body("j_kubi"))) == 1 && store.Get(Body("j_kubi")).IsIdentity, "one bone");
        Assertions.Check(gestures.Clear(201, PoseTargets.OnePartial(new PartialKey(201, SkeletonSlot.Body, 1))) == 3, "one partial");
        Assertions.Check(gestures.Clear(201, PoseTargets.WholeActor) == 3 && EditStore.ActorEdits(store.Snapshot, 201).Length == 0
            && store.Get(new BoneKey(202, SkeletonSlot.Body, 0, "j_kao")) == move, "the whole actor, no other");
        Assertions.Check(gestures.Clear(201, PoseTargets.WholeActor) == 0 && history.UndoCount(201) == 3, "nothing cleared, no step");
        Assertions.Check(gestures.ClearAll() == 1 && store.Count == 0 && history.UndoCount(202) == 1 && gestures.Undo(202) && store.Count == 1,
            "clear all: an undo step per actor");
    }
}
