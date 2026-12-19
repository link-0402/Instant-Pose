using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// The bodies a whole arm keeps out of as their mesh surface (step A2 of the contact map), following the bones the arm's solve turns: a
/// <see cref="ContactSurface"/> read where the drag began, cut into parts that each move rigidly with one bone of the solve.
/// <list type="bullet">
/// <item>Each of the posed actor's triangles rides one bone: the bone with the most weight at two of its corners (at its first corner when all
/// three differ), or its nearest parent the solve may turn. Bones below it that the solve doesn't turn keep their local turns, so the triangle
/// moves as that ride bone does. A face's or hair's bone counts as the body bone its partial hangs from.</item>
/// <item>Part 0 is the static part: the posed actor's triangles with no ride bone (the hips, the legs) and every other actor's. Each ride bone
/// present is one more part, its own residual in the solve.</item>
/// <item>A part's depth: the point taken back into the pose the surface was read in by its ride bone's turn since the drag began, then measured
/// against that part's stand-in: its outer-layer vertices thinned to one point per <see cref="ProxyCell"/> voxel (and way they face), each with
/// its mean normal, in a small grid of their own; the depth is the distance along the nearest point's normal. Within a few millimetres of the
/// triangles (the offline tests measure it) at a fraction of their cost: the solve asks a thousand depths a drag frame. Read only while the ball
/// touches or sinks in, <see cref="Margin"/> outside beyond. With <c>triangles</c> the part's own triangles are searched instead (exact,
/// slower; the tests compare the two).</item>
/// <item>A point farther than that from every surface may still lie deep inside a body (the middle of the torso): the static part then casts
/// <see cref="DeepRay"/> with the point taken back by the chest's turn, and reads it as inside by the query's reach.</item>
/// </list>
/// Built once per drag, off the framework thread (tens of milliseconds on a full body). Every actor but the posed one stays where it was read.
/// Pure in what it reads (with <c>triangles</c> each part keeps its last spot found, only to start the next search from); one solve at a time.
/// The offline tests compile this file.
/// </summary>
internal sealed class PosedSurface : IArmObstacle
{
    /// <summary>How far past the ball's radius a part looks for its surface, world metres.</summary>
    public const float Margin = .005f;

    /// <summary>The stand-in's voxel, world metres: one point per voxel and facing.</summary>
    public const float ProxyCell = .01f;

    private readonly ContactSurface surface;
    // Each triangle's part, each part's ride bone (skeleton index; -1 for the static part) and where it stood when the drag began.
    private readonly SurfaceGroups? groups;
    // Each part's last spot found, which bounds its next search from the start (the solve's tries lie close together); never changes a depth.
    private readonly int[]? hints;
    // Each part's stand-in, unless the triangles are searched.
    private readonly ProxyPoints?[]? proxies;
    private readonly int[] rides;
    private readonly MotionTransform[] starts;
    // Each part's triangles' bounds in the world, one box per actor, so a point far from a part costs no search.
    private readonly (Vector3 Low, Vector3 High)[][] boxes;
    // The chest, whose turn takes a point back for the deep-inside ray; -1 when the solve doesn't turn it.
    private readonly int chest = -1;
    private readonly MotionTransform chestStart;
    // Each part's bounding sphere, world metres: about its ride bone (where the bone is now), for part 0 about its bounds' middle (model space).
    private readonly float[] extents;
    private readonly Vector3 middle;
    // DeepRay in the world.
    private readonly Vector3 deepRay;
    // The last turn each part's bone (the chest's last) took a point back by and the rotation it was for: a residual's samples share them.
    private readonly Quaternion[] turnFor, turnBack;

    /// <param name="surface">The bodies as read where the drag began, seen from the posed actor's model space.</param>
    /// <param name="skeleton">The solve's skeleton (the body partial's).</param>
    /// <param name="start">The model pose the drag began from, which the surface was read in.</param>
    /// <param name="turned">Every bone the solve may turn (<see cref="ArmChain.Touched"/>).</param>
    /// <param name="ownActor">The posed actor's object index.</param>
    /// <param name="boneOf">A surface bone's name to its skeleton index, or the body bone its partial hangs from; -1 for none. By name in
    /// <paramref name="skeleton"/> when null.</param>
    /// <param name="triangles">Search each part's triangles instead of its stand-in.</param>
    public PosedSurface(ContactSurface surface, SkeletonDescription skeleton, ReadOnlySpan<MotionTransform> start, IEnumerable<int> turned, int ownActor,
        Func<string, int>? boneOf = null, bool triangles = false)
    {
        this.surface = surface;
        var body = surface.Surface;
        var index = MotionMath.Index(skeleton);
        boneOf ??= name => index.TryGetValue(name, out var found) ? found : -1;
        var free = new bool[skeleton.Bones.Length];
        foreach (var bone in turned)
            if (bone >= 0 && bone < free.Length && bone < start.Length)
                free[bone] = true;
        // Each surface bone's ride bone: itself or its nearest parent the solve turns.
        var rideOf = new int[body.BoneCount];
        for (var n = 0; n < rideOf.Length; n++)
        {
            var bone = boneOf(body.BoneName(n));
            while (bone >= 0 && bone < free.Length && !free[bone])
                bone = skeleton.Bones[bone].Parent;
            rideOf[n] = bone >= 0 && bone < free.Length ? bone : -1;
        }
        var partOf = new Dictionary<int, int>();
        List<int> ridden = [-1];
        var group = new int[body.TriangleCount];
        var boxed = new List<Dictionary<int, (Vector3 Low, Vector3 High)>> { new() };
        for (var t = 0; t < group.Length; t++)
        {
            // Hair is left out of every part: it is soft and often sits off the skin, so an arm may pass through it.
            if (body.IsHair(t))
            {
                group[t] = -1;
                continue;
            }
            var part = 0;
            if (body.ActorOf(t) == ownActor && Majority(body.CornerBone(t, 0), body.CornerBone(t, 1), body.CornerBone(t, 2)) is var named and >= 0 &&
                rideOf[named] is var ride and >= 0)
            {
                if (!partOf.TryGetValue(ride, out part))
                {
                    partOf[ride] = part = ridden.Count;
                    ridden.Add(ride);
                    boxed.Add([]);
                }
            }
            group[t] = part;
            var (a, b, c) = (body.Corner(t, 0), body.Corner(t, 1), body.Corner(t, 2));
            var (low, high) = (Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)));
            var actor = body.ActorOf(t);
            boxed[part][actor] = boxed[part].TryGetValue(actor, out var box) ? (Vector3.Min(box.Low, low), Vector3.Max(box.High, high)) : (low, high);
        }
        rides = [.. ridden];
        // Each moving part searched in a grid of its own: no pass over the static rest's triangles, nor the other parts'.
        if (triangles)
        {
            groups = body.Group(group, rides.Length);
            hints = [.. Enumerable.Repeat(-1, rides.Length)];
        }
        else
            proxies = Proxies(body, group, rides.Length);
        starts = new MotionTransform[rides.Length];
        for (var p = 1; p < rides.Length; p++)
            starts[p] = start[rides[p]];
        boxes = [.. boxed.Select(part => part.Values.ToArray())];
        if (index.TryGetValue("j_sebo_c", out var back) && back < free.Length && free[back])
            (chest, chestStart) = (back, start[back]);
        (turnFor, turnBack) = (new Quaternion[rides.Length + 1], new Quaternion[rides.Length + 1]);
        deepRay = Vector3.TransformNormal(DeepRay, surface.World) is var level && level.LengthSquared() > 1e-12f ? Vector3.Normalize(level) : DeepRay;
        Array.Fill(turnFor, new Quaternion(float.NaN, 0, 0, 0));
        var (low0, high0) = boxes[0].Length > 0 ? (boxes[0].Aggregate(new Vector3(float.MaxValue), (m, b) => Vector3.Min(m, b.Low)), boxes[0].Aggregate(new Vector3(float.MinValue), (m, b) => Vector3.Max(m, b.High))) : (Vector3.Zero, Vector3.Zero);
        var centre = (low0 + high0) / 2;
        middle = Matrix4x4.Invert(surface.World, out var toModel) ? Vector3.Transform(centre, toModel) : Vector3.Zero;
        var pivots = new Vector3[rides.Length];
        pivots[0] = centre;
        for (var p = 1; p < rides.Length; p++)
            pivots[p] = Vector3.Transform(starts[p].Position, surface.World);
        extents = new float[rides.Length];
        for (var t = 0; t < group.Length; t++)
            for (var c = 0; c < 3 && group[t] >= 0; c++)
                extents[group[t]] = MathF.Max(extents[group[t]], Vector3.Distance(body.Corner(t, c), pivots[group[t]]));
    }

    /// <summary>The static part and one per ride bone.</summary>
    public int Parts => rides.Length;

    /// <summary>A part's ride bone (skeleton index), -1 for the static part 0.</summary>
    public int Ride(int part) => rides[part];

    public float Depth(int part, Vector3 point, float radius, ReadOnlySpan<MotionTransform> model)
    {
        var reach = radius + surface.Model(Margin);
        var far = reach * surface.Scale;
        if (Signed(part, point, far, model) is { } signed)
            return radius - signed / surface.Scale;
        return part == 0 && Deep(point, far, model) ? radius + reach : radius - reach;
    }

    /// <summary>How far <paramref name="point"/> (model space) lies outside the part's surface, world metres (negative inside); null with none within <paramref name="far"/>.</summary>
    private float? Signed(int part, Vector3 point, float far, ReadOnlySpan<MotionTransform> model)
    {
        // Past the part's bounding sphere nothing to search: a distance, before any turn or transform.
        var pivot = part > 0 ? model[rides[part]].Position : middle;
        var bound = extents[part] + far;
        if (Vector3.DistanceSquared(point, pivot) * surface.Scale * surface.Scale > bound * bound)
            return null;
        var at = part > 0 ? Back(part, point, starts[part], model[rides[part]]) : point;
        var world = Vector3.Transform(at, surface.World);
        if (!Near(boxes[part], world, far))
            return null;
        if (proxies != null)
            // The nearest point may lie up to a voxel aside of the spot under the ball.
            return proxies[part] is { } stand && stand.Nearest(world, far + ProxyCell) is var nearest and >= 0
                ? Vector3.Dot(world - stand.At(nearest), stand.Normal(nearest))
                : null;
        if (surface.Surface.Closest(world, far, groups!, part, ref hints![part]) is not { } spot)
            return null;
        return Vector3.Dot(world - spot.Point, spot.Normal) < 0 ? -spot.Distance : spot.Distance;
    }

    /// <summary>
    /// The ray <see cref="Deep"/> casts, model space (it turns with the actor): mostly level, as a torso is narrower across than up, and off every
    /// axis so it doesn't run along a mesh's rows.
    /// </summary>
    public static readonly Vector3 DeepRay = Vector3.Normalize(new Vector3(.3f, .2f, 1));

    /// <summary>How far <see cref="DeepRay"/> looks, world metres: across a torso.</summary>
    public const float DeepReach = .4f;

    /// <summary>
    /// Whether <paramref name="point"/> (model space, the solve's pose) lies deep inside a body: taken back by the chest's turn, inside some part's
    /// bounds, the first surface <see cref="DeepRay"/> meets faces away from it, and no moving part has its surface within <paramref name="far"/>
    /// world metres (nearer, that part reads it, whichever way the ray went).
    /// </summary>
    private bool Deep(Vector3 point, float far, ReadOnlySpan<MotionTransform> model)
    {
        var inSphere = false;
        for (var p = 0; p < rides.Length && !inSphere; p++)
            inSphere = Vector3.DistanceSquared(point, p > 0 ? model[rides[p]].Position : middle) * surface.Scale * surface.Scale <= extents[p] * extents[p];
        if (!inSphere)
            return false;
        var at = chest >= 0 ? Back(rides.Length, point, chestStart, model[chest]) : point;
        var world = Vector3.Transform(at, surface.World);
        var within = false;
        foreach (var part in boxes)
            within |= Near(part, world, 0);
        if (!within || surface.Surface.Raycast(world, deepRay, DeepReach, noHair: true) is not { } hit || hit.Distance <= far || Vector3.Dot(hit.Normal, deepRay) <= 0)
            return false;
        for (var p = 1; p < rides.Length; p++)
            if (Signed(p, point, far, model) != null)
                return false;
        return true;
    }
    /// <summary>Whether <paramref name="world"/> lies within <paramref name="far"/> of any of the boxes.</summary>
    private static bool Near((Vector3 Low, Vector3 High)[] boxes, Vector3 world, float far)
    {
        foreach (var (low, high) in boxes)
            if (Vector3.Max(Vector3.Zero, Vector3.Max(low - world, world - high)).LengthSquared() <= far * far)
                return true;
        return false;
    }

    /// <summary><paramref name="point"/> carried by a bone from where it is now (<paramref name="now"/>) back to where it stood (<paramref name="start"/>).</summary>
    private Vector3 Back(int slot, Vector3 point, MotionTransform start, MotionTransform now)
    {
        if (turnFor[slot] != now.Rotation)
            (turnFor[slot], turnBack[slot]) = (now.Rotation,
                Quaternion.Normalize(Quaternion.Normalize(start.Rotation) * Quaternion.Inverse(Quaternion.Normalize(now.Rotation))));
        return start.Position + Vector3.Transform(point - now.Position, turnBack[slot]);
    }

    /// <summary>The bone two of three corners share, else the first's.</summary>
    private static int Majority(int a, int b, int c) => a == b || a == c ? a : b == c ? b : a;

    /// <summary>
    /// Each part's stand-in: its outer-layer triangles' vertices, each once, summed per <see cref="ProxyCell"/> voxel and the axis their normal
    /// leans most along (so a thin shell's two sides stay apart), each sum's mean position and normal one point. Null for a part with none.
    /// </summary>
    private static ProxyPoints?[] Proxies(BodySurface body, int[] group, int parts)
    {
        var sums = new Dictionary<(int X, int Y, int Z, int Facing), (Vector3 At, Vector3 Normal, int Count)>[parts];
        for (var p = 0; p < parts; p++)
            sums[p] = [];
        // The last part that took each vertex, plus one.
        var taken = new int[body.VertexCount];
        for (var t = 0; t < group.Length; t++)
        {
            var part = group[t];
            if (part < 0 || !body.IsOuter(t))
                continue;
            for (var c = 0; c < 3; c++)
            {
                var vertex = body.CornerVertex(t, c);
                if (taken[vertex] == part + 1)
                    continue;
                taken[vertex] = part + 1;
                var normal = body.VertexNormal(vertex);
                if (normal.LengthSquared() < 1e-12f)
                    normal = body.FaceNormal(t);
                if (normal.LengthSquared() < 1e-12f)
                    continue;
                var at = body.Vertex(vertex);
                var abs = Vector3.Abs(normal);
                var facing = abs.X >= abs.Y && abs.X >= abs.Z ? (normal.X > 0 ? 0 : 1) : abs.Y >= abs.Z ? (normal.Y > 0 ? 2 : 3) : normal.Z > 0 ? 4 : 5;
                var key = ((int)MathF.Floor(at.X / ProxyCell), (int)MathF.Floor(at.Y / ProxyCell), (int)MathF.Floor(at.Z / ProxyCell), facing);
                sums[part][key] = sums[part].TryGetValue(key, out var sum) ? (sum.At + at, sum.Normal + Vector3.Normalize(normal), sum.Count + 1) : (at, Vector3.Normalize(normal), 1);
            }
        }
        var proxies = new ProxyPoints?[parts];
        for (var p = 0; p < parts; p++)
        {
            var points = sums[p].Values.Where(sum => sum.Normal.LengthSquared() > 1e-8f).Select(sum => (sum.At / sum.Count, Vector3.Normalize(sum.Normal))).ToArray();
            proxies[p] = points.Length > 0 ? new ProxyPoints(points) : null;
        }
        return proxies;
    }
}

/// <summary>
/// Points with normals in a dense grid over their bounds (one start and count per cell), for the nearest point to a spot. Immutable; any thread.
/// </summary>
internal sealed class ProxyPoints
{
    // The grid's cell, metres, at least this; coarser where the points spread far enough to need more than MaxCells.
    private const float MinCell = .025f;
    private const int MaxCells = 1 << 20;

    private readonly Vector3[] at;
    private readonly Vector3[] normal;
    private readonly int[] start;
    private readonly Vector3 low;
    private readonly float size;
    private readonly (int X, int Y, int Z) count;

    public ProxyPoints((Vector3 At, Vector3 Normal)[] points)
    {
        low = new Vector3(float.MaxValue);
        var high = new Vector3(float.MinValue);
        foreach (var (p, _) in points)
            (low, high) = (Vector3.Min(low, p), Vector3.Max(high, p));
        var span = high - low;
        size = MathF.Max(MinCell, MathF.Cbrt((span.X + MinCell) * (span.Y + MinCell) * (span.Z + MinCell) / MaxCells));
        count = ((int)(span.X / size) + 1, (int)(span.Y / size) + 1, (int)(span.Z / size) + 1);
        var cells = new int[points.Length];
        start = new int[count.X * count.Y * count.Z + 1];
        for (var i = 0; i < points.Length; i++)
        {
            var (x, y, z) = Cell(points[i].At);
            cells[i] = (z * count.Y + y) * count.X + x;
            start[cells[i] + 1]++;
        }
        for (var c = 1; c < start.Length; c++)
            start[c] += start[c - 1];
        var cursor = (int[])start.Clone();
        (at, normal) = (new Vector3[points.Length], new Vector3[points.Length]);
        for (var i = 0; i < points.Length; i++)
        {
            var slot = cursor[cells[i]]++;
            (at[slot], normal[slot]) = points[i];
        }
    }

    public int Count => at.Length;

    public Vector3 At(int point) => at[point];

    public Vector3 Normal(int point) => normal[point];

    /// <summary>The nearest point within <paramref name="max"/> of <paramref name="point"/>, -1 for none. Allocates nothing.</summary>
    public int Nearest(Vector3 point, float max)
    {
        var (lx, ly, lz) = Cell(point - new Vector3(max));
        var (hx, hy, hz) = Cell(point + new Vector3(max));
        if (!float.IsFinite(point.X + point.Y + point.Z) || hx < 0 || hy < 0 || hz < 0 || lx >= count.X || ly >= count.Y || lz >= count.Z)
            return -1;
        (lx, ly, lz) = (Math.Max(lx, 0), Math.Max(ly, 0), Math.Max(lz, 0));
        (hx, hy, hz) = (Math.Min(hx, count.X - 1), Math.Min(hy, count.Y - 1), Math.Min(hz, count.Z - 1));
        var best = max * max;
        var found = -1;
        var local = point - low;
        for (var z = lz; z <= hz; z++)
        {
            var gz = Gap(local.Z, z);
            for (var y = ly; y <= hy; y++)
            {
                var gzy = gz + Gap(local.Y, y);
                if (gzy > best)
                    continue;
                var row = (z * count.Y + y) * count.X;
                for (var x = lx; x <= hx; x++)
                {
                    if (gzy + Gap(local.X, x) > best)
                        continue;
                    for (int i = start[row + x], end = start[row + x + 1]; i < end; i++)
                        if (Vector3.DistanceSquared(at[i], point) is var d2 && d2 < best)
                            (best, found) = (d2, i);
                }
            }
        }
        return found;
    }

    private (int X, int Y, int Z) Cell(Vector3 point)
    {
        var cell = (point - low) / size;
        return (Clamp(cell.X, count.X), Clamp(cell.Y, count.Y), Clamp(cell.Z, count.Z));
    }

    // A cell coordinate, kept a step outside the grid at most so far points stay cheap and in range of int.
    private static int Clamp(float cell, int count) => cell < -1 ? -1 : cell >= count ? count : (int)MathF.Floor(cell);

    // The squared distance from a coordinate (from the grid's low corner) to a cell's span on that axis.
    private float Gap(float at, int cell)
    {
        var (from, to) = (cell * size, (cell + 1) * size);
        var gap = at < from ? from - at : at > to ? at - to : 0;
        return gap * gap;
    }
}
