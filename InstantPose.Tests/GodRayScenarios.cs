using System.Numerics;
using System.Runtime.InteropServices;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class GodRayScenarios
{
    public static void Run()
    {
        Scenarios.Run(ConstantBufferLayout);
        Scenarios.Run(SanitizeBounds);
        Scenarios.Run(DirectionVectors);
        Scenarios.Run(WorldProjection);
        Scenarios.Run(PresetsAndController);
    }

    static void ConstantBufferLayout()
    {
        Assertions.Check(Marshal.SizeOf<GodRayFrameParams>() == 128, "god rays: GPU constant buffer struct is 128 bytes");
    }

    static void SanitizeBounds()
    {
        var dirty = new GodRaySettings
        {
            Enabled = true,
            SourceMode = (GodRaySourceMode)99,
            AngleDegrees = -45f,
            ScreenPos = new Vector2(float.NaN, 10f),
            WorldPos = new Vector3(float.PositiveInfinity, 1f, 2f),
            HasWorldPos = true,
            SourceRadius = 0f,
            Falloff = 99f,
            Samples = 4,
            Density = 10f,
            Decay = 2f,
            Weight = -1f,
            Intensity = float.NaN,
            Tint = new Vector3(-1f, 2f, 0.5f),
            Threshold = 5f,
            Softness = 0f,
            SkyDepth = 0.1f,
            DepthSoftness = 0f,
            ForegroundOcclusion = 3f,
            OcclusionRange = 0f,
            BilateralSharpness = 999f,
            DebugView = (GodRayDebugView)42,
        };

        var clean = dirty.Sanitize();
        Assertions.Check(clean.SourceMode == GodRaySourceMode.Directional, "sanitize: invalid source mode resets to Directional");
        Assertions.Check(MathF.Abs(clean.AngleDegrees - 315f) < 1e-4f, "sanitize: negative angle wraps into [0, 360)");
        Assertions.Check(MathF.Abs(clean.ScreenPos.X - 0.50f) < 1e-4f && MathF.Abs(clean.ScreenPos.Y - 1.50f) < 1e-4f, "sanitize: NaN resets to default and large coordinate clamps");
        Assertions.Check(!clean.HasWorldPos && clean.WorldPos == Vector3.Zero, "sanitize: non-finite world spot clears HasWorldPos");
        Assertions.Check(clean.Samples == 16 && MathF.Abs(clean.Decay - 0.999f) < 1e-5f, "sanitize: samples and decay clamp into range");
        Assertions.Check(MathF.Abs(clean.Intensity - 1.20f) < 1e-4f && clean.Tint == new Vector3(0f, 1f, 0.5f), "sanitize: intensity fallback and tint clamp");
        Assertions.Check(clean.DebugView == GodRayDebugView.Final, "sanitize: invalid debug view resets to Final");
    }

    static void DirectionVectors()
    {
        static bool Near(Vector2 a, float x, float y) => MathF.Abs(a.X - x) < 1e-4f && MathF.Abs(a.Y - y) < 1e-4f;

        Assertions.Check(Near(GodRayMath.DirectionVector(0f), 0f, -1f), "direction 0°: top (0, -1)");
        Assertions.Check(Near(GodRayMath.DirectionVector(90f), 1f, 0f), "direction 90°: right (+1, 0)");
        Assertions.Check(Near(GodRayMath.DirectionVector(180f), 0f, 1f), "direction 180°: bottom (0, +1)");
        Assertions.Check(Near(GodRayMath.DirectionVector(270f), -1f, 0f), "direction 270°: left (-1, 0)");
        var s = MathF.Sqrt(0.5f);
        Assertions.Check(Near(GodRayMath.DirectionVector(45f), s, -s), "direction 45°: top-right");
        Assertions.Check(Near(GodRayMath.DirectionVector(315f), -s, -s), "direction 315°: top-left");
    }

    static void WorldProjection()
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(0f, 1f, 0f), new Vector3(0f, 1f, -5f), Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 16f / 9f, 0.1f, 1000f);

        var center = GodRayMath.ProjectWorld(new Vector3(0f, 1f, -10f), view, proj, autoFadeOffScreen: true);
        Assertions.Check(center.Visible && MathF.Abs(center.Uv.X - 0.5f) < 1e-3f && MathF.Abs(center.Uv.Y - 0.5f) < 1e-3f,
            "project: straight-ahead point lands at screen centre (0.5, 0.5)");
        Assertions.Check(MathF.Abs(center.LinearDepth - 0.01f) < 1e-3f && MathF.Abs(center.Fade - 1f) < 1e-4f,
            "project: 10 m depth maps to 0.01 linear depth with fade 1");

        var behind = GodRayMath.ProjectWorld(new Vector3(0f, 1f, 5f), view, proj, autoFadeOffScreen: true);
        Assertions.Check(!behind.Visible && behind.Fade == 0f, "project: point behind camera is invisible with fade 0");

        var built = GodRayMath.Build(
            GodRaySettings.Default with { Enabled = true, SourceMode = GodRaySourceMode.WorldSpot, WorldPos = new Vector3(0f, 1f, -10f), HasWorldPos = true },
            1920, 1080, 0.1f, new Vector2(0.67f, 0.67f), hasDepth: true, reversedZ: true, camera: (view, proj), linkedLightWorld: null);
        Assertions.Check((built.Flags & (uint)GodRayFlags.Has3DDepth) != 0 && MathF.Abs(built.DepthScaleX - 0.67f) < 1e-4f,
            "build: 3D world spot sets Has3DDepth and passes DLSS depth scale");
    }

    static void PresetsAndController()
    {
        var baseSettings = GodRaySettings.Default with
        {
            Enabled = true,
            SourceMode = GodRaySourceMode.Screen,
            ScreenPos = new Vector2(0.25f, 0.35f),
        };
        var preset = GodRayPresets.Apply(baseSettings, "Cathedral Window");
        Assertions.Check(preset != null && preset.Enabled && preset.SourceMode == GodRaySourceMode.Screen &&
                         preset.ScreenPos == new Vector2(0.25f, 0.35f) && MathF.Abs(preset.Intensity - 1.55f) < 1e-4f,
            "presets: Cathedral Window preserves source placement and updates mood");

        var game = new FakeGodRayGame();
        var controller = new GodRayController(game);
        Assertions.Check(controller.Set(GodRaySettings.Default with { Enabled = true }) == GodRayController.NotInGPose && !controller.Settings.Enabled,
            "controller: refuses enabling outside GPose");

        game.InGPose = true;
        Assertions.Check(controller.Set(GodRaySettings.Default with { Enabled = true, Intensity = 2.0f }) == null && game.ApplyCount == 1,
            "controller: applies in GPose");

        controller.Clear();
        Assertions.Check(!controller.Settings.Enabled && game.DisableCount == 1,
            "controller: clear disables and resets settings");
    }

    private sealed class FakeGodRayGame : IGodRayGame
    {
        public bool InGPose { get; set; }
        public int ApplyCount { get; private set; }
        public int DisableCount { get; private set; }
        public GodRayStatus Status { get; } = new(false, false, 0, 0, 0, 0, 0, false, false, null);

        public void Apply(GodRaySettings settings) => ApplyCount++;
        public void Disable() => DisableCount++;
    }
}
