using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface;
using InstantPose.Camera;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Guides header (<see cref="CameraGuides"/>): the switch with its key, each guide's toggle, the spiral's orientation, the aspect mask, the
/// lines' colour and opacity and the mask's. A preference, saved once no widget is held, so a drag saves once.
/// </summary>
internal sealed partial class CameraPanel
{
    // A guide setting changed since the last save.
    private bool guidesChanged;

    private void DrawGuides(CameraGuides guides, IReadOnlyDictionary<HotkeyAction, HotkeyBinding> hotkeys)
    {
        var settings = guides.Settings;
        if (!ImGui.CollapsingHeader($"Guides{(settings.Show ? " (shown)" : string.Empty)}###camera-guides"))
            return;
        var show = settings.Show;
        if (Ui.Checkbox("Show guides##guides-show", ref show))
            GuideChange(() => settings.Show = show);
        var key = Hotkeys.Of(hotkeys, HotkeyAction.ToggleGuides);
        Ui.Tooltip(key.IsBound
            ? $"Drawn over the game in GPose ({Hotkeys.Describe(key, code => ((VirtualKey)code).GetFancyName())})."
            : "Drawn over the game in GPose. Set a key in Settings.");

        // The toggles wrap in the main window's 340 px.
        Toggle("Thirds", "thirds", settings.Thirds, on => settings.Thirds = on, "Rule of thirds.");
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Golden"));
        Toggle("Golden", "golden", settings.Golden, on => settings.Golden = on, "Golden ratio grid, lines at 0.382 and 0.618.");
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Centre"));
        Toggle("Centre", "centre", settings.Centre, on => settings.Centre = on, "Lines through the centre.");
        UiHelpers.SameLineIfFits(UiHelpers.ButtonWidth("Diagonals"));
        Toggle("Diagonals", "diagonals", settings.Diagonals, on => settings.Diagonals = on, null);
        Toggle("Spiral", "spiral", settings.Spiral, on => settings.Spiral = on, "Golden spiral.");
        ImGui.SameLine();
        if (Ui.IconButton("guides-spiral-turn", FontAwesomeIcon.SyncAlt, "Next spiral orientation."))
            GuideChange(() => settings.SpiralOrientation = (settings.SpiralOrientation + 1) & 3);

        var aspect = (int)settings.Aspect;
        if (Ui.LabeledCombo("Aspect", "##guides-aspect", ref aspect, CompositionGuides.AspectNames, "Frames the guides in this ratio and dims the rest."))
            GuideChange(() => settings.Aspect = (GuideAspect)aspect);
        var colour = settings.Colour;
        Ui.Label("Colour");
        if (ImGui.ColorEdit3("##guides-colour", ref colour, ImGuiColorEditFlags.NoInputs))
            GuideChange(() => settings.Colour = colour);
        var lines = settings.LineOpacity * 100;
        Ui.Label("Lines");
        if (ImGui.SliderFloat("##guides-lines", ref lines, 0, 100, "%.0f%%", ImGuiSliderFlags.AlwaysClamp))
            GuideChange(() => settings.LineOpacity = lines / 100);
        var mask = settings.MaskOpacity * 100;
        Ui.Label("Mask", "How dark the view outside the frame is.");
        using (Ui.Disabled(settings.Aspect == GuideAspect.None))
        {
            if (ImGui.SliderFloat("##guides-mask", ref mask, 0, 100, "%.0f%%", ImGuiSliderFlags.AlwaysClamp))
                GuideChange(() => settings.MaskOpacity = mask / 100);
        }

        void Toggle(string label, string id, bool value, Action<bool> set, string? tip)
        {
            var on = value;
            if (Ui.ToggleButton($"{label}##guides-{id}", ref on))
                GuideChange(() => set(on));
            if (tip != null)
                Ui.Tooltip(tip);
        }
    }

    /// <summary>A guide setting changed: saved once no widget is held (<see cref="SaveGuides"/>).</summary>
    private void GuideChange(Action change)
    {
        change();
        guidesChanged = true;
    }

    /// <summary>Saves the guide settings changed, once no widget is held.</summary>
    private void SaveGuides(CameraGuides? guides)
    {
        if (!guidesChanged || guides == null || ImGui.IsAnyItemActive())
            return;
        guidesChanged = false;
        guides.Save();
    }
}
