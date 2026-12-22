using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The pose editor's face expression sliders (p9-map row 47), laid out as Ktisis's Expressions tab lays them out
/// (<c>Interface/Editor/Properties/ActorPropertyList.cs</c>, <c>DrawExpressionsTab</c>, GPL-3.0): by the data's priority, a pair's left and right
/// on one row with its name, Link moving both sides together, and a reset. Each drag is one gesture on the face's bones and one undo step
/// (<see cref="PoseEditor.ExpressionBegin"/>); the weights come from the editor, so an undo moves the sliders back. Off, with why, for a face
/// the data doesn't hold or without a Dawntrail face. The named expressions are above them (<see cref="FacePicker"/>), on faces without sliders too.
/// </summary>
internal sealed class ExpressionPanel(Action closeOnEscape)
{
    private readonly FacePicker faces = new(closeOnEscape);
    // Ktisis's default: each side alone.
    private bool link;
    // Whether a slider was held this frame: a drag whose slider stopped drawing (the header folded, another pick) ends with it.
    private bool taken;

    public void Draw(PoseEditor editor)
    {
        if (!ImGui.CollapsingHeader("Face expression##expression-section"))
            return;
        if (editor.Actor == null)
            return;
        if (editor.FaceRefusal == null)
            taken |= faces.Draw(editor);
        if (editor.ExpressionRefusal is { } refused)
        {
            Ui.HintWrapped($"Sliders unavailable: {refused}");
            ImGui.Separator();
            return;
        }
        var set = editor.Expressions!;
        var weights = editor.ExpressionWeights();

        Ui.Checkbox("Link L/R##expression-link", ref link);
        Ui.Tooltip("Move both sides of a pair together.");
        ImGui.SameLine();
        if (Ui.IconButton("expression-reset", FontAwesomeIcon.UndoAlt, "Reset every slider to 0. Other face edits stay.",
                editor.CanChange && editor.ExpressionsHeld))
            editor.ExpressionReset();
        var (face, blink) = editor.ExpressionFace;
        var faceText = blink == face ? $"Face {face}" : $"Face {face} (blinks as face {blink})";
        UiHelpers.SameLineIfFits(ImGui.CalcTextSize(faceText).X);
        ImGui.AlignTextToFramePadding();
        Ui.Hint(faceText);
        Ui.Tooltip("The actor's face type. Faces without their own blink use the first face's.");

        // Each slider's name over it, so the sliders keep the width of the main window's 340 px (R1b); a pair's two sides share the row.
        var spacing = ImGui.GetStyle().ItemInnerSpacing.X;
        var drawn = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in set.Expressions.OrderBy(entry => entry.Priority))
        {
            if (!drawn.Add(entry.Id))
                continue;
            var index = ExpressionData.IndexOf(entry.Id);
            if (entry.Pair is { } pair)
            {
                drawn.Add(pair);
                var other = ExpressionData.IndexOf(pair);
                var (left, right) = entry.Id[^1] == 'R' ? (other, index) : (index, other);
                Ui.Label(ExpressionData.Label(entry.Id, false));
                var half = MathF.Max(1, (ImGui.GetContentRegionAvail().X - spacing) / 2);
                ImGui.SetNextItemWidth(half);
                Slider(editor, weights, left, right, "L");
                ImGui.SameLine(0, spacing);
                ImGui.SetNextItemWidth(half);
                Slider(editor, weights, right, left, "R");
            }
            else
            {
                Ui.Label(ExpressionData.Label(entry.Id));
                ImGui.SetNextItemWidth(-1);
                Slider(editor, weights, index, -1, "");
            }
        }
        ImGui.Separator();
    }

    /// <summary>After the window drew: a drag whose slider wasn't drawn held this frame ends, one undo step.</summary>
    public void EndUntaken(PoseEditor? editor)
    {
        if (!taken && editor?.ExpressionDragging == true)
            editor.ExpressionEnd();
        if (!taken)
            editor?.FaceEnd();
        taken = false;
    }

    /// <summary>One slider's frame: taking it begins the gesture, moving it sends the weight (and the other side's, linked), letting go ends it.</summary>
    private void Slider(PoseEditor editor, float[] weights, int slider, int other, string side)
    {
        var weight = weights[slider];
        var changed = ImGui.SliderFloat($"##expression-{ExpressionData.Ids[slider]}", ref weight, 0, 1, side.Length > 0 ? $"%.3f {side}" : "%.3f",
            ImGuiSliderFlags.AlwaysClamp);
        if (ImGui.IsItemDeactivated())
            editor.ExpressionEnd();
        if (ImGui.IsItemActive())
        {
            taken = true;
            if (!editor.ExpressionDragging)
                editor.ExpressionBegin();
        }
        if (changed && editor.ExpressionDragging)
            editor.ExpressionMove(link && other >= 0 ? [slider, other] : [slider], weight);
    }
}
