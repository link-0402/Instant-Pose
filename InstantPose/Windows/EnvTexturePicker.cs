using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using LinkUi;
using Lumina.Data.Files;

namespace InstantPose.Windows;

/// <summary>
/// The World editor's texture field (p6-map row 135): the texture shown as a button that opens a grid of the game's textures of that kind, and
/// the id typed beside it. Ktisis's <c>Interface/Components/Environment/SetTextureSelect.cs</c> (GPL-3.0): the button, the six-wide popup grid
/// and the staggered loads, here a budget of five more each frame (<see cref="EnvTextures.Revealed"/>) rather than a task, over only the ids
/// whose texture exists (<see cref="EnvTextures.Existing"/>, up to Brio's highest id per kind, <c>UI/Controls/Selectors/TextureSelector.cs</c>),
/// since the game's texture lookup never says a file is missing. One popup is open at a time, so one picker serves every texture field.
/// A sky shows its whole day, time left to right (<see cref="EnvTextures.SkyDay"/>), read from the game's data and made into a texture once
/// per id, kept until the picker is disposed: the game's preview of a sky texture shows only its first slice, about midnight. Clouds, cloud
/// sides, dust, and a sky whose file isn't an A8R8G8B8 texture that fits, show the game's preview.
/// </summary>
internal sealed class EnvTexturePicker(ITextureProvider textures, IDataManager data, Action closeOnEscape) : IDisposable
{
    private const int Columns = 6;
    private const int Rows = 4;
    private const string Popup = "texture-popup";

    private uint[] ids = [];
    private int frame;
    // The skies' whole-day pictures by id; null for a sky whose file couldn't be read that way, so it isn't read again.
    private readonly Dictionary<uint, IDalamudTextureWrap?> skies = [];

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

    private bool Image(EnvTexture kind, uint id, Vector2 size)
    {
        var wrap = kind == EnvTexture.Sky ? Sky(id) : null;
        return ImGui.ImageButton((wrap ?? textures.GetFromGame(EnvTextures.Path(kind, id)).GetWrapOrEmpty()).Handle, size);
    }

    /// <summary>
    /// The sky's whole-day picture, made the first time it is drawn: mip 0 of its file (Lumina's <see cref="TexFile"/>, from the header's first
    /// surface offset). Null when the file is missing, isn't A8R8G8B8, or is too short.
    /// </summary>
    private unsafe IDalamudTextureWrap? Sky(uint id)
    {
        if (skies.TryGetValue(id, out var wrap))
            return wrap;
        try
        {
            // Lumina's B8G8R8A8 is the game's A8R8G8B8 (one value, 0x1450; the A8R8G8B8 name is obsolete).
            if (data.GetFile<TexFile>(EnvTextures.Path(EnvTexture.Sky, id)) is { Header.Format: TexFile.TextureFormat.B8G8R8A8 } file)
            {
                var header = file.Header;
                var start = header.OffsetToSurface[0];
                if (start <= file.Data.Length && EnvTextures.SkyDay(file.Data.AsSpan((int)start), header.Width, header.Height, header.Depth) is { } image)
                    wrap = textures.CreateFromRaw(RawImageSpecification.Rgba32(header.Depth, header.Height), image, "InstantPose.SkyPicker");
            }
        }
        catch (Exception)
        {
            wrap = null;
        }
        skies[id] = wrap;
        return wrap;
    }

    public void Dispose()
    {
        foreach (var wrap in skies.Values)
            wrap?.Dispose();
        skies.Clear();
    }
}
