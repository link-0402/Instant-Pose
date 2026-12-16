using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Appearance window's editor (<see cref="AppearanceWindow"/>; the Posing window's Appearance tab until f765501), on the actor picked in the
/// main window's list. Its first tab is the customize editor (P7.3), Ktisis's layout (<c>Interface/Components/Chara/CustomizeEditorTab.cs</c> with its
/// <c>Popup/FeatureSelectPopup.cs</c> and <c>Popup/ParamColorSelectPopup.cs</c>, GPL-3.0): on the left the sex, tribe and body type, the
/// sliders, the eyes (shape, small iris, colours with the heterochromia link), the mouth with its lip colour, the eyebrows, nose and jaw; on the
/// right the skin, hair and highlight colours, the face paint colour and flip, the icon grids (face, hairstyle, face paint, tail or ears, fur)
/// and the facial feature toggles with their colour; under them every customize byte as a number. The menus and icons come from the CharaMakeType
/// sheet and the colours from <c>human.cmp</c> (<see cref="CustomizeSheets"/>); the icons through Dalamud's texture cache. Each change is one
/// <see cref="ActorAppearances.Set"/> asking for the bytes it changed (a body change also fits the face, hair and other lists to the new tribe,
/// <see cref="CustomizeMenus.Body"/>); a slider sets each new whole value while dragged, as the World tab's sliders do. While a redraw is under
/// way the controls wait, showing the look as last read. A refusal (the sanitizer, a face or hair without a model, the 201 guard) is the
/// window's warning; an actor a tab can't edit gets that tab's reason in the tab. Revert puts the actor back as it was before Instant Pose's
/// first change (<see cref="ActorAppearances.Revert"/>), its gear too. Nothing is saved. The second tab is the gear editor
/// (<c>AppearancePanel.Gear.cs</c>), the third the extended editor with the shader editor under it (<c>AppearancePanel.Extended.cs</c>), the
/// fourth the NPC library (<c>AppearancePanel.Npc.cs</c>), the fifth .chara and MCDF files (<c>AppearancePanel.Chara.cs</c>); Revert also lets
/// go of what those hold. The sixth is the plugin panels and the route (<c>AppearancePanel.Plugins.cs</c>), with their own put back. The tabs
/// stay in view over the tab shown, which scrolls on its own (ui-redesign-map rule 4).
/// </summary>
internal sealed partial class AppearancePanel(ITextureProvider textures, Action closeOnEscape)
{
    private const string GridPopup = "appearance-grid", ColourPopup = "appearance-colour";
    private const string LegacyTattooTexture = "chara/common/texture/decal_equip/_stigma.tex";
    private const int GridColumns = 6, PaletteColumns = 8;

    // The window's tabs, and the one shown; the shader editor sits under the extended one.
    private static readonly string[] Sections = ["Customize", "Gear", "Extended", "NPC", "File", "Plugins"];
    private const int GearSection = 1, ExtendedSection = 2, NpcSection = 3, FileSection = 4, PluginsSection = 5;
    private int section;

    private static readonly string[] RaceNames = ["Hyur", "Elezen", "Lalafell", "Miqo'te", "Roegadyn", "Au Ra", "Hrothgar", "Viera"];

    private static readonly string[] TribeNames =
    [
        "Midlander", "Highlander", "Wildwood", "Duskwight", "Plainsfolk", "Dunesfolk", "Seeker of the Sun", "Keeper of the Moon", "Sea Wolf",
        "Hellsguard", "Raen", "Xaela", "Helion", "The Lost", "Rava", "Veena",
    ];

    // Why the last change was refused, shown until the next one goes through.
    private string? problem;

    // The actor last drawn and its customize as last read, shown while a redraw is under way.
    private (int Index, nint Address) shownFor;
    private byte[]? shown;

    // The eyes unlinked (Ktisis's heterochromia switch: once the eyes differ it stays off until linked again), for the actor shown.
    private bool unlinked;

    // The popup asked for this frame (opened from the frames' own ID stacks would miss), the grid's byte and the colour's byte, list and eye.
    private string? opening;
    private int gridIndex;
    private (int Index, CustomizePalette Palette, bool? Left) colourFor;

    /// <summary>Why an actor's customize can't be edited here, or null (a redraw under way isn't a reason: it waits).</summary>
    public static string? Refused(PoseSession session, int objectIndex)
    {
        var appearances = session.Appearances;
        if (appearances.Resolve(objectIndex).Problem is { } problem)
            return problem;
        if (appearances.Redrawing(objectIndex) != null)
            return null;
        if (appearances.Read(objectIndex) is not { } read)
            return LookUnread;
        if (read.Drawn.ModelId != 0)
            return $"It wears model {read.Drawn.ModelId}, not a human one: it has no customize to edit.";
        return read.Human ? null : "Its draw object isn't a human: it has no customize to edit.";
    }

    /// <summary>Why a tab shows nothing for an actor whose look can't be read, worded as the setter's own.</summary>
    private const string LookUnread = "Couldn't read the actor's look. It may still be loading.";

    /// <summary>
    /// The editor for <paramref name="actor"/>, after the window's Open Penumbra on its line; <paramref name="charas"/>, <paramref name="mcdf"/>
    /// and <paramref name="dialogs"/> for the File tab.
    /// </summary>
    public void Draw(PoseSession session, ActorPose actor, CharaFileActions? charas, McdfFileActions? mcdf, FileDialogManager dialogs)
    {
        var index = actor.ObjectIndex;
        var appearances = session.Appearances;
        if ((index, actor.Address) != shownFor)
        {
            shownFor = (index, actor.Address);
            shown = null;
            shownLook = null;
            unlinked = false;
            problem = null;
            charaNote = null;
        }
        var baseline = appearances.Baseline.Find(index);
        var changed = baseline != null && baseline.Actor == new LookActor(index, actor.Address);
        var held = session.Holds.HeldOn(index, actor.Address);
        ImGui.SameLine();
        // Off on an actor whose look isn't ours to change (a stand-in, another GPose Together member's spawn): nothing is released either.
        var refused = appearances.Resolve(index).Problem;
        if (Ui.IconTextButton(FontAwesomeIcon.Undo, "Revert",
                refused ?? "Restore this actor's look from before your first change in this GPose, and release its held tints, wetness and colours.",
                enabled: refused == null && (changed || held != HeldFields.None) && appearances.Redrawing(index) == null))
        {
            // The held values first, on the draw objects as they are before a revert redraws.
            problem = held != HeldFields.None ? session.Holds.Release(index, HeldFields.All) : null;
            if (changed)
                problem = appearances.Revert(index).Problem ?? problem;
        }
        var redrawing = appearances.Redrawing(index) != null;
        if (redrawing)
        {
            ImGui.SameLine();
            Ui.Hint("Redrawing...");
        }
        Ui.HintWrapped("Only this GPose actor changes, and only you see it. Nothing is saved; unloading the plugin restores the look.");
        if (problem != null)
            Ui.Banner("appearance-problem", Severity.Warning, problem);
        Ui.TabStrip("appearance-section", Sections, ref section);
        // The tab shown scrolls on its own under the tabs, which stay in view.
        if (ImGui.BeginChild("appearance-section-body", Vector2.Zero))
            DrawSection(session, actor, redrawing, charas, mcdf, dialogs);
        ImGui.EndChild();
    }

    private void DrawSection(PoseSession session, ActorPose actor, bool redrawing, CharaFileActions? charas, McdfFileActions? mcdf, FileDialogManager dialogs)
    {
        var index = actor.ObjectIndex;
        switch (section)
        {
            case GearSection:
                DrawGear(session, index, redrawing);
                return;
            case ExtendedSection:
                DrawExtended(session, index, redrawing);
                // An actor the extended editor refuses has its banner already: no second one for the shader editor.
                if (!redrawing && GearRefused(session, index) != null)
                    return;
                ImGui.Spacing();
                Ui.SectionHeader("Shader colours");
                DrawShader(session, index, redrawing);
                return;
            case NpcSection:
                DrawNpc(session, index, redrawing);
                return;
            case FileSection:
                DrawChara(session, index, actor.Address, redrawing, charas, dialogs);
                DrawMcdf(session, index, actor.Address, mcdf, dialogs);
                return;
            case PluginsSection:
                DrawPlugins(session, index);
                return;
        }
        DrawCustomize(session, index, redrawing);
    }

    private void DrawCustomize(PoseSession session, int index, bool redrawing)
    {
        var appearances = session.Appearances;
        if (session.CustomizeSheet.Problem is { } sheets)
            Ui.Banner("appearance-sheets", Severity.Warning, $"Part of the character creation data couldn't be read: {sheets}");

        LookRead? read = null;
        if (!redrawing)
        {
            if (Refused(session, index) is { } why)
            {
                Ui.Banner("appearance-refused", Severity.Info, why);
                return;
            }
            read = appearances.Read(index);
            shown = read?.Drawn.Customize;
        }
        if (shown is not { } customize)
        {
            Ui.Hint("Waiting for the actor to be drawn...");
            return;
        }
        unlinked |= CustomizeEyes.Odd(customize);
        var (tribe, sex) = (customize[ActorLook.Tribe], customize[ActorLook.Sex]);
        var menus = session.CustomizeSheet.Menus(tribe, sex);
        var edit = new Editing(session, index, read?.Drawn, customize, menus);
        using (Ui.Disabled(redrawing))
        {
            if (menus == null)
                Ui.Hint(session.CustomizeSheet.Load() ? $"The game has no character creation menus for tribe {tribe}, sex {sex}: only the bytes below." : "Reading the character creation data...");
            else
                DrawFrames(edit);
            DrawBytes(edit);
        }
        if (opening != null)
        {
            ImGui.OpenPopup(opening);
            opening = null;
        }
        DrawGrid(edit);
        DrawColours(edit);
    }

    /// <summary>What one frame's controls change: the actor, its drawn look now (null while a redraw is under way), the customize shown and its menus.</summary>
    private sealed record Editing(PoseSession Session, int Index, ActorLook? Drawn, byte[] Customize, MakeMenus? Menus)
    {
        public byte this[int index] => Customize[index];

        public MakeFeature? Feature(int index) => Menus?.Find(index);

        public CmpPalette Palette(CustomizePalette palette) => Session.CustomizeSheet.Palette(palette, Customize[ActorLook.Tribe], Customize[ActorLook.Sex]);
    }

    /// <summary>Sets the bytes that change through the setter, one set for the change; a refusal becomes the warning.</summary>
    private void Write(Editing edit, (byte[] Customize, LookFields Asked) change)
    {
        if (change.Asked == LookFields.None || edit.Drawn is not { } drawn)
            return;
        problem = edit.Session.Appearances.Set(edit.Index, drawn with { Customize = change.Customize }, change.Asked).Problem;
    }

    private void Write(Editing edit, params (int Index, byte Value)[] bytes) => Write(edit, CustomizeMenus.With(edit.Customize, bytes));

    // ---- Left and right ----

    private void DrawFrames(Editing edit)
    {
        var scale = Theme.Current.Metrics.Scale;
        var available = ImGui.GetContentRegionAvail();
        var side = MathF.Max(available.X * .38f, 240 * scale);
        var height = MathF.Max(available.Y * .62f, 300 * scale);
        if (ImGui.BeginChild("appearance-side", new Vector2(side, height), true))
            DrawSide(edit);
        ImGui.EndChild();
        ImGui.SameLine();
        if (ImGui.BeginChild("appearance-main", new Vector2(0, height), true))
            DrawMain(edit);
        ImGui.EndChild();
    }

    private void DrawSide(Editing edit)
    {
        var (tribe, sex) = (edit[ActorLook.Tribe], edit[ActorLook.Sex]);
        if (Ui.IconButton("appearance-sex", sex == LookSanitizer.Masculine ? FontAwesomeIcon.Mars : FontAwesomeIcon.Venus,
                sex == LookSanitizer.Masculine ? "Masculine. Click for feminine." : "Feminine. Click for masculine."))
        {
            var other = (byte)(sex == LookSanitizer.Masculine ? LookSanitizer.Feminine : LookSanitizer.Masculine);
            Write(edit, CustomizeMenus.Body(edit.Customize, tribe, other, edit.Session.CustomizeSheet.Menus(tribe, other)));
        }
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##appearance-tribe", TribeName(tribe)))
        {
            closeOnEscape();
            for (var t = (byte)1; t <= TribeNames.Length; t++)
                if (ImGui.Selectable(TribeName(t), t == tribe) && t != tribe)
                    Write(edit, CustomizeMenus.Body(edit.Customize, t, sex, edit.Session.CustomizeSheet.Menus(t, sex)));
            ImGui.EndCombo();
        }
        Ui.Tooltip("The race and tribe. A change redraws the actor; a face, hair or other choice the new tribe lacks becomes its first.");
        DrawBodyType(edit, tribe, sex);

        ImGui.Spacing();
        DrawSlider(edit, CustomizeIndex.Height, "Height");
        if (edit.Feature(CustomizeIndex.BustSize) != null)
            DrawSlider(edit, CustomizeIndex.BustSize, "Bust size");
        DrawSlider(edit, CustomizeIndex.MuscleMass, "Muscle, tail or ears");

        ImGui.Spacing();
        DrawList(edit, CustomizeIndex.EyeShape, "Eye shape");
        var eyes = edit[CustomizeIndex.EyeShape];
        var small = CustomizeFlags.Has(eyes);
        if (ImGui.Checkbox("Small iris##appearance-iris", ref small))
            Write(edit, (CustomizeIndex.EyeShape, CustomizeFlags.WithFlag(eyes, small)));
        DrawEyes(edit);

        ImGui.Spacing();
        DrawList(edit, CustomizeIndex.Mouth, "Mouth");
        if (edit.Feature(CustomizeIndex.LipColor) is not { Options.Length: > 0 })
        {
            var mouth = edit[CustomizeIndex.Mouth];
            var lips = CustomizeFlags.Has(mouth);
            if (ImGui.Checkbox("##appearance-lip-on", ref lips))
                Write(edit, (CustomizeIndex.Mouth, CustomizeFlags.WithFlag(mouth, lips)));
            Ui.Tooltip("Lip colour on or off.");
            ImGui.SameLine();
            using (Ui.Disabled(!lips))
                Swatch(edit, CustomizeIndex.LipColor, CustomizePalette.Lips, null);
            ImGui.SameLine();
            ImGui.TextUnformatted(edit.Feature(CustomizeIndex.LipColor)?.Name ?? "Lip colour");
        }

        ImGui.Spacing();
        DrawList(edit, CustomizeIndex.Eyebrows, "Eyebrows");
        DrawList(edit, CustomizeIndex.Nose, "Nose");
        DrawList(edit, CustomizeIndex.Jaw, "Jaw");
        if (edit.Feature(ActorLook.TailShape) is { Kind: MenuKind.List })
            DrawList(edit, ActorLook.TailShape, "Ears");
    }

    private void DrawBodyType(Editing edit, byte tribe, byte sex)
    {
        var now = edit[ActorLook.BodyType];
        var allowed = LookSanitizer.BodyTypes(tribe, sex);
        Ui.Label("Body", "Normal for everyone; old and young for some tribes. A change redraws the actor.");
        using (Ui.Disabled(allowed.Length < 2 && allowed.Contains(now)))
        {
            if (!ImGui.BeginCombo("##appearance-body", BodyTypeName(now)))
                return;
        }
        closeOnEscape();
        foreach (var type in allowed)
            if (ImGui.Selectable(BodyTypeName(type), type == now) && type != now)
                Write(edit, (ActorLook.BodyType, type));
        ImGui.EndCombo();
    }

    /// <summary>A 0 to 100 slider under the game's name for the byte; each new whole value is set while dragged.</summary>
    private void DrawSlider(Editing edit, int index, string fallback)
    {
        var value = (int)edit[index];
        Ui.Label(edit.Feature(index)?.Name ?? fallback, "0 to 100; Ctrl+click to type.");
        if (ImGui.SliderInt($"##appearance-slider-{index}", ref value, 0, 100, "%d", ImGuiSliderFlags.AlwaysClamp))
            Write(edit, (index, (byte)value));
    }

    /// <summary>A numbered menu (Ktisis's <c>DrawFeatParams</c>): the step buttons go to the next listed value; the switch bit kept.</summary>
    private void DrawList(Editing edit, int index, string fallback)
    {
        var feature = edit.Feature(index);
        if (feature is not { Options.Length: > 0 })
            return;
        var now = edit[index];
        var flagged = CustomizeFlags.Flagged(index);
        var value = flagged ? CustomizeFlags.ValueOf(now) : now;
        var typed = (int)value;
        Ui.Label(feature.Name.Length > 0 ? feature.Name : fallback, $"Choices: {string.Join(", ", feature.Options.Select(option => option.Value))}.");
        if (ImGui.InputInt($"##appearance-list-{index}", ref typed, 1) && CustomizeMenus.Step(feature.Options, value, typed) is { } next)
            Write(edit, (index, flagged ? CustomizeFlags.WithValue(now, next) : next));
    }

    /// <summary>The eye colours: the link and one swatch, or a swatch per eye (Ktisis's <c>DrawEyeColorSwitch</c>).</summary>
    private void DrawEyes(Editing edit)
    {
        if (Ui.IconButton("appearance-eye-link", unlinked ? FontAwesomeIcon.Unlink : FontAwesomeIcon.Link,
                unlinked ? "Each eye its own colour. Click to give the right eye the left's." : "Both eyes one colour. Click to colour each on its own."))
        {
            if (unlinked)
                Write(edit, CustomizeEyes.Link(edit.Customize));
            unlinked = !unlinked;
        }
        ImGui.SameLine();
        if (unlinked)
        {
            Swatch(edit, CustomizeIndex.EyeColorRight, CustomizePalette.Eyes, false);
            ImGui.SameLine();
            Swatch(edit, CustomizeIndex.EyeColorLeft, CustomizePalette.Eyes, true);
        }
        else
            Swatch(edit, CustomizeIndex.EyeColorRight, CustomizePalette.Eyes, false);
        ImGui.SameLine();
        ImGui.TextUnformatted(unlinked ? "Eyes (right, left)" : "Eyes");
    }

    private void DrawMain(Editing edit)
    {
        // The colour rows wrap where the pane is too narrow for them side by side.
        var gap = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X;
        ColourRow(edit, CustomizeIndex.SkinColor, CustomizePalette.Skin, "Skin");
        UiHelpers.SameLineIfFits(gap + ImGui.CalcTextSize(edit.Feature(CustomizeIndex.HairColor)?.Name ?? "Hair").X);
        ColourRow(edit, CustomizeIndex.HairColor, CustomizePalette.Hair, "Hair");
        UiHelpers.SameLineIfFits(gap * 2 + ImGui.CalcTextSize("Highlights").X);
        var highlights = edit[CustomizeIndex.Highlights];
        var on = CustomizeFlags.Has(highlights);
        if (ImGui.Checkbox("##appearance-highlights", ref on))
            Write(edit, (CustomizeIndex.Highlights, CustomizeFlags.WithFlag(highlights, on)));
        Ui.Tooltip("Highlights on or off.");
        ImGui.SameLine();
        using (Ui.Disabled(!on))
            Swatch(edit, CustomizeIndex.HighlightsColor, CustomizePalette.Highlights, null);
        ImGui.SameLine();
        ImGui.TextUnformatted("Highlights");

        ColourRow(edit, CustomizeIndex.FacePaintColor, CustomizePalette.FacePaint, "Face paint colour");
        UiHelpers.SameLineIfFits(UiHelpers.CheckboxWidth("Flip face paint"));
        var paint = edit[CustomizeIndex.FacePaint];
        var flipped = CustomizeFlags.Has(paint);
        if (ImGui.Checkbox("Flip face paint##appearance-paint-flip", ref flipped))
            Write(edit, (CustomizeIndex.FacePaint, CustomizeFlags.WithFlag(paint, flipped)));

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("Face, hair and features##appearance-icons", ImGuiTreeNodeFlags.DefaultOpen))
            foreach (var index in new[] { ActorLook.Face, CustomizeIndex.Hairstyle, CustomizeIndex.FacePaint, ActorLook.TailShape, CustomizeIndex.LipColor })
                if (edit.Feature(index) is { Kind: MenuKind.Icons, Options.Length: > 0 } feature)
                    DrawIconFeature(edit, feature);
        var toggles = edit.Menus?.ToggleNames is { Length: > 0 } names ? string.Join(", ", names) : "Facial features";
        if (ImGui.CollapsingHeader($"{toggles}##appearance-features"))
            DrawFeatures(edit);
    }

    private void ColourRow(Editing edit, int index, CustomizePalette palette, string fallback)
    {
        Swatch(edit, index, palette, null);
        ImGui.SameLine();
        ImGui.TextUnformatted(edit.Feature(index)?.Name ?? fallback);
    }

    /// <summary>A colour swatch; a click opens the palette for the byte (for an eye, linked eyes take it both).</summary>
    private void Swatch(Editing edit, int index, CustomizePalette palette, bool? left)
    {
        var value = edit[index];
        var colour = edit.Palette(palette).Colour(value) is { } packed ? ImGui.ColorConvertU32ToFloat4(packed) : Vector4.Zero;
        if (ImGui.ColorButton($"{value}##appearance-swatch-{index}", colour))
        {
            colourFor = (index, palette, left);
            opening = ColourPopup;
        }
        Ui.Tooltip($"{ActorLook.CustomizeNames[index]} {value}. Click to pick another.");
    }

    /// <summary>A feature with icons (Ktisis's <c>DrawFeatIconParams</c>): its icon opens the grid, then its name and number.</summary>
    private void DrawIconFeature(Editing edit, MakeFeature feature)
    {
        var index = feature.Index;
        var flagged = CustomizeFlags.Flagged(index);
        var now = edit[index];
        var value = flagged ? CustomizeFlags.ValueOf(now) : now;
        var size = new Vector2(44 * Theme.Current.Metrics.Scale);
        ImGui.PushID($"appearance-icon-{index}");
        if (IconButton(feature.Options.FirstOrDefault(option => option.Value == value), value, size))
        {
            gridIndex = index;
            opening = GridPopup;
        }
        Ui.Tooltip($"{feature.Name}: click for the choices.");
        ImGui.SameLine();
        ImGui.BeginGroup();
        ImGui.TextUnformatted(feature.Name);
        var typed = (int)value;
        ImGui.SetNextItemWidth(110 * Theme.Current.Metrics.Scale);
        if (ImGui.InputInt("##number", ref typed, 1) && CustomizeMenus.Step(feature.Options, value, typed) is { } next)
            Write(edit, (index, flagged ? CustomizeFlags.WithValue(now, next) : next));
        ImGui.EndGroup();
        ImGui.PopID();
    }

    /// <summary>An option's icon as a button, or its number where it has none ("None" for 0 on face paint).</summary>
    private bool IconButton(MakeOption option, byte value, Vector2 size)
    {
        // A missing icon file would throw from GetFromGameIcon, every frame: such an option shows its number.
        if (option.Icon != 0 && textures.TryGetFromGameIcon(new GameIconLookup(option.Icon), out var icon))
            return ImGui.ImageButton(icon.GetWrapOrEmpty().Handle, size);
        return ImGui.Button(value == 0 ? "None" : $"{value}", size + ImGui.GetStyle().FramePadding * 2);
    }

    /// <summary>The facial feature toggles (Ktisis's <c>DrawFacialFeatureToggles</c>): the face's seven icons and the legacy tattoo, the byte as a number, and the colour.</summary>
    private void DrawFeatures(Editing edit)
    {
        var features = edit[CustomizeIndex.FacialFeatures];
        var icons = edit.Menus?.IconsFor(edit[ActorLook.Face]) ?? [];
        var size = new Vector2(36 * Theme.Current.Metrics.Scale);
        var active = ImGui.GetColorU32(ImGuiCol.ButtonActive);
        for (var bit = 0; bit < CustomizeFlags.Toggles; bit++)
        {
            if (bit % 4 != 0)
                ImGui.SameLine();
            var on = CustomizeFlags.Feature(features, bit);
            ImGui.PushID($"appearance-feature-{bit}");
            ImGui.PushStyleColor(ImGuiCol.Button, on ? active : 0);
            var texture = bit == CustomizeFlags.LegacyTattoo ? textures.GetFromGame(LegacyTattooTexture)
                : bit < icons.Length && icons[bit] != 0 && textures.TryGetFromGameIcon(new GameIconLookup(icons[bit]), out var icon) ? icon : null;
            var clicked = texture != null ? ImGui.ImageButton(texture.GetWrapOrEmpty().Handle, size) : ImGui.Button($"{bit + 1}", size + ImGui.GetStyle().FramePadding * 2);
            ImGui.PopStyleColor();
            ImGui.PopID();
            Ui.Tooltip((bit == CustomizeFlags.LegacyTattoo ? "The legacy tattoo" : $"Feature {bit + 1}") + (on ? ": on. Click to take it off." : ": off. Click to put it on."));
            if (clicked)
                Write(edit, (CustomizeIndex.FacialFeatures, CustomizeFlags.ToggleFeature(features, bit)));
        }
        var typed = (int)features;
        Ui.Label("Bits", "The toggles as one number, 0 to 255.");
        if (ImGui.InputInt("##appearance-features-number", ref typed, 1) && typed is >= 0 and <= byte.MaxValue)
            Write(edit, (CustomizeIndex.FacialFeatures, (byte)typed));
        ColourRow(edit, CustomizeIndex.TattooColor, CustomizePalette.Feature, "Feature colour");
    }

    /// <summary>Every customize byte as a number (0 to 255, set on Enter or a step), for what the menus don't offer.</summary>
    private void DrawBytes(Editing edit)
    {
        if (!ImGui.CollapsingHeader("Every byte##appearance-bytes"))
            return;
        Ui.HintWrapped("The 26 customize bytes as the game keeps them. Enter or a step sets one; race, tribe, sex, body type and ears are checked as in the menus.");
        for (var index = 0; index < ActorLook.CustomizeSize; index++)
        {
            var typed = (int)edit[index];
            Ui.Label(ActorLook.CustomizeNames[index]);
            if (ImGui.InputInt($"##appearance-byte-{index}", ref typed, 1, 10, flags: ImGuiInputTextFlags.EnterReturnsTrue) && typed is >= 0 and <= byte.MaxValue)
                Write(edit, (index, (byte)typed));
        }
    }

    // ---- Popups ----

    /// <summary>Ktisis's feature popup: every option of the byte as an icon with its number; a click sets it (the popup stays open to try others).</summary>
    private void DrawGrid(Editing edit)
    {
        if (!ImGui.BeginPopup(GridPopup))
            return;
        closeOnEscape();
        if (edit.Feature(gridIndex) is not { } feature)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }
        var scale = Theme.Current.Metrics.Scale;
        var size = new Vector2(52 * scale);
        var cell = size + ImGui.GetStyle().FramePadding * 2 + ImGui.GetStyle().ItemSpacing;
        var rows = (feature.Options.Length + GridColumns - 1) / GridColumns;
        ImGui.TextUnformatted(feature.Name);
        var flagged = CustomizeFlags.Flagged(gridIndex);
        var now = edit[gridIndex];
        var value = flagged ? CustomizeFlags.ValueOf(now) : now;
        var active = ImGui.GetColorU32(ImGuiCol.ButtonActive);
        var height = MathF.Min(rows, 4.5f) * (cell.Y + ImGui.GetTextLineHeightWithSpacing());
        using (Ui.Disabled(edit.Drawn == null))
        {
            if (ImGui.BeginChild("##appearance-grid-list", new Vector2(cell.X * GridColumns + ImGui.GetStyle().ScrollbarSize, height)))
            {
                for (var i = 0; i < feature.Options.Length; i++)
                {
                    var option = feature.Options[i];
                    if (i % GridColumns != 0)
                        ImGui.SameLine();
                    ImGui.PushID(i);
                    ImGui.BeginGroup();
                    ImGui.PushStyleColor(ImGuiCol.Button, option.Value == value ? active : 0);
                    var clicked = IconButton(option, option.Value, size);
                    ImGui.PopStyleColor();
                    Ui.Muted($"{option.Value}");
                    ImGui.EndGroup();
                    ImGui.PopID();
                    if (clicked && option.Value != value)
                        Write(edit, (gridIndex, flagged ? CustomizeFlags.WithValue(now, option.Value) : option.Value));
                }
            }
            ImGui.EndChild();
        }
        ImGui.EndPopup();
    }

    /// <summary>
    /// Ktisis's colour popup: a light palette's light switch (the 0x80 bit), the colour's number, then the colours eight to a row; a click sets
    /// it (for an eye, both while linked).
    /// </summary>
    private void DrawColours(Editing edit)
    {
        if (!ImGui.BeginPopup(ColourPopup))
            return;
        closeOnEscape();
        var (index, kind, left) = colourFor;
        var palette = edit.Palette(kind);
        var now = edit[index];
        void Pick(byte value)
        {
            if (left is { } eye)
                Write(edit, CustomizeMenus.With(edit.Customize, CustomizeEyes.Pick(eye, value, !unlinked)));
            else
                Write(edit, (index, value));
        }
        using (Ui.Disabled(edit.Drawn == null))
        {
            ImGui.TextUnformatted(left is { } side ? unlinked ? side ? "Left eye" : "Right eye" : "Both eyes" : edit.Feature(index)?.Name ?? ActorLook.CustomizeNames[index]);
            if (palette.Light)
            {
                var light = CustomizeFlags.Has(now);
                if (ImGui.Checkbox("Light##appearance-colour-light", ref light))
                    Pick(CustomizeFlags.WithFlag(now, light));
                Ui.Tooltip("The lighter, see-through version of the colour (the byte's 0x80 bit).");
            }
            int typed = palette.Light ? CustomizeFlags.ValueOf(now) : now;
            ImGui.SetNextItemWidth(ImGui.GetFrameHeight() * PaletteColumns);
            if (ImGui.InputInt("##appearance-colour-number", ref typed, 1) && typed is >= 0 and <= byte.MaxValue)
                Pick(palette.Light ? CustomizeFlags.WithValue(now, (byte)typed) : (byte)typed);
            if (palette.Colours.Length == 0)
                Ui.Hint(edit.Session.CustomizeSheet.Load() ? "No colours for this tribe and sex." : "Reading the colours...");
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
            for (var i = 0; i < palette.Shown; i++)
            {
                if (i % PaletteColumns != 0)
                    ImGui.SameLine();
                var colour = ImGui.ColorConvertU32ToFloat4(palette.Colours[palette.Light && CustomizeFlags.Has(now) ? i + CustomizeFlags.Bit : i]);
                if (ImGui.ColorButton($"{i}##appearance-colour-{i}", colour, ImGuiColorEditFlags.AlphaPreview))
                    Pick(palette.Light ? CustomizeFlags.WithValue(now, (byte)i) : (byte)i);
            }
            ImGui.PopStyleVar();
        }
        ImGui.EndPopup();
    }

    private static string TribeName(byte tribe) =>
        tribe is >= 1 and <= 16 ? $"{RaceNames[LookSanitizer.RaceOf(tribe) - 1]}: {TribeNames[tribe - 1]}" : $"Tribe {tribe}";

    private static string BodyTypeName(byte type) => type switch
    {
        LookSanitizer.Normal => "Normal",
        LookSanitizer.Old => "Old",
        LookSanitizer.Young => "Young",
        _ => $"Body type {type}",
    };
}
