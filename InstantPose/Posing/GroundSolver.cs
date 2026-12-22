using System.Numerics;

namespace InstantPose.Posing;

/// <summary>A spot on a surface and the surface's normal there, in the world: a normal pointing down is an underside's.</summary>
internal readonly record struct FloorHit(Vector3 Point, Vector3 Normal);

/// <summary>The world's floor as <see cref="GroundSolver"/> asks for it (the game side is <c>Game/FloorRay.cs</c>).</summary>
internal interface IFloor
{
    /// <summary>The first surface straight down from <paramref name="from"/> (world), within <paramref name="length"/> metres; null for none.</summary>
    FloorHit? Under(Vector3 from, float length);
}

/// <summary>
/// What a solve needs besides the pose: the actor's model space to the world (<c>PoseGizmo.World</c>), the floor, how high its shoes lift it in
/// world metres (<see cref="GroundSolver.HeelHeight"/>), the bones that are locked, whether a foot lifted on purpose comes down too, and whether
/// the hips go onto the surface under them first. <paramref name="Drawn"/> and <paramref name="Written"/> are the same frame's pose as the game
/// draws it and as the writer left it (model space): what Customize+ adds between the two, in place, turn and scale, is kept.
/// </summary>
internal sealed record GroundRequest(Matrix4x4 World, IFloor Floor, float Heels = 0, Func<int, bool>? Locked = null, bool BothFeet = false, bool Sit = false,
    MotionTransform[]? Drawn = null, MotionTransform[]? Written = null);

/// <summary>What became of a foot.</summary>
internal enum GroundFootState : byte
{
    /// <summary>Put on the floor, or as near as its leg reaches (<see cref="GroundFoot.After"/>).</summary>
    Placed,
    /// <summary>Lifted on purpose (<see cref="GroundSolver.LiftedMetres"/>): it goes along with the hips as posed.</summary>
    Lifted,
    /// <summary>Its leg or foot is locked: it goes along with the hips as posed.</summary>
    Locked,
    /// <summary>Sitting, the floor is out of its reach: it hangs as posed.</summary>
    Hanging,
}

/// <summary>A foot's sole over the floor under it before and after, in world metres along the world's up: below 0 it is in the floor.</summary>
internal readonly record struct GroundFoot(string Bone, GroundFootState State, float Before, float After);

/// <summary>
/// A solve's outcome: the new pose (null when it changes nothing), what it did or why it didn't, whether that was a refusal, each foot, and
/// how far the hips moved up in world metres.
/// </summary>
internal sealed record GroundResult(MotionTransform[]? Pose, string Message, bool Refused, GroundFoot[] Feet, float Hips);

/// <summary>
/// Feet to ground and Sit on surface: one pose with its soles put on the world's floor. The floor under a heel or ball is, of all the surfaces
/// over and under it with room for a foot (<see cref="Surfaces"/>), the one nearest the sole's height once the hips are on their seat. The
/// hips move straight up or down so both legs reach (<see cref="HipSolver"/>, the upper body going along as it leans), the legs bend to their
/// feet (<see cref="PinSolver"/>) and each foot turns onto the slope, its toes flat. The poses are model space and the floor is the world's:
/// heights and distances are taken in the world, turns and solves in model space, so an actor scaled, turned or tilted stands as well. A foot's
/// sole is the rest pose's floor (model Y 0), lower by the shoes' heels. The sole and the rule that levels a foot tipped up to
/// <see cref="FlatDegrees"/> and lets one tipped further keep its angle follow Instant Edit's
/// <c>Services/Animations/Motion/PinPlanting.cs</c> (<c>Sole</c>, <c>OnFloor</c>). Pure; the offline tests compile this file.
/// </summary>
internal static class GroundSolver
{
    /// <summary>Up to this tilt from flat, in degrees, a foot is levelled onto the floor; one tipped further (a kneel, tiptoes) keeps its angle.</summary>
    public const float FlatDegrees = 30;
    /// <summary>The steepest floor a foot turns onto, in degrees; on a steeper one it keeps to this.</summary>
    public const float SlopeDegrees = 35;
    /// <summary>A foot this far over the other one, in metres, is lifted on purpose.</summary>
    public const float LiftedMetres = .25f;
    /// <summary>A sole within this of the floor, in metres, counts as on it.</summary>
    public const float Reached = .01f;

    // The floor is looked for from this far over a sole (an actor sunk into the ground) to this far under it, in metres, and a seat from this
    // far over the thighs' underside.
    private const float Above = 2, Below = 3, SeatAbove = .5f;
    // The most surfaces looked at under one spot, and how far under one the look goes on, in metres.
    private const int MostSurfaces = 8;
    private const float Past = .01f;
    // The least room over a surface for a foot to stand on it, in metres: under a step, or inside a seat's or a floor's thickness, there is less.
    private const float Room = .25f;
    // How far an ankle and a toe joint lie over the floor when the foot rests on its instep, in metres before the actor's scale. An estimate.
    private const float InstepMetres = .03f;
    // The heel's and the ball's floor are one surface when either lies this near the other's plane, in metres; else a step.
    private const float OneSurface = .02f;
    // A foot this far over the pose's lower one, in metres, has no say in where the hips go beyond its leg's reach.
    private const float ShareMetres = .1f;
    // The sole behind the ankle and before the ball, as shares of the ankle to the ball: about a foot's proportions.
    private const float HeelBehind = .35f, ToeAhead = .5f;
    // The flesh under a hip joint when sitting, as a share of the thigh's length: about 8 cm on a Miqo'te. An estimate, no body is measured.
    private const float SeatShare = .22f;
    // Sitting, a leg this much short of the floor, in metres, hangs instead of stretching for it.
    private const float HangMetres = .05f;
    // The most a draw offset is taken for shoes, in metres; past it the actor was lifted for another reason.
    private const float MostHeels = .4f;
    private const float Rad = MathF.PI / 180;

    /// <summary>
    /// How high the actor's shoes lift it, in world metres, from its draw offset: Simple Heels raises it by as much as the soles lie under the
    /// model's floor. 0 for an offset that isn't shoes': downwards, sideways (a seat's) or higher than any heel.
    /// </summary>
    public static float HeelHeight(Vector3 drawOffset) =>
        drawOffset.Y is > 0 and <= MostHeels && MathF.Abs(drawOffset.X) < 1e-3f && MathF.Abs(drawOffset.Z) < 1e-3f ? drawOffset.Y : 0;

    /// <summary>The actor's model space and the world.</summary>
    private readonly record struct Space(Matrix4x4 World, Matrix4x4 Back)
    {
        /// <summary>A metre up in the world, in model space.</summary>
        public Vector3 Up => Vector3.TransformNormal(Vector3.UnitY, Back);

        public Vector3 Point(Vector3 model) => Vector3.Transform(model, World);

        public Vector3 Way(Vector3 model) => Vector3.TransformNormal(model, World);

        /// <summary>A plane's world normal in model space: it stays square to the plane under an uneven scale.</summary>
        public Vector3 Normal(Vector3 world) => Vector3.Normalize(Vector3.TransformNormal(world, Matrix4x4.Transpose(World)));
    }

    /// <summary>One leg: its bones, its sole in the foot's and the toes' own space, and where it goes.</summary>
    private sealed class Leg
    {
        public required string Side;
        public required int Foot, Toe;
        public required PinChain Chain;
        public required LimbRest Rest;
        // The sole in the foot's own space: its way up, and the points behind the ankle and under it.
        public Vector3 Up, Heel, Ankle;
        // In the toes' own space (the foot's when the skeleton has no toe bone): the way up, and the points under the ball and the toes' tip.
        public Vector3 ToeUp, Ball, Tip;
        // The toe bone from the ankle, in the foot's own space.
        public Vector3 ToArm;
        // How far the drawn ankle lies from the written one (Customize+), model space, and how much further the foot and the toes are turned, each
        // in its own space. Every other turn here is a drawn one.
        public Vector3 Drawn;
        public Quaternion DrawnTurn, DrawnToeTurn;
        // The pose's own turns of the foot and the toes.
        public Quaternion Own, OwnToes;
        // Where the foot goes up or down from, written, model space: the pose's ankle, slid forward for a leg that can't fold as tight as it sits.
        public Vector3 From;
        // Resting on its instep, sole up: the joints' height over the floor stands in for the sole, downwards in model space.
        public bool Instep;
        public Vector3 Down;
        public bool Locked, ToeLocked, Lifted, Hanging;
        public FloorHit Floor;
        public Quaternion Turn, ToeTurn;
        // How far up the foot goes, in world metres.
        public float Raise;
        // The pose's own lowest point of the sole, world height, and its height over the floor.
        public float Lowest, Before;

        public bool Placed => !Locked && !Lifted && !Hanging;

        /// <summary>
        /// What touches the floor, from the ankle in model space, the foot and toes turned so: behind the ankle, the ball and the toes' tip on the
        /// sole; under the ankle and the toe joint on the instep.
        /// </summary>
        public Vector3[] Points(Quaternion turn, Quaternion toeTurn)
        {
            var joint = Vector3.Transform(ToArm, turn);
            return Instep ? [Down, joint + Down] : [Vector3.Transform(Heel, turn), joint + Vector3.Transform(Ball, toeTurn), joint + Vector3.Transform(Tip, toeTurn)];
        }
    }

    /// <summary>
    /// <paramref name="pose"/> (model space, the body's part) with its feet put on the floor, after its hips are put on the surface under them when
    /// <paramref name="ask"/> sits. Changes nothing, saying why, with no floor under either foot, no surface to sit on, or everything locked.
    /// </summary>
    public static GroundResult Solve(SkeletonDescription skeleton, MotionTransform[] pose, GroundRequest ask)
    {
        var index = MotionMath.Index(skeleton);
        if (!Matrix4x4.Invert(ask.World, out var back))
            return Refuse("The actor's scale is invalid.");
        var space = new Space(ask.World, back);
        if (!index.TryGetValue(PinChains.Hips, out var hips))
            return Refuse("This skeleton has no hips.");
        var rest = MotionMath.ModelSpace(skeleton, skeleton.Bones.Select(bone => MotionTransform.From(bone.Reference)).ToArray());
        var legs = new List<Leg>();
        foreach (var (side, foot) in new[] { ("left", PinChains.FootL), ("right", PinChains.FootR) })
            if (Find(skeleton, index, rest, pose, ask, space, side, foot) is { } leg)
                legs.Add(leg);
        if (legs.Count < 2)
            return Refuse("This skeleton has no legs to place.");
        var carried = HipSolver.Carried(skeleton);
        var hipsLocked = ask.Locked?.Invoke(hips) == true || carried >= 0 && ask.Locked?.Invoke(carried) == true;
        if (ask.Sit && hipsLocked)
            return Refuse("The hips are locked.");
        if (hipsLocked && legs.All(leg => leg.Locked))
            return Refuse("The hips and legs are locked.");

        // Where the seat puts the hips.
        var move = 0f;
        if (ask.Sit)
        {
            if (Seat(space, pose, hips, legs, ask) is not { } found)
                return Refuse("No surface found under the hips.");
            move = found;
        }

        // The floor under each foot; one over nothing takes the other's height.
        foreach (var leg in legs)
            leg.Lowest = leg.Points(leg.Own, leg.OwnToes).Min(point => space.Point(leg.From + leg.Drawn + point).Y);
        var floors = legs.Select(leg => Floor(space, leg, ask.Floor, move)).ToArray();
        if (floors.All(floor => floor == null))
            return Refuse("No floor found under the feet.");
        for (var i = 0; i < 2; i++)
            legs[i].Floor = floors[i] ?? floors[1 - i]!.Value with { Normal = Vector3.UnitY };
        foreach (var leg in legs)
        {
            leg.Before = -Raise(space, leg.From, leg, leg.Own, leg.OwnToes);
            Aim(skeleton, space, leg);
        }
        // Lifted on purpose: well over the other foot, and not only because its own floor is higher (a foot already up on a step).
        if (!ask.BothFeet)
            for (var i = 0; i < 2; i++)
                legs[i].Lifted = legs[i].Lowest - legs[1 - i].Lowest > LiftedMetres && legs[i].Before - legs[1 - i].Before > LiftedMetres;

        if (!ask.Sit && !hipsLocked)
            move = HipMove(space, pose, legs);

        var local = MotionMath.LocalSpace(skeleton, pose);
        var model = (MotionTransform[])pose.Clone();
        var touched = new HashSet<int>();
        if (MathF.Abs(move) > 1e-5f)
        {
            HipSolver.Solve(skeleton, local, model, hips, pose[hips].Position + space.Up * move, [], pose);
            touched.Add(hips);
            if (carried >= 0)
                touched.Add(carried);
        }
        var facing = Vector3.Transform(Vector3.Transform(Vector3.UnitZ, Quaternion.Inverse(Quaternion.Normalize(rest[hips].Rotation))), Quaternion.Normalize(pose[hips].Rotation));
        foreach (var leg in legs.Where(leg => leg.Placed))
        {
            if (ask.Sit && Slide(space, pose, model[leg.Chain.Root].Position, facing, leg) is var slide && slide != Vector3.Zero)
            {
                leg.From += slide;
                leg.Floor = Floor(space, leg, ask.Floor, move) ?? leg.Floor;
                Aim(skeleton, space, leg);
            }
            var target = leg.From + space.Up * leg.Raise;
            var reach = PinSolver.SoftReach(model, leg.Chain);
            if (ask.Sit && space.Way(target - model[leg.Chain.Root].Position) is var away &&
                away.Length() * (1 - reach / Vector3.Distance(target, model[leg.Chain.Root].Position)) > HangMetres)
            {
                leg.Hanging = true;
                continue;
            }
            PinSolver.Reach(skeleton, local, model, leg.Chain, target, leg.Rest);
            PinSolver.HoldTurn(skeleton, local, model, leg.Foot, leg.Turn * Quaternion.Inverse(leg.DrawnTurn));
            touched.UnionWith([.. leg.Chain.Bones, leg.Foot]);
            if (leg.Toe < 0 || leg.ToeLocked)
                continue;
            PinSolver.HoldTurn(skeleton, local, model, leg.Toe, leg.ToeTurn * Quaternion.Inverse(leg.DrawnToeTurn));
            touched.Add(leg.Toe);
        }

        var feet = legs.Select(leg => new GroundFoot(skeleton.Bones[leg.Foot].Name,
            leg.Locked ? GroundFootState.Locked : leg.Lifted ? GroundFootState.Lifted : leg.Hanging ? GroundFootState.Hanging : GroundFootState.Placed,
            leg.Before, -Raise(space, model[leg.Foot].Position, leg, Quaternion.Normalize(model[leg.Foot].Rotation * leg.DrawnTurn),
                Quaternion.Normalize(model[leg.Toe < 0 ? leg.Foot : leg.Toe].Rotation * leg.DrawnToeTurn)))).ToArray();
        var changed = Changed(skeleton, pose, model, touched);
        return changed == null
            ? new GroundResult(null, Describe(legs, feet, "Nothing to change"), false, feet, 0)
            : new GroundResult(changed, Describe(legs, feet, ask.Sit ? "Sitting" : "Feet placed"), false, feet, move);

        GroundResult Refuse(string why) => new(null, why, true, [], 0);
    }

    /// <summary>The leg ending in <paramref name="foot"/> with its sole; null when the skeleton lacks it.</summary>
    private static Leg? Find(SkeletonDescription skeleton, Dictionary<string, int> index, MotionTransform[] rest, MotionTransform[] pose, GroundRequest ask, Space space,
        string side, string foot)
    {
        if (!index.TryGetValue(foot, out var ankle))
            return null;
        var chain = PinChains.Chain(skeleton, index, new PinSpec(foot));
        if (chain.Shape != PinChainShape.Limb)
            return null;
        var toe = index.TryGetValue("j_asi_e" + foot[^2..], out var found) && PinChains.IsBelow(skeleton, found, ankle) ? found : -1;
        var tip = toe < 0 ? ankle : toe;
        // The rest pose stands on model Y 0, its shoes' soles lower by the heels.
        var ground = -ask.Heels / MathF.Max(1e-3f, space.Way(Vector3.UnitY).Length());
        var (under, ball) = (rest[ankle].Position with { Y = ground }, rest[tip].Position with { Y = ground });
        // As the game draws it and as the writer left it: the pose itself without the two.
        var (drawn, written) = ask is { Drawn: { } d, Written: { } w } && d.Length == pose.Length && w.Length == pose.Length ? (d, w) : (pose, pose);
        var own = Turned(pose[ankle].Rotation * More(ankle));
        var level = space.Normal(Vector3.UnitY);
        bool Locked(int bone) => ask.Locked?.Invoke(bone) == true;
        static Quaternion Turned(Quaternion turn) => Quaternion.Normalize(turn);
        Quaternion More(int bone) => Turned(Quaternion.Inverse(Turned(written[bone].Rotation)) * Turned(drawn[bone].Rotation));
        // A foot scaled in the pose, or by Customize+, has its sole that much further from its bone.
        Vector3 Own(int bone, Vector3 point) => Vector3.Transform(point - rest[bone].Position, Quaternion.Inverse(Quaternion.Normalize(rest[bone].Rotation))) * drawn[bone].Scale;
        Vector3 Way(int bone) => Vector3.Normalize(Vector3.Transform(Vector3.UnitY, Quaternion.Inverse(Quaternion.Normalize(rest[bone].Rotation))));
        return new Leg
        {
            Side = side,
            Foot = ankle,
            Toe = toe,
            Chain = chain,
            Rest = PinSolver.Rest(skeleton, index, chain),
            Up = Way(ankle),
            Heel = Own(ankle, under - (ball - under) * HeelBehind),
            Ankle = Own(ankle, under),
            ToeUp = Way(tip),
            Ball = Own(tip, ball),
            Tip = Own(tip, ball + (ball - under) * ToeAhead),
            ToArm = Vector3.Transform(drawn[tip].Position - drawn[ankle].Position, Quaternion.Inverse(Turned(drawn[ankle].Rotation))),
            Drawn = DrawnOff(ask, ankle),
            DrawnTurn = More(ankle),
            DrawnToeTurn = More(tip),
            Own = own,
            OwnToes = Turned(pose[tip].Rotation * More(tip)),
            From = pose[ankle].Position,
            Instep = Tilt(own, Way(ankle), level) > 90,
            Down = Vector3.Normalize(space.Up) * -InstepMetres,
            Locked = Locked(ankle) || chain.Bones.Any(Locked),
            ToeLocked = toe >= 0 && Locked(toe),
        };
    }

    /// <summary>How far from where the writer left it the game draws a bone (Customize+), in model space; none without both poses.</summary>
    private static Vector3 DrawnOff(GroundRequest ask, int bone) =>
        ask is { Drawn: { } drawn, Written: { } written } && drawn.Length == written.Length && drawn[bone].Position - written[bone].Position is var off &&
        float.IsFinite(off.LengthSquared()) ? off : Vector3.Zero;

    /// <summary>How far up the hips go for the first surface under them to carry the thighs, in world metres; null without one.</summary>
    private static float? Seat(Space space, MotionTransform[] pose, int hips, List<Leg> legs, GroundRequest ask)
    {
        var under = legs.Min(leg =>
        {
            var (root, knee) = (pose[leg.Chain.Root].Position, pose[leg.Chain.Mid].Position);
            return space.Point(root + DrawnOff(ask, leg.Chain.Root)).Y - space.Way(knee - root).Length() * SeatShare;
        });
        var at = space.Point(pose[hips].Position + DrawnOff(ask, hips));
        return Surfaces(ask.Floor, at, under + SeatAbove, under - Below) is [var seat, ..] ? seat.Point.Y - under : null;
    }

    /// <summary>
    /// The floor under a foot as the pose has it, levelled when it will be: under the ankle and under the ball the surface nearest the sole's height,
    /// <paramref name="move"/> up with the hips on their seat, or as it stands when they go down: what an actor stands on stays under its feet, whatever
    /// lies below. The two as one surface, or the higher of them at a step.
    /// </summary>
    private static FloorHit? Floor(Space space, Leg leg, IFloor floor, float move)
    {
        var level = space.Normal(Vector3.UnitY);
        var turn = Tilt(leg.Own, leg.Up, level) <= FlatDegrees ? Level(leg.Own, leg.Up, level) : leg.Own;
        var ankle = space.Point(leg.From + leg.Drawn);
        var ball = leg.Points(turn, Quaternion.Normalize(turn * Quaternion.Inverse(leg.Own) * leg.OwnToes))[1];
        var sole = leg.Lowest + MathF.Max(0, move);
        var (a, b) = (Nearest(ankle + space.Way(leg.Instep ? leg.Down : Vector3.Transform(leg.Ankle, turn))), Nearest(ankle + space.Way(ball)));
        if (a is not { } h || b is not { } t)
            return a ?? b;
        var along = t.Point - h.Point;
        if (along.Length() < 1e-3f)
            return h;
        if (MathF.Min(MathF.Abs(Vector3.Dot(along, h.Normal)), MathF.Abs(Vector3.Dot(along, t.Normal))) > OneSurface)
            return h.Point.Y >= t.Point.Y ? h : t;
        along = Vector3.Normalize(along);
        var normal = h.Normal + t.Normal;
        normal -= Vector3.Dot(normal, along) * along;
        return h with { Normal = Upright(normal) };

        FloorHit? Nearest(Vector3 spot) => Surfaces(floor, spot, sole + Above, sole - Below) is { Count: > 0 } found
            ? found.MinBy(hit => MathF.Abs(hit.Point.Y - sole)) : null;
    }

    /// <summary>
    /// The surfaces a foot or a seat can rest on at <paramref name="spot"/> between two world heights, from the top down: not an underside (its normal
    /// points down), nor one with less than <see cref="Room"/> to whatever is over it.
    /// </summary>
    private static List<FloorHit> Surfaces(IFloor floor, Vector3 spot, float top, float bottom)
    {
        var found = new List<FloorHit>();
        var over = float.PositiveInfinity;
        for (var i = 0; i < MostSurfaces && top > bottom && floor.Under(spot with { Y = top }, top - bottom) is { } hit && float.IsFinite(hit.Point.Y); i++)
        {
            if (!(hit.Normal.Y < 0) && over - hit.Point.Y >= Room)
                found.Add(hit with { Normal = Upright(hit.Normal) });
            over = hit.Point.Y;
            top = MathF.Min(top, over) - Past;
        }
        return found;
    }

    /// <summary>
    /// How far forward, as the hips face, a sitting leg's foot goes along the floor (model space) for the leg to reach it: none unless it lies nearer
    /// the hip joint than the knee folds, as when standing legs come to sit on the ground.
    /// </summary>
    private static Vector3 Slide(Space space, MotionTransform[] pose, Vector3 root, Vector3 facing, Leg leg)
    {
        var way = space.Way(facing) with { Y = 0 };
        if (way.Length() < 1e-3f * space.Way(facing).Length())
            return Vector3.Zero;
        var forward = Vector3.TransformNormal(Vector3.Normalize(way), space.Back);
        var line = leg.From + space.Up * leg.Raise - root;
        var near = Near(pose, leg);
        var missing = near * near - line.LengthSquared();
        if (missing <= 0)
            return Vector3.Zero;
        var (square, along) = (forward.LengthSquared(), Vector3.Dot(line, forward));
        return forward * ((MathF.Sqrt(along * along + square * missing) - along) / square);
    }

    /// <summary>A floor's normal as a unit pointing up; straight up for a wall's or one that can't be read.</summary>
    private static Vector3 Upright(Vector3 normal)
    {
        if (!(normal.Length() is var length and > 1e-6f) || !float.IsFinite(length))
            return Vector3.UnitY;
        normal /= length;
        return normal.Y < .35f ? Vector3.UnitY : normal;
    }

    /// <summary>How the foot and its toes turn onto its floor, and how far up that puts the foot.</summary>
    private static void Aim(SkeletonDescription skeleton, Space space, Leg leg)
    {
        var own = leg.Own;
        // The floor's normal, no further from up than a foot turns.
        var slope = MathF.Acos(Math.Clamp(leg.Floor.Normal.Y, -1, 1)) / Rad;
        var normal = space.Normal(slope <= SlopeDegrees ? leg.Floor.Normal
            : Vector3.Transform(Vector3.UnitY, MotionMath.Pow(PinSolver.Between(Vector3.UnitY, leg.Floor.Normal), SlopeDegrees / slope)));
        // Near flat to the slope counts too, so a foot already standing on one stays level on it.
        var flat = Tilt(own, leg.Up, normal) <= FlatDegrees || Tilt(own, leg.Up, space.Normal(Vector3.UnitY)) <= FlatDegrees;
        leg.Turn = flat ? Level(own, leg.Up, normal) : own;
        var along = Quaternion.Normalize(leg.Turn * Quaternion.Inverse(own) * leg.OwnToes);
        leg.ToeTurn = along;
        if (leg.Toe >= 0 && !leg.ToeLocked && !leg.Instep && JointLimits.For(skeleton, leg.Toe) is { } limit)
        {
            // The toes lie flat, as far as they bend.
            var level = Level(along, leg.ToeUp, normal);
            var angles = JointLimits.Angles(skeleton.Bones[leg.Toe].Reference.Rotation,
                Quaternion.Normalize(leg.DrawnTurn * Quaternion.Inverse(leg.Turn) * level * Quaternion.Inverse(leg.DrawnToeTurn)));
            if (JointLimits.Excess(limit, angles, Vector3.Zero) <= 0)
                leg.ToeTurn = level;
        }
        // A locked leg keeps its turns: only the hips bring its foot down.
        leg.Raise = leg.Locked ? -leg.Before : Raise(space, leg.From, leg, leg.Turn, leg.ToeTurn);
    }

    /// <summary>How far up in the world, in metres, the foot at <paramref name="ankle"/> (model space, as written) and turned so goes for its sole to rest on its floor.</summary>
    private static float Raise(Space space, Vector3 ankle, Leg leg, Quaternion turn, Quaternion toeTurn)
    {
        var at = space.Point(ankle + leg.Drawn);
        var (floor, normal) = leg.Floor;
        return leg.Points(turn, toeTurn).Max(point =>
        {
            var sole = at + space.Way(point);
            return floor.Y - (normal.X * (sole.X - floor.X) + normal.Z * (sole.Z - floor.Z)) / normal.Y - sole.Y;
        });
    }

    /// <summary>
    /// How far up the hips go, in world metres: with the feet, sharing between two that stand at the pose's one height (steps), by the lower alone
    /// where the pose has the other one up; then as little further as brings both feet within their legs' reach. When no height does (a ledge),
    /// the foot on the higher floor stands and the other stretches down. A locked leg's foot takes the hips along, as nothing else moves it.
    /// </summary>
    private static float HipMove(Space space, MotionTransform[] pose, List<Leg> legs)
    {
        if (legs.Where(leg => leg is { Locked: true, Lifted: false }).ToArray() is { Length: > 0 } held)
            return held.Average(leg => leg.Raise);
        var standing = legs.Where(leg => leg.Placed).ToArray();
        // Every leg is locked or lifted: a lifted foot is over another that stands, so only a locked one is left, handled above.
        if (standing.Length == 0)
            return 0;
        var lowest = standing.Min(leg => leg.Lowest);
        var weights = standing.Select(leg => Math.Clamp(1 - (leg.Lowest - lowest) / ShareMetres, 0, 1)).ToArray();
        var move = standing.Zip(weights, (leg, weight) => leg.Raise * weight).Sum() / weights.Sum();
        var ranges = standing.Select(leg => Range(space, pose, leg, move)).ToArray();
        var (least, most) = (ranges.Max(range => range.Least), ranges.Min(range => range.Most));
        if (least > most)
        {
            var upper = standing[0].Floor.Point.Y >= standing[^1].Floor.Point.Y ? 0 : standing.Length - 1;
            move = standing[upper].Raise;
            (least, most) = Range(space, pose, standing[upper], move);
        }
        return MathF.Max(least, MathF.Min(most, move));
    }

    /// <summary>
    /// The hip moves, in world metres up, with which the leg reaches its foot's place exactly: neither stretched past its soft reach nor folded past
    /// the knee's. A hip joint that <paramref name="move"/> puts under the foot (sitting on the ground) is bound by the stretch alone.
    /// </summary>
    private static (float Least, float Most) Range(Space space, MotionTransform[] pose, Leg leg, float move)
    {
        var (root, end) = (pose[leg.Chain.Root].Position, pose[leg.Foot].Position);
        var (far, near) = (PinSolver.SoftReach(pose, leg.Chain), Near(pose, leg));
        var metre = space.Up.Length();
        var up = space.Up / metre;
        var line = end + space.Up * leg.Raise - root;
        var height = Vector3.Dot(line, up);
        var aside = MathF.Max(0, line.LengthSquared() - height * height);
        float Rise(float reach) => MathF.Sqrt(MathF.Max(0, reach * reach - aside));
        return ((height > move * metre ? height - Rise(far) : height + Rise(near)) / metre, (height + Rise(far)) / metre);
    }

    /// <summary>How near its hip joint the leg brings its foot exactly: where its knee is folded as far as it goes, or the pose's own if that is nearer.</summary>
    private static float Near(MotionTransform[] pose, Leg leg)
    {
        var (root, knee, end) = (pose[leg.Chain.Root].Position, pose[leg.Chain.Mid].Position, pose[leg.Foot].Position);
        var (l1, l2) = (Vector3.Distance(root, knee), Vector3.Distance(knee, end));
        return MathF.Min(Vector3.Distance(root, end), PinSolver.Folded(l1, l2) + PinSolver.SoftZone * (l1 + l2));
    }

    /// <summary><paramref name="turn"/> turned the short way until <paramref name="up"/> (the bone's own space) points along <paramref name="normal"/>; its heading stays.</summary>
    private static Quaternion Level(Quaternion turn, Vector3 up, Vector3 normal) =>
        Quaternion.Normalize(PinSolver.Between(Vector3.Transform(up, turn), normal) * turn);

    private static float Tilt(Quaternion turn, Vector3 up, Vector3 normal) =>
        MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(Vector3.Transform(up, turn)), normal), -1, 1)) / Rad;

    /// <summary>
    /// <paramref name="pose"/> with the <paramref name="touched"/> bones and those below them from <paramref name="model"/>, every other bone bit for
    /// bit its own; null when nothing moved by half a millimetre or turned by a fifth of a degree.
    /// </summary>
    private static MotionTransform[]? Changed(SkeletonDescription skeleton, MotionTransform[] pose, MotionTransform[] model, HashSet<int> touched)
    {
        var target = (MotionTransform[])pose.Clone();
        var replaced = new bool[pose.Length];
        var moved = false;
        for (var b = 0; b < pose.Length; b++)
        {
            var parent = skeleton.Bones[b].Parent;
            if (!touched.Contains(b) && !(parent >= 0 && replaced[parent]))
                continue;
            replaced[b] = true;
            // The solvers never scale.
            target[b] = model[b] with { Scale = pose[b].Scale };
            var turn = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(model[b].Rotation), Quaternion.Normalize(pose[b].Rotation)));
            moved |= Vector3.Distance(model[b].Position, pose[b].Position) > 5e-4f || turn < MathF.Cos(.1f * Rad);
        }
        return moved ? target : null;
    }

    /// <summary>What the solve did, foot by foot.</summary>
    private static string Describe(List<Leg> legs, GroundFoot[] feet, string done)
    {
        static string Cm(float metres) => $"{MathF.Abs(metres) * 100:0.#} cm";
        var parts = legs.Zip(feet, (leg, foot) => $"{leg.Side} foot " + foot switch
        {
            { State: GroundFootState.Lifted } => "stays lifted",
            { State: GroundFootState.Hanging } => "doesn't reach the ground",
            { State: GroundFootState.Locked } => MathF.Abs(foot.After) <= Reached ? "locked, on the ground" : $"locked, {Cm(foot.After)} {(foot.After > 0 ? "too high" : "too low")}",
            _ when MathF.Abs(foot.After) > Reached => $"still {Cm(foot.After)} {(foot.After > 0 ? "too high" : "too low")}",
            _ when MathF.Abs(foot.Before) < .005f => "was on the ground",
            _ => $"was {Cm(foot.Before)} too {(foot.Before > 0 ? "high" : "low")}",
        });
        return $"{done}: {string.Join(", ", parts)}.";
    }
}
