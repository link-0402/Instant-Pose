using System.Numerics;

namespace InstantPose.Game;

/// <summary>The slider's state as undo and redo keep it (<see cref="DarkenSurroundings.Save"/>): the percent, the bases, what it last wrote and what it switched on.</summary>
internal sealed record DarkenState(float Percent, ValueList<Vector3> Found, ValueList<Vector3> Written, WorldParts Switched, float? BrightnessFound,
    float BrightnessWritten, bool TouchedHousingFirst);

/// <summary>
/// Darken surroundings (lighting-setups-map L4): one slider for the scene, 0 to 100 %, that scales six colours to (1 - d) of a base: the
/// Lighting section's sun, moon and ambient, the Fog section's colour (not its alpha) and the Clouds section's two colours. Only through
/// <see cref="WorldSectionEdits"/> (its switch, set and release; never a write of its own), so the World editor's sections stay the one
/// owner and every restore puts them back as it does any section. Measured outdoors 2026-12-07: sun, moon and ambient darken only the near
/// ground, the fog colour the far surroundings and the cloud colours the sky.
/// <list type="bullet">
/// <item>The base is the six colours as the sections hold them when the slider leaves 0: each section switched on for it when it was off.</item>
/// <item>Back at 0: the sections the slider switched on are released; one the user had on gets its base written back and stays on.</item>
/// <item>The slider keeps no state of its own past the sections: when one of the three is no longer on (GPose end, a zone change, the
/// unload, Release all world, the World editor's switch) or any of the six colours isn't what it last wrote (a World editor edit, a scene's
/// environment, a preset), it drops its base and shows 0, and the next move takes a new base. It only drops: what the other sections hold
/// stays. Every member checks, and the session's tick does too, so a section switched off and on again between two looks is still seen.</item>
/// <item>Inside a house (a house isn't lit by the sun, moon and ambient: measured 2026-12-07), leaving 0 also takes the house's brightness
/// target as a second base and sets the brightness to (1 - d) of it, only through <see cref="WorldWaterHousing.SetBrightness"/>; the SSAO is
/// never touched. Back at 0: housing the slider was the first to touch is released; otherwise the brightness base is written back and the house
/// stays as the user had it. The state is dropped too when the brightness target isn't what the slider last wrote or the brightness is no
/// longer touched (the World editor's Brightness, Restore house, leaving the house, GPose end): the target, not the eased current value, so the
/// game's transition toward it never trips it. A brightness refused keeps the Lighting half and drops only the indoor one.</item>
/// </list>
/// A switched-on section holds its values every frame, so while darkened the lighting, fog and clouds no longer follow the time of day and
/// weather. Not saved in a lighting setup or a scene's folder: the scene's environment holds the sections. No game access: the offline tests
/// compile this file. Framework thread only.
/// </summary>
internal sealed class DarkenSurroundings(WorldSectionEdits sections, WorldWaterHousing housing)
{
    public const float Max = 100;

    /// <summary>The sections the slider scales colours in.</summary>
    public const WorldParts Sections = WorldParts.Lighting | WorldParts.Fog | WorldParts.Clouds;

    private static readonly (WorldParts Section, string Field)[] Slots =
    [
        (WorldParts.Lighting, "sunLightColor"), (WorldParts.Lighting, "moonLightColor"), (WorldParts.Lighting, "ambient"),
        (WorldParts.Fog, "color"), (WorldParts.Clouds, "cloudColor"), (WorldParts.Clouds, "color2"),
    ];

    private Vector3[]? found;
    private Vector3[] written = [];
    private WorldParts switched;
    private float percent;
    private float? brightnessFound;
    private float brightnessWritten;
    private bool touchedHousingFirst;

    /// <summary>How dark, 0 to 100 %; 0 while the slider holds nothing.</summary>
    public float Percent
    {
        get
        {
            Step();
            return percent;
        }
    }

    /// <summary>The colours the slider scales: sun, moon, ambient, fog, cloud and cloud shadow, in that order; null at 0.</summary>
    public IReadOnlyList<Vector3>? Base
    {
        get
        {
            Step();
            return found;
        }
    }

    /// <summary>The sections the slider switched on (back at 0 releases them), rather than the user.</summary>
    public WorldParts Switched
    {
        get
        {
            Step();
            return switched;
        }
    }

    /// <summary>Whether the slider switched the Lighting section on.</summary>
    public bool SwitchedOn => (Switched & WorldParts.Lighting) != 0;

    /// <summary>The house's brightness target the slider scales; null outdoors and at 0.</summary>
    public float? BrightnessBase
    {
        get
        {
            Step();
            return brightnessFound;
        }
    }

    /// <summary>The house's brightness the slider last set; null outdoors and at 0.</summary>
    public float? BrightnessWritten
    {
        get
        {
            Step();
            return brightnessFound != null ? brightnessWritten : null;
        }
    }

    /// <summary>
    /// The slider to <paramref name="value"/> (held to 0 to 100; a value that isn't a number is 0). Leaving 0 takes the base, switching the
    /// Lighting, Fog and Clouds sections on where they were off, and inside a house the brightness target; back at 0 releases what the slider
    /// switched on or touched first, or writes the bases back. Why not, or null.
    /// </summary>
    public string? Set(float value)
    {
        Step();
        value = float.IsFinite(value) ? Math.Clamp(value, 0, Max) : 0;
        if (value <= 0)
            return Off();
        if (found == null)
        {
            var off = Sections & ~sections.On;
            if (off != WorldParts.None && sections.SwitchOn(off) is { } why)
                return why;
            found = Read(sections.Values);
            switched = off;
            if (housing.HousingProblem() == null && housing.BrightnessTarget is { } brightness)
            {
                brightnessFound = brightness;
                touchedHousingFirst = housing.HousingTouched == WorldParts.None;
            }
        }
        var scale = 1 - value / Max;
        var target = found.Select(colour => colour * scale).ToArray();
        if (Write(target, Sections) is { } refused)
            return refused;
        written = target;
        percent = value;
        if (brightnessFound is { } house)
        {
            // Refused (not inside any more): the Lighting half goes on alone.
            var brightness = house * scale;
            if (housing.SetBrightness(brightness) == null)
                brightnessWritten = brightness;
            else
                ClearBrightness();
        }
        return null;
    }

    /// <summary>
    /// Drops the slider's state when one of its sections is no longer on or holds colours it didn't write, or, indoors, when the house's
    /// brightness is no longer touched or its target isn't what the slider wrote.
    /// </summary>
    public void Step()
    {
        if (found != null && (!sections.IsOn(Sections) || !Read(sections.Values).SequenceEqual(written)
                              || brightnessFound != null && ((housing.HousingTouched & WorldParts.Brightness) == 0 || housing.BrightnessTarget != brightnessWritten)))
            Clear();
    }

    /// <summary>The slider's state now for undo and redo; null at 0.</summary>
    public DarkenState? Save()
    {
        Step();
        return found == null ? null
            : new DarkenState(percent, new ValueList<Vector3>(found), new ValueList<Vector3>(written), switched, brightnessFound, brightnessWritten, touchedHousingFirst);
    }

    /// <summary>
    /// Undo and redo: the slider's state as <see cref="Save"/> gave it, after the sections and the house were put back, which it doesn't touch;
    /// dropped at once when they don't hold what it says it wrote (<see cref="Step"/>).
    /// </summary>
    public void Put(DarkenState? state)
    {
        Clear();
        if (state == null)
            return;
        found = [.. state.Found.Items];
        written = [.. state.Written.Items];
        (percent, switched) = (state.Percent, state.Switched);
        (brightnessFound, brightnessWritten, touchedHousingFirst) = (state.BrightnessFound, state.BrightnessWritten, state.TouchedHousingFirst);
        Step();
    }

    private string? Off()
    {
        if (found == null)
            return null;
        // The user's sections get their base back; the slider's own are released.
        var why = Write(found, Sections & ~switched);
        if (switched != WorldParts.None)
            sections.Release(switched, "Darken surroundings back at 0");
        // The indoor half never returns a refusal.
        if (brightnessFound is { } house)
        {
            if (touchedHousingFirst)
                housing.ReleaseHousing("Darken surroundings back at 0");
            else
                housing.SetBrightness(house);
        }
        Clear();
        return why;
    }

    /// <summary>Sets the colours of the sections in <paramref name="only"/>; the fog keeps its alpha.</summary>
    private string? Write(Vector3[] colours, WorldParts only)
    {
        for (var i = 0; i < Slots.Length; i++)
        {
            var (section, field) = Slots[i];
            if ((only & section) == 0)
                continue;
            var colour = colours[i];
            float[] value = section == WorldParts.Fog ? [colour.X, colour.Y, colour.Z, sections.Values.Fog.Color.W] : [colour.X, colour.Y, colour.Z];
            if (sections.Set(section, field, value) is { } why)
                return why;
        }
        return null;
    }

    private void Clear()
    {
        found = null;
        written = [];
        switched = WorldParts.None;
        percent = 0;
        ClearBrightness();
    }

    private void ClearBrightness()
    {
        brightnessFound = null;
        brightnessWritten = 0;
        touchedHousingFirst = false;
    }

    private static Vector3[] Read(EnvLayout values) =>
    [
        values.Lighting.SunLightColor, values.Lighting.MoonLightColor, values.Lighting.Ambient,
        new(values.Fog.Color.X, values.Fog.Color.Y, values.Fog.Color.Z), values.Clouds.CloudColor, values.Clouds.Color2,
    ];
}
