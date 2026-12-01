using System.Numerics;
using System.Text;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using RenderSkeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace InstantPose.Posing;

/// <summary>
/// Reads the game's render skeletons into <see cref="Skeleton"/>. Framework thread only. Every pointer is a typed
/// FFXIVClientStructs field read this frame, null-checked and bounds-checked; none is kept. The pose is fetched
/// again with <c>GetHavokPose(0)</c> on every call, as Ktisis does, never cached as Brio does.
/// </summary>
internal static unsafe class SkeletonReader
{
    /// <summary>More partials or bones than this is taken as a bad read and skipped.</summary>
    private const int MaxPartials = 64;
    private const int MaxBones = 4096;

    /// <summary>
    /// Brings <paramref name="model"/> up to date with <paramref name="skeleton"/>, rebuilding only the partials whose
    /// identity changed. Each change is described in <paramref name="changes"/>. <paramref name="human"/> says the draw object is a human's,
    /// <paramref name="attached"/> that the skeleton hangs on the body (its root shows).
    /// True when anything changed.
    /// </summary>
    public static bool Refresh(Skeleton model, RenderSkeleton* skeleton, List<string> changes, string owner, bool human, bool attached = false)
    {
        var count = PartialCount(skeleton);
        var changed = model.Truncate(count);
        for (var i = 0; i < count; i++)
        {
            var partial = &skeleton->PartialSkeletons[i];
            var handle = partial->SkeletonResourceHandle;
            var resourceId = handle != null ? handle->Id : 0;
            var havok = Readable(partial->GetHavokPose(0));
            var previous = model.Partial(i);
            var boneCount = havok != null ? havok->Bones.Length : 0;
            switch (PartialIdentity.Compare(previous?.Identity, resourceId, havok != null, (nint)havok, boneCount))
            {
                case PartialChange.Keep:
                    previous!.PosePresent = havok != null;
                    break;
                case PartialChange.Rebuild:
                {
                    var names = new string[boneCount];
                    var parents = new short[boneCount];
                    for (var b = 0; b < boneCount; b++)
                    {
                        names[b] = havok->Bones[b].Name.String ?? string.Empty;
                        parents[b] = havok->ParentIndices[b];
                    }
                    var built = PartialSkeleton.Build(i, new PartialIdentity(resourceId, (nint)havok, boneCount), FileName(handle), names, parents,
                        partial->ConnectedParentBoneIndex, partial->ConnectedBoneIndex, ReferencePose(havok, boneCount), human, attached);
                    model.Set(built);
                    changed = true;
                    changes.Add($"{owner} partial {i}: resource {built.IdText} {built.FileName}, {boneCount} bones, "
                        + (built.Description != null ? "reference pose read" : "no reference pose"));
                    break;
                }
                case PartialChange.Clear:
                {
                    var empty = PartialSkeleton.Empty(i, new PartialIdentity(resourceId, 0, 0), FileName(handle));
                    model.Set(empty);
                    changed = true;
                    changes.Add($"{owner} partial {i}: resource {empty.IdText} {empty.FileName}, no pose yet");
                    break;
                }
            }
        }
        if (changed)
            model.Link();
        return changed;
    }

    /// <summary>
    /// The pose's model-space transforms, synced first as Instant Edit's live pose reader does; null when the pose
    /// can't be read. <paramref name="count"/> is the bone count the array was checked against.
    /// </summary>
    public static hkQsTransformf* ModelSpace(hkaPose* pose, out int count)
    {
        count = 0;
        var havok = Readable(pose);
        if (havok == null)
            return null;
        var model = pose->GetSyncedPoseModelSpace();
        if (model == null || model->Data == null || model->Length != havok->Bones.Length)
            return null;
        count = model->Length;
        return model->Data;
    }

    /// <summary>
    /// The skeleton's reference (bind) pose in local space, as Instant Edit's <c>AnimationSkeleton.Describe</c> reads
    /// <c>hkaSkeleton.ReferencePose</c>; null when it can't be read or its length isn't the bone count.
    /// </summary>
    private static MotionTransform[]? ReferencePose(hkaSkeleton* havok, int boneCount)
    {
        var pose = havok->ReferencePose;
        if (pose.Data == null || pose.Length != boneCount)
            return null;
        var reference = new MotionTransform[boneCount];
        for (var b = 0; b < boneCount; b++)
            reference[b] = Transform(pose.Data[b]);
        return reference;
    }

    public static MotionTransform Transform(in hkQsTransformf transform) => new(Position(transform), Rotation(transform), Scale(transform));

    public static Vector3 Position(in hkQsTransformf transform) => new(transform.Translation.X, transform.Translation.Y, transform.Translation.Z);

    public static Quaternion Rotation(in hkQsTransformf transform) => new(transform.Rotation.X, transform.Rotation.Y, transform.Rotation.Z, transform.Rotation.W);

    public static Vector3 Scale(in hkQsTransformf transform) => new(transform.Scale.X, transform.Scale.Y, transform.Scale.Z);

    /// <summary>The pose's Havok skeleton when its bone and parent arrays can be read, else null.</summary>
    public static hkaSkeleton* Readable(hkaPose* pose)
    {
        if (pose == null)
            return null;
        var havok = pose->Skeleton;
        if (havok == null || havok->Bones.Data == null || havok->ParentIndices.Data == null)
            return null;
        var count = havok->Bones.Length;
        if (count < 1 || count > MaxBones || havok->ParentIndices.Length < count)
            return null;
        return havok;
    }

    public static string FileName(SkeletonResourceHandle* handle) =>
        handle == null ? string.Empty : Encoding.UTF8.GetString(handle->FileName.AsSpan());

    /// <summary>The partial count readable from <paramref name="skeleton"/>.</summary>
    public static int PartialCount(RenderSkeleton* skeleton) =>
        skeleton == null || skeleton->PartialSkeletons == null ? 0 : Math.Min((int)skeleton->PartialSkeletonCount, MaxPartials);
}
