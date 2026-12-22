using System.Numerics;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using static InstantPose.Tests.CameraFlyScenarios;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// One-click framing (<see cref="CameraFraming"/>, <see cref="CameraList.Frame"/>) on the game rig (<see cref="RigFixture"/>) with a face added:
/// every shot of standing, tall, short, sitting and lying bodies, from every side and height, in landscape, portrait, a rolled view and the
/// aspect masks, projected as the overlay projects bones (the game's measured matrix through <see cref="PoseGizmo.Projection"/>, then
/// <see cref="PoseGizmo.Project"/>), lands inside the frame and fills it; the camera stands on the side asked for, at eye level and above the
/// ground; the lens box, the distance limits, an orthographic view and skeletons lacking bones; then on the fake game camera: a game camera
/// settles on the shot as one undo step, a free one goes at once, and locked, cutscene and hookless cameras refuse.
/// </summary>
internal static class FramingScenarios
{
    public static void Run()
    {
        Scenarios.Run(EveryShotFits);
        Scenarios.Run(AspectAndRoll);
        Scenarios.Run(Sides);
        Scenarios.Run(LyingFacesTheActorsWay);
        Scenarios.Run(Heights);
        Scenarios.Run(GroupFacing);
        Scenarios.Run(LensBox);
        Scenarios.Run(DistanceLimits);
        Scenarios.Run(Ortho);
        Scenarios.Run(MissingBones);
        Scenarios.Run(GameCameraSettles);
        Scenarios.Run(FixedAndTracked);
        Scenarios.Run(DefaultMakesCamera);
        Scenarios.Run(FreeCameraAtOnce);
        Scenarios.Run(SwitchedAwayWhileSettling);
        Scenarios.Run(Refusals);
    }

    private const float Degrees = 180 / MathF.PI;

    private static readonly Vector2 Screen = new(1920, 1080);

    /// <summary>The found camera with its distance limits out of the way.</summary>
    private static readonly CameraValues Wide = Found with { MinDistance = CameraMaths.WideDistance.X, MaxDistance = CameraMaths.WideDistance.Y };

    // ---- The bodies ----

    /// <summary>
    /// The rig's idle with <paramref name="turn"/> made to the bones it names (and all below them), a face's eyes and chin set on the head, placed in
    /// the world.
    /// </summary>
    private static FramedBody Body(Vector3 position, float yaw, float scale = 1, Quaternion? tip = null, bool face = true, params (string Bone, float Pitch)[] turn)
    {
        var rig = RigFixture.Miqote;
        var model = MotionMath.ModelSpace(rig.Skeleton, rig.Start);
        var places = model.Select(bone => bone.Position).ToArray();
        foreach (var (name, pitch) in turn)
        {
            var at = rig.At(name);
            var pivot = places[at];
            var below = new HashSet<int> { at };
            for (var i = at + 1; i < places.Length; i++)
                if (below.Contains(rig.Skeleton.Bones[i].Parent))
                    below.Add(i);
            foreach (var i in below)
                places[i] = pivot + Vector3.Transform(places[i] - pivot, Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch / Degrees));
        }
        var bones = new Dictionary<string, Vector3>();
        for (var i = 0; i < places.Length; i++)
            bones[rig.Skeleton.Bones[i].Name] = places[i];
        if (face)
        {
            var kao = bones["j_kao"];
            bones["j_f_eye_l"] = kao + new Vector3(.03f, .08f, .09f);
            bones["j_f_eye_r"] = kao + new Vector3(-.03f, .08f, .09f);
            bones["j_f_dago"] = kao + new Vector3(0, -.02f, .09f);
        }
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        var world = PoseGizmo.World(position, rotation, new Vector3(scale));
        // Tipped about the actor's spot, its feet's height kept above the ground.
        if (tip is { } tipped)
            foreach (var name in bones.Keys.ToList())
                bones[name] = Vector3.Transform(bones[name], tipped) + new Vector3(0, .12f, 0);
        return new FramedBody(bones.ToDictionary(bone => bone.Key, bone => Vector3.Transform(bone.Value, world)), position, rotation);
    }

    private static FramedBody Standing(float yaw = .7f) => Body(new Vector3(12, 3, -40), yaw);

    private static FramedBody Sitting() => Body(new Vector3(-5, 0, 8), 2.2f, turn: [("j_asi_a_l", -80), ("j_asi_a_r", -80), ("j_asi_b_l", 80), ("j_asi_b_r", 80)]);

    /// <summary>On its back, the head away from the way the actor faces.</summary>
    private static FramedBody OnBack() => Body(new Vector3(3, 1, 3), -1.1f, tip: Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2));

    private static FramedBody OnSide() => Body(new Vector3(3, 1, 3), -1.1f, tip: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));

    private static (string Name, FramedBody[] Bodies)[] Subjects() =>
    [
        ("standing", [Standing()]),
        ("tall", [Body(new Vector3(1, 0, 1), -2.5f, 1.35f)]),
        ("short", [Body(new Vector3(1, 0, 1), 3, .55f)]),
        ("without a face", [Body(new Vector3(1, 0, 1), 0, face: false)]),
        ("sitting", [Sitting()]),
        ("on its back", [OnBack()]),
        ("on its side", [OnSide()]),
        ("three together", [Standing(), Body(new Vector3(13.2f, 3, -40.4f), .2f, .55f), Body(new Vector3(11, 3.2f, -39), 1.5f, 1.35f)]),
    ];

    // ---- The picture, as the plugin projects it ----

    private static FramingCamera Camera(CameraValues? now = null, CameraSetup setup = default, float roll = 0, GuideAspect aspect = GuideAspect.None, Vector2? view = null,
        bool free = false) => new(now ?? Wide, setup, roll, free, view ?? Screen, CompositionGuides.Frame(view ?? Screen, aspect)!.Value);

    /// <summary>
    /// The game's own projection as measured (the vault's GPose camera note): row vectors, reversed depth without a far plane, the FoV vertical;
    /// orthographic by its height. Then as the overlay uses it.
    /// </summary>
    private static Matrix4x4 Projection(float fov, Vector2 view, float? ortho)
    {
        var game = default(Matrix4x4);
        game.M22 = ortho is { } height ? 2 / height : 1 / MathF.Tan(fov / 2);
        game.M11 = game.M22 * view.Y / view.X;
        if (ortho != null)
        {
            game.M33 = -1e-4f;
            game.M44 = 1;
        }
        else
        {
            game.M34 = -1;
            game.M43 = .1f;
        }
        return PoseGizmo.Projection(game, .1f, 10000);
    }

    /// <summary>
    /// The balls' bounds in the frame, 0 to 1 across and down it: each ball by where its edge lands along the picture's axes, seen from
    /// <paramref name="position"/> looking at <paramref name="lookAt"/> with <paramref name="up"/> up. Null with any behind the camera.
    /// </summary>
    private static (Vector2 Min, Vector2 Max)? Seen(IEnumerable<FramedPoint> points, Vector3 position, Vector3 lookAt, Vector3 up, float fov, float? ortho, FramingCamera camera)
    {
        var toClip = Matrix4x4.CreateLookAt(position, lookAt, up) * Projection(fov, camera.View, ortho);
        var (min, max) = (new Vector2(float.MaxValue), new Vector2(float.MinValue));
        foreach (var (at, radius) in points)
            for (var i = 0; i < 96; i++)
            {
                // Points spread evenly over the ball (a spiral from pole to pole).
                var y = 1 - (i + .5f) / 48;
                var (sin, cos) = MathF.SinCos(i * 2.399963f);
                var ring = MathF.Sqrt(1 - y * y);
                if (!PoseGizmo.Project(at + new Vector3(cos * ring, y, sin * ring) * radius, toClip, Vector2.Zero, camera.View, out var pixel))
                    return null;
                var part = (pixel - camera.Frame.Min) / camera.Frame.Size;
                (min, max) = (Vector2.Min(min, part), Vector2.Max(max, part));
            }
        return (min, max);
    }

    private static (Vector2 Min, Vector2 Max)? Seen(IEnumerable<FramedPoint> points, CameraShot shot, FramingCamera camera) =>
        Seen(points, shot.Pose.Position, FreeCameraMotion.LookAt(shot.Pose), FreeCameraMotion.Up(shot.Pose, FreeCameraMotion.ViewRoll(camera.Roll, camera.Setup.Portrait)),
            camera.Now.FoV + (shot.Zoom ?? camera.Now.Zoom), shot.OrthoHeight, camera);

    private static List<FramedPoint> Points(IEnumerable<FramedBody> bodies, FramingShot shot)
    {
        var points = new List<FramedPoint>();
        foreach (var body in bodies)
            CameraFraming.Points(body, shot, points);
        return points;
    }

    /// <summary>Everything the shot shows is inside the frame, and one side of it is filled.</summary>
    private static bool Fits((Vector2 Min, Vector2 Max)? seen) =>
        seen is var (min, max) && min.X >= 0 && min.Y >= 0 && max.X <= 1 && max.Y <= 1 && MathF.Max(max.X - min.X, max.Y - min.Y) is > .85f and < .93f;

    private static CameraShot Shot(IReadOnlyList<FramedBody> bodies, FramingShot shot, FramingFrom from, FramingHeight height, FramingCamera camera, bool lens = true)
    {
        var (planned, _, problem) = CameraFraming.Plan(bodies, shot, from, height, lens, camera);
        return planned ?? throw new InvalidOperationException(problem);
    }

    // ---- The plan ----

    static void EveryShotFits()
    {
        foreach (var (name, bodies) in Subjects())
            foreach (var portrait in new[] { false, true })
            {
                var camera = Camera(setup: new CameraSetup { Portrait = portrait });
                var wrong = new List<string>();
                foreach (var shot in Enum.GetValues<FramingShot>())
                    foreach (var from in Enum.GetValues<FramingFrom>())
                        foreach (var height in Enum.GetValues<FramingHeight>())
                        {
                            var planned = Shot(bodies, shot, from, height, camera);
                            var seen = Seen(Points(bodies, shot), planned, camera);
                            if (!Fits(seen))
                                wrong.Add($"{shot} {from} {height} {seen}");
                        }
                Assertions.Check(wrong.Count == 0, $"fits: {name} in {(portrait ? "portrait" : "landscape")}, every shot, side and height {string.Join("; ", wrong.Take(3))}");
            }
        // The hands, the feet and the ears' own bones, whatever the shot counts as its points.
        var body = Standing();
        string[] ends = ["j_kao", "j_mimi_l", "n_ear_a_l", "j_te_l", "j_te_r", "iv_naka_c_l", "j_asi_e_l", "j_asi_e_r", "n_sippo_e"];
        var tall = Camera(setup: new CameraSetup { Portrait = true });
        var bones = ends.Select(end => new FramedPoint(body.Bones[end], .02f));
        Assertions.Check(Enum.GetValues<FramingFrom>().All(from => Seen(bones, Shot([body], FramingShot.Full, from, FramingHeight.Eye, tall), tall) is var (min, max) &&
                         min.X > 0 && min.Y > 0 && max.X < 1 && max.Y < 1), "fits: a full body's head, hands, feet and tail from every side");
        // Portrait lays the body along the view's width, so the camera comes nearer.
        var (wide, upright) = (Shot([body], FramingShot.Full, FramingFrom.Front, FramingHeight.Eye, Camera()), Shot([body], FramingShot.Full, FramingFrom.Front, FramingHeight.Eye, tall));
        Assertions.Check(upright.Distance < wide.Distance * .7f, "fits: portrait brings a standing body's camera nearer");
        var across = Seen(Points([body], FramingShot.Full), upright, tall)!.Value;
        Assertions.Check(across.Max.X - across.Min.X > .85f, "fits: in portrait the body fills the view's width");
        var distances = new[] { FramingShot.Face, FramingShot.Bust, FramingShot.Half, FramingShot.Full }
            .Select(shot => Shot([body], shot, FramingFrom.Front, FramingHeight.Eye, Camera(), lens: false).Distance).ToArray();
        Assertions.Check(distances.Zip(distances.Skip(1)).All(pair => pair.First < pair.Second), "fits: with one lens, each shot stands farther back than the one before");
    }

    static void AspectAndRoll()
    {
        FramedBody[] bodies = [Standing()];
        foreach (var aspect in Enum.GetValues<GuideAspect>())
            foreach (var portrait in new[] { false, true })
                foreach (var view in new Vector2[] { new(1920, 1080), new(1080, 1920), new(3440, 1440) })
                {
                    var camera = Camera(setup: new CameraSetup { Portrait = portrait }, aspect: aspect, view: view);
                    Assertions.Check(Enum.GetValues<FramingShot>().All(shot => Fits(Seen(Points(bodies, shot), Shot(bodies, shot, FramingFrom.FrontLeft, FramingHeight.High, camera), camera))),
                        $"aspect: {aspect} in {view.X}x{view.Y}{(portrait ? ", portrait" : string.Empty)}");
                }
        foreach (var roll in new[] { -.6f, .25f, 1.2f, 3 })
            foreach (var portrait in new[] { false, true })
            {
                var camera = Camera(setup: new CameraSetup { Portrait = portrait }, roll: roll, aspect: GuideAspect.FourFive);
                Assertions.Check(Enum.GetValues<FramingShot>().All(shot => Fits(Seen(Points(bodies, shot), Shot(bodies, shot, FramingFrom.Right, FramingHeight.Low, camera), camera))),
                    $"roll: {roll} rad{(portrait ? " on portrait" : string.Empty)} still fits");
            }
    }

    static void Sides()
    {
        foreach (var (name, body) in new[] { ("standing", Standing()), ("sitting", Sitting()) })
        {
            var facing = CameraFraming.Facing(body);
            var ahead = new Vector3(MathF.Sin(facing), 0, MathF.Cos(facing));
            var left = Vector3.Normalize((body.Bones["j_ude_a_l"] - body.Bones["j_ude_a_r"]) with { Y = 0 });
            Assertions.Check(MathF.Abs(Vector3.Dot(ahead, left)) < .15f && Vector3.Dot(ahead, body.Bones["j_asi_e_l"] - body.Bones["j_asi_d_l"]) > 0, $"sides: {name}, the chest faces ahead of the shoulders");
            foreach (var (from, front, side) in new[]
                     {
                         (FramingFrom.Front, 1f, 0f), (FramingFrom.FrontLeft, .707f, .707f), (FramingFrom.FrontRight, .707f, -.707f), (FramingFrom.Left, 0, 1), (FramingFrom.Right, 0, -1),
                         (FramingFrom.Back, -1, 0),
                     })
            {
                var pose = Shot([body], FramingShot.Bust, from, FramingHeight.Eye, Camera()).Pose;
                var toward = -FreeCameraMotion.Level(pose);
                Assertions.Check(MathF.Abs(Vector3.Dot(toward, ahead) - front) < .02f && MathF.Abs(Vector3.Dot(toward, left) - side) < .15f, $"sides: {name}, {from} stands on the actor's own side");
            }
        }
        // The chest turned on the hips: the front goes with it, not with the actor.
        var twisted = Standing();
        var bones = twisted.Bones.ToDictionary(bone => bone.Key, bone => bone.Value);
        var pivot = bones["j_sebo_b"];
        foreach (var name in new[] { "j_ude_a_l", "j_ude_a_r", "j_kubi" })
            bones[name] = pivot + Vector3.Transform(bones[name] - pivot, Quaternion.CreateFromAxisAngle(Vector3.UnitY, .8f));
        Assertions.Check(MathF.Abs(CameraMaths.Wrap(CameraFraming.Facing(twisted with { Bones = bones }) - CameraFraming.Facing(twisted) - .8f)) < .02f, "sides: the front turns with the chest");
    }

    static void LyingFacesTheActorsWay()
    {
        Assertions.Check(MathF.Abs(CameraMaths.Wrap(CameraFraming.Facing(OnBack()) - -1.1f)) < 1e-4f, "lying: on its back, the front is the actor's own facing");
        var side = OnSide();
        var chest = CameraFraming.Facing(side);
        Assertions.Check(MathF.Abs(CameraMaths.Wrap(chest - -1.1f)) < .5f, "lying: on its side, the chest still faces level");
        // The actor itself tipped onto its back by its transform: neither the chest nor the actor faces level.
        var tipped = OnBack() with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2) };
        Assertions.Check(float.IsFinite(CameraFraming.Facing(tipped)), "lying: an actor tipped over still has a front");
    }

    static void Heights()
    {
        foreach (var (name, body) in new[] { ("standing", Standing()), ("sitting", Sitting()), ("on its back", OnBack()) })
            foreach (var shot in new[] { FramingShot.Face, FramingShot.Bust, FramingShot.Half, FramingShot.Full })
            {
                var eyes = body.Bones["j_f_eye_l"].Y;
                var level = Shot([body], shot, FramingFrom.Front, FramingHeight.Eye, Camera()).Pose;
                var low = Shot([body], shot, FramingFrom.Front, FramingHeight.Low, Camera()).Pose;
                var high = Shot([body], shot, FramingFrom.Front, FramingHeight.High, Camera()).Pose;
                Assertions.Check(MathF.Abs(level.Position.Y - MathF.Max(eyes, body.Position.Y + CameraFraming.GroundRoom)) < .02f, $"height: {name}, {shot} at eye level stands at the eyes");
                Assertions.Check(low.Position.Y <= level.Position.Y + .02f && high.Position.Y > level.Position.Y && high.Pitch < level.Pitch, $"height: {name}, {shot} low and high");
                Assertions.Check(low.Position.Y > body.Position.Y + CameraFraming.GroundRoom - .02f, $"height: {name}, {shot} low stays above the ground");
            }
        var face = Shot([Standing()], FramingShot.Face, FramingFrom.Front, FramingHeight.Low, Camera()).Pose;
        Assertions.Check(MathF.Abs(face.Pitch - CameraFraming.LowPitch) < 1e-4f, "height: a low face shot looks up the whole way");
    }

    static void GroupFacing()
    {
        var spot = new Vector3(4, 0, 4);
        var (a, b) = (Body(spot, .3f), Body(spot + new Vector3(1, 0, 0), .5f));
        var own = (CameraFraming.Facing(a) + CameraFraming.Facing(b)) / 2;
        Assertions.Check(MathF.Abs(CameraMaths.Wrap(CameraFraming.Facing([a, b]) - own)) < .02f, "group: the front is the way they face together");
        // Two facing each other along X, seen side on: along Z.
        var (left, right) = (Body(spot, MathF.PI / 2), Body(spot + new Vector3(1, 0, 0), -MathF.PI / 2));
        Assertions.Check(MathF.Abs(MathF.Sin(CameraFraming.Facing([left, right]))) < .02f, "group: two facing each other are seen side on");
        var camera = Camera();
        var one = Shot([left], FramingShot.Group, FramingFrom.Front, FramingHeight.Eye, camera).Distance;
        Assertions.Check(Shot([left, right, Body(spot + new Vector3(4, 0, 0), 0)], FramingShot.Group, FramingFrom.Back, FramingHeight.Eye, camera).Distance > one, "group: more of them take more room");
    }

    static void LensBox()
    {
        FramedBody[] bodies = [Standing()];
        foreach (var (shot, focal) in new[] { (FramingShot.Face, 85), (FramingShot.Bust, 85), (FramingShot.Half, 50), (FramingShot.Full, 50), (FramingShot.Group, 35) })
            Assertions.Check(Shot(bodies, shot, FramingFrom.Front, FramingHeight.Eye, Camera()).Zoom is { } zoom && MathF.Abs(CameraLens.Focal(Wide.FoV + zoom) - focal) < .01f, $"lens: {shot} sets {focal} mm");
        var kept = Camera(Wide with { Zoom = CameraLens.FoV(24) - Wide.FoV });
        var planned = Shot(bodies, FramingShot.Bust, FramingFrom.Front, FramingHeight.Eye, kept, lens: false);
        Assertions.Check(planned.Zoom == null && Fits(Seen(Points(bodies, FramingShot.Bust), planned, kept)), "lens: off, the camera's own lens stays and the shot fits it");
        Assertions.Check(planned.Distance < Shot(bodies, FramingShot.Bust, FramingFrom.Front, FramingHeight.Eye, kept).Distance * .5f, "lens: the distance follows it");
    }

    static void DistanceLimits()
    {
        FramedBody[] face = [Standing()];
        var (shot, note, _) = CameraFraming.Plan(face, FramingShot.Face, FramingFrom.Front, FramingHeight.Eye, true, Camera(Found));
        Assertions.Check(shot is { Distance: 1.5f } && note == $"Distance stops at {1.5f:0.##}, so the shot is wider. Turn on Wider distance range to go closer.", $"limits: the nearest distance stops a face shot and says so ({note})");
        Assertions.Check(Seen(Points(face, FramingShot.Face), shot!.Value, Camera(Found)) is var (min, max) && min.Y > 0 && max.Y < 1 && MathF.Abs(min.Y + max.Y - 1) < .1f, "limits: held there, the face stays centred");
        FramedBody[] crowd = [Body(Vector3.Zero, 0), Body(new Vector3(40, 0, 0), 0)];
        var (far, held, _) = CameraFraming.Plan(crowd, FramingShot.Group, FramingFrom.Front, FramingHeight.Eye, true, Camera(Found));
        Assertions.Check(far is { Distance: 20 } && held == "Distance stops at 20, so the shot is tighter. Turn on Wider distance range to go farther.", "limits: so does the farthest for a wide group");
        Assertions.Check(CameraFraming.Plan(face, FramingShot.Bust, FramingFrom.Front, FramingHeight.Eye, true, Camera(Found)) is { Note: null, Problem: null }, "limits: a shot inside them says nothing");
        Assertions.Check(CameraFraming.Plan(face, FramingShot.Face, FramingFrom.Front, FramingHeight.Eye, true, Camera(Found, free: true)) is { Note: null, Shot.Distance: < 1.5f }, "limits: a free camera has none");
        Assertions.Check(CameraFraming.Plan(face, FramingShot.Face, FramingFrom.Front, FramingHeight.Eye, true, Camera(Found, new CameraSetup { Fixed = Vector3.One })) is { Note: null, Shot.Distance: < 1.5f },
            "limits: nor a fixed one");
    }

    static void Ortho()
    {
        FramedBody[] bodies = [Sitting()];
        foreach (var portrait in new[] { false, true })
        {
            var camera = Camera(Wide with { IsOrtho = true, OrthoHeight = 3 }, new CameraSetup { Ortho = true, OrthoHeight = 3, Portrait = portrait });
            Assertions.Check(new[] { FramingShot.Face, FramingShot.Bust, FramingShot.Half, FramingShot.Full }.All(shot =>
                    Shot(bodies, shot, FramingFrom.FrontRight, FramingHeight.High, camera) is { Zoom: null, OrthoHeight: not null } planned && Fits(Seen(Points(bodies, shot), planned, camera))),
                $"ortho: the height fits the shot, the lens left{(portrait ? ", in portrait" : string.Empty)}");
        }
    }

    static void MissingBones()
    {
        // A beast: a few bones of its own.
        var beast = new FramedBody(new Dictionary<string, Vector3> { ["n_root"] = Vector3.Zero, ["j_a"] = new(0, 1, 0), ["j_b"] = new(0, .4f, 1.5f), ["j_c"] = new(.4f, 0, -1) }, Vector3.Zero, Quaternion.Identity);
        var camera = Camera();
        var (shot, note, problem) = CameraFraming.Plan([beast], FramingShot.Face, FramingFrom.Left, FramingHeight.Eye, true, camera);
        Assertions.Check(problem == null && note == CameraFraming.NoHead && Fits(Seen(Points([beast], FramingShot.Face), shot!.Value, camera)), "missing: a skeleton without a head is framed whole, and says so");
        Assertions.Check(CameraFraming.Plan([beast], FramingShot.Full, FramingFrom.Left, FramingHeight.Eye, true, camera) is { Note: null, Shot: not null }, "missing: whole as asked, it says nothing");
        var armless = Standing();
        armless = armless with { Bones = armless.Bones.Where(bone => !bone.Key.StartsWith("j_ude", StringComparison.Ordinal)).ToDictionary(bone => bone.Key, bone => bone.Value) };
        Assertions.Check(CameraFraming.Plan([armless], FramingShot.Face, FramingFrom.Front, FramingHeight.Eye, true, camera) is { Note: null } &&
                         CameraFraming.Plan([armless], FramingShot.Bust, FramingFrom.Front, FramingHeight.Eye, true, camera) is { Note: CameraFraming.NoHead, Shot: not null },
            "missing: only the shots measured by the missing bones change");
        Assertions.Check(CameraFraming.Plan([], FramingShot.Group, FramingFrom.Front, FramingHeight.Eye, true, camera).Problem == CameraFraming.NoSubject, "missing: nobody to frame");
        Assertions.Check(CameraFraming.Plan([beast with { Bones = new Dictionary<string, Vector3> { ["j_a"] = new(float.NaN) } }], FramingShot.Full, FramingFrom.Front, FramingHeight.Eye, true, camera).Problem ==
                         CameraFraming.NotRead, "missing: bones that can't be read");
    }

    // ---- On the camera ----

    /// <summary>The shot for the control's camera now, as the panel plans it.</summary>
    private static CameraShot Planned(CameraControl control, IReadOnlyList<FramedBody> bodies, FramingShot shot, FramingFrom from = FramingFrom.FrontLeft, FramingHeight height = FramingHeight.Eye) =>
        Shot(bodies, shot, from, height, Camera(control.Live, control.Setup, control.View!.Value.Roll, free: control.Flight != null));

    /// <summary>What the fake game shows once settled: its scene view, its FoV with the offset and its own Roll field, which turns the picture against the up vector's.</summary>
    private static (Vector2 Min, Vector2 Max)? Rendered(FakeGame game, IReadOnlyList<FramedBody> bodies, FramingShot shot)
    {
        var (scene, now) = (game.Scenes[GPoseCamera], game.Cameras[GPoseCamera]);
        var up = FreeCameraMotion.Up(FreeCameraMotion.From(scene.Position, scene.LookAt), FreeCameraMotion.RollSign * now.Roll);
        return Seen(Points(bodies, shot), scene.Position, scene.LookAt, up, now.FoV + now.Zoom, null, Camera(now));
    }

    static void GameCameraSettles()
    {
        FramedBody[] bodies = [Body(new Vector3(.3f, 0, -.2f), .4f)];
        foreach (var portrait in new[] { false, true })
        {
            var name = portrait ? "game, portrait" : "game";
            var (game, hooks, control, list) = Fixture();
            list.Create();
            list.Edit(edit => edit.SetPortrait(portrait));
            list.Edit(edit => edit.SetRoll(.2f));
            list.Edit(edit => edit.SetPan(new Vector2(.3f, -.1f)));
            list.Edit(edit => edit.SetOffset(new Vector3(.5f, .2f, 0)));
            list.Commit();
            Frame(game, hooks);
            var camera = list.Current;
            var before = list.Saved(camera)!.Value;
            var steps = list.History.UndoCount(camera.Id);

            var shot = Planned(control, bodies, FramingShot.Full);
            Assertions.Check(list.Frame(shot) == null && list.Framing && control.Placement != null && list.EditRefusal == CameraList.SettlingRefused, $"{name}: the camera settles on the shot");
            Settle(game, hooks, control, list);
            Assertions.Check(!list.Framing && camera.FlownFrom == null && list.EditRefusal == null && list.Note == null && At(game, shot.Pose), $"{name}: it stands where the shot has it");
            Assertions.Check(Fits(Rendered(game, bodies, FramingShot.Full)), $"{name}: the picture the game shows then fits");
            var after = list.Saved(camera)!.Value;
            Assertions.Check(MathF.Abs(after.View.Distance - shot.Distance) < 1e-4f && after.View.Pan == Vector2.Zero && MathF.Abs(after.View.Roll - .2f) < 1e-4f && after.Setup.Portrait == portrait,
                $"{name}: the distance is the shot's, the pan straight, the roll and portrait kept");
            Assertions.Check(list.History.UndoCount(camera.Id) == steps + 1, $"{name}: one undo step");
            Assertions.Check(list.Undo() == null && list.Saved(camera) == before, $"{name}: undo puts every value back");
            Assertions.Check(list.Redo() == null, $"{name}: redo goes there again");
            Frame(game, hooks);
            Assertions.Check(Fits(Rendered(game, bodies, FramingShot.Full)), $"{name}: and fits again");

            // Straight on to another shot.
            var next = Planned(control, bodies, FramingShot.Bust, FramingFrom.Back, FramingHeight.High);
            list.Frame(next);
            Settle(game, hooks, control, list);
            Assertions.Check(At(game, next.Pose) && Fits(Rendered(game, bodies, FramingShot.Bust)) && list.History.UndoCount(camera.Id) == steps + 2, $"{name}: the next shot is the next step");
        }
    }

    static void FixedAndTracked()
    {
        FramedBody[] bodies = [Body(new Vector3(.3f, 0, -.2f), .4f)];
        var (game, hooks, control, list) = Fixture();
        list.Create();
        list.Edit(edit => edit.SetFixed(new Vector3(2, 2, 2)));
        Frame(game, hooks);
        var shot = Planned(control, bodies, FramingShot.Face);
        list.Frame(shot);
        Settle(game, hooks, control, list);
        Assertions.Check(At(game, shot.Pose) && control.Setup.Fixed is { } at && Vector3.Distance(at, shot.Pose.Position) < 1e-3f, "fixed: the fixed position moves to the shot");

        list.Edit(edit => edit.SetFixed(null));
        var track = new CameraTrack(CameraTrackMode.Aim, new ActorId(201, 0x100), ["j_kao"]);
        list.Edit(edit => edit.SetTracking(track));
        list.Commit();
        Frame(game, hooks);
        var (planned, note, _) = CameraFraming.Plan(bodies, FramingShot.Half, FramingFrom.Left, FramingHeight.Eye, true, Camera(control.Live, control.Setup));
        Assertions.Check(note != null && note.Contains(CameraFraming.AimOff), "tracked: aiming at bones is said to stop");
        list.Frame(planned!.Value);
        Settle(game, hooks, control, list);
        Assertions.Check(control.Setup.Track is { Mode: CameraTrackMode.None, Bones: ["j_kao"] } && At(game, planned.Value.Pose), "tracked: it does, the bones kept, and the camera looks as the shot has it");
        Assertions.Check(list.Undo() == null && control.Setup.Track?.Mode == CameraTrackMode.Aim, "tracked: undo aims at them again");
    }

    static void DefaultMakesCamera()
    {
        FramedBody[] bodies = [Body(new Vector3(.3f, 0, -.2f), .4f)];
        var (game, hooks, control, list) = Fixture();
        var shot = Planned(control, bodies, FramingShot.Bust);
        Assertions.Check(list.Frame(shot) == null && list.Cameras.Count == 2 && list.Current.Kind == CameraKind.Game, "default: a shot makes a new camera");
        Settle(game, hooks, control, list);
        Assertions.Check(At(game, shot.Pose) && list.History.UndoCount(list.Current.Id) == 1, "default: which stands at the shot, one step from the view before");
    }

    static void FreeCameraAtOnce()
    {
        FramedBody[] bodies = [Body(new Vector3(.3f, 0, -.2f), .4f)];
        var (game, hooks, control, list) = Fixture();
        list.CreateFree(1.5f, true);
        list.Edit(edit => edit.SetPortrait(true));
        list.Edit(edit => edit.SetRoll(-.1f));
        list.Commit();
        Frame(game, hooks);
        var camera = list.Current;
        var (steps, start) = (list.History.UndoCount(camera.Id), control.Flight!.Pose);
        var shot = Planned(control, bodies, FramingShot.Face, FramingFrom.Right);
        Assertions.Check(list.Frame(shot) == null && !list.Framing && control.Flight != null, "free: it goes on flying");
        Frame(game, hooks);
        var (scene, now) = (game.Scenes[GPoseCamera], game.Cameras[GPoseCamera]);
        Assertions.Check(At(game, shot.Pose) && Fits(Seen(Points(bodies, FramingShot.Face), scene.Position, scene.LookAt, scene.Up, now.FoV + now.Zoom, null, Camera(now))),
            "free: at the shot on the next frame, the roll and portrait kept, and the picture fits");
        Assertions.Check(list.History.UndoCount(camera.Id) == steps + 1 && list.Undo() == null && control.Flight?.Pose == start, "free: one undo step, back where it was");

        // A flying game camera: part of its flight.
        var (flown, flownHooks, flownControl, flownList) = Fixture();
        flownList.Fly(1.5f, true);
        Frame(flown, flownHooks);
        var there = Planned(flownControl, bodies, FramingShot.Bust);
        Assertions.Check(flownList.Frame(there) == null && flownList.Flying, "free: a flying game camera goes there too");
        Frame(flown, flownHooks);
        flownList.Leave();
        Settle(flown, flownHooks, flownControl, flownList);
        Assertions.Check(At(flown, there.Pose) && flownList.History.UndoCount(flownList.Current.Id) == 1, "free: and returns there, the flight one step");
    }

    static void SwitchedAwayWhileSettling()
    {
        FramedBody[] bodies = [Body(new Vector3(.3f, 0, -.2f), .4f)];
        var (game, hooks, control, list) = Fixture();
        list.Create();
        var camera = list.Current;
        var shot = Planned(control, bodies, FramingShot.Half);
        list.Frame(shot);
        list.Select(0);
        Frame(game, hooks);
        list.Select(camera.Id);
        Settle(game, hooks, control, list);
        Assertions.Check(At(game, shot.Pose) && MathF.Abs(control.Live!.Value.Distance - shot.Distance) < 1e-4f, "switch: a camera left while settling settles on its shot when current again");
    }

    static void Refusals()
    {
        FramedBody[] bodies = [Body(new Vector3(.3f, 0, -.2f), .4f)];
        var (game, hooks, control, list) = Fixture();
        var shot = Planned(control, bodies, FramingShot.Bust);
        hooks.Problem = "no update hook";
        Assertions.Check(list.Frame(shot) == CameraList.FramingUnavailable && list.Cameras.Count == 1, "refused: without the update hook, and no camera made");
        hooks.Problem = null;
        list.Create();
        list.SetLocked(list.Current.Id, true);
        var writes = game.Writes.Count;
        Assertions.Check(list.Frame(shot) == CameraList.LockedRefused && game.Writes.Count == writes, "refused: a locked camera");
        list.SetLocked(list.Current.Id, false);
        control.StartCutscene(new CutsceneView());
        Assertions.Check(list.Frame(shot) == CameraControl.CutscenePlaying, "refused: while a cutscene plays");
        control.EndCutscene(true);
        list.Frame(shot);
        Assertions.Check(list.Frame(shot) == CameraList.SettlingRefused, "refused: while it settles on the last one");
        Settle(game, hooks, control, list);
        game.ActiveCamera = OtherCamera;
        Assertions.Check(list.Frame(shot) == CameraControl.OtherCamera, "refused: another camera active");
    }
}
