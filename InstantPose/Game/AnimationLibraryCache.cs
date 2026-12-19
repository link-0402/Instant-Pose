using System.Collections.Immutable;

namespace InstantPose.Game;

/// <summary>
/// The game's animation list (<see cref="AnimationLibrary"/>), read once on a task when first asked for and shared by the Animation window and
/// GPose Together's remote playback, which finds a timeline's item in it. Framework thread only (the read runs off it).
/// </summary>
internal sealed class AnimationLibraryCache(Func<ImmutableArray<AnimationLibraryItem>> read)
{
    private Task<ImmutableArray<AnimationLibraryItem>>? reading;
    private Dictionary<ushort, AnimationLibraryItem>? byTimeline;

    /// <summary>The list, empty until read.</summary>
    public ImmutableArray<AnimationLibraryItem> Items { get; private set; } = [];

    /// <summary>Why the read failed, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Starts the read when nothing was read yet and takes a read that finished; whether it still runs.</summary>
    public bool Loading()
    {
        if (reading == null && Items.IsEmpty && Error == null)
            reading = Task.Run(read);
        if (reading is { IsCompleted: true } task)
        {
            reading = null;
            if (task.IsCompletedSuccessfully)
            {
                Items = task.Result;
                byTimeline = null;
            }
            else
                Error = task.Exception?.GetBaseException().Message ?? "the read was cancelled.";
        }
        return reading != null;
    }

    /// <summary>The first item that plays the timeline, or null (also while the list is still read).</summary>
    public AnimationLibraryItem? Find(ushort timeline)
    {
        if (Loading() || Items.IsEmpty)
            return null;
        if (byTimeline == null)
        {
            byTimeline = [];
            foreach (var item in Items)
                byTimeline.TryAdd(item.Timeline, item);
        }
        return byTimeline.GetValueOrDefault(timeline);
    }
}
