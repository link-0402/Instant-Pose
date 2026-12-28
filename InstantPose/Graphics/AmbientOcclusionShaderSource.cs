namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 contact shadows (Order 110): screen-space ambient occlusion with a visibility bitmask per slice
/// (after Therrien et al. 2023, "Screen Space Indirect Lighting with Visibility Bitmask", and the slice set-up of GTAO,
/// Jimenez et al. 2016), denoised by three edge-aware a-trous passes, accumulated over frames while the camera holds still,
/// and composited with a coloured multi-bounce at output resolution (or, in the mid-frame prototype, written into the game's
/// own AO texture by <c>PS_AoToGame</c>).
/// <para>
/// The AO targets carry a guide next to the visibility: <c>(visibility, linear z, view normal x, view normal y)</c>, with z 0
/// where nothing was drawn (sky). Every uv is an output-frame uv; depth and G-Buffer reads map it into their active sub-rect
/// (DLSS renders into the top-left part of larger targets).
/// </para>
/// </summary>
internal static class AmbientOcclusionShaderSource
{
    public const string Hlsl = """
// Written for Instant Pose from the papers, no code taken from their sample implementations:
//   Jimenez, Wu, Pesce, Jarabo 2016, "Practical Real-Time Strategies for Accurate Indirect Occlusion" (GTAO: slices
//   around the view vector, projected normal, cosine-weighted slice integral, and the multi-bounce fit);
//   Therrien, Levesque, Gilet 2023, "Screen Space Indirect Lighting with Visibility Bitmask" (sector bitmask, thickness).
cbuffer AoConstants : register(b0)
{
    float4 Out0;    // OutW, OutH, InvOutW, InvOutH
    float4 Size0;   // AoW, AoH, InvAoW, InvAoH
    float4 Proj0;   // DepthScale.xy, InvProjX, InvProjY
    float4 Plane0;  // NearPlane, FarPlane, ProjM11, ProjM22
    float4 Ao0;     // Strength, RadiusMeters, ThicknessMeters, HairAmount
    float4 Ao1;     // FadeStartMeters, FadeEndMeters, ProtectHighlights, ColoredBounce
    uint4  Flags0;  // Slices, Steps, Flags, DebugView
    float4 BasisR;  // CamRight.xyz, GBufScaleX
    float4 BasisU;  // CamUp.xyz, GBufScaleY
    float4 BasisF;  // CamForward.xyz, HairGBufScaleX
    float4 Temp0;   // NoiseIndex, TemporalBlend, HistoryValid, HairGBufScaleY
};

Texture2D<float>  DepthTex      : register(t0); // depth with hair: what the camera sees, and the occluders
Texture2D<float>  SolidDepthTex : register(t1); // depth without hair (the same texture when the game gives none)
Texture2D<float4> GBufNormalTex : register(t2); // RT0: world normal * 0.5 + 0.5, cleared to 0 on the sky
Texture2D<float4> HairNormalTex : register(t3);
Texture2D<float4> AoTex         : register(t4);
Texture2D<float4> HistoryTex    : register(t5);
Texture2D<float4> InputTex      : register(t6);
Texture2D<float4> AlbedoTex     : register(t7); // RT2: albedo
Texture2D<float4> HairAlbedoTex : register(t8); // hair capture's RT2: cleared to 127 grey, a = 1 where hair was drawn
Texture2D<float4> RawAoTex      : register(t9); // the main pass's AO before the a-trous passes (temporal pass only)

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z       = 1u << 0;
static const uint FLAG_HAS_DEPTH        = 1u << 1;
static const uint FLAG_IS_ORTHO         = 1u << 2;
static const uint FLAG_HALF_RES         = 1u << 3;
static const uint FLAG_USE_GBUF_NORMALS = 1u << 4;
static const uint FLAG_USE_HAIR_GBUF    = 1u << 5;
static const uint FLAG_HAS_SOLID_DEPTH  = 1u << 6;
static const uint FLAG_HAS_ALBEDO       = 1u << 7;
static const uint FLAG_HAS_HAIR_ALBEDO  = 1u << 8;

static const uint VIEW_AO        = 2u;
static const uint VIEW_APPLIED   = 4u;
static const uint VIEW_MASKS     = 5u;
static const uint VIEW_AO_NORMAL = 6u;

static const float PI = 3.14159265;
static const float HALF_PI = 1.57079633;

// RT2 stores albedo with a gamma of about 2 (measured in game, fit slope 1.95).
static const float ALBEDO_GAMMA = 2.0;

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

bool HasFlag(uint f)
{
    return (Flags0.z & f) != 0u;
}

float2 DepthSize(Texture2D<float> tex)
{
    uint w = 1u, h = 1u;
    tex.GetDimensions(w, h);
    return max(float2(w, h), float2(1.0, 1.0));
}

float RawDepthAt(Texture2D<float> tex, float2 uv)
{
    float2 halfTexel = 0.5 / DepthSize(tex);
    float2 dUv = clamp(uv * Proj0.xy, halfTexel, max(Proj0.xy - halfTexel, halfTexel));
    return tex.SampleLevel(PointClamp, dUv, 0).x;
}

// The game clears depth to exactly 0 (reversed Z) where nothing was drawn.
bool IsSky(float raw)
{
    return HasFlag(FLAG_REVERSED_Z) ? raw <= 1e-7 : raw >= 0.9999999;
}

float LinearZ(float raw)
{
    if (HasFlag(FLAG_REVERSED_Z))
        return raw <= 1e-7 ? Plane0.y : clamp(Plane0.x / raw, Plane0.x, Plane0.y);
    float z = saturate(raw);
    return clamp((Plane0.x * Plane0.y) / max(Plane0.y - z * (Plane0.y - Plane0.x), 1e-5), Plane0.x, Plane0.y);
}

// The centre of the depth texel an output uv falls in, so a sample's position matches the depth it reads.
float2 SnapUv(float2 uv, float2 depthSize)
{
    float2 active = max(depthSize * Proj0.xy, float2(1.0, 1.0));
    float2 t = clamp(floor(uv * active), 0.0, ceil(active) - 1.0);
    return (t + 0.5) / active;
}

float3 ViewPosAt(float2 uv, float z)
{
    float2 ndc = float2(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0);
    if (HasFlag(FLAG_IS_ORTHO))
        return float3(ndc.x * Proj0.z, ndc.y * Proj0.w, -z);
    return float3(ndc.x * Proj0.z * z, ndc.y * Proj0.w * z, -z);
}

float3 ViewVector(float3 p)
{
    return HasFlag(FLAG_IS_ORTHO) ? float3(0.0, 0.0, 1.0) : normalize(-p);
}

float3 WorldToViewNormal(float3 nW)
{
    float3 nV = float3(dot(nW, BasisR.xyz), dot(nW, BasisU.xyz), -dot(nW, BasisF.xyz));
    float len2 = dot(nV, nV);
    return len2 > 1e-6 ? nV * rsqrt(len2) : float3(0.0, 0.0, 1.0);
}

// A G-Buffer normal in view space; false where nothing was written (the sky clears RT0 to 0) or the texel holds no normal.
bool ReadGBufNormal(Texture2D<float4> tex, float2 uv, float2 scale, out float3 nV)
{
    nV = float3(0.0, 0.0, 1.0);
    uint w = 1u, h = 1u;
    tex.GetDimensions(w, h);
    float2 halfTexel = 0.5 / max(float2(w, h), float2(1.0, 1.0));
    float2 s = max(scale, float2(0.05, 0.05));
    float2 gUv = clamp(uv * s, halfTexel, max(s - halfTexel, halfTexel));
    float3 enc = tex.SampleLevel(PointClamp, gUv, 0).rgb;
    if (dot(enc, enc) < 1e-4)
        return false;
    float3 nW = enc * 2.0 - 1.0;
    float len2 = dot(nW, nW);
    if (len2 < 0.25)
        return false;
    nV = WorldToViewNormal(nW * rsqrt(len2));
    return true;
}

// Depth with dithered hair read as one layer: the game draws hair as a dither pattern whose holes show what is behind it,
// so a texel takes the nearest of itself and its four neighbours.
float FrontRawAt(float2 uv, float2 stepUv)
{
    float c = RawDepthAt(DepthTex, uv);
    float l = RawDepthAt(DepthTex, uv - float2(stepUv.x, 0.0));
    float r = RawDepthAt(DepthTex, uv + float2(stepUv.x, 0.0));
    float u = RawDepthAt(DepthTex, uv - float2(0.0, stepUv.y));
    float d = RawDepthAt(DepthTex, uv + float2(0.0, stepUv.y));
    return HasFlag(FLAG_REVERSED_Z) ? max(max(c, max(l, r)), max(u, d)) : min(min(c, min(l, r)), min(u, d));
}

// 1 where hair is drawn in front of the body or the scene, 0 elsewhere.
float HairMask(float2 uv, float z)
{
    if (!HasFlag(FLAG_HAS_SOLID_DEPTH))
        return 0.0;
    float rawSolid = RawDepthAt(SolidDepthTex, uv);
    float zSolid = IsSky(rawSolid) ? Plane0.y : LinearZ(rawSolid);
    return smoothstep(0.002 + 0.002 * z, 0.006 + 0.004 * z, zSolid - z);
}

// A depth tap for a normal; on the hair layer a texel without hair (a hole in the dither, or past the hair's edge) takes
// the nearest of its neighbours instead.
float NormalTapRaw(float2 uv, float2 stepUv, bool hairLayer)
{
    float r = RawDepthAt(DepthTex, uv);
    if (hairLayer && (IsSky(r) || HairMask(uv, LinearZ(r)) < 0.5))
        r = FrontRawAt(uv, stepUv);
    return r;
}

// The surface normal from depth alone (from the hair layer's depth when front is set). Raw depth is linear in screen
// space across a plane, so on each axis the side whose next two texels continue the line through the centre lies on the
// centre's surface; that side is used, which keeps silhouettes and creases from bending the normal.
float3 DepthNormal(float2 uv, float3 pC, float rawC, float2 stepUv, bool front)
{
    float2 ox = float2(stepUv.x, 0.0);
    float2 oy = float2(0.0, stepUv.y);
    float rL1 = NormalTapRaw(uv - ox, stepUv, front);
    float rL2 = NormalTapRaw(uv - 2.0 * ox, stepUv, front);
    float rR1 = NormalTapRaw(uv + ox, stepUv, front);
    float rR2 = NormalTapRaw(uv + 2.0 * ox, stepUv, front);
    float rU1 = NormalTapRaw(uv - oy, stepUv, front);
    float rU2 = NormalTapRaw(uv - 2.0 * oy, stepUv, front);
    float rD1 = NormalTapRaw(uv + oy, stepUv, front);
    float rD2 = NormalTapRaw(uv + 2.0 * oy, stepUv, front);
    bool useR = abs(2.0 * rR1 - rR2 - rawC) < abs(2.0 * rL1 - rL2 - rawC);
    bool useU = abs(2.0 * rU1 - rU2 - rawC) < abs(2.0 * rD1 - rD2 - rawC);
    float3 dx = useR ? ViewPosAt(uv + ox, LinearZ(rR1)) - pC : pC - ViewPosAt(uv - ox, LinearZ(rL1));
    float3 dy = useU ? ViewPosAt(uv - oy, LinearZ(rU1)) - pC : pC - ViewPosAt(uv + oy, LinearZ(rD1));
    float3 n = cross(dx, dy);
    float len2 = dot(n, n);
    // Squared area shrinks with the fourth power of the texel width. A fixed cutoff flips valid close-up
    // normals to face the camera in patches, so only fall back when the cross product vanishes.
    return len2 > 0.0 ? n * rsqrt(len2) : float3(0.0, 0.0, 1.0);
}

// A texel showing through dithered hair: no hair of its own, but hair in front of it on at least three of its four sides.
// It is given the hair's depth (the nearest of those sides) so the hair reads as one surface, not a speckle of hair and
// holes.
bool HairHole(float2 uv, float z, float2 stepUv, out float zHair)
{
    zHair = z;
    if (!HasFlag(FLAG_HAS_SOLID_DEPTH))
        return false;
    uint count = 0u;
    [unroll]
    for (uint k = 0u; k < 4u; k++)
    {
        float2 o = k < 2u ? float2(k == 0u ? stepUv.x : -stepUv.x, 0.0) : float2(0.0, k == 2u ? stepUv.y : -stepUv.y);
        float r = RawDepthAt(DepthTex, uv + o);
        if (IsSky(r))
            continue;
        float zN = LinearZ(r);
        if (zN < z && HairMask(uv + o, zN) > 0.5)
        {
            count++;
            zHair = min(zHair, zN);
        }
    }
    return count >= 3u;
}

// The normal the AO uses: the G-Buffer's (hair's own where hair is in front) where it agrees with the surface the depth
// describes, the depth normal where it doesn't. Strong normal maps tilt the G-Buffer normal far from the surface, and a
// tilted normal shadows its own flat ground. On hair the depth normal comes from the hair layer: across a dither pattern
// the texel-to-texel depth steps between strands and holes. nD is the depth normal, facing the viewer.
float3 ReceiverNormal(float2 uv, float3 p, float raw, float3 V, bool hair, float2 stepUv, out float3 nD)
{
    nD = DepthNormal(uv, p, hair ? NormalTapRaw(uv, stepUv, true) : raw, stepUv, hair);
    if (dot(nD, V) < 0.0)
        nD = -nD;

    float3 nG = nD;
    bool has = false;
    if (hair)
    {
        if (HasFlag(FLAG_USE_HAIR_GBUF))
            has = ReadGBufNormal(HairNormalTex, uv, float2(BasisF.w, Temp0.w), nG);
    }
    else if (HasFlag(FLAG_USE_GBUF_NORMALS))
    {
        has = ReadGBufNormal(GBufNormalTex, uv, float2(BasisR.w, BasisU.w), nG);
    }
    if (!has || dot(nG, V) <= 0.02)
        return nD;

    // Within ~15 degrees (smooth shading over facets) the G-Buffer normal wins; past ~35 degrees (normal-map detail) the
    // depth normal does.
    float agree = smoothstep(0.80, 0.97, dot(nG, nD));
    return normalize(lerp(nD, nG, agree));
}

float3 GuideNormal(float4 g)
{
    return float3(g.z, g.w, sqrt(saturate(1.0 - dot(g.zw, g.zw))));
}

float IGN(float2 p)
{
    return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));
}

// Bits [round(a*32), round(b*32)) of the 32 sectors of a slice; rounding keeps grazing samples on a flat surface from
// setting a sector.
uint SectorBits(float a, float b)
{
    uint first = (uint)round(saturate(a) * 32.0);
    uint last = (uint)round(saturate(b) * 32.0);
    if (last <= first)
        return 0u;
    uint count = last - first;
    uint bits = count >= 32u ? 0xFFFFFFFFu : ((1u << count) - 1u);
    return bits << first;
}

// Cumulative cosine-weighted measure of a slice from the view vector to the signed angle h, for the projected normal at
// angle g: the integral of cos(t - g) |sin t| dt (GTAO's slice integral; |sin t| because the slices all meet at the view
// vector). Rises monotonically over [g - pi/2, g + pi/2].
float SliceMeasure(float h, float g, float cosG, float sinG)
{
    float a = 0.25 * (-cos(2.0 * h - g) + cosG + 2.0 * h * sinG);
    return h >= 0.0 ? a : -a;
}

// Main pass at AO resolution. Each slice is the plane through the view vector and a screen direction; samples march out
// on both sides with quadratic spacing. A sample's depth is taken as a slab of the given thickness behind its front face,
// and the sectors between the angles of the front and the back of the slab are marked occluded. The 32 sectors split the
// slice's cosine-weighted measure evenly, and slices are weighted by their whole measure, so the result is the
// cosine-weighted visibility of the hemisphere (0.5 at a 90 degree crease, 1 on open ground).
float4 PS_AoMain(VSOut i) : SV_Target
{
    if (!HasFlag(FLAG_HAS_DEPTH))
        return float4(1.0, 0.0, 0.0, 0.0);

    float2 depthSize = DepthSize(DepthTex);
    float2 uv = SnapUv(i.Uv, depthSize);
    float raw = RawDepthAt(DepthTex, uv);
    if (IsSky(raw))
        return float4(1.0, 0.0, 0.0, 0.0);
    float z = LinearZ(raw);
    if (z >= Plane0.y * 0.999)
        return float4(1.0, 0.0, 0.0, 0.0);

    float2 stepUv = 1.0 / max(depthSize * Proj0.xy, float2(1.0, 1.0));
    bool hair = HairMask(uv, z) > 0.5;
    float zHair;
    if (!hair && HairHole(uv, z, stepUv, zHair))
    {
        hair = true;
        z = zHair;
    }
    float3 p = ViewPosAt(uv, z);
    float3 V = ViewVector(p);
    float3 nGeo;
    float3 n = ReceiverNormal(uv, p, raw, V, hair, stepUv, nGeo);

    // Radius in AO pixels: clamped so close-ups don't sample across the screen and distant ground still gets a few
    // pixels, and faded out where the true radius covers too few pixels to say anything.
    float radiusPx = Ao0.y * Plane0.z * 0.5 * Size0.x / (HasFlag(FLAG_IS_ORTHO) ? 1.0 : z);
    float pxFade = smoothstep(2.0, 8.0, radiusPx);
    if (pxFade <= 0.0)
        return float4(1.0, z, n.x, n.y);
    float radiusPxC = clamp(radiusPx, 4.0, 0.25 * Size0.x);
    float radiusM = Ao0.y * radiusPxC / radiusPx;
    float thickness = Ao0.z;
    // Half a depth texel at this distance: how far a sample on the receiver's own surface can stray from its tangent plane.
    float texelM = Proj0.z * stepUv.x * (HasFlag(FLAG_IS_ORTHO) ? 2.0 : 2.0 * z);
    float planeTol = 0.5 * texelM;

    uint slices = clamp(Flags0.x, 1u, 4u);
    uint steps = clamp(Flags0.y, 2u, 12u);
    float noiseSlice = frac(IGN(i.Pos.xy) + 0.61803399 * Temp0.x);
    float noiseStep = frac(IGN(i.Pos.yx + float2(17.0, 31.0)) + 0.75487767 * Temp0.x);

    float visSum = 0.0;
    float weightSum = 0.0;
    [loop]
    for (uint s = 0u; s < slices; s++)
    {
        float phi = (s + noiseSlice) * (PI / slices);
        float2 dir = float2(cos(phi), sin(phi));
        float3 d3 = float3(dir, 0.0);
        float3 side3 = d3 - V * dot(d3, V);
        float sideLen = length(side3);
        if (sideLen < 1e-5)
            continue;
        side3 /= sideLen;
        float3 axis = cross(side3, V);
        float3 pn = n - axis * dot(n, axis);
        float pnLen = length(pn);
        if (pnLen < 1e-4)
            continue;
        // Signed angle of the projected normal from the view vector, positive toward the slice's + side.
        float nAngle = (dot(side3, pn) >= 0.0 ? 1.0 : -1.0) * acos(saturate(dot(pn, V) / pnLen));
        float cosN = cos(nAngle);
        float sinN = sin(nAngle);
        float lowH = nAngle - HALF_PI;
        float highH = nAngle + HALF_PI;
        float lowM = SliceMeasure(lowH, nAngle, cosN, sinN);
        float sliceTotal = max(SliceMeasure(highH, nAngle, cosN, sinN) - lowM, 1e-5);

        uint mask = 0u;
        [unroll]
        for (uint sd = 0u; sd < 2u; sd++)
        {
            float sgn = sd == 0u ? 1.0 : -1.0;
            float2 stepDir = float2(dir.x, -dir.y) * (sgn * Size0.zw);
            [loop]
            for (uint j = 0u; j < steps; j++)
            {
                float t = (j + noiseStep) / steps;
                float offPx = 1.0 + t * t * (radiusPxC - 1.0);
                float2 sUv = uv + stepDir * offPx;
                if (any(sUv < 0.0) || any(sUv > 1.0))
                    break;
                sUv = SnapUv(sUv, depthSize);
                float sRaw = RawDepthAt(DepthTex, sUv);
                if (IsSky(sRaw))
                    continue;
                float3 delta = ViewPosAt(sUv, LinearZ(sRaw)) - p;
                float dist = length(delta);
                if (dist < 1e-5 || dist > radiusM)
                    continue;
                // Only what rises above the receiver's own tangent plane, taken from depth rather than from the normal-
                // mapped shading normal, can occlude it (with about 3 degrees to spare): a convex surface never shadows
                // itself, however its normal map tilts the hemisphere.
                if (dot(delta, nGeo) <= planeTol + 0.05 * dist)
                    continue;
                float3 deltaBack = delta - V * thickness;
                float hFront = sgn * acos(clamp(dot(delta, V) / dist, -1.0, 1.0));
                float hBack = sgn * acos(clamp(dot(normalize(deltaBack), V), -1.0, 1.0));
                float xFront = (SliceMeasure(clamp(hFront, lowH, highH), nAngle, cosN, sinN) - lowM) / sliceTotal;
                float xBack = (SliceMeasure(clamp(hBack, lowH, highH), nAngle, cosN, sinN) - lowM) / sliceTotal;
                mask |= SectorBits(min(xFront, xBack), max(xFront, xBack));
            }
        }

        float sliceWeight = pnLen * sliceTotal;
        visSum += sliceWeight * (1.0 - countbits(mask) / 32.0);
        weightSum += sliceWeight;
    }

    float vis = weightSum > 1e-4 ? visSum / weightSum : 1.0;
    return float4(lerp(1.0, vis, pxFade), z, n.x, n.y);
}

// Edge-aware a-trous step: a 3x3 B-spline kernel spread by stepPx, weighted by distance to the centre's tangent plane and
// by normal agreement, so the blur stays on one surface.
float4 Atrous(float2 uv, float stepPx)
{
    float4 c = AoTex.SampleLevel(PointClamp, uv, 0);
    if (c.y <= 0.0)
        return c;
    float3 nC = GuideNormal(c);
    float3 pC = ViewPosAt(uv, c.y);
    float planeTol = 0.01 * c.y + 0.004;
    float sum = 0.0;
    float wSum = 0.0;
    [unroll]
    for (int y = -1; y <= 1; y++)
    {
        [unroll]
        for (int x = -1; x <= 1; x++)
        {
            float2 tUv = uv + float2(x, y) * (stepPx * Size0.zw);
            float4 t = AoTex.SampleLevel(PointClamp, tUv, 0);
            if (t.y <= 0.0)
                continue;
            float k = (x == 0 ? 0.5 : 0.25) * (y == 0 ? 0.5 : 0.25);
            float wPlane = exp(-abs(dot(ViewPosAt(tUv, t.y) - pC, nC)) / planeTol);
            float wNormal = pow(saturate(dot(nC, GuideNormal(t))), 8.0);
            float w = k * wPlane * wNormal;
            sum += t.x * w;
            wSum += w;
        }
    }
    return float4(wSum > 1e-5 ? sum / wSum : c.x, c.yzw);
}

float4 PS_Atrous1(VSOut i) : SV_Target { return Atrous(i.Uv, 1.0); }
float4 PS_Atrous2(VSOut i) : SV_Target { return Atrous(i.Uv, 2.0); }
float4 PS_Atrous4(VSOut i) : SV_Target { return Atrous(i.Uv, 4.0); }

// Accumulation while the camera holds still (no motion vectors: the pass resets the history when the camera moves).
// A pixel whose surface was replaced (a disocclusion: its depth jumped by more than 5%, or by more than 2% to a depth no
// neighbour has) starts over. One whose surface moved under it (an animated actor: the depth or the normal changed a
// little), or whose history the clamp below had to pull in, keeps its history at a lower weight (the frame counts for at
// least 35%), which still steadies the noise without dragging the AO along. The history is clamped to what this frame
// allows around the pixel: the range of the filtered neighbourhood on the same surface (within 2% of its depth), widened
// by the error the filtered frame can still carry (a third of the raw AO's spread there) and, on a still surface, by 0.02.
float4 PS_Temporal(VSOut i) : SV_Target
{
    float4 cur = AoTex.SampleLevel(PointClamp, i.Uv, 0);
    if (Temp0.z < 0.5 || cur.y <= 0.0)
        return cur;
    float4 hist = HistoryTex.SampleLevel(PointClamp, i.Uv, 0);
    float dz = abs(hist.y - cur.y) / cur.y;
    if (hist.y <= 0.0 || dz > 0.05)
        return cur;

    float lo = cur.x;
    float hi = cur.x;
    float zLo = cur.y;
    float zHi = cur.y;
    float m1 = 0.0;
    float m2 = 0.0;
    float count = 0.0;
    float sameTol = 0.02 * cur.y;
    [unroll]
    for (int y = -1; y <= 1; y++)
    {
        [unroll]
        for (int x = -1; x <= 1; x++)
        {
            float2 tUv = i.Uv + float2(x, y) * Size0.zw;
            float4 t = AoTex.SampleLevel(PointClamp, tUv, 0);
            if (t.y > 0.0)
            {
                zLo = min(zLo, t.y);
                zHi = max(zHi, t.y);
            }
            if (t.y > 0.0 && abs(t.y - cur.y) < sameTol)
            {
                lo = min(lo, t.x);
                hi = max(hi, t.x);
            }
            float4 r = RawAoTex.SampleLevel(PointClamp, tUv, 0);
            if (r.y > 0.0 && abs(r.y - cur.y) < sameTol)
            {
                m1 += r.x;
                m2 += r.x * r.x;
                count += 1.0;
            }
        }
    }
    // Past 2% the depth must be one a neighbour has now (a surface sliding under the pixel brings its history's depth
    // along); a depth no neighbour has is a surface that was replaced.
    if (dz > 0.02 && (hist.y < zLo - 0.005 * cur.y || hist.y > zHi + 0.005 * cur.y))
        return cur;

    // Below about 0.2% of depth and 8 degrees of normal (sub-pixel jitter) the surface counts as still.
    float moved = max(saturate((dz - 0.002) / 0.01), saturate((1.0 - dot(GuideNormal(hist), GuideNormal(cur)) - 0.01) / 0.09));

    float mean = count > 0.0 ? m1 / count : cur.x;
    float spread = count > 0.0 ? sqrt(max(m2 / count - mean * mean, 0.0)) : 0.0;
    float margin = lerp(0.02, 0.005, moved) + spread / 3.0;
    float h = clamp(hist.x, lo - margin, hi + margin);
    // A history the clamp had to pull in is out of date (an occluder moved near a still surface): it gives way as fast.
    float clipped = saturate(abs(hist.x - h) / 0.02);
    float blend = lerp(Temp0.y, max(Temp0.y, 0.35), max(moved, clipped));
    return float4(lerp(h, cur.x, blend), cur.yzw);
}

// AO at an output pixel from the four nearest AO texels, weighted by depth and normal so it doesn't bleed across edges.
float UpsampleAo(float2 uv, float z, float3 n)
{
    float2 tc = uv * Size0.xy - 0.5;
    float2 f = frac(tc);
    float2 baseTc = floor(tc);
    float depthTol = 0.02 * z + 0.003;
    float sum = 0.0;
    float wSum = 0.0;
    float bestDz = 1e30;
    float best = 1.0;
    [unroll]
    for (int oy = 0; oy <= 1; oy++)
    {
        [unroll]
        for (int ox = 0; ox <= 1; ox++)
        {
            float2 texel = clamp(baseTc + float2(ox, oy), 0.0, Size0.xy - 1.0);
            float4 t = AoTex.SampleLevel(PointClamp, (texel + 0.5) * Size0.zw, 0);
            if (t.y <= 0.0)
                continue;
            float dz = abs(t.y - z);
            if (dz < bestDz)
            {
                bestDz = dz;
                best = t.x;
            }
            float bw = (ox == 0 ? 1.0 - f.x : f.x) * (oy == 0 ? 1.0 - f.y : f.y);
            float w = (bw + 1e-3) * exp(-dz / depthTol) * pow(saturate(dot(n, GuideNormal(t))), 8.0);
            sum += t.x * w;
            wSum += w;
        }
    }
    return wSum > 1e-5 ? sum / wSum : best;
}

float4 SampleGBuf(Texture2D<float4> tex, float2 uv, float2 scale)
{
    uint w = 1u, h = 1u;
    tex.GetDimensions(w, h);
    float2 halfTexel = 0.5 / max(float2(w, h), float2(1.0, 1.0));
    float2 s = max(scale, float2(0.05, 0.05));
    float2 gUv = clamp(uv * s, halfTexel, max(s - halfTexel, halfTexel));
    return tex.SampleLevel(PointClamp, gUv, 0);
}

// The surface's linear albedo: the hair capture's on hair it covers, the opaque RT2 everywhere else.
float3 AlbedoLinear(float2 uv, bool hair)
{
    float3 enc = SampleGBuf(AlbedoTex, uv, float2(BasisR.w, BasisU.w)).rgb;
    if (hair && HasFlag(FLAG_HAS_HAIR_ALBEDO))
    {
        float4 h = SampleGBuf(HairAlbedoTex, uv, float2(BasisF.w, Temp0.w));
        if (h.a > 0.5)
            enc = h.rgb;
    }
    return pow(saturate(enc), ALBEDO_GAMMA);
}

// Light bouncing between nearby surfaces of a bright albedo lifts their occlusion (Jimenez et al. 2016, multi-bounce fit).
float3 MultiBounce(float v, float3 albedo)
{
    float3 a = 2.0404 * albedo - 0.3324;
    float3 b = -4.7951 * albedo + 0.6417;
    float3 c = 2.7552 * albedo + 0.6903;
    return max(v.xxx, ((v * a + b) * v + c) * v);
}

float Luma(float3 c)
{
    return dot(c, float3(0.2126, 0.7152, 0.0722));
}

float4 PS_AoComposite(VSOut i) : SV_Target
{
    float4 src = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    uint dbg = Flags0.w;
    float raw = RawDepthAt(DepthTex, i.Uv);
    if (!HasFlag(FLAG_HAS_DEPTH) || IsSky(raw))
    {
        if (dbg == VIEW_MASKS)
            return float4(1.0, 1.0, 1.0, src.a);
        if (dbg == VIEW_AO || dbg == VIEW_APPLIED)
            return float4(1.0, 1.0, 1.0, src.a);
        if (dbg == VIEW_AO_NORMAL)
            return float4(0.0, 0.0, 0.0, src.a);
        return src;
    }

    float z = LinearZ(raw);
    float3 p = ViewPosAt(i.Uv, z);
    float3 V = ViewVector(p);
    float2 stepUv = 1.0 / max(DepthSize(DepthTex) * Proj0.xy, float2(1.0, 1.0));
    float hair = HairMask(i.Uv, z);
    float zHair;
    if (hair < 0.5 && HairHole(i.Uv, z, stepUv, zHair))
    {
        hair = 1.0;
        z = zHair;
        p = ViewPosAt(i.Uv, z);
        V = ViewVector(p);
    }
    float3 nGeo;
    float3 n = ReceiverNormal(i.Uv, p, raw, V, hair > 0.5, stepUv, nGeo);
    if (dbg == VIEW_AO_NORMAL)
        return float4(n * 0.5 + 0.5, src.a);

    float vis = pow(max(saturate(UpsampleAo(i.Uv, z, n)), 1e-4), max(Ao0.x, 0.0));
    if (dbg == VIEW_AO)
        return float4(vis, vis, vis, src.a);

    bool hasAlbedo = HasFlag(FLAG_HAS_ALBEDO);
    float3 albedo = hasAlbedo ? AlbedoLinear(i.Uv, hair > 0.5) : float3(0.5, 0.5, 0.5);
    float3 occlusion = Ao1.w > 0.5 && hasAlbedo ? MultiBounce(vis, albedo) : vis.xxx;

    // Highlight protection, a heuristic: AO only darkens ambient light, so a pixel brighter than its albedo is taken to be
    // lit directly (sun, lamps, speculars, emissives) and keeps its light. The frame here is SDR (at most 1), so a light
    // albedo can never be much brighter than itself: lit-ness is read two ways and the larger wins.
    //   exposure: colour / albedo, for dark albedos that have room to read 1.25x to 3x their albedo;
    //   headroom: how far the colour has gone from the albedo towards white, for light ones (white cloth at 0.9 over a
    //   0.81 albedo has used half of the room it had).
    float lumaSrc = Luma(src.rgb);
    float lumaAlb = clamp(Luma(albedo), 0.02, 0.98);
    float exposure = smoothstep(1.25, 3.0, lumaSrc / lumaAlb);
    // Without a G-Buffer the albedo is a guess, and headroom over a guess would protect every light pixel.
    float headroom = hasAlbedo ? smoothstep(0.10, 0.45, (lumaSrc - lumaAlb) / (1.0 - lumaAlb)) : 0.0;
    float protect = Ao1.z * max(exposure, headroom);
    float distFade = 1.0 - smoothstep(Ao1.x, Ao1.y, z);
    float keep = distFade * (1.0 - protect);
    float apply = keep * lerp(1.0, Ao0.w, hair);
    float3 factor = lerp(float3(1.0, 1.0, 1.0), occlusion, apply);

    if (dbg == VIEW_APPLIED)
        return float4(factor, src.a);
    if (dbg == VIEW_MASKS)
        return float4(protect, hair, 1.0 - distFade, src.a);
    return float4(src.rgb * factor, src.a);
}

// Mid-frame (debug prototype): the AO written into the game's half-resolution AO texture before the game's lights and
// composites read it. The game applies R linearly; G and B are unused and get the same; A is masked
// out by the blend state (it darkens all light). The viewport is the texture's part that covers the render sub-rect, so i.Uv
// is a render uv and a texel's centre sits on the centre of its 2x2 render pixels: the bilinear history read averages them.
// A min or depth-aware downsample is a later option (the game upsamples this texture without a depth guide, so an average
// can halo at silhouettes). Strength and distance fade apply as in PS_AoComposite; the coloured bounce and the highlight
// protection don't, as the game already keeps the AO off direct light.
// The texture is the solid layer's AO, and so is DepthTex here (RenderAoToGame). On the sky ours isn't applied and the
// game's value stays. The output is premultiplied by how much of ours applies (a): the Replace
// blend (ONE, INV_SRC_ALPHA) gives lerp(game, vis, a), the Multiply blend (DEST_COLOR, INV_SRC_ALPHA) game * lerp(1, vis, a).
float4 PS_AoToGame(VSOut i) : SV_Target
{
    float raw = RawDepthAt(DepthTex, i.Uv);
    if (!HasFlag(FLAG_HAS_DEPTH) || IsSky(raw))
        return float4(0.0, 0.0, 0.0, 0.0);
    float z = LinearZ(raw);
    float vis = pow(max(saturate(AoTex.SampleLevel(LinearClamp, i.Uv, 0).x), 1e-4), max(Ao0.x, 0.0));
    float apply = 1.0 - smoothstep(Ao1.x, Ao1.y, z);
    return float4(vis * apply, vis * apply, vis * apply, apply);
}
""";
}
