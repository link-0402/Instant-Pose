namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 Half-Res Screen-Space Global Illumination (SSGI):
/// IGN-jittered horizon radiance sampling with World(+) G-Buffer normals, back-face rejection,
/// 5-tap depth+normal separable bilateral denoise, and albedo-weighted diffuse composite.
/// </summary>
internal static class SsgiShaderSource
{
    public const string Hlsl = """
cbuffer SsgiConstants : register(b0)
{
    float4 Screen0; // Width, Height, InvW, InvH
    float4 Half0;   // HalfW, HalfH, InvHalfW, InvHalfH
    float4 Scale0;  // DepthScale.xy, GBufScale.xy
    float4 Proj0;   // InvProjX, InvProjY, ProjM11, NearPlane
    float4 Gi0;     // FarPlane, Intensity, RadiusMeters, ThicknessMeters
    float4 Gi1;     // Saturation, BilateralSharpness, MaxLuma, Reserved0
    float4 BasisR;  // CamRight.xyz, Reserved1
    float4 BasisU;  // CamUp.xyz, Reserved2
    float4 BasisF;  // CamForward.xyz, Reserved3
    uint4  Flags0;  // Directions, Steps, Flags, DebugView
};

Texture2D<float4> InputTex      : register(t0);
Texture2D<float>  DepthTex      : register(t1);
Texture2D<float4> GBufNormalTex : register(t2);
Texture2D<float4> GBufAlbedoTex : register(t3);
Texture2D<float4> GiTex         : register(t4);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z  = 1u << 0;
static const uint FLAG_HAS_DEPTH   = 1u << 1;
static const uint FLAG_IS_ORTHO    = 1u << 2;
static const uint FLAG_HAS_GBUFFER = 1u << 3;
static const float PI = 3.14159265;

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

float SampleLinearViewZ(float2 uv)
{
    if ((Flags0.z & FLAG_HAS_DEPTH) == 0u)
        return Gi0.x;

    uint dw = 1u, dh = 1u;
    DepthTex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 sampleUv = clamp(uv * Scale0.xy, halfTexel, max(Scale0.xy - halfTexel, halfTexel));
    float raw = DepthTex.SampleLevel(PointClamp, sampleUv, 0).x;

    if ((Flags0.z & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-5)
            return Gi0.x;
        return clamp(Proj0.w / raw, Proj0.w, Gi0.x);
    }

    float z = saturate(raw);
    float denom = max(Gi0.x - z * (Gi0.x - Proj0.w), 1e-5);
    return clamp((Proj0.w * Gi0.x) / denom, Proj0.w, Gi0.x);
}

float2 ClampGBufUv(float2 uv, Texture2D<float4> tex)
{
    uint gw = 1u, gh = 1u;
    tex.GetDimensions(gw, gh);
    float2 gSize = max(float2(gw, gh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / gSize;
    float2 scale = max(Scale0.zw, float2(0.05, 0.05));
    return clamp(uv * scale, halfTexel, max(scale - halfTexel, halfTexel));
}

// RT0 = world normal (2c-1); sky is (0,0,0) with a = 255 (measured in game). RT2 albedo is gamma 2.
bool TrySampleViewNormal(float2 uv, out float3 nView)
{
    float4 rt0 = GBufNormalTex.SampleLevel(PointClamp, ClampGBufUv(uv, GBufNormalTex), 0);
    float3 nW = rt0.rgb * 2.0 - 1.0;
    float len2 = dot(nW, nW);
    bool sky = rt0.a > 0.998 && dot(rt0.rgb, rt0.rgb) < 1e-5;
    if (sky || len2 < 1e-4)
    {
        nView = float3(0.0, 0.0, 1.0);
        return false;
    }
    nW *= rsqrt(len2);
    float3 nV = float3(dot(nW, BasisR.xyz), dot(nW, BasisU.xyz), -dot(nW, BasisF.xyz));
    float vLen2 = dot(nV, nV);
    nView = vLen2 > 1e-6 ? nV * rsqrt(vLen2) : float3(0.0, 0.0, 1.0);
    return true;
}

float3 ViewPosAt(float2 uv, float linearZ)
{
    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    if ((Flags0.z & FLAG_IS_ORTHO) != 0u)
        return float3(ndc.x * Proj0.x, ndc.y * Proj0.y, -linearZ);
    return float3(ndc.x * Proj0.x * linearZ, ndc.y * Proj0.y * linearZ, -linearZ);
}

float IGN(float2 pixelPos)
{
    return frac(52.9829189 * frac(dot(pixelPos, float2(0.06711056, 0.00583715))));
}

float3 BoostSaturation(float3 c, float sat)
{
    float luma = dot(c, float3(0.2126, 0.7152, 0.0722));
    return max(lerp(luma.xxx, c, sat), 0.0);
}

float4 PS_SsgiTrace(VSOut i) : SV_Target
{
    if ((Flags0.z & FLAG_HAS_DEPTH) == 0u || (Flags0.z & FLAG_HAS_GBUFFER) == 0u || Gi0.y <= 1e-4)
        return float4(0.0, 0.0, 0.0, 1.0);

    float zC = SampleLinearViewZ(i.Uv);
    if (zC >= Gi0.x * 0.95)
        return float4(0.0, 0.0, 0.0, 1.0);

    float3 nC;
    if (!TrySampleViewNormal(i.Uv, nC))
        return float4(0.0, 0.0, 0.0, 1.0);

    float3 pC = ViewPosAt(i.Uv, zC);
    float aspect = Screen0.x * Screen0.w;
    float radiusUvX = clamp((Gi0.z * abs(Proj0.z)) / (2.0 * max(zC, 0.25)), Screen0.z * 6.0, 0.42);
    float2 radiusUv = float2(radiusUvX, radiusUvX * aspect);

    uint dirs = clamp(Flags0.x, 2u, 12u);
    uint steps = clamp(Flags0.y, 2u, 8u);
    // The ray set repeats after one sector. Rotating through a full turn folds the noise pattern
    // onto itself once per direction, leaving diagonal bands after the bilateral filter.
    float sector = 2.0 * PI / dirs;
    float baseAng = IGN(i.Pos.xy) * sector;
    float jitter = frac(IGN(i.Pos.xy * 1.9 + 11.3));
    float maxRangeSq = max(Gi0.z * (1.2 + Gi0.w), 0.2);
    maxRangeSq *= maxRangeSq;

    float3 bounceSum = 0.0;
    float weightSum = 0.0;

    for (uint d = 0u; d < dirs; d++)
    {
        float ang = baseAng + sector * d;
        float2 dirUv = float2(cos(ang), sin(ang));

        for (uint s = 1u; s <= steps; s++)
        {
            float t = (s - 0.5 + 0.65 * jitter) / steps;
            float2 sUv = i.Uv + dirUv * (radiusUv * (t * t + 0.06 * t));
            if (sUv.x <= 0.002 || sUv.x >= 0.998 || sUv.y <= 0.002 || sUv.y >= 0.998)
                break;

            float zS = SampleLinearViewZ(sUv);
            if (zS >= Gi0.x * 0.95)
                continue;

            float3 pS = ViewPosAt(sUv, zS);
            float3 delta = pS - pC;
            float distSq = dot(delta, delta);
            if (distSq < 1e-4 || distSq > maxRangeSq)
                continue;

            float invDist = rsqrt(distSq);
            float3 dir = delta * invDist;
            float cosRecv = saturate(dot(nC, dir));
            if (cosRecv <= 0.02)
                continue;

            float3 nS;
            float backFace = 1.0;
            if (TrySampleViewNormal(sUv, nS))
                backFace = smoothstep(-0.15, 0.25, dot(nS, -dir));

            float falloff = 1.0 - saturate(sqrt(distSq) / (Gi0.z * 1.15));
            float w = cosRecv * backFace * (falloff * falloff);
            if (w <= 1e-4)
                continue;

            float3 rad = InputTex.SampleLevel(LinearClamp, sUv, 0).rgb;
            float peak = max(rad.r, max(rad.g, rad.b));
            if (peak > Gi1.z)
                rad *= Gi1.z / peak;

            bounceSum += rad * w;
            weightSum += w;
        }
    }

    float normFactor = 1.0 / max((float)(dirs * steps) * 0.28, 1.0);
    float3 rawGi = bounceSum * normFactor;
    return float4(max(rawGi, 0.0), weightSum > 0.0 ? 1.0 : 0.0);
}

float4 SsgiBilateral(float2 uv, float2 axis)
{
    static const float weights[5] = { 0.12, 0.22, 0.32, 0.22, 0.12 };
    float zC = SampleLinearViewZ(uv);
    float3 nC;
    bool hasN = TrySampleViewNormal(uv, nC);
    float sharp = max(Gi1.y / max(zC, 0.5), 1.0);

    float3 sum = 0.0;
    float wSum = 0.0;

    [unroll]
    for (int k = -2; k <= 2; k++)
    {
        float2 sUv = clamp(uv + axis * (k * Half0.zw), 0.001, 0.999);
        float zS = SampleLinearViewZ(sUv);
        float3 nS;
        float nWeight = (hasN && TrySampleViewNormal(sUv, nS)) ? pow(saturate(dot(nC, nS)), 4.0) : 1.0;
        float w = weights[k + 2] * exp(-abs(zS - zC) * sharp) * max(nWeight, 0.05);
        sum += GiTex.SampleLevel(LinearClamp, sUv, 0).rgb * w;
        wSum += w;
    }

    return float4(wSum > 1e-5 ? sum / wSum : 0.0, 1.0);
}

float4 PS_SsgiBlurH(VSOut i) : SV_Target
{
    return SsgiBilateral(i.Uv, float2(1.0, 0.0));
}

float4 PS_SsgiBlurV(VSOut i) : SV_Target
{
    return SsgiBilateral(i.Uv, float2(0.0, 1.0));
}

float4 PS_SsgiCombine(VSOut i) : SV_Target
{
    float4 src = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    float zC = SampleLinearViewZ(i.Uv);
    if (zC >= Gi0.x * 0.95 || Gi0.y <= 1e-4)
    {
        if (Flags0.w == 1u || Flags0.w == 2u)
            return float4(0.0, 0.0, 0.0, src.a);
        return src;
    }

    float3 rawBounce = GiTex.SampleLevel(LinearClamp, i.Uv, 0).rgb;
    rawBounce = BoostSaturation(rawBounce, Gi1.x) * Gi0.y;
    if (Flags0.w == 2u) // RawBounce
        return float4(max(rawBounce, 0.0), src.a);

    float3 albEnc = saturate(GBufAlbedoTex.SampleLevel(PointClamp, ClampGBufUv(i.Uv, GBufAlbedoTex), 0).rgb);
    float3 albedoLin = albEnc * albEnc;
    float3 bounce = rawBounce * (albedoLin * 1.45 + 0.08);
    if (Flags0.w == 1u) // BounceOnly
        return float4(max(bounce, 0.0), src.a);

    return float4(max(src.rgb + bounce, 0.0), src.a);
}
""";
}
