using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Appearance tab's extended and shader editors (P7.5, rows 155 and 156). Extended, after Brio's <c>UI/Controls/Editors/ExtendedAppearanceEditor.cs</c>
/// and Ktisis's <c>Interface/Windows/Editors/ActorWindow.cs</c> (lines 117 to 176, GPL-3.0): the alpha and the model id, each one
/// <see cref="ActorAppearances.Set"/> (the alpha in place, the model id by a redraw); the tints of the character and of each weapon (colour and
/// amount, Brio's three) and the four wetness fields by ClientStructs' names (Ktisis's three sliders and the fourth). Shader, after Brio's
/// <c>UI/Controls/Editors/ModelShaderEditor.cs</c>: the muscle tone (0 to 2, as stored) and the skin, lip, hair, highlight, left and right eye
/// and feature colours, shown through Brio's colour transform (<see cref="ShaderColour"/>), the eyes by ClientStructs' <c>LeftColor</c> and
/// <c>RightColor</c>. The tints, wetness and colours are held (<see cref="LookHolds"/>): written again every frame while set; each row's undo
/// lets its field go, putting back the value found. A refusal is the tab's warning. Nothing is saved.
/// </summary>
internal sealed partial class AppearancePanel
{
    private static readonly HeldField[] TintFields = [HeldField.CharacterTint, HeldField.MainHandTint, HeldField.OffHandTint];

    // Ktisis's and Brio's ranges: the wetness 0 to 1, its depth 0 to 3.
    private static readonly (HeldField Field, float Max, string Help)[] WetnessRows =
    [
        (HeldField.WeatherWetness, 1, "How wet the weather has made the actor."),
        (HeldField.SwimmingWetness, 1, "How wet swimming has made the actor (Brio's Wet)."),
        (HeldField.WetnessDepth, 3, "How far up the wetness reaches (Brio's Wet Depth)."),
        (HeldField.ForcedWetness, 1, "A wetness the game forces; neither Brio nor Ktisis edits it."),
    ];

    private static readonly HeldField[] ColourFields =
    [
        HeldField.SkinColor, HeldField.LipColor, HeldField.HairColor, HeldField.HighlightsColor, HeldField.LeftEyeColor, HeldField.RightEyeColor,
        HeldField.FeatureColor,
    ];

    /// <summary>Why an actor's shader colours can't be edited here, or null (a redraw under way isn't a reason: it waits).</summary>
    public static string? ShaderRefused(PoseSession session, int objectIndex)
    {
        var appearances = session.Appearances;
        if (appearances.Resolve(objectIndex).Problem is { } problem)
            return problem;
        if (appearances.Redrawing(objectIndex) != null)
            return null;
        if (session.Holds.Read(objectIndex) is not { } read)
            return "Its look can't be read (isn't it drawn yet?).";
        return (read.Readable & HeldFields.Shader) == HeldFields.Shader ? null
            : $"Its colours can't be read ({LookHolds.Unreadable(HeldField.SkinColor, read)}): it has no skin, hair or eye colours to edit.";
    }

    private void DrawExtended(PoseSession session, int index, bool redrawing)
    {
        LookRead? read = null;
        if (!redrawing)
        {
            if (GearRefused(session, index) is { } why)
            {
                Ui.Banner("appearance-extended-refused", Severity.Info, why);
                return;
            }
            read = session.Appearances.Read(index);
            shownLook = read?.Drawn;
        }
        if (shownLook is not { } look)
        {
            Ui.Hint("Waiting for the actor to be drawn...");
            return;
        }
        // Null while a redraw is under way: the controls wait.
        var drawn = read?.Drawn;
        var held = redrawing ? null : session.Holds.Read(index);
        using (Ui.Disabled(drawn == null))
        {
            Ui.SectionHeader("Alpha and model");
            var alpha = look.Alpha;
            Ui.Label("Alpha", "Character.Alpha: 0 is gone, 1 is solid. Revert or an unload in GPose puts it back.");
            if (ImGui.SliderFloat("##appearance-alpha", ref alpha, 0, 1, "%.2f", ImGuiSliderFlags.AlwaysClamp) && drawn != null)
                WriteGear(session, index, (drawn with { Alpha = alpha }, LookFields.Alpha));
            var model = look.ModelId;
            Ui.Label("Model id", "ModelContainer.ModelCharaId: 0 for a player race, another number for that model (a monster, an NPC, a mount). Enter sets it; it redraws the actor. Some models may not draw on a player.");
            if (ImGui.InputInt("##appearance-model", ref model, 0, 0, flags: ImGuiInputTextFlags.EnterReturnsTrue) && drawn != null)
                WriteGear(session, index, (drawn with { ModelId = model }, LookFields.ModelId));
        }
        using (Ui.Disabled(held == null))
        {
            Ui.SectionHeader("Tints");
            Ui.HintWrapped("Held: written again every frame while set, on this actor only. A row's undo lets it go and puts back the value found.");
            foreach (var field in TintFields)
                HeldRow(session, index, held, field, "The colour laid over it and how strongly (Brio's tint: the fourth value).", (value, width) =>
                {
                    var colour = new Vector3(value.X, value.Y, value.Z);
                    var amount = value.W;
                    var spacing = ImGui.GetStyle().ItemSpacing.X;
                    ImGui.SetNextItemWidth((width - spacing) * .6f);
                    var changed = ImGui.ColorEdit3("##colour", ref colour, ImGuiColorEditFlags.Float);
                    ImGui.SameLine();
                    ImGui.SetNextItemWidth((width - spacing) * .4f);
                    changed |= ImGui.SliderFloat("##amount", ref amount, 0, 1, "amount %.2f");
                    return changed ? new Vector4(colour, amount) : null;
                });
            Ui.SectionHeader("Wetness");
            foreach (var (field, max, help) in WetnessRows)
                HeldRow(session, index, held, field, help, (value, width) =>
                {
                    var wet = value.X;
                    ImGui.SetNextItemWidth(width);
                    return ImGui.SliderFloat("##wetness", ref wet, 0, max, "%.2f") ? new Vector4(wet, 0, 0, 0) : null;
                });
            ReleaseAll(session, index, HeldFields.Extended, "the tints and wetness");
        }
    }

    private void DrawShader(PoseSession session, int index, bool redrawing)
    {
        HeldRead? read = null;
        if (!redrawing)
        {
            if (ShaderRefused(session, index) is { } why)
            {
                Ui.Banner("appearance-shader-refused", Severity.Info, why);
                return;
            }
            read = session.Holds.Read(index);
        }
        if (read == null)
        {
            Ui.Hint("Waiting for the actor to be drawn...");
            return;
        }
        Ui.HintWrapped("The colours the game's shaders draw this actor with. Held: written again every frame while set, over the Customize section's colours. A row's undo lets it go and puts back the colour found.");
        HeldRow(session, index, read, HeldField.MuscleTone, "How strongly the muscles show, 0 to 2, as the game stores it (Brio's).", (value, width) =>
        {
            var tone = value.X;
            ImGui.SetNextItemWidth(width);
            return ImGui.SliderFloat("##muscle", ref tone, 0, 2, "%.2f") ? new Vector4(tone, 0, 0, 0) : null;
        });
        foreach (var field in ColourFields)
            HeldRow(session, index, read, field, "Shown as Brio and Glamourer show it: the square root of what the game stores.", (value, width) =>
            {
                var shown = ShaderColour.ToDisplay(value);
                ImGui.SetNextItemWidth(width);
                if (field == HeldField.LipColor)
                    return ImGui.ColorEdit4("##colour", ref shown, ImGuiColorEditFlags.Float | ImGuiColorEditFlags.AlphaBar) ? ShaderColour.ToStored(shown) : null;
                var colour = new Vector3(shown.X, shown.Y, shown.Z);
                return ImGui.ColorEdit3("##colour", ref colour, ImGuiColorEditFlags.Float) ? ShaderColour.ToStored(new Vector4(colour, shown.W)) : null;
            });
        ReleaseAll(session, index, HeldFields.Shader, "the shader colours");
    }

    /// <summary>
    /// A held field's row: its label, the widget given the value shown (ours while held, else as read) and its width, and the undo that lets
    /// it go (enabled while held). A new value from the widget is held. A field that can't be read now says why.
    /// </summary>
    private void HeldRow(PoseSession session, int index, HeldRead? read, HeldField field, string help, Func<Vector4, float, Vector4?> widget)
    {
        var heldNow = (session.Holds.HeldOn(index, shownFor.Address) & HeldLayout.Bit(field)) != 0;
        var label = HeldLayout.Label(field) + (heldNow ? " (held)" : string.Empty);
        Ui.Label(label, $"{help}\n{HeldLayout.Source(field)}.");
        Vector4? shown = heldNow && session.Holds.Find(index)?.Fields.GetValueOrDefault(field) is { } held ? held.Value
            : read != null && (read.Readable & HeldLayout.Bit(field)) != 0 ? read[field] : null;
        ImGui.PushID($"appearance-held-{field}");
        if (shown is not { } value)
        {
            Ui.Hint(read == null ? "Waiting for the actor to be drawn..." : $"Can't be set: {LookHolds.Unreadable(field, read)}.");
            ImGui.PopID();
            return;
        }
        var width = MathF.Max(40 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - ImGui.GetFrameHeight() - ImGui.GetStyle().ItemSpacing.X);
        var changed = widget(value, width);
        ImGui.SameLine();
        if (Ui.IconButton("release", FontAwesomeIcon.Undo, "Let it go: no longer held, the value found put back.", heldNow))
            problem = session.Holds.Release(index, HeldLayout.Bit(field));
        ImGui.PopID();
        if (changed is { } set)
            problem = session.Holds.Set(index, new Dictionary<HeldField, Vector4> { [field] = set });
    }

    private void ReleaseAll(PoseSession session, int index, HeldFields fields, string what)
    {
        ImGui.Spacing();
        if (Ui.IconTextButton(FontAwesomeIcon.Undo, $"Let go of all##appearance-release-{fields}", $"Lets go of {what} held on this actor, each put back as found.",
                enabled: (session.Holds.HeldOn(index, shownFor.Address) & fields) != HeldFields.None))
            problem = session.Holds.Release(index, fields);
    }
}
