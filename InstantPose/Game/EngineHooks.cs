namespace InstantPose.Game;

internal enum GBufferDebugView
{
    Final = 0,
    Normals = 1,
    Material = 2,
    Albedo = 3,
}

/// <summary>
/// Opt-in experimental engine hook settings capturing FFXIV's opaque G-Buffer MRTs.
/// Pure C#: compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record EngineHooksSettings
{
    public static readonly EngineHooksSettings Default = new();

    public bool CaptureGBuffer { get; init; }
    public GBufferDebugView GBufferDebugView { get; init; } = GBufferDebugView.Final;

    public bool AnyEnabled => CaptureGBuffer;

    public EngineHooksSettings Sanitize() => this with
    {
        GBufferDebugView = Enum.IsDefined(GBufferDebugView) ? GBufferDebugView : GBufferDebugView.Final,
    };
}
