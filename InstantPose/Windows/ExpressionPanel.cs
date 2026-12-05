using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Pose tab's face expression sliders (p9-map row 47), laid out as Ktisis's Expressions tab lays them out
/// (<c>Interface/Editor/Properties/ActorPropertyList.cs</c>, <c>DrawExpressionsTab</c>, GPL-3.0): by the data's priority, a pair's left and right
/// on one row with its name, Link moving both sides together, and a reset. Each drag is one gesture on the face's bones and one undo step
/// (<see cref="PoseEditor.ExpressionBegin"/>); the weights come from the editor, so an undo moves the sliders back. Off, with why, for a face
/// the data doesn't hold or without a Dawntrail face.
/// </summary>
internal sealed class ExpressionPanel
{
    // Ktisis's default: each side alone.
    private bool link;
    // Whether a slider was held this frame: a drag whose slider stopped drawing (the header folded, another tab) ends with it.
    private bool taken;

    public void Draw(PoseEditor editor)
    {
        if (!ImGui.CollapsingHeader("Face expression##expression-section"))
            return;
        if (editor.Actor == null)
            return;
        if (editor.ExpressionRefusal is { } refused)
        {
            Ui.HintWrapped($"Expression sliders are off: {refused}");
            ImGui.Separator();
            return;
        }
        var set = editor.Expressions!;
        var weights = editor.ExpressionWeights();

        ImGui.Checkbox("Link L/R##expression-link", ref link);
        Ui.Tooltip("Moving one side of a pair moves the other side to the same weight.");
        ImGui.SameLine();
        if (Ui.IconButton("expression-reset", FontAwesomeIcon.UndoAlt, "Reset: every slider back to 0, one undo step. Edits made on the face since stay.",
                editor.CanChange && weights.Any(weight => weight != 0)))
            editor.ExpressionReset();
        var (face, blink) = editor.ExpressionFace;
        ImGui.SameLine();
        Ui.Hint(blink == face ? $"Face {face}" : $"Face {face}, Blink of face {blink}");
        Ui.Tooltip("The face byte of the character's customize data. Blink's bones differ per face; a face the data doesn't list takes the first one's.");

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
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X / 3);
                Slider(editor, weights, left, right, "L");
                ImGui.SameLine(0, spacing);
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X / 2);
                Slider(editor, weights, right, left, "R");
                ImGui.SameLine(0, spacing);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(ExpressionData.Label(entry.Id, false));
            }
            else
            {
                ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X * 2 / 3 + spacing);
                Slider(editor, weights, index, -1, "");
                ImGui.SameLine(0, spacing);
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted(ExpressionData.Label(entry.Id));
            }
        }
        ImGui.Separator();
    }

    /// <summary>After the window drew: a drag whose slider wasn't drawn held this frame ends, one undo step.</summary>
    public void EndUntaken(PoseEditor? editor)
    {
        if (!taken && editor?.ExpressionDragging == true)
            editor.ExpressionEnd();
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
