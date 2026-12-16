using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class ParticleScenarios
{
    public static void Run()
    {
        Scenarios.Run(SanitizePresetsAndFreezeTimeWork);
        Scenarios.Run(PostFxRecordRoundtripsParticlesAndStripsSpritePath);
    }

    static void SanitizePresetsAndFreezeTimeWork()
    {
        var dirty = new ParticleSettings
        {
            Enabled = true,
            Style = (ParticleStyle)77,
            Anchor = (ParticleAnchor)99,
            Count = 5000,
            Size = -1f,
            Opacity = 3f,
            FreezeTime = true,
            TimePhase = 4.25f,
            DebugView = (ParticleDebugView)44,
        }.Sanitize();

        Assertions.Check(dirty.Style == ParticleStyle.Dust && dirty.Anchor == ParticleAnchor.SelectedActor,
            "Invalid particle style/anchor reset to defaults");
        Assertions.Check(dirty.Count == 1024 && dirty.Size >= 0.005f && dirty.Opacity <= 1.0f,
            "Particle count/size/opacity clamped");
        Assertions.Check(dirty.DebugView == ParticleDebugView.Final, "Invalid DebugView resets to Final");

        var tA = ParticleMath.EffectiveTime(dirty, 10f);
        var tB = ParticleMath.EffectiveTime(dirty, 99f);
        Assertions.Check(MathF.Abs(tA - tB) < 1e-5f && MathF.Abs(tA - 4.25f) < 1e-4f,
            "Frozen particle time ignores elapsed wall clock");

        var unfrozen = dirty with { FreezeTime = false };
        Assertions.Check(ParticleMath.EffectiveTime(unfrozen, 10f) > ParticleMath.EffectiveTime(unfrozen, 2f),
            "Unfrozen particle time advances monotonically");

        var sakura = ParticlePresets.Apply(dirty, "Sakura Petals");
        Assertions.Check(sakura is { Style: ParticleStyle.Petals, Additive: false },
            "Sakura Petals preset uses alpha-blended petals");

        var rain = ParticlePresets.Apply(ParticleSettings.Default, "Rain Streaks");
        Assertions.Check(rain is { Style: ParticleStyle.Rain, Count: 1024 } &&
            MathF.Abs(rain.Size - 0.008f) < 1e-5f &&
            MathF.Abs(rain.Opacity - 0.07f) < 1e-4f &&
            MathF.Abs(rain.Speed - 1.00f) < 1e-4f,
            "Rain Streaks preset matches updated defaults");

        var embers = ParticlePresets.Apply(ParticleSettings.Default, "Warm Embers");
        Assertions.Check(embers is { Style: ParticleStyle.Embers, Count: 1024 } &&
            MathF.Abs(embers.Size - 0.010f) < 1e-5f &&
            MathF.Abs(embers.Opacity - 0.25f) < 1e-4f &&
            MathF.Abs(embers.Speed - 0.36f) < 1e-4f,
            "Warm Embers preset matches updated defaults");
    }

    static void PostFxRecordRoundtripsParticlesAndStripsSpritePath()
    {
        var rec = new PostFxRecord(Particles: new ParticleSettings
        {
            Enabled = true,
            Style = ParticleStyle.Embers,
            Count = 320,
            FreezeTime = true,
            TimePhase = 2.5f,
            SpriteFile = @"C:\Private\Sprites\sparkle.png",
            DebugView = ParticleDebugView.ParticlesOnly,
        });

        var text = PostFxRecords.ToText(rec, out var err);
        Assertions.Check(err == null && text != null, "Particles serialize cleanly");
        var back = PostFxRecords.FromText(text!, out var err2);
        Assertions.Check(err2 == null && back?.Particles != null, "Particles deserialize cleanly");
        Assertions.Check(back!.Particles!.SpriteFile == "sparkle.png" && back.Particles.Style == ParticleStyle.Embers,
            $"Particles SpriteFile strips private disk directory ({back.Particles.SpriteFile})");
    }
}
