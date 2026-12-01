using System.Numerics;

namespace InstantPose.Posing;

/// <summary>
/// One skeleton slot's pose as the game shows it, read live at draw time (<see cref="PoseWriter.ReadLive(int, SkeletonSlot, LiveSlot)"/>):
/// each partial's model-space transforms after the writer and after anything that changes bones later (Customize+), and
/// where the skeleton stands in the world. The arrays are kept and filled again on each read.
/// </summary>
internal sealed class LiveSlot
{
    private MotionTransform[]?[] partials = [];
    private bool[] read = [];

    /// <summary>Whether the last read found the slot as the tracker last saw it.</summary>
    public bool Valid { get; private set; }

    /// <summary>The bone data the last read went by.</summary>
    public Skeleton? Model { get; private set; }

    /// <summary>Where the skeleton stands in the world: model space is scaled, turned, then moved here.</summary>
    public Vector3 Position { get; private set; }

    public Quaternion Rotation { get; private set; } = Quaternion.Identity;

    public Vector3 Scale { get; private set; } = Vector3.One;

    /// <summary>The partial's model-space transforms from the last read, indexed like its bones; null when it wasn't read.</summary>
    public MotionTransform[]? Partial(int index) => (uint)index < (uint)read.Length && read[index] ? partials[index] : null;

    /// <summary>A bone's model-space transform from the last read; false when its partial wasn't read.</summary>
    public bool TryGet(Bone bone, out MotionTransform transform)
    {
        if (Partial(bone.PartialIndex) is { } pose && bone.Index < pose.Length)
        {
            transform = pose[bone.Index];
            return true;
        }
        transform = MotionTransform.Identity;
        return false;
    }

    internal void Clear()
    {
        Valid = false;
        Model = null;
        Array.Clear(read);
    }

    internal void Begin(Skeleton model, int partialCount)
    {
        Model = model;
        if (partials.Length < partialCount)
        {
            Array.Resize(ref partials, partialCount);
            Array.Resize(ref read, partialCount);
        }
        Array.Clear(read);
    }

    /// <summary>The array to fill for partial <paramref name="index"/>, <paramref name="length"/> long; it counts as read.</summary>
    internal MotionTransform[] Fill(int index, int length)
    {
        if (partials[index]?.Length != length)
            partials[index] = new MotionTransform[length];
        read[index] = true;
        return partials[index]!;
    }

    internal void Place(Vector3 position, Quaternion rotation, Vector3 scale)
    {
        Position = position;
        Rotation = rotation;
        Scale = scale;
        Valid = true;
    }
}
