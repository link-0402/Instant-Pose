using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// Which bones count as moved for the "Only moved bones" box: a stored edit past Instant Edit's thresholds (<c>AnimationBones.cs</c>,
/// <c>MovedDegrees</c>, <c>MovedDistance</c> and <c>MovedScale</c>: 0.5 degrees, 0.5 mm, 0.5 % scale), so an edit too small to see doesn't
/// count. Here they measure an edit's offset rather than a clip's distance from rest. Pure; the offline tests compile this file.
/// </summary>
internal static class BoneMoved
{
    public const float Degrees = .5f, Distance = .0005f, Scale = .005f;

    // A unit quaternion's vector part is sin(angle / 2) long, whichever of its two signs it has; tested on the vector part rather than on
    // W, whose cosine sits within a few float steps of 1 at this angle.
    private static readonly float TurnSine = MathF.Sin(Degrees * MathF.PI / 360);

    /// <summary>Whether <paramref name="offset"/> turns its bone more than <see cref="Degrees"/>, moves it more than <see cref="Distance"/> or scales an axis more than <see cref="Scale"/>.</summary>
    public static bool Is(BoneOffset offset)
    {
        var turn = Quaternion.Normalize(offset.Rotation);
        return new Vector3(turn.X, turn.Y, turn.Z).Length() > TurnSine || offset.Position.LengthSquared() > Distance * Distance ||
               MathF.Abs(offset.Scale.X) > Scale || MathF.Abs(offset.Scale.Y) > Scale || MathF.Abs(offset.Scale.Z) > Scale;
    }

    /// <summary>Fills <paramref name="into"/> (emptied first) with the partial and name of each moved bone the actor's <paramref name="slot"/> has in <paramref name="snapshot"/>.</summary>
    public static void Collect(BoneEdit[] snapshot, int objectIndex, SkeletonSlot slot, HashSet<(int Partial, string Bone)> into)
    {
        into.Clear();
        foreach (var edit in EditStore.ActorEdits(snapshot, objectIndex))
            if (edit.Key.Slot == slot && Is(edit.Offset))
                into.Add((edit.Key.Partial, edit.Key.Bone));
    }

    /// <summary>Whether a bone the categories show stays shown: always with the box off, and with it on when moved or selected (the primary bone is).</summary>
    public static bool Shown(bool onlyMoved, bool moved, bool selected) => !onlyMoved || moved || selected;
}
