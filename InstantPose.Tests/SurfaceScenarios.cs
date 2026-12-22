using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Text;
using InstantPose.Posing;
using InstantPose.Posing.Contact;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The body surface (H1): the grid's closest point and raycast against brute force on random meshes, the outer layer on nested shells (hair
/// and other actors never cover), coarse models kept, trimming by radius and by excluded bones, the skinning (bind pose, pose, world,
/// racial deformer, eight weights), the model reader on a V6 file written here, attributes and shapes, the cache's keys, the model paths, and
/// a benchmark on a body of the size the budget names (180k drawn vertices, 233k triangles), whose times are printed, not checked.
/// </summary>
internal static class SurfaceScenarios
{
    public static void Run()
    {
        Scenarios.Run(ClosestMatchesBruteForce);
        Scenarios.Run(RaycastMatchesBruteForce);
        Scenarios.Run(OuterLayerOnNestedShells);
        Scenarios.Run(OuterLayerMatchesBruteForce);
        Scenarios.Run(HairAndOtherActorsNeverCover);
        Scenarios.Run(FacingSurfacesBothOuter);
        Scenarios.Run(PatchNormalAveragesTheOuterLayer);
        Scenarios.Run(CoarseModelsKept);
        Scenarios.Run(TrimmedByRadius);
        Scenarios.Run(TrimmedByExcludedBones);
        Scenarios.Run(MissingBonesAndLongEdgesDropped);
        Scenarios.Run(SkinningBindPoseWorld);
        Scenarios.Run(SkinningRacialDeformer);
        Scenarios.Run(SkinningEightWeights);
        Scenarios.Run(SkinningThroughATurnedParent);
        Scenarios.Run(ModelsMakeOneSkin);
        Scenarios.Run(PersonReadByTheLibrary);
        Scenarios.Run(ReaderReadsV6);
        Scenarios.Run(ReaderAttributesAndShapes);
        Scenarios.Run(ReaderRefusesBadFiles);
        Scenarios.Run(CacheKeyedByAttributes);
        Scenarios.Run(CacheDropsTheOldestAndNeverFaults);
        Scenarios.Run(ModelPathsRead);
        Scenarios.Run(Benchmark);
    }

    // ---- Grid queries ----

    static BodySurface Soup(Random random, int count, float size, out Vector3[] positions, out int[] triangles)
    {
        positions = new Vector3[count * 3];
        triangles = new int[count * 3];
        for (var t = 0; t < count; t++)
        {
            var centre = PoseFixture.RandomVector(random, size);
            // Mostly small triangles, some up to 20 cm, which span many cells.
            var reach = random.NextDouble() < 0.1 ? 0.2f : 0.02f;
            for (var k = 0; k < 3; k++)
            {
                positions[t * 3 + k] = centre + PoseFixture.RandomVector(random, reach);
                triangles[t * 3 + k] = t * 3 + k;
            }
        }
        return Plain(positions, triangles);
    }

    static BodySurface Plain(Vector3[] positions, int[] triangles, float? cell = null) =>
        new(positions, new Vector3[positions.Length], triangles, new int[triangles.Length / 3], new bool[triangles.Length / 3],
            Enumerable.Repeat(-1, positions.Length).ToArray(), [], [0], cell);

    static Vector3 Corner(Vector3[] positions, int[] triangles, int t, int k) => positions[triangles[t * 3 + k]];

    static void ClosestMatchesBruteForce()
    {
        var random = new Random(11);
        foreach (var cell in new float?[] { null, 0.05f })
        {
            var surface = Soup(random, 2000, 0.4f, out var positions, out var triangles);
            int wrong = 0, found = 0;
            for (var q = 0; q < 400; q++)
            {
                var point = PoseFixture.RandomVector(random, 0.6f);
                var max = PoseFixture.Between(random, 0.01f, 0.4f);
                var best = float.MaxValue;
                for (var t = 0; t < triangles.Length / 3; t++)
                    best = MathF.Min(best, Vector3.Distance(point, SkinMath.Closest(point, Corner(positions, triangles, t, 0), Corner(positions, triangles, t, 1),
                        Corner(positions, triangles, t, 2), out _)));
                var hit = surface.Closest(point, max, outerOnly: false);
                if (best > max * 1.001f)
                    wrong += hit == null ? 0 : 1;
                else if (best < max * 0.999f)
                {
                    found++;
                    if (hit is not { } spot || MathF.Abs(spot.Distance - best) > 1e-5f || MathF.Abs(Vector3.Distance(spot.Point, point) - best) > 1e-5f)
                        wrong++;
                }
            }
            Assertions.Check(wrong == 0 && found > 100, $"closest matches brute force on 2000 random triangles (cell {cell?.ToString() ?? "auto"}; {found} found, {wrong} wrong)");
        }
        Assertions.Check(Plain([], []).Closest(Vector3.Zero, 1) == null, "an empty surface has no closest spot");
        var empty = Plain([], []);
        empty.ComputeOuterLayer();
        Assertions.Check(empty.OuterCount() == 0, "an empty surface's outer layer is worked out without a fault, and is empty");
    }

    static void RaycastMatchesBruteForce()
    {
        var random = new Random(12);
        var surface = Soup(random, 2000, 0.4f, out var positions, out var triangles);
        int wrong = 0, hits = 0;
        for (var q = 0; q < 400; q++)
        {
            var origin = Vector3.Normalize(PoseFixture.RandomVector(random, 1)) * PoseFixture.Between(random, 0.1f, 1.5f);
            var direction = Vector3.Normalize(PoseFixture.RandomVector(random, 0.3f) - origin);
            var max = PoseFixture.Between(random, 0.2f, 3f);
            float? best = null;
            for (var t = 0; t < triangles.Length / 3; t++)
                if (SkinMath.Hit(origin, direction, Corner(positions, triangles, t, 0), Corner(positions, triangles, t, 1), Corner(positions, triangles, t, 2),
                        out var distance, out _) && distance <= max && (best == null || distance < best))
                    best = distance;
            var hit = surface.Raycast(origin, direction, max);
            if (best is { } near)
            {
                hits++;
                if (hit is not { } spot || MathF.Abs(spot.Distance - near) > 1e-4f || Vector3.Distance(spot.Point, origin + direction * near) > 1e-4f)
                    wrong++;
            }
            else if (hit != null)
                wrong++;
        }
        Assertions.Check(wrong == 0 && hits > 100, $"the raycast matches brute force on 2000 random triangles ({hits} hits, {wrong} wrong)");
        Assertions.Check(surface.Raycast(new Vector3(5, 5, 5), Vector3.UnitX, 10) == null, "a ray past the bounds misses");
    }

    // ---- Outer layer ----

    /// <summary>A sphere of triangles with outward normals: rings × segments, open at the poles.</summary>
    static (Vector3[] Positions, Vector3[] Normals, int[] Triangles) Sphere(Vector3 centre, float radius, int rings = 24, int segments = 48)
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var triangles = new List<int>();
        for (var r = 0; r < rings; r++)
        {
            var latitude = -MathF.PI / 2 * 0.95f + MathF.PI * 0.95f * r / (rings - 1);
            for (var s = 0; s < segments; s++)
            {
                var longitude = 2 * MathF.PI * s / segments;
                var normal = new Vector3(MathF.Cos(latitude) * MathF.Cos(longitude), MathF.Sin(latitude), MathF.Cos(latitude) * MathF.Sin(longitude));
                positions.Add(centre + normal * radius);
                normals.Add(normal);
            }
        }
        for (var r = 0; r + 1 < rings; r++)
            for (var s = 0; s < segments; s++)
            {
                int a = r * segments + s, b = r * segments + (s + 1) % segments, c = a + segments, d = b + segments;
                triangles.AddRange([a, c, b, b, c, d]);
            }
        return ([.. positions], [.. normals], [.. triangles]);
    }

    /// <summary>Shells joined into one surface, each with its actor index and hair flag.</summary>
    static BodySurface Shells(params (float Radius, int Actor, bool Hair)[] shells)
    {
        var positions = new List<Vector3>();
        var normals = new List<Vector3>();
        var triangles = new List<int>();
        var actor = new List<int>();
        var hair = new List<bool>();
        foreach (var (radius, owner, isHair) in shells)
        {
            var (p, n, t) = Sphere(Vector3.Zero, radius);
            var first = positions.Count;
            positions.AddRange(p);
            normals.AddRange(n);
            triangles.AddRange(t.Select(v => v + first));
            actor.AddRange(Enumerable.Repeat(owner, t.Length / 3));
            hair.AddRange(Enumerable.Repeat(isHair, t.Length / 3));
        }
        return new BodySurface([.. positions], [.. normals], [.. triangles], [.. actor], [.. hair], Enumerable.Repeat(-1, positions.Count).ToArray(), [],
            [.. Enumerable.Range(0, shells.Max(shell => shell.Actor) + 1).Select(i => 200 + i)]);
    }

    static int ShellTriangles => Sphere(Vector3.Zero, 1).Triangles.Length / 3;

    static (int Outer, int Covered) Count(BodySurface surface, int from, int to)
    {
        int outer = 0, covered = 0;
        for (var t = from; t < to; t++)
            if (surface.IsOuter(t)) outer++;
            else covered++;
        return (outer, covered);
    }

    static void OuterLayerOnNestedShells()
    {
        var n = ShellTriangles;
        var surface = Shells((0.10f, 0, false), (0.13f, 0, false));
        var inner = Count(surface, 0, n);
        var outer = Count(surface, n, 2 * n);
        Assertions.Check(inner.Covered == n, $"a shell 3 cm under another of the same actor is covered ({inner.Covered}/{n})");
        Assertions.Check(outer.Outer == n, $"the shell over it is the outer layer ({outer.Outer}/{n})");

        var far = Shells((0.10f, 0, false), (0.20f, 0, false));
        Assertions.Check(Count(far, 0, n).Outer == n, "a shell 10 cm under another, past the cover ray, is outer layer");

        // Closest on the outer layer only skips the covered shell beneath.
        var from = new Vector3(0, 0.002f, 0.105f);
        var any = surface.Closest(from, 0.1f, outerOnly: false);
        var top = surface.Closest(from, 0.1f);
        Assertions.Check(any is { } low && MathF.Abs(low.Distance - 0.005f) < 0.002f, "closest on any layer finds the shell beneath");
        Assertions.Check(top is { } high && MathF.Abs(high.Distance - 0.025f) < 0.002f && high.Triangle >= n, "closest on the outer layer finds the shell over it");
        Assertions.Check(top is { } spot && spot.Actor == 200 && Vector3.Dot(spot.Normal, Vector3.Normalize(spot.Point)) > 0.99f, "the spot's normal points outward and names the actor");

        var eager = Shells((0.10f, 0, false), (0.13f, 0, false));
        eager.ComputeOuterLayer();
        Assertions.Check(eager.OuterCount() == n, "the eager outer layer counts the same");
    }

    /// <summary>
    /// The outer layer's fast cover test (the plane and sphere tests before the ray test, the first hit, no marks) against every triangle tried
    /// by brute force: on random soups, dense and sparse, and on nested shells of two actors with hair, far from the world's origin.
    /// </summary>
    static void OuterLayerMatchesBruteForce()
    {
        static bool Brute(BodySurface surface, int t)
        {
            var face = surface.FaceNormal(t);
            if (face == Vector3.Zero)
                return true;
            var origin = (surface.Corner(t, 0) + surface.Corner(t, 1) + surface.Corner(t, 2)) / 3 + face * 0.0005f;
            for (var u = 0; u < surface.TriangleCount; u++)
                if (u != t && surface.ActorOf(u) == surface.ActorOf(t) && !surface.IsHair(u) && Vector3.Dot(surface.FaceNormal(u), face) > 0 &&
                    SkinMath.Hit(origin, face, surface.Corner(u, 0), surface.Corner(u, 1), surface.Corner(u, 2), out var distance, out _) && distance <= BodySurface.CoverRay)
                    return false;
            return true;
        }
        var random = new Random(31);
        var surfaces = new List<(string Name, BodySurface Surface)>
        {
            ("a dense soup", Soup(random, 3000, 0.15f, out _, out _)),
            ("a sparse soup", Soup(random, 3000, 0.4f, out _, out _)),
            ("nested shells", Shells((0.10f, 0, false), (0.12f, 0, false), (0.14f, 1, false), (0.16f, 0, true), (0.17f, 0, false))),
        };
        var (p, n, tris) = Sphere(new Vector3(800, 20, -650), 0.1f, 40, 80);
        var (q, m, more) = Sphere(new Vector3(800, 20, -650), 0.115f, 40, 80);
        surfaces.Add(("two shells 1 km from the origin", new BodySurface([.. p, .. q], [.. n, .. m], [.. tris, .. more.Select(v => v + p.Length)],
            new int[(tris.Length + more.Length) / 3], new bool[(tris.Length + more.Length) / 3], Enumerable.Repeat(-1, p.Length + q.Length).ToArray(), [], [0])));
        // Two actors 300 m apart in one surface, each two shells: the plane test's numbers mustn't grow with the surface's span.
        var (positions, normals, corners, owners) = (new List<Vector3>(), new List<Vector3>(), new List<int>(), new List<int>());
        foreach (var (centre, radius, owner) in new[] { (new Vector3(0, 1, 0), 0.1f, 0), (new Vector3(0, 1, 0), 0.113f, 0), (new Vector3(300, 1.2f, 40), 0.1f, 1),
                     (new Vector3(300, 1.2f, 40), 0.113f, 1) })
        {
            var (sp, sn, st) = Sphere(centre, radius, 40, 80);
            corners.AddRange(st.Select(v => v + positions.Count));
            positions.AddRange(sp);
            normals.AddRange(sn);
            owners.AddRange(Enumerable.Repeat(owner, st.Length / 3));
        }
        surfaces.Add(("two actors 300 m apart", new BodySurface([.. positions], [.. normals], [.. corners], [.. owners], new bool[owners.Count],
            Enumerable.Repeat(-1, positions.Count).ToArray(), [], [200, 201])));
        foreach (var (name, surface) in surfaces)
        {
            surface.ComputeOuterLayer();
            var wrong = Enumerable.Range(0, surface.TriangleCount).Count(t => surface.IsOuter(t) != Brute(surface, t));
            var covered = surface.TriangleCount - surface.OuterCount();
            Assertions.Check(wrong == 0 && covered > 0, $"the outer layer matches brute force on {name} ({covered} of {surface.TriangleCount} covered, {wrong} wrong)");
        }
    }

    static void HairAndOtherActorsNeverCover()
    {
        var n = ShellTriangles;
        var hair = Shells((0.10f, 0, false), (0.13f, 0, true));
        Assertions.Check(Count(hair, 0, n).Outer == n, "hair over a shell never covers it");
        var other = Shells((0.10f, 0, false), (0.13f, 1, false));
        Assertions.Check(Count(other, 0, n).Outer == n, "another actor's shell never covers it");
        Assertions.Check(other.ActorOf(n) == 201 && other.ActorOf(0) == 200, "each triangle names its actor");
        // A ray still hits hair.
        Assertions.Check(hair.Raycast(new Vector3(0, 0.001f, 1), -Vector3.UnitZ, 2) is { } hit && hair.IsHair(hit.Triangle) && MathF.Abs(hit.Distance - 0.87f) < 0.002f,
            "a raycast hits the hair first");
    }

    /// <summary>A flat square of 1 cm cells at height y, its normals up or down.</summary>
    static (Vector3[] Positions, Vector3[] Normals, int[] Triangles) Sheet(float y, Vector3 normal, int side = 20)
    {
        var positions = new List<Vector3>();
        var triangles = new List<int>();
        for (var x = 0; x <= side; x++)
            for (var z = 0; z <= side; z++)
                positions.Add(new Vector3(x * 0.01f, y, z * 0.01f));
        for (var x = 0; x < side; x++)
            for (var z = 0; z < side; z++)
            {
                int a = x * (side + 1) + z, b = a + 1, c = a + side + 1, d = c + 1;
                triangles.AddRange([a, b, c, b, d, c]);
            }
        return ([.. positions], Enumerable.Repeat(normal, positions.Count).ToArray(), [.. triangles]);
    }

    static void FacingSurfacesBothOuter()
    {
        // An inner arm against the torso: two sheets of one actor 2 cm apart, facing each other.
        var (lowP, lowN, lowT) = Sheet(0, Vector3.UnitY);
        var (highP, highN, highT) = Sheet(0.02f, -Vector3.UnitY);
        var positions = lowP.Concat(highP).ToArray();
        var triangles = lowT.Concat(highT.Select(v => v + lowP.Length)).ToArray();
        var count = triangles.Length / 3;
        var surface = new BodySurface(positions, [.. lowN, .. highN], triangles, new int[count], new bool[count], Enumerable.Repeat(-1, positions.Length).ToArray(), [], [0]);
        Assertions.Check(Count(surface, 0, count).Outer == count, "two surfaces facing each other 2 cm apart are both outer layer");
        // The same sheets one over the other, both facing up: the lower is covered (as the nested shells are, checked above).
        var (stackP, stackN, _) = Sheet(0.02f, Vector3.UnitY);
        var stacked = new BodySurface([.. lowP, .. stackP], [.. lowN, .. stackN], triangles, new int[count], new bool[count],
            Enumerable.Repeat(-1, positions.Length).ToArray(), [], [0]);
        var lower = Count(stacked, 0, count / 2);
        Assertions.Check(lower.Covered > count / 2 * 0.9 && Count(stacked, count / 2, count).Outer == count / 2, "a sheet 2 cm under another facing the same way is covered");
    }

    static void PatchNormalAveragesTheOuterLayer()
    {
        // A flat 20 cm square at y = 0 with tilted vertex normals: the patch normal is the faces', straight up.
        var positions = new List<Vector3>();
        var triangles = new List<int>();
        const int side = 20;
        for (var x = 0; x <= side; x++)
            for (var z = 0; z <= side; z++)
                positions.Add(new Vector3(x * 0.01f, 0, z * 0.01f));
        for (var x = 0; x < side; x++)
            for (var z = 0; z < side; z++)
            {
                int a = x * (side + 1) + z, b = a + 1, c = a + side + 1, d = c + 1;
                triangles.AddRange([a, b, c, b, d, c]);
            }
        var tilted = Enumerable.Repeat(Vector3.Normalize(new Vector3(0.3f, 1, 0)), positions.Count).ToArray();
        var surface = new BodySurface([.. positions], tilted, [.. triangles], new int[triangles.Count / 3], new bool[triangles.Count / 3],
            Enumerable.Repeat(-1, positions.Count).ToArray(), [], [0]);
        var spot = surface.Closest(new Vector3(0.1f, 0.02f, 0.1f), 0.1f);
        Assertions.Check(spot is { } at && Vector3.Dot(at.Normal, tilted[0]) > 0.999f, "the spot's normal is its corners' blend");
        Assertions.Check(spot is { } patch && Vector3.Dot(surface.PatchNormal(patch), Vector3.UnitY) > 0.999f, "the patch normal is the faces' around it");
    }

    // ---- Builder ----

    static MotionTransform At(Vector3 position, Quaternion? rotation = null) => new(position, rotation ?? Quaternion.Identity, Vector3.One);

    /// <summary>A skeleton of root bones (parent -1) at the given places, posed where <paramref name="posed"/> says (the reference otherwise).</summary>
    static SurfaceSkeleton Bones((string Name, Vector3 At)[] bones, Func<int, MotionTransform>? posed = null) =>
        new([.. bones.Select(bone => bone.Name)], [.. bones.Select(_ => (short)-1)], [.. bones.Select(bone => At(bone.At))],
            [.. bones.Select((bone, i) => posed?.Invoke(i) ?? At(bone.At))]);

    /// <summary>A model straight from vertices and triangles, each vertex on its own bone with the weights given (four slots), or rigid.</summary>
    static ContactModel Model(string[] bones, Vector3[] positions, int[] triangles, Func<int, (int[] Bones, float[] Weights)>? skin = null, int influences = 4,
        Vector3[]? normals = null)
    {
        MdlSkin? weights = null;
        if (skin != null)
        {
            var slots = new int[positions.Length * influences];
            var amounts = new float[positions.Length * influences];
            Array.Fill(slots, -1);
            for (var v = 0; v < positions.Length; v++)
            {
                var (b, w) = skin(v);
                for (var i = 0; i < b.Length; i++)
                    (slots[v * influences + i], amounts[v * influences + i]) = (b[i], w[i]);
            }
            weights = new MdlSkin(influences, slots, amounts);
        }
        normals ??= Enumerable.Repeat(Vector3.UnitY, positions.Length).ToArray();
        return ContactModel.From(new MdlModel([new MdlMesh(0, positions, normals, weights, [new MdlSubmesh(0, triangles, 0, 0)])], [], bones, []), 0, 0);
    }

    /// <summary>A strip of 2 cm triangles along x from 0 to 1 m, each vertex on bone a (x up to 0.48) or b (from 0.5).</summary>
    static ContactModel Strip(out Vector3[] positions, out int[] triangles)
    {
        var points = new List<Vector3>();
        var faces = new List<int>();
        for (var i = 0; i <= 50; i++)
        {
            points.Add(new Vector3(i * 0.02f, 0, 0));
            points.Add(new Vector3(i * 0.02f, 0, 0.02f));
        }
        for (var i = 0; i < 50; i++)
            faces.AddRange([2 * i, 2 * i + 1, 2 * i + 2, 2 * i + 1, 2 * i + 3, 2 * i + 2]);
        positions = [.. points];
        triangles = [.. faces];
        var copy = positions;
        return Model(["a", "b"], positions, triangles, v => ([copy[v].X < 0.49f ? 0 : 1], [1f]));
    }

    static readonly (string, Vector3)[] StripBones = [("a", Vector3.Zero), ("b", Vector3.UnitX)];

    static BodySurface Build(ContactModel mesh, SurfaceSkeleton skeleton, Vector3 centre, float radius, out SurfaceBuildStats stats,
        IReadOnlySet<string>? exclude = null, Matrix4x4? world = null, RacialDeformer? deformer = null, bool hair = false) =>
        SurfaceBuilder.Build([Body(world ?? Matrix4x4.Identity, skeleton, [new SurfaceModel(mesh, deformer, hair)], exclude)], centre, radius, outerLayer: false, out stats);

    /// <summary>An actor's models as the plugin's own reader hands them to the library's builder (<see cref="ModelSkin"/>).</summary>
    static ContactBody Body(Matrix4x4 world, SurfaceSkeleton skeleton, SurfaceModel[] models, IReadOnlySet<string>? exclude = null)
    {
        var skin = ModelSkin.Of([skeleton], models);
        return new ContactBody(201, skin, ModelSkin.Pose(skin, [skeleton]), world, exclude ?? new HashSet<string>());
    }

    static void CoarseModelsKept()
    {
        // Two triangles of 30 cm, beside a fine strip: the vanilla top and legs of Roegadyn and Hrothgar men are coarse, and drawn.
        var big = Model([], [Vector3.Zero, new(0.3f, 0, 0), new(0, 0.3f, 0), new(0.3f, 0.3f, 0)], [0, 1, 2, 1, 3, 2]);
        var fine = Strip(out _, out _);
        var surface = SurfaceBuilder.Build([Body(Matrix4x4.Identity, Bones(StripBones), [new SurfaceModel(big, null, false), new SurfaceModel(fine, null, false)])],
            Vector3.Zero, float.PositiveInfinity, false, out var stats);
        Assertions.Check(stats.Bodies[0].Kept == 102 && surface.TriangleCount == 102 && Enumerable.Range(0, 102).Count(t => Vector3.Distance(surface.Corner(t, 0), surface.Corner(t, 1)) > 0.2f) == 2,
            $"a coarse model joins the surface like any other ({stats.Bodies[0]})");
    }

    static void TrimmedByRadius()
    {
        var mesh = Strip(out var positions, out var triangles);
        var all = Build(mesh, Bones(StripBones), Vector3.Zero, float.PositiveInfinity, out var full);
        Assertions.Check(all.TriangleCount == 100 && full.Bodies[0].Skinned == 102, "untrimmed keeps every triangle and vertex");
        var trimmed = Build(mesh, Bones(StripBones), Vector3.Zero, 0.31f, out var stats);
        var expected = Enumerable.Range(0, 100).Count(t => Enumerable.Range(0, 3).Any(k => Corner(positions, triangles, t, k).Length() <= 0.31f));
        Assertions.Check(trimmed.TriangleCount == expected && expected == 32, $"a 31 cm sphere keeps the triangles with a corner inside ({trimmed.TriangleCount} of {expected})");
        // Bone b lies 1 m away, past the radius and margin: its vertices are never skinned, nor the triangles touching them.
        Assertions.Check(stats.Bodies[0].Skinned == 50, $"only bone a's vertices are skinned ({stats.Bodies[0].Skinned})");
        var outside = Enumerable.Range(0, trimmed.TriangleCount).All(t => Enumerable.Range(0, 3).Any(k => trimmed.Corner(t, k).Length() <= 0.31f));
        Assertions.Check(outside, "every kept triangle reaches into the sphere");
    }

    static void TrimmedByExcludedBones()
    {
        var mesh = Strip(out _, out _);
        var surface = Build(mesh, Bones(StripBones), Vector3.Zero, float.PositiveInfinity, out _, exclude: new HashSet<string> { "a" });
        // Bone a holds x up to 0.48: 24 columns of 2 triangles; the column across the boundary has a corner on a and goes too.
        Assertions.Check(surface.TriangleCount == 50, $"excluding bone a drops its triangles and those touching it ({surface.TriangleCount})");
        Assertions.Check(Enumerable.Range(0, surface.TriangleCount).All(t => Enumerable.Range(0, 3).All(k => surface.Corner(t, k).X >= 0.49f)), "what is left is bone b's");
        Assertions.Check(surface.Closest(new Vector3(0.8f, 0.01f, 0.01f), 0.05f) is { Bone: "b", Actor: 201 }, "a spot names its bone and actor");
    }

    static void MissingBonesAndLongEdgesDropped()
    {
        // The skeleton lacks bone b: the triangles with a corner mostly on it go (columns 24 to 49), counted.
        var mesh = Strip(out var positions, out var triangles);
        var surface = Build(mesh, Bones([("a", Vector3.Zero)]), Vector3.Zero, float.PositiveInfinity, out var stats);
        Assertions.Check(surface.TriangleCount == 48 && stats.Bodies[0] is { Kept: 48, MissingBone: 52, LongEdge: 0 },
            $"triangles on a bone the skeleton lacks are dropped and counted ({stats.Bodies[0]})");

        // A 60 cm triangle among the strip's 2 cm ones: dropped and counted, the rest kept.
        Vector3[] big = [new(0, 0.1f, 0), new(0.6f, 0.1f, 0), new(0, 0.7f, 0)];
        var withBig = Model(["a", "b"], [.. positions, .. big], [.. triangles, 102, 103, 104], v => ([v < 102 && positions[v].X >= 0.49f ? 1 : 0], [1f]));
        var kept = Build(withBig, Bones(StripBones), Vector3.Zero, float.PositiveInfinity, out var edges);
        Assertions.Check(kept.TriangleCount == 100 && edges.Bodies[0] is { Kept: 100, LongEdge: 1, MissingBone: 0 },
            $"a triangle with an edge over {SurfaceBuilder.MaxEdge} m is dropped and counted ({edges.Bodies[0]})");
    }

    static void SkinningBindPoseWorld()
    {
        // A chain: root at 1 m, child 0.5 m above it; a vertex 0.2 m above the child, fully on the child.
        var skeleton = new SurfaceSkeleton(["root", "child"], [-1, 0], [At(new(0, 1, 0)), At(new(0, 0.5f, 0))], [At(new(0, 1, 0)), At(new(0, 1.5f, 0))]);
        var vertex = new Vector3(0, 1.7f, 0);
        var mesh = Model(["child"], [vertex, vertex + new Vector3(0.01f, 0, 0), vertex + new Vector3(0, 0, 0.01f)], [0, 1, 2], _ => ([0], [1f]));
        var bind = Build(mesh, skeleton, Vector3.Zero, float.PositiveInfinity, out _);
        Assertions.Check(PoseFixture.Near(bind.Corner(0, 0), vertex, 1e-5f), "at the bind pose a vertex stays where the model has it");

        // The child turned 90 degrees about z at its place and the actor moved and turned in the world.
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var posed = skeleton with { Pose = [At(new(0, 1, 0)), At(new(0, 1.5f, 0), turn)] };
        var world = Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(10, 0, -5);
        var surface = Build(mesh, posed, Vector3.Zero, float.PositiveInfinity, out _, world: world);
        var expected = Vector3.Transform(new Vector3(0, 1.5f, 0) + Vector3.Transform(new Vector3(0, 0.2f, 0), turn), world);
        Assertions.Check(PoseFixture.Near(surface.Corner(0, 0), expected, 1e-4f), "the pose then the world move the vertex");

        var rigid = Model([], [vertex, vertex + Vector3.UnitX * 0.01f, vertex + Vector3.UnitZ * 0.01f], [0, 1, 2]);
        var moved = Build(rigid, posed, Vector3.Zero, float.PositiveInfinity, out _, world: world);
        Assertions.Check(PoseFixture.Near(moved.Corner(0, 0), Vector3.Transform(vertex, world), 1e-4f), "a mesh without skin moves with the world only");

        // A vertex with skin but no weight is never placed.
        var unweighted = Model(["child"], [vertex, vertex + Vector3.UnitX * 0.01f, vertex + Vector3.UnitZ * 0.01f], [0, 1, 2], v => v == 0 ? (Array.Empty<int>(), Array.Empty<float>()) : (new[] { 0 }, new[] { 1f }));
        Assertions.Check(Build(unweighted, skeleton, Vector3.Zero, float.PositiveInfinity, out _).TriangleCount == 0, "a triangle with an unweighted corner stays out");
    }

    /// <summary>A pbd with race 201 at the root and 801 under it, whose one bone, j_a, is scaled twice along x and moved 0.1 m.</summary>
    static byte[] Pbd()
    {
        var bytes = new byte[104];
        var span = bytes.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(span, 2);
        // Entries: race, tree node, offset (12 bytes each).
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..], 201);
        BinaryPrimitives.WriteInt16LittleEndian(span[6..], 0);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], 0);
        BinaryPrimitives.WriteUInt16LittleEndian(span[16..], 801);
        BinaryPrimitives.WriteInt16LittleEndian(span[18..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[20..], 44);
        // Tree: parent, then the entry at +6 (8 bytes each).
        BinaryPrimitives.WriteInt16LittleEndian(span[28..], -1);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 0);
        BinaryPrimitives.WriteInt16LittleEndian(span[36..], 0);
        BinaryPrimitives.WriteInt16LittleEndian(span[42..], 1);
        // Entry 801 at 44: one bone, its name at +56, a pad, the 3×4 matrix at 52.
        BinaryPrimitives.WriteInt32LittleEndian(span[44..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[48..], 56);
        float[] rows = [2, 0, 0, 0.1f, 0, 1, 0, 0, 0, 0, 1, 0];
        for (var i = 0; i < rows.Length; i++)
            BinaryPrimitives.WriteSingleLittleEndian(span[(52 + i * 4)..], rows[i]);
        Encoding.ASCII.GetBytes("j_a\0").CopyTo(bytes, 100);
        return bytes;
    }

    static void SkinningRacialDeformer()
    {
        var deformer = RacialDeformer.Create(Pbd(), 801, 201);
        Assertions.Check(deformer.BoneCount == 1 && PoseFixture.Near(deformer.For("j_a").Point(new Vector3(1, 2, 3)), new Vector3(2.1f, 2, 3)),
            "the deformer reads the bone's matrix");
        var p = new Vector3(0.3f, 1, 0.2f);
        Assertions.Check(PoseFixture.Near(Vector3.Transform(p, ModelMath.Matrix(deformer.For("j_a"))), deformer.For("j_a").Point(p)), "its row-vector matrix moves a point alike");
        Assertions.Check(RacialDeformer.Create(Pbd(), 801, 801).BoneCount == 0, "the same race needs no deformer");
        Assertions.Reject(() => RacialDeformer.Create(Pbd(), 201, 801), "a race that isn't an ancestor is refused");

        var skeleton = Bones([("j_a", new Vector3(0, 1, 0))]);
        var mesh = Model(["j_a"], [p, p + Vector3.UnitX * 0.01f, p + Vector3.UnitZ * 0.01f], [0, 1, 2], _ => ([0], [1f]));
        var world = Matrix4x4.CreateTranslation(0, 0, 5);
        var surface = Build(mesh, skeleton, Vector3.Zero, float.PositiveInfinity, out _, world: world, deformer: deformer);
        Assertions.Check(PoseFixture.Near(surface.Corner(0, 0), deformer.For("j_a").Point(p) + new Vector3(0, 0, 5), 1e-5f), "the deformer reshapes before the pose and world");
    }

    static void SkinningThroughATurnedParent()
    {
        // The parent turned 90 degrees about y in its reference, the child 0.5 m along the parent's x: the child's bind place is the local
        // transform then the parent's (local * bind[parent] for row vectors), at (0, 1, -0.5) turned like the parent.
        var parentTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var childAt = new Vector3(0, 1, 0) + Vector3.Transform(new Vector3(0.5f, 0, 0), parentTurn);
        var bind = ModelMath.Bind([At(new(0, 1, 0), parentTurn), At(new(0.5f, 0, 0))], [-1, 0]);
        Assertions.Check(PoseFixture.Near(bind[1].Translation, childAt, 1e-5f) && PoseFixture.Near(bind[1].Translation, new Vector3(0, 1, -0.5f), 1e-5f),
            "a child's bind place goes through its parent's turned reference");

        // The child posed elsewhere and turned 30 degrees about z; a vertex 10 cm along x from its bind place, fully on it, with the deformer on
        // the child (twice along x, 0.1 m): the deformer comes first, in the model's bind space, then back from the bind place, then the pose.
        var poseTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6);
        var posedAt = new Vector3(0.3f, 1.2f, 0.1f);
        var skeleton = new SurfaceSkeleton(["j_root", "j_a"], [-1, 0], [At(new(0, 1, 0), parentTurn), At(new(0.5f, 0, 0))],
            [At(new(0, 1, 0), parentTurn), At(posedAt, poseTurn)]);
        var vertex = childAt + new Vector3(0.1f, 0, 0);
        var mesh = Model(["j_a"], [vertex, vertex + Vector3.UnitY * 0.01f, vertex + Vector3.UnitZ * 0.01f], [0, 1, 2], _ => ([0], [1f]));
        Vector3 Expected(Vector3 at) => posedAt + Vector3.Transform(Vector3.Transform(at - childAt, Quaternion.Conjugate(parentTurn)), poseTurn);
        var plain = Build(mesh, skeleton, Vector3.Zero, float.PositiveInfinity, out _);
        Assertions.Check(PoseFixture.Near(plain.Corner(0, 0), Expected(vertex), 1e-5f), "a vertex follows its bone from a turned bind place to a different pose");
        var deformer = RacialDeformer.Create(Pbd(), 801, 201);
        var deformed = Build(mesh, skeleton, Vector3.Zero, float.PositiveInfinity, out _, deformer: deformer);
        Assertions.Check(PoseFixture.Near(deformed.Corner(0, 0), Expected(deformer.For("j_a").Point(vertex)), 1e-5f), "the deformer reshapes in bind space before the bone moves it");
        Assertions.Check(!PoseFixture.Near(deformed.Corner(0, 0), deformer.For("j_a").Point(Expected(vertex)), 1e-3f), "not after it");
    }

    static void SkinningEightWeights()
    {
        var names = Enumerable.Range(0, 8).Select(i => $"j_{i}").ToArray();
        var offsets = Enumerable.Range(0, 8).Select(i => new Vector3(i * 0.01f, -i * 0.02f, i * 0.005f)).ToArray();
        var skeleton = Bones([.. names.Select(name => (name, Vector3.Zero))], i => At(offsets[i]));
        var p = new Vector3(0.1f, 0.2f, 0.3f);
        var mesh = Model(names, [p, p + Vector3.UnitX * 0.01f, p + Vector3.UnitZ * 0.01f], [0, 1, 2],
            _ => ([0, 1, 2, 3, 4, 5, 6, 7], [.. Enumerable.Repeat(0.25f, 8)]), influences: 8);
        Assertions.Check(mesh.Stride == 8 && mesh.Counts[0] == 8 && MathF.Abs(mesh.SkinWeights.Take(8).Sum() - 1) < 1e-6f, "eight influences are kept and their weights normalised");
        var surface = Build(mesh, skeleton, Vector3.Zero, float.PositiveInfinity, out _);
        var mean = offsets.Aggregate(Vector3.Zero, (sum, offset) => sum + offset) / 8;
        // The skin keeps a weight as a share of 255, as the game's models do.
        Assertions.Check(PoseFixture.Near(surface.Corner(0, 0), p + mean, 3e-4f), "a vertex on eight bones moves by their weighted blend");
    }

    static void ModelsMakeOneSkin()
    {
        // A race's top, drawn through a deformer, over legs of the actor's own race: each on its own copy of j_a, a corner's weights sum to 255.
        var deformer = RacialDeformer.Create(Pbd(), 801, 201);
        var skeleton = Bones([("j_a", new Vector3(0, 1, 0)), ("j_b", new Vector3(0, 2, 0))]);
        var p = new Vector3(0.3f, 1, 0.2f);
        Vector3[] corners = [p, p + Vector3.UnitX * 0.01f, p + Vector3.UnitZ * 0.01f];
        var top = Model(["j_b", "j_a"], corners, [0, 1, 2], _ => ([1, 0], [1f / 3, 2f / 3]));
        var legs = Model(["j_a"], corners, [0, 1, 2], _ => ([0], [1f]));
        var skin = ModelSkin.Of([skeleton], [new SurfaceModel(top, deformer, false), new SurfaceModel(legs, null, true)]);
        Assertions.Check(skin.Bones.SequenceEqual(["j_b", "j_a", "j_a"]) && skin.Positions.Length == 6 && skin.Triangles.SequenceEqual([0, 1, 2, 3, 4, 5]) &&
                         skin.Hair.SequenceEqual([false, true]), "an actor's models make one skin, each with its own bones");
        Assertions.Check(skin.SkinWeights.Chunk(skin.Slots).All(weights => weights.Sum(weight => weight) == 255), "a vertex's weights sum to 255");
        var surface = SurfaceBuilder.Build([new ContactBody(201, skin, ModelSkin.Pose(skin, [skeleton]), Matrix4x4.Identity, new HashSet<string>())],
            Vector3.Zero, float.PositiveInfinity, false, out _);
        Assertions.Check(PoseFixture.Near(surface.Corner(0, 0), Vector3.Lerp(p, deformer.For("j_a").Point(p), 1f / 3), 1e-3f) && PoseFixture.Near(surface.Corner(1, 0), p, 1e-5f),
            "the deformer reshapes only its own model");
    }

    static void PersonReadByTheLibrary()
    {
        // The V6 model through LinkIk's reader, then posed by names as the plugin copies them: a bone moved takes its vertices along.
        const string path = "chara/equipment/e6001/model/c0801e6001_top.mdl";
        LinkIk.BoneTransform rest = new(Vector3.Zero, Quaternion.Identity, Vector3.One);
        var input = new LinkIk.CharacterInput(801, [new LinkIk.SkeletonInput(["j_x", "j_y", "j_z"], [-1, 0, 1], [rest, rest, rest])], [new LinkIk.ModelInput(path, path, 1)]);
        var body = new LinkIk.BodyReader(file => file == path ? Mdl() : null).Read(input);
        Assertions.Require(body.Meshes.Length == 1 && body.Corners.Length == 6, $"the library reads the model's two triangles ({string.Join(" ", body.Problems)})");
        var skin = ContactSkin.From(body);
        var moved = new Vector3(0.1f, 0.2f, 0.3f);
        var skeletons = new[]
        {
            new SurfaceSkeleton(["j_x", "j_y", "j_z"], [-1, 0, 1], [At(default), At(default), At(default)], [At(moved), At(default), At(default)]),
            // Another partial's bone of the same name: the first, the body's, gives it.
            new SurfaceSkeleton(["j_x"], [-1], [At(default)], [At(Vector3.One)]),
        };
        var world = Matrix4x4.CreateTranslation(0, 0, 5);
        var surface = SurfaceBuilder.Build([new ContactBody(200, skin, ModelSkin.Pose(skin, skeletons), Matrix4x4.Identity, new HashSet<string>()),
            new ContactBody(201, skin, ModelSkin.Pose(skin, skeletons), world, new HashSet<string>())], Vector3.Zero, float.PositiveInfinity, false, out var stats);
        Assertions.Check(surface.TriangleCount == 4 && stats.Bodies.Count == 2 && surface.Actors.SequenceEqual([200, 201]), "two people make one surface, each told apart");
        // Corner 1 of the first triangle is wholly on j_x.
        var corners = Enumerable.Range(0, 4).SelectMany(t => Enumerable.Range(0, 3).Select(k => surface.Corner(t, k))).ToList();
        var expected = new Vector3(0.02f, 0, 0) + moved;
        Assertions.Check(corners.Any(at => PoseFixture.Near(at, expected, 1e-4f)) && corners.Any(at => PoseFixture.Near(at, expected + new Vector3(0, 0, 5), 1e-4f)),
            "the pose moves the skin, then each actor's place");
    }

    // ---- Model reader ----

    /// <summary>
    /// A V6 model written here: one mesh of five vertices (positions and normals in stream 0, eight weights and indices in UShort4 elements in
    /// stream 1), two submeshes (the second shown by attribute atr_a), bones j_x, j_y, j_z with the mesh's bone table [2, 0], and shape shp_a
    /// that draws vertex 4 at the sixth index.
    /// </summary>
    static byte[] Mdl(uint version = MdlReader.V6)
    {
        var strings = Encoding.ASCII.GetBytes("atr_a\0j_x\0j_y\0j_z\0shp_a\0\0");
        var body = new List<byte>();
        void U8(int value) => body.Add((byte)value);
        void U16(int value) { U8(value & 0xFF); U8(value >> 8 & 0xFF); }
        void U32(uint value) { U16((int)(value & 0xFFFF)); U16((int)(value >> 16)); }
        void Zero(int count) { for (var i = 0; i < count; i++) U8(0); }

        // The file header, its offsets patched below.
        Zero(68);
        // One vertex declaration: position and normal in stream 0, weights and indices in stream 1.
        void ElementOf(int stream, int offset, int type, int usage) { U8(stream); U8(offset); U8(type); U8(usage); Zero(4); }
        ElementOf(0, 0, 2, 0);
        ElementOf(0, 12, 2, 3);
        ElementOf(1, 0, 17, 1);
        ElementOf(1, 8, 17, 2);
        U8(0xFF);
        Zero(17 * 8 - 4 * 8 - 1);
        // Strings.
        U16(5);
        U16(0);
        U32((uint)strings.Length);
        body.AddRange(strings);
        // The mesh header: 1 mesh, 1 attribute, 2 submeshes, 0 materials, 3 bones, 1 bone table, 1 shape, 1 shape mesh, 1 shape value.
        var meshHeader = body.Count;
        Zero(56);
        void Patch16(int at, int value) { body[at] = (byte)value; body[at + 1] = (byte)(value >> 8); }
        void Patch32(int at, uint value) { Patch16(at, (int)(value & 0xFFFF)); Patch16(at + 2, (int)(value >> 16)); }
        Patch16(meshHeader + 4, 1);
        Patch16(meshHeader + 6, 1);
        Patch16(meshHeader + 8, 2);
        Patch16(meshHeader + 12, 3);
        Patch16(meshHeader + 14, 1);
        Patch16(meshHeader + 16, 1);
        Patch16(meshHeader + 18, 1);
        Patch16(meshHeader + 20, 1);
        Patch16(meshHeader + 44, 2);
        // LODs: LOD 0 has mesh 0.
        U16(0);
        U16(1);
        Zero(3 * 60 - 4);
        // The mesh: 5 vertices, 6 indices, submeshes 0-1, bone table 0, index 0, streams at 0 and 120, strides 24 and 16.
        U16(5); U16(0); U32(6); U16(0); U16(0); U16(2); U16(0); U32(0);
        U32(0); U32(120); U32(0);
        U8(24); U8(16); U8(0); U8(2);
        // The attribute name.
        U32(0);
        // Submeshes: indices 0-2 always, 3-5 with atr_a.
        U32(0); U32(3); U32(0); U16(0); U16(0);
        U32(3); U32(3); U32(1); U16(0); U16(0);
        // Bone names, the bone table header (its entries one 4-byte step on) and entries [2, 0].
        U32(6); U32(10); U32(14);
        U16(1); U16(2);
        U16(2); U16(0);
        // The shape: name, LOD 0's first shape mesh 0 and count 1.
        U32(18); U16(0); U16(0); U16(0); U16(1); U16(0); U16(0);
        // The shape mesh: the mesh's first index 0, one value from 0; the value: index 5 draws vertex 4.
        U32(0); U32(1); U32(0);
        U16(5); U16(4);

        // Vertex data: stream 0 (position, normal), then stream 1 (eight weights, eight indices).
        var vertexOffset = body.Count;
        Vector3[] positions = [new(0, 0, 0), new(0.02f, 0, 0), new(0.02f, 0.02f, 0), new(0, 0.02f, 0), new(0, 0.03f, 0)];
        foreach (var position in positions)
        {
            foreach (var value in new[] { position.X, position.Y, position.Z, 0f, 0f, 1f })
                body.AddRange(BitConverter.GetBytes(value));
        }
        for (var v = 0; v < positions.Length; v++)
        {
            byte[] weights = v == 0 ? [128, 127, 0, 0, 0, 0, 0, 0] : [255, 0, 0, 0, 0, 0, 0, 0];
            byte[] indices = v == 0 ? [0, 1, 0, 0, 0, 0, 0, 0] : [1, 0, 0, 0, 0, 0, 0, 0];
            body.AddRange(weights);
            body.AddRange(indices);
        }
        var vertexSize = body.Count - vertexOffset;
        var indexOffset = body.Count;
        foreach (var index in new[] { 0, 1, 2, 0, 2, 3 })
            U16(index);
        Zero(4);
        var indexSize = body.Count - indexOffset;

        Patch32(0, version);
        Patch16(12, 1);
        Patch32(16, (uint)vertexOffset);
        Patch32(28, (uint)indexOffset);
        Patch32(40, (uint)vertexSize);
        Patch32(52, (uint)indexSize);
        body[64] = 1;
        return [.. body];
    }

    static void ReaderReadsV6()
    {
        var model = MdlReader.Read(Mdl());
        Assertions.Check(model.Meshes.Count == 1 && model.Meshes[0].Positions.Length == 5 && PoseFixture.Near(model.Meshes[0].Positions[2], new Vector3(0.02f, 0.02f, 0)),
            "the reader reads the mesh's positions");
        Assertions.Check(model.Meshes[0].Normals is { } normals && PoseFixture.Near(normals[3], Vector3.UnitZ), "and its normals");
        Assertions.Check(model.Bones.SequenceEqual(["j_x", "j_y", "j_z"]) && model.Attributes.SequenceEqual(["atr_a"]), "and the bone and attribute names");
        var skin = model.Meshes[0].Skin;
        Assertions.Check(skin is { Influences: 8 } && skin.Bones[0] == 2 && skin.Bones[1] == 0 && skin.Bones[8] == 0 && skin.Bones[2] == -1,
            "eight influences in UShort4 elements, through the mesh's bone table");
        Assertions.Check(skin is { } weights && MathF.Abs(weights.Weights[0] - 128 / 255f) < 1e-6f && MathF.Abs(weights.Weights[8] - 1) < 1e-6f, "with their weights");
        var submeshes = model.Meshes[0].Submeshes;
        Assertions.Check(submeshes.Count == 2 && submeshes[0].AttributeMask == 0 && submeshes[1].AttributeMask == 1 && submeshes[1].MeshIndexStart == 3 &&
                         submeshes[1].Indices.SequenceEqual([0, 2, 3]), "the submeshes, their attribute masks and index starts");
        Assertions.Check(model.Shapes is [{ Name: "shp_a" } shape] && shape.Meshes is [{ MeshIndex: 0 } part] && part.Indices.SequenceEqual([5]) && part.Vertices.SequenceEqual([4]),
            "the shape and the index it replaces");
    }

    static void ReaderAttributesAndShapes()
    {
        var model = MdlReader.Read(Mdl());
        var plain = ContactModel.From(model, 0, 0);
        var shown = ContactModel.From(model, 1, 0);
        var shaped = ContactModel.From(model, 1, 1);
        Assertions.Check(plain.TriangleCount == 1 && shown.TriangleCount == 2, "a submesh shows only when its attributes are enabled");
        Assertions.Check(plain.VisibleVertices == 3 && shown.VisibleVertices == 4, "drawn vertices count what the triangles use");
        Assertions.Check(shaped.Triangles.Skip(3).SequenceEqual([0, 2, 4]) && shown.Triangles.Skip(3).SequenceEqual([0, 2, 3]), "an enabled shape draws its vertex instead");
        Assertions.Check(shown.Stride == 8 && shown.Counts[0] == 2 && shown.Dominant[0] == 2 && shown.Dominant[1] == 0 && shown.Bones[shown.Dominant[0]] == "j_z",
            "the bone with the most weight per vertex");
        Assertions.Check(MathF.Abs(ContactModel.MedianEdgeOf(shown.Positions, shown.Triangles) - 0.02f) < 1e-5f, "the median edge of the drawn triangles");
    }

    static void ReaderRefusesBadFiles()
    {
        var v5 = false;
        try { MdlReader.Read(Mdl(MdlReader.V5)); }
        catch (NotSupportedException) { v5 = true; }
        Assertions.Check(v5, "a V5 model is refused");
        var bytes = Mdl();
        Assertions.Reject(() => MdlReader.Read(bytes[..(bytes.Length - 20)]), "a truncated model is refused");
        Assertions.Reject(() => MdlReader.Read(new byte[40]), "a file shorter than the header is refused");
    }

    // ---- Cache and paths ----

    static void CacheKeyedByAttributes()
    {
        var reads = 0;
        var bytes = Mdl();
        var cache = new ModelCache(file =>
        {
            Interlocked.Increment(ref reads);
            return Task.FromResult(file == "missing.mdl" ? null : bytes);
        });
        var first = cache.Get(new ModelKey("a.mdl", 0, 0), out var kept1).GetAwaiter().GetResult();
        var again = cache.Get(new ModelKey("a.mdl", 0, 0), out var kept2).GetAwaiter().GetResult();
        Assertions.Check(!kept1 && kept2 && ReferenceEquals(first, again) && cache.Decodes == 1, "the same file and attributes decode once");
        var shown = cache.Get(new ModelKey("a.mdl", 1, 0), out var kept3).GetAwaiter().GetResult();
        Assertions.Check(!kept3 && cache.Decodes == 2 && first.Model!.TriangleCount == 1 && shown.Model!.TriangleCount == 2, "other attributes decode their own model");
        cache.Get(new ModelKey("a.mdl", 1, 1), out var kept4).GetAwaiter().GetResult();
        cache.Get(new ModelKey("a.mdl", 1, 1, 100, 5), out var kept5).GetAwaiter().GetResult();
        Assertions.Check(!kept4 && !kept5 && cache.Decodes == 4 && cache.Count == 4, "other shapes and a changed file decode again");
        var missing = cache.Get(new ModelKey("missing.mdl", 0, 0), out _).GetAwaiter().GetResult();
        Assertions.Check(missing.Model == null && missing.Problem != null, "a file that isn't there is kept as a problem");
        var bad = new ModelCache(_ => Task.FromResult<byte[]?>(new byte[100])).Get(new ModelKey("bad.mdl", 0, 0), out _).GetAwaiter().GetResult();
        Assertions.Check(bad.Model == null && bad.Problem != null, "a file that can't be read is kept as a problem");
        cache.Clear();
        cache.Get(new ModelKey("a.mdl", 0, 0), out var kept6).GetAwaiter().GetResult();
        Assertions.Check(!kept6 && reads == 6, "after Clear it reads again");
    }

    static void CacheDropsTheOldestAndNeverFaults()
    {
        var bytes = Mdl();
        var cache = new ModelCache(_ => Task.FromResult<byte[]?>(bytes), capacity: 2);
        bool Kept(string file)
        {
            cache.Get(new ModelKey(file, 0, 0), out var kept).GetAwaiter().GetResult();
            return kept;
        }
        Kept("a.mdl");
        Kept("b.mdl");
        Kept("a.mdl");
        Kept("c.mdl");
        Assertions.Check(cache.Count == 2 && Kept("a.mdl") && !Kept("b.mdl"), "past its capacity the cache drops the entry used longest ago");
        var throwing = new ModelCache(_ => throw new InvalidOperationException("boom"));
        var task = throwing.Get(new ModelKey("x.mdl", 0, 0), out _);
        var result = task.GetAwaiter().GetResult();
        Assertions.Check(!task.IsFaulted && result.Model == null && result.Problem == "boom", "a read that throws is kept as a problem, not a faulted task");
    }

    static void ModelPathsRead()
    {
        Assertions.Check(ModelPaths.Clean("|1_2_3|chara/human/c0801/obj/body/b0001/model/c0801b0001_top.mdl") == "chara/human/c0801/obj/body/b0001/model/c0801b0001_top.mdl",
            "the collection prefix is stripped");
        Assertions.Check(ModelPaths.Race("chara/equipment/e6001/model/c0201e6001_top.mdl") == 201 && ModelPaths.Race("chara/weapon/w0101/obj/body/b0001/model/w0101b0001.mdl") == null,
            "a human model names its race; a weapon none");
        Assertions.Check(ModelPaths.IsHair("chara/human/c0801/obj/hair/h0101/model/c0801h0101_hir.mdl") &&
                         !ModelPaths.IsHair("chara/human/c0801/obj/body/b0001/model/c0801b0001_top.mdl"), "hair is told from its file name");
        Assertions.Check(ModelPaths.IsPlaceholder("chara/human/c0901/obj/body/b0003/model/c0901b0003_top.mdl") &&
                         !ModelPaths.IsPlaceholder("chara/human/c0901/obj/body/b0002/model/c0901b0002_top.mdl") &&
                         !ModelPaths.IsPlaceholder("chara/equipment/e0003/model/c0901e0003_top.mdl") &&
                         !ModelPaths.IsPlaceholder("chara/equipment/e0000/model/c0901e0000_top.mdl") && !ModelPaths.IsPlaceholder(null),
            "only the b0003 body is a placeholder, not a coarse top");
        Assertions.Check(ModelPaths.IsDisk(@"G:\Mods\x\top.mdl") && !ModelPaths.IsDisk("chara/x.mdl"), "a disk file is told from a game path");
        var resources = new Dictionary<string, HashSet<string>>
        {
            [@"G:\Mods\X\Top.mdl"] = ["chara/equipment/e6001/model/c0201e6001_top.mdl", "chara/equipment/e6001/model/c0801e6001_top.mdl"],
            [@"G:\Mods\X\other.mtrl"] = ["chara/x.mtrl"],
        };
        Assertions.Check(ModelPaths.GamePathOf(@"g:/mods/x/top.mdl", resources, 801) == "chara/equipment/e6001/model/c0801e6001_top.mdl", "a mod file's game path prefers the actor's race");
        Assertions.Check(ModelPaths.GamePathOf(@"g:/mods/x/top.mdl", resources, 1401) == "chara/equipment/e6001/model/c0201e6001_top.mdl", "else the first human race");
        Assertions.Check(ModelPaths.GamePathOf(@"g:/mods/x/none.mdl", resources, 801) == null, "an unlisted file has none");
    }

    // ---- Benchmark ----

    // A body's parts: bone, parent, centre (model space) and radii, about 1.6 m tall.
    static readonly (string Bone, int Parent, Vector3 Centre, Vector3 Radii)[] BodyParts =
    [
        ("j_kosi", -1, new(0, 0.95f, 0), new(0.17f, 0.12f, 0.12f)),
        ("j_sebo_a", 0, new(0, 1.10f, 0), new(0.15f, 0.12f, 0.10f)),
        ("j_sebo_b", 1, new(0, 1.25f, 0), new(0.17f, 0.12f, 0.11f)),
        ("j_sebo_c", 2, new(0, 1.38f, 0), new(0.19f, 0.10f, 0.11f)),
        ("j_kubi", 3, new(0, 1.50f, 0), new(0.05f, 0.06f, 0.05f)),
        ("j_kao", 4, new(0, 1.62f, 0), new(0.09f, 0.12f, 0.10f)),
        ("j_ude_a_l", 3, new(0.30f, 1.30f, 0), new(0.14f, 0.045f, 0.045f)),
        ("j_ude_b_l", 6, new(0.55f, 1.30f, 0), new(0.13f, 0.04f, 0.04f)),
        ("j_te_l", 7, new(0.73f, 1.30f, 0), new(0.06f, 0.02f, 0.04f)),
        ("j_ude_a_r", 3, new(-0.30f, 1.30f, 0), new(0.14f, 0.045f, 0.045f)),
        ("j_ude_b_r", 9, new(-0.55f, 1.30f, 0), new(0.13f, 0.04f, 0.04f)),
        ("j_te_r", 10, new(-0.73f, 1.30f, 0), new(0.06f, 0.02f, 0.04f)),
        ("j_asi_a_l", 0, new(0.09f, 0.70f, 0), new(0.07f, 0.22f, 0.07f)),
        ("j_asi_c_l", 12, new(0.09f, 0.30f, 0), new(0.05f, 0.20f, 0.05f)),
        ("j_asi_d_l", 13, new(0.09f, 0.04f, 0.05f), new(0.045f, 0.04f, 0.11f)),
        ("j_asi_a_r", 0, new(-0.09f, 0.70f, 0), new(0.07f, 0.22f, 0.07f)),
        ("j_asi_c_r", 15, new(-0.09f, 0.30f, 0), new(0.05f, 0.20f, 0.05f)),
        ("j_asi_d_r", 16, new(-0.09f, 0.04f, 0.05f), new(0.045f, 0.04f, 0.11f)),
    ];

    static float Area(Vector3 r)
    {
        const float p = 1.6075f;
        return 4 * MathF.PI * MathF.Pow((MathF.Pow(r.X * r.Y, p) + MathF.Pow(r.X * r.Z, p) + MathF.Pow(r.Y * r.Z, p)) / 3, 1 / p);
    }

    /// <summary>
    /// A dense body: the parts as ellipsoids skinned to their bone and its parent, and a top 1.5 cm over the torso, about 117k shared
    /// vertices and 233k triangles; corners of a share of the triangles are split off as seams are in game models, to 180k vertices.
    /// </summary>
    static List<ContactModel> DenseBody()
    {
        var shells = BodyParts.Select((part, i) => (Bone: i, part.Centre, part.Radii)).ToList();
        shells.AddRange(new[] { 1, 2, 3 }.Select(i => (Bone: i, BodyParts[i].Centre, BodyParts[i].Radii + new Vector3(0.015f))));
        var areas = shells.Select(shell => Area(shell.Radii)).ToArray();
        var total = areas.Sum();
        var models = new List<ContactModel>();
        var random = new Random(3);
        foreach (var group in new[] { Enumerable.Range(0, BodyParts.Length), Enumerable.Range(BodyParts.Length, 3) })
        {
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            var triangles = new List<int>();
            var bones = new List<int>();
            foreach (var s in group)
            {
                var (bone, centre, radii) = shells[s];
                // Vertices in proportion to the area, about 117k in all; segments twice the rings.
                var count = 116_500 * areas[s] / total;
                var rings = Math.Max(4, (int)MathF.Sqrt(count / 2));
                var segments = Math.Max(8, (int)(count / rings));
                var (p, n, t) = Sphere(Vector3.Zero, 1, rings, segments);
                var first = positions.Count;
                positions.AddRange(p.Select(v => centre + v * radii));
                normals.AddRange(n.Select(v => Vector3.Normalize(v / radii)));
                triangles.AddRange(t.Select(v => v + first));
                bones.AddRange(Enumerable.Repeat(bone, p.Length));
            }
            // Seams: about 9% of triangles get corners of their own, so vertices reach 180k with the triangles unchanged.
            for (var t = 0; t < triangles.Count / 3; t++)
                if (random.NextDouble() < 0.092)
                    for (var k = 0; k < 3; k++)
                    {
                        var v = triangles[t * 3 + k];
                        positions.Add(positions[v]);
                        normals.Add(normals[v]);
                        bones.Add(bones[v]);
                        triangles[t * 3 + k] = positions.Count - 1;
                    }
            var names = BodyParts.Select(part => part.Bone).ToArray();
            var copy = bones;
            models.Add(Model(names, [.. positions], [.. triangles], v =>
            {
                var bone = copy[v];
                var parent = BodyParts[bone].Parent;
                return parent < 0 ? (new[] { bone }, new[] { 1f }) : (new[] { bone, parent }, new[] { 0.7f, 0.3f });
            }, normals: [.. normals]));
        }
        return models;
    }

    /// <summary>The body's skeleton with the left arm raised 40 degrees at the shoulder.</summary>
    static SurfaceSkeleton BodySkeleton()
    {
        var names = BodyParts.Select(part => part.Bone).ToArray();
        var parents = BodyParts.Select(part => (short)part.Parent).ToArray();
        var reference = BodyParts.Select(part => At(part.Parent < 0 ? part.Centre : part.Centre - BodyParts[part.Parent].Centre)).ToArray();
        var shoulder = new Vector3(0.18f, 1.32f, 0);
        var raise = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 40 * MathF.PI / 180);
        var pose = BodyParts.Select((part, i) => i is 6 or 7 or 8
            ? At(shoulder + Vector3.Transform(part.Centre - shoulder, raise), raise)
            : At(part.Centre)).ToArray();
        return new SurfaceSkeleton(names, parents, reference, pose);
    }

    static double Median(List<double> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }

    static void Benchmark()
    {
        var models = DenseBody();
        var vertices = models.Sum(model => model.VisibleVertices);
        var triangles = models.Sum(model => model.TriangleCount);
        Assertions.Check(vertices is > 170_000 and < 190_000 && triangles is > 220_000 and < 245_000,
            $"the benchmark body is the budget's size ({vertices} drawn vertices, {triangles} triangles)");
        var skeleton = BodySkeleton();
        var world = Matrix4x4.CreateRotationY(0.6f) * Matrix4x4.CreateTranslation(12, 0, -4);
        var chest = Vector3.Transform(BodyParts[3].Centre, world);
        var exclude = new HashSet<string> { "j_ude_a_r", "j_ude_b_r", "j_te_r" };
        var actor = Body(world, skeleton, [.. models.Select(model => new SurfaceModel(model, null, false))]);
        var dragged = actor with { Exclude = exclude };

        BodySurface Once(ContactBody who, float radius, bool outer, out SurfaceBuildStats stats, out double ms)
        {
            var clock = Stopwatch.StartNew();
            var built = SurfaceBuilder.Build([who], chest, radius, outer, out stats);
            ms = clock.Elapsed.TotalMilliseconds;
            return built;
        }

        // Warm the JIT and the thread pool.
        Once(actor, float.PositiveInfinity, true, out _, out _);
        Once(dragged, 1.2f, false, out _, out _);

        string Row(string name, ContactBody who, float radius, bool outer, out BodySurface surface)
        {
            var totals = new List<double>();
            var skins = new List<double>();
            var grids = new List<double>();
            var outers = new List<double>();
            surface = null!;
            for (var i = 0; i < 7; i++)
            {
                surface = Once(who, radius, outer, out var stats, out var ms);
                totals.Add(ms);
                skins.Add(stats.SkinMs);
                grids.Add(stats.GridMs);
                outers.Add(stats.OuterMs);
            }
            return $"[BENCH] {name}: {surface.TriangleCount} triangles, {surface.VertexCount} vertices, cell {surface.Cell * 100:F2} cm, " +
                   $"median of 7: total {Median(totals):F1} ms (skin {Median(skins):F1}, grid {Median(grids):F1}, outer {Median(outers):F1})";
        }

        Console.WriteLine(Row("untrimmed, outer layer", actor, float.PositiveInfinity, true, out var whole));
        Console.WriteLine(Row("untrimmed, lazy outer layer", actor, float.PositiveInfinity, false, out _));
        Console.WriteLine(Row("1.2 m around the chest, right arm out, lazy outer layer", dragged, 1.2f, false, out var trimmed));
        Console.WriteLine(Row("1.2 m around the chest, right arm out, outer layer", dragged, 1.2f, true, out _));
        Console.WriteLine(Row("0.35 m around the chest, right arm out, lazy outer layer", dragged, 0.35f, false, out _));

        // Closest: palm-like points 0-4 cm off the body, outer layer only; first touching lazy flags, then again with them known.
        var random = new Random(5);
        var queries = new Vector3[10_000];
        for (var i = 0; i < queries.Length; i++)
        {
            var t = random.Next(trimmed.TriangleCount);
            var spot = (trimmed.Corner(t, 0) + trimmed.Corner(t, 1) + trimmed.Corner(t, 2)) / 3;
            queries[i] = spot + trimmed.FaceNormal(t) * PoseFixture.Between(random, 0, 0.04f);
        }
        double Pass()
        {
            var clock = Stopwatch.StartNew();
            foreach (var query in queries)
                trimmed.Closest(query, 0.1f);
            return clock.Elapsed.TotalMilliseconds * 1000 / queries.Length;
        }
        var cold = Pass();
        var warm = Pass();
        var far = Enumerable.Range(0, 1000).Select(_ => chest + PoseFixture.RandomVector(random, 0.5f)).ToArray();
        var watch = Stopwatch.StartNew();
        foreach (var query in far)
            trimmed.Closest(query, 0.1f);
        var anywhere = watch.Elapsed.TotalMilliseconds * 1000 / far.Length;
        Console.WriteLine($"[BENCH] closest, 10k points 0-4 cm off the trimmed surface: {cold:F1} µs each the first pass (lazy outer flags), {warm:F1} µs known; " +
                          $"1k points anywhere within 50 cm: {anywhere:F1} µs");
        watch.Restart();
        var rays = 0;
        for (var i = 0; i < 1000; i++)
            if (trimmed.Raycast(chest + new Vector3(0, PoseFixture.Between(random, -0.5f, 0.3f), 3), new Vector3(PoseFixture.Between(random, -0.2f, 0.2f), 0, -1), 10) != null)
                rays++;
        Console.WriteLine($"[BENCH] raycast from 3 m: {watch.Elapsed.TotalMilliseconds:F1} µs each ({rays} of 1000 hit)");

        // The body is skin under a top: the skin under the top is covered, the top isn't.
        var covered = whole.TriangleCount - whole.OuterCount();
        Assertions.Check(covered > 0 && whole.OuterCount() > whole.TriangleCount / 2, $"the top covers the torso under it ({covered} of {whole.TriangleCount} covered)");
        Assertions.Check(trimmed.TriangleCount < whole.TriangleCount && !Enumerable.Range(0, trimmed.TriangleCount).Any(t =>
                Enumerable.Range(0, 3).All(k => Vector3.Distance(trimmed.Corner(t, k), chest) > 1.2f)), "the trimmed build stays within 1.2 m");
        var rightHand = Vector3.Transform(BodyParts[11].Centre, world);
        Assertions.Check(trimmed.Closest(rightHand, 0.1f, outerOnly: false) == null && whole.Closest(rightHand, 0.1f, outerOnly: false) is { Bone: "j_te_r" },
            "and leaves the dragged right arm out");
    }
}
