using Dalamud.Bindings.ImGui;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Posing window's Ground menu, on the actions row: Feet to ground (<see cref="PoseEditor.FeetToGround"/>), Sit on surface
/// (<see cref="PoseEditor.SitOnSurface"/>) and the Both feet box. What they did shows in the window's status line. Framework thread only.
/// </summary>
internal static class GroundMenu
{
    /// <summary>The button and its popup; <paramref name="closeOnEscape"/> closes the popup being drawn on Escape.</summary>
    public static void Draw(PoseEditor editor, Action closeOnEscape)
    {
        UiHelpers.SameLineIfFits(UiHelpers.MenuButtonWidth("Ground"));
        if (UiHelpers.MenuButton("Ground##ground-open", editor.CanChange))
            ImGui.OpenPopup("ground-menu");
        if (!ImGui.BeginPopup("ground-menu"))
            return;
        closeOnEscape();
        using (Ui.Disabled(!editor.CanChange))
        {
            if (ImGui.Button("Feet to ground##ground-feet"))
                editor.FeetToGround();
            Ui.Tooltip("Stand the feet on the ground under them. The hips move so both legs reach.");
            if (ImGui.Button("Sit on surface##ground-sit"))
                editor.SitOnSurface();
            Ui.Tooltip("Lower the hips onto the surface under them, then place the feet.");
        }
        var both = editor.GroundBothFeet;
        if (Ui.Checkbox("Both feet##ground-both", ref both))
            editor.GroundBothFeet = both;
        Ui.Tooltip($"Also place a foot lifted more than {GroundSolver.LiftedMetres * 100:0} cm. Off, it stays lifted.");
        ImGui.EndPopup();
    }
}
