using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The light editor's texture field (P9.7, Ktisis's gobos): the light's texture shown as a button that opens a grid of Ktisis's list
/// (<see cref="GoboCatalog"/>) with a search by name or path, and Clear beside it. Cloned from <see cref="EnvTexturePicker"/>: the six-wide
/// popup grid of game-texture previews, revealed five more each frame (<see cref="EnvTextures.Revealed"/>), over only the textures the game
/// has (asked once when the popup opens).
/// </summary>
internal sealed class GoboPicker(ITextureProvider textures, Action closeOnEscape)
{
    private const int Columns = 6;
    private const int Rows = 4;
    private const string Popup = "gobo-popup";

    private GoboEntry[] existing = [];
    private GoboEntry[] shown = [];
    private string search = string.Empty;
    private int frame;

    /// <summary>The field: the texture's button, its name, Clear. The path picked (or null) and whether Clear was pressed.</summary>
    public (string? Picked, bool Cleared) Draw(string id, string? current, bool enabled, GoboCatalog catalog, Func<string, bool> exists)
    {
        string? picked = null;
        var scale = Theme.Current.Metrics.Scale;
        var button = new Vector2(48 * scale);
        var option = new Vector2(64 * scale);
        ImGui.PushID(id);
        using (Ui.Disabled(!enabled))
        {
            var clicked = current == null ? ImGui.Button("None##gobo", button) : Image(current, button);
            if (clicked && enabled)
            {
                existing = [.. catalog.Entries.Where(entry => exists(entry.Path))];
                search = string.Empty;
                Filter();
                ImGui.OpenPopup(Popup);
            }
        }
        Ui.Tooltip(current == null
            ? enabled ? "No texture. Click to pick one." : "No texture."
            : $"{catalog.Name(current)}\n{current}{(enabled ? "\nClick to pick another." : string.Empty)}");
        var style = ImGui.GetStyle();
        // An image button is its image plus the frame padding on each side.
        var cell = option + style.FramePadding * 2;
        var gridWidth = cell.X * Columns + style.ItemSpacing.X * (Columns - 1);
        ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(gridWidth + style.WindowPadding.X * 2 + style.ScrollbarSize,
            cell.Y * Rows + style.ItemSpacing.Y * (Rows - 1) + ImGui.GetFrameHeightWithSpacing() + style.WindowPadding.Y * 2));
        if (ImGui.BeginPopup(Popup, ImGuiWindowFlags.AlwaysAutoResize))
        {
            closeOnEscape();
            ImGui.SetNextItemWidth(gridWidth);
            if (ImGui.InputTextWithHint("##gobo-search", "Search by name or path", ref search, 128))
                Filter();
            var count = EnvTextures.Revealed(shown.Length, frame++);
            for (var i = 0; i < count; i++)
            {
                if (i % Columns != 0)
                    ImGui.SameLine();
                ImGui.PushID(i);
                if (Image(shown[i].Path, option))
                {
                    picked = shown[i].Path;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.PopID();
                Ui.Tooltip($"{shown[i].Name}\n{shown[i].Path}");
            }
            if (shown.Length == 0)
                Ui.Hint(existing.Length == 0 ? "None of these textures are in the game files." : "No texture matches the search.");
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        var cleared = false;
        using (Ui.Disabled(!enabled || current == null))
        {
            if (ImGui.Button("Clear##gobo-clear") && enabled && current != null)
                cleared = true;
        }
        ImGui.PopID();
        return (picked, cleared);
    }

    /// <summary>The textures found that hold the search in their name or path, revealed again from the start.</summary>
    private void Filter()
    {
        shown = [.. existing.Where(entry => GoboCatalog.Matches(entry, search))];
        frame = 0;
    }

    private bool Image(string path, Vector2 size) => ImGui.ImageButton(textures.GetFromGame(path).GetWrapOrEmpty().Handle, size);
}
