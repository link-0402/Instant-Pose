using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// One model's LOD 0 as the game draws it with one set of enabled attributes and shapes, flattened for skinning: every mesh's vertices in one
/// array (bind places, normals, up to eight bones each with weights that sum to one, the bone with the most weight), and the triangles of the
/// submeshes the attributes show, with the enabled shapes' vertices in place of the mesh's (later shapes win, as Instant Edit's
/// <c>LookTrace.Swaps</c> applies them). A model whose median edge is over <see cref="PlaceholderEdge"/> is a placeholder (vanilla
/// <c>b0003_top</c> is one) and never joins a surface. No game access: the offline tests compile this file.
/// </summary>
internal sealed class ContactModel
{
    /// <summary>A median edge over this, in metres, marks a placeholder or shadow mesh (Posegraph's rule).</summary>
    public const float PlaceholderEdge = 0.08f;

    /// <summary>A vertex of a mesh without skin weights: it moves with the draw object, not a bone.</summary>
    public const byte Rigid = byte.MaxValue;

    // Edges measured for the median at most: a sample spread over the triangles.
    private const int EdgeSample = 24576;

    private ContactModel(string[] bones, Vector3[] positions, Vector3[] normals, int stride, byte[] counts, int[] skinBones, float[] skinWeights,
        int[] dominant, int[] triangles, int visibleVertices, float medianEdge)
    {
        Bones = bones;
        Positions = positions;
        Normals = normals;
        Stride = stride;
        Counts = counts;
        SkinBones = skinBones;
        SkinWeights = skinWeights;
        Dominant = dominant;
        Triangles = triangles;
        VisibleVertices = visibleVertices;
        MedianEdge = medianEdge;
    }

    /// <summary>The model's bone names, which <see cref="SkinBones"/> and <see cref="Dominant"/> index.</summary>
    public string[] Bones { get; }

    /// <summary>Each vertex where the model has it (bind pose, model space).</summary>
    public Vector3[] Positions { get; }

    /// <summary>Each vertex's normal; zero where its mesh has none.</summary>
    public Vector3[] Normals { get; }

    /// <summary>Skin slots per vertex in <see cref="SkinBones"/> and <see cref="SkinWeights"/>: 4, or 8 when any mesh has eight influences.</summary>
    public int Stride { get; }

    /// <summary>Each vertex's used skin slots (the first ones), 0 for a vertex without weight (never placed), <see cref="Rigid"/> for no skin.</summary>
    public byte[] Counts { get; }

    public int[] SkinBones { get; }

    /// <summary>The used slots' weights, summing to one per vertex.</summary>
    public float[] SkinWeights { get; }

    /// <summary>Each vertex's bone with the most weight, -1 for none.</summary>
    public int[] Dominant { get; }

    /// <summary>The drawn triangles, three vertex indices each.</summary>
    public int[] Triangles { get; }

    public int TriangleCount => Triangles.Length / 3;

    /// <summary>How many vertices the drawn triangles use.</summary>
    public int VisibleVertices { get; }

    /// <summary>The median length of the drawn triangles' edges, metres; 0 without triangles.</summary>
    public float MedianEdge { get; }

    public bool Placeholder => MedianEdge > PlaceholderEdge;

    /// <summary>The model as the game draws it with <paramref name="attributes"/> and <paramref name="shapes"/> enabled (bit n = the n-th attribute or shape).</summary>
    public static ContactModel From(MdlModel model, uint attributes, uint shapes)
    {
        var total = 0;
        var stride = 4;
        foreach (var mesh in model.Meshes)
        {
            total += mesh.Positions.Length;
            if (mesh.Skin is { Influences: > 4 })
                stride = 8;
        }
        var positions = new Vector3[total];
        var normals = new Vector3[total];
        var counts = new byte[total];
        var skinBones = new int[total * stride];
        var skinWeights = new float[total * stride];
        var dominant = new int[total];
        var triangles = new List<int>();
        var swaps = Swaps(model, shapes);
        var first = 0;
        foreach (var mesh in model.Meshes)
        {
            var count = mesh.Positions.Length;
            Array.Copy(mesh.Positions, 0, positions, first, count);
            if (mesh.Normals != null)
                Array.Copy(mesh.Normals, 0, normals, first, count);
            for (var v = 0; v < count; v++)
                Weigh(mesh.Skin, v, first + v, stride, counts, skinBones, skinWeights, dominant);
            swaps.TryGetValue(mesh.MeshIndex, out var swap);
            foreach (var submesh in mesh.Submeshes)
            {
                if ((submesh.AttributeMask & ~attributes) != 0)
                    continue;
                for (var i = 0; i < submesh.Indices.Length; i++)
                {
                    var vertex = swap != null && swap.TryGetValue(submesh.MeshIndexStart + i, out var shaped) ? shaped : submesh.Indices[i];
                    triangles.Add(first + vertex);
                }
            }
            first += count;
        }
        var drawn = triangles.ToArray();
        var used = new bool[total];
        var visible = 0;
        foreach (var vertex in drawn)
            if (!used[vertex])
            {
                used[vertex] = true;
                visible++;
            }
        return new ContactModel([.. model.Bones], positions, normals, stride, counts, skinBones, skinWeights, dominant, drawn, visible,
            MedianEdgeOf(positions, drawn));
    }

    /// <summary>The median edge length of a sample of the triangles' edges, metres; 0 without triangles.</summary>
    public static float MedianEdgeOf(Vector3[] positions, int[] triangles)
    {
        var count = triangles.Length / 3;
        if (count == 0)
            return 0;
        var step = Math.Max(1, count * 3 / EdgeSample);
        var lengths = new List<float>(Math.Min(count * 3, EdgeSample + 3));
        for (var t = 0; t < count; t += step)
        {
            var (a, b, c) = (positions[triangles[t * 3]], positions[triangles[t * 3 + 1]], positions[triangles[t * 3 + 2]]);
            lengths.Add(Vector3.Distance(a, b));
            lengths.Add(Vector3.Distance(b, c));
            lengths.Add(Vector3.Distance(c, a));
        }
        lengths.Sort();
        return lengths[lengths.Count / 2];
    }

    // One vertex's used slots moved to the front with their weights normalised, and its bone with the most weight.
    private static void Weigh(MdlSkin? skin, int v, int at, int stride, byte[] counts, int[] bones, float[] weights, int[] dominant)
    {
        dominant[at] = -1;
        if (skin == null)
        {
            counts[at] = Rigid;
            return;
        }
        var n = skin.Influences;
        var used = 0;
        var sum = 0f;
        var best = 0f;
        for (var i = 0; i < n; i++)
        {
            var bone = skin.Bones[v * n + i];
            var weight = skin.Weights[v * n + i];
            if (bone < 0 || !(weight > 0))
                continue;
            bones[at * stride + used] = bone;
            weights[at * stride + used] = weight;
            sum += weight;
            if (weight > best)
            {
                best = weight;
                dominant[at] = bone;
            }
            used++;
        }
        for (var i = 0; i < used; i++)
            weights[at * stride + i] /= sum;
        counts[at] = (byte)used;
    }

    // Per mesh, the indices (counted from the mesh's first) the enabled shapes draw other vertices at.
    private static Dictionary<int, Dictionary<int, int>> Swaps(MdlModel model, uint shapes)
    {
        var swaps = new Dictionary<int, Dictionary<int, int>>();
        for (var s = 0; s < model.Shapes.Count && s < 32; s++)
        {
            if ((shapes & (1u << s)) == 0)
                continue;
            foreach (var shapeMesh in model.Shapes[s].Meshes)
            {
                if (!swaps.TryGetValue(shapeMesh.MeshIndex, out var swap))
                    swaps[shapeMesh.MeshIndex] = swap = [];
                for (var i = 0; i < shapeMesh.Indices.Length; i++)
                    swap[shapeMesh.Indices[i]] = shapeMesh.Vertices[i];
            }
        }
        return swaps;
    }
}
