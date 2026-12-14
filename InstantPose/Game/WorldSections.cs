using System.Numerics;
using System.Runtime.InteropServices;

namespace InstantPose.Game;

/// <summary>
/// The parts of the world a P6 feature may change, one bit each, for the touched set (<see cref="WorldBaseline"/>) and the override mask
/// (<see cref="WorldPlan"/>). The environment state's sections are Ktisis's (<c>Scene/Modules/EnvModule.cs</c>, <c>EnvOverride</c>): the sky id
/// alone is <see cref="Sky"/> (Brio's Sky flag also holds the fog's sun visibility). P6.4a adds the house's brightness and SSAO, P6.4b the
/// festivals, each with its restore (p6-map section 5).
/// </summary>
[Flags]
internal enum WorldParts
{
    None = 0,
    /// <summary><c>ClientTime.EorzeaTimeOverride</c> and <c>IsEorzeaTimeOverridden</c>.</summary>
    Time = 1 << 0,
    /// <summary><c>EnvManager.ActiveWeather</c>, held by the environment update hook.</summary>
    Weather = 1 << 1,
    Sky = 1 << 2,
    Lighting = 1 << 3,
    Stars = 1 << 4,
    Fog = 1 << 5,
    Clouds = 1 << 6,
    Rain = 1 << 7,
    Dust = 1 << 8,
    Wind = 1 << 9,
    /// <summary>The water update, skipped by its hook; nothing is written.</summary>
    Water = 1 << 10,
    /// <summary>The house's runtime brightness (<c>IndoorTerritory.BrightnessTarget</c>, with its transition speed and flag), never the saved one.</summary>
    Brightness = 1 << 11,
    /// <summary>The house's runtime SSAO (<c>IndoorTerritory.SSAOEnable</c>), set through the game's function, never the saved one.</summary>
    Ssao = 1 << 12,
    /// <summary>The active festivals (<c>GameMain.ActiveFestivals</c>), set through the game's own calls; the client's layout only.</summary>
    Festivals = 1 << 13,
    Sections = Sky | Lighting | Stars | Fog | Clouds | Rain | Dust | Wind,
    Housing = Brightness | Ssao,
    All = (1 << 14) - 1,
}

/// <summary>The environment state's lighting section (+0x20). Brio and Ktisis agree on every offset; the unnamed floats stay unnamed (p6-map decision 3).</summary>
[StructLayout(LayoutKind.Explicit, Size = 0x40)]
internal struct EnvLighting
{
    [FieldOffset(0x00)] public Vector3 SunLightColor;
    [FieldOffset(0x0C)] public Vector3 MoonLightColor;
    [FieldOffset(0x18)] public Vector3 Ambient;
    [FieldOffset(0x24)] public float Unknown24;
    [FieldOffset(0x28)] public float AmbientSaturation;
    [FieldOffset(0x2C)] public float Temperature;
    [FieldOffset(0x30)] public float Unknown30;
    [FieldOffset(0x34)] public float Unknown34;
    [FieldOffset(0x38)] public float Unknown38;
}

/// <summary>The stars section (+0x98).</summary>
[StructLayout(LayoutKind.Explicit, Size = 0x28)]
internal struct EnvStars
{
    [FieldOffset(0x00)] public float ConstellationIntensity;
    [FieldOffset(0x04)] public float Constellations;
    [FieldOffset(0x08)] public float Stars;
    [FieldOffset(0x0C)] public float GalaxyIntensity;
    [FieldOffset(0x10)] public float StarIntensity;
    [FieldOffset(0x14)] public Vector4 MoonColor;
    [FieldOffset(0x24)] public float MoonBrightness;
}

/// <summary>The fog section (+0xC0).</summary>
[StructLayout(LayoutKind.Explicit, Size = 0x28)]
internal struct EnvFog
{
    [FieldOffset(0x00)] public Vector4 Color;
    [FieldOffset(0x10)] public float Distance;
    [FieldOffset(0x14)] public float Thickness;
    [FieldOffset(0x18)] public float Unknown18;
    [FieldOffset(0x1C)] public float Unknown1C;
    [FieldOffset(0x20)] public float Opacity;
    [FieldOffset(0x24)] public float SkyVisibility;
}

/// <summary>The clouds section (+0x148).</summary>
[StructLayout(LayoutKind.Explicit, Size = 0x28)]
internal struct EnvClouds
{
    [FieldOffset(0x00)] public Vector3 CloudColor;
    [FieldOffset(0x0C)] public Vector3 Color2;
    [FieldOffset(0x18)] public float Gradient;
    [FieldOffset(0x1C)] public float SideHeight;
    [FieldOffset(0x20)] public uint CloudTexture;
    [FieldOffset(0x24)] public uint CloudSideTexture;
}

/// <summary>The rain section (+0x170), Brio's and Ktisis's <c>Rain</c>; ClientStructs' <c>EnvState.Rain</c> is the float at +0x12C.</summary>
[StructLayout(LayoutKind.Explicit, Size = 0x34)]
internal struct EnvRainfall
{
    [FieldOffset(0x00)] public float Raindrops;
    [FieldOffset(0x04)] public float Intensity;
    [FieldOffset(0x08)] public float Weight;
    [FieldOffset(0x0C)] public float Scatter;
    [FieldOffset(0x10)] public float Unknown10;
    [FieldOffset(0x14)] public float Size;
    [FieldOffset(0x18)] public Vector4 Color;
    [FieldOffset(0x28)] public float Unknown28;
    [FieldOffset(0x2C)] public float Unknown2C;
    [FieldOffset(0x30)] public uint Unknown30;
}

/// <summary>The dust section (+0x1A4), Brio's "particles": dust, snow and leaves.</summary>
[StructLayout(LayoutKind.Explicit, Size = 0x34)]
internal struct EnvDust
{
    [FieldOffset(0x00)] public float Unknown00;
    [FieldOffset(0x04)] public float Intensity;
    [FieldOffset(0x08)] public float Weight;
    [FieldOffset(0x0C)] public float Spread;
    [FieldOffset(0x10)] public float Speed;
    [FieldOffset(0x14)] public float Size;
    [FieldOffset(0x18)] public Vector4 Color;
    [FieldOffset(0x28)] public float Glow;
    [FieldOffset(0x2C)] public float Spin;
    [FieldOffset(0x30)] public uint TextureId;
}

/// <summary>The wind section (+0x1D8).</summary>
[StructLayout(LayoutKind.Explicit, Size = 0x0C)]
internal struct EnvWind
{
    [FieldOffset(0x00)] public float Direction;
    [FieldOffset(0x04)] public float Angle;
    [FieldOffset(0x08)] public float Speed;
}

/// <summary>
/// The start of ClientStructs' <c>EnvState</c> (at <c>EnvManager</c>+0x58) as far as the sections reach, kept here only: the sections at the
/// offsets Brio (<c>Game/World/BrioEnvManager.cs</c>, GPL-3.0) and Ktisis (<c>Structs/Env/EnvState.cs</c> and <c>Structs/Env/Weather/*.cs</c>,
/// GPL-3.0) agree on, with Ktisis's names, and ClientStructs' own <c>Rain</c>, which no section holds. ClientStructs names nothing else in it
/// below +0x224 (<c>ColorFilter</c>). Read and written only through a pointer to the game's state; a copy by value takes 0x1E4 bytes.
/// </summary>
[StructLayout(LayoutKind.Explicit)]
internal struct EnvLayout
{
    [FieldOffset(0x008)] public uint SkyId;
    [FieldOffset(0x020)] public EnvLighting Lighting;
    [FieldOffset(0x098)] public EnvStars Stars;
    [FieldOffset(0x0C0)] public EnvFog Fog;
    /// <summary>ClientStructs' <c>EnvState.Rain</c>, a float neither plugin uses (p6-map open check 5).</summary>
    [FieldOffset(0x12C)] public float Rain;
    [FieldOffset(0x148)] public EnvClouds Clouds;
    [FieldOffset(0x170)] public EnvRainfall Rainfall;
    [FieldOffset(0x1A4)] public EnvDust Dust;
    [FieldOffset(0x1D8)] public EnvWind Wind;
}

/// <summary>Copies environment sections by flag, and the state copy detour's work. No game access: the offline tests compile this file.</summary>
internal static class EnvSections
{
    /// <summary>Copies the sections <paramref name="mask"/> names from <paramref name="source"/> into <paramref name="dest"/>; every other byte stays.</summary>
    public static void Copy(ref EnvLayout dest, in EnvLayout source, WorldParts mask)
    {
        if ((mask & WorldParts.Sky) != 0)
            dest.SkyId = source.SkyId;
        if ((mask & WorldParts.Lighting) != 0)
            dest.Lighting = source.Lighting;
        if ((mask & WorldParts.Stars) != 0)
            dest.Stars = source.Stars;
        if ((mask & WorldParts.Fog) != 0)
            dest.Fog = source.Fog;
        if ((mask & WorldParts.Clouds) != 0)
            dest.Clouds = source.Clouds;
        if ((mask & WorldParts.Rain) != 0)
            dest.Rainfall = source.Rainfall;
        if ((mask & WorldParts.Dust) != 0)
            dest.Dust = source.Dust;
        if ((mask & WorldParts.Wind) != 0)
            dest.Wind = source.Wind;
    }

    /// <summary>
    /// Whether the state copy's destination is the one the plan means, <c>&amp;EnvManager.Instance()-&gt;EnvState</c>. The copy has two callers
    /// (p6-map section 7, fact 1), and Brio's and Ktisis's detours override both; 0 (no environment manager) is never ours.
    /// </summary>
    public static bool Ours(nint dest, nint expected) => expected != 0 && dest == expected;

    /// <summary>
    /// The state copy detour's work after the game's copy into <paramref name="dest"/>: only when it is <paramref name="expected"/> and the plan
    /// overrides sections, the game's fresh values of those sections go to the baseline (<see cref="WorldBaseline.Fresh"/>), then the plan's
    /// values are written over them. Every other section keeps the game's copy. The sections written.
    /// </summary>
    public static WorldParts After(nint dest, nint expected, WorldPlan plan, ref EnvLayout state, WorldBaseline baseline)
    {
        var mask = plan.Sections & WorldParts.Sections;
        if (mask == WorldParts.None || !Ours(dest, expected))
            return WorldParts.None;
        baseline.Fresh(state, mask);
        Copy(ref state, plan.Values, mask);
        return mask;
    }

    /// <summary>
    /// The state copy detour's whole work after the game's copy into <paramref name="dest"/>, on the framework thread: first, while the plan
    /// holds the duty sky and the copy is into <paramref name="expected"/>, the stage's sky section evaluated and its state written over the
    /// game's (<see cref="StageSky.Apply"/>), then <see cref="After"/>, so the baseline holds the duty's sky and the plan's sections go on top.
    /// Whether the sky was written, and the sections written.
    /// </summary>
    public static (bool Sky, WorldParts Written) Frame(nint dest, nint expected, WorldPlan plan, ref EnvLayout state, WorldBaseline baseline, StageSky? sky)
    {
        var applied = plan.DutySky && sky != null && Ours(dest, expected) && sky.Apply(dest);
        return (applied, After(dest, expected, plan, ref state, baseline));
    }
}

/// <summary>
/// What the world hooks' detours follow, swapped whole (<c>WorldHooks.Apply</c>): the sections overridden with their values, the weather held,
/// the water frozen, the Bridge's probe, which turns the state copy, update and water hooks on with nothing changed (p6-map open check 1), and
/// the time held (<see cref="WorldLocks"/>, P6.2), the sections and their values (<see cref="WorldSectionEdits"/>, P6.3), the water frozen
/// (<see cref="WorldWaterHousing"/>, P6.4a) and the stage's duty sky (<see cref="StageSky"/>). The house's brightness and SSAO need no hook, so
/// they aren't in the plan.
/// </summary>
internal sealed record WorldPlan(WorldParts Sections, EnvLayout Values, byte? Weather, bool WaterFrozen, bool Probe)
{
    public static readonly WorldPlan None = new(WorldParts.None, default, null, false, false);

    /// <summary>The Eorzea time the time lock holds (the override it wrote with its flag), or null.</summary>
    public long? Time { get; init; }

    /// <summary>Whether the stage's duty sky is written into the state each frame (<see cref="StageSky"/>); taken out before its file is released.</summary>
    public bool DutySky { get; init; }

    /// <summary>The state copy hook: while a section is overridden or the duty sky is shown.</summary>
    public bool NeedsCopy => (Sections & WorldParts.Sections) != WorldParts.None || DutySky || Probe;

    /// <summary>The environment update hook: while the weather is held.</summary>
    public bool NeedsUpdate => Weather != null || Probe;

    /// <summary>The water update hook: while the water is frozen.</summary>
    public bool NeedsWater => WaterFrozen || Probe;

    /// <summary>The time hook (the fallback of p6-map open check 2): while the time is held and <see cref="WorldLocks.TimeByHook"/> is on; never for the probe.</summary>
    public bool NeedsTime => Time != null && WorldLocks.TimeByHook;
}
