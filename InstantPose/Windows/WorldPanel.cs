using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The World tab (P6.2 to P6.4a): Release all world on top, then the time and the weather, each with its lock,
/// its value and its release (<see cref="WorldLocks"/>). The time is Brio's time widget (<c>UI/Widgets/World/TimeWeatherWidget.cs</c>,
/// GPL-3.0): the Eorzea time of day to the minute and the day of the month, here keeping the month and year (<see cref="EorzeaClock"/>), and a
/// change locks the time. The weather is Ktisis's weather picker (<c>Interface/Components/Environment/WeatherSelect.cs</c>, GPL-3.0): the zone's
/// weathers with their icons, and Brio's id field (only the zone's are taken); a pick locks the weather. The values are the game's, read every
/// frame, so the game's own time and the zone's weather show while unlocked. Then the water freeze and, inside a housing interior, the house's
/// brightness and SSAO (<see cref="WorldWaterHousing"/>). Below them the environment sections
/// (<see cref="WorldSectionEdits"/>), Ktisis's editors (<c>Interface/Components/Environment/Editors/*.cs</c>, GPL-3.0): each with its switch
/// (the editing is off until it is on, and on takes the section's values as they are), its fields from <see cref="EnvFields"/> (colours as
/// colour pickers, numbers as sliders, textures through <see cref="EnvTexturePicker"/>) and its release. While a section is off its fields
/// show the game's values; on, the values it holds. Everything goes back when GPose ends, on a zone change and on logout.
/// </summary>
internal sealed class WorldPanel(ITextureProvider textures, Action closeOnEscape)
{
    private const string ReleasedHere = "released in the World tab";

    private readonly EnvTexturePicker picker = new(textures, closeOnEscape);
    private string? problem;
    // The id field's value while typed; set on Enter.
    private int weatherId;
    private bool weatherIdTyping;

    public void Draw(PoseSession session)
    {
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.CloudSun, "Not in GPose", "Enter GPose to set the time, the weather and the environment. They go back as they were when GPose ends.");
            return;
        }
        var locks = session.WorldLocks;
        if (Ui.IconTextButton(FontAwesomeIcon.Undo, "Release all world", "Puts back everything set here: the game's own time comes back, the zone's weather comes back, the water moves again, the house's brightness and SSAO go back and every environment section is switched off.",
                enabled: session.WorldBaseline.Touched != WorldParts.None))
        {
            locks.ReleaseAll(ReleasedHere);
            problem = null;
        }
        Ui.HintWrapped("Only your screen changes, never the server or a saved file. Everything here goes back when GPose ends, on a zone change and on logout.");
        if (problem != null)
            Ui.Banner("world-problem", Severity.Warning, problem);
        DrawTime(session, locks);
        DrawWeather(session, locks);
        DrawWater(session, session.WorldWaterHousing);
        DrawHouse(session, session.WorldWaterHousing);
        DrawSections(session);
    }

    /// <summary>Ktisis's water switch: frozen, the game's water update is skipped; nothing else (its unnamed floats wait for names, p6-map decision 3).</summary>
    private void DrawWater(PoseSession session, WorldWaterHousing water)
    {
        var frozen = water.WaterFrozen;
        Ui.SectionHeader("Water", frozen ? "Frozen" : "Moving");
        if (ImGui.Checkbox("Freeze the water##world-water", ref frozen))
            problem = frozen ? water.Freeze() : Released(water.Unfreeze(ReleasedHere));
        Ui.Tooltip("Stops the water's waves and flow where they are. Off, the water moves again.");
        if (session.WorldHooks.WaterHook.State == HookState.Unavailable)
            Ui.Banner("world-water-hook", Severity.Warning, $"The water update hook is unavailable ({session.WorldHooks.WaterHook.Reason}): the water can't be frozen.");
    }

    /// <summary>
    /// The house's brightness (both plugins' slider, 0 to 1) and SSAO (Ktisis's checkbox), only inside a housing interior; the values shown are
    /// the game's, read every frame. The saved settings are never changed.
    /// </summary>
    private void DrawHouse(PoseSession session, WorldWaterHousing water)
    {
        var touched = water.HousingTouched;
        var house = session.WorldState.ReadHousing();
        Ui.SectionHeader("House", house == null ? "Not inside" : touched != WorldParts.None ? "Changed" : "The house's");
        if (house is not { } h)
        {
            Ui.HintWrapped(WorldWaterHousing.NotInside);
            return;
        }
        var brightness = h.BrightnessTarget;
        Ui.Label("Brightness", "The house's lighting, 0 (darkest) to 1 (brightest); the game's own levels are steps of 0.2. Goes back when GPose ends.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##world-brightness", ref brightness, WorldWaterHousing.MinBrightness, WorldWaterHousing.MaxBrightness, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            problem = water.SetBrightness(brightness);
        var ssao = h.SSAOEnable;
        var ssaoMissing = session.WorldHooks.SsaoProblem;
        using (Ui.Disabled(ssaoMissing != null))
        {
            if (ImGui.Checkbox("Ambient occlusion (SSAO)##world-ssao", ref ssao))
                problem = water.SetSsao(ssao);
        }
        Ui.Tooltip("The soft shadows in corners and under furniture, through the game's own switch. Goes back when GPose ends.");
        if (ssaoMissing != null)
            Ui.Banner("world-ssao-function", Severity.Warning, ssaoMissing);
        if (Ui.IconTextButton(FontAwesomeIcon.Undo, "Put the house back", "The brightness and SSAO as they were before you changed them here.", enabled: touched != WorldParts.None))
            problem = Released(water.ReleaseHousing(ReleasedHere));
        Ui.HintWrapped("Only the house as you see it now changes: its saved settings stay as they are.");
    }

    private void DrawTime(PoseSession session, WorldLocks locks)
    {
        var locked = locks.TimeLocked;
        Ui.SectionHeader("Time", locked ? "Locked" : "The game's");
        if (session.WorldState.Clock() is not { } clock)
        {
            Ui.Hint("The Eorzea clock can't be read.");
            return;
        }
        var time = locks.HeldTime ?? clock.Shown;
        if (Ui.IconButton("world-time-lock", locked ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen,
                locked ? "Locked. Click to give the time back to the game." : "Click to lock the time shown."))
            problem = locked ? Released(locks.ReleaseTime(ReleasedHere)) : locks.LockTime();
        ImGui.SameLine();
        var minute = EorzeaClock.MinuteOfDay(time);
        Ui.Hint($"Eorzea {EorzeaClock.Text(minute)}, day {EorzeaClock.DayOfMonth(time)} of month {EorzeaClock.MonthOfYear(time)}, year {EorzeaClock.YearOf(time)}");

        Ui.Label("Time of day", "The Eorzea time, to the minute. A change locks the time. Ctrl+click to type the minute of the day (0 to 1439).");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderInt("##world-minute", ref minute, 0, EorzeaClock.MinutesPerDay - 1, EorzeaClock.Text(minute), ImGuiSliderFlags.AlwaysClamp))
            problem = locks.SetMinute(minute);
        var day = EorzeaClock.DayOfMonth(time);
        Ui.Label("Day", $"The day of the month, 1 to {EorzeaClock.DaysPerMonth}. A change locks the time; the month and year stay.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderInt("##world-day", ref day, 1, EorzeaClock.DaysPerMonth, $"Day %d of {EorzeaClock.DaysPerMonth}", ImGuiSliderFlags.AlwaysClamp))
            problem = locks.SetDay(day);
        if (Ui.IconTextButton(FontAwesomeIcon.Play, "Give the time back", "Puts the game's time override back as it was when the time was locked (in GPose, the game's own GPose time).", enabled: locked))
            problem = Released(locks.ReleaseTime(ReleasedHere));
        // The lock writes the override once per change: one the game changed since shows here (p6-map open check 2).
        if (locks.HeldTime is { } held && clock.Override != new WorldTime(held, true))
            Ui.Banner("world-time-changed", Severity.Warning, "The game changed its time override since it was locked: the time may run again.");
    }

    private void DrawWeather(PoseSession session, WorldLocks locks)
    {
        var locked = locks.WeatherLocked;
        Ui.SectionHeader("Weather", locked ? "Locked" : "The zone's");
        if (session.WorldState.Weather() is not { } weather)
        {
            Ui.Hint("The weather can't be read.");
            return;
        }
        var shown = locks.HeldWeather ?? weather.Shown.Active;
        if (Ui.IconButton("world-weather-lock", locked ? FontAwesomeIcon.Lock : FontAwesomeIcon.LockOpen,
                locked ? "Locked. Click to let the zone pick its weather again." : "Click to hold the weather shown."))
            problem = locked ? Released(locks.ReleaseWeather(ReleasedHere)) : locks.LockWeather();
        ImGui.SameLine();
        DrawPicker(session, locks, weather.Zone, shown);

        Ui.Label("Id", "One of this zone's weathers by its number; Enter holds it. A weather from outside the zone's list is refused: it can turn the screen black.");
        if (!weatherIdTyping)
            weatherId = shown;
        ImGui.SetNextItemWidth(120 * Theme.Current.Metrics.Scale);
        if (ImGui.InputInt("##world-weather-id", ref weatherId, 0, 0, flags: ImGuiInputTextFlags.EnterReturnsTrue))
            problem = weatherId is > 0 and <= byte.MaxValue ? locks.SetWeather((byte)weatherId) : $"Weather {weatherId} isn't a weather id (1 to 255).";
        weatherIdTyping = ImGui.IsItemActive();
        if (Ui.IconTextButton(FontAwesomeIcon.Play, "Let the zone pick", "Lets the weather go: the zone's own weather comes back.", enabled: locked))
            problem = Released(locks.ReleaseWeather(ReleasedHere));
        if (weather.Zone.Length == 0)
            Ui.HintWrapped("This zone lists no weathers of its own.");
        if (session.WorldHooks.UpdateHook.State == HookState.Unavailable)
            Ui.Banner("world-update-hook", Severity.Warning, $"The environment update hook is unavailable ({session.WorldHooks.UpdateHook.Reason}): a locked weather doesn't hold.");
    }

    /// <summary>Ktisis's weather combo: the zone's weathers with their icons, and the one shown when it isn't the zone's.</summary>
    private void DrawPicker(PoseSession session, WorldLocks locks, byte[] zone, byte shown)
    {
        var size = new Vector2(ImGui.GetFrameHeight());
        Icon(session, shown, size);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (!ImGui.BeginCombo("##world-weather", Name(session, shown), ImGuiComboFlags.HeightLarge))
            return;
        closeOnEscape();
        byte[] ids = zone.Contains(shown) || shown == 0 ? zone : [.. zone, shown];
        foreach (var id in ids)
        {
            Icon(session, id, size);
            ImGui.SameLine();
            var label = zone.Contains(id) ? Name(session, id) : $"{Name(session, id)} (not this zone's)";
            if (ImGui.Selectable($"{label}##world-weather-{id}", id == shown))
                problem = locks.SetWeather(id);
        }
        if (ids.Length == 0)
            Ui.Hint("This zone lists no weathers; type an id below.");
        ImGui.EndCombo();
    }

    private void Icon(PoseSession session, byte id, Vector2 size)
    {
        if (session.WeatherSheet.Find(id) is { Icon: > 0 } entry)
            ImGui.Image(textures.GetFromGameIcon(new GameIconLookup(entry.Icon)).GetWrapOrEmpty().Handle, size);
        else
            ImGui.Dummy(size);
    }

    private static string Name(PoseSession session, byte id) =>
        id == 0 ? "No weather" : session.WeatherSheet.Find(id) is { } entry ? $"{entry.Name} ({id})" : $"Weather {id}";

    /// <summary>The environment sections, each folded under its own header.</summary>
    private void DrawSections(PoseSession session)
    {
        var edits = session.WorldSections;
        var on = edits.On;
        Ui.SectionHeader("Environment", on == WorldParts.None ? "The game's" : $"{EnvFields.Sections.Count(section => (on & section) != 0)} on");
        Ui.HintWrapped("Switch a section on to hold its values as they are now and change them; off gives the game's own back.");
        if (session.WorldState.ReadSections() is not { } live)
        {
            Ui.Hint("The environment state can't be read.");
            return;
        }
        if (session.WorldHooks.CopyHook.State == HookState.Unavailable)
            Ui.Banner("world-copy-hook", Severity.Warning, $"The environment state copy hook is unavailable ({session.WorldHooks.CopyHook.Reason}): a section switched on doesn't hold.");
        var held = edits.Values;
        foreach (var section in EnvFields.Sections)
            DrawSection(session, edits, section, live, held);
    }

    /// <summary>Ktisis's editor for one section: its switch and release, then its fields, off until the switch is on.</summary>
    private void DrawSection(PoseSession session, WorldSectionEdits edits, WorldParts section, EnvLayout live, EnvLayout held)
    {
        var name = EnvFields.Name(section);
        var on = edits.IsOn(section);
        if (!ImGui.CollapsingHeader($"{EnvFields.Title(section)}{(on ? " (on)" : string.Empty)}###world-section-{name}"))
            return;
        ImGui.PushID($"world-section-{name}");
        var enabled = on;
        if (ImGui.Checkbox("Override", ref enabled))
            problem = enabled ? edits.SwitchOn(section) : Released(edits.Release(section, ReleasedHere));
        Ui.Tooltip(on ? "On: the values below hold. Click to give the game's own back." : "Click to hold this section's values as they are now and change them.");
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Undo, "Release", "Switches the section off: the game's own values come back.", enabled: on))
            problem = Released(edits.Release(section, ReleasedHere));
        var shown = on ? held : live;
        using (Ui.Disabled(!on))
        {
            foreach (var field in EnvFields.Of(section))
                DrawField(session, edits, field, shown, on);
        }
        ImGui.PopID();
    }

    /// <summary>One field: a colour picker, a slider (Ctrl+click types a value past its range) or a texture; a change goes to the section's held values.</summary>
    private void DrawField(PoseSession session, WorldSectionEdits edits, EnvField field, in EnvLayout shown, bool on)
    {
        var value = field.Read(shown);
        Ui.Label(field.Label, field.Help);
        ImGui.SetNextItemWidth(-1);
        var id = $"##{field.Name}";
        var changed = false;
        switch (field.Kind)
        {
            case EnvFieldKind.Color3:
                var rgb = new Vector3(value[0], value[1], value[2]);
                if (ImGui.ColorEdit3(id, ref rgb, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr))
                {
                    value = [rgb.X, rgb.Y, rgb.Z];
                    changed = true;
                }
                break;
            case EnvFieldKind.Color4:
                var rgba = new Vector4(value[0], value[1], value[2], value[3]);
                if (ImGui.ColorEdit4(id, ref rgba, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.Hdr | ImGuiColorEditFlags.AlphaBar))
                {
                    value = [rgba.X, rgba.Y, rgba.Z, rgba.W];
                    changed = true;
                }
                break;
            case EnvFieldKind.Texture:
                if (picker.Draw(field.Name, field.Textures!.Value, (uint)value[0], on, session.GameFileExists) is { } picked)
                {
                    value = [picked];
                    changed = true;
                }
                break;
            case EnvFieldKind.Angle:
                changed = ImGui.SliderFloat(id, ref value[0], field.Min, field.Max, "%.1f°");
                break;
            default:
                changed = ImGui.SliderFloat(id, ref value[0], field.Min, field.Max, "%.3f");
                break;
        }
        if (changed && on)
            problem = edits.Set(field.Section, field.Name, value);
    }

    /// <summary>A release's problem: one part that couldn't be written back, else none.</summary>
    private static string? Released(WorldRestore result) =>
        result.Dropped != WorldParts.None ? $"{result.Dropped} couldn't be put back; see the log." : null;
}
