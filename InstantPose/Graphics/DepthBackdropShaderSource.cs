namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 shader for Depth-Keyed Backdrops, Instant Chroma Key, and Foreground/Background Split Grading.
/// Reads and writes linear <c>RGBA16F</c>; respects DLSS <c>DepthScale</c> sub-rects and reversed-Z FFXIV depth buffers.
/// </summary>
internal static class DepthBackdropShaderSource
{
    public const string Hlsl = """
cbuffer BackdropConstants : register(b0)
{
    float4 Screen0; // ScreenWidth, ScreenHeight, InvWidth, InvHeight
    float4 Depth0;  // DepthScaleX, DepthScaleY, NearPlane, FarPlane
    float4 Key0;    // CutoffMeters, FeatherMeters, Opacity, Horizon
    float4 Top0;    // TopColorLin.rgb, RadialAmount
    float4 Bot0;    // BotColorLin.rgb, SpillSuppression
    float4 Img0;    // ImageUvScale.xy, ImagePan.xy
    float4 Roll0;   // RollSin, RollCos, ImageExposureGain, BgExposureGain
    float4 BgGrade; // BgSaturation, BgTemperature, BgTint, asfloat(Mode) -> packed via uint4 below
    uint4  Flags0;  // Flags, DebugView, Mode, Reserved1
};

Texture2D<float4> InputTex    : register(t0);
Texture2D<float>  DepthTex    : register(t1);
Texture2D<float4> BackdropTex : register(t2);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z  = 1u << 0;
static const uint FLAG_HAS_DEPTH   = 1u << 1;
static const uint FLAG_HAS_IMAGE   = 1u << 2;
static const uint FLAG_INVERT_MASK = 1u << 3;
static const uint FLAG_FOLLOW_ROLL = 1u << 4;

static const uint MODE_SOLID       = 0u;
static const uint MODE_GRADIENT    = 1u;
static const uint MODE_CHROMA_G    = 2u;
static const uint MODE_CHROMA_M    = 3u;
static const uint MODE_IMAGE       = 4u;
static const uint MODE_SPLIT_GRADE = 5u;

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

float SampleLinearMeters(float2 uv)
{
    if ((Flags0.x & FLAG_HAS_DEPTH) == 0u)
        return Depth0.w;

    uint dw = 1u, dh = 1u;
    DepthTex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 maxUv = max(Depth0.xy - halfTexel, halfTexel);
    float2 sampleUv = clamp(uv * Depth0.xy, halfTexel, maxUv);
    float raw = DepthTex.SampleLevel(PointClamp, sampleUv, 0).x;

    if ((Flags0.x & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-6)
            return Depth0.w;
        return clamp(Depth0.z / raw, Depth0.z, Depth0.w);
    }

    float z = saturate(raw);
    float denom = max(Depth0.w - z * (Depth0.w - Depth0.z), 1e-5);
    return clamp((Depth0.z * Depth0.w) / denom, Depth0.z, Depth0.w);
}

float3 ApplyTempTintAndSat(float3 lin, float sat, float temp, float tint)
{
    // Subtle linear gain adjustment preserving perceptual neutrality at 0
    float3 wb = float3(
        1.0 + temp * 0.28 + tint * 0.10,
        1.0 - tint * 0.22,
        1.0 - temp * 0.28 + tint * 0.10);
    float3 c = max(lin * max(wb, 0.05), 0.0);
    float luma = dot(c, float3(0.2126, 0.7152, 0.0722));
    return max(lerp(float3(luma, luma, luma), c, sat), 0.0);
}

float3 EvalBackdrop(float2 uv, float3 sceneLin, uint mode)
{
    if (mode == MODE_SOLID)
        return Top0.rgb;

    if (mode == MODE_GRADIENT)
    {
        float t = smoothstep(0.0, 1.0, saturate((uv.y - (Key0.w - 0.45)) / 0.90));
        float3 grad = lerp(Top0.rgb, Bot0.rgb, t);
        float2 centered = (uv - float2(0.5, Key0.w * 0.85)) * float2(Screen0.x * Screen0.w, 1.0);
        float radial = exp(-dot(centered, centered) * 3.2);
        return lerp(grad, Top0.rgb * 1.45, Top0.w * radial * (1.0 - t * 0.65));
    }

    if (mode == MODE_CHROMA_G)
        return float3(0.0, 1.0, 0.0);

    if (mode == MODE_CHROMA_M)
        return float3(1.0, 0.0, 1.0);

    if (mode == MODE_IMAGE)
    {
        if ((Flags0.x & FLAG_HAS_IMAGE) == 0u)
            return Bot0.rgb;

        float2 p = uv - 0.5;
        p.x *= Screen0.x * Screen0.w;
        float2 rot = (Flags0.x & FLAG_FOLLOW_ROLL) != 0u
            ? float2(p.x * Roll0.y - p.y * Roll0.x, p.x * Roll0.x + p.y * Roll0.y)
            : p;
        rot.x /= max(Screen0.x * Screen0.w, 1e-4);

        float2 imgUv = rot * Img0.xy + Img0.zw + 0.5;
        if (imgUv.x < 0.0 || imgUv.x > 1.0 || imgUv.y < 0.0 || imgUv.y > 1.0)
            return Bot0.rgb;

        float4 srgb = BackdropTex.SampleLevel(LinearClamp, imgUv, 0);
        float3 imgLin = pow(max(srgb.rgb, 0.0), 2.2) * Roll0.z;
        imgLin = ApplyTempTintAndSat(imgLin, BgGrade.x, BgGrade.y, BgGrade.z);
        return lerp(Bot0.rgb, imgLin, srgb.a);
    }

    // MODE_SPLIT_GRADE
    float3 splitLin = sceneLin * Roll0.w;
    return ApplyTempTintAndSat(splitLin, BgGrade.x, BgGrade.y, BgGrade.z);
}

float4 PS_DepthBackdrop(VSOut i) : SV_Target
{
    float4 src = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    float depthMeters = SampleLinearMeters(i.Uv);

    float lo = max(0.0, Key0.x - Key0.y);
    float hi = Key0.x + Key0.y;
    float alpha = smoothstep(lo, hi, depthMeters);
    if ((Flags0.x & FLAG_INVERT_MASK) != 0u)
        alpha = 1.0 - alpha;
    alpha *= saturate(Key0.z);

    if (Flags0.y == 1u) // MatteOnly
        return float4(alpha, alpha, alpha, src.a);

    uint mode = Flags0.z;
    float3 bg = EvalBackdrop(i.Uv, src.rgb, mode);

    // Subtle edge decontamination across soft hair fringes
    float fringe = saturate(1.0 - abs(alpha * 2.0 - 1.0));
    float3 srcClean = lerp(src.rgb, bg * 0.5 + src.rgb * 0.5, fringe * Bot0.w * 0.35);
    float3 outRgb = lerp(srcClean, bg, alpha);
    return float4(max(outRgb, 0.0), src.a);
}
""";
}
