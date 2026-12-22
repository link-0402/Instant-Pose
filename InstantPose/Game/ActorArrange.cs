using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>What the actor list's Arrange menu does with the picked actors.</summary>
internal enum Arrangement
{
    /// <summary>Two actors take each other's spot and yaw.</summary>
    Swap,

    /// <summary>Onto the straight line through the two furthest apart, each at the point nearest to it.</summary>
    LineUp,

    /// <summary>Onto that line in the same order, with equal gaps.</summary>
    Space,

    /// <summary>Each turns towards the middle of the group, which for two is each other.</summary>
    FaceEachOther,

    FaceCamera,

    /// <summary>Everyone takes the first one's yaw.</summary>
    SameFacing,
}

/// <summary>
/// Arranging several actors: where each one goes (<see cref="Places"/>), from its grounded spot and yaw as a group pose reads them
/// (<see cref="GroupPlaces.Origin"/>), and the moves made as one undo step (<see cref="Apply"/>). Distances and lines are level ones: every actor
/// but a swapped one keeps its own height. Yaw 0 faces +Z (<see cref="ScenePlacement"/>). No game access: the offline tests compile this file.
/// </summary>
internal static class ActorArrange
{
    /// <summary>Closer than this (metres, level) there is no direction to face or to line up along.</summary>
    private const float Near = 1e-3f;

    /// <summary>A move (metres) or a turn (radians) below this is rounding, far from the world's centre too, and moves nobody.</summary>
    private const float Unmoved = 1e-4f;

    /// <summary>Why <paramref name="count"/> actors can't be arranged so, or null.</summary>
    public static string? Refusal(Arrangement arrangement, int count) => arrangement switch
    {
        Arrangement.Swap => count == 2 ? null : "Select exactly two actors.",
        Arrangement.LineUp or Arrangement.Space => count > 2 ? null : "Select three or more actors.",
        Arrangement.FaceCamera => count > 0 ? null : "Select an actor first.",
        _ => count > 1 ? null : "Select two or more actors.",
    };

    /// <summary>
    /// Where each actor goes, in the order given, the active one first; <paramref name="camera"/> is where the camera is. An actor at the point it
    /// should face keeps its yaw, and actors all on one spot stay there.
    /// </summary>
    public static SceneOrigin[] Places(Arrangement arrangement, IReadOnlyList<SceneOrigin> now, Vector3 camera) => arrangement switch
    {
        Arrangement.Swap when now.Count == 2 => [now[1], now[0]],
        Arrangement.LineUp => OnLine(now, false),
        Arrangement.Space => OnLine(now, true),
        Arrangement.FaceEachOther when now.Count > 0 => Facing(now, now.Aggregate(Vector3.Zero, (sum, actor) => sum + actor.Position) / now.Count),
        Arrangement.FaceCamera => Facing(now, camera),
        Arrangement.SameFacing => [.. now.Select(actor => actor with { Yaw = now[0].Yaw })],
        _ => [.. now],
    };

    private static SceneOrigin[] Facing(IReadOnlyList<SceneOrigin> now, Vector3 point) =>
        [.. now.Select(actor => Level(point - actor.Position) is var to && to.Length() > Near ? actor with { Yaw = MathF.Atan2(to.X, to.Z) } : actor)];

    private static SceneOrigin[] OnLine(IReadOnlyList<SceneOrigin> now, bool evenly)
    {
        SceneOrigin[] placed = [.. now];
        var (from, along) = (Vector3.Zero, Vector3.Zero);
        for (var i = 0; i < now.Count; i++)
            for (var j = i + 1; j < now.Count; j++)
                if (Level(now[j].Position - now[i].Position) is var apart && apart.LengthSquared() > along.LengthSquared())
                    (from, along) = (now[i].Position, apart);
        if (along.Length() <= Near)
            return placed;
        // How far along the line each stands, 0 to 1: nobody is past an end, or they would be further apart.
        float[] shares = [.. now.Select(actor => Vector3.Dot(actor.Position - from, along) / along.LengthSquared())];
        var rank = 0;
        // Side by side, the order they were picked in.
        foreach (var i in Enumerable.Range(0, now.Count).OrderBy(i => shares[i]))
        {
            var share = evenly ? rank++ / (now.Count - 1f) : shares[i];
            placed[i] = now[i] with { Position = (from + along * share) with { Y = now[i].Position.Y } };
        }
        return placed;
    }

    private static Vector3 Level(Vector3 value) => value with { Y = 0 };

    /// <summary>
    /// The drawn transform that puts an actor standing as <paramref name="stand"/> at <paramref name="place"/>, or null when it is there already: lifted by
    /// its own draw offset, turned about Y alone so a tilt stays, its scale kept.
    /// </summary>
    public static ActorTransform? Drawn(GroupStand stand, SceneOrigin place)
    {
        var now = GroupPlaces.Origin(stand);
        var turn = CameraMaths.Wrap(place.Yaw - now.Yaw);
        if (Vector3.Distance(place.Position, now.Position) < Unmoved && MathF.Abs(turn) < Unmoved)
            return null;
        return stand.Drawn with
        {
            Position = place.Position with { Y = place.Position.Y + stand.DrawOffset.Y },
            Rotation = Quaternion.Normalize(ScenePlacement.Turn(turn) * stand.Drawn.Rotation),
        };
    }

    /// <summary>
    /// Moves the actors as one undo step (<see cref="PoseGestures.Joint"/>), all or none: <paramref name="set"/> puts a model transform on an actor, or
    /// refuses. One that needn't move (null) isn't touched but has the step too, and so does the <paramref name="active"/> actor (-1 for none), picked or
    /// not, so an undo right after takes the arrangement back whoever is posed. True without a step when nobody moves.
    /// </summary>
    public static bool Apply(PoseGestures gestures, PoseHistory history, ActorTransforms models, IReadOnlyList<(int ObjectIndex, ActorTransform? To)> moves,
        int active, Func<int, ActorTransform, bool> set)
    {
        if (moves.All(move => move.To == null))
            return true;
        return gestures.Joint(() =>
        {
            foreach (var (objectIndex, to) in moves)
            {
                if (to is not { } place)
                {
                    history.PushJoint(objectIndex);
                    continue;
                }
                var before = models.Get(objectIndex);
                if (!set(objectIndex, place))
                    return false;
                history.PushModel(objectIndex, before, models.Get(objectIndex));
            }
            if (active >= 0 && moves.All(move => move.ObjectIndex != active))
                history.PushJoint(active);
            return true;
        });
    }
}
