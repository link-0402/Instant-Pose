namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 shaders for DLSS-detail-preserving HDR seeding and peak-aware scRGB HDR display tonemapping.
/// Pure C# string constant: compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal static class NativeHdrShaderSource
{
    public const string Hlsl = """
Texture2D<float4> InputTex : register(t0);
Texture2D<float4> OrigTex  : register(t1);
SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

cbuffer NativeHdrCb : register(b0)
{
    float4 Hdr0;      // PeakNits, GamePaperWhiteNits, UiPaperWhiteNits, ExposureGain
    float4 Hdr1;      // Contrast, HighlightSaturation, GamutExpansion, BlackFloor
    uint   Tonemapper;
    uint   DebugView;
    uint   DlssPreserve;
    uint   CaptureLinearNits;
    float2 UvScale;
    float2 Pad0;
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

float Luma709(float3 c)
{
    return dot(c, float3(0.2126, 0.7152, 0.0722));
}

float2 ScaledUv(float2 uv, float2 scale)
{
    uint w = 1u, h = 1u;
    InputTex.GetDimensions(w, h);
    float2 halfTexel = 0.5 / max(float2(w, h), float2(1.0, 1.0));
    float2 safeScale = max(scale, halfTexel * 2.0);
    return clamp(uv * safeScale, halfTexel, max(safeScale - halfTexel, halfTexel));
}

// Combines FFXIV's unclamped internal pre-tonemap RGBA16F scene with full-res DLSS high-frequency edge detail.
float4 PS_SeedHdrDlss(VSOut i) : SV_Target
{
    float3 hdr = max(InputTex.SampleLevel(LinearClamp, ScaledUv(i.Uv, UvScale), 0).rgb, 0.0);
    if (DlssPreserve == 0u)
        return float4(hdr, 1.0);

    uint ow = 1u, oh = 1u;
    OrigTex.GetDimensions(ow, oh);
    float2 texel = 1.0 / max(float2(ow, oh), float2(1.0, 1.0));

    float3 sdrC = pow(max(OrigTex.SampleLevel(PointClamp, i.Uv, 0).rgb, 0.0), 2.2);
    float3 sdrL = pow(max(OrigTex.SampleLevel(PointClamp, i.Uv - float2(texel.x, 0.0), 0).rgb, 0.0), 2.2);
    float3 sdrR = pow(max(OrigTex.SampleLevel(PointClamp, i.Uv + float2(texel.x, 0.0), 0).rgb, 0.0), 2.2);
    float3 sdrU = pow(max(OrigTex.SampleLevel(PointClamp, i.Uv - float2(0.0, texel.y), 0).rgb, 0.0), 2.2);
    float3 sdrD = pow(max(OrigTex.SampleLevel(PointClamp, i.Uv + float2(0.0, texel.y), 0).rgb, 0.0), 2.2);
    float3 sdrBlur = 0.25 * (sdrL + sdrR + sdrU + sdrD);

    float lCenter = Luma709(sdrC);
    float lBlur = Luma709(sdrBlur);
    float detailRatio = clamp((lCenter + 0.015) / max(lBlur + 0.015, 0.015), 0.65, 1.45);
    float hdrPeak = max(hdr.r, max(hdr.g, hdr.b));
    float weight = 1.0 - smoothstep(1.2, 4.0, hdrPeak);
    return float4(max(hdr * lerp(1.0, detailRatio, weight), 0.0), 1.0);
}

float RollOffScalar(float m, float shoulderStart, float peakRatio)
{
    if (m <= shoulderStart)
        return m;
    float span = max(peakRatio - shoulderStart, 1e-4);
    float t = (m - shoulderStart) / span;
    return shoulderStart + span * (t / (1.0 + t));
}

float3 MapNeutral(float3 x, float peakRatio, float hiSat)
{
    float shoulderStart = min(0.75, peakRatio * 0.55);
    float m = max(x.r, max(x.g, x.b));
    if (m < 1e-6)
        return 0.0;
    float mappedM = RollOffScalar(m, shoulderStart, peakRatio);
    float3 scaled = x * (mappedM / m);
    if (abs(hiSat) > 1e-4 && mappedM > shoulderStart)
    {
        float l = Luma709(scaled);
        float w = smoothstep(shoulderStart, peakRatio, mappedM);
        scaled = lerp(float3(l, l, l), scaled, max(0.0, 1.0 + hiSat * w));
    }
    return scaled;
}

float3 MapAgX(float3 x, float peakRatio, float hiSat)
{
    static const float3x3 agxMat = float3x3(
        0.84247906, 0.07843360, 0.07922375,
        0.04232824, 0.87846864, 0.07916613,
        0.04237565, 0.07843360, 0.87914297);
    static const float3x3 agxInv = float3x3(
        1.19687900, -0.09802088, -0.09902975,
       -0.05289685,  1.15190313, -0.09896118,
       -0.05297163, -0.09804345,  1.15107368);

    float3 work = mul(agxMat, max(x, 0.0));
    float shoulderStart = min(0.65, peakRatio * 0.50);
    float m = max(work.r, max(work.g, work.b));
    float mappedM = RollOffScalar(m, shoulderStart, peakRatio);
    float3 rolled = (m > 1e-6) ? work * (mappedM / m) : 0.0;
    float3 outRgb = mul(agxInv, rolled);
    if (abs(hiSat) > 1e-4 && mappedM > shoulderStart)
    {
        float l = Luma709(outRgb);
        float w = smoothstep(shoulderStart, peakRatio, mappedM);
        outRgb = lerp(float3(l, l, l), outRgb, max(0.0, 1.0 + hiSat * w));
    }
    return max(outRgb, 0.0);
}

float3 MapAcesHdr(float3 x, float peakRatio, float hiSat)
{
    float3 c = x * 1.05;
    float shoulderStart = min(0.60, peakRatio * 0.45);
    float3 rolled = float3(
        RollOffScalar(c.r, shoulderStart, peakRatio),
        RollOffScalar(c.g, shoulderStart, peakRatio),
        RollOffScalar(c.b, shoulderStart, peakRatio));
    float m = max(rolled.r, max(rolled.g, rolled.b));
    if (abs(hiSat) > 1e-4 && m > shoulderStart)
    {
        float l = Luma709(rolled);
        float w = smoothstep(shoulderStart, peakRatio, m);
        rolled = lerp(float3(l, l, l), rolled, max(0.0, 1.0 + hiSat * w));
    }
    return rolled;
}

float3 MapSoftClip(float3 x, float peakRatio)
{
    float shoulderStart = peakRatio * 0.85;
    float m = max(x.r, max(x.g, x.b));
    if (m < 1e-6)
        return 0.0;
    float mappedM = RollOffScalar(m, shoulderStart, peakRatio);
    return x * (mappedM / m);
}

float4 PS_HdrDisplayTonemap(VSOut i) : SV_Target
{
    float3 c = max(InputTex.SampleLevel(PointClamp, i.Uv, 0).rgb, 0.0);
    float origAlpha = OrigTex.SampleLevel(PointClamp, i.Uv, 0).a;

    // 1. Exposure EV + Black Floor
    c = max(c * Hdr0.w + Hdr1.w, 0.0);

    // 2. Contrast around 0.18 mid-grey pivot
    if (abs(Hdr1.x) > 1e-4)
    {
        float cf = max(1.0 + Hdr1.x, 0.25);
        c = pow(max(c / 0.18, 0.0), cf) * 0.18;
    }

    // 3. Gentle wide-gamut expansion in linear Rec.709 / scRGB
    if (Hdr1.z > 1e-4)
    {
        float l = Luma709(c);
        c = max(lerp(float3(l, l, l), c, 1.0 + Hdr1.z), -0.08 * max(l, 0.0));
    }

    // 4. Peak-aware tonemapper -> display luminance in nits
    float peakNits = max(Hdr0.x, 200.0);
    float gameWhite = clamp(Hdr0.y, 80.0, peakNits);
    float peakRatio = max(peakNits / gameWhite, 1.0);

    float3 mapped;
    if (Tonemapper == 1u)
        mapped = MapAgX(c, peakRatio, Hdr1.y);
    else if (Tonemapper == 2u)
        mapped = MapAcesHdr(c, peakRatio, Hdr1.y);
    else if (Tonemapper == 3u)
        mapped = MapSoftClip(c, peakRatio);
    else
        mapped = MapNeutral(c, peakRatio, Hdr1.y);

    float3 nits = min(mapped * gameWhite, peakNits);

    // Optional Nits Heatmap debug overlay
    if (DebugView == 3u)
    {
        float peakPx = max(nits.r, max(nits.g, nits.b));
        float lumaNits = Luma709(max(nits, 0.0));
        float3 heat = float3(lumaNits / max(gameWhite, 1.0) * 0.35, lumaNits / max(gameWhite, 1.0) * 0.35, lumaNits / max(gameWhite, 1.0) * 0.35) * gameWhite;
        if (peakPx > peakNits * 0.98)
            heat = float3(1.0, 0.15, 0.9) * gameWhite;
        else if (peakPx > peakNits * 0.75)
            heat = lerp(float3(1.0, 0.85, 0.0), float3(1.0, 0.15, 0.05), saturate((peakPx - peakNits * 0.75) / max(peakNits * 0.23, 1.0))) * peakNits * 0.85;
        else if (peakPx > gameWhite * 1.02)
            heat = lerp(float3(0.0, 0.85, 1.0), float3(1.0, 0.85, 0.0), saturate((peakPx - gameWhite) / max(peakNits * 0.75 - gameWhite, 1.0))) * gameWhite * 1.25;
        nits = heat;
    }

    if (CaptureLinearNits != 0u)
        return float4(max(nits, 0.0), 1.0);

    // 5. Sign-preserving Gamma-2.2 relative to UiPaperWhiteNits (decoded to linear scRGB before Present)
    float uiWhite = max(Hdr0.z, 10.0);
    float3 rel = nits / uiWhite;
    float3 a = abs(rel);
    float3 enc = (a < 1e-6) ? float3(0.0, 0.0, 0.0) : sign(rel) * pow(a, 1.0 / 2.2);
    return float4(enc, origAlpha);
}
""";
}
