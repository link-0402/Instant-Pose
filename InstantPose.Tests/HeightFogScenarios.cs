using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class HeightFogScenarios
{
    public static void Run()
    {
        Scenarios.Run(SanitizeAndPresetsPreserveFloorY);
        Scenarios.Run(WorldPosReconstructionRoundtripsCleanly);
        Scenarios.Run(LightsSortByNearestAndOrthoSetsFlag);
        Scenarios.Run(PostFxRecordRoundtripsHeightFog);
    }

    static void SanitizeAndPresetsPreserveFloorY()
    {
        var dirty = new HeightFogSettings
        {
            Enabled = true,
            Density = 9f,
            HeightDensity = -2f,
            MaxOpacity = float.NaN,
            FloorY = 2.4f,
            HeightFalloff = 0f,
            FarFogCap = 9999f,
            Anisotropy = 0.99f,
            DebugView = (HeightFogDebugView)88,
        }.Sanitize();

        Assertions.Check(MathF.Abs(dirty.Density - 0.5f) < 1e-4f, "Density clamped to 0.5");
        Assertions.Check(dirty.HeightDensity == 0f, "HeightDensity clamped to 0");
        Assertions.Check(MathF.Abs(dirty.MaxOpacity - 0.85f) < 1e-4f, "NaN MaxOpacity restores 0.85");
        Assertions.Check(dirty.HeightFalloff >= 0.05f, "Falloff clamped to 0.05");
        Assertions.Check(MathF.Abs(dirty.FarFogCap - 500f) < 1e-4f, "FarFogCap clamped to 500");
        Assertions.Check(dirty.Anisotropy <= 0.92f, "Anisotropy clamped <= 0.92");
        Assertions.Check(dirty.DebugView == HeightFogDebugView.Final, "Invalid DebugView falls back to Final");

        var ankle = HeightFogPresets.Apply(dirty, "Ankle Ground Mist");
        Assertions.Check(ankle is { Enabled: true } && MathF.Abs(ankle.FloorY - 2.4f) < 1e-4f && ankle.HeightFalloff > 1.5f,
            "Ankle Ground Mist preset preserves FloorY");
    }

    static void WorldPosReconstructionRoundtripsCleanly()
    {
        var camEye = new Vector3(1.5f, 3.0f, 8.0f);
        var view = Matrix4x4.CreateLookAt(camEye, new Vector3(1.5f, 2.0f, 0.0f), Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3f, 16f / 9f, 0.1f, 1000f);

        var p = HeightFogMath.Build(HeightFogSettings.Default with { Enabled = true }, new EffectView(1920, 1080, 0.1f, 1000f, Vector2.One, true, true, false, (view, proj)), 0f);
        var targetWorld = new Vector3(3.2f, 1.8f, -2.5f);
        var viewPt = Vector3.Transform(targetWorld, view);
        var clip = Vector4.Transform(new Vector4(targetWorld, 1f), view * proj);
        var uv = new Vector2((clip.X / clip.W + 1f) * 0.5f, (1f - clip.Y / clip.W) * 0.5f);

        var none = new EffectView(1920, 1080, 0.1f, 1000f, Vector2.One, true, true, false, null);
        var fogAlone = HeightFogMath.Build(HeightFogSettings.Default, none, 0f);
        Assertions.Check(fogAlone is { InvProjX: 1f, InvProjY: 1f } && ParticleMath.Build(ParticleSettings.Default, none, null, 0f).ProjM11 == 1.732f,
            "height fog: without a camera it keeps its own projection, not the other effects' 60 degrees");

        var reconstructed = HeightFogMath.ReconstructWorldPos(uv, -viewPt.Z, p);
        var err = Vector3.Distance(targetWorld, reconstructed);
        Assertions.Check(err < 1e-3f, $"World position roundtrips from UV + linear depth within 1mm (err={err:F6}m)");
    }

    static void LightsSortByNearestAndOrthoSetsFlag()
    {
        var lights = new FogLightInput[]
        {
            new(new Vector3(0f, 0f, -50f), Vector3.One, 2f, 10f),
            new(new Vector3(0f, 0f, -3f), new Vector3(1f, 0.5f, 0.2f), 4f, 8f),
            new(new Vector3(0f, 0f, -10f), Vector3.UnitZ, 1f, 6f),
            new(new Vector3(0f, 0f, -1f), Vector3.UnitY, 3f, 5f),
            new(new Vector3(0f, 0f, -20f), Vector3.UnitX, 5f, 12f),
        };

        var built = HeightFogMath.Build(
            HeightFogSettings.Default with { Enabled = true, LinkLights = true },
            new EffectView(1920, 1080, 0.1f, 1000f, Vector2.One, true, true, isOrtho: true, (Matrix4x4.Identity, Matrix4x4.Identity)), 1.5f, lights);

        Assertions.Check(built.LightCount == 4, "Caps linked fog lights at 4");
        Assertions.Check(MathF.Abs(built.Light0PosRange.Z - (-1f)) < 1e-4f && MathF.Abs(built.Light1PosRange.Z - (-3f)) < 1e-4f,
            "Nearest placed lights appear first");
        Assertions.Check((built.Flags & (uint)HeightFogFlags.IsOrtho) != 0, "Ortho camera sets IsOrtho flag");
    }

    static void PostFxRecordRoundtripsHeightFog()
    {
        var rec = new PostFxRecord(HeightFog: new HeightFogSettings
        {
            Enabled = true,
            Density = 0.045f,
            HeightDensity = 0.55f,
            FloorY = -1.25f,
            NoisePhase = 3.5f,
            DebugView = HeightFogDebugView.FogOnly,
        });

        var text = PostFxRecords.ToText(rec, out var err);
        Assertions.Check(err == null && text != null, "HeightFog serializes to JSON text");
        var back = PostFxRecords.FromText(text!, out var err2);
        Assertions.Check(err2 == null && back?.HeightFog != null, "HeightFog deserializes cleanly");
        Assertions.Check(MathF.Abs(back!.HeightFog!.FloorY - (-1.25f)) < 1e-3f && back.HeightFog.DebugView == HeightFogDebugView.FogOnly,
            "HeightFog fields survive roundtrip");
    }
}
