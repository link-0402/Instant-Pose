using System.Numerics;
using InstantPose.Camera;

namespace InstantPose.Game;

/// <summary>How much of the subject a shot shows.</summary>
internal enum FramingShot
{
    Face,
    Bust,
    Half,
    Full,
    Group,
}

/// <summary>The side the camera stands on, left and right being the subject's own.</summary>
internal enum FramingFrom
{
    Front,
    FrontLeft,
    FrontRight,
    Left,
    Right,
    Back,
}

/// <summary>How high the camera stands: at the subject's eyes, or looking up or down at it.</summary>
internal enum FramingHeight
{
    Eye,
    Low,
    High,
}

/// <summary>One actor to frame: its posed bones in the world by name, and where its skeleton stands and how it is turned.</summary>
internal sealed record FramedBody(IReadOnlyDictionary<string, Vector3> Bones, Vector3 Position, Quaternion Rotation);

/// <summary>A ball a shot has to show: a bone with the flesh, hair or shoe round it, in metres.</summary>
internal readonly record struct FramedPoint(Vector3 At, float Radius);

/// <summary>
/// The camera a shot is planned for: its values and setup, the user's roll, whether it flies (a free camera, no distance limits), the game
/// view's size in pixels and the frame in it to fill (the whole view, or the aspect mask's).
/// </summary>
internal readonly record struct FramingCamera(CameraValues Now, CameraSetup Setup, float Roll, bool Free, Vector2 View, GuideRect Frame);

/// <summary>
/// What a shot writes (<see cref="CameraList.Frame"/>): where the camera goes and looks, its distance from the subject, the FoV offset and the
/// orthographic height, null to leave each as it is.
/// </summary>
internal readonly record struct CameraShot(FreePose Pose, float Distance, float? Zoom, float? OrthoHeight);

/// <summary>
/// One-click framing: where the camera has to stand for a shot of one or more posed actors, seen from a side and a height, so that what the shot
/// shows (<see cref="Points"/>) fills the frame. The front is where the chest faces, level with the ground (<see cref="Facing"/>). The fit
/// (<see cref="Fit"/>) works on the picture's own axes as the camera rolls them (<see cref="FreeCameraMotion.ViewRoll"/>), so portrait's quarter
/// turn, which lays a standing body along the view's width, needs no case of its own. No game access: the offline tests compile this file.
/// </summary>
internal static class CameraFraming
{
    /// <summary>The part of the frame's width and height a shot may fill: 4 % left free on each side.</summary>
    public const float Fill = .92f;

    /// <summary>How far Low looks up and High looks down, radians.</summary>
    public const float LowPitch = 20 * MathF.PI / 180, HighPitch = -25 * MathF.PI / 180;

    /// <summary>How far the camera stays above the ground the subject stands on, metres.</summary>
    public const float GroundRoom = .12f;

    public const string NoSubject = "No actor to frame yet.";
    public const string NotRead = "Couldn't read the actor's bones.";
    public const string NoHead = "This actor's skeleton doesn't fit that shot, so its whole body is framed.";
    public const string AimOff = "Aiming at bones is off now, so the shot stays put.";

    // The steepest the camera pitches for its height, a steadying limit for a subject close by.
    private const float MaxPitch = 60 * MathF.PI / 180;

    // The height settles with the distance and the frame's centre over a few rounds.
    private const int Rounds = 12;

    // The spine from the hips to the head, whose length (0.447 m on a Miqo'te) sizes the room left round the other bones.
    private static readonly string[] Spine = ["j_kosi", "j_sebo_b", "j_sebo_c", "j_kubi", "j_kao"];
    private const float SpineLength = .447f;

    // The bones a full body shows apart from the head, by how their names begin: no weapons, skirts, helpers or roots.
    private static readonly string[] Limbs =
    [
        "j_kosi", "j_sebo_", "j_kubi", "j_sako_", "j_ude_", "j_te_", "j_asi_", "iv_asi_", "j_oya_", "j_hito_", "j_naka_", "j_kusu_", "j_ko_",
        "iv_hito_", "iv_naka_", "iv_kusu_", "iv_ko_", "n_sippo_", "j_mimi_", "j_zer",
    ];

    /// <summary>The focal length a shot sets, millimetres.</summary>
    public static float Focal(FramingShot shot) => shot switch
    {
        FramingShot.Face or FramingShot.Bust => 85,
        FramingShot.Group => 35,
        _ => 50,
    };

    /// <summary>
    /// The shot of <paramref name="bodies"/> for <paramref name="camera"/>, with a note when a distance limit, a missing bone or bone tracking
    /// changes it, or why there is none. <paramref name="setLens"/> sets the shot's focal length first (an orthographic view keeps its own); the
    /// distance is what fits then, held inside the limits of a camera that orbits. An orthographic view fits by its height instead.
    /// </summary>
    public static (CameraShot? Shot, string? Note, string? Problem) Plan(IReadOnlyList<FramedBody> bodies, FramingShot shot, FramingFrom from,
        FramingHeight height, bool setLens, FramingCamera camera)
    {
        if (bodies.Count == 0)
            return (null, null, NoSubject);
        var points = new List<FramedPoint>();
        var whole = true;
        foreach (var body in bodies)
            whole &= Points(body, shot, points);
        if (points.Count == 0)
            return (null, null, NotRead);

        var (now, setup) = (camera.Now, camera.Setup);
        float? zoom = setLens && !setup.Ortho ? CameraLens.FoV(Focal(shot)) - now.FoV : null;
        var up = MathF.Tan((now.FoV + (zoom ?? now.Zoom)) / 2);
        // The frame's half sides at one metre, the FoV being the view's height.
        var half = camera.Frame.Size / camera.View * new Vector2(up * camera.View.X / camera.View.Y, up) * Fill;
        var bound = !camera.Free && setup.Fixed == null;
        float Held(float distance) => bound ? CameraMaths.Clamp(distance, now.MinDistance, now.MaxDistance) : distance;

        var ground = bodies.Min(body => body.Position.Y) + GroundRoom;
        var eyes = MathF.Max(ground, bodies.Average(Eyes));
        var yaw = CameraMaths.Wrap(Facing(bodies) + Turn(from) + MathF.PI);
        var look = new FreePose(default, yaw, height switch { FramingHeight.Low => LowPitch, FramingHeight.High => HighPitch, _ => 0 });
        var roll = FreeCameraMotion.ViewRoll(camera.Roll, setup.Portrait);
        var fit = Fit(points, look, roll, half, setup.Ortho);
        for (var round = 0; round < Rounds; round++)
        {
            var distance = Held(fit.Distance);
            float To(float y) => Math.Clamp(MathF.Asin(Math.Clamp((fit.Aim.Y - y) / distance, -1, 1)), -MaxPitch, MaxPitch);
            var pitch = height switch { FramingHeight.Low => LowPitch, FramingHeight.High => HighPitch, _ => To(eyes) };
            look = look with { Pitch = MathF.Min(pitch, To(ground)) };
            fit = Fit(points, look, roll, half, setup.Ortho);
        }

        var stands = Held(fit.Distance);
        var pose = look with { Position = fit.Aim - FreeCameraMotion.Forward(look) * stands };
        if (!FreeCameraMotion.Finite(pose))
            return (null, null, NotRead);
        var notes = new List<string>();
        if (!whole)
            notes.Add(NoHead);
        if (!setup.Ortho && MathF.Abs(stands - fit.Distance) > .01f * fit.Distance)
            notes.Add($"Distance stops at {stands:0.##}, so the shot is {(stands > fit.Distance ? "wider" : "tighter")}." +
                      (setup.DelimitDistance ? string.Empty : $" Turn on Wider distance range to go {(stands > fit.Distance ? "closer" : "farther")}."));
        if (!camera.Free && setup.Track?.Mode == CameraTrackMode.Aim)
            notes.Add(AimOff);
        // The frame's half sides at one metre are tan(FoV / 2) of the view's half height, which an orthographic view gives in metres.
        float? tall = setup.Ortho ? CameraOrtho.Clamp(2 * fit.Flat * up) : null;
        return (new CameraShot(pose, stands, zoom, tall), notes.Count > 0 ? string.Join(" ", notes) : null, null);
    }

    /// <summary>
    /// What <paramref name="shot"/> shows of <paramref name="body"/>, added to <paramref name="into"/>: the head (<see cref="Head"/>) alone, with
    /// the shoulders down to the chest, with the elbows down to the tops of the thighs, or with every limb, the tail and the ears. A skeleton
    /// without the bones a shot is measured by shows all it has instead, and false.
    /// </summary>
    public static bool Points(FramedBody body, FramingShot shot, List<FramedPoint> into)
    {
        var bones = body.Bones;
        var size = Size(bones);
        bool Add(string name, float radius)
        {
            if (!bones.TryGetValue(name, out var at) || !CameraMaths.Finite(at))
                return false;
            into.Add(new FramedPoint(at, radius * size));
            return true;
        }
        bool Pair(string name, float radius) => Add(name + "_l", radius) & Add(name + "_r", radius);

        var start = into.Count;
        if (Head(bones) is { } head)
        {
            into.Add(head.Ball);
            if (head.Chin is { } chin)
                into.Add(chin);
            var found = shot switch
            {
                FramingShot.Face => true,
                FramingShot.Bust => Pair("j_ude_a", .07f) && Add("j_sebo_b", .02f),
                FramingShot.Half => Pair("j_ude_a", .07f) && Pair("j_ude_b", .06f) && Pair("j_asi_a", .08f),
                _ => bones.ContainsKey("j_kosi") && bones.ContainsKey("j_asi_d_l") && bones.ContainsKey("j_asi_d_r"),
            };
            if (found && shot is FramingShot.Full or FramingShot.Group)
                foreach (var name in bones.Keys.Where(name => Limbs.Any(limb => name.StartsWith(limb, StringComparison.Ordinal))))
                    Add(name, name.Contains("asi_", StringComparison.Ordinal) ? .06f : .05f);
            if (found)
                return true;
        }
        into.RemoveRange(start, into.Count - start);
        var all = bones.Where(bone => bone.Key is not ("n_root" or "n_throw") && CameraMaths.Finite(bone.Value)).Select(bone => bone.Value).ToList();
        if (all.Count == 0)
            return false;
        // No measure of its flesh: a part of its own size.
        var room = MathF.Max(.05f, .06f * Vector3.Distance(all.Aggregate(Vector3.Min), all.Aggregate(Vector3.Max)));
        into.AddRange(all.Select(at => new FramedPoint(at, room)));
        return shot is FramingShot.Full or FramingShot.Group;
    }

    /// <summary>
    /// The head as a ball round the middle of the skull, hair included, with the chin and the eyes when the face has them. The eyes sit halfway
    /// up a head, so the ball's radius is one and a half times the way from the chin to them; without a face, the neck bone's length stands in
    /// for that. Null without the head and neck bones.
    /// </summary>
    private static (FramedPoint Ball, FramedPoint? Chin, Vector3 Eyes)? Head(IReadOnlyDictionary<string, Vector3> bones)
    {
        if (!bones.TryGetValue("j_kao", out var kao) || !bones.TryGetValue("j_kubi", out var neck) || !CameraMaths.Finite(kao) || !CameraMaths.Finite(neck))
            return null;
        var unit = Vector3.Distance(kao, neck);
        if (!(unit > 1e-4f))
            return null;
        var up = (kao - neck) / unit;
        if (!bones.TryGetValue("j_f_eye_l", out var left) || !bones.TryGetValue("j_f_eye_r", out var right))
            return (new FramedPoint(kao + up * (.8f * unit), 1.5f * unit), null, kao + up * (.8f * unit));
        var eyes = (left + right) / 2;
        var reach = Vector3.Distance(eyes, kao);
        unit = .8f * reach;
        FramedPoint? chin = null;
        // A chin bone somewhere else (another kind of face) is no measure.
        if (bones.TryGetValue("j_f_dago", out var low) && Vector3.Distance(eyes, low) is var face && face > .4f * reach && face < 1.5f * reach)
        {
            unit = face;
            up = (eyes - low) / face;
            chin = new FramedPoint(low, .3f * unit);
        }
        return (new FramedPoint(kao + up * Vector3.Dot(eyes - kao, up), 1.5f * unit), chin, eyes);
    }

    /// <summary>The height of a body's eyes, else of its head, else of the middle of its bones.</summary>
    private static float Eyes(FramedBody body) =>
        Head(body.Bones)?.Eyes.Y ?? body.Bones.Values.Where(CameraMaths.Finite).Select(at => at.Y).DefaultIfEmpty(body.Position.Y).Average();

    /// <summary>The body's size against a Miqo'te's, by its spine, whose bones keep their length however it bends; 1 without one.</summary>
    private static float Size(IReadOnlyDictionary<string, Vector3> bones)
    {
        var found = Spine.Where(bones.ContainsKey).Select(name => bones[name]).ToList();
        var length = found.Zip(found.Skip(1), Vector3.Distance).Sum();
        return found.Count == Spine.Length && length > 1e-3f ? length / SpineLength : 1;
    }

    /// <summary>The turn from the front to the side the camera stands on: positive to the subject's left.</summary>
    private static float Turn(FramingFrom from) => from switch
    {
        FramingFrom.FrontLeft => MathF.PI / 4,
        FramingFrom.FrontRight => -MathF.PI / 4,
        FramingFrom.Left => MathF.PI / 2,
        FramingFrom.Right => -MathF.PI / 2,
        FramingFrom.Back => MathF.PI,
        _ => 0,
    };

    /// <summary>
    /// The yaw a subject faces: each body's own (<see cref="Facing(FramedBody)"/>) taken together. Bodies that face each other have none
    /// together: then square to the line from the first to the one farthest from it, so they are seen side on.
    /// </summary>
    public static float Facing(IReadOnlyList<FramedBody> bodies)
    {
        var sum = Vector3.Zero;
        foreach (var body in bodies)
            sum += Level(Facing(body));
        if (sum.Length() < .3f * bodies.Count)
        {
            var line = bodies.Select(body => body.Position - bodies[0].Position).MaxBy(way => new Vector2(way.X, way.Z).LengthSquared());
            var across = new Vector3(line.Z, 0, -line.X);
            if (across.LengthSquared() > 1e-6f)
                sum = Vector3.Dot(across, sum) < 0 ? -across : across;
        }
        return MathF.Atan2(sum.X, sum.Z);
    }

    /// <summary>
    /// The yaw the chest faces: square to the line from the right shoulder to the left and to the upper back, made level. With the chest facing
    /// nearly up or down (lying, on all fours), or without those bones, the way the actor itself is turned.
    /// </summary>
    public static float Facing(FramedBody body)
    {
        var bones = body.Bones;
        if (bones.TryGetValue("j_ude_a_l", out var left) && bones.TryGetValue("j_ude_a_r", out var right) && bones.TryGetValue("j_kubi", out var top) &&
            bones.TryGetValue("j_sebo_b", out var low))
        {
            var chest = Vector3.Cross(left - right, top - low);
            if (chest.Length() > 1e-6f && new Vector2(chest.X, chest.Z).Length() >= .5f * chest.Length())
                return MathF.Atan2(chest.X, chest.Z);
        }
        var turn = Quaternion.Normalize(body.Rotation);
        var ahead = Vector3.Transform(Vector3.UnitZ, turn);
        // The actor itself tipped over: square to its left, which is level then.
        if (new Vector2(ahead.X, ahead.Z).Length() < .5f)
            ahead = Vector3.Cross(Vector3.Transform(Vector3.UnitX, turn), Vector3.UnitY);
        return MathF.Atan2(ahead.X, ahead.Z);
    }

    private static Vector3 Level(float yaw) => new(MathF.Sin(yaw), 0, MathF.Cos(yaw));

    /// <summary>
    /// The nearest a camera looking as <paramref name="look"/>, its picture rolled by <paramref name="roll"/>, can stand with every ball of
    /// <paramref name="points"/> inside a frame of half sides <paramref name="half"/> at one metre: the point it aims at, level in depth with
    /// the balls' middle, its distance from there, and <c>Flat</c>, how many times <paramref name="half"/> the balls reach without perspective.
    /// Each side of the frame is a plane through the camera; the two opposite ones leave one distance and one centre where both touch. With
    /// <paramref name="ortho"/> the centre is the balls' own, as a view without perspective shows them.
    /// </summary>
    private static (Vector3 Aim, float Distance, float Flat) Fit(List<FramedPoint> points, FreePose look, float roll, Vector2 half, bool ortho)
    {
        var forward = FreeCameraMotion.Forward(look);
        var up = FreeCameraMotion.Up(look, roll);
        var right = Vector3.Cross(forward, up);
        var middle = (points.Select(point => point.At).Aggregate(Vector3.Min) + points.Select(point => point.At).Aggregate(Vector3.Max)) / 2;
        (float Centre, float Distance, float Flat) Side(Vector3 axis, float slope)
        {
            var lean = MathF.Sqrt(1 + slope * slope);
            float most = float.MinValue, least = float.MaxValue, high = float.MinValue, low = float.MaxValue;
            foreach (var (at, radius) in points)
            {
                var (side, depth) = (Vector3.Dot(at - middle, axis), Vector3.Dot(at - middle, forward));
                most = MathF.Max(most, side - slope * depth + radius * lean);
                least = MathF.Min(least, side + slope * depth - radius * lean);
                high = MathF.Max(high, side + radius);
                low = MathF.Min(low, side - radius);
            }
            return (ortho ? (high + low) / 2 : (most + least) / 2, (most - least) / (2 * slope), (high - low) / (2 * slope));
        }
        var (across, wide, flatWide) = Side(right, half.X);
        var (along, tall, flatTall) = Side(up, half.Y);
        // Never inside a ball, however wide the lens.
        var clear = points.Max(point => point.Radius - Vector3.Dot(point.At - middle, forward)) + .1f;
        return (middle + right * across + up * along, MathF.Max(clear, MathF.Max(wide, tall)), MathF.Max(flatWide, flatTall));
    }
}
