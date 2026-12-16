namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 Depth-Reconstructed GTAO Contact Shadows &amp; Silhouette Rim Light:
/// 5-tap edge-preserving DLSS-safe normal reconstruction, half-res GTAO, separable cross-bilateral blur,
/// and Fresnel rim combine onto linear <c>RGBA16F</c>.
/// </summary>
internal static class DepthLightingShaderSource
{
    public const string Hlsl = """
cbuffer DepthLightingConstants : register(b0)
{
    float4 Screen0; // Width, Height, InvWidth, InvHeight
    float4 Half0;   // HalfW, HalfH, InvHalfW, InvHalfH
    float4 Proj0;   // DepthScale.xy, InvProjX, InvProjY
    float4 Plane0;  // NearPlane, FarPlane, ProjM11, BilateralSharpness
    float4 Ao0;     // AoStrength, AoRadiusMeters, AoBias, AoPower
    float4 Rim0;    // AoThickness, RimIntensity, RimPower, RimMaxDistance
    float4 RimCol0; // RimColorLin.rgb, ReservedF
    float4 RimDir0; // RimDirView.rgb, ReservedF2
    uint4  Flags0;  // Directions, Steps, Flags, DebugView
    float4 BasisR;  // CamRight.xyz, GBufScaleX
    float4 BasisU;  // CamUp.xyz, GBufScaleY
    float4 BasisF;  // CamForward.xyz, ReservedF3
};

Texture2D<float4> InputTex      : register(t0);
Texture2D<float>  DepthTex      : register(t1);
Texture2D<float>  AoTex         : register(t2);
Texture2D<float4> GBufNormalTex : register(t3);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z       = 1u << 0;
static const uint FLAG_HAS_DEPTH        = 1u << 1;
static const uint FLAG_IS_ORTHO         = 1u << 2;
static const uint FLAG_RIM_ENABLED      = 1u << 3;
static const uint FLAG_USE_GBUF_NORMALS = 1u << 4;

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

float2 DepthStepUv()
{
    uint dw = 1u, dh = 1u;
    DepthTex.GetDimensions(dw, dh);
    float2 activeDims = max(float2(dw, dh) * Proj0.xy, float2(1.0, 1.0));
    return max(Screen0.zw, 1.0 / activeDims);
}

float SampleLinearViewZ(float2 uv)
{
    if ((Flags0.z & FLAG_HAS_DEPTH) == 0u)
        return Plane0.y;

    uint dw = 1u, dh = 1u;
    DepthTex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 maxUv = max(Proj0.xy - halfTexel, halfTexel);
    float2 sampleUv = clamp(uv * Proj0.xy, halfTexel, maxUv);
    float raw = DepthTex.SampleLevel(PointClamp, sampleUv, 0).x;

    if ((Flags0.z & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-5)
            return Plane0.y;
        return clamp(Plane0.x / raw, Plane0.x, Plane0.y);
    }

    float z = saturate(raw);
    float denom = max(Plane0.y - z * (Plane0.y - Plane0.x), 1e-5);
    return clamp((Plane0.x * Plane0.y) / denom, Plane0.x, Plane0.y);
}

float3 ViewPosAt(float2 uv, float linearZ)
{
    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    if ((Flags0.z & FLAG_IS_ORTHO) != 0u)
        return float3(ndc.x * Proj0.z, ndc.y * Proj0.w, -linearZ);
    return float3(ndc.x * Proj0.z * linearZ, ndc.y * Proj0.w * linearZ, -linearZ);
}

float3 ReconstructViewNormal(float2 uv, float zC)
{
    float2 stepUv = DepthStepUv();
    float zL = SampleLinearViewZ(uv - float2(stepUv.x, 0.0));
    float zR = SampleLinearViewZ(uv + float2(stepUv.x, 0.0));
    float zU = SampleLinearViewZ(uv - float2(0.0, stepUv.y));
    float zD = SampleLinearViewZ(uv + float2(0.0, stepUv.y));

    float3 pC = ViewPosAt(uv, zC);
    float3 pL = ViewPosAt(uv - float2(stepUv.x, 0.0), zL);
    float3 pR = ViewPosAt(uv + float2(stepUv.x, 0.0), zR);
    float3 pU = ViewPosAt(uv - float2(0.0, stepUv.y), zU);
    float3 pD = ViewPosAt(uv + float2(0.0, stepUv.y), zD);

    float3 dx = (abs(zR - zC) < abs(zC - zL)) ? (pR - pC) : (pC - pL);
    float3 dy = (abs(zU - zC) < abs(zC - zD)) ? (pU - pC) : (pC - pD);
    float3 c = cross(dx, dy);
    float len2 = dot(c, c);
    return len2 > 1e-12 ? c * rsqrt(len2) : float3(0.0, 0.0, 1.0);
}

float3 SampleViewNormal(float2 uv, float zC)
{
    if ((Flags0.z & FLAG_USE_GBUF_NORMALS) != 0u)
    {
        uint gw = 1u, gh = 1u;
        GBufNormalTex.GetDimensions(gw, gh);
        float2 gSize = max(float2(gw, gh), float2(1.0, 1.0));
        float2 gScale = max(float2(BasisR.w, BasisU.w), float2(0.05, 0.05));
        float2 halfTexel = 0.5 / gSize;
        float2 gUv = clamp(uv * gScale, halfTexel, max(gScale - halfTexel, halfTexel));
        float3 enc = GBufNormalTex.SampleLevel(PointClamp, gUv, 0).rgb;
        float3 nW = enc * 2.0 - 1.0;
        float len2 = dot(nW, nW);
        if (len2 > 0.05)
        {
            nW *= rsqrt(len2);
            float3 nV = float3(dot(nW, BasisR.xyz), dot(nW, BasisU.xyz), -dot(nW, BasisF.xyz));
            float vLen2 = dot(nV, nV);
            if (vLen2 > 1e-6)
                return nV * rsqrt(vLen2);
        }
    }
    return ReconstructViewNormal(uv, zC);
}

float IGN(float2 pixelPos)
{
    return frac(52.9829189 * frac(dot(pixelPos, float2(0.06711056, 0.00583715))));
}

float PS_Gtao(VSOut i) : SV_Target
{
    if ((Flags0.z & FLAG_HAS_DEPTH) == 0u || Ao0.x <= 1e-4)
        return 1.0;

    float zC = SampleLinearViewZ(i.Uv);
    if (zC >= Plane0.y * 0.95)
        return 1.0;

    float3 pC = ViewPosAt(i.Uv, zC);
    float3 nC = SampleViewNormal(i.Uv, zC);

    float aspect = Screen0.x * Screen0.w;
    float radiusUvX = clamp((Ao0.y * abs(Plane0.z)) / (2.0 * max(zC, 0.20)), Screen0.z * 2.0, 0.22);
    float2 radiusUv = float2(radiusUvX, radiusUvX * aspect);

    uint dirs = clamp(Flags0.x, 2u, 4u);
    uint steps = clamp(Flags0.y, 2u, 6u);
    float baseAngle = IGN(i.Pos.xy) * 3.14159265;
    float jitter = frac(IGN(i.Pos.xy * 1.7 + 7.3));

    float occSum = 0.0;
    float maxRange = max(Ao0.y * (1.0 + Rim0.x), 0.05);

    for (uint d = 0u; d < dirs; d++)
    {
        float ang = baseAngle + (3.14159265 * d) / dirs;
        float2 dirUv = float2(cos(ang), sin(ang));

        float maxHPos = 0.0;
        float maxHNeg = 0.0;

        for (uint s = 1u; s <= steps; s++)
        {
            float fracStep = (s - 0.5 + 0.5 * jitter) / steps;
            float2 off = dirUv * (radiusUv * fracStep);

            // Positive side
            float2 uvP = clamp(i.Uv + off, 0.001, 0.999);
            float zP = SampleLinearViewZ(uvP);
            float3 dP = ViewPosAt(uvP, zP) - pC;
            float lenP = length(dP);
            if (lenP > 1e-4 && lenP < maxRange)
            {
                float falloff = 1.0 - saturate(lenP / maxRange);
                float h = saturate(dot(dP / lenP, nC) - Ao0.z) * (falloff * falloff);
                maxHPos = max(maxHPos, h);
            }

            // Negative side
            float2 uvN = clamp(i.Uv - off, 0.001, 0.999);
            float zN = SampleLinearViewZ(uvN);
            float3 dN = ViewPosAt(uvN, zN) - pC;
            float lenN = length(dN);
            if (lenN > 1e-4 && lenN < maxRange)
            {
                float falloff = 1.0 - saturate(lenN / maxRange);
                float h = saturate(dot(dN / lenN, nC) - Ao0.z) * (falloff * falloff);
                maxHNeg = max(maxHNeg, h);
            }
        }

        occSum += 0.5 * (maxHPos + maxHNeg);
    }

    float rawOcc = saturate(occSum / dirs);
    float vis = pow(saturate(1.0 - rawOcc), Ao0.w);
    return vis;
}

float BilateralFilter(float2 uv, float2 axis)
{
    static const float weights[5] = { 0.12, 0.22, 0.32, 0.22, 0.12 };
    float zC = SampleLinearViewZ(uv);
    float sum = 0.0;
    float wSum = 0.0;
    float sharp = max(Plane0.w / max(zC, 0.5), 1.0);

    [unroll]
    for (int k = -2; k <= 2; k++)
    {
        float2 sampleUv = clamp(uv + axis * (k * Half0.zw), 0.001, 0.999);
        float zS = SampleLinearViewZ(sampleUv);
        float aoS = AoTex.SampleLevel(LinearClamp, sampleUv, 0).x;
        float w = weights[k + 2] * exp(-abs(zS - zC) * sharp);
        sum += aoS * w;
        wSum += w;
    }

    return wSum > 1e-5 ? saturate(sum / wSum) : 1.0;
}

float PS_BilateralH(VSOut i) : SV_Target
{
    return BilateralFilter(i.Uv, float2(1.0, 0.0));
}

float PS_BilateralV(VSOut i) : SV_Target
{
    return BilateralFilter(i.Uv, float2(0.0, 1.0));
}

float4 PS_DepthLightCombine(VSOut i) : SV_Target
{
    float4 src = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    float zC = SampleLinearViewZ(i.Uv);
    bool isSky = zC >= Plane0.y * 0.95;

    float3 nC = isSky ? float3(0.0, 0.0, 1.0) : SampleViewNormal(i.Uv, zC);
    if (Flags0.w == 1u) // NormalsOnly
        return float4(nC * 0.5 + 0.5, src.a);

    float aoFiltered = isSky ? 1.0 : AoTex.SampleLevel(LinearClamp, i.Uv, 0).x;
    float aoVis = saturate(lerp(1.0, aoFiltered, Ao0.x));

    if (Flags0.w == 2u) // AOOnly
        return float4(aoVis, aoVis, aoVis, src.a);

    float3 rim = 0.0;
    if ((Flags0.z & FLAG_RIM_ENABLED) != 0u && !isSky && zC < Rim0.w && Rim0.y > 1e-4)
    {
        float3 pC = ViewPosAt(i.Uv, zC);
        float3 viewDir = normalize(-pC);
        float fresnel = pow(saturate(1.0 - abs(dot(nC, viewDir))), Rim0.z);
        float3 rimDir = normalize(RimDir0.xyz);
        float dirMask = saturate(0.35 + 0.65 * dot(nC, rimDir));
        float distFade = 1.0 - smoothstep(Rim0.w * 0.65, Rim0.w, zC);
        rim = RimCol0.rgb * (fresnel * dirMask * distFade * Rim0.y * 0.65);
    }

    if (Flags0.w == 3u) // RimOnly
        return float4(max(rim, 0.0), src.a);

    // Diffuse-like highlight preservation so glowing emissives keep energy while crevices ground crisply
    float luma = dot(src.rgb, float3(0.2126, 0.7152, 0.0722));
    float effectiveAo = lerp(aoVis, 1.0, saturate(luma * 0.35));
    float3 outRgb = src.rgb * effectiveAo + rim;
    return float4(max(outRgb, 0.0), src.a);
}
""";
}
