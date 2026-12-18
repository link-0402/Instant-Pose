namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 shader for the Drop Shadow: a world-space subject matte keyed by up to four actor boxes (positions rebuilt from
/// hair-inclusive depth exactly as Height Fog does), a half-res separable Gaussian, and an offset composite drawn only behind the subject.
/// Reads and writes linear <c>RGBA16F</c>; respects DLSS <c>DepthScale</c> sub-rects and reversed-Z FFXIV depth buffers.
/// </summary>
internal static class DropShadowShaderSource
{
    public const string Hlsl = """
cbuffer DropShadowConstants : register(b0)
{
    float4 Screen0;      // ScreenWidth, ScreenHeight, InvWidth, InvHeight
    float4 Depth0;       // DepthScaleX, DepthScaleY, NearPlane, FarPlane
    float4 CamPosOp;     // CamPos.xyz, Opacity
    float4 CamRightInvX; // CamRight.xyz, InvProjX
    float4 CamUpInvY;    // CamUp.xyz, InvProjY
    float4 CamFwdSigma;  // CamForward.xyz, BlurSigma (half-res px)
    float4 Shadow0;      // OffsetUv.xy, BehindBiasMeters, EdgeFeatherMeters
    float4 Color0;       // ColorLin.rgb, FloorFeatherMeters
    float4 BoxMin[4];    // Min.xyz, FloorY
    float4 BoxMax[4];    // Max.xyz, unused
    uint4  Flags0;       // Flags, BoxCount, DebugView, Reserved
    float4 Outline0;     // DilateSigma (half-res px, 0 = no outline), Threshold, Slope, unused
};

Texture2D<float4> InputTex : register(t0);
Texture2D<float>  DepthTex : register(t1);
Texture2D<float2> MatteTex : register(t2);
Texture2D<float2> HalfTex  : register(t3);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z = 1u << 0;
static const uint FLAG_HAS_DEPTH  = 1u << 1;
static const uint FLAG_BEHIND     = 1u << 2;
static const uint FLAG_OUTLINE_COMPOSITE = 1u << 3; // outline, no softness: the composite thresholds the dilated field
static const uint FLAG_OUTLINE_TAPS      = 1u << 4; // outline with softness: the first soft blur thresholds each tap

static const int BlurTaps = 16; // per side: 33 taps over +-3 sigma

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

// Linear view depth in metres at a screen uv, point-sampled at uv * DepthScale inside the sub-rect; false (and the far plane) for sky or no depth.
bool SampleViewDepth(float2 uv, out float viewZ)
{
    viewZ = Depth0.w;
    if ((Flags0.x & FLAG_HAS_DEPTH) == 0u)
        return false;

    uint dw = 1u, dh = 1u;
    DepthTex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 maxUv = max(Depth0.xy - halfTexel, halfTexel);
    float2 sampleUv = clamp(uv * Depth0.xy, halfTexel, maxUv);
    float raw = DepthTex.SampleLevel(PointClamp, sampleUv, 0).x;

    if ((Flags0.x & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-5)
            return false;
        viewZ = clamp(Depth0.z / raw, Depth0.z, Depth0.w);
        return true;
    }

    float z = saturate(raw);
    if (z >= 1.0 - 1e-6)
        return false;
    float denom = max(Depth0.w - z * (Depth0.w - Depth0.z), 1e-5);
    viewZ = clamp((Depth0.z * Depth0.w) / denom, Depth0.z, Depth0.w);
    return true;
}

// World position from screen uv and view depth: Height Fog's camera-basis view ray (HeightFogMath.ReconstructWorldPos).
float3 WorldAt(float2 uv, float viewZ)
{
    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    float3 viewRay = ndc.x * CamRightInvX.w * CamRightInvX.xyz
                   + ndc.y * CamUpInvY.w * CamUpInvY.xyz
                   + CamFwdSigma.xyz;
    return CamPosOp.xyz + viewRay * viewZ;
}

// How much a world point is subject: inside any box (soft signed-distance edge) and above that box's floor (soft cut).
float SubjectCoverage(float3 wp)
{
    float edge = max(Shadow0.w, 1e-4) * 0.5;
    float flr = max(Color0.w, 1e-4) * 0.5;
    uint count = min(Flags0.y, 4u);
    float cov = 0.0;
    for (uint b = 0u; b < count; b++)
    {
        float3 c = (BoxMin[b].xyz + BoxMax[b].xyz) * 0.5;
        float3 e = max((BoxMax[b].xyz - BoxMin[b].xyz) * 0.5, 0.0);
        float3 q = abs(wp - c) - e;
        float sd = length(max(q, 0.0)) + min(max(q.x, max(q.y, q.z)), 0.0);
        float boxCov = 1.0 - smoothstep(-edge, edge, sd);
        float floorCov = smoothstep(BoxMin[b].w - flr, BoxMin[b].w + flr, wp.y);
        cov = max(cov, boxCov * floorCov);
    }
    return cov;
}

// Pass 1 (full-res): R = subject coverage, G = coverage x view depth (premultiplied, so a blur keeps a usable depth after dividing by R).
float2 PS_Matte(VSOut i) : SV_Target
{
    float viewZ;
    if (!SampleViewDepth(i.Uv, viewZ))
        return float2(0.0, 0.0);
    float cov = SubjectCoverage(WorldAt(i.Uv, viewZ));
    return float2(cov, cov * viewZ);
}

// Pass 2 (half-res): one bilinear tap at the half-res pixel centre averages the 2x2 full-res matte texels.
float2 PS_Downsample(VSOut i) : SV_Target
{
    return MatteTex.SampleLevel(LinearClamp, i.Uv, 0);
}

// The outline's threshold of a dilated (blurred) coverage at its 2-sigma contour, with the premultiplied depth following it so G / R stays
// the subject depth.
float2 OutlineRemap(float2 s, float slope)
{
    float r = saturate((s.x - Outline0.y) * slope + 0.5);
    return float2(r, s.y / max(s.x, 1e-4) * r);
}

// Fixed weights over +-3 sigma with the tap step scaled by sigma: at sigma 0 every tap lands on the centre, so it is the identity.
// With remapTaps each tap of the dilated field is thresholded before it is weighed (the outline under a soft blur).
float2 Blur(float2 uv, float2 axis, float sigma, bool remapTaps)
{
    uint w = 1u, h = 1u;
    HalfTex.GetDimensions(w, h);
    float2 texel = axis / max(float2(w, h), float2(1.0, 1.0));
    float stepPx = max(sigma, 0.0) * 3.0 / BlurTaps;
    float2 sum = 0.0;
    float wsum = 0.0;
    [unroll]
    for (int k = -BlurTaps; k <= BlurTaps; k++)
    {
        float t = 3.0 * k / BlurTaps;
        float wgt = exp(-0.5 * t * t);
        float2 s = HalfTex.SampleLevel(LinearClamp, uv + texel * (k * stepPx), 0);
        if (remapTaps)
            s = OutlineRemap(s, Outline0.z);
        sum += s * wgt;
        wsum += wgt;
    }
    return sum / wsum;
}

float2 PS_BlurH(VSOut i) : SV_Target { return Blur(i.Uv, float2(1.0, 0.0), CamFwdSigma.w, (Flags0.x & FLAG_OUTLINE_TAPS) != 0u); }
float2 PS_BlurV(VSOut i) : SV_Target { return Blur(i.Uv, float2(0.0, 1.0), CamFwdSigma.w, false); }

// The outline's dilation (only drawn when it is on): the half-res matte blurred with sigma = width / 2, thresholded later.
float2 PS_DilateH(VSOut i) : SV_Target { return Blur(i.Uv, float2(1.0, 0.0), Outline0.x, false); }
float2 PS_DilateV(VSOut i) : SV_Target { return Blur(i.Uv, float2(0.0, 1.0), Outline0.x, false); }

// Pass 5 (full-res): every pixel written. The subject's own coverage, closed with a max against hair-dither holes and the
// point-sampled depth edge, keeps shadow-coloured speckles and fringes off it. The closing reaches one depth texel: under DLSS a depth
// texel spans 1 / DepthScale output pixels, so the radius is ceil(1 / DepthScale) pixels, 1 to 3.
float4 PS_Composite(VSOut i) : SV_Target
{
    float4 src = InputTex.SampleLevel(PointClamp, i.Uv, 0);

    uint mw = 1u, mh = 1u;
    MatteTex.GetDimensions(mw, mh);
    int2 px = int2(i.Pos.xy);
    int2 hi = int2(max(mw, 1u), max(mh, 1u)) - 1;
    int r = (int)clamp(ceil(1.0 / max(min(Depth0.x, Depth0.y), 1e-3) - 1e-3), 1.0, 3.0);
    float occ = 0.0;
    [loop]
    for (int dy = -r; dy <= r; dy++)
    {
        [loop]
        for (int dx = -r; dx <= r; dx++)
            occ = max(occ, MatteTex.Load(int3(clamp(px + int2(dx, dy), int2(0, 0), hi), 0)).x);
    }
    occ = saturate(occ * 1.5);

    // Sampled (and for a crisp outline thresholded through screen-space derivatives, ~1 px anti-aliased at full res: the SDF-text trick)
    // before any per-pixel branch, so fwidth sees all four pixels of its quad.
    float2 shUv = i.Uv - Shadow0.xy;
    float2 blurred = HalfTex.SampleLevel(LinearClamp, shUv, 0);
    if ((Flags0.x & FLAG_OUTLINE_COMPOSITE) != 0u)
        blurred = OutlineRemap(blurred, 1.0 / max(fwidth(blurred.x), 1e-5));

    if (Flags0.z == 1u) // Matte: the original subject coverage, never the outline
        return float4(occ, occ, occ, src.a);

    if (any(shUv < 0.0) || any(shUv > 1.0))
        return src;
    float sh = saturate(blurred.x);
    if (sh <= 1e-4)
        return src;

    float gate = 1.0;
    if ((Flags0.x & FLAG_BEHIND) != 0u)
    {
        float subjectZ = blurred.y / max(blurred.x, 1e-3);
        float pixelZ;
        SampleViewDepth(i.Uv, pixelZ); // sky keeps the far plane: behind everything, so it receives the shadow
        float behindAt = subjectZ - Shadow0.z;
        gate = smoothstep(behindAt - 0.15, behindAt, pixelZ);
    }

    float amount = saturate(sh * CamPosOp.w * (1.0 - occ) * gate);
    return float4(max(lerp(src.rgb, Color0.rgb, amount), 0.0), src.a);
}
""";
}
