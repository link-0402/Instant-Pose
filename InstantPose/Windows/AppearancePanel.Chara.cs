using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Appearance window's File tab (P7.7): <c>.chara</c> files (Anamnesis's format, which Brio and Ktisis read and write) through a file
/// picker, after Brio's <c>ActorAppearanceWindow</c> import and export buttons and Ktisis's <c>CharaImportUI</c> (GPL-3.0): what an import takes
/// as switches (the NPC library's parts, remembered), apply to this actor, spawn a copy of you that takes the file once it is drawn (through the
/// override table, so a later redraw keeps it), and save this actor's drawn look. A refusal is the window's warning; Revert puts the actor back.
/// </summary>
internal sealed partial class AppearancePanel
{
    private const string CharaFilter = "Character files{.chara}";

    // What the last file action did, shown under the buttons until the next one or another actor.
    private string? charaNote;

    // The actor whose tab started the last MCDF read, whose status it is.
    private (int Index, nint Address)? mcdfFor;

    /// <summary>
    /// A .chara dialog's outcome, why it failed or else its note, for the actor it was opened for: dropped when another actor is shown by the
    /// time the dialog ends, so it never lands on that actor's tab (the action itself still ran).
    /// </summary>
    private void Report((int Index, nint Address) openedFor, string? why, string? note = null)
    {
        if (openedFor != shownFor)
            return;
        problem = why;
        charaNote = why == null ? note : null;
    }

    /// <summary>An MCDF dialog's outcome: the read's status is now this actor's; why it couldn't start shows only while the actor is shown.</summary>
    private void ReportMcdf((int Index, nint Address) openedFor, string? why)
    {
        mcdfFor = openedFor;
        if (openedFor == shownFor)
            problem = why;
    }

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
        if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, "Apply a .chara file...", refused ?? $"Pick a file and give this actor its {NpcApply.Describe(charas.Parts)}. Revert restores it.",
                enabled: refused == null && charas.Parts != NpcParts.None))
            dialogs.OpenFileDialog("Apply a .chara file", CharaFilter, (ok, paths) =>
            {
                if (!ok || paths.Count == 0)
                    return;
                if (CharaFileActions.Load(paths[0], out var why) is not { } file)
                {
                    Report((index, address), why);
                    return;
                }
                charas.Remember(paths[0]);
                Report((index, address), charas.Apply(index, address, file, charas.Parts), $"Applied {Path.GetFileName(paths[0])}.");
            }, 1, charas.Folder, false);
        ImGui.SameLine();
        var gposing = session.GPose.IsGPosing;
        if (Ui.IconTextButton(FontAwesomeIcon.UserPlus, "Spawn from a .chara file...",
                gposing ? $"Pick a file: a copy of your character spawns with the New actor options and takes the file's {NpcApply.Describe(charas.Parts)} once it loads." : ActorSpawns.NotInGPose,
                enabled: gposing && charas.Parts != NpcParts.None))
            dialogs.OpenFileDialog("Spawn from a .chara file", CharaFilter, (ok, paths) =>
            {
                if (!ok || paths.Count == 0)
                    return;
                if (CharaFileActions.Load(paths[0], out var why) is not { } file)
                {
                    Report((index, address), why);
                    return;
                }
                charas.Remember(paths[0]);
                var (spawned, spawnProblem) = charas.Spawn(file, charas.Parts);
                Report((index, address), spawnProblem, spawned != null ? $"Spawned an actor. {Path.GetFileName(paths[0])} is applied once it loads." : null);
            }, 1, charas.Folder, false);
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Save, "Save as .chara...", refused ?? "Saves this actor's drawn look (and the shader colours, when the shader editor holds one) as a .chara file Brio and Ktisis read.",
                enabled: refused == null))
            dialogs.SaveFileDialog("Save as a .chara file", CharaFilter, "Character", CharaFiles.Extension, (ok, path) =>
            {
                if (!ok)
                    return;
                if (session.Appearances.Resolve(index).Actor is not { } actor || actor.Address != address)
                {
                    Report((index, address), "The actor changed before the file was saved.");
                    return;
                }
                Report((index, address), charas.Save(index, path), $"Saved the look as {Path.GetFileName(path)}.");
            }, charas.Folder, false);
        // Why Apply and Save are off for this actor, shown and not only on hover.
        if (refused != null && !redrawing)
            Ui.HintWrapped(refused);

        foreach (var entry in session.Charas.Pending)
            Ui.Hint(entry.Wait == CharaWait.Spawn ? $"Spawn {entry.Actor.ObjectIndex}: waiting for it to be drawn..." : $"Actor {entry.Actor.ObjectIndex}: the file's colours go on once its redraw ends...");
        // The last apply's problem on its own actor only, as the MCDF part's.
        if (session.Charas.Last is { Problem: { } last } result && result.Actor == new LookActor(index, address) && !session.Charas.Waiting(index))
            Ui.HintWrapped($"Last .chara apply: {last}");
        else if (charaNote != null)
            Ui.Hint(charaNote);
    }

    private const string McdfFilter = "MCDF files{.mcdf}";

    /// <summary>
    /// The File tab's MCDF part (P7.9): an MCDF file (Mare's format, by rootdarkarchon; Brio and Ktisis read it) on a spawn of Instant Pose's
    /// only, or on a new spawn of you, after Brio's MCDF import button and Ktisis's <c>PluginDataEditorTab</c> MCDF load (GPL-3.0). On any other actor
    /// the reason shows under the buttons, Apply disabled.
    /// </summary>
    private void DrawMcdf(PoseSession session, int index, nint address, McdfFileActions? mcdf, FileDialogManager dialogs)
    {
        if (mcdf == null)
            return;
        ImGui.Separator();
        Ui.HintWrapped("An MCDF file (Mare's format, which Brio and Ktisis read): its mod files, Glamourer look and Customize+ profile, on spawned actors only. "
            + "The files go into a temporary Penumbra collection the spawn keeps until it is deleted, GPose ends or the plugin unloads; nothing is saved.");
        var ours = session.Spawns.Views.FirstOrDefault(view => view.Actor.ObjectIndex == index && view.Actor.Address == address);
        var refused = mcdf.Busy ? "An MCDF file is still being read."
            : ours == null ? "MCDF files can only be loaded onto spawned actors. Spawn one from a file, or pick a spawned actor in the list."
            : !ours.Settled ? "The spawn isn't drawn yet." : null;
        if (Ui.IconTextButton(FontAwesomeIcon.FileImport, "Apply an MCDF file...", refused ?? "Pick a file and load it onto this spawned actor, replacing any it had.",
                enabled: refused == null))
            dialogs.OpenFileDialog("Apply an MCDF file", McdfFilter, (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    ReportMcdf((index, address), mcdf.Apply(index, address, paths[0]));
            }, 1, mcdf.Folder, false);
        ImGui.SameLine();
        var gposing = session.GPose.IsGPosing;
        if (Ui.IconTextButton(FontAwesomeIcon.UserPlus, "Spawn from an MCDF file...",
                !gposing ? ActorSpawns.NotInGPose : mcdf.Busy ? "An MCDF file is still being read."
                    : "Pick a file: a copy of your character spawns with the New actor options, without your Glamourer look and Customize+ profile, and takes the file once it loads.",
                enabled: gposing && !mcdf.Busy))
            dialogs.OpenFileDialog("Spawn from an MCDF file", McdfFilter, (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    ReportMcdf((index, address), mcdf.Spawn(paths[0]));
            }, 1, mcdf.Folder, false);
        // Why Apply is off for this actor, shown and not only on hover; a read under way shows as the status below.
        if (refused != null && !mcdf.Busy)
            Ui.HintWrapped(refused);
        if (ours?.Mcdf is { } on)
            Ui.Hint($"This spawn wears {Path.GetFileName(on.Source)}.");
        foreach (var entry in session.Mcdf.Pending)
            Ui.Hint($"Spawn {entry.Actor.ObjectIndex}: {entry.Load.Source} waits for it to be drawn...");
        // The last read's status while it runs, or once done on the actor whose tab started it; the last apply's problem on its own spawn only.
        if (mcdf.Status != null && (mcdf.Busy || mcdfFor == (index, address)))
            Ui.HintWrapped(mcdf.Status);
        else if (session.Mcdf.Last is { Problem: { } last } result && result.Actor == new LookActor(index, address))
            Ui.HintWrapped($"Last MCDF apply: {last}");
    }
}
