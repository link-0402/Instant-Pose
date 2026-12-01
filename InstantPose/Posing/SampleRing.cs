namespace InstantPose.Posing;

/// <summary>The last <c>capacity</c> values added, oldest first. Not thread-safe. No game access: the offline tests compile this file.</summary>
internal sealed class SampleRing<T>(int capacity)
{
    private readonly T[] items = new T[Math.Max(1, capacity)];
    private int next;

    public int Count { get; private set; }

    public int Capacity => items.Length;

    public void Add(T item)
    {
        items[next] = item;
        next = (next + 1) % items.Length;
        Count = Math.Min(Count + 1, items.Length);
    }

    public void Clear()
    {
        Array.Clear(items);
        next = 0;
        Count = 0;
    }

    /// <summary>The newest <paramref name="max"/> values, oldest first.</summary>
    public List<T> Latest(int max)
    {
        var take = Math.Clamp(max, 0, Count);
        var result = new List<T>(take);
        for (var i = Count - take; i < Count; i++)
            result.Add(items[(next - Count + i + items.Length) % items.Length]);
        return result;
    }
}
