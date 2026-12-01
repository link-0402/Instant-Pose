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

    /// <summary>The partial's final pose when the gesture began, in model space, copied.</summary>
    public MotionTransform[] Start { get; } = start;

    /// <summary>The edit store's snapshot when the gesture began: what <see cref="PoseGestures.Cancel"/> puts back.</summary>
    public BoneEdit[] StartEdits { get; } = startEdits;

    /// <summary>The partial's offsets when the gesture began, by bone index as the writer finds them (identity where none).</summary>
    public BoneOffset[] StartOffsets { get; } = startOffsets;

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
/// Edits as gestures. A drag, a ball turn or a typed value begins on one partial, sends its change as often as it likes
/// (the whole change since the gesture began, built with <see cref="PoseTargets"/> on the pose it is handed, see
/// <see cref="GestureMode"/>), and ends with one undo step. Each update turns the target into the partial's whole offset
/// set against the newest base pose (p1-map section 1), so the result depends only on the aim and doesn't drift. Bones
/// the change leaves exactly as they were keep their offsets from the gesture's start, bit for bit; only the changed
/// bones are converted. Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class PoseGestures(EditStore store, PoseHistory history, PoseCaptures captures)
{
    public PoseGesture? Active { get; private set; }

    /// <summary>The gesture that began last, active or ended, so its target can still be read.</summary>
    public PoseGesture? Last { get; private set; }

    /// <summary>
    /// Begins a gesture on a partial captured in the writer's latest frame (watch it a frame ahead). The partial stays
    /// watched while the gesture lasts, so it is still captured when an update leaves it no offsets. False when a gesture
    /// is active, the partial has no fresh capture, or its bones don't come after their parents.
    /// </summary>
    public bool Begin(PartialKey key, GestureMode mode = GestureMode.Current)
    {
        if (Active != null)
            return false;
        var capture = captures.Latest(key);
        if (capture == null || capture.Partial.Bones.Length == 0 || !OffsetConverter.Fits(capture.Partial))
            return false;
        var edits = store.Snapshot;
        Active = Last = new PoseGesture(key, mode, capture.Partial, [.. capture.Final], edits, Offsets(edits, key, capture.Partial), captures.Watch(key));
        return true;
    }

    /// <summary>
    /// Builds this update's target with <paramref name="change"/> (handed the pose to build on, a fresh copy, see
    /// <see cref="GestureMode"/>; null refuses the update) and replaces the partial's offsets with those that land it on
    /// the newest base pose. False, changing nothing, when no gesture is active, the change refuses or gives a pose that
    /// doesn't fit the partial or isn't finite, or the partial has no fresh capture or was rebuilt since the gesture began.
    /// </summary>
    public bool Update(Func<MotionTransform[], MotionTransform[]?> change)
    {
        var gesture = Active;
        if (gesture == null)
            return false;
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
        var offsets = OffsetConverter.ToOffsets(gesture.Partial, capture.Base, target, kept);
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
        return true;
    }

    /// <summary>Ends the gesture. True when it changed the actor's edits and left an undo step.</summary>
    public bool End()
    {
        var gesture = Active;
        if (gesture == null)
            return false;
        Finish(gesture);
        var after = store.Snapshot;
        if (EditStore.SameActor(gesture.StartEdits, after, gesture.Key.ObjectIndex))
            return false;
        history.Push(gesture.Key.ObjectIndex, gesture.StartEdits, after);
        return true;
    }

    /// <summary>Ends the gesture and puts the actor's edits back as they were when it began. False when none was active.</summary>
    public bool Cancel()
    {
        var gesture = Active;
        if (gesture == null)
            return false;
        Finish(gesture);
        store.RestoreActor(gesture.Key.ObjectIndex, gesture.StartEdits);
        return true;
    }

    /// <summary>Undoes the actor's last step; nothing while a gesture is active.</summary>
    public bool Undo(int objectIndex) => Active == null && history.Undo(objectIndex, store);

    public bool Redo(int objectIndex) => Active == null && history.Redo(objectIndex, store);

    /// <summary>
    /// Drops the actor's edits <paramref name="which"/> picks (a bone, the face, a partial or all of them, from
    /// <see cref="PoseTargets"/>) as one undo step. The number dropped; nothing while a gesture is active.
    /// </summary>
    public int Clear(int objectIndex, Func<BoneKey, bool> which)
    {
        if (Active != null)
            return 0;
        var before = store.Snapshot;
        var removed = store.ClearActor(objectIndex, which);
        if (removed > 0)
            history.Push(objectIndex, before, store.Snapshot);
        return removed;
    }

    /// <summary>Drops every actor's edits, one undo step per actor. The number dropped; nothing while a gesture is active.</summary>
    public int ClearAll()
    {
        if (Active != null)
            return 0;
        var removed = 0;
        foreach (var objectIndex in store.Snapshot.Select(edit => edit.Key.ObjectIndex).Distinct().ToArray())
            removed += Clear(objectIndex, PoseTargets.WholeActor);
        return removed;
    }

    /// <summary>Forgets the actor's gestures, as when its edits are dropped.</summary>
    public void Drop(int objectIndex)
    {
        if (Active is { } active && active.Key.ObjectIndex == objectIndex)
            Finish(active);
        if (Last?.Key.ObjectIndex == objectIndex)
            Last = null;
    }

    public void Reset()
    {
        if (Active is { } active)
            Finish(active);
        Last = null;
    }

    private void Finish(PoseGesture gesture)
    {
        Active = null;
        if (gesture.Watching)
            captures.Unwatch(gesture.Key);
    }

    /// <summary>The partial's offsets in <paramref name="edits"/> by bone index, as the writer finds them.</summary>
    private static BoneOffset[] Offsets(BoneEdit[] edits, PartialKey key, PartialSkeleton partial)
    {
        var offsets = new BoneOffset[partial.Bones.Length];
        Array.Fill(offsets, BoneOffset.Identity);
        foreach (var edit in EditStore.ActorEdits(edits, key.ObjectIndex))
            if (edit.Key.PartialKey == key && partial.IndexOf(edit.Key.Bone) is var index and >= 0)
                offsets[index] = edit.Offset;
        return offsets;
    }
}
