namespace InstantPose.Posing;

/// <summary>
/// One undo step: the edit store's snapshot before and after a gesture, and, for a change of the actor's model transform, its
/// <see cref="ModelPose"/> before and after (none being no override) in <paramref name="Model"/>. A change of the model transform alone has
/// no snapshots (null); a pose import that moves the actor too has both. A step that changed the face expression weights (a slider, or a
/// change that sets them to 0) holds them before and after in <paramref name="Weights"/>. Steps of several actors made as one change (a group
/// pose) share a number, <paramref name="Joint"/>; 0 for a step of its own.
/// </summary>
internal readonly record struct HistoryStep(BoneEdit[]? Before, BoneEdit[]? After, ModelStep? Model = null, WeightStep? Weights = null, int Joint = 0);

/// <summary>An actor's model transform before and after one change; null where it had no override.</summary>
internal readonly record struct ModelStep(ModelPose? Before, ModelPose? After);

/// <summary>An actor's face expression weights before and after one change; null where it had none.</summary>
internal readonly record struct WeightStep(ExpressionWeights? Before, ExpressionWeights? After);

/// <summary>
/// Undo and redo per actor, one step per gesture, the oldest dropped past <see cref="Limit"/>. A step holds two
/// <see cref="EditStore.Snapshot"/> arrays, which never change once published, so nothing is cloned; undo and redo put
/// back only that actor's part of them. A model transform change is a step of its own on the same stack, so undo takes bone
/// edits and moves of the whole actor back in the order they were made (<paramref name="models"/>); a pose import that moves the actor
/// too is one step with both. A step's face expression weights go back with its edits (<paramref name="expressions"/>), so the sliders follow
/// undo and redo. The steps pushed between <see cref="BeginJoint"/> and <see cref="EndJoint"/> are one change of several actors: an undo of it on
/// one of them undoes it on every other whose last step it still is, and a redo likewise, so no other actor's stack moves by more than that step.
/// An actor changed since keeps its state and its own steps. Cleared with the actor's edits. Framework thread only. No game access: the offline
/// tests compile this file.
/// </summary>
internal sealed class PoseHistory(ActorTransforms? models = null, ExpressionStore? expressions = null)
{
    public const int Limit = 50;

    private readonly Dictionary<int, (List<HistoryStep> Undo, List<HistoryStep> Redo)> actors = [];
    // The number the last joint change took, and the one steps pushed now take (0 outside a joint change).
    private int joints;
    private int joint;
    // The steps the actors had before the joint change under way pushed theirs, by object index.
    private readonly Dictionary<int, (HistoryStep[] Undo, HistoryStep[] Redo)> kept = [];

    /// <summary>The steps pushed from now on are one change, until <see cref="EndJoint"/>.</summary>
    public void BeginJoint()
    {
        joint = ++joints;
        kept.Clear();
    }

    /// <summary>
    /// Ends the joint change: its steps stay (<paramref name="keep"/>), or are taken back at once with every actor's steps as they were before,
    /// those to redo and any dropped past <see cref="Limit"/> included. The actors taken back.
    /// </summary>
    public List<int> EndJoint(EditStore store, bool keep)
    {
        var ended = joint;
        joint = 0;
        var back = new List<int>();
        if (!keep)
            foreach (var (objectIndex, before) in kept)
            {
                var stacks = Stacks(objectIndex);
                for (var i = stacks.Undo.Count - 1; i >= 0 && stacks.Undo[i].Joint == ended; i--)
                    Put(objectIndex, store, stacks.Undo[i], true);
                stacks.Undo.Clear();
                stacks.Undo.AddRange(before.Undo);
                stacks.Redo.Clear();
                stacks.Redo.AddRange(before.Redo);
                back.Add(objectIndex);
            }
        kept.Clear();
        return back;
    }

    /// <summary>
    /// Records a step for the actor, with the change of its model transform the same gesture made when <paramref name="model"/> is given, and
    /// of its face expression weights when <paramref name="weights"/> is. The redo steps go: they followed a pose that is no longer there.
    /// </summary>
    public void Push(int objectIndex, BoneEdit[] before, BoneEdit[] after, ModelStep? model = null, WeightStep? weights = null) =>
        Add(objectIndex, new HistoryStep(before, after, model, weights, joint));

    /// <summary>Records a change of the actor's model transform from <paramref name="before"/> to <paramref name="after"/>; nothing when they are the same.</summary>
    public void PushModel(int objectIndex, ModelPose? before, ModelPose? after)
    {
        if (!ActorTransforms.SameValue(before, after))
            Add(objectIndex, new HistoryStep(null, null, new ModelStep(before, after), null, joint));
    }

    /// <summary>Records a step that changes nothing on the actor, so the joint change under way is undone and redone from it too; nothing outside one.</summary>
    public void PushJoint(int objectIndex)
    {
        if (joint != 0)
            Add(objectIndex, new HistoryStep(null, null, null, null, joint));
    }

    private void Add(int objectIndex, HistoryStep step)
    {
        var stacks = Stacks(objectIndex);
        if (joint != 0)
            kept.TryAdd(objectIndex, ([.. stacks.Undo], [.. stacks.Redo]));
        stacks.Redo.Clear();
        stacks.Undo.Add(step);
        if (stacks.Undo.Count > Limit)
            stacks.Undo.RemoveAt(0);
    }

    /// <summary>
    /// Puts the actor's edits back as they were before its last step. False when there is none. A joint change goes back too on every other
    /// actor whose last step it is, added to <paramref name="others"/>, but for those <paramref name="barred"/> names. One changed since stays
    /// as it is, added to <paramref name="changed"/>.
    /// </summary>
    public bool Undo(int objectIndex, EditStore store, List<int>? others = null, Func<int, bool>? barred = null, List<int>? changed = null) =>
        Move(objectIndex, store, true, others, barred, changed);

    /// <summary>Makes the actor's last undone step again, a joint change too on every other actor whose next step to redo it is. False when there is none.</summary>
    public bool Redo(int objectIndex, EditStore store, List<int>? others = null, Func<int, bool>? barred = null) =>
        Move(objectIndex, store, false, others, barred, null);

    private bool Move(int objectIndex, EditStore store, bool undo, List<int>? others, Func<int, bool>? barred, List<int>? changed)
    {
        if (!actors.TryGetValue(objectIndex, out var stacks) || (undo ? stacks.Undo : stacks.Redo).Count == 0)
            return false;
        var moved = Step(objectIndex, stacks).Joint;
        if (moved == 0)
            return true;
        foreach (var (other, theirs) in actors)
        {
            if (other == objectIndex || barred?.Invoke(other) == true)
                continue;
            var steps = undo ? theirs.Undo : theirs.Redo;
            if (steps.Count > 0 && steps[^1].Joint == moved)
            {
                Step(other, theirs);
                others?.Add(other);
            }
            else if (steps.Exists(step => step.Joint == moved))
                changed?.Add(other);
        }
        return true;

        HistoryStep Step(int index, (List<HistoryStep> Undo, List<HistoryStep> Redo) of)
        {
            var (from, to) = undo ? (of.Undo, of.Redo) : (of.Redo, of.Undo);
            var step = from[^1];
            from.RemoveAt(from.Count - 1);
            Put(index, store, step, undo);
            to.Add(step);
            return step;
        }
    }

    public int UndoCount(int objectIndex) => actors.TryGetValue(objectIndex, out var stacks) ? stacks.Undo.Count : 0;

    public int RedoCount(int objectIndex) => actors.TryGetValue(objectIndex, out var stacks) ? stacks.Redo.Count : 0;

    public void Clear(int objectIndex) => actors.Remove(objectIndex);

    public void ClearAll() => actors.Clear();

    private void Put(int objectIndex, EditStore store, HistoryStep step, bool before)
    {
        if (step.Model is { } model)
            models?.Restore(objectIndex, before ? model.Before : model.After);
        if (step.Weights is { } weights)
            expressions?.Restore(objectIndex, before ? weights.Before : weights.After);
        if ((before ? step.Before : step.After) is { } edits)
            store.RestoreActor(objectIndex, edits);
    }

    private (List<HistoryStep> Undo, List<HistoryStep> Redo) Stacks(int objectIndex)
    {
        if (!actors.TryGetValue(objectIndex, out var stacks))
            actors[objectIndex] = stacks = ([], []);
        return stacks;
    }
}
