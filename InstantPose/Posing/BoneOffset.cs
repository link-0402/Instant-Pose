using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// An edit to one bone in model space, applied every frame on top of whatever the game posed: the position delta
/// is added, the rotation delta is multiplied on the right of the bone's rotation, the scale delta is added. This is
/// Brio's delta algebra (<c>Core/Transform.cs</c> and <c>SkeletonService.ApplySnapshot</c>); the type has its own
/// name because its identity holds a zero scale, unlike an ordinary transform. No game access: the offline tests
/// compile this file.
/// </summary>
internal readonly record struct BoneOffset(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    /// <summary>No change: zero move, identity turn, zero scale delta.</summary>
    public static BoneOffset Identity { get; } = new(Vector3.Zero, Quaternion.Identity, Vector3.Zero);

    public bool IsIdentity => this == Identity;

    /// <summary>Every component is a finite number and the rotation is a unit quaternion.</summary>
    public bool IsValid =>
        float.IsFinite(Position.X) && float.IsFinite(Position.Y) && float.IsFinite(Position.Z)
        && float.IsFinite(Rotation.X) && float.IsFinite(Rotation.Y) && float.IsFinite(Rotation.Z) && float.IsFinite(Rotation.W)
        && float.IsFinite(Scale.X) && float.IsFinite(Scale.Y) && float.IsFinite(Scale.Z)
        && MathF.Abs(Rotation.Length() - 1) < 1e-3f;

    /// <summary>This offset followed by <paramref name="next"/>, as Brio stacks two deltas.</summary>
    public BoneOffset Then(BoneOffset next) =>
        new(Position + next.Position, Quaternion.Normalize(Rotation * next.Rotation), Scale + next.Scale);

    public Vector3 ApplyPosition(Vector3 position) => position + Position;

    public Quaternion ApplyRotation(Quaternion rotation) => Quaternion.Normalize(rotation * Rotation);

    public Vector3 ApplyScale(Vector3 scale) => scale + Scale;

    /// <summary>An offset from a move, a turn in degrees (<see cref="FromEuler"/>) and a scale delta.</summary>
    public static BoneOffset FromParts(Vector3 position, Vector3 eulerDegrees, Vector3 scale) => new(position, FromEuler(eulerDegrees), scale);

    /// <summary>
    /// A turn from degrees about X (pitch), Y (yaw) and Z (roll), composed as
    /// <see cref="Quaternion.CreateFromYawPitchRoll"/> does: roll first, then pitch, then yaw.
    /// </summary>
    public static Quaternion FromEuler(Vector3 degrees)
    {
        const float toRadians = MathF.PI / 180f;
        return Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(degrees.Y * toRadians, degrees.X * toRadians, degrees.Z * toRadians));
    }

    /// <summary>The degrees <see cref="FromEuler"/> would take to make <paramref name="rotation"/>, pitch kept within ±90.</summary>
    public static Vector3 ToEuler(Quaternion rotation)
    {
        const float toDegrees = 180f / MathF.PI;
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation));
        var sinPitch = Math.Clamp(-m.M32, -1f, 1f);
        var pitch = MathF.Asin(sinPitch);
        float yaw, roll;
        if (MathF.Abs(sinPitch) < 0.99999f)
        {
            yaw = MathF.Atan2(m.M31, m.M33);
            roll = MathF.Atan2(m.M12, m.M22);
        }
        else
        {
            // Pitch at ±90: yaw and roll turn about the same axis, so all of it goes to yaw.
            yaw = MathF.Atan2(-m.M13, m.M11);
            roll = 0;
        }
        return new Vector3(pitch, yaw, roll) * toDegrees;
    }
}
