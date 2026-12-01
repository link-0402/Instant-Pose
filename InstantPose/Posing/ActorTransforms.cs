using System.Numerics;

namespace InstantPose.Posing;

/// <summary>Where a whole actor stands: its body draw object's position, rotation and scale in the world (Brio's model transform).</summary>
internal readonly record struct ActorTransform(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    /// <summary>A scale this close to zero on an axis would flatten the actor.</summary>
    public const float MinScale = 1e-3f;

    /// <summary>Whether the values are finite, the rotation isn't zero and no axis is scaled to nothing.</summary>
    public bool IsValid =>
        float.IsFinite(Position.X) && float.IsFinite(Position.Y) && float.IsFinite(Position.Z) &&
        float.IsFinite(Rotation.X) && float.IsFinite(Rotation.Y) && float.IsFinite(Rotation.Z) && float.IsFinite(Rotation.W) && Rotation.LengthSquared() > 1e-8f &&
        float.IsFinite(Scale.X) && float.IsFinite(Scale.Y) && float.IsFinite(Scale.Z) &&
        MathF.Abs(Scale.X) >= MinScale && MathF.Abs(Scale.Y) >= MinScale && MathF.Abs(Scale.Z) >= MinScale;

    /// <summary>The same transform with a unit rotation.</summary>
    public ActorTransform Normalized() => this with { Rotation = Quaternion.Normalize(Rotation) };
}

/// <summary>One actor's model transform: where it stood before its first edit, and where it is set now.</summary>
internal readonly record struct ModelPose(ActorTransform Original, ActorTransform Value);

/// <summary>
/// The actors' model transforms (Brio's <c>ModelPosingCapability</c>: an override and the original it replaced, kept from the first
/// edit until a reset). Taking an override away queues its original to be written back to the game
/// (<see cref="TakeRestores"/>); an actor that is gone is just forgotten. Undo steps hold <see cref="ModelPose"/>s
/// (<see cref="PoseHistory"/>). Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class ActorTransforms
{
    private readonly Dictionary<int, ModelPose> poses = [];
    private readonly List<(int ObjectIndex, ActorTransform Original)> restores = [];

    public int Count => poses.Count;

    /// <summary>The actors with an override, by object index.</summary>
    public IReadOnlyCollection<int> Actors => poses.Keys;

    /// <summary>The actor's model transform, or null when it has no override.</summary>
    public ModelPose? Get(int objectIndex) => poses.TryGetValue(objectIndex, out var pose) ? pose : null;

    /// <summary>
    /// Sets the actor's override to <paramref name="value"/>; <paramref name="current"/>, where the game has it now, becomes the
    /// original the first time, unless an original waits to be written back (a reset this frame): that one stays the original. False,
    /// changing nothing, for an invalid value or original.
    /// </summary>
    public bool Set(int objectIndex, ActorTransform current, ActorTransform value)
    {
        if (!value.IsValid || objectIndex < 0)
            return false;
        if (poses.TryGetValue(objectIndex, out var pose))
        {
            poses[objectIndex] = pose with { Value = value.Normalized() };
            return true;
        }
        var waiting = restores.FindLastIndex(restore => restore.ObjectIndex == objectIndex);
        if (waiting >= 0)
            current = restores[waiting].Original;
        if (!current.IsValid)
            return false;
        poses[objectIndex] = new ModelPose(current.Normalized(), value.Normalized());
        restores.RemoveAll(restore => restore.ObjectIndex == objectIndex);
        return true;
    }

    /// <summary>A redraw gave the actor a new draw object, placed by the game: that is its original from now on.</summary>
    public void Reoriginate(int objectIndex, ActorTransform original)
    {
        if (original.IsValid && poses.TryGetValue(objectIndex, out var pose))
            poses[objectIndex] = pose with { Original = original.Normalized() };
    }

    /// <summary>Drops the actor's override and queues its original to be written back. False when it had none.</summary>
    public bool Reset(int objectIndex)
    {
        if (!poses.Remove(objectIndex, out var pose))
            return false;
        restores.Add((objectIndex, pose.Original));
        return true;
    }

    /// <summary>Puts the actor's model transform as it was in an undo step: <paramref name="pose"/>, or none (its original written back).</summary>
    public void Restore(int objectIndex, ModelPose? pose)
    {
        if (pose is { } value)
        {
            poses[objectIndex] = value;
            restores.RemoveAll(restore => restore.ObjectIndex == objectIndex);
        }
        else
            Reset(objectIndex);
    }

    /// <summary>Forgets the actor, as when it stops being tracked: nothing is written back.</summary>
    public void Forget(int objectIndex)
    {
        poses.Remove(objectIndex);
        restores.RemoveAll(restore => restore.ObjectIndex == objectIndex);
    }

    /// <summary>Drops every override, queuing each original to be written back.</summary>
    public void ResetAll()
    {
        foreach (var objectIndex in poses.Keys.ToArray())
            Reset(objectIndex);
    }

    public void ClearAll()
    {
        poses.Clear();
        restores.Clear();
    }

    /// <summary>The originals queued to be written back, oldest first; the queue empties.</summary>
    public List<(int ObjectIndex, ActorTransform Original)> TakeRestores()
    {
        var taken = new List<(int, ActorTransform)>(restores);
        restores.Clear();
        return taken;
    }
}
