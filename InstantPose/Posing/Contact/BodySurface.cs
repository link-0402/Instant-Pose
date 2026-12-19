using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// A spot on a body surface: where it is, the normal there (the corners' normals blended), its triangle, the bone with the most weight at the
/// triangle's nearest corner, the actor (object index) it belongs to and how far it lies from the query (along the ray for a raycast).
/// </summary>
internal readonly record struct SurfacePoint(Vector3 Point, Vector3 Normal, int Triangle, string Bone, int Actor, float Distance);

/// <summary>
/// A surface's triangles cut into groups (<see cref="BodySurface.Group"/>): each triangle's group, and for each group but 0 a grid of its own
/// and its triangles (the grid's entries index them). Immutable; any thread.
/// </summary>
internal sealed class SurfaceGroups(int[] groups, SurfaceCells?[] cells, int[][] triangles)
{
    public int[] Groups { get; } = groups;
    public SurfaceCells?[] Cells { get; } = cells;
    public int[][] Triangles { get; } = triangles;
}

/// <summary>
/// The posed meshes of one or more actors as one triangle soup in world space, for hand contact (step H1 of the contact map): an adaptive
/// uniform hash grid (<see cref="SurfaceCells"/>, a cell three times the median edge, 1.2 to 5 cm), the closest point to a spot (rings of
/// cells walked outward), a raycast (the grid walked along the ray), and each triangle's outer-layer flag: a triangle is covered when a ray
/// of <see cref="CoverRay"/> along its normal meets the back of another triangle of the same actor that isn't hair, so a hand lands on the
/// clothing, not the skin under it, while surfaces facing each other (an inner arm and the torso, inner thighs, creases) both stay outer. The flags are worked out when a query first needs them (or all at once by <see cref="ComputeOuterLayer"/>). The ideas
/// follow Posegraph's <c>Surface.cs</c>; the code is Instant Pose's own. Immutable but for those flags, whose writes are idempotent, so
/// queries may run on any threads at once. No game access: the offline tests compile this file.
/// </summary>
internal sealed class BodySurface
{
    public const float MinCell = 0.012f;
    public const float MaxCell = 0.05f;

    /// <summary>How far along its normal a triangle looks for cover, metres.</summary>
    public const float CoverRay = 0.08f;

    // The cover ray starts this far off its triangle, so neighbours sharing its edges don't count.
    private const float CoverStart = 0.0005f;
    // How far, metres, a cover ray's ends may lie on one side of a triangle's plane and the triangle still be tested: the plane test only
    // passes over triangles whose plane the ray can't cross, with a margin far past float noise, so the ray test decides every other one.
    private const float PlaneSlack = 1e-5f;
    private const byte Unknown = 0, Outer = 1, CoveredFlag = 2;
    private const int MaxRings = 256;
    private const int MaxSteps = 1 << 16;

    private readonly Vector3[] positions;
    private readonly Vector3[] normals;
    private readonly int[] triangles;
    private readonly int[] triangleActor;
    private readonly bool[] triangleHair;
    private readonly int[] vertexBone;
    private readonly string[] boneNames;
    private readonly int[] actors;
    private readonly Vector3[] faceNormals;
    // Each triangle's plane for the cover rays: its face normal and that normal's dot with its first corner taken from its bounding sphere's
    // centre, so the numbers stay small however far the surface spans or lies from the world's origin.
    private readonly Vector4[] planes;
    // Each triangle's actor for the cover rays, -1 for hair (which never covers): one read passes over both.
    private readonly int[] coverActor;
    // Each triangle's bounding sphere: its corners' mean and the farthest corner's distance from it, a cheap bound for the closest-spot search.
    private readonly Vector4[] spheres;
    private readonly byte[] outer;
    private readonly SurfaceCells cells;
    private readonly Vector3 low;
    private readonly Vector3 high;

    /// <param name="positions">Each vertex in the world.</param>
    /// <param name="normals">Each vertex's normal in the world, zero where it has none.</param>
    /// <param name="triangles">Three vertex indices per triangle; every corner finite.</param>
    /// <param name="triangleActor">Each triangle's actor, an index into <paramref name="actors"/>.</param>
    /// <param name="triangleHair">Whether each triangle is hair, which never counts as cover.</param>
    /// <param name="vertexBone">Each vertex's bone with the most weight, an index into <paramref name="boneNames"/>, -1 for none.</param>
    /// <param name="actors">The actors' object indices.</param>
    /// <param name="cell">The grid's cell, metres; by default three times the median edge, kept to 1.2-5 cm.</param>
    public BodySurface(Vector3[] positions, Vector3[] normals, int[] triangles, int[] triangleActor, bool[] triangleHair, int[] vertexBone,
        string[] boneNames, int[] actors, float? cell = null)
    {
        this.positions = positions;
        this.normals = normals;
        this.triangles = triangles;
        this.triangleActor = triangleActor;
        this.triangleHair = triangleHair;
        this.vertexBone = vertexBone;
        this.boneNames = boneNames;
        this.actors = actors;
        var count = triangles.Length / 3;
        faceNormals = new Vector3[count];
        spheres = new Vector4[count];
        outer = new byte[count];
        low = new Vector3(float.MaxValue);
        high = new Vector3(float.MinValue);
        for (var t = 0; t < count; t++)
        {
            var (a, b, c) = (triangles[t * 3], triangles[t * 3 + 1], triangles[t * 3 + 2]);
            var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            var length = face.Length();
            face = length > 1e-12f ? face / length : Vector3.Zero;
            // The winding says outward (counter-clockwise seen from outside); the corners' normals win where they disagree.
            if (Vector3.Dot(face, normals[a] + normals[b] + normals[c]) < 0)
                face = -face;
            faceNormals[t] = face;
            var middle = (positions[a] + positions[b] + positions[c]) / 3;
            spheres[t] = new Vector4(middle, MathF.Sqrt(MathF.Max(Vector3.DistanceSquared(middle, positions[a]),
                MathF.Max(Vector3.DistanceSquared(middle, positions[b]), Vector3.DistanceSquared(middle, positions[c])))));
            low = Vector3.Min(low, Vector3.Min(positions[a], Vector3.Min(positions[b], positions[c])));
            high = Vector3.Max(high, Vector3.Max(positions[a], Vector3.Max(positions[b], positions[c])));
        }
        planes = new Vector4[count];
        coverActor = new int[count];
        for (var t = 0; t < count; t++)
        {
            planes[t] = new Vector4(faceNormals[t], Vector3.Dot(faceNormals[t], new Vector3(spheres[t].X, spheres[t].Y, spheres[t].Z) - positions[triangles[t * 3]]));
            coverActor[t] = triangleHair[t] ? -1 : triangleActor[t];
        }
        MedianEdge = ContactModel.MedianEdgeOf(positions, triangles);
        Cell = cell ?? Math.Clamp(3 * MedianEdge, MinCell, MaxCell);
        cells = SurfaceCells.Build(positions, triangles, Cell);
    }

    public int TriangleCount => faceNormals.Length;

    public int VertexCount => positions.Length;

    /// <summary>The grid's cell, metres.</summary>
    public float Cell { get; }

    public float MedianEdge { get; }

    public int CellCount => cells.CellCount;

    /// <summary>The actors' object indices.</summary>
    public IReadOnlyList<int> Actors => actors;

    /// <summary>A triangle's corner in the world.</summary>
    public Vector3 Corner(int triangle, int corner) => positions[triangles[triangle * 3 + corner]];

    public Vector3 FaceNormal(int triangle) => faceNormals[triangle];

    /// <summary>A triangle's corner's vertex index.</summary>
    public int CornerVertex(int triangle, int corner) => triangles[triangle * 3 + corner];

    /// <summary>A vertex's normal in the world, zero where it has none.</summary>
    public Vector3 VertexNormal(int vertex) => normals[vertex];

    /// <summary>A vertex in the world.</summary>
    public Vector3 Vertex(int vertex) => positions[vertex];

    /// <summary>The object index of a triangle's actor.</summary>
    public int ActorOf(int triangle) => actors[triangleActor[triangle]];

    /// <summary>How many bone names the surface's vertices refer to (<see cref="BoneName"/>).</summary>
    public int BoneCount => boneNames.Length;

    /// <summary>A bone's name by its index in the surface's table.</summary>
    public string BoneName(int bone) => boneNames[bone];

    /// <summary>The bone with the most weight at a triangle's corner, an index into the surface's table (<see cref="BoneName"/>), -1 for none.</summary>
    public int CornerBone(int triangle, int corner) => vertexBone[triangles[triangle * 3 + corner]];

    public bool IsHair(int triangle) => triangleHair[triangle];

    /// <summary>Whether no triangle of its own actor (hair aside) faces away from it within <see cref="CoverRay"/> along its normal.</summary>
    public bool IsOuter(int triangle)
    {
        var known = outer[triangle];
        if (known != Unknown)
            return known == Outer;
        var covered = Covered(triangle);
        outer[triangle] = covered ? CoveredFlag : Outer;
        return !covered;
    }

    /// <summary>Works out every triangle's outer-layer flag, on several threads.</summary>
    public void ComputeOuterLayer()
    {
        if (TriangleCount == 0)
            return;
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(0, TriangleCount, 2048), range =>
        {
            for (var t = range.Item1; t < range.Item2; t++)
                IsOuter(t);
        });
    }

    /// <summary>How many triangles are known to be outer layer (all are known after <see cref="ComputeOuterLayer"/>).</summary>
    public int OuterCount()
    {
        var count = 0;
        foreach (var flag in outer)
            if (flag == Outer)
                count++;
        return count;
    }

    /// <summary>
    /// The surface's closest spot to <paramref name="point"/> within <paramref name="maxDistance"/>, on the outer layer only unless
    /// <paramref name="outerOnly"/> is false; null when there is none.
    /// </summary>
    public SurfacePoint? Closest(Vector3 point, float maxDistance, bool outerOnly = true) => Closest(point, maxDistance, outerOnly, cells, null, null, 0, -1, false);

    /// <summary><see cref="Closest(Vector3, float, bool)"/> on the outer layer, hair passed over.</summary>
    public SurfacePoint? ClosestSkin(Vector3 point, float maxDistance) => Closest(point, maxDistance, true, cells, null, null, 0, -1, true);

    /// <summary>
    /// Grids of their own over the triangles <paramref name="groups"/> (one entry per triangle, 0 to <paramref name="count"/> - 1) puts in each
    /// group but 0, for <see cref="Closest(Vector3, float, SurfaceGroups, int)"/>: a search of such a group never passes over another's
    /// triangles. Group 0 (the rest, usually the most) is searched in the surface's own grid, the others' triangles passed over.
    /// </summary>
    public SurfaceGroups Group(int[] groups, int count)
    {
        var members = new List<int>[count];
        for (var g = 1; g < count; g++)
            members[g] = [];
        for (var t = 0; t < groups.Length; t++)
            if (groups[t] > 0)
                members[groups[t]].Add(t);
        var grids = new SurfaceCells?[count];
        var maps = new int[count][];
        for (var g = 1; g < count; g++)
        {
            maps[g] = [.. members[g]];
            var corners = new int[maps[g].Length * 3];
            for (var i = 0; i < maps[g].Length; i++)
                for (var c = 0; c < 3; c++)
                    corners[i * 3 + c] = triangles[maps[g][i] * 3 + c];
            grids[g] = SurfaceCells.Build(positions, corners, Cell);
        }
        return new SurfaceGroups(groups, grids, maps);
    }

    /// <summary>
    /// The outer layer's closest spot to <paramref name="point"/> within <paramref name="maxDistance"/> among the triangles of one group of
    /// <paramref name="grouped"/>; null when there is none. Allocates nothing. <paramref name="hint"/> is a triangle an earlier search of
    /// the group found (-1 for none): a search near it then starts bounded by it, and it is set to this one's. The spot is the same without it.
    /// </summary>
    public SurfacePoint? Closest(Vector3 point, float maxDistance, SurfaceGroups grouped, int group, ref int hint)
    {
        var spot = grouped.Cells[group] is { } grid
            ? Closest(point, maxDistance, true, grid, grouped.Triangles[group], null, group, hint, false)
            : Closest(point, maxDistance, true, cells, null, grouped.Groups, group, hint, false);
        if (spot is { } found)
            hint = found.Triangle;
        return spot;
    }

    // Searches `grid`, whose entries are triangles, or indices into `map` when it is given; with `groups`, only the triangles in `group`;
    // bounded from the start by triangle `hint` (one the search may find) unless it is -1; hair passed over with `noHair`.
    private SurfacePoint? Closest(Vector3 point, float maxDistance, bool outerOnly, SurfaceCells grid, int[]? map, int[]? groups, int group, int hint,
        bool noHair)
    {
        if (TriangleCount == 0 || !(maxDistance > 0) || !float.IsFinite(point.X + point.Y + point.Z))
            return null;
        // Nothing to find when the point is farther than that from everything.
        var outside = Vector3.Max(Vector3.Zero, Vector3.Max(low - point, point - high));
        if (outside.LengthSquared() > maxDistance * maxDistance)
            return null;
        var size = grid.Size;
        var (cx, cy, cz) = grid.CellOf(point);
        var rings = Math.Min(MaxRings, (int)MathF.Ceiling(maxDistance / size));
        var best = maxDistance * maxDistance * 1.000001f;
        var bestRoot = MathF.Sqrt(best);
        var found = -1;
        var weights = Vector3.Zero;
        var at = Vector3.Zero;
        var visit = Visits.Next(TriangleCount);
        var seen = Visits.Stamps();
        if (hint >= 0 && hint < TriangleCount)
        {
            var q = SkinMath.Closest(point, Corner(hint, 0), Corner(hint, 1), Corner(hint, 2), out var w);
            if (Vector3.DistanceSquared(q, point) is var d2 && d2 < best)
                (best, bestRoot, found, weights, at) = (d2, MathF.Sqrt(d2), hint, w, q);
        }
        for (var r = 0; r <= rings; r++)
        {
            for (var dx = -r; dx <= r; dx++)
                for (var dy = -r; dy <= r; dy++)
                {
                    var shell = Math.Abs(dx) == r || Math.Abs(dy) == r;
                    for (var dz = -r; dz <= r; dz += shell || r == 0 ? 1 : 2 * r)
                    {
                        // A cell no nearer than the best so far holds nothing closer (the cube's corners past the search's reach, mostly).
                        if (Gap(point.X, cx + dx, size) + Gap(point.Y, cy + dy, size) + Gap(point.Z, cz + dz, size) > best)
                            continue;
                        foreach (var item in grid.At(cx + dx, cy + dy, cz + dz))
                        {
                            var t = map != null ? map[item] : item;
                            if (seen[t] == visit)
                                continue;
                            seen[t] = visit;
                            if (groups != null && groups[t] != group || noHair && triangleHair[t])
                                continue;
                            // No nearer than its bounding sphere: past the best so far, no need to find its closest spot.
                            var sphere = spheres[t];
                            var bound = bestRoot + sphere.W;
                            if (Vector3.DistanceSquared(point, new Vector3(sphere.X, sphere.Y, sphere.Z)) > bound * bound)
                                continue;
                            var q = SkinMath.Closest(point, Corner(t, 0), Corner(t, 1), Corner(t, 2), out var w);
                            var d2 = Vector3.DistanceSquared(q, point);
                            if (d2 >= best || outerOnly && !IsOuter(t))
                                continue;
                            (best, found, weights, at) = (d2, t, w, q);
                            bestRoot = MathF.Sqrt(d2);
                        }
                    }
                }
            // Every triangle not seen yet lies in cells at least r cells away.
            if (r * size * (r * size) >= best)
                break;
        }
        return found < 0 ? null : Spot(found, at, weights, MathF.Sqrt(best));
    }

    // The squared distance from a coordinate to a cell's span on that axis, the span widened a hair for the grid's rounding.
    private static float Gap(float at, int cell, float size)
    {
        var (from, to) = (cell * size - 1e-5f, (cell + 1) * size + 1e-5f);
        var gap = at < from ? from - at : at > to ? at - to : 0;
        return gap * gap;
    }

    /// <summary>
    /// The first spot along the ray from <paramref name="origin"/> within <paramref name="maxDistance"/>, hit from either side, any layer;
    /// null when it misses.
    /// </summary>
    public SurfacePoint? Raycast(Vector3 origin, Vector3 direction, float maxDistance, bool noHair = false)
    {
        if (direction.LengthSquared() < 1e-12f)
            return null;
        direction = Vector3.Normalize(direction);
        if (Cast(origin, direction, maxDistance, noHair) is not { } hit)
            return null;
        var at = origin + direction * hit.Distance;
        var weights = new Vector3(1 - hit.Barycentric.X - hit.Barycentric.Y, hit.Barycentric.X, hit.Barycentric.Y);
        return Spot(hit.Triangle, at, weights, hit.Distance);
    }

    /// <summary>
    /// The normal over the patch around <paramref name="at"/>: the area-weighted mean of the outer-layer triangles of its actor that come
    /// within <paramref name="radius"/> of it, for a palm to lie flat on. The spot's own normal when there are none.
    /// </summary>
    public Vector3 PatchNormal(SurfacePoint at, float radius = 0.03f)
    {
        if (TriangleCount == 0 || !(radius > 0))
            return at.Normal;
        var actor = triangleActor[at.Triangle];
        var (lx, ly, lz) = cells.CellOf(at.Point - new Vector3(radius));
        var (hx, hy, hz) = cells.CellOf(at.Point + new Vector3(radius));
        var sum = Vector3.Zero;
        var visit = Visits.Next(TriangleCount);
        var seen = Visits.Stamps();
        for (var x = lx; x <= hx; x++)
            for (var y = ly; y <= hy; y++)
                for (var z = lz; z <= hz; z++)
                    foreach (var t in cells.At(x, y, z))
                    {
                        if (seen[t] == visit)
                            continue;
                        seen[t] = visit;
                        if (triangleActor[t] != actor || Vector3.DistanceSquared(SkinMath.Closest(at.Point, Corner(t, 0), Corner(t, 1), Corner(t, 2), out _), at.Point) > radius * radius
                            || !IsOuter(t))
                            continue;
                        // The cross product's length is twice the area.
                        sum += faceNormals[t] * Vector3.Cross(Corner(t, 1) - Corner(t, 0), Corner(t, 2) - Corner(t, 0)).Length();
                    }
        return sum.LengthSquared() > 1e-20f ? Vector3.Normalize(sum) : at.Normal;
    }

    private Vector3 Centroid(int t) => (Corner(t, 0) + Corner(t, 1) + Corner(t, 2)) / 3;

    // The spot on triangle t at `point` with barycentric weights of its corners.
    private SurfacePoint Spot(int t, Vector3 point, Vector3 weights, float distance)
    {
        var (a, b, c) = (triangles[t * 3], triangles[t * 3 + 1], triangles[t * 3 + 2]);
        var normal = normals[a] * weights.X + normals[b] * weights.Y + normals[c] * weights.Z;
        normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : faceNormals[t];
        var nearest = weights.X >= weights.Y && weights.X >= weights.Z ? a : weights.Y >= weights.Z ? b : c;
        var bone = vertexBone[nearest];
        return new SurfacePoint(point, normal, t, bone >= 0 ? boneNames[bone] : string.Empty, actors[triangleActor[t]], distance);
    }

    /// <summary>
    /// Whether <paramref name="triangle"/>'s cover ray (<see cref="CoverRay"/> along its normal from just off its centroid) meets the back of
    /// another triangle of its actor that isn't hair. It walks the grid's cells as <see cref="Cast"/> does, but from the ray's start rather
    /// than where it enters the bounds and on to its end rather than where it leaves them (past them lie only empty cells), stops at the first
    /// hit, passes over a triangle whose plane both its ends lie on one side of before the ray test (<see cref="planes"/>), and marks nothing: a
    /// triangle in two cells is tested twice, which costs less than the marks. All in plain floats, which an unoptimised (Debug) build runs far
    /// faster than vector calls: the outer layer is most of a surface's build.
    /// </summary>
    private bool Covered(int triangle)
    {
        var face = faceNormals[triangle];
        if (face == Vector3.Zero)
            return false;
        var origin = Centroid(triangle) + face * CoverStart;
        var actor = triangleActor[triangle];
        var size = cells.Size;
        var (x, y, z) = cells.CellOf(origin);
        var (dx, dy, dz) = (face.X, face.Y, face.Z);

        int sx = MathF.Sign(dx), sy = MathF.Sign(dy), sz = MathF.Sign(dz);
        var nx = sx == 0 ? float.PositiveInfinity : ((x + (sx > 0 ? 1 : 0)) * size - origin.X) / dx;
        var ny = sy == 0 ? float.PositiveInfinity : ((y + (sy > 0 ? 1 : 0)) * size - origin.Y) / dy;
        var nz = sz == 0 ? float.PositiveInfinity : ((z + (sz > 0 ? 1 : 0)) * size - origin.Z) / dz;
        var ex = MathF.Abs(dx) < 1e-12f ? float.PositiveInfinity : size / MathF.Abs(dx);
        var ey = MathF.Abs(dy) < 1e-12f ? float.PositiveInfinity : size / MathF.Abs(dy);
        var ez = MathF.Abs(dz) < 1e-12f ? float.PositiveInfinity : size / MathF.Abs(dz);
        var items = cells.Items;
        for (var steps = 0; steps < MaxSteps; steps++)
        {
            cells.Find(x, y, z, out var first, out var end);
            for (var i = first; i < end; i++)
            {
                var t = items[i];
                if (coverActor[t] != actor || t == triangle)
                    continue;
                ref readonly var plane = ref planes[t];
                var along = plane.X * dx + plane.Y * dy + plane.Z * dz;
                if (along <= 0)
                    continue;
                // Where the ray's ends lie from the plane (through the sphere's centre: n·(origin − centre) + n·(centre − corner)): both in
                // front, or both behind, and it can't cross it.
                ref readonly var sphere = ref spheres[t];
                var (wx, wy, wz) = (sphere.X - origin.X, sphere.Y - origin.Y, sphere.Z - origin.Z);
                var start = plane.W - (plane.X * wx + plane.Y * wy + plane.Z * wz);
                if (start > PlaneSlack || start + along * CoverRay < -PlaneSlack)
                    continue;
                // Nor can it meet a triangle whose bounding sphere lies off the ray (a plane tilted across it, beside it).
                var at = Math.Clamp(wx * dx + wy * dy + wz * dz, 0, CoverRay);
                var (px, py, pz) = (wx - dx * at, wy - dy * at, wz - dz * at);
                var reach = sphere.W + PlaneSlack;
                if (px * px + py * py + pz * pz > reach * reach)
                    continue;
                var corner = t * 3;
                if (SkinMath.Hit(origin, face, positions[triangles[corner]], positions[triangles[corner + 1]], positions[triangles[corner + 2]], out var length, out _) &&
                    length <= CoverRay)
                    return true;
            }
            if (nx <= ny && nx <= nz)
            {
                if (nx > CoverRay)
                    return false;
                x += sx;
                nx += ex;
            }
            else if (ny <= nz)
            {
                if (ny > CoverRay)
                    return false;
                y += sy;
                ny += ey;
            }
            else
            {
                if (nz > CoverRay)
                    return false;
                z += sz;
                nz += ez;
            }
        }
        return false;
    }

    /// <summary>
    /// The nearest triangle the ray hits within <paramref name="maxDistance"/>, walking the grid's cells along the ray (Amanatides and Woo),
    /// hair passed over with <paramref name="noHair"/>.
    /// </summary>
    private (int Triangle, float Distance, Vector2 Barycentric)? Cast(Vector3 origin, Vector3 direction, float maxDistance, bool noHair)
    {
        if (TriangleCount == 0 || !(maxDistance > 0))
            return null;
        // The part of the ray inside the surface's bounds.
        var enter = 0f;
        var exit = maxDistance;
        for (var axis = 0; axis < 3; axis++)
        {
            var o = origin[axis];
            var d = direction[axis];
            var (lo, hi) = (low[axis] - 1e-4f, high[axis] + 1e-4f);
            if (MathF.Abs(d) < 1e-12f)
            {
                if (o < lo || o > hi)
                    return null;
                continue;
            }
            var (t0, t1) = ((lo - o) / d, (hi - o) / d);
            if (t0 > t1)
                (t0, t1) = (t1, t0);
            enter = MathF.Max(enter, t0);
            exit = MathF.Min(exit, t1);
            if (enter > exit)
                return null;
        }
        var size = cells.Size;
        var (x, y, z) = cells.CellOf(origin + direction * enter);
        var step = (X: MathF.Sign(direction.X), Y: MathF.Sign(direction.Y), Z: MathF.Sign(direction.Z));
        float Next(int cell, int sign, float o, float d) =>
            sign == 0 ? float.PositiveInfinity : ((cell + (sign > 0 ? 1 : 0)) * size - o) / d;
        float Delta(float d) => MathF.Abs(d) < 1e-12f ? float.PositiveInfinity : size / MathF.Abs(d);
        var next = (X: Next(x, step.X, origin.X, direction.X), Y: Next(y, step.Y, origin.Y, direction.Y), Z: Next(z, step.Z, origin.Z, direction.Z));
        var delta = (X: Delta(direction.X), Y: Delta(direction.Y), Z: Delta(direction.Z));
        var best = maxDistance;
        var found = -1;
        var barycentric = Vector2.Zero;
        var visit = Visits.Next(TriangleCount);
        var seen = Visits.Stamps();
        for (var steps = 0; steps < MaxSteps; steps++)
        {
            foreach (var t in cells.At(x, y, z))
            {
                if (seen[t] == visit)
                    continue;
                seen[t] = visit;
                if (noHair && triangleHair[t])
                    continue;
                if (SkinMath.Hit(origin, direction, Corner(t, 0), Corner(t, 1), Corner(t, 2), out var distance, out var at) && distance <= best)
                    (best, found, barycentric) = (distance, t, at);
            }
            var leave = MathF.Min(next.X, MathF.Min(next.Y, next.Z));
            // A hit inside this cell can't be beaten by a later one; past the bounds there is nothing.
            if (found >= 0 && best <= leave || leave > exit)
                break;
            if (next.X <= next.Y && next.X <= next.Z)
            {
                x += step.X;
                next.X += delta.X;
            }
            else if (next.Y <= next.Z)
            {
                y += step.Y;
                next.Y += delta.Y;
            }
            else
            {
                z += step.Z;
                next.Z += delta.Z;
            }
        }
        return found < 0 ? null : (found, best, barycentric);
    }

    /// <summary>
    /// The marks that keep a query from testing a triangle twice (a triangle sits in every cell it touches): one array per thread, stamped with
    /// a new number per query, so queries on several threads never share one. The cover rays inside a query mark nothing.
    /// </summary>
    private static class Visits
    {
        [ThreadStatic] private static int[]? stamps;
        [ThreadStatic] private static int generation;

        public static int[] Stamps() => stamps!;

        /// <summary>A fresh stamp, the array at least <paramref name="count"/> long.</summary>
        public static int Next(int count)
        {
            if (stamps == null || stamps.Length < count)
            {
                stamps = new int[Math.Max(count, 1024)];
                generation = 0;
            }
            if (++generation == int.MaxValue)
            {
                Array.Clear(stamps);
                generation = 1;
            }
            return generation;
        }
    }
}
