namespace InstantPose.Posing;

/// <summary>
/// One partial's model-space pose as the writer saw it in one frame: <see cref="Base"/> before the gaze's turn and the
/// edits were written (the pose the game made), <see cref="Gazed"/> with the gaze's turn, the pose the edits were written
/// on, and <see cref="Final"/> after the actor's writes, partial roots set on the body included. Edits are converted against
/// <see cref="Base"/>, so none holds the gaze. Indexed like <see cref="Partial"/>'s bones. The arrays are filled again every
/// frame: copy them to keep them.
/// </summary>
internal sealed class PoseCapture(PartialSkeleton partial)
{
    private MotionTransform[]? gazeBase;

    /// <summary>The bone data the pose was read under; a rebuilt partial gets a new capture.</summary>
    public PartialSkeleton Partial { get; } = partial;

    public MotionTransform[] Base { get; } = new MotionTransform[partial.Bones.Length];

    public MotionTransform[] Final { get; } = new MotionTransform[partial.Bones.Length];

    /// <summary>Whether the gaze turned bones of the partial that frame, so <see cref="Gazed"/> differs from <see cref="Base"/>.</summary>
    public bool GazeTurned { get; set; }

    /// <summary>The array the writer copies the base pose into after the gaze's turn; <see cref="Gazed"/> while <see cref="GazeTurned"/>.</summary>
    public MotionTransform[] GazeBase => gazeBase ??= new MotionTransform[Base.Length];

    /// <summary>The base pose with the gaze's turn, the pose the edits were written on: <see cref="Base"/> when the gaze didn't turn the partial.</summary>
    public MotionTransform[] Gazed => GazeTurned ? GazeBase : Base;

    /// <summary>The writer frame both arrays are from, -1 before the first.</summary>
    public long Frame { get; set; } = -1;
}

/// <summary>
/// The partials whose pose <c>PoseWriter</c> copies out each frame: those a tool watches (the gesture API, the
/// Bridge tool) and those with edits. Watch a partial at least a frame before reading it. Framework thread only. No
/// game access: the offline tests compile this file and fill captures by hand.
/// </summary>
internal sealed class PoseCaptures
{
    private readonly HashSet<PartialKey> watched = [];
    private readonly Dictionary<PartialKey, PoseCapture> captures = [];

    /// <summary>The writer's latest frame; a capture from an older one is stale.</summary>
    public long Frame { get; set; }

    public IReadOnlyCollection<PartialKey> Watched => watched;

    public bool Watch(PartialKey key) => watched.Add(key);

    public bool Unwatch(PartialKey key) => watched.Remove(key);

    public bool IsWatched(PartialKey key) => watched.Contains(key);

    /// <summary>Whether any partial of the actor's slot is watched.</summary>
    public bool IsWatched(int objectIndex, SkeletonSlot slot)
    {
        foreach (var key in watched)
            if (key.ObjectIndex == objectIndex && key.Slot == slot)
                return true;
        return false;
    }

    /// <summary>The partial's capture from the writer's latest frame, or null.</summary>
    public PoseCapture? Latest(PartialKey key) => captures.TryGetValue(key, out var capture) && capture.Frame == Frame ? capture : null;

    /// <summary>The capture to fill for <paramref name="key"/>: the last one, or a new one when the partial was rebuilt since.</summary>
    public PoseCapture For(PartialKey key, PartialSkeleton partial)
    {
        if (!captures.TryGetValue(key, out var capture) || capture.Partial != partial)
            captures[key] = capture = new PoseCapture(partial);
        return capture;
    }

    /// <summary>Drops the actor's watches and captures.</summary>
    public void ClearActor(int objectIndex)
    {
        watched.RemoveWhere(key => key.ObjectIndex == objectIndex);
        foreach (var key in captures.Keys.Where(key => key.ObjectIndex == objectIndex).ToArray())
            captures.Remove(key);
    }

    public void ClearAll()
    {
        watched.Clear();
        captures.Clear();
    }
}
