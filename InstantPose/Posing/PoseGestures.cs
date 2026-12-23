namespace InstantPose.Posing;

/// <summary>What a gesture's changes are built on each update.</summary>
internal enum GestureMode
{
    /// <summary>
    /// This frame's pose: the newest base pose with the offsets the partial had when the gesture began. The change rides
    /// along with the game's motion, and the bones it doesn't touch keep their offsets exactly. The default, for every
    /// plain edit (gizmo and ball turns and moves, typed values, reset to rest) and for solves that can run again each
    /// frame from where the bones are now.
    /// </summary>
    Current,

    /// <summary>
    /// The pose the gesture began from (<see cref="PoseGesture.Start"/>), the same every update. The bones the change
    /// touches are held where the change puts them in model space and stop riding along. For P1.3's solvers that work from
    /// the gesture's start pose (Instant Edit's <c>dragFrom</c>, <c>TurnStart.From</c>, held hands and feet). With the
    /// game's motion paused both modes give the same result.
    /// </summary>
    Start,
}

/// <summary>What happened to an actor's pose through the gestures, for the change feed (GPose Together, gpose-together-map section 3.8).</summary>
internal enum GestureChange
{
    /// <summary>A gesture or a group began on the actor.</summary>
    Began,

    /// <summary>An update of the open gesture or group member stored new offsets: <see cref="GestureEvent.Gesture"/> holds its target.</summary>
    Updated,

    /// <summary>The open gesture or group ended, was cancelled or was dropped.</summary>
    Ended,

    /// <summary>The actor's edits changed in one go, outside any gesture: an undo, a redo, a clear, a stash put back, a reset, another player's pose applied.</summary>
    Replaced,
}

/// <summary>One <see cref="PoseGestures.Changed"/> event: what happened, on which actor, and for an update the gesture it was.</summary>
internal readonly record struct GestureEvent(GestureChange Change, int ObjectIndex, PoseGesture? Gesture = null);

/// <summary>One gesture on one partial: what it started from and what it last sent.</summary>
internal sealed class PoseGesture(PartialKey key, GestureMode mode, PartialSkeleton partial, MotionTransform[] start, BoneEdit[] startEdits,
    BoneOffset[] startOffsets, bool watching)
{
    public PartialKey Key { get; } = key;

    public GestureMode Mode { get; } = mode;

    /// <summary>Whether the gesture put the watch on its partial, and takes it off when it ends.</summary>
    public bool Watching { get; } = watching;

    /// <summary>The bone data the gesture solves on; a rebuilt partial stops its updates.</summary>
    public PartialSkeleton Partial { get; } = partial;

    /// <summary>The partial's final pose when the gesture began, in model space, copied; without the gaze's turn when the gaze turned it.</summary>
    public MotionTransform[] Start { get; } = start;

    /// <summary>The edit store's snapshot when the gesture began: what <see cref="PoseGestures.Cancel"/> puts back.</summary>
    public BoneEdit[] StartEdits { get; } = startEdits;

    /// <summary>The partial's offsets when the gesture began, by bone index as the writer finds them (identity where none).</summary>
    public BoneOffset[] StartOffsets { get; } = startOffsets;

    /// <summary>The actor's face expression weights when the gesture began (null for none): what its undo step and a cancel put back.</summary>
    public ExpressionWeights? WeightsStart { get; init; }

    /// <summary>The pose the last update's change was built on, null before the first update.</summary>
    public MotionTransform[]? Pose { get; set; }

    /// <summary>The last target sent, null before the first update.</summary>
    public MotionTransform[]? Target { get; set; }

    /// <summary>The offsets the last update stored, by bone index (identity where none).</summary>
    public BoneOffset[]? Offsets { get; set; }

    public int Updates { get; set; }

    /// <summary>The writer frame of the base pose the last update was converted against, -1 before the first.</summary>
    public long UpdatedFrame { get; set; } = -1;
}

/// <summary>
/// One gesture on several partials of one actor (a pose import: the body, the face, the hair, the weapons), each member updated with
/// its own target, ended as one undo step that holds the whole actor's edits and, when the actor's model transform changed while it was
/// open (a pose import's actor transform), that change too. <see cref="Yields"/> marks a preview: another tool starting cancels it, or has
/// its owner end it (<see cref="YieldCommit"/>), rather than waiting for it. A change of the actor's face expression weights made while it is open (an import setting them to 0) belongs to it too.
/// </summary>
internal sealed class GestureGroup(int objectIndex, BoneEdit[] startEdits, PoseGesture[] members, bool yields, ModelPose? modelStart = null,
    ExpressionWeights? weightsStart = null)
{
    public int ObjectIndex { get; } = objectIndex;

    /// <summary>The edit store's snapshot when the group began: what <see cref="PoseGestures.CancelGroup"/> puts back.</summary>
    public BoneEdit[] StartEdits { get; } = startEdits;

    /// <summary>The actor's model transform when the group began (null for none): what <see cref="PoseGestures.CancelGroup"/> puts back.</summary>
    public ModelPose? ModelStart { get; } = modelStart;

    /// <summary>The actor's face expression weights when the group began (null for none): what <see cref="PoseGestures.CancelGroup"/> puts back.</summary>
    public ExpressionWeights? WeightsStart { get; } = weightsStart;

    /// <summary>One gesture per partial, in the order the keys were given.</summary>
    public IReadOnlyList<PoseGesture> Members { get; } = members;

    /// <summary>Whether another gesture, an undo, a redo or a reset ends the group (a live preview: cancelled, or kept by <see cref="YieldCommit"/>) instead of being refused.</summary>
    public bool Yields { get; } = yields;

    /// <summary>
    /// What a group that yields does instead of being cancelled when another tool begins (not on an undo or a redo): its owner ends it as one undo step
    /// (a pose import's preview, the pose applied). Null cancels it.
    /// </summary>
    public Action? YieldCommit { get; init; }

    public PoseGesture? Member(PartialKey key)
    {
        foreach (var member in Members)
            if (member.Key == key)
                return member;
        return null;
    }
}

/// <summary>
/// Edits as gestures. A drag, a ball turn or a typed value begins on one partial, sends its change as often as it likes
/// (the whole change since the gesture began, built with <see cref="PoseTargets"/> on the pose it is handed, see
/// <see cref="GestureMode"/>), and ends with one undo step. Each update turns the target into the partial's whole offset
/// set against the newest base pose (p1-map section 1), so the result depends only on the aim and doesn't drift. Bones
/// the change leaves exactly as they were keep their offsets from the gesture's start, bit for bit; only the changed
/// bones are converted. A group gesture (<see cref="BeginGroup"/>) does the same on several partials of one actor at once
/// and ends as one undo step; one that yields (a pose import's preview) makes way for whatever begins next, ended by its owner or
/// cancelled, the central check every tool passes through (<see cref="Yield"/>). With <paramref name="models"/>, a change of the actor's model transform
/// made while a group is open belongs to the group: its undo step holds it, and a cancel, whichever path it comes by, puts the
/// transform back. With <paramref name="expressions"/> the same holds for the actor's face expression weights: a change of them while a gesture
/// or group is open (a slider's drag, a change that sets them to 0) is in its undo step, and a cancel puts them back. Another player's pose
/// (GPose Together) lands outside the gesture slots (<see cref="ApplyOutside"/>), beside whatever is open on your other actors.
/// Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class PoseGestures(EditStore store, PoseHistory history, PoseCaptures captures, ActorTransforms? models = null,
    ExpressionStore? expressions = null)
{
    // The writer frame in which the edits last changed outside an update (a cancel, an undo, a reset): that frame's final
    // poses still show the edits from before, so a gesture beginning in it builds its start from the base pose instead. So does one beginning in the
    // frame another ended in with an update.
    private long restoredFrame = -1;

    /// <summary>
    /// Whether the writer's latest frame shows the edits as they are now. Not in the frame they changed in outside an update, or a gesture ended in with
    /// one: what is drawn then is still the pose from before, and can't be held against the start of a gesture that begins.
    /// </summary>
    public bool Shown => restoredFrame != captures.Frame;

    /// <summary>The single-partial gesture under way, or null (a group gesture is <see cref="Group"/>).</summary>
    public PoseGesture? Active { get; private set; }

    /// <summary>The group gesture under way, or null.</summary>
    public GestureGroup? Group { get; private set; }

    /// <summary>The gesture that began last, active or ended, so its target can still be read.</summary>
    public PoseGesture? Last { get; private set; }

    /// <summary>
    /// Raised, on the framework thread, as each gesture begins, updates and ends, and after each change of an actor's edits made outside a
    /// gesture (GPose Together's change feed). Handlers must not begin, update or end gestures.
    /// </summary>
    public event Action<GestureEvent>? Changed;

    /// <summary>
    /// Begins a gesture on a partial captured in the writer's latest frame (watch it a frame ahead). The partial stays
    /// watched while the gesture lasts, so it is still captured when an update leaves it no offsets. A group that yields is
    /// cancelled first. False when a gesture or a group that doesn't yield is under way, the partial has no fresh capture,
    /// or its bones don't come after their parents.
    /// </summary>
    public bool Begin(PartialKey key, GestureMode mode = GestureMode.Current)
    {
        if (Active != null || !Yield())
            return false;
        if (Start(key, mode, store.Snapshot) is not { } gesture)
            return false;
        Active = Last = gesture;
        Raise(GestureChange.Began, key.ObjectIndex);
        return true;
    }

    /// <summary>
    /// Begins one gesture on several partials of one actor, every one captured in the writer's latest frame; <paramref name="yields"/>
    /// makes it a preview that any other tool cancels, or ends through <paramref name="yieldCommit"/> when given (<see cref="GestureGroup.YieldCommit"/>).
    /// All or nothing: false, beginning none, when a gesture or a group is under way (a group that yields makes way first), the keys are
    /// empty, repeat or span actors, or any partial has no fresh capture or doesn't fit. Its members update with
    /// <see cref="Update(PartialKey, Func{MotionTransform[], MotionTransform[]})"/>.
    /// </summary>
    public bool BeginGroup(IReadOnlyList<PartialKey> keys, bool yields = false, GestureMode mode = GestureMode.Current, Action? yieldCommit = null)
    {
        if (Active != null || !Yield() || keys.Count == 0 || keys.Distinct().Count() != keys.Count || keys.Any(key => key.ObjectIndex != keys[0].ObjectIndex))
            return false;
        var edits = store.Snapshot;
        var members = new PoseGesture[keys.Count];
        for (var i = 0; i < keys.Count; i++)
        {
            if (Start(keys[i], mode, edits) is { } member)
            {
                members[i] = member;
                continue;
            }
            // The watches the members before put on come off again.
            for (var j = 0; j < i; j++)
                Finish(members[j]);
            return false;
        }
        Group = new GestureGroup(keys[0].ObjectIndex, edits, members, yields, models?.Get(keys[0].ObjectIndex), expressions?.Get(keys[0].ObjectIndex))
        {
            YieldCommit = yieldCommit,
        };
        Last = members[0];
        Raise(GestureChange.Began, keys[0].ObjectIndex);
        return true;
    }

    /// <summary>
    /// Puts the open group's actor model transform back as it was when the group began (an import whose actor transform was switched
    /// off). False when no group is open or the transform is as it began.
    /// </summary>
    public bool RestoreGroupModel() => Group is { } group && RestoreModel(group);

    /// <summary>
    /// Builds this update's target with <paramref name="change"/> (handed the pose to build on, a fresh copy, see
    /// <see cref="GestureMode"/>; null refuses the update) and replaces the partial's offsets with those that land it on
    /// the newest base pose. False, changing nothing, when no gesture is active, the change refuses or gives a pose that
    /// doesn't fit the partial or isn't finite, or the partial has no fresh capture or was rebuilt since the gesture began.
    /// </summary>
    public bool Update(Func<MotionTransform[], MotionTransform[]?> change) => Active is { } gesture && Update(gesture, change);

    /// <summary>
    /// <see cref="Update(Func{MotionTransform[], MotionTransform[]})"/> for the gesture on <paramref name="key"/>: the group's member on
    /// that partial, or the single gesture when it is on it. False when neither is.
    /// </summary>
    public bool Update(PartialKey key, Func<MotionTransform[], MotionTransform[]?> change)
    {
        var gesture = Group?.Member(key) ?? (Active?.Key == key ? Active : null);
        return gesture != null && Update(gesture, change);
    }

    /// <summary>
    /// An update that gives the partial's offsets themselves: <paramref name="change"/> gets the newest base pose and the offsets the gesture began
    /// with (by bone index, neither to be written to) and returns the ones to store, taken as they are, unconverted, so a bone given its old
    /// offset has it bit for bit (a named expression, <see cref="WornFaces"/>). False, changing nothing, as for the other updates.
    /// </summary>
    public bool UpdateOffsets(PartialKey key, Func<MotionTransform[], BoneOffset[], BoneOffset[]?> change)
    {
        if ((Group?.Member(key) ?? (Active?.Key == key ? Active : null)) is not { } gesture || captures.Latest(key) is not { } capture ||
            capture.Partial != gesture.Partial || change(capture.Base, gesture.StartOffsets) is not { } offsets || offsets.Length != capture.Base.Length)
            return false;
        return Store(gesture, capture, OffsetConverter.Placed(gesture.Partial, capture.Base, gesture.StartOffsets),
            OffsetConverter.Placed(gesture.Partial, capture.Base, offsets), offsets, true);
    }

    /// <summary>
    /// Gives each of one actor's partials the target <paramref name="target"/> builds (handed the key, the partial and the pose to build on, a fresh
    /// copy, as an update of a group member is) in one go, outside the gesture slots, leaving no undo step (another player's pose applied, GPose
    /// Together): a gesture or a group open on another actor goes on untouched, a preview included, which isn't asked to make way (<see cref="Yield"/>).
    /// All or nothing: false, the actor's edits put back, when a gesture or a group is open on this actor, the keys are empty, repeat or span actors,
    /// any partial has no fresh capture or doesn't fit, or an update is refused; <paramref name="built"/> then says whether the refused update's target
    /// had been built (the target itself refused, rather than the partial's copies changing).
    /// </summary>
    public bool ApplyOutside(IReadOnlyList<PartialKey> keys, Func<PartialKey, PartialSkeleton, MotionTransform[], MotionTransform[]?> target, out bool built)
    {
        built = false;
        if (keys.Count == 0 || keys.Distinct().Count() != keys.Count || keys.Any(key => key.ObjectIndex != keys[0].ObjectIndex))
            return false;
        var objectIndex = keys[0].ObjectIndex;
        if (Active?.Key.ObjectIndex == objectIndex || Group?.ObjectIndex == objectIndex)
            return false;
        var before = store.Snapshot;
        var gestures = new List<PoseGesture>(keys.Count);
        bool updating = false, applied = false;
        try
        {
            foreach (var key in keys)
            {
                if (Start(key, GestureMode.Current, before) is not { } gesture)
                    return false;
                gestures.Add(gesture);
            }
            updating = true;
            foreach (var gesture in gestures)
            {
                var made = false;
                if (Update(gesture, current =>
                    {
                        made = true;
                        return target(gesture.Key, gesture.Partial, current);
                    }, raise: false))
                    continue;
                built = made;
                return false;
            }
            applied = true;
        }
        finally
        {
            foreach (var gesture in gestures)
                Finish(gesture);
            // A refusal or a throw part of the way leaves none of it.
            if (updating && !applied)
                Restore(objectIndex, before);
        }
        Raise(GestureChange.Replaced, objectIndex);
        return true;
    }

    private bool Update(PoseGesture gesture, Func<MotionTransform[], MotionTransform[]?> change, bool raise = true)
    {
        var capture = captures.Latest(gesture.Key);
        if (capture == null || capture.Partial != gesture.Partial)
            return false;
        var pose = gesture.Mode == GestureMode.Current
            ? OffsetConverter.Placed(gesture.Partial, capture.Base, gesture.StartOffsets)
            : (MotionTransform[])gesture.Start.Clone();
        var built = (MotionTransform[])pose.Clone();
        var target = change(built);
        if (target == null || target.Length != pose.Length)
            return false;

        // A bone the change left exactly as it was, under a parent that keeps its offset too, keeps its start offset; the
        // changed bones and everything below them are converted.
        var kept = new BoneOffset?[pose.Length];
        for (var b = 0; b < pose.Length; b++)
        {
            var parent = gesture.Partial.Bones[b].ParentIndex;
            if (target[b] == pose[b] && (parent < 0 || kept[parent].HasValue))
                kept[b] = gesture.StartOffsets[b];
        }
        return Store(gesture, capture, pose, target, OffsetConverter.ToOffsets(gesture.Partial, capture.Base, target, kept), raise);
    }

    /// <summary>The end of every update: the partial's edits become <paramref name="offsets"/>. False, changing nothing, when the store refuses them.</summary>
    private bool Store(PoseGesture gesture, PoseCapture capture, MotionTransform[] pose, MotionTransform[] target, BoneOffset[] offsets, bool raise)
    {
        var named = new List<(string Bone, BoneOffset Offset)>();
        for (var b = 0; b < offsets.Length; b++)
            if (!offsets[b].IsIdentity)
                named.Add((gesture.Partial.Bones[b].Name, offsets[b]));
        // Edits on names the partial doesn't have now stay as they were.
        foreach (var edit in EditStore.ActorEdits(gesture.StartEdits, gesture.Key.ObjectIndex))
            if (edit.Key.PartialKey == gesture.Key && gesture.Partial.IndexOf(edit.Key.Bone) < 0)
                named.Add((edit.Key.Bone, edit.Offset));
        if (!store.ReplacePartial(gesture.Key, named))
            return false;
        gesture.Pose = pose;
        gesture.Target = target;
        gesture.Offsets = offsets;
        gesture.Updates++;
        gesture.UpdatedFrame = capture.Frame;
        if (raise)
            Raise(GestureChange.Updated, gesture.Key.ObjectIndex, gesture);
        return true;
    }

    /// <summary>Ends the gesture. True when it changed the actor's edits and left an undo step.</summary>
    public bool End()
    {
        var gesture = Active;
        if (gesture == null)
            return false;
        Active = null;
        Finish(gesture);
        if (gesture.Updates > 0 && gesture.UpdatedFrame == captures.Frame)
            restoredFrame = captures.Frame;
        var pushed = Push(gesture.Key.ObjectIndex, gesture.StartEdits, gesture.WeightsStart);
        Raise(GestureChange.Ended, gesture.Key.ObjectIndex);
        return pushed;
    }

    /// <summary>
    /// Ends the group as one undo step. True when it changed the actor's edits, its model transform or its expression weights and left one.
    /// </summary>
    public bool EndGroup()
    {
        var group = Group;
        if (group == null)
            return false;
        FinishGroup(group);
        var pushed = Push(group.ObjectIndex, group.StartEdits, group.WeightsStart, group);
        Raise(GestureChange.Ended, group.ObjectIndex);
        return pushed;
    }

    /// <summary>Ends the gesture and puts the actor's edits back as they were when it began. False when none was active.</summary>
    public bool Cancel()
    {
        var gesture = Active;
        if (gesture == null)
            return false;
        Active = null;
        Finish(gesture);
        Restore(gesture.Key.ObjectIndex, gesture.StartEdits);
        expressions?.Restore(gesture.Key.ObjectIndex, gesture.WeightsStart);
        Raise(GestureChange.Ended, gesture.Key.ObjectIndex);
        return true;
    }

    /// <summary>Ends the group and puts the actor's edits, model transform and expression weights back as they were when it began. False when none was under way.</summary>
    public bool CancelGroup()
    {
        var group = Group;
        if (group == null)
            return false;
        FinishGroup(group);
        Restore(group.ObjectIndex, group.StartEdits);
        RestoreModel(group);
        expressions?.Restore(group.ObjectIndex, group.WeightsStart);
        Raise(GestureChange.Ended, group.ObjectIndex);
        return true;
    }

    /// <summary>
    /// The actors an undo or a redo on another actor leaves alone (<see cref="Joint"/>): those of other GPose Together members. Null for none.
    /// </summary>
    public Func<int, bool>? Barred { get; set; }

    /// <summary>
    /// Runs <paramref name="change"/>, which changes several actors by a group each (<see cref="BeginGroup"/> to <see cref="EndGroup"/>), as one
    /// change: one undo step on every one of them, undone and redone together from any while it is their last (<see cref="PoseHistory.Undo"/>). When it
    /// returns false or throws, every actor goes back as it was, its undo and redo steps included. False too while a gesture or a group that doesn't yield is under way (a preview makes way first).
    /// </summary>
    public bool Joint(Func<bool> change)
    {
        if (Active != null || !Yield())
            return false;
        history.BeginJoint();
        var done = false;
        try
        {
            done = change();
        }
        finally
        {
            if (!done)
                CancelGroup();
            foreach (var objectIndex in history.EndJoint(store, done))
            {
                restoredFrame = captures.Frame;
                Raise(GestureChange.Replaced, objectIndex);
            }
        }
        return done;
    }

    /// <summary>Sets the actor's face expression weights to 0 (row 89) inside the gesture or group open on it, so its undo step holds them. True when it had any.</summary>
    public bool ZeroExpressions(int objectIndex) => expressions?.Zero(objectIndex) == true;

    /// <summary>
    /// Sets the face expression weight of every face bone <paramref name="bones"/> picks (by name) to 0 inside the gesture or group open on the
    /// actor (an import writing them, a reset to the reference pose of them), so its undo step holds it (row 89). True when the weights changed.
    /// </summary>
    public bool ExpressionsReplaced(int objectIndex, Func<string, bool> bones) => expressions?.Replaced(objectIndex, bones) == true;

    /// <summary>Gives the actor <paramref name="weights"/> inside the group open on it (a scene's pose, whose edits already hold the expression).</summary>
    public void SetExpressions(int objectIndex, ExpressionWeights? weights) => expressions?.Restore(objectIndex, weights);

    /// <summary>
    /// Makes way for another tool: a group that yields is ended by its owner (<see cref="GestureGroup.YieldCommit"/>), else cancelled. False
    /// while a group that doesn't yield is under way; true otherwise, a single gesture included (whoever calls checks <see cref="Active"/> as before).
    /// </summary>
    public bool Yield()
    {
        if (Group is not { } group)
            return true;
        if (!group.Yields)
            return false;
        if (group.YieldCommit is { } commit)
        {
            commit();
            // This frame's copies may not show the last update yet: a gesture beginning now builds its start from the edits kept.
            restoredFrame = captures.Frame;
        }
        // An owner that didn't end it leaves it to be cancelled.
        if (Group == group)
            CancelGroup();
        return true;
    }

    /// <summary>The actors that share the step the last <see cref="Undo"/> undid but were changed since, so they stayed as they are.</summary>
    public IReadOnlyList<int> ChangedSince { get; private set; } = [];

    /// <summary>The status line after an undo that left the actors named <paramref name="changedSince"/> as they are.</summary>
    public static string UndoneText(IReadOnlyList<string> changedSince) => changedSince.Count switch
    {
        0 => "Undone.",
        1 => $"Undone. {changedSince[0]} was changed since and stays as is.",
        _ => $"Undone. {changedSince.Count} actors were changed since and stay as they are.",
    };

    /// <summary>
    /// Undoes the actor's last step; nothing while a gesture is active. With a preview open (a group that yields) the undo only
    /// cancels the preview, which puts back the edits from before it. A step made with other actors (<see cref="Joint"/>) is undone on them too,
    /// but for those changed since (<see cref="ChangedSince"/>).
    /// </summary>
    public bool Undo(int objectIndex)
    {
        ChangedSince = [];
        if (Active != null)
            return false;
        if (Group is { Yields: true })
            return CancelGroup();
        var others = new List<int>();
        var changed = new List<int>();
        if (Group != null || !history.Undo(objectIndex, store, others, Barred, changed))
            return false;
        ChangedSince = changed;
        Replaced(objectIndex, others);
        return true;
    }

    /// <summary>
    /// Redoes the actor's last undone step; nothing while a gesture or a group that doesn't yield is under way, or when there is none (a preview
    /// stays open). A preview open (a group that yields) is cancelled first, as an undo cancels it, so the step to redo is still there.
    /// </summary>
    public bool Redo(int objectIndex)
    {
        if (Active != null || history.RedoCount(objectIndex) == 0)
            return false;
        if (Group is { Yields: true })
            CancelGroup();
        var others = new List<int>();
        if (Group != null || !history.Redo(objectIndex, store, others, Barred))
            return false;
        Replaced(objectIndex, others);
        return true;
    }

    private void Replaced(int objectIndex, List<int> others)
    {
        restoredFrame = captures.Frame;
        Raise(GestureChange.Replaced, objectIndex);
        foreach (var other in others)
            Raise(GestureChange.Replaced, other);
    }

    /// <summary>
    /// Drops the actor's edits <paramref name="which"/> picks (a bone, the face, a partial or all of them, from
    /// <see cref="PoseTargets"/>) as one undo step. The number dropped; nothing while a gesture is active. <paramref name="facePartial"/> is the
    /// actor's face partial (null without one): the face expression weight of each of its bones <paramref name="which"/> picks goes to 0 in the
    /// same step (row 89), which a reset that drops nothing still makes when it changes the weights.
    /// </summary>
    public int Clear(int objectIndex, Func<BoneKey, bool> which, int? facePartial = null) =>
        Active != null || !Yield() ? 0
        : ClearWith(objectIndex, which, facePartial is { } face ? bone => which(new BoneKey(objectIndex, SkeletonSlot.Body, face, bone)) : null);

    private int ClearWith(int objectIndex, Func<BoneKey, bool> which, Func<string, bool>? faceBones)
    {
        var before = store.Snapshot;
        var weights = expressions?.Get(objectIndex);
        var removed = store.ClearActor(objectIndex, which);
        var replaced = faceBones != null && ExpressionsReplaced(objectIndex, faceBones);
        if (removed > 0 || replaced)
        {
            history.Push(objectIndex, before, store.Snapshot, null, replaced ? new WeightStep(weights, expressions?.Get(objectIndex)) : null);
            restoredFrame = captures.Frame;
            Raise(GestureChange.Replaced, objectIndex);
        }
        return removed;
    }

    /// <summary>
    /// Gives the actor the edits it has in <paramref name="edits"/> (an earlier <see cref="EditStore.Snapshot"/>: the stash) as one undo step.
    /// The face's edits are replaced whole, so the face expression weights go to 0 in the same step: the weights the stash was taken with aren't
    /// kept, and a slider moved after adds its expression afresh. False, changing nothing, while a gesture or a group that doesn't yield is under
    /// way (a preview makes way first, <see cref="Yield"/>), or when the actor has those edits already.
    /// </summary>
    public bool Replace(int objectIndex, BoneEdit[] edits)
    {
        if (Active != null || !Yield())
            return false;
        var before = store.Snapshot;
        if (EditStore.SameActor(before, edits, objectIndex))
            return false;
        var weights = expressions?.Get(objectIndex);
        store.RestoreActor(objectIndex, edits);
        history.Push(objectIndex, before, store.Snapshot, null, ZeroExpressions(objectIndex) ? new WeightStep(weights, null) : null);
        restoredFrame = captures.Frame;
        Raise(GestureChange.Replaced, objectIndex);
        return true;
    }

    /// <summary>
    /// Drops every edit of the actor, its model transform's override and its face expression weights as one undo step (Instant Pose's IPC reset).
    /// False, changing nothing, while a gesture or a group that doesn't yield is under way (a preview makes way first, <see cref="Yield"/>), or when the actor has none.
    /// </summary>
    public bool ResetActor(int objectIndex)
    {
        if (Active != null || !Yield())
            return false;
        var before = store.Snapshot;
        var model = models?.Get(objectIndex);
        var weights = expressions?.Get(objectIndex);
        var removed = store.ClearActor(objectIndex);
        ModelStep? step = model != null && models!.Reset(objectIndex) ? new ModelStep(model, null) : null;
        WeightStep? zeroed = ZeroExpressions(objectIndex) ? new WeightStep(weights, null) : null;
        if (removed == 0 && step == null && zeroed == null)
            return false;
        history.Push(objectIndex, before, store.Snapshot, step, zeroed);
        restoredFrame = captures.Frame;
        Raise(GestureChange.Replaced, objectIndex);
        return true;
    }

    /// <summary>
    /// Drops every actor's edits and expression weights, one undo step per actor, those with weights and no edits included. The number of edits
    /// dropped; nothing while a gesture is active.
    /// </summary>
    public int ClearAll()
    {
        if (Active != null || !Yield())
            return 0;
        var removed = 0;
        foreach (var objectIndex in store.Snapshot.Select(edit => edit.Key.ObjectIndex).Concat(expressions?.Actors ?? []).Distinct().ToArray())
            removed += ClearWith(objectIndex, PoseTargets.WholeActor, _ => true);
        return removed;
    }

    /// <summary>Forgets the actor's gestures, as when its edits are dropped.</summary>
    public void Drop(int objectIndex)
    {
        if (Active is { } active && active.Key.ObjectIndex == objectIndex)
        {
            Active = null;
            Finish(active);
            Raise(GestureChange.Ended, objectIndex);
        }
        if (Group is { } group && group.ObjectIndex == objectIndex)
        {
            FinishGroup(group);
            Raise(GestureChange.Ended, objectIndex);
        }
        if (Last?.Key.ObjectIndex == objectIndex)
            Last = null;
    }

    public void Reset()
    {
        if (Active is { } active)
        {
            Active = null;
            Finish(active);
            Raise(GestureChange.Ended, active.Key.ObjectIndex);
        }
        if (Group is { } group)
        {
            FinishGroup(group);
            Raise(GestureChange.Ended, group.ObjectIndex);
        }
        Last = null;
    }

    private void Raise(GestureChange change, int objectIndex, PoseGesture? gesture = null) => Changed?.Invoke(new GestureEvent(change, objectIndex, gesture));

    /// <summary>
    /// A gesture on the partial, its start taken from the latest capture: the final pose, or, when the edits changed since that
    /// frame's writes or the gaze turned the partial, the base pose with the offsets <paramref name="edits"/> holds now (without
    /// the gaze, as every edit is converted). Null without a fresh capture or a partial that fits.
    /// </summary>
    private PoseGesture? Start(PartialKey key, GestureMode mode, BoneEdit[] edits)
    {
        var capture = captures.Latest(key);
        if (capture == null || capture.Partial.Bones.Length == 0 || !OffsetConverter.Fits(capture.Partial))
            return null;
        var offsets = Offsets(edits, key, capture.Partial);
        var start = restoredFrame == captures.Frame || capture.GazeTurned
            ? OffsetConverter.Placed(capture.Partial, capture.Base, offsets)
            : [.. capture.Final];
        return new PoseGesture(key, mode, capture.Partial, start, edits, offsets, captures.Watch(key)) { WeightsStart = expressions?.Get(key.ObjectIndex) };
    }

    /// <summary>
    /// One undo step for the actor's edits since <paramref name="before"/>, with the group's model transform change when it made one and the
    /// change of the actor's expression weights since <paramref name="weightsBefore"/> when there is one.
    /// </summary>
    private bool Push(int objectIndex, BoneEdit[] before, ExpressionWeights? weightsBefore, GestureGroup? group = null)
    {
        var after = store.Snapshot;
        ModelStep? model = null;
        // Only the override's value counts: a redraw's new original isn't a change the group made.
        if (group != null && models?.Get(objectIndex) is var now && !ActorTransforms.SameValue(now, group.ModelStart))
            model = new ModelStep(group.ModelStart, now);
        WeightStep? weights = null;
        if (expressions?.Get(objectIndex) is var weightsNow && !ExpressionWeights.Same(weightsNow, weightsBefore))
            weights = new WeightStep(weightsBefore, weightsNow);
        if (model == null && weights == null && EditStore.SameActor(before, after, objectIndex))
            return false;
        history.Push(objectIndex, before, after, model, weights);
        return true;
    }

    private void Restore(int objectIndex, BoneEdit[] edits)
    {
        store.RestoreActor(objectIndex, edits);
        restoredFrame = captures.Frame;
    }

    /// <summary>
    /// The actor's model transform's value as the group began, its original kept as it is now (<see cref="ActorTransforms.Restore"/>); false
    /// when it was so already (or nothing keeps transforms).
    /// </summary>
    private bool RestoreModel(GestureGroup group)
    {
        if (models == null || ActorTransforms.SameValue(models.Get(group.ObjectIndex), group.ModelStart))
            return false;
        models.Restore(group.ObjectIndex, group.ModelStart);
        return true;
    }

    private void FinishGroup(GestureGroup group)
    {
        Group = null;
        foreach (var member in group.Members)
            Finish(member);
    }

    private void Finish(PoseGesture gesture)
    {
        if (gesture.Watching)
            captures.Unwatch(gesture.Key);
    }

    /// <summary>The partial's offsets in <paramref name="edits"/> by bone index, as the writer finds them.</summary>
    public static BoneOffset[] Offsets(BoneEdit[] edits, PartialKey key, PartialSkeleton partial)
    {
        var offsets = new BoneOffset[partial.Bones.Length];
        Array.Fill(offsets, BoneOffset.Identity);
        foreach (var edit in EditStore.ActorEdits(edits, key.ObjectIndex))
            if (edit.Key.PartialKey == key && partial.IndexOf(edit.Key.Bone) is var index and >= 0)
                offsets[index] = edit.Offset;
        return offsets;
    }
}
