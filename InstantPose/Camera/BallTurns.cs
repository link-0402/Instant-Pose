using System.Numerics;

namespace InstantPose.Camera;

/// <summary>
/// The rotation ball's turns, free of ImGui: a ring's turn, a wheel notch's, and a drag's whole turn so far as a turn in
/// the character's model space. A ring turns about one axis of the ball's frame: the bone's own axes, or the character's.
/// <see cref="AxisTurn"/> is Instant Edit's (<c>Ui/Pose/RotationBall.cs</c>, after Brio's rings). No game access: the
/// offline tests compile this file.
/// </summary>
internal static class BallTurns
{
    /// <summary>A turn of <paramref name="angle"/> radians about a ring's axis (0 X, 1 Y, 2 Z), the way Brio's rings turn.</summary>
    public static Quaternion AxisTurn(int axis, float angle) => axis switch
    {
        0 => Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle),
        1 => Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle),
        _ => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle),
    };

    /// <summary>The turn of <paramref name="wheel"/> notches over a ring: a hundredth of a radian each, a thousandth when <paramref name="fine"/>.</summary>
    public static Quaternion WheelTurn(int axis, float wheel, bool fine) => AxisTurn(axis, wheel / (fine ? 1000f : 100f));

    /// <summary>
    /// A drag's turn so far with <paramref name="step"/> added. The bone's own axes turn with the bone, so a step about
    /// them follows the turn so far; the character's axes stay put, so a step about them comes after it.
    /// </summary>
    public static Quaternion Accumulate(Quaternion total, Quaternion step, bool characterAxes) =>
        Quaternion.Normalize(characterAxes ? step * total : total * step);

    /// <summary>
    /// A drag's turn so far as a turn in model space (made on the left of the bone's rotation), for a bone that was turned
    /// <paramref name="bone"/> in model space when the drag began.
    /// </summary>
    public static Quaternion ToModel(Quaternion total, Quaternion bone, bool characterAxes)
    {
        if (characterAxes)
            return Quaternion.Normalize(total);
        bone = Quaternion.Normalize(bone);
        return Quaternion.Normalize(bone * total * Quaternion.Inverse(bone));
    }
}
