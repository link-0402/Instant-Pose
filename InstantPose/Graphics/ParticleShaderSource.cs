namespace InstantPose.Graphics;

/// <summary>
/// HLSL Shader Model 5.0 zero-vertex-buffer instanced Atmospheric GPU Particles (`VS_Particle`, `PS_Particle`)
/// with deterministic freezeable trajectories and DLSS-safe soft depth occlusion.
/// </summary>
internal static class ParticleShaderSource
{
    public const string Hlsl = """
cbuffer ParticleConstants : register(b0)
{
    float4 CamPosNear;    // CamPos.xyz, NearPlane
    float4 CamRightProjX; // CamRight.xyz, ProjM11
    float4 CamUpProjY;    // CamUp.xyz, ProjM22
    float4 CamFwdFar;     // CamForward.xyz, FarPlane
    float4 AnchorTime;    // AnchorPos.xyz, TimeSeconds
    float4 Screen0;       // ScreenWidth, ScreenHeight, InvWidth, InvHeight
    float4 VolInfo;       // DepthScale.xy, VolumeRadius, VolumeHeight
    float4 Shape0;        // Size, Opacity, Swirl, DepthSoftness
    float4 ColBright;     // ColorLin.rgb, Brightness
    float4 SecAspect;     // SecondaryColorLin.rgb, AspectRatio
    float4 WindSpeed;     // WindVel.xyz, Speed
    uint4  Flags0;        // Style, Flags, Count, DebugView
};

Texture2D<float4> InputOrDepth : register(t0);
Texture2D<float>  DepthTex     : register(t1);
Texture2D<float4> SpriteTex    : register(t2);

SamplerState LinearClamp : register(s0);
SamplerState PointClamp  : register(s1);

static const uint FLAG_REVERSED_Z = 1u << 0;
static const uint FLAG_HAS_DEPTH  = 1u << 1;
static const uint FLAG_ADDITIVE   = 1u << 2;
static const uint FLAG_HAS_SPRITE = 1u << 3;

static const uint STYLE_DUST   = 0u;
static const uint STYLE_SNOW   = 1u;
static const uint STYLE_PETALS = 2u;
static const uint STYLE_RAIN   = 3u;
static const uint STYLE_EMBERS = 4u;
static const uint STYLE_BOKEH  = 5u;

struct VSOut
{
    float4 Pos : SV_Position;
    float2 Uv  : TEXCOORD0;
};

struct ParticleVSOut
{
    float4 Pos           : SV_Position;
    float2 QuadUv        : TEXCOORD0;
    float3 Color         : TEXCOORD1;
    float  ParticleDepth : TEXCOORD2;
    float  Fade          : TEXCOORD3;
    float  Seed          : TEXCOORD4;
};

VSOut VS_Fullscreen(uint id : SV_VertexID)
{
    VSOut o;
    o.Uv  = float2((id << 1) & 2, id & 2);
    o.Pos = float4(o.Uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

float4 PS_CopyInput(VSOut i) : SV_Target
{
    if (Flags0.w == 1u) // ParticlesOnly clear
        return float4(0.0, 0.0, 0.0, 1.0);
    return InputOrDepth.SampleLevel(PointClamp, i.Uv, 0);
}

float3 Hash31(uint id)
{
    uint3 x = uint3(id + 1u, id * 747796405u + 2891336453u, id * 1664525u + 1013904223u);
    x = ((x >> ((x >> 28u) + 4u)) ^ x) * 277803737u;
    x = (x >> 22u) ^ x;
    return float3(x & 0xFFFFu) / 65535.0;
}

ParticleVSOut VS_Particle(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    static const float2 corners[6] = {
        float2(-1.0, -1.0), float2( 1.0, -1.0), float2( 1.0,  1.0),
        float2(-1.0, -1.0), float2( 1.0,  1.0), float2(-1.0,  1.0)
    };

    float3 h0 = Hash31(instanceId * 3u + 0u);
    float3 h1 = Hash31(instanceId * 3u + 1u);

    float radius = max(VolInfo.z, 0.5);
    float height = max(VolInfo.w, 0.5);
    float3 boxSize = float3(radius * 2.0, height, radius * 2.0);
    float t = AnchorTime.w * WindSpeed.w;

    float3 baseOffset = (h0 - 0.5) * boxSize + WindSpeed.xyz * t;
    float3 wrapped = frac(baseOffset / boxSize + 0.5) * boxSize - 0.5 * boxSize;

    // Smooth deterministic curl/swirl drift
    float ph = h1.x * 6.2831853 + t * (0.8 + h1.y * 0.9);
    float swirl = Shape0.z * 0.35;
    wrapped.x += sin(ph) * swirl;
    wrapped.z += cos(ph * 0.87 + h1.z * 3.1) * swirl;
    wrapped.y += sin(ph * 0.65 + h0.z * 4.0) * swirl * 0.35;

    float3 wp = AnchorTime.xyz + wrapped;
    float3 rel = wp - CamPosNear.xyz;

    float vx = dot(rel, CamRightProjX.xyz);
    float vy = dot(rel, CamUpProjY.xyz);
    float vz = dot(rel, CamFwdFar.xyz);

    ParticleVSOut o;
    if (vz <= CamPosNear.w + 0.15 || vz >= CamFwdFar.w)
    {
        o.Pos = float4(2.0, 2.0, 2.0, 1.0);
        o.QuadUv = 0.0;
        o.Color = 0.0;
        o.ParticleDepth = vz;
        o.Fade = 0.0;
        o.Seed = h1.z;
        return o;
    }

    float2 c = corners[vertexId % 6u];
    float sizeMul = lerp(0.65, 1.45, h1.y);
    float halfS = Shape0.x * sizeMul;
    float2 offset = c * halfS;

    if (Flags0.x == STYLE_RAIN)
    {
        offset = c * float2(halfS * 0.22, halfS * 4.2);
    }
    else if (Flags0.x == STYLE_PETALS)
    {
        // Only where the corner lands turns, not its place in the picture (QuadUv), so the picture turns with the quad.
        float spin = t * 1.8 + h1.x * 6.283;
        float ca = cos(spin), sa = sin(spin);
        float2 p = c * float2(halfS * 1.15, halfS * 0.72);
        offset = float2(p.x * ca - p.y * sa, p.x * sa + p.y * ca);
    }

    float px = vx + offset.x;
    float py = vy + offset.y;

    o.Pos = float4(px * CamRightProjX.w, py * CamUpProjY.w, 0.5 * vz, vz);
    o.QuadUv = c * 0.5 + 0.5;
    o.Color = lerp(ColBright.rgb, SecAspect.rgb, h1.z) * ColBright.w;
    o.ParticleDepth = vz;

    // Gentle edge fade near volume boundary + camera near fade
    float edgeFade = saturate(1.0 - max(abs(wrapped.x), abs(wrapped.z)) / max(radius, 0.5));
    float nearFade = smoothstep(CamPosNear.w + 0.15, CamPosNear.w + 0.85, vz);
    o.Fade = saturate(0.35 + edgeFade * 0.65) * nearFade;
    o.Seed = h0.x;
    return o;
}

float SampleLinearMeters(float2 uv)
{
    if ((Flags0.y & FLAG_HAS_DEPTH) == 0u)
        return CamFwdFar.w;

    uint dw = 1u, dh = 1u;
    DepthTex.GetDimensions(dw, dh);
    float2 dSize = max(float2(dw, dh), float2(1.0, 1.0));
    float2 halfTexel = 0.5 / dSize;
    float2 maxUv = max(VolInfo.xy - halfTexel, halfTexel);
    float2 sampleUv = clamp(uv * VolInfo.xy, halfTexel, maxUv);
    float raw = DepthTex.SampleLevel(PointClamp, sampleUv, 0).x;

    if ((Flags0.y & FLAG_REVERSED_Z) != 0u)
    {
        if (raw <= 1e-5)
            return CamFwdFar.w;
        return clamp(CamPosNear.w / raw, CamPosNear.w, CamFwdFar.w);
    }

    float z = saturate(raw);
    float denom = max(CamFwdFar.w - z * (CamFwdFar.w - CamPosNear.w), 1e-5);
    return clamp((CamPosNear.w * CamFwdFar.w) / denom, CamPosNear.w, CamFwdFar.w);
}

float4 PS_Particle(ParticleVSOut i) : SV_Target
{
    if (i.Fade <= 1e-4)
        discard;

    float2 screenUv = i.Pos.xy * Screen0.zw;
    float sceneMeters = SampleLinearMeters(screenUv);
    float soft = max(Shape0.w, 0.01);
    float occ = (Flags0.y & FLAG_HAS_DEPTH) != 0u
        ? smoothstep(-soft * 0.25, soft, sceneMeters - i.ParticleDepth)
        : 1.0;

    if (occ <= 1e-3)
        discard;

    float shape = 0.0;
    float3 tintCol = i.Color;

    if ((Flags0.y & FLAG_HAS_SPRITE) != 0u)
    {
        float4 sp = SpriteTex.SampleLevel(LinearClamp, i.QuadUv, 0);
        shape = sp.a;
        tintCol *= pow(max(sp.rgb, 0.0), 2.2);
    }
    else
    {
        float2 p = i.QuadUv * 2.0 - 1.0;
        float r = length(p);
        if (Flags0.x == STYLE_BOKEH)
        {
            float body = smoothstep(1.0, 0.72, r) * 0.55;
            float ring = smoothstep(0.98, 0.85, r) * smoothstep(0.55, 0.82, r) * 0.65;
            shape = saturate(body + ring);
        }
        else if (Flags0.x == STYLE_PETALS)
        {
            float2 q = float2(p.x, p.y * 1.45 - 0.12 * p.x * p.x);
            shape = smoothstep(0.95, 0.35, length(q));
        }
        else if (Flags0.x == STYLE_RAIN)
        {
            float streakX = exp(-p.x * p.x * 5.0);
            float streakY = 1.0 - p.y * p.y;
            shape = saturate(streakX * max(streakY, 0.0));
        }
        else if (Flags0.x == STYLE_EMBERS)
        {
            float core = exp(-r * r * 5.5);
            float flicker = 0.75 + 0.25 * sin(AnchorTime.w * 7.0 + i.Seed * 41.0);
            shape = core * flicker;
        }
        else // Dust / Snow
        {
            shape = pow(saturate(1.0 - r), 1.8);
        }
    }

    float alpha = saturate(shape * Shape0.y * i.Fade * occ);
    if ((Flags0.y & FLAG_ADDITIVE) != 0u)
        return float4(max(tintCol * alpha, 0.0), alpha);

    return float4(max(tintCol, 0.0), alpha);
}
""";
}
