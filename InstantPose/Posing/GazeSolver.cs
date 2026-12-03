using System.Collections.Immutable;
using System.Numerics;
using InstantPose.Game;

namespace InstantPose.Posing;

/// <summary>What one frame's gaze turned, in degrees: the back's yaw (signed, about its own up), the head's facing, the eyes' larger turn; null for a part not turned.</summary>
internal readonly record struct GazeTurns(float? Body, float? Head, float? Eyes);

/// <summary>
/// The side one actor's back and head last turned toward (+1 toward their left of forward as the yaw counts, -1 the other way, 0 not yet), so a
/// spot near straight behind keeps them on it: the idle sway carries the spot across the line behind each moment, and without this the head
/// would swing from one limit to the other. Kept by the writer per aimed actor, dropped with its gaze.
/// </summary>
internal struct GazeSides
{
    public int Back, Head;
}

/// <summary>
/// The gaze's turn of a body skeleton, a per-frame overlay the writer puts on the pose before the edits. The bones are the game's look-at
/// groups (vault, Spawning and Look-At): the back (<c>j_sebo_c</c>) turns about its own up only, by the game's gain (0.309) of the sideways
/// angle to the spot, that angle eased into the game's limit (±54.6°); the neck and head (<c>j_kubi</c>, <c>j_kao</c>) turn the head toward
/// the spot as Instant Edit's look-at does (<c>Services/Animations/Motion/MotionLook.cs</c>, <c>MotionLooks.Turn</c>: the smallest turn of the
/// head's forward, shared over the bones bottom first, the last closing the angle), the spot first eased into the neck's range about where
/// the head sits on the back at rest, so a spot behind never turns it past that. Works on the path from the skeleton's root to the head as a
/// small skeleton of its own, read live each frame; the edits on bones above the lowest turned bone are played on it first, so the aim holds
/// under them, and those on the turned bones and below add on top in the writer. Its only state is the side a spot near straight behind
/// turns to (<see cref="GazeSides"/>), handed in: the same pose, spot and sides give the same turn. Pure; the offline tests compile this file.
/// </summary>
internal sealed class GazeRig
{
    public const string Back = "j_sebo_c", Neck = "j_kubi", Head = PinChains.Head;

    /// <summary>The game's backbone group: the sideways angle followed, in degrees, and the share of it the back turns.</summary>
    public const float BackLimit = 54.6f, BackGain = 0.309f;

    /// <summary>How far the head turns from where it sits on the back at rest, in degrees: sideways, up and down.</summary>
    public const float HeadYawLimit = 75, HeadUpLimit = 40, HeadDownLimit = 50;

    /// <summary>How near straight behind, in degrees, a spot keeps the back and the head on the side they last turned toward (<see cref="GazeSides"/>).</summary>
    public const float BehindMargin = 10;

    // MotionLook's share of a limit over which a turn eases into it, and its shares of the neck and head.
    private const float SoftShare = .25f, NeckShare = .25f, HeadShare = .60f;
    private const float Tiny = 1e-6f, Degree = MathF.PI / 180;

    private readonly MotionTransform[] local, model, liveLocal;
    private readonly Quaternion[] liveRotation;
    private readonly Vector3 backUp, backForward;
    // The head's model rotation under the back's, at rest: where the head sits on the back.
    private readonly Quaternion headOnBack;

    private GazeRig(SkeletonDescription chain, ImmutableArray<int> bones, int back, int neck, int head)
    {
        Chain = chain;
        Bones = bones;
        BackAt = back;
        NeckAt = neck;
        HeadAt = head;
        local = new MotionTransform[bones.Length];
        model = new MotionTransform[bones.Length];
        liveLocal = new MotionTransform[bones.Length];
        liveRotation = new Quaternion[bones.Length];
        var rest = chain.RestModel();
        var headRest = Quaternion.Normalize(rest[head].Rotation);
        var backRest = Quaternion.Normalize(rest[back].Rotation);
        HeadForward = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, Quaternion.Inverse(headRest)));
        HeadUp = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, Quaternion.Inverse(headRest)));
        backForward = Vector3.Normalize(Vector3.Transform(Vector3.UnitZ, Quaternion.Inverse(backRest)));
        backUp = Vector3.Normalize(Vector3.Transform(Vector3.UnitY, Quaternion.Inverse(backRest)));
        headOnBack = Quaternion.Normalize(Quaternion.Inverse(backRest) * headRest);
    }

    /// <summary>The path from the body's root to the head, root first, as its own skeleton (every parent on it).</summary>
    public SkeletonDescription Chain { get; }

    /// <summary>Each chain bone's index in the body partial.</summary>
    public ImmutableArray<int> Bones { get; }

    /// <summary>The back, neck and head on the chain.</summary>
    public int BackAt { get; }

    public int NeckAt { get; }

    public int HeadAt { get; }

    /// <summary>The head's forward and up in its own space: the directions that point along the character's forward (+Z) and up (+Y) at rest (MotionLook's <c>Axes</c>).</summary>
    public Vector3 HeadForward { get; }

    public Vector3 HeadUp { get; }

    /// <summary>Why a gaze can't turn this body, or null: it needs the back, neck and head, the head below the neck below the back, and the reference pose.</summary>
    public static string? Problem(SkeletonDescription? body)
    {
        if (body == null)
            return "Gaze can't turn this actor: its skeleton's reference pose couldn't be read.";
        int back = Find(body, Back), neck = Find(body, Neck), head = Find(body, Head);
        string[] missing = [.. new[] { (Name: Back, At: back), (Name: Neck, At: neck), (Name: Head, At: head) }.Where(bone => bone.At < 0).Select(bone => bone.Name)];
        if (missing.Length > 0)
            return $"Gaze can't turn this actor: its skeleton has no {string.Join(", ", missing)}.";
        if (!PinChains.IsBelow(body, head, neck) || !PinChains.IsBelow(body, neck, back))
            return $"Gaze can't turn this actor: its {Head} doesn't hang from its {Neck} and {Back}.";
        return null;
    }

    /// <summary>The rig for <paramref name="body"/>, or null with <see cref="Problem"/>'s reason.</summary>
    public static GazeRig? Build(SkeletonDescription? body, out string? problem)
    {
        problem = Problem(body);
        if (problem != null)
            return null;
        var path = new List<int>();
        for (var at = Find(body!, Head); at >= 0; at = body!.Bones[at].Parent)
            path.Add(at);
        path.Reverse();
        // The turned bones are kept as bits of an int.
        if (path.Count > 31)
        {
            problem = $"Gaze can't turn this actor: its {Head} hangs {path.Count} bones deep.";
            return null;
        }
        var chain = Path(body!, path);
        return new GazeRig(chain, [.. path], path.IndexOf(Find(body!, Back)), path.IndexOf(Find(body!, Neck)), path.Count - 1);
    }

    /// <summary>The bones <paramref name="path"/> names (indices in <paramref name="skeleton"/>, each one's parent before it) as a skeleton of their own.</summary>
    internal static SkeletonDescription Path(SkeletonDescription skeleton, IReadOnlyList<int> path)
    {
        var bones = ImmutableArray.CreateBuilder<SkeletonBone>(path.Count);
        for (var i = 0; i < path.Count; i++)
        {
            var parent = skeleton.Bones[path[i]].Parent;
            bones.Add(skeleton.Bones[path[i]] with { Parent = (short)(parent < 0 ? -1 : IndexOf(path, parent)) });
        }
        return new SkeletonDescription(skeleton.Name, bones.MoveToImmutable());
    }

    private static int IndexOf(IReadOnlyList<int> path, int bone)
    {
        for (var i = 0; i < path.Count; i++)
            if (path[i] == bone)
                return i;
        return -1;
    }

    /// <summary>The chain's place of the body partial's bone <paramref name="bone"/>, or -1 off the chain.</summary>
    public int At(int bone) => bone < 0 ? -1 : Bones.IndexOf(bone);

    /// <summary>
    /// Works out one frame's turn toward <paramref name="aim"/> (the body's model space) on the chain read live (<paramref name="live"/>, model
    /// space, root first), with the edits on the chain (<paramref name="edits"/>: chain place and offset, parents first) above the lowest bone
    /// <paramref name="parts"/> turns played first, as the writer plays them: the move, then the turn on the right, carried to the children.
    /// <paramref name="sides"/> is the actor's side memory, kept from its last frame and updated. Fills <paramref name="writes"/> with each
    /// turned bone (its index in the body partial) and the model rotation it takes in the live pose, parents first, for the writer to set before
    /// the edits, carried to the children; <paramref name="written"/> is how many. The eyes are <see cref="GazeEyes"/>'.
    /// </summary>
    public GazeTurns Solve(ReadOnlySpan<MotionTransform> live, ReadOnlySpan<(int At, BoneOffset Offset)> edits, Vector3 aim, GazeParts parts,
        ref GazeSides sides, Span<(int Bone, Quaternion Rotation)> writes, out int written)
    {
        written = 0;
        var body = (parts & GazeParts.Body) != 0;
        var head = (parts & GazeParts.Head) != 0;
        if (!body && !head || live.Length != Bones.Length || !Finite(aim))
            return default;
        live.CopyTo(model);
        for (var b = 0; b < model.Length; b++)
        {
            var parent = Chain.Bones[b].Parent;
            liveLocal[b] = parent < 0 ? model[b] : MotionMath.Relative(model[parent], model[b]);
        }
        liveLocal.CopyTo(local, 0);
        var lowest = body ? BackAt : NeckAt;
        foreach (var (at, offset) in edits)
            if ((uint)at < (uint)lowest)
                Play(Chain, local, model, at, offset);

        var turned = 0;
        float? backDegrees = null, headDegrees = null;
        if (body)
            backDegrees = TurnBack(aim, ref sides.Back, ref turned);
        if (head)
            headDegrees = TurnHead(aim, ref sides.Head, ref turned);

        // The turned bones' new local turns, set on the pose as read: the edits above them come after and carry them.
        for (var b = 0; b < model.Length; b++)
        {
            var parent = Chain.Bones[b].Parent;
            var turn = b >= lowest ? local[b].Rotation : liveLocal[b].Rotation;
            liveRotation[b] = parent < 0 ? Quaternion.Normalize(turn) : Quaternion.Normalize(liveRotation[parent] * turn);
            if ((turned & (1 << b)) != 0 && written < writes.Length)
                writes[written++] = (Bones[b], liveRotation[b]);
        }
        return new GazeTurns(backDegrees, headDegrees, null);
    }

    /// <summary>An edit played on a chain as the writer plays it: the move added in model space, then the turn on the right, both carried to the children.</summary>
    internal static void Play(SkeletonDescription chain, MotionTransform[] local, MotionTransform[] model, int at, BoneOffset offset)
    {
        if (offset.Position != Vector3.Zero)
        {
            var parent = chain.Bones[at].Parent;
            var moved = model[at] with { Position = model[at].Position + offset.Position };
            local[at] = local[at] with { Position = parent < 0 ? moved.Position : MotionMath.Relative(model[parent], moved).Position };
            PinSolver.Refresh(chain, local, model, at);
        }
        if (offset.Rotation != Quaternion.Identity)
            PinSolver.HoldTurn(chain, local, model, at, offset.ApplyRotation(model[at].Rotation));
    }

    /// <summary>The back's yaw about its own up: the game's gain of the sideways angle from the chest's forward to the spot, eased into its limit.</summary>
    private float? TurnBack(Vector3 aim, ref int side, ref int turned)
    {
        var rotation = Quaternion.Normalize(model[BackAt].Rotation);
        var axis = Vector3.Normalize(Vector3.Transform(backUp, rotation));
        var forward = Flat(Vector3.Transform(backForward, rotation), axis);
        var to = Flat(aim - model[HeadAt].Position, axis);
        if (forward.Length() < 1e-4f || to.Length() < 1e-4f)
            return 0;
        var sin = Vector3.Dot(axis, Vector3.Cross(forward, to));
        var cos = Vector3.Dot(forward, to);
        // Straight behind with no side kept: toward the side the head already faces, as MotionLook turns.
        var yaw = Held(MathF.Atan2(sin, cos), ref side, Vector3.Dot(axis, Vector3.Cross(forward, Facing())) < 0 ? -1 : 1);
        var angle = MathF.Sign(yaw) * Soft(MathF.Abs(yaw), BackLimit) * BackGain;
        if (MathF.Abs(angle) > Tiny)
            Turn(BackAt, Quaternion.CreateFromAxisAngle(axis, angle), ref turned);
        return angle / Degree;
    }

    /// <summary>
    /// MotionLook's turn of the neck and head toward the spot, eased into the neck's range about where the head sits on the back at rest:
    /// each bone, bottom first, takes its share of what is left, the head closing the angle. The spot is eased again from where the head
    /// stands at each bone's turn, as the neck's turn moves the head and with it the way to a spot nearby.
    /// </summary>
    private float? TurnHead(Vector3 aim, ref int side, ref int turned)
    {
        var start = Facing();
        var left = NeckShare + HeadShare;
        for (var i = 0; i < 2; i++)
        {
            var to = aim - model[HeadAt].Position;
            if (to.Length() < 1e-4f)
                break;
            var facing = Facing();
            var toward = Within(Vector3.Normalize(to), start, ref side);
            var step = Angle(facing, toward);
            var share = i == 0 ? NeckShare : HeadShare;
            if (i == 0)
                step *= share / left;
            left -= share;
            if (!(step > Tiny))
                continue;
            var axis = Vector3.Cross(facing, toward);
            axis = axis.Length() > 1e-4f ? Vector3.Normalize(axis) : Side(facing);
            Turn(i == 0 ? NeckAt : HeadAt, Quaternion.CreateFromAxisAngle(axis, step), ref turned);
        }
        return Angle(start, Facing()) / Degree;
    }

    /// <summary>
    /// The direction <paramref name="to"/> eased into the neck's range: its sideways and up-down angles from where the head would face sitting
    /// on the back as at rest, each softly held within <see cref="HeadYawLimit"/>, <see cref="HeadUpLimit"/> and <see cref="HeadDownLimit"/>. Near
    /// straight behind it keeps to <paramref name="side"/>, or with none kept, the side <paramref name="facing"/> is on.
    /// </summary>
    private Vector3 Within(Vector3 to, Vector3 facing, ref int side)
    {
        var neutral = Quaternion.Normalize(Quaternion.Normalize(model[BackAt].Rotation) * headOnBack);
        var forward = Vector3.Normalize(Vector3.Transform(HeadForward, neutral));
        var up = Vector3.Normalize(Vector3.Transform(HeadUp, neutral));
        var right = Vector3.Cross(up, forward);
        var yaw = Held(MathF.Atan2(Vector3.Dot(to, right), Vector3.Dot(to, forward)), ref side, Vector3.Dot(facing, right) < 0 ? -1 : 1);
        var pitch = MathF.Asin(Math.Clamp(Vector3.Dot(to, up), -1, 1));
        yaw = MathF.Sign(yaw) * Soft(MathF.Abs(yaw), HeadYawLimit);
        pitch = pitch >= 0 ? Soft(pitch, HeadUpLimit) : -Soft(-pitch, HeadDownLimit);
        return MathF.Cos(pitch) * (MathF.Cos(yaw) * forward + MathF.Sin(yaw) * right) + MathF.Sin(pitch) * up;
    }

    /// <summary>
    /// A sideways angle (radians, either way round) kept on <paramref name="side"/> while within <see cref="BehindMargin"/> of straight behind:
    /// one just past the line goes the long way round instead, so it eases into the limit on the kept side. Further round, the angle stands and
    /// its side is kept for next time. With no side kept, the angle's own side is taken and kept, or <paramref name="fallback"/> straight behind.
    /// </summary>
    internal static float Held(float yaw, ref int side, int fallback)
    {
        if (MathF.PI - MathF.Abs(yaw) >= BehindMargin * Degree)
        {
            if (yaw != 0)
                side = yaw > 0 ? 1 : -1;
            return yaw;
        }
        if (side == 0)
            side = MathF.PI - MathF.Abs(yaw) < 1e-4f ? fallback : yaw > 0 ? 1 : -1;
        return side > 0 == yaw > 0 ? yaw : side * (2 * MathF.PI - MathF.Abs(yaw));
    }

    /// <summary>MotionLook's <c>Side</c>: a spot straight ahead's opposite turns about the character's up, toward the side the head already faces.</summary>
    private Vector3 Side(Vector3 facing)
    {
        var up = Vector3.UnitY - Vector3.Dot(Vector3.UnitY, facing) * facing;
        if (up.Length() < 1e-3f)
        {
            up = Vector3.Transform(HeadUp, Quaternion.Normalize(model[HeadAt].Rotation));
            up -= Vector3.Dot(up, facing) * facing;
        }
        up = Vector3.Normalize(up);
        return facing.X < 0 ? -up : up;
    }

    private void Turn(int at, Quaternion turn, ref int turned)
    {
        PinSolver.HoldTurn(Chain, local, model, at, Quaternion.Normalize(turn * Quaternion.Normalize(model[at].Rotation)));
        turned |= 1 << at;
    }

    private Vector3 Facing() => Vector3.Normalize(Vector3.Transform(HeadForward, Quaternion.Normalize(model[HeadAt].Rotation)));

    /// <summary>The body's model space spot of a spot in the world: the skeleton stands scaled, turned, then moved to its place.</summary>
    public static Vector3 ToModel(Vector3 world, Vector3 position, Quaternion rotation, Vector3 scale)
    {
        var turned = Vector3.Transform(world - position, Quaternion.Inverse(Quaternion.Normalize(rotation)));
        return new Vector3(Divide(turned.X, scale.X), Divide(turned.Y, scale.Y), Divide(turned.Z, scale.Z));
    }

    /// <summary><paramref name="angle"/> (radians) eased into <paramref name="limit"/> degrees, as MotionLook eases a turn into its limit.</summary>
    internal static float Soft(float angle, float limit) => PinSolver.SoftDistance(angle, limit * Degree, limit * Degree * SoftShare);

    internal static float Angle(Vector3 a, Vector3 b) => MathF.Atan2(Vector3.Cross(a, b).Length(), Vector3.Dot(a, b));

    internal static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static Vector3 Flat(Vector3 value, Vector3 axis) => value - Vector3.Dot(value, axis) * axis;

    private static float Divide(float value, float by) => MathF.Abs(by) < 1e-6f ? value : value / by;

    private static int Find(SkeletonDescription skeleton, string name)
    {
        for (var b = 0; b < skeleton.Bones.Length; b++)
            if (skeleton.Bones[b].Name == name)
                return b;
        return -1;
    }
}

/// <summary>
/// The gaze's turn of the eyes (<c>j_f_eye_l</c>, <c>j_f_eye_r</c>), in the partial that holds them with its own <c>j_kao</c> (the face, whose
/// <c>j_kao</c> the writer sets to the body's after the edits). Each eye turns its forward, worked out from the head's through the rest pose,
/// toward the spot, eased into <see cref="Limit"/> about the head's forward, so the eyes stay within the head's view. Solved in the face as it
/// stands before it takes the body's head: the spot is carried into that frame, so the eyes aim right once it does. Pure; the offline tests
/// compile this file.
/// </summary>
internal sealed class GazeEyes
{
    public const string Left = "j_f_eye_l", Right = "j_f_eye_r";

    /// <summary>How far an eye turns from the head's forward, in degrees.</summary>
    public const float Limit = 30;

    private readonly Vector3 leftForward, rightForward;
    private readonly MotionTransform[] local, model;

    private GazeEyes(SkeletonDescription chain, ImmutableArray<int> bones, int head, int left, int right, Vector3 leftForward, Vector3 rightForward)
    {
        Chain = chain;
        Bones = bones;
        HeadAt = head;
        LeftAt = left;
        RightAt = right;
        this.leftForward = leftForward;
        this.rightForward = rightForward;
        local = new MotionTransform[bones.Length];
        model = new MotionTransform[bones.Length];
    }

    /// <summary>The bones from the partial's <c>j_kao</c> to both eyes, parents first, as a skeleton of their own, and each one's index in the partial.</summary>
    public SkeletonDescription Chain { get; }

    public ImmutableArray<int> Bones { get; }

    /// <summary>The <c>j_kao</c> and the eyes on the chain.</summary>
    public int HeadAt { get; }

    public int LeftAt { get; }

    public int RightAt { get; }

    /// <summary>The partial's index of the left and right eye.</summary>
    public int LeftIndex => Bones[LeftAt];

    public int RightIndex => Bones[RightAt];

    /// <summary>The first partial of <paramref name="model"/> that has the left eye (the face), or null.</summary>
    public static PartialSkeleton? In(Skeleton model)
    {
        foreach (var partial in model.Partials)
            if (partial != null && partial.IndexOf(Left) >= 0)
                return partial;
        return null;
    }

    /// <summary>Why the eyes can't turn in <paramref name="partial"/>, or null: it needs both eyes under a <c>j_kao</c>, and its reference pose.</summary>
    public static string? Problem(SkeletonDescription? partial)
    {
        if (partial == null)
            return "Gaze can't turn this actor's eyes: their skeleton's reference pose couldn't be read.";
        var index = MotionMath.Index(partial);
        if (!index.TryGetValue(Left, out var left) || !index.TryGetValue(Right, out var right))
            return $"Gaze can't turn this actor's eyes: its skeleton has no {Left} and {Right}.";
        if (!index.TryGetValue(GazeRig.Head, out var head) || !PinChains.IsBelow(partial, left, head) || !PinChains.IsBelow(partial, right, head))
            return $"Gaze can't turn this actor's eyes: they don't hang from a {GazeRig.Head}.";
        return null;
    }

    /// <summary>The eyes of <paramref name="partial"/>, with the body head's forward in its own space (<see cref="GazeRig.HeadForward"/>); null with <see cref="Problem"/>'s reason.</summary>
    public static GazeEyes? Build(SkeletonDescription? partial, Vector3 headForward, out string? problem)
    {
        problem = Problem(partial);
        if (problem != null)
            return null;
        var index = MotionMath.Index(partial!);
        int head = index[GazeRig.Head], left = index[Left], right = index[Right];
        // The paths from the j_kao down to each eye, in the partial's order (parents first).
        var path = new SortedSet<int>();
        foreach (var eye in new[] { left, right })
            for (var at = eye; at >= 0 && path.Add(at) && at != head;)
                at = partial!.Bones[at].Parent;
        int[] bones = [.. path];
        var chain = GazeRig.Path(partial!, bones);
        if (chain.Bones.Select((bone, i) => i == 0 ? bone.Parent >= 0 : bone.Parent < 0 || bone.Parent >= i).Any(wrong => wrong))
        {
            problem = "Gaze can't turn this actor's eyes: their bones don't come after their parents.";
            return null;
        }
        var rest = partial!.RestModel();
        return new GazeEyes(chain, [.. bones], Array.IndexOf(bones, head), Array.IndexOf(bones, left), Array.IndexOf(bones, right),
            Forward(rest, head, left, headForward), Forward(rest, head, right, headForward));
    }

    /// <summary>The chain's place of the partial's bone <paramref name="bone"/>, or -1 off the chain.</summary>
    public int At(int bone) => bone < 0 ? -1 : Bones.IndexOf(bone);

    /// <summary>An eye's forward in its own space: the head's forward carried through the eye's rest turn under the head.</summary>
    private static Vector3 Forward(MotionTransform[] rest, int head, int eye, Vector3 headForward)
    {
        var under = Quaternion.Normalize(Quaternion.Inverse(Quaternion.Normalize(rest[head].Rotation)) * Quaternion.Normalize(rest[eye].Rotation));
        return Vector3.Normalize(Vector3.Transform(headForward, Quaternion.Inverse(under)));
    }

    /// <summary>
    /// Both eyes' model rotations in the live pose, turned toward <paramref name="aim"/> (the body's model space). <paramref name="live"/> is the
    /// chain as it stands (model space, chain order); the edits on its bones above the eyes (<paramref name="edits"/>: chain place and offset,
    /// parents first) are played on it first, as the writer plays them after the gaze, so the eyes aim right under them; the eyes' own edits
    /// add on top. <paramref name="bodyHead"/> is the body's head the partial's <c>j_kao</c> takes after the edits (null in the body partial,
    /// where it is the <c>j_kao</c> itself). <paramref name="headForward"/> and <paramref name="headUp"/> are the head's in its own space. Returns
    /// the larger turn in degrees, or null when the spot sits in an eye or the chain doesn't fit.
    /// </summary>
    public float? Solve(ReadOnlySpan<MotionTransform> live, ReadOnlySpan<(int At, BoneOffset Offset)> edits, MotionTransform? bodyHead, Vector3 aim,
        Vector3 headForward, Vector3 headUp, out Quaternion leftRotation, out Quaternion rightRotation)
    {
        leftRotation = rightRotation = Quaternion.Identity;
        if (live.Length != Bones.Length)
            return null;
        leftRotation = live[LeftAt].Rotation;
        rightRotation = live[RightAt].Rotation;
        if (!GazeRig.Finite(aim))
            return null;
        live.CopyTo(model);
        for (var b = 0; b < model.Length; b++)
        {
            var parent = Chain.Bones[b].Parent;
            local[b] = parent < 0 ? model[b] : MotionMath.Relative(model[parent], model[b]);
        }
        foreach (var (at, offset) in edits)
            if ((uint)at < (uint)model.Length && at != LeftAt && at != RightAt)
                GazeRig.Play(Chain, local, model, at, offset);
        var head = model[HeadAt];
        var spot = Into(aim, bodyHead ?? head, head);
        var turn = Quaternion.Normalize(head.Rotation);
        var straight = Vector3.Normalize(Vector3.Transform(headForward, turn));
        var up = Vector3.Normalize(Vector3.Transform(headUp, turn));
        var leftDegrees = Eye(model[LeftAt], leftForward, spot, straight, up, out var leftTurned);
        var rightDegrees = Eye(model[RightAt], rightForward, spot, straight, up, out var rightTurned);
        if (leftDegrees is not { } l || rightDegrees is not { } r)
            return null;
        leftRotation = Live(live, LeftAt, leftTurned);
        rightRotation = Live(live, RightAt, rightTurned);
        return MathF.Max(l, r);
    }

    /// <summary>An eye's rotation solved with the edits played, as the live pose takes it: its turn under its parent, set under the parent as read.</summary>
    private Quaternion Live(ReadOnlySpan<MotionTransform> live, int eye, Quaternion solved)
    {
        var parent = Chain.Bones[eye].Parent;
        return Quaternion.Normalize(Quaternion.Normalize(live[parent].Rotation) * Quaternion.Inverse(Quaternion.Normalize(model[parent].Rotation)) *
            Quaternion.Normalize(solved));
    }

    private static float? Eye(MotionTransform eye, Vector3 forward, Vector3 spot, Vector3 straight, Vector3 up, out Quaternion rotation)
    {
        rotation = eye.Rotation;
        var want = spot - eye.Position;
        if (want.Length() < 1e-4f)
            return null;
        var angle = GazeRig.Angle(straight, want);
        var eased = GazeRig.Soft(angle, Limit);
        var axis = Vector3.Cross(straight, want);
        if (axis.Length() < 1e-4f * want.Length())
            axis = angle < MathF.PI / 2 ? Vector3.Zero : up;
        var direction = axis == Vector3.Zero ? straight : Vector3.Transform(straight, Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), eased));
        var now = Vector3.Normalize(Vector3.Transform(forward, Quaternion.Normalize(eye.Rotation)));
        rotation = Quaternion.Normalize(PinSolver.Between(now, direction) * Quaternion.Normalize(eye.Rotation));
        return GazeRig.Angle(now, direction) * 180 / MathF.PI;
    }

    /// <summary>
    /// <paramref name="point"/> carried from the frame where the partial's head stands at <paramref name="to"/>'s place to where it stands at
    /// <paramref name="from"/>'s: the same spot seen from the head as the partial has it now.
    /// </summary>
    public static Vector3 Into(Vector3 point, MotionTransform from, MotionTransform to) =>
        to.Position + Vector3.Transform(Vector3.Transform(point - from.Position, Quaternion.Inverse(Quaternion.Normalize(from.Rotation))),
            Quaternion.Normalize(to.Rotation));
}
