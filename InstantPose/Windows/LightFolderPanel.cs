using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// A Lights folder's lighting setup panel (lighting-setups-map L3 and L4), which the main window draws while the Scene window has the folder
/// picked (<see cref="ScenePick.LightFolder"/>): how many lights the folder holds; the subject (any GPose actor; at first the one the centre was
/// set on, else the GPose target, else you) and Set centre; Size, Turn and Strength, each drag through the group's setters
/// (<see cref="LightSetupGroups"/>, ranges from <see cref="LightSetupMath"/>); Turn to camera and Move to actor; Darken surroundings, the
/// scene's one slider (<see cref="DarkenSurroundings"/>), with the note that the lighting stops following the time of day and weather while it is
/// above 0 (indoors, also that the house's brightness is lowered); and Save as a lighting setup (name and description) into your list. Everything but the subject, Set centre and Darken is off, with
/// a hint, until the folder has a centre (<see cref="LightSetupGroups.ControlsOff"/>). A folder gone (deleted, GPose ended, a scene load's new
/// ids) drops the pick. Every action is <see cref="LightSetupActions"/>' or the group's own. Framework thread only.
/// </summary>
internal sealed class LightFolderPanel(LightSetupActions actions)
{
    // The folder the fields below were set for; the last action's problem and note; the subject picked; the name and description to save.
    private Guid? shownFor;
    private string? problem;
    private string? note;
    private int? subjectIndex;
    private string saveName = string.Empty;
    private string saveDescription = string.Empty;

    /// <summary>The picked Lights folder (the Scene window's click and a placed setup set it); null for none.</summary>
    public Guid? Folder { get; set; }

    public void Draw(PoseSession session, ActorRoster? roster)
    {
        if (!session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Lightbulb, "Not in GPose", "Enter GPose to place and edit lighting setups.");
            return;
        }
        var groups = session.LightGroups;
        if (Folder is not { } id || session.Tree.Find(id) is not { } folder || !LightSetupGroups.Pickable(folder))
        {
            Folder = null;
            Ui.EmptyState(FontAwesomeIcon.FolderOpen, "No folder picked", "Pick a lights folder in the list.");
            return;
        }
        if (shownFor != id)
        {
            shownFor = id;
            problem = null;
            note = null;
            subjectIndex = null;
            saveName = LightSetupStore.NameProblem(folder.Name) == null ? folder.Name : string.Empty;
            saveDescription = string.Empty;
        }
        if (problem != null)
            Ui.Banner("light-folder-problem", Severity.Warning, problem);
        if (note != null)
            Ui.Banner("light-folder-note", Severity.Info, note);
        var count = groups.Lights(id).Count;
        Ui.SectionHeader(folder.Name, count == 1 ? "1 light" : $"{count} lights");

        var subject = DrawSubject(session, roster, groups.Find(id));
        if (Ui.IconTextButton(FontAwesomeIcon.Crosshairs, "Set centre##light-folder-centre", "Centre the lights on the subject's head, facing the camera."))
        {
            (problem, note) = actions.SetCentre(id, subject);
        }
        var off = groups.ControlsOff(id);
        // Another GPose Together member editing one of its lights: the controls would move theirs too.
        var held = groups.Held(id);
        if (off != null)
            Ui.HintWrapped("Set a centre to use the controls below.");
        else if (held != null)
            Ui.HintWrapped(held);
        using (Ui.Disabled(off != null || held != null))
            DrawControls(groups, id, subject);
        DrawDarken(session);
        using (Ui.Disabled(off != null))
            DrawSave(session, id);
    }

    /// <summary>The subject picker: every GPose actor, at first the one the centre was set on, else the GPose target, else you. Its object index, or null for none.</summary>
    private int? DrawSubject(PoseSession session, ActorRoster? roster, LightSetupGroup? group)
    {
        var rows = roster?.Rows() ?? [];
        if (rows.Count == 0)
            return null;
        var wanted = subjectIndex;
        if (wanted == null && group?.Subject is { } kept && rows.Any(row => row.Id == kept))
            wanted = kept.ObjectIndex;
        wanted ??= actions.Subject(null).Actor?.ObjectIndex;
        var at = Math.Max(0, rows.FindIndex(row => row.Index == wanted));
        Ui.Label("Subject", "The actor whose head the lights centre on.");
        if (Ui.Combo("##light-folder-subject", ref at, [.. rows.Select(row => row.Shown)]))
            subjectIndex = rows[at].Index;
        if (group?.Subject is { } set && session.Tracker.Resolve(set) == 0)
            Ui.Hint("The actor this centre was set on is gone.");
        return rows[at].Index;
    }

    private void DrawControls(LightSetupGroups groups, Guid id, int? subject)
    {
        var group = groups.Find(id);
        Ui.SectionHeader("Lights");
        var size = group?.Size ?? 1;
        Ui.Label("Size", "Moves the lights nearer or farther, scaling range and intensity so the brightness holds.");
        if (ImGui.SliderFloat("##light-folder-size", ref size, LightSetupMath.MinSize, LightSetupMath.MaxSize, "×%.2f", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp))
            Act(groups.SetSize(id, size));
        var turn = group?.Turn ?? 0;
        Ui.Label("Turn", "Turns the lights around the centre.");
        if (ImGui.SliderFloat("##light-folder-turn", ref turn, -LightSetupMath.MaxTurn, LightSetupMath.MaxTurn, "%.0f°", ImGuiSliderFlags.AlwaysClamp))
            Act(groups.SetTurn(id, turn));
        var strength = group?.Strength ?? 1;
        Ui.Label("Strength", "Scales every light's intensity.");
        if (ImGui.SliderFloat("##light-folder-strength", ref strength, LightSetupMath.MinStrength, LightSetupMath.MaxStrength, "×%.2f",
                ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp))
            Act(groups.SetStrength(id, strength));
        if (Ui.IconTextButton(FontAwesomeIcon.Video, "Turn to camera##light-folder-turn-to", "Turn the lights so their front faces the camera again."))
            (problem, note) = actions.TurnToCamera(id);
        UiHelpers.SameLineIfFits(UiHelpers.IconTextButtonWidth(FontAwesomeIcon.User, "Move to actor"));
        if (Ui.IconTextButton(FontAwesomeIcon.User, "Move to actor##light-folder-move-to", "Move the lights to the subject's head."))
            Act(actions.MoveToActor(id, subject));
    }

    /// <summary>Darken surroundings: it sets the environment's sections, so it is greyed while another GPose Together member has control of the scene.</summary>
    private void DrawDarken(PoseSession session)
    {
        var darken = session.Darken;
        Ui.SectionHeader("Surroundings");
        var held = WorldPanel.DrawHeld(session, "light-folder-darken-held");
        var percent = darken.Percent;
        Ui.Label("Darken", "Dims the sun, moon and ambient light, the fog and the clouds for the whole scene.");
        using (Ui.Disabled(held != null))
        {
            if (ImGui.SliderFloat("##light-folder-darken", ref percent, 0, DarkenSurroundings.Max, "%.0f%%", ImGuiSliderFlags.AlwaysClamp))
                Act(darken.Set(percent));
        }
        if (held != null)
            Ui.Tooltip(held);
        if (darken.Percent > 0)
            Ui.HintWrapped("The lighting, fog and clouds no longer follow the time of day and weather.");
        if (darken.BrightnessBase != null)
            Ui.HintWrapped("The house's brightness is lowered too.");
    }

    private void DrawSave(PoseSession session, Guid id)
    {
        var store = session.LightSetups;
        Ui.SectionHeader("Save as a lighting setup");
        if (store.Unsaved)
            Ui.Hint("Test changes, not saved.");
        if (store.Problem is { } stored)
            Ui.Banner("light-folder-store", Severity.Warning, stored);
        Ui.LabeledInput("Name", "##light-folder-save-name", ref saveName, LightSetupStore.MaxName, "Setup name");
        Ui.LabeledInput("Description", "##light-folder-save-description", ref saveDescription, LightSetupRecords.MaxDescription, "Optional");
        var refusal = LightSetupStore.NameProblem(saveName);
        var replaces = refusal == null && store.Find(saveName) != null;
        if (Ui.IconTextButton(FontAwesomeIcon.Save, replaces ? "Replace##light-folder-save" : "Save##light-folder-save",
                refusal ?? (replaces ? $"Replace your lighting setup {saveName.Trim()}." : "Save these lights as your own lighting setup."), enabled: refusal == null))
        {
            var (setup, why) = actions.Save(id, saveName, saveDescription);
            problem = why;
            note = setup != null ? $"Saved as {setup.Name}. Find it under Lighting setup... in the Lights + menu." : null;
        }
    }

    /// <summary>An action's refusal shown, or the last problem and note cleared.</summary>
    private void Act(string? why)
    {
        problem = why;
        note = null;
    }
}
