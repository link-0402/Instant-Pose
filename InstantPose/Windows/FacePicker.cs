using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The named expressions above the sliders (<see cref="ExpressionPanel"/>): the picker (yours first, then the favourites, then all, with a search),
/// one for the whole face or, combined, one for the eyes and brows and one for the mouth and cheeks; the strength; and saving the face
/// as it stands. Every change goes through the editor (<see cref="PoseEditor.FacePick"/>).
/// </summary>
internal sealed class FacePicker(Action closeOnEscape)
{
    private const string SavePopup = "face-save";
    private const string RenamePopup = "face-rename";
    private const string DeletePopup = "face-delete";

    private string search = string.Empty;
    private string saveName = string.Empty;
    private string renaming = string.Empty;
    private string renameText = string.Empty;
    // Why the last save, rename or delete was refused.
    private string? problem;
    // Whether a Rename or Delete popup was open over the list this frame.
    private bool nested;

    /// <summary>The section for an actor that can wear one. True while the strength slider is held.</summary>
    public bool Draw(PoseEditor editor)
    {
        var worn = editor.FaceWorn;
        var combine = editor.FaceCombine;
        Picker(editor, combine ? "Eyes and brows" : "Expression", worn?.Eyes, false);
        if (combine)
            Picker(editor, "Mouth and cheeks", worn?.Mouth, true);

        Ui.Label("Strength");
        var held = false;
        using (Ui.Disabled(worn is not { IsNone: false }))
        {
            var strength = (worn is { IsNone: false } ? worn.Strength : 1) * 100;
            ImGui.SetNextItemWidth(-1);
            var changed = ImGui.SliderFloat("##face-strength", ref strength, 0, WornFace.MaxStrength * 100, "%.0f%%", ImGuiSliderFlags.AlwaysClamp);
            var ended = ImGui.IsItemDeactivated();
            if (ImGui.IsItemActive())
            {
                held = true;
                if (!editor.FaceDragging)
                    editor.FaceBegin();
            }
            if (changed && editor.FaceDragging)
                editor.FaceMove(strength / 100);
            if (ended)
                editor.FaceEnd();
        }

        using (Ui.Disabled(!editor.CanChange))
            if (Ui.Checkbox("Combine##face-combine", ref combine))
                editor.FaceSetCombine(combine);
        Ui.Tooltip("Use one expression for the eyes and another for the mouth.");
        const string save = "Save this face...";
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.Save, save));
        var edited = editor.FaceEdited;
        if (Ui.IconTextButton(FontAwesomeIcon.Save, save, edited ? "Save the whole face as your own expression." : "Change the face first.",
                enabled: edited && editor.CanChange))
        {
            saveName = string.Empty;
            problem = null;
            ImGui.OpenPopup(SavePopup);
        }
        DrawSave(editor);
        ImGui.Separator();
        return held;
    }

    /// <summary>The label, the button naming the expression worn, and its list.</summary>
    private void Picker(PoseEditor editor, string label, NamedFace? face, bool mouth)
    {
        ImGui.PushID(mouth ? "face-mouth" : "face-eyes");
        Ui.Label(label);
        // One of yours goes by its name now, renamed since or not.
        var name = face == null ? "None" : editor.Session.SavedFaces.Faces.FirstOrDefault(own => own.Id == face.Id)?.Name ?? face.Name;
        if (UiHelpers.MenuButton($"{name}##pick", editor.CanChange))
        {
            problem = null;
            ImGui.OpenPopup("list");
        }
        DrawList(editor, face, mouth);
        ImGui.PopID();
    }

    /// <summary>The list stays open on a click, so expressions can be tried one after the other; a click outside or Escape closes it.</summary>
    private void DrawList(PoseEditor editor, NamedFace? worn, bool mouth)
    {
        if (!ImGui.BeginPopup("list"))
            return;
        nested = false;
        var scale = Theme.Current.Metrics.Scale;
        var builtIn = editor.Session.BuiltInFaces;
        var store = editor.Session.SavedFaces;
        if ((problem ?? store.Problem ?? builtIn.Problem) is { } shown)
        {
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 260 * scale);
            ImGui.TextUnformatted(shown);
            ImGui.PopTextWrapPos();
        }
        if (store.Unsaved)
            Ui.Hint("Test changes, not saved.");
        if (ImGui.IsWindowAppearing())
        {
            search = string.Empty;
            ImGui.SetKeyboardFocusHere();
        }
        Ui.SearchBox("##face-search", ref search, "Search expressions");
        if (ImGui.BeginChild("##face-list", new Vector2(260 * scale, 320 * scale)))
        {
            // Copies: a click may rename or delete one, or change the favourites.
            var yours = store.Faces.Where(face => NamedFaces.Matches(face, search)).ToArray();
            var all = builtIn.Faces.Where(face => NamedFaces.Matches(face, search)).ToArray();
            var favourites = all.Where(face => editor.IsFavouriteFace(face.Id)).ToArray();
            if (search.Trim().Length == 0 && ImGui.Selectable("None", worn == null))
                editor.FacePick(null, mouth);
            if (yours.Length == 0 && all.Length == 0)
                Ui.Hint("No expressions match.");
            Rows(editor, "Yours", yours, worn, mouth, true);
            Rows(editor, "Favourites", favourites, worn, mouth, false);
            Rows(editor, "All", all, worn, mouth, false);
        }
        ImGui.EndChild();
        // Escape in a popup over the list closes that one alone.
        if (!nested)
            closeOnEscape();
        ImGui.EndPopup();
    }

    private void Rows(PoseEditor editor, string heading, NamedFace[] faces, NamedFace? worn, bool mouth, bool yours)
    {
        if (faces.Length == 0)
            return;
        Ui.SectionHeader(heading);
        ImGui.PushID(heading);
        foreach (var face in faces)
        {
            ImGui.PushID(face.Id);
            var actions = (yours ? 2 : 1) * (ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X);
            if (ImGui.Selectable($"{face.Name}##wear", worn?.Id == face.Id, ImGuiSelectableFlags.None,
                    new Vector2(MathF.Max(80 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X - actions), 0)))
                editor.FacePick(face, mouth);
            ImGui.SameLine();
            if (yours)
                Own(editor, face);
            else
            {
                var favourite = editor.IsFavouriteFace(face.Id);
                if (UiHelpers.IconToggle("star", FontAwesomeIcon.Star, ref favourite, favourite ? "Remove from favourites" : "Add to favourites", ghost: true))
                    editor.SetFavouriteFace(face.Id, favourite);
            }
            ImGui.PopID();
        }
        ImGui.PopID();
    }

    /// <summary>Rename and Delete for one of yours.</summary>
    private void Own(PoseEditor editor, NamedFace face)
    {
        var store = editor.Session.SavedFaces;
        if (Ui.IconButton("rename", FontAwesomeIcon.Pen, "Rename"))
        {
            renaming = face.Id;
            renameText = face.Name;
            ImGui.OpenPopup(RenamePopup);
        }
        // Asked before they are drawn, as Escape closes them there.
        nested |= ImGui.IsPopupOpen(RenamePopup) || ImGui.IsPopupOpen(DeletePopup);
        if (renaming == face.Id && ImGui.BeginPopup(RenamePopup))
        {
            closeOnEscape();
            if (ImGui.IsWindowAppearing())
                ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(200 * Theme.Current.Metrics.Scale);
            var done = ImGui.InputTextWithHint("##face-rename-text", face.Name, ref renameText, NamedFaceFiles.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
            if (ImGui.Button("Rename##face-rename-apply") || done)
            {
                problem = store.Rename(face.Id, renameText);
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if (Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete", danger: true))
            ImGui.OpenPopup(DeletePopup);
        if (UiHelpers.ConfirmPopup(DeletePopup, $"Delete the expression {face.Name}?", "Delete", closeOnEscape))
            problem = store.Delete(face.Id);
    }

    private void DrawSave(PoseEditor editor)
    {
        if (!ImGui.BeginPopup(SavePopup))
            return;
        closeOnEscape();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(200 * Theme.Current.Metrics.Scale);
        var enter = ImGui.InputTextWithHint("##face-save-name", "Expression name", ref saveName, NamedFaceFiles.MaxName, ImGuiInputTextFlags.EnterReturnsTrue);
        var unnamed = NamedFaceFiles.NameProblem(saveName);
        var replaces = unnamed == null && editor.Session.SavedFaces.Named(saveName) != null;
        if (Ui.IconTextButton(FontAwesomeIcon.Save, replaces ? "Replace" : "Save",
                unnamed ?? "The face stays as it is, and the sliders start again from 0.", enabled: unnamed == null) || enter && unnamed == null)
        {
            problem = editor.FaceSave(saveName);
            if (problem == null)
                ImGui.CloseCurrentPopup();
        }
        if (problem != null)
            Ui.Hint(problem);
        ImGui.EndPopup();
    }
}
