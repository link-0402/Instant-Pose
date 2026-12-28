namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 silhouette rim light (Order 200): edge-preserving DLSS-safe view normals (G-Buffer, hair G-Buffer or
/// depth-reconstructed) and a Fresnel rim on the foreground side of depth edges. The contact shadows live in
/// <see cref="AmbientOcclusionShaderSource"/>.
/// </summary>
internal static class DepthLightingShaderSource
{
    public const string Hlsl = """
cbuffer DepthLightingConstants : register(b0)
{
    float4 Screen0; // Width, Height, InvWidth, InvHeight
    float4 Proj0;   // DepthScale.xy, InvProjX, InvProjY
    float4 Plane0;  // NearPlane, FarPlane, ProjM11, NormalSharpness
    float4 Rim0;    // RimIntensity, RimPower, RimMaxDistance, HairGBufScaleX
    float4 RimCol0; // RimColorLin.rgb, HairGBufScaleY
    float4 RimDir0; // RimDirView.rgb, Reserved
    uint4  Flags0;  // Flags, DebugView, Reserved, Reserved
    float4 BasisR;  // CamRight.xyz, GBufScaleX
    float4 BasisU;  // CamUp.xyz, GBufScaleY
    float4 BasisF;  // CamForward.xyz, Reserved
};

Texture2D<float4> InputTex      : register(t0);
Texture2D<float>  DepthTex      : register(t1);
Texture2D<float4> GBufNormalTex : register(t3);
Texture2D<float4> HairNormalTex : register(t4);
Texture2D<float>  SolidDepthTex : register(t5);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z       = 1u << 0;
static const uint FLAG_HAS_DEPTH        = 1u << 1;
static const uint FLAG_IS_ORTHO         = 1u << 2;
static const uint FLAG_RIM_ENABLED      = 1u << 3;
static const uint FLAG_USE_GBUF_NORMALS = 1u << 4;
static const uint FLAG_USE_HAIR_GBUF    = 1u << 5;
static const uint FLAG_HAS_SOLID_DEPTH  = 1u << 6;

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

float LinearDepth(float raw)
{
    if ((Flags0.x & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-5)
            return Plane0.y;
        return clamp(Plane0.x / raw, Plane0.x, Plane0.y);
    }

    float z = saturate(raw);
    float denom = max(Plane0.y - z * (Plane0.y - Plane0.x), 1e-5);
    return clamp((Plane0.x * Plane0.y) / denom, Plane0.x, Plane0.y);
}

float SampleLinearDepth(Texture2D<float> tex, float2 uv)
{
    if ((Flags0.x & FLAG_HAS_DEPTH) == 0u)
        return Plane0.y;

    uint dw = 1u, dh = 1u;
    tex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 maxUv = max(Proj0.xy - halfTexel, halfTexel);
    float2 sampleUv = clamp(uv * Proj0.xy, halfTexel, maxUv);
    return LinearDepth(tex.SampleLevel(PointClamp, sampleUv, 0).x);
}

float SampleLinearViewZ(float2 uv)
{
    return SampleLinearDepth(DepthTex, uv);
}

float3 ViewPosAt(float2 uv, float linearZ)
{
    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    if ((Flags0.x & FLAG_IS_ORTHO) != 0u)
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

float3 WorldToViewNormal(float3 nW)
{
    float3 nV = float3(dot(nW, BasisR.xyz), dot(nW, BasisU.xyz), -dot(nW, BasisF.xyz));
    float vLen2 = dot(nV, nV);
    return vLen2 > 1e-6 ? nV * rsqrt(vLen2) : float3(0.0, 0.0, 1.0);
}

float3 SampleViewNormal(float2 uv, float zC)
{
    bool hasSolid = false;
    float3 nSolidView = float3(0.0, 0.0, 1.0);
    float zSolid = (Flags0.x & FLAG_HAS_SOLID_DEPTH) != 0u ? SampleLinearDepth(SolidDepthTex, uv) : zC;

    if ((Flags0.x & FLAG_USE_GBUF_NORMALS) != 0u)
    {
        uint gw = 1u, gh = 1u;
        GBufNormalTex.GetDimensions(gw, gh);
        float2 gSize = max(float2(gw, gh), float2(1.0, 1.0));
        float2 gScale = max(float2(BasisR.w, BasisU.w), float2(0.05, 0.05));
        float2 halfTexel = 0.5 / gSize;
        float2 maxGUv = max(gScale - halfTexel, halfTexel);

        float3 nW = 0.0;
        if (gScale.x < 0.99 || gScale.y < 0.99)
        {
            float2 texCoord = uv * gScale * gSize - 0.5;
            float2 f = frac(texCoord);
            float2 baseCoord = floor(texCoord);
            float2 invG = 1.0 / gSize;
            float sharp = max(Plane0.w / max(zSolid, 0.5), 1.0);
            float3 nAccum = 0.0;
            float wAccum = 0.0;
            [unroll]
            for (int oy = 0; oy <= 1; oy++)
            {
                [unroll]
                for (int ox = 0; ox <= 1; ox++)
                {
                    float2 tapUv = clamp((baseCoord + float2(ox, oy) + 0.5) * invG, halfTexel, maxGUv);
                    float3 nwTap = GBufNormalTex.SampleLevel(PointClamp, tapUv, 0).rgb * 2.0 - 1.0;
                    float tapLen2 = dot(nwTap, nwTap);
                    if (tapLen2 > 0.05)
                    {
                        float2 sceneUvTap = tapUv / gScale;
                        float zTap = (Flags0.x & FLAG_HAS_SOLID_DEPTH) != 0u
                            ? SampleLinearDepth(SolidDepthTex, sceneUvTap)
                            : SampleLinearViewZ(sceneUvTap);
                        float bw = (ox == 0 ? (1.0 - f.x) : f.x) * (oy == 0 ? (1.0 - f.y) : f.y);
                        float w = bw * exp(-abs(zTap - zSolid) * sharp);
                        nAccum += (nwTap * rsqrt(tapLen2)) * w;
                        wAccum += w;
                    }
                }
            }
            if (wAccum > 1e-4)
                nW = nAccum / wAccum;
        }

        if (dot(nW, nW) <= 0.05)
        {
            float2 gUv = clamp(uv * gScale, halfTexel, maxGUv);
            nW = GBufNormalTex.SampleLevel(PointClamp, gUv, 0).rgb * 2.0 - 1.0;
        }

        float len2 = dot(nW, nW);
        if (len2 > 0.05)
        {
            nSolidView = WorldToViewNormal(nW * rsqrt(len2));
            hasSolid = true;
        }
    }

    if ((Flags0.x & FLAG_USE_HAIR_GBUF) != 0u)
    {
        uint hw = 1u, hh = 1u;
        HairNormalTex.GetDimensions(hw, hh);
        float2 hSize = max(float2(hw, hh), float2(1.0, 1.0));
        float2 hHalf = 0.5 / hSize;
        float2 hScale = max(float2(Rim0.w, RimCol0.w), float2(0.05, 0.05));
        float2 maxHUv = max(hScale - hHalf, hHalf);
        float2 stepUv = 1.0 / (hSize * hScale);

        float covSum = 0.0;
        float3 hNormSum = 0.0;
        [unroll]
        for (int oy = -1; oy <= 1; oy++)
        {
            [unroll]
            for (int ox = -1; ox <= 1; ox++)
            {
                float kw = (ox == 0 && oy == 0) ? 4.0 : ((ox == 0 || oy == 0) ? 2.0 : 1.0);
                float2 tUv = saturate(uv + float2(ox, oy) * stepUv);
                float tZHair = SampleLinearViewZ(tUv);
                if (tZHair >= Plane0.y * 0.95)
                    continue;
                float tZSolid = (Flags0.x & FLAG_HAS_SOLID_DEPTH) != 0u ? SampleLinearDepth(SolidDepthTex, tUv) : tZHair;
                if (tZHair >= tZSolid - 0.002 && tZSolid < Plane0.y * 0.95)
                    continue;

                float2 hUv = clamp(tUv * hScale, hHalf, maxHUv);
                float4 encH = HairNormalTex.SampleLevel(PointClamp, hUv, 0);
                float3 hW = encH.rgb * 2.0 - 1.0;
                float hLen2 = dot(hW, hW);
                float tCov = saturate((encH.a - 0.008) / 0.992);
                if (hLen2 > 0.02 && tCov > 0.02)
                {
                    float w = kw * tCov;
                    covSum += w;
                    hNormSum += (hW * rsqrt(hLen2)) * w;
                }
            }
        }

        float cov = saturate(covSum / 16.0);
        if (cov > 0.02 && dot(hNormSum, hNormSum) > 1e-6)
        {
            float3 nHairView = WorldToViewNormal(normalize(hNormSum));
            return hasSolid ? normalize(lerp(nSolidView, nHairView, cov)) : nHairView;
        }
    }

    if (hasSolid)
        return nSolidView;

    return ReconstructViewNormal(uv, zC);
}

// Keep the whole 2x2 footprint inside the active DLSS rectangle. Taking its nearest depth
// prevents a hole in the game's dithered hair from counting as open background.
float NearestDepth(float2 uv, float2 texel)
{
    float2 sampleUv = clamp(uv, texel, 1.0 - texel) * Proj0.xy;
    float4 d = DepthTex.GatherRed(PointClamp, sampleUv);
    return LinearDepth((Flags0.x & FLAG_REVERSED_Z) != 0u
        ? max(max(d.x, d.y), max(d.z, d.w))
        : min(min(d.x, d.y), min(d.z, d.w)));
}

float SilhouetteMask(float2 uv, float zC, float3 n)
{
    // Probe along the projected normal over 2 cm, capped for close-ups and at least four depth texels wide.
    bool ortho = (Flags0.x & FLAG_IS_ORTHO) != 0u;
    float viewHeight = 2.0 * abs(Proj0.w) * (ortho ? 1.0 : zC);
    float radiusPx = Screen0.y * min(0.03, 0.02 / viewHeight);
    float2 texel = DepthStepUv();
    float2 dir = float2(n.x, -n.y) * rsqrt(max(dot(n.xy, n.xy), 1e-6));
    float2 radiusUv = dir * max(4.0 * texel, radiusPx * Screen0.zw);

    // Bisect the distance to the edge so a wide rim fades smoothly in close-ups. A hit moves
    // the next pair inward, a miss moves it outward. Ignore small relief such as eyelids.
    float gap = max(0.05, 0.02 * zC);
    float coverage = 0.0;
    float weight = 0.5;
    [unroll]
    for (int k = 0; k < 5; k++)
    {
        float2 offset = radiusUv * (1.0 - coverage - weight);
        float a = NearestDepth(uv + offset, texel);
        float b = NearestDepth(uv - offset, texel);
        // Opposite samples cancel a plane's slope (inverse depth is linear in perspective).
        // Only the foreground side of a break scores positively.
        float drop = ortho ? a + b - 2.0 * zC : zC * (2.0 - zC / a - zC / b);
        coverage += weight * smoothstep(gap, 2.0 * gap, drop);
        weight *= 0.5;
    }
    return smoothstep(0.0, 1.0, coverage);
}

float4 PS_DepthLightCombine(VSOut i) : SV_Target
{
    float4 src = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    float zC = SampleLinearViewZ(i.Uv);
    bool isSky = zC >= Plane0.y * 0.95;

    float3 nC = isSky ? float3(0.0, 0.0, 1.0) : SampleViewNormal(i.Uv, zC);
    if (Flags0.y == 1u) // NormalsOnly
        return float4(nC * 0.5 + 0.5, src.a);

    float3 rim = 0.0;
    if ((Flags0.x & FLAG_RIM_ENABLED) != 0u && !isSky && zC < Rim0.z && Rim0.x > 1e-4)
    {
        float3 pC = ViewPosAt(i.Uv, zC);
        float3 viewDir = normalize(-pC);
        float fresnel = pow(saturate(1.0 - saturate(dot(nC, viewDir))), Rim0.y);
        float3 rimDir = normalize(RimDir0.xyz);
        float dirMask = saturate(0.35 + 0.65 * dot(nC, rimDir));
        float distFade = 1.0 - smoothstep(Rim0.z * 0.65, Rim0.z, zC);
        float strength = fresnel * dirMask * distFade * Rim0.x * 0.65;
        [branch]
        if (strength > 1e-5)
            rim = RimCol0.rgb * (strength * SilhouetteMask(i.Uv, zC, nC));
    }

    if (Flags0.y == 3u) // RimOnly
        return float4(max(rim, 0.0), src.a);

    return float4(max(src.rgb + rim, 0.0), src.a);
}
""";
}
