using System.Collections.Immutable;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace InstantPose.Posing.Contact;

/// <summary>How close a settled palm rests on a body: the Fit setting beside the Hand contact box.</summary>
internal enum ContactFit : byte
{
    Loose,
    Natural,
    Snug,
    Pressed,
}

/// <summary>The Fit setting's names, gaps and press.</summary>
internal static class ContactFits
{
    /// <summary>The names the Fit combo lists, in the enum's order.</summary>
    public static readonly string[] Names = ["Loose", "Natural", "Snug", "Pressed"];

    /// <summary>
    /// The palm centre's gap off the surface, world metres: Loose 2 cm, Natural 1.2 cm, Snug 0.5 cm, Pressed -0.3 cm. The centre lies on the
    /// palm's bones, in the middle of the hand's thickness, so Natural (about half a hand thick) reads as touching.
    /// </summary>
    public static float Gap(ContactFit fit) => fit switch
    {
        ContactFit.Loose => .02f,
        ContactFit.Snug => .005f,
        ContactFit.Pressed => -.003f,
        _ => .012f,
    };

    /// <summary>How far the finger pads press into the surface, world metres: 3 mm when Pressed, else none.</summary>
    public static float Press(ContactFit fit) => fit == ContactFit.Pressed ? .003f : 0;

    /// <summary>The fit a name gives (any case), or null.</summary>
    public static ContactFit? Parse(string? name) =>
        Array.FindIndex(Names, known => string.Equals(known, name, StringComparison.OrdinalIgnoreCase)) is var at and >= 0 ? (ContactFit)at : null;
}

/// <summary>
/// A hand's palm as its bones give it (so gloves and hand mods don't matter), in the hand bone's own frame: the centre, a fixed blend of
/// <c>j_te</c> (0.4) and the four finger bases (0.6); the normal out of the palm, the cross of the index-to-little base line with the
/// wrist-to-middle-base line, signed to the side the fingers curl to (<see cref="HandRig"/>); the forward line toward the middle finger, square
/// to the normal; and the points a palm lies on (the heel, then the index, little and middle bases). Also the hand's limb, its wrist helper
/// (-1 without one) and its finger chains. Pure; the offline tests compile this file.
/// </summary>
internal sealed record PalmRig(MotionSide Side, int Hand, int Forearm, int Upper, int Helper, Vector3 Centre, Vector3 Normal, Vector3 Forward,
    ImmutableArray<Vector3> Samples, HandRig Fingers)
{
    /// <summary>The palm centre's share of the way from the wrist to the finger bases.</summary>
    public const float CentreShare = .6f;

    /// <summary>The heel's share of the way from the wrist to the finger bases.</summary>
    public const float HeelShare = .2f;

    private static readonly ConditionalWeakTable<SkeletonDescription, Dictionary<string, PalmRig?>> Rigs = new();

    /// <summary>
    /// The palm of <paramref name="hand"/> (<c>j_te_l</c> or <c>j_te_r</c>), or null when the skeleton lacks the limb above it, its index or little
    /// finger, or the bones give no palm. Kept for each skeleton once found.
    /// </summary>
    public static PalmRig? For(SkeletonDescription skeleton, string hand)
    {
        if (hand is not (PinChains.HandL or PinChains.HandR))
            return null;
        var found = Rigs.GetValue(skeleton, _ => []);
        lock (found)
        {
            if (!found.TryGetValue(hand, out var rig))
                found[hand] = rig = Find(skeleton, hand);
            return rig;
        }
    }

    private static PalmRig? Find(SkeletonDescription skeleton, string hand)
    {
        var side = hand == PinChains.HandL ? MotionSide.Left : MotionSide.Right;
        var index = MotionMath.Index(skeleton);
        if (!index.TryGetValue(hand, out var end) || HandRig.For(skeleton, side) is not { } fingers)
            return null;
        var (limb, _) = PoseIk.Limb(skeleton, hand);
        if (limb.Shape != PinChainShape.Limb || skeleton.Bones[end].Parent != limb.Mid)
            return null;
        var rest = skeleton.RestModel();
        HandChain? Chain(HandFinger finger) => fingers.Chains.FirstOrDefault(chain => chain.Finger == finger);
        Vector3? Base(HandFinger finger) => Chain(finger) is { } chain ? rest[chain.Bones[0]].Position : null;
        if (Base(HandFinger.Index) is not { } first || Base(HandFinger.Little) is not { } little)
            return null;
        Vector3[] bases = [.. new[] { HandFinger.Index, HandFinger.Middle, HandFinger.Ring, HandFinger.Little }.Select(Base).OfType<Vector3>()];
        var mean = bases.Aggregate(Vector3.Zero, (sum, at) => sum + at) / bases.Length;
        var wrist = rest[end].Position;
        var middle = Base(HandFinger.Middle) ?? mean;
        var normal = Vector3.Cross(little - first, middle - wrist);
        if (!(normal.Length() > 1e-6f))
            return null;
        normal = Vector3.Normalize(normal);
        // Out of the palm: toward where a finger's positive bend (its curl toward the palm) carries it.
        var curled = Chain(HandFinger.Middle) ?? Chain(HandFinger.Index)!;
        var along = rest[curled.Bones[1]].Position - rest[curled.Bones[0]].Position;
        if (Vector3.Dot(normal, Vector3.Cross(Vector3.Transform(curled.BendAxes[0], rest[curled.Bones[0]].Rotation), along)) < 0)
            normal = -normal;
        var forward = middle - wrist - Vector3.Dot(middle - wrist, normal) * normal;
        if (!(forward.Length() > 1e-6f))
            return null;
        var back = Quaternion.Inverse(Quaternion.Normalize(rest[end].Rotation));
        Vector3 Local(Vector3 offset) => Vector3.Transform(offset, back);
        var helper = index.TryGetValue("n_hte" + hand[^2..], out var h) && skeleton.Bones[h].Parent == limb.Mid ? h : -1;
        return new PalmRig(side, end, limb.Mid, limb.Root, helper, Local(CentreShare * (mean - wrist)), Vector3.Normalize(Local(normal)),
            Vector3.Normalize(Local(forward)), [Local(HeelShare * (mean - wrist)), Local(first - wrist), Local(little - wrist), Local(middle - wrist)], fingers);
    }

    /// <summary>The palm centre with the hand bone at <paramref name="hand"/> (model space).</summary>
    public Vector3 CentreOf(MotionTransform hand) => hand.Position + Vector3.Transform(Centre, Quaternion.Normalize(hand.Rotation));

    /// <summary>The palm's normal with the hand bone turned <paramref name="rotation"/> (model space).</summary>
    public Vector3 NormalOf(Quaternion rotation) => Vector3.Transform(Normal, Quaternion.Normalize(rotation));

    /// <summary>
    /// The points a finger touches with, in <paramref name="model"/>: its joints past the base and its fingertip, the last bone carried on past its
    /// joint (the thumb by its last bone's length, a finger with a tip bone by 0.8 of it, one without by 1.2 of the bone before, for the two it lacks).
    /// </summary>
    public static Vector3[] Points(HandChain chain, ReadOnlySpan<MotionTransform> model)
    {
        var bones = chain.Bones;
        var points = new Vector3[bones.Length];
        for (var i = 1; i < bones.Length; i++)
            points[i - 1] = model[bones[i]].Position;
        var (last, before) = (model[bones[^1]].Position, model[bones[^2]].Position);
        var share = chain.Finger == HandFinger.Thumb ? 1 : bones.Length == 3 ? .8f : 1.2f;
        points[^1] = last + (last - before) * share;
        return points;
    }
}

/// <summary>
/// What a hand-contact solve did, for the Bridge tool and the status line: whether the palm snapped (a body within <see cref="HandContactDrag.SnapRadius"/>),
/// the quick or the full solve, whether it was out of reach (the hand then stays as dragged), how far the palm centre was from the body before
/// and is after (world metres) against the gap asked for, the chosen turn about the normal and tilt (degrees), how often it slid, the spot's
/// actor and bone, the fingers that touch, how far the wrist is still past its range (degrees), how many palm placements it tried, and its time;
/// where the settled solve aimed the wrist (model space; null unless it settled), whether the full solve's time budget cut its search short, and
/// out of reach, how far the palm centre stops from where it was to rest on the spot (world metres); and the finger whose tip the full solve's
/// lift-out (<see cref="HandContactDrag.TipInside"/>) couldn't bring out, with how deep it still lies (world metres), null for none.
/// </summary>
internal sealed record HandContactResult(bool Snapped, bool Full, bool OutOfReach, float? Distance, float? Gap, float TargetGap, float? Turn, float? Tilt,
    int Slides, int Actor, string? Bone, string[] Touching, float WristExcess, int Candidates, double Milliseconds, Vector3? Aim = null, bool CutShort = false,
    float? Miss = null, string? InsideFinger = null, float InsideDepth = 0);

/// <summary>
/// Hand contact for one hand drag (step H2 of the contact map): while the box is on, a dragged palm near a body settles on it. The ideas are
/// Posegraph's (<c>Editor/HandContact.cs</c>, from its description); the code is Instant Pose's own.
/// <list type="bullet">
/// <item>Snap: the closest outer-layer spot to the palm centre where the plain drag leaves it (<see cref="PalmRig"/>), within
/// <see cref="SnapRadius"/>; the palm is aimed onto it, the Fit's gap off along the patch normal, its normal opposing the surface's.</item>
/// <item>Search: 8 palm turns about the normal; the full solve then tries the turns 15° and 30° either side of the best (the 15° steps of 24
/// turns about it) and, while its time budget (<see cref="FullBudget"/>) lasts, palms tilted 35° and 70° with the fingers lifted (the heel kept at
/// the gap) at the best two turns. Each goes through the drag's own solver: the limb, or the whole arm, where the limb ranks every placement and
/// the whole arm solves the best few, kept from leaning the back (<see cref="IkDrag.ArmCap"/>) for a spot on the actor's own body
/// (<see cref="OwnActor"/>), whose surface stays as it was built. Each is scored by how far the wrist goes past its range
/// (<see cref="JointLimits"/>, taking in where the drag began), how high the elbow rises, how deep the arm and the palm sink into the surface
/// (<see cref="ContactSurface"/>), how far the hand misses its place, a little by how far it turns from the plain drag's hand and by its tilt;
/// the best is kept, the wrist then brought into its range.</item>
/// <item>Out of reach, the full solve slides the spot along the surface toward the shoulder up to <see cref="MaxSlides"/> times while its budget
/// lasts; failing that the hand stays where the plain drag left it, bit for bit, never back where the drag began.</item>
/// <item>Drawn hand: the surface is the drawn bodies, the solve's pose the bones as built. <see cref="Surface"/> carries a body gaze's turn of
/// the chest (<see cref="Gazed"/>), and <see cref="Offset"/> the drawn palm's offset from the built one in the forearm's frame (Customize+ scale,
/// <see cref="DrawnOffset"/>); every query of the hand's points adds it.</item>
/// <item>Placed (Place on body): with <see cref="Placed"/> set the spot is that one, wherever the plain drag left the hand, and it never slides.</item>
/// <item>Fingers (full solve): each finger's free joints curl together about their bend axes in steps then by halving, until its last joint or
/// fingertip touches (closest-point depth of a <see cref="FingerRadius"/> ball, <see cref="FingerTolerance"/>), lifting instead when they start inside;
/// the thumb's root swings out when it sinks in; a finger closer than a finger's width to its neighbour spreads up to <see cref="MaxSpread"/>°.
/// The finger and thumb ranges hold, and locked bones keep their pose.</item>
/// <item>Lift-out (full solve, every time, the budget spent or not, out of reach too): a fingertip still more than <see cref="TipInside"/> under
/// the surface (any body near, as the hand inside body hint reads it, hair aside), its finger tried bent and lifted across its range in steps
/// for the least depth of its points; one that still can't get out is named in the result.</item>
/// </list>
/// Pure; the offline tests compile this file.
/// </summary>
internal sealed class HandContactDrag
{
    /// <summary>How near a body the palm centre has to come to settle on it, world metres.</summary>
    public const float SnapRadius = .06f;

    /// <summary>How near its place the hand must land to count as reached, world metres.</summary>
    public const float ReachTolerance = .002f;

    /// <summary>How often the full solve slides the spot toward the shoulder when the palm is out of reach.</summary>
    public const int MaxSlides = 4;

    /// <summary>A finger's thickness as a ball's radius, and how near the surface its depth must come to count as touching, world metres.</summary>
    public const float FingerRadius = .008f, FingerTolerance = .002f;

    /// <summary>How deep under the surface a fingertip may stay after the full solve before the lift-out moves its finger, world metres: the hand inside body hint's <see cref="HandInside.Warn"/>.</summary>
    public const float TipInside = HandInside.Warn;

    /// <summary>
    /// How long the lift-out may take, milliseconds (4 in a Release build, 8 in a Debug one): past it the fingers left are named, not moved.
    /// </summary>
#if DEBUG
    public const double LiftBudget = 8;
#else
    public const double LiftBudget = 4;
#endif

    /// <summary>The most a finger spreads away from a neighbour it touches, degrees.</summary>
    public const float MaxSpread = 6;

    /// <summary>The palm turns both solves try about the normal first.</summary>
    public const int CoarseTurns = 8;

    /// <summary>The full solve's finer turns either side of the best coarse one, degrees.</summary>
    public static readonly ImmutableArray<float> FineTurns = [-30, -15, 15, 30];

    /// <summary>The palm tilts the full solve tries past the flat palm, degrees.</summary>
    public static readonly ImmutableArray<float> FullTilts = [35, 70];

    /// <summary>
    /// How long the full solve searches before it stops trying tilts and slides and keeps the best so far, milliseconds: 8 in a Release build,
    /// 16 in a Debug one, taken as about twice as slow (Release wasn't measured). The fingers still settle after it.
    /// </summary>
#if DEBUG
    public const double FullBudget = 16;
#else
    public const double FullBudget = 8;
#endif

    /// <summary>A drawn palm's offset from the built one past this is taken for a bad read and left out, model units.</summary>
    public const float MaxOffset = .05f;

    /// <summary>The status line after a release that couldn't settle.</summary>
    public const string OutOfReach = "Out of reach. The hand stays where you dragged it.";

    private const float CurlStep = 8, MaxCurl = 100, MaxLift = 40, ThumbSwing = 40, SpreadStep = 1.5f;
    private const int Bisections = 9;
    private const float ArmRadius = .03f;
    // The score's weights (a degree past the wrist's range costs one): per metre the elbow rises, per metre sunk, a miss (per metre) and its
    // flat cost, per degree turned from the plain drag's hand, and per degree tilted, so a flat palm wins unless the wrist or the arm needs a tilt.
    private const float RiseWeight = 50, SinkWeight = 1000, MissWeight = 2000, Unreached = 100, TurnWeight = .02f, TiltWeight = .05f;
    private const float Rad = MathF.PI / 180;
    private static readonly float[] CurlShares = [.8f, 1, .7f];

    private readonly SkeletonDescription skeleton;
    private readonly IkDrag drag;
    private readonly IkDrag? limb;
    private readonly Func<int, bool>? locked;

    private HandContactDrag(SkeletonDescription skeleton, PalmRig palm, IkDrag drag, IkDrag? limb, Func<int, bool>? locked)
    {
        this.skeleton = skeleton;
        Palm = palm;
        this.drag = drag;
        this.limb = limb;
        this.locked = locked;
    }

    /// <summary>
    /// Contact for the drag <paramref name="drag"/> of <paramref name="primary"/> on <paramref name="skeleton"/>: null unless it is a hand whose limb
    /// or whole arm drags with IK and whose palm the bones give. <paramref name="locked"/> is the drag's own lock test.
    /// </summary>
    public static HandContactDrag? For(SkeletonDescription skeleton, int primary, IkDrag drag, Func<int, bool>? locked)
    {
        var name = skeleton.Bones[primary].Name;
        if (drag.Moves is not (IkMove.Reach or IkMove.ArmReach) || PalmRig.For(skeleton, name) is not { } palm || palm.Hand != primary)
            return null;
        // A whole arm's placements are ranked by the limb alone, which costs a fraction of a whole-arm solve.
        var plain = drag.Moves == IkMove.ArmReach ? new IkDrag(skeleton, primary, [primary], [name], new DragHolds(), true, false, locked, limbOnly: true) : null;
        return new HandContactDrag(skeleton, palm, drag, plain is { Moves: IkMove.Reach } ? plain : null, locked);
    }

    public PalmRig Palm { get; }

    /// <summary>The bodies near the hand, once their build is ready; nothing settles before.</summary>
    public ContactSurface? Surface { get; set; }

    public ContactFit Fit { get; set; } = ContactFit.Natural;

    /// <summary>The posed actor's object index: a spot on its own body keeps a whole arm from leaning the back. -1 for none.</summary>
    public int OwnActor { get; set; } = -1;

    /// <summary>The drawn palm centre's offset from the built one, in the forearm's frame, model units (<see cref="DrawnOffset"/>); zero for none.</summary>
    public Vector3 Offset { get; set; }

    /// <summary>
    /// A spot picked on a body (Place on body), in the world as the surface has it: the palm settles there whatever lies near the plain drag's
    /// hand, and out of reach it doesn't slide. Null for a drag, which settles on the spot nearest its palm.
    /// </summary>
    public Vector3? Placed { get; set; }

    /// <summary>The last solve's result; null before the first, and when there was no surface.</summary>
    public HandContactResult? Last { get; private set; }

    /// <summary>Where the drawn hand lies from the built one in <paramref name="pose"/>: <see cref="Offset"/> turned with its forearm (model space).</summary>
    public Vector3 Shift(ReadOnlySpan<MotionTransform> pose) =>
        Offset == Vector3.Zero ? Vector3.Zero : Vector3.Transform(Offset, Quaternion.Normalize(pose[Palm.Forearm].Rotation));

    /// <summary>
    /// A body gaze's turn of the chest as a matrix (row vectors, model space): from the chest as built (<paramref name="built"/>) to as shown
    /// (<paramref name="shown"/>). Put before the actor's world matrix, it shows the built arm, which hangs from the chest, where it is drawn.
    /// </summary>
    public static Matrix4x4 Gazed(MotionTransform built, MotionTransform shown) =>
        Matrix4x4.Invert(SkinMath.Matrix(built), out var back) ? back * SkinMath.Matrix(shown) : Matrix4x4.Identity;

    /// <summary>
    /// The drawn palm centre's offset from the built one, in the built forearm's frame (model units): <paramref name="drawn"/> the pose as drawn
    /// (Customize+ scale and the gaze in it), taken back through <paramref name="gaze"/> (<see cref="Gazed"/>), against <paramref name="built"/>.
    /// Zero when the poses don't hold the hand or the offset is past <see cref="MaxOffset"/>.
    /// </summary>
    public static Vector3 DrawnOffset(PalmRig palm, ReadOnlySpan<MotionTransform> drawn, ReadOnlySpan<MotionTransform> built, Matrix4x4 gaze)
    {
        if (drawn.Length <= palm.Hand || built.Length <= palm.Hand || !Matrix4x4.Invert(gaze, out var back))
            return Vector3.Zero;
        var offset = Vector3.Transform(palm.CentreOf(drawn[palm.Hand]), back) - palm.CentreOf(built[palm.Hand]);
        if (!(offset.Length() <= MaxOffset))
            return Vector3.Zero;
        return Vector3.Transform(offset, Quaternion.Inverse(Quaternion.Normalize(built[palm.Forearm].Rotation)));
    }

    /// <summary>
    /// A mirror mode's copy of a drag hand contact settled: <paramref name="twinned"/>, the twins given the plain drag's change
    /// (<paramref name="plain"/>, <c>PoseMirror.Twinned</c>), with every bone the contact changed (<paramref name="settled"/> against the plain
    /// drag, each under its own parent: a bone that only follows a changed back didn't change) taking the contact's local turn on top, and the
    /// bones below them placed again. The twins never get the contact's hand turn or curl.
    /// </summary>
    public static MotionTransform[] Overlay(SkeletonDescription skeleton, MotionTransform[] plain, MotionTransform[] settled, MotionTransform[] twinned)
    {
        if (ReferenceEquals(plain, settled) || settled.Length != twinned.Length || plain.Length != twinned.Length)
            return twinned;
        var local = MotionMath.LocalSpace(skeleton, twinned);
        var settledLocal = MotionMath.LocalSpace(skeleton, settled);
        var model = (MotionTransform[])twinned.Clone();
        var placed = new bool[model.Length];
        var bones = skeleton.Bones;
        for (var b = 0; b < model.Length; b++)
        {
            var parent = bones[b].Parent;
            var changed = PoseMirror.LocallyChanged(parent, plain, settled, b);
            if (changed)
                local[b] = settledLocal[b];
            if (!changed && !(parent >= 0 && placed[parent]))
                continue;
            placed[b] = true;
            model[b] = parent < 0 ? local[b] : MotionMath.Compose(model[parent], local[b]);
        }
        return model;
    }

    /// <summary>
    /// <paramref name="plain"/>, the drag's own solve of <paramref name="aim"/> on <paramref name="pose"/> (model space, the gesture's start) with
    /// <paramref name="bend"/>, with the palm settled on the surface: the quick solve per drag frame, the <paramref name="full"/> one on release.
    /// <paramref name="plain"/> itself when nothing is near, without a surface, or out of reach; otherwise a new pose in which the arm, the hand, its
    /// wrist helper and (full) the fingers changed. The drag's report (<see cref="IkDrag.Last"/>) ends as the final arm solve's.
    /// </summary>
    public MotionTransform[] Apply(MotionTransform[] pose, MotionTransform[] plain, Vector3 aim, float bend, bool full)
    {
        var watch = Stopwatch.StartNew();
        Last = null;
        if (Surface is not { } surface || pose.Length != skeleton.Bones.Length || plain.Length != pose.Length)
            return plain;
        try
        {
            return Settle(surface, pose, plain, aim, bend, full, watch);
        }
        finally
        {
            drag.ArmCap = ArmStage.Back;
        }
    }

    private MotionTransform[] Settle(ContactSurface surface, MotionTransform[] pose, MotionTransform[] plain, Vector3 aim, float bend, bool full, Stopwatch watch)
    {
        var hand = Palm.Hand;
        var snap = surface.Model(SnapRadius);
        var gap = surface.Model(ContactFits.Gap(Fit));
        var palm = Palm.CentreOf(plain[hand]) + Shift(plain);
        if ((Placed is { } placed ? surface.At(placed) : surface.Closest(palm, snap)) is not { } spot)
        {
            Last = new HandContactResult(false, full, false, null, null, ContactFits.Gap(Fit), null, null, 0, -1, null, [], 0, 0, watch.Elapsed.TotalMilliseconds);
            return plain;
        }
        // A picked spot may lie anywhere; the drag's own lies within the snap radius.
        var distance = Placed != null ? Vector3.Distance(palm, spot.Point) : spot.Distance;
        var search = new Search(this, surface, pose, plain, bend, full, gap, watch);
        var best = search.Best(spot);
        var (contact, slides) = (spot, 0);
        while (full && Placed == null && !best.Reached && slides < MaxSlides && !search.Spent())
        {
            var toShoulder = pose[Palm.Upper].Position - contact.Point;
            var along = toShoulder - Vector3.Dot(toShoulder, contact.Normal) * contact.Normal;
            if (along.Length() < surface.Model(1e-3f) || surface.Closest(contact.Point + Vector3.Normalize(along) * (best.Miss + surface.Model(.01f)), snap) is not { } next)
                break;
            (contact, slides) = (next, slides + 1);
            best = search.Best(contact);
        }
        if (!best.Reached)
        {
            // The hand stays as the plain drag left it, and so does the drag's report, but for a finger the full solve lifts out of the body.
            drag.ArmCap = ArmStage.Back;
            drag.MoveTo(pose, aim, bend);
            var kept = plain;
            (string Finger, float Depth)? still = null;
            if (full)
            {
                var lifted = (MotionTransform[])plain.Clone();
                if (LiftOut(surface, lifted, MotionMath.LocalSpace(skeleton, lifted), search.Start, out still))
                    kept = lifted;
            }
            Last = new HandContactResult(true, full, true, distance * surface.Scale, null, ContactFits.Gap(Fit), best.Turn, best.Tilt, slides, contact.Actor,
                contact.Bone, [], 0, search.Tried, watch.Elapsed.TotalMilliseconds, CutShort: search.CutShort,
                Miss: Vector3.Distance(palm, spot.Point + spot.Normal * gap) * surface.Scale, InsideFinger: still?.Finger, InsideDepth: still?.Depth ?? 0);
            return kept;
        }
        var (target, locals, excess, wrist) = search.Write(best);
        (string Finger, float Depth)? inside = null;
        var touching = full ? Fingers(surface, target, locals, search.Start, out inside) : [];
        var settled = surface.Signed(Palm.CentreOf(target[hand]) + Shift(target), snap) * surface.Scale;
        Last = new HandContactResult(true, full, false, distance * surface.Scale, settled, ContactFits.Gap(Fit), best.Turn, best.Tilt, slides,
            contact.Actor, contact.Bone, touching, excess, search.Tried, watch.Elapsed.TotalMilliseconds, wrist, search.CutShort,
            InsideFinger: inside?.Finger, InsideDepth: inside?.Depth ?? 0);
        return target;
    }

    /// <summary>The local turn <paramref name="local"/> of <paramref name="bone"/> brought inside its range, taking in where the drag began (<paramref name="start"/>).</summary>
    private Quaternion Kept(int bone, Quaternion local, MotionTransform[] start)
    {
        if (JointLimits.For(skeleton, bone) is not { } limit)
            return local;
        var rest = skeleton.Bones[bone].Reference.Rotation;
        var (angles, from) = (JointLimits.Angles(rest, local), JointLimits.Angles(rest, start[bone].Rotation));
        return JointLimits.Excess(limit, angles, from) <= .01f ? local : JointLimits.FromAngles(rest, JointLimits.Clamp(limit, angles, from));
    }

    /// <summary>How many degrees the hand's local turn <paramref name="local"/> lies past the wrist's range, taking in where the drag began.</summary>
    private float WristPast(Quaternion local, MotionTransform[] start)
    {
        if (JointLimits.For(skeleton, Palm.Hand) is not { } limit)
            return 0;
        var rest = skeleton.Bones[Palm.Hand].Reference.Rotation;
        return JointLimits.Excess(limit, JointLimits.Angles(rest, local), JointLimits.Angles(rest, start[Palm.Hand].Rotation));
    }

    /// <summary>
    /// The fingers settled on the surface, in place in <paramref name="target"/> and <paramref name="locals"/> (kept in step), as the class says; the
    /// names of the fingers that touch, after the lift-out (<see cref="LiftOut"/>, whose finger still inside is <paramref name="inside"/>).
    /// </summary>
    private string[] Fingers(ContactSurface surface, MotionTransform[] target, MotionTransform[] locals, MotionTransform[] start, out (string Finger, float Depth)? inside)
    {
        var (radius, tolerance, press, reach) = (surface.Model(FingerRadius), surface.Model(FingerTolerance), surface.Model(ContactFits.Press(Fit)), surface.Model(.03f));
        // The forearm stays put while the fingers settle, so the drawn hand's shift does too.
        var shift = Shift(target);
        float Depth(HandChain chain)
        {
            var deepest = float.MinValue;
            foreach (var point in PalmRig.Points(chain, target))
                deepest = MathF.Max(deepest, radius - surface.Signed(point + shift, reach));
            return deepest;
        }
        var chains = Palm.Fingers.Chains;
        foreach (var chain in chains)
        {
            var joints = Enumerable.Range(0, chain.Bones.Length).Where(i => locked?.Invoke(chain.Bones[i]) != true).ToArray();
            if (chain.Finger == HandFinger.Thumb)
                joints = [.. joints.Where(i => i == 0)];
            if (joints.Length == 0)
                continue;
            var from = joints.Select(i => locals[chain.Bones[i]].Rotation).ToArray();
            float At(float angle)
            {
                Bend(chain, joints, from, angle, target, locals, start);
                return Depth(chain);
            }
            var depth = Depth(chain);
            if (chain.Finger == HandFinger.Thumb)
            {
                // The thumb only swings out of the surface, never curls onto it.
                if (depth > press + tolerance && float.IsNaN(Curl(At, -1, ThumbSwing, false, press)))
                    At(0);
                continue;
            }
            if (depth > press + tolerance)
            {
                if (float.IsNaN(Curl(At, -1, MaxLift, false, press)))
                    At(-MaxLift);
            }
            else if (depth < press - tolerance && float.IsNaN(Curl(At, 1, MaxCurl, true, press)))
                At(0);
        }
        Spread(chains, target, locals, start, radius);
        LiftOut(surface, target, locals, start, out inside);
        var touching = new List<string>();
        foreach (var chain in chains)
            if (MathF.Abs(Depth(chain) - press) <= tolerance)
                touching.Add(chain.Finger.ToString().ToLowerInvariant());
        return [.. touching];
    }

    /// <summary>
    /// The free joints <paramref name="joints"/> of <paramref name="chain"/> turned by <paramref name="angle"/> degrees about their bend axes from
    /// <paramref name="from"/> (their turns before), each by its share (the thumb's root wholly), inside their ranges; <paramref name="locals"/> and
    /// <paramref name="target"/> kept in step.
    /// </summary>
    private void Bend(HandChain chain, int[] joints, Quaternion[] from, float angle, MotionTransform[] target, MotionTransform[] locals, MotionTransform[] start)
    {
        for (var k = 0; k < joints.Length; k++)
        {
            var (i, bone) = (joints[k], chain.Bones[joints[k]]);
            var share = chain.Finger == HandFinger.Thumb ? 1 : CurlShares[Math.Min(i, CurlShares.Length - 1)];
            var turned = Quaternion.Normalize(from[k] * Quaternion.CreateFromAxisAngle(Vector3.Normalize(chain.BendAxes[i]), share * angle * Rad));
            locals[bone] = locals[bone] with { Rotation = Kept(bone, turned, start) };
        }
        PinSolver.Refresh(skeleton, locals, target, chain.Bones[0]);
    }

    /// <summary>
    /// The lift-out, in place in <paramref name="target"/> and <paramref name="locals"/> (kept in step): each finger whose tip lies more than
    /// <see cref="TipInside"/> under the surface (as <see cref="HandInside"/> reads it: any body, hair aside) has its free joints tried bent and
    /// lifted across their range (<see cref="MaxLift"/> back to <see cref="MaxCurl"/>, the thumb's root <see cref="ThumbSwing"/> either way) in
    /// <see cref="CurlStep"/> steps, the nearest turns first, kept where its points lie least deep and stopped once they are out; the deepest tip
    /// first, within <see cref="LiftBudget"/>. A tip not under the surface is never moved.
    /// Whether it moved a finger, and <paramref name="still"/> the finger whose tip is then deepest past <see cref="TipInside"/> with that depth
    /// (world metres), null for none.
    /// </summary>
    private bool LiftOut(ContactSurface surface, MotionTransform[] target, MotionTransform[] locals, MotionTransform[] start, out (string Finger, float Depth)? still)
    {
        var (reach, limit) = (surface.Model(HandInside.Reach), surface.Model(TipInside));
        var shift = Shift(target);
        float Under(Vector3 point) => MathF.Max(0, -surface.Signed(point + shift, reach, out _, noHair: true));
        float Deepest(HandChain chain)
        {
            var deepest = 0f;
            foreach (var point in PalmRig.Points(chain, target))
                deepest = MathF.Max(deepest, Under(point));
            return deepest;
        }
        var moved = false;
        still = null;
        var clock = Stopwatch.StartNew();
        // The deepest tip first, so a budget spent leaves the shallower ones.
        var inside = Palm.Fingers.Chains.Select(chain => (Chain: chain, Depth: Under(PalmRig.Points(chain, target)[^1]))).Where(item => item.Depth > limit)
            .OrderByDescending(item => item.Depth).Select(item => item.Chain).ToArray();
        foreach (var chain in inside)
        {
            if (clock.Elapsed.TotalMilliseconds >= LiftBudget)
                break;
            var joints = Enumerable.Range(0, chain.Bones.Length).Where(i => locked?.Invoke(chain.Bones[i]) != true).ToArray();
            if (chain.Finger == HandFinger.Thumb)
                joints = [.. joints.Where(i => i == 0)];
            if (joints.Length == 0)
                continue;
            var from = joints.Select(i => locals[chain.Bones[i]].Rotation).ToArray();
            var most = chain.Finger == HandFinger.Thumb ? (ThumbSwing, ThumbSwing) : (MaxLift, MaxCurl);
            var (best, bestDepth) = (0f, Deepest(chain));
            // The nearest turns first, either way, until the finger is out or the budget is spent.
            for (var step = CurlStep; step <= Math.Max(most.Item1, most.Item2) + 1e-3f && bestDepth > limit && clock.Elapsed.TotalMilliseconds < LiftBudget; step += CurlStep)
                foreach (var angle in new[] { step, -step })
                {
                    if (angle < -most.Item1 - 1e-3f || angle > most.Item2 + 1e-3f || bestDepth <= limit)
                        continue;
                    Bend(chain, joints, from, angle, target, locals, start);
                    if (Deepest(chain) is var depth && depth < bestDepth - 1e-6f)
                        (best, bestDepth) = (angle, depth);
                }
            Bend(chain, joints, from, best, target, locals, start);
            moved |= best != 0;
        }
        foreach (var chain in Palm.Fingers.Chains)
            if (Under(PalmRig.Points(chain, target)[^1]) is var depth && depth > limit && depth * surface.Scale > (still?.Depth ?? 0))
                still = (chain.Finger.ToString().ToLowerInvariant(), depth * surface.Scale);
        return moved;
    }

    /// <summary>
    /// Steps <paramref name="at"/> from 0 by <see cref="CurlStep"/> degrees in <paramref name="sign"/>'s direction up to <paramref name="most"/> to the
    /// first angle whose depth reaches <paramref name="press"/> (rising to it when going <paramref name="into"/> the surface, falling to it otherwise),
    /// then halves between it and the step before; leaves the finger there and returns the angle, or NaN when no step reached it.
    /// </summary>
    private static float Curl(Func<float, float> at, float sign, float most, bool into, float press)
    {
        bool Reached(float depth) => into ? depth >= press : depth <= press;
        float low = 0, high = float.NaN;
        for (var angle = CurlStep; angle <= most + 1e-3f; angle += CurlStep)
        {
            if (Reached(at(sign * angle)))
            {
                high = angle;
                break;
            }
            low = angle;
        }
        if (float.IsNaN(high))
            return float.NaN;
        for (var i = 0; i < Bisections; i++)
        {
            var middle = (low + high) / 2;
            if (Reached(at(sign * middle)))
                high = middle;
            else
                low = middle;
        }
        at(sign * high);
        return high;
    }

    /// <summary>Each finger closer than two finger radii to its neighbour toward the middle spreads away from it, up to <see cref="MaxSpread"/>°.</summary>
    private void Spread(ImmutableArray<HandChain> chains, MotionTransform[] target, MotionTransform[] locals, MotionTransform[] start, float radius)
    {
        HandChain? Of(HandFinger finger) => chains.FirstOrDefault(chain => chain.Finger == finger);
        foreach (var (inner, outer) in new[] { (HandFinger.Middle, HandFinger.Index), (HandFinger.Middle, HandFinger.Ring), (HandFinger.Ring, HandFinger.Little) })
        {
            if (Of(inner) is not { } near || Of(outer) is not { } spreading || spreading.SpreadSign == 0 || locked?.Invoke(spreading.Bones[0]) == true)
                continue;
            var root = spreading.Bones[0];
            var from = locals[root].Rotation;
            float Apart() => Vector3.Distance(PalmRig.Points(near, target)[^1], PalmRig.Points(spreading, target)[^1]);
            for (var angle = SpreadStep; angle <= MaxSpread + 1e-3f && Apart() < 2 * radius; angle += SpreadStep)
            {
                var turned = Quaternion.Normalize(from * Quaternion.CreateFromAxisAngle(Vector3.Normalize(spreading.SpreadAxis), MathF.Sign(spreading.SpreadSign) * angle * Rad));
                locals[root] = locals[root] with { Rotation = Kept(root, turned, start) };
                PinSolver.Refresh(skeleton, locals, target, root);
            }
        }
    }

    /// <summary>
    /// One palm placement tried: its hand turn, palm centre and wrist aim, the solver and pose it gave, how it scored, and the whole arm's last
    /// stage it was solved with.
    /// </summary>
    private sealed record Candidate(Quaternion Rotation, Vector3 Centre, Vector3 Aim, IkDrag Solver, MotionTransform[] Target, float Miss, bool Reached,
        float Score, float Turn, float Tilt, ArmStage Cap);

    /// <summary>
    /// One <see cref="Apply"/>'s placements: the pose and its locals where the drag began, the plain drag's pose, the drag's settings, and the
    /// clock the full solve's budget runs on.
    /// </summary>
    private sealed class Search(HandContactDrag owner, ContactSurface surface, MotionTransform[] pose, MotionTransform[] plain, float bend, bool full, float gap,
        Stopwatch watch)
    {
        private (IkDrag Solver, Vector3 Aim)? lastSolved;

        public MotionTransform[] Start { get; } = MotionMath.LocalSpace(owner.skeleton, pose);

        /// <summary>How many placements were solved.</summary>
        public int Tried { get; private set; }

        /// <summary>Whether the budget left tilts or slides untried.</summary>
        public bool CutShort { get; private set; }

        private PalmRig Palm => owner.Palm;

        /// <summary>Whether the full solve has used its budget (<see cref="FullBudget"/>); notes that it cut the search short.</summary>
        public bool Spent()
        {
            if (!full || watch.Elapsed.TotalMilliseconds <= FullBudget)
                return false;
            CutShort = true;
            return true;
        }

        /// <summary>The best placement on <paramref name="spot"/>, as the class says.</summary>
        public Candidate Best(ContactSpot spot)
        {
            // A whole arm doesn't lean the back onto the actor's own body: its surface, built when the drag began, wouldn't lean with it.
            var cap = spot.Actor >= 0 && spot.Actor == owner.OwnActor ? ArmStage.Clavicle : ArmStage.Back;
            owner.drag.ArmCap = cap;
            var normal = spot.Normal;
            var forward = Vector3.Transform(Palm.Forward, Quaternion.Normalize(plain[Palm.Hand].Rotation));
            var heading = forward - Vector3.Dot(forward, normal) * normal;
            if (heading.LengthSquared() < 1e-8f)
                heading = Vector3.Cross(normal, MathF.Abs(normal.X) < .9f ? Vector3.UnitX : Vector3.UnitY);
            heading = Vector3.Normalize(heading);
            var ranker = owner.limb ?? owner.drag;
            var tried = new List<Candidate>(16);
            void Try(float turn, float tilt)
            {
                turn = (turn % 360 + 360) % 360;
                var toward = Vector3.Transform(heading, Quaternion.CreateFromAxisAngle(normal, turn * Rad));
                var rotation = Facing(-normal, toward);
                var centre = spot.Point + normal * gap;
                if (tilt > 0)
                {
                    // The fingers lift off the surface about the palm's side; the heel stays at the gap.
                    rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(toward, normal)), tilt * Rad) * rotation);
                    centre += normal * Lift(rotation, normal);
                }
                tried.Add(Evaluate(ranker, rotation, centre, turn, tilt, cap));
            }
            for (var k = 0; k < CoarseTurns; k++)
                Try(360f * k / CoarseTurns, 0);
            if (full)
            {
                // Finer turns about the best coarse one, then tilts at the best two turns while the budget lasts.
                var coarse = tried.MinBy(candidate => candidate.Score)!.Turn;
                foreach (var step in FineTurns)
                    Try(coarse + step, 0);
                var turns = tried.OrderBy(candidate => candidate.Score).Select(candidate => candidate.Turn).Distinct().Take(2).ToArray();
                foreach (var turn in turns)
                    foreach (var tilt in FullTilts)
                        if (!Spent())
                            Try(turn, tilt);
            }
            var best = tried.MinBy(candidate => candidate.Score)!;
            if (!ReferenceEquals(ranker, owner.drag))
            {
                // The whole arm solves the limb's best few; one reached past the limb's reach can win.
                Candidate? kept = null;
                foreach (var ranked in tried.OrderBy(candidate => candidate.Score).Take(full ? 3 : 1))
                    if (Evaluate(owner.drag, ranked.Rotation, ranked.Centre, ranked.Turn, ranked.Tilt, cap) is var solved && (kept == null || solved.Score < kept.Score))
                        kept = solved;
                best = kept!;
            }
            return best;
        }

        /// <summary>How far the palm must lift along <paramref name="normal"/> for none of its points to dip below the centre's plane, turned <paramref name="rotation"/>.</summary>
        private float Lift(Quaternion rotation, Vector3 normal)
        {
            var lift = 0f;
            foreach (var sample in Palm.Samples)
                lift = MathF.Max(lift, -Vector3.Dot(Vector3.Transform(sample - Palm.Centre, rotation), normal));
            return lift;
        }

        /// <summary>The hand turn that faces the palm along <paramref name="facing"/> with its forward line along <paramref name="toward"/> (square to it).</summary>
        private Quaternion Facing(Vector3 facing, Vector3 toward) =>
            Quaternion.Normalize(Basis(toward, facing) * Quaternion.Inverse(Basis(Palm.Forward, Palm.Normal)));

        // The turn taking X to x and Y to y (unit and square).
        private static Quaternion Basis(Vector3 x, Vector3 y)
        {
            var z = Vector3.Cross(x, y);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
        }

        /// <summary>
        /// The placement of the hand turned <paramref name="rotation"/> with its drawn palm centre at <paramref name="centre"/>, solved by
        /// <paramref name="solver"/> (a whole arm up to <paramref name="cap"/>) and scored. The wrist's aim takes off the drawn hand's shift as the
        /// plain drag's forearm has it; the forearm the solve gives is close.
        /// </summary>
        private Candidate Evaluate(IkDrag solver, Quaternion rotation, Vector3 centre, float turn, float tilt, ArmStage cap)
        {
            var aim = centre - Vector3.Transform(Palm.Centre, rotation) - owner.Shift(plain);
            solver.ArmCap = cap;
            var target = solver.MoveTo(pose, aim, bend);
            lastSolved = (solver, aim);
            Tried++;
            var (shoulder, elbow, wrist) = (target[Palm.Upper].Position, target[Palm.Forearm].Position, target[Palm.Hand].Position);
            var miss = Vector3.Distance(wrist, aim);
            var reached = miss <= surface.Model(ReachTolerance);
            var local = Quaternion.Normalize(Quaternion.Inverse(Quaternion.Normalize(target[Palm.Forearm].Rotation)) * rotation);
            var past = owner.WristPast(local, Start);
            var rise = MathF.Max(0, elbow.Y - MathF.Min(shoulder.Y, wrist.Y));
            var (armRadius, arm) = (surface.Model(ArmRadius), 0f);
            ReadOnlySpan<Vector3> along = full
                ? [Vector3.Lerp(shoulder, elbow, .5f), elbow, Vector3.Lerp(elbow, wrist, .25f), Vector3.Lerp(elbow, wrist, .5f)]
                : [elbow, Vector3.Lerp(elbow, wrist, .5f)];
            foreach (var point in along)
                arm = MathF.Max(arm, surface.Depth(0, point, armRadius, target));
            // The palm's points lying deeper than the gap allows (5 mm of slack), where the hand is drawn.
            var (floor, reach, palm, shift) = (gap - surface.Model(.005f), surface.Model(.05f), 0f, owner.Shift(target));
            for (var i = 0; i < (full ? Palm.Samples.Length : 3); i++)
                palm = MathF.Max(palm, floor - surface.Signed(wrist + Vector3.Transform(Palm.Samples[i], rotation) + shift, reach));
            var scale = surface.Scale;
            var score = past + rise * scale * RiseWeight + (arm + palm) * scale * SinkWeight + (reached ? 0 : Unreached + miss * scale * MissWeight) +
                        Angle(rotation, plain[Palm.Hand].Rotation) * TurnWeight + tilt * TiltWeight;
            return new Candidate(rotation, centre, aim, solver, target, miss, reached, score, turn, tilt, cap);
        }

        /// <summary>
        /// The chosen placement written out: the drag's own solve of it (solved again when another placement came after it), the wrist brought into
        /// its range and the drawn hand's shift taken off as the solved forearm has it, the arm solved again each time so the palm keeps its
        /// centre, then the hand turned and its wrist helper rolled by half the hand's roll. The pose, its locals in step, how far past its range
        /// the wrist still is, and where the last solve aimed the wrist.
        /// </summary>
        public (MotionTransform[] Target, MotionTransform[] Locals, float Excess, Vector3 Aim) Write(Candidate best)
        {
            var (rotation, aim, target) = (best.Rotation, best.Aim, best.Target);
            var solver = owner.drag;
            solver.ArmCap = best.Cap;
            if (!ReferenceEquals(best.Solver, solver) || lastSolved != (solver, aim))
                target = solver.MoveTo(pose, aim, bend);
            var hand = Palm.Hand;
            for (var round = 0; round < 3; round++)
            {
                var parent = Quaternion.Normalize(target[Palm.Forearm].Rotation);
                var local = Quaternion.Normalize(Quaternion.Inverse(parent) * rotation);
                var kept = owner.Kept(hand, local, Start);
                var turned = kept == local ? rotation : Quaternion.Normalize(parent * kept);
                var wanted = best.Centre - Vector3.Transform(Palm.Centre, turned) - owner.Shift(target);
                if (kept == local && Vector3.DistanceSquared(wanted, aim) < 1e-10f)
                    break;
                (rotation, aim) = (turned, wanted);
                target = solver.MoveTo(pose, aim, bend);
            }
            var locals = MotionMath.LocalSpace(owner.skeleton, target);
            var final = owner.Kept(hand, Quaternion.Normalize(Quaternion.Inverse(Quaternion.Normalize(target[Palm.Forearm].Rotation)) * rotation), Start);
            locals[hand] = locals[hand] with { Rotation = final };
            PinSolver.Refresh(owner.skeleton, locals, target, hand);
            if (Palm.Helper is var helper and >= 0 && owner.locked?.Invoke(helper) != true)
            {
                locals[helper] = locals[helper] with { Rotation = PoseIk.HelperTurn(owner.skeleton, hand, Start[hand].Rotation, final, Start[helper].Rotation) };
                PinSolver.Refresh(owner.skeleton, locals, target, helper);
            }
            return (target, locals, owner.WristPast(final, Start), aim);
        }

        /// <summary>The angle between two turns in degrees, q and -q being the same.</summary>
        private static float Angle(Quaternion a, Quaternion b) =>
            2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0f, 1f)) / Rad;
    }
}
