namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 Glossy &amp; Floor Screen-Space Reflections (SSR):
/// roughness/floor-boost gated view-space raymarch with binary refinement and Schlick Fresnel composite.
/// </summary>
internal static class SsrShaderSource
{
    public const string Hlsl = """
cbuffer SsrConstants : register(b0)
{
    float4 Screen0; // Width, Height, InvW, InvH
    float4 Half0;   // HalfW, HalfH, InvHalfW, InvHalfH
    float4 Scale0;  // DepthScale.xy, GBufScale.xy
    float4 Proj0;   // InvProjX, InvProjY, ProjM11, ProjM22
    float4 Ssr0;    // NearPlane, FarPlane, Intensity, MaxRoughness
    float4 Ssr1;    // FloorBoost, MaxDistance, Thickness, EdgeFade
    float4 BasisR;  // CamRight.xyz, FresnelBias
    float4 BasisU;  // CamUp.xyz, Reserved0
    float4 BasisF;  // CamForward.xyz, Reserved1
    uint4  Flags0;  // Steps, Flags, DebugView, Reserved2
};

Texture2D<float4> InputTex        : register(t0);
Texture2D<float>  DepthTex        : register(t1);
Texture2D<float4> GBufNormalTex   : register(t2);
Texture2D<float4> GBufMaterialTex : register(t3);
Texture2D<float4> ReflTex         : register(t4);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z  = 1u << 0;
static const uint FLAG_HAS_DEPTH   = 1u << 1;
static const uint FLAG_IS_ORTHO    = 1u << 2;
static const uint FLAG_HAS_GBUFFER = 1u << 3;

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
    if ((Flags0.y & FLAG_HAS_DEPTH) == 0u)
        return Ssr0.y;

    uint dw = 1u, dh = 1u;
    DepthTex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 sampleUv = clamp(uv * Scale0.xy, halfTexel, max(Scale0.xy - halfTexel, halfTexel));
    float raw = DepthTex.SampleLevel(PointClamp, sampleUv, 0).x;

    if ((Flags0.y & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-5)
            return Ssr0.y;
        return clamp(Ssr0.x / raw, Ssr0.x, Ssr0.y);
    }

    float z = saturate(raw);
    float denom = max(Ssr0.y - z * (Ssr0.y - Ssr0.x), 1e-5);
    return clamp((Ssr0.x * Ssr0.y) / denom, Ssr0.x, Ssr0.y);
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

bool TrySampleNormals(float2 uv, out float3 nWorld, out float3 nView)
{
    float3 enc = GBufNormalTex.SampleLevel(PointClamp, ClampGBufUv(uv, GBufNormalTex), 0).rgb;
    float3 nW = enc * 2.0 - 1.0;
    float len2 = dot(nW, nW);
    if (len2 < 0.05)
    {
        nWorld = float3(0.0, 1.0, 0.0);
        nView = float3(0.0, 1.0, 0.0);
        return false;
    }
    nWorld = nW * rsqrt(len2);
    float3 nV = float3(dot(nWorld, BasisR.xyz), dot(nWorld, BasisU.xyz), -dot(nWorld, BasisF.xyz));
    float vLen2 = dot(nV, nV);
    nView = vLen2 > 1e-6 ? nV * rsqrt(vLen2) : float3(0.0, 0.0, 1.0);
    return true;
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

float IGN(float2 pixelPos)
{
    return frac(52.9829189 * frac(dot(pixelPos, float2(0.06711056, 0.00583715))));
}

float ComputeSurfaceMask(float3 nWorld, float roughness)
{
    float glossMask = smoothstep(Ssr0.w, Ssr0.w * 0.25, roughness);
    float floorMask = smoothstep(0.78, 0.94, nWorld.y) * Ssr1.x;
    return saturate(max(glossMask, floorMask));
}

float4 PS_SsrTrace(VSOut i) : SV_Target
{
    if ((Flags0.y & FLAG_HAS_DEPTH) == 0u || (Flags0.y & FLAG_HAS_GBUFFER) == 0u || Ssr0.z <= 1e-4)
        return 0.0;

    float zC = SampleLinearViewZ(i.Uv);
    if (zC >= Ssr0.y * 0.95)
        return 0.0;

    float3 nWorld, nView;
    if (!TrySampleNormals(i.Uv, nWorld, nView))
        return 0.0;

    float roughness = clamp(GBufMaterialTex.SampleLevel(PointClamp, ClampGBufUv(i.Uv, GBufMaterialTex), 0).g, 0.02, 1.0);
    float surfMask = ComputeSurfaceMask(nWorld, roughness);
    if (surfMask <= 0.02)
        return 0.0;

    float3 pView = ViewPosAt(i.Uv, zC);
    float3 V = normalize(pView);
    float3 R = reflect(V, nView);

    uint steps = clamp(Flags0.x, 8u, 64u);
    float maxDist = max(Ssr1.y, 1.0);
    float stepSize = maxDist / steps;
    float jitter = IGN(i.Pos.xy);

    float3 prevPos = pView + nView * 0.03;
    float3 curPos = prevPos;
    bool hit = false;
    float2 hitUv = i.Uv;
    float hitT = 0.0;

    for (uint s = 1u; s <= steps; s++)
    {
        float t = stepSize * (s - 0.5 + 0.5 * jitter);
        curPos = prevPos + R * stepSize;
        if (s == 1u)
            curPos = prevPos + R * (stepSize * (0.4 + 0.6 * jitter));

        if (curPos.z >= -Ssr0.x)
            break;

        float2 sUv = ProjectViewToUv(curPos);
        if (sUv.x <= 0.001 || sUv.x >= 0.999 || sUv.y <= 0.001 || sUv.y >= 0.999)
            break;

        float rayD = -curPos.z;
        float sceneD = SampleLinearViewZ(sUv);
        float diff = rayD - sceneD;
        if (diff > 0.0 && diff < Ssr1.z)
        {
            // 4-step binary refinement
            float3 a = prevPos;
            float3 b = curPos;
            for (uint r = 0u; r < 4u; r++)
            {
                float3 mid = 0.5 * (a + b);
                float2 mUv = ProjectViewToUv(mid);
                float mScene = SampleLinearViewZ(mUv);
                if ((-mid.z) > mScene)
                    b = mid;
                else
                    a = mid;
            }
            hitUv = ProjectViewToUv(0.5 * (a + b));
            hitT = length(0.5 * (a + b) - pView);
            hit = true;
            break;
        }
        prevPos = curPos;
    }

    if (!hit)
        return 0.0;

    float2 edgeDist = min(hitUv, 1.0 - hitUv);
    float edgeFade = smoothstep(0.0, Ssr1.w, min(edgeDist.x, edgeDist.y));
    float distFade = 1.0 - smoothstep(maxDist * 0.65, maxDist, hitT);
    float conf = saturate(edgeFade * distFade * surfMask);
    if (conf <= 1e-3)
        return 0.0;

    float3 col = InputTex.SampleLevel(LinearClamp, hitUv, 0).rgb;
    return float4(max(col, 0.0), conf);
}

float4 PS_SsrCombine(VSOut i) : SV_Target
{
    float4 src = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    float zC = SampleLinearViewZ(i.Uv);
    if (zC >= Ssr0.y * 0.95 || Ssr0.z <= 1e-4)
    {
        if (Flags0.z == 1u || Flags0.z == 2u)
            return float4(0.0, 0.0, 0.0, src.a);
        return src;
    }

    float3 nWorld, nView;
    if (!TrySampleNormals(i.Uv, nWorld, nView))
    {
        if (Flags0.z == 1u || Flags0.z == 2u)
            return float4(0.0, 0.0, 0.0, src.a);
        return src;
    }

    float3 mat = GBufMaterialTex.SampleLevel(PointClamp, ClampGBufUv(i.Uv, GBufMaterialTex), 0).rgb;
    float roughness = clamp(mat.g, 0.02, 1.0);
    float metallic = saturate(mat.b);
    float surfMask = ComputeSurfaceMask(nWorld, roughness);

    // Soft roughness-scaled 3x3 gather of half-res reflection buffer
    float spread = lerp(0.5, 2.2, roughness);
    float3 reflSum = 0.0;
    float confSum = 0.0;
    float wSum = 0.0;

    [unroll]
    for (int y = -1; y <= 1; y++)
    {
        [unroll]
        for (int x = -1; x <= 1; x++)
        {
            float2 sUv = clamp(i.Uv + float2(x, y) * (Half0.zw * spread), 0.001, 0.999);
            float4 s = ReflTex.SampleLevel(LinearClamp, sUv, 0);
            float kw = (x == 0 && y == 0) ? 0.30 : (abs(x) + abs(y) == 1 ? 0.12 : 0.055);
            reflSum += s.rgb * (s.a * kw);
            confSum += s.a * kw;
            wSum += kw;
        }
    }

    float conf = saturate(confSum / max(wSum, 1e-4));
    float3 reflCol = conf > 1e-4 ? reflSum / max(confSum, 1e-4) : 0.0;

    float3 pView = ViewPosAt(i.Uv, zC);
    float NdotV = saturate(dot(nView, normalize(-pView)));
    float F0 = max(BasisR.w, lerp(0.04, 0.85, metallic));
    float fresnel = F0 + (1.0 - F0) * pow(1.0 - NdotV, 4.0);
    float weight = saturate(conf * surfMask * fresnel * Ssr0.z);

    if (Flags0.z == 2u) // HitMask
        return float4(conf, conf, conf, src.a);

    float3 finalRefl = reflCol * weight;
    if (Flags0.z == 1u) // ReflectionOnly
        return float4(max(finalRefl, 0.0), src.a);

    return float4(max(src.rgb + finalRefl, 0.0), src.a);
}
""";
}
