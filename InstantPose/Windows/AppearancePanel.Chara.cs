using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Appearance tab's File section (P7.7): <c>.chara</c> files (Anamnesis's format, which Brio and Ktisis read and write) through a file
/// picker, after Brio's <c>ActorAppearanceWindow</c> import and export buttons and Ktisis's <c>CharaImportUI</c> (GPL-3.0): what an import takes
/// as switches (the NPC library's parts, remembered), apply to this actor, spawn a copy of you that takes the file once it is drawn (through the
/// override table, so a later redraw keeps it), and save this actor's drawn look. A refusal is the tab's warning; Revert puts the actor back.
/// </summary>
internal sealed partial class AppearancePanel
{
    private const string CharaFilter = "Character files{.chara}";

    // What the last file action did, shown under the buttons until the next one.
    private string? charaNote;

    private void DrawChara(PoseSession session, int index, nint address, bool redrawing, CharaFileActions? charas, FileDialogManager dialogs)
    {
        if (charas == null)
        {
            Ui.Hint("The .chara files need the posing core.");
            return;
        }
        Ui.HintWrapped("A .chara file (Anamnesis, Brio and Ktisis write them): apply it to this actor, spawn a copy of you that takes it, or save this actor's look as one. "
            + "What an import takes is remembered; a part the file doesn't have, its glasses included, is left as it is.");
        var parts = charas.Parts;
        Ui.Label("Take", "What a file gives the actor. The colours the shader editor holds go with the part they colour: hair and highlights with the hair, lips, eyes and the feature with the face, skin and muscle tone with the body.");
        foreach (var part in NpcApply.Each)
        {
            if (part != NpcApply.Each[0])
                ImGui.SameLine();
            var on = (parts & part) != 0;
            if (ImGui.Checkbox($"{NpcApply.Name(part)}##appearance-chara-part-{part}", ref on))
                charas.Parts = on ? parts | part : parts & ~part;
        }
        foreach (var (preset, label, help) in NpcPresets)
        {
            if (preset != NpcPresets[0].Parts)
                ImGui.SameLine();
            if (ImGui.SmallButton($"{label}##appearance-chara-preset"))
                charas.Parts = preset;
            Ui.Tooltip(help.Replace("the NPC", "the file", StringComparison.Ordinal));
        }

        ImGui.Spacing();
        var refused = redrawing ? "Wait for the redraw." : GearRefused(session, index);
        if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, "Apply a .chara file...", refused ?? $"Pick a file and give this actor its {NpcApply.Describe(charas.Parts)}. Revert puts it back.",
                enabled: refused == null && charas.Parts != NpcParts.None))
            dialogs.OpenFileDialog("Apply a .chara file", CharaFilter, (ok, paths) =>
            {
                if (!ok || paths.Count == 0)
                    return;
                charaNote = null;
                if (CharaFileActions.Load(paths[0], out var why) is not { } file)
                {
                    problem = why;
                    return;
                }
                charas.Remember(paths[0]);
                problem = charas.Apply(index, address, file, charas.Parts);
                if (problem == null)
                    charaNote = $"Applied {Path.GetFileName(paths[0])} to actor {index}.";
            }, 1, charas.Folder, false);
        ImGui.SameLine();
        var gposing = session.GPose.IsGPosing;
        if (Ui.IconTextButton(FontAwesomeIcon.UserPlus, "Spawn from a .chara file...",
                gposing ? $"Pick a file: a copy of your GPose character is spawned (with the Actors tab's New actor options) and takes the file's {NpcApply.Describe(charas.Parts)} once it is drawn." : "Spawning needs GPose.",
                enabled: gposing && charas.Parts != NpcParts.None))
            dialogs.OpenFileDialog("Spawn from a .chara file", CharaFilter, (ok, paths) =>
            {
                if (!ok || paths.Count == 0)
                    return;
                charaNote = null;
                if (CharaFileActions.Load(paths[0], out var why) is not { } file)
                {
                    problem = why;
                    return;
                }
                charas.Remember(paths[0]);
                var (spawned, spawnProblem) = charas.Spawn(file, charas.Parts);
                problem = spawnProblem;
                if (spawned != null && spawnProblem == null)
                    charaNote = $"Spawned actor {spawned.Actor.ObjectIndex}; {Path.GetFileName(paths[0])} goes on once it is drawn.";
            }, 1, charas.Folder, false);
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Save, "Save as .chara...", refused ?? "Saves this actor's drawn look (and the shader colours, when the shader editor holds one) as a .chara file Brio and Ktisis read.",
                enabled: refused == null))
            dialogs.SaveFileDialog("Save as a .chara file", CharaFilter, "Character", CharaFiles.Extension, (ok, path) =>
            {
                if (!ok)
                    return;
                charaNote = null;
                if (session.Appearances.Resolve(index).Actor is not { } actor || actor.Address != address)
                {
                    problem = $"Actor {index} changed before the file was saved.";
                    return;
                }
                problem = charas.Save(index, path);
                if (problem == null)
                    charaNote = $"Saved actor {index}'s look as {Path.GetFileName(path)}.";
            }, charas.Folder, false);

        foreach (var entry in session.Charas.Pending)
            Ui.Hint(entry.Wait == CharaWait.Spawn ? $"Spawn {entry.Actor.ObjectIndex}: waiting for it to be drawn..." : $"Actor {entry.Actor.ObjectIndex}: the file's colours go on once its redraw ends...");
        if (session.Charas.Last is { Problem: { } last } result && !session.Charas.Waiting(result.Actor.ObjectIndex))
            Ui.HintWrapped($"Last .chara apply, actor {result.Actor.ObjectIndex}: {last}");
        else if (charaNote != null)
            Ui.Hint(charaNote);
    }

    private const string McdfFilter = "MCDF files{.mcdf}";

    /// <summary>
    /// The File section's MCDF part (P7.9): an MCDF file (Mare's format, by rootdarkarchon; Brio and Ktisis read it) on a spawn of Instant Pose's
    /// only, or on a new spawn of you, after Brio's MCDF import button and Ktisis's <c>PluginDataEditorTab</c> MCDF load (GPL-3.0).
    /// </summary>
    private void DrawMcdf(PoseSession session, int index, nint address, McdfFileActions? mcdf, FileDialogManager dialogs)
    {
        if (mcdf == null)
            return;
        ImGui.Separator();
        Ui.HintWrapped("An MCDF file (Mare's format, which Brio and Ktisis read): its mod files, Glamourer look and Customize+ profile, on a spawn of Instant Pose's only. "
            + "The files go into a temporary Penumbra collection the spawn keeps until it is deleted, GPose ends or the plugin unloads; nothing is saved.");
        var ours = session.Spawns.Views.FirstOrDefault(view => view.Actor.ObjectIndex == index && view.Actor.Address == address);
        var refused = mcdf.Busy ? "An MCDF file is still being read."
            : ours == null ? "MCDF files go only on actors Instant Pose spawned: spawn one from the file, or pick a spawn."
            : !ours.Settled ? "The spawn isn't drawn yet." : null;
        if (Ui.IconTextButton(FontAwesomeIcon.FileImport, "Apply an MCDF file...", refused ?? "Pick a file and put it on this spawn; a file it had before goes.",
                enabled: refused == null))
            dialogs.OpenFileDialog("Apply an MCDF file", McdfFilter, (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    problem = mcdf.Apply(index, address, paths[0]);
            }, 1, mcdf.Folder, false);
        ImGui.SameLine();
        var gposing = session.GPose.IsGPosing;
        if (Ui.IconTextButton(FontAwesomeIcon.UserPlus, "Spawn from an MCDF file...",
                !gposing ? "Spawning needs GPose." : mcdf.Busy ? "An MCDF file is still being read."
                    : "Pick a file: a copy of your GPose character is spawned (with the Actors tab's New actor options, without your Glamourer look and Customize+ profile) and takes the file once it is drawn.",
                enabled: gposing && !mcdf.Busy))
            dialogs.OpenFileDialog("Spawn from an MCDF file", McdfFilter, (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    problem = mcdf.Spawn(paths[0]);
            }, 1, mcdf.Folder, false);
        if (ours?.Mcdf is { } on)
            Ui.Hint($"This spawn wears {Path.GetFileName(on.Source)}.");
        foreach (var entry in session.Mcdf.Pending)
            Ui.Hint($"Spawn {entry.Actor.ObjectIndex}: {entry.Load.Source} waits for it to be drawn...");
        if (mcdf.Status != null)
            Ui.HintWrapped(mcdf.Status);
        else if (session.Mcdf.Last is { Problem: { } last } result)
            Ui.HintWrapped($"Last MCDF apply, spawn {result.Actor.ObjectIndex}: {last}");
    }
}
