using System.Collections.Immutable;
using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Tests.Support;

/// <summary>
/// Where a pose built by <see cref="JointPose"/> puts the body's joints: forward kinematics over the chains it writes, on the reference's
/// bone offsets. A bone the pose has takes its rotation; one it lacks keeps its reference turn relative to its parent (the importer
/// keeps the actor's current one, the same when the actor stands in the reference pose). The joints are read off the bones as
/// <see cref="JointPose"/> measures them, so its directions come back: the knee is the thigh's end (<c>j_asi_b</c>) and the ankle the
/// knee plus the shin bone (<c>j_asi_c</c> to <c>j_asi_d</c>), leaving out the 6 cm step from <c>j_asi_b</c> to <c>j_asi_c</c>; the
/// nose, the ears and the heel sit at fixed offsets in the head's and the foot's frames.
/// </summary>
internal static class JointRig
{
    /// <summary>The nose's reach in front of the head bone, half the ears' span, and the heel's drop below the ankle, in metres.</summary>
    public const float NoseReach = 0.1f, EarHalf = 0.07f, HeelDrop = 0.06f;

    /// <summary>
    /// The chains, each bone after its parent. The trunk, the legs to <c>j_asi_d</c>, the arms to <c>j_te</c> and the neck as the
    /// IK tests' body has them; the toes under the foot and the index and pinky under the hand assumed (no rig here has them).
    /// </summary>
    public static readonly (string Bone, string? Parent)[] Chains =
    [
        ("n_hara", null),
        ("j_kosi", "n_hara"),
        ("j_sebo_a", "n_hara"), ("j_sebo_b", "j_sebo_a"), ("j_sebo_c", "j_sebo_b"), ("j_kubi", "j_sebo_c"), ("j_kao", "j_kubi"),
        .. Side("_l"), .. Side("_r"),
    ];

    private static (string, string?)[] Side(string s) =>
    [
        ("j_sako" + s, "j_sebo_c"), ("j_ude_a" + s, "j_sako" + s), ("j_ude_b" + s, "j_ude_a" + s), ("j_te" + s, "j_ude_b" + s),
        ("j_hito_a" + s, "j_te" + s), ("j_ko_a" + s, "j_te" + s),
        ("j_asi_a" + s, "j_kosi"), ("j_asi_b" + s, "j_asi_a" + s), ("j_asi_c" + s, "j_asi_b" + s), ("j_asi_d" + s, "j_asi_c" + s), ("j_asi_e" + s, "j_asi_d" + s),
    ];

    /// <summary>The chains' model-space transforms once <paramref name="pose"/> is applied to <paramref name="reference"/>.</summary>
    public static Dictionary<string, MotionTransform> Posed(PoseFile pose, PoseFile reference)
    {
        // Each bone's model-space turn from its reference rotation.
        var turns = new Dictionary<string, Quaternion>(StringComparer.Ordinal);
        var result = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
        foreach (var (bone, parent) in Chains)
        {
            if (!reference.Bones.TryGetValue(bone, out var rest))
                continue;
            var rotation = Quaternion.Normalize(rest.Rotation);
            var above = parent != null && result.ContainsKey(parent) ? turns[parent] : Quaternion.Identity;
            var at = parent != null && result.TryGetValue(parent, out var up)
                ? up.Position + Vector3.Transform(rest.Position - reference.Bones[parent].Position, above)
                : rest.Position;
            var turn = pose.Bones.TryGetValue(bone, out var written) ? Quaternion.Normalize(Quaternion.Normalize(written.Rotation) * Quaternion.Inverse(rotation)) : above;
            turns[bone] = turn;
            result[bone] = new MotionTransform(at, Quaternion.Normalize(turn * rotation), Vector3.One);
        }
        return result;
    }

    /// <summary>The body's joints on <paramref name="posed"/> (from <see cref="Posed"/>), in model space.</summary>
    public static Dictionary<BodyJoint, Vector3> Joints(IReadOnlyDictionary<string, MotionTransform> posed, PoseFile reference)
    {
        Quaternion Turn(string bone) => Quaternion.Normalize(posed[bone].Rotation * Quaternion.Inverse(Quaternion.Normalize(reference.Bones[bone].Rotation)));
        Vector3 Rest(string bone) => reference.Bones[bone].Position;
        var joints = new Dictionary<BodyJoint, Vector3>();
        var head = posed["j_kao"].Position;
        joints[BodyJoint.Nose] = head + Vector3.Transform(Vector3.UnitZ * NoseReach, Turn("j_kao"));
        joints[BodyJoint.LeftEar] = head + Vector3.Transform(Vector3.UnitX * EarHalf, Turn("j_kao"));
        joints[BodyJoint.RightEar] = head - Vector3.Transform(Vector3.UnitX * EarHalf, Turn("j_kao"));
        foreach (var left in new[] { true, false })
        {
            var s = left ? "_l" : "_r";
            joints[left ? BodyJoint.LeftShoulder : BodyJoint.RightShoulder] = posed["j_ude_a" + s].Position;
            joints[left ? BodyJoint.LeftElbow : BodyJoint.RightElbow] = posed["j_ude_b" + s].Position;
            joints[left ? BodyJoint.LeftWrist : BodyJoint.RightWrist] = posed["j_te" + s].Position;
            joints[left ? BodyJoint.LeftIndex : BodyJoint.RightIndex] = posed["j_hito_a" + s].Position;
            joints[left ? BodyJoint.LeftPinky : BodyJoint.RightPinky] = posed["j_ko_a" + s].Position;
            joints[left ? BodyJoint.LeftHip : BodyJoint.RightHip] = posed["j_asi_a" + s].Position;
            var knee = posed["j_asi_b" + s].Position;
            var ankle = knee + Vector3.Transform(Rest("j_asi_d" + s) - Rest("j_asi_c" + s), Turn("j_asi_c" + s));
            joints[left ? BodyJoint.LeftKnee : BodyJoint.RightKnee] = knee;
            joints[left ? BodyJoint.LeftAnkle : BodyJoint.RightAnkle] = ankle;
            joints[left ? BodyJoint.LeftToe : BodyJoint.RightToe] = ankle + Vector3.Transform(Rest("j_asi_e" + s) - Rest("j_asi_d" + s), Turn("j_asi_d" + s));
            joints[left ? BodyJoint.LeftHeel : BodyJoint.RightHeel] = ankle + Vector3.Transform(-Vector3.UnitY * HeelDrop, Turn("j_asi_d" + s));
        }
        return joints;
    }

    /// <summary><see cref="Joints"/> on the reference itself, every joint fully seen: the input that should give the reference back.</summary>
    public static Dictionary<BodyJoint, JointSample> Rest(PoseFile reference) =>
        Joints(Posed(new PoseFile("Instant", ImmutableDictionary<string, MotionTransform>.Empty), reference), reference).ToDictionary(pair => pair.Key, pair => new JointSample(pair.Value, 1));
}
