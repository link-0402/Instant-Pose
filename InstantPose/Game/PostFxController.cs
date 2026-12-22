namespace InstantPose.Game;

internal sealed record PostFxStatus(
    bool Hooked,
    bool PreUiActive,
    bool Bypass,
    int ActivePassCount,
    long FramesRendered,
    long PreUiFrames,
    long FallbackFrames,
    uint Width,
    uint Height,
    bool HasDepth,
    bool DepthFellBack,
    string? Problem,
    bool GBufferActive = false,
    uint GBufferWidth = 0,
    uint GBufferHeight = 0,
    bool GBufferWaiting = false,
    int AoAccumulatedFrames = 0,
    bool AoHistoryReset = false,
    AoMidFrameStatus? AoMidFrame = null);

/// <summary>
/// The mid-frame AO prototype's counters since its mode last changed: frames it wrote the game's AO texture (Frames), frames
/// the texture read back at the bind after the composite was the cached one (Validated) or wasn't (Mismatches), frames with
/// the mode on that drew the AO at the end of the frame instead (FellBack), the cached texture's size and DXGI format, and
/// whether three mismatches in a row switched it off until the mode changes (Latched).
/// </summary>
internal sealed record AoMidFrameStatus(
    AoMidFrameMode Mode,
    long Frames,
    long Validated,
    long Mismatches,
    long FellBack,
    uint GameAoWidth,
    uint GameAoHeight,
    uint GameAoFormat,
    bool Latched,
    string? Problem);

internal interface IPostFxHost
{
    bool InGPose { get; }
    void SyncHooks(bool anyActive);
    void Disable();
    PostFxStatus Status { get; }
}

/// <summary>
/// Owns all Pre-UI native post-processing states in GPose and keeps hooks attached only while at least one effect is enabled.
/// The height fog is drawn here too, but it is the World editor's (shared like the environment in GPose Together): the effects'
/// count, record, record apply and <see cref="ResetEffects"/> leave it out; <see cref="Clear"/> clears it with the rest.
/// Pure C# controller compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed class PostFxController(IPostFxHost host)
{
    public const string NotInGPose = "Enter GPose to use post-processing effects.";

    public DepthLightingSettings DepthLighting { get; private set; } = DepthLightingSettings.Default;
    public BackdropSettings Backdrop { get; private set; } = BackdropSettings.Default;
    public HeightFogSettings HeightFog { get; private set; } = HeightFogSettings.Default;
    public ParticleSettings Particles { get; private set; } = ParticleSettings.Default;
    public GodRaySettings GodRays { get; private set; } = GodRaySettings.Default;
    public BloomFlareSettings BloomFlare { get; private set; } = BloomFlareSettings.Default;
    public DofSettings BokehDof { get; private set; } = DofSettings.Default;
    public ColorGradeSettings ColorGrade { get; private set; } = ColorGradeSettings.Default;
    public EngineHooksSettings EngineHooks { get; private set; } = EngineHooksSettings.Default;
    public ShaderLightsSettings ShaderLights { get; private set; } = ShaderLightsSettings.Default;
    public SsgiSettings Ssgi { get; private set; } = SsgiSettings.Default;
    public DropShadowSettings DropShadow { get; private set; } = DropShadowSettings.Default;
    public bool Bypass { get; private set; }

    /// <summary>Whether a still is being taken: the host then draws with no effect on too, since its pictures come from there.</summary>
    public bool Capturing { get; private set; }

    /// <summary>Whether the host has anything to do: an effect on, or a still being taken.</summary>
    public bool NeedsHost => AnyEnabled || Capturing;

    public bool AnyEnabled =>
        DepthLighting.Enabled || Backdrop.Enabled || HeightFog.Enabled || Particles.Enabled ||
        GodRays.Enabled || BloomFlare.Enabled || BokehDof.Enabled || ColorGrade.Enabled ||
        EngineHooks.AnyEnabled || ShaderLights.Enabled || Ssgi.Enabled || DropShadow.Enabled;

    /// <summary>The effects on, the fog not counted (it is the World editor's).</summary>
    public int ActiveCount =>
        (DepthLighting.Enabled ? 1 : 0) +
        (Backdrop.Enabled ? 1 : 0) +
        (Particles.Enabled ? 1 : 0) +
        (GodRays.Enabled ? 1 : 0) +
        (BloomFlare.Enabled ? 1 : 0) +
        (BokehDof.Enabled ? 1 : 0) +
        (ColorGrade.Enabled ? 1 : 0) +
        (EngineHooks.AnyEnabled ? 1 : 0) +
        (ShaderLights.Enabled ? 1 : 0) +
        (Ssgi.Enabled ? 1 : 0) +
        (DropShadow.Enabled ? 1 : 0);

    public PostFxStatus Status => host.Status;

    public string? SetDepthLighting(DepthLightingSettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !host.InGPose)
            return NotInGPose;

        DepthLighting = clean;
        Sync();
        return host.Status.Problem;
    }

    public string? ApplyDepthLightingPreset(string name)
    {
        if (DepthLightingPresets.Apply(DepthLighting, name) is not { } next)
            return $"Unknown contact AO preset '{name}'.";
        return SetDepthLighting(next);
    }

    public string? SetBackdrop(BackdropSettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !host.InGPose)
            return NotInGPose;

        Backdrop = clean;
        Sync();
        return host.Status.Problem;
    }

    public string? ApplyBackdropPreset(string name)
    {
        if (BackdropPresets.Apply(Backdrop, name) is not { } next)
            return $"Unknown backdrop preset '{name}'.";
        return SetBackdrop(next);
    }

    public string? SetHeightFog(HeightFogSettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !host.InGPose)
            return NotInGPose;

        HeightFog = clean;
        Sync();
        return host.Status.Problem;
    }

    public string? ApplyHeightFogPreset(string name)
    {
        if (HeightFogPresets.Apply(HeightFog, name) is not { } next)
            return $"Unknown height fog preset '{name}'.";
        return SetHeightFog(next);
    }

    public string? SetParticles(ParticleSettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !host.InGPose)
            return NotInGPose;

        Particles = clean;
        Sync();
        return host.Status.Problem;
    }

    public string? ApplyParticlePreset(string name)
    {
        if (ParticlePresets.Apply(Particles, name) is not { } next)
            return $"Unknown particle preset '{name}'.";
        return SetParticles(next);
    }

    public string? SetGodRays(GodRaySettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !host.InGPose)
            return NotInGPose;

        GodRays = clean;
        Sync();
        return host.Status.Problem;
    }

    public string? ApplyGodRayPreset(string name)
    {
        if (GodRayPresets.Apply(GodRays, name) is not { } next)
            return $"Unknown god ray preset '{name}'.";
        return SetGodRays(next);
    }

    public string? SetBloomFlare(BloomFlareSettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !host.InGPose)
            return NotInGPose;

        BloomFlare = clean;
        Sync();
        return host.Status.Problem;
    }

    public string? ApplyBloomFlarePreset(string name)
    {
        if (BloomFlarePresets.Apply(BloomFlare, name) is not { } next)
            return $"Unknown bloom preset '{name}'.";
        return SetBloomFlare(next);
    }

    public string? SetDof(DofSettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !host.InGPose)
            return NotInGPose;

        BokehDof = clean;
        Sync();
        return host.Status.Problem;
    }

    public string? ApplyDofPreset(string name)
    {
        if (DofPresets.Apply(BokehDof, name) is not { } next)
            return $"Unknown Bokeh DoF preset '{name}'.";
        return SetDof(next);
    }

    public string? SetColorGrade(ColorGradeSettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !host.InGPose)
            return NotInGPose;

        ColorGrade = clean;
        Sync();
        return host.Status.Problem;
    }

    public string? ApplyColorGradePreset(string name)
    {
        if (ColorGradePresets.Apply(ColorGrade, name) is not { } next)
            return $"Unknown color grading preset '{name}'.";
        return SetColorGrade(next);
    }

    public string? SetEngineHooks(EngineHooksSettings next)
    {
        var clean = next.Sanitize();
        if (clean.AnyEnabled && !host.InGPose)
            return NotInGPose;

        EngineHooks = clean;
        Sync();
        return host.Status.Problem;
    }

    public string? SetShaderLights(ShaderLightsSettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !host.InGPose)
            return NotInGPose;

        ShaderLights = clean;
        Sync();
        return host.Status.Problem;
    }

    public string? SetSsgi(SsgiSettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !host.InGPose)
            return NotInGPose;

        Ssgi = clean;
        Sync();
        return host.Status.Problem;
    }

    public string? ApplySsgiPreset(string name)
    {
        if (SsgiPresets.Apply(Ssgi, name) is not { } next)
            return $"Unknown SSGI preset '{name}'.";
        return SetSsgi(next);
    }

    public string? SetDropShadow(DropShadowSettings next)
    {
        var clean = next.Sanitize();
        if (clean.Enabled && !host.InGPose)
            return NotInGPose;

        DropShadow = clean;
        Sync();
        return host.Status.Problem;
    }

    public void SetBypass(bool bypass)
    {
        Bypass = bypass;
        Sync();
    }

    /// <summary>Keeps the host drawing while a still is taken, whatever the effects do.</summary>
    public void SetCapturing(bool capturing)
    {
        Capturing = capturing;
        Sync();
    }

    /// <summary>The effects on as a record, without the fog (saved with the environment now); null when none is on.</summary>
    public PostFxRecord? CaptureRecord()
    {
        var record = new PostFxRecord(
            GodRays.Enabled ? GodRays : null,
            BokehDof.Enabled ? BokehDof : null,
            Backdrop.Enabled ? Backdrop : null,
            ColorGrade.Enabled ? ColorGrade : null,
            null,
            BloomFlare.Enabled ? BloomFlare : null,
            DepthLighting.Enabled ? DepthLighting : null,
            Particles.Enabled ? Particles : null,
            EngineHooks.AnyEnabled ? EngineHooks : null,
            ShaderLights.Enabled ? ShaderLights : null,
            Ssgi.Enabled ? Ssgi : null,
            DropShadow.Enabled ? DropShadow : null);
        return record.HoldsAnything ? record : null;
    }

    /// <summary>
    /// Replaces the effects with the record's (one it doesn't hold is reset). The fog is left as it is: an older record's fog is the caller's
    /// to apply, through GPose Together's gate.
    /// </summary>
    public string? ApplyRecord(PostFxRecord record)
    {
        if (!host.InGPose)
            return NotInGPose;
        if (PostFxRecords.Problem(record) is { } invalid)
            return $"Couldn't apply effects: {invalid}";

        // The mid-frame AO mode is a debug switch, not part of a look: records don't carry it and loading one keeps it.
        DepthLighting = (record.DepthLighting is { Enabled: true } dl ? dl.Sanitize() : DepthLightingSettings.Default) with
        {
            AoMidFrame = DepthLighting.AoMidFrame,
        };
        Backdrop = record.Backdrop is { Enabled: true } bd ? bd.Sanitize() : BackdropSettings.Default;
        Particles = record.Particles is { Enabled: true } pt ? pt.Sanitize() : ParticleSettings.Default;
        GodRays = record.GodRays is { Enabled: true } gr ? gr.Sanitize() : GodRaySettings.Default;
        BloomFlare = record.BloomFlare is { Enabled: true } bf ? bf.Sanitize() : BloomFlareSettings.Default;
        BokehDof = record.BokehDof is { Enabled: true } dof ? dof.Sanitize() : DofSettings.Default;
        ColorGrade = record.ColorGrade is { Enabled: true } cg ? cg.Sanitize() : ColorGradeSettings.Default;
        EngineHooks = record.EngineHooks is { AnyEnabled: true } eh ? eh.Sanitize() : EngineHooksSettings.Default;
        ShaderLights = record.ShaderLights is { Enabled: true } sl ? sl.Sanitize() : ShaderLightsSettings.Default;
        Ssgi = record.Ssgi is { Enabled: true } gi ? gi.Sanitize() : SsgiSettings.Default;
        DropShadow = record.DropShadow is { Enabled: true } ds ? ds.Sanitize() : DropShadowSettings.Default;
        Bypass = false;
        Sync();
        return host.Status.Problem;
    }

    /// <summary>
    /// The Effects panel's Reset all: every effect and the bypass off and back to its default, the fog (the World tab's) and the shader lights
    /// (the Lights group's row) kept, synced once so the fog never blinks.
    /// </summary>
    public void ResetEffects() => Reset(keepFog: true, keepShaderLights: true);

    /// <summary>Every effect off and back to its default, the fog and the shader lights included.</summary>
    public void ResetAll() => Reset(keepFog: false, keepShaderLights: false);

    private void Reset(bool keepFog, bool keepShaderLights)
    {
        DepthLighting = DepthLightingSettings.Default;
        Backdrop = BackdropSettings.Default;
        if (!keepFog)
            HeightFog = HeightFogSettings.Default;
        Particles = ParticleSettings.Default;
        GodRays = GodRaySettings.Default;
        BloomFlare = BloomFlareSettings.Default;
        BokehDof = DofSettings.Default;
        ColorGrade = ColorGradeSettings.Default;
        EngineHooks = EngineHooksSettings.Default;
        if (!keepShaderLights)
            ShaderLights = ShaderLightsSettings.Default;
        Ssgi = SsgiSettings.Default;
        DropShadow = DropShadowSettings.Default;
        Bypass = false;
        Sync();
    }

    public void Clear() => ResetAll();

    private void Sync()
    {
        if (NeedsHost)
            host.SyncHooks(anyActive: true);
        else
            host.Disable();
    }
}
