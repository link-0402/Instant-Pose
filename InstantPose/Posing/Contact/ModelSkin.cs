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
/// An actor's models as one <see cref="ContactSkin"/>, for a body the library doesn't read (a monster, or a person <c>CharacterCapture</c> can't
/// copy). Each model brings its own bones, as its deformer reshapes them: per model bone the racial deformer's matrix, then back from the bone's
/// bind place. A triangle with a corner that has skin but no weight stays out, as nothing says where it is. No game access: the offline tests
/// compile this file.
/// </summary>
internal static class ModelSkin
{
    public static ContactSkin Of(IReadOnlyList<SurfaceSkeleton> skeletons, IReadOnlyList<SurfaceModel> models)
    {
        var bind = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        foreach (var skeleton in skeletons)
        {
            var places = ModelMath.Bind(skeleton.Reference, skeleton.Parents);
            // When skeletons share a bone (a face's j_kao), the first (the body) gives it, as its pose does.
            for (var i = 0; i < skeleton.Names.Length && i < places.Length; i++)
                bind.TryAdd(skeleton.Names[i], places[i]);
        }
        var vertices = models.Sum(model => model.Mesh.Positions.Length);
        var slots = models.Select(model => model.Mesh.Stride).DefaultIfEmpty(4).Max();
        var (names, rest) = (new List<string>(), new List<Matrix4x4>());
        var (positions, normals) = (new Vector3[vertices], new Vector3[vertices]);
        var (bones, weights) = (new ushort[vertices * slots], new byte[vertices * slots]);
        var (triangles, hair) = (new List<int>(), new List<bool>());
        var first = 0;
        foreach (var model in models)
        {
            var mesh = model.Mesh;
            var firstBone = names.Count;
            foreach (var name in mesh.Bones)
            {
                names.Add(name);
                var place = bind.GetValueOrDefault(name, Matrix4x4.Identity);
                // The skin goes back from a bone by its rest's inverse: that of bind x inverse(deformer) is the deformer, then back from the bind place.
                rest.Add(model.Deformer is { BoneCount: > 0 } deformer && Matrix4x4.Invert(ModelMath.Matrix(deformer.For(name)), out var undo) ? place * undo : place);
            }
            Array.Copy(mesh.Positions, 0, positions, first, mesh.Positions.Length);
            Array.Copy(mesh.Normals, 0, normals, first, mesh.Normals.Length);
            for (var v = 0; v < mesh.Positions.Length; v++)
            {
                if (mesh.Counts[v] == ContactModel.Rigid)
                    continue;
                // Out of 255: each share rounded with what the ones before it left, so they sum to it exactly.
                var (sum, given) = (0f, 0);
                for (var i = 0; i < mesh.Counts[v]; i++)
                {
                    sum += mesh.SkinWeights[v * mesh.Stride + i];
                    var upTo = i == mesh.Counts[v] - 1 ? 255 : Math.Clamp((int)MathF.Round(sum * 255), given, 255);
                    var at = (first + v) * slots + i;
                    (bones[at], weights[at], given) = ((ushort)(firstBone + mesh.SkinBones[v * mesh.Stride + i]), (byte)(upTo - given), upTo);
                }
            }
            for (var t = 0; t < mesh.Triangles.Length; t += 3)
            {
                var (a, b, c) = (mesh.Triangles[t], mesh.Triangles[t + 1], mesh.Triangles[t + 2]);
                if (mesh.Counts[a] == 0 || mesh.Counts[b] == 0 || mesh.Counts[c] == 0)
                    continue;
                triangles.AddRange([first + a, first + b, first + c]);
                hair.Add(model.Hair);
            }
            first += mesh.Positions.Length;
        }
        return new ContactSkin([.. names], [.. rest], positions, normals, slots, bones, weights, [.. triangles], [.. hair]);
    }

    /// <summary><paramref name="skin"/> as <paramref name="skeletons"/> draw it (<see cref="ContactSkin.Pose(IEnumerable{ValueTuple{string, MotionTransform}})"/>).</summary>
    public static Matrix4x4[] Pose(ContactSkin skin, IReadOnlyList<SurfaceSkeleton> skeletons) =>
        skin.Pose(skeletons.SelectMany(skeleton => skeleton.Names.Zip(skeleton.Pose)));
}
