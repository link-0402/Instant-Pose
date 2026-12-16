namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 5-pass Bokeh Depth of Field shaders (CoC, half-res downsample, separable near CoC dilate,
/// polygonal/anamorphic Vogel gather, and full-res edge-preserving resolve + focus peaking / CoC heatmap).
/// </summary>
internal static class BokehDofShaderSource
{
    public const string Hlsl = """
cbuffer DofConstants : register(b0)
{
    float4 Focus0;  // FocusDistMeters, FocalLengthMm, Aperture, SensorWidthMm
    float4 Blur0;   // MaxBlurPx, NearScale, FarScale, DeadZoneMeters
    float4 Bokeh0;  // HighlightBoost, HighlightThreshold, AnamorphicRatio, BladeCurvature
    float4 Screen0; // ScreenFocusX, ScreenFocusY, DepthScaleX, DepthScaleY
    float4 View0;   // NearPlane, AspectRatio, InvWidth, InvHeight
    float4 Scale0;  // FarPlane, ResScale, CocScale, ReservedF
    uint4  Flags0;  // ApertureBlades, DebugView, Flags, Reserved0
    uint4  Flags1;  // Pad0..3
};

Texture2D<float4> ColorTex   : register(t0);
Texture2D<float>  DepthTex   : register(t1);
Texture2D<float>  CocTex     : register(t2);
Texture2D<float>  NearCocTex : register(t3);
Texture2D<float4> BokehTex   : register(t4);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z   = 1u << 0;
static const uint FLAG_HAS_DEPTH    = 1u << 1;
static const uint FLAG_SCREEN_FOCUS = 1u << 2;

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv  : TEXCOORD0;
};

float SampleDepthMeters(float2 uv)
{
    if ((Flags0.z & FLAG_HAS_DEPTH) == 0u)
        return 1000.0;

    uint dw = 1u, dh = 1u;
    DepthTex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 maxUv = max(Screen0.zw - halfTexel, halfTexel);
    float2 suv = clamp(uv * Screen0.zw, halfTexel, maxUv);
    float raw = DepthTex.SampleLevel(PointClamp, suv, 0).x;

    if ((Flags0.z & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-5)
            return Scale0.x;
        return clamp(View0.x / raw, 0.05, Scale0.x);
    }

    return lerp(View0.x, Scale0.x, saturate(raw));
}

float ResolveFocusMeters()
{
    if ((Flags0.z & FLAG_SCREEN_FOCUS) != 0u)
        return clamp(SampleDepthMeters(Screen0.xy), 0.10, Scale0.x);
    return max(0.10, Focus0.x);
}

float SignedCoCPx(float depthMeters, float focusMeters)
{
    float maxBlur = Blur0.x;
    if (maxBlur <= 0.0)
        return 0.0;

    float delta = depthMeters - focusMeters;
    float absDelta = abs(delta);
    float dz = Blur0.w;
    if (absDelta <= dz)
        return 0.0;

    float effDepth = delta > 0.0
        ? focusMeters + (absDelta - dz)
        : max(0.05, focusMeters - (absDelta - dz));

    float focalM = Focus0.y * 0.001;
    float pupilM = focalM / max(0.5, Focus0.z);
    float denom = effDepth * max(0.02, focusMeters - focalM);
    float cocMm = (pupilM * focalM * (effDepth - focusMeters) / denom) * 1000.0;
    float scale = delta < 0.0 ? Blur0.y : Blur0.z;
    float cocPx = cocMm * Scale0.y * Scale0.z * scale;
    return clamp(cocPx, -maxBlur, maxBlur);
}

float PS_CoC(VSOut i) : SV_Target
{
    float d = SampleDepthMeters(i.Uv);
    float f = ResolveFocusMeters();
    return SignedCoCPx(d, f);
}

struct HalfOut
{
    float4 ColorCoc : SV_Target0;
    float  NearCoc  : SV_Target1;
};

HalfOut PS_HalfDownsample(VSOut i)
{
    HalfOut o;
    float2 off = 0.5 * View0.zw;
    float2 uv0 = saturate(i.Uv + float2(-off.x, -off.y));
    float2 uv1 = saturate(i.Uv + float2( off.x, -off.y));
    float2 uv2 = saturate(i.Uv + float2(-off.x,  off.y));
    float2 uv3 = saturate(i.Uv + float2( off.x,  off.y));

    float3 col0 = max(ColorTex.SampleLevel(LinearClamp, uv0, 0).rgb, 0.0);
    float3 col1 = max(ColorTex.SampleLevel(LinearClamp, uv1, 0).rgb, 0.0);
    float3 col2 = max(ColorTex.SampleLevel(LinearClamp, uv2, 0).rgb, 0.0);
    float3 col3 = max(ColorTex.SampleLevel(LinearClamp, uv3, 0).rgb, 0.0);

    float c0 = CocTex.SampleLevel(PointClamp, uv0, 0).x;
    float c1 = CocTex.SampleLevel(PointClamp, uv1, 0).x;
    float c2 = CocTex.SampleLevel(PointClamp, uv2, 0).x;
    float c3 = CocTex.SampleLevel(PointClamp, uv3, 0).x;

    // Preserve closest/foreground CoC cleanly when downsampling silhouettes
    float minC = min(min(c0, c1), min(c2, c3));
    float avgC = (c0 + c1 + c2 + c3) * 0.25;
    float coc = minC < -0.5 ? minC : avgC;

    o.ColorCoc = float4((col0 + col1 + col2 + col3) * 0.25, coc);
    o.NearCoc  = min(0.0, minC);
    return o;
}

float DilateNear(float2 uv, float2 stepUv)
{
    float m = 0.0;
    [unroll]
    for (int k = -4; k <= 4; ++k)
    {
        float c = NearCocTex.SampleLevel(PointClamp, saturate(uv + stepUv * (float)k), 0).x;
        m = min(m, c);
    }
    return m;
}

float PS_NearDilateH(VSOut i) : SV_Target
{
    return DilateNear(i.Uv, float2(View0.z * 2.0, 0.0));
}

float PS_NearDilateV(VSOut i) : SV_Target
{
    return DilateNear(i.Uv, float2(0.0, View0.w * 2.0));
}

float2 VogelDiskSample(uint idx, uint count, float angleOffset)
{
    float r = sqrt(((float)idx + 0.5) / (float)count);
    float theta = (float)idx * 2.39996323 + angleOffset;
    float s, c;
    sincos(theta, s, c);

    float2 p = float2(c, s) * r;
    if (Flags0.x >= 5u)
    {
        float blades = (float)Flags0.x;
        float sector = 6.2831853 / blades;
        float a = atan2(p.y, p.x);
        float polyScale = cos(sector * 0.5) / cos(a - floor((a + sector * 0.5) / sector) * sector);
        p *= lerp(polyScale, 1.0, Bokeh0.w * 0.65);
    }

    p.x /= max(1.0, Bokeh0.z);
    return p;
}

float4 PS_BokehGather(VSOut i) : SV_Target
{
    float4 center = ColorTex.SampleLevel(PointClamp, i.Uv, 0);
    float nearDilated = NearCocTex.SampleLevel(PointClamp, i.Uv, 0).x;
    float gatherRadius = max(abs(center.w), -nearDilated);

    if (gatherRadius < 0.25)
        return float4(center.rgb, 0.0);

    static const uint TAPS = 48u;
    float2 texelStep = View0.zw * gatherRadius;
    float jitterAngle = frac(52.9829189 * frac(dot(i.Pos.xy, float2(0.06711056, 0.00583715)))) * 6.2831853;

    float3 sumCol = 0.0;
    float sumWeight = 0.0;
    float nearAccum = 0.0;

    [loop]
    for (uint k = 0u; k < TAPS; ++k)
    {
        float2 offset = VogelDiskSample(k, TAPS, jitterAngle) * texelStep;
        float2 suv = saturate(i.Uv + offset);
        float4 tap = ColorTex.SampleLevel(LinearClamp, suv, 0);

        float sampleRadius = abs(tap.w);
        float acceptFar = tap.w >= center.w - 1.5 ? 1.0 : saturate(sampleRadius / max(0.5, gatherRadius));
        float isNearTap = tap.w < -0.5 ? 1.0 : 0.0;
        float w = lerp(acceptFar, 1.0, isNearTap) * (0.2 + saturate(sampleRadius / max(0.25, gatherRadius)));

        float luma = dot(tap.rgb, float3(0.2126, 0.7152, 0.0722));
        float boost = 1.0 + max(0.0, luma - Bokeh0.y) * Bokeh0.x;

        sumCol += tap.rgb * boost * w;
        sumWeight += w;
        if (tap.w < -0.5)
            nearAccum += w;
    }

    float3 bokeh = sumWeight > 1e-4 ? (sumCol / sumWeight) : center.rgb;
    float nearAlpha = sumWeight > 1e-4 ? saturate((nearAccum / sumWeight) * saturate(-nearDilated / 6.0)) : 0.0;
    return float4(max(bokeh, 0.0), nearAlpha);
}

float4 PS_DofComposite(VSOut i) : SV_Target
{
    float4 sharp = ColorTex.SampleLevel(PointClamp, i.Uv, 0);
    float coc = CocTex.SampleLevel(PointClamp, i.Uv, 0).x;

    if (Flags0.y == 1u)
    {
        // Focus peaking: bright cyan highlight on edges inside sharp focal band
        float3 cL = ColorTex.SampleLevel(PointClamp, saturate(i.Uv - float2(View0.z, 0.0)), 0).rgb;
        float3 cR = ColorTex.SampleLevel(PointClamp, saturate(i.Uv + float2(View0.z, 0.0)), 0).rgb;
        float3 cU = ColorTex.SampleLevel(PointClamp, saturate(i.Uv - float2(0.0, View0.w)), 0).rgb;
        float3 cD = ColorTex.SampleLevel(PointClamp, saturate(i.Uv + float2(0.0, View0.w)), 0).rgb;
        float grad = length(cR - cL) + length(cD - cU);
        float inFocus = 1.0 - smoothstep(0.35, 1.25, abs(coc));
        float edge = saturate(grad * 3.5) * inFocus;
        return float4(lerp(sharp.rgb * 0.45, float3(0.05, 1.25, 1.40), edge), sharp.a);
    }

    if (Flags0.y == 2u)
    {
        // CoC Heatmap: Blue = near blur, Green = sharp focal plane, Red = far blur
        float normC = saturate(abs(coc) / max(1.0, Blur0.x));
        float3 nearCol = float3(0.05, 0.35, 1.25);
        float3 focusCol = float3(0.05, 0.90, 0.25);
        float3 farCol = float3(1.25, 0.15, 0.05);
        float3 heat = coc < 0.0 ? lerp(focusCol, nearCol, normC) : lerp(focusCol, farCol, normC);
        return float4(lerp(sharp.rgb * 0.35, heat, 0.72), sharp.a);
    }

    float4 bokeh = BokehTex.SampleLevel(LinearClamp, i.Uv, 0);
    float farBlend = smoothstep(0.4, 3.0, abs(coc));
    float mixFactor = max(farBlend, bokeh.a);
    return float4(lerp(max(sharp.rgb, 0.0), max(bokeh.rgb, 0.0), mixFactor), sharp.a);
}
""";
}
