using System.Diagnostics;
using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// One partial skeleton as copied on the framework thread: its bones' names, parents and reference transforms (relative to the parent), and the
/// draw-time pose in model space (after the writer and Customize+), indexed alike. Instant Edit's <c>PickSkeleton</c>.
/// </summary>
internal sealed record SurfaceSkeleton(string[] Names, short[] Parents, MotionTransform[] Reference, MotionTransform[] Pose);

/// <summary>A model to skin: its decoded mesh, the racial deformer it is drawn with (null for none) and whether it is hair.</summary>
internal sealed record SurfaceModel(ContactModel Mesh, RacialDeformer? Deformer, bool Hair);

/// <summary>
/// One actor for a surface: its object index, where its skeleton stands (model space to the world), its partial skeletons (body first), its
/// models, and the bones whose triangles stay out (a dragged arm's).
/// </summary>
internal sealed record SurfaceActor(int ObjectIndex, Matrix4x4 World, IReadOnlyList<SurfaceSkeleton> Skeletons, IReadOnlyList<SurfaceModel> Models,
    IReadOnlySet<string> Exclude);

/// <summary>
/// One model's part of a build: the vertices skinned, the triangles kept, and the triangles dropped because a corner's main bone isn't in the
/// skeleton or an edge is longer than <see cref="SurfaceBuilder.MaxEdge"/>.
/// </summary>
internal readonly record struct SurfaceModelStats(int Skinned, int Kept, int MissingBone, int LongEdge);

/// <summary>What a build did with each model (in the actors' and models' order), and its stages' times in milliseconds.</summary>
internal sealed record SurfaceBuildStats(IReadOnlyList<SurfaceModelStats> Models, double SkinMs, double GridMs, double OuterMs);

/// <summary>
/// Builds a <see cref="BodySurface"/> from actors' models posed on the CPU, as Instant Edit's look picker poses gear (<c>LookTrace.Joints</c>,
/// <c>LookTrace.Posed</c>, <c>PickMath.Skin</c>): per model bone the racial deformer's matrix, then back from the bone's bind place, then its
/// pose, then the actor's world; a vertex is the weighted blend of its bones' joints (linear blend skinning, up to eight bones). A build can be
/// trimmed to a sphere: only vertices whose bone with the most weight lies within the radius (plus <see cref="BoneMargin"/>, judged by the
/// bones' posed places before any skinning) are skinned, a triangle with a corner on an excluded bone stays out, and so does a triangle whose
/// skinned corners all lie outside the radius. Placeholder models (<see cref="ContactModel.Placeholder"/>) stay out, and so do triangles with a
/// corner whose main bone the skeleton lacks (nothing says where it is) or an edge over <see cref="MaxEdge"/> (a stretched or broken mesh). The skinning runs on several threads. No game access: the offline tests compile this file.
/// </summary>
internal static class SurfaceBuilder
{
    /// <summary>How far past the radius a bone may lie and still have its vertices skinned: a vertex can sit this far from its bone.</summary>
    public const float BoneMargin = 0.15f;

    /// <summary>The longest edge a posed triangle may have, metres; a body's are millimetres to a few centimetres.</summary>
    public const float MaxEdge = 0.5f;

    private const int Chunk = 4096;

    /// <param name="radius">The sphere around <paramref name="centre"/> to keep, metres; infinity keeps everything.</param>
    /// <param name="outerLayer">Also work out every triangle's outer-layer flag now (otherwise queries work them out as they need them).</param>
    public static BodySurface Build(IReadOnlyList<SurfaceActor> actors, Vector3 centre, float radius, bool outerLayer, out SurfaceBuildStats stats)
    {
        var watch = Stopwatch.StartNew();
        var trimmed = float.IsFinite(radius);
        var boneReach = (radius + BoneMargin) * (radius + BoneMargin);
        var boneTable = new Dictionary<string, int>(StringComparer.Ordinal);
        var boneNames = new List<string>();
        var plans = new List<Plan>();
        var total = 0;
        for (var a = 0; a < actors.Count; a++)
        {
            var actor = actors[a];
            var bones = Bones(actor.Skeletons);
            foreach (var model in actor.Models)
            {
                var mesh = model.Mesh;
                if (mesh.Placeholder)
                {
                    plans.Add(new Plan(a, model, [], [], [], [], 0, 0, actor.World));
                    continue;
                }
                var count = mesh.Bones.Length;
                var joints = new Matrix4x4[count];
                var inside = new bool[count];
                var excluded = new bool[count];
                var missing = new bool[count];
                var names = new int[count];
                for (var b = 0; b < count; b++)
                {
                    var name = mesh.Bones[b];
                    var deform = model.Deformer is { BoneCount: > 0 } deformer ? SkinMath.Matrix(deformer.For(name)) : Matrix4x4.Identity;
                    if (bones.TryGetValue(name, out var bone))
                    {
                        joints[b] = deform * SkinMath.Joint(bone.Bind, bone.Pose) * actor.World;
                        inside[b] = !trimmed || Vector3.DistanceSquared(Vector3.Transform(bone.Pose.Translation, actor.World), centre) <= boneReach;
                    }
                    else
                    {
                        // A bone the skeleton lacks: a vertex mostly on it is dropped; a smaller share of a vertex stays at rest.
                        joints[b] = deform * actor.World;
                        missing[b] = true;
                    }
                    excluded[b] = actor.Exclude.Contains(name);
                    if (!boneTable.TryGetValue(name, out names[b]))
                    {
                        names[b] = boneTable[name] = boneNames.Count;
                        boneNames.Add(name);
                    }
                }
                var keep = new bool[mesh.TriangleCount];
                var map = new int[mesh.Positions.Length];
                Array.Fill(map, -1);
                var before = total;
                var lacking = 0;
                for (var t = 0; t < keep.Length; t++)
                {
                    if (Lacks(mesh, mesh.Triangles[t * 3], missing) || Lacks(mesh, mesh.Triangles[t * 3 + 1], missing) || Lacks(mesh, mesh.Triangles[t * 3 + 2], missing))
                    {
                        lacking++;
                        continue;
                    }
                    if (!Passes(mesh, mesh.Triangles[t * 3], inside, excluded) || !Passes(mesh, mesh.Triangles[t * 3 + 1], inside, excluded) ||
                        !Passes(mesh, mesh.Triangles[t * 3 + 2], inside, excluded))
                        continue;
                    keep[t] = true;
                    for (var k = 0; k < 3; k++)
                    {
                        var v = mesh.Triangles[t * 3 + k];
                        if (map[v] < 0)
                            map[v] = total++;
                    }
                }
                plans.Add(new Plan(a, model, joints, names, keep, map, total - before, lacking, actor.World));
            }
        }

        // Every vertex a kept triangle uses, skinned into one array.
        var positions = new Vector3[total];
        var normals = new Vector3[total];
        var vertexBone = new int[total];
        Parallel.ForEach(Chunks(plans), work =>
        {
            var (plan, from, to) = work;
            var mesh = plan.Model.Mesh;
            for (var v = from; v < to; v++)
                if (plan.Map[v] is var at and >= 0)
                {
                    (positions[at], normals[at]) = Skin(mesh, v, plan.Joints, plan.World);
                    vertexBone[at] = mesh.Dominant[v] is var bone and >= 0 ? plan.Names[bone] : -1;
                }
        });

        var triangles = new List<int>();
        var triangleActor = new List<int>();
        var triangleHair = new List<bool>();
        var counts = new List<SurfaceModelStats>();
        const float longest = MaxEdge * MaxEdge;
        var reach = radius * radius;
        foreach (var plan in plans)
        {
            var mesh = plan.Model.Mesh;
            var kept = 0;
            var stretched = 0;
            for (var t = 0; t < plan.Keep.Length; t++)
            {
                if (!plan.Keep[t])
                    continue;
                var (a, b, c) = (plan.Map[mesh.Triangles[t * 3]], plan.Map[mesh.Triangles[t * 3 + 1]], plan.Map[mesh.Triangles[t * 3 + 2]]);
                // A corner without weight is never placed; a triangle wholly outside the sphere goes.
                if (!Finite(positions[a]) || !Finite(positions[b]) || !Finite(positions[c]))
                    continue;
                if (trimmed && Vector3.DistanceSquared(positions[a], centre) > reach && Vector3.DistanceSquared(positions[b], centre) > reach &&
                    Vector3.DistanceSquared(positions[c], centre) > reach)
                    continue;
                if (Vector3.DistanceSquared(positions[a], positions[b]) > longest || Vector3.DistanceSquared(positions[b], positions[c]) > longest ||
                    Vector3.DistanceSquared(positions[c], positions[a]) > longest)
                {
                    stretched++;
                    continue;
                }
                triangles.Add(a);
                triangles.Add(b);
                triangles.Add(c);
                triangleActor.Add(plan.Actor);
                triangleHair.Add(plan.Model.Hair);
                kept++;
            }
            counts.Add(new SurfaceModelStats(plan.Count, kept, plan.Lacking, stretched));
        }
        var skinMs = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        var surface = new BodySurface(positions, normals, [.. triangles], [.. triangleActor], [.. triangleHair], vertexBone, [.. boneNames],
            [.. actors.Select(actor => actor.ObjectIndex)]);
        var gridMs = watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        if (outerLayer)
            surface.ComputeOuterLayer();
        stats = new SurfaceBuildStats(counts, skinMs, gridMs, outerLayer ? watch.Elapsed.TotalMilliseconds : 0);
        return surface;
    }

    /// <summary>
    /// Each bone's bind place and draw-time pose (model space), by name; when skeletons share a bone (a face's <c>j_kao</c>), the first (the
    /// body) gives it, as Instant Edit's <c>LookTrace.Bones</c> does.
    /// </summary>
    public static Dictionary<string, (Matrix4x4 Bind, Matrix4x4 Pose)> Bones(IReadOnlyList<SurfaceSkeleton> skeletons)
    {
        var bones = new Dictionary<string, (Matrix4x4, Matrix4x4)>(StringComparer.Ordinal);
        foreach (var skeleton in skeletons)
        {
            var bind = SkinMath.Bind(skeleton.Reference, skeleton.Parents);
            for (var i = 0; i < skeleton.Names.Length && i < skeleton.Pose.Length && i < bind.Length; i++)
                bones.TryAdd(skeleton.Names[i], (bind[i], SkinMath.Matrix(skeleton.Pose[i])));
        }
        return bones;
    }

    /// <summary>
    /// A vertex where the pose puts it, with its normal: the blend of its bones' joints by weight. A vertex without skin moves with the world;
    /// one with skin but no weight gets NaN.
    /// </summary>
    public static (Vector3 Position, Vector3 Normal) Skin(ContactModel mesh, int v, Matrix4x4[] joints, Matrix4x4 world)
    {
        var count = mesh.Counts[v];
        Matrix4x4 joint;
        if (count == ContactModel.Rigid)
            joint = world;
        else if (count == 0)
            return (new Vector3(float.NaN), Vector3.Zero);
        else
        {
            var at = v * mesh.Stride;
            joint = joints[mesh.SkinBones[at]] * mesh.SkinWeights[at];
            for (var i = 1; i < count; i++)
                joint += joints[mesh.SkinBones[at + i]] * mesh.SkinWeights[at + i];
        }
        var normal = Vector3.TransformNormal(mesh.Normals[v], joint);
        var length = normal.Length();
        return (Vector3.Transform(mesh.Positions[v], joint), length > 1e-6f ? normal / length : Vector3.Zero);
    }

    // A vertex keeps its triangle when its bone isn't excluded and lies within reach.
    private static bool Passes(ContactModel mesh, int v, bool[] inside, bool[] excluded) =>
        mesh.Dominant[v] is not (var bone and >= 0) || inside[bone] && !excluded[bone];

    // A vertex whose main bone the skeleton lacks.
    private static bool Lacks(ContactModel mesh, int v, bool[] missing) => mesh.Dominant[v] is var bone and >= 0 && missing[bone];

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static IEnumerable<(Plan Plan, int From, int To)> Chunks(List<Plan> plans)
    {
        foreach (var plan in plans)
            if (plan.Count > 0)
                for (var from = 0; from < plan.Map.Length; from += Chunk)
                    yield return (plan, from, Math.Min(plan.Map.Length, from + Chunk));
    }

    /// <summary>
    /// One model's part of a build: its actor, joints, bones' names in the surface's table, kept triangles, where its vertices go, how many
    /// it skins and how many triangles a missing bone dropped.
    /// </summary>
    private sealed record Plan(int Actor, SurfaceModel Model, Matrix4x4[] Joints, int[] Names, bool[] Keep, int[] Map, int Count, int Lacking, Matrix4x4 World);
}
