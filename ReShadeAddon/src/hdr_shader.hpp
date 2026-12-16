#pragma once

namespace wrp {
inline constexpr const char *g_hdr_present_hlsl = R"(
Texture2D<float4> SrcTex   : register(t0);
Texture2D<float4> PreFxTex : register(t1);
cbuffer HdrPresentCb : register(b0)
{
    float UiScale;
    float PeakScRgb;
    float2 Pad;
};
struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv  : TEXCOORD0;
};
VSOut VS_Main(uint id : SV_VertexID)
{
    VSOut o;
    o.Uv  = float2((id << 1) & 2, id & 2);
    o.Pos = float4(o.Uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

// Hue-preserving compression into [0..1] Gamma-2.2 before SDR ReShade shaders run.
float4 PS_ClampForSdrFx(VSOut i) : SV_Target
{
    int3 coord = int3(i.Pos.xy, 0);
    float4 c = SrcTex.Load(coord);
    float3 pos = max(c.rgb, 0.0);
    float m = max(pos.r, max(pos.g, pos.b));
    float3 sdr = (m > 1.0) ? (pos / m) : pos;
    return float4(sdr, c.a);
}

// Restores highlight headroom from PreFxTex and decodes Gamma-2.2 -> linear scRGB after ReShade shaders.
float4 PS_RestoreAndDecode(VSOut i) : SV_Target
{
    int3 coord = int3(i.Pos.xy, 0);
    float4 fx = SrcTex.Load(coord);
    float4 orig = PreFxTex.Load(coord);

    float3 fxPos = max(fx.rgb, 0.0);
    float3 fxLin = (fxPos < 1e-6) ? float3(0.0, 0.0, 0.0) : pow(fxPos, 2.2);

    float3 origPos = max(orig.rgb, 0.0);
    float m = max(origPos.r, max(origPos.g, origPos.b));
    float headroom = (m > 1.0) ? pow(m, 2.2) : 1.0;

    float3 negOrig = min(orig.rgb, 0.0);
    float3 negAbs = abs(negOrig);
    float3 negLin = (negAbs < 1e-6) ? float3(0.0, 0.0, 0.0) : -pow(negAbs, 2.2);

    float3 lin = min((fxLin * headroom + negLin) * UiScale, PeakScRgb);
    return float4(lin, fx.a);
}

// Direct Gamma-2.2 -> linear scRGB decode when no user ReShade effects ran.
float4 PS_DecodeOnly(VSOut i) : SV_Target
{
    int3 coord = int3(i.Pos.xy, 0);
    float4 c = SrcTex.Load(coord);
    float3 a = abs(c.rgb);
    float3 lin = (a < 1e-6) ? float3(0.0, 0.0, 0.0) : sign(c.rgb) * pow(a, 2.2);
    return float4(min(lin * UiScale, PeakScRgb), c.a);
}
)";
}
