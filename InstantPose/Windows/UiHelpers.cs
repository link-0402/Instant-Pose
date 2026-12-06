using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// Small widgets LinkUi doesn't have, drawn in its look (U2). LinkUi is a shared, pinned submodule, so they live here: a glyph toggle that looks
/// pressed while on, and a confirm popup whose button names the action.
/// </summary>
internal static class UiHelpers
{
    /// <summary>
    /// A square glyph button that stays pressed while on, with the accent selection fill and outline of <see cref="Ui.ToggleButton"/>. Off, it has
    /// a control fill, or with <paramref name="ghost"/> none until hovered (for a column of them in a list). True on the frame it flipped.
    /// </summary>
    public static bool IconToggle(string id, FontAwesomeIcon icon, ref bool on, string? tooltip = null, bool enabled = true, bool ghost = false)
    {
        var p = Theme.Current.Palette;
        bool clicked;
        ImGui.BeginDisabled(!enabled);
        try
        {
            clicked = ImGui.InvisibleButton(id, new Vector2(ImGui.GetFrameHeight()));
        }
        finally
        {
            ImGui.EndDisabled();
        }
        var hovered = enabled && ImGui.IsItemHovered();
        var held = enabled && ImGui.IsItemActive();
        clicked &= enabled;
        if (clicked)
            on = !on;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var drawList = ImGui.GetWindowDrawList();
        var rounding = Theme.Current.Metrics.FrameRounding;
        Vector4? fill = on ? (enabled ? p.Selection : p.Selection with { W = p.Selection.W * 0.55f })
            : !enabled ? null
            : held && hovered ? p.ControlActive
            : hovered ? p.ControlHovered
            : ghost ? null
            : p.Control;
        if (fill is { } colour)
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(colour), rounding);
        if (on)
            drawList.AddRect(min, max, ImGui.GetColorU32(enabled ? p.AccentBorder : p.AccentMutedBorder), rounding, ImDrawFlags.None, 1f);
        var glyphColour = !enabled ? p.Disabled : on ? p.SelectionText : ghost && !hovered ? p.Glyph : p.Text;
        var glyph = icon.ToIconString();
        using (Fonts.Icons())
        {
            var size = ImGui.CalcTextSize(glyph);
            drawList.AddText((min + max - size) / 2, ImGui.GetColorU32(glyphColour), glyph);
        }
        if (tooltip != null)
            Ui.Tooltip(tooltip);
        return clicked;
    }

    /// <summary>
    /// The popup <paramref name="id"/> as a confirmation: the question, a danger button named for the action, and Cancel; Escape closes it as
    /// Cancel does. Open it with <c>ImGui.OpenPopup(id)</c> in the same ID scope. True on the frame the action was confirmed.
    /// </summary>
    public static bool ConfirmPopup(string id, string question, string action, Action closeOnEscape)
    {
        if (!ImGui.BeginPopup(id))
            return false;
        closeOnEscape();
        ImGui.TextUnformatted(question);
        var confirmed = false;
        if (Ui.DangerButton($"{action}##{id}-confirm"))
        {
            confirmed = true;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button($"Cancel##{id}-cancel"))
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
        return confirmed;
    }
}
