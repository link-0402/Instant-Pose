namespace InstantPose.Posing;

/// <summary>One undo step: the edit store's snapshot before and after a gesture.</summary>
internal readonly record struct HistoryStep(BoneEdit[] Before, BoneEdit[] After);

/// <summary>
/// Undo and redo per actor, one step per gesture, the oldest dropped past <see cref="Limit"/>. A step holds two
/// <see cref="EditStore.Snapshot"/> arrays, which never change once published, so nothing is cloned; undo and redo put
/// back only that actor's part of them. Cleared with the actor's edits. Framework thread only. No game access: the
/// offline tests compile this file.
/// </summary>
internal sealed class PoseHistory
{
    public const int Limit = 50;

    private readonly Dictionary<int, (List<HistoryStep> Undo, List<HistoryStep> Redo)> actors = [];

    /// <summary>Records a step for the actor. The redo steps go: they followed a pose that is no longer there.</summary>
    public void Push(int objectIndex, BoneEdit[] before, BoneEdit[] after)
    {
        var stacks = Stacks(objectIndex);
        stacks.Redo.Clear();
        stacks.Undo.Add(new HistoryStep(before, after));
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
        store.RestoreActor(objectIndex, step.Before);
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
        store.RestoreActor(objectIndex, step.After);
        stacks.Undo.Add(step);
        return true;
    }

    public int UndoCount(int objectIndex) => actors.TryGetValue(objectIndex, out var stacks) ? stacks.Undo.Count : 0;

    public int RedoCount(int objectIndex) => actors.TryGetValue(objectIndex, out var stacks) ? stacks.Redo.Count : 0;

    public void Clear(int objectIndex) => actors.Remove(objectIndex);

    public void ClearAll() => actors.Clear();

    private (List<HistoryStep> Undo, List<HistoryStep> Redo) Stacks(int objectIndex)
    {
        if (!actors.TryGetValue(objectIndex, out var stacks))
            actors[objectIndex] = stacks = ([], []);
        return stacks;
    }
}
