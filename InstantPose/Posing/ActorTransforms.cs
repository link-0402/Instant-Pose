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

    /// <summary>The transform as a pose file writes it (<c>ModelAbsoluteValues</c>).</summary>
    public MotionTransform AsMotion() => new(Position, Rotation, Scale);

    /// <summary>
    /// This transform moved on by a pose file's <c>ModelDifference</c>, as Brio's <c>ImportModelPose</c> adds it (<c>Core/Transform.cs</c>,
    /// <c>operator +</c>): the positions and the scales added, the difference's rotation on the right.
    /// </summary>
    public ActorTransform Moved(MotionTransform difference) =>
        new(Position + difference.Position, Quaternion.Normalize(Rotation * difference.Rotation), Scale + difference.Scale);

    /// <summary>How near two transforms must be, per component, to count as the same (Brio's <c>IsApproximatelySame</c> default).</summary>
    public const float Tolerance = 1e-6f;

    /// <summary>Whether <paramref name="other"/> is this transform within <see cref="Tolerance"/> per component, q and -q being the same turn.</summary>
    public bool IsApproximately(ActorTransform other) =>
        Near(Position, other.Position) && Near(Scale, other.Scale) && (Near(Rotation, other.Rotation) || Near(Rotation, Quaternion.Negate(other.Rotation)));

    /// <summary>
    /// Where a pose import's actor transform (a file's <c>ModelDifference</c>) puts an actor standing at <paramref name="start"/>
    /// (<see cref="Moved"/>), or null when it moves it nowhere: a difference within <see cref="Tolerance"/> of none (no move, no turn, no
    /// scale), or a result within it of where the actor stands. Normalising alone changes a rotation's last bits, which must set nothing.
    /// </summary>
    public static ActorTransform? Imported(ActorTransform start, MotionTransform difference)
    {
        var none = Near(difference.Position, Vector3.Zero) && Near(difference.Scale, Vector3.Zero) &&
                   (Near(difference.Rotation, Quaternion.Identity) || Near(difference.Rotation, Quaternion.Negate(Quaternion.Identity)));
        if (none)
            return null;
        var moved = start.Moved(difference);
        return moved.IsApproximately(start.Normalized()) ? null : moved;
    }

    private static bool Near(Vector3 a, Vector3 b) => MathF.Abs(a.X - b.X) <= Tolerance && MathF.Abs(a.Y - b.Y) <= Tolerance && MathF.Abs(a.Z - b.Z) <= Tolerance;

    private static bool Near(Quaternion a, Quaternion b) =>
        MathF.Abs(a.X - b.X) <= Tolerance && MathF.Abs(a.Y - b.Y) <= Tolerance && MathF.Abs(a.Z - b.Z) <= Tolerance && MathF.Abs(a.W - b.W) <= Tolerance;
}

/// <summary>One actor's model transform: where it stood before its first edit, and where it is set now.</summary>
internal readonly record struct ModelPose(ActorTransform Original, ActorTransform Value)
{
    /// <summary>
    /// How far the actor was moved from its original, as Brio writes a pose file's <c>ModelDifference</c> (<c>Core/Transform.cs</c>,
    /// <c>CalculateDiff</c>): the positions and the scales subtracted, the rotation the original's conjugate times the value, so that
    /// <see cref="ActorTransform.Moved"/> on the original gives the value back.
    /// </summary>
    public MotionTransform Difference() =>
        new(Value.Position - Original.Position, Quaternion.Normalize(Quaternion.Conjugate(Original.Rotation) * Value.Rotation), Value.Scale - Original.Scale);
}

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
    /// Raised with the actor's object index after its override was set, placed, put back or taken away (GPose Together's change feed); not for a
    /// new original alone or an actor forgotten.
    /// </summary>
    public event Action<int>? Changed;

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
            Changed?.Invoke(objectIndex);
            return true;
        }
        var waiting = restores.FindLastIndex(restore => restore.ObjectIndex == objectIndex);
        if (waiting >= 0)
            current = restores[waiting].Original;
        if (!current.IsValid)
            return false;
        poses[objectIndex] = new ModelPose(current.Normalized(), value.Normalized());
        restores.RemoveAll(restore => restore.ObjectIndex == objectIndex);
        Changed?.Invoke(objectIndex);
        return true;
    }

    /// <summary>
    /// The game itself was given the actor's new place (the actor list's Move to you): the override goes there, its scale kept, and its
    /// original with it, so a reset leaves the actor where the game has it now. False, changing nothing, without an override or for a place
    /// that isn't valid.
    /// </summary>
    public bool Place(int objectIndex, Vector3 position, Quaternion rotation)
    {
        if (!poses.TryGetValue(objectIndex, out var pose))
            return false;
        var value = pose.Value with { Position = position, Rotation = rotation };
        var original = pose.Original with { Position = position, Rotation = rotation };
        if (!value.IsValid || !original.IsValid)
            return false;
        poses[objectIndex] = new ModelPose(original.Normalized(), value.Normalized());
        Changed?.Invoke(objectIndex);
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
        Changed?.Invoke(objectIndex);
        return true;
    }

    /// <summary>
    /// Where the game has an actor now, by object index (the model service's read of its draw object), or null when it can't be read. Set by
    /// <c>ModelTransformService</c>; the offline tests set their own.
    /// </summary>
    public Func<int, ActorTransform?>? GamePlace { get; set; }

    /// <summary>
    /// Puts the actor's model transform as it was in an undo step or when a preview began: <paramref name="pose"/>'s override value, or none
    /// (its original written back). Only the value is the step's: the original stays the one the actor has now (a redraw since gave it a
    /// new one, <see cref="Reoriginate"/>), or the one waiting to be written back; without either it is where the game has the actor now
    /// (<see cref="GamePlace"/>: the game may have moved it since the step, as Move to you does), and only when that can't be read is the
    /// step's taken.
    /// </summary>
    public void Restore(int objectIndex, ModelPose? pose)
    {
        if (pose is { } value)
        {
            var original = poses.TryGetValue(objectIndex, out var now) ? now.Original
                : Waiting(objectIndex) ?? (GamePlace?.Invoke(objectIndex) is { IsValid: true } game ? game.Normalized() : value.Original);
            poses[objectIndex] = value with { Original = original };
            restores.RemoveAll(restore => restore.ObjectIndex == objectIndex);
            Changed?.Invoke(objectIndex);
        }
        else
            Reset(objectIndex);
    }

    /// <summary>The original waiting to be written back for the actor (its override taken away this frame), or null.</summary>
    public ActorTransform? Waiting(int objectIndex)
    {
        var waiting = restores.FindLastIndex(restore => restore.ObjectIndex == objectIndex);
        return waiting >= 0 ? restores[waiting].Original : null;
    }

    /// <summary>Whether two model transforms set the actor in the same place: both none, or the same override value, whatever their originals.</summary>
    public static bool SameValue(ModelPose? a, ModelPose? b) => a?.Value == b?.Value;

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
