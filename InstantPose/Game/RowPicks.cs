namespace InstantPose.Game;

/// <summary>
/// The rows picked in a list, by the same clicks as <see cref="ActorPicks"/>: a plain click picks one row, Ctrl+click adds or removes one,
/// Shift+click picks the rows from the last one clicked to this one, in the list's order (Ctrl+Shift adds that run). No game access.
/// </summary>
internal sealed class RowPicks<T> where T : IEquatable<T>
{
    private readonly List<T> picked = [];

    public IReadOnlyList<T> Picked => picked;

    /// <summary>The row the last plain or Ctrl click was on, where a Shift+click's run starts.</summary>
    public T? Anchor { get; private set; }

    private bool anchored;

    public int Count => picked.Count;

    public bool Contains(T row) => picked.Contains(row);

    /// <summary>A click on <paramref name="row"/>; <paramref name="order"/> is the list as shown.</summary>
    public void Click(T row, bool ctrl, bool shift, IReadOnlyList<T> order)
    {
        if (shift && anchored && IndexIn(order, Anchor!) is var from and >= 0 && IndexIn(order, row) is var to and >= 0)
        {
            if (!ctrl)
                picked.Clear();
            for (var i = Math.Min(from, to); i <= Math.Max(from, to); i++)
                if (!picked.Contains(order[i]))
                    picked.Add(order[i]);
            return;
        }
        if (ctrl)
        {
            if (!picked.Remove(row))
                picked.Add(row);
        }
        else
        {
            picked.Clear();
            picked.Add(row);
        }
        Anchor = row;
        anchored = true;
    }

    /// <summary>Drops the rows <paramref name="keep"/> no longer finds; how many went.</summary>
    public int Prune(Func<T, bool> keep)
    {
        var dropped = picked.RemoveAll(row => !keep(row));
        if (anchored && !keep(Anchor!))
        {
            Anchor = default;
            anchored = false;
        }
        return dropped;
    }

    public void Clear()
    {
        picked.Clear();
        Anchor = default;
        anchored = false;
    }

    private static int IndexIn(IReadOnlyList<T> order, T row)
    {
        for (var i = 0; i < order.Count; i++)
            if (order[i].Equals(row))
                return i;
        return -1;
    }
}
