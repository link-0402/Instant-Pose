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

    public GodRaySettings GodRays { get; private set; } = GodRaySettings.Default;
    public DofSettings BokehDof { get; private set; } = DofSettings.Default;
    public bool Bypass { get; private set; }

    public bool AnyEnabled => GodRays.Enabled || BokehDof.Enabled;
    public int ActiveCount => (GodRays.Enabled ? 1 : 0) + (BokehDof.Enabled ? 1 : 0);
    public PostFxStatus Status => host.Status;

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

    public void SetBypass(bool bypass)
    {
        Bypass = bypass;
        Sync();
    }

    public PostFxRecord? CaptureRecord()
    {
        var record = new PostFxRecord(
            GodRays.Enabled ? GodRays : null,
            BokehDof.Enabled ? BokehDof : null);
        return record.HoldsAnything ? record : null;
    }

    public string? ApplyRecord(PostFxRecord record)
    {
        if (!host.InGPose)
            return NotInGPose;
        if (PostFxRecords.Problem(record) is { } invalid)
            return $"Couldn't apply effects: {invalid}";

        GodRays = record.GodRays is { Enabled: true } gr ? gr.Sanitize() : GodRaySettings.Default;
        BokehDof = record.BokehDof is { Enabled: true } dof ? dof.Sanitize() : DofSettings.Default;
        Bypass = false;
        Sync();
        return host.Status.Problem;
    }

    public void ResetAll()
    {
        GodRays = GodRaySettings.Default;
        BokehDof = DofSettings.Default;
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
