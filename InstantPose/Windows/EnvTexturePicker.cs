using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The World editor's texture field (p6-map row 135): the texture shown as a button that opens a grid of the game's textures of that kind, and
/// the id typed beside it. Ktisis's <c>Interface/Components/Environment/SetTextureSelect.cs</c> (GPL-3.0): the button, the six-wide popup grid
/// and the staggered loads, here a budget of five more each frame (<see cref="EnvTextures.Revealed"/>) rather than a task, over only the ids
/// whose texture exists (<see cref="EnvTextures.Existing"/>, up to Brio's highest id per kind, <c>UI/Controls/Selectors/TextureSelector.cs</c>),
/// since the game's texture lookup never says a file is missing. One popup is open at a time, so one picker serves every texture field.
/// </summary>
internal sealed class EnvTexturePicker(ITextureProvider textures, Action closeOnEscape)
{
    private const int Columns = 6;
    private const int Rows = 4;
    private const string Popup = "texture-popup";

    private uint[] ids = [];
    private int frame;

    /// <summary>The field's texture and id; the id picked or typed (Enter), or null. <paramref name="exists"/> tells which game files exist.</summary>
    public uint? Draw(string id, EnvTexture kind, uint value, bool enabled, Func<string, bool> exists)
    {
        uint? picked = null;
        var scale = Theme.Current.Metrics.Scale;
        var button = new Vector2(48 * scale);
        var option = new Vector2(64 * scale);
        ImGui.PushID(id);
        using (Ui.Disabled(!enabled))
        {
            if (Image(kind, value, button) && enabled)
            {
                ids = EnvTextures.Existing(kind, exists);
                frame = 0;
                ImGui.OpenPopup(Popup);
            }
        }
        Ui.Tooltip($"{EnvTextures.Path(kind, value)}{(enabled ? "\nClick to choose another." : "\nTurn Override on to change it.")}");
        var style = ImGui.GetStyle();
        // An image button is its image plus the frame padding on each side.
        var cell = option + style.FramePadding * 2;
        ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(cell.X * Columns + style.ItemSpacing.X * (Columns - 1) + style.WindowPadding.X * 2 + style.ScrollbarSize,
            cell.Y * Rows + style.ItemSpacing.Y * (Rows - 1) + style.WindowPadding.Y * 2));
        if (ImGui.BeginPopup(Popup, ImGuiWindowFlags.AlwaysAutoResize))
        {
            closeOnEscape();
            var shown = EnvTextures.Revealed(ids.Length, frame++);
            for (var i = 0; i < shown; i++)
            {
                if (i % Columns != 0)
                    ImGui.SameLine();
                ImGui.PushID(i);
                if (Image(kind, ids[i], option))
                {
                    picked = ids[i];
                    ImGui.CloseCurrentPopup();
                }
                ImGui.PopID();
                Ui.Tooltip($"{ids[i]}");
            }
            if (ids.Length == 0)
                Ui.Hint("No textures of this kind found.");
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        var typed = (int)Math.Min(value, int.MaxValue);
        ImGui.SetNextItemWidth(-1);
        using (Ui.Disabled(!enabled))
        {
            if (ImGui.InputInt("##texture-id", ref typed, 1, 10, flags: ImGuiInputTextFlags.EnterReturnsTrue) && enabled && typed is >= 0 and <= EnvTextures.MaxTypedId)
                picked = (uint)typed;
        }
        ImGui.PopID();
        return picked;
    }

    private bool Image(EnvTexture kind, uint id, Vector2 size) =>
        ImGui.ImageButton(textures.GetFromGame(EnvTextures.Path(kind, id)).GetWrapOrEmpty().Handle, size);
}
