namespace InstantPose.Game;

/// <summary>
/// The water freeze and the house's brightness and SSAO (p6-map rows 133 and 134, decision 3: no unnamed water floats), Ktisis's design
/// (<c>Interface/Components/Environment/Editors/WaterEditor.cs</c> and <c>Services/Data/HousingDataService.cs</c>, GPL-3.0) with Brio's
/// brightness setter (<c>Capabilities/World/Environment/SkyEditorCapability.cs</c>, GPL-3.0). GPose only.
/// <list type="bullet">
/// <item>Water: frozen, the plan says so and the water hook, on only then, skips the game's water update (as both plugins do); unfrozen, out
/// of the plan (the hook off) and the baseline lets it go. Nothing is written.</item>
/// <item>House, only in a housing interior: the brightness writes the runtime target with a transition (both plugins' setter); the SSAO calls
/// the game's own function (Ktisis's, called, never hooked; offline it writes only <c>IndoorTerritory.SSAOEnable</c> and one byte of a global
/// object). Each is touched first, so the baseline keeps the value found and puts it back on a release, GPose end and unload, and drops it on
/// a zone change and logout (the interior is gone). The saved fields (<c>Saved*</c>, <c>InvertedBrightness</c>) and <c>GroupPoseModule</c> are
/// never written: <see cref="IWorldGame"/> has no way to.</item>
/// </list>
/// Every refusal comes before the touch, so a part is never touched without its write. Nothing here reaches the server: the water update and
/// the house's runtime fields are the client's rendering. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="waterProblem">Why the water can't be frozen (its hook unavailable), or null.</param>
/// <param name="ssaoProblem">Why the SSAO can't be set (the game's function not found), or null.</param>
internal sealed class WorldWaterHousing(IWorldGame game, WorldBaseline baseline, Func<WorldPlan> plan, Action<WorldPlan> apply, Func<bool> gposing,
    Func<string?> waterProblem, Func<string?> ssaoProblem)
{
    public const string NotGPosing = "Enter GPose to change the water or house lighting. They reset when you leave GPose.";

    public const string NotInside = "Go inside a house, apartment or private chamber to change its brightness and ambient occlusion.";

    /// <summary>The brightness range, both plugins' slider: the game's own levels run from 1 (brightest) down by 0.2 to 0.</summary>
    public const float MinBrightness = 0f, MaxBrightness = 1f;

    /// <summary>
    /// The transition speed from <paramref name="current"/> to <paramref name="target"/>: both plugins' setters (Brio
    /// <c>SkyEditorCapability.cs:35</c>, Ktisis <c>HousingDataService.cs:34</c>), used for the set and the put back alike. Their resets use the
    /// opposite sign (<c>Math.Sign(current - target)</c>); which one the game honours is p6-map open check 7, and this one line follows it.
    /// </summary>
    public static float Speed(float current, float target) => target - current;

    /// <summary>Whether the water is frozen.</summary>
    public bool WaterFrozen => plan().WaterFrozen && (baseline.Touched & WorldParts.Water) != 0;

    /// <summary>The house's parts changed and not given back yet.</summary>
    public WorldParts HousingTouched => baseline.Touched & WorldParts.Housing;

    /// <summary>The house's runtime brightness target now (not the eased current value), or null outside a housing interior.</summary>
    public float? BrightnessTarget => game.ReadHousing()?.BrightnessTarget;

    /// <summary>Whether the house's SSAO is on now, or null outside a housing interior.</summary>
    public bool? Ssao => game.ReadHousing()?.SSAOEnable;

    /// <summary>Why the house can't be changed now (not in GPose, not inside), or null.</summary>
    public string? HousingProblem() => !gposing() ? NotGPosing : game.ReadHousing() == null ? NotInside : null;

    /// <summary>Freezes the water; null, or why not. Frozen already, nothing changes.</summary>
    public string? Freeze()
    {
        if (!gposing())
            return NotGPosing;
        if (waterProblem() is { } why)
            return why;
        if (WaterFrozen)
            return null;
        if (!baseline.Touch(WorldParts.Water))
            return "The water can't be frozen.";
        apply(plan() with { WaterFrozen = true });
        return null;
    }

    /// <summary>Unfreezes the water: out of the plan (the hook off), then the baseline lets it go.</summary>
    public WorldRestore Unfreeze(string reason)
    {
        if (plan().WaterFrozen)
            apply(plan() with { WaterFrozen = false });
        return baseline.Release(WorldParts.Water, reason);
    }

    /// <summary>Moves the house's brightness to <paramref name="value"/> (0 to 1); null, or why not.</summary>
    public string? SetBrightness(float value)
    {
        if (HousingProblem() is { } why)
            return why;
        if (!float.IsFinite(value) || value < MinBrightness || value > MaxBrightness)
            return $"Brightness must be between {MinBrightness} and {MaxBrightness}.";
        if ((HousingTouched & WorldParts.Brightness) == 0 && !baseline.Touch(WorldParts.Brightness))
            return NotInside;
        game.WriteBrightness(value);
        return null;
    }

    /// <summary>Turns the house's SSAO on or off through the game's function; null, or why not.</summary>
    public string? SetSsao(bool on)
    {
        if (HousingProblem() is { } why)
            return why;
        if (ssaoProblem() is { } missing)
            return missing;
        if ((HousingTouched & WorldParts.Ssao) == 0 && !baseline.Touch(WorldParts.Ssao))
            return NotInside;
        game.WriteSsao(on);
        return null;
    }

    /// <summary>Gives the house back: the brightness and SSAO as found (or only the <paramref name="parts"/> named), while the interior is still the one they were found in.</summary>
    public WorldRestore ReleaseHousing(string reason, WorldParts parts = WorldParts.Housing) => baseline.Release(parts & WorldParts.Housing, reason);
}
