using System.Collections.Immutable;

namespace InstantPose.Posing;

/// <summary>
/// One actor's face expression slider weights (0 to 1, by <see cref="ExpressionData.Ids"/>) and the face they were made on: its race and sex
/// and its raw face byte (Blink's bones depend on it). Weights made on another face read as 0, as Ktisis loads its sliders afresh at 0 when
/// either changes. Never changed once made, so undo steps can hold it. No game access: the offline tests compile this file.
/// </summary>
internal sealed record ExpressionWeights(ushort RaceSexId, byte Face, ImmutableArray<float> Weights)
{
    /// <summary>The weights for the face, null when every one is 0 (no weights is the same as all 0).</summary>
    public static ExpressionWeights? Of(ushort raceSexId, byte face, ReadOnlySpan<float> weights)
    {
        if (weights.Length != ExpressionData.Ids.Length)
            throw new ArgumentException($"Give {ExpressionData.Ids.Length} weights.");
        foreach (var weight in weights)
            if (weight != 0)
                return new ExpressionWeights(raceSexId, face, [.. weights]);
        return null;
    }

    /// <summary>Whether two sets of weights are the same; null and all 0 are.</summary>
    public static bool Same(ExpressionWeights? a, ExpressionWeights? b)
    {
        if (a == null || a.Weights.All(weight => weight == 0))
            return b == null || b.Weights.All(weight => weight == 0);
        return b != null && a.RaceSexId == b.RaceSexId && a.Face == b.Face && a.Weights.SequenceEqual(b.Weights);
    }

    /// <summary>Why the weights can't be kept: not one per slider, or one that isn't a number from 0 to 1. Null when they can.</summary>
    public static string? Problem(ExpressionWeights weights) =>
        weights.Weights.Length != ExpressionData.Ids.Length ? $"It doesn't hold {ExpressionData.Ids.Length} expression weights."
        : weights.Weights.Any(weight => !float.IsFinite(weight) || weight is < 0 or > 1) ? "An expression weight isn't a number from 0 to 1."
        : null;
}

/// <summary>
/// The face expression weights per actor (by object index), beside the edits: a slider's gesture sets them, the undo steps hold them
/// (<see cref="PoseHistory"/>), and they are dropped with the actor's edits. Framework thread only. No game access: the offline tests compile
/// this file.
/// </summary>
internal sealed class ExpressionStore
{
    private readonly Dictionary<int, ExpressionWeights> actors = [];

    /// <summary>The actor's weights, whatever face they were made on; null for none.</summary>
    public ExpressionWeights? Get(int objectIndex) => actors.GetValueOrDefault(objectIndex);

    /// <summary>The actor's weights for the face it has now (<paramref name="raceSexId"/>, <paramref name="face"/>): 0 each when it has none, or has them for another face.</summary>
    public float[] For(int objectIndex, ushort raceSexId, byte face) =>
        actors.TryGetValue(objectIndex, out var weights) && weights.RaceSexId == raceSexId && weights.Face == face
            ? [.. weights.Weights]
            : new float[ExpressionData.Ids.Length];

    /// <summary>Gives the actor <paramref name="weights"/>; null or all 0 leaves it none.</summary>
    public void Restore(int objectIndex, ExpressionWeights? weights)
    {
        if (weights == null || weights.Weights.All(weight => weight == 0))
            actors.Remove(objectIndex);
        else
            actors[objectIndex] = weights;
    }

    /// <summary>Sets the actor's weights to 0 (row 89). True when it had any.</summary>
    public bool Zero(int objectIndex) => actors.Remove(objectIndex);

    public void Clear(int objectIndex) => actors.Remove(objectIndex);

    public void ClearAll() => actors.Clear();
}
