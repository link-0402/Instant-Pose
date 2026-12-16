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
/// Pure C# controller compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed class PostFxController(IPostFxHost host)
{
    public const string NotInGPose = "Enter GPose to use post-processing effects.";

    public BackdropSettings Backdrop { get; private set; } = BackdropSettings.Default;
    public GodRaySettings GodRays { get; private set; } = GodRaySettings.Default;
    public DofSettings BokehDof { get; private set; } = DofSettings.Default;
    public ColorGradeSettings ColorGrade { get; private set; } = ColorGradeSettings.Default;
    public bool Bypass { get; private set; }

    public bool AnyEnabled => Backdrop.Enabled || GodRays.Enabled || BokehDof.Enabled || ColorGrade.Enabled;
    public int ActiveCount =>
        (Backdrop.Enabled ? 1 : 0) +
        (GodRays.Enabled ? 1 : 0) +
        (BokehDof.Enabled ? 1 : 0) +
        (ColorGrade.Enabled ? 1 : 0);
    public PostFxStatus Status => host.Status;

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

    public void SetBypass(bool bypass)
    {
        Bypass = bypass;
        Sync();
    }

    public PostFxRecord? CaptureRecord()
    {
        var record = new PostFxRecord(
            GodRays.Enabled ? GodRays : null,
            BokehDof.Enabled ? BokehDof : null,
            Backdrop.Enabled ? Backdrop : null,
            ColorGrade.Enabled ? ColorGrade : null);
        return record.HoldsAnything ? record : null;
    }

    public string? ApplyRecord(PostFxRecord record)
    {
        if (!host.InGPose)
            return NotInGPose;
        if (PostFxRecords.Problem(record) is { } invalid)
            return $"Couldn't apply effects: {invalid}";

        Backdrop = record.Backdrop is { Enabled: true } bd ? bd.Sanitize() : BackdropSettings.Default;
        GodRays = record.GodRays is { Enabled: true } gr ? gr.Sanitize() : GodRaySettings.Default;
        BokehDof = record.BokehDof is { Enabled: true } dof ? dof.Sanitize() : DofSettings.Default;
        ColorGrade = record.ColorGrade is { Enabled: true } cg ? cg.Sanitize() : ColorGradeSettings.Default;
        Bypass = false;
        Sync();
        return host.Status.Problem;
    }

    public void ResetAll()
    {
        Backdrop = BackdropSettings.Default;
        GodRays = GodRaySettings.Default;
        BokehDof = DofSettings.Default;
        ColorGrade = ColorGradeSettings.Default;
        Bypass = false;
        host.Disable();
    }

    public void Clear() => ResetAll();

    private void Sync()
    {
        if (AnyEnabled)
            host.SyncHooks(anyActive: true);
        else
            host.Disable();
    }
}
