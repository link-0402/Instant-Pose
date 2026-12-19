using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// The lens presets and keep framing (<see cref="CameraLens"/>): focal length to vertical FoV and back, 50 mm about 27.0 degrees, the offset
/// that makes a total, the nearest reachable FoV when a focal length is out of reach, keep framing holding tan(FoV / 2) × distance and the
/// distance held at its limits; then on the fake game camera: one call sets the FoV offset and the distance, keep framing refused on a free
/// camera and the lens on an orthographic view.
/// </summary>
internal static class LensScenarios
{
    public static void Run()
    {
        Scenarios.Run(FocalRoundTrip);
        Scenarios.Run(OffsetForTotal);
        Scenarios.Run(OutOfReach);
        Scenarios.Run(KeepFramingFactor);
        Scenarios.Run(ApplyOnCamera);
        Scenarios.Run(ApplyWithOffset);
        Scenarios.Run(OneUndoStep);
        Scenarios.Run(Disabled);
    }

    private const float Degrees = 180 / MathF.PI;

    private static bool Near(float a, float b, float tolerance = 1e-4f) => MathF.Abs(a - b) <= tolerance * MathF.Max(1, MathF.Abs(b));

    private sealed class Hooks : ICameraSwitches
    {
        public void Apply(CameraPlan plan)
        {
        }
    }

    private static (FakeGame Game, CameraControl Control) Fixture(CameraValues? start = null)
    {
        var game = new FakeGame();
        if (start is { } values)
            game.Cameras[GPoseCamera] = values;
        var baseline = new CameraBaseline(game);
        baseline.Take();
        return (game, new CameraControl(game, baseline, new Hooks()));
    }

    static void FocalRoundTrip()
    {
        foreach (var focal in new float[] { 14, 18, 24, 35, 50, 85, 135, 200, 600 })
            Assertions.Check(Near(CameraLens.Focal(CameraLens.FoV(focal)), focal), $"focal: {focal} mm to FoV and back");
        Assertions.Check(MathF.Abs(CameraLens.FoV(50) * Degrees - 26.99f) < .02f, "focal: 50 mm is about 27.0 degrees vertical");
        Assertions.Check(Near(CameraLens.FoV(12), MathF.PI / 2), "focal: 12 mm, the sensor's half height, is 90 degrees");
        Assertions.Check(CameraLens.Presets.Zip(CameraLens.Presets.Skip(1)).All(pair => CameraLens.FoV(pair.First) > CameraLens.FoV(pair.Second)),
            "focal: the presets go from wide to long");
    }

    static void OffsetForTotal()
    {
        var plan = CameraLens.Plan(50, Found, false);
        Assertions.Check(Near(Found.FoV + plan.Zoom, CameraLens.FoV(50)) && plan.Distance == null && plan.Note == null,
            "offset: the camera's FoV plus the offset is the lens's, nothing else");
        var zoomed = CameraLens.Plan(85, Found with { Zoom = .3f }, false);
        Assertions.Check(Near(Found.FoV + zoomed.Zoom, CameraLens.FoV(85)), "offset: whatever offset the camera had");
        var (min, max) = CameraMaths.ZoomRange(Found.FoV);
        Assertions.Check(CameraLens.Presets.All(focal => CameraLens.Plan(focal, Found, false).Zoom is var zoom && zoom >= min && zoom <= max),
            "offset: every preset is reachable");
    }

    static void OutOfReach()
    {
        var wide = CameraLens.Plan(1, Found, false);
        Assertions.Check(Near(Found.FoV + wide.Zoom, CameraMaths.MaxFoV) && wide.Note != null && wide.Note.Contains("out of reach"),
            "reach: 1 mm is held at 165 degrees and says so");
        var tele = CameraLens.Plan(5000, Found, false);
        Assertions.Check(Near(Found.FoV + tele.Zoom, CameraMaths.MinFoV) && tele.Note != null && tele.Note.Contains($"{CameraLens.Focal(CameraMaths.MinFoV):0.#} mm"),
            "reach: 5000 mm is held at 1 degree, naming the nearest focal length");
    }

    static void KeepFramingFactor()
    {
        foreach (var (from, to) in new[] { (24, 85), (85, 24), (50, 50), (18, 200) })
        {
            var a = CameraLens.FoV(from);
            var b = CameraLens.FoV(to);
            var distance = 4f;
            var moved = distance * CameraLens.DistanceFactor(a, b);
            Assertions.Check(Near(MathF.Tan(a / 2) * distance, MathF.Tan(b / 2) * moved), $"framing: {from} to {to} mm keeps tan(FoV / 2) × distance");
        }
        var start = Found with { Zoom = CameraLens.FoV(50) - Found.FoV, Distance = 4 };
        var plan = CameraLens.Plan(85, start, true);
        Assertions.Check(plan.Distance is { } longer && Near(longer, 4 * CameraLens.DistanceFactor(CameraLens.FoV(50), CameraLens.FoV(85))) && longer > 4 && plan.Note == null,
            "framing: a longer lens moves the camera back");
        var held = CameraLens.Plan(200, start with { Distance = 10 }, true);
        Assertions.Check(held.Distance == Found.MaxDistance && held.Note != null && held.Note.Contains("Distance stops at 20"),
            "framing: a distance past the limit is held there and says so");
        var near = CameraLens.Plan(18, start with { Distance = 2 }, true);
        Assertions.Check(near.Distance == Found.MinDistance && near.Note != null, "framing: and at the near limit");
        // An offset forward toward the target: the real distance to it (the distance less the offset's forward part) keeps the framing.
        var forward = CameraLens.Plan(85, start with { Distance = 6 }, true, 1.5f);
        Assertions.Check(forward.Distance is { } d && Near(MathF.Tan(CameraLens.FoV(85) / 2) * (d - 1.5f), MathF.Tan(CameraLens.FoV(50) / 2) * (6 - 1.5f)),
            "framing: with an offset forward, the real distance to the target keeps the framing");
    }

    static void ApplyWithOffset()
    {
        var (game, control) = Fixture(Found with { Distance = 6 });
        Assertions.Check(control.SetOffset(new Vector3(0.3f, 0, 2)) == null, "apply offset: an offset toward the target");
        var before = game.Cameras[GPoseCamera];
        Assertions.Check(CameraLens.Apply(control, 85, true).Problem == null, "apply offset: taken");
        var now = game.Cameras[GPoseCamera];
        Assertions.Check(Near(MathF.Tan((now.FoV + now.Zoom) / 2) * (now.Distance - 2), MathF.Tan((before.FoV + before.Zoom) / 2) * (before.Distance - 2)),
            "apply offset: the framing at the target stays, the offset's forward part counted");
    }

    static void ApplyOnCamera()
    {
        var (game, control) = Fixture(Found with { Distance = 4 });
        var before = game.Cameras[GPoseCamera];
        var (problem, note) = CameraLens.Apply(control, 85, true);
        var now = game.Cameras[GPoseCamera];
        Assertions.Check(problem == null && note == null && Near(now.FoV + now.Zoom, CameraLens.FoV(85)), "apply: the lens sets the FoV offset");
        Assertions.Check(Near(MathF.Tan((now.FoV + now.Zoom) / 2) * now.Distance, MathF.Tan((before.FoV + before.Zoom) / 2) * before.Distance),
            "apply: keep framing moves the distance so the framing stays");
        Assertions.Check(control.Changed(CameraProperty.Zoom) && control.Changed(CameraProperty.Distance), "apply: both are the FoV and distance rows' own changes, which their resets undo");
        var (_, plainNote) = CameraLens.Apply(control, 35, false);
        var after = game.Cameras[GPoseCamera];
        Assertions.Check(plainNote == null && Near(after.FoV + after.Zoom, CameraLens.FoV(35)) && after.Distance == now.Distance, "apply: without keep framing the distance stays");
        Assertions.Check(CameraLens.Apply(control, 0, false).Problem == CameraLens.NotPositive && CameraLens.Apply(control, float.NaN, false).Problem == CameraLens.NotPositive,
            "apply: no focal length of 0 or below");
    }

    static void OneUndoStep()
    {
        var (game, control) = Fixture(Found with { Distance = 4 });
        var list = new CameraList(control);
        var before = game.Cameras[GPoseCamera];
        Assertions.Check(list.Edit(camera => CameraLens.Apply(camera, 135, true).Problem) == null && list.Current.Id != 0, "undo: a lens on the default camera makes a camera");
        list.Commit();
        var after = game.Cameras[GPoseCamera];
        Assertions.Check(list.History.UndoCount(list.Current.Id) == 1 && after.Distance > before.Distance, "undo: the FoV and the distance are one step");
        Assertions.Check(list.Undo() == null && Near(game.Cameras[GPoseCamera].Zoom, before.Zoom) && Near(game.Cameras[GPoseCamera].Distance, before.Distance),
            "undo: one undo takes both back");
    }

    static void Disabled()
    {
        Assertions.Check(CameraLens.FramingRefusal(true, false, false) == CameraLens.FreeFraming && CameraLens.FramingRefusal(false, true, false) == CameraLens.OrthoLens &&
                         CameraLens.FramingRefusal(false, false, true) == CameraLens.FixedFraming && CameraLens.FramingRefusal(false, false, false) == null,
            "disabled: keep framing only on an orbit camera in perspective, not fixed");
        var (pinned, held) = Fixture();
        Assertions.Check(held.SetFixed(new Vector3(1, 2, 3)) == null && CameraLens.Apply(held, 85, true).Problem == CameraLens.FixedFraming &&
                         pinned.Cameras[GPoseCamera].Zoom == Found.Zoom, "disabled: keep framing refused on a fixed camera, nothing written");
        var (game, control) = Fixture();
        Assertions.Check(control.SetOrtho(true) == null && control.Setup.Ortho, "disabled: the camera is orthographic");
        var zoom = game.Cameras[GPoseCamera].Zoom;
        Assertions.Check(CameraLens.Apply(control, 50, false).Problem == CameraLens.OrthoLens && game.Cameras[GPoseCamera].Zoom == zoom,
            "disabled: no lens on an orthographic view, nothing written");
        var (flying, free) = Fixture();
        var flown = free.Fly(default, new CameraView(Vector2.Zero, Vector2.Zero, 6, 0, 0), new FreeState(new FreePose(new Vector3(0, 2, -5), 0, 0), 3, false, true));
        Assertions.Check(flown == null && free.Flight != null, "disabled: a free camera flies");
        Assertions.Check(CameraLens.Apply(free, 85, true).Problem == CameraLens.FreeFraming, "disabled: keep framing refused on a free camera");
        Assertions.Check(CameraLens.Apply(free, 85, false).Problem == null && Near(flying.Cameras[GPoseCamera].FoV + flying.Cameras[GPoseCamera].Zoom, CameraLens.FoV(85)),
            "disabled: but its lens is set");
    }
}
