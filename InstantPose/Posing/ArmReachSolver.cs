using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace InstantPose.Posing;

/// <summary>Where a whole-arm reach settled the hand's aim (<see cref="ArmReachSolver.Solve"/>).</summary>
internal enum ArmStage : byte
{
    /// <summary>The limb solve alone reached it without the arm sinking into the body: the drag is the plain one, bit for bit.</summary>
    Limb,
    /// <summary>The limb reached it, and the arm alone was solved again to keep it out of the body.</summary>
    Arm,
    /// <summary>The clavicle helped the arm.</summary>
    Clavicle,
    /// <summary>The back helped too; whatever is still missing is out of reach.</summary>
    Back,
}

/// <summary>
/// The bones a whole-arm reach of one hand turns (<see cref="ArmReachSolver.Chain"/>): the hand, its forearm and upper arm (the limb the plain
/// drag bends, <see cref="Limb"/> with its <see cref="Rest"/>), the clavicle, the back bones above it (top first, the chest last), the wrist
/// helper, the neck and the head (-1 when the skeleton lacks them), and the body the arm keeps out of.
/// </summary>
internal sealed record ArmChain(int Hand, int Forearm, int Upper, int Clavicle, ImmutableArray<int> Spine, int Helper, int Neck, int Head,
    PinChain Limb, LimbRest Rest, CapsuleBody? Body)
{
    /// <summary>Every bone the reach may turn, ascending: the back, the clavicle, the arm, the hand and its wrist helper, and with <paramref name="holdHead"/> the neck and the head.</summary>
    public ImmutableArray<int> Touched(bool holdHead) =>
    [
        .. Spine.Concat([Clavicle, Upper, Forearm, Hand]).Concat(Helper >= 0 ? [Helper] : []).Concat(holdHead && Head >= 0 ? [Neck, Head] : [])
            .Distinct().Order(),
    ];
}

/// <summary>
/// Whole-arm reach: a hand dragged past what its arm reaches gets help from the clavicle and then the back, the way a person leans in.
/// Posegraph's <c>BodyReach</c> solved the back, the clavicle, the arm and the wrist together and was switched off for twisting the torso and
/// the wrist out of range; this one is written from that description, with the guards it lacked.
/// <list type="bullet">
/// <item>Staged: the plain limb solve runs first (<see cref="PinSolver.Reach"/>). Only an aim within <see cref="ClavicleBand"/> of its soft reach
/// or past it goes on (<see cref="InBand"/>), to the clavicle alone, then
/// as far as the clavicle alone falls short of the aim, and as the aim goes on through the band (<see cref="BackShare"/>), to the back and
/// the clavicle together, their turns blended from the clavicle's answer by the back's share, so an aim nearer than the band never moves the
/// back and the back takes over smoothly, the clavicle never running far ahead of the pair's answer. Those stages are
/// damped least squares (Levenberg-Marquardt, the damping adaptive and weighted by each joint's stiffness) over the clavicle's turn, then the
/// back's, the limb solve placing the arm inside every try, so the elbow goes the way the plain drag bends it and the arm never rolls about
/// itself. In the back's stage the limb leads (<see cref="Lead"/>): it goes on straightening the elbow at a steady rate from the band's lower
/// edge until it is straight, the clavicle and the back taking up the rest, so the elbow neither stops at the soft reach nor spends its last
/// bend at once where the back runs out of budget. The clavicle's stage alone keeps the limb's own soft reach.</item>
/// <item>Residuals: the hand's position, each joint's turn from the drag's start by stiffness and its press into its budget (<see cref="Pressing"/>,
/// so the joints ease into their budgets as the aim passes the whole chain's reach), the ranges (<see cref="JointLimits"/>, taking in
/// where the drag began) and the arm sinking deeper into the body than it began (<see cref="IArmObstacle"/>; none at the aim itself, which
/// may lie on the body).</item>
/// <item>Hard caps: each back bone and the clavicle turn at most their <see cref="Budget"/> from the drag's start, a smooth squash of the
/// unknowns that no step can pass, and the result is clamped into every range.</item>
/// <item>An arm the limb or the lean leaves inside the body is swung about the line from its shoulder to its hand as little as brings it out,
/// the hand and the elbow's bend kept; one the swing can't bring out is solved again on its own (the upper arm's turn and the elbow's bend) to
/// bring it out with the hand kept on its aim. The reach stages leave a contact the limb alone makes to that, never fighting it with the
/// clavicle and the back.</item>
/// <item>The wrist keeps its turn from the drag's start, met halfway by the palm's facing as the plain drag had it, inside its range.</item>
/// <item>With the head held, after the back moved, the head turns back to its facing at the drag's start, shared between the neck and the head
/// as a neck shares it (<see cref="HeadShare"/>).</item>
/// <item>Only an aim near or past the limb's reach goes past the limb solve: one too near for the elbow to fold to keeps the plain answer.</item>
/// </list>
/// Works on local transforms and their model space side by side, as <see cref="PinSolver"/> does. Pure; the offline tests compile this file.
/// </summary>
internal static class ArmReachSolver
{
    /// <summary>
    /// How near its aim the limb must put the hand for the aim to count as within reach, and the clavicle for the back to stay, in metres
    /// (0.2 mm): the next stage closes what one leaves, and near a straight elbow each tenth of a millimetre is about a degree of bend, so a
    /// looser mark would make the elbow jump where the stages change.
    /// </summary>
    public const float Reached = .0002f;

    /// <summary>How much deeper than at the drag's start the arm may sink into the body before the arm is solved again, in metres.</summary>
    public const float Sinks = .001f;

    /// <summary>
    /// Over how much of the miss the clavicle alone leaves (past <see cref="Reached"/>) the back's share grows to the whole, in metres, so the back
    /// joins as soon and as much as the clavicle falls short. Its share also grows over the clavicle's band, from the band's lower edge to
    /// <see cref="ClavicleBand"/> past the soft reach (<see cref="BackShare"/>), so the back helps the clavicle with the hand-over from its start
    /// and the clavicle never runs to its budget. Blended, never switched, so the joints turn on smoothly as the aim moves past reach. Nearer than
    /// the band, the back keeps its turns bit for bit. (The back once joined only 2 cm past reach: on a game rig the clavicle alone then turned
    /// about 0.6° a millimetre up to its whole budget and gave most of it back as the back came in, two 15° steps of an in-game drag; then only at
    /// the soft reach, and the elbow stopped dead there; RigArmScenarios holds both.)
    /// </summary>
    public const float BackBand = .02f;

    /// <summary>
    /// Half the band about the limb's soft reach (<see cref="PinSolver.SoftReach"/>) over which the clavicle's stage solves the aim even while the
    /// limb alone reaches it, in metres: from this much short of it (about 4 cm short of the arm's full reach with the soft zone) to this much
    /// past it (<see cref="InBand"/>). The clavicle is then in the solve before the soft zone starts leaving the hand short and takes that miss up
    /// as it grows, so the elbow never straightens its last bend in one step as the clavicle starts. Nearer than the band the clavicle and the
    /// back keep their turns bit for bit. As the soft zone does, the band never starts below where the motion has the limb: for a limb the motion
    /// has near straight it is that much narrower at the hand's own distance, widening <see cref="ClavicleWidening"/> times as fast as the aim
    /// goes farther out (faster than the aim, so an aim just past that distance is already in the band), and an arm dragged at its own distance
    /// keeps its clavicle still.
    /// </summary>
    public const float ClavicleBand = .03f, ClavicleWidening = 1.5f;

    /// <summary>The most Levenberg-Marquardt iterations one stage runs.</summary>
    public const int MaxIterations = 30;

    // The residuals' weights: position per metre, posture per radian times the joint's stiffness, ranges per degree past, the body per
    // metre sunk.
    private const float PositionWeight = 1, PostureWeight = .005f, LimitWeight = .1f, BodyWeight = 3;

    // The arm's swing out of the body (Work.Swing): its cost per radian against the depth sunk, in metres (a tenth of a millimetre a radian,
    // so the least swing that brings the arm out wins); the scan's step and reach either way, in degrees; and how far past Sinks a swing may
    // leave the arm and still count as out, in metres (deeper, the arm's own solve, Work.Clear, runs).
    private const float SwingWeight = 1e-4f, SwingScan = 2.5f, SwingMost = 90, SwingLeft = .0002f;

    // How hard a back bone or the clavicle presses into its budget (Pressing): from this share of the budget turned the press grows to its
    // weight at the whole budget; past WallAt budgets in the unknowns (99.5% of it turned) a wall of WallWeight a budget holds them.
    private const float PressFrom = .6f, PressWeight = .018f, WallAt = 3, WallWeight = .05f;

    // The finite-difference step on the unknowns, in radians; float noise in degrees.
    private const double Step = 1e-3;
    private const float Inside = 1e-3f;
    private const float Rad = MathF.PI / 180;

    /// <summary>The back bones a reach may turn, chest first.</summary>
    private static readonly string[] SpineNames = ["j_sebo_c", "j_sebo_b", "j_sebo_a"];

    /// <summary>A joint's stiffness: how much its turn costs. Posegraph's starting values.</summary>
    public static float Stiffness(string name) => name switch
    {
        "j_sebo_a" => .30f,
        "j_sebo_b" or "j_sebo_c" => .25f,
        _ when name.StartsWith("j_sako", StringComparison.Ordinal) => .12f,
        _ when name.StartsWith("j_ude_a", StringComparison.Ordinal) => .02f,
        _ when name.StartsWith("j_ude_b", StringComparison.Ordinal) => .01f,
        _ => .08f,
    };

    /// <summary>How far a back bone or the clavicle may turn from where the drag began, in degrees; unlimited for the arm and the hand.</summary>
    public static float Budget(string name) => name switch
    {
        "j_sebo_a" => 15,
        "j_sebo_b" or "j_sebo_c" => 12,
        _ when name.StartsWith("j_sako", StringComparison.Ordinal) => 20,
        _ => float.PositiveInfinity,
    };

    // The chains found, for each skeleton and hand: the IK row asks every frame while a lock is set, and finding one works out the rest pose.
    private static readonly ConditionalWeakTable<SkeletonDescription, Dictionary<string, ArmChain?>> Chains = new();

    /// <summary>
    /// The bones a whole-arm reach of <paramref name="hand"/> turns, or null when it isn't a hand whose limb hangs, bone under bone, from its
    /// clavicle and the clavicle from the chest (<c>j_sebo_c</c>): the plain drag then runs. Kept for each skeleton once found.
    /// </summary>
    public static ArmChain? Chain(SkeletonDescription skeleton, string hand)
    {
        if (hand is not (PinChains.HandL or PinChains.HandR))
            return null;
        var found = Chains.GetValue(skeleton, _ => []);
        lock (found)
        {
            if (!found.TryGetValue(hand, out var chain))
                found[hand] = chain = Find(skeleton, hand);
            return chain;
        }
    }

    private static ArmChain? Find(SkeletonDescription skeleton, string hand)
    {
        var index = MotionMath.Index(skeleton);
        if (!index.TryGetValue(hand, out var end))
            return null;
        var (limb, rest) = PoseIk.Limb(skeleton, hand);
        var bones = skeleton.Bones;
        if (limb.Shape != PinChainShape.Limb || limb.Bones.Length != 2 || bones[end].Parent != limb.Mid || bones[limb.Mid].Parent != limb.Root)
            return null;
        var side = hand[^2..];
        var clavicle = (int)bones[limb.Root].Parent;
        if (clavicle < 0 || bones[clavicle].Name != "j_sako" + side || bones[clavicle].Parent < 0 || bones[bones[clavicle].Parent].Name != SpineNames[0])
            return null;
        var spine = new List<int>();
        for (var b = (int)bones[clavicle].Parent; b >= 0 && SpineNames.Contains(bones[b].Name) && spine.All(s => bones[s].Name != bones[b].Name); b = bones[b].Parent)
            spine.Add(b);
        spine.Reverse();
        if (bones[spine[0]].Parent < 0)
            return null;
        var chest = spine[^1];
        var neck = index.TryGetValue("j_kubi", out var n) && bones[n].Parent == chest ? n : -1;
        var head = neck >= 0 && index.TryGetValue(PinChains.Head, out var h) && bones[h].Parent == neck ? h : -1;
        if (head < 0)
            neck = -1;
        var helper = index.TryGetValue("n_hte" + side, out var w) && bones[w].Parent == limb.Mid ? w : -1;
        return new ArmChain(end, limb.Mid, limb.Root, clavicle, [.. spine], helper, neck, head, limb, rest,
            CapsuleBody.For(skeleton, spine[0], chest, neck, head));
    }

    /// <summary>
    /// Brings <paramref name="arm"/>'s hand to <paramref name="aim"/> (model space) in stages, as the class says. <paramref name="local"/> and
    /// <paramref name="model"/> start as copies of <paramref name="start"/> (the pose's local transforms where the drag began) and its model space,
    /// and are changed in place, kept in step; <paramref name="bend"/> is the limb solve's Bend. <paramref name="obstacle"/> is the body the arm
    /// keeps out of, none for no collision. With <paramref name="holdHead"/> the head keeps its facing once the back moves. Only an aim farther
    /// from the shoulder than <see cref="ClavicleBand"/> short of where the limb's soft zone starts goes on to the clavicle and the back: one the limb can't fold near enough to
    /// (a hand on its own shoulder) keeps the limb's answer. With <paramref name="backGazed"/> (a body gaze turns the chest, aiming it again from
    /// the bones below each frame) the back's stage turns the chest alone, so the gaze's turn stays as it was and the hand lands as shown.
    /// <paramref name="most"/> is the last stage that may run: <see cref="ArmStage.Clavicle"/> keeps the back still (a hand settling on its own
    /// torso, whose surface wouldn't lean with it). Returns the stage that settled the aim and the iterations the later stages ran.
    /// </summary>
    public static (ArmStage Stage, int Iterations) Solve(SkeletonDescription skeleton, MotionTransform[] local, MotionTransform[] model, ArmChain arm,
        Vector3 aim, float bend, bool holdHead, ReadOnlySpan<MotionTransform> start, IArmObstacle? obstacle, bool backGazed = false,
        ArmStage most = ArmStage.Back)
    {
        if (!float.IsFinite(aim.X) || !float.IsFinite(aim.Y) || !float.IsFinite(aim.Z))
            return (ArmStage.Limb, 0);
        var headFacing = arm.Head >= 0 ? model[arm.Head].Rotation : Quaternion.Identity;
        var (away, soft) = (Vector3.Distance(model[arm.Upper].Position, aim), PinSolver.SoftReach(model, arm.Limb));
        var own = Vector3.Distance(model[arm.Upper].Position, model[arm.Hand].Position);
        var band = Band(soft, own, away);
        // Where the band starts for this drag: from there the limb leads and the back shares, when the back may help.
        var from = soft - Band(soft, own, own);
        var (upperLength, lowerLength) = (Vector3.Distance(model[arm.Upper].Position, model[arm.Forearm].Position),
            Vector3.Distance(model[arm.Forearm].Position, model[arm.Hand].Position));
        var lead = most >= ArmStage.Back && away > from ? Lead(upperLength, lowerLength, from, away) : float.NaN;
        var work = new Work(skeleton, arm, aim, bend, obstacle, model, start, backGazed, lead, soft);
        PinSolver.Reach(skeleton, local, model, arm.Limb, aim, arm.Rest, 1, bend);
        // Inside the clavicle's band the limb never takes the aim alone, reached or not; past it, as without one, only an aim it leaves short goes on.
        var within = away <= soft - band + Edge || !InBand(away, soft, band) && Vector3.Distance(model[arm.Hand].Position, aim) <= Reached;
        if (within && work.Sinking(model) <= Sinks)
            return (ArmStage.Limb, 0);
        var facing = Facing(model[arm.Hand].Rotation);
        var stage = ArmStage.Arm;
        if (!within)
        {
            stage = ArmStage.Clavicle;
            work.Allow(model);
            work.Reach(stage, local, model);
            // The back comes in over bands, never at a mark: as much as the clavicle alone falls short, and as the aim goes on through the band.
            var share = MathF.Max(MotionMath.SmoothStep(Math.Clamp((Vector3.Distance(model[arm.Hand].Position, aim) - Reached) / BackBand, 0, 1)),
                BackShare(from, soft, away));
            if (most >= ArmStage.Back && share > 0)
            {
                stage = ArmStage.Back;
                work.Reach(stage, local, model, share);
            }
        }
        if (work.Sinking(model) > Sinks && !work.Swing(local, model, start))
            work.Clear(local, model, start);
        Face(skeleton, local, model, arm.Hand, facing, start);
        if (arm.Helper >= 0 && local[arm.Hand].Rotation != start[arm.Hand].Rotation)
        {
            local[arm.Helper] = local[arm.Helper] with
            {
                Rotation = PoseIk.HelperTurn(skeleton, arm.Hand, start[arm.Hand].Rotation, local[arm.Hand].Rotation, start[arm.Helper].Rotation),
            };
            PinSolver.Refresh(skeleton, local, model, arm.Helper);
        }
        var leaned = false;
        foreach (var bone in arm.Spine)
            leaned |= local[bone].Rotation != start[bone].Rotation;
        if (holdHead && arm.Head >= 0 && leaned)
            HoldHead(skeleton, local, model, arm, headFacing, start);
        return (stage, work.Iterations);
    }

    /// <summary>
    /// The clavicle's half band (<see cref="ClavicleBand"/>) for a limb whose soft reach is <paramref name="soft"/>, the hand <paramref name="own"/>
    /// from the shoulder where the drag began and the aim <paramref name="away"/> from it: the room the soft reach leaves past the hand's own
    /// distance, or <see cref="ClavicleWidening"/> times as far as the aim lies past it if wider, never more than the whole. Only the outward
    /// part of a move counts, so a straight arm dragged along an arc at its own distance keeps its elbow and clavicle still.
    /// </summary>
    internal static float Band(float soft, float own, float away) =>
        MathF.Max(Math.Clamp(soft - own, 0, ClavicleBand), Math.Clamp(ClavicleWidening * (away - own), 0, ClavicleBand));

    /// <summary>
    /// How far from the shoulder the limb reaches in the clavicle's and the back's stages (its soft reach there, <see cref="PinSolver.Reach"/>'s
    /// <c>soft</c>), for a limb of bones <paramref name="upper"/> and <paramref name="lower"/> long and an aim <paramref name="away"/> from the
    /// shoulder (the drag's start), the band starting at <paramref name="from"/>. From there the elbow straightens at the rate the limb alone
    /// has it there, steadily, until it is straight, so the lead leaves the band's edge as the limb alone does and grows ever slower to the full
    /// reach; the clavicle and the back take up what it leaves. (A limb alone straightens ever faster to its soft reach, and solved against the
    /// clavicle and the back it stopped dead there, about 20° short of straight on a game rig, and spent that at once where the back ran out of
    /// budget.)
    /// </summary>
    internal static float Lead(float upper, float lower, float from, float away)
    {
        var (reach, product) = (upper + lower, upper * lower);
        var bent = MathF.Acos(Math.Clamp((from * from - upper * upper - lower * lower) / (2 * product), -1, 1));
        var sin = MathF.Sin(bent);
        if (!(product > 1e-12f) || sin < 1e-6f)
            return reach;
        // d(bend) / d(distance) for the limb alone at the band's edge: the distance over upper × lower × sin(bend).
        var bend = bent - Math.Max(0, away - from) * from / (product * sin);
        return bend <= 0 ? reach : MathF.Min(reach, MathF.Sqrt(upper * upper + lower * lower + 2 * product * MathF.Cos(bend)));
    }

    /// <summary>
    /// The back's share of the clavicle's and the back's turns for an aim <paramref name="away"/> from the shoulder, the band starting at
    /// <paramref name="from"/> below the soft reach <paramref name="soft"/>: none at the band's lower edge, growing smoothly to the whole at the
    /// soft reach, where the clavicle alone would start leaving the hand short.
    /// </summary>
    internal static float BackShare(float from, float soft, float away) =>
        MotionMath.SmoothStep(Math.Clamp((away - from) / MathF.Max(soft - from, 1e-6f), 0, 1));

    // How far into the band, in metres, an aim must lie to count as in it: float noise where its lower edge is the hand's own distance.
    private const float Edge = 1e-6f;

    /// <summary>
    /// Whether an aim <paramref name="away"/> from the shoulder (the drag's start) lies in the clavicle's band about the limb's soft reach
    /// <paramref name="soft"/>, <paramref name="band"/> (<see cref="Band"/>) on each side of it. There the clavicle's stage solves the aim
    /// even while the limb reaches it, so the clavicle is already in the solve, still while the hand is on the aim, as the limb's soft zone starts
    /// leaving the hand short: it takes the miss up as it grows, never all at once.
    /// </summary>
    internal static bool InBand(float away, float soft, float band)
    {
        var x = away - (soft - band);
        return band > 0 && x > Edge && x < 2 * band;
    }

    /// <summary>The wrist turned halfway back toward <paramref name="facing"/>, the palm's facing as the plain drag had it, then into its range.</summary>
    private static void Face(SkeletonDescription skeleton, MotionTransform[] local, MotionTransform[] model, int hand, Vector3 facing,
        ReadOnlySpan<MotionTransform> start)
    {
        var turn = MotionMath.Pow(PinSolver.Between(Facing(model[hand].Rotation), facing), .5f);
        if (Angle(turn) < 1e-5f)
            return;
        PinSolver.HoldTurn(skeleton, local, model, hand, Quaternion.Normalize(turn * Quaternion.Normalize(model[hand].Rotation)));
        ClampBone(skeleton, local, model, hand, start);
    }

    /// <summary>
    /// Turns the head back to <paramref name="facing"/>, its model turn where the drag began. The turn back is shared as a neck shares it
    /// (<see cref="HeadShare"/>): the neck turns first by what the head doesn't take, then the head closes it, each inside its range (taking
    /// in where it began); what the head can't take the neck turns too, and the head then tries again.
    /// </summary>
    private static void HoldHead(SkeletonDescription skeleton, MotionTransform[] local, MotionTransform[] model, ArmChain arm, Quaternion facing,
        ReadOnlySpan<MotionTransform> start)
    {
        var back = Quaternion.Normalize(facing * Quaternion.Inverse(Quaternion.Normalize(model[arm.Head].Rotation)));
        var neck = Quaternion.Normalize(Quaternion.Inverse(HeadShare(back)) * back);
        PinSolver.HoldTurn(skeleton, local, model, arm.Neck, Quaternion.Normalize(neck * Quaternion.Normalize(model[arm.Neck].Rotation)));
        ClampBone(skeleton, local, model, arm.Neck, start);
        PinSolver.HoldTurn(skeleton, local, model, arm.Head, facing);
        if (!ClampBone(skeleton, local, model, arm.Head, start))
            return;
        var left = Quaternion.Normalize(facing * Quaternion.Inverse(Quaternion.Normalize(model[arm.Head].Rotation)));
        PinSolver.HoldTurn(skeleton, local, model, arm.Neck, Quaternion.Normalize(left * Quaternion.Normalize(model[arm.Neck].Rotation)));
        ClampBone(skeleton, local, model, arm.Neck, start);
        PinSolver.HoldTurn(skeleton, local, model, arm.Head, facing);
        ClampBone(skeleton, local, model, arm.Head, start);
    }

    /// <summary>
    /// The head's share of a turn of the head <paramref name="turn"/> (model space, made on the left), the rest the neck's: split into its turn
    /// about the character's up, then its nod about the side axis, then its tilt about forward (turn times nod times tilt), the head takes half
    /// the turn, a third of the nod and an eighth of the tilt, as Natural joints splits a correction (vault, Arm and Leg Joint Ranges).
    /// </summary>
    internal static Quaternion HeadShare(Quaternion turn)
    {
        turn = Quaternion.Normalize(turn);
        var heading = Twist(turn, Vector3.UnitY);
        var rest = Quaternion.Normalize(Quaternion.Inverse(heading) * turn);
        var nod = Twist(rest, Vector3.UnitX);
        var tilt = Quaternion.Normalize(Quaternion.Inverse(nod) * rest);
        return Quaternion.Normalize(MotionMath.Pow(heading, 1f / 2) * MotionMath.Pow(nod, 1f / 3) * MotionMath.Pow(tilt, 1f / 8));
    }

    /// <summary>The part of <paramref name="q"/> about <paramref name="axis"/> (unit): its twist.</summary>
    private static Quaternion Twist(Quaternion q, Vector3 axis)
    {
        var along = Vector3.Dot(new Vector3(q.X, q.Y, q.Z), axis) * axis;
        var twist = new Quaternion(along, q.W);
        return twist.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(twist);
    }

    /// <summary>Brings <paramref name="bone"/>'s local turn inside its range, taking in where <paramref name="start"/> has it; whether it had to.</summary>
    private static bool ClampBone(SkeletonDescription skeleton, MotionTransform[] local, MotionTransform[] model, int bone, ReadOnlySpan<MotionTransform> start)
    {
        if (JointLimits.For(skeleton, bone) is not { } limit)
            return false;
        var rest = skeleton.Bones[bone].Reference.Rotation;
        var angles = JointLimits.Angles(rest, local[bone].Rotation);
        var from = JointLimits.Angles(rest, start[bone].Rotation);
        if (JointLimits.Excess(limit, angles, from) <= Inside)
            return false;
        local[bone] = local[bone] with { Rotation = JointLimits.FromAngles(rest, JointLimits.Clamp(limit, angles, from)) };
        PinSolver.Refresh(skeleton, local, model, bone);
        return true;
    }

    /// <summary>
    /// A back bone or the clavicle in the reach stages: its place in the solve's own skeleton, the axes it turns about in its own frame (three,
    /// two for the clavicle, which doesn't roll), its posture weight and damping, its budget in radians, its rest and start turns and angles, its range.
    /// </summary>
    private sealed record Joint(int Slot, Vector3[] Axes, float Weight, double Damping, float Budget, Quaternion Rest, Quaternion Start, Vector3 StartAngles,
        JointLimit? Limit);

    /// <summary>
    /// One solve's working state: its own small skeleton (the bone above the back as the root, the back, the clavicle, the arm, the neck and the
    /// head), whose locals and model space the stages try their unknowns on, and the body's samples along the arm.
    /// </summary>
    private sealed class Work
    {
        private readonly SkeletonDescription skeleton, mini;
        private readonly ArmChain arm;
        private readonly Vector3 aim;
        private readonly float bend;
        private readonly IArmObstacle? obstacle;
        private readonly int parts;
        // Each of the small skeleton's bones in the skeleton; the root's local is its model transform.
        private readonly int[] bones;
        // The locals where the drag began, the ones the stages build on, the ones the arm's solve builds on,
        // and the ones being tried with their model space.
        private readonly MotionTransform[] begun, basis, kept, locals, models, scratch;
        private readonly PinChain limb;
        private readonly LimbRest rest;
        private readonly int upper, forearm, hand;
        private readonly Joint[] joints;
        // The points along the arm the body is tested at (skeleton indices and the share along), and how deep each sank into each part at the start.
        private readonly (int From, int To, float T)[] samples;
        private readonly float[] allowed;
        // How deep each may sink in the reach stages: as at the start, or any depth where the limb alone sinks it deeper at the aim (Allow).
        private float[] leaning;
        private readonly float armRadius, clear;
        // The arm where the drag began: its joints and the upper arm's turn, for the elbow's range.
        private readonly (Vector3 Shoulder, Vector3 Elbow, Vector3 Wrist, Quaternion Turn) startArm;
        // A body gaze turns the chest: the back's stage turns the chest alone.
        private readonly bool backGazed;

        // How far the limb leads in the back's stage (Lead), NaN for none; how far it reaches exactly there (the lead or its own soft reach,
        // whichever is farther); and the soft zone the solve eases the hand's miss over past the lead.
        private readonly float lead, settle, zone;

        public Work(SkeletonDescription skeleton, ArmChain arm, Vector3 aim, float bend, IArmObstacle? obstacle, MotionTransform[] startModel,
            ReadOnlySpan<MotionTransform> start, bool backGazed, float lead, float soft)
        {
            this.backGazed = backGazed;
            (this.lead, settle) = (lead, MathF.Max(lead, soft));
            zone = PinSolver.SoftZone * (Vector3.Distance(startModel[arm.Upper].Position, startModel[arm.Forearm].Position) +
                                         Vector3.Distance(startModel[arm.Forearm].Position, startModel[arm.Hand].Position));
            this.skeleton = skeleton;
            this.arm = arm;
            this.aim = aim;
            this.bend = bend;
            this.obstacle = obstacle;
            parts = obstacle?.Parts ?? 0;
            List<int> list = [skeleton.Bones[arm.Spine[0]].Parent, .. arm.Spine, arm.Clavicle, arm.Upper, arm.Forearm, arm.Hand];
            if (arm.Head >= 0)
                list.AddRange([arm.Neck, arm.Head]);
            bones = [.. list];
            var built = ImmutableArray.CreateBuilder<SkeletonBone>(bones.Length);
            built.Add(skeleton.Bones[bones[0]] with { Parent = -1 });
            for (var i = 1; i < bones.Length; i++)
                built.Add(skeleton.Bones[bones[i]] with { Parent = (short)Array.IndexOf(bones, (int)skeleton.Bones[bones[i]].Parent) });
            mini = new SkeletonDescription(skeleton.Name, built.MoveToImmutable());
            (upper, forearm, hand) = (Array.IndexOf(bones, arm.Upper), Array.IndexOf(bones, arm.Forearm), Array.IndexOf(bones, arm.Hand));
            limb = new PinChain(hand, PinChainShape.Limb, [upper, forearm], upper, forearm);
            rest = arm.Rest with { Frame = Array.IndexOf(bones, arm.Rest.Frame) };
            begun = new MotionTransform[bones.Length];
            begun[0] = startModel[bones[0]];
            for (var i = 1; i < bones.Length; i++)
                begun[i] = start[bones[i]];
            basis = (MotionTransform[])begun.Clone();
            (kept, locals, models) = (new MotionTransform[bones.Length], new MotionTransform[bones.Length], new MotionTransform[bones.Length]);
            scratch = (MotionTransform[])startModel.Clone();
            List<Joint> reach = [];
            foreach (var bone in arm.Spine)
                reach.Add(For(bone, [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ], start));
            reach.Add(For(arm.Clavicle, [Vector3.UnitY, Vector3.UnitZ], start));
            joints = [.. reach];
            samples = [(arm.Upper, arm.Forearm, .5f), (arm.Upper, arm.Forearm, 1), (arm.Forearm, arm.Hand, .25f), (arm.Forearm, arm.Hand, .5f),
                (arm.Forearm, arm.Hand, .75f), (arm.Forearm, arm.Hand, 1)];
            (armRadius, clear) = arm.Body is { } body ? (body.Arm, body.Torso + body.Arm) : (.03f, .14f);
            // How deep each sample sank into each part where the drag began: never pushed out of that, never let deeper.
            allowed = new float[samples.Length * parts];
            for (var s = 0; s < samples.Length; s++)
                for (var p = 0; p < parts; p++)
                    allowed[s * parts + p] = Math.Max(0, obstacle!.Depth(p, Point(samples[s], startModel), armRadius, startModel));
            leaning = allowed;
            startArm = (startModel[arm.Upper].Position, startModel[arm.Forearm].Position, startModel[arm.Hand].Position,
                Quaternion.Normalize(startModel[arm.Upper].Rotation));
        }

        private Joint For(int bone, Vector3[] axes, ReadOnlySpan<MotionTransform> start)
        {
            var name = skeleton.Bones[bone].Name;
            var rest = skeleton.Bones[bone].Reference.Rotation;
            var stiffness = Stiffness(name);
            return new Joint(Array.IndexOf(bones, bone), axes, PostureWeight * stiffness, stiffness * stiffness + 1e-4, Budget(name) * Rad, rest,
                start[bone].Rotation, JointLimits.Angles(rest, start[bone].Rotation), JointLimits.For(skeleton, bone));
        }

        public int Iterations { get; private set; }

        /// <summary>
        /// Leaves out of the reach stages each point along the arm and part of the body that the limb alone (<paramref name="model"/>, its solve
        /// at the aim) sinks deeper than at the drag's start: the clavicle and the back don't take the arm out of a contact of the limb's own,
        /// which the arm's swing (<see cref="Swing"/>) then clears; the others they still keep no deeper than at the start. (They once did: a
        /// hand hanging at the side dragged forward slides its forearm into the hip for ten centimetres, and the clavicle, the cheap joint against
        /// the body's weight, swung 13° in one 2.95 cm step to keep it out and gave it back as the forearm passed; with the contact let as deep as
        /// the limb's, the pair still settled 11° from where the clavicle alone ended for one 0.5 mm step. RigArmScenarios holds both.)
        /// </summary>
        public void Allow(MotionTransform[] model)
        {
            leaning = (float[])allowed.Clone();
            for (var s = 0; s < samples.Length; s++)
                for (var p = 0; p < parts; p++)
                {
                    // Eased in over Sinks of the limb's own sinking, so a point never flips between kept and left out.
                    var excess = obstacle!.Depth(p, Point(samples[s], model), armRadius, model) - allowed[s * parts + p];
                    if (excess > 0)
                        leaning[s * parts + p] = excess >= Sinks ? float.PositiveInfinity : allowed[s * parts + p] + excess / (1 - excess / Sinks);
                }
        }

        /// <summary>How much deeper than at the drag's start the arm sinks into the body in <paramref name="model"/>, at worst, in metres.</summary>
        public float Sinking(MotionTransform[] model)
        {
            var worst = 0f;
            for (var s = 0; s < samples.Length; s++)
            {
                var point = Point(samples[s], model);
                // At the aim the body doesn't count: no query (a mesh surface's costs far more than a capsule's).
                var fade = Fade(point);
                for (var p = 0; p < parts && fade > 0; p++)
                    worst = Math.Max(worst, fade * (obstacle!.Depth(p, point, armRadius, model) - allowed[s * parts + p]));
            }
            return worst;
        }

        /// <summary>
        /// A reach stage: the clavicle alone, or the back and the clavicle together (the chest alone with the clavicle under a body gaze),
        /// solved with the limb placing the arm inside every try. The pair's turns are blended from the clavicle's alone by
        /// <paramref name="share"/>, the limb placing the arm on the blend, so the back takes over smoothly. (Its posture was once made stiffer
        /// by 1 / share instead: the clavicle, the cheap joint while the back was stiff, ran ahead of the pair's answer and gave its turn back
        /// as the share grew, a 10-15° snap on the game's rigs, and a stiff back left the solve unconverged.) The pose they give is written
        /// into <paramref name="local"/> and <paramref name="model"/>.
        /// </summary>
        public void Reach(ArmStage stage, MotionTransform[] local, MotionTransform[] model, float share = 1)
        {
            Joint[] free = stage != ArmStage.Back ? [joints[^1]] : backGazed ? [joints[^2], joints[^1]] : joints;
            var damping = free.SelectMany(joint => joint.Axes.Select(_ => joint.Damping)).ToArray();
            var rows = 3 + free.Length * 5 + samples.Length * parts;
            // The pair starts where the clavicle alone ended, no deeper into its budget than the budget itself in the unknowns (three quarters
            // of it turned), and its share is blended from that one start. (It once started from the clavicle's own unknowns, which an aim the
            // clavicle alone can't reach runs five times past its budget, where the squash leaves them no pull: which side of its budget the
            // pair's clavicle settled on then hung on the solve's path, and on a game rig it swung 6° about another axis in half a millimetre
            // as the whole chain ran out of reach, 22° in one step of an in-game drag; RigArmScenarios holds it.)
            var from = new double[damping.Length];
            if (stage == ArmStage.Back)
            {
                var (y, z) = (clavicle[0], clavicle[1]);
                var deep = Math.Max(1, Math.Sqrt(y * y + z * z) / joints[^1].Budget);
                (from[^2], from[^1]) = (y / deep, z / deep);
            }
            // Only the pair follows the limb's lead: the clavicle alone keeps the limb's own soft reach, so it never runs to its budget alone.
            var leads = stage == ArmStage.Back && float.IsFinite(lead);
            var solved = Minimise((double[])from.Clone(), damping, rows, (x, r) => Leaning(free, x, r, false, leads));
            if (stage != ArmStage.Back)
                clavicle = [.. solved];
            else if (share < 1)
                for (var c = 0; c < solved.Length; c++)
                    solved[c] = from[c] + (solved[c] - from[c]) * share;
            Leaning(free, solved, new double[rows], true, leads);
            Write(local, model);
        }

        // The clavicle's unknowns its own stage ended at.
        private double[] clavicle = [0, 0];

        /// <summary>
        /// The residuals of the turns <paramref name="x"/> gives the <paramref name="free"/> joints (each the squashed rotation vector from its
        /// start turn, in its own frame), the limb solved to the aim on top, into <paramref name="r"/>; returns their sum of squares. With
        /// <paramref name="clamp"/> each joint is also brought into its range and its budget, as the result is. With <paramref name="leads"/>
        /// the limb reaches exactly as far as its lead or its own soft reach, and the hand's miss the solve weighs is the one a limb leading that
        /// far would leave, its own soft zone moved out to the lead: smooth where the lead is the arm's whole length, as a straight limb's own
        /// miss isn't, so the solve settles the shoulder that far from the aim.
        /// </summary>
        private double Leaning(Joint[] free, double[] x, double[] r, bool clamp, bool leads)
        {
            Array.Copy(basis, locals, basis.Length);
            var (c, k) = (0, 3);
            foreach (var joint in free)
            {
                var vector = Vector3.Zero;
                foreach (var axis in joint.Axes)
                    vector += axis * (float)x[c++];
                var turn = Squash(vector, joint.Budget);
                var rotation = Quaternion.Normalize(joint.Start * Exp(turn));
                if (clamp)
                    rotation = Kept(joint, rotation);
                locals[joint.Slot] = locals[joint.Slot] with { Rotation = rotation };
                // On the unknowns themselves, not the squashed turn, so a joint pressed into its budget still has one best place to be.
                var posture = vector * joint.Weight;
                (r[k++], r[k++], r[k++]) = (posture.X, posture.Y, posture.Z);
                r[k++] = Pressing(turn.Length(), vector.Length(), joint.Budget);
                r[k++] = joint.Limit is { } limit ? JointLimits.Excess(limit, JointLimits.Angles(joint.Rest, rotation), joint.StartAngles) * LimitWeight : 0;
            }
            Forward();
            PinSolver.Reach(mini, locals, models, limb, aim, rest, 1, bend, leads ? settle : float.NaN);
            if (!leads)
                return Finish(r, k, leaning);
            var toAim = aim - models[upper].Position;
            var away = toAim.Length();
            var gap = away - PinSolver.SoftDistance(away, lead + zone, zone);
            return Finish(r, k, leaning, away > 1e-9f ? toAim * (-gap / away) : Vector3.Zero);
        }

        /// <summary>
        /// The arm swung whole about the line from its shoulder to its hand, the way the plain drag's Bend turns it, as little as brings it back
        /// to <see cref="Sinks"/> deeper than it began, never past that mark (so the swing starts from none where the arm first sinks past it):
        /// the hand stays exactly where it is and the elbow keeps its bend, so the swing follows the body's surface smoothly as the aim moves.
        /// Tried every <see cref="SwingScan"/>° outward to <see cref="SwingMost"/>° either way, inside the upper arm's range (taking in where the
        /// drag began and where it stands now), then narrowed about the best; left as it stands when no swing sinks it less. Whether it brought the
        /// arm out. (The arm's own solve, <see cref="Clear"/>, once took this alone: with its turns nearly free against the body's weight it swung
        /// a hanging arm's upper arm 40-80°, a different answer every 0.05 mm, to get its forearm past the hip.)
        /// </summary>
        public bool Swing(MotionTransform[] local, MotionTransform[] model, ReadOnlySpan<MotionTransform> start)
        {
            var line = model[arm.Hand].Position - model[arm.Upper].Position;
            if (line.Length() < 1e-6f)
                return false;
            var axis = Vector3.Normalize(line);
            var parent = skeleton.Bones[arm.Upper].Parent;
            var above = parent >= 0 ? Quaternion.Normalize(model[parent].Rotation) : Quaternion.Identity;
            var (turn, kept) = (Quaternion.Normalize(model[arm.Upper].Rotation), local[arm.Upper]);
            var upperRest = skeleton.Bones[arm.Upper].Reference.Rotation;
            var (from, now) = (JointLimits.Angles(upperRest, start[arm.Upper].Rotation), JointLimits.Angles(upperRest, kept.Rotation));
            var range = JointLimits.For(skeleton, arm.Upper);
            float Cost(float angle)
            {
                var rotation = Quaternion.Normalize(Quaternion.Inverse(above) * Quaternion.CreateFromAxisAngle(axis, angle) * turn);
                if (range is { } limit && JointLimits.Angles(upperRest, rotation) is var angles &&
                    JointLimits.Excess(limit, angles, from) > Inside && JointLimits.Excess(limit, angles, now) > Inside)
                    return float.PositiveInfinity;
                local[arm.Upper] = kept with { Rotation = rotation };
                PinSolver.Refresh(skeleton, local, model, arm.Upper);
                var cost = SwingWeight * angle * SwingWeight * angle;
                for (var s = 0; s < samples.Length; s++)
                {
                    var point = Point(samples[s], model);
                    var fade = Fade(point);
                    for (var p = 0; p < parts && fade > 0; p++)
                    {
                        var sunk = Math.Max(0, fade * (obstacle!.Depth(p, point, armRadius, model) - allowed[s * parts + p]) - Sinks);
                        cost += sunk * sunk;
                    }
                }
                return cost;
            }
            // What a swing that brings the arm out costs: its own weight alone.
            static float Out(float angle) => SwingWeight * angle * SwingWeight * angle * 1.0001f;
            var (best, lowest) = (0f, Cost(0));
            // Outward from none, both ways at each step: once a swing brings the arm out, a wider one only costs more.
            for (var step = SwingScan * Rad; step <= SwingMost * Rad + 1e-6f && !(lowest <= Out(best)); step += SwingScan * Rad)
                foreach (var angle in new[] { step, -step })
                    if (Cost(angle) is var cost && cost < lowest)
                        (best, lowest) = (angle, cost);
            // Golden section about the best, a scan step either way.
            var (a, b) = (best - SwingScan * Rad, best + SwingScan * Rad);
            for (var i = 0; i < 12; i++)
            {
                var (c, d) = (b - .618034f * (b - a), a + .618034f * (b - a));
                if (Cost(c) < Cost(d))
                    b = d;
                else
                    a = c;
            }
            var middle = (a + b) / 2;
            if (Cost(middle) is var found && found < lowest)
                (best, lowest) = (middle, found);
            if (best != 0)
                Cost(best);
            else
            {
                local[arm.Upper] = kept;
                PinSolver.Refresh(skeleton, local, model, arm.Upper);
            }
            return Sinking(model) <= Sinks + SwingLeft;
        }

        /// <summary>
        /// The arm alone, solved again from the pose as it stands to bring it out of the body: the upper arm's turn and the elbow's bend about
        /// its hinge, the hand held on its aim, both kept in their ranges (taking in where the drag began and where they stand now).
        /// </summary>
        public void Clear(MotionTransform[] local, MotionTransform[] model, ReadOnlySpan<MotionTransform> start)
        {
            kept[0] = begun[0];
            for (var i = 1; i < bones.Length; i++)
                kept[i] = local[bones[i]];
            var name = skeleton.Bones[arm.Upper].Name;
            var upperRest = skeleton.Bones[arm.Upper].Reference.Rotation;
            var (from, now) = (JointLimits.Angles(upperRest, start[arm.Upper].Rotation), JointLimits.Angles(upperRest, local[arm.Upper].Rotation));
            var range = JointLimits.For(skeleton, arm.Upper) is { } l
                ? new JointLimit(l.Twist.Taking(from.X).Taking(now.X), l.SwingY.Taking(from.Y).Taking(now.Y), l.SwingZ.Taking(from.Z).Taking(now.Z))
                : (JointLimit?)null;
            // The elbow's hinge: the bend the arm has (the rest pose's for a straight arm), in the forearm's own frame.
            var (shoulder, elbow, wrist) = (model[arm.Upper].Position, model[arm.Forearm].Position, model[arm.Hand].Position);
            var cross = Vector3.Cross(elbow - shoulder, wrist - elbow);
            var axis = cross.Length() > 1e-4f * (elbow - shoulder).Length() * (wrist - elbow).Length() ? Vector3.Normalize(cross)
                : arm.Rest.Normal != Vector3.Zero ? Vector3.Transform(arm.Rest.Normal, Quaternion.Normalize(model[arm.Upper].Rotation))
                : Vector3.Transform(Vector3.UnitZ, Quaternion.Normalize(model[arm.Forearm].Rotation));
            var hinge = Vector3.Normalize(Vector3.Transform(axis, Quaternion.Inverse(Quaternion.Normalize(model[arm.Forearm].Rotation))));
            var bent = BendOf(elbow - shoulder, wrist - elbow, axis);
            var startAxis = Vector3.Normalize(Vector3.Transform(axis, startArm.Turn * Quaternion.Inverse(Quaternion.Normalize(model[arm.Upper].Rotation))));
            var startBend = BendOf(startArm.Elbow - startArm.Shoulder, startArm.Wrist - startArm.Elbow, startAxis);
            var (lo, hi) = (Math.Min(0, Math.Min(bent, startBend)), Math.Max(PinSolver.MaxBend * Rad, Math.Max(bent, startBend)));
            var (upperStiffness, elbowStiffness) = (Stiffness(name), Stiffness(skeleton.Bones[arm.Forearm].Name));
            var (upperWeight, elbowWeight) = (PostureWeight * upperStiffness, PostureWeight * elbowStiffness);
            var (upperTurn, elbowTurn) = (kept[upper].Rotation, kept[forearm].Rotation);

            double Residuals(double[] x, double[] r, bool clamp)
            {
                Array.Copy(kept, locals, kept.Length);
                var turn = new Vector3((float)x[0], (float)x[1], (float)x[2]);
                var rotation = Quaternion.Normalize(upperTurn * Exp(turn));
                if (clamp && range is { } edge && JointLimits.Angles(upperRest, rotation) is var angles && JointLimits.Excess(edge, angles, from) > Inside)
                    rotation = JointLimits.FromAngles(upperRest, JointLimits.Clamp(edge, angles, from));
                var bend = bent + (float)x[3];
                if (clamp)
                    bend = Math.Clamp(bend, lo, hi);
                locals[upper] = locals[upper] with { Rotation = rotation };
                locals[forearm] = locals[forearm] with { Rotation = Quaternion.Normalize(elbowTurn * Quaternion.CreateFromAxisAngle(hinge, bend - bent)) };
                var k = 3;
                var posture = turn * upperWeight;
                (r[k++], r[k++], r[k++]) = (posture.X, posture.Y, posture.Z);
                r[k++] = (bend - bent) * elbowWeight;
                r[k++] = range is { } limit ? JointLimits.Excess(limit, JointLimits.Angles(upperRest, rotation), from) * LimitWeight : 0;
                r[k++] = (bend < lo ? lo - bend : bend > hi ? bend - hi : 0) / Rad * LimitWeight;
                Forward();
                return Finish(r, k, allowed);
            }

            var rows = 9 + samples.Length * parts;
            double[] damping = [.. Enumerable.Repeat(upperStiffness * upperStiffness + 1e-4, 3), elbowStiffness * elbowStiffness + 1e-4];
            var solved = Minimise(new double[4], damping, rows, (x, r) => Residuals(x, r, false));
            Residuals(solved, new double[rows], true);
            Write(local, model);
        }

        /// <summary>
        /// The position and body residuals of the pose in <see cref="locals"/> and <see cref="models"/>, from row <paramref name="k"/> on, the
        /// hand's miss <paramref name="weighed"/> when given, each point let sink as deep into each part as <paramref name="limits"/> has it; the
        /// sum of squares of all.
        /// </summary>
        private double Finish(double[] r, int k, float[] limits, Vector3? weighed = null)
        {
            for (var i = 1; i < bones.Length; i++)
                scratch[bones[i]] = models[i];
            var miss = (weighed ?? models[hand].Position - aim) * PositionWeight;
            (r[0], r[1], r[2]) = (miss.X, miss.Y, miss.Z);
            for (var s = 0; s < samples.Length && parts > 0; s++)
            {
                var point = Point(samples[s], scratch);
                var fade = Fade(point);
                for (var p = 0; p < parts; p++)
                    r[k++] = fade > 0 ? fade * Math.Max(0, obstacle!.Depth(p, point, armRadius, scratch) - limits[s * parts + p]) * BodyWeight : 0;
            }
            var cost = 0d;
            for (var i = 0; i < k; i++)
                cost += r[i] * r[i];
            return cost;
        }

        /// <summary>
        /// Levenberg-Marquardt from <paramref name="x"/>: forward-difference Jacobians, the damping <paramref name="damping"/> times an adaptive
        /// factor, and only steps that lower the cost taken. Returns the unknowns it ends at.
        /// </summary>
        private double[] Minimise(double[] x, double[] damping, int rows, Func<double[], double[], double> residuals)
        {
            var n = x.Length;
            var (jacobian, normal, system) = (new double[rows * n], new double[n * n], new double[n * n]);
            var (gradient, delta, trial) = (new double[n], new double[n], new double[n]);
            var (r, probe) = (new double[rows], new double[rows]);
            var cost = residuals(x, r);
            var lambda = 1e-2;
            for (var iteration = 0; iteration < MaxIterations; iteration++)
            {
                for (var c = 0; c < n; c++)
                {
                    var was = x[c];
                    x[c] = was + Step;
                    residuals(x, probe);
                    x[c] = was;
                    for (var row = 0; row < rows; row++)
                        jacobian[row * n + c] = (probe[row] - r[row]) / Step;
                }
                for (var a = 0; a < n; a++)
                {
                    var g = 0d;
                    for (var row = 0; row < rows; row++)
                        g += jacobian[row * n + a] * r[row];
                    gradient[a] = -g;
                    for (var b = 0; b <= a; b++)
                    {
                        var sum = 0d;
                        for (var row = 0; row < rows; row++)
                            sum += jacobian[row * n + a] * jacobian[row * n + b];
                        normal[a * n + b] = normal[b * n + a] = sum;
                    }
                }
                var (taken, drop, largest) = (false, 0d, 0d);
                while (lambda < 1e8)
                {
                    Array.Copy(normal, system, normal.Length);
                    for (var a = 0; a < n; a++)
                        system[a * n + a] += lambda * damping[a];
                    if (!Cholesky(system, gradient, delta, n))
                    {
                        lambda *= 10;
                        continue;
                    }
                    for (var c = 0; c < n; c++)
                        trial[c] = x[c] + delta[c];
                    var tried = residuals(trial, probe);
                    if (tried < cost)
                    {
                        (x, trial) = (trial, x);
                        Array.Copy(probe, r, rows);
                        (drop, cost, taken) = (cost - tried, tried, true);
                        for (var c = 0; c < n; c++)
                            largest = Math.Max(largest, Math.Abs(delta[c]));
                        lambda = Math.Max(lambda * .3, 1e-7);
                        break;
                    }
                    lambda *= 10;
                }
                Iterations++;
                if (!taken || largest < 1e-6 || drop < 1e-14 + 1e-9 * cost)
                    break;
            }
            return x;
        }

        /// <summary>Writes the small skeleton's turns that changed into <paramref name="local"/> and refreshes <paramref name="model"/> from the highest one down.</summary>
        private void Write(MotionTransform[] local, MotionTransform[] model)
        {
            var top = -1;
            for (var i = 1; i < bones.Length; i++)
                if (locals[i].Rotation != local[bones[i]].Rotation)
                {
                    local[bones[i]] = local[bones[i]] with { Rotation = locals[i].Rotation };
                    if (top < 0)
                        top = bones[i];
                }
            if (top >= 0)
                PinSolver.Refresh(skeleton, local, model, top);
        }

        /// <summary>The small skeleton's model space from <see cref="locals"/>.</summary>
        private void Forward()
        {
            models[0] = locals[0];
            for (var i = 1; i < bones.Length; i++)
                models[i] = MotionMath.Compose(models[mini.Bones[i].Parent], locals[i]);
        }

        /// <summary><paramref name="rotation"/> brought into the joint's range (taking in where the drag began), then within its budget.</summary>
        private static Quaternion Kept(Joint joint, Quaternion rotation)
        {
            if (joint.Limit is { } limit && JointLimits.Angles(joint.Rest, rotation) is var angles && JointLimits.Excess(limit, angles, joint.StartAngles) > Inside)
                rotation = JointLimits.FromAngles(joint.Rest, JointLimits.Clamp(limit, angles, joint.StartAngles));
            var change = Quaternion.Normalize(Quaternion.Inverse(joint.Start) * rotation);
            var angle = Angle(change);
            return angle <= joint.Budget ? rotation : Quaternion.Normalize(joint.Start * MotionMath.Pow(change, joint.Budget / angle));
        }

        private static Vector3 Point((int From, int To, float T) sample, ReadOnlySpan<MotionTransform> model) =>
            Vector3.Lerp(model[sample.From].Position, model[sample.To].Position, sample.T);

        /// <summary>How much the body counts at <paramref name="point"/>: none at the aim, which may well lie on or in the body, all of it from a torso's width away.</summary>
        private float Fade(Vector3 point) => MotionMath.SmoothStep(Math.Clamp(Vector3.Distance(point, aim) / clear, 0, 1));
    }

    /// <summary>The bend from straight of a limb whose upper and lower bones run along <paramref name="upper"/> and <paramref name="lower"/>, about <paramref name="axis"/>, in radians.</summary>
    private static float BendOf(Vector3 upper, Vector3 lower, Vector3 axis) =>
        MathF.Atan2(Vector3.Dot(Vector3.Cross(upper, lower), axis), Vector3.Dot(upper, lower));

    /// <summary><paramref name="vector"/> (a rotation vector) shortened smoothly so it never reaches <paramref name="budget"/> radians: about itself while small.</summary>
    private static Vector3 Squash(Vector3 vector, float budget)
    {
        var length = vector.Length();
        return !float.IsFinite(budget) || length < 1e-9f ? vector : vector * (budget * MathF.Tanh(length / budget) / length);
    }

    /// <summary>
    /// The residual of a back bone or the clavicle pressing into its <paramref name="budget"/> (radians), its squashed turn
    /// <paramref name="turned"/> and its unknowns <paramref name="unknowns"/> long: none below <see cref="PressFrom"/> of the budget, growing
    /// as the square to <see cref="PressWeight"/> at the whole of it, so as the joints near their budgets the hand starts falling short of an
    /// aim past the whole chain's reach and each joint eases into its budget over a few centimetres of the aim, the whole chain's soft zone; and
    /// a wall past <see cref="WallAt"/> budgets in the unknowns, where the squash no longer turns the joint, so an aim far out of reach still
    /// has one best place for them. (Without it the posture alone, a few tenths of a millimetre of the hand's miss to a whole budget, let the
    /// joints run at full speed into their budgets and stop dead: the last one with budget left spent most of it in one step of an in-game drag,
    /// 9° of the clavicle's last 10.6° sideways on a game rig, and the unknowns ran off past reach, the solve never settling.)
    /// </summary>
    private static float Pressing(float turned, float unknowns, float budget)
    {
        var over = Math.Max(0, turned / budget - PressFrom) / (1 - PressFrom);
        return PressWeight * over * over + WallWeight * Math.Max(0, unknowns / budget - WallAt);
    }

    /// <summary>The rotation a rotation vector stands for.</summary>
    private static Quaternion Exp(Vector3 vector)
    {
        var angle = vector.Length();
        return angle < 1e-9f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(vector / angle, angle);
    }

    /// <summary>The palm's facing: the hand's own Z (square to its length and to the knuckle line), in model space.</summary>
    private static Vector3 Facing(Quaternion rotation) => Vector3.Transform(Vector3.UnitZ, Quaternion.Normalize(rotation));

    /// <summary>A rotation's angle in radians, the short way round.</summary>
    private static float Angle(Quaternion q)
    {
        q = Quaternion.Normalize(q);
        return 2 * MathF.Atan2(new Vector3(q.X, q.Y, q.Z).Length(), MathF.Abs(q.W));
    }

    /// <summary>Solves <paramref name="matrix"/> (n by n, symmetric, overwritten) times x = <paramref name="b"/> by Cholesky; false when it isn't positive definite.</summary>
    private static bool Cholesky(double[] matrix, double[] b, double[] x, int n)
    {
        for (var i = 0; i < n; i++)
            for (var j = 0; j <= i; j++)
            {
                var sum = matrix[i * n + j];
                for (var k = 0; k < j; k++)
                    sum -= matrix[i * n + k] * matrix[j * n + k];
                if (i == j)
                {
                    if (!(sum > 1e-18))
                        return false;
                    matrix[i * n + i] = Math.Sqrt(sum);
                }
                else
                    matrix[i * n + j] = sum / matrix[j * n + j];
            }
        for (var i = 0; i < n; i++)
        {
            var sum = b[i];
            for (var k = 0; k < i; k++)
                sum -= matrix[i * n + k] * x[k];
            x[i] = sum / matrix[i * n + i];
        }
        for (var i = n - 1; i >= 0; i--)
        {
            var sum = x[i];
            for (var k = i + 1; k < n; k++)
                sum -= matrix[k * n + i] * x[k];
            x[i] = sum / matrix[i * n + i];
        }
        return true;
    }
}
