using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class LightPlacementScenarios
{
    public static void Run()
    {
        Scenarios.Run(Directions);
        Scenarios.Run(InvalidHits);
        Scenarios.Run(Eligibility);
        Scenarios.Run(StalePose);
        Scenarios.Run(Drag);
        Scenarios.Run(CancelAndMiss);
        Scenarios.Run(Interrupted);
    }

    private static readonly Vector3 Eye = Vector3.UnitZ;
    private static readonly LightPlacementHit Cheek = new(new(.3f, 1, 0), Eye, Eye, 2, "j_kao");
    private static readonly LightPlacementHit Shoulder = new(new(.6f, .8f, .1f), Vector3.UnitX, Vector3.UnitX, 4, "j_sako_l");

    private static SurfacePoint Surface(Vector3 n) => new(n, n, 0, "j_kao", 201, 1);
    private static bool Close(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;

    private static void Directions()
    {
        foreach (var angle in new[] { -89, -65, -30, -5, 5, 30, 65, 89 })
        {
            var n = Vector3.Transform(Eye, Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle * MathF.PI / 180));
            foreach (var mode in Enum.GetValues<LightPlacementMode>())
            {
                var why = LightPlacement.Aim(Surface(n), Eye, mode, 2, 10, out var hit);
                Assertions.Check(why == null && hit != null, $"{mode} on the sphere at {angle} degrees");
                var dir = hit!.Value.Direction;
                Assertions.Check(MathF.Abs(dir.Length() - 1) < 1e-5f && Math.Sign(dir.X) == Math.Sign(angle), "unit direction on the same side");
                Assertions.Check(mode switch
                {
                    LightPlacementMode.Key => Close(dir, n),
                    LightPlacementMode.Highlight => Close(Vector3.Normalize(dir + Eye), n),
                    LightPlacementMode.Rim => Vector3.Dot(dir, n) > 0 && Vector3.Dot(dir, Eye) < 0,
                    _ => false,
                }, $"{mode} lighting geometry");
            }
        }
        Assertions.Check(LightPlacement.Aim(Surface(-Eye), Eye, LightPlacementMode.Key, 1, 8, out var back) == null &&
                         back?.Direction == Eye && back?.Normal == Eye, "a back-facing hair card uses the visible side");
    }

    private static void InvalidHits()
    {
        Assertions.Check(LightPlacement.Aim(Surface(Eye), Eye, LightPlacementMode.Rim, 1, 10, out _) != null, "rim needs an edge");
        foreach (var v in new[] { Vector3.Zero, new Vector3(float.NaN), new Vector3(float.PositiveInfinity) })
        {
            Assertions.Check(LightPlacement.Aim(Surface(Eye) with { Normal = v }, Eye, LightPlacementMode.Key, 1, 10, out _) != null, "bad normal");
            Assertions.Check(LightPlacement.Aim(Surface(Eye), v, LightPlacementMode.Key, 1, 10, out _) != null, "bad camera ray");
        }
        foreach (var d in new[] { .001f, float.NaN, 10, 11 })
            Assertions.Check(LightPlacement.Aim(Surface(Eye), Eye, LightPlacementMode.Key, d, 10, out _) != null, "unusable light distance");
    }

    private static void Eligibility()
    {
        var view = new LightView(1, "Light", 1, false);
        var light = new LightRead(LightDefaults.For((uint)LightShapeId.SpotLight)!.Value, 0, true);
        Assertions.Check(LightPlacement.Refusal(view with { Imported = true }, light) == null, "an imported copy is editable");
        foreach (var v in new[] { view with { Hidden = true }, view with { Studio = true }, view with { Stage = true } })
            Assertions.Check(LightPlacement.Refusal(v, light) != null, "unavailable light refused");
        Assertions.Check(LightPlacement.Refusal(view, light with { Visible = false }) != null, "invisible light refused");
        Assertions.Check(LightPlacement.Refusal(view, light with { Values = light.Values with { LightShape = (uint)LightShapeId.WorldLight } }) != null,
            "world shape refused");
    }

    private static void StalePose()
    {
        var model = new Skeleton();
        for (var p = 0; p < 3; p++)
            model.Set(PartialSkeleton.Build(p, default, "", ["bone"], [-1], 0, 0, human: true));
        LiveSlot Pose(int count = 3)
        {
            var slot = new LiveSlot();
            slot.Begin(model, count);
            for (var p = 0; p < count; p++)
                slot.Fill(p, 1)[0] = MotionTransform.Identity;
            slot.Place(Vector3.Zero, Quaternion.Identity, Vector3.One);
            return slot;
        }
        var initial = Pose();
        var live = Pose();
        live.Fill(1, 1)[0] = MotionTransform.Identity with { Position = Eye * .001f };
        Assertions.Check(LightPlacement.SamePose(initial, live, false), "one millimetre of jitter keeps the pick");
        live.Fill(1, 1)[0] = MotionTransform.Identity with { Position = Eye * .01f };
        Assertions.Check(!LightPlacement.SamePose(initial, live, true), "a cheek moved without the head");
        live.Fill(1, 1)[0] = MotionTransform.Identity;
        live.Fill(2, 1)[0] = MotionTransform.Identity with { Rotation = Quaternion.CreateFromAxisAngle(Eye, .5f) };
        Assertions.Check(!LightPlacement.SamePose(initial, live, false) && LightPlacement.SamePose(initial, live, true),
            "moving hair matters only when included");
        Assertions.Check(!LightPlacement.SamePose(initial, Pose(2), false), "a partial disappeared");
        live.Fill(1, 2);
        Assertions.Check(!LightPlacement.SamePose(initial, live, true), "face bone count changed");
    }

    private sealed class Fixture
    {
        public readonly LightScenarios.FakeGame Game = new();
        public readonly LightList Lights;
        public readonly LightView View;
        public readonly LightValues Before;
        public readonly LightPlacement Tool;
        public int Commits;
        public bool Held;
        public LightValues Now => Game.Live[View.Address];

        public Fixture(LightShapeId shape = LightShapeId.SpotLight)
        {
            Lights = new LightList(Game);
            View = Lights.Add((uint)shape).Light!;
            Before = Game.Live[View.Address] = Now with { Rotation = Quaternion.CreateFromYawPitchRoll(.4f, .5f, .6f), AngularFalloffDegrees = 11 };
            Tool = new LightPlacement(Lights, View, () => Held ? "Held" : null, () => Commits++);
            Game.Calls.Clear();
        }
    }

    private static void Drag()
    {
        foreach (var shape in new[] { LightShapeId.PointLight, LightShapeId.SpotLight, LightShapeId.FlatLight })
        {
            var f = new Fixture(shape);
            var point = shape == LightShapeId.PointLight;
            Assertions.Check(f.Tool.Step(LightPlacementInput.Hover, Cheek, 1) == null && f.Game.Calls.Count == 0 && f.Commits == 0, "hover only previews");
            Assertions.Check(f.Tool.Step(LightPlacementInput.Press, Cheek, 0) == null && f.Tool.Distance == 2 && f.Commits == 1, "press starts one step");
            var first = f.Now;
            Assertions.Check(f.Tool.Step(LightPlacementInput.Move, Shoulder, 200) == null &&
                             Close(f.Now.Position, Shoulder.Point + 2 * Shoulder.Direction), "move keeps the press distance");
            Assertions.Check(f.Now.AngularFalloffDegrees == (point ? 11 : 180), "wheel clamps at the editor maximum");
            Assertions.Check(point ? f.Now.Rotation == f.Before.Rotation : Close(Vector3.Transform(Eye, f.Now.Rotation), -Shoulder.Direction),
                "point keeps rotation and beam faces the picked spot");
            Assertions.Check(f.Tool.Step(LightPlacementInput.Move, Cheek, -200) == null && f.Now.Rotation == first.Rotation, "no roll drift");
            Assertions.Check(f.Tool.Step(LightPlacementInput.Release, Cheek, 0) == null && f.Tool.Distance == null && f.Commits == 2,
                "release commits once");
            Assertions.Check(f.Now == first with { AngularFalloffDegrees = point ? 11 : 0 }, "only deliberate softness and transform changes");
        }
    }

    private static void CancelAndMiss()
    {
        var f = new Fixture();
        Assertions.Check(f.Tool.Cancel() == null && f.Tool.Step(LightPlacementInput.Press, null, 0) == null &&
                         f.Game.Calls.Count == 0 && f.Commits == 0, "cancel before press and missing press do nothing");
        f.Tool.Step(LightPlacementInput.Press, Cheek, 0);
        f.Tool.Step(LightPlacementInput.Move, Shoulder, 3);
        var held = f.Now;
        Assertions.Check(f.Tool.Step(LightPlacementInput.Move, null, 2) == null && f.Now == held, "a gap holds the preview");
        Assertions.Check(f.Tool.Step(LightPlacementInput.Release, null, 0) == null && f.Now == f.Before && f.Commits == 1,
            "release on a miss restores the original with no commit");
        f.Tool.Step(LightPlacementInput.Press, Shoulder, 0);
        f.Game.Live[f.View.Address] = f.Now with { Intensity = 9 };
        Assertions.Check(f.Tool.Cancel() == null && f.Now == f.Before with { Intensity = 9 }, "cancel leaves unrelated edits");
    }

    private static void Interrupted()
    {
        foreach (var cause in new[] { "other edit", "lock", "gone" })
        {
            var f = new Fixture();
            f.Tool.Step(LightPlacementInput.Press, Cheek, 0);
            if (cause == "lock")
                f.Held = true;
            else if (cause == "gone")
                f.Game.Vanish(f.View.Address);
            else
                f.Game.Live[f.View.Address] = f.Now with { Position = Vector3.One };
            f.Game.Calls.Clear();
            Assertions.Check(f.Tool.Step(LightPlacementInput.Move, Shoulder, 0) != null && f.Tool.Cancel() != null &&
                             f.Game.Calls.Count == 0 && f.Game.Violations.Count == 0, $"{cause} prevents more writes, even on cancel");
        }
    }
}
