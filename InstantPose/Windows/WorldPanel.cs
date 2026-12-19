using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The World editor (P6.2 to P6.4b, P6.7; laid out again in U6): Reset all on top with Copy and Paste (the clipboard's record, applied
/// through the same classes, <see cref="EnvironmentRecords"/>), then the time and the weather, each with its lock toggle (unlocking restores
/// the game's value) and its value (<see cref="WorldLocks"/>). The time is Brio's time widget (<c>UI/Widgets/World/TimeWeatherWidget.cs</c>,
/// GPL-3.0): the Eorzea time of day to the minute and the day of the month, here keeping the month and year (<see cref="EorzeaClock"/>), and a
/// change locks the time. The weather is Ktisis's weather picker (<c>Interface/Components/Environment/WeatherSelect.cs</c>, GPL-3.0): the zone's
/// weathers with their icons, and Brio's id field (only the zone's are taken); a pick locks the weather. The values are the game's, read every
/// frame, so the game's own time and the zone's weather show while unlocked. Then the water freeze and, only inside a housing interior, the
/// house's brightness and SSAO (<see cref="WorldWaterHousing"/>), then the void (<see cref="WorldVoid"/>) and the stage on it
/// (<see cref="WorldStage"/>), the studio sets (<see cref="StudioSets"/>), then the festivals folded
/// (<see cref="WorldFestivalEdits"/>), Brio's festival widget (<c>UI/Widgets/World/FestivalWidget.cs</c> and <c>UI/Controls/Selectors/FestivalSelector.cs</c>, GPL-3.0),
/// then the height fog (<see cref="HeightFogSettings"/>, drawn by the native post-processing pass; it was the Effects panel's). Below them the environment
/// sections folded (<see cref="WorldSectionEdits"/>), Ktisis's editors (<c>Interface/Components/Environment/Editors/*.cs</c>, GPL-3.0): each with
/// its Override toggle (the editing is off until it is on, on takes the section's values as they are, off restores the game's), and its fields
/// from <see cref="EnvFields"/> (colours as colour pickers, numbers as sliders, textures through <see cref="EnvTexturePicker"/>). While a section is off its fields
/// show the game's values; on, the values it holds. Everything goes back when GPose ends, on a zone change and on logout. The main window draws
/// this when the Scene window's World row is picked (U2); the scene files and the reference images moved to the Scene window and the main
/// window's header. Under Reset all, Copy and Paste, the environment presets folded (<see cref="EnvironmentPresetStore"/>): saved by name with
/// the fog when it is on, built-in ones first, applied so they replace the environment (and the fog, when they hold one). In a GPose
/// Together lobby where another member has control of the scene and you follow it (<see cref="PoseSession.SceneHeldBy"/>), everything the
/// lobby shares (Reset all, Paste, a preset's Apply, the time, the weather, the water, the void, the stage's show, duty, radius, duty sky,
/// layers and move, the studio set's place, removal, variants and lights, the fog but its debug view, and the environment sections) is greyed
/// with the refusal as its tooltip, under one banner with Request control that stays above the scrolling editor (<see cref="DrawHeldBanner"/>); the house, the festivals, the fog's debug view and the
/// stage's floor, ground, lights, duty weather and animated states stay yours.
/// </summary>
internal sealed class WorldPanel(ITextureProvider textures, IDataManager data, Action closeOnEscape) : IDisposable
{
    private const string ReleasedHere = "released in the World editor";
    private const string AsInTheSet = "As in the set";
    private static readonly string[] FogDebugNames = ["Final", "Fog only"];

    private readonly EnvTexturePicker picker = new(textures, data, closeOnEscape);
    private string? problem;
    // Why the stage's last show, switch or move was refused.
    private string? stageProblem;
    // The stage radius while its slider is dragged; set when it is let go.
    private float? stageRadius;
    // The Stage section's duty zone id (0: none typed), following the stage shown (by its id, last seen), and the duty picker's search.
    private int stageTerritory;
    private string? stageShownId;
    private string stageSearch = string.Empty;
    // The id field's value while typed; set on Enter.
    private int weatherId;
    private bool weatherIdTyping;
    private string festivalSearch = string.Empty;
    // The studio set picked in the combo, by name.
    private string? studioLayout;

    // The presets: the name typed for Save, the one being renamed and its new name.
    private string presetName = string.Empty;
    private string? presetRenaming;
    private string presetRenameText = string.Empty;

    public void Draw(PoseSession session)
    {
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.CloudSun, "Not in GPose", "Enter GPose to change the time, weather and environment.");
            return;
        }
        var locks = session.WorldLocks;
        var held = Held(session);
        var fog = session.PostFx.HeightFog;
        if (Ui.IconTextButton(FontAwesomeIcon.UndoAlt, "Reset all",
                held ?? "Reset the time, weather, water, house, festivals and environment to the game's, turn off the fog, show the zone again and remove the studio set.",
                enabled: held == null && (session.WorldBaseline.Touched != WorldParts.None || session.WorldVoid.On || session.StudioSets.Layout != null || fog.Enabled)))
        {
            locks.ReleaseAll(ReleasedHere);
            session.WorldVoid.Restore(ReleasedHere);
            session.StudioSets.Clear(ReleasedHere);
            if (fog.Enabled)
                session.PostFx.SetHeightFog(fog with { Enabled = false });
            problem = null;
        }
        DrawCopyPaste(session, locks, held);
        Ui.HelpTip("Only you see these changes, and GPose Together members while you have control. They reset when you leave GPose, change zone or log out.");
        if (problem != null)
            Ui.Banner("world-problem", Severity.Warning, problem);
        DrawPresets(session, held);
        DrawTime(session, locks);
        DrawWeather(session, locks);
        DrawWater(session, session.WorldWaterHousing);
        DrawHouse(session, session.WorldWaterHousing);
        DrawVoid(session, session.WorldVoid);
        DrawStage(session);
        DrawStudio(session, session.StudioSets);
        DrawFestivals(session.Festivals);
        DrawFog(session);
        DrawSections(session);
    }

    /// <summary>
    /// While another GPose Together member has control of the scene (<see cref="PoseSession.SceneHeldBy"/>): one line at the top of a section
    /// saying who, with Request control (greyed once asked); the caller greys the section's shared controls with the refusal as their tooltip.
    /// The refusal, or null. Drawn by the Lights folder panel's Darken surroundings and the shader lights' editor; the World editor uses
    /// <see cref="Held"/> under its one banner.
    /// </summary>
    internal static string? DrawHeld(PoseSession session, string id)
    {
        if (session.SceneHeldBy() is not { } held || session.TogetherLocks is not { } together)
            return null;
        ImGui.PushID(id);
        ImGui.AlignTextToFramePadding();
        Ui.Icon(FontAwesomeIcon.Crown, Theme.Current.Palette.Accent);
        ImGui.SameLine();
        Ui.Hint($"{together.SceneHolder()} has control.");
        var asking = together.Asking;
        var label = asking ? "Asked for control" : "Request control";
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Crown, label));
        if (Ui.IconTextButton(FontAwesomeIcon.Crown, label, "You get control at once: the environment, fog, studio set, stage, void mode and shader lights follow you.", enabled: !asking))
            together.RequestControl();
        ImGui.PopID();
        return held;
    }

    /// <summary>The refusal while another GPose Together member has control of the scene, drawing nothing (the World editor's sections; its banner is <see cref="DrawHeldBanner"/>).</summary>
    internal static string? Held(PoseSession session) =>
        session.TogetherLocks != null ? session.SceneHeldBy() : null;

    /// <summary>
    /// The World editor's one control banner, drawn by the Scene window above the editor's scrolling area so it stays in view: a tinted box
    /// saying who has control, with Request control (greyed once asked). Nothing while you have control or aren't in a lobby.
    /// </summary>
    internal static void DrawHeldBanner(PoseSession session)
    {
        if (Held(session) == null || session.TogetherLocks is not { } together)
            return;
        var p = Theme.Current.Palette;
        var m = Theme.Current.Metrics;
        var style = ImGui.GetStyle();
        var padding = new Vector2(8, 5) * m.Scale;
        var text = $"{together.SceneHolder()} has control. Shared settings are greyed until you have it.";
        var asking = together.Asking;
        var label = asking ? "Asked for control" : "Request control";
        var iconWidth = UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Crown, string.Empty);
        var lineWidth = iconWidth + style.ItemSpacing.X + ImGui.CalcTextSize(text).X + style.ItemSpacing.X + UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Crown, label);
        var rows = lineWidth <= ImGui.GetContentRegionAvail().X - padding.X * 2 ? 1 : 2;
        var height = rows * ImGui.GetFrameHeight() + (rows - 1) * style.ItemSpacing.Y + padding.Y * 2;
        using var _style = Style.Override()
            .Colour(ImGuiCol.ChildBg, p.InfoTint)
            .Colour(ImGuiCol.Border, p.Accent)
            .Var(ImGuiStyleVar.ChildRounding, m.FrameRounding)
            .Var(ImGuiStyleVar.ChildBorderSize, 1f)
            .Var(ImGuiStyleVar.WindowPadding, padding);
        if (ImGui.BeginChild("world-held-banner", new Vector2(0, height), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse))
        {
            ImGui.AlignTextToFramePadding();
            Ui.Icon(FontAwesomeIcon.Crown, p.Accent);
            ImGui.SameLine();
            ImGui.TextUnformatted(text);
            if (rows == 1)
                ImGui.SameLine();
            if (Ui.IconTextButton(FontAwesomeIcon.Crown, label, "You get control at once: the environment, fog, studio set, stage, void mode and shader lights follow you.", enabled: !asking))
                together.RequestControl();
        }
        ImGui.EndChild();
    }

    /// <summary>
    /// Copy and Paste environment (P6.7, <see cref="EnvironmentRecords"/>): what is held here (the locked time, the held weather, the switched-on
    /// sections, the water freeze, the fog when it is on; not the house or the festivals, which belong to a place) as text on the clipboard, and a
    /// record from the clipboard applied: only what it holds is set (a paste without fog leaves the fog, and your debug view is kept), a part
    /// refused (a weather this zone lacks) is named and the rest still set. Paste is greyed
    /// while another member has control of the scene (<paramref name="held"/>).
    /// </summary>
    private void DrawCopyPaste(PoseSession session, WorldLocks locks, string? held)
    {
        var fog = session.PostFx.HeightFog;
        var holds = Holds(session) || fog.Enabled;
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Copy, "Copy"));
        if (Ui.IconTextButton(FontAwesomeIcon.Copy, "Copy", holds
                    ? "Copy the locked time, weather, water, environment overrides and fog to the clipboard."
                    : EnvironmentPresetStore.Empty,
                enabled: holds))
        {
            var record = EnvironmentRecords.From(locks, session.WorldSections, session.WorldWaterHousing);
            if (EnvironmentRecords.ToText(record, out problem, fog) is { } text)
                ImGui.SetClipboardText(text);
        }
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Paste, "Paste"));
        if (Ui.IconTextButton(FontAwesomeIcon.Paste, "Paste", held ?? "Apply copied world settings. A weather this zone doesn't have is skipped.", enabled: held == null))
        {
            if (EnvironmentRecords.FromText(ImGui.GetClipboardText() ?? string.Empty, out var pastedFog, out problem) is { } record)
            {
                var applied = EnvironmentRecords.Apply(record, session.GPose.IsGPosing, locks, session.WorldSections, session.WorldWaterHousing);
                var notes = applied.Notes.ToList();
                // Outside GPose the environment's own note already says so.
                if (pastedFog != null && (session.GPose.IsGPosing || !record.HoldsAnything) &&
                    FogActions.Set(session, pastedFog with { DebugView = fog.DebugView }) is { } fogWhy)
                    notes.Add($"Fog: {fogWhy}");
                problem = notes.Count > 0 ? string.Join("\n", notes) : null;
            }
        }
    }

    /// <summary>Whether the World editor holds anything a record keeps: the locked time or weather, a section switched on or the water frozen.</summary>
    private static bool Holds(PoseSession session) =>
        session.WorldLocks.TimeLocked || session.WorldLocks.WeatherLocked || session.WorldSections.On != WorldParts.None || session.WorldWaterHousing.WaterFrozen;

    /// <summary>
    /// The environment presets, as the light editor's presets: a name and Save (what Copy copies, and the fog when it is on, replacing a preset
    /// of that name), then the built-in presets (Apply only) and the user's (Apply, Rename, Delete confirmed). Apply replaces the environment:
    /// what the preset doesn't hold is restored first (<see cref="EnvironmentPresetStore.Apply"/>), the fog left as it is when it has none
    /// (<see cref="EnvironmentPresetStore.FogAfter"/>), greyed while another member has control of the scene
    /// (<paramref name="held"/>). The file's problem, and a test's unsaved changes, show above.
    /// </summary>
    private void DrawPresets(PoseSession session, string? held)
    {
        var store = session.EnvironmentPresets;
        var count = store.BuiltIn.Count + store.Presets.Count;
        if (!ImGui.CollapsingHeader($"Environment presets ({count})###world-presets"))
            return;
        if (store.Unsaved)
            Ui.Hint("Test changes, not saved.");
        if (store.Problem is { } stored)
            Ui.Banner("world-preset-store", Severity.Warning, stored);
        var buttonWidth = UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Save, "Replace");
        ImGui.SetNextItemWidth(MathF.Max(80 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - buttonWidth - ImGui.GetStyle().ItemSpacing.X));
        var enter = ImGui.InputTextWithHint("##world-preset-name", "Preset name", ref presetName, EnvironmentPresetStore.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
        UiHelpers.SameLineIfFits(buttonWidth);
        var refusal = Holds(session) || session.PostFx.HeightFog.Enabled ? EnvironmentPresetStore.NameProblem(presetName) : EnvironmentPresetStore.Empty;
        var replaces = refusal == null && store.Find(presetName) != null;
        if (Ui.IconTextButton(FontAwesomeIcon.Save, replaces ? "Replace##world-preset-save" : "Save##world-preset-save",
                refusal ?? (replaces ? $"Replace the preset {presetName.Trim()} with the locked time, weather, water, overrides and fog."
                    : "Save the locked time, weather, water, environment overrides and fog as a preset."),
                enabled: refusal == null) || enter && refusal == null)
            problem = EnvironmentPresetActions.Save(session, presetName).Problem;
        if (count == 0)
        {
            Ui.Hint("No environment presets yet.");
            return;
        }
        if (!ImGui.BeginTable("world-presets", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        ImGui.TableSetupColumn("Preset", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed);
        foreach (var preset in store.BuiltIn)
            DrawPresetRow(session, preset, true, held);
        // A copy: a click may rename or delete one.
        foreach (var preset in store.Presets.ToArray())
            DrawPresetRow(session, preset, false, held);
        ImGui.EndTable();
    }

    /// <summary>One preset's row: its name (what it sets as the tooltip) and Apply (greyed while <paramref name="held"/>); a user's preset also Rename and Delete.</summary>
    private void DrawPresetRow(PoseSession session, EnvironmentPreset preset, bool builtIn, string? held)
    {
        var store = session.EnvironmentPresets;
        var record = preset.Record;
        ImGui.PushID($"{(builtIn ? "world-builtin" : "world-preset")}-{preset.Name}");
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(builtIn ? $"{preset.Name} (built-in)" : preset.Name);
        var parts = (record.Time != null ? WorldParts.Time : WorldParts.None) | (record.Weather != null ? WorldParts.Weather : WorldParts.None)
                    | record.Sections.Aggregate(WorldParts.None, (all, section) => all | section.Section) | (record.WaterFrozen ? WorldParts.Water : WorldParts.None);
        var sets = parts == WorldParts.None ? "the fog" : preset.Fog != null ? $"{EnvFields.Titles(parts)} and the fog" : EnvFields.Titles(parts);
        Ui.Tooltip($"Sets {sets}.");
        ImGui.TableNextColumn();
        if (Ui.IconButton("apply", FontAwesomeIcon.Check, held ?? "Apply this preset. Time, weather, water and sections it doesn't hold are restored.",
                enabled: held == null))
        {
            var (applied, why) = EnvironmentPresetActions.Apply(session, preset.Name, builtIn, ReleasedHere);
            problem = why ?? (applied!.Notes.Count > 0 ? string.Join("\n", applied.Notes) : null);
        }
        if (!builtIn)
        {
            ImGui.SameLine();
            if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename"))
            {
                presetRenaming = preset.Name;
                presetRenameText = preset.Name;
                ImGui.OpenPopup("rename-world-preset");
            }
            if (presetRenaming == preset.Name && ImGui.BeginPopup("rename-world-preset"))
            {
                closeOnEscape();
                if (ImGui.IsWindowAppearing())
                    ImGui.SetKeyboardFocusHere();
                ImGui.SetNextItemWidth(200 * Theme.Current.Metrics.Scale);
                var done = ImGui.InputTextWithHint("##rename-world-preset-text", preset.Name, ref presetRenameText, EnvironmentPresetStore.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
                if (ImGui.Button("Rename##rename-world-preset-apply") || done)
                {
                    problem = store.Rename(preset.Name, presetRenameText);
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
            ImGui.SameLine();
            if (Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete", danger: true))
                ImGui.OpenPopup("delete-world-preset");
            if (UiHelpers.ConfirmPopup("delete-world-preset", $"Delete the environment preset {preset.Name}?", "Delete", closeOnEscape))
                problem = store.Delete(preset.Name);
        }
        ImGui.PopID();
    }

    /// <summary>
    /// Brio's festival widget, folded under a header that counts the festivals on: each with its phase (a combo of the list's phases) and a
    /// button that takes it off, an Add button opening a searchable picker of the list's festivals (the unsafe ones left out), and the restore.
    /// The slots shown are the game's, or the set waiting for the layout.
    /// </summary>
    private void DrawFestivals(WorldFestivalEdits festivals)
    {
        var slots = festivals.Slots;
        var on = slots?.Count(festival => festival.Id != 0) ?? 0;
        var state = slots == null ? string.Empty
            : festivals.Changed ? festivals.Waiting ? $" ({on} on, waiting for the zone)" : $" ({on} on, changed)"
            : $" ({on} on)";
        if (!ImGui.CollapsingHeader($"Festivals{state}###world-festivals"))
            return;
        if (slots == null)
        {
            Ui.Hint(WorldFestivalEdits.Unreadable);
            return;
        }
        var catalog = festivals.Catalog;
        for (var slot = 0; slot < slots.Length; slot++)
        {
            var festival = slots[slot];
            if (festival.Id == 0)
                continue;
            ImGui.PushID($"world-festival-{slot}");
            // The name on its own line, so a long one doesn't push the row past the main window's 340 px.
            // Not Ui.Label: that keeps the line open and puts the next widget over the name.
            Ui.Muted($"{catalog.Name(festival.Id)} ({festival.Id})");
            if (Ui.IconButton("off", FontAwesomeIcon.Times, "Remove this festival."))
                problem = festivals.Remove(festival.Id);
            ImGui.SameLine();
            DrawPhase(festivals, festival);
            ImGui.PopID();
        }
        if (on == 0)
            Ui.Hint("No festivals are on.");
        if (Ui.IconTextButton(FontAwesomeIcon.Plus, "Add festival", on < FestivalSlots.Count
                    ? $"Up to {FestivalSlots.Count} at once. Festivals known to be unsafe aren't listed."
                    : $"{FestivalSlots.Count} festivals are on, the most at once. Remove one first.",
                enabled: on < FestivalSlots.Count))
        {
            festivalSearch = string.Empty;
            ImGui.OpenPopup("world-festival-picker");
        }
        DrawFestivalPicker(festivals, slots);
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.UndoAlt, "Restore festivals"));
        if (Ui.IconTextButton(FontAwesomeIcon.UndoAlt, "Restore festivals", enabled: festivals.Changed))
            problem = Released(festivals.Release(ReleasedHere));
        Ui.HelpTip("Moonfire Faire can't change while you stand in its event area at Costa del Sol.");
    }

    /// <summary>A festival's phase: a combo of the list's phases for one it offers, else the number alone.</summary>
    private void DrawPhase(WorldFestivalEdits festivals, WorldFestival festival)
    {
        var phases = festivals.Catalog.IsOffered(festival.Id) ? festivals.Catalog.Find(festival.Id)!.Phases : [];
        var current = Array.FindIndex(phases, phase => phase.Id == festival.Phase);
        var label = current >= 0 ? phases[current].Name : $"Phase {festival.Phase}";
        ImGui.SetNextItemWidth(-1);
        using (Ui.Disabled(phases.Length == 0))
        {
            if (!ImGui.BeginCombo("##phase", label))
                return;
        }
        closeOnEscape();
        foreach (var phase in phases)
            if (ImGui.Selectable($"{phase.Name} ({phase.Id})##phase-{phase.Id}", phase.Id == festival.Phase))
                problem = festivals.Add(festival.Id, phase.Id);
        ImGui.EndCombo();
    }

    /// <summary>Brio's festival selector: the list's festivals by name and id, searched by either; a pick puts it on.</summary>
    private void DrawFestivalPicker(WorldFestivalEdits festivals, WorldFestival[] slots)
    {
        if (!ImGui.BeginPopup("world-festival-picker"))
            return;
        closeOnEscape();
        var scale = Theme.Current.Metrics.Scale;
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(300 * scale);
        Ui.SearchBox("##world-festival-search", ref festivalSearch, "Search by name or ID");
        if (ImGui.BeginChild("##world-festival-list", new Vector2(300 * scale, 300 * scale)))
        {
            foreach (var entry in festivals.Catalog.Search(festivalSearch))
            {
                var isOn = slots.Any(slot => slot.Id == entry.Id);
                if (ImGui.Selectable($"{entry.Name} ({entry.Id})##world-festival-{entry.Id}", isOn))
                {
                    problem = isOn ? null : festivals.Add(entry.Id);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    /// <summary>Ktisis's water switch: frozen, the game's water update is skipped; nothing else (its unnamed floats wait for names, p6-map decision 3).</summary>
    private void DrawWater(PoseSession session, WorldWaterHousing water)
    {
        var frozen = water.WaterFrozen;
        Ui.SectionHeader("Water", frozen ? "Frozen" : "Moving");
        var held = Held(session);
        using (Ui.Disabled(held != null))
        {
            if (Ui.Checkbox("Freeze water##world-water", ref frozen))
                problem = frozen ? water.Freeze() : Released(water.Unfreeze(ReleasedHere));
        }
        Ui.Tooltip(held ?? "Stop the waves and flow where they are.");
        if (session.WorldHooks.WaterHook.State == HookState.Unavailable)
            Ui.Banner("world-water-hook", Severity.Warning, "Freezing the water isn't available.");
    }

    /// <summary>
    /// The house's brightness (both plugins' slider, 0 to 1) and SSAO (Ktisis's checkbox), drawn only inside a housing interior; the values shown
    /// are the game's, read every frame. The saved settings are never changed.
    /// </summary>
    private void DrawHouse(PoseSession session, WorldWaterHousing water)
    {
        if (session.WorldState.ReadHousing() is not { } h)
            return;
        var touched = water.HousingTouched;
        Ui.SectionHeader("House", touched != WorldParts.None ? "Changed" : "The house's");
        var brightness = h.BrightnessTarget;
        Ui.Label("Brightness", "0 is darkest, 1 brightest; the game's own levels are steps of 0.2. The house's saved settings don't change.");
        ImGui.SetNextItemWidth(-1);
        if (ImGui.SliderFloat("##world-brightness", ref brightness, WorldWaterHousing.MinBrightness, WorldWaterHousing.MaxBrightness, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            problem = water.SetBrightness(brightness);
        var ssao = h.SSAOEnable;
        var ssaoMissing = session.WorldHooks.SsaoProblem;
        using (Ui.Disabled(ssaoMissing != null))
        {
            if (Ui.Checkbox("Ambient occlusion (SSAO)##world-ssao", ref ssao))
                problem = water.SetSsao(ssao);
        }
        Ui.Tooltip("Soft shadows in corners and under furniture.");
        if (ssaoMissing != null)
            Ui.Banner("world-ssao-function", Severity.Warning, ssaoMissing);
        if (Ui.IconTextButton(FontAwesomeIcon.UndoAlt, "Restore house", "Restore the brightness and ambient occlusion you had before changing them.", enabled: touched != WorldParts.None))
            problem = Released(water.ReleaseHousing(ReleasedHere));
    }

    /// <summary>
    /// Void mode (<see cref="WorldVoid"/>): the zone's scenery and the characters outside the actor list hidden, the sky and fog kept. The first
    /// draw starts the plates' and the grass's scans on a worker thread, so an on never waits for them; their problems show once they are done.
    /// Greyed while another member has control of the scene.
    /// </summary>
    private void DrawVoid(PoseSession session, WorldVoid scenery)
    {
        scenery.Prepare();
        var on = scenery.On;
        Ui.SectionHeader("Void", on ? "Hidden" : "The zone's");
        var held = Held(session);
        using (Ui.Disabled(held != null))
        {
            if (Ui.Checkbox("Hide the zone##world-void", ref on))
            {
                if (on)
                    problem = scenery.Enable();
                else
                {
                    scenery.Restore(ReleasedHere);
                    problem = null;
                }
            }
        }
        Ui.Tooltip(held ?? "Hide the buildings, ground, water, grass and other characters around your character.\nCharacters outside the actor list hide too: add one to the scene to keep it.");
        Ui.HintWrapped("The sky and fog stay, so it pairs well with a studio preset. Characters outside the actor list hide too; add one to the scene to keep it.");
        if (scenery.PlateProblem is { } missing)
            Ui.Banner("world-void-plates", Severity.Warning, missing);
        if (scenery.GrassProblem is { } grass)
            Ui.Banner("world-void-grass", Severity.Warning, grass);
    }

    /// <summary>
    /// Studio sets (<see cref="StudioSets"/>): a built-in layout picked from a combo (its description under it, and a pointer to Void mode for
    /// a layout with a room, whose inside the zone's scenery pokes into), placed around your character
    /// (replacing one placed) or removed, then each variant group as a combo (the set's own variants, or one option for all its pieces) and the
    /// matching lights. Place is disabled with why: no sets installed, files missing, Penumbra missing or switched off. Place, Remove, the
    /// variants and the lights are greyed while another member has control of the scene (the layout picked stays yours to look through).
    /// </summary>
    private void DrawStudio(PoseSession session, StudioSets studio)
    {
        var placed = studio.Layout;
        Ui.SectionHeader("Studio set", placed?.Name ?? "None");
        var catalog = studio.Catalog;
        if (catalog.Layouts.Count == 0)
        {
            Ui.Hint(StudioSets.NoSets);
            return;
        }
        var held = Held(session);
        var picked = (studioLayout == null ? null : catalog.Find(studioLayout)) ?? placed ?? catalog.Layouts[0];
        studioLayout = picked.Name;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##world-studio-layout", picked.Name))
        {
            closeOnEscape();
            foreach (var layout in catalog.Layouts)
            {
                if (ImGui.Selectable($"{layout.Name}##world-studio-{layout.Name}", layout == picked))
                    studioLayout = layout.Name;
                if (layout.Description.Length > 0)
                    Ui.Tooltip(layout.Description);
            }
            ImGui.EndCombo();
        }
        if (picked.Description.Length > 0)
            Ui.HintWrapped(picked.Description);
        if (picked.HasRoom)
            Ui.HintWrapped("Tip: turn on Hide the zone under Void to clear the zone's scenery from the room.");
        var refusal = studio.Refusal();
        if (Ui.IconTextButton(FontAwesomeIcon.Cube, "Place set", held ?? refusal ?? "Place the set around your character, facing the way it faces.", enabled: held == null && refusal == null))
            problem = studio.Place(picked.Name).Problem;
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Trash, "Remove set"));
        if (Ui.IconTextButton(FontAwesomeIcon.Trash, "Remove set", held, enabled: held == null && placed != null))
        {
            studio.Clear(ReleasedHere);
            problem = null;
        }
        if (refusal != null)
            Ui.HintWrapped(refusal);
        using (Ui.Disabled(held != null))
        {
            foreach (var group in catalog.Groups)
                DrawStudioGroup(studio, group, held);
            var lit = studio.MatchingLights;
            if (Ui.Checkbox("Matching lights##world-studio-lights", ref lit))
                problem = studio.SetMatchingLights(lit);
        }
        Ui.Tooltip(held ?? "Add a spot light at each lit softbox and lamp in the set. They belong to the set and aren't saved with the scene.");
    }

    private static string AsInGroupLabel => AsInTheSet;

    /// <summary>A variant group's combo: "As in the set" (each piece's own variant) or one of its options for every piece it holds; <paramref name="held"/> its tooltip while greyed.</summary>
    private void DrawStudioGroup(StudioSets studio, StudioGroup group, string? held)
    {
        var chosen = studio.Choice(group.Name);
        Ui.Label(group.Name);
        ImGui.SetNextItemWidth(-1);
        var open = ImGui.BeginCombo($"##world-studio-group-{group.Name}", chosen == null ? AsInTheSet : StudioMath.Label(chosen));
        if (held != null)
            Ui.Tooltip(held);
        if (!open)
            return;
        closeOnEscape();
        if (ImGui.Selectable($"{AsInTheSet}##world-studio-{group.Name}-own", chosen == null))
            problem = studio.SetChoice(group.Name, null);
        foreach (var option in group.Options)
            if (ImGui.Selectable($"{StudioMath.Label(option)}##world-studio-{group.Name}-{option}", option == chosen))
                problem = studio.SetChoice(group.Name, option);
        ImGui.EndCombo();
    }

    /// <summary>
    /// The stage (<see cref="WorldStage"/>): a duty scene rebuilt around the selected actor on top of the void, how far it is built while it
    /// builds, its floor, ground, lights and duty sky switched (the floor and ground only for a stage that has them), its radius, moved onto the
    /// selected actor again, and its animated states folded (only for a stage that names them); any duty built by its zone id (curated, else
    /// generated: <see cref="WorldStage.ShowTerritory"/>). The first draw starts its scans on a worker
    /// thread; a show refused (or a piece that didn't load) shows here. While another member has control of the scene, the duty, the show, Build
    /// duty, the duty sky, the radius, the move and the layers are greyed; the floor, ground, lights, duty weather and animated states stay yours.
    /// </summary>
    private void DrawStage(PoseSession session)
    {
        var stage = session.Stage;
        var weathers = session.WeatherSheet;
        stage.Prepare();
        var on = stage.On;
        Ui.SectionHeader("Stage", on ? "Shown" : "Off");
        if (stage.Catalog.Scenes.Count == 0)
        {
            Ui.Hint("No stages could be read.");
            return;
        }
        var held = Held(session);
        // The shown stage, else the curated one picked; a generated duty not shown yet has no controls of its own.
        var selected = stage.Scene ?? stage.Catalog.Find(stage.Selected);
        // The zone id field follows the stage shown; what was typed stays otherwise.
        if (stage.Scene is { } shownScene && shownScene.Id != stageShownId)
            stageTerritory = (int)shownScene.Territory;
        stageShownId = stage.Scene?.Id;
        using (Ui.Disabled(held != null))
        {
            DrawDutyPicker(session, stage, on, held);
            // Ticked too while a show waits for its duty's files (the stage tries it each tick); unticking drops it.
            var ticked = on || stage.PendingShow != null;
            if (Ui.Checkbox("Show the stage##world-stage", ref ticked))
                if (ticked)
                    ShowStage(stage, stage.Selected);
                else
                {
                    stage.Hide();
                    stageProblem = null;
                }
            Ui.Tooltip(held ?? "Build the duty around the selected actor. This also hides the zone. A duty without a ready-made stage is built from its own files, which takes a moment the first time.");
        }
        if (stage.PendingShow != null)
            Ui.HintWrapped("Reading the duty's files…");
        // Any duty by its zone id, folded: its curated stage, else one generated from the duty's files.
        if (ImGui.TreeNode("Advanced###world-stage-advanced"))
        {
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 0.4f);
            ImGui.InputInt("##world-stage-territory", ref stageTerritory, 0, 0);
            Ui.Tooltip("A duty's zone id (TerritoryType).");
            ImGui.SameLine();
            if (Ui.IconTextButton(FontAwesomeIcon.Hammer, "Build duty", held ?? "Build the duty with this zone id around the selected actor.", enabled: held == null && stageTerritory > 0))
                ShowStage(stage, StageIds.Generated((uint)stageTerritory));
            ImGui.TreePop();
        }
        if (on && stage.Queued > 0)
            Ui.HintWrapped($"Building: {stage.Made} of {stage.Made + stage.Queued} pieces made.");
        if (selected?.Floor != null)
        {
            var ice = stage.IceFloor;
            if (Ui.Checkbox("Ice floor##world-stage-floor", ref ice))
                stageProblem = stage.SetIceFloor(ice);
            Ui.Tooltip("The duty's ice floor. Untick for the dark floor.");
        }
        if (selected?.Plates.Length > 0)
        {
            var ground = stage.Ground;
            if (Ui.Checkbox("Ground##world-stage-ground", ref ground))
                stageProblem = stage.SetGround(ground);
            Ui.Tooltip("The duty's terrain under the stage.");
        }
        var lit = stage.DutyLights;
        var lightCount = stage.Scene is { Lights.Length: > 0 } shownLights ? $" ({stage.LightIds.Count} of {shownLights.Lights.Length})" : string.Empty;
        if (Ui.Checkbox($"Duty lights{lightCount}##world-stage-lights", ref lit))
            stageProblem = stage.SetDutyLights(lit);
        Ui.Tooltip($"Add the duty's lights, up to the {WorldStage.MaxLights} nearest the stage. You can edit them in Lights. They aren't saved with the scene.");
        if (selected?.Env != null)
            DrawDutySky(stage, weathers, held);
        // The radius takes effect when the slider is let go: a change while shown builds the stage again.
        var radius = stageRadius ?? stage.Radius;
        ImGui.SetNextItemWidth(-1);
        using (Ui.Disabled(held != null))
        {
            if (ImGui.SliderFloat("##world-stage-radius", ref radius, WorldStage.MinRadius, WorldStage.MaxRadius, "Radius %.0f m", ImGuiSliderFlags.AlwaysClamp))
                stageRadius = radius;
            if (ImGui.IsItemDeactivatedAfterEdit() && stageRadius is { } picked)
            {
                stageProblem = stage.SetRadius(picked);
                stageRadius = null;
            }
        }
        Ui.Tooltip(held ?? "How far from the duty's start pieces are built. A smaller radius builds faster.");
        if (Ui.IconTextButton(FontAwesomeIcon.Crosshairs, "Move to the selected actor", held ?? "Rebuild the stage around the selected actor.", enabled: held == null && on))
            stageProblem = stage.Move();
        if (selected != null && selected.Groups.Any(group => group.Timelines is { Length: > 0 }))
            DrawAnimatedStates(stage, selected, on);
        if (on && selected?.Layers != null)
            DrawLayers(stage, selected, held);
        if ((stageProblem ?? stage.PendingProblem ?? stage.Problem) is { } trouble)
            Ui.Banner("world-stage-problem", Severity.Warning, trouble);
    }

    /// <summary>
    /// The duty picker (<see cref="DutyCatalog"/>): a searchable list, the ready-made stages first, then every duty and cutscene zone by kind,
    /// each with its tooltip (kind, expansion, zone id and path, the other zones that share it). Picking one selects it, and shows it now while
    /// a stage is shown. The list is read from the sheets on a worker the first time. Greyed by the caller while <paramref name="held"/>, its tooltip then.
    /// </summary>
    private void DrawDutyPicker(PoseSession session, WorldStage stage, bool on, string? held)
    {
        var duties = session.Duties;
        IReadOnlyList<DutyEntry> entries = duties.IsCompletedSuccessfully ? duties.Result : [];
        var curated = stage.Catalog.Scenes.Select(scene => (scene.Id, scene.Name, scene.Territory)).ToList();
        var label = stage.Scene?.Name ?? stage.Catalog.Find(stage.Selected)?.Name
            ?? (StageIds.Territory(stage.Selected) is { } zone && entries.FirstOrDefault(entry => entry.Territory == zone) is { } entry ? entry.Label : stage.Selected);
        Ui.Label("Duty");
        ImGui.SetNextItemWidth(-1);
        var open = ImGui.BeginCombo("##world-stage-scene", label, ImGuiComboFlags.HeightLarge);
        if (held != null)
            Ui.Tooltip(held);
        if (!open)
            return;
        closeOnEscape();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        Ui.SearchBox("##world-stage-search", ref stageSearch, "Search by name, code, kind, expansion or zone id");
        if (duties.IsFaulted)
            Ui.HintWrapped($"The duty list couldn't be read: {duties.Exception?.GetBaseException().Message}");
        else if (!duties.IsCompleted)
            Ui.HintWrapped("Reading the duty list…");
        // A heading each kind and expansion (the list is in that order).
        string? heading = null;
        foreach (var pick in DutyCatalog.Picks(entries, curated, stageSearch))
        {
            var group = pick.Kind is { } kind ? pick.Expansion.Length > 0 ? $"{DutyCatalog.Name(kind)}, {pick.Expansion}" : DutyCatalog.Name(kind) : "Ready-made";
            if (group != heading)
            {
                heading = group;
                Ui.Muted(group);
            }
            if (ImGui.Selectable($"{pick.Label}##world-stage-{pick.Id}", pick.Id == stage.Selected))
            {
                stage.Selected = pick.Id;
                stageTerritory = (int)pick.Territory;
                // Read in the background now, so the show finds it ready; while a stage is shown (or waits), the pick is shown.
                if (pick.Kind != null)
                    stage.ReadAhead(pick.Territory);
                // Picking the stage shown drops a show still waiting (the request does).
                if (on || stage.PendingShow != null)
                    ShowStage(stage, pick.Id);
                else
                    stageProblem = null;
            }
            Ui.Tooltip(pick.Tooltip);
        }
        ImGui.EndCombo();
    }

    /// <summary>Shows the stage of that id (<see cref="WorldStage.Request"/>); while its duty's files are still read, the stage tries it each tick.</summary>
    private void ShowStage(WorldStage stage, string id)
    {
        var problem = stage.Request(id);
        stageProblem = problem == WorldStage.Scanning ? null : problem;
    }

    /// <summary>
    /// A generated stage's layers, folded: each with its counts and a checkbox, on by default as the builder has them; a change builds the stage
    /// again with them (kept for the duty), Reset to defaults puts the builder's back. Greyed while <paramref name="held"/>.
    /// </summary>
    private void DrawLayers(WorldStage stage, StageScene scene, string? held)
    {
        if (!ImGui.CollapsingHeader("Layers###world-stage-layers"))
            return;
        var layers = scene.Layers!;
        if (Ui.IconTextButton(FontAwesomeIcon.UndoAlt, "Reset to defaults", held ?? "Turn the duty's layers on or off as they first were.",
                enabled: held == null && layers.Any(layer => layer.On != layer.DefaultOn)))
            stageProblem = stage.ResetLayers(scene.Territory);
        for (var index = 0; index < layers.Length; index++)
        {
            var layer = layers[index];
            var on = layer.On;
            var counts = layer.On || layer.Pieces > 0 ? $"{layer.Pieces} made" : $"{layer.Instances} instances";
            if (layer.Excluded > 0)
                counts += $", {layer.Excluded} left out";
            if (layer.Duplicates > 0)
                counts += $", {layer.Duplicates} repeated";
            using (Ui.Disabled(held != null))
            {
                if (Ui.Checkbox($"{layer.Name} ({counts})##world-stage-layer-{index}", ref on))
                    stageProblem = stage.SetLayer(scene.Territory, index, on);
            }
            Ui.Tooltip(held ?? $"{layer.File}/{layer.Name}: {layer.Instances} instances{(layer.Festival != 0 ? $", festival {layer.Festival}" : string.Empty)}. "
                + (layer.DefaultOn ? "On by default." : "Off by default.") + " Left out: markers, collision and battle effects, in any layer.");
        }
    }

    /// <summary>The stage's animated states, folded: each group with timelines, then each named slot with Play and Stop (shown only while the stage is).</summary>
    private void DrawAnimatedStates(WorldStage stage, StageScene scene, bool on)
    {
        if (!ImGui.CollapsingHeader("Animated states###world-stage-states"))
            return;
        if (!on)
        {
            Ui.Hint("Show the stage to play its animated states.");
            return;
        }
        foreach (var group in scene.Groups.Where(group => group.Timelines is { Length: > 0 }))
        {
            Ui.Muted(group.Key);
            foreach (var timeline in group.Timelines!)
            {
                ImGui.PushID($"world-stage-state-{group.Key}-{timeline.Slot}");
                if (Ui.IconButton("play", FontAwesomeIcon.Play, $"Play {timeline.Name}."))
                    stageProblem = stage.PlayTimeline(group.Key, timeline.Slot);
                ImGui.SameLine();
                if (Ui.IconButton("stop", FontAwesomeIcon.Stop, $"Stop {timeline.Name}."))
                    stageProblem = stage.StopTimeline(group.Key, timeline.Slot);
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                var state = stage.Playing.Contains((group.Key, timeline.Slot)) ? " (playing)"
                    : stage.PendingPlays.Contains((group.Key, timeline.Slot)) ? " (waiting to load)" : string.Empty;
                ImGui.TextUnformatted($"{timeline.Slot}: {timeline.Name}{state}");
                ImGui.PopID();
            }
        }
    }

    /// <summary>
    /// The duty sky's switch (greyed while <paramref name="held"/>: the lobby shares it), the weather picker when the duty's file has more than one
    /// weather, and why the sky isn't shown.
    /// </summary>
    private void DrawDutySky(WorldStage stage, WeatherCatalog weathers, string? held)
    {
        var dutySky = stage.DutySky;
        using (Ui.Disabled(held != null))
        {
            if (Ui.Checkbox("Duty sky##world-stage-sky", ref dutySky))
                stageProblem = stage.SetDutySky(dutySky);
        }
        Ui.Tooltip(held ?? "Show the duty's own sky, light and fog. Your environment changes still apply on top.");
        var sky = stage.Sky;
        if (sky.State == StageSkyState.Shown && sky.Weathers.Length > 1)
        {
            string Name(byte id) => weathers.Find(id)?.Name is { Length: > 0 } name ? name : $"Weather {id}";
            Ui.Label("Duty weather");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##world-stage-sky-weather", Name(sky.Weather)))
            {
                closeOnEscape();
                foreach (var id in sky.Weathers)
                    if (ImGui.Selectable($"{Name(id)}##world-stage-sky-{id}", id == sky.Weather) && id != sky.Weather)
                        stageProblem = stage.SetSkyWeather(id);
                ImGui.EndCombo();
            }
        }
        if (sky.Problem is { } trouble)
            Ui.Banner("world-stage-sky-problem", Severity.Warning, trouble);
    }

    private void DrawTime(PoseSession session, WorldLocks locks)
    {
        var locked = locks.TimeLocked;
        Ui.SectionHeader("Time", locked ? "Locked" : "The game's");
        if (session.WorldState.Clock() is not { } clock)
        {
            Ui.Hint("Couldn't read the Eorzea clock.");
            return;
        }
        var held = Held(session);
        var time = locks.HeldTime ?? clock.Shown;
        var minute = EorzeaClock.MinuteOfDay(time);
        var day = EorzeaClock.DayOfMonth(time);
        using (Ui.Disabled(held != null))
        {
            // One toggle: pressed while locked; unlocking restores the game's time.
            var lockOn = locked;
            if (UiHelpers.IconToggle("world-time-lock", FontAwesomeIcon.Lock, ref lockOn,
                    held ?? (locked ? "Time is locked. Unlock to restore the game's time." : "Lock the time shown.")))
                problem = locked ? Released(locks.ReleaseTime(ReleasedHere)) : locks.LockTime();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            Ui.HintWrapped($"Eorzea {EorzeaClock.Text(minute)}, day {EorzeaClock.DayOfMonth(time)} of month {EorzeaClock.MonthOfYear(time)}, year {EorzeaClock.YearOf(time)}");

            Ui.Label("Time of day", "Changing it locks the time. Ctrl+click to type the minute of the day (0-1439).");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderInt("##world-minute", ref minute, 0, EorzeaClock.MinutesPerDay - 1, EorzeaClock.Text(minute), ImGuiSliderFlags.AlwaysClamp))
                problem = locks.SetMinute(minute);
            if (held != null)
                Ui.Tooltip(held);
            Ui.Label("Day", "Changing it locks the time. The month and year stay.");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderInt("##world-day", ref day, 1, EorzeaClock.DaysPerMonth, $"Day %d of {EorzeaClock.DaysPerMonth}", ImGuiSliderFlags.AlwaysClamp))
                problem = locks.SetDay(day);
            if (held != null)
                Ui.Tooltip(held);
        }
        // The lock writes the override once per change: one the game changed since shows here (p6-map open check 2). Read again, not from
        // `clock`: a slider change above wrote the override after `clock` was read, which flashed this banner on every changed frame.
        if (locks.HeldTime is { } heldTime && session.WorldState.ReadTime() is { } now && now != new WorldTime(heldTime, true))
            Ui.Banner("world-time-changed", Severity.Warning, "The game changed the time since you locked it, so it may run again.");
    }

    private void DrawWeather(PoseSession session, WorldLocks locks)
    {
        var locked = locks.WeatherLocked;
        Ui.SectionHeader("Weather", locked ? "Locked" : "The zone's");
        if (session.WorldState.Weather() is not { } weather)
        {
            Ui.Hint("Couldn't read the weather.");
            return;
        }
        var held = Held(session);
        var shown = locks.HeldWeather ?? weather.Shown.Active;
        using (Ui.Disabled(held != null))
        {
            // One toggle: pressed while locked; unlocking restores the zone's weather.
            var lockOn = locked;
            if (UiHelpers.IconToggle("world-weather-lock", FontAwesomeIcon.Lock, ref lockOn,
                    held ?? (locked ? "Weather is locked. Unlock to restore the zone's weather." : "Lock the weather shown.")))
                problem = locked ? Released(locks.ReleaseWeather(ReleasedHere)) : locks.LockWeather();
            ImGui.SameLine();
            DrawPicker(session, locks, weather.Zone, shown, held);

            Ui.Label("ID", "Type a weather ID from this zone and press Enter. Other zones' weathers can turn the screen black.");
            if (!weatherIdTyping)
                weatherId = shown;
            ImGui.SetNextItemWidth(120 * Theme.Current.Metrics.Scale);
            if (ImGui.InputInt("##world-weather-id", ref weatherId, 0, 0, flags: ImGuiInputTextFlags.EnterReturnsTrue))
                problem = weatherId is > 0 and <= byte.MaxValue ? locks.SetWeather((byte)weatherId) : $"{weatherId} isn't a weather ID (1-255).";
            weatherIdTyping = ImGui.IsItemActive();
            if (held != null)
                Ui.Tooltip(held);
        }
        if (weather.Zone.Length == 0)
            Ui.Hint("This zone has no weathers of its own.");
        if (session.WorldHooks.UpdateHook.State == HookState.Unavailable)
            Ui.Banner("world-update-hook", Severity.Warning, "Locking the weather isn't available, so a locked weather won't hold.");
    }

    /// <summary>Ktisis's weather combo: the zone's weathers with their icons, and the one shown when it isn't the zone's; <paramref name="held"/> its tooltip while greyed.</summary>
    private void DrawPicker(PoseSession session, WorldLocks locks, byte[] zone, byte shown, string? held)
    {
        var size = new Vector2(ImGui.GetFrameHeight());
        Icon(session, shown, size);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        var open = ImGui.BeginCombo("##world-weather", Name(session, shown), ImGuiComboFlags.HeightLarge);
        if (held != null)
            Ui.Tooltip(held);
        if (!open)
            return;
        closeOnEscape();
        byte[] ids = zone.Contains(shown) || shown == 0 ? zone : [.. zone, shown];
        foreach (var id in ids)
        {
            Icon(session, id, size);
            ImGui.SameLine();
            var label = zone.Contains(id) ? Name(session, id) : $"{Name(session, id)} (other zone)";
            if (ImGui.Selectable($"{label}##world-weather-{id}", id == shown))
                problem = locks.SetWeather(id);
        }
        if (ids.Length == 0)
            Ui.Hint("This zone has no weathers. Type an ID below.");
        ImGui.EndCombo();
    }

    private void Icon(PoseSession session, byte id, Vector2 size)
    {
        // A missing icon file would throw from GetFromGameIcon, every frame.
        if (session.WeatherSheet.Find(id) is { Icon: > 0 } entry && textures.TryGetFromGameIcon(new GameIconLookup(entry.Icon), out var icon))
            ImGui.Image(icon.GetWrapOrEmpty().Handle, size);
        else
            ImGui.Dummy(size);
    }

    private static string Name(PoseSession session, byte id) =>
        id == 0 ? "No weather" : session.WeatherSheet.Find(id) is { } entry ? $"{entry.Name} ({id})" : $"Weather {id}";

    /// <summary>
    /// The height fog and ground mist (<see cref="HeightFogSettings"/>, the Effects panel's before): its switch, the mist presets (the floor
    /// kept), the floor snapped to an actor's feet, and the rest folded under Advanced. Shared in GPose Together like the environment: greyed
    /// while another member has control of the scene, but for the debug view, which stays yours (<see cref="FogActions.Set"/>).
    /// </summary>
    private void DrawFog(PoseSession session)
    {
        var fx = session.PostFx;
        var s = fx.HeightFog;
        Ui.SectionHeader("Height fog & mist", s.Enabled ? "On" : "Off");
        var held = Held(session);

        var next = s;
        var changed = false;
        void Refused()
        {
            if (held != null)
                Ui.Tooltip(held);
        }

        using (Ui.Disabled(held != null))
        {
            var enabled = s.Enabled;
            if (Ui.Checkbox("Enable height fog##world-fog-on", ref enabled))
            {
                next = next with { Enabled = enabled };
                changed = true;
            }
            Ui.Tooltip(held ?? "World-space distance haze and ground-anchored volumetric mist with Instant Pose light scattering.");

            if (!s.Enabled)
            {
                if (changed)
                    problem = FogActions.Set(session, next);
                return;
            }

            var firstPreset = true;
            foreach (var name in HeightFogPresets.Names)
            {
                var shortName = name.Split(' ')[0];
                if (!firstPreset)
                    UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth(shortName));
                firstPreset = false;
                if (ImGui.SmallButton($"{shortName}##world-fog-preset-{shortName}") && HeightFogPresets.Apply(s, name) is { } preset)
                {
                    next = preset;
                    changed = true;
                }
                Ui.Tooltip(held ?? $"Apply the {name} mist preset while keeping floor Y.");
            }
            UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Reset"));
            if (ImGui.SmallButton("Reset##world-fog-reset"))
            {
                next = HeightFogSettings.Default with { Enabled = true };
                changed = true;
            }
            Refused();

            var density = next.Density;
            Ui.Label("Distance density");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##world-fog-density", ref density, 0f, 0.30f, "%.3f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { Density = density };
                changed = true;
            }
            Refused();

            var heightDens = next.HeightDensity;
            Ui.Label("Ground mist density");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##world-fog-hdensity", ref heightDens, 0f, 2.0f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { HeightDensity = heightDens };
                changed = true;
            }
            Refused();

            var floorY = next.FloorY;
            Ui.Label("Mist floor Y");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.DragFloat("##world-fog-floory", ref floorY, 0.05f, -5000f, 5000f, "%.2f m"))
            {
                next = next with { FloorY = floorY };
                changed = true;
            }
            Refused();

            var feetY = session.SnapFogFloorY();
            if (Ui.IconTextButton(FontAwesomeIcon.ShoePrints, "Snap floor to actor feet##world-fog-snap",
                    held ?? (feetY is { } fy ? $"Place the mist floor at the actor's grounded feet ({fy:F2} m)." : "No actor found."),
                    enabled: held == null && feetY != null) && feetY is { } snappedY)
            {
                next = next with { FloorY = snappedY };
                changed = true;
            }

            var falloff = next.HeightFalloff;
            Ui.Label("Height falloff");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##world-fog-falloff", ref falloff, 0.05f, 5.0f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { HeightFalloff = falloff };
                changed = true;
            }
            Refused();

            var fogCol = next.FogColor;
            Ui.Label("Fog colour");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.ColorEdit3("##world-fog-col", ref fogCol))
            {
                next = next with { FogColor = fogCol };
                changed = true;
            }
            Refused();

            var scatterStr = next.LightScatterStrength;
            Ui.Label("Light scatter boost");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.SliderFloat("##world-fog-scatter", ref scatterStr, 0f, 4f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
            {
                next = next with { LightScatterStrength = scatterStr };
                changed = true;
            }
            Refused();

            var linkLights = next.LinkLights;
            if (Ui.Checkbox("Link placed Instant Pose lights##world-fog-lights", ref linkLights))
            {
                next = next with { LinkLights = linkLights };
                changed = true;
            }
            Refused();
        }

        // Advanced opens while refused: its debug view stays yours.
        if (ImGui.TreeNode("Advanced###world-fog-advanced"))
        {
            using (Ui.Disabled(held != null))
            {
                var startDist = next.StartDistance;
                Ui.Label("Start distance (m)");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##world-fog-start", ref startDist, 0f, 50f, "%.1f m", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { StartDistance = startDist };
                    changed = true;
                }
                Refused();

                var farCap = next.FarFogCap;
                Ui.Label("Far sky distance cap (m)");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##world-fog-cap", ref farCap, 10f, 500f, "%.0f m", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { FarFogCap = farCap };
                    changed = true;
                }
                Refused();

                var maxOp = next.MaxOpacity;
                Ui.Label("Max opacity");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##world-fog-maxop", ref maxOp, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { MaxOpacity = maxOp };
                    changed = true;
                }
                Refused();

                var scCol = next.ScatterColor;
                Ui.Label("Scatter tint");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.ColorEdit3("##world-fog-sccol", ref scCol))
                {
                    next = next with { ScatterColor = scCol };
                    changed = true;
                }
                Refused();

                var aniso = next.Anisotropy;
                Ui.Label("Anisotropy (H-G g)");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##world-fog-aniso", ref aniso, -0.8f, 0.92f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { Anisotropy = aniso };
                    changed = true;
                }
                Refused();

                var noiseAmt = next.NoiseAmount;
                Ui.Label("Mist turbulence");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##world-fog-noise", ref noiseAmt, 0f, 1f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { NoiseAmount = noiseAmt };
                    changed = true;
                }
                Refused();

                var noiseScale = next.NoiseScale;
                Ui.Label("Mist noise scale");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##world-fog-nscale", ref noiseScale, 0.05f, 2f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { NoiseScale = noiseScale };
                    changed = true;
                }
                Refused();

                var freeze = next.FreezeNoise;
                if (Ui.Checkbox("Freeze mist drift##world-fog-freeze", ref freeze))
                {
                    next = next with { FreezeNoise = freeze };
                    changed = true;
                }
                Refused();

                var phase = next.NoisePhase;
                Ui.Label("Mist phase");
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderFloat("##world-fog-phase", ref phase, 0f, 20f, "%.2f", ImGuiSliderFlags.AlwaysClamp))
                {
                    next = next with { NoisePhase = phase };
                    changed = true;
                }
                Refused();
            }

            var dbgIdx = (int)next.DebugView;
            Ui.Label("Debug view");
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##world-fog-debug", FogDebugNames[Math.Clamp(dbgIdx, 0, FogDebugNames.Length - 1)]))
            {
                closeOnEscape();
                for (var i = 0; i < FogDebugNames.Length; i++)
                {
                    if (ImGui.Selectable($"{FogDebugNames[i]}##world-fog-dbg-{i}", i == dbgIdx))
                    {
                        next = next with { DebugView = (HeightFogDebugView)i };
                        changed = true;
                    }
                }
                ImGui.EndCombo();
            }

            ImGui.TreePop();
        }

        if (!changed)
            return;
        // Refused, only the debug view goes through.
        if (held != null)
            next = s with { DebugView = next.DebugView };
        problem = FogActions.Set(session, next);
    }

    /// <summary>The environment sections, each folded under its own header.</summary>
    private void DrawSections(PoseSession session)
    {
        var edits = session.WorldSections;
        var on = edits.On;
        Ui.SectionHeader("Environment", on == WorldParts.None ? "The game's" : $"{EnvFields.Sections.Count(section => (on & section) != 0)} overridden");
        Ui.HintWrapped("Override a section to edit it. Turn Override off to restore the game's values.");
        var refused = Held(session);
        if (session.WorldState.ReadSections() is not { } live)
        {
            Ui.Hint("Couldn't read the environment.");
            return;
        }
        if (session.WorldHooks.CopyHook.State == HookState.Unavailable)
            Ui.Banner("world-copy-hook", Severity.Warning, "Overriding the environment isn't available, so overridden sections won't hold.");
        var held = edits.Values;
        foreach (var section in EnvFields.Sections)
            DrawSection(session, edits, section, live, held, refused);
    }

    /// <summary>
    /// Ktisis's editor for one section, folded: its Override toggle (off restores the game's values), then its fields, off until it is on; all
    /// of it greyed while another member has control of the scene (<paramref name="refused"/>, the toggle's tooltip then).
    /// </summary>
    private void DrawSection(PoseSession session, WorldSectionEdits edits, WorldParts section, EnvLayout live, EnvLayout held, string? refused)
    {
        var name = EnvFields.Name(section);
        var on = edits.IsOn(section);
        if (!ImGui.CollapsingHeader($"{EnvFields.Title(section)}{(on ? " (overridden)" : string.Empty)}###world-section-{name}"))
            return;
        ImGui.PushID($"world-section-{name}");
        using (Ui.Disabled(refused != null))
        {
            var enabled = on;
            if (Ui.ToggleButton("Override##override", ref enabled))
                problem = enabled ? edits.SwitchOn(section) : Released(edits.Release(section, ReleasedHere));
            Ui.Tooltip(refused ?? (on ? "Overridden. Turn off to restore the game's values." : "Keep this section's current values so you can edit them."));
            var shown = on ? held : live;
            using (Ui.Disabled(!on))
            {
                foreach (var field in EnvFields.Of(section))
                    DrawField(session, edits, field, shown, on);
            }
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
                changed = ImGui.SliderAngle(id, ref value[0], field.Min, field.Max, "%.1f°");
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
        result.Dropped != WorldParts.None ? $"Couldn't restore {EnvFields.Titles(result.Dropped)}." : null;

    /// <summary>The texture picker's sky pictures let go.</summary>
    public void Dispose() => picker.Dispose();
}
