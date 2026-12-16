using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using InstantPose.Game;

namespace InstantPose.Graphics;

/// <summary>
/// Shared linear <c>RGBA16F</c> Pre-UI D3D11 rendering pipeline: captures the active backbuffer once, converts <c>sRGB -&gt; Linear</c>,
/// runs enabled <see cref="IPostFxPass"/> stages in deterministic order across ping-pong targets, and encodes <c>Linear -&gt; sRGB</c>
/// back onto the swapchain backbuffer inside a single <see cref="D3D11StateBackup"/> block.
/// </summary>
internal sealed unsafe class PostFxPipeline : IDisposable
{
    private const string CommonHlsl = """
Texture2D<float4> InputTex : register(t0);
Texture2D<float4> OrigTex  : register(t1);
SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

cbuffer PipelineCb : register(b0)
{
    float2 UvScale;
    uint   DebugMode;
    float  Pad0;
};

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv  : TEXCOORD0;
};

VSOut VS_Fullscreen(uint id : SV_VertexID)
{
    VSOut o;
    o.Uv  = float2((id << 1) & 2, id & 2);
    o.Pos = float4(o.Uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

float2 ScaledUv(float2 uv, float2 scale)
{
    uint w = 1u, h = 1u;
    InputTex.GetDimensions(w, h);
    float2 halfTexel = 0.5 / max(float2(w, h), float2(1.0, 1.0));
    float2 safeScale = max(scale, halfTexel * 2.0);
    return clamp(uv * safeScale, halfTexel, max(safeScale - halfTexel, halfTexel));
}

float4 PS_SrgbToLinear(VSOut i) : SV_Target
{
    float4 s = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    return float4(pow(max(s.rgb, 0.0), 2.2), s.a);
}

float4 PS_BlitHdr(VSOut i) : SV_Target
{
    float4 c = InputTex.SampleLevel(LinearClamp, ScaledUv(i.Uv, UvScale), 0);
    return float4(max(c.rgb, 0.0), 1.0);
}

float4 PS_CaptureDebug(VSOut i) : SV_Target
{
    float4 c = InputTex.SampleLevel(LinearClamp, ScaledUv(i.Uv, UvScale), 0);
    float origAlpha = OrigTex.SampleLevel(PointClamp, i.Uv, 0).a;
    if (DebugMode == 1u)
    {
        float3 rgb = max(c.rgb, 0.0);
        float peak = max(rgb.r, max(rgb.g, rgb.b));
        float luma = dot(saturate(rgb), float3(0.2126, 0.7152, 0.0722));
        float3 col = luma.xxx * 0.45;
        if (peak > 5.0)
            col = lerp(float3(1.0, 0.15, 0.05), float3(1.0, 0.2, 0.9), saturate((peak - 5.0) * 0.2));
        else if (peak > 2.0)
            col = lerp(float3(1.0, 0.9, 0.0), float3(1.0, 0.15, 0.05), saturate((peak - 2.0) / 3.0));
        else if (peak > 1.001)
            col = lerp(float3(0.0, 0.85, 1.0), float3(1.0, 0.9, 0.0), saturate(peak - 1.0));
        return float4(col, origAlpha);
    }
    if (DebugMode == 2u)
        return float4(saturate(pow(max(c.rgb, 0.0), 1.0 / 2.2)), origAlpha);
    return float4(saturate(c.rgb), origAlpha);
}

float4 PS_LinearToSrgb(VSOut i) : SV_Target
{
    float4 lin = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    float origAlpha = OrigTex.SampleLevel(PointClamp, i.Uv, 0).a;
    float3 rgb = saturate(pow(max(lin.rgb, 0.0), 1.0 / 2.2));
    return float4(rgb, origAlpha);
}
""";

    [StructLayout(LayoutKind.Sequential)]
    private struct PipelineCbData
    {
        public Vector2 UvScale;
        public uint DebugMode;
        public float Pad0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeHdrCbData
    {
        public NativeHdrFrameParams Params;
        public Vector2 UvScale;
        public Vector2 Pad0;
    }

    private readonly List<IPostFxPass> passes = [];
    private nint device;
    private bool disposed;

    // Shared static pipeline objects
    private bool compiled;
    private nint vsFullscreen;
    private nint psSrgbToLinear;
    private nint psBlitHdr;
    private nint psCaptureDebug;
    private nint psLinearToSrgb;
    private nint psSeedHdrDlss;
    private nint psHdrDisplayTonemap;
    private nint pipelineCb;
    private nint nativeHdrCb;
    private nint samplerLinear;
    private nint samplerPoint;
    private nint blendOpaque;
    private nint blendAlpha;
    private nint blendAdditive;
    private nint depthDisabled;
    private nint rasterNone;

    // Sized shared working targets
    private uint targetWidth;
    private uint targetHeight;
    private uint targetColorFormat;
    private nint colorCopyTex;
    private nint colorCopySrv;
    private nint workATex;
    private nint workARtv;
    private nint workASrv;
    private nint workBTex;
    private nint workBRtv;
    private nint workBSrv;

    // Cached backbuffer RTV and depth SRV
    private nint cachedBackbufferTex;
    private uint cachedBackbufferWidth;
    private uint cachedBackbufferHeight;
    private uint cachedBackbufferFormat;
    private nint cachedBackbufferRtv;
    private nint cachedDepthTex;
    private nint cachedDepthSrv;
    private nint cachedSolidDepthTex;
    private nint cachedSolidDepthSrv;

    public PostFxPipeline(nint d3d11Device)
    {
        if (d3d11Device == 0)
            throw new ArgumentException("D3D11 device pointer is zero.", nameof(d3d11Device));
        D3D11Interop.AddRef(d3d11Device);
        device = d3d11Device;
    }

    public string? Problem { get; private set; }
    public uint Width => targetWidth;
    public uint Height => targetHeight;
    public bool LastRenderHadDepth { get; private set; }
    public int LastActivePassCount { get; private set; }
    public uint LastBackbufferFormat { get; private set; }
    public uint LastBackbufferBindFlags { get; private set; }
    public uint LastBackbufferSamples { get; private set; }
    public uint LastDepthFormat { get; private set; }
    public uint LastDepthWidth { get; private set; }
    public uint LastDepthHeight { get; private set; }
    public uint LastDepthBindFlags { get; private set; }

    public bool LastUsedHdrInput { get; private set; }
    public bool LastUsedNativeHdrOutput { get; private set; }
    public bool LastRenderHadGBuffer { get; private set; }
    public IReadOnlyList<IPostFxPass> Passes => passes;

    public void Register(IPostFxPass pass)
    {
        passes.Add(pass);
        passes.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    public bool EnsureInitialized()
    {
        if (disposed || device == 0)
            return false;
        if (compiled)
            return true;

        Problem = null;
        if (!CompileVertexShader("VS_Fullscreen", out vsFullscreen))
            return false;
        if (!CompilePixelShader("PS_SrgbToLinear", out psSrgbToLinear))
            return false;
        if (!CompilePixelShader("PS_BlitHdr", out psBlitHdr))
            return false;
        if (!CompilePixelShader("PS_CaptureDebug", out psCaptureDebug))
            return false;
        if (!CompilePixelShader("PS_LinearToSrgb", out psLinearToSrgb))
            return false;
        if (!CompilePixelShaderFromSource(NativeHdrShaderSource.Hlsl, "InstantPoseNativeHdr.hlsl", "PS_SeedHdrDlss", out psSeedHdrDlss))
            return false;
        if (!CompilePixelShaderFromSource(NativeHdrShaderSource.Hlsl, "InstantPoseNativeHdr.hlsl", "PS_HdrDisplayTonemap", out psHdrDisplayTonemap))
            return false;

        var cbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)sizeof(PipelineCbData),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var cbHr = D3D11Interop.DeviceCreateBuffer(device, in cbDesc, null, out pipelineCb);
        if (cbHr < 0)
            return Fail($"CreateBuffer (PipelineCb) failed: 0x{cbHr:X8}");

        var hdrCbDesc = new D3D11Interop.D3D11BufferDesc
        {
            ByteWidth = (uint)sizeof(NativeHdrCbData),
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindConstantBuffer,
        };
        var hdrCbHr = D3D11Interop.DeviceCreateBuffer(device, in hdrCbDesc, null, out nativeHdrCb);
        if (hdrCbHr < 0)
            return Fail($"CreateBuffer (NativeHdrCb) failed: 0x{hdrCbHr:X8}");

        var linDesc = new D3D11Interop.D3D11SamplerDesc
        {
            Filter = D3D11Interop.D3D11FilterMinMagMipLinear,
            AddressU = D3D11Interop.D3D11TextureAddressClamp,
            AddressV = D3D11Interop.D3D11TextureAddressClamp,
            AddressW = D3D11Interop.D3D11TextureAddressClamp,
            MaxAnisotropy = 1,
            ComparisonFunc = D3D11Interop.D3D11ComparisonNever,
            MaxLOD = float.MaxValue,
        };
        var hr = D3D11Interop.DeviceCreateSamplerState(device, linDesc, out samplerLinear);
        if (hr < 0)
            return Fail($"CreateSamplerState (linear) failed: 0x{hr:X8}");

        var ptDesc = linDesc;
        ptDesc.Filter = D3D11Interop.D3D11FilterMinMagMipPoint;
        hr = D3D11Interop.DeviceCreateSamplerState(device, ptDesc, out samplerPoint);
        if (hr < 0)
            return Fail($"CreateSamplerState (point) failed: 0x{hr:X8}");

        var opaqueDesc = new D3D11Interop.D3D11BlendDesc
        {
            Rt0 = new D3D11Interop.D3D11RenderTargetBlendDesc
            {
                BlendEnable = 0,
                SrcBlend = D3D11Interop.D3D11BlendOne,
                DestBlend = D3D11Interop.D3D11BlendZero,
                BlendOp = 1,
                SrcBlendAlpha = D3D11Interop.D3D11BlendOne,
                DestBlendAlpha = D3D11Interop.D3D11BlendZero,
                BlendOpAlpha = 1,
                RenderTargetWriteMask = 0x0F,
            },
        };
        hr = D3D11Interop.DeviceCreateBlendState(device, opaqueDesc, out blendOpaque);
        if (hr < 0)
            return Fail($"CreateBlendState (opaque) failed: 0x{hr:X8}");

        var alphaDesc = opaqueDesc;
        alphaDesc.Rt0.BlendEnable = 1;
        alphaDesc.Rt0.SrcBlend = D3D11Interop.D3D11BlendSrcAlpha;
        alphaDesc.Rt0.DestBlend = D3D11Interop.D3D11BlendInvSrcAlpha;
        hr = D3D11Interop.DeviceCreateBlendState(device, alphaDesc, out blendAlpha);
        if (hr < 0)
            return Fail($"CreateBlendState (alpha) failed: 0x{hr:X8}");

        var addDesc = opaqueDesc;
        addDesc.Rt0.BlendEnable = 1;
        addDesc.Rt0.SrcBlend = D3D11Interop.D3D11BlendOne;
        addDesc.Rt0.DestBlend = D3D11Interop.D3D11BlendOne;
        hr = D3D11Interop.DeviceCreateBlendState(device, addDesc, out blendAdditive);
        if (hr < 0)
            return Fail($"CreateBlendState (additive) failed: 0x{hr:X8}");

        var dsDesc = new D3D11Interop.D3D11DepthStencilDesc
        {
            DepthEnable = 0,
            DepthWriteMask = 0,
            DepthFunc = 8,
            StencilEnable = 0,
            StencilReadMask = 0xFF,
            StencilWriteMask = 0xFF,
            FrontFace = new D3D11Interop.D3D11DepthStencilOpDesc { StencilFailOp = 1, StencilDepthFailOp = 1, StencilPassOp = 1, StencilFunc = 8 },
            BackFace = new D3D11Interop.D3D11DepthStencilOpDesc { StencilFailOp = 1, StencilDepthFailOp = 1, StencilPassOp = 1, StencilFunc = 8 },
        };
        hr = D3D11Interop.DeviceCreateDepthStencilState(device, dsDesc, out depthDisabled);
        if (hr < 0)
            return Fail($"CreateDepthStencilState failed: 0x{hr:X8}");

        var rsDesc = new D3D11Interop.D3D11RasterizerDesc
        {
            FillMode = D3D11Interop.D3D11FillSolid,
            CullMode = D3D11Interop.D3D11CullNone,
            DepthClipEnable = 1,
        };
        hr = D3D11Interop.DeviceCreateRasterizerState(device, rsDesc, out rasterNone);
        if (hr < 0)
            return Fail($"CreateRasterizerState failed: 0x{hr:X8}");

        compiled = true;
        return true;
    }

    public bool Render(nint context, nint backbufferTex, nint depthTex, in PostFxFrameData frame, in PostFxCaptureInputs captures = default, nint solidDepthTex = 0)
        => Render(context, backbufferTex, depthTex, frame, captures, solidDepthTex, captureLinearNits: false, out _);

    public bool Render(
        nint context,
        nint backbufferTex,
        nint depthTex,
        in PostFxFrameData frame,
        in PostFxCaptureInputs captures,
        nint solidDepthTex,
        bool captureLinearNits,
        out Half[]? capturedLinearNits)
    {
        capturedLinearNits = null;
        if (disposed || device == 0 || context == 0 || backbufferTex == 0)
            return false;
        if (!EnsureInitialized())
            return false;

        D3D11Interop.Texture2DGetDesc(backbufferTex, out var bbDesc);
        LastBackbufferFormat = bbDesc.Format;
        LastBackbufferBindFlags = bbDesc.BindFlags;
        LastBackbufferSamples = bbDesc.SampleDesc.Count;
        if (bbDesc.Width < 16 || bbDesc.Height < 16 || bbDesc.SampleDesc.Count > 1)
            return false;

        var nonSrgb = D3D11Interop.NonSrgbColorFormat(bbDesc.Format);
        if (!EnsureTargets(bbDesc.Width, bbDesc.Height, nonSrgb))
            return false;
        if (!EnsureBackbufferRtv(backbufferTex, bbDesc.Width, bbDesc.Height, nonSrgb))
            return false;

        var depthSrv = EnsureDepthSrv(depthTex);
        var solidDepthSrv = solidDepthTex == depthTex
            ? depthSrv
            : EnsureDepthSrvCore(solidDepthTex, ref cachedSolidDepthTex, ref cachedSolidDepthSrv, recordMetrics: false);
        LastRenderHadDepth = depthSrv != 0;

        var hdrAvailable = (frame.UsePreTonemapHdr || frame.NativeHdrActive) && captures.HdrSrv != 0;
        var gbufAvailable = frame.CaptureGBuffer && captures.GBufferNormalSrv != 0;
        var hairGBufAvailable = frame.CaptureGBuffer && captures.HairGBufferNormalSrv != 0;
        LastUsedHdrInput = hdrAvailable;
        LastRenderHadGBuffer = gbufAvailable;

        nint debugSrv = 0;
        uint debugMode = 0;
        var debugScale = Vector2.One;
        if (gbufAvailable && frame.GBufferDebugView != GBufferDebugView.Final)
        {
            debugMode = 3u;
            debugScale = SanitizeScale(captures.GBufferScale);
            debugSrv = frame.GBufferDebugView switch
            {
                GBufferDebugView.Normals => captures.GBufferNormalSrv,
                GBufferDebugView.Material => captures.GBufferMaterialSrv,
                GBufferDebugView.Albedo => captures.GBufferAlbedoSrv,
                _ => 0,
            };
        }
        else if (hdrAvailable && frame.HdrDebugView is HdrDebugView.HdrHeatmap or HdrDebugView.HdrRaw)
        {
            debugSrv = captures.HdrSrv;
            debugScale = SanitizeScale(captures.HdrScale);
            debugMode = frame.HdrDebugView == HdrDebugView.HdrHeatmap ? 1u : 2u;
        }

        var activePasses = 0;
        if (!frame.Bypass)
        {
            for (var i = 0; i < passes.Count; i++)
            {
                if (passes[i].IsActive(frame))
                    activePasses++;
            }
        }
        LastActivePassCount = activePasses;

        var nativeHdrOutput = !frame.Bypass && frame.NativeHdrActive && frame.SwapchainIsScRgb && hdrAvailable;
        LastUsedNativeHdrOutput = nativeHdrOutput;

        if (frame.Bypass || (activePasses == 0 && !nativeHdrOutput && !captureLinearNits && (debugMode == 0 || debugSrv == 0)))
            return true;

        var effectiveFrame = frame;
        if (depthSrv == 0)
            effectiveFrame.HasDepth = false;

        var hdrScale = SanitizeScale(captures.HdrScale);
        var gbufScale = SanitizeScale(captures.GBufferScale);
        var hairGBufScale = SanitizeScale(captures.HairGBufferScale);

        var backup = D3D11StateBackup.Capture(context);
        try
        {
            D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
            D3D11Interop.ContextCopyResource(context, colorCopyTex, backbufferTex);

            var samplers = stackalloc nint[2];
            samplers[0] = samplerLinear;
            samplers[1] = samplerPoint;
            var blendFactor = stackalloc float[4];
            blendFactor[0] = 0f;
            blendFactor[1] = 0f;
            blendFactor[2] = 0f;
            blendFactor[3] = 0f;

            var fullVp = new D3D11Interop.D3D11Viewport { Width = bbDesc.Width, Height = bbDesc.Height, MaxDepth = 1f };
            var nullSrvs = stackalloc nint[9];
            for (var i = 0; i < 9; i++) nullSrvs[i] = 0;
            var srvs = stackalloc nint[2];
            var cbPtr = pipelineCb;

            if (debugMode != 0 && debugSrv != 0)
            {
                var dbgCb = new PipelineCbData { UvScale = debugScale, DebugMode = debugMode };
                D3D11Interop.ContextUpdateSubresource(context, pipelineCb, 0, 0, (nint)(&dbgCb), 0, 0);
                BindFullscreenState(context, samplers, blendFactor, &fullVp);
                var dbgRt = cachedBackbufferRtv;
                D3D11Interop.ContextOMSetRenderTargets(context, 1, &dbgRt, 0);
                srvs[0] = debugSrv;
                srvs[1] = colorCopySrv;
                D3D11Interop.ContextPSSetConstantBuffers(context, 0, 1, &cbPtr);
                D3D11Interop.ContextPSSetShaderResources(context, 0, 2, srvs);
                D3D11Interop.ContextPSSetShader(context, psCaptureDebug, null, 0);
                D3D11Interop.ContextDraw(context, 3, 0);
                D3D11Interop.ContextPSSetShaderResources(context, 0, 9, nullSrvs);
                Problem = null;
                return true;
            }

            // Seed linear HDR working target A from Pre-Tonemap Linear HDR (when available) or sRGB backbuffer
            BindFullscreenState(context, samplers, blendFactor, &fullVp);
            var rt = workARtv;
            D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
            if (hdrAvailable)
            {
                if (frame.DlssActive && frame.NativeHdr.DlssPreserve != 0)
                {
                    var hdrCb = new NativeHdrCbData { Params = frame.NativeHdr, UvScale = hdrScale };
                    D3D11Interop.ContextUpdateSubresource(context, nativeHdrCb, 0, 0, (nint)(&hdrCb), 0, 0);
                    var nhCbPtr = nativeHdrCb;
                    D3D11Interop.ContextPSSetConstantBuffers(context, 0, 1, &nhCbPtr);
                    srvs[0] = captures.HdrSrv;
                    srvs[1] = colorCopySrv;
                    D3D11Interop.ContextPSSetShaderResources(context, 0, 2, srvs);
                    D3D11Interop.ContextPSSetShader(context, psSeedHdrDlss, null, 0);
                }
                else
                {
                    var initCb = new PipelineCbData { UvScale = hdrScale, DebugMode = 0 };
                    D3D11Interop.ContextUpdateSubresource(context, pipelineCb, 0, 0, (nint)(&initCb), 0, 0);
                    D3D11Interop.ContextPSSetConstantBuffers(context, 0, 1, &cbPtr);
                    srvs[0] = captures.HdrSrv;
                    srvs[1] = 0;
                    D3D11Interop.ContextPSSetShaderResources(context, 0, 2, srvs);
                    D3D11Interop.ContextPSSetShader(context, psBlitHdr, null, 0);
                }
            }
            else
            {
                srvs[0] = colorCopySrv;
                srvs[1] = 0;
                D3D11Interop.ContextPSSetShaderResources(context, 0, 2, srvs);
                D3D11Interop.ContextPSSetShader(context, psSrgbToLinear, null, 0);
            }
            D3D11Interop.ContextDraw(context, 3, 0);

            D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
            D3D11Interop.ContextPSSetShaderResources(context, 0, 9, nullSrvs);

            var currentSrv = workASrv;
            var currentRtv = workARtv;
            var nextSrv = workBSrv;
            var nextRtv = workBRtv;

            string? passProblem = null;
            for (var i = 0; i < passes.Count; i++)
            {
                var pass = passes[i];
                if (!pass.IsActive(effectiveFrame))
                    continue;

                var ctx = new PostFxExecContext
                {
                    Device = device,
                    Context = context,
                    Width = bbDesc.Width,
                    Height = bbDesc.Height,
                    VsFullscreen = vsFullscreen,
                    SamplerLinear = samplerLinear,
                    SamplerPoint = samplerPoint,
                    BlendOpaque = blendOpaque,
                    BlendAlpha = blendAlpha,
                    BlendAdditive = blendAdditive,
                    DepthDisabled = depthDisabled,
                    RasterNone = rasterNone,
                    SceneCopySrv = colorCopySrv,
                    DepthSrv = depthSrv,
                    SolidDepthSrv = solidDepthSrv,
                    HdrSrv = hdrAvailable ? captures.HdrSrv : 0,
                    HdrScale = hdrScale,
                    GBufNormalSrv = gbufAvailable ? captures.GBufferNormalSrv : 0,
                    GBufMaterialSrv = gbufAvailable ? captures.GBufferMaterialSrv : 0,
                    GBufAlbedoSrv = gbufAvailable ? captures.GBufferAlbedoSrv : 0,
                    GBufferScale = gbufScale,
                    HairGBufNormalSrv = hairGBufAvailable ? captures.HairGBufferNormalSrv : 0,
                    HairGBufMaterialSrv = hairGBufAvailable ? captures.HairGBufferMaterialSrv : 0,
                    HairGBufAlbedoSrv = hairGBufAvailable ? captures.HairGBufferAlbedoSrv : 0,
                    HairGBufferScale = hairGBufScale,
                    InputSrv = currentSrv,
                    OutputRtv = nextRtv,
                    Frame = effectiveFrame,
                };

                if (pass.Execute(ctx))
                {
                    (currentSrv, nextSrv) = (nextSrv, currentSrv);
                    (currentRtv, nextRtv) = (nextRtv, currentRtv);
                }
                else if (passProblem == null && pass.Problem != null)
                {
                    passProblem = pass.Problem;
                }

                D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
                D3D11Interop.ContextPSSetShaderResources(context, 0, 9, nullSrvs);
            }

            if (captureLinearNits)
            {
                BindFullscreenState(context, samplers, blendFactor, &fullVp);
                D3D11Interop.ContextOMSetRenderTargets(context, 1, &nextRtv, 0);
                var capParams = frame.NativeHdr;
                capParams.CaptureLinearNits = 1u;
                capParams.DebugView = 0u;
                var capCb = new NativeHdrCbData { Params = capParams, UvScale = hdrScale };
                D3D11Interop.ContextUpdateSubresource(context, nativeHdrCb, 0, 0, (nint)(&capCb), 0, 0);
                var nhCbPtr = nativeHdrCb;
                D3D11Interop.ContextPSSetConstantBuffers(context, 0, 1, &nhCbPtr);
                srvs[0] = currentSrv;
                srvs[1] = colorCopySrv;
                D3D11Interop.ContextPSSetShaderResources(context, 0, 2, srvs);
                D3D11Interop.ContextPSSetShader(context, psHdrDisplayTonemap, null, 0);
                D3D11Interop.ContextDraw(context, 3, 0);
                D3D11Interop.ContextOMSetRenderTargets(context, 0, null, 0);
                D3D11Interop.ContextPSSetShaderResources(context, 0, 9, nullSrvs);

                var nextTex = nextRtv == workARtv ? workATex : workBTex;
                capturedLinearNits = ReadBackRgba16F(context, nextTex, bbDesc.Width, bbDesc.Height);
            }

            if (nativeHdrOutput)
            {
                BindFullscreenState(context, samplers, blendFactor, &fullVp);
                rt = cachedBackbufferRtv;
                D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
                var outParams = frame.NativeHdr;
                outParams.CaptureLinearNits = 0u;
                var outCb = new NativeHdrCbData { Params = outParams, UvScale = hdrScale };
                D3D11Interop.ContextUpdateSubresource(context, nativeHdrCb, 0, 0, (nint)(&outCb), 0, 0);
                var nhCbPtr = nativeHdrCb;
                D3D11Interop.ContextPSSetConstantBuffers(context, 0, 1, &nhCbPtr);
                srvs[0] = currentSrv;
                srvs[1] = colorCopySrv;
                D3D11Interop.ContextPSSetShaderResources(context, 0, 2, srvs);
                D3D11Interop.ContextPSSetShader(context, psHdrDisplayTonemap, null, 0);
                D3D11Interop.ContextDraw(context, 3, 0);
            }
            else if (activePasses > 0)
            {
                // Final Linear -> sRGB blit onto SDR swapchain backbuffer
                BindFullscreenState(context, samplers, blendFactor, &fullVp);
                rt = cachedBackbufferRtv;
                D3D11Interop.ContextOMSetRenderTargets(context, 1, &rt, 0);
                srvs[0] = currentSrv;
                srvs[1] = colorCopySrv;
                D3D11Interop.ContextPSSetShaderResources(context, 0, 2, srvs);
                D3D11Interop.ContextPSSetShader(context, psLinearToSrgb, null, 0);
                D3D11Interop.ContextDraw(context, 3, 0);
            }

            D3D11Interop.ContextPSSetShaderResources(context, 0, 9, nullSrvs);
            Problem = passProblem;
            return passProblem == null;
        }
        finally
        {
            backup.RestoreAndRelease(context);
        }
    }

    public void ReleaseTargets()
    {
        for (var i = 0; i < passes.Count; i++)
            passes[i].ReleaseTargets();

        D3D11Interop.SafeRelease(ref cachedBackbufferRtv);
        cachedBackbufferTex = 0;
        cachedBackbufferWidth = 0;
        cachedBackbufferHeight = 0;
        cachedBackbufferFormat = 0;

        D3D11Interop.SafeRelease(ref cachedDepthSrv);
        cachedDepthTex = 0;
        D3D11Interop.SafeRelease(ref cachedSolidDepthSrv);
        cachedSolidDepthTex = 0;

        D3D11Interop.SafeRelease(ref colorCopySrv);
        D3D11Interop.SafeRelease(ref colorCopyTex);
        D3D11Interop.SafeRelease(ref workASrv);
        D3D11Interop.SafeRelease(ref workARtv);
        D3D11Interop.SafeRelease(ref workATex);
        D3D11Interop.SafeRelease(ref workBSrv);
        D3D11Interop.SafeRelease(ref workBRtv);
        D3D11Interop.SafeRelease(ref workBTex);

        targetWidth = 0;
        targetHeight = 0;
        targetColorFormat = 0;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        for (var i = 0; i < passes.Count; i++)
            passes[i].Dispose();
        passes.Clear();
        ReleaseTargets();
        D3D11Interop.SafeRelease(ref vsFullscreen);
        D3D11Interop.SafeRelease(ref psSrgbToLinear);
        D3D11Interop.SafeRelease(ref psBlitHdr);
        D3D11Interop.SafeRelease(ref psCaptureDebug);
        D3D11Interop.SafeRelease(ref psLinearToSrgb);
        D3D11Interop.SafeRelease(ref psSeedHdrDlss);
        D3D11Interop.SafeRelease(ref psHdrDisplayTonemap);
        D3D11Interop.SafeRelease(ref pipelineCb);
        D3D11Interop.SafeRelease(ref nativeHdrCb);
        D3D11Interop.SafeRelease(ref samplerLinear);
        D3D11Interop.SafeRelease(ref samplerPoint);
        D3D11Interop.SafeRelease(ref blendOpaque);
        D3D11Interop.SafeRelease(ref blendAlpha);
        D3D11Interop.SafeRelease(ref blendAdditive);
        D3D11Interop.SafeRelease(ref depthDisabled);
        D3D11Interop.SafeRelease(ref rasterNone);
        compiled = false;
        D3D11Interop.SafeRelease(ref device);
    }

    private void BindFullscreenState(nint context, nint* samplers, float* blendFactor, D3D11Interop.D3D11Viewport* vp)
    {
        D3D11Interop.ContextIASetInputLayout(context, 0);
        D3D11Interop.ContextIASetPrimitiveTopology(context, D3D11Interop.D3D11PrimitiveTopologyTriangleList);
        D3D11Interop.ContextVSSetShader(context, vsFullscreen, null, 0);
        D3D11Interop.ContextGSSetShader(context, 0, null, 0);
        D3D11Interop.ContextHSSetShader(context, 0, null, 0);
        D3D11Interop.ContextDSSetShader(context, 0, null, 0);
        D3D11Interop.ContextPSSetSamplers(context, 0, 2, samplers);
        D3D11Interop.ContextOMSetBlendState(context, blendOpaque, blendFactor, 0xFFFFFFFFu);
        D3D11Interop.ContextOMSetDepthStencilState(context, depthDisabled, 0);
        D3D11Interop.ContextRSSetState(context, rasterNone);
        D3D11Interop.ContextRSSetScissorRects(context, 0, null);
        D3D11Interop.ContextRSSetViewports(context, 1, vp);
    }

    private bool EnsureTargets(uint width, uint height, uint colorFormat)
    {
        if (targetWidth == width && targetHeight == height && targetColorFormat == colorFormat && colorCopyTex != 0 && workBSrv != 0)
            return true;

        D3D11Interop.SafeRelease(ref colorCopySrv);
        D3D11Interop.SafeRelease(ref colorCopyTex);
        D3D11Interop.SafeRelease(ref workASrv);
        D3D11Interop.SafeRelease(ref workARtv);
        D3D11Interop.SafeRelease(ref workATex);
        D3D11Interop.SafeRelease(ref workBSrv);
        D3D11Interop.SafeRelease(ref workBRtv);
        D3D11Interop.SafeRelease(ref workBTex);
        targetWidth = 0;
        targetHeight = 0;
        targetColorFormat = 0;

        var srvFormat = D3D11Interop.NonTypelessColorFormat(colorFormat);
        if (!CreateColorCopy(width, height, srvFormat))
            return false;
        if (!CreateHdrTarget(width, height, out workATex, out workARtv, out workASrv))
            return false;
        if (!CreateHdrTarget(width, height, out workBTex, out workBRtv, out workBSrv))
            return false;

        targetWidth = width;
        targetHeight = height;
        targetColorFormat = colorFormat;
        return true;
    }

    private bool CreateColorCopy(uint width, uint height, uint format)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindShaderResource,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out colorCopyTex);
        if (hr < 0)
            return Fail($"CreateTexture2D (ColorCopy) failed: 0x{hr:X8}");

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = format,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, colorCopyTex, &srvDesc, out colorCopySrv);
        if (hr < 0)
            return Fail($"CreateShaderResourceView (ColorCopy) failed: 0x{hr:X8}");

        return true;
    }

    private bool CreateHdrTarget(uint width, uint height, out nint tex, out nint rtv, out nint srv)
    {
        tex = 0;
        rtv = 0;
        srv = 0;
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageDefault,
            BindFlags = D3D11Interop.D3D11BindRenderTarget | D3D11Interop.D3D11BindShaderResource,
        };
        var hr = D3D11Interop.DeviceCreateTexture2D(device, desc, null, out tex);
        if (hr < 0)
            return Fail($"CreateTexture2D (RGBA16F) failed: 0x{hr:X8}");

        var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
        {
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
        };
        hr = D3D11Interop.DeviceCreateRenderTargetView(device, tex, &rtvDesc, out rtv);
        if (hr < 0)
            return Fail($"CreateRenderTargetView (RGBA16F) failed: 0x{hr:X8}");

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        hr = D3D11Interop.DeviceCreateShaderResourceView(device, tex, &srvDesc, out srv);
        if (hr < 0)
            return Fail($"CreateShaderResourceView (RGBA16F) failed: 0x{hr:X8}");

        return true;
    }

    private bool EnsureBackbufferRtv(nint backbufferTex, uint width, uint height, uint format)
    {
        if (cachedBackbufferTex == backbufferTex &&
            cachedBackbufferWidth == width &&
            cachedBackbufferHeight == height &&
            cachedBackbufferFormat == format &&
            cachedBackbufferRtv != 0)
            return true;

        D3D11Interop.SafeRelease(ref cachedBackbufferRtv);
        cachedBackbufferTex = 0;

        var rtvDesc = new D3D11Interop.D3D11RenderTargetViewDesc
        {
            Format = format,
            ViewDimension = D3D11Interop.D3D11RtvDimensionTexture2D,
        };
        var hr = D3D11Interop.DeviceCreateRenderTargetView(device, backbufferTex, &rtvDesc, out cachedBackbufferRtv);
        if (hr < 0)
            return Fail($"CreateRenderTargetView (backbuffer) failed: 0x{hr:X8}");

        cachedBackbufferTex = backbufferTex;
        cachedBackbufferWidth = width;
        cachedBackbufferHeight = height;
        cachedBackbufferFormat = format;
        return true;
    }

    private nint EnsureDepthSrv(nint depthTex) =>
        EnsureDepthSrvCore(depthTex, ref cachedDepthTex, ref cachedDepthSrv, recordMetrics: true);

    private nint EnsureDepthSrvCore(nint depthTex, ref nint cachedTex, ref nint cachedSrv, bool recordMetrics)
    {
        if (depthTex == 0)
        {
            if (cachedSrv != 0)
            {
                D3D11Interop.SafeRelease(ref cachedSrv);
                cachedTex = 0;
            }
            return 0;
        }

        if (cachedTex == depthTex && cachedSrv != 0)
            return cachedSrv;

        D3D11Interop.SafeRelease(ref cachedSrv);
        cachedTex = 0;

        D3D11Interop.Texture2DGetDesc(depthTex, out var desc);
        if (recordMetrics)
        {
            LastDepthFormat = desc.Format;
            LastDepthWidth = desc.Width;
            LastDepthHeight = desc.Height;
            LastDepthBindFlags = desc.BindFlags;
        }
        if ((desc.BindFlags & D3D11Interop.D3D11BindShaderResource) == 0 || desc.SampleDesc.Count > 1)
            return 0;

        var srvFmt = D3D11Interop.DepthSrvFormat(desc.Format);
        if (srvFmt == D3D11Interop.DxgiFormatUnknown)
            return 0;

        var srvDesc = new D3D11Interop.D3D11ShaderResourceViewDesc
        {
            Format = srvFmt,
            ViewDimension = D3D11Interop.D3D11SrvDimensionTexture2D,
            MostDetailedMip = 0,
            MipLevels = 1,
        };
        var hr = D3D11Interop.DeviceCreateShaderResourceView(device, depthTex, &srvDesc, out cachedSrv);
        if (hr < 0)
        {
            cachedSrv = 0;
            return 0;
        }

        cachedTex = depthTex;
        return cachedSrv;
    }

    private bool CompileVertexShader(string entry, out nint shader)
    {
        shader = 0;
        if (!CompileShader(entry, "vs_5_0", out var blob))
            return false;
        try
        {
            var hr = D3D11Interop.DeviceCreateVertexShader(
                device, D3D11Interop.BlobGetBufferPointer(blob), D3D11Interop.BlobGetBufferSize(blob), 0, out shader);
            return hr >= 0 || Fail($"CreateVertexShader ({entry}) failed: 0x{hr:X8}");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref blob);
        }
    }

    private bool CompilePixelShader(string entry, out nint shader)
    {
        shader = 0;
        if (!CompileShader(entry, "ps_5_0", out var blob))
            return false;
        try
        {
            var hr = D3D11Interop.DeviceCreatePixelShader(
                device, D3D11Interop.BlobGetBufferPointer(blob), D3D11Interop.BlobGetBufferSize(blob), 0, out shader);
            return hr >= 0 || Fail($"CreatePixelShader ({entry}) failed: 0x{hr:X8}");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref blob);
        }
    }

    private bool CompileShader(string entry, string target, out nint blob)
    {
        blob = 0;
        var bytes = Encoding.UTF8.GetBytes(CommonHlsl);
        nint errBlob = 0;
        try
        {
            int hr;
            fixed (byte* pSrc = bytes)
                hr = D3D11Interop.D3DCompile((nint)pSrc, (nuint)bytes.Length, "InstantPosePostFxCommon.hlsl", 0, 0, entry, target, 0, 0, out blob, out errBlob);

            if (hr >= 0 && blob != 0)
                return true;

            var msg = errBlob != 0
                ? System.Runtime.InteropServices.Marshal.PtrToStringAnsi(D3D11Interop.BlobGetBufferPointer(errBlob), (int)D3D11Interop.BlobGetBufferSize(errBlob))
                : $"HRESULT 0x{hr:X8}";
            return Fail($"D3DCompile ({entry}/{target}) failed: {msg?.Trim()}");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref errBlob);
        }
    }

    private bool CompilePixelShaderFromSource(string source, string sourceName, string entry, out nint shader)
    {
        shader = 0;
        var bytes = Encoding.UTF8.GetBytes(source);
        nint blob = 0;
        nint errBlob = 0;
        try
        {
            int hr;
            fixed (byte* pSrc = bytes)
                hr = D3D11Interop.D3DCompile((nint)pSrc, (nuint)bytes.Length, sourceName, 0, 0, entry, "ps_5_0", 0, 0, out blob, out errBlob);
            if (hr < 0 || blob == 0)
            {
                var msg = errBlob != 0
                    ? System.Runtime.InteropServices.Marshal.PtrToStringAnsi(D3D11Interop.BlobGetBufferPointer(errBlob), (int)D3D11Interop.BlobGetBufferSize(errBlob))
                    : $"HRESULT 0x{hr:X8}";
                return Fail($"D3DCompile ({entry}/ps_5_0) failed: {msg?.Trim()}");
            }
            hr = D3D11Interop.DeviceCreatePixelShader(
                device, D3D11Interop.BlobGetBufferPointer(blob), D3D11Interop.BlobGetBufferSize(blob), 0, out shader);
            return hr >= 0 || Fail($"CreatePixelShader ({entry}) failed: 0x{hr:X8}");
        }
        finally
        {
            D3D11Interop.SafeRelease(ref errBlob);
            D3D11Interop.SafeRelease(ref blob);
        }
    }

    private Half[]? ReadBackRgba16F(nint context, nint srcTex, uint width, uint height)
    {
        var desc = new D3D11Interop.D3D11Texture2DDesc
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = D3D11Interop.DxgiFormatR16G16B16A16Float,
            SampleDesc = new D3D11Interop.DxgiSampleDesc { Count = 1, Quality = 0 },
            Usage = D3D11Interop.D3D11UsageStaging,
            CpuAccessFlags = D3D11Interop.D3D11CpuAccessRead,
        };
        if (D3D11Interop.DeviceCreateTexture2D(device, desc, null, out var staging) < 0 || staging == 0)
            return null;
        try
        {
            D3D11Interop.ContextCopyResource(context, staging, srcTex);
            if (D3D11Interop.ContextMap(context, staging, 0, D3D11Interop.D3D11MapRead, 0, out var mapped) < 0)
                return null;
            try
            {
                var result = new Half[checked((int)(width * height * 4))];
                var rowHalfs = checked((int)(width * 4));
                for (var y = 0u; y < height; y++)
                {
                    var srcRow = (Half*)(mapped.Data + (nint)(y * mapped.RowPitch));
                    var dstOffset = (int)(y * (uint)rowHalfs);
                    new Span<Half>(srcRow, rowHalfs).CopyTo(result.AsSpan(dstOffset, rowHalfs));
                }
                return result;
            }
            finally
            {
                D3D11Interop.ContextUnmap(context, staging, 0);
            }
        }
        finally
        {
            D3D11Interop.SafeRelease(ref staging);
        }
    }

    private static Vector2 SanitizeScale(Vector2 scale)
    {
        var sx = float.IsFinite(scale.X) && scale.X > 0.01f ? Math.Clamp(scale.X, 0.05f, 1f) : 1f;
        var sy = float.IsFinite(scale.Y) && scale.Y > 0.01f ? Math.Clamp(scale.Y, 0.05f, 1f) : 1f;
        return new Vector2(sx, sy);
    }

    private bool Fail(string message)
    {
        Problem = message;
        return false;
    }
}
