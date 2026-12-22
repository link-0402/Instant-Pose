using System.Collections.Immutable;

namespace InstantPose.Posing;

/// <summary>
/// One actor's face expression slider weights (0 to 1, by <see cref="ExpressionData.Ids"/>) and the face they were made on: its race and sex
/// and its raw face byte (Blink's bones depend on it). Weights made on another face read as 0, as Ktisis loads its sliders afresh at 0 when
/// either changes. The weight each bone of a slider holds in the actor's edits is the slider's, except where <see cref="Bones"/> says otherwise:
/// a bone the slider's move left alone (locked) keeps the weight it had, and a bone whose edit was replaced (a reset, an import) holds 0. The
/// slider shows its own weight; a later move takes every bone it moves from the weight that bone holds to the new one, so those bones catch up.
/// When a replace reaching some of a slider's bones leaves every one of them at one weight, the slider shows that weight (row 89: all of them
/// replaced, the slider is at 0); a slider it doesn't reach keeps what it shows.
/// Never changed once made, so undo steps can hold it. No game access: the offline tests compile this file.
/// </summary>
internal sealed record ExpressionWeights(ushort RaceSexId, byte Face, ImmutableArray<float> Weights)
{
    /// <summary>The bones holding a weight other than their slider's, by slider index and bone name; empty when every bone holds its slider's.</summary>
    public ImmutableDictionary<(int Slider, string Bone), float> Bones { get; init; } = ImmutableDictionary<(int Slider, string Bone), float>.Empty;

    /// <summary>The named expression worn under the sliders (<see cref="WornFace"/>), null for none; it holds on any face, unlike the weights.</summary>
    public WornFace? Worn { get; init; }

    /// <summary>The weight <paramref name="bone"/> holds of slider <paramref name="slider"/>.</summary>
    public float At(int slider, string bone) => Bones.TryGetValue((slider, bone), out var weight) ? weight : Weights[slider];

    /// <summary>Whether every slider and every bone is at 0.</summary>
    public bool SlidersAtZero => Weights.All(weight => weight == 0) && Bones.Values.All(weight => weight == 0);

    /// <summary>Whether every slider and every bone is at 0 and no named expression is worn (the same as no weights).</summary>
    public bool IsZero => Worn == null && SlidersAtZero;

    /// <summary>
    /// <paramref name="weights"/> with the named expression <paramref name="worn"/>, on the face given: weights made on another face, or null, count as
    /// every slider at 0. Null when nothing is left.
    /// </summary>
    public static ExpressionWeights? With(ExpressionWeights? weights, WornFace? worn, ushort raceSexId, byte face)
    {
        var sliders = weights != null && weights.RaceSexId == raceSexId && weights.Face == face
            ? weights
            : new ExpressionWeights(raceSexId, face, [.. new float[ExpressionData.Ids.Length]]);
        return sliders with { Worn = worn } is { IsZero: false } held ? held : null;
    }

    /// <summary>The weights for the face, every bone at its slider's; null when every one is 0 (no weights is the same as all 0).</summary>
    public static ExpressionWeights? Of(ushort raceSexId, byte face, ReadOnlySpan<float> weights)
    {
        if (weights.Length != ExpressionData.Ids.Length)
            throw new ArgumentException($"Give {ExpressionData.Ids.Length} weights.");
        foreach (var weight in weights)
            if (weight != 0)
                return new ExpressionWeights(raceSexId, face, [.. weights]);
        return null;
    }

    /// <summary>
    /// The weights after a slider move from <paramref name="from"/> (made on this face, or null for none): each slider <paramref name="to"/> gives a
    /// weight is at it, and so is each of its bones <paramref name="moves"/> says the move reached; every other bone keeps the weight it held.
    /// </summary>
    public static ExpressionWeights? Moved(ExpressionSet set, byte face, ExpressionWeights? from, IReadOnlyList<float?> to, Func<string, bool> moves)
    {
        var sliders = new float[ExpressionData.Ids.Length];
        for (var e = 0; e < sliders.Length; e++)
            sliders[e] = to[e] ?? from?.Weights[e] ?? 0;
        return Of(set, face, sliders, (e, bone) => to[e] is { } weight && moves(bone) ? weight : from?.At(e, bone) ?? 0, _ => false);
    }

    /// <summary>
    /// These weights with every bone <paramref name="replaced"/> picks at 0, its edit replaced (a reset, an import); a slider with a bone picked
    /// whose bones then all hold one weight shows it. <paramref name="set"/> is this race and sex's.
    /// </summary>
    public ExpressionWeights? Replaced(ExpressionSet set, Func<string, bool> replaced) =>
        Of(set, Face, Weights.AsSpan(), (e, bone) => replaced(bone) ? 0 : At(e, bone), e => set.Expressions[e].For(Face).Any(bone => replaced(bone.Bone)));

    /// <summary>
    /// The weights with slider weights <paramref name="sliders"/> and each bone at <paramref name="held"/>; a slider <paramref name="settle"/> picks
    /// whose bones all hold one weight takes it. Null when everything is 0.
    /// </summary>
    private static ExpressionWeights? Of(ExpressionSet set, byte face, ReadOnlySpan<float> sliders, Func<int, string, float> held, Func<int, bool> settle)
    {
        var weights = sliders.ToArray();
        var bones = ImmutableDictionary.CreateBuilder<(int Slider, string Bone), float>();
        for (var e = 0; e < weights.Length; e++)
        {
            var list = set.Expressions[e].For(face);
            var first = list.IsEmpty ? 0 : held(e, list[0].Bone);
            var slider = e;
            if (!list.IsEmpty && settle(e) && list.All(bone => held(slider, bone.Bone) == first))
                weights[e] = first;
            foreach (var bone in list)
                if (held(e, bone.Bone) is var weight && weight != weights[e])
                    bones[(e, bone.Bone)] = weight;
        }
        if (bones.Count == 0)
            return Of(set.RaceSexId, face, weights);
        return new ExpressionWeights(set.RaceSexId, face, [.. weights]) { Bones = bones.ToImmutable() };
    }

    /// <summary>Whether two sets of weights are the same; null and all 0 are.</summary>
    public static bool Same(ExpressionWeights? a, ExpressionWeights? b)
    {
        if (a == null || a.IsZero)
            return b == null || b.IsZero;
        return b != null && a.RaceSexId == b.RaceSexId && a.Face == b.Face && WornFace.Same(a.Worn, b.Worn) && a.Weights.SequenceEqual(b.Weights) && a.Bones.Count == b.Bones.Count &&
               a.Bones.All(pair => b.Bones.TryGetValue(pair.Key, out var weight) && weight == pair.Value);
    }

    /// <summary>
    /// Why the weights can't be kept: not one per slider, or a slider's or a bone's that isn't a number from 0 to 1, or a bone of no slider or
    /// without a name, or a named expression that can't (<see cref="WornFace.Problem"/>). Null when they can.
    /// </summary>
    public static string? Problem(ExpressionWeights weights) =>
        weights.Weights.Length != ExpressionData.Ids.Length ? $"It doesn't hold {ExpressionData.Ids.Length} expression weights."
        : weights.Weights.Concat(weights.Bones.Values).Any(weight => !float.IsFinite(weight) || weight is < 0 or > 1) ? "An expression weight isn't a number from 0 to 1."
        : weights.Bones.Keys.Any(key => (uint)key.Slider >= (uint)ExpressionData.Ids.Length || string.IsNullOrEmpty(key.Bone)) ? "A bone's expression weight has no slider or no bone."
        : weights.Worn is { } worn ? WornFace.Problem(worn)
        : null;
}

/// <summary>
/// The face expression weights per actor (by object index), beside the edits: a slider's gesture sets them, the undo steps hold them
/// (<see cref="PoseHistory"/>), a change that replaces face bones' edits sets those bones' to 0 (<see cref="Replaced"/>), and they are dropped
/// with the actor's edits. <paramref name="sets"/> finds a race and sex's sliders (null when there are none). Framework thread only. No game
/// access: the offline tests compile this file.
/// </summary>
internal sealed class ExpressionStore(Func<ushort, ExpressionSet?> sets)
{
    private readonly Dictionary<int, ExpressionWeights> actors = [];

    /// <summary>The actors that have weights.</summary>
    public int[] Actors => [.. actors.Keys];

    /// <summary>The actor's weights, whatever face they were made on; null for none.</summary>
    public ExpressionWeights? Get(int objectIndex) => actors.GetValueOrDefault(objectIndex);

    /// <summary>The actor's slider weights for the face it has now (<paramref name="raceSexId"/>, <paramref name="face"/>): 0 each when it has none, or has them for another face.</summary>
    public float[] For(int objectIndex, ushort raceSexId, byte face) =>
        actors.TryGetValue(objectIndex, out var weights) && weights.RaceSexId == raceSexId && weights.Face == face
            ? [.. weights.Weights]
            : new float[ExpressionData.Ids.Length];

    /// <summary>Gives the actor <paramref name="weights"/>; null or all 0 leaves it none.</summary>
    public void Restore(int objectIndex, ExpressionWeights? weights)
    {
        if (weights == null || weights.IsZero)
            actors.Remove(objectIndex);
        else
            actors[objectIndex] = weights;
    }

    /// <summary>
    /// Sets the weight of every face bone <paramref name="bones"/> picks (by name) to 0: their edits were replaced (row 89). Weights whose race and
    /// sex has no sliders go whole. The named expression leaves those bones too. True when they changed.
    /// </summary>
    public bool Replaced(int objectIndex, Func<string, bool> bones)
    {
        if (!actors.TryGetValue(objectIndex, out var weights))
            return false;
        var after = ExpressionWeights.With(sets(weights.RaceSexId) is { } set ? weights.Replaced(set, bones) : null, weights.Worn?.Without(bones), weights.RaceSexId, weights.Face);
        if (ExpressionWeights.Same(weights, after))
            return false;
        Restore(objectIndex, after);
        return true;
    }

    /// <summary>Sets the actor's weights to 0 (row 89), the named expression with them. True when it had any.</summary>
    public bool Zero(int objectIndex) => actors.Remove(objectIndex);

    public void Clear(int objectIndex) => actors.Remove(objectIndex);

    public void ClearAll() => actors.Clear();
}
