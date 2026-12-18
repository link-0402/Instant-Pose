namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 G-Buffer Deferred PBR Shader Lights (up to 24 Point / Spot / Area Softbox lights):
/// GGX microfacet specular, SSS wrap, Karis sphere area roughness widening, and IGN-jittered screen-space shadows.
/// </summary>
internal static class ShaderLightsShaderSource
{
    public const string Hlsl = """
struct GpuShaderLight
{
    float4 PosRange;       // xyz = worldPos, w = range
    float4 DirType;        // xyz = worldDir, w = type (0=Point, 1=Spot, 2=AreaSoftbox)
    float4 ColorIntensity; // rgb = linear color, a = intensity
    float4 Params;         // x = cosInner, y = cosOuter, z = softboxRadius, w = specScale (>=0 shadow on, <=-10 shadow off)
};

cbuffer ShaderLightsConstants : register(b0)
{
    float4 Screen0;     // Width, Height, InvW, InvH
    float4 Scale0;      // DepthScale.xy, GBufScale.xy
    float4 Proj0;       // InvProjX, InvProjY, ProjM11, ProjM22
    float4 Plane0;      // NearPlane, FarPlane, ShadowStrength, ShadowDistance
    float4 CamPos0;     // CamPos.xyz, ShadowBias
    float4 CamRight0;   // CamRight.xyz, SssWrap
    float4 CamUp0;      // CamUp.xyz, RoughnessOverride
    float4 CamFwd0;     // CamForward.xyz, GlobalIntensity
    uint4  Flags0;      // LightCount, Flags, DebugView, Reserved0
    GpuShaderLight Lights[24];
};

Texture2D<float4> InputTex        : register(t0);
Texture2D<float>  DepthTex        : register(t1);
Texture2D<float4> GBufNormalTex   : register(t2);
Texture2D<float4> GBufMaterialTex : register(t3);
Texture2D<float4> GBufAlbedoTex   : register(t4);
Texture2D<float>  SolidDepthTex   : register(t5);
Texture2D<float4> HairNormalTex   : register(t6);
Texture2D<float4> HairMaterialTex : register(t7);
Texture2D<float4> HairAlbedoTex   : register(t8);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z     = 1u << 0;
static const uint FLAG_HAS_DEPTH      = 1u << 1;
static const uint FLAG_IS_ORTHO       = 1u << 2;
static const uint FLAG_HAS_GBUFFER    = 1u << 3;
static const uint FLAG_HAS_SOLID_DEPTH = 1u << 4;
static const uint FLAG_HAS_HAIR_GBUF  = 1u << 5;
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

float SampleLinearDepth(Texture2D<float> tex, float2 uv)
{
    if ((Flags0.y & FLAG_HAS_DEPTH) == 0u)
        return Plane0.y;

    uint dw = 1u, dh = 1u;
    tex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 maxUv = max(Scale0.xy - halfTexel, halfTexel);
    float2 sampleUv = clamp(uv * Scale0.xy, halfTexel, maxUv);
    float raw = tex.SampleLevel(PointClamp, sampleUv, 0).x;

    if ((Flags0.y & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-5)
            return Plane0.y;
        return clamp(Plane0.x / raw, Plane0.x, Plane0.y);
    }

    float z = saturate(raw);
    float denom = max(Plane0.y - z * (Plane0.y - Plane0.x), 1e-5);
    return clamp((Plane0.x * Plane0.y) / denom, Plane0.x, Plane0.y);
}

float SampleLinearViewZ(float2 uv)
{
    return SampleLinearDepth(DepthTex, uv);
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

float3 ViewPosAt(float2 uv, float linearZ)
{
    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    if ((Flags0.y & FLAG_IS_ORTHO) != 0u)
        return float3(ndc.x * Proj0.x, ndc.y * Proj0.y, -linearZ);
    return float3(ndc.x * Proj0.x * linearZ, ndc.y * Proj0.y * linearZ, -linearZ);
}

float2 ProjectViewToUv(float3 vPos)
{
    float2 ndc;
    if ((Flags0.y & FLAG_IS_ORTHO) != 0u)
        ndc = float2(vPos.x * Proj0.z, vPos.y * Proj0.w);
    else
    {
        float d = max(-vPos.z, 1e-3);
        ndc = float2(vPos.x * Proj0.z / d, vPos.y * Proj0.w / d);
    }
    return float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5);
}

// Opaque G-Buffer as measured in game: RT0 = world normal (2c-1) with a = character shader ID + 32 or 128 on environment;
// sky is (0,0,0) with a = 255. RT1 = (specular/cavity-like, roughness, metalness, 0): RT1.r is no AO (0 on foliage). The
// game reads RT1.b as metalness on every row without SSS, backscatter or fur; skin, hair, fur and eye rows put other data
// there (skin a constant 0.6, hair 0.18). RT2 albedo is gamma 2.
bool IsGBufferSky(float4 rt0)
{
    return rt0.a > 0.998 && dot(rt0.rgb, rt0.rgb) < 1e-5;
}

// Character shader IDs (RT0.a * 255 - 32) whose RT1.b isn't metalness: skin 1, hair 3, fur 5, eyes 15.
bool HasNonMetalRt1B(float4 rt0)
{
    uint id = (uint)round(rt0.a * 255.0);
    return id == 33u || id == 35u || id == 37u || id == 47u;
}

float3 AlbedoLinear(float3 rt2)
{
    float3 a = saturate(rt2);
    return a * a;
}

float IGN(float2 pixelPos)
{
    return frac(52.9829189 * frac(dot(pixelPos, float2(0.06711056, 0.00583715))));
}

float TraceContactShadow(float3 pView, float3 pWorld, float3 lightPos, float jitter)
{
    if (Plane0.z <= 1e-4 || Plane0.w <= 1e-4)
        return 1.0;

    float3 toLWorld = lightPos - pWorld;
    float distToLight = length(toLWorld);
    if (distToLight <= 1e-3)
        return 1.0;

    float3 relV = float3(
        dot(toLWorld, CamRight0.xyz),
        dot(toLWorld, CamUp0.xyz),
        -dot(toLWorld, CamFwd0.xyz));
    float3 dirV = relV / max(distToLight, 1e-4);

    float maxDist = min(Plane0.w, distToLight * 0.92);
    if (maxDist <= CamPos0.w * 2.0)
        return 1.0;

    static const uint STEPS = 8u;
    float stepLen = maxDist / STEPS;
    float maxThickness = clamp(maxDist * 0.35, 0.15, 0.85);
    float minHitDepth = CamPos0.w + max(-pView.z, 0.5) * 0.012;
    float shadow = 1.0;

    [unroll]
    for (uint s = 1u; s <= STEPS; s++)
    {
        float marchT = stepLen * (s - 0.35 + 0.65 * jitter);
        float3 sampleV = pView + dirV * marchT;
        if (sampleV.z >= -Plane0.x)
            break;

        float2 sUv = ProjectViewToUv(sampleV);
        if (sUv.x <= 0.002 || sUv.x >= 0.998 || sUv.y <= 0.002 || sUv.y >= 0.998)
            break;

        float rayD = -sampleV.z;
        float sceneD = (Flags0.y & FLAG_HAS_SOLID_DEPTH) != 0u
            ? SampleLinearDepth(SolidDepthTex, sUv)
            : SampleLinearViewZ(sUv);
        float delta = rayD - sceneD;
        if (delta > minHitDepth && delta < maxThickness)
        {
            shadow = 0.0;
            break;
        }
    }

    return lerp(1.0, shadow, Plane0.z);
}

float DistributionGGX(float NdotH, float roughness)
{
    float a = max(roughness * roughness, 0.0025);
    float a2 = a * a;
    float denom = NdotH * NdotH * (a2 - 1.0) + 1.0;
    return a2 / max(PI * denom * denom, 1e-5);
}

float GeometrySchlickGGX(float NdotX, float k)
{
    return NdotX / max(NdotX * (1.0 - k) + k, 1e-4);
}

float3 EvaluateLight(
    GpuShaderLight light,
    float3 pWorld,
    float3 pView,
    float3 nWorld,
    float3 vWorld,
    float3 albedoLin,
    float roughness,
    float metallic,
    float jitter,
    out float shadowTerm)
{
    shadowTerm = 1.0;
    float3 toL = light.PosRange.xyz - pWorld;
    float distSq = dot(toL, toL);
    float dist = sqrt(max(distSq, 1e-6));
    float range = max(light.PosRange.w, 0.1);
    if (dist >= range)
        return 0.0;

    float3 L = toL / dist;
    float ratio = saturate(dist / range);
    float win = saturate(1.0 - ratio * ratio * ratio * ratio);
    float atten = (win * win) / (distSq + 0.35);

    int lightType = (int)(light.DirType.w + 0.5);
    if (lightType == 1) // Spot
    {
        float cosTheta = dot(-L, normalize(light.DirType.xyz));
        atten *= smoothstep(light.Params.y, light.Params.x, cosTheta);
    }
    else if (lightType == 2) // Area softbox: cosine-weighted emitter facing Dir + Karis radius widening
    {
        float facing = saturate(dot(-L, normalize(light.DirType.xyz)) * 0.75 + 0.25);
        atten *= facing;
    }

    if (atten <= 1e-5)
        return 0.0;

    float NdotL = dot(nWorld, L);
    float wrap = CamRight0.w;
    float diffWrap = saturate((NdotL + wrap) / ((1.0 + wrap) * (1.0 + wrap)));
    float hardNdotL = saturate(NdotL);
    if (diffWrap <= 1e-5 && hardNdotL <= 1e-5)
        return 0.0;

    bool castShadow = light.Params.w >= -1.0;
    float specScale = castShadow ? max(light.Params.w, 0.0) : max(-light.Params.w - 10.0, 0.0);
    if (castShadow)
        shadowTerm = TraceContactShadow(pView, pWorld, light.PosRange.xyz, jitter);

    // Representative-point / sphere area roughness widening
    float effRough = roughness;
    if (lightType == 2 || light.Params.z > 0.05)
        effRough = saturate(roughness + light.Params.z / (2.0 * max(dist, 0.25)));

    float3 H = normalize(L + vWorld);
    float NdotV = max(dot(nWorld, vWorld), 1e-4);
    float NdotH = saturate(dot(nWorld, H));
    float HdotV = saturate(dot(H, vWorld));

    float3 F0 = lerp(float3(0.04, 0.04, 0.04), albedoLin, metallic);
    float3 F = F0 + (1.0 - F0) * pow(1.0 - HdotV, 5.0);
    float D = DistributionGGX(NdotH, effRough);
    float rPlus = effRough + 1.0;
    float k = (rPlus * rPlus) * 0.125;
    float G = GeometrySchlickGGX(NdotV, k) * GeometrySchlickGGX(max(hardNdotL, 1e-4), k);
    float3 spec = (D * G * F) / max(4.0 * NdotV * max(hardNdotL, 0.08), 1e-3);

    float3 kD = (1.0 - F) * (1.0 - metallic);
    float3 diffuse = kD * (albedoLin / PI) * diffWrap;
    float3 contrib = (diffuse + spec * (hardNdotL * specScale)) * light.ColorIntensity.rgb * (light.ColorIntensity.a * atten);
    return contrib * shadowTerm;
}

float4 PS_ShaderLights(VSOut i) : SV_Target
{
    float4 src = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    uint lightCount = min(Flags0.x, 24u);
    if ((Flags0.y & FLAG_HAS_DEPTH) == 0u || (Flags0.y & FLAG_HAS_GBUFFER) == 0u || lightCount == 0u || CamFwd0.w <= 1e-5)
    {
        if (Flags0.z == 1u) return float4(0.0, 0.0, 0.0, src.a);
        if (Flags0.z == 2u) return float4(1.0, 1.0, 1.0, src.a);
        return src;
    }

    float zHair = SampleLinearDepth(DepthTex, i.Uv);
    float zSolid = (Flags0.y & FLAG_HAS_SOLID_DEPTH) != 0u ? SampleLinearDepth(SolidDepthTex, i.Uv) : zHair;
    float jitter = IGN(i.Pos.xy);

    float3 accumSolid = 0.0;
    float minShadowSolid = 1.0;
    bool hasSolid = false;

    if (zSolid < Plane0.y * 0.95)
    {
        float4 rt0 = GBufNormalTex.SampleLevel(PointClamp, ClampGBufUv(i.Uv, GBufNormalTex), 0);
        float3 nW = rt0.rgb * 2.0 - 1.0;
        float nLen2 = dot(nW, nW);
        if (!IsGBufferSky(rt0) && nLen2 > 1e-4)
        {
            hasSolid = true;
            nW *= rsqrt(nLen2);

            float3 mat = GBufMaterialTex.SampleLevel(PointClamp, ClampGBufUv(i.Uv, GBufMaterialTex), 0).rgb;
            float3 albedoLin = AlbedoLinear(GBufAlbedoTex.SampleLevel(PointClamp, ClampGBufUv(i.Uv, GBufAlbedoTex), 0).rgb);
            float roughness = CamUp0.w > 1e-3 ? saturate(CamUp0.w) : clamp(mat.g, 0.06, 0.98);
            float metallic = HasNonMetalRt1B(rt0) ? 0.0 : saturate(mat.b);

            float3 pView = ViewPosAt(i.Uv, zSolid);
            float3 pWorld = CamPos0.xyz + pView.x * CamRight0.xyz + pView.y * CamUp0.xyz + (-pView.z) * CamFwd0.xyz;
            float3 vWorld = normalize(CamPos0.xyz - pWorld);

            for (uint k = 0u; k < lightCount; k++)
            {
                float sh = 1.0;
                accumSolid += EvaluateLight(Lights[k], pWorld, pView, nW, vWorld, albedoLin, roughness, metallic, jitter, sh);
                minShadowSolid = min(minShadowSolid, sh);
            }
            accumSolid *= CamFwd0.w;
        }
    }

    float3 accum = accumSolid;
    float minShadow = minShadowSolid;
    bool hasHair = false;

    if ((Flags0.y & FLAG_HAS_HAIR_GBUF) != 0u)
    {
        uint hw = 1u, hh = 1u;
        HairAlbedoTex.GetDimensions(hw, hh);
        float2 hSize = max(float2(hw, hh), float2(1.0, 1.0));
        float2 gScale = max(Scale0.zw, float2(0.05, 0.05));
        float2 stepUv = 1.0 / (hSize * gScale);

        float covSum = 0.0;
        float hairW = 0.0;
        float3 hNormSum = 0.0;
        float3 hMatSum = 0.0;
        float3 hAlbSum = 0.0;
        float hZSum = 0.0;

        [unroll]
        for (int oy = -1; oy <= 1; oy++)
        {
            [unroll]
            for (int ox = -1; ox <= 1; ox++)
            {
                float kw = (ox == 0 && oy == 0) ? 4.0 : ((ox == 0 || oy == 0) ? 2.0 : 1.0);
                float2 tUv = saturate(i.Uv + float2(ox, oy) * stepUv);
                float tZHair = SampleLinearDepth(DepthTex, tUv);
                if (tZHair >= Plane0.y * 0.95)
                    continue;
                float tZSolid = (Flags0.y & FLAG_HAS_SOLID_DEPTH) != 0u ? SampleLinearDepth(SolidDepthTex, tUv) : tZHair;
                if (tZHair >= tZSolid - 0.001 && tZSolid < Plane0.y * 0.95)
                    continue;

                float2 gUv = ClampGBufUv(tUv, HairAlbedoTex);
                float4 tAlb4 = HairAlbedoTex.SampleLevel(PointClamp, gUv, 0);
                float tAlpha = saturate((tAlb4.a - 0.008) / 0.992);
                if (tAlpha <= 0.01)
                    continue;

                float3 tNw = HairNormalTex.SampleLevel(PointClamp, ClampGBufUv(tUv, HairNormalTex), 0).rgb * 2.0 - 1.0;
                float tLen2 = dot(tNw, tNw);
                if (tLen2 <= 0.02)
                    continue;

                float w = kw * tAlpha;
                covSum += w;
                hairW += w;
                hNormSum += (tNw * rsqrt(tLen2)) * w;
                hMatSum += HairMaterialTex.SampleLevel(PointClamp, ClampGBufUv(tUv, HairMaterialTex), 0).rgb * w;
                hAlbSum += tAlb4.rgb * w;
                hZSum += tZHair * w;
            }
        }

        float hairCov = saturate(covSum / 16.0);
        if (hairCov > 0.01 && hairW > 1e-4 && dot(hNormSum, hNormSum) > 1e-6)
        {
            hasHair = true;
            float3 hairNw = normalize(hNormSum);
            float3 hairMat = hMatSum / hairW;
            float3 hairAlbSrgb = hAlbSum / hairW;
            float avgZHair = hZSum / hairW;

            // The hair capture's RT0.a is coverage, not a shader ID; hair is never metal (its RT1.b row holds 0.18).
            float hairRoughness = CamUp0.w > 1e-3 ? saturate(CamUp0.w) : clamp(hairMat.g, 0.12, 0.98);
            float hairMetallic = 0.0;
            float3 hairAlbedoLin = AlbedoLinear(hairAlbSrgb);

            float3 pViewH = ViewPosAt(i.Uv, avgZHair);
            float3 pWorldH = CamPos0.xyz + pViewH.x * CamRight0.xyz + pViewH.y * CamUp0.xyz + (-pViewH.z) * CamFwd0.xyz;
            float3 vWorldH = normalize(CamPos0.xyz - pWorldH);

            float3 accumHair = 0.0;
            float minShadowHair = 1.0;
            for (uint k = 0u; k < lightCount; k++)
            {
                float sh = 1.0;
                accumHair += EvaluateLight(Lights[k], pWorldH, pViewH, hairNw, vWorldH, hairAlbedoLin, hairRoughness, hairMetallic, jitter, sh);
                minShadowHair = min(minShadowHair, sh);
            }
            accumHair *= CamFwd0.w;

            accum = accumHair * hairCov + accumSolid * (1.0 - hairCov);
            minShadow = lerp(minShadowSolid, minShadowHair, hairCov);
        }
    }

    if (!hasSolid && !hasHair)
    {
        if (Flags0.z == 1u) return float4(0.0, 0.0, 0.0, src.a);
        if (Flags0.z == 2u) return float4(1.0, 1.0, 1.0, src.a);
        return src;
    }

    if (!hasHair && (Flags0.y & FLAG_HAS_SOLID_DEPTH) != 0u && zHair < zSolid - 0.015)
        accum *= 0.25;

    if (Flags0.z == 1u)
        return float4(max(accum, 0.0), src.a);
    if (Flags0.z == 2u)
        return float4(minShadow, minShadow, minShadow, src.a);

    return float4(max(src.rgb + accum, 0.0), src.a);
}
""";
}
