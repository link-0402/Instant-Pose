using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>The game side of <see cref="SlappyAlign"/>: GPose, the actors by object index, their freeze, model transforms, bones and undo steps.</summary>
internal interface IAlignBody
{
    bool InGPose { get; }

    /// <summary>Frames drawn so far: a read shows a move only once this went up after it.</summary>
    long Frame { get; }

    /// <summary>Why no actor may be moved now (outside GPose, another edit under way), or null.</summary>
    string? Blocked { get; }

    /// <summary>Has an open import preview kept as its own undo step first; false when something else is under way.</summary>
    bool Yield();

    /// <summary>The tracked actor at the index, or null.</summary>
    ActorId? Find(int actor);

    /// <summary>Whether the actor may be in one of Slappy's scenes: an adult human body (<see cref="SlappyPairs.Adult"/>).</summary>
    bool Allowed(int actor);

    /// <summary>Whether the actor is another player's (a GPose Together member's): it is never moved, and its freeze never changed.</summary>
    bool Locked(int actor);

    /// <summary>Whether the actor's model transform is ours to move; never a <see cref="Locked"/> one's.</summary>
    bool CanMove(int actor);

    bool IsFrozen(int actor);

    /// <summary>Freezes or frees the actor's motion; false when it didn't take.</summary>
    bool SetFrozen(int actor, bool frozen);

    /// <summary>Where the actor stands now: its override, else the game's place; null when it can't be read.</summary>
    ActorTransform? Place(int actor);

    /// <summary>The actor's model transform override, or null when it has none.</summary>
    ModelPose? Model(int actor);

    /// <summary>Sets the actor's model transform override; false when refused.</summary>
    bool Move(int actor, ActorTransform place);

    /// <summary>Puts the actor's model transform override back as <see cref="Model"/> gave it.</summary>
    void Restore(int actor, ModelPose? model);

    /// <summary>A body bone's place in the world in the last drawn frame, or null.</summary>
    Vector3? Bone(int actor, string name);

    /// <summary>One undo step on the actor, from <paramref name="before"/> to its model transform now; none when they are the same.</summary>
    void PushUndo(int actor, ModelPose? before);
}

/// <summary>
/// Lines a doer up with another actor for a Slappy &amp; Grabby action, after Slappy's own line-up (its <c>LineUp.cs</c>), but through Instant Pose's
/// model transforms, which Slappy's <c>SetPosition</c> can't get past. Both actors' motion is frozen (a locked one's is left as it is), a drawn frame is waited for, the action's two
/// points are read, the doer turns to face the way the other does (as Slappy's: paired animations are made that way), then it only moves until the
/// points meet, read again after each pass, with how much a move really does learned on the way. With the other moving, it takes the doer's facing. It ends within <see cref="Tolerance"/>, or after <see cref="MaxPasses"/> passes at the best place found
/// when that is near enough. The freeze each actor had goes back, and the whole line-up is one undo step; a stop or a failure puts the actor back
/// where it stood. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="points">
/// The doer's point and the spot on the other it should meet, for (doer, other, action), in the world in the last drawn frame (Slappy's
/// <c>Gpose.Link.AlignPoints</c>); not ok when it can't say. Must not throw.
/// </param>
/// <param name="actionName">The action's name as Slappy lists it, for the bones read when <paramref name="points"/> isn't ok.</param>
internal sealed class SlappyAlign(IAlignBody body, Func<int, int, int, (bool Ok, Vector3 From, Vector3 To)> points, Func<int, string?> actionName) : ISlappyAligner
{
    /// <summary>The passes one line-up may make: a turn, and the moves.</summary>
    public const int MaxPasses = 10;

    /// <summary>Points this near (metres) have met.</summary>
    public const float Tolerance = 0.001f;

    /// <summary>Points further apart than this (metres) at the start aren't lined up.</summary>
    public const float MaxGap = 6f;

    /// <summary>The bone Slappy lines a shaft up by.</summary>
    public const string ShaftBone = "iv_ochinko_d";

    public const string Running = "Lining up.";
    public const string Done = "Lined up.";
    public const string Stopped = "Lining up stopped.";
    public const string TooFar = "They're more than 6 m apart. Move them closer first.";
    public const string Gone = "One of the actors is gone.";
    public const string NotAllowed = "Only adult bodies can be lined up.";
    public const string CantMove = "Neither actor can be moved.";
    public const string CantRead = "Can't find the points to line up. Pick a spot both bodies have.";
    public const string KeepsMoving = "Couldn't line them up: one of them keeps moving.";
    public const string LockedMeanwhile = "Lining up stopped: the actor can't be moved any more.";
    public const string MovedMeanwhile = "Lining up stopped: the actor was moved meanwhile.";

    // The best place of a line-up that ran out of passes stays when its points were this near (Slappy's 5 cm).
    private const float NearEnough = 0.05f;
    // Facings this near are the same (Slappy's 0.1 degrees).
    private const float TurnTolerance = 0.1f * MathF.PI / 180f;
    // A move at least this large (metres) tells how much one really does.
    private const float LearnMove = 0.005f;
    // Drawn frames the points may stay unread: Slappy's (a link just made has none yet) before the bones are tried, then any.
    private const int SlappyFrames = 3;
    private const int UnreadFrames = 30;
    // Drawn frames a turn or move that doesn't show yet is waited for.
    private const int LateFrames = 3;
    // Ticks without a drawn frame before it gives up.
    private const int UndrawnTicks = 600;

    private sealed class Job
    {
        public required ActorId Doer { get; init; }
        public required ActorId Other { get; init; }
        public required int Action { get; init; }
        // Which of the two moves, and its model transform before.
        public required ActorId Mover { get; init; }
        public required ModelPose? Before { get; init; }
        // The actors frozen here, which are freed at the end.
        public List<ActorId> Frozen { get; } = [];
        // Its model transform as last set here.
        public ModelPose? Set { get; set; }
        public bool Moved { get; set; }
        // The last frame that was drawn before what is waited for.
        public long Seen { get; set; }
        public int Undrawn { get; set; }
        public int Unread { get; set; }
        public int Late { get; set; }
        // Whether the points are Slappy's or the bones', kept from the first read: the two differ by Slappy's offsets.
        public bool? Bones { get; set; }
        public int Passes { get; set; }
        public float MoveGain { get; set; } = 1;
        // The last move asked for, and the gap read before it.
        public (Vector3 Move, Vector3 Gap)? LastMove { get; set; }
        // The moving actor's point before the last pass, and how far the pass should take it.
        public (Vector3 Point, float Far)? Expected { get; set; }
        public (ActorTransform Place, float Gap)? Best { get; set; }
    }

    private Job? job;

    public bool Busy => job != null;

    public string? Status { get; private set; }

    public void Align(int doer, int other, int action)
    {
        if (job != null)
            return;
        if (doer == other)
        {
            Status = "An actor can't be lined up with itself.";
            return;
        }
        if (Refusal(doer, other) is { } refused)
        {
            Status = refused;
            return;
        }
        if (body.Find(doer) is not { } from || body.Find(other) is not { } to)
        {
            Status = Gone;
            return;
        }
        var mover = body.CanMove(doer) ? from : body.CanMove(other) ? to : (ActorId?)null;
        if (mover is not { } moves)
        {
            Status = CantMove;
            return;
        }
        job = new Job { Doer = from, Other = to, Action = action, Mover = moves, Before = body.Model(moves.ObjectIndex), Seen = body.Frame };
        foreach (var actor in new[] { from, to })
        {
            if (body.Locked(actor.ObjectIndex) || body.IsFrozen(actor.ObjectIndex))
                continue;
            if (!body.SetFrozen(actor.ObjectIndex, true))
            {
                Stop("Couldn't freeze the actors' motion.");
                return;
            }
            job.Frozen.Add(actor);
        }
        Status = Running;
    }

    public void Nudge(int actor, Vector3 move, float yaw)
    {
        if (job != null)
            return;
        Status = Refusal(actor) ?? Nudged(actor, move, yaw);
    }

    public void Cancel()
    {
        if (job != null)
            Stop(Stopped);
        else
            Status = null;
    }

    /// <summary>Once every framework tick, after the actors were read: the line-up under way, a pass on when a frame was drawn since the last.</summary>
    public void Step()
    {
        if (job is not { } now)
            return;
        // GPose's end takes its actors, their freeze and every model transform with it.
        if (!body.InGPose)
        {
            job = null;
            Status = null;
            return;
        }
        if (!There(now.Doer) || !There(now.Other))
        {
            Stop(Gone);
            return;
        }
        if (body.Blocked is { } blocked)
        {
            Stop(blocked);
            return;
        }
        if (!body.Allowed(now.Doer.ObjectIndex) || !body.Allowed(now.Other.ObjectIndex))
        {
            Stop(NotAllowed);
            return;
        }
        if (body.Locked(now.Mover.ObjectIndex))
        {
            Stop(LockedMeanwhile, back: false);
            return;
        }
        // An undo, a reset or another player's change: that place stays.
        if (now.Moved && !ActorTransforms.SameValue(body.Model(now.Mover.ObjectIndex), now.Set))
        {
            Stop(MovedMeanwhile, back: false);
            return;
        }
        if (body.Frame <= now.Seen)
        {
            if (++now.Undrawn > UndrawnTicks)
                Stop("Lining up stopped: the game draws no frames.");
            return;
        }
        now.Undrawn = 0;
        var still = now.Mover == now.Doer ? now.Other : now.Doer;
        if (Read(now) is not { } read || body.Place(now.Mover.ObjectIndex) is not { } place || body.Place(still.ObjectIndex) is not { } match)
        {
            now.Seen = body.Frame;
            if (++now.Unread > UnreadFrames)
                Stop(CantRead);
            return;
        }
        now.Unread = 0;
        Pass(now, now.Mover == now.Doer ? read.From : read.To, now.Mover == now.Doer ? read.To : read.From, place, match);
    }

    /// <summary>One pass: the moving actor, at <paramref name="place"/>, turned to face as <paramref name="match"/> does, then its <paramref name="point"/> moved onto <paramref name="spot"/>.</summary>
    private void Pass(Job now, Vector3 point, Vector3 spot, ActorTransform place, ActorTransform match)
    {
        // The last pass doesn't show yet: moving by the same gap again would overshoot.
        if (now.Expected is { } expected && expected.Far > Tolerance && Vector3.Distance(point, expected.Point) < expected.Far * 0.1f && now.Late < LateFrames)
        {
            now.Late++;
            now.Seen = body.Frame;
            return;
        }
        now.Late = 0;
        var gap = spot - point;
        var length = gap.Length();
        if (now.Passes == 0)
        {
            if (length > MaxGap)
            {
                Stop(TooFar);
                return;
            }
            // Turned once, first: a turn moves the point too, and the transform takes the whole of it.
            if (Facing(match) is { } to && Facing(place) is { } from && MathF.IEEERemainder(to - from, MathF.Tau) is var turn && MathF.Abs(turn) > TurnTolerance)
            {
                Write(now, point, 2 * Level(point - place.Position).Length() * MathF.Abs(MathF.Sin(turn / 2)), Turned(place, turn));
                return;
            }
        }
        if (length <= Tolerance)
        {
            Finish(now, Done);
            return;
        }
        if (now.LastMove != null && (now.Best is not { } best || length < best.Gap))
            now.Best = (place, length);
        if (now.Passes >= MaxPasses)
        {
            if (now.Best is { } kept && kept.Gap <= NearEnough && body.Move(now.Mover.ObjectIndex, kept.Place))
                Finish(now, $"Lined up to within {MathF.Ceiling(kept.Gap * 1000):0} mm.");
            else
                Stop(KeepsMoving);
            return;
        }

        if (now.LastMove is { } moved && moved.Move.Length() > LearnMove)
            now.MoveGain = Gain(Vector3.Dot(moved.Gap - gap, moved.Move) / moved.Move.LengthSquared(), now.MoveGain);
        var move = gap / now.MoveGain;
        now.LastMove = (move, gap);
        Write(now, point, move.Length(), place with { Position = place.Position + move });
    }

    private void Write(Job now, Vector3 point, float far, ActorTransform place)
    {
        if (!body.Move(now.Mover.ObjectIndex, place))
        {
            Stop("Couldn't move the actor.");
            return;
        }
        now.Set = body.Model(now.Mover.ObjectIndex);
        now.Moved = true;
        now.Passes++;
        now.Expected = (point, far);
        now.Seen = body.Frame;
    }

    /// <summary>The two points: Slappy's, else, when it has had its frames, the bones of a pussy or anus action.</summary>
    private (Vector3 From, Vector3 To)? Read(Job now)
    {
        if (now.Bones != true)
        {
            var (ok, from, to) = points(now.Doer.ObjectIndex, now.Other.ObjectIndex, now.Action);
            if (ok && Finite(from) && Finite(to))
            {
                now.Bones = false;
                return (from, to);
            }
        }
        if (now.Bones == false || now.Unread < SlappyFrames || Hole(actionName(now.Action)) is not { } hole)
            return null;
        if (body.Bone(now.Doer.ObjectIndex, ShaftBone) is not { } shaft || body.Bone(now.Other.ObjectIndex, hole) is not { } spot || !Finite(shaft) || !Finite(spot))
            return null;
        now.Bones = true;
        return (shaft, spot);
    }

    /// <summary>The bone of the spot an action's name says ("Vagina" is the older pair list's name), or null for the actions only Slappy can place.</summary>
    internal static string? Hole(string? action) => action?.ToLowerInvariant() switch
    {
        "pussy" or "vagina" => "iv_omanko",
        "anus" => "iv_koumon",
        _ => null,
    };

    private string Nudged(int actor, Vector3 move, float yaw)
    {
        if (!body.CanMove(actor) || body.Place(actor) is not { } place)
            return "That actor can't be moved.";
        if (move == Vector3.Zero && yaw == 0)
            return "Nothing to move.";
        var before = body.Model(actor);
        // The world's axes for an actor that faces nowhere.
        var facing = Facing(place) ?? 0;
        var moved = Turned(place, yaw) with { Position = place.Position + Vector3.Transform(move, Quaternion.CreateFromAxisAngle(Vector3.UnitY, facing)) };
        if (!body.Move(actor, moved))
            return "Couldn't move the actor.";
        body.PushUndo(actor, before);
        return "Nudged.";
    }

    /// <summary>Why the actors can't be moved for a Slappy scene now, or null with an import's preview kept first.</summary>
    private string? Refusal(params ReadOnlySpan<int> actors)
    {
        if (body.Blocked is { } blocked)
            return blocked;
        foreach (var actor in actors)
        {
            if (body.Find(actor) == null)
                return Gone;
            if (!body.Allowed(actor))
                return NotAllowed;
        }
        return body.Yield() ? null : "Finish the current edit first.";
    }

    private void Finish(Job now, string status)
    {
        body.PushUndo(now.Mover.ObjectIndex, now.Before);
        End(now, status);
    }

    /// <summary>Ends the line-up short; with <paramref name="back"/> the actor goes back where it stood.</summary>
    private void Stop(string status, bool back = true)
    {
        var now = job!;
        if (back && now.Moved && There(now.Mover) && !body.Locked(now.Mover.ObjectIndex))
            body.Restore(now.Mover.ObjectIndex, now.Before);
        End(now, status);
    }

    private void End(Job now, string status)
    {
        job = null;
        foreach (var actor in now.Frozen)
            if (There(actor) && !body.Locked(actor.ObjectIndex) && body.IsFrozen(actor.ObjectIndex))
                body.SetFrozen(actor.ObjectIndex, false);
        Status = status;
    }

    private bool There(ActorId actor) => body.Find(actor.ObjectIndex) == actor;

    /// <summary>Which way an actor there faces, about the world's Y (0 is +Z); null when its own turn has it facing straight up or down.</summary>
    private static float? Facing(ActorTransform place)
    {
        var forward = Level(Vector3.Transform(Vector3.UnitZ, place.Rotation));
        return forward.Length() > 1e-3f ? MathF.Atan2(forward.X, forward.Y) : null;
    }

    private static ActorTransform Turned(ActorTransform place, float yaw) =>
        place with { Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw) * place.Rotation) };

    // A gain outside these comes from noise or from an actor something else moves (Slappy's own limits).
    private static float Gain(float measured, float before) => measured is > 0.2f and < 5f ? measured : before;

    private static Vector2 Level(Vector3 way) => new(way.X, way.Z);

    private static bool Finite(Vector3 point) => float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z);
}
