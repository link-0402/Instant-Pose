namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 6-mip Dual-Filter Bloom (Karis anti-firefly prefilter, 13-tap downsample,
/// 9-tap tent upsample), 35mm Halation, Pro-Mist, and depth-occluded Light-Linked Anamorphic Lens Flares.
/// </summary>
internal static class BloomFlareShaderSource
{
    public const string Hlsl = """
cbuffer BloomConstants : register(b0)
{
    float4 Screen0;    // ScreenWidth, ScreenHeight, InvWidth, InvHeight
    float4 MipInfo;    // MipTexelSize.xy, DepthScale.xy
    float4 Thresh0;    // NearPlane, FarPlane, Threshold, SoftKnee
    float4 Bloom0;     // Intensity, Radius, Halation, ProMist
    float4 Flare0;     // FlareIntensity, FlareLength, FlareThickness, FlareGhosts
    float4 FlareTint0; // FlareTintLin.rgb, FlareOcclusionTol
    float4 Angle0;     // FlareCos, FlareSin, AspectRatio, ReservedF
    float4 FlarePosDepthFade[4];
    float4 FlareColorInt[4];
    uint4  Flags0;     // Flags, FlareCount, DebugView, Reserved
};

Texture2D<float4> InputTex : register(t0);
Texture2D<float>  DepthTex : register(t1);
Texture2D<float4> BloomTex : register(t2);
Texture2D<float4> HalTex   : register(t3);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z    = 1u << 0;
static const uint FLAG_HAS_DEPTH     = 1u << 1;
static const uint FLAG_ENABLE_FLARES = 1u << 2;
static const uint FLAG_ENABLE_GHOSTS = 1u << 3;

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

float Luma(float3 c)
{
    return dot(c, float3(0.2126, 0.7152, 0.0722));
}

float KarisWeight(float3 c)
{
    return 1.0 / (1.0 + Luma(c));
}

float3 SoftThreshold(float3 c, float thresh, float knee, float proMist)
{
    float br = max(c.r, max(c.g, c.b));
    float soft = clamp(br - thresh + knee, 0.0, 2.0 * max(knee, 1e-4));
    soft = (soft * soft) / max(4.0 * knee, 1e-4);
    float contrib = max(soft, br - thresh);
    float mask = contrib / max(br, 1e-4);
    float3 bloomPart = c * mask;
    // Subtle wide highlight + midtone veil for Pro-Mist
    return bloomPart + c * (proMist * 0.14);
}

float4 PS_BloomPrefilter(VSOut i) : SV_Target
{
    float2 t = MipInfo.xy;
    float3 a = max(InputTex.SampleLevel(LinearClamp, i.Uv + t * float2(-1.0, -1.0), 0).rgb, 0.0);
    float3 b = max(InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 1.0, -1.0), 0).rgb, 0.0);
    float3 c = max(InputTex.SampleLevel(LinearClamp, i.Uv + t * float2(-1.0,  1.0), 0).rgb, 0.0);
    float3 d = max(InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 1.0,  1.0), 0).rgb, 0.0);

    float wa = KarisWeight(a);
    float wb = KarisWeight(b);
    float wc = KarisWeight(c);
    float wd = KarisWeight(d);
    float3 avg = (a * wa + b * wb + c * wc + d * wd) / max(wa + wb + wc + wd, 1e-4);

    float3 filtered = SoftThreshold(avg, Thresh0.z, Thresh0.w, Bloom0.w);
    return float4(min(filtered, 32.0), 1.0);
}

float4 PS_BloomDownsample(VSOut i) : SV_Target
{
    float2 t = MipInfo.xy;
    float3 e = InputTex.SampleLevel(LinearClamp, i.Uv, 0).rgb;

    float3 a = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2(-2.0, -2.0), 0).rgb;
    float3 b = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 0.0, -2.0), 0).rgb;
    float3 c = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 2.0, -2.0), 0).rgb;
    float3 d = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2(-1.0, -1.0), 0).rgb;
    float3 f = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 1.0, -1.0), 0).rgb;
    float3 g = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2(-2.0,  0.0), 0).rgb;
    float3 h = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 2.0,  0.0), 0).rgb;
    float3 j = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2(-1.0,  1.0), 0).rgb;
    float3 k = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 1.0,  1.0), 0).rgb;
    float3 l = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2(-2.0,  2.0), 0).rgb;
    float3 m = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 0.0,  2.0), 0).rgb;
    float3 n = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 2.0,  2.0), 0).rgb;

    float3 outC = e * 0.125
                + (d + f + j + k) * (0.5 * 0.25)
                + (a + c + l + n) * (0.125 * 0.25)
                + (b + g + h + m) * (0.25 * 0.25);
    return float4(max(outC, 0.0), 1.0);
}

float4 PS_BloomUpsample(VSOut i) : SV_Target
{
    float2 t = MipInfo.xy * Bloom0.y;
    float3 s0 = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2(-1.0, -1.0), 0).rgb;
    float3 s1 = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 0.0, -1.0), 0).rgb * 2.0;
    float3 s2 = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 1.0, -1.0), 0).rgb;
    float3 s3 = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2(-1.0,  0.0), 0).rgb * 2.0;
    float3 s4 = InputTex.SampleLevel(LinearClamp, i.Uv, 0).rgb * 4.0;
    float3 s5 = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 1.0,  0.0), 0).rgb * 2.0;
    float3 s6 = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2(-1.0,  1.0), 0).rgb;
    float3 s7 = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 0.0,  1.0), 0).rgb * 2.0;
    float3 s8 = InputTex.SampleLevel(LinearClamp, i.Uv + t * float2( 1.0,  1.0), 0).rgb;

    float3 up = (s0 + s1 + s2 + s3 + s4 + s5 + s6 + s7 + s8) * (1.0 / 16.0);
    return float4(max(up, 0.0) * 0.55, 1.0);
}

float SampleLinearMeters(float2 uv)
{
    if ((Flags0.x & FLAG_HAS_DEPTH) == 0u)
        return Thresh0.y;

    uint dw = 1u, dh = 1u;
    DepthTex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 maxUv = max(MipInfo.zw - halfTexel, halfTexel);
    float2 sampleUv = clamp(uv * MipInfo.zw, halfTexel, maxUv);
    float raw = DepthTex.SampleLevel(PointClamp, sampleUv, 0).x;

    if ((Flags0.x & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-5)
            return Thresh0.y;
        return clamp(Thresh0.x / raw, Thresh0.x, Thresh0.y);
    }

    float z = saturate(raw);
    float denom = max(Thresh0.y - z * (Thresh0.y - Thresh0.x), 1e-5);
    return clamp((Thresh0.x * Thresh0.y) / denom, Thresh0.x, Thresh0.y);
}

float LightDepthVisibility(float2 lightUv, float lightDepthMeters)
{
    if ((Flags0.x & FLAG_HAS_DEPTH) == 0u)
        return 1.0;

    float2 eps = Screen0.zw * 2.5;
    float d0 = SampleLinearMeters(lightUv);
    float d1 = SampleLinearMeters(lightUv + float2( eps.x, 0.0));
    float d2 = SampleLinearMeters(lightUv + float2(-eps.x, 0.0));
    float d3 = SampleLinearMeters(lightUv + float2(0.0,  eps.y));
    float d4 = SampleLinearMeters(lightUv + float2(0.0, -eps.y));
    float sceneDepth = max(d0, max(max(d1, d2), max(d3, d4)));

    float diff = (sceneDepth + FlareTint0.w) - lightDepthMeters;
    return smoothstep(-FlareTint0.w * 2.0, FlareTint0.w * 0.5, diff);
}

float3 EvalLightFlares(float2 uv)
{
    if ((Flags0.x & FLAG_ENABLE_FLARES) == 0u || Flare0.x <= 1e-4)
        return 0.0;

    uint count = min(Flags0.y, 4u);
    bool doGhosts = (Flags0.x & FLAG_ENABLE_GHOSTS) != 0u;
    float3 total = 0.0;

    for (uint li = 0u; li < count; li++)
    {
        float4 pd = FlarePosDepthFade[li];
        float4 ci = FlareColorInt[li];
        if (pd.w <= 1e-3 || ci.w <= 1e-3)
            continue;

        float vis = LightDepthVisibility(pd.xy, pd.z);
        if (vis <= 1e-3)
            continue;

        float2 delta = uv - pd.xy;
        // Rotate by flare angle
        float2 r = float2(
            delta.x * Angle0.x - delta.y * Angle0.y,
            delta.x * Angle0.y + delta.y * Angle0.x);

        float len = max(Flare0.y, 0.05);
        float thick = max(Flare0.z, 0.002);
        float horiz = exp(-abs(r.x) / (len * 0.45));
        float vert = exp(-(r.y * r.y) / (2.0 * thick * thick));
        float core = exp(-dot(r * float2(Angle0.z, 1.0), r * float2(Angle0.z, 1.0)) / (2.0 * thick * thick * 6.0));
        float streak = (horiz * vert + core * 0.45);
        total += ci.rgb * ci.w * pd.w * vis * streak * Flare0.x * 0.65;

        if (doGhosts)
        {
            float2 mirror = 1.0 - pd.xy;
            float2 toMirror = mirror - pd.xy;
            static const float ghostT[3] = { 0.35, 0.72, 1.15 };
            static const float ghostR[3] = { 0.045, 0.075, 0.055 };
            static const float3 ghostTint[3] = {
                float3(0.45, 0.85, 1.00),
                float3(0.95, 0.55, 0.90),
                float3(1.00, 0.75, 0.35)
            };
            [unroll]
            for (int g = 0; g < 3; g++)
            {
                float2 gp = pd.xy + toMirror * ghostT[g];
                float2 gd = (uv - gp) * float2(Angle0.z, 1.0);
                float d = length(gd);
                float ring = smoothstep(ghostR[g], ghostR[g] * 0.65, d) * smoothstep(ghostR[g] * 0.15, ghostR[g] * 0.85, d);
                total += ghostTint[g] * ci.rgb * ci.w * pd.w * vis * ring * Flare0.w * 0.18;
            }
        }
    }
    return total;
}

float4 PS_BloomCombine(VSOut i) : SV_Target
{
    float4 src = InputTex.SampleLevel(PointClamp, i.Uv, 0);
    float3 bloom = BloomTex.SampleLevel(LinearClamp, i.Uv, 0).rgb * Bloom0.x;
    float3 halSample = HalTex.SampleLevel(LinearClamp, i.Uv, 0).rgb;
    float halLuma = Luma(halSample);
    float3 halation = float3(1.0, 0.28, 0.08) * halLuma * (Bloom0.z * 0.55);
    float3 flares = EvalLightFlares(i.Uv);

    float3 added = bloom + halation + flares;
    if (Flags0.z == 1u) // BloomOnly
        return float4(max(added, 0.0), src.a);

    return float4(max(src.rgb + added, 0.0), src.a);
}
""";
}
