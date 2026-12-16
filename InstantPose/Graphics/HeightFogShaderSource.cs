namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 World-Space Height Fog, Stratified 3D FBM Mist, and Light-Linked Henyey-Greenstein Scattering.
/// Reads and writes linear <c>RGBA16F</c>; clamps far sky to <c>FarFogCap</c> cleanly without NaN/Inf.
/// </summary>
internal static class HeightFogShaderSource
{
    public const string Hlsl = """
cbuffer HeightFogConstants : register(b0)
{
    float4 CamPosStart;    // CamPos.xyz, StartDistance
    float4 CamRightInvX;   // CamRight.xyz, InvProjX
    float4 CamUpInvY;      // CamUp.xyz, InvProjY
    float4 CamFwdCap;      // CamForward.xyz, FarFogCap
    float4 DepthInfo;      // DepthScale.xy, NearPlane, FarPlane
    float4 FogColDensity;  // FogColorLin.rgb, Density
    float4 ScatterHeight;  // ScatterColorLin.rgb, HeightDensity
    float4 HeightParams;   // FloorY, HeightFalloff, MaxOpacity, LightScatterStrength
    float4 NoiseParams;    // Anisotropy, NoiseAmount, NoiseScale, NoiseTime
    float4 LightPosRange[4];
    float4 LightColorInt[4];
    uint4  Flags0;         // Flags, LightCount, DebugView, Reserved
};

Texture2D<float4> InputTex : register(t0);
Texture2D<float>  DepthTex : register(t1);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z = 1u << 0;
static const uint FLAG_HAS_DEPTH  = 1u << 1;
static const uint FLAG_IS_ORTHO   = 1u << 2;
static const uint FLAG_USE_LIGHTS = 1u << 3;
static const uint FLAG_USE_NOISE  = 1u << 4;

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

float SampleLinearViewDepth(float2 uv)
{
    if ((Flags0.x & FLAG_HAS_DEPTH) == 0u)
        return CamFwdCap.w;

    uint dw = 1u, dh = 1u;
    DepthTex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 maxUv = max(DepthInfo.xy - halfTexel, halfTexel);
    float2 sampleUv = clamp(uv * DepthInfo.xy, halfTexel, maxUv);
    float raw = DepthTex.SampleLevel(PointClamp, sampleUv, 0).x;

    if ((Flags0.x & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-5)
            return CamFwdCap.w;
        return clamp(DepthInfo.z / raw, DepthInfo.z, CamFwdCap.w);
    }

    float z = saturate(raw);
    float denom = max(DepthInfo.w - z * (DepthInfo.w - DepthInfo.z), 1e-5);
    return clamp((DepthInfo.z * DepthInfo.w) / denom, DepthInfo.z, CamFwdCap.w);
}

float Hash31(float3 p)
{
    p = frac(p * 0.1031);
    p += dot(p, p.yzx + 33.33);
    return frac((p.x + p.y) * p.z);
}

float ValueNoise3D(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);

    float n000 = Hash31(i + float3(0, 0, 0));
    float n100 = Hash31(i + float3(1, 0, 0));
    float n010 = Hash31(i + float3(0, 1, 0));
    float n110 = Hash31(i + float3(1, 1, 0));
    float n001 = Hash31(i + float3(0, 0, 1));
    float n101 = Hash31(i + float3(1, 0, 1));
    float n011 = Hash31(i + float3(0, 1, 1));
    float n111 = Hash31(i + float3(1, 1, 1));

    float nx00 = lerp(n000, n100, f.x);
    float nx10 = lerp(n010, n110, f.x);
    float nx01 = lerp(n001, n101, f.x);
    float nx11 = lerp(n011, n111, f.x);
    float nxy0 = lerp(nx00, nx10, f.y);
    float nxy1 = lerp(nx01, nx11, f.y);
    return lerp(nxy0, nxy1, f.z);
}

float Fbm3D(float3 p)
{
    float a = ValueNoise3D(p) * 0.55;
    float b = ValueNoise3D(p * 2.07 + 13.1) * 0.30;
    float c = ValueNoise3D(p * 4.19 + 29.7) * 0.15;
    return a + b + c;
}

float IGN(float2 pixelPos)
{
    return frac(52.9829189 * frac(dot(pixelPos, float2(0.06711056, 0.00583715))));
}

float PhaseHG(float cosTheta, float g)
{
    float g2 = g * g;
    float denom = max(1.0 + g2 - 2.0 * g * cosTheta, 1e-3);
    return (1.0 - g2) / (4.0 * 3.14159265 * pow(denom, 1.5));
}

float4 PS_HeightFog(VSOut i) : SV_Target
{
    float4 src = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    float linearViewZ = SampleLinearViewDepth(i.Uv);

    float2 ndc = float2(i.Uv.x * 2.0 - 1.0, 1.0 - i.Uv.y * 2.0);
    float3 viewRay = ndc.x * CamRightInvX.w * CamRightInvX.xyz
                   + ndc.y * CamUpInvY.w * CamUpInvY.xyz
                   + CamFwdCap.xyz;

    float rayScale = length(viewRay);
    float3 rayDir = viewRay / max(rayScale, 1e-5);
    float maxRayDist = min(linearViewZ * rayScale, CamFwdCap.w);
    float startDist = CamPosStart.w;

    if (maxRayDist <= startDist + 1e-4)
        return Flags0.z == 1u ? float4(0.0, 0.0, 0.0, src.a) : src;

    const int Steps = 8;
    float marchLen = maxRayDist - startDist;
    float stepSize = marchLen / Steps;
    float jitter = (IGN(i.Pos.xy) - 0.5) * 0.5;

    bool isOrtho = (Flags0.x & FLAG_IS_ORTHO) != 0u;
    bool useNoise = (Flags0.x & FLAG_USE_NOISE) != 0u;
    bool useLights = (Flags0.x & FLAG_USE_LIGHTS) != 0u && Flags0.y > 0u;

    float totalOpticalDepth = 0.0;
    float3 inScatter = 0.0;

    [unroll]
    for (int s = 0; s < Steps; s++)
    {
        float t = startDist + (s + 0.5 + jitter) * stepSize;
        t = clamp(t, startDist, maxRayDist);
        float3 wp = CamPosStart.xyz + rayDir * t;

        float above = max(0.0, wp.y - HeightParams.x);
        float hFactor = isOrtho ? 0.0 : exp(-HeightParams.y * above);

        float localDensity = FogColDensity.w + ScatterHeight.w * hFactor;
        if (useNoise)
        {
            float3 nPos = wp * NoiseParams.z + float3(NoiseParams.w * 0.35, -NoiseParams.w * 0.12, NoiseParams.w * 0.21);
            float n = Fbm3D(nPos);
            localDensity *= lerp(1.0, saturate(0.35 + n * 1.35), NoiseParams.y);
        }

        float stepOpt = localDensity * stepSize;
        float transmittance = exp(-totalOpticalDepth);
        totalOpticalDepth += stepOpt;

        float3 stepLight = FogColDensity.rgb;
        if (useLights && HeightParams.w > 1e-4)
        {
            float3 lightAdd = 0.0;
            uint count = min(Flags0.y, 4u);
            for (uint li = 0u; li < count; li++)
            {
                float3 lVec = LightPosRange[li].xyz - wp;
                float d2 = dot(lVec, lVec);
                float range = max(LightPosRange[li].w, 0.5);
                float atten = saturate(1.0 - sqrt(d2) / range);
                atten = atten * atten / (1.0 + 0.25 * d2);
                float3 lDir = lVec / max(sqrt(d2), 1e-4);
                float cosT = dot(rayDir, lDir);
                float phase = PhaseHG(cosT, NoiseParams.x);
                lightAdd += LightColorInt[li].rgb * LightColorInt[li].w * atten * (0.25 + phase * 3.0);
            }
            stepLight += ScatterHeight.rgb * lightAdd * HeightParams.w;
        }

        inScatter += transmittance * stepLight * (1.0 - exp(-stepOpt));
    }

    float rawAlpha = saturate(1.0 - exp(-totalOpticalDepth));
    float fogAlpha = min(rawAlpha, saturate(HeightParams.z));
    float scatterScale = rawAlpha > 1e-4 ? (fogAlpha / rawAlpha) : 0.0;
    float3 finalScatter = inScatter * scatterScale;

    if (Flags0.z == 1u) // FogOnly
        return float4(max(finalScatter, 0.0), src.a);

    float3 outRgb = src.rgb * (1.0 - fogAlpha) + finalScatter;
    return float4(max(outRgb, 0.0), src.a);
}
""";
}
