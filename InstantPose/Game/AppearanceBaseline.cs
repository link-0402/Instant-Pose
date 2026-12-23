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
    /// Whether a redraw since the first touch dropped the Glamourer state copied onto our spawn (<see cref="ActorSpawns.DropLook"/>). Its first
    /// drawn look was that state's, not <c>DrawData</c>'s (the game's own), and nothing draws it at a later redraw but <c>DrawData</c> now.
    /// </summary>
    public bool CopiedLookDropped { get; set; }

    /// <summary>Another look went on since: only the transparency still goes back, and the next touch reads the rest afresh (<see cref="AppearanceBaseline.Put"/>).</summary>
    public bool OnlyAlpha { get; init; }

    /// <summary>The hat the last set left hidden, which the game draws as an empty head slot; null while none is hidden here.</summary>
    public LookGear? Hat { get; set; }

    /// <summary>Frames left in which the head slot may still name the hat just hidden here (<see cref="ActorAppearances.HatFrames"/>).</summary>
    public int HatSettling { get; set; }

    /// <summary>The split parts a put back aims <c>DrawData</c> at: those this baseline's writes changed, and the touched ones too once the copied look is dropped.</summary>
    public LookFields DataAimed => (CopiedLookDropped ? DataWritten | Touched : DataWritten) & LookPlanner.Split;

    /// <summary>
    /// What a put back aims at from <paramref name="now"/>: the drawn look with the touched parts as first read, and <c>DrawData</c> with the
    /// split parts this baseline's writes changed as first read and the parts kept only once (weapons, glasses, toggles, model id, alpha) as
    /// the drawn aim has them. Once the copied look is dropped (<see cref="CopiedLookDropped"/>) <c>DrawData</c>'s first read is the game's own
    /// look, which a later redraw would draw (the recheck of 23c52ad, check 5): the aimed split parts take the drawn aim instead, so the
    /// first drawn look stays through a redraw.
    /// </summary>
    public (ActorLook Drawn, ActorLook Data) Targets(LookRead now)
    {
        var drawn = now.Drawn.Merge(First.Drawn, Touched);
        var data = now.Data.Merge(CopiedLookDropped ? drawn : First.Data, DataAimed).Merge(drawn, LookFields.All & ~LookPlanner.Split);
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
        else if (entry.OnlyAlpha)
            entries[actor.ObjectIndex] = entry = new LookBaseline(actor, now with { Drawn = now.Drawn with { Alpha = entry.First.Drawn.Alpha } }) { Touched = LookFields.Alpha };
        entry.Touched |= touched & LookFields.All;
        entry.DataWritten |= dataWritten & LookFields.All;
        return entry;
    }

    /// <summary>
    /// Another look went on the actor at the index: <paramref name="entry"/> is the baseline from now on, null for none until the next touch. A
    /// transparency changed before stays on the actor, as Glamourer holds none, so it can still go back.
    /// </summary>
    public void Put(int objectIndex, LookBaseline? entry)
    {
        if (entries.Remove(objectIndex, out var last) && (last.Touched & LookFields.Alpha) != 0)
        {
            entry ??= new LookBaseline(last.Actor, last.First) { OnlyAlpha = true };
            entry.Touched |= LookFields.Alpha;
        }
        if (entry != null)
            entries[objectIndex] = entry;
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
