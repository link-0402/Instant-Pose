namespace InstantPose.Game;

/// <summary>
/// One actor's appearance baseline: the actor (object index and address), both reads at the first touch (<see cref="LookRead"/>: the drawn look
/// and <c>DrawData</c>), the parts an edit changed since (<see cref="Touched"/>) and the parts of <c>DrawData</c> a redraw's write changed
/// (<see cref="DataWritten"/>: a redrawing edit writes the whole drawn look there, so parts the user never edited can differ from the game's
/// own values too).
/// </summary>
internal sealed class LookBaseline(LookActor actor, LookRead first)
{
    public LookActor Actor { get; } = actor;

    public LookRead First { get; } = first;

    public LookFields Touched { get; set; }

    public LookFields DataWritten { get; set; }

    /// <summary>
    /// What a put back aims at from <paramref name="now"/>: the drawn look with the touched parts as first read, and <c>DrawData</c> with the
    /// split parts this baseline's writes changed as first read and the parts kept only once (weapons, glasses, toggles, model id, alpha) as
    /// the drawn aim has them.
    /// </summary>
    public (ActorLook Drawn, ActorLook Data) Targets(LookRead now)
    {
        var drawn = now.Drawn.Merge(First.Drawn, Touched);
        var data = now.Data.Merge(First.Data, DataWritten & LookPlanner.Split).Merge(drawn, LookFields.All & ~LookPlanner.Split);
        return (drawn, data);
    }
}

/// <summary>
/// The appearance baselines, one per actor, after <see cref="CameraBaseline"/>: the first touch of an actor keeps both its reads, later touches
/// only add to the touched parts; only the touched parts are put back, and only into the actor the baseline came from (the same object index
/// and address). A touch from another actor at the index starts that actor's own baseline, the old one forgotten unwritten. No game access:
/// the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class AppearanceBaseline
{
    private readonly Dictionary<int, LookBaseline> entries = [];

    public int Count => entries.Count;

    public IReadOnlyCollection<LookBaseline> Entries => entries.Values;

    /// <summary>The baseline of the actor at the index, or null.</summary>
    public LookBaseline? Find(int objectIndex) => entries.GetValueOrDefault(objectIndex);

    /// <summary>
    /// Marks <paramref name="touched"/> and <paramref name="dataWritten"/> on <paramref name="actor"/>'s baseline, before the write; the first
    /// touch takes <paramref name="now"/> as both first reads. The baseline.
    /// </summary>
    public LookBaseline Touch(LookActor actor, LookRead now, LookFields touched, LookFields dataWritten)
    {
        if (!entries.TryGetValue(actor.ObjectIndex, out var entry) || entry.Actor != actor)
            entries[actor.ObjectIndex] = entry = new LookBaseline(actor, now);
        entry.Touched |= touched & LookFields.All;
        entry.DataWritten |= dataWritten & LookFields.All;
        return entry;
    }

    /// <summary>The actor at the index went: its baseline is forgotten, nothing written.</summary>
    public bool Forget(int objectIndex) => entries.Remove(objectIndex);

    /// <summary>Takes every baseline out, for a put back or a forget; none is left.</summary>
    public List<LookBaseline> TakeAll()
    {
        var all = entries.Values.OrderBy(entry => entry.Actor.ObjectIndex).ToList();
        entries.Clear();
        return all;
    }
}
