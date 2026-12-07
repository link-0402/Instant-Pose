using System.Numerics;

namespace InstantPose.Game;

/// <summary>
/// Darken surroundings (lighting-setups-map L4): one slider for the scene, 0 to 100 %, that scales the Lighting section's sun, moon and ambient
/// colours to (1 - d) of a base, only through <see cref="WorldSectionEdits"/> (its switch, set and release; never a write of its own), so the
/// World editor's Lighting section stays the one owner and every restore puts it back as it does any section.
/// <list type="bullet">
/// <item>The base is the three colours as the section holds them when the slider leaves 0: switched on for it when it was off.</item>
/// <item>Back at 0: a section the slider switched on is released; one the user had on gets the base written back and stays on.</item>
/// <item>The slider keeps no state of its own past the section: when the Lighting section is no longer on (GPose end, a zone change, the
/// unload, Release all world, the World editor's switch) or any of the three colours isn't what it last wrote (a World editor edit, a scene's
/// environment, a preset), it drops its base and shows 0, and the next move takes a new base. Every member checks, and the session's tick does
/// too, so a section switched off and on again between two looks is still seen.</item>
/// <item>Inside a house (a house isn't lit by the sun, moon and ambient: measured 2026-12-07), leaving 0 also takes the house's brightness
/// target as a second base and sets the brightness to (1 - d) of it, only through <see cref="WorldWaterHousing.SetBrightness"/>; the SSAO is
/// never touched. Back at 0: housing the slider was the first to touch is released; otherwise the brightness base is written back and the house
/// stays as the user had it. The state is dropped too when the brightness target isn't what the slider last wrote or the brightness is no
/// longer touched (the World editor's Brightness, Restore house, leaving the house, GPose end): the target, not the eased current value, so the
/// game's transition toward it never trips it. A brightness refused keeps the Lighting half and drops only the indoor one.</item>
/// </list>
/// A switched-on section holds its values every frame, so while darkened the lighting no longer follows the time of day and weather. Not saved
/// in a lighting setup or a scene's folder: the scene's environment holds the Lighting section. No game access: the offline tests compile this
/// file. Framework thread only.
/// </summary>
internal sealed class DarkenSurroundings(WorldSectionEdits sections, WorldWaterHousing housing)
{
    public const float Max = 100;

    private static readonly string[] Fields = ["sunLightColor", "moonLightColor", "ambient"];

    private Vector3[]? found;
    private Vector3[] written = [];
    private bool switchedOn;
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

    /// <summary>The sun, moon and ambient colours the slider scales, in that order; null at 0.</summary>
    public IReadOnlyList<Vector3>? Base
    {
        get
        {
            Step();
            return found;
        }
    }

    /// <summary>Whether the slider switched the Lighting section on (back at 0 releases it), rather than the user.</summary>
    public bool SwitchedOn
    {
        get
        {
            Step();
            return switchedOn;
        }
    }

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
    /// Lighting section on when it was off, and inside a house the brightness target; back at 0 releases what the slider switched on or touched
    /// first, or writes the bases back. Why not, or null.
    /// </summary>
    public string? Set(float value)
    {
        Step();
        value = float.IsFinite(value) ? Math.Clamp(value, 0, Max) : 0;
        if (value <= 0)
            return Off();
        if (found == null)
        {
            var wasOn = sections.IsOn(WorldParts.Lighting);
            if (!wasOn && sections.SwitchOn(WorldParts.Lighting) is { } why)
                return why;
            found = Read(sections.Values);
            switchedOn = !wasOn;
            if (housing.HousingProblem() == null && housing.BrightnessTarget is { } brightness)
            {
                brightnessFound = brightness;
                touchedHousingFirst = housing.HousingTouched == WorldParts.None;
            }
        }
        var scale = 1 - value / Max;
        var target = found.Select(colour => colour * scale).ToArray();
        if (Write(target) is { } refused)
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
    /// Drops the slider's state when the section is no longer on or holds colours it didn't write, or, indoors, when the house's brightness is
    /// no longer touched or its target isn't what the slider wrote.
    /// </summary>
    public void Step()
    {
        if (found != null && (!sections.IsOn(WorldParts.Lighting) || !Read(sections.Values).SequenceEqual(written)
                              || brightnessFound != null && ((housing.HousingTouched & WorldParts.Brightness) == 0 || housing.BrightnessTarget != brightnessWritten)))
            Clear();
    }

    private string? Off()
    {
        if (found == null)
            return null;
        string? why = null;
        if (switchedOn)
            sections.Release(WorldParts.Lighting, "Darken surroundings back at 0");
        else
            why = Write(found);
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

    private string? Write(Vector3[] colours)
    {
        for (var i = 0; i < Fields.Length; i++)
            if (sections.Set(WorldParts.Lighting, Fields[i], [colours[i].X, colours[i].Y, colours[i].Z]) is { } why)
                return why;
        return null;
    }

    private void Clear()
    {
        found = null;
        written = [];
        switchedOn = false;
        percent = 0;
        ClearBrightness();
    }

    private void ClearBrightness()
    {
        brightnessFound = null;
        brightnessWritten = 0;
        touchedHousingFirst = false;
    }

    private static Vector3[] Read(EnvLayout values) => [values.Lighting.SunLightColor, values.Lighting.MoonLightColor, values.Lighting.Ambient];
}
