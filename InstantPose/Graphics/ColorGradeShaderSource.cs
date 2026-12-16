namespace InstantPose.Graphics;

/// <summary>
/// Consolidated HLSL Shader Model 5.0 Pre-UI Color Grading, hardware-trilinear 3D <c>.cube</c> LUT,
/// radial Chromatic Aberration, freezeable Film Grain, and Optical Vignette pass.
/// </summary>
internal static class ColorGradeShaderSource
{
    public const string Hlsl = """
cbuffer ColorGradeConstants : register(b0)
{
    float4 Screen0; // Width, Height, InvWidth, InvHeight
    float4 Grade0;  // ExposureGain, Temperature, Tint, Contrast
    float4 Grade1;  // ContrastPivot, Shadows, Midtones, Highlights
    float4 Lift0;   // Lift.rgb, Vibrance
    float4 Gamma0;  // Gamma.rgb, Saturation
    float4 Gain0;   // Gain.rgb, TonemapStrength
    float4 Split0;  // ShadowTint.rgb, SplitStrength
    float4 Split1;  // HighlightTint.rgb, SplitBalance
    float4 Fx0;     // ChromaticAberration, GrainAmount, GrainSize, GrainTime
    float4 Vig0;    // VignetteAmount, VignetteRoundness, VignetteFeather, LutStrength
    float4 Lut0;    // LutDomainMin.rgb, LutSize
    float4 Lut1;    // LutDomainMax.rgb, asfloat -> TonemapMode below
    uint4  Flags0;  // Flags, DebugView, TonemapMode, Reserved1
};

Texture2D<float4> InputTex : register(t0);
Texture3D<float4> LutTex   : register(t1);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_HAS_LUT       = 1u << 0;
static const uint FLAG_GRAIN_COLORED = 1u << 1;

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

float Luma(float3 lin)
{
    return dot(lin, float3(0.2126, 0.7152, 0.0722));
}

float3 ApplyWhiteBalance(float3 lin, float temp, float tint)
{
    if (abs(temp) < 1e-4 && abs(tint) < 1e-4)
        return lin;

    float3 wb = float3(
        1.0 + temp * 0.24 + tint * 0.08,
        1.0 - tint * 0.18,
        1.0 - temp * 0.24 + tint * 0.08);
    // Normalize gain energy so white balance feels clean without large brightness shifts
    float scale = 1.0 / max(dot(wb, float3(0.2126, 0.7152, 0.0722)), 0.1);
    return max(lin * wb * scale, 0.0);
}

float3 AcesFittedTonemap(float3 c)
{
    float3 a = c * (c + 0.0245786) - 0.000090537;
    float3 b = c * (0.983729 * c + 0.4329510) + 0.238081;
    return saturate(a / max(b, 1e-5));
}

float3 AgXSoftTonemap(float3 c)
{
    float peak = max(c.r, max(c.g, c.b));
    if (peak < 1e-5)
        return 0.0;
    float mappedPeak = peak / (1.0 + peak * 0.85);
    float desat = smoothstep(0.5, 4.0, peak) * 0.25;
    float3 scaled = c * (mappedPeak / peak);
    float l = Luma(scaled);
    return lerp(scaled, float3(l, l, l), desat);
}

float3 Hash32(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.xxy + p3.yzz) * p3.zyx);
}

float4 PS_ColorGrade(VSOut i) : SV_Target
{
    float4 orig = InputTex.SampleLevel(PointClamp, i.Uv, 0);

    // Optional SplitCompare wipe at horizontal center
    if (Flags0.y == 1u)
    {
        float px = i.Uv.x * Screen0.x;
        if (abs(px - 0.5 * Screen0.x) < 1.0)
            return float4(0.85, 0.85, 0.85, orig.a);
        if (i.Uv.x < 0.5)
            return orig;
    }

    // 1. Subtle radial chromatic aberration
    float3 rgb = orig.rgb;
    if (Fx0.x > 1e-4)
    {
        float2 d = i.Uv - 0.5;
        float r2 = dot(d, d);
        float2 offset = d * (Fx0.x * 0.0035 * r2);
        rgb.r = InputTex.SampleLevel(LinearClamp, saturate(i.Uv + offset), 0).r;
        rgb.b = InputTex.SampleLevel(LinearClamp, saturate(i.Uv - offset), 0).b;
    }

    // 2. Exposure EV
    rgb = max(rgb * Grade0.x, 0.0);

    // 3. White Balance
    rgb = ApplyWhiteBalance(rgb, Grade0.y, Grade0.z);

    // 4. Pivot Contrast in log/linear hybrid curve (strictly identity at Contrast = 0)
    if (abs(Grade0.w) > 1e-4)
    {
        float cFactor = max(1.0 + Grade0.w * 0.90, 0.05);
        float pivot = max(Grade1.x, 1e-4);
        rgb = pow(max(rgb / pivot, 0.0), cFactor) * pivot;
    }

    // 5. Shadows / Midtones / Highlights tone zones
    float l = Luma(rgb);
    float shadowW = 1.0 - smoothstep(0.02, 0.35, l);
    float hiW = smoothstep(0.35, 1.0, l);
    float midW = max(0.0, 1.0 - shadowW - hiW);
    float toneGain = exp2(Grade1.y * shadowW * 0.85 + Grade1.z * midW * 0.65 + Grade1.w * hiW * 0.85);
    rgb = max(rgb * toneGain, 0.0);

    // 6. Lift / Gamma / Gain
    rgb = max(rgb + Lift0.rgb * 0.15 * (1.0 - saturate(l)), 0.0);
    float3 gainMult = max(1.0 + Gain0.rgb * 1.2, 0.05);
    float3 gammaPow = max(1.0 - Gamma0.rgb * 0.9, 0.25);
    rgb = pow(max(rgb * gainMult, 0.0), gammaPow);

    // 7. Split Toning
    if (Split0.w > 1e-4)
    {
        float sl = Luma(rgb);
        float pivotB = saturate(0.5 + Split1.w * 0.35);
        float shMask = 1.0 - smoothstep(0.0, pivotB, sl);
        float hiMask = smoothstep(pivotB * 0.6, 1.0, sl);
        float3 shTint = (Split0.rgb - 0.5) * 2.0;
        float3 hiTint = (Split1.rgb - 0.5) * 2.0;
        rgb = max(rgb + (shTint * shMask * 0.18 + hiTint * hiMask * 0.22) * Split0.w, 0.0);
    }

    // 8. Vibrance & Saturation
    if (abs(Lift0.w) > 1e-4 || abs(Gamma0.w) > 1e-4)
    {
        float vl = Luma(rgb);
        float cMax = max(rgb.r, max(rgb.g, rgb.b));
        float cMin = min(rgb.r, min(rgb.g, rgb.b));
        float satNow = (cMax - cMin) / max(cMax, 1e-4);
        float vibAmt = Lift0.w * (1.0 - satNow);
        float totalSat = max(0.0, 1.0 + Gamma0.w + vibAmt);
        rgb = max(lerp(float3(vl, vl, vl), rgb, totalSat), 0.0);
    }

    // 9. Optional Filmic Tonemapper
    if (Flags0.z == 1u && Gain0.w > 1e-4)
        rgb = lerp(rgb, AcesFittedTonemap(rgb), Gain0.w);
    else if (Flags0.z == 2u && Gain0.w > 1e-4)
        rgb = lerp(rgb, AgXSoftTonemap(rgb), Gain0.w);

    // 10. 3D .cube LUT (evaluated in sRGB [0,1] with half-texel correction)
    if ((Flags0.x & FLAG_HAS_LUT) != 0u && Vig0.w > 1e-4)
    {
        float3 srgb = saturate(pow(max(rgb, 0.0), 1.0 / 2.2));
        float3 domSpan = max(Lut1.rgb - Lut0.rgb, 1e-4);
        float3 lutCoord = saturate((srgb - Lut0.rgb) / domSpan);
        float n = max(Lut0.w, 2.0);
        float3 sampleUv = (lutCoord * (n - 1.0) + 0.5) / n;
        float3 lutSrgb = LutTex.SampleLevel(LinearClamp, sampleUv, 0).rgb;
        float3 lutLin = pow(max(lutSrgb, 0.0), 2.2);
        rgb = lerp(rgb, lutLin, Vig0.w);
    }

    // 11. Freezeable luma-weighted Film Grain (perceptual delta applied in linear)
    if (Fx0.y > 1e-4)
    {
        float2 grainPx = floor((i.Uv * Screen0.xy) / max(Fx0.z, 0.5)) + floor(Fx0.w * 19.7);
        float3 rnd = Hash32(grainPx) - 0.5;
        float mono = (rnd.x + rnd.y + rnd.z) / 3.0;
        float3 noise = (Flags0.x & FLAG_GRAIN_COLORED) != 0u ? lerp(float3(mono, mono, mono), rnd, 0.55) : float3(mono, mono, mono);
        float gl = Luma(rgb);
        float weight = 1.0 - 0.65 * smoothstep(0.25, 1.0, gl);
        rgb = max(rgb + noise * (Fx0.y * 0.14 * weight), 0.0);
    }

    // 12. Optical Vignette
    if (Vig0.x > 1e-4)
    {
        float aspect = Screen0.x * Screen0.w;
        float2 d = i.Uv - 0.5;
        d.x *= lerp(1.0, aspect, 1.0 - Vig0.y);
        float dist = length(d) * 1.41421356;
        float inner = max(0.0, 0.95 - Vig0.z);
        float falloff = smoothstep(inner, 1.05, dist);
        float vig = lerp(1.0, max(0.0, 1.0 - falloff * falloff), Vig0.x);
        rgb *= vig;
    }

    return float4(max(rgb, 0.0), orig.a);
}
""";
}
