using System.Numerics;
using InstantPose.Camera;

namespace InstantPose.Posing;

/// <summary>
/// What Reach to knows before it moves anything: GPose, whether another edit or an import's preview is open, the active bone (its name, whether
/// it is locked and whether it reads now), and the target (whether it is the posed actor itself on its body skeleton, whether its actor is still
/// tracked, the bone's name and whether it reads now).
/// </summary>
internal readonly record struct ReachFacts(bool InGPose, bool Busy, bool Previewing, string? Active, bool ActiveLocked, bool ActiveRead, bool SameActor,
    bool BodySlot, bool TargetTracked, string TargetBone, bool TargetRead);

/// <summary>
/// The maths and the rules of Reach to, free of the game: the active bone moved once onto another bone (of another actor or its own), stopped a
/// gap short of it. The aim is on the line from the target bone towards where the active bone is now, <see cref="Gap"/> metres from the target
/// in the world, so a bone already closer than the gap moves out to it rather than through the target. Bone positions sit inside the body, hence
/// the gap. One-shot: nothing follows the target afterwards. No game access: the offline tests compile this file.
/// </summary>
internal static class BoneReach
{
    public const float DefaultGap = 0.03f;

    public const float MaxGap = 0.3f;

    /// <summary>A miss below this (metres) counts as reached: 5 mm.</summary>
    public const float ReachedWithin = 0.005f;

    // Two points closer than this are one: the line between them has no direction, and the aim is the target itself.
    private const float Coincident = 1e-6f;

    /// <summary>The targets offered first, where the target's skeleton has them: hands, shoulders, head, neck, chest (the upper spine), waist (the hips) and knees.</summary>
    public static readonly string[] Common =
        ["j_te_l", "j_te_r", "n_hkata_l", "n_hkata_r", "j_kao", "j_kubi", "j_sebo_c", "j_kosi", "j_asi_b_l", "j_asi_b_r"];

    /// <summary>The gap kept between 0 and <see cref="MaxGap"/>; <see cref="DefaultGap"/> for a value that isn't finite.</summary>
    public static float Gap(float gap) => float.IsFinite(gap) ? Math.Clamp(gap, 0, MaxGap) : DefaultGap;

    /// <summary>
    /// Where the bone at <paramref name="current"/> aims to reach <paramref name="target"/> (both in the world): <paramref name="gap"/> short of the
    /// target on the line towards the bone, which also puts a bone closer than the gap out at the gap. The target itself for a gap of 0, or when
    /// the two points coincide.
    /// </summary>
    public static Vector3 Aim(Vector3 target, Vector3 current, float gap)
    {
        gap = Gap(gap);
        var away = current - target;
        var length = away.Length();
        return gap > 0 && length > Coincident && float.IsFinite(length) ? target + away * (gap / length) : target;
    }

    /// <summary>
    /// <see cref="Aim"/> for a bone at <paramref name="current"/> in the model space <paramref name="world"/> places (<see cref="PoseGizmo.World"/>),
    /// given back in that model space; the target and the gap are in the world. Null when the model space can't be undone (a scale of about zero).
    /// </summary>
    public static Vector3? AimInModel(Vector3 target, Vector3 current, Matrix4x4 world, float gap) =>
        PoseGizmo.ToModel(Aim(target, Vector3.Transform(current, world), gap), world);

    /// <summary>A miss in model space as metres in the world, for an actor of <paramref name="scale"/> (every actor scale is uniform; the largest is taken).</summary>
    public static float WorldMiss(float modelMiss, Vector3 scale) =>
        modelMiss * MathF.Max(MathF.Abs(scale.X), MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z)));

    /// <summary>Why the reach can't run, or null.</summary>
    public static string? Refusal(ReachFacts facts)
    {
        if (!facts.InGPose)
            return "Enter GPose first.";
        if (facts.Previewing)
            return "Apply or cancel the pose import first.";
        if (facts.Busy)
            return "Finish the current edit first.";
        if (facts.Active is not { } active)
            return "Select a bone to move first.";
        if (facts.ActiveLocked)
            return $"{BoneNames.Readable(active)} is locked. Unlock it to pose it.";
        if (!facts.TargetTracked)
            return "The target actor is gone.";
        if (facts.TargetBone.Length == 0)
            return "Pick a target bone.";
        if (facts.SameActor && facts.BodySlot && facts.TargetBone == active)
            return "That's the bone you're moving. Pick another target.";
        if (!facts.TargetRead)
            return "Can't read the target bone right now. The actor may be redrawing.";
        if (!facts.ActiveRead)
            return "Can't read the active bone right now.";
        return null;
    }

    /// <summary>What a reach that ran says: reached, or how far short it stopped (in whole centimetres, at least 1).</summary>
    public static string Result(float miss) =>
        miss < ReachedWithin ? "Reached the target." : $"Stopped {MathF.Max(1, MathF.Round(miss * 100)):0} cm short: out of reach.";

    /// <summary>The target bones a skeleton with <paramref name="bones"/> offers: the <see cref="Common"/> ones it has, then every other bone once, in its order.</summary>
    public static (string[] Common, string[] Others) Choices(IEnumerable<string> bones)
    {
        var all = bones.Distinct(StringComparer.Ordinal).ToArray();
        var has = all.ToHashSet(StringComparer.Ordinal);
        var common = BoneReach.Common.Where(has.Contains).ToArray();
        return (common, [.. all.Where(bone => !common.Contains(bone, StringComparer.Ordinal))]);
    }
}
