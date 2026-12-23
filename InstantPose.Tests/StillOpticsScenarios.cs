using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The high-quality still's maths (<see cref="StillOptics"/>): the frames' shifts spread over a pixel and a lens and average to nothing, a shift
/// moves the whole picture by its pixels, the shear keeps the focus distance still while nearer and farther points move by the thin lens's
/// amount, a lens shift the game carried into its second load is recognised, the focus follows the effect's settings, and a camera held still.
/// </summary>
internal static class StillOpticsScenarios
{
    private const uint W = 3440, H = 1440;

    public static void Run()
    {
        Scenarios.Run(Spread);
        Scenarios.Run(LensShape);
        Scenarios.Run(PixelShift);
        Scenarios.Run(FocusPlaneStill);
        Scenarios.Run(EyeMoves);
        Scenarios.Run(SecondLoad);
        Scenarios.Run(NoiseGoesOn);
        Scenarios.Run(Focus);
        Scenarios.Run(EffectsCamera);
        Scenarios.Run(Held);
    }

    // The game's perspective: row vectors, reversed endless depth, W = -Z.
    internal static Matrix4x4 Projection(float m11 = 1.2f) => new() { M11 = m11, M22 = m11 * W / H, M34 = -1f, M43 = 0.1f };

    internal static Matrix4x4 View() => Matrix4x4.CreateLookAt(new Vector3(102, 3, -48), new Vector3(100, 1.4f, -50), Vector3.UnitY);

    private static Vector2 Pixel(Vector3 world, Matrix4x4 view, Matrix4x4 projection)
    {
        var clip = Vector4.Transform(new Vector4(world, 1), view * projection);
        return new Vector2((clip.X / clip.W * 0.5f + 0.5f) * W, (0.5f - clip.Y / clip.W * 0.5f) * H);
    }

    private static Vector3 World(Vector3 inView, Matrix4x4 view) =>
        Matrix4x4.Invert(view, out var back) ? Vector3.Transform(inView, back) : throw new InvalidOperationException("The view has no inverse.");

    private static void Spread()
    {
        foreach (var count in StillOptics.Counts)
        {
            var shifts = StillOptics.Shifts(count, 0.01f, DofSettings.Default);
            var pixels = shifts.Select(shift => shift.Pixel).ToArray();
            var lens = shifts.Select(shift => shift.Lens).ToArray();
            Assertions.Check(shifts.Length == count, $"{count} frames have {count} shifts");
            Assertions.Check((pixels.Aggregate(Vector2.Zero, (sum, at) => sum + at) / count).Length() < 1e-4f && (lens.Aggregate(Vector2.Zero, (sum, at) => sum + at) / count).Length() < 1e-6f,
                $"{count} shifts average to nothing, pixels and lens");
            Assertions.Check(pixels.All(at => MathF.Abs(at.X) < 0.56f && MathF.Abs(at.Y) < 0.56f), $"{count} pixel shifts stay within about a pixel");
            Assertions.Check(pixels.Distinct().Count() == count && lens.Distinct().Count() == count, $"{count} shifts are all different");
            // A 4 x 4 grid over the pixel, each cell with its share.
            var cells = pixels.GroupBy(at => ((int)Math.Clamp((at.X + 0.5f) * 4, 0, 3), (int)Math.Clamp((at.Y + 0.5f) * 4, 0, 3))).ToArray();
            Assertions.Check(cells.Length >= 12 && cells.Max(cell => cell.Count()) <= count / 16 * 2 + 1, $"{count} shifts cover the pixel evenly ({cells.Length} of 16 cells)");
        }
        var one = StillOptics.Shifts(1, 0, DofSettings.Default);
        Assertions.Check(one.Length == 1 && one[0] == default, "one frame has no shift: a plain photo");
        Assertions.Check(StillOptics.Shifts(16, 0, DofSettings.Default).All(shift => shift.Lens == Vector2.Zero), "no lens shift without real depth of field");
    }

    private static void LensShape()
    {
        const float radius = 0.02f;
        var round = StillOptics.Shifts(128, radius, DofSettings.Default).Select(shift => shift.Lens).ToArray();
        Assertions.Check(round.Max(at => at.Length()) is > 0.95f * radius and < 1.05f * radius, "a round lens reaches its rim and not past it");
        Assertions.Check(MathF.Abs(round.Average(at => at.LengthSquared()) - radius * radius / 2) < radius * radius * 0.03f, "the lens is filled evenly");
        var squeezed = StillOptics.Shifts(128, radius, DofSettings.Default with { AnamorphicRatio = 2f }).Select(shift => shift.Lens).ToArray();
        Assertions.Check(squeezed.Max(at => MathF.Abs(at.X)) < 0.55f * radius && squeezed.Max(at => MathF.Abs(at.Y)) > 0.9f * radius, "an anamorphic lens is narrower across");
        var bladed = StillOptics.Shifts(128, radius, DofSettings.Default with { ApertureBlades = 6, BladeCurvature = 0f }).Select(shift => shift.Lens).ToArray();
        Assertions.Check(bladed.Average(at => at.LengthSquared()) < round.Average(at => at.LengthSquared()) * 0.95f && bladed.Max(at => at.Length()) < 1.05f * radius,
            "straight blades cut the round lens");
        // f/2 on a full frame: the focal length over four.
        var projection = Projection();
        var expected = DofMath.FocalLengthFromProjection(projection, 36f) / 1000f / 2f / 2f;
        Assertions.Check(MathF.Abs(StillOptics.LensRadius(DofSettings.Default, projection) - expected) < 1e-6f, "the lens radius is half the focal length over the f-number");
        Assertions.Check(StillOptics.LensRadius(DofSettings.Default with { Aperture = 4f }, projection) < expected * 0.51f, "a higher f-number is a smaller lens");
    }

    private static void PixelShift()
    {
        var (view, projection) = (View(), Projection());
        var shift = new StillShift(new Vector2(0.4f, -0.3f), Vector2.Zero);
        var (movedView, moved) = StillOptics.Shifted((view, projection), shift, 1f, W, H);
        Assertions.Check(movedView == view, "a pixel shift leaves the view alone");
        foreach (var point in new[] { new Vector3(0.3f, 0.2f, -1), new Vector3(-2, 1, -8), new Vector3(20, -9, -90) })
        {
            var by = Pixel(World(point, view), view, moved) - Pixel(World(point, view), view, projection);
            Assertions.Check((by - shift.Pixel).Length() < 0.02f, $"everything moves by the same part of a pixel at {-point.Z} m ({by.X:F3}, {by.Y:F3})");
        }
    }

    private static void FocusPlaneStill()
    {
        var (view, projection) = (View(), Projection());
        const float focus = 3f;
        var lens = new Vector2(0.011f, -0.007f);
        var shifted = StillOptics.Shifted((view, projection), new StillShift(Vector2.Zero, lens), focus, W, H);
        Vector2 By(Vector3 inView) => Pixel(World(inView, view), shifted.View, shifted.Projection) - Pixel(World(inView, view), view, projection);

        foreach (var at in new[] { Vector2.Zero, new Vector2(1.5f, 0.6f), new Vector2(-1.8f, -0.9f) })
            Assertions.Check(By(new Vector3(at, -focus)).Length() < 0.03f, $"a point in focus stays still at ({at.X}, {at.Y})");
        var near = By(new Vector3(0.1f, 0, -1.5f));
        var far = By(new Vector3(0.1f, 0, -30));
        Assertions.Check(near.X < -1 && far.X > 1 && near.Y < -1 && far.Y > 1, $"nearer and farther points move to opposite sides (near {near.X:F1}, far {far.X:F1} px)");
        // The thin lens: a shift of a at distance z, focused at S, moves a point by a * M11 * (1/S - 1/z), half a width a unit.
        var expected = lens.X * projection.M11 * (1 / focus - 1 / 30f) * W / 2;
        Assertions.Check(MathF.Abs(far.X - expected) < 0.05f, $"the blur is the thin lens's ({far.X:F2} against {expected:F2} px)");
        Assertions.Check(!StillOptics.IsPerspective(Matrix4x4.Identity) && StillOptics.IsPerspective(projection) && StillOptics.IsPerspective(shifted.Projection),
            "only the game's perspective is shifted, sheared or not");
    }

    // The hook writes the view and the eye position apart: they must name the same camera.
    private static void EyeMoves()
    {
        var view = View();
        var lens = new Vector2(0.011f, -0.007f);
        var moved = StillOptics.Moved(new Vector2(view.M41, view.M42), lens);
        Vector3 Eye(Matrix4x4 of) => Matrix4x4.Invert(of, out var back) ? back.Translation : throw new InvalidOperationException("The view has no inverse.");
        var by = Eye(view with { M41 = moved.X, M42 = moved.Y }) - Eye(view);
        Assertions.Check((by - StillOptics.EyeMove(view, lens)).Length() < 1e-4f, "the eye moves where the shifted view has it");
        var right = World(new Vector3(1, 0, 0), view) - World(Vector3.Zero, view);
        var up = World(new Vector3(0, 1, 0), view) - World(Vector3.Zero, view);
        Assertions.Check(MathF.Abs(Vector3.Dot(by, right) - lens.X) < 1e-4f && MathF.Abs(Vector3.Dot(by, up) - lens.Y) < 1e-4f, "to the lens shift's right and up");
    }

    // Real depth of field starts the AO's history over at every shift: each frame taken still needs its own noise.
    private static void NoiseGoesOn()
    {
        const int Settle = 2;
        var taken = Enumerable.Range(0, 64).Select(shot => (long)(shot + 1) * (Settle + 1)).ToArray();
        Assertions.Check(taken.Select(frame => Graphics.AmbientOcclusionPass.NoiseIndex(Settle + 1, frame, averaged: true)).Distinct().Count() == 64, "64 frames of a still have 64 noise patterns");
        Assertions.Check(Graphics.AmbientOcclusionPass.NoiseIndex(1, 777, averaged: false) == 0 && Graphics.AmbientOcclusionPass.NoiseIndex(65, 777, averaged: false) == 0,
            "outside a still the pattern follows the history, as before");
    }

    private static void SecondLoad()
    {
        var scene = new Vector2(-131.25f, 44.5f);
        var lens = new Vector2(0.008f, -0.004f);
        var first = StillOptics.Unshifted(scene, scene, lens);
        Assertions.Check(!first.Carried && first.Plain == scene, "the first load brings the scene camera's view, unshifted");
        // The second load brings the render camera's own view back through two inverses.
        var second = StillOptics.Unshifted(scene - lens + new Vector2(3e-4f, -3e-4f), scene, lens);
        Assertions.Check(second.Carried && (second.Plain - scene).Length() < 1e-3f, "the second load brings the shift along: not shifted twice");
        Assertions.Check(!StillOptics.Unshifted(scene, scene, Vector2.Zero).Carried, "without a lens shift nothing is carried");
    }

    private static void Focus()
    {
        var view = View();
        var eye = World(new Vector3(0.4f, 0.1f, -2.5f), view);
        Vector3? Eye(int? index) => index is null or 201 ? eye : null;
        float At(DofSettings dof) => StillOptics.FocusDistance(dof, view, Eye);
        Assertions.Check(MathF.Abs(At(DofSettings.Default) - 2.5f) < 1e-3f, "eye focus: the distance along the view, not to the eye");
        Assertions.Check(MathF.Abs(At(DofSettings.Default with { FocusOffset = 0.5f }) - 3f) < 1e-3f, "with the focus offset");
        Assertions.Check(At(DofSettings.Default with { TargetActorIndex = 205, ManualDistance = 4f }) == 4f, "an actor without eyes: the set distance, as the effect does");
        Assertions.Check(MathF.Abs(At(DofSettings.Default with { FocusMode = DofFocusMode.WorldSpot, HasWorldPos = true, WorldPos = World(new Vector3(0, 0, -7), view) }) - 7f) < 1e-3f, "a world spot");
        Assertions.Check(At(DofSettings.Default with { FocusMode = DofFocusMode.Manual, ManualDistance = 1.8f }) == 1.8f, "the set distance");
        Assertions.Check(MathF.Abs(At(DofSettings.Default with { FocusMode = DofFocusMode.WorldSpot, ManualDistance = 4f, FocusOffset = 0.5f }) - 4.5f) < 1e-3f,
            "a world spot with no place set: the set distance with the focus offset");
    }

    private static void EffectsCamera()
    {
        var (view, projection) = (View(), Projection());
        var plan = new StillPlan(1, 2, W, H, 3f, true, 2, StillOptics.Shifts(16, 0.01f, DofSettings.Default));
        var capture = new StillCapture(_ => throw new InvalidOperationException("No pile."));
        // Last frame's shear is still in what the effects read: replaced, not added to.
        var read = projection with { M31 = 0.02f, M32 = -0.03f };
        Assertions.Check(capture.Camera((view, read)) == (view, read) && !capture.RealDof, "outside a run the effects' camera is as read");
        capture.Begin(plan);
        Assertions.Check(capture.Camera((view, read)) == StillOptics.Shifted((view, projection), plan.Shifts[0], 3f, W, H) && capture.RealDof, "in a run it is this frame's");
        Assertions.Check(capture.Camera(null) == null && capture.Camera((view, Matrix4x4.Identity)) == (view, Matrix4x4.Identity), "no camera, or one that isn't the perspective, passes");
        capture.End();
        Assertions.Check(capture.Camera((view, read)) == (view, read), "after the run it is as read again");
    }

    private static void Held()
    {
        var view = View();
        Assertions.Check(StillOptics.SameView(view, view), "the same view is held still");
        Assertions.Check(!StillOptics.SameView(view, Matrix4x4.CreateLookAt(new Vector3(102, 3.002f, -48), new Vector3(100, 1.402f, -50), Vector3.UnitY)), "2 mm is a move");
        Assertions.Check(!StillOptics.SameView(view, view * Matrix4x4.CreateRotationY(0.001f)), "a turn of 0.06 degrees is a move");
        Assertions.Check(!StillOptics.SameView(view, view with { M41 = float.NaN }), "a broken view isn't the same");
    }
}
