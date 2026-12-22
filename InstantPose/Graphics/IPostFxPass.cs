using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Per-frame shared state prepared on the framework thread (or test harness) and consumed by active <see cref="IPostFxPass"/> stages.
/// Pure data container compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal struct PostFxFrameData
{
    public uint Width { get; set; }
    public uint Height { get; set; }
    public float NearPlane { get; set; }
    public float FarPlane { get; set; }
    public float TimeSeconds { get; set; }
    public Vector2 DepthScale { get; set; }
    public bool HasDepth { get; set; }
    public bool ReversedZ { get; set; }
    public bool IsOrtho { get; set; }
    public bool Bypass { get; set; }
    /// <summary>A still averages frames whose camera moves over a lens: noise must differ from frame to frame even when a history starts over.</summary>
    public bool Averaged { get; set; }
    public Matrix4x4 View { get; set; }
    public Matrix4x4 Projection { get; set; }
    public Matrix4x4 InvViewProj { get; set; }
    public Vector3 CameraPos { get; set; }

    // Effect payloads
    public bool AmbientOcclusionActive { get; set; }
    public AoFrameParams AmbientOcclusion { get; set; }
    /// <summary>The mid-frame AO mode this frame uses (Off for the end-of-frame path); see <see cref="DepthLightingSettings.EffectiveMidFrame"/>.</summary>
    public AoMidFrameMode AoMidFrame { get; set; }
    public bool DepthLightingActive { get; set; }
    public DepthLightingFrameParams DepthLighting { get; set; }
    public bool BackdropActive { get; set; }
    public BackdropFrameParams Backdrop { get; set; }
    public string? BackdropImagePath { get; set; }
    public BackdropFitMode BackdropFit { get; set; }
    public float BackdropImageScale { get; set; }
    public bool HeightFogActive { get; set; }
    public HeightFogFrameParams HeightFog { get; set; }
    public bool ParticlesActive { get; set; }
    public ParticleFrameParams Particles { get; set; }
    public string? ParticleSpritePath { get; set; }
    public bool GodRaysActive { get; set; }
    public GodRayFrameParams GodRays { get; set; }
    public bool BloomFlareActive { get; set; }
    public BloomFlareFrameParams BloomFlare { get; set; }
    public bool DofActive { get; set; }
    public DofFrameParams Dof { get; set; }
    public bool ColorGradeActive { get; set; }
    public ColorGradeFrameParams ColorGrade { get; set; }
    public string? LutFilePath { get; set; }
    public bool CaptureGBuffer { get; set; }
    public GBufferDebugView GBufferDebugView { get; set; }
    public bool ShaderLightsActive { get; set; }
    public ShaderLightsFrameParams ShaderLights { get; set; }
    public bool SsgiActive { get; set; }
    public SsgiFrameParams Ssgi { get; set; }
    public bool DropShadowActive { get; set; }
    public DropShadowFrameParams DropShadow { get; set; }
}

internal readonly struct PostFxCaptureInputs
{
    public nint GBufferNormalSrv { get; init; }
    public nint GBufferMaterialSrv { get; init; }
    public nint GBufferAlbedoSrv { get; init; }
    public uint GBufferWidth { get; init; }
    public uint GBufferHeight { get; init; }
    public Vector2 GBufferScale { get; init; }
    public nint HairGBufferNormalSrv { get; init; }
    public nint HairGBufferMaterialSrv { get; init; }
    public nint HairGBufferAlbedoSrv { get; init; }
    public uint HairGBufferWidth { get; init; }
    public uint HairGBufferHeight { get; init; }
    public Vector2 HairGBufferScale { get; init; }
}

/// <summary>
/// Execution context handed to each <see cref="IPostFxPass"/> by <see cref="PostFxPipeline"/> inside a single
/// <see cref="D3D11StateBackup"/> block. All color inputs/outputs live in linear <c>RGBA16F</c>.
/// </summary>
internal readonly unsafe struct PostFxExecContext
{
    public nint Device { get; init; }
    public nint Context { get; init; }
    public uint Width { get; init; }
    public uint Height { get; init; }
    public nint VsFullscreen { get; init; }
    public nint SamplerLinear { get; init; }
    public nint SamplerPoint { get; init; }
    public nint BlendOpaque { get; init; }
    public nint BlendAlpha { get; init; }
    public nint BlendAdditive { get; init; }
    public nint DepthDisabled { get; init; }
    public nint RasterNone { get; init; }
    public nint SceneCopySrv { get; init; }
    public nint DepthSrv { get; init; }
    /// <summary>The depth texture's size (0 without depth); times <see cref="PostFxFrameData.DepthScale"/> it is the render resolution.</summary>
    public uint DepthWidth { get; init; }
    public uint DepthHeight { get; init; }
    /// <summary>Counts every <see cref="PostFxPipeline.Render"/> call, including ones that draw no pass, so a pass can tell
    /// whether it also ran on the frame before.</summary>
    public long FrameIndex { get; init; }
    public nint SolidDepthSrv { get; init; }
    public nint GBufNormalSrv { get; init; }
    public nint GBufMaterialSrv { get; init; }
    public nint GBufAlbedoSrv { get; init; }
    public Vector2 GBufferScale { get; init; }
    public nint HairGBufNormalSrv { get; init; }
    public nint HairGBufMaterialSrv { get; init; }
    public nint HairGBufAlbedoSrv { get; init; }
    public Vector2 HairGBufferScale { get; init; }
    public nint InputSrv { get; init; }
    public nint OutputRtv { get; init; }
    public PostFxFrameData Frame { get; init; }

    public bool CompileShader(string source, string sourceName, string entry, string target, out nint blob, out string? problem)
    {
        blob = 0;
        problem = null;
        var bytes = Encoding.UTF8.GetBytes(source);
        nint errBlob = 0;
        try
        {
            int hr;
            fixed (byte* pSrc = bytes)
                hr = D3D11Interop.D3DCompile((nint)pSrc, (nuint)bytes.Length, sourceName, 0, 0, entry, target, 0, 0, out blob, out errBlob);

            if (hr >= 0 && blob != 0)
                return true;

            var msg = errBlob != 0
                ? Marshal.PtrToStringAnsi(D3D11Interop.BlobGetBufferPointer(errBlob), (int)D3D11Interop.BlobGetBufferSize(errBlob))
                : $"HRESULT 0x{hr:X8}";
            problem = $"D3DCompile ({entry}/{target}) failed: {msg?.Trim()}";
            return false;
        }
        finally
        {
            D3D11Interop.SafeRelease(ref errBlob);
        }
    }

    public bool CompileVertexShader(string source, string sourceName, string entry, out nint shader, out string? problem)
    {
        shader = 0;
        if (!CompileShader(source, sourceName, entry, "vs_5_0", out var blob, out problem))
            return false;
        try
        {
            var hr = D3D11Interop.DeviceCreateVertexShader(
                Device, D3D11Interop.BlobGetBufferPointer(blob), D3D11Interop.BlobGetBufferSize(blob), 0, out shader);
            if (hr >= 0)
                return true;
            problem = $"CreateVertexShader ({entry}) failed: 0x{hr:X8}";
            return false;
        }
        finally
        {
            D3D11Interop.SafeRelease(ref blob);
        }
    }

    public bool CompilePixelShader(string source, string sourceName, string entry, out nint shader, out string? problem)
    {
        shader = 0;
        if (!CompileShader(source, sourceName, entry, "ps_5_0", out var blob, out problem))
            return false;
        try
        {
            var hr = D3D11Interop.DeviceCreatePixelShader(
                Device, D3D11Interop.BlobGetBufferPointer(blob), D3D11Interop.BlobGetBufferSize(blob), 0, out shader);
            if (hr >= 0)
                return true;
            problem = $"CreatePixelShader ({entry}) failed: 0x{hr:X8}";
            return false;
        }
        finally
        {
            D3D11Interop.SafeRelease(ref blob);
        }
    }
}

internal interface IPostFxPass : IDisposable
{
    string Id { get; }
    int Order { get; }
    string? Problem { get; }
    bool IsActive(in PostFxFrameData frame);
    /// <summary>True when this frame's output is a debug view; the pipeline then runs no later pass over it.</summary>
    bool ShowsDebugView(in PostFxFrameData frame) => false;
    /// <summary>True when the pass draws nothing without a captured G-Buffer; the pipeline reports frames that lack one.</summary>
    bool NeedsGBuffer(in PostFxFrameData frame) => false;
    bool Execute(in PostFxExecContext ctx);
    void ReleaseTargets();
}
