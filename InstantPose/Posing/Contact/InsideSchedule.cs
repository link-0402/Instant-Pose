using System.Numerics;

namespace InstantPose.Posing.Contact;

/// <summary>
/// What a hand inside body check reads: the posed actor, the edit store's snapshot, the body partial (by reference: a rebuild is a new one), and
/// once it has begun, the actors whose bodies it read (the posed one first) with where each stood (its model transform in the world).
/// </summary>
internal sealed record InsideRead(int Actor, BoneEdit[] Edits, object Partial, IReadOnlyList<(int Actor, MotionTransform Place)> Places)
{
    public InsideRead(int actor, BoneEdit[] edits, object partial) : this(actor, edits, partial, []) { }

    /// <summary>
    /// Whether <paramref name="now"/> is the pose this read: the same actor and partial, and the same edits on the posed actor and on every actor
    /// read (<see cref="EditStore.SameActor"/>), so another actor's edit (a Together apply) doesn't count.
    /// </summary>
    public bool Reads(InsideRead now)
    {
        if (now.Actor != Actor || !ReferenceEquals(now.Partial, Partial))
            return false;
        if (ReferenceEquals(now.Edits, Edits))
            return true;
        if (!EditStore.SameActor(Edits, now.Edits, Actor))
            return false;
        foreach (var (actor, _) in Places)
            if (actor != Actor && !EditStore.SameActor(Edits, now.Edits, actor))
                return false;
        return true;
    }

    /// <summary>The first read actor that stands elsewhere than it did (<paramref name="placeOf"/>, null when it's gone), or -1 for none.</summary>
    public int Moved(Func<int, MotionTransform?> placeOf)
    {
        foreach (var (actor, place) in Places)
            if (placeOf(actor) is not { } now || Vector3.DistanceSquared(now.Position, place.Position) > 1e-8f ||
                MathF.Abs(Quaternion.Dot(Quaternion.Normalize(now.Rotation), Quaternion.Normalize(place.Rotation))) < 1 - 1e-6f ||
                Vector3.DistanceSquared(now.Scale, place.Scale) > 1e-8f)
                return actor;
        return -1;
    }
}

/// <summary>What <see cref="InsideSchedule.Step"/> asks of its caller this tick.</summary>
internal enum InsideStep
{
    /// <summary>Nothing to do: waiting, held off, or the last check read this pose.</summary>
    Wait,

    /// <summary>Read the bodies for <see cref="InsideSchedule.Due"/>'s pose now (and hand the read to <see cref="InsideSchedule.Began"/>).</summary>
    Launch,

    /// <summary>The check under way read this pose and its bodies are in: work its hints out and keep them (<see cref="InsideSchedule.Landed"/>).</summary>
    Land,
}

/// <summary>
/// When the hands' inside check runs (<see cref="HandInside"/>, the posing window's hints), worked out each tick from the pose as it stands, so no
/// trigger can be missed: whenever the pose isn't the one the last landed check read (another edit, an import's preview committed, an undo, the
/// posed actor or a read partner moved), a check is due, and it reads the bodies once the writer has drawn that pose
/// (<see cref="RereadFrames"/> writer frames), nothing holds it off (a gesture, an import's preview, the Animation window's playback) and the
/// pose stayed the same. A check whose pose changed before it landed, or that a gesture overlapped, is dropped and the pose due again. Pure; the
/// offline tests compile this file.
/// </summary>
internal sealed class InsideSchedule
{
    /// <summary>Writer frames to wait after the pose changes before reading the drawn bodies.</summary>
    public const int RereadFrames = 2;

    /// <summary>The pose waiting to be read, and the writer frame from which it may be.</summary>
    public (InsideRead Read, long ReadAfter)? Due { get; private set; }

    /// <summary>The check under way: what it read.</summary>
    public InsideRead? Running { get; private set; }

    /// <summary>What the last check that landed read; null before one did.</summary>
    public InsideRead? Read { get; private set; }

    public bool Pending => Due != null || Running != null;

    /// <summary>
    /// This tick, with the pose <paramref name="now"/>: <paramref name="held"/> while a gesture, an import's preview or playback holds checks off,
    /// <paramref name="frames"/> the writer's frame count, <paramref name="ready"/> whether the check under way has its bodies read, and
    /// <paramref name="placeOf"/> where an actor stands now (null when it's gone).
    /// </summary>
    public InsideStep Step(InsideRead now, bool held, long frames, bool ready, Func<int, MotionTransform?> placeOf)
    {
        if (Running is { } running)
        {
            if (!running.Reads(now) || held)
                // Changed or overlapped: read again once it settles.
                Running = null;
            else if (!ready)
                return InsideStep.Wait;
            else
            {
                Running = null;
                if (running.Moved(placeOf) < 0)
                    return InsideStep.Land;
            }
        }
        if (Read is { } read && read.Reads(now) && read.Moved(placeOf) < 0)
        {
            Due = null;
            return InsideStep.Wait;
        }
        if (Due is not { } due || !due.Read.Reads(now))
        {
            Due = (now, frames + RereadFrames);
            return InsideStep.Wait;
        }
        return held || frames < due.ReadAfter ? InsideStep.Wait : InsideStep.Launch;
    }

    /// <summary>The check for <see cref="Due"/>'s pose began, reading <paramref name="read"/> (its places taken); null when it couldn't (the body isn't drawn): due again.</summary>
    public void Began(InsideRead? read)
    {
        if (read == null)
        {
            Due = Due is { } due ? (due.Read, due.ReadAfter + RereadFrames) : null;
            return;
        }
        Due = null;
        Running = read;
    }

    /// <summary>The check that <see cref="Step"/> said to land did: <paramref name="read"/> is what the hints now come from.</summary>
    public void Landed(InsideRead read) => Read = read;

    /// <summary>Forgets everything (GPose ended, the actor went).</summary>
    public void Clear() => (Due, Running, Read) = (null, null, null);
}
