using System.Collections.Immutable;
using System.Numerics;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Posing.Contact;
using Character =FFXIVClientStructs.FFXIV.Client.Game.Character.Character;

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
/// The bone list, the overlay and every bone edit work on the chosen skeleton slot (<see cref="Slot"/>: the body, a weapon, the
/// prop or the ornament); the whole-pose mirror, the hand shapes, the face and body resets and the map stay on the body. The actor's
/// model transform (<see cref="ModelBegin"/>) moves the whole actor. Framework thread only (ImGui draws there).
/// </summary>
internal sealed partial class PoseEditor(PoseSession session, Configuration config, Action save) : IDisposable
{
    private readonly LiveSlot live = new();
    private (long Frame, long Writer, int Actor, SkeletonSlot Slot) liveRead = (-1, -1, -1, SkeletonSlot.Body);
    private long refreshed = -1;

    // The partial this editor watches, a frame ahead of a gesture (PoseGestures.Begin needs a fresh capture), the body
    // partial, which the whole-pose mirror and the hand shapes edit whatever is selected, and the face partial the expression sliders edit.
    private PartialKey? watching;
    private PartialKey? watchingBody;
    private PartialKey? watchingFace;
    // The window closed: the watch comes off once the gesture under way is over.
    private bool released;

    // The gesture this editor began, and what it edits.
    private PoseGesture? gesture;
    private string gestureName = string.Empty;
    private int primaryIndex;
    private int rootIndex;
    private int[] gestureBones = [];
    // The gesture's IK, null when it solves none, and its twin's when the primary's mirror mode gives the drag to the twin.
    private IkDrag? ikDrag;
    private IkDrag? twinDrag;
    private int twinIndex = -1;
    private MirrorMode twinDragMode;
    // Each changed bone's mirror mode in the gesture's partial (by index), null when no bone of the gesture has one.
    private Func<int, MirrorMode>? twinMode;
    private Func<int, bool>? twinLocked;

    // A hand drag's contact (null when the drag isn't a hand's IK move), the bodies' build it waits for, where the posed actor stood when
    // that began, the bodies once read (seen from there, before a gaze's turn), the last change a gizmo drag sent (the release solves it in
    // full), whether the next send is the release's, the contact state the last send ran with (on and read, and its Fit), and whether the
    // gesture is Place on body's, whose contact is on whatever the box says.
    private HandContactDrag? contactDrag;
    private Task<SurfaceBuild>? contactBuild;
    private Matrix4x4 contactWorld;
    private ContactSurface? contactBase;
    private PoseChange? lastChange;
    private bool lettingGo;
    private (bool On, ContactFit Fit)? contactSent;
    private bool contactPlaced;
    // A whole-arm drag's body surface (on the same bodies' build, shared with hand contact), made once the build lands.
    private Task<PosedSurface>? armSurface;
    // The gesture is a one-step tool move (Reach to, Place on body, an inside hint's Fix): its whole arm keeps to the capsules.
    private bool armOneShot;
    // The Keep out of bodies box: the hands and feet whose limbs a gizmo drag keeps out (none with the box off where it begins), what keeps them
    // out, made once the build lands, and whether the last send ran with it.
    private ImmutableArray<int> guardEnds = [];
    private Task<LimbGuard>? limbGuard;
    private bool guardSent;
    // Where the game draws the bones the gizmo drag's limbs and bodies are held against (Customize+, a gaze); null when that is where they are built.
    private Ape.Posing.DrawnPose? drawing;
    // Takes the dragged limbs' elbows and knees to where the solve has them over a few frames; null for a drag that keeps out of nothing.
    private LimbEase? limbEase;
    // Takes a hand let go on a body from where it was shown to where its full solve settled it; null before the release. The dragged side's pose as
    // last sent, which it goes on from, and as the send under way has it.
    private ReleaseEase? releaseEase;

    // A hand put where it was going (Landing), not drawn there yet.
    private bool landing;
    private MotionTransform[]? shownLast, shownNext;
    // The last limb solve before that, with the plain drag's that a mirror mode's twins take their change from (null when they don't): what a drag
    // that was let go still goes to. And what its release has to say once it ends.
    private (MotionTransform[] Solved, MotionTransform[]? Plain) goal;
    private string? releaseNote;

    // The actor and draw object whose body was last read ahead of a drag.
    private (int Actor, nint Drawn) warmed;

    // The IK row, worked out again when the primary bone, its part or the IK box changes.
    private IkChoice choice;
    private (SkeletonDescription? Skeleton, string? Primary, bool Ik)? choiceFor;

    // A gizmo drag: the matrix when it began and the matrix it is at, fed back to ImGuizmo (Brio's _trackingTransform).
    private Matrix4x4 dragStart;
    private Matrix4x4 dragAt;
    private GizmoOperation dragOperation;

    // A ball drag: its turn so far about the ball's frame, and the bone's turn when it began.
    private Quaternion ballTotal = Quaternion.Identity;
    private Quaternion ballBone = Quaternion.Identity;
    private bool ballCharacter;

    // The value fields: where the bone stood when one was taken.
    private MotionTransform fieldStart;
    private Vector3 fieldStartEuler;

    private BoneEdit[]? editedFrom;
    private (int Actor, SkeletonSlot Slot) editedFor = (-1, SkeletonSlot.Body);

    // A model transform change: the actor's model pose when it began.
    private ModelPose? modelBefore;

    // An expression slider's drag: the face partial, the race's sliders and the face byte it blends with, the weights it sends for the
    // sliders it moved (null for the others), and the face's locked bones.
    private PartialKey expressionKey;
    private ExpressionSet? expressionSet;
    private byte expressionFace;
    private float?[] expressionTo = [];
    private Func<int, bool>? expressionLocked;

    // The overlay mode the overlay key turns back on.
    private BoneOverlayMode overlayShown = BoneOverlayMode.All;
    private readonly HashSet<(int Partial, string Bone)> edited = [];
    // The moved bones of the same snapshot, the set they are read into before they replace it, and a count of their changes.
    private HashSet<(int Partial, string Bone)> moved = [];
    private HashSet<(int Partial, string Bone)> movedNext = [];
    private int movedVersion;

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

    /// <summary>Whether the actor at an object index is a GPose Together stand-in (left out of freeze-all); null while Together isn't running.</summary>
    public Func<int, bool>? StandIn { get; set; }

    /// <summary>
    /// Whether the actor at the index is a GPose Together member's (a stand-in or their spawn): its pose comes from them and local edits never
    /// reach them, so the editor never takes it.
    /// </summary>
    public bool Theirs(int objectIndex) => StandIn?.Invoke(objectIndex) == true;

    /// <summary>The skeleton slot the bone list, the overlay and the bone edits work on.</summary>
    public SkeletonSlot Slot { get; private set; } = SkeletonSlot.Body;

    /// <summary>The chosen slot's bone data, or null without an actor.</summary>
    public Skeleton? SlotModel => Actor?.Slots[(int)Slot].Model;

    /// <summary>The slots the picker offers for the actor: the body and every slot with a draw object now.</summary>
    public SkeletonSlot[] OfferedSlots => Actor is { } actor ? SlotChoice.Offered(slot => actor.Slots[(int)slot].DrawObject != 0) : [SkeletonSlot.Body];

    /// <summary>The primary bone in the chosen slot's skeleton, or null.</summary>
    public Bone? PrimaryBone { get; private set; }

    /// <summary>Whether the selection has bones in more than one partial; an edit changes only those in the primary bone's.</summary>
    public bool SpansPartials { get; private set; }

    /// <summary>Who drives the gizmo drag under way, or null.</summary>
    public DragSource? Drag { get; private set; }

    /// <summary>
    /// Whether the mouse has let go of the gizmo drag under way and only its elbows and knees, or a hand settling on a body, still go to where the solve has them
    /// (<see cref="GizmoRelease"/>). Whatever begins next puts them there at once.
    /// </summary>
    public bool Settling { get; private set; }

    /// <summary>Whether a ball drag is under way.</summary>
    public bool BallDragging { get; private set; }

    /// <summary>Whether a value field is being edited.</summary>
    public bool FieldEditing { get; private set; }

    /// <summary>Whether a change of the actor's model transform is under way (its fields taken).</summary>
    public bool ModelEditing { get; private set; }

    /// <summary>Whether an expression slider is being dragged.</summary>
    public bool ExpressionDragging { get; private set; }

    /// <summary>What the last gesture did, for the window and the Bridge tool.</summary>
    public string? LastGesture
    {
        get => lastGesture;
        private set => (lastGesture, lastGestureAt) = (value, Environment.TickCount64);
    }

    private string? lastGesture;
    private long lastGestureAt;

    // How long, in milliseconds, the window shows what the last gesture did.
    private const long StatusTime = 10_000;

    /// <summary>The window's status line: what to do while Place on body picks, else what the last gesture did, for a while after it.</summary>
    public string? Status => PlaceStatus ?? (Environment.TickCount64 - lastGestureAt < StatusTime ? lastGesture : null);

    /// <summary>Whether this editor's gesture is under way.</summary>
    public bool Editing => gesture != null && session.Gestures.Active == gesture;

    public BoneOverlayMode OverlayMode
    {
        get => config.OverlayMode;
        set => Set(config.OverlayMode != value, () => config.OverlayMode = value);
    }

    /// <summary>The areas whose bones get a dot on the actor (the body slot's; selected bones keep theirs).</summary>
    public OverlayAreas OverlayAreas
    {
        get => config.OverlayAreas;
        set => Set(config.OverlayAreas != value, () => config.OverlayAreas = value);
    }

    /// <summary>The selected tool for the on-screen bone gizmo. The ball always rotates.</summary>
    public GizmoOperation GizmoMode { get; private set; } = GizmoOperation.Translate;

    /// <summary>Keep ImGuizmo's handles and the gesture on the same operation until the mouse lets go.</summary>
    public bool CanSwitchGizmo => Drag == null || Settling;

    /// <summary>Whose axes the on-actor gizmo uses.</summary>
    public GizmoAxes Axes
    {
        get => config.GizmoAxes;
        set => Set(config.GizmoAxes != value, () => config.GizmoAxes = value);
    }

    /// <summary>Whose axes the rotation ball turns about, apart from the gizmo's.</summary>
    public GizmoAxes BallAxes
    {
        get => config.BallAxes;
        set => Set(config.BallAxes != value, () => config.BallAxes = value);
    }

    public bool AllowAxisFlip
    {
        get => config.AllowAxisFlip;
        set => Set(config.AllowAxisFlip != value, () => config.AllowAxisFlip = value);
    }

    /// <summary>Whether Ctrl held snaps a gizmo drag to steps (<see cref="GizmoSnap"/>).</summary>
    public bool AllowHoldSnap
    {
        get => config.AllowHoldSnap;
        set => Set(config.AllowHoldSnap != value, () => config.AllowHoldSnap = value);
    }

    /// <summary>Whether Shift held during a gizmo move drops the bone or light onto the world surface under the mouse.</summary>
    public bool AllowRaySnap
    {
        get => config.AllowRaySnap;
        set => Set(config.AllowRaySnap != value, () => config.AllowRaySnap = value);
    }

    /// <summary>The IK box: whether drags and turns solve IK where the bone allows it (<see cref="Choice"/>).</summary>
    public bool Ik
    {
        get => config.Ik;
        set => Set(config.Ik != value, () => config.Ik = value);
    }

    /// <summary>The Keep out of bodies box: whether a dragged leg or arm swings its knee or elbow out of bodies (<see cref="LimbGuard"/>).</summary>
    public bool KeepOut
    {
        get => config.KeepOutOfBodies;
        set
        {
            Set(config.KeepOutOfBodies != value, () => config.KeepOutOfBodies = value);
            ForgetGuardState();
        }
    }

    /// <summary>The Hold boxes' ticks and a hand drag's Whole arm and Hold head boxes, kept while the plugin runs, as Instant Edit keeps the ticks.</summary>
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
        PrimaryBone is { } bone ? SlotModel?.Partial(bone.PartialIndex)?.Description : null;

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
                    Arms = false,
                    Contacts = false,
                    Holds = DragHold.None,
                    Tip = $"{BoneNames.Readable(wanted.Primary!)} is locked. Unlock it to pose it.",
                };
            if (choice.Drags && Locks.Count > 0 && wanted.Skeleton is { } skeleton && PrimaryBone is { } bone &&
                IkDrag.LockedIn(skeleton, bone.Name, Holds, Selection.Bones, LockedIn(Slot, bone.PartialIndex, skeleton)) is { } held)
                return choice with
                {
                    Drags = false,
                    Bends = false,
                    Arms = false,
                    Contacts = false,
                    Tip = $"{BoneNames.Readable(held)} is locked and this drag would bend it, so the gizmo moves the bone alone. Unlock it" +
                          (choice.Holds != DragHold.None ? " or untick it." : "."),
                };
            if (choice.Arms && Holds.WholeArm && Locks.Count > 0 && wanted.Skeleton is { } armSkeleton && PrimaryBone is { } hand &&
                IkDrag.ArmLockIn(armSkeleton, hand.Name, Holds, Selection.Bones, LockedIn(Slot, hand.PartialIndex, armSkeleton)) is { } cut)
                return choice with
                {
                    ArmTip = cut.HeadOnly
                        ? $"{BoneNames.Readable(cut.Bone)} is locked, so the head isn't held while the back leans."
                        : $"{BoneNames.Readable(cut.Bone)} is locked, so the shoulder and back don't help: the arm reaches on its own.",
                };
            return choice;
        }
    }

    /// <summary>Whether the bone is locked (<see cref="Locks"/>).</summary>
    public bool IsLocked(Bone bone) => Locks.IsLocked(Key(bone));

    /// <summary>Whether the primary bone is locked: the gizmo, the ball and the fields leave it alone.</summary>
    public bool PrimaryLocked => PrimaryBone is { } bone && IsLocked(bone);

    /// <summary>Locks or unlocks a bone of the chosen slot.</summary>
    public void SetLock(Bone bone, bool on) => Locks.Set(Key(bone), on);

    /// <summary>The bone's mirror mode (<see cref="Mirrors"/>).</summary>
    public MirrorMode MirrorModeOf(Bone bone) => Mirrors.Get(Key(bone));

    public void SetMirrorMode(Bone bone, MirrorMode mode) => Mirrors.Set(Key(bone), mode);

    /// <summary>Whether the bone has a twin ("_l" and "_r") in its own partial, which a mirror mode can give its edits to.</summary>
    public bool HasTwin(Bone bone) =>
        MotionMirror.Twin(bone.Name) is { } twin && SlotModel?.Partial(bone.PartialIndex)?.IndexOf(twin) >= 0;

    /// <summary>Brio's mirror button and key: the primary bone's mode goes None, Copy, Mirror, None. False without a primary bone with a twin.</summary>
    public bool CycleMirrorMode()
    {
        if (PrimaryBone is not { } bone || !HasTwin(bone))
            return false;
        SetMirrorMode(bone, MirrorModes.Next(MirrorModeOf(bone)));
        return true;
    }

    /// <summary>
    /// Whether the tree and the dots show the bone: <see cref="Filter"/> on the body (every bone of another slot), and with
    /// <see cref="OnlyMoved"/> on only a moved bone or a selected one (<see cref="BoneMoved.Shown"/>).
    /// </summary>
    public bool Shows(Bone bone) =>
        (!SlotChoice.Filtered(Slot) || Filter.Shows(bone.Name)) && BoneMoved.Shown(OnlyMoved, IsMoved(bone), Selection.Contains(bone.Name));

    /// <summary>The "Only moved bones" box (moved past Instant Edit's thresholds, <see cref="BoneMoved.Is"/>), saved in the configuration.</summary>
    public bool OnlyMoved
    {
        get => config.OnlyMovedBones;
        set => Set(config.OnlyMovedBones != value, () => config.OnlyMovedBones = value);
    }

    /// <summary>What <see cref="Shows"/> follows, for the bone tree's cache: the category filter, and with <see cref="OnlyMoved"/> on, the moved bones and the selection.</summary>
    public (int Filter, bool OnlyMoved, int Moved, int Selection) ShownVersion =>
        OnlyMoved ? (Filter.Version, true, MovedVersion, Selection.Version) : (Filter.Version, false, 0, 0);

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

    private BoneKey Key(Bone bone) => new(ActorIndex, Slot, bone.PartialIndex, bone.Name);

    /// <summary>Whether bone <c>b</c> of the actor's <paramref name="slot"/> partial <paramref name="partialIndex"/> (named as <paramref name="skeleton"/> has it) is locked.</summary>
    private Func<int, bool> LockedIn(SkeletonSlot slot, int partialIndex, SkeletonDescription skeleton)
    {
        var actor = ActorIndex;
        return b => Locks.IsLocked(new BoneKey(actor, slot, partialIndex, skeleton.Bones[b].Name));
    }

    /// <summary>Whether bone <c>b</c> of the actor's <paramref name="slot"/> partial <paramref name="partial"/> is locked.</summary>
    private Func<int, bool> LockedIn(SkeletonSlot slot, PartialSkeleton partial)
    {
        var actor = ActorIndex;
        return b => Locks.IsLocked(new BoneKey(actor, slot, partial.Index, partial.Bones[b].Name));
    }

    public PoseSession Session => session;

    /// <summary>
    /// Follows the session once a framework tick: keeps the actor (your GPose copy, else the first tracked one, when it is gone,
    /// with the selection cleared) and the slot (the body when the chosen one's draw object went), drops selected bones the slot lacks, forgets a
    /// gesture the session dropped, and watches the primary bone's partial so a gesture can begin on it.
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
            HintBook.Clear();
            hintCheck = null;
            baseSwing.Reset();
            ForgetInside();
            // The session put the model transforms back and dropped the undo steps: a change under way ends with nothing to record.
            ModelEditing = false;
        }

        ActorPose? actor = null;
        var actors = session.Tracker.Actors;
        foreach (var candidate in actors)
            if (candidate.ObjectIndex == ActorIndex && !Theirs(candidate.ObjectIndex))
                actor = candidate;
        // A GPose Together member's actor is never taken: the first of ours instead.
        actor ??= session.Tracker.Find(session.YourCopy.Index) is { } yours && !Theirs(yours.ObjectIndex)
            ? yours
            : actors.FirstOrDefault(candidate => !Theirs(candidate.ObjectIndex));
        if ((actor?.ObjectIndex ?? -1) != ActorIndex)
        {
            // The old actor is no longer tracked: the session forgot its model transform and dropped its undo steps, so a change
            // under way ends with nothing to record (as at GPose's end).
            ModelEditing = false;
            ActorIndex = actor?.ObjectIndex ?? -1;
            Slot = SkeletonSlot.Body;
            Selection.Clear();
        }
        Actor = actor;
        // A weapon put away: back to the body, unless a gesture stands on the slot (it ends as the writer stops finding it).
        if (actor != null && session.Gestures.Active == null && SlotChoice.Keep(Slot, slot => actor.Slots[(int)slot].DrawObject != 0) is var kept && kept != Slot)
        {
            Slot = kept;
            Selection.Clear();
        }
        // Its body is read ahead, once per draw object, so the first drag finds it ready.
        if (actor?.Body.Model?.Partial(0) is { Bones.Length: > 0 } && (actor.ObjectIndex, (nint)actor.Slots[(int)SkeletonSlot.Body].DrawObject) is var drawn && drawn != warmed)
        {
            warmed = drawn;
            session.Surfaces.Warm(actor.ObjectIndex);
        }
        var body = SlotModel;
        // A body still being read has no bones yet: its selection waits rather than empties.
        if (body?.Partial(0) is { Bones.Length: > 0 })
            Selection.Keep(name => body.FirstVisible(name) != null);
        PrimaryBone = Selection.Primary is { } primary ? body?.FirstVisible(primary) : null;
        if (guardFor != (ActorIndex, Slot, PrimaryBone?.Name))
            ForgetGuardState();
        ReadGame(actor);
        SpansPartials = false;
        if (PrimaryBone != null && body != null)
            foreach (var name in Selection.Bones)
                if (body.FirstVisible(name) is { } bone && bone.PartialIndex != PrimaryBone.PartialIndex)
                    SpansPartials = true;

        // The watches move with the primary bone and the actor, but not under a gesture or a group (an import's preview): one may be
        // what it stands on.
        PartialKey? want = PrimaryBone != null ? new PartialKey(ActorIndex, Slot, PrimaryBone.PartialIndex) : null;
        PartialKey? wantBody = actor != null ? new PartialKey(ActorIndex, SkeletonSlot.Body, 0) : null;
        PartialKey? wantFace = actor != null && ExpressionSliders.FacePartial(actor.Body.Model) is { } facePartial
            ? new PartialKey(ActorIndex, SkeletonSlot.Body, facePartial)
            : null;
        if (session.Gestures.Active == null && session.Gestures.Group == null && (want != watching || wantBody != watchingBody || wantFace != watchingFace))
        {
            Release();
            watching = want;
            watchingBody = wantBody;
            watchingFace = wantFace;
        }
        // Watched again when the session dropped every watch (GPose ended, the actor went).
        if (watching is { } key && !session.Captures.IsWatched(key))
            session.Captures.Watch(key);
        if (watchingBody is { } body0 && !session.Captures.IsWatched(body0))
            session.Captures.Watch(body0);
        if (watchingFace is { } face && !session.Captures.IsWatched(face))
            session.Captures.Watch(face);
        CheckHints();
        CheckPlace();
    }

    /// <summary>
    /// A tracked actor went (<see cref="ActorTracker.ActorRemoved"/>): its locks, mirror modes and pose hints are forgotten, and when it was the chosen
    /// actor the slot, the selection, a model change under way and the choice itself go too (the next <see cref="Refresh"/> takes the first
    /// tracked actor), as when <see cref="Refresh"/> finds the actor gone. Without this a spawn taking its index at once would inherit them,
    /// and with the window closed (no Refresh in between) would become the posed actor.
    /// </summary>
    public void ActorRemoved(int objectIndex)
    {
        Locks.ForgetActor(objectIndex);
        Mirrors.ForgetActor(objectIndex);
        HintBook.ForgetActor(objectIndex);
        if (hintCheck?.Actor == objectIndex)
            hintCheck = null;
        baseSwing.ForgetActor(objectIndex);
        if (objectIndex != ActorIndex)
            return;
        ModelEditing = false;
        ActorIndex = -1;
        Actor = null;
        Slot = SkeletonSlot.Body;
        Selection.Clear();
    }

    /// <summary>Takes off this editor's watches (the window closed).</summary>
    public void Release()
    {
        released = true;
        // A gesture stands on a watch: they come off when the gesture finishes.
        if (session.Gestures.Active is { } active && (active.Key == watching || active.Key == watchingBody || active.Key == watchingFace))
            return;
        if (session.Gestures.Group is { } group && group.Members.Any(member => member.Key == watching || member.Key == watchingBody || member.Key == watchingFace))
            return;
        if (watching is { } key)
            session.Captures.Unwatch(key);
        if (watchingBody is { } body)
            session.Captures.Unwatch(body);
        if (watchingFace is { } face)
            session.Captures.Unwatch(face);
        watching = null;
        watchingBody = null;
        watchingFace = null;
    }

    public void Dispose() => Release();

    /// <summary>
    /// GPose's own motion freeze (its Pause button) on the chosen actor, or with <paramref name="all"/> on every GPose actor (any frozen: all
    /// run again; none: all freeze). What it did. Not an edit: no undo step; GPose's end frees them as the game does. With GPose Together's
    /// stand-ins present (always frozen), all is decided from the other actors and each toggled alone (<see cref="Together.StandIns.FreezeAllToggles"/>).
    /// </summary>
    public unsafe string FreezeMotion(bool all)
    {
        if (!session.GPose.IsGPosing)
            return "Enter GPose first.";
        var character = Actor != null ? session.Tracker.Validate(Actor) : (Character*)null;
        if (all && StandIn is { } standIn && session.Tracker.Actors.Any(actor => standIn(actor.ObjectIndex)))
        {
            var actors = new List<(int ObjectIndex, bool Frozen)>();
            var pointers = new Dictionary<int, nint>();
            foreach (var actor in session.Tracker.Actors)
            {
                var each = session.Tracker.Validate(actor);
                if (each == null)
                    continue;
                actors.Add((actor.ObjectIndex, GPoseService.MotionFrozen(each)));
                pointers[actor.ObjectIndex] = (nint)each;
            }
            foreach (var index in Together.StandIns.FreezeAllToggles(actors, standIn))
                if (!GPoseService.ToggleMotionFreeze((Character*)pointers[index]))
                    return "Can't reach GPose's motion freeze.";
            ReadGame(Actor);
            // Said from what was done, not the chosen actor: a chosen stand-in stays frozen either way.
            return actors.Any(actor => !standIn(actor.ObjectIndex) && !actor.Frozen) ? "Every actor's motion frozen (stand-ins stay frozen)." : "Every actor's motion runs (stand-ins stay frozen).";
        }
        else if (all)
        {
            if (!GPoseService.ToggleMotionFreezeAll())
                return "Can't reach GPose's motion freeze.";
        }
        else if (character == null)
            return "Can't read the actor right now.";
        else if (!GPoseService.ToggleMotionFreeze(character))
            return "Can't reach GPose's motion freeze.";
        ReadGame(Actor);
        return MotionFrozen ? all ? "Every actor's motion frozen." : "Motion frozen." : all ? "Every actor's motion runs." : "Motion runs.";
    }

    /// <summary>The GPose settings the window warns about, read for the chosen actor once a tick.</summary>
    private unsafe void ReadGame(ActorPose? actor)
    {
        var character = actor != null ? session.Tracker.Validate(actor) : (Character*)null;
        MotionFrozen = GPoseService.MotionFrozen(character);
        FaceCameraTurnsHead = GPoseService.FaceCameraTurnsHead(character);
    }

    // ---- The pose as the game shows it ----

    /// <summary>The actor's chosen slot read live, once per frame: after the writer and anything after it (Customize+).</summary>
    public LiveSlot? Live()
    {
        if (Actor == null)
            return null;
        var key = (session.Frame, session.Writer.Frames, ActorIndex, Slot);
        if (key != liveRead)
        {
            liveRead = key;
            session.Writer.ReadLive(ActorIndex, Slot, live);
        }
        return live.Valid && live.Model == SlotModel ? live : null;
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
        if (Drag != null && !Settling)
            return dragAt;
        return PrimaryTransform() is { } transform ? PoseGizmo.Bone(transform.Position, transform.Rotation) : null;
    }

    /// <summary>Whether the bone has an edit.</summary>
    public bool IsEdited(Bone bone)
    {
        ReadEdits();
        return edited.Contains((bone.PartialIndex, bone.Name));
    }

    /// <summary>Whether the bone has an edit past Instant Edit's thresholds (<see cref="BoneMoved.Is"/>).</summary>
    public bool IsMoved(Bone bone)
    {
        ReadEdits();
        return moved.Contains((bone.PartialIndex, bone.Name));
    }

    /// <summary>How many bones of the actor's chosen slot are moved.</summary>
    public int MovedCount
    {
        get
        {
            ReadEdits();
            return moved.Count;
        }
    }

    /// <summary>Goes up each time the moved bones change (an edit, an undo, another actor or slot), not on each step of a drag that keeps them.</summary>
    public int MovedVersion
    {
        get
        {
            ReadEdits();
            return movedVersion;
        }
    }

    /// <summary>The edited and moved bones of the actor's chosen slot, read again when the edits' snapshot, the actor or the slot changed.</summary>
    private void ReadEdits()
    {
        var snapshot = session.Edits.Snapshot;
        if (ReferenceEquals(snapshot, editedFrom) && editedFor == (ActorIndex, Slot))
            return;
        editedFrom = snapshot;
        editedFor = (ActorIndex, Slot);
        edited.Clear();
        foreach (var edit in EditStore.ActorEdits(snapshot, ActorIndex))
            if (edit.Key.Slot == Slot)
                edited.Add((edit.Key.Partial, edit.Key.Bone));
        BoneMoved.Collect(snapshot, ActorIndex, Slot, movedNext);
        if (movedNext.SetEquals(moved))
            return;
        (moved, movedNext) = (movedNext, moved);
        movedVersion++;
    }

    /// <summary>Whether the primary bone's partial has bones to edit and has been copied this frame, so a gesture can begin.</summary>
    public bool PrimaryCaptured =>
        PrimaryBone is { } bone && session.Captures.Latest(new PartialKey(ActorIndex, Slot, bone.PartialIndex)) != null;

    // ---- Selection ----

    /// <summary>Raised when the user picks an actor (<see cref="PickActor"/>), with its object index: the GPose target sync follows it.</summary>
    public event Action<int>? ActorPicked;

    /// <summary>Makes the actor the one to pose; false while this editor's gesture is under way, or for a GPose Together member's actor (<see cref="Theirs"/>).</summary>
    public bool SelectActor(int objectIndex)
    {
        if (Theirs(objectIndex))
            return false;
        if (objectIndex == ActorIndex)
            return true;
        if (Settling)
            GizmoEnd();
        if (Editing)
            return false;
        ModelEnd();
        ActorIndex = objectIndex;
        Slot = SkeletonSlot.Body;
        Selection.Clear();
        refreshed = -1;
        Refresh();
        return true;
    }

    /// <summary>
    /// The user picked the actor (the actor picker, a row of the actor list, the Bridge tool): <see cref="SelectActor"/>, and
    /// <see cref="ActorPicked"/> when it took. A spawn or the editor moving to another actor when its own went is never a pick.
    /// </summary>
    public bool PickActor(int objectIndex)
    {
        if (!SelectActor(objectIndex))
            return false;
        ActorPicked?.Invoke(objectIndex);
        return true;
    }

    /// <summary>Picks the skeleton slot to pose (the slot picker); the selection empties. False under a gesture or for a slot the actor doesn't offer.</summary>
    public bool SelectSlot(SkeletonSlot slot)
    {
        if (Settling)
            GizmoEnd();
        if (session.Gestures.Active != null || !OfferedSlots.Contains(slot))
            return false;
        if (slot == Slot)
            return true;
        Slot = slot;
        Selection.Clear();
        Changed();
        return true;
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
        Selection.Set(Shown(BoneTree.Siblings(SlotModel!, bone), bone.Name), add, bone.Name);
        Changed();
    }

    public void SelectDescendants(Bone bone, bool add)
    {
        Selection.Set(Shown(BoneTree.Descendants(bone)), add);
        Changed();
    }

    /// <summary>The Select menu's groups the actor's body has a shown bone of, body groups then face groups (<see cref="PoseMap.Available"/>); none on another slot.</summary>
    public List<(PoseGroup Group, string[] Members)> Groups()
    {
        if (Slot != SkeletonSlot.Body || Actor?.Body.Model is not { } body)
            return [];
        string[] names = [.. body.VisibleBoneNames().Where(Filter.Shows).Distinct(StringComparer.Ordinal)];
        return PoseMap.Available(PoseMap.Groups.Concat(PoseMap.FaceGroups), names);
    }

    public void SelectGroup(string[] members, bool add)
    {
        Selection.Set(members, add);
        Changed();
    }

    /// <summary>The names the filter shows (all on a slot it doesn't filter), and <paramref name="keep"/> whatever it says.</summary>
    private IEnumerable<string> Shown(IEnumerable<string> names, string? keep = null) =>
        names.Where(name => name == keep || !SlotChoice.Filtered(Slot) || Filter.Shows(name));

    /// <summary>Selects the primary bone's shown parent in its place (Brio's Select Parent). False without one.</summary>
    public bool SelectParent()
    {
        if (PrimaryBone is not { } bone || BoneTree.VisibleParent(bone) is not { } parent)
            return false;
        Click(parent, false, false);
        return true;
    }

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
        if (Settling)
            GizmoEnd();
        ModelEnd();
        if (session.Gestures.Active != null || Actor == null || PrimaryBone is not { } primary)
            return false;
        if (IsLocked(primary))
        {
            LastGesture = $"{name}: {BoneNames.Readable(primary.Name)} is locked.";
            return false;
        }
        var key = new PartialKey(ActorIndex, Slot, primary.PartialIndex);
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
            if (SlotModel!.FirstVisible(bone) is { } found && found.PartialIndex == primary.PartialIndex && !IsLocked(found) &&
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
            ? new IkDrag(skeleton, primaryIndex, gestureBones, Selection.Bones, Holds, ikMove, ikTurn, LockedIn(Slot, primary.PartialIndex, skeleton))
            {
                BackGazed = session.Captures.Latest(key) is { } shown && GazeView.TurnsBack(partial, shown),
            }
            : null;
        TwinDrag(partial);
        return true;
    }

    /// <summary>
    /// An IK move of a bone whose mirror mode gives its edits to its twin: the twin solves its own limb (or strand) to its own aim, its
    /// start place plus the move copied or mirrored, rather than taking the chain's turns bone by bone, which miss the mirrored place
    /// on a pose that isn't symmetric. Holds as the primary's drag would; a whole-arm reach's twin reaches with its limb alone on the pose the
    /// primary's lean left (<see cref="PoseMirror.TwinMoves"/>). None when the twin is locked, its solve would bend a locked bone, or the two
    /// solves share a bone (<see cref="PoseMirror.TwinSolvesApart"/>): the bone-by-bone rule then stands.
    /// </summary>
    private void TwinDrag(PartialSkeleton partial)
    {
        twinDrag = null;
        twinIndex = -1;
        if (ikDrag is not { Moves: not IkMove.None } || twinMode == null || partial.Description is not { } skeleton)
            return;
        var mode = twinMode(primaryIndex);
        var twin = PoseMirror.TwinIndex(partial, primaryIndex);
        if (mode == MirrorMode.None || twin < 0 || twinLocked?.Invoke(twin) == true)
            return;
        // A whole-arm reach's twin solves its limb alone, on the pose the primary's lean left: two leans would share the back.
        var drag = new IkDrag(skeleton, twin, [twin], Selection.Bones, Holds, true, false, LockedIn(Slot, partial.Index, skeleton), limbOnly: true);
        if (!PoseMirror.TwinMoves(ikDrag.Moves, drag.Moves) || !PoseMirror.TwinSolvesApart(primaryIndex, ikDrag.Touches, twin, drag.Touches))
            return;
        twinDrag = drag;
        twinIndex = twin;
        twinDragMode = mode;
    }

    /// <summary>
    /// The gesture's mirror modes: a selected bone's own, and for a bone the change turns without its being selected (an IK solve's
    /// chain), the primary bone's. None when no bone of the gesture has a mode.
    /// </summary>
    private void TwinModes(PartialSkeleton partial, IReadOnlySet<int> selected)
    {
        var actor = ActorIndex;
        var slot = Slot;
        MirrorMode ModeOf(int b) => Mirrors.Get(new BoneKey(actor, slot, partial.Index, partial.Bones[b].Name));
        var primaryMode = ModeOf(primaryIndex);
        twinMode = primaryMode != MirrorMode.None || selected.Any(b => ModeOf(b) != MirrorMode.None)
            ? b => selected.Contains(b) ? ModeOf(b) : primaryMode
            : null;
        twinLocked = LockedIn(Slot, partial);
    }

    /// <summary>
    /// Begins a gesture on the actor's body partial <paramref name="partialIndex"/> for an edit that doesn't start from the selection
    /// (the whole-pose mirror, the hand shapes, the face's sliders and expressions). False, saying why, when one can't begin now, or when
    /// <paramref name="refusal"/> says why this one can't. <paramref name="what"/>: what isn't ready before its first copy.
    /// </summary>
    private bool StartPart(int partialIndex, string name, string? refusal = null, string what = "pose")
    {
        if (FieldEditing)
            FieldEnd();
        if (Settling)
            GizmoEnd();
        ModelEnd();
        if (session.Gestures.Active != null || Actor == null)
            return false;
        if (refusal != null)
        {
            LastGesture = $"{name}: {refusal}";
            return false;
        }
        if (!session.Gestures.Begin(new PartialKey(ActorIndex, SkeletonSlot.Body, partialIndex)))
        {
            LastGesture = $"{name}: the {what} isn't ready yet.";
            return false;
        }
        gesture = session.Gestures.Active!;
        gestureName = name;
        gestureBones = [];
        ikDrag = null;
        twinDrag = null;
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
    /// character's middle, a bone in the middle its own (<see cref="PoseMirror.Flipped"/>); locked bones keep theirs, and so do the bones
    /// the game's physics drives (hair, ears, clothes, <c>_phys</c> bones, <see cref="PoseMirror.PhysicsDriven"/>), so the mirror neither pins
    /// them nor stops their simulation. The face and hair keep their own edits. One gesture, one undo step.
    /// </summary>
    public bool MirrorPose()
    {
        if (!StartPart(0, "Mirror pose"))
            return false;
        var partial = gesture!.Partial;
        var locked = LockedIn(SkeletonSlot.Body, partial);
        var physics = PoseMirror.PhysicsDriven(Filter.Categories);
        return SendOnce(pose => PoseMirror.Flipped(partial, pose, b => locked(b) || physics(partial.Bones[b].Name)), "the body has no rest pose");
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
            var locked = LockedIn(SkeletonSlot.Body, partial);
            foreach (var hand in side is { } one ? [one] : new[] { MotionSide.Left, MotionSide.Right })
                if (HandRig.For(skeleton, hand) is { } rig)
                    foreach (var (bone, turn) in HandShapes.Targets(skeleton, rig, shape, rig.HasTips))
                        if (!locked(bone))
                            turns[bone] = turn;
        }
        return SendOnce(pose => turns.Count > 0 ? PoseTargets.WithLocalTurns(partial, pose, turns) : null,
            "no unlocked finger bones on that hand, or no rest pose");
    }

    /// <summary>
    /// Instant Edit's natural joints, clamp only (IE-26): every joint past its range goes back to the range's edge (<see cref="NaturalPose.Clamp"/>),
    /// in the selected bones, or with none selected (or another slot chosen) in the whole body but the wrists and fingers. Locked bones keep
    /// their pose. Refused while a drag, a field, a model change or a group that doesn't yield is under way (as the importer waits for them);
    /// one gesture group over the body partial, one undo step. The report, or null when refused (why in
    /// <see cref="LastGesture"/>).
    /// </summary>
    public string? NaturalJoints()
    {
        const string name = "Natural joints";
        if (Actor == null || OtherEdit)
        {
            LastGesture = $"{name}: finish the current edit first.";
            return null;
        }
        var selected = Slot == SkeletonSlot.Body && Selection.Count > 0 ? Selection.Bones : null;
        HashSet<int>? Scope(PartialSkeleton partial) => selected == null ? null : [.. selected.Select(partial.IndexOf).Where(b => b >= 0)];
        // The ranged joints live in the body partial (partial 0, which the editor watches); a face's or hair's j_kao is its root. Another body
        // partial nobody watches would make the group refuse every press, so only partial 0 is taken, as the whole-pose mirror does.
        var keys = new List<PartialKey>();
        if (Actor!.Body.Model.Partial(0) is { Bones.Length: > 0, Description: { } bodySkeleton } body && OffsetConverter.Fits(body) && Scope(body) is var bodyScope &&
            LockedIn(SkeletonSlot.Body, body) is var bodyLocked &&
            Enumerable.Range(0, bodySkeleton.Bones.Length).Any(b => NaturalPose.Takes(bodySkeleton, b, bodyScope, bodyLocked)))
            keys.Add(new PartialKey(ActorIndex, SkeletonSlot.Body, 0));
        if (keys.Count == 0)
            return LastGesture = selected != null ? $"{name}: no selected bone has a natural range." : $"{name}: nothing is past its range.";
        if (!session.Gestures.BeginGroup(keys))
        {
            LastGesture = $"{name}: the pose isn't ready yet.";
            return null;
        }
        var pulled = new List<(string Bone, float Excess)>();
        var sent = true;
        foreach (var member in session.Gestures.Group!.Members)
        {
            var partial = member.Partial;
            if (partial.Description is not { } skeleton)
            {
                sent = false;
                break;
            }
            var scope = Scope(partial);
            var locked = LockedIn(SkeletonSlot.Body, partial);
            sent &= session.Gestures.Update(member.Key, pose =>
            {
                var (target, bones) = NaturalPose.Clamp(skeleton, pose, scope, locked);
                pulled.AddRange(bones.Select(bone => (skeleton.Bones[bone.Bone].Name, bone.Excess)));
                return target;
            });
        }
        if (!sent || pulled.Count == 0)
        {
            session.Gestures.CancelGroup();
            LastGesture = sent ? $"{name}: nothing is past its range." : $"Couldn't apply {name}: the pose changed or has no rest pose.";
            return sent ? LastGesture : null;
        }
        session.Gestures.EndGroup();
        var worst = pulled.MaxBy(bone => bone.Excess);
        return LastGesture = $"{name}: straightened {pulled.Count} joint{(pulled.Count == 1 ? string.Empty : "s")}, most of all {BoneNames.Readable(worst.Bone)} " +
                             $"({worst.Excess:0.#}°).";
    }

    // ---- Pose hints ----

    /// <summary>The pose hints worked out per actor and the ones ignored (<see cref="PoseHints"/>); cleared when GPose ends.</summary>
    public PoseHintBook HintBook { get; } = new();

    // How far the chosen actor's base pose swings by itself and where in its cycle it is: the hints read an edit at the base's worst phase and
    // Fix places it so that phase stays in range, so an idle's motion neither flashes them nor counts against the user.
    // Read off the pose the game made before the edits (PoseCapture.Base), so edits, undo, Reset and imports never change it.
    private readonly BaseSwing baseSwing = new();

    // The recheck under way, a few joints a frame, and what it reads.
    private (PoseHintCheck Check, int Actor, object Edits, PartialSkeleton Partial)? hintCheck;

    /// <summary>The chosen actor's hints, worst first, less the ignored ones; the same list until they change.</summary>
    public IReadOnlyList<PoseHint> Hints => HintBook.For(ActorIndex);

    /// <summary>Whether the dots of joints past their range get a ring in the hint's colour (Settings, Gizmo and overlay); saved.</summary>
    public bool ShowHintRings
    {
        get => config.ShowHintRings;
        set => Set(config.ShowHintRings != value, () => config.ShowHintRings = value);
    }

    // The hints the rings were last sorted for, and each hinted body bone's worst severity.
    private IReadOnlyList<PoseHint>? ringsFor;
    private readonly Dictionary<string, HintSeverity> ringBones = new(StringComparer.Ordinal);

    /// <summary>The ring a dot gets: the worst severity of the hints on its bone; null with the rings off, on another slot, a face or hair bone, or no hint.</summary>
    public HintSeverity? HintRing(Bone bone)
    {
        if (!config.ShowHintRings || Slot != SkeletonSlot.Body || bone.PartialIndex != 0)
            return null;
        var hints = Hints;
        if (!ReferenceEquals(hints, ringsFor))
        {
            ringsFor = hints;
            ringBones.Clear();
            foreach (var hint in hints)
                foreach (var name in PoseHints.BonesOf(hint))
                    if (!ringBones.TryGetValue(name, out var worst) || hint.Severity > worst)
                        ringBones[name] = hint.Severity;
        }
        return ringBones.TryGetValue(bone.Name, out var severity) ? severity : null;
    }

    /// <summary>
    /// Works the chosen actor's hints out again when <see cref="PoseHintBook.Due"/> says so, or with <paramref name="force"/> (still never under a
    /// gesture, but past a preview's wait, so the Bridge reads them fresh): from the body partial's latest copy with the edits as they are now
    /// (<see cref="PoseHints.Source"/>), so an edit that ended this frame shows at once, flagging edited bones only. Again
    /// <see cref="PoseHintBook.Interval"/> frames after the last one otherwise, as the base pose may move, or while a preview sends poses; those
    /// are done a few joints a frame (<see cref="PoseHintCheck"/>), as the whole body at once stutters. Run each tick by <see cref="Refresh"/>, in GPose only; with
    /// no copy yet the last result stays and the next tick tries again. The hands' inside check is stepped here too (<see cref="StepInside"/>).
    /// </summary>
    public void CheckHints(bool force = false)
    {
        if (!session.GPose.IsGPosing || Actor == null)
            return;
        if (force)
        {
            HintBook.Invalidate();
            hintCheck = null;
        }
        var key = new PartialKey(ActorIndex, SkeletonSlot.Body, 0);
        var capture = session.Captures.Latest(key);
        var edits = session.Edits.Snapshot;
        // The base pose's swing is read every frame (the limited bones' local turns only), so a low frame cap still catches its peaks.
        if (capture?.Partial.Description is { } read && OffsetConverter.Fits(capture.Partial))
            baseSwing.Add(ActorIndex, read, capture.Base, Environment.TickCount64 / 1000d);
        var (busy, preview) = (session.Gestures.Active != null, !force && session.Gestures.Group != null);
        // One under way is let go under a gesture, for another actor or a rebuilt body, and for edits that are due a whole check now.
        if (hintCheck is { } running && (busy || running.Actor != ActorIndex || !ReferenceEquals(running.Partial, capture?.Partial) ||
                                         !preview && !ReferenceEquals(running.Edits, edits)))
            hintCheck = null;
        if (hintCheck == null && capture != null && HintBook.Due(ActorIndex, edits, capture.Partial, session.Frame, busy, preview))
        {
            if (capture.Partial.Description is { } skeleton && OffsetConverter.Fits(capture.Partial))
                hintCheck = (new PoseHintCheck(skeleton, PoseHints.Source(capture, edits, key), PoseHints.Edited(capture.Partial, edits, key),
                    baseSwing.For(ActorIndex, skeleton)), ActorIndex, edits, capture.Partial);
            else
                HintBook.Store(ActorIndex, edits, capture.Partial, session.Frame, []);
        }
        if (hintCheck is { } check &&
            check.Check.Step(!preview && HintBook.Changed(ActorIndex, edits, capture?.Partial) ? int.MaxValue : PoseHintCheck.JointsAFrame))
        {
            HintBook.Store(check.Actor, check.Edits, check.Partial, session.Frame, check.Check.Hints);
            hintCheck = null;
        }
        StepInside();
    }

    /// <summary>Selects the hint's bones on the body (the neck and the head for their bend together), the hint's own bone active.</summary>
    public void SelectHint(PoseHint hint)
    {
        if (Slot != SkeletonSlot.Body && !SelectSlot(SkeletonSlot.Body))
            return;
        SelectBones(PoseHints.BonesOf(hint), false, hint.Bone);
    }

    /// <summary>Stops showing the hint on the chosen actor until GPose ends or the actor goes.</summary>
    public void IgnoreHint(PoseHint hint)
    {
        if (ActorIndex >= 0)
            HintBook.Ignore(ActorIndex, hint);
    }

    /// <summary>
    /// The hint's bones brought back inside their ranges (<see cref="PoseHints.Fixed"/>), or a hand inside a body placed on it
    /// (<see cref="FixInside"/>), one undo step. The report, or null when refused.
    /// </summary>
    public string? FixHint(PoseHint hint) => hint.Axis == HintAxis.Inside ? FixInside(hint) : FixHints([hint], "Fix");

    /// <summary>Every shown hint but the hands inside a body (<see cref="PoseHints.Fixable"/>) fixed at once, one undo step. The report, or null when refused.</summary>
    public string? FixAllHints()
    {
        var fixable = PoseHints.Fixable(Hints);
        if (fixable.Length == 0 && Hints.Count > 0)
            return LastGesture = "Fix all: a hand inside a body is fixed with its own Fix.";
        return FixHints(fixable, "Fix all");
    }

    /// <summary>
    /// One gesture on the body partial that brings <paramref name="hints"/>' bones inside their ranges as Natural joints does, scoped to those bones;
    /// locked bones keep their pose. Refused while a drag, a field or a model change is under way. The hints are worked out again after it.
    /// </summary>
    private string? FixHints(IReadOnlyList<PoseHint> hints, string name)
    {
        if (Actor == null || OtherEdit)
        {
            LastGesture = $"{name}: finish the current edit first.";
            return null;
        }
        if (hints.Count == 0)
            return LastGesture = $"{name}: nothing is past its range.";
        PoseHint[] fixing = [.. hints];
        var before = session.Edits.Snapshot;
        if (!StartPart(0, name))
            return null;
        var partial = gesture!.Partial;
        if (partial.Description is not { } skeleton)
        {
            session.Gestures.Cancel();
            Forget();
            return LastGesture = $"{name}: the body has no rest pose.";
        }
        var locked = LockedIn(SkeletonSlot.Body, partial);
        // Placed for the base pose's worst phase too, so the fix holds at every frame of an idle.
        var room = baseSwing.For(ActorIndex, skeleton);
        if (!SendOnce(pose => PoseHints.Fixed(skeleton, pose, fixing, locked, room), "the pose changed. Try again"))
            return null;
        CheckHints(force: true);
        if (EditStore.SameActor(before, session.Edits.Snapshot, ActorIndex))
        {
            var held = fixing.SelectMany(hint => PoseHints.BonesOf(hint)).FirstOrDefault(bone => partial.IndexOf(bone) is var b and >= 0 && locked(b));
            return LastGesture = held != null ? $"{PoseHints.Name(held)} is locked. Unlock it to fix it." : $"{name}: nothing changed.";
        }
        var joints = fixing.SelectMany(hint => PoseHints.BonesOf(hint)).Distinct(StringComparer.Ordinal).Count();
        return LastGesture = fixing.Length > 1 ? $"{joints} bones are back inside their ranges."
            : fixing[0].Axis == HintAxis.HeadTilt ? "The neck and head are back inside their range."
            : $"{PoseHints.Name(fixing[0].Bone)} is back inside its range.";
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
        var twin = twinDrag;
        var twinAt = twinIndex;
        var twinHow = twinDragMode;
        var contact = ik is { Moves: not IkMove.None } && change.Moves ? ContactNow() : null;
        if (ik is { Moves: IkMove.ArmReach })
            ik.Obstacle = ArmObstacle(ik);
        // A hand let go on a body goes to its last pose over a few frames. One whose contact is switched off in a drag (Alt let go) is at the mouse at once.
        var settles = lettingGo && FrameSeconds != null && contact != null;
        if (contactDrag != null)
            contactSent = contact != null ? (true, Holds.Fit) : (false, ContactFit.Natural);
        var guard = change.Moves ? GuardNow() : null;
        guardSent = guard != null;
        var full = lettingGo;
        var once = FrameSeconds == null;
        // A hand on its way to a body goes on with the mouse at rest, as fast as an elbow goes to a new side.
        if (contact != null)
            contact.LeastWay = !full && FrameSeconds is { } seconds ? MathF.Min(seconds, LimbEase.LongestFrame) * ContactDrags.RestSpeed : 0;
        Vector3? twinAim = null;
        float? primaryMiss = null;
        var sent = session.Gestures.Update(pose =>
        {
            var framed = change;
            if (active.Key.Partial > 0 && session.Captures.Latest(active.Key) is { } latest)
                framed = change.Into(PoseGizmo.RootTurn(latest.Final[root].Rotation, pose[root].Rotation));
            // The pose handed over has no gaze (no edit holds it), while the bones show it: the change as that pose sees it. A pivot turn
            // works on the pose as shown instead, each bone taken back on its own.
            var view = session.Captures.Latest(active.Key) is { GazeTurned: true } gazed ? GazeView.Of(active.Partial, gazed, active.StartOffsets) : null;
            var seen = framed;
            framed = framed.OutOfGaze(view, primary, ik != null && PoseChange.Carried(ik.Moves));
            MotionTransform[] target;
            if (ik is { Turns: true } && framed.Turns)
                target = ik.Turn(pose, framed.Turn);
            else if (ik is { Moves: not IkMove.None } && framed.Moves)
            {
                target = ik.Move(pose, framed.Move, bend);
                var plainTarget = target;
                Vector3? settled = null;
                // The palm settles on a body near it: quick while dragging, in full on release. The bodies are drawn with the gaze's turn of
                // the chest, which this pose hasn't got: the surface is seen through it, so a spot and the solve agree.
                if (contact != null)
                {
                    contact.Surface = contactBase!.Seen(ContactGaze(view, active.Partial) * contactWorld);
                    target = contact.Apply(pose, target, pose[primary].Position + framed.Move, bend, full);
                    settled = contact.Last?.Aim;
                }
                if (twin == null)
                {
                    // The hands and feet stay where the drag has them; their limbs swing out of the bodies.
                    goal = (guard?.Apply(target, once) ?? target, plainTarget);
                    return Eased();
                }
                if (active.Partial.Description is not { } skeleton)
                    return target;
                // The twin solves to its own aim with its own Bend, as the mirror mode makes them (PoseMirror.TwinAim, TwinBend): the primary's
                // move as the contact aimed it when it settled, mirrored.
                twinAim = PoseMirror.TwinAim(skeleton, pose, primary, twinAt, settled is { } wrist ? wrist - pose[primary].Position : framed.Move, twinHow);
                var both = twin.MoveTo(target, twinAim.Value, PoseMirror.TwinBend(bend, twinHow));
                // The primary's miss as the twin's solve left it, against where it was aimed.
                primaryMiss = Vector3.Distance(both[primary].Position, settled ?? pose[primary].Position + framed.Move);
                goal = (guard?.Apply(both, once) ?? both, null);
                return Eased();
            }
            else if (pivot)
                target = PoseChange.AboutPivot(active.Partial, pose, primary, bones, seen, view);
            else
                target = PoseChange.Apply(active.Partial, pose, primary, bones, framed);
            // The bones with a mirror mode give their change to their twins.
            return mode != null ? PoseMirror.Twinned(active.Partial, pose, target, mode, locked) : target;

            MotionTransform[] Eased()
            {
                if (settles && shownLast != null && active.Partial.Description is { } bones)
                    releaseEase = new ReleaseEase(bones, shownLast, goal.Solved);
                return Shown(active.Partial, pose);
            }
        });
        if (sent && ik?.Last is { } solved)
            LastIk = twin?.Last is { } other && twinAim is { } aimed
                ? solved with { Miss = primaryMiss ?? solved.Miss, TwinEnd = other.EndName, TwinAim = aimed, TwinMiss = other.Miss }
                : solved;
        if (sent && contact?.Last is { } touched)
            LastContact = touched;
        if (sent)
        {
            LastSwings = guard != null ? [.. guard.Swings] : [];
            ik?.Keep();
            guard?.Keep();
            KeepShown();
        }
        return sent;
    }

    /// <summary>
    /// The drag's last limb solve as it is shown: its elbows and knees on their way (<see cref="LimbEase"/>), or all of a hand let go on a body
    /// (<see cref="ReleaseEase"/>), and the twins of a mirror mode, on the <paramref name="pose"/> the gesture hands over.
    /// </summary>
    private MotionTransform[] Shown(PartialSkeleton partial, MotionTransform[] pose)
    {
        var target = releaseEase?.Apply(FrameSeconds) ?? limbEase?.Apply(goal.Solved, FrameSeconds) ?? goal.Solved;
        shownNext = target;
        if (goal.Plain is not { } plain || twinMode is not { } mode)
            return target;
        // The twins take the plain drag's change; the contact's hand turn and curl, and a limb's swing, stay on the dragged side.
        var twinned = PoseMirror.Twinned(partial, pose, plain, mode, twinLocked);
        return ReferenceEquals(target, plain) || partial.Description is not { } description
            ? twinned
            : ContactDrags.Overlay(description, plain, target, twinned);
    }

    /// <summary>What <see cref="Shown"/> gave last is the pose shown.</summary>
    private void KeepShown()
    {
        shownLast = shownNext;
        if (releaseEase != null)
            releaseEase.Keep();
        else
            limbEase?.Keep();
    }

    /// <summary>Whether a joint of the drag still goes to where the solve has it.</summary>
    private bool Behind => releaseEase?.Behind ?? limbEase is { Behind: true };

    // ---- Hand contact ----

    /// <summary>How far around the dragged shoulder the bodies are read for hand contact, world metres.</summary>
    public const float ContactRadius = 1.2f;

    /// <summary>Whether the contact modifier (Alt) is held: it switches the Hand contact box for the drag. The overlay sets it each frame of a mouse drag.</summary>
    public bool ContactHeld { get; set; }

    /// <summary>
    /// How long the frame took, seconds: the overlay sets it each frame of a mouse drag, whose elbows and knees then go to a new side over a few
    /// frames (<see cref="LimbEase"/>). Null for a tool's steps and a drag that has to end at once, which send the pose as solved.
    /// </summary>
    public float? FrameSeconds { get; set; }

    /// <summary>What the last hand-contact solve did, for the Bridge tool; null before the first.</summary>
    public HandContactResult? LastContact { get; private set; }

    /// <summary>The bodies' build the drag under way waits for, null when none began.</summary>
    public Task<SurfaceBuild>? ContactBuild => contactBuild;

    /// <summary>Whether the gesture's hand contact is on: always for Place on body, else as the box (switched by <see cref="ContactHeld"/>) has it.</summary>
    private bool ContactOn => contactPlaced || Holds.ContactFor(ContactHeld);

    /// <summary>
    /// The drag's contact when it is on (<see cref="ContactOn"/>) and the bodies are read; the build begins the first time it is on. Null
    /// otherwise: the drag is the plain one.
    /// </summary>
    private HandContactDrag? ContactNow()
    {
        if (contactDrag == null || !ContactOn)
            return null;
        if (contactBuild == null)
            BeginContactBuild();
        contactDrag.Surface ??= ContactBase();
        contactDrag.Fit = Holds.Fit;
        return contactBase != null ? contactDrag : null;
    }

    /// <summary>The bodies read for the drag, seen from where the posed actor stood when the read began (before a gaze's turn); null until they are.</summary>
    private ContactSurface? ContactBase()
    {
        if (contactBase == null && contactBuild is { IsCompletedSuccessfully: true } built)
            contactBase = new ContactSurface(built.Result.Surface, contactWorld);
        return contactBase;
    }

    // ---- Whole arm against the body surface ----

    /// <summary>
    /// What the last whole-arm drag kept its arm out of and why: "surface", or "capsules: " and the reason (the bodies being read, a one-step move);
    /// null before the first.
    /// </summary>
    public string? ArmObstacleState { get; private set; }

    /// <summary>
    /// The body a whole-arm drag keeps its arm out of now: the bodies' surface following the bones the solve turns (<see cref="PosedSurface"/>)
    /// once their read has landed, made then and kept for the rest of the drag; null for the chain's capsules until then and when the read failed or
    /// found nothing. The surface is the drawn bodies while the solve poses the built bones: where a gaze or Customize+ draws them elsewhere, the arm is
    /// held against it as drawn too (<see cref="Ape.Posing.DrawnPose"/>).
    /// </summary>
    private IArmObstacle? ArmObstacle(IkDrag drag)
    {
        if (gesture is not { Key.Partial: 0 } began || began.Partial.Description is not { } skeleton)
            return null;
        // A one-step move is solved and sent within the call that begins it: no cut, so it never depends on whether one has landed.
        if (armOneShot)
            return Capsules("a one-step move");
        if (armSurface == null)
        {
            if (ContactBase() is not { } bodies)
                return contactBuild is { IsCompleted: false }
                    ? Capsules("reading the bodies")
                    : Capsules(contactBuild == null ? "no bodies read" : "the bodies couldn't be read", ArmRoughly);
            if (bodies.Surface.TriangleCount == 0)
                return Capsules("no body surface near the arm");
            // Cut into parts off the framework thread (tens of milliseconds on full bodies), from copies.
            var (start, turned, actor, bones, drawn) = (began.Start.ToArray(), drag.Touches.ToArray(), ActorIndex, BodyBones(bodies, skeleton), drawing);
            armSurface = Task.Run(() => new PosedSurface(bodies, skeleton, start, turned, actor, name => bones.GetValueOrDefault(name, -1), drawn: drawn));
        }
        if (armSurface.IsFaulted && ArmObstacleState != "capsules: the surface couldn't be cut into parts")
            session.Log.Debug(armSurface.Exception, "A whole arm couldn't cut the body surface into parts.");
        if (!armSurface.IsCompletedSuccessfully)
            return armSurface.IsCompleted ? Capsules("the surface couldn't be cut into parts", ArmRoughly) : Capsules("fitting the surface to the bones");
        ArmObstacleState = "surface";
        return armSurface.Result;
    }

    /// <summary>A whole-arm drag's cut of the body surface into parts, begun now if its bodies are read (Bridge rounds wait on it); null for none.</summary>
    public Task<PosedSurface>? ArmSurfaceCut()
    {
        if (ikDrag is { Moves: IkMove.ArmReach } drag)
            ArmObstacle(drag);
        return armSurface;
    }

    private const string ArmRoughly = "Whole arm keeps out of bodies only roughly here, because they couldn't be read.";

    /// <param name="problem">What the window says; null while there is only something to wait for.</param>
    private IArmObstacle? Capsules(string why, string? problem = null)
    {
        ArmObstacleState = $"capsules: {why}";
        KeepOutProblem = KeepOut ? problem : null;
        return null;
    }

    // ---- Limbs kept out of bodies ----

    /// <summary>
    /// What the last drag of a leg or an arm kept its limbs out of: "surface", or "off: " and why nothing (yet, while the bodies are read); null
    /// before the first, for a drag that has no limb to keep out, and with the box off.
    /// </summary>
    public string? GuardState { get; private set; }

    /// <summary>
    /// Why the box couldn't do its work in the last drag, for the window; null when it did, when it only waited for the bodies, with the box off, and
    /// once another actor or bone is picked.
    /// </summary>
    public string? KeepOutProblem { get; private set; }

    // The actor, slot and bone the last drag was of, which the two are about.
    private (int Actor, SkeletonSlot Slot, string? Bone) guardFor;

    private void ForgetGuardState() => (GuardState, KeepOutProblem) = (null, null);

    /// <summary>How far each kept-out limb swung in the last send, degrees; empty when none was kept out.</summary>
    public IReadOnlyList<float> LastSwings { get; private set; } = [];

    /// <summary>
    /// What keeps the drag's limbs out of bodies now (<see cref="LimbGuard"/>), made once their read has landed and kept for the rest of the drag;
    /// null until then, when the read failed or found nothing, and with the box off: the drag is the plain one.
    /// </summary>
    private LimbGuard? GuardNow()
    {
        if (guardEnds.IsEmpty || !KeepOut || ikDrag is not { } drag || gesture is not { } began || began.Partial.Description is not { } skeleton)
            return null;
        if (limbGuard == null)
        {
            if (ContactBase() is not { } bodies)
                return contactBuild is { IsCompleted: false }
                    ? Unguarded("reading the bodies")
                    : Unguarded(contactBuild == null ? "no bodies read" : "the bodies couldn't be read", "The last drag wasn't kept out of bodies, because they couldn't be read.");
            if (bodies.Surface.TriangleCount == 0)
                return Unguarded("no body surface near the limb", "The last drag wasn't kept out of bodies, because none was found near it.");
            var (start, drawn, twin, ends, actor, bones) = (began.Start.ToArray(), drawing, twinDrag, guardEnds, ActorIndex, BodyBones(bodies, skeleton));
            var person = contactBuild!.Result.Bodies.FirstOrDefault(body => body.Actor == actor)?.Person;
            limbGuard = Task.Run(() => new LimbGuard(bodies, skeleton, start, drag, twin, ends, actor, name => bones.GetValueOrDefault(name, -1), person?.Shape(), drawn));
        }
        if (limbGuard.IsFaulted && GuardState != "off: the surface couldn't be cut into parts")
            session.Log.Debug(limbGuard.Exception, "A limb couldn't cut the body surface into parts.");
        if (!limbGuard.IsCompletedSuccessfully)
            return limbGuard.IsCompleted
                ? Unguarded("the surface couldn't be cut into parts", "The last drag wasn't kept out of bodies, because they couldn't be measured.")
                : Unguarded("fitting the surface to the bones");
        (GuardState, KeepOutProblem) = ("surface", null);
        return limbGuard.Result;
    }

    /// <param name="problem">What the window says; null while there is only something to wait for.</param>
    private LimbGuard? Unguarded(string why, string? problem = null)
    {
        (GuardState, KeepOutProblem) = ($"off: {why}", problem);
        return null;
    }

    /// <summary>The drag's <see cref="LimbGuard"/> being made, begun now if its bodies are read (Bridge rounds wait on it); null for none.</summary>
    public Task? GuardCut()
    {
        GuardNow();
        return limbGuard;
    }

    /// <summary>The hands and feet the drag that began keeps out (<see cref="LimbGuard.Ends"/>), none with the box off.</summary>
    private ImmutableArray<int> GuardEnds()
    {
        if (!KeepOut || Slot != SkeletonSlot.Body || ikDrag is not { } drag || gesture is not { Key.Partial: 0 } began || began.Partial.Description is not { } skeleton)
            return [];
        var ends = LimbGuard.Ends(skeleton, drag, twinDrag, LockedIn(Slot, 0, skeleton));
        if (ends.IsEmpty)
        {
            if (!drag.Guarded.IsEmpty)
                Unguarded("the wrist's helper bone is locked", "The last drag wasn't kept out of bodies, because the wrist bone is locked.");
            return [];
        }
        return ends;
    }

    /// <summary>
    /// Where the bones of the body gesture that began are drawn, read now, while the drawn pose is the start's, so that what a drag holds against the bodies
    /// is held where it is seen; null when that is where they are built, or the pose isn't drawn.
    /// </summary>
    private Ape.Posing.DrawnPose? Drawing()
    {
        if (Slot != SkeletonSlot.Body || gesture is not { Key.Partial: 0 } began || began.Partial.Description is not { } skeleton ||
            Live()?.Partial(0) is not { } drawn || drawn.Length != began.Start.Length)
            return null;
        return Ape.Posing.DrawnPose.For(skeleton, began.Start, drawn, Gazed(began)?.Shown ?? []);
    }

    /// <summary>The gesture's start as a gaze shows it; null when none turned it.</summary>
    private GazeView? Gazed(PoseGesture began) =>
        session.Captures.Latest(began.Key) is { GazeTurned: true } gazed ? GazeView.Of(began.Partial, gazed, began.StartOffsets) : null;

    /// <summary>The surface's bones by name to their index in the body skeleton (<see cref="BodyBoneOf"/>), resolved here as that reads the live partials.</summary>
    private Dictionary<string, int> BodyBones(ContactSurface bodies, SkeletonDescription skeleton)
    {
        var boneOf = BodyBoneOf(skeleton);
        var bones = new Dictionary<string, int>();
        for (var n = 0; n < bodies.Surface.BoneCount; n++)
            bones.TryAdd(bodies.Surface.BoneName(n), boneOf(bodies.Surface.BoneName(n)));
        return bones;
    }

    /// <summary>A surface bone's name to its index in the body skeleton: its own, or for a face's or hair's bone the body bone its partial hangs from; -1 for none.</summary>
    private Func<string, int> BodyBoneOf(SkeletonDescription skeleton)
    {
        var index = MotionMath.Index(skeleton);
        var partials = Actor?.Body.Model.Partials ?? [];
        return name =>
        {
            if (index.TryGetValue(name, out var own))
                return own;
            foreach (var partial in partials)
                if (partial?.Find(name) is { } bone)
                {
                    for (var up = bone.Parent; up != null; up = up.Parent)
                        if (up.PartialIndex == 0 && index.TryGetValue(up.Name, out var body))
                            return body;
                    return -1;
                }
            return -1;
        };
    }

    /// <summary>The contact state a send would run with now: on with the bodies read, and the Fit (Natural when off, which doesn't matter then).</summary>
    private (bool On, ContactFit Fit) ContactState() => ContactNow() != null ? (true, Holds.Fit) : (false, ContactFit.Natural);

    /// <summary>
    /// Sends the gizmo drag's last change again when the contact state changed since it was sent (Alt pressed or let go, the box or the Fit
    /// changed, or the bodies came in) without the mouse moving, a whole arm's when the bodies came in after it was solved against the
    /// capsules, a limb's when what keeps it out came in or its box changed, and while an elbow or a knee is still on its way to a new side
    /// (<see cref="LimbEase"/>) or a hand to a body or off it (<see cref="HandContactResult.Going"/>). The overlay calls it each frame of a drag; the release (<see cref="LetGo"/>) calls it first.
    /// </summary>
    public void ContactCheck()
    {
        if (Drag == null || lastChange is not { Moves: true } change || !Editing)
            return;
        if (contactDrag != null && contactSent != ContactState() || ikDrag is { Moves: IkMove.ArmReach, Last.Obstacle: "capsules" } arm && ArmObstacle(arm) != null ||
            guardSent != (GuardNow() != null) || limbEase is { Behind: true } ||
            FrameSeconds != null && contactSent is { On: true } && contactDrag?.Last is { Going: true })
            Send(change);
    }

    /// <summary>How far the drawn palm lay from the built one at the drag's start, model space, a gaze's turn aside; null without contact.</summary>
    public Vector3? ContactDrawnOffset => contactDrag != null && gesture is { } began ? contactDrag.Shift(began.Start) : null;

    /// <summary>A body gaze's turn of the chest the arm hangs from (<see cref="HandContactDrag.Gazed"/>), identity without one.</summary>
    private static Matrix4x4 ContactGaze(GazeView? view, PartialSkeleton partial) =>
        view != null && partial.IndexOf(GazeRig.Back) is var chest and >= 0 && chest < view.Built.Length
            ? HandContactDrag.Gazed(view.Built[chest], view.Shown[chest])
            : Matrix4x4.Identity;

    /// <summary>
    /// Reads the bodies near the dragged shoulder (<see cref="ContactRadius"/>, <see cref="BodiesNear"/>) for hand contact, a whole arm and a limb kept
    /// out of bodies alike; for a dragged foot or the hips, those near the leg's root or the hips. Read once per drag, never again while it lasts.
    /// </summary>
    private void BeginContactBuild()
    {
        if (contactBuild != null || Live() is not { } shown || shown.Partial(0) is not { } body)
            return;
        contactWorld = PoseGizmo.World(shown.Position, shown.Rotation, shown.Scale);
        if (DraggedArm() is not { } arm)
        {
            // The whole body: each limb leaves its own bones out of what it keeps out of (LimbGuard).
            if (!guardEnds.IsEmpty && ikDrag is { } drag && gesture?.Partial.Description is { } skeleton &&
                (drag.Moves == IkMove.Hips ? primaryIndex : PinSolver.Limb(skeleton, skeleton.Bones[primaryIndex].Name).Chain.Root) is var from && from < body.Length)
                contactBuild = BodiesNear([], Vector3.Transform(body[from].Position, contactWorld), ContactRadius).Build;
            return;
        }
        if (arm.Upper >= body.Length)
            return;
        // With a mirror mode on, the twin arm follows the drag: it isn't where it was read, so it is left out too.
        var mirrored = PrimaryBone is { } bone && MirrorModeOf(bone) != MirrorMode.None;
        contactBuild = BodiesNear(arm.Side, Vector3.Transform(body[arm.Upper].Position, contactWorld), ContactRadius, mirrored).Build;
    }

    /// <summary>The dragged hand's side and upper arm: the contact's palm, else a whole-arm reach's chain; null for neither.</summary>
    private (MotionSide Side, int Upper)? DraggedArm()
    {
        if (contactDrag != null)
            return (contactDrag.Palm.Side, contactDrag.Palm.Upper);
        if (ikDrag?.Arm is { } arm && gesture?.Partial.Description is { } skeleton)
            return (skeleton.Bones[arm.Hand].Name == PinChains.HandL ? MotionSide.Left : MotionSide.Right, arm.Upper);
        return null;
    }

    /// <summary>
    /// Reads the bodies within <paramref name="radius"/> world metres of the hand's <paramref name="shoulder"/> (world), on the thread pool after a
    /// copy here: the posed actor without that <paramref name="side"/>'s arm (<c>j_ude_a</c> and every bone below it, fingers and the arm's helpers
    /// included, and the shoulder pad <c>n_hkata</c> with its child bones), and every other tracked actor whose chest is within the radius and
    /// 0.8 m more. The build, and the actors asked for.
    /// </summary>
    private (Task<SurfaceBuild> Build, List<int> Actors) BodiesNear(MotionSide side, Vector3 shoulder, float radius, bool bothArms = false)
    {
        string[] suffixes = bothArms ? ["_l", "_r"] : [side == MotionSide.Left ? "_l" : "_r"];
        return BodiesNear(suffixes.SelectMany(suffix => new[] { "j_ude_a" + suffix, "n_hkata" + suffix }), shoulder, radius);
    }

    /// <summary>The bodies near <paramref name="centre"/> (world), the posed actor without the bones <paramref name="without"/> and those below them.</summary>
    private (Task<SurfaceBuild> Build, List<int> Actors) BodiesNear(IEnumerable<string> without, Vector3 centre, float radius)
    {
        var requests = new List<SurfaceRequest> { new(ActorIndex, session.Surfaces.WithBonesBelow(ActorIndex, without)) };
        foreach (var other in session.Tracker.Actors)
            if (other.ObjectIndex != ActorIndex && session.Surfaces.BoneWorld(other.ObjectIndex, "j_sebo_c") is { } chest &&
                Vector3.Distance(chest, centre) <= radius + .8f)
                requests.Add(new SurfaceRequest(other.ObjectIndex, new HashSet<string>()));
        List<int> actors = [.. requests.Select(request => request.ObjectIndex)];
        try
        {
            return (session.Surfaces.BuildAsync(requests, centre, radius, outerLayer: true), actors);
        }
        catch (Exception e)
        {
            return (Task.FromException<SurfaceBuild>(e), actors);
        }
    }

    /// <summary>
    /// The release of a drag with contact on: the full solve of its last change, sent into the same gesture. The status line to show after, or
    /// null: out of reach, or the bodies weren't read yet.
    /// </summary>
    private string? SettleContact()
    {
        if (contactDrag == null || !ContactOn || lastChange is not { Moves: true } change || !Editing)
            return null;
        if (ContactNow() == null)
            return contactBuild is { IsFaulted: true } or { IsCanceled: true }
                ? $"{gestureName}: done. Hand contact couldn't read the bodies."
                : $"{gestureName}: done. Hand contact wasn't ready yet.";
        Send(change);
        return LastContact is { Full: true, OutOfReach: true } ? ContactDrags.OutOfReach : null;
    }

    private void Finish()
    {
        if (Editing)
            LastGesture = session.Gestures.End() ? $"{gestureName}: done." : $"{gestureName}: nothing changed.";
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
        twinDrag = null;
        twinIndex = -1;
        twinMode = null;
        twinLocked = null;
        contactDrag = null;
        contactBuild = null;
        contactBase = null;
        contactSent = null;
        contactPlaced = false;
        armSurface = null;
        armOneShot = false;
        guardEnds = [];
        drawing = null;
        limbGuard = null;
        guardSent = false;
        limbEase = null;
        releaseEase = null;
        shownLast = shownNext = null;
        goal = default;
        releaseNote = null;
        Settling = false;
        FrameSeconds = null;
        lastChange = null;
        ContactHeld = false;
        Drag = null;
        BallDragging = false;
        FieldEditing = false;
        ExpressionDragging = false;
        expressionSet = null;
        expressionLocked = null;
    }

    // ---- Gizmo ----

    /// <summary>
    /// A gizmo drag begins from the gizmo's matrix <paramref name="start"/> (model space). The operation is fixed for the gesture.
    /// With IK a move drags the chain where possible and a turn solves the joints as the ball does. A hand's IK move settles its palm on a body near it
    /// while the Hand contact box (switched by <see cref="ContactHeld"/>) is on, unless <paramref name="contact"/> is false (Reach to's one-step move):
    /// the bodies are read from the drag's start, and nothing settles until they are.
    /// </summary>
    public bool GizmoBegin(Matrix4x4 start, DragSource source, GizmoOperation operation = GizmoOperation.Translate, bool contact = true)
    {
        var ik = Choice;
        if (Drag != null || !Start("Gizmo", ik.Drags && operation is GizmoOperation.Translate or GizmoOperation.Universal,
                ik.Ik && operation is GizmoOperation.Rotate or GizmoOperation.Universal))
            return false;
        dragStart = start;
        dragAt = start;
        dragOperation = operation;
        Drag = source;
        drawing = contact && ikDrag is { Moves: not IkMove.None } ? Drawing() : null;
        contactDrag = contact ? NewContact(ik) : null;
        LastContact = null;
        armOneShot = !contact;
        LastSwings = [];
        ForgetGuardState();
        guardFor = (ActorIndex, Slot, PrimaryBone?.Name);
        guardEnds = contact ? GuardEnds() : [];
        var eased = !guardEnds.IsEmpty ? guardEnds : contact && ikDrag is { Arm: { } arm } ? [arm.Hand] : [];
        limbEase = !eased.IsEmpty && gesture is { Partial.Description: { } skeleton } begun ? new LimbEase(skeleton, begun.Start.ToArray(), eased, drawing) : null;
        // A whole arm and a limb kept out of bodies read them too, to keep out of their surface once read; not for a one-step move (Reach to),
        // which is over before they could be.
        if (contactDrag != null && Holds.ContactFor(ContactHeld) || !guardEnds.IsEmpty ||
            contact && ikDrag is { Moves: IkMove.ArmReach })
            BeginContactBuild();
        return true;
    }

    /// <summary>
    /// The gesture's hand contact (<see cref="ContactDrags.For"/>) when <paramref name="ik"/> lets a hand's IK move on the body settle, with the
    /// posed actor as its own and where the hand is drawn (<see cref="Drawing"/>); null otherwise.
    /// </summary>
    private HandContactDrag? NewContact(IkChoice ik)
    {
        if (!ik.Contacts || Slot != SkeletonSlot.Body || ikDrag is not { Moves: IkMove.Reach or IkMove.ArmReach } drag || gesture is not { Key.Partial: 0 } began ||
            began.Partial.Description is not { } skeleton || ContactDrags.For(skeleton, primaryIndex, drag, LockedIn(Slot, 0, skeleton)) is not { } contact)
            return null;
        contact.OwnActor = ActorIndex;
        if ((drawing ??= Drawing()) is { } drawn)
            contact.Draw(drawn, ContactGaze(Gazed(began), began.Partial));
        return contact;
    }

    /// <summary>The gizmo is at <paramref name="now"/>: the change since the drag began, as the drag's operation makes it.</summary>
    public bool GizmoStep(Matrix4x4 now)
    {
        if (Drag == null)
            return false;
        dragAt = now;
        var operation = dragOperation;
        var change = PoseChange.Between(dragStart, now).Keep(
            operation is GizmoOperation.Rotate or GizmoOperation.Universal,
            operation is GizmoOperation.Translate or GizmoOperation.Universal,
            operation == GizmoOperation.Scale);
        lastChange = change;
        return Send(change);
    }

    /// <summary>
    /// The mouse let go of the drag; called each frame until it has ended. What it leaves behind is the drag's own last solve, with hand contact its
    /// full one (<see cref="LetGo"/>); while an elbow or a knee, or that hand, is still on its way there the drag stays open and only takes it on, so it
    /// never jumps and the way there is in the drag's own undo step.
    /// </summary>
    public void GizmoRelease()
    {
        if (Drag == null)
            return;
        var first = !Settling;
        Settling = true;
        if (first)
            LetGo();
        else
            Settle();
        if (!Behind)
            GizmoEnd();
    }

    /// <summary>
    /// The drag ends at once, let go of (<see cref="LetGo"/>) unless <see cref="GizmoRelease"/> has, what is still on its way put there.
    /// </summary>
    public void GizmoEnd()
    {
        if (Drag == null)
            return;
        if (!Settling)
            LetGo();
        FrameSeconds = null;
        if (Behind)
            Settle();
        var note = releaseNote;
        Finish();
        if (note != null)
            LastGesture = note;
    }

    /// <summary>
    /// The drag's last change sent once more where that changes something: a hand's contact in full, or as any frame does (<see cref="ContactCheck"/>),
    /// with a joint on its way. Never both: each send takes the joint on by a frame. One that
    /// fails is logged and the last pose sent stays.
    /// </summary>
    private void LetGo()
    {
        lettingGo = true;
        try
        {
            if (contactDrag != null && ContactOn)
                releaseNote = SettleContact();
            else
                ContactCheck();
        }
        catch (Exception e)
        {
            session.Log.Error(e, "Hand contact's solve on release failed; the drag keeps the last pose it sent.");
            releaseNote = $"{gestureName}: done. Hand contact failed, so the hand stays as it was shown.";
            (limbEase, releaseEase) = (null, null);
        }
        finally
        {
            lettingGo = false;
        }
    }

    /// <summary>The pose left behind sent once more, what is on its way a frame further on; the last pose sent stays when it is refused or fails.</summary>
    private void Settle()
    {
        try
        {
            if (Editing && session.Gestures.Update(pose => Shown(gesture!.Partial, pose)))
            {
                KeepShown();
                return;
            }
        }
        catch (Exception e)
        {
            session.Log.Error(e, "An elbow, a knee or a hand couldn't be put where the drag had it; the drag keeps the last pose it sent.");
        }
        (limbEase, releaseEase) = (null, null);
    }

    // ---- Reach to ----

    /// <summary>Reach to's gap, in metres (<see cref="BoneReach.Gap"/>); saved.</summary>
    public float ReachGap
    {
        get => BoneReach.Gap(config.ReachGap);
        set
        {
            var gap = BoneReach.Gap(value);
            Set(config.ReachGap != gap, () => config.ReachGap = gap);
        }
    }

    /// <summary>How far short of its aim the last reach left the bone, in metres in the world; null when it was refused.</summary>
    public float? LastReachMiss { get; private set; }

    /// <summary>
    /// Reach to: the active bone moved once onto <paramref name="bone"/> of <paramref name="target"/>'s body skeleton (any tracked actor, this one
    /// too) as the game shows it now, stopped <paramref name="gap"/> metres short on the line back towards the bone (<see cref="BoneReach.Aim"/>).
    /// The aim, taken into the posed slot's model space, goes through the gizmo's drag (<see cref="GizmoBegin"/>, <see cref="GizmoStep"/>,
    /// <see cref="GizmoEnd"/>) as the ray drop's hit does, so IK, Bend, Hold, Whole arm, mirror modes, locks and Customize+ behave as in a drag, and it is one
    /// undo step. Nothing follows the target afterwards. Refused, saying why (<see cref="BoneReach.Refusal"/>), while another edit is under way; an
    /// import's open preview is kept first, as its own undo step, by the drag's begin (<see cref="PoseGestures.Yield"/>), and the reach starts from
    /// the pose it shows. What it did, also in <see cref="LastGesture"/>; the miss in <see cref="LastReachMiss"/>.
    /// </summary>
    public string Reach(ActorId target, string bone, float gap)
    {
        const string name = "Reach to";
        LastReachMiss = null;
        if (session.Bones is not { } reader)
            return LastGesture = "The pose isn't ready yet. Try again.";
        var live = Live();
        var start = live != null && Drag == null ? GizmoMatrix() : null;
        var place = reader.Bone(target, bone);
        var facts = new ReachFacts(session.GPose.IsGPosing, OtherEdit, PrimaryBone?.Name, PrimaryLocked, start != null,
            target.ObjectIndex == ActorIndex && Actor?.Address == target.Address, Slot == SkeletonSlot.Body, reader.Tracked(target), bone,
            place is { } read && BoneLinkMath.Finite(read));
        if (BoneReach.Refusal(facts) is { } refused)
            return LastGesture = refused;
        var matrix = start!.Value;
        if (BoneReach.AimInModel(place!.Value.Position, matrix.Translation, PoseGizmo.World(live!.Position, live.Rotation, live.Scale), gap) is not { } aim)
            return LastGesture = "Can't reach the target: the actor's scale is invalid.";
        // Known limit: a whole arm keeps out of the body's capsules here, never its mesh surface (ArmObstacle). The one step is solved and sent
        // within this call, before the bodies could be read and cut into parts.
        if (!GizmoBegin(matrix, DragSource.Tool, contact: false))
            return LastGesture = "The pose isn't ready yet. Try again.";
        gestureName = name;
        // This gesture's own IK: LastIk still holds an earlier drag's when this one solves none.
        var drag = ikDrag;
        matrix.Translation = aim;
        var sent = GizmoStep(matrix);
        var miss = sent && drag is { Moves: not IkMove.None, Last: not null } && LastIk is { } solved ? solved.Miss : 0f;
        GizmoEnd();
        if (!sent)
            return LastGesture = "Couldn't move the bone: the pose changed. Try again.";
        LastReachMiss = BoneReach.WorldMiss(miss, live.Scale);
        return LastGesture = BoneReach.Result(LastReachMiss.Value);
    }

    /// <summary>
    /// Whether a hand let go is still on its way for what measures from the bone as it is drawn (a field, the ball): it is put there now, and this is true until the game draws it so.
    /// </summary>
    public bool Landing()
    {
        if (Settling)
        {
            GizmoEnd();
            landing = true;
        }
        return landing &= !session.Gestures.Shown;
    }

    // ---- Rotation ball ----

    /// <summary>The ball's frame in model space: the character's axes, or the primary bone's as the game shows it.</summary>
    public Quaternion BallFrame(MotionTransform primary) => BallAxes == GizmoAxes.Character ? Quaternion.Identity : primary.Rotation;

    public bool BallBegin()
    {
        if (BallDragging || PrimaryTransform() is not { } primary || !Start("Rotation ball", ikTurn: Choice.Ik))
            return false;
        ballTotal = Quaternion.Identity;
        ballBone = primary.Rotation;
        ballCharacter = BallAxes == GizmoAxes.Character;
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
        if (FieldEditing || PrimaryTransform() is not { } primary || !Start("Fields"))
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

    /// <summary>
    /// Whether a reset or an undo can run: no gesture or model change under way and an actor chosen. An import's preview doesn't stop
    /// them: it yields to them (<see cref="PoseGestures.Yield"/>).
    /// </summary>
    public bool CanChange => Actor != null && session.Gestures.Active == null && session.Gestures.Group is null or { Yields: true } && !ModelEditing;

    /// <summary>Whether another edit is under way, for one that begins at once and doesn't wait for it: a gesture or group that doesn't yield, or any drag, field or slider.</summary>
    private bool OtherEdit =>
        session.Gestures.Active != null || session.Gestures.Group is { Yields: false } || ModelEditing || Drag != null || BallDragging || FieldEditing || ExpressionDragging;

    /// <summary>Drops the selected bones' edits, one undo step.</summary>
    public int ResetBones()
    {
        if (!CanChange)
            return 0;
        var model = SlotModel!;
        var keys = new HashSet<BoneKey>();
        foreach (var name in Selection.Bones)
            if (model.FirstVisible(name) is { } bone)
                keys.Add(new BoneKey(ActorIndex, Slot, bone.PartialIndex, name));
        return Report("Reset bones", session.Gestures.Clear(ActorIndex, Locks.Except(keys.Contains), FaceIndex));
    }

    // The resets keep the locked bones' edits. The face bones they drop hold no expression weight after, in the same step (row 89).
    public int ResetFace() =>
        CanChange ? Report("Reset face", session.Gestures.Clear(ActorIndex, Locks.Except(PoseTargets.Face(Actor!.Body.Model)), FaceIndex)) : 0;

    /// <summary>Drops the body partial's edits (face and hair keep theirs).</summary>
    public int ResetBody() =>
        CanChange ? Report("Reset body", session.Gestures.Clear(ActorIndex, Locks.Except(PoseTargets.OnePartial(new PartialKey(ActorIndex, SkeletonSlot.Body, 0))), FaceIndex)) : 0;

    public int ResetAll() => CanChange ? Report("Reset all", session.Gestures.Clear(ActorIndex, Locks.Except(PoseTargets.WholeActor), FaceIndex)) : 0;

    /// <summary>The chosen actor's face partial (<see cref="ExpressionSliders.FacePartial"/>), whose bones hold the expression weights; null without one.</summary>
    private int? FaceIndex => Actor is { } actor ? ExpressionSliders.FacePartial(actor.Body.Model) : null;

    /// <summary>Whether the primary bone's partial has a reference pose to reset to.</summary>
    public bool CanResetToReference =>
        CanChange && PrimaryBone is { } bone && SlotModel?.Partial(bone.PartialIndex)?.Description != null;

    /// <summary>
    /// Puts the selected bones in the primary bone's partial at their reference local transforms, parents first: one gesture. On the face
    /// partial those bones hold no expression weight after, in the same step (row 89, Ktisis's face reference pose); their expression comes off
    /// first, so its scale, which the reset keeps, goes too.
    /// </summary>
    public bool ResetToReference()
    {
        if (!CanResetToReference || !Start("Reset to rest pose"))
            return false;
        var active = gesture!;
        var bones = gestureBones;
        var body = Actor!.Body;
        var zeroes = ExpressionSliders.ReferenceZeroes(active.Key, body.Model);
        var set = session.ExpressionData.Sets.GetValueOrDefault(body.RaceSexId);
        var weights = active.WeightsStart;
        var sent = session.Gestures.Update(pose =>
        {
            MotionTransform[]? target = zeroes ? ExpressionSliders.TakeOff(active.Partial, pose, set, body.Face, weights, bones.Contains) : pose;
            foreach (var bone in bones)
                if (target != null)
                    target = PoseTargets.AtRest(active.Partial, target, bone);
            return target;
        });
        if (!sent)
        {
            session.Gestures.Cancel();
            Forget();
            LastGesture = "Couldn't reset to the rest pose.";
            return false;
        }
        if (zeroes)
        {
            var names = bones.Select(bone => active.Partial.Bones[bone].Name).ToHashSet(StringComparer.Ordinal);
            session.Gestures.ExpressionsReplaced(ActorIndex, names.Contains);
        }
        Finish();
        return true;
    }

    // ---- Face expressions ----

    /// <summary>Why the chosen actor's expression sliders are off, or null (<see cref="ExpressionSliders.Refusal"/>, or the data couldn't be read).</summary>
    public string? ExpressionRefusal
    {
        get
        {
            if (Actor is not { } actor)
                return "No actor selected.";
            var data = session.ExpressionData;
            return data.Problem ?? ExpressionSliders.Refusal(actor.Body.IsHuman, actor.Body.RaceSexId, actor.Body.Model, data.Sets);
        }
    }

    /// <summary>The chosen actor's sliders, or null while they are off (<see cref="ExpressionRefusal"/>).</summary>
    public ExpressionSet? Expressions =>
        ExpressionRefusal == null && session.ExpressionData.Sets.TryGetValue(Actor!.Body.RaceSexId, out var set) ? set : null;

    /// <summary>The chosen actor's weights for the face it has now, by <see cref="ExpressionData.Ids"/>; 0 each without an actor.</summary>
    public float[] ExpressionWeights() =>
        Actor is { } actor ? session.Expressions.For(ActorIndex, actor.Body.RaceSexId, actor.Body.Face) : new float[ExpressionData.Ids.Length];

    /// <summary>Whether some face bone of the chosen actor holds an expression weight for the face it has now, under a slider at 0 too.</summary>
    public bool ExpressionsHeld =>
        Actor is { } actor && session.Expressions.Get(ActorIndex) is { SlidersAtZero: false } weights && weights.RaceSexId == actor.Body.RaceSexId && weights.Face == actor.Body.Face;

    /// <summary>The chosen actor's raw face byte, and the face Blink's bones come from (the first one when that byte isn't one of Blink's).</summary>
    public (byte Face, byte? Blink) ExpressionFace =>
        Actor is { } actor && Expressions is { } set
            ? (actor.Body.Face, set.Expressions[ExpressionData.IndexOf("BlinkL")].FaceKey(actor.Body.Face))
            : ((byte)0, null);

    /// <summary>
    /// A slider was taken: one gesture on the face partial begins, the weights now its start (Ktisis's <c>ApplyBlend</c> takes each move from them,
    /// p9-map ruling 2). False, saying why in <see cref="LastGesture"/>, while another edit is under way, the sliders are off or the face isn't copied yet.
    /// </summary>
    public bool ExpressionBegin()
    {
        if (ExpressionDragging || !StartPart(FaceIndex ?? -1, "Expression", ExpressionRefusal, "face"))
            return false;
        var body = Actor!.Body;
        expressionKey = gesture!.Key;
        expressionSet = session.ExpressionData.Sets[body.RaceSexId];
        expressionFace = body.Face;
        expressionTo = new float?[ExpressionData.Ids.Length];
        expressionLocked = LockedIn(SkeletonSlot.Body, gesture.Partial);
        ExpressionDragging = true;
        return true;
    }

    /// <summary>
    /// The sliders <paramref name="sliders"/> (indices in <see cref="ExpressionData.Ids"/>; a linked pair is both sides) are at <paramref name="weight"/>
    /// (0 to 1): every slider's move since the drag began is sent as one change, each of its bones from the weight it holds (so bones a reset
    /// or an import left at 0 catch up). Locked face bones keep their pose and their weight.
    /// </summary>
    public bool ExpressionMove(IReadOnlyList<int> sliders, float weight)
    {
        if (!ExpressionDragging || !Editing || expressionSet is not { } set)
        {
            Forget();
            return false;
        }
        if (!float.IsFinite(weight))
            return false;
        foreach (var slider in sliders)
            if ((uint)slider < (uint)expressionTo.Length)
                expressionTo[slider] = Math.Clamp(weight, 0, 1);
        return ExpressionSliders.Send(session.Gestures, session.Expressions, expressionKey, set, expressionFace, expressionTo, expressionLocked);
    }

    /// <summary>The slider was let go: the drag ends as one undo step, its weights with it.</summary>
    public void ExpressionEnd()
    {
        if (ExpressionDragging)
            Finish();
    }

    /// <summary>
    /// Every slider back to 0, each taking off its own delta (Ktisis's reset of the blends), from every unlocked bone that holds a weight, a slider
    /// that shows 0 included: one undo step. False when refused or no bone holds a weight.
    /// </summary>
    public bool ExpressionReset()
    {
        const string name = "Reset expressions";
        if (!CanChange || !ExpressionsHeld)
        {
            LastGesture = $"{name}: {(CanChange ? "every slider is at 0." : "finish the current edit first.")}";
            return false;
        }
        if (!ExpressionBegin())
            return false;
        gestureName = name;
        Array.Fill(expressionTo, (float?)0);
        if (!ExpressionSliders.Send(session.Gestures, session.Expressions, expressionKey, expressionSet!, expressionFace, expressionTo, expressionLocked))
        {
            session.Gestures.Cancel();
            Forget();
            LastGesture = $"{name}: couldn't apply, the face changed.";
            return false;
        }
        Finish();
        return true;
    }

    public bool Undo()
    {
        if (Settling)
            GizmoEnd();
        if (!CanChange || !session.Gestures.Undo(ActorIndex))
            return false;
        LastGesture = PoseGestures.UndoneText([.. session.Gestures.ChangedSince.Select(session.Tracker.Find).OfType<ActorPose>().Select(session.ShownName)]);
        return true;
    }

    public bool Redo() => CanChange && Report(session.Gestures.Redo(ActorIndex), "Redone.");

    public int UndoCount => ActorIndex >= 0 ? session.History.UndoCount(ActorIndex) : 0;

    public int RedoCount => ActorIndex >= 0 ? session.History.RedoCount(ActorIndex) : 0;

    // ---- Model transform ----

    /// <summary>
    /// The actor's model transform: its override, else the original waiting to be written back (an override taken away this frame, by a
    /// cancelled preview or an undo, before the session's tick puts it back in the game), else where the game has it; null when it can't be read.
    /// </summary>
    public ActorTransform? ModelNow() =>
        Actor == null ? null : session.Transforms.Get(ActorIndex) is { } pose ? pose.Value : session.Transforms.Waiting(ActorIndex) ?? session.Models.Read(Actor);

    /// <summary>Whether the actor has a model transform of Instant Pose's.</summary>
    public bool ModelSet => ActorIndex >= 0 && session.Transforms.Get(ActorIndex) != null;

    /// <summary>The actor's model fields were taken: what they change is one undo step when they are let go (<see cref="ModelEnd"/>).</summary>
    public bool ModelBegin()
    {
        // A bone field still being typed in ends first, as its own undo step.
        if (FieldEditing)
            FieldEnd();
        if (Settling)
            GizmoEnd();
        // An import's preview is kept as its own undo step first: the change's mustn't land inside it.
        if (ModelEditing || !CanChange || !session.GPose.IsGPosing || !session.Gestures.Yield())
            return false;
        modelBefore = session.Transforms.Get(ActorIndex);
        ModelEditing = true;
        return true;
    }

    /// <summary>Sets the actor's model transform to <paramref name="value"/> (Brio's <c>ModelPosingCapability.Transform</c>). False when refused.</summary>
    public bool ModelChange(ActorTransform value) => ModelEditing && Actor != null && session.Models.Set(Actor, value);

    /// <summary>Ends a model change: one undo step when it changed anything.</summary>
    public void ModelEnd()
    {
        if (!ModelEditing)
            return;
        ModelEditing = false;
        var after = session.Transforms.Get(ActorIndex);
        if (ActorTransforms.SameValue(after, modelBefore))
        {
            LastGesture = "Actor: nothing changed.";
            return;
        }
        session.History.PushModel(ActorIndex, modelBefore, after);
        LastGesture = "Actor moved.";
    }

    /// <summary>Puts the actor back where the game had it before its first model change (Brio's <c>ResetTransform</c>), one undo step.</summary>
    public bool ModelReset()
    {
        // An import's preview is kept as its own undo step first, with any transform it set: the step records the transform from after it.
        if (!CanChange || session.Transforms.Get(ActorIndex) == null || !session.Gestures.Yield() || session.Transforms.Get(ActorIndex) is not { } before)
            return false;
        session.Transforms.Reset(ActorIndex);
        session.History.PushModel(ActorIndex, before, null);
        LastGesture = "Actor transform reset.";
        return true;
    }

    /// <summary>Why a whole-actor move from the actor list can't run now, or null: GPose, and no gesture, group or field change under way.</summary>
    public string? ModelBlocked =>
        !session.GPose.IsGPosing ? "Enter GPose first." :
        ModelEditing || FieldEditing || session.Gestures.Active != null || session.Gestures.Group is not (null or { Yields: true }) ? "Finish the current edit first." : null;

    /// <summary>
    /// Moves any tracked actor's model transform from where it shows now to <paramref name="move"/>'s result, as one undo step on that actor,
    /// as the Actor section's fields do for the chosen one (the actor list's Move to camera, Brio's <c>ActorLifetimeCapability.MoveToCamera</c>).
    /// Why not, or null.
    /// </summary>
    public string? ModelMove(int objectIndex, Func<ActorTransform, ActorTransform> move, string name)
    {
        if (ModelBlocked is { } blocked)
            return blocked;
        if (session.Tracker.Find(objectIndex) is not { } actor)
            return "That actor is gone.";
        // An import's preview is kept as its own undo step first: this step mustn't land inside it.
        if (!session.Gestures.Yield())
            return "Finish the current edit first.";
        var before = session.Transforms.Get(objectIndex);
        if ((before?.Value ?? session.Transforms.Waiting(objectIndex) ?? session.Models.Read(actor)) is not { } now)
            return "Can't read the actor's position right now.";
        if (!session.Models.Set(actor, move(now)))
            return "Couldn't move the actor: invalid position, or its model changed.";
        Pushed(objectIndex, before, name);
        return null;
    }

    /// <summary>
    /// Gets ready for a whole-actor change made outside the model fields (Move to you): why it can't run now (<see cref="ModelBlocked"/>), or
    /// null with an import's preview ended (kept as its own undo step), so the preview can't take back what comes next.
    /// </summary>
    public string? ModelYield() => ModelBlocked ?? (session.Gestures.Yield() ? null : "Finish the current edit first.");

    /// <summary>
    /// The game was given the actor's new place (Move to you, after <see cref="ModelYield"/>): an override of Instant Pose's on it goes there
    /// too, its scale kept, as one undo step (<see cref="ActorTransforms.Place"/>), so it doesn't put the actor back where it was. Nothing
    /// without an override.
    /// </summary>
    public void ModelPlace(int objectIndex, Vector3 position, Quaternion rotation, string name)
    {
        if (ModelBlocked != null)
            return;
        var before = session.Transforms.Get(objectIndex);
        if (before != null && session.Transforms.Place(objectIndex, position, rotation))
            Pushed(objectIndex, before, name);
    }

    /// <summary>An undo step for a whole-actor move when it changed anything.</summary>
    private void Pushed(int objectIndex, ModelPose? before, string name)
    {
        var after = session.Transforms.Get(objectIndex);
        if (ActorTransforms.SameValue(after, before))
        {
            LastGesture = $"{name}: nothing changed.";
            return;
        }
        session.History.PushModel(objectIndex, before, after);
        LastGesture = $"{name}: done.";
    }

    // ---- Hotkeys ----

    /// <summary>The hotkey table (saved in the configuration).</summary>
    public IReadOnlyDictionary<HotkeyAction, HotkeyBinding> HotkeyTable => config.Hotkeys;

    public HotkeyBinding HotkeyOf(HotkeyAction action) => Hotkeys.Of(config.Hotkeys, action);

    /// <summary>The cutscene's game side, which its keys run through (<see cref="Run"/> for the Bridge's press), once the posing core has started.</summary>
    public CutsceneKeys? Cutscene { get; set; }

    /// <summary>Redraws the picked actors or the posed one (<see cref="ActorRoster.RedrawPicked"/>), once the actor list is there.</summary>
    public Func<(int Done, string? Problem)>? RedrawActors { get; set; }

    /// <summary>Binds an action (<see cref="HotkeyBinding.None"/> unbinds it), saved.</summary>
    public void SetHotkey(HotkeyAction action, HotkeyBinding binding)
    {
        config.Hotkeys[action] = binding;
        save();
    }

    /// <summary>
    /// Runs a hotkey's action, as its key does and the Bridge tool's press: the one dispatcher. What it did, for the Bridge tool.
    /// </summary>
    public string Run(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.Undo:
                return Undo() ? "Undone." : Refused(CanChange || Actor == null ? "Nothing to undo." : Unfinished);
            case HotkeyAction.Redo:
            case HotkeyAction.RedoAlternate:
                return Redo() ? "Redone." : Refused(CanChange || Actor == null ? "Nothing to redo." : Unfinished);
            case HotkeyAction.GizmoTranslate:
            case HotkeyAction.GizmoRotate:
            case HotkeyAction.GizmoScale:
            case HotkeyAction.GizmoUniversal:
                return "This shortcut is retired. Use ToggleGizmoMode.";
            case HotkeyAction.ToggleGizmoMode:
                if (!CanSwitchGizmo)
                    return Refused(Unfinished);
                GizmoMode = BoneOverlayModes.NextGizmo(GizmoMode);
                return GizmoMode == GizmoOperation.Rotate ? "Rotate gizmo." : "Move gizmo.";
            case HotkeyAction.ToggleAxes:
                Axes = Axes == GizmoAxes.Bone ? GizmoAxes.Character : GizmoAxes.Bone;
                return Axes == GizmoAxes.Character ? "Gizmo: actor axes." : "Gizmo: bone axes.";
            case HotkeyAction.ToggleBallAxes:
                BallAxes = BallAxes == GizmoAxes.Bone ? GizmoAxes.Character : GizmoAxes.Bone;
                return BallAxes == GizmoAxes.Character ? "Ball: actor axes." : "Ball: bone axes.";
            case HotkeyAction.ToggleOverlay:
                if (OverlayMode != BoneOverlayMode.Off)
                {
                    overlayShown = OverlayMode;
                    OverlayMode = BoneOverlayMode.Off;
                }
                else
                    OverlayMode = overlayShown;
                return $"Overlay {OverlayMode}.";
            case HotkeyAction.ToggleIk:
                Ik = !Ik;
                return $"IK {(Ik ? "on" : "off")}.";
            case HotkeyAction.CycleMirrorMode:
                return CycleMirrorMode() ? $"Mirror mode {MirrorModeOf(PrimaryBone!)}." : Refused(PrimaryBone == null ? NoBone : "The active bone has no matching bone.");
            case HotkeyAction.ClearSelection:
                ClearSelection();
                return "Cleared.";
            case HotkeyAction.SelectParent:
                return SelectParent() ? $"Selected {Selection.Primary}." : Refused(PrimaryBone == null ? NoBone : "The active bone has no visible parent.");
            case HotkeyAction.CameraNext:
            case HotkeyAction.CameraPrevious:
                return Refused(session.Cameras.Cycle(action == HotkeyAction.CameraNext ? 1 : -1)) ?? $"Camera {session.Cameras.Current.Name}.";
            case HotkeyAction.CameraUndo:
                return Refused(session.Cameras.Undo()) ?? $"Camera {session.Cameras.Current.Name}: undone.";
            case HotkeyAction.CameraRedo:
                return Refused(session.Cameras.Redo()) ?? $"Camera {session.Cameras.Current.Name}: redone.";
            case HotkeyAction.SceneUndo:
            case HotkeyAction.SceneRedo:
                var undo = action == HotkeyAction.SceneUndo;
                var (done, problem) = undo ? session.SceneHistory.Undo() : session.SceneHistory.Redo();
                return done ? $"Scene: {(undo ? "undone" : "redone")}.{(problem != null ? $" {problem}" : "")}" : problem!;
            case HotkeyAction.CutscenePlayStop:
            case HotkeyAction.CutsceneStop:
                return Cutscene?.Run(action) ?? "The cutscene keys aren't there yet.";
            case HotkeyAction.RedrawActors:
                var (redrawn, notRedrawn) = RedrawActors?.Invoke() ?? (0, "The actor list isn't there yet.");
                return Refused(notRedrawn) ?? $"Redrawing {redrawn}.";
            default:
                return Hotkeys.IsFlight(action) ? "A free camera key is held while it flies, not pressed (instantpose_camera fly runs its step)." : "Unknown action.";
        }
    }

    private const string Unfinished = "Finish the current edit first.";
    private const string NoBone = "Select a bone first.";

    /// <summary>Why a hotkey did nothing, on the window's status line too; null (it ran) changes nothing.</summary>
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(why))]
    private string? Refused(string? why)
    {
        if (why != null)
            LastGesture = why;
        return why;
    }

    /// <summary>The camera undo steps kept per camera (0 to <see cref="CameraHistory.MaxLimit"/>), apart from the pose's; saved.</summary>
    public int CameraUndoSize
    {
        get => Math.Clamp(config.CameraUndoSize, 0, CameraHistory.MaxLimit);
        set
        {
            var size = Math.Clamp(value, 0, CameraHistory.MaxLimit);
            Set(config.CameraUndoSize != size, () => config.CameraUndoSize = size);
        }
    }

    // ---- Dot offsets ----

    public bool UseDotOffsets
    {
        get => config.UseOverlayOffset;
        set => Set(config.UseOverlayOffset != value, () => config.UseOverlayOffset = value);
    }

    /// <summary>The dot offsets by bone name (saved in the configuration).</summary>
    public IReadOnlyDictionary<string, Vector3> DotOffsetTable => config.BoneOverlayOffsets;

    /// <summary>The bone's dot offset in its own axes, zero when none or offsets are off.</summary>
    public Vector3 DotOffset(string bone) => DotOffsets.For(config.BoneOverlayOffsets, config.UseOverlayOffset, bone);

    /// <summary>Sets a bone's dot offset (saved unless <paramref name="persist"/> is false, as during a drag); null removes it. False for an empty name or a value that isn't finite.</summary>
    public bool SetDotOffset(string bone, Vector3? offset, bool persist = true)
    {
        bone = bone.Trim();
        if (bone.Length == 0 || offset is { } value && !(float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z)))
            return false;
        if (offset is { } set)
            config.BoneOverlayOffsets[bone] = set;
        else if (!config.BoneOverlayOffsets.Remove(bone))
            return false;
        if (persist)
            save();
        return true;
    }

    private int Report(string name, int removed)
    {
        LastGesture = removed > 0 ? $"{name}: {removed} {(removed == 1 ? "edit" : "edits")} removed." : $"{name}: nothing to reset.";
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
