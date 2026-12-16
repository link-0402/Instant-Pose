namespace InstantPose.Graphics;

/// <summary>
/// Self-contained HLSL Shader Model 5.0 pipeline for native D3D11 screen-space volumetric god rays.
/// Zero ReShade dependency; supports DLSS sub-rectangle depth scaling and reversed-Z FFXIV depth buffers.
/// </summary>
internal static class GodRayShaderSource
{
    public const string Hlsl = """
cbuffer GodRayConstants : register(b0)
{
    float4 Source0; // LightPosX, LightPosY, SourceRadius, Falloff
    float4 Ray0;    // Density, Decay, Weight, EffectiveIntensity
    float4 Color0;  // TintR, TintG, TintB, CoreGradient
    float4 Thresh0; // Threshold, Softness, SkyDepth, DepthSoftness
    float4 Depth0;  // ForegroundOcclusion, OcclusionRange, BilateralSharpness, LightDepthLinear
    float4 Dir0;    // RayDirX, RayDirY, DepthScaleX, DepthScaleY
    float4 View0;   // NearPlane, AspectRatio, InvWidth, InvHeight
    uint4  Flags0;  // Samples, DebugView, Flags, Reserved
};

Texture2D<float4> ColorTex : register(t0);
Texture2D<float>  DepthTex : register(t1);
Texture2D<float4> RaysTex  : register(t2);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_DIRECTIONAL  = 1u << 0;
static const uint FLAG_USE_JITTER   = 1u << 1;
static const uint FLAG_SCREEN_BLEND = 1u << 2;
static const uint FLAG_USE_DEPTH    = 1u << 3;
static const uint FLAG_HAS_DEPTH    = 1u << 4;
static const uint FLAG_HAS_3D_DEPTH = 1u << 5;
static const uint FLAG_REVERSED_Z   = 1u << 6;
static const uint FLAG_LINEAR_INPUT = 1u << 7;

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

float3 ToLinear(float3 srgb)
{
    float3 c = max(srgb, 0.0);
    return pow(c, 2.2);
}

float3 ToSRGB(float3 lin)
{
    float3 c = max(lin, 0.0);
    return pow(c, 1.0 / 2.2);
}

float3 SanitizeColor(float3 c)
{
    return clamp(isnan(c) || isinf(c) ? 0.0 : c, 0.0, 64.0);
}

float IGN(float2 pixelPos)
{
    return frac(52.9829189 * frac(dot(pixelPos, float2(0.06711056, 0.00583715))));
}

float SampleLinearDepth(float2 uv)
{
    if ((Flags0.z & FLAG_HAS_DEPTH) == 0u)
        return 1.0;

    uint dw = 1u, dh = 1u;
    DepthTex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 maxUv = max(Dir0.zw - halfTexel, halfTexel);
    float2 sampleUv = clamp(uv * Dir0.zw, halfTexel, maxUv);
    float raw = DepthTex.SampleLevel(PointClamp, sampleUv, 0).x;

    if ((Flags0.z & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-5)
            return 1.0;
        float z = View0.x / raw;
        return saturate(z / 1000.0);
    }

    return saturate(raw);
}

float2 AspectDelta(float2 uv, float2 lightPos)
{
    float2 d = uv - lightPos;
    d.x *= View0.y;
    return d;
}

float2 ComputeRayVector(float2 uv)
{
    if ((Flags0.z & FLAG_DIRECTIONAL) != 0u)
        return Dir0.xy * Ray0.x * 0.65;
    return (Source0.xy - uv) * Ray0.x;
}

float4 PS_BrightPass(VSOut i) : SV_Target
{
    bool hasDepth   = (Flags0.z & FLAG_HAS_DEPTH) != 0u;
    bool useDepth   = (Flags0.z & FLAG_USE_DEPTH) != 0u;
    bool has3DDepth = (Flags0.z & FLAG_HAS_3D_DEPTH) != 0u;
    bool isDir      = (Flags0.z & FLAG_DIRECTIONAL) != 0u;

    float2 off = 0.5 * View0.zw;
    float2 taps[4] =
    {
        i.Uv + float2(-off.x, -off.y),
        i.Uv + float2( off.x, -off.y),
        i.Uv + float2(-off.x,  off.y),
        i.Uv + float2( off.x,  off.y),
    };

    float3 sum = 0.0;
    bool isLinearIn = (Flags0.z & FLAG_LINEAR_INPUT) != 0u;

    [unroll]
    for (int k = 0; k < 4; ++k)
    {
        float2 tuv = saturate(taps[k]);
        float3 sampled = max(ColorTex.SampleLevel(LinearClamp, tuv, 0).rgb, 0.0);
        float3 colLin = isLinearIn ? sampled : ToLinear(saturate(sampled));
        float3 colSrgb = isLinearIn ? saturate(ToSRGB(sampled)) : saturate(sampled);
        float srgbLuma = dot(colSrgb, float3(0.2126, 0.7152, 0.0722));
        float srgbPeak = max(colSrgb.r, max(colSrgb.g, colSrgb.b));
        float lum = lerp(srgbLuma, srgbPeak, 0.35);
        float knee = smoothstep(max(0.0, Thresh0.x - Thresh0.y), Thresh0.x + Thresh0.y, lum);

        float depthMask = 1.0;
        if (hasDepth)
        {
            float linDepth = SampleLinearDepth(tuv);
            if (has3DDepth)
            {
                depthMask = smoothstep(Depth0.w - 0.002, Depth0.w + 0.001, linDepth);
            }
            else if (useDepth)
            {
                depthMask = smoothstep(Thresh0.z - Thresh0.w, Thresh0.z + Thresh0.w, linDepth);
            }
        }

        sum += colLin * knee * depthMask;
    }

    float3 bright = sum * 0.25;

    if (!isDir)
    {
        float dist = length(AspectDelta(i.Uv, Source0.xy));
        float sourceMask = 1.0 - smoothstep(Source0.z * 0.35, Source0.z, dist);
        if (has3DDepth)
        {
            float coreDepthMask = 1.0;
            if (hasDepth)
            {
                float dCenter = SampleLinearDepth(i.Uv);
                coreDepthMask = smoothstep(Depth0.w - 0.002, Depth0.w + 0.0005, dCenter);
            }
            float coreGlow = exp(-dist * dist * 160.0) * 0.55 * coreDepthMask;
            bright += coreGlow;
        }
        bright *= sourceMask;
    }

    return float4(SanitizeColor(bright), 1.0);
}

float4 PS_RadialBlur1(VSOut i) : SV_Target
{
    uint total = clamp(Flags0.x, 16u, 128u);
    uint n1 = clamp(total / 2u, 8u, 64u);
    uint n2 = clamp(total - n1, 8u, 64u);

    float2 rayVec = ComputeRayVector(i.Uv);
    float jitter = (Flags0.z & FLAG_USE_JITTER) != 0u ? IGN(i.Pos.xy) : 0.5;
    float decay = clamp(Ray0.y, 0.80, 0.9995);

    float3 accum = 0.0;
    float invN1 = 1.0 / (float)n1;
    float invSpan = 1.0 / ((float)n1 * (float)n2);

    [loop]
    for (uint s = 0u; s < n1; ++s)
    {
        float t = ((float)s + jitter) * invSpan;
        float2 suv = i.Uv + rayVec * t;
        float oob = step(0.0, suv.x) * step(suv.x, 1.0) * step(0.0, suv.y) * step(suv.y, 1.0);
        float atten = pow(decay, t * 48.0);
        float3 c = ColorTex.SampleLevel(LinearClamp, saturate(suv), 0).rgb;
        accum += c * atten * oob;
    }

    return float4(SanitizeColor(accum * invN1), 1.0);
}

float4 PS_RadialBlur2(VSOut i) : SV_Target
{
    uint total = clamp(Flags0.x, 16u, 128u);
    uint n1 = clamp(total / 2u, 8u, 64u);
    uint n2 = clamp(total - n1, 8u, 64u);

    float2 rayVec = ComputeRayVector(i.Uv);
    float jitter = (Flags0.z & FLAG_USE_JITTER) != 0u ? IGN(i.Pos.xy + float2(17.0, 31.0)) : 0.5;
    float decay = clamp(Ray0.y, 0.80, 0.9995);

    float3 accum = 0.0;
    float invN2 = 1.0 / (float)n2;

    [loop]
    for (uint s = 0u; s < n2; ++s)
    {
        float t = ((float)s + jitter) * invN2;
        float2 suv = i.Uv + rayVec * t;
        float oob = step(0.0, suv.x) * step(suv.x, 1.0) * step(0.0, suv.y) * step(suv.y, 1.0);
        float atten = pow(decay, t * 48.0);
        float3 c = ColorTex.SampleLevel(LinearClamp, saturate(suv), 0).rgb;
        accum += c * atten * oob;
    }

    float dist = (Flags0.z & FLAG_DIRECTIONAL) != 0u
        ? saturate(1.0 - (dot(i.Uv - 0.5, Dir0.xy) + 0.5))
        : length(AspectDelta(i.Uv, Source0.xy));
    float falloff = exp(-dist * Source0.w);

    float3 rays = accum * invN2 * Ray0.z * 4.0 * falloff;
    return float4(SanitizeColor(rays), 1.0);
}

float3 SampleRaysUpsampled(float2 uv, float centerDepth, bool useDepthUp, float bilateralSharpness)
{
    uint rw = 1u, rh = 1u;
    RaysTex.GetDimensions(rw, rh);
    float2 texSize = max(float2(rw, rh), float2(1.0, 1.0));
    float2 invSize = 1.0 / texSize;

    float2 pos = uv * texSize - 0.5;
    float2 baseIdx = floor(pos);
    float2 f = frac(pos);

    float2 uv00 = clamp((baseIdx + float2(0.5, 0.5)) * invSize, 0.5 * invSize, 1.0 - 0.5 * invSize);
    float2 uv10 = clamp((baseIdx + float2(1.5, 0.5)) * invSize, 0.5 * invSize, 1.0 - 0.5 * invSize);
    float2 uv01 = clamp((baseIdx + float2(0.5, 1.5)) * invSize, 0.5 * invSize, 1.0 - 0.5 * invSize);
    float2 uv11 = clamp((baseIdx + float2(1.5, 1.5)) * invSize, 0.5 * invSize, 1.0 - 0.5 * invSize);

    float3 c00 = RaysTex.SampleLevel(PointClamp, uv00, 0).rgb;
    float3 c10 = RaysTex.SampleLevel(PointClamp, uv10, 0).rgb;
    float3 c01 = RaysTex.SampleLevel(PointClamp, uv01, 0).rgb;
    float3 c11 = RaysTex.SampleLevel(PointClamp, uv11, 0).rgb;

    float f00 = (1.0 - f.x) * (1.0 - f.y);
    float f10 = f.x * (1.0 - f.y);
    float f01 = (1.0 - f.x) * f.y;
    float f11 = f.x * f.y;

    if (useDepthUp && bilateralSharpness > 0.01)
    {
        float invD = 1.0 / max(centerDepth, 0.001);
        float d00 = abs(centerDepth - SampleLinearDepth(uv00)) * invD;
        float d10 = abs(centerDepth - SampleLinearDepth(uv10)) * invD;
        float d01 = abs(centerDepth - SampleLinearDepth(uv01)) * invD;
        float d11 = abs(centerDepth - SampleLinearDepth(uv11)) * invD;

        float w00 = f00 * exp(-d00 * bilateralSharpness);
        float w10 = f10 * exp(-d10 * bilateralSharpness);
        float w01 = f01 * exp(-d01 * bilateralSharpness);
        float w11 = f11 * exp(-d11 * bilateralSharpness);

        float wSum = w00 + w10 + w01 + w11;
        if (wSum < 1e-4)
        {
            float3 bestC = c00;
            float bestD = d00;
            if (d10 < bestD) { bestD = d10; bestC = c10; }
            if (d01 < bestD) { bestD = d01; bestC = c01; }
            if (d11 < bestD) { bestC = c11; }
            return bestC;
        }

        return (c00 * w00 + c10 * w10 + c01 * w01 + c11 * w11) / wSum;
    }

    return c00 * f00 + c10 * f10 + c01 * f01 + c11 * f11;
}

float4 PS_Combine(VSOut i) : SV_Target
{
    float4 baseSample = ColorTex.SampleLevel(PointClamp, i.Uv, 0);
    float3 baseColor = baseSample.rgb;

    bool isLinearIn = (Flags0.z & FLAG_LINEAR_INPUT) != 0u;
    uint debugView = Flags0.y;
    float effIntensity = Ray0.w;
    if (debugView == 0u && effIntensity <= 1e-4)
        return isLinearIn ? float4(max(baseColor, 0.0), baseSample.a) : baseSample;

    if (debugView == 1u)
    {
        float3 brightMask = SanitizeColor(RaysTex.SampleLevel(LinearClamp, i.Uv, 0).rgb);
        return isLinearIn ? float4(brightMask, baseSample.a) : float4(saturate(ToSRGB(brightMask)), baseSample.a);
    }

    bool hasDepth   = (Flags0.z & FLAG_HAS_DEPTH) != 0u;
    bool useDepth   = (Flags0.z & FLAG_USE_DEPTH) != 0u;
    bool has3DDepth = (Flags0.z & FLAG_HAS_3D_DEPTH) != 0u;
    bool useDepthUp = hasDepth && (useDepth || has3DDepth);
    float centerDepth = useDepthUp ? SampleLinearDepth(i.Uv) : 1.0;

    float dist = (Flags0.z & FLAG_DIRECTIONAL) != 0u
        ? saturate(1.0 - (dot(i.Uv - 0.5, Dir0.xy) + 0.5))
        : length(AspectDelta(i.Uv, Source0.xy));
    float3 tint = ToLinear(Color0.rgb);
    float3 gradTint = lerp(float3(1.0, 1.0, 1.0), tint, lerp(1.0, saturate(dist * 1.5), Color0.w));

    float3 rays = SanitizeColor(SampleRaysUpsampled(i.Uv, centerDepth, useDepthUp, Depth0.z) * gradTint * effIntensity);

    float fgOcclusion = Depth0.x;
    if (fgOcclusion > 0.0 && hasDepth)
    {
        if (has3DDepth)
        {
            float margin = max(Depth0.w * 0.12, 0.002);
            float fgMask = smoothstep(Depth0.w - margin, Depth0.w + margin * 0.25, centerDepth);
            rays *= lerp(1.0, fgMask, fgOcclusion);
        }
        else if (useDepth)
        {
            float fgMask = smoothstep(0.0, max(0.001, Depth0.y), centerDepth);
            rays *= lerp(1.0, fgMask, fgOcclusion);
        }
    }

    if (debugView == 2u)
        return isLinearIn ? float4(rays, baseSample.a) : float4(saturate(ToSRGB(rays)), baseSample.a);

    float3 workColor = isLinearIn ? max(baseColor, 0.0) : ToLinear(baseColor);
    float3 result;
    if ((Flags0.z & FLAG_SCREEN_BLEND) != 0u)
    {
        float3 softRays = 1.0 - exp(-max(rays, 0.0));
        float3 hdrHeadroom = max(workColor - 1.0, 0.0);
        result = (1.0 - (1.0 - saturate(workColor)) * (1.0 - softRays)) + hdrHeadroom;
    }
    else
    {
        result = workColor + rays;
    }

    return isLinearIn ? float4(max(result, 0.0), baseSample.a) : float4(saturate(ToSRGB(result)), baseSample.a);
}
""";
}
