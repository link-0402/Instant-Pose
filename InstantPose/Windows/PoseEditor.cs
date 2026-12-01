using System.Numerics;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using Character = FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

namespace InstantPose.Windows;

/// <summary>Who drives a gizmo drag: the mouse on the overlay, or a Bridge tool.</summary>
internal enum DragSource
{
    Mouse,
    Tool,
}

/// <summary>
/// What the posing window, the overlay and the Bridge tool share: the actor and the bones chosen, the pose the game shows
/// them in, and one handler per edit (gizmo, ball, fields, resets, undo), each a gesture through <see cref="PoseGestures"/>.
/// The window and the overlay only read the mouse and call these; the Bridge tool calls the same ones. Every edit goes to
/// the primary bone's partial, to the selected bones in it (Brio's rule for several bones, <see cref="PoseChange.Apply"/>).
/// With the IK box on, gizmo drags and ball turns solve IK as Instant Edit's do (<see cref="IkDrag"/>, <see cref="PoseIk"/>).
/// The bone list and the overlay show the body slot for now. Framework thread only (ImGui draws there).
/// </summary>
internal sealed class PoseEditor(PoseSession session, Configuration config, Action save) : IDisposable
{
    private readonly LiveSlot live = new();
    private (long Frame, long Writer, int Actor) liveRead = (-1, -1, -1);
    private long refreshed = -1;

    // The partial this editor watches, a frame ahead of a gesture (PoseGestures.Begin needs a fresh capture), and the body
    // partial, which the whole-pose mirror and the hand shapes edit whatever is selected.
    private PartialKey? watching;
    private PartialKey? watchingBody;
    // The window closed: the watch comes off once the gesture under way is over.
    private bool released;

    // The gesture this editor began, and what it edits.
    private PoseGesture? gesture;
    private string gestureName = string.Empty;
    private int primaryIndex;
    private int rootIndex;
    private int[] gestureBones = [];
    // The gesture's IK, null when it solves none.
    private IkDrag? ikDrag;
    // Each changed bone's mirror mode in the gesture's partial (by index), null when no bone of the gesture has one.
    private Func<int, MirrorMode>? twinMode;
    private Func<int, bool>? twinLocked;

    // The IK row, worked out again when the primary bone, its part or the IK box changes.
    private IkChoice choice;
    private (SkeletonDescription? Skeleton, string? Primary, bool Ik)? choiceFor;

    // A gizmo drag: the matrix when it began and the matrix it is at, fed back to ImGuizmo (Brio's _trackingTransform).
    private Matrix4x4 dragStart;
    private Matrix4x4 dragAt;

    // A ball drag: its turn so far about the ball's frame, and the bone's turn when it began.
    private Quaternion ballTotal = Quaternion.Identity;
    private Quaternion ballBone = Quaternion.Identity;
    private bool ballCharacter;

    // The value fields: where the bone stood when one was taken.
    private MotionTransform fieldStart;
    private Vector3 fieldStartEuler;

    private BoneEdit[]? editedFrom;
    private int editedActor = -1;
    private readonly HashSet<(int Partial, string Bone)> edited = [];

    public PoseSelection Selection { get; } = new();

    /// <summary>Which bones the tree, the dots and the selection groups show (Brio's categories, Ktisis's NSFW switch).</summary>
    public BoneFilter Filter { get; } = new(BoneCategories.Load(), config.ShowNsfwBones);

    /// <summary>The bones locked for this GPose session; cleared when GPose ends.</summary>
    public BoneLocks Locks { get; } = new();

    /// <summary>The bones' mirror modes for this GPose session (Brio's per-bone None, Copy, Mirror); cleared when GPose ends.</summary>
    public MirrorModes Mirrors { get; } = new();

    /// <summary>
    /// The pivot toggle: a turn of several bones turns them together about the primary bone, their places orbiting it
    /// (<see cref="PoseChange.AboutPivot"/>), and doesn't solve IK. Off, each turns about itself, Brio's rule.
    /// </summary>
    public bool Pivot
    {
        get => config.PivotTurns;
        set => Set(config.PivotTurns != value, () => config.PivotTurns = value);
    }

    /// <summary>The named category presets, kept in the configuration.</summary>
    public IDictionary<string, List<string>> Presets => config.CategoryPresets;

    /// <summary>The chosen actor's object index, -1 for none.</summary>
    public int ActorIndex { get; private set; } = -1;

    public ActorPose? Actor { get; private set; }

    /// <summary>The primary bone in the actor's body skeleton, or null.</summary>
    public Bone? PrimaryBone { get; private set; }

    /// <summary>Whether the selection has bones in more than one partial; an edit changes only those in the primary bone's.</summary>
    public bool SpansPartials { get; private set; }

    /// <summary>Who drives the gizmo drag under way, or null.</summary>
    public DragSource? Drag { get; private set; }

    /// <summary>Whether a ball drag is under way.</summary>
    public bool BallDragging { get; private set; }

    /// <summary>Whether a value field is being edited.</summary>
    public bool FieldEditing { get; private set; }

    /// <summary>What the last gesture did, for the window and the Bridge tool.</summary>
    public string? LastGesture { get; private set; }

    /// <summary>Whether this editor's gesture is under way.</summary>
    public bool Editing => gesture != null && session.Gestures.Active == gesture;

    public BoneOverlayMode OverlayMode
    {
        get => config.OverlayMode;
        set => Set(config.OverlayMode != value, () => config.OverlayMode = value);
    }

    public GizmoOperation Operation
    {
        get => config.GizmoOperation;
        set => Set(config.GizmoOperation != value, () => config.GizmoOperation = value);
    }

    public GizmoAxes Axes
    {
        get => config.GizmoAxes;
        set => Set(config.GizmoAxes != value, () => config.GizmoAxes = value);
    }

    public bool AllowAxisFlip
    {
        get => config.AllowAxisFlip;
        set => Set(config.AllowAxisFlip != value, () => config.AllowAxisFlip = value);
    }

    /// <summary>The IK box: whether drags and turns solve IK where the bone allows it (<see cref="Choice"/>).</summary>
    public bool Ik
    {
        get => config.Ik;
        set => Set(config.Ik != value, () => config.Ik = value);
    }

    /// <summary>The Hold boxes' ticks, kept while the plugin runs, as Instant Edit keeps them.</summary>
    public DragHolds Holds { get; } = new();

    /// <summary>The Bend slider: how far a hand's or a foot's drag turns the elbow or knee about the line to the aim, in degrees. Back to none after such a drag.</summary>
    public float DragBend { get; set; }

    /// <summary>What the last IK solve did, for the window and the Bridge tool.</summary>
    public IkReport? LastIk { get; private set; }

    /// <summary>Whether GPose's motion freeze holds the chosen actor, as of the last <see cref="Refresh"/>.</summary>
    public bool MotionFrozen { get; private set; }

    /// <summary>Whether GPose's Face Camera turns the chosen actor's head, as of the last <see cref="Refresh"/>.</summary>
    public bool FaceCameraTurnsHead { get; private set; }

    /// <summary>The primary bone's part's skeleton for the solvers, null without a primary bone or a reference pose.</summary>
    public SkeletonDescription? PrimarySkeleton =>
        PrimaryBone is { } bone ? Actor?.Body.Model.Partial(bone.PartialIndex)?.Description : null;

    /// <summary>
    /// The IK row for the primary bone (<see cref="PoseIk.Choose"/>). A move whose solve may turn a locked bone (its chain, a ticked Hold
    /// bone or its chain) runs without IK, and the tip says which bone.
    /// </summary>
    public IkChoice Choice
    {
        get
        {
            var wanted = (Skeleton: PrimarySkeleton, Primary: PrimaryBone?.Name, config.Ik);
            if (choiceFor is not { } made || !ReferenceEquals(made.Skeleton, wanted.Skeleton) || made.Primary != wanted.Primary || made.Ik != wanted.Ik)
            {
                choice = PoseIk.Choose(wanted.Skeleton, wanted.Primary, wanted.Ik);
                choiceFor = wanted;
            }
            if (PrimaryLocked)
                return choice with
                {
                    Drags = false,
                    Bends = false,
                    Holds = DragHold.None,
                    Tip = $"{BoneNames.Readable(wanted.Primary!)} is locked: the gizmo, the ball and the fields leave it alone. Unlock it to pose it.",
                };
            if (choice.Drags && Locks.Count > 0 && wanted.Skeleton is { } skeleton && PrimaryBone is { } bone &&
                IkDrag.LockedIn(skeleton, bone.Name, Holds, Selection.Bones, LockedIn(bone.PartialIndex, skeleton)) is { } held)
                return choice with
                {
                    Drags = false,
                    Bends = false,
                    Tip = $"{BoneNames.Readable(held)} is locked, and this drag would bend it: the gizmo moves the bone alone. Unlock it" +
                          (choice.Holds != DragHold.None ? " or untick it." : "."),
                };
            return choice;
        }
    }

    /// <summary>Whether the bone is locked (<see cref="Locks"/>).</summary>
    public bool IsLocked(Bone bone) => Locks.IsLocked(Key(bone));

    /// <summary>Whether the primary bone is locked: the gizmo, the ball and the fields leave it alone.</summary>
    public bool PrimaryLocked => PrimaryBone is { } bone && IsLocked(bone);

    /// <summary>Locks or unlocks a bone of the actor's body.</summary>
    public void SetLock(Bone bone, bool on) => Locks.Set(Key(bone), on);

    /// <summary>The bone's mirror mode (<see cref="Mirrors"/>).</summary>
    public MirrorMode MirrorModeOf(Bone bone) => Mirrors.Get(Key(bone));

    public void SetMirrorMode(Bone bone, MirrorMode mode) => Mirrors.Set(Key(bone), mode);

    /// <summary>Whether the bone has a twin ("_l" and "_r") in its own partial, which a mirror mode can give its edits to.</summary>
    public bool HasTwin(Bone bone) =>
        MotionMirror.Twin(bone.Name) is { } twin && Actor?.Body.Model.Partial(bone.PartialIndex)?.IndexOf(twin) >= 0;

    /// <summary>Brio's mirror button and key: the primary bone's mode goes None, Copy, Mirror, None. False without a primary bone with a twin.</summary>
    public bool CycleMirrorMode()
    {
        if (PrimaryBone is not { } bone || !HasTwin(bone))
            return false;
        SetMirrorMode(bone, MirrorModes.Next(MirrorModeOf(bone)));
        return true;
    }

    /// <summary>Whether the tree, the dots and the selection groups show the bone (<see cref="Filter"/>).</summary>
    public bool Shows(Bone bone) => Filter.Shows(bone.Name);

    /// <summary>The NSFW switch, saved in the configuration.</summary>
    public bool ShowNsfw
    {
        get => config.ShowNsfwBones;
        set
        {
            Filter.ShowNsfw = value;
            Set(config.ShowNsfwBones != value, () => config.ShowNsfwBones = value);
        }
    }

    public string SavePreset(string name)
    {
        var saved = CategoryPresets.Save(config.CategoryPresets, name, Filter);
        save();
        return saved;
    }

    public bool ApplyPreset(string name) => CategoryPresets.Apply(config.CategoryPresets, name, Filter);

    public bool DeletePreset(string name)
    {
        var deleted = CategoryPresets.Delete(config.CategoryPresets, name);
        if (deleted)
            save();
        return deleted;
    }

    private BoneKey Key(Bone bone) => new(ActorIndex, SkeletonSlot.Body, bone.PartialIndex, bone.Name);

    /// <summary>Whether bone <c>b</c> of the actor's body partial <paramref name="partialIndex"/> (named as <paramref name="skeleton"/> has it) is locked.</summary>
    private Func<int, bool> LockedIn(int partialIndex, SkeletonDescription skeleton)
    {
        var actor = ActorIndex;
        return b => Locks.IsLocked(new BoneKey(actor, SkeletonSlot.Body, partialIndex, skeleton.Bones[b].Name));
    }

    /// <summary>Whether bone <c>b</c> of the actor's body partial <paramref name="partial"/> is locked.</summary>
    private Func<int, bool> LockedIn(PartialSkeleton partial)
    {
        var actor = ActorIndex;
        return b => Locks.IsLocked(new BoneKey(actor, SkeletonSlot.Body, partial.Index, partial.Bones[b].Name));
    }

    public PoseSession Session => session;

    /// <summary>
    /// Follows the session once a framework tick: keeps the actor (the first tracked one when it is gone, with the selection
    /// cleared), drops selected bones the body lacks, forgets a gesture the session dropped, and watches the primary bone's
    /// partial so a gesture can begin on it.
    /// </summary>
    public void Refresh()
    {
        released = false;
        if (refreshed == session.Frame)
            return;
        refreshed = session.Frame;
        if (gesture != null && session.Gestures.Active != gesture)
            Forget();
        // Locks and mirror modes are for one GPose session: object indices are handed out again in the next.
        if (!session.GPose.IsGPosing)
        {
            Locks.Clear();
            Mirrors.Clear();
        }

        ActorPose? actor = null;
        var actors = session.Tracker.Actors;
        foreach (var candidate in actors)
            if (candidate.ObjectIndex == ActorIndex)
                actor = candidate;
        actor ??= actors.Count > 0 ? actors[0] : null;
        if ((actor?.ObjectIndex ?? -1) != ActorIndex)
        {
            ActorIndex = actor?.ObjectIndex ?? -1;
            Selection.Clear();
        }
        Actor = actor;
        var body = actor?.Body.Model;
        // A body still being read has no bones yet: its selection waits rather than empties.
        if (body?.Partial(0) is { Bones.Length: > 0 })
            Selection.Keep(name => body.FirstVisible(name) != null);
        PrimaryBone = Selection.Primary is { } primary ? body?.FirstVisible(primary) : null;
        ReadGame(actor);
        SpansPartials = false;
        if (PrimaryBone != null && body != null)
            foreach (var name in Selection.Bones)
                if (body.FirstVisible(name) is { } bone && bone.PartialIndex != PrimaryBone.PartialIndex)
                    SpansPartials = true;

        // The watches move with the primary bone and the actor, but not under a gesture: one may be what the gesture stands on.
        PartialKey? want = PrimaryBone != null ? new PartialKey(ActorIndex, SkeletonSlot.Body, PrimaryBone.PartialIndex) : null;
        PartialKey? wantBody = actor != null ? new PartialKey(ActorIndex, SkeletonSlot.Body, 0) : null;
        if (session.Gestures.Active == null && (want != watching || wantBody != watchingBody))
        {
            Release();
            watching = want;
            watchingBody = wantBody;
        }
        // Watched again when the session dropped every watch (GPose ended, the actor went).
        if (watching is { } key && !session.Captures.IsWatched(key))
            session.Captures.Watch(key);
        if (watchingBody is { } body0 && !session.Captures.IsWatched(body0))
            session.Captures.Watch(body0);
    }

    /// <summary>Takes off this editor's watches (the window closed).</summary>
    public void Release()
    {
        released = true;
        // A gesture stands on a watch: they come off when the gesture finishes.
        if (session.Gestures.Active is { } active && (active.Key == watching || active.Key == watchingBody))
            return;
        if (watching is { } key)
            session.Captures.Unwatch(key);
        if (watchingBody is { } body)
            session.Captures.Unwatch(body);
        watching = null;
        watchingBody = null;
    }

    public void Dispose() => Release();

    /// <summary>The GPose settings the window warns about, read for the chosen actor once a tick.</summary>
    private unsafe void ReadGame(ActorPose? actor)
    {
        var character = actor != null ? session.Tracker.Validate(actor) : (Character*)null;
        MotionFrozen = GPoseService.MotionFrozen(character);
        FaceCameraTurnsHead = GPoseService.FaceCameraTurnsHead(character);
    }

    // ---- The pose as the game shows it ----

    /// <summary>The actor's body read live, once per frame: after the writer and anything after it (Customize+).</summary>
    public LiveSlot? Live()
    {
        if (Actor == null)
            return null;
        var key = (session.Frame, session.Writer.Frames, ActorIndex);
        if (key != liveRead)
        {
            liveRead = key;
            session.Writer.ReadLive(ActorIndex, SkeletonSlot.Body, live);
        }
        return live.Valid && live.Model == Actor.Body.Model ? live : null;
    }

    /// <summary>The primary bone's model-space transform as the game shows it, or null.</summary>
    public MotionTransform? PrimaryTransform() =>
        PrimaryBone is { } bone && Live() is { } pose && pose.TryGet(bone, out var transform) ? transform : null;

    /// <summary>
    /// The gizmo's matrix in model space: during a drag where the drag has it (the game shows the change a frame later),
    /// otherwise on the primary bone as the game shows it, unscaled. Null without a primary bone.
    /// </summary>
    public Matrix4x4? GizmoMatrix()
    {
        if (Drag != null)
            return dragAt;
        return PrimaryTransform() is { } transform ? PoseGizmo.Bone(transform.Position, transform.Rotation) : null;
    }

    /// <summary>Whether the bone has an edit.</summary>
    public bool IsEdited(Bone bone)
    {
        var snapshot = session.Edits.Snapshot;
        if (!ReferenceEquals(snapshot, editedFrom) || editedActor != ActorIndex)
        {
            editedFrom = snapshot;
            editedActor = ActorIndex;
            edited.Clear();
            foreach (var edit in EditStore.ActorEdits(snapshot, ActorIndex))
                if (edit.Key.Slot == SkeletonSlot.Body)
                    edited.Add((edit.Key.Partial, edit.Key.Bone));
        }
        return edited.Contains((bone.PartialIndex, bone.Name));
    }

    /// <summary>Whether the primary bone's partial has bones to edit and has been copied this frame, so a gesture can begin.</summary>
    public bool PrimaryCaptured =>
        PrimaryBone is { } bone && session.Captures.Latest(new PartialKey(ActorIndex, SkeletonSlot.Body, bone.PartialIndex)) != null;

    // ---- Selection ----

    public void SelectActor(int objectIndex)
    {
        if (objectIndex == ActorIndex || Editing)
            return;
        ActorIndex = objectIndex;
        Selection.Clear();
        refreshed = -1;
        Refresh();
    }

    /// <summary>
    /// A click on a bone in the list, the map or on the character (<see cref="BoneTree.Click"/>); a Shift+click's bones below it are
    /// only the ones the filter shows.
    /// </summary>
    public void Click(Bone bone, bool ctrl, bool shift)
    {
        if (shift)
            Selection.Set(Shown(BoneTree.Subtree(bone), bone.Name), ctrl, bone.Name);
        else
            BoneTree.Click(Selection, bone, ctrl, shift);
        Changed();
    }

    public void SelectSiblings(Bone bone, bool add)
    {
        if (Actor == null)
            return;
        Selection.Set(Shown(BoneTree.Siblings(Actor.Body.Model, bone), bone.Name), add, bone.Name);
        Changed();
    }

    public void SelectDescendants(Bone bone, bool add)
    {
        Selection.Set(Shown(BoneTree.Descendants(bone)), add);
        Changed();
    }

    /// <summary>The Select menu's groups the actor's body has a shown bone of, body groups then face groups (<see cref="PoseMap.Available"/>).</summary>
    public List<(PoseGroup Group, string[] Members)> Groups()
    {
        if (Actor?.Body.Model is not { } body)
            return [];
        string[] names = [.. body.VisibleBoneNames().Where(Filter.Shows).Distinct(StringComparer.Ordinal)];
        return PoseMap.Available(PoseMap.Groups.Concat(PoseMap.FaceGroups), names);
    }

    public void SelectGroup(string[] members, bool add)
    {
        Selection.Set(members, add);
        Changed();
    }

    /// <summary>The names the filter shows, and <paramref name="keep"/> whatever it says.</summary>
    private IEnumerable<string> Shown(IEnumerable<string> names, string? keep = null) =>
        names.Where(name => name == keep || Filter.Shows(name));

    /// <summary>Selects bones by name (the Bridge tool), in place of the selection or added to it.</summary>
    public void SelectBones(IEnumerable<string> names, bool add, string? primary)
    {
        Selection.Set(names, add, primary);
        Changed();
    }

    public void ClearSelection()
    {
        Selection.Clear();
        Changed();
    }

    /// <summary>The selection changed: the primary bone and the watch follow now, not at the next tick.</summary>
    private void Changed()
    {
        refreshed = -1;
        Refresh();
    }

    // ---- Gestures ----

    /// <summary>
    /// Begins a gesture on the primary bone's partial for the selected bones in it, whose moves drag with IK when
    /// <paramref name="ikMove"/> and whose turns solve IK when <paramref name="ikTurn"/>. False when one can't begin now.
    /// </summary>
    private bool Start(string name, bool ikMove = false, bool ikTurn = false)
    {
        // A field still being typed in ends first, what it typed as its own undo step, so the gizmo or the ball can begin.
        if (FieldEditing)
            FieldEnd();
        if (session.Gestures.Active != null || Actor == null || PrimaryBone is not { } primary)
            return false;
        if (IsLocked(primary))
        {
            LastGesture = $"{name}: {BoneNames.Readable(primary.Name)} is locked.";
            return false;
        }
        var key = new PartialKey(ActorIndex, SkeletonSlot.Body, primary.PartialIndex);
        // IK solves from the gesture's start pose (p1-map section 1). A face's or hair's start pose has its root set on the body's
        // head, which its offsets aren't converted against, so those parts solve from this frame's pose: the same under the freeze.
        var ik = ikMove || ikTurn;
        if (!session.Gestures.Begin(key, ik && primary.PartialIndex == 0 ? GestureMode.Start : GestureMode.Current))
            return false;
        gesture = session.Gestures.Active!;
        gestureName = name;
        var partial = gesture.Partial;
        primaryIndex = partial.IndexOf(primary.Name);
        if (primaryIndex < 0)
        {
            session.Gestures.Cancel();
            Forget();
            return false;
        }
        var bones = new SortedSet<int>();
        // A locked bone keeps its own pose: an edit of several bones leaves it out.
        foreach (var bone in Selection.Bones)
            if (Actor.Body.Model.FirstVisible(bone) is { } found && found.PartialIndex == primary.PartialIndex && !IsLocked(found) &&
                partial.IndexOf(bone) is var index and >= 0)
                bones.Add(index);
        gestureBones = [.. bones];
        // The partial's root above the primary bone: a face's frames stand on it.
        rootIndex = primaryIndex;
        while (partial.Bones[rootIndex].ParentIndex >= 0)
            rootIndex = partial.Bones[rootIndex].ParentIndex;
        // Several bones turned about a pivot turn as one group, without IK.
        if (Pivot && gestureBones.Length > 1)
            ikTurn = false;
        ik = ikMove || ikTurn;
        TwinModes(partial, bones);
        ikDrag = ik && partial.Description is { } skeleton
            ? new IkDrag(skeleton, primaryIndex, gestureBones, Selection.Bones, Holds, ikMove, ikTurn, LockedIn(primary.PartialIndex, skeleton))
            : null;
        return true;
    }

    /// <summary>
    /// The gesture's mirror modes: a selected bone's own, and for a bone the change turns without its being selected (an IK solve's
    /// chain), the primary bone's. None when no bone of the gesture has a mode.
    /// </summary>
    private void TwinModes(PartialSkeleton partial, IReadOnlySet<int> selected)
    {
        var actor = ActorIndex;
        MirrorMode ModeOf(int b) => Mirrors.Get(new BoneKey(actor, SkeletonSlot.Body, partial.Index, partial.Bones[b].Name));
        var primaryMode = ModeOf(primaryIndex);
        twinMode = primaryMode != MirrorMode.None || selected.Any(b => ModeOf(b) != MirrorMode.None)
            ? b => selected.Contains(b) ? ModeOf(b) : primaryMode
            : null;
        twinLocked = LockedIn(partial);
    }

    /// <summary>
    /// Begins a gesture on the actor's body partial <paramref name="partialIndex"/> for an edit that doesn't start from the selection
    /// (the whole-pose mirror, the hand shapes). False, saying why, when one can't begin now.
    /// </summary>
    private bool StartPart(int partialIndex, string name)
    {
        if (FieldEditing)
            FieldEnd();
        if (session.Gestures.Active != null || Actor == null)
            return false;
        if (!session.Gestures.Begin(new PartialKey(ActorIndex, SkeletonSlot.Body, partialIndex)))
        {
            LastGesture = $"{name}: the body's pose isn't copied yet.";
            return false;
        }
        gesture = session.Gestures.Active!;
        gestureName = name;
        gestureBones = [];
        ikDrag = null;
        twinMode = null;
        return true;
    }

    /// <summary>Sends one whole-gesture change and ends it as one undo step; a refused change is cancelled, saying <paramref name="why"/>.</summary>
    private bool SendOnce(Func<MotionTransform[], MotionTransform[]?> change, string why)
    {
        if (!session.Gestures.Update(change))
        {
            session.Gestures.Cancel();
            Forget();
            LastGesture = $"{gestureName}: {why}.";
            return false;
        }
        Finish();
        return true;
    }

    /// <summary>
    /// Instant Edit's mirror over the whole body (row 45): every bone of the body partial takes its twin's pose mirrored across the
    /// character's middle, a bone in the middle its own (<see cref="PoseMirror.Flipped"/>); locked bones keep theirs. The face and hair
    /// keep their own edits. One gesture, one undo step.
    /// </summary>
    public bool MirrorPose()
    {
        if (!StartPart(0, "Mirror pose"))
            return false;
        var partial = gesture!.Partial;
        var locked = LockedIn(partial);
        return SendOnce(pose => PoseMirror.Flipped(partial, pose, locked), "refused, the body has no reference pose");
    }

    /// <summary>
    /// Instant Edit's hand shapes: the <paramref name="side"/> hand's fingers (both when null) set to <paramref name="shape"/> with its
    /// Curl and Spread, bending the fingertip bones when the skeleton has all four (<see cref="HandRig.HasTips"/>). Locked finger bones
    /// keep their pose. One gesture, one undo step.
    /// </summary>
    public bool ApplyHandShape(MotionSide? side, HandShape shape)
    {
        if (!StartPart(0, "Hand shape"))
            return false;
        var partial = gesture!.Partial;
        var turns = new Dictionary<int, Quaternion>();
        if (partial.Description is { } skeleton)
        {
            var locked = LockedIn(partial);
            foreach (var hand in side is { } one ? [one] : new[] { MotionSide.Left, MotionSide.Right })
                if (HandRig.For(skeleton, hand) is { } rig)
                    foreach (var (bone, turn) in HandShapes.Targets(skeleton, rig, shape, rig.HasTips))
                        if (!locked(bone))
                            turns[bone] = turn;
        }
        return SendOnce(pose => turns.Count > 0 ? PoseTargets.WithLocalTurns(partial, pose, turns) : null,
            "refused: no such shape, no free finger bones for that hand, or no reference pose");
    }

    /// <summary>
    /// Sends the whole change since the gesture began, in the character's model space as the game shows it. A face's or
    /// hair's frames stand on their own head, not the body's (p1-map section 5), so the change is turned into them. With the
    /// gesture's IK a turn solves the joints and a move drags (<see cref="IkDrag"/>, the move added to the bone's place in the pose
    /// the gesture hands over); a scale, and a move IK can't drag, are plain edits.
    /// </summary>
    private bool Send(PoseChange change)
    {
        if (!Editing)
        {
            Forget();
            return false;
        }
        var active = gesture!;
        // Nothing sent yet and nothing to send: no update, so no undo step either.
        if (change.IsNone && active.Updates == 0)
            return true;
        var bones = gestureBones;
        var primary = primaryIndex;
        var root = rootIndex;
        var ik = ikDrag;
        var bend = DragBend;
        var pivot = Pivot;
        var mode = twinMode;
        var locked = twinLocked;
        var sent = session.Gestures.Update(pose =>
        {
            var framed = change;
            if (active.Key.Partial > 0 && session.Captures.Latest(active.Key) is { } latest)
                framed = change.Into(PoseGizmo.RootTurn(latest.Final[root].Rotation, pose[root].Rotation));
            MotionTransform[] target;
            if (ik is { Turns: true } && framed.Turns)
                target = ik.Turn(pose, framed.Turn);
            else if (ik is { Moves: not IkMove.None } && framed.Moves)
                target = ik.Move(pose, framed.Move, bend);
            else if (pivot)
                target = PoseChange.AboutPivot(active.Partial, pose, primary, bones, framed);
            else
                target = PoseChange.Apply(active.Partial, pose, primary, bones, framed);
            // The bones with a mirror mode give their change to their twins.
            return mode != null ? PoseMirror.Twinned(active.Partial, pose, target, mode, locked) : target;
        });
        if (sent && ik?.Last is { } solved)
            LastIk = solved;
        return sent;
    }

    private void Finish()
    {
        if (Editing)
            LastGesture = session.Gestures.End() ? $"{gestureName}: one undo step." : $"{gestureName}: nothing changed.";
        // A limb's drag shaped the pose with its Bend; kept, the next drag would turn that pose by as much again.
        if (ikDrag?.Reached == true)
            DragBend = 0;
        Forget();
        if (released)
            Release();
    }

    private void Forget()
    {
        gesture = null;
        ikDrag = null;
        twinMode = null;
        twinLocked = null;
        Drag = null;
        BallDragging = false;
        FieldEditing = false;
    }

    // ---- Gizmo ----

    /// <summary>
    /// A gizmo drag begins from the gizmo's matrix <paramref name="start"/> (model space). With IK a move drags the bone where it can
    /// and a turn solves the joints; a scale never uses IK.
    /// </summary>
    public bool GizmoBegin(Matrix4x4 start, DragSource source)
    {
        var ik = Choice;
        var operation = Operation;
        if (Drag != null || !Start("Gizmo", ik.Drags && operation is GizmoOperation.Translate or GizmoOperation.Universal,
                ik.Ik && operation is GizmoOperation.Rotate or GizmoOperation.Universal))
            return false;
        dragStart = start;
        dragAt = start;
        Drag = source;
        return true;
    }

    /// <summary>The gizmo is at <paramref name="now"/>: the change since the drag began, as the operation makes it.</summary>
    public bool GizmoStep(Matrix4x4 now)
    {
        if (Drag == null)
            return false;
        dragAt = now;
        var operation = Operation;
        var change = PoseChange.Between(dragStart, now).Keep(
            operation is GizmoOperation.Rotate or GizmoOperation.Universal,
            operation is GizmoOperation.Translate or GizmoOperation.Universal,
            operation == GizmoOperation.Scale);
        return Send(change);
    }

    public void GizmoEnd()
    {
        if (Drag != null)
            Finish();
    }

    // ---- Rotation ball ----

    /// <summary>The ball's frame in model space: the character's axes, or the primary bone's as the game shows it.</summary>
    public Quaternion BallFrame(MotionTransform primary) => Axes == GizmoAxes.Character ? Quaternion.Identity : primary.Rotation;

    public bool BallBegin()
    {
        if (BallDragging || PrimaryTransform() is not { } primary || !Start("Ball", ikTurn: Choice.Ik))
            return false;
        ballTotal = Quaternion.Identity;
        ballBone = primary.Rotation;
        ballCharacter = Axes == GizmoAxes.Character;
        BallDragging = true;
        return true;
    }

    /// <summary>A ring turned by <paramref name="step"/> about the ball's frame (<see cref="BallTurns.AxisTurn"/>).</summary>
    public bool BallStep(Quaternion step)
    {
        if (!BallDragging)
            return false;
        ballTotal = BallTurns.Accumulate(ballTotal, step, ballCharacter);
        return Send(PoseChange.None with { Turn = BallTurns.ToModel(ballTotal, ballBone, ballCharacter) });
    }

    public void BallEnd()
    {
        if (BallDragging)
            Finish();
    }

    /// <summary>A wheel turn over a ring: one gesture, one undo step.</summary>
    public bool BallWheel(Quaternion step)
    {
        if (!BallBegin())
            return false;
        var sent = BallStep(step);
        BallEnd();
        return sent;
    }

    // ---- Value fields ----

    /// <summary>A value field was taken: the bone's place now is what the fields' changes are measured from.</summary>
    public bool FieldBegin()
    {
        if (FieldEditing || PrimaryTransform() is not { } primary || !Start("Values"))
            return false;
        fieldStart = primary;
        fieldStartEuler = BoneOffset.ToEuler(primary.Rotation);
        FieldEditing = true;
        return true;
    }

    /// <summary>The place, the angles and the scale the fields read (model space, as they showed when taken).</summary>
    public (Vector3 Position, Vector3 Euler, Vector3 Scale) FieldStart => (fieldStart.Position, fieldStartEuler, fieldStart.Scale);

    public bool FieldSet(Vector3 position, Vector3 euler, Vector3 scale) =>
        FieldEditing && Send(PoseChange.FromFields(fieldStart, fieldStartEuler, position, euler, scale));

    public void FieldEnd()
    {
        if (FieldEditing)
            Finish();
    }

    // ---- Resets and undo ----

    /// <summary>Whether a reset or an undo can run: no gesture under way and an actor chosen.</summary>
    public bool CanChange => Actor != null && session.Gestures.Active == null;

    /// <summary>Drops the selected bones' edits, one undo step.</summary>
    public int ResetBones()
    {
        if (!CanChange)
            return 0;
        var body = Actor!.Body.Model;
        var keys = new HashSet<BoneKey>();
        foreach (var name in Selection.Bones)
            if (body.FirstVisible(name) is { } bone)
                keys.Add(new BoneKey(ActorIndex, SkeletonSlot.Body, bone.PartialIndex, name));
        return Report("Reset bones", session.Gestures.Clear(ActorIndex, Locks.Except(keys.Contains)));
    }

    // The resets keep the locked bones' edits.
    public int ResetFace() => CanChange ? Report("Reset face", session.Gestures.Clear(ActorIndex, Locks.Except(PoseTargets.Face(Actor!.Body.Model)))) : 0;

    /// <summary>Drops the body partial's edits (face and hair keep theirs).</summary>
    public int ResetBody() =>
        CanChange ? Report("Reset body", session.Gestures.Clear(ActorIndex, Locks.Except(PoseTargets.OnePartial(new PartialKey(ActorIndex, SkeletonSlot.Body, 0))))) : 0;

    public int ResetAll() => CanChange ? Report("Reset all", session.Gestures.Clear(ActorIndex, Locks.Except(PoseTargets.WholeActor))) : 0;

    /// <summary>Whether the primary bone's partial has a reference pose to reset to.</summary>
    public bool CanResetToReference =>
        CanChange && PrimaryBone is { } bone && Actor!.Body.Model.Partial(bone.PartialIndex)?.Description != null;

    /// <summary>Puts the selected bones in the primary bone's partial at their reference local transforms, parents first: one gesture.</summary>
    public bool ResetToReference()
    {
        if (!CanResetToReference || !Start("Reset to reference"))
            return false;
        var active = gesture!;
        var bones = gestureBones;
        var sent = session.Gestures.Update(pose =>
        {
            MotionTransform[]? target = pose;
            foreach (var bone in bones)
                if (target != null)
                    target = PoseTargets.AtRest(active.Partial, target, bone);
            return target;
        });
        if (!sent)
        {
            session.Gestures.Cancel();
            Forget();
            LastGesture = "Reset to reference: refused.";
            return false;
        }
        Finish();
        return true;
    }

    public bool Undo() => CanChange && Report(session.Gestures.Undo(ActorIndex), "Undone.");

    public bool Redo() => CanChange && Report(session.Gestures.Redo(ActorIndex), "Redone.");

    public int UndoCount => ActorIndex >= 0 ? session.History.UndoCount(ActorIndex) : 0;

    public int RedoCount => ActorIndex >= 0 ? session.History.RedoCount(ActorIndex) : 0;

    private int Report(string name, int removed)
    {
        LastGesture = removed > 0 ? $"{name}: {removed} edits dropped, one undo step." : $"{name}: nothing to drop.";
        return removed;
    }

    private bool Report(bool done, string text)
    {
        if (done)
            LastGesture = text;
        return done;
    }

    private void Set(bool changed, Action apply)
    {
        if (!changed)
            return;
        apply();
        save();
    }
}
