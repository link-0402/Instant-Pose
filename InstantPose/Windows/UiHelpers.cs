using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// Small widgets LinkUi doesn't have, drawn in its look (U2). LinkUi is a shared, pinned submodule, so they live here: a glyph toggle that looks
/// pressed while on, a confirm popup whose button names the action, a menu button and a menu item with its disabled reason, and tooltips for
/// each segment of a tab strip.
/// </summary>
internal static class UiHelpers
{
    /// <summary>A native folding header. The status shares its hit area and never changes the header's ID.</summary>
    public static bool Section(string id, string title, string? status = null, bool defaultOpen = false)
    {
        var p = Theme.Current.Palette;
        ImGui.Spacing();
        using var style = Style.Override()
            .Colour(ImGuiCol.Header, p.Control)
            .Colour(ImGuiCol.HeaderHovered, p.ControlHovered)
            .Colour(ImGuiCol.HeaderActive, p.ControlActive);
        var open = ImGui.CollapsingHeader($"{title}###{id}", defaultOpen ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
        if (string.IsNullOrEmpty(status))
            return open;

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var size = ImGui.CalcTextSize(status);
        var x = max.X - ImGui.GetStyle().FramePadding.X - size.X;
        // A narrow pane keeps the extra row in the layout even after the header scrolls out of view.
        if (x < min.X + ImGui.GetTreeNodeToLabelSpacing() + ImGui.CalcTextSize(title).X + ImGui.GetStyle().ItemSpacing.X)
            Ui.HintWrapped(status);
        else if (ImGui.IsItemVisible())
        {
            var colour = status is "Off" or "Game time" or "Zone weather" ? p.TabText : p.Accent;
            ImGui.GetWindowDrawList().AddText(new Vector2(x, (min.Y + max.Y - size.Y) / 2), ImGui.GetColorU32(colour), status);
        }
        return open;
    }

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

    /// <summary>
    /// The popup <paramref name="id"/> as a rename: the name being typed, the present one (<paramref name="name"/>) as its hint, and Rename; Enter
    /// renames too. Open it as a <see cref="ConfirmPopup"/>. True on the frame the rename was asked for, the popup closed.
    /// </summary>
    public static bool RenamePopup(string id, string name, ref string text, int maxLength, Action closeOnEscape)
    {
        if (!ImGui.BeginPopup(id))
            return false;
        closeOnEscape();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(200 * Theme.Current.Metrics.Scale);
        var done = ImGui.InputTextWithHint($"##{id}-text", name, ref text, maxLength, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.Button($"Rename##{id}-apply") || done)
        {
            done = true;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
        return done;
    }

    /// <summary>
    /// The rows of a long list in view, by index, under a list clipper: only those are drawn. <paramref name="height"/> is a row's, or -1 for the
    /// first row's as drawn.
    /// </summary>
    public static IEnumerable<int> RowsInView(int count, float height = -1)
    {
        var clipper = ImGui.ImGuiListClipper();
        try
        {
            clipper.Begin(count, height);
            while (clipper.Step())
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    yield return i;
            clipper.End();
        }
        finally
        {
            clipper.Destroy();
        }
    }

    /// <summary>The picture picked as a thumbnail in Base64, or null with why it was refused: not a PNG or JPEG, too large or unreadable.</summary>
    public static string? ReadThumbnail(string path, out string? problem)
    {
        try
        {
            if (new FileInfo(path).Length > PoseFiles.MaximumImageBytes)
            {
                problem = $"The image is larger than {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB.";
                return null;
            }
            var bytes = File.ReadAllBytes(path);
            problem = PoseFiles.ImageProblem(bytes);
            return problem == null ? Convert.ToBase64String(bytes) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"Couldn't read the image: {e.Message}";
            return null;
        }
    }

    /// <summary>
    /// The next item on the same row when <paramref name="width"/> fits in what is left of it, else at the start of the next row: rows of buttons
    /// wrap in the main window's 340 px rather than clip (R1b).
    /// </summary>
    public static void SameLineIfFits(float width)
    {
        ImGui.SameLine();
        if (ImGui.GetContentRegionAvail().X < width)
            ImGui.NewLine();
    }

    /// <summary>The width of an <c>ImGui.Button</c> or a <c>Ui.ToggleButton</c> showing <paramref name="label"/> (its text before any ##).</summary>
    public static float ButtonWidth(string label) => ImGui.CalcTextSize(Visible(label)).X + ImGui.GetStyle().FramePadding.X * 2;

    /// <summary>The width of a <c>Ui.IconTextButton</c> (or <c>Ui.PrimaryButton</c>) with <paramref name="icon"/> and <paramref name="label"/>.</summary>
    public static float IconTextButtonWidth(FontAwesomeIcon icon, string label)
    {
        float glyph;
        using (Fonts.Icons())
            glyph = ImGui.CalcTextSize(icon.ToIconString()).X;
        return ButtonWidth(label) + glyph + (Visible(label).Length > 0 ? ImGui.GetStyle().ItemInnerSpacing.X : 0);
    }

    /// <summary>The width of a <c>Ui.Checkbox</c> showing <paramref name="label"/>.</summary>
    public static float CheckboxWidth(string label) =>
        ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(Visible(label)).X;

    /// <summary>A label's shown text: what comes before its ## id.</summary>
    private static string Visible(string label)
    {
        var hash = label.IndexOf("##", StringComparison.Ordinal);
        return hash >= 0 ? label[..hash] : label;
    }

    /// <summary>The width of a <see cref="MenuButton"/> showing <paramref name="label"/>.</summary>
    public static float MenuButtonWidth(string label)
    {
        float caret;
        using (Fonts.Icons())
            caret = ImGui.CalcTextSize(FontAwesomeIcon.CaretDown.ToIconString()).X;
        return ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2 + ImGui.GetStyle().ItemInnerSpacing.X + caret;
    }

    /// <summary>A button that opens a menu: its label, then a caret on the right. True on the frame it was clicked.</summary>
    public static bool MenuButton(string label, bool enabled = true)
    {
        var hash = label.IndexOf("##", StringComparison.Ordinal);
        var text = hash >= 0 ? label[..hash] : label;
        bool clicked;
        using (Style.Override().Var(ImGuiStyleVar.ButtonTextAlign, new Vector2(0, .5f)))
        using (Ui.Disabled(!enabled))
            clicked = ImGui.Button(label, new Vector2(MenuButtonWidth(text), 0));
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var p = Theme.Current.Palette;
        var caret = FontAwesomeIcon.CaretDown.ToIconString();
        using (Fonts.Icons())
        {
            var size = ImGui.CalcTextSize(caret);
            ImGui.GetWindowDrawList().AddText(new Vector2(max.X - ImGui.GetStyle().FramePadding.X - size.X, (min.Y + max.Y - size.Y) / 2),
                ImGui.GetColorU32(enabled ? p.Text : p.Disabled), caret);
        }
        return clicked;
    }

    /// <summary>A menu item, disabled with why when refused; the why, else the tip, as its tooltip.</summary>
    public static bool MenuItem(string label, string? refused = null, string? tip = null)
    {
        var clicked = ImGui.MenuItem(label, false, refused == null);
        if ((refused ?? tip) is { } shown && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(shown);
        return clicked;
    }

    /// <summary>
    /// Tooltips for each segment of the <see cref="Ui.TabStrip"/> just drawn from <paramref name="start"/>, sized as it sizes them: a tooltip
    /// after the strip reaches only its last segment.
    /// </summary>
    public static void SegmentTips(Vector2 start, string[] items, string[] tips)
    {
        if (!ImGui.IsWindowHovered())
            return;
        var mouse = ImGui.GetMousePos();
        if (mouse.Y < start.Y || mouse.Y >= start.Y + ImGui.GetFrameHeight())
            return;
        var padding = ImGui.GetStyle().FramePadding.X * 2;
        var x = start.X;
        for (var i = 0; i < items.Length; i++)
        {
            var width = ImGui.CalcTextSize(items[i]).X + padding;
            if (mouse.X >= x && mouse.X < x + width)
            {
                ShowTip(tips[i]);
                return;
            }
            x += width;
        }
    }

    /// <summary>A tooltip in <see cref="Ui.Tooltip"/>'s look, shown now.</summary>
    private static void ShowTip(string text)
    {
        var p = Theme.Current.Palette;
        using var _ = Style.Override()
            .Colour(ImGuiCol.PopupBg, p.Tooltip)
            .Colour(ImGuiCol.Border, p.TooltipBorder)
            .Colour(ImGuiCol.Text, p.Text)
            .Var(ImGuiStyleVar.WindowPadding, Theme.Current.Metrics.WindowPadding);
        ImGui.BeginTooltip();
        ImGui.TextUnformatted(text);
        ImGui.EndTooltip();
    }
}

/// <summary>
/// A window's Escape guard: Escape that closed a popup (or ran a hotkey) mustn't close the window as well, nor reach the game (GPose would end),
/// on any frame it stays held after it did. The game's Escape is taken on those frames whatever has the keyboard; on every other frame it closes
/// the window as usual.
/// </summary>
internal sealed class EscapeGuard(ShortcutKeys keys, Func<bool> escapeRan)
{
    // Escape went down while it did something else: the window ignores it until it is let go.
    private bool held;

    /// <summary>Whether the window being drawn has focus with a popup open, the usual reason Escape does something else.</summary>
    public static bool PopupFocused() =>
        ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) && ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel);

    /// <summary>
    /// Whether the window may close on Escape this frame (its <c>RespectCloseHotkey</c>), with <paramref name="doesElse"/> when Escape does
    /// something else here now; an action Escape already ran this frame, in any window (<c>escapeRan</c>), guards it too (<see cref="EscapeRule"/>).
    /// </summary>
    public bool Respect(bool doesElse)
    {
        var guarded = EscapeRule.Guarded(doesElse, escapeRan());
        (held, var respect) = EscapeRule.Next(ShortcutKeys.Down(VirtualKey.ESCAPE), held, guarded);
        if (respect)
            return true;
        keys.Withhold(VirtualKey.ESCAPE);
        return false;
    }
}
