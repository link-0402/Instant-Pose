using System.Collections.Immutable;
using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// A built-in hand shape in degrees. <paramref name="Fingers"/> holds the index, middle, ring and little
/// fingers' bends of joints a, b and the tip; <paramref name="Thumb"/> the thumb's bends of a and b and
/// its turn across the palm.
/// </summary>
internal sealed record HandRecipe(string Name, ImmutableArray<Vector3> Fingers, float Spread, Vector3 Thumb);

/// <summary>
/// The hand shape to apply (Instant Edit's <c>MotionHand</c> without its side, saved turns and layer options): a built-in shape's
/// id, and Curl and Spread from -1 to 1.
/// </summary>
internal readonly record struct HandShape(string Shape, float Curl = 0, float Spread = 0);

/// <summary>
/// Hand shapes: the built-in recipes and the local finger rotations they set. Copied from Instant Edit's
/// <c>Services/Animations/Motion/HandShapes.cs</c> without the saved shapes (<c>Capture</c>, <c>Saved</c>, the shape library).
/// No game access: the offline tests compile this file.
/// </summary>
internal static class HandShapes
{
    private const float FingerCurl = 60, ThumbCurl = 30, SpreadTurn = 15, MinBend = -5, MaxBend = 110;

    /// <summary>The lowest Spread that applies: below about -30% the index finger goes through the middle one (seen in game).</summary>
    public const float MinSpread = -.3f;

    /// <summary>The built-in shapes' ids in the order the shape picker lists them.</summary>
    public static readonly ImmutableArray<string> Order = ["relaxed", "flat", "fist", "point", "grip", "cupped", "spread"];

    /// <summary>The built-in shapes by id.</summary>
    public static readonly ImmutableDictionary<string, HandRecipe> BuiltIn = new Dictionary<string, HandRecipe>
    {
        ["relaxed"] = new("Relaxed", [new(10, 15, 8), new(15, 20, 10), new(18, 22, 10), new(20, 25, 12)], 0, new(10, 10, 10)),
        ["flat"] = new("Flat", All(0, 0, 0), 0, Vector3.Zero),
        ["fist"] = new("Fist", All(85, 100, 70), 0, new(30, 50, 45)),
        ["point"] = new("Point", [Vector3.Zero, new(85, 100, 70), new(85, 100, 70), new(85, 100, 70)], 0, new(30, 40, 40)),
        ["grip"] = new("Grip", All(45, 60, 40), 0, new(20, 30, 35)),
        ["cupped"] = new("Cupped", All(25, 30, 20), -3, new(15, 15, 25)),
        ["spread"] = new("Spread", All(0, 0, 0), 12, new(0, 0, -20)),
    }.ToImmutableDictionary();

    private static ImmutableArray<Vector3> All(float a, float b, float tip) => [new(a, b, tip), new(a, b, tip), new(a, b, tip), new(a, b, tip)];

    /// <summary>
    /// The local rotation <paramref name="hand"/> sets on each finger bone <paramref name="rig"/> has: the built-in shape it names,
    /// plus Curl and Spread. With <paramref name="tips"/> false a finger's tip bend goes into its b bone, up to that joint's limit,
    /// and the tip stays at rest. Empty for a shape that isn't built in.
    /// </summary>
    public static Dictionary<int, Quaternion> Targets(SkeletonDescription skeleton, HandRig rig, HandShape hand, bool tips)
    {
        var targets = new Dictionary<int, Quaternion>();
        if (BuiltIn.GetValueOrDefault(hand.Shape) is not { } recipe)
            return targets;
        var bones = skeleton.Bones;
        // A value saved before the cap keeps its value, but applies no further than it.
        var spreadBy = Math.Max(hand.Spread, MinSpread) * SpreadTurn;
        foreach (var chain in rig.Chains)
        {
            var thumb = chain.Finger == HandFinger.Thumb;
            var fold = !thumb && !(tips && chain.Bones.Length == 3);
            var curl = hand.Curl * (thumb ? ThumbCurl : FingerCurl);
            var local = chain.Bones.Select(bone => bones[bone].Reference.Rotation).ToArray();
            var shape = thumb ? recipe.Thumb : recipe.Fingers[(int)chain.Finger - 1];
            float[] bend = [Math.Clamp(shape.X + curl, MinBend, MaxBend), Math.Clamp(shape.Y + curl, MinBend, MaxBend), thumb ? 0 : Math.Clamp(shape.Z + curl, MinBend, MaxBend)];
            // The total only holds below the clamp: past 110 degrees one vanilla joint folds the finger through the palm.
            if (fold)
                (bend[1], bend[2]) = (Math.Clamp(bend[1] + bend[2], MinBend, MaxBend), 0);
            if (thumb)
                local[0] = Turn(local[0], rig.AcrossAxis, recipe.Thumb.Z);
            for (var i = 0; i < local.Length && i < bend.Length; i++)
                local[i] = Turn(local[i], chain.BendAxes[i], bend[i]);
            var spread = recipe.Spread + spreadBy;
            // After the bends, in the bent frame: on a curled a bone, which points along the palm's normal, a turn about that normal would only roll it.
            local[0] = Turn(local[0], chain.SpreadAxis, spread * chain.SpreadSign);
            for (var i = 0; i < local.Length; i++)
                targets[chain.Bones[i]] = Quaternion.Normalize(local[i]);
        }
        return targets;
    }

    /// <summary><paramref name="rotation"/> turned further by <paramref name="degrees"/> about <paramref name="axis"/> in its own frame; unchanged for no axis.</summary>
    private static Quaternion Turn(Quaternion rotation, Vector3 axis, float degrees) =>
        degrees == 0 || !(axis.LengthSquared() > 1e-12f) ? rotation : rotation * Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), degrees * MathF.PI / 180);
}
