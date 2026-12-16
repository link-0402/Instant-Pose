namespace InstantPose.Game;

public enum HdrDebugView
{
    Final = 0,
    HdrHeatmap = 1,
    HdrRaw = 2,
    NitsHeatmap = 3,
}

internal enum GBufferDebugView
{
    Final = 0,
    Normals = 1,
    Material = 2,
    Albedo = 3,
}

/// <summary>
/// Opt-in experimental engine hook settings capturing FFXIV's Pre-Tonemap linear HDR buffer and opaque G-Buffer MRTs.
/// Pure C#: compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record EngineHooksSettings
{
    public static readonly EngineHooksSettings Default = new();

    public bool UsePreTonemapHdr { get; init; }
    public HdrDebugView HdrDebugView { get; init; } = HdrDebugView.Final;
    public bool CaptureGBuffer { get; init; }
    public GBufferDebugView GBufferDebugView { get; init; } = GBufferDebugView.Final;

    public bool AnyEnabled => UsePreTonemapHdr || CaptureGBuffer;

    public EngineHooksSettings Sanitize() => this with
    {
        HdrDebugView = Enum.IsDefined(HdrDebugView) ? HdrDebugView : HdrDebugView.Final,
        GBufferDebugView = Enum.IsDefined(GBufferDebugView) ? GBufferDebugView : GBufferDebugView.Final,
    };
}
