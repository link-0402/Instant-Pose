using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// A uniform hash grid over a triangle soup: each triangle is listed in every cell its bounding box touches, cells kept in an open-addressing
/// table of packed cell coordinates and their triangles in one array (built in two passes, no list per cell). Cell coordinates take 21 bits
/// each, which covers ±10,000 m at the smallest cell. Every triangle is listed in every cell it touches, so big ones fill many: the builder
/// keeps edges to <see cref="SurfaceBuilder.MaxEdge"/> and placeholder meshes out, and a grid of more entries than an array holds is refused.
/// Immutable once built; any thread. No game access: the offline tests compile this file.
/// </summary>
internal sealed class SurfaceCells
{
    private const long Empty = -1;
    private const int Bias = 1 << 20;
    private const int Bits = 21;
    private const long Mask = (1L << Bits) - 1;

    private readonly long[] keys;
    private readonly int[] start;
    private readonly int[] items;
    private readonly int shift;
    private readonly int tableMask;
    private readonly float inverse;

    private SurfaceCells(float size, long[] keys, int[] start, int[] items, int shift)
    {
        Size = size;
        inverse = 1 / size;
        this.keys = keys;
        this.start = start;
        this.items = items;
        this.shift = shift;
        tableMask = keys.Length - 1;
    }

    /// <summary>The cells' edge, metres.</summary>
    public float Size { get; }

    /// <summary>How many cells hold a triangle.</summary>
    public int CellCount { get; private init; }

    /// <summary>How many (cell, triangle) entries the grid holds.</summary>
    public int EntryCount => items.Length;

    public static SurfaceCells Build(Vector3[] positions, int[] triangles, float size)
    {
        var inverse = 1 / size;
        var count = triangles.Length / 3;
        long pairs = 0;
        for (var t = 0; t < count; t++)
        {
            var (lo, hi) = Range(positions, triangles, t, inverse);
            pairs += (long)(hi.X - lo.X + 1) * (hi.Y - lo.Y + 1) * (hi.Z - lo.Z + 1);
        }
        if (pairs > int.MaxValue / 2)
            throw new InvalidDataException("The surface is too large for its grid.");
        // At most one cell per entry, so a table twice the entries never fills past half.
        var capacity = (int)Math.Max(16, System.Numerics.BitOperations.RoundUpToPowerOf2((ulong)Math.Max(1, pairs * 2)));
        var shift = 64 - System.Numerics.BitOperations.Log2((uint)capacity);
        var keys = new long[capacity];
        Array.Fill(keys, Empty);
        var counts = new int[capacity + 1];
        var slots = new int[pairs];
        var cells = 0;
        var p = 0;
        for (var t = 0; t < count; t++)
        {
            var (lo, hi) = Range(positions, triangles, t, inverse);
            for (var z = lo.Z; z <= hi.Z; z++)
                for (var y = lo.Y; y <= hi.Y; y++)
                    for (var x = lo.X; x <= hi.X; x++)
                    {
                        var key = Key(x, y, z);
                        var slot = (int)((ulong)(key * unchecked((long)0x9E3779B97F4A7C15)) >> shift);
                        while (keys[slot] != key)
                        {
                            if (keys[slot] == Empty)
                            {
                                keys[slot] = key;
                                cells++;
                                break;
                            }
                            slot = (slot + 1) & (capacity - 1);
                        }
                        counts[slot + 1]++;
                        slots[p++] = slot;
                    }
        }
        for (var i = 1; i <= capacity; i++)
            counts[i] += counts[i - 1];
        var items = new int[pairs];
        var cursor = (int[])counts.Clone();
        p = 0;
        for (var t = 0; t < count; t++)
        {
            var (lo, hi) = Range(positions, triangles, t, inverse);
            var span = (hi.X - lo.X + 1) * (hi.Y - lo.Y + 1) * (hi.Z - lo.Z + 1);
            for (var i = 0; i < span; i++)
                items[cursor[slots[p++]]++] = t;
        }
        return new SurfaceCells(size, keys, counts, items, shift) { CellCount = cells };
    }

    /// <summary>The cell a point lies in.</summary>
    public (int X, int Y, int Z) CellOf(Vector3 point) =>
        ((int)MathF.Floor(point.X * inverse), (int)MathF.Floor(point.Y * inverse), (int)MathF.Floor(point.Z * inverse));

    /// <summary>The triangles listed in a cell; empty for a cell without any.</summary>
    public ReadOnlySpan<int> At(int x, int y, int z)
    {
        Find(x, y, z, out var from, out var to);
        return items.AsSpan(from, to - from);
    }

    /// <summary>Every cell's triangles, one cell after another: <see cref="Find"/> says where a cell's lie. Not to be written.</summary>
    public int[] Items => items;

    /// <summary>Where a cell's triangles lie in <see cref="Items"/>: from <paramref name="from"/> up to <paramref name="to"/>, none for a cell without any.</summary>
    public void Find(int x, int y, int z, out int from, out int to)
    {
        var key = Key(x, y, z);
        var slot = (int)((ulong)(key * unchecked((long)0x9E3779B97F4A7C15)) >> shift);
        while (true)
        {
            var found = keys[slot];
            if (found == key)
            {
                (from, to) = (start[slot], start[slot + 1]);
                return;
            }
            if (found == Empty)
            {
                (from, to) = (0, 0);
                return;
            }
            slot = (slot + 1) & tableMask;
        }
    }

    private static long Key(int x, int y, int z) =>
        ((x + Bias) & Mask) << (2 * Bits) | ((y + Bias) & Mask) << Bits | ((z + Bias) & Mask);

    // The cells a triangle's bounding box touches.
    private static ((int X, int Y, int Z) Lo, (int X, int Y, int Z) Hi) Range(Vector3[] positions, int[] triangles, int t, float inverse)
    {
        var (a, b, c) = (positions[triangles[t * 3]], positions[triangles[t * 3 + 1]], positions[triangles[t * 3 + 2]]);
        var lo = Vector3.Min(a, Vector3.Min(b, c)) * inverse;
        var hi = Vector3.Max(a, Vector3.Max(b, c)) * inverse;
        var low = ((int)MathF.Floor(lo.X), (int)MathF.Floor(lo.Y), (int)MathF.Floor(lo.Z));
        var high = ((int)MathF.Floor(hi.X), (int)MathF.Floor(hi.Y), (int)MathF.Floor(hi.Z));
        return (low, high);
    }
}
