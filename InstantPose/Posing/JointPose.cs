using System.Collections.Immutable;
using System.Numerics;

namespace InstantPose.Posing;

/// <summary>A body point a pose-estimation model finds, or a user marks on an image: the head, the arms, the hands, the legs and the feet.</summary>
internal enum BodyJoint
{
    Nose, LeftEar, RightEar,
    LeftShoulder, RightShoulder, LeftElbow, RightElbow, LeftWrist, RightWrist,
    LeftIndex, RightIndex, LeftPinky, RightPinky,
    LeftHip, RightHip, LeftKnee, RightKnee, LeftAnkle, RightAnkle,
    LeftHeel, RightHeel, LeftToe, RightToe,
}

/// <summary>
/// One joint: where it is in the camera's frame (+X to the image's right, +Y up, +Z toward the camera, any unit) and how sure the
/// source is of it, 0 to 1. Only directions between joints count, never their distances.
/// </summary>
internal readonly record struct JointSample(Vector3 Position, float Visibility);

/// <summary>How <see cref="JointPose.Build"/> reads joints.</summary>
internal sealed record JointPoseOptions
{
    /// <summary>A joint less sure than this counts as unseen: no bone that uses it is written.</summary>
    public float MinVisibility { get; init; } = 0.5f;

    /// <summary>Under this bend, in degrees, an elbow or a knee counts as straight: its hinge says nothing, so the reference's twist stays.</summary>
    public float MinBendDegrees { get; init; } = 12f;

    /// <summary>The head turned this many degrees more about its own left-right axis, positive tipping the chin down: a calibration for where the nose sits.</summary>
    public float HeadPitchDegrees { get; init; }

    /// <summary>The chest turned this many degrees more about its own left-right axis, positive tipping it forward: a calibration for the trunk's lean.</summary>
    public float ChestPitchDegrees { get; init; }
}

/// <summary>
/// Turns named body joints (from a pose-estimation model, or marked by hand on an image) into a pose: the model-space rotations of the
/// trunk, head, arm, hand, leg and foot bones, each a model-space turn on the left of the reference pose's rotation (as
/// <see cref="MotionMath.Compose"/> and <see cref="PinSolver"/> turn bones), with the reference's position and a scale of one, for a
/// rotation-only import. A bone is written only when every joint it uses is seen and the reference has the bones it is measured on;
/// a bone left out is absent from the pose. Every bone's X runs along it; an elbow bends about its own -Z and a knee about its own +Z
/// (the Brio rest poses measure both on either side). The joints first lose their turn about +Y (<see cref="Align"/>), so a photo
/// taken from any side poses the character facing the same way; pitch and roll stay. The arm's helpers follow the bones they hang from
/// as game-made clips hold them (<see cref="Helpers"/>); other helpers, the clavicles, fingers, toes and the face aren't posed. Pure;
/// the offline tests compile this file.
/// </summary>
internal static class JointPose
{
    // A hip or shoulder line whose level part is shorter than this share of it is too steep to tell where the body faces.
    private const float LevelShare = 0.3f;
    // The spine's middle bones turn this share of the way from the pelvis to the chest; the knee's helper this share from thigh to shin.
    private const float SpineLow = 1f / 3, SpineHigh = 2f / 3, Knee = 0.34f;
    // The shoulder's helper twists back this share of the upper arm's twist (game clips: per clip median 0.43, pooled 0.58).
    private const float ShoulderTwist = 0.5f;

    /// <summary>
    /// The pose <paramref name="joints"/> show, on <paramref name="reference"/>: a pose with each bone's model-space position and
    /// rotation (the Brio T-pose, or the actor's own rest). Bones that can't be measured are left out; the result may have none.
    /// </summary>
    public static PoseFile Build(IReadOnlyDictionary<BodyJoint, JointSample> joints, PoseFile reference, JointPoseOptions? options = null)
    {
        options ??= new JointPoseOptions();
        var pose = new Work(Align(joints, reference, options), joints, reference, options);
        var (pelvis, chest) = Trunk(pose);
        Head(pose, chest);
        foreach (var (side, left) in new[] { ("_l", true), ("_r", false) })
        {
            Arm(pose, side, left);
            Helpers(pose, side, chest);
            Leg(pose, side, left);
        }
        return new PoseFile("Instant", pose.Bones.ToImmutable());
    }

    /// <summary>
    /// <paramref name="joints"/> turned about +Y so the hips' level line (the shoulders' when a hip is unseen or the line too steep)
    /// points as the reference's does (its <c>j_asi_a</c> or <c>j_ude_a</c> pair; +X, the character's left, when it lacks them).
    /// Pitch and roll stay, so a pose lying or leaning still does. Unchanged when neither line can tell.
    /// </summary>
    public static IReadOnlyDictionary<BodyJoint, Vector3> Align(IReadOnlyDictionary<BodyJoint, JointSample> joints, PoseFile reference,
        JointPoseOptions? options = null)
    {
        options ??= new JointPoseOptions();
        var turn = Heading(joints, reference, options);
        return joints.ToDictionary(pair => pair.Key, pair => Vector3.Transform(pair.Value.Position, turn));
    }

    private static Quaternion Heading(IReadOnlyDictionary<BodyJoint, JointSample> joints, PoseFile reference, JointPoseOptions options)
    {
        (BodyJoint Left, BodyJoint Right, string Bone)[] lines = [(BodyJoint.LeftHip, BodyJoint.RightHip, "j_asi_a"), (BodyJoint.LeftShoulder, BodyJoint.RightShoulder, "j_ude_a")];
        foreach (var (left, right, bone) in lines)
        {
            if (!Seen(joints, options, left) || !Seen(joints, options, right) || Level(joints[left].Position - joints[right].Position) is not { } have)
                continue;
            var want = reference.Bones.TryGetValue(bone + "_l", out var l) && reference.Bones.TryGetValue(bone + "_r", out var r) &&
                       Level(l.Position - r.Position) is { } line
                ? line
                : Vector3.UnitX;
            return Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw(want) - Yaw(have));
        }
        return Quaternion.Identity;
    }

    /// <summary>The level part of <paramref name="line"/>, or null when that is too short a share of it to trust.</summary>
    private static Vector3? Level(Vector3 line)
    {
        var level = line with { Y = 0 };
        return level.Length() >= LevelShare * line.Length() && level.LengthSquared() > 0 ? level : null;
    }

    /// <summary>How far a level direction is turned about +Y from +X: a turn about +Y by an angle adds that angle.</summary>
    private static float Yaw(Vector3 level) => MathF.Atan2(-level.Z, level.X);

    private static bool Seen(IReadOnlyDictionary<BodyJoint, JointSample> joints, JointPoseOptions options, BodyJoint joint) =>
        joints.TryGetValue(joint, out var sample) && sample.Visibility >= options.MinVisibility &&
        float.IsFinite(sample.Position.X) && float.IsFinite(sample.Position.Y) && float.IsFinite(sample.Position.Z);

    /// <summary>
    /// The pelvis (<c>j_kosi</c>) and the chest (<c>j_sebo_c</c>) from the hip and shoulder lines, each held upright by the line from
    /// the hips' middle to the shoulders' (+Y, for the joints and the reference alike, when any of the four is unseen); the chest then
    /// pitched by <see cref="JointPoseOptions.ChestPitchDegrees"/>. The spine's middle bones share the turn between them. Returns both
    /// turns, null where unmeasured.
    /// </summary>
    private static (Quaternion? Pelvis, Quaternion? Chest) Trunk(Work pose)
    {
        var hips = pose.Seen(BodyJoint.LeftHip, BodyJoint.RightHip) && pose.Has("j_asi_a_l", "j_asi_a_r");
        var shoulders = pose.Seen(BodyJoint.LeftShoulder, BodyJoint.RightShoulder) && pose.Has("j_ude_a_l", "j_ude_a_r");
        var up = Vector3.UnitY;
        var restUp = Vector3.UnitY;
        if (hips && shoulders)
        {
            up = (pose[BodyJoint.LeftShoulder] + pose[BodyJoint.RightShoulder] - pose[BodyJoint.LeftHip] - pose[BodyJoint.RightHip]) / 2;
            restUp = (pose.At("j_ude_a_l") + pose.At("j_ude_a_r") - pose.At("j_asi_a_l") - pose.At("j_asi_a_r")) / 2;
        }
        var pelvis = hips
            ? Delta(Frame(pose[BodyJoint.LeftHip] - pose[BodyJoint.RightHip], up), Frame(pose.At("j_asi_a_l") - pose.At("j_asi_a_r"), restUp))
            : null;
        var chest = shoulders
            ? Delta(Frame(pose[BodyJoint.LeftShoulder] - pose[BodyJoint.RightShoulder], up), Frame(pose.At("j_ude_a_l") - pose.At("j_ude_a_r"), restUp))
            : null;
        // Skipped at 0 so the turn stays bit for bit what it was without the option.
        if (chest is { } measured && pose.Options.ChestPitchDegrees != 0)
            chest = Quaternion.Normalize(measured * Quaternion.CreateFromAxisAngle(Vector3.UnitX, pose.Options.ChestPitchDegrees * MathF.PI / 180));
        if (pelvis is { } p)
            pose.Write("j_kosi", p);
        if (chest is { } c)
        {
            pose.Write("j_sebo_c", c);
            if (pelvis is { } low)
            {
                pose.Write("j_sebo_a", MotionMath.Slerp(low, c, SpineLow));
                pose.Write("j_sebo_b", MotionMath.Slerp(low, c, SpineHigh));
            }
        }
        return (pelvis, chest);
    }

    /// <summary>
    /// The head (<c>j_kao</c>) from the ears and the nose: the ear line is its left, the nose its front, measured against a reference
    /// head that faces +Z with its ears level along X; then pitched by <see cref="JointPoseOptions.HeadPitchDegrees"/>. The neck
    /// (<c>j_kubi</c>) takes half the turn from the chest to the head.
    /// </summary>
    private static void Head(Work pose, Quaternion? chest)
    {
        if (!pose.Seen(BodyJoint.Nose, BodyJoint.LeftEar, BodyJoint.RightEar))
            return;
        var ears = pose[BodyJoint.LeftEar] - pose[BodyJoint.RightEar];
        var forward = pose[BodyJoint.Nose] - (pose[BodyJoint.LeftEar] + pose[BodyJoint.RightEar]) / 2;
        // Against Frame(UnitX, UnitY), which is no turn.
        if (Frame(ears, Vector3.Cross(forward, ears)) is not { } face)
            return;
        var head = Quaternion.Normalize(face * Quaternion.CreateFromAxisAngle(Vector3.UnitX, pose.Options.HeadPitchDegrees * MathF.PI / 180));
        pose.Write("j_kao", head);
        if (chest is { } c)
            pose.Write("j_kubi", MotionMath.Slerp(c, head, 0.5f));
    }

    /// <summary>The upper arm and forearm (<see cref="Limb"/>), then the hand (<c>j_te</c>) from the wrist, index and pinky.</summary>
    private static void Arm(Work pose, string side, bool left)
    {
        var (shoulder, elbow, wrist) = left
            ? (BodyJoint.LeftShoulder, BodyJoint.LeftElbow, BodyJoint.LeftWrist)
            : (BodyJoint.RightShoulder, BodyJoint.RightElbow, BodyJoint.RightWrist);
        Limb(pose, shoulder, elbow, wrist, "j_ude_a" + side, "j_ude_b" + side, "j_ude_b" + side, "j_te" + side, -Vector3.UnitZ, null);

        var (index, pinky) = left ? (BodyJoint.LeftIndex, BodyJoint.LeftPinky) : (BodyJoint.RightIndex, BodyJoint.RightPinky);
        string hand = "j_te" + side, first = "j_hito_a" + side, last = "j_ko_a" + side;
        if (!pose.Seen(wrist, index, pinky) || !pose.Has(hand, first, last))
            return;
        if (Delta(Palm(pose[wrist], pose[index], pose[pinky]), Palm(pose.At(hand), pose.At(first), pose.At(last))) is { } turn)
            pose.Write(hand, turn);
    }

    /// <summary>
    /// The arm's helpers where game-made clips hold them (vault note "Arm and Leg Joint Ranges"), each against rest, the reference's local
    /// turn under its parent: the shoulder's (<c>n_hkata</c>) twisted back <see cref="ShoulderTwist"/> of the upper arm's twist about its
    /// own X, its clavicle following <paramref name="chest"/> as the reference holds it, with no swing; the elbow's (<c>n_hhiji</c>) halfway
    /// between the upper arm and the forearm, half of the forearm's turn from rest back, as Instant Edit's <c>NaturalJoints</c> puts it;
    /// the wrist's (<c>n_hte</c>) rolled half the hand's roll about the forearm (<see cref="MotionMath.HelperTurn(Vector3, Quaternion, Quaternion, Quaternion)"/>).
    /// Each only once the bones it follows are written and the reference has it.
    /// </summary>
    private static void Helpers(Work pose, string side, Quaternion? chest)
    {
        string upper = "j_ude_a" + side, lower = "j_ude_b" + side, hand = "j_te" + side;
        string shoulder = "n_hkata" + side, elbow = "n_hhiji" + side, wrist = "n_hte" + side;
        if (pose.Posed(upper) is not { } arm)
            return;
        var armRest = pose.Turn(upper);
        if (pose.Has(shoulder))
        {
            // The upper arm's turn from rest in its own frame, under a clavicle turned with the chest.
            var own = Quaternion.Normalize(Quaternion.Inverse(armRest) * Quaternion.Inverse(chest ?? Quaternion.Identity) * arm);
            pose.Set(shoulder, arm * Local(armRest, pose.Turn(shoulder)) * MotionMath.Pow(TwistX(own), -ShoulderTwist));
        }
        if (pose.Posed(lower) is not { } forearm)
            return;
        var forearmRest = pose.Turn(lower);
        if (pose.Has(elbow))
            pose.Set(elbow, forearm * MotionMath.Pow(Quaternion.Inverse(Local(arm, forearm)) * Local(armRest, forearmRest), .5f) * Local(forearmRest, pose.Turn(elbow)));
        if (pose.Posed(hand) is { } palm && pose.Has(wrist))
        {
            var axis = Vector3.Transform(pose.At(hand) - pose.At(lower), Quaternion.Inverse(forearmRest));
            pose.Set(wrist, forearm * MotionMath.HelperTurn(axis, Local(forearmRest, pose.Turn(hand)), Local(forearm, palm), Local(forearmRest, pose.Turn(wrist))));
        }
    }

    /// <summary>A child's turn in its parent's frame, from both model-space turns.</summary>
    private static Quaternion Local(Quaternion parent, Quaternion child) => Quaternion.Normalize(Quaternion.Inverse(parent) * child);

    /// <summary><paramref name="turn"/>'s twist about its own X (the swing-twist split); none when it is a half-turn swing.</summary>
    private static Quaternion TwistX(Quaternion turn)
    {
        var twist = new Quaternion(turn.X, 0, 0, turn.W);
        return twist.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(twist);
    }

    /// <summary>A hand's frame: X from the wrist to between the index and pinky's roots, Y across the palm.</summary>
    private static Quaternion? Palm(Vector3 wrist, Vector3 index, Vector3 pinky) =>
        Frame((index + pinky) / 2 - wrist, Vector3.Cross(index - wrist, pinky - wrist));

    /// <summary>
    /// The thigh and shin (<see cref="Limb"/>), with the knee's helper (<c>j_asi_b</c>) part way between them, then the foot
    /// (<c>j_asi_d</c>) from the ankle, heel and toe, against the reference foot held with its heel straight down.
    /// </summary>
    private static void Leg(Work pose, string side, bool left)
    {
        var (hip, knee, ankle) = left
            ? (BodyJoint.LeftHip, BodyJoint.LeftKnee, BodyJoint.LeftAnkle)
            : (BodyJoint.RightHip, BodyJoint.RightKnee, BodyJoint.RightAnkle);
        Limb(pose, hip, knee, ankle, "j_asi_a" + side, "j_asi_b" + side, "j_asi_c" + side, "j_asi_d" + side, Vector3.UnitZ, "j_asi_b" + side);

        var (heel, toe) = left ? (BodyJoint.LeftHeel, BodyJoint.LeftToe) : (BodyJoint.RightHeel, BodyJoint.RightToe);
        string foot = "j_asi_d" + side, toes = "j_asi_e" + side;
        if (!pose.Seen(ankle, heel, toe) || !pose.Has(foot, toes))
            return;
        if (Delta(Frame(pose[toe] - pose[ankle], pose[heel] - pose[ankle]), Frame(pose.At(toes) - pose.At(foot), -Vector3.UnitY)) is { } turn)
            pose.Write(foot, turn);
    }

    /// <summary>
    /// A two-bone limb: <paramref name="upper"/> runs from the <paramref name="top"/> joint to the <paramref name="middle"/> one (its
    /// reference from <paramref name="upper"/> to <paramref name="upperEnd"/>), <paramref name="lower"/> from there to the
    /// <paramref name="end"/> (its reference from <paramref name="lower"/> to <paramref name="lowerEnd"/>). Bent at least
    /// <see cref="JointPoseOptions.MinBendDegrees"/>, both bones turn so the hinge, <paramref name="hinge"/> in the lower bone's frame,
    /// lies across the bend. Straighter, or with the end unseen, each bone takes the smallest turn onto its direction, so the twist
    /// stays the reference's. <paramref name="blend"/>, when given, takes <see cref="Knee"/> of the way from the upper's turn to the lower's.
    /// </summary>
    private static void Limb(Work pose, BodyJoint top, BodyJoint middle, BodyJoint end, string upper, string upperEnd, string lower,
        string lowerEnd, Vector3 hinge, string? blend)
    {
        if (!pose.Seen(top, middle) || !pose.Has(upper, upperEnd))
            return;
        var u = pose[middle] - pose[top];
        var restU = pose.At(upperEnd) - pose.At(upper);
        if (!(u.LengthSquared() > 0) || !(restU.LengthSquared() > 0))
            return;
        Quaternion? below = null;
        Quaternion above;
        var f = pose.Seen(end) ? pose[end] - pose[middle] : Vector3.Zero;
        if (f.LengthSquared() > 0 && pose.Has(lower, lowerEnd))
        {
            var restF = pose.At(lowerEnd) - pose.At(lower);
            var pole = Vector3.Cross(u, f);
            var restPole = Vector3.Transform(hinge, pose.Turn(lower));
            if (Degrees(u, f) >= pose.Options.MinBendDegrees &&
                Delta(Frame(u, pole), Frame(restU, restPole)) is { } bentAbove && Delta(Frame(f, pole), Frame(restF, restPole)) is { } bentBelow)
                (above, below) = (bentAbove, bentBelow);
            else
            {
                above = PinSolver.Between(restU, u);
                below = Quaternion.Normalize(PinSolver.Between(Vector3.Transform(restF, above), f) * above);
            }
        }
        else
            above = PinSolver.Between(restU, u);
        pose.Write(upper, above);
        if (below is not { } turn)
            return;
        pose.Write(lower, turn);
        if (blend != null)
            pose.Write(blend, MotionMath.Slerp(above, turn, Knee));
    }

    /// <summary>The angle between two directions, in degrees.</summary>
    private static float Degrees(Vector3 a, Vector3 b) => MathF.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b)) * 180 / MathF.PI;

    /// <summary>
    /// The turn whose X is <paramref name="primary"/>'s direction and whose Y is <paramref name="secondary"/> made square to it (Z
    /// completing them); null when either gives no direction.
    /// </summary>
    private static Quaternion? Frame(Vector3 primary, Vector3 secondary)
    {
        if (!(primary.LengthSquared() > 0))
            return null;
        var x = Vector3.Normalize(primary);
        var square = secondary - Vector3.Dot(secondary, x) * x;
        // Along the primary, or nearly: no direction across it.
        if (!(square.Length() > 1e-4f * secondary.Length()))
            return null;
        var y = Vector3.Normalize(square);
        var z = Vector3.Cross(x, y);
        // Rows are where the axes go: Vector3.Transform multiplies a row vector.
        var rows = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rows));
    }

    /// <summary>The model-space turn taking frame <paramref name="reference"/> onto <paramref name="target"/>; null when either is.</summary>
    private static Quaternion? Delta(Quaternion? target, Quaternion? reference) =>
        target is { } t && reference is { } r ? Quaternion.Normalize(t * Quaternion.Inverse(r)) : null;

    /// <summary>One build: the aligned joints, what is seen, the reference's bones, and the bones written so far.</summary>
    private sealed class Work(IReadOnlyDictionary<BodyJoint, Vector3> aligned, IReadOnlyDictionary<BodyJoint, JointSample> joints, PoseFile reference,
        JointPoseOptions options)
    {
        public readonly ImmutableDictionary<string, MotionTransform>.Builder Bones = ImmutableDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);

        public JointPoseOptions Options => options;

        /// <summary>A joint's aligned position.</summary>
        public Vector3 this[BodyJoint joint] => aligned[joint];

        public bool Seen(params BodyJoint[] needed) => needed.All(joint => JointPose.Seen(joints, options, joint));

        /// <summary>Whether the reference has every bone in <paramref name="names"/>.</summary>
        public bool Has(params string[] names) => names.All(reference.Bones.ContainsKey);

        /// <summary>A reference bone's model-space position and rotation.</summary>
        public Vector3 At(string bone) => reference.Bones[bone].Position;

        public Quaternion Turn(string bone) => Quaternion.Normalize(reference.Bones[bone].Rotation);

        /// <summary>Writes <paramref name="bone"/> turned by <paramref name="delta"/> in model space from the reference; nothing when the reference lacks it.</summary>
        public void Write(string bone, Quaternion delta)
        {
            if (reference.Bones.TryGetValue(bone, out var rest))
                Set(bone, delta * Quaternion.Normalize(rest.Rotation));
        }

        /// <summary>Writes <paramref name="bone"/>, which the reference has, with model-space rotation <paramref name="rotation"/>.</summary>
        public void Set(string bone, Quaternion rotation) =>
            Bones[bone] = new MotionTransform(reference.Bones[bone].Position, Quaternion.Normalize(rotation), Vector3.One);

        /// <summary>A written bone's model-space rotation; null when it isn't written.</summary>
        public Quaternion? Posed(string bone) => Bones.TryGetValue(bone, out var written) ? Quaternion.Normalize(written.Rotation) : null;
    }
}
