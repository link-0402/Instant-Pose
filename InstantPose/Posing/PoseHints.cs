using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// Which way a joint is past its range: its twist about the bone, its swing to the side, its bend, or the neck and head's bend together; or a hand
/// sunk inside a body (<see cref="Contact.HandInside"/>).
/// </summary>
internal enum HintAxis : byte
{
    Twist,
    Side,
    Bend,
    HeadTilt,
    Inside,
}

/// <summary>How far past: <see cref="Warn"/> past the range, <see cref="Bad"/> well past it (<see cref="PoseHints.BadPast"/>).</summary>
internal enum HintSeverity : byte
{
    Warn,
    Bad,
}

/// <summary>
/// One joint past its range: the bone (<c>j_kubi</c> for the neck and head together), its side, the axis, how many degrees past and how bad;
/// <paramref name="Backwards"/> for a hinge (elbow, knee) bent the wrong way, past straight. For <see cref="HintAxis.Inside"/> the bone is the
/// hand, <paramref name="Degrees"/> how many centimetres it lies under the surface, and <paramref name="Owner"/> whose body it is in (null for
/// the actor's own).
/// </summary>
internal readonly record struct PoseHint(string Bone, MotionSide? Side, HintAxis Axis, float Degrees, HintSeverity Severity, bool Backwards = false,
    string? Owner = null)
{
    /// <summary>What Ignore remembers it by: the bone and the axis.</summary>
    public string Key => $"{Bone}:{Axis}";
}

/// <summary>
/// The pose hints: which joints of an actor's body partial are turned past the ranges <see cref="JointLimits"/> holds (the table the IK and
/// Natural joints use), each axis on its own, plus the neck and head bent too far together (Posegraph's combined tilt, widened to the vanilla
/// head survey's pitch). Only bones that carry an edit offset are flagged (<see cref="Edited"/>): vanilla idles take the wrists, fingers and upper
/// arms past the table on every frame (vault, Arm and Leg Joint Ranges), so a pose the game's animation alone makes is never a hint. Bones the
/// table doesn't list (helpers, a custom skeleton's own bones) are never flagged. A hinge bent backwards needs no check of its own: the elbow's bend
/// stops at its rest bend and the knee's at -5°, so a backwards bend is past the range's straight edge, and is marked <see cref="PoseHint.Backwards"/>.
/// <see cref="Fixed"/> brings the hints' bones back inside through <see cref="NaturalPose.Clamp"/>. Pure; the offline tests compile this file.
/// </summary>
internal static class PoseHints
{
    /// <summary>Degrees past a range below this aren't worth a hint (float noise, a hair past the edge).</summary>
    public const float MinDegrees = .5f;

    /// <summary>
    /// How far inside the edge <see cref="Fixed"/> brings an axis past its range, degrees (a tenth of a narrow axis's width at most), and the
    /// neck and head's bend under <see cref="HeadTiltLimit"/>: the base pose under the edits keeps moving (an idle with no motion freeze), and
    /// a fix right on the edge would show its hint again a moment later.
    /// </summary>
    public const float FixMargin = 2;

    /// <summary>Past by more than this many degrees, or <see cref="BadShare"/> of the axis's range when that is more, is Bad.</summary>
    public const float BadMinimum = 15;

    public const float BadShare = .3f;

    /// <summary>
    /// How far the neck and head may bend together (the sum of their bends), in degrees: forward (face down, a positive bend, as <c>j_kao</c>'s
    /// bend axis points to the character's left) and back (face up). The vanilla head survey's pitch against the chest reaches 53.8° down and
    /// 60.1° up over 39 clips (vault, Arm and Leg Joint Ranges, 2026-11-17); each limit is that extreme with about 5° more.
    /// </summary>
    public const float HeadTiltForward = 59, HeadTiltBack = 65;

    /// <summary>The limit on the side <paramref name="sum"/> (the neck's and head's bends together) bends to: forward for a positive sum, else back.</summary>
    public static float HeadTiltLimit(float sum) => sum > 0 ? HeadTiltForward : HeadTiltBack;

    // The hinges: their bend's edge nearer zero is straight, so past it is bent backwards.
    private static readonly string[] Hinges = ["j_ude_b", "j_asi_b", "j_asi_c"];

    /// <summary>How many degrees past an axis's range is Bad: <see cref="BadMinimum"/>, or <see cref="BadShare"/> of the range's width when that is more.</summary>
    public static float BadPast(float width) => MathF.Max(BadMinimum, BadShare * width);

    /// <summary>
    /// The pose the hints read: the body partial's base pose from <paramref name="capture"/> with the actor's offsets in <paramref name="edits"/>
    /// played over it, the pose a gesture on the partial builds on (<see cref="GestureMode.Current"/>) and the one Natural joints and the fixes clamp.
    /// Without the gaze's turn, which no edit holds, so a fix can always clear what it shows.
    /// </summary>
    public static MotionTransform[] Source(PoseCapture capture, BoneEdit[] edits, PartialKey key) =>
        OffsetConverter.Placed(capture.Partial, capture.Base, PoseGestures.Offsets(edits, key, capture.Partial));

    /// <summary>Which of the partial's bones (by index) carry an edit offset in <paramref name="edits"/>: the user's, an import's or the IK's.</summary>
    public static Func<int, bool> Edited(PartialSkeleton partial, BoneEdit[] edits, PartialKey key)
    {
        var offsets = PoseGestures.Offsets(edits, key, partial);
        return bone => bone >= 0 && bone < offsets.Length && !offsets[bone].IsIdentity;
    }

    /// <summary>
    /// The hints for <paramref name="model"/> (model space, indexed like <paramref name="skeleton"/>), worst first: Bad before Warn, then by degrees.
    /// Only bones <paramref name="edited"/> says carry an edit are flagged, the neck and head's tilt when either does; null takes every bone as edited.
    /// <paramref name="room"/> says how far the base pose under the edits still swings from where it is now (<see cref="BaseSwing"/>): an axis is
    /// read at its worst phase, carried up by the base's room up or down by its room down, and the animation's own excess never counts against
    /// the user: on each edge, what the base alone is past it at its own worst phase is taken off, so an axis is flagged when the posed cycle is
    /// past an edge by more than the base's own cycle is plus <see cref="MinDegrees"/>, by that much more; the verdict then holds through the
    /// base's cycle. The neck and head's tilt likewise by their bends' sum's own room. None for none.
    /// </summary>
    public static List<PoseHint> Check(SkeletonDescription skeleton, MotionTransform[] model, Func<int, bool>? edited = null, BaseRoom? room = null)
    {
        var hints = new List<PoseHint>();
        if (model.Length != skeleton.Bones.Length)
            return hints;
        var local = MotionMath.LocalSpace(skeleton, model);
        var angles = new Vector3?[skeleton.Bones.Length];
        for (var b = 0; b < skeleton.Bones.Length; b++)
        {
            var bone = skeleton.Bones[b];
            // A partial's root (a face's own j_kao) is no joint.
            if (bone.Parent < 0 || JointLimits.For(skeleton, b) is not { } limit)
                continue;
            var at = JointLimits.Angles(bone.Reference.Rotation, local[b].Rotation);
            angles[b] = at;
            if (edited?.Invoke(b) == false)
                continue;
            var side = SideOf(bone.Name);
            var (up, down) = room?.Of(b) ?? (Vector3.Zero, Vector3.Zero);
            var own = room?.At(b);
            Add(hints, bone.Name, side, HintAxis.Twist, limit.Twist, at.X, false, up.X, down.X, own?.X);
            Add(hints, bone.Name, side, HintAxis.Side, limit.SwingY, at.Y, false, up.Y, down.Y, own?.Y);
            Add(hints, bone.Name, side, HintAxis.Bend, limit.SwingZ, at.Z, IsHinge(bone.Name), up.Z, down.Z, own?.Z);
        }
        var index = MotionMath.Index(skeleton);
        if (index.TryGetValue("j_kubi", out var neck) && index.TryGetValue("j_kao", out var head) && angles[neck] is { } neckAngles &&
            angles[head] is { } headAngles && (edited == null || edited(neck) || edited(head)))
        {
            var sum = neckAngles.Z + headAngles.Z;
            var (up, down) = room != null ? (room.TiltUp, room.TiltDown) : (0, 0);
            // Forward at the cycle's most forward, back at its most back: without room, |sum| past the limit on its side.
            var (forward, back) = (sum + up - HeadTiltForward, down - sum - HeadTiltBack);
            // Less what the base's own tilt is past at its own worst phase.
            if (room?.TiltAt is { } own)
                (forward, back) = (forward - MathF.Max(0, own + up - HeadTiltForward), back - MathF.Max(0, down - own - HeadTiltBack));
            var (past, limit) = forward >= back ? (forward, HeadTiltForward) : (back, HeadTiltBack);
            if (past > MinDegrees)
                hints.Add(new PoseHint("j_kubi", null, HintAxis.HeadTilt, past, past > BadPast(limit) ? HintSeverity.Bad : HintSeverity.Warn));
        }
        hints.Sort(Worst);
        return hints;
    }

    /// <summary>Bad before Warn, then the most degrees past first; ties by bone and axis, so the order holds from one check to the next.</summary>
    public static int Worst(PoseHint a, PoseHint b)
    {
        var order = b.Severity.CompareTo(a.Severity);
        if (order == 0)
            order = b.Degrees.CompareTo(a.Degrees);
        if (order == 0)
            order = string.CompareOrdinal(a.Bone, b.Bone);
        return order != 0 ? order : a.Axis.CompareTo(b.Axis);
    }

    /// <summary>
    /// A hint when <paramref name="value"/> is past <paramref name="range"/>, read at the base's worst phase: carried <paramref name="up"/> toward
    /// the high edge or <paramref name="down"/> toward the low one (both 0 for a still base: past as it stands), less on each edge what the
    /// base's own value <paramref name="own"/> (null when not known) is past it carried the same way. Near ±180° the reported degrees can come out
    /// a little more than the cycle is really past: the room is read unwrapped, the value and the base's own as the angles give them.
    /// </summary>
    private static void Add(List<PoseHint> hints, string bone, MotionSide? side, HintAxis axis, JointRange range, float value, bool hinge, float up, float down,
        float? own)
    {
        var (high, low) = (value + up - range.Hi, range.Lo - (value - down));
        if (own is { } o)
            (high, low) = (high - MathF.Max(0, o + up - range.Hi), low - MathF.Max(0, range.Lo - (o - down)));
        var past = MathF.Max(0, MathF.Max(high, low));
        if (past <= MinDegrees)
            return;
        // A hinge's straight edge is the one nearer zero (the elbow's rest bend, the knee's -5°).
        var backwards = hinge && (high >= low ? MathF.Abs(range.Hi) < MathF.Abs(range.Lo) : MathF.Abs(range.Lo) < MathF.Abs(range.Hi));
        hints.Add(new PoseHint(bone, side, axis, past, past > BadPast(range.Hi - range.Lo) ? HintSeverity.Bad : HintSeverity.Warn, backwards));
    }

    private static bool IsHinge(string name) => Hinges.Contains(SideOf(name) != null ? name[..^2] : name, StringComparer.Ordinal);

    /// <summary>The side a bone's name ends with (<c>_l</c>, <c>_r</c>), or null.</summary>
    public static MotionSide? SideOf(string name) =>
        name.EndsWith("_l", StringComparison.Ordinal) ? MotionSide.Left : name.EndsWith("_r", StringComparison.Ordinal) ? MotionSide.Right : null;

    /// <summary>The bones a hint is about: the neck and the head for <see cref="HintAxis.HeadTilt"/>, else its own.</summary>
    public static string[] BonesOf(PoseHint hint) => hint.Axis == HintAxis.HeadTilt ? ["j_kubi", "j_kao"] : [hint.Bone];

    /// <summary>
    /// The hints Fix all brings back: every one but a hand inside a body (<see cref="HintAxis.Inside"/>), whose Fix places the palm on the body
    /// with hand contact's solve, one hand at a time.
    /// </summary>
    public static PoseHint[] Fixable(IEnumerable<PoseHint> hints) => [.. hints.Where(hint => hint.Axis != HintAxis.Inside)];

    /// <summary>
    /// <paramref name="model"/> with the bones of <paramref name="hints"/> brought <see cref="FixMargin"/> inside their ranges, each on every axis
    /// past, the bones below them following (<see cref="NaturalPose.Clamp"/>, scoped to those bones, so the wrists and fingers too); for
    /// <see cref="HintAxis.HeadTilt"/> the neck's and head's bend then shrunk together until they bend <see cref="HeadTiltLimit"/> less
    /// <see cref="FixMargin"/> between them. Bones <paramref name="locked"/> holds
    /// keep their pose; everything else comes back bit for bit. A hand inside a body isn't a range: it is left to its own Fix. With
    /// <paramref name="room"/> (how far the base pose under the edits still swings from where it is now, <see cref="BaseSwing"/>) each hinted axis
    /// is placed so that its worst phase lands the margin inside the edge, so it stays in range at every frame of the motion; one whose swing and
    /// margins don't fit its range has the cycle centred in it. Only the hints' own axes take the room: the bone's other axes keep the plain
    /// rule, one inside its range staying where it is. The tilt likewise, by its own room. Fix never goes further than the base's own band (no
    /// offset on that axis): what the animation itself is past isn't the user's to fix.
    /// </summary>
    public static MotionTransform[] Fixed(SkeletonDescription skeleton, MotionTransform[] model, IEnumerable<PoseHint> hints, Func<int, bool>? locked = null,
        BaseRoom? room = null)
    {
        var index = MotionMath.Index(skeleton);
        var scope = new HashSet<int>();
        // Each hinted bone's hinted axes, 1 on each (twist, side, bend): only they take the room.
        var axes = new Dictionary<int, Vector3>();
        var tilt = false;
        foreach (var hint in hints)
        {
            if (hint.Axis == HintAxis.Inside)
                continue;
            if (hint.Axis == HintAxis.HeadTilt)
                tilt = true;
            else if (index.TryGetValue(hint.Bone, out var bone))
            {
                scope.Add(bone);
                var mask = axes.GetValueOrDefault(bone);
                axes[bone] = hint.Axis switch { HintAxis.Twist => mask with { X = 1 }, HintAxis.Side => mask with { Y = 1 }, _ => mask with { Z = 1 } };
            }
        }
        Func<int, (Vector3 Up, Vector3 Down, Vector3? Own)>? swing = room == null ? null
            : b => axes.TryGetValue(b, out var mask) && room.Of(b) is var (up, down) ? (up * mask, down * mask, room.At(b)) : (Vector3.Zero, Vector3.Zero, null);
        var target = scope.Count > 0 ? NaturalPose.Clamp(skeleton, model, scope, locked, FixMargin, swing).Pose : (MotionTransform[])model.Clone();
        return tilt ? TiltFixed(skeleton, target, index, locked, room) : target;
    }

    /// <summary>
    /// The neck and head's bend shrunk in proportion until their sum is <see cref="HeadTiltLimit"/> less <see cref="FixMargin"/>. With
    /// <paramref name="room"/> the sum is placed so the base's worst phase lands there (the cycle centred between the limits when it doesn't fit,
    /// never further than the base's own tilt), which can mean a change bigger than the sum or across zero: it is split between the two by their
    /// bends' sizes (evenly when both are near straight), each kept inside its own range. A locked one keeps its bend and the other takes it all.
    /// </summary>
    private static MotionTransform[] TiltFixed(SkeletonDescription skeleton, MotionTransform[] model, Dictionary<string, int> index, Func<int, bool>? locked,
        BaseRoom? room)
    {
        if (!index.TryGetValue("j_kubi", out var neck) || !index.TryGetValue("j_kao", out var head) || JointLimits.For(skeleton, neck) is not { } neckLimit ||
            JointLimits.For(skeleton, head) is not { } headLimit || skeleton.Bones[neck].Parent < 0 || skeleton.Bones[head].Parent < 0)
            return model;
        var local = MotionMath.LocalSpace(skeleton, model);
        var (neckRest, headRest) = (skeleton.Bones[neck].Reference.Rotation, skeleton.Bones[head].Reference.Rotation);
        var (neckAngles, headAngles) = (JointLimits.Angles(neckRest, local[neck].Rotation), JointLimits.Angles(headRest, local[head].Rotation));
        var sum = neckAngles.Z + headAngles.Z;
        var (up, down) = room != null ? (room.TiltUp, room.TiltDown) : (0f, 0f);
        // The plain rule for a still base whose own tilt isn't known.
        var plain = room?.TiltAt == null && up == 0 && down == 0;
        float wanted;
        if (plain)
        {
            // Also when the joints' own fixes brought the sum near the limit: it still goes the margin under.
            if (MathF.Abs(sum) <= HeadTiltLimit(sum) - FixMargin)
                return model;
            wanted = MathF.CopySign(HeadTiltLimit(sum) - FixMargin, sum);
        }
        else
        {
            // The cycle from sum - down to sum + up kept the margin inside both limits, its worst phase on the edge it passed.
            var (forward, back) = (HeadTiltForward - FixMargin, -(HeadTiltBack - FixMargin));
            // The base's own tilt widens each limit it passes: that far out is the animation's, not the user's, and no offset is as far as Fix goes.
            var own = room?.TiltAt;
            var (top, bottom) = own is { } o ? (MathF.Max(forward, o + up), MathF.Min(back, o - down)) : (forward, back);
            if (sum + up <= top && sum - down >= bottom)
                return model;
            wanted = up + down > forward - back ? (forward + back) / 2 - (up - down) / 2 : sum + up > forward ? forward - up : back + down;
            if (own is { } at)
                wanted = up + down > forward - back ? Math.Clamp(sum, MathF.Min(wanted, at), MathF.Max(wanted, at))
                    : Math.Clamp(sum, MathF.Min(back + down, at), MathF.Max(forward - up, at));
            if (wanted == sum)
                return model;
        }
        var (neckHeld, headHeld) = (locked?.Invoke(neck) == true, locked?.Invoke(head) == true);
        if (neckHeld && headHeld)
            return model;
        float neckBend, headBend;
        if (neckHeld)
            (neckBend, headBend) = (neckAngles.Z, Inside(headLimit.SwingZ, wanted - neckAngles.Z));
        else if (headHeld)
            (neckBend, headBend) = (Inside(neckLimit.SwingZ, wanted - headAngles.Z), headAngles.Z);
        else if (plain)
            // The sum past its limit: both shrink by the same share.
            (neckBend, headBend) = (neckAngles.Z * wanted / sum, headAngles.Z * wanted / sum);
        else
        {
            // Scaling by wanted / sum could multiply the bends or flip them: the change is split instead.
            var (change, size) = (wanted - sum, MathF.Abs(neckAngles.Z) + MathF.Abs(headAngles.Z));
            var share = size > 1e-3f ? MathF.Abs(neckAngles.Z) / size : .5f;
            (neckBend, headBend) = (Inside(neckLimit.SwingZ, neckAngles.Z + change * share), Inside(headLimit.SwingZ, headAngles.Z + change * (1 - share)));
        }
        var target = (MotionTransform[])model.Clone();
        local[neck] = local[neck] with { Rotation = JointLimits.FromAngles(neckRest, neckAngles with { Z = neckBend }) };
        local[head] = local[head] with { Rotation = JointLimits.FromAngles(headRest, headAngles with { Z = headBend }) };
        // The head is below the neck (parents come first): one refresh from the neck carries both and everything under them.
        PinSolver.Refresh(skeleton, local, target, neck);
        return target;
    }

    /// <summary><paramref name="value"/> clamped to <paramref name="range"/> (taking in rest) less <see cref="FixMargin"/> at each edge (a tenth of a narrow range's width at most).</summary>
    private static float Inside(JointRange range, float value)
    {
        range = range.Taking(0);
        var margin = MathF.Min(FixMargin, NaturalPose.MarginShare * (range.Hi - range.Lo));
        return Math.Clamp(value, range.Lo + margin, range.Hi - margin);
    }

    // ---- Wording ----

    // Plain names for the bones the table lists, without the side.
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["j_sebo_a"] = "lower back", ["j_sebo_b"] = "middle back", ["j_sebo_c"] = "upper back", ["j_kubi"] = "neck", ["j_kao"] = "head",
        ["j_sako"] = "collarbone", ["j_ude_a"] = "shoulder", ["j_ude_b"] = "elbow", ["j_te"] = "wrist",
        ["j_asi_a"] = "hip", ["j_asi_b"] = "knee", ["j_asi_c"] = "calf", ["j_asi_d"] = "ankle", ["j_asi_e"] = "toe",
        ["j_oya_a"] = "thumb base", ["j_oya_b"] = "thumb",
    };

    private static readonly Dictionary<string, string> Fingers = new(StringComparer.Ordinal)
    {
        ["hito"] = "index finger", ["naka"] = "middle finger", ["kusu"] = "ring finger", ["ko"] = "little finger",
    };

    /// <summary>The bone's plain name with its side: "Left elbow", "Neck", "Right index fingertip"; another bone's readable name.</summary>
    public static string Name(string bone)
    {
        var side = SideOf(bone);
        var bare = side != null ? bone[..^2] : bone;
        var name = Names.GetValueOrDefault(bare) ?? FingerName(bare);
        if (name == null)
            return BoneNames.Readable(bone);
        var sided = side switch { MotionSide.Left => $"left {name}", MotionSide.Right => $"right {name}", _ => name };
        return char.ToUpperInvariant(sided[0]) + sided[1..];
    }

    /// <summary>A finger bone's name (<c>j_naka_a</c>, <c>iv_ko_c</c>), or null.</summary>
    private static string? FingerName(string bare)
    {
        var parts = bare.Split('_');
        if (parts.Length != 3 || parts[0] is not ("j" or "iv") || !Fingers.TryGetValue(parts[1], out var finger))
            return null;
        return parts[2] switch
        {
            "a" => $"{finger} base",
            "b" => $"{finger} middle joint",
            "c" => finger.Replace(" finger", " fingertip", StringComparison.Ordinal),
            _ => null,
        };
    }

    /// <summary>
    /// A depth under a body surface in whole centimetres, at least 1: "3 cm", or "more than 10 cm" for one read as deep as the check reads
    /// (<see cref="Contact.HandInside.Reach"/>), which is all a deeper one reads as.
    /// </summary>
    public static string Centimetres(float metres) =>
        metres >= Contact.HandInside.Reach * .999f ? $"more than {Contact.HandInside.Reach * 100:0} cm" : $"{Math.Max(1, (int)MathF.Round(metres * 100))} cm";

    /// <summary>The hint in plain words: "Left elbow bends backwards 18° past its range", "Left hand is 3 cm inside the body".</summary>
    public static string Describe(PoseHint hint)
    {
        var degrees = $"{Math.Max(1, (int)MathF.Round(hint.Degrees))}°";
        if (hint.Axis == HintAxis.HeadTilt)
            return $"Neck and head bend {degrees} too far together";
        if (hint.Axis == HintAxis.Inside)
            return $"{(hint.Side == MotionSide.Right ? "Right" : "Left")} hand is {Centimetres(hint.Degrees / 100)} inside {hint.Owner ?? "the body"}";
        var name = Name(hint.Bone);
        return hint.Axis switch
        {
            HintAxis.Twist => $"{name} twists {degrees} past its range",
            HintAxis.Side => $"{name} turns sideways {degrees} past its range",
            _ when hint.Backwards => $"{name} bends backwards {degrees} past its range",
            _ => $"{name} bends {degrees} past its range",
        };
    }
}

/// <summary>
/// The hints worked out per actor and the ones ignored: <see cref="For"/> shows an actor's last check less what Ignore took off it. Ignores last
/// until GPose ends (<see cref="Clear"/>) or the actor stops being tracked (<see cref="ForgetActor"/>). <see cref="Due"/> says when to check
/// again: never while a gesture is under way (no flicker mid-drag), once after the edits, the actor or the body's bones changed, and every
/// <see cref="Interval"/> frames otherwise, as the base pose moves without an edit (an animation played, paused or seeked, a motion freeze,
/// another plugin). The hands inside a body (<see cref="HintAxis.Inside"/>) come from a surface read off the frame (<see cref="StoreInside"/>) and
/// are kept apart: the checks in between keep them. Pure; the offline tests
/// compile this file.
/// </summary>
internal sealed class PoseHintBook
{
    /// <summary>Frames between checks when nothing changed (the base pose may have), and while a preview keeps changing the pose.</summary>
    public const int Interval = 15;

    private static readonly PoseHint[] None = [];

    private readonly Dictionary<int, List<PoseHint>> found = [];
    private readonly Dictionary<int, List<PoseHint>> inside = [];
    private readonly Dictionary<int, PoseHint[]> shown = [];
    private readonly Dictionary<int, HashSet<string>> ignored = [];

    // What the last check read: the actor, the edit store's snapshot, the body partial (a rebuild is a new one) and the frame.
    private int checkedActor = -1;
    private object? checkedEdits;
    private object? checkedPartial;
    private long checkedFrame = long.MinValue / 2;

    /// <summary>The actor's hints, worst first, less the ignored ones; the same array until they change. Empty before its first check.</summary>
    public IReadOnlyList<PoseHint> For(int actor) => shown.GetValueOrDefault(actor) ?? None;

    /// <summary>The keys (<see cref="PoseHint.Key"/>) ignored on the actor.</summary>
    public IReadOnlyCollection<string> IgnoredOn(int actor) => ignored.TryGetValue(actor, out var keys) ? keys : [];

    /// <summary>
    /// Whether <paramref name="actor"/>'s hints should be worked out again at <paramref name="frame"/>: not while <paramref name="busy"/> (a gesture under
    /// way); after <paramref name="edits"/>, <paramref name="partial"/> or the actor changed since the last check (at most every <see cref="Interval"/>
    /// frames while <paramref name="preview"/>, a preview that sends the pose again and again); and every <see cref="Interval"/> frames when nothing
    /// changed, since the base pose can move under the same edits. Compared by reference: a snapshot or a partial is a new object when it changes.
    /// </summary>
    public bool Due(int actor, object? edits, object? partial, long frame, bool busy, bool preview)
    {
        if (busy)
            return false;
        var waited = frame - checkedFrame >= Interval;
        var changed = actor != checkedActor || !ReferenceEquals(edits, checkedEdits) || !ReferenceEquals(partial, checkedPartial);
        return changed ? !preview || waited : waited;
    }

    /// <summary>Keeps a check's result for the actor and what it read (<see cref="Due"/>); the same hints as before keep the list <see cref="For"/> gives.</summary>
    public void Store(int actor, object? edits, object? partial, long frame, List<PoseHint> hints)
    {
        (checkedActor, checkedEdits, checkedPartial, checkedFrame) = (actor, edits, partial, frame);
        if (found.TryGetValue(actor, out var before) && before.SequenceEqual(hints))
            return;
        found[actor] = hints;
        Show(actor);
    }

    /// <summary>
    /// Keeps the hands' inside check for the actor in place of the last one. Whether it still reads the pose is its schedule's to say
    /// (<see cref="Contact.InsideSchedule"/>); the checks in between keep it.
    /// </summary>
    public void StoreInside(int actor, List<PoseHint> hints)
    {
        if (inside.TryGetValue(actor, out var before) && before.SequenceEqual(hints))
            return;
        inside[actor] = hints;
        Show(actor);
    }

    /// <summary>The next <see cref="Due"/> says yes whatever changed (a fix, a test asking).</summary>
    public void Invalidate() => checkedActor = -1;

    /// <summary>Stops showing the hint (its bone and axis) on the actor until GPose ends or the actor goes.</summary>
    public void Ignore(int actor, PoseHint hint)
    {
        if (!ignored.TryGetValue(actor, out var keys))
            ignored[actor] = keys = new HashSet<string>(StringComparer.Ordinal);
        if (keys.Add(hint.Key))
            Show(actor);
    }

    /// <summary>The actor stopped being tracked: its hints and ignores go.</summary>
    public void ForgetActor(int actor)
    {
        found.Remove(actor);
        inside.Remove(actor);
        shown.Remove(actor);
        ignored.Remove(actor);
        if (actor == checkedActor)
            Invalidate();
    }

    /// <summary>GPose ended: every actor's hints and ignores go.</summary>
    public void Clear()
    {
        found.Clear();
        inside.Clear();
        shown.Clear();
        ignored.Clear();
        Invalidate();
    }

    private void Show(int actor)
    {
        var (joints, hands) = (found.GetValueOrDefault(actor), inside.GetValueOrDefault(actor));
        if (joints == null && hands == null)
            return;
        var keys = ignored.GetValueOrDefault(actor);
        var all = (joints ?? []).Concat(hands ?? []).Where(hint => keys == null || !keys.Contains(hint.Key)).ToList();
        all.Sort(PoseHints.Worst);
        shown[actor] = [.. all];
    }
}

/// <summary>
/// How far the base pose under the edits still swings from where it is now (<see cref="BaseSwing.For"/>): for each bone and axis (twist,
/// side, bend; degrees), up to its most and down to its least over <see cref="BaseSwing.Window"/>, and the same for the neck and head's bends
/// together (a channel of its own, so the two moving against each other swing it not at all). All 0 for a still base. With
/// <paramref name="at"/> and <paramref name="tiltAt"/>, where the base itself is now (its angles as <see cref="JointLimits.Angles"/> gives
/// them), so the base's own excess can be told from the user's.
/// </summary>
internal sealed class BaseRoom(Vector3[] up, Vector3[] down, float tiltUp, float tiltDown, Vector3[]? at = null, float? tiltAt = null)
{
    public float TiltUp { get; } = tiltUp;

    public float TiltDown { get; } = tiltDown;

    /// <summary>The neck and head's bends' sum in the base now; null when not known.</summary>
    public float? TiltAt { get; } = tiltAt;

    /// <summary>The bone's room up and down, by the skeleton's index; none for a bone not read.</summary>
    public (Vector3 Up, Vector3 Down) Of(int bone) => bone >= 0 && bone < up.Length ? (up[bone], down[bone]) : (Vector3.Zero, Vector3.Zero);

    /// <summary>The bone's angles in the base now, by the skeleton's index; null when not known.</summary>
    public Vector3? At(int bone) => at != null && bone >= 0 && bone < at.Length ? at[bone] : null;
}

/// <summary>
/// How the posed actor's base pose swings by itself (an idle playing with no motion freeze, its elbow swinging some 18°): each limited bone's
/// local angles (twist, side, bend, <see cref="JointLimits.Angles"/>) and the neck and head's bends together, read every frame off the base
/// pose under the edits (<see cref="Add"/>), each unwrapped against the read before so a twist across ±180° stays one run; their least and
/// most per <see cref="Bucket"/> of time over the last <see cref="Window"/> seconds, and the latest read, give where the base is in its cycle
/// (<see cref="For"/>). The hints read an edit at the base's worst phase and Fix places it so that phase stays in range
/// (<see cref="PoseHints.Check"/>, <see cref="PoseHints.Fixed"/>), so the animation's own motion never counts against the user's edit. The
/// base pose is the game's, before the edits, so an edit, an undo, a Reset or an import leaves the reads as they are. One actor at a time:
/// another actor or another skeleton starts it again, as do <see cref="Reset"/> (GPose ended) and <see cref="ForgetActor"/> (the actor went).
/// Memory is fixed by the window and the bones, whatever the frame rate.
/// <list type="bullet">
/// <item>Warm-up: the room is what the reads so far show, so in the first cycle after a start it can be less than the whole swing (none with
/// under two reads).</item>
/// <item>Freeze: a base pose that hasn't moved at all since a read at least <see cref="SameRead"/> and at most <see cref="Gap"/> seconds
/// before (motion frozen or paused) drops the older reads, so its room is none, as before. After a longer gap (the window closed, the actor
/// not read) only the reads older than the window go.</item>
/// <item>Left as they are: a cycle longer than the window shows only the part of it the window holds, and a base that holds still for a
/// while inside its cycle (still segments, a pose held between moves) keeps the room it swung before, as long as the window holds that.</item>
/// <item>The window's oldest bucket can hold reads up to <see cref="Bucket"/> older than the window.</item>
/// </list>
/// Pure; the offline tests compile this file.
/// </summary>
internal sealed class BaseSwing
{
    /// <summary>How long the swing is read over, in seconds: about one cycle of a GPose idle.</summary>
    public const double Window = 10;

    /// <summary>Reads nearer together than this, in seconds, are one read: an unchanged pose there isn't a frozen one.</summary>
    public const double SameRead = .1;

    /// <summary>Reads farther apart than this, in seconds, aren't compared for a freeze.</summary>
    public const double Gap = 1;

    /// <summary>How much time, in seconds, one bucket's least and most take in.</summary>
    public const double Bucket = .1;

    // Buckets in the ring: the window's and one more, so the oldest one partly in it is still held.
    private const int Buckets = (int)(Window / Bucket) + 1;

    // Per bucket: which one it holds (by its start, in buckets; long.MinValue for none), its reads, and per bone read its least and most,
    // bucket-major; the tilt's least and most.
    private readonly long[] held = new long[Buckets];
    private readonly int[] reads = new int[Buckets];
    private Vector3[] least = [], most = [];
    private readonly float[] tiltLeast = new float[Buckets], tiltMost = new float[Buckets];
    // The latest read and the one being taken (swapped after each, so neither is made again per frame).
    private Vector3[] newest = [], reading = [];
    private double newestTime;
    private float newestTilt;
    private bool hasNewest;
    private int actor = -1;
    private SkeletonDescription? skeleton;
    // The bones read (those with a parent and a range), and the neck's and head's places among them (-1 without).
    private int[] bones = [];
    private int neck = -1, head = -1;
    private BaseRoom? room;

    public BaseSwing() => Array.Fill(held, long.MinValue);

    /// <summary>
    /// Takes <paramref name="basePose"/> (model space, indexed like <paramref name="skeleton"/>) as <paramref name="actor"/>'s base pose at
    /// <paramref name="seconds"/>, forgetting what is older than <see cref="Window"/>; another actor or skeleton than the last starts again.
    /// Reads only the limited bones' local turns into arrays it keeps, so it runs every frame.
    /// </summary>
    public void Add(int actor, SkeletonDescription skeleton, MotionTransform[] basePose, double seconds)
    {
        if (basePose.Length != skeleton.Bones.Length)
            return;
        if (actor != this.actor || !ReferenceEquals(skeleton, this.skeleton))
        {
            Reset();
            (this.actor, this.skeleton) = (actor, skeleton);
            bones = [.. Enumerable.Range(0, skeleton.Bones.Length).Where(b => skeleton.Bones[b].Parent >= 0 && JointLimits.For(skeleton, b) != null)];
            var index = MotionMath.Index(skeleton);
            (neck, head) = (index.TryGetValue("j_kubi", out var n) ? Array.IndexOf(bones, n) : -1, index.TryGetValue("j_kao", out var h) ? Array.IndexOf(bones, h) : -1);
            (newest, reading) = (new Vector3[bones.Length], new Vector3[bones.Length]);
            (least, most) = (new Vector3[Buckets * bones.Length], new Vector3[Buckets * bones.Length]);
        }
        for (var i = 0; i < bones.Length; i++)
        {
            var bone = skeleton.Bones[bones[i]];
            var at = JointLimits.Angles(bone.Reference.Rotation, MotionMath.Relative(basePose[bone.Parent], basePose[bones[i]]).Rotation);
            reading[i] = hasNewest ? Unwrapped(at, newest[i]) : at;
        }
        var tilt = neck >= 0 && head >= 0 ? reading[neck].Z + reading[head].Z : 0;
        if (hasNewest && newest.AsSpan().SequenceEqual(reading))
        {
            var since = seconds - newestTime;
            if (since < SameRead)
                return;
            // Not moved at all: the motion is frozen or paused, and what it swung before is no longer under the edits.
            if (since <= Gap)
                Array.Fill(held, long.MinValue);
        }
        var id = (long)Math.Floor(seconds / Bucket);
        var slot = (int)(((id % Buckets) + Buckets) % Buckets);
        var start = slot * bones.Length;
        if (held[slot] != id)
        {
            (held[slot], reads[slot], tiltLeast[slot], tiltMost[slot]) = (id, 0, tilt, tilt);
            reading.CopyTo(least, start);
            reading.CopyTo(most, start);
        }
        for (var i = 0; i < bones.Length; i++)
            (least[start + i], most[start + i]) = (Vector3.Min(least[start + i], reading[i]), Vector3.Max(most[start + i], reading[i]));
        (tiltLeast[slot], tiltMost[slot]) = (MathF.Min(tiltLeast[slot], tilt), MathF.Max(tiltMost[slot], tilt));
        reads[slot]++;
        (newest, reading) = (reading, newest);
        (newestTime, newestTilt, hasNewest) = (seconds, tilt, true);
        room = null;
    }

    /// <summary><paramref name="at"/> with each angle moved by whole turns to lie within half a turn of <paramref name="before"/>.</summary>
    private static Vector3 Unwrapped(Vector3 at, Vector3 before) => at + 360 * new Vector3(
        MathF.Round((before.X - at.X) / 360), MathF.Round((before.Y - at.Y) / 360), MathF.Round((before.Z - at.Z) / 360));

    /// <summary>The base's room from its latest read for <paramref name="actor"/> on <paramref name="skeleton"/>, for the checker and Fix; null when it isn't the one read or has under two reads.</summary>
    public BaseRoom? For(int actor, SkeletonDescription skeleton)
    {
        if (actor != this.actor || !ReferenceEquals(skeleton, this.skeleton) || !hasNewest)
            return null;
        if (room != null)
            return room;
        var (now, oldest) = ((long)Math.Floor(newestTime / Bucket), (long)Math.Floor((newestTime - Window) / Bucket));
        var (low, high) = (newest.ToArray(), newest.ToArray());
        var (tiltLow, tiltHigh, count) = (newestTilt, newestTilt, 0);
        for (var slot = 0; slot < Buckets; slot++)
        {
            if (held[slot] < oldest || held[slot] > now)
                continue;
            count += reads[slot];
            for (var i = 0; i < bones.Length; i++)
                (low[i], high[i]) = (Vector3.Min(low[i], least[slot * bones.Length + i]), Vector3.Max(high[i], most[slot * bones.Length + i]));
            (tiltLow, tiltHigh) = (MathF.Min(tiltLow, tiltLeast[slot]), MathF.Max(tiltHigh, tiltMost[slot]));
        }
        if (count < 2)
            return null;
        var (up, down, at) = (new Vector3[skeleton.Bones.Length], new Vector3[skeleton.Bones.Length], new Vector3[skeleton.Bones.Length]);
        for (var i = 0; i < bones.Length; i++)
            (up[bones[i]], down[bones[i]], at[bones[i]]) = (high[i] - newest[i], newest[i] - low[i], Wrapped(newest[i]));
        return room = new BaseRoom(up, down, tiltHigh - newestTilt, newestTilt - tiltLow, at,
            neck >= 0 && head >= 0 ? Wrapped(newest[neck]).Z + Wrapped(newest[head]).Z : null);
    }

    /// <summary><paramref name="at"/> back within half a turn of 0, as <see cref="JointLimits.Angles"/> gives angles.</summary>
    private static Vector3 Wrapped(Vector3 at) => at - 360 * new Vector3(MathF.Round(at.X / 360), MathF.Round(at.Y / 360), MathF.Round(at.Z / 360));

    /// <summary>Forgets every read: GPose ended.</summary>
    public void Reset()
    {
        Array.Fill(held, long.MinValue);
        (room, actor, skeleton, bones, neck, head, hasNewest) = (null, -1, null, [], -1, -1, false);
    }

    /// <summary>Forgets the reads when they are <paramref name="actor"/>'s.</summary>
    public void ForgetActor(int actor)
    {
        if (actor == this.actor)
            Reset();
    }
}