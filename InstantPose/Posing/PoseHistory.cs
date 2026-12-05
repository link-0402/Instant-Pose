namespace InstantPose.Posing;

/// <summary>
/// One undo step: the edit store's snapshot before and after a gesture, and, for a change of the actor's model transform, its
/// <see cref="ModelPose"/> before and after (none being no override) in <paramref name="Model"/>. A change of the model transform alone has
/// no snapshots (null); a pose import that moves the actor too has both. A step that changed the face expression weights (a slider, or a
/// change that sets them to 0) holds them before and after in <paramref name="Weights"/>.
/// </summary>
internal readonly record struct HistoryStep(BoneEdit[]? Before, BoneEdit[]? After, ModelStep? Model = null, WeightStep? Weights = null);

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
/// undo and redo. Cleared with the actor's edits. Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class PoseHistory(ActorTransforms? models = null, ExpressionStore? expressions = null)
{
    public const int Limit = 50;

    private readonly Dictionary<int, (List<HistoryStep> Undo, List<HistoryStep> Redo)> actors = [];

    /// <summary>
    /// Records a step for the actor, with the change of its model transform the same gesture made when <paramref name="model"/> is given, and
    /// of its face expression weights when <paramref name="weights"/> is. The redo steps go: they followed a pose that is no longer there.
    /// </summary>
    public void Push(int objectIndex, BoneEdit[] before, BoneEdit[] after, ModelStep? model = null, WeightStep? weights = null)
    {
        var stacks = Stacks(objectIndex);
        stacks.Redo.Clear();
        stacks.Undo.Add(new HistoryStep(before, after, model, weights));
        if (stacks.Undo.Count > Limit)
            stacks.Undo.RemoveAt(0);
    }

    /// <summary>Records a change of the actor's model transform from <paramref name="before"/> to <paramref name="after"/>; nothing when they are the same.</summary>
    public void PushModel(int objectIndex, ModelPose? before, ModelPose? after)
    {
        if (ActorTransforms.SameValue(before, after))
            return;
        var stacks = Stacks(objectIndex);
        stacks.Redo.Clear();
        stacks.Undo.Add(new HistoryStep(null, null, new ModelStep(before, after)));
        if (stacks.Undo.Count > Limit)
            stacks.Undo.RemoveAt(0);
    }

    /// <summary>Puts the actor's edits back as they were before its last step. False when there is none.</summary>
    public bool Undo(int objectIndex, EditStore store)
    {
        if (!actors.TryGetValue(objectIndex, out var stacks) || stacks.Undo.Count == 0)
            return false;
        var step = stacks.Undo[^1];
        stacks.Undo.RemoveAt(stacks.Undo.Count - 1);
        Put(objectIndex, store, step, true);
        stacks.Redo.Add(step);
        return true;
    }

    /// <summary>Makes the actor's last undone step again. False when there is none.</summary>
    public bool Redo(int objectIndex, EditStore store)
    {
        if (!actors.TryGetValue(objectIndex, out var stacks) || stacks.Redo.Count == 0)
            return false;
        var step = stacks.Redo[^1];
        stacks.Redo.RemoveAt(stacks.Redo.Count - 1);
        Put(objectIndex, store, step, false);
        stacks.Undo.Add(step);
        return true;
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
