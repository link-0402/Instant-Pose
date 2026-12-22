namespace InstantPose.Game;

/// <summary>
/// The environment sections' switches and values (p6-map rows 129 to 132), Ktisis's design (<c>Interface/Components/Environment/Editors/EditorBase.cs</c>
/// and <c>Scene/Modules/EnvModule.cs</c>, GPL-3.0): an explicit switch per section, sky, lighting, stars, fog, clouds, rain, dust and wind;
/// the editing is off until the section is switched on. GPose only.
/// <list type="bullet">
/// <item>On: the section is touched in the baseline (<see cref="WorldBaseline.Touch"/>, its values as found), those values become the plan's
/// for it, unnamed fields included, and the plan names it, so the state copy detour writes them over the game's fresh copy every frame
/// (<see cref="EnvSections.After"/>), keeping the game's fresh values for the restore.</item>
/// <item>Set: one field of a section that is on, in the plan's values only; the game is never read again for it (after a frame its state
/// holds the plan's values) and the baseline keeps the values found at the switch.</item>
/// <item>Off (release): out of the plan first, so the detour stops writing it, then the baseline writes back the game's latest values for it
/// (<see cref="WorldBaseline.Release"/>); the other sections stay on.</item>
/// </list>
/// A section is on while the plan names it and the baseline holds it. Every restore (GPose end, unload, zone change, logout, Release all
/// world) lets the plan go with the hooks, so it turns every section off and leaves no second copy behind; a zone change and logout drop the
/// sections unwritten (the zone brings its own). Nothing here reaches the server: the sections are the client's rendering inputs. No game
/// access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class WorldSectionEdits(WorldBaseline baseline, Func<WorldPlan> plan, Action<WorldPlan> apply, Func<bool> gposing)
{
    public const string NotGPosing = "Enter GPose to change the environment. It resets when you leave GPose.";

    /// <summary>The sections switched on.</summary>
    public WorldParts On => plan().Sections & baseline.Touched & WorldParts.Sections;

    /// <summary>Whether every section of <paramref name="sections"/> (at least one) is on.</summary>
    public bool IsOn(WorldParts sections) => (sections &= WorldParts.Sections) != WorldParts.None && (On & sections) == sections;

    /// <summary>The plan's values, which the sections that are on hold.</summary>
    public EnvLayout Values => plan().Values;

    /// <summary>Switches <paramref name="sections"/> on with their values as found; null, or why not. A section on already keeps its values.</summary>
    public string? SwitchOn(WorldParts sections)
    {
        sections &= WorldParts.Sections;
        if (sections == WorldParts.None)
            return "Name an environment section: sky, lighting, stars, fog, clouds, rain, dust or wind.";
        if (!gposing())
            return NotGPosing;
        var fresh = sections & ~On;
        if (fresh == WorldParts.None)
            return null;
        if (!baseline.Touch(fresh))
            return "Couldn't read the environment.";
        var current = plan();
        var values = current.Values;
        EnvSections.Copy(ref values, baseline.Sections, fresh);
        apply(current with { Sections = current.Sections | fresh, Values = values });
        return null;
    }

    /// <summary>Sets <paramref name="field"/> of <paramref name="section"/>, which must be on, to <paramref name="value"/>; null, or why not.</summary>
    public string? Set(WorldParts section, string field, ReadOnlySpan<float> value)
    {
        if (EnvFields.Find(section, field) is not { } found)
            return $"{EnvFields.Name(section)} has no field '{field}': {string.Join(", ", EnvFields.Of(section).Select(f => f.Name))}.";
        if (!IsOn(section))
            return $"Switch {EnvFields.Name(section)} on first.";
        if (found.Refusal(value) is { } why)
            return why;
        var current = plan();
        var values = current.Values;
        found.Write(ref values, value);
        apply(current with { Values = values });
        return null;
    }

    /// <summary>Switches <paramref name="sections"/> off: out of the plan, then their values written back as the game last copied them.</summary>
    public WorldRestore Release(WorldParts sections, string reason)
    {
        sections &= WorldParts.Sections;
        var current = plan();
        if ((current.Sections & sections) != WorldParts.None)
            apply(current with { Sections = current.Sections & ~sections });
        return baseline.Release(sections, reason);
    }

    /// <summary>
    /// Undo and redo: exactly <paramref name="sections"/> on, holding their part of <paramref name="values"/>; the others released
    /// (<see cref="Release"/>). Null, or why not.
    /// </summary>
    public string? Put(WorldParts sections, in EnvLayout values, string reason)
    {
        sections &= WorldParts.Sections;
        if ((On & ~sections) is var off and not WorldParts.None)
            Release(off, reason);
        if (sections == WorldParts.None)
            return null;
        if (SwitchOn(sections) is { } why)
            return why;
        var current = plan();
        var next = current.Values;
        EnvSections.Copy(ref next, values, sections);
        apply(current with { Values = next });
        return null;
    }
}
