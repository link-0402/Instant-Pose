using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// Load scene (p8-map row P8.3b, rows 167 and 170; its button is on the Scene window's top row since U2, its options in the main window's
/// scene file view): a dialog picks an <c>.ipscene</c>, read off the framework thread
/// (<see cref="SceneLoading.ReadFile"/>), then its options are shown: the parts as checkboxes (your look off by default), Keep or Replace with
/// the list of exactly what Replace would delete, Here or Where saved with the map line (the saved place and the one you are in, from the
/// TerritoryType sheet, looked up once per territory, never in the draw; "Where saved" off in another territory, with why), and what the file
/// itself left out at save. The options are remembered (<see cref="SceneLoadChoices"/>); a remembered "Where saved" stays remembered but loads
/// "Here" where it isn't allowed. While a load runs: its stage, frames and cap, with Cancel; after it, the loader's report until closed.
/// A load started from a file makes it the scene Save writes over (<see cref="SceneTarget"/>, P8.5). With the plugin links on, each spawn's
/// MCDF is listed as found beside the scene, missing or of another size, with Choose… and Skip for one not found (P9.4, p9-map row 171,
/// after Ktisis's <c>SceneMCDFModal</c> but before the load rather than mid-load); the picks go to the loader. Framework thread only, but for
/// the file read, which runs on a task.
/// </summary>
internal sealed class SceneLoadPanel(PoseSession session, SceneLoading loading, Configuration config, Action save, Func<uint, string?> placeName, SceneTarget target,
    Func<string?> mcdfFolder)
{
    private const string McdfFilter = "MCDF files{.mcdf}";

    /// <summary>
    /// A file read, waiting for its options: the read, its folder (where its MCDF files are looked for), its name, its map line for the
    /// territory it was made in, and the spawns' MCDF files with the picks.
    /// </summary>
    private sealed record Pending(SceneRead Read, SceneRecord Scene, string Folder, string Name, SceneMapLine Map, uint Territory, string FullPath, McdfChoices Mcdf);

    /// <summary>The picks per scene actor id (a path, or <see cref="SceneLoads.Ignore"/>) and the MCDF checks, made again on each change, never in the draw.</summary>
    private sealed class McdfChoices
    {
        private readonly SceneRecord scene;
        private readonly string folder;
        private readonly Func<string, long?> size;
        private readonly Dictionary<Guid, string> picks = [];

        public McdfChoices(SceneRecord scene, string folder, Func<string, long?> size)
        {
            this.scene = scene;
            this.folder = folder;
            this.size = size;
            Checks = SceneLoads.Mcdfs(scene, folder, picks, size);
        }

        public IReadOnlyDictionary<Guid, string> Picks => picks;

        public IReadOnlyList<(SceneActor Actor, SceneMcdfCheck Check)> Checks { get; private set; }

        /// <summary>Picks a file for the actor, ignores it (<see cref="SceneLoads.Ignore"/>) or, with null, takes the choice back.</summary>
        public void Set(Guid actor, string? pick)
        {
            if (pick == null)
                picks.Remove(actor);
            else
                picks[actor] = pick;
            Checks = SceneLoads.Mcdfs(scene, folder, picks, size);
        }
    }

    private readonly Dictionary<uint, string?> places = [];
    private Task<SceneRead>? reading;
    private string readingPath = string.Empty;
    private Pending? pending;
    // The folder an MCDF was last picked from here, this session.
    private string? pickFolder;
    // Whether the loader's report is shown: set by a load started here, cleared by Close.
    private bool reporting;

    // The file of the load under way.
    private string? opened;

    public string? Problem { get; private set; }

    private SceneLoader Loader => loading.Loader;

    /// <summary>The options remembered in the configuration; a change is saved.</summary>
    public SceneLoadOptions Remembered
    {
        get => SceneLoadChoices.FromStored(config.SceneLoadParts, config.SceneLoadReplace, config.SceneLoadWhereSaved);
        set
        {
            var (parts, replace, whereSaved) = SceneLoadChoices.ToStored(value);
            if (parts == config.SceneLoadParts && replace == config.SceneLoadReplace && whereSaved == config.SceneLoadWhereSaved)
                return;
            config.SceneLoadParts = parts;
            config.SceneLoadReplace = replace;
            config.SceneLoadWhereSaved = whereSaved;
            save();
        }
    }

    /// <summary>Why a scene file can't be picked now, or null.</summary>
    public string? Refusal =>
        !session.GPose.IsGPosing ? "Enter GPose to load a scene."
        : Loader.Running ? "A scene is loading. Wait for it or cancel it."
        : reading != null ? "Still reading a scene file."
        : null;

    /// <summary>Once a tick: the file read taken once done, the map line made again when the territory changed; the options dropped when GPose ends.</summary>
    public void Tick(IFramework _)
    {
        if (reading is { IsCompleted: true } done)
        {
            reading = null;
            var read = done.IsCompletedSuccessfully ? done.Result : new SceneRead(null, [], $"Couldn't read the scene: {done.Exception?.InnerException?.Message}");
            Problem = read.Problem;
            if (read.Scene is { } scene)
            {
                var territory = session.WorldState.Territory;
                var folder = Path.GetDirectoryName(readingPath) ?? string.Empty;
                pending = new Pending(read, scene, folder, Path.GetFileName(readingPath), SceneLoadChoices.MapLine(scene, territory, Place), territory, readingPath,
                    new McdfChoices(scene, folder, loading.FileSize));
                reporting = false;
            }
        }
        // Save writes over the loaded scene from now on, unless it is an autosave's; when some of it isn't here, only once that was said.
        if (opened is { } path && !Loader.Running)
        {
            opened = null;
            target.Set(path, Loader.Whole ? null
                : $"Not saved: only part of {Path.GetFileNameWithoutExtension(path)} was loaded, and saving over it would lose the rest. Click Save again to do it anyway, or use Save as.");
        }
        if (!session.GPose.IsGPosing)
        {
            pending = null;
            return;
        }
        if (pending is { } open && open.Territory != session.WorldState.Territory)
        {
            var territory = session.WorldState.Territory;
            pending = open with { Map = SceneLoadChoices.MapLine(open.Scene, territory, Place), Territory = territory };
        }
    }

    /// <summary>The place name of the territory, from the sheet the first time it is asked for, then kept.</summary>
    private string? Place(uint territory)
    {
        if (!places.TryGetValue(territory, out var name))
            places[territory] = name = placeName(territory);
        return name;
    }

    /// <summary>The Load item of the main window's Scene menu: picks the file and starts reading it. True on the frame it was clicked.</summary>
    public bool DrawMenuItem(FileDialogManager dialogs)
    {
        if (!UiHelpers.MenuItem("Load...##scene-load", Refusal, "Load a scene file"))
            return false;
        dialogs.OpenFileDialog("Load a scene", $"Scene files{{{SceneRecords.Extension}}}", (ok, paths) =>
        {
            if (ok && paths.Count > 0)
                Read(paths[0]);
        }, 1, null, false);
        return true;
    }

    /// <summary>Whether <see cref="Draw"/> has anything to show: a file being read, a load running, a file's options, a report or a problem.</summary>
    public bool HasContent => reading != null || Loader.Running || pending != null || reporting || Problem != null;

    /// <summary>
    /// The scene library's open (P8.5): reads the scene file at <paramref name="path"/>, whose options then show below the Scene section's
    /// buttons and in the Scene window. Why not, or null; a file already being read or waiting for its options is left as it is.
    /// </summary>
    public string? Open(string path)
    {
        if (reading != null && string.Equals(readingPath, path, StringComparison.OrdinalIgnoreCase) ||
            pending is { } open && string.Equals(open.FullPath, path, StringComparison.OrdinalIgnoreCase))
            return null;
        if (Refusal is { } refused)
            return refused;
        Read(path);
        return null;
    }

    private void Read(string path)
    {
        if (Refusal != null)
            return;
        pending = null;
        Problem = null;
        readingPath = path;
        reading = Task.Run(() => SceneLoading.ReadFile(path));
    }

    /// <summary>Below the Scene section's buttons: the read under way, the progress of a load, the options of a file read, or the last load's report.</summary>
    public void Draw(FileDialogManager dialogs)
    {
        if (reading != null)
        {
            Ui.Spinner();
            ImGui.SameLine();
            Ui.Hint($"Reading {Path.GetFileName(readingPath)}…");
        }
        if (Loader.Running)
            DrawProgress();
        else if (pending is { } open)
            DrawOptions(open, dialogs);
        else if (reporting)
            DrawReport();
        if (Problem != null)
            Ui.Banner("scene-load-problem", Severity.Error, Problem);
    }

    private void DrawOptions(Pending open, FileDialogManager dialogs)
    {
        var scene = open.Scene;
        var spawns = scene.Actors.Count(actor => !actor.You);
        Ui.SectionHeader("Load scene", open.Name);
        Ui.HintWrapped($"Saved {scene.Saved.ToLocalTime():g}. Holds {(scene.Actors.Any(actor => actor.You) ? "your character, " : "")}{Count(spawns, "spawned actor")}, " +
                       $"{Count(scene.Props.Count, "prop")}, {Count(scene.Lights.Count, "light")}, {Count(scene.Cameras.Count, "camera")}" +
                       $"{(scene.Environment != null || scene.Fog != null ? ", world settings" : "")}" +
                       $"{(scene.Effects is { HoldsAnything: true } ? ", effects" : "")}.");
        var remembered = Remembered;

        ImGui.Spacing();
        Ui.SectionHeader("Parts", "remembered for next time");
        var parts = remembered.Parts;
        // Three columns, so the boxes line up however long each name is.
        if (ImGui.BeginTable("scene-parts", 3))
        {
            foreach (var part in SceneLoadChoices.Each)
            {
                ImGui.TableNextColumn();
                var on = (parts & part) != 0;
                if (Ui.Checkbox($"{SceneLoadChoices.Name(part)}##scene-part-{part}", ref on))
                    parts = on ? parts | part : parts & ~part;
                Ui.Tooltip(SceneLoadChoices.Help(part));
            }
            ImGui.EndTable();
        }

        ImGui.Spacing();
        Ui.SectionHeader("What's here now");
        var replace = remembered.Replace;
        if (ImGui.RadioButton("Keep it##scene-keep", !replace))
            replace = false;
        Ui.Tooltip("Add the scene to what's already here.");
        ImGui.SameLine();
        if (ImGui.RadioButton("Replace it##scene-replace", replace))
            replace = true;
        Ui.Tooltip("Delete spawned actors, props, lights and cameras first. Your character, the default camera and camera lights stay.");
        if (replace)
        {
            // Each spawn by the name the lists show (Hide player names applied).
            var doomed = SceneLoadChoices.ReplaceList(session.Spawns.Views.Select(view =>
                    session.Tracker.Find(view.Actor.ObjectIndex) is { } actor && actor.Address == view.Actor.Address
                        ? session.ShownName(actor)
                        : session.Names.Get(new ActorId(view.Actor.ObjectIndex, view.Actor.Address), session.HidePlayerNames) ?? view.Name),
                session.Props.Views.Select(view => view.Label), session.Lights.Views.Select(view => view.Label), session.Cameras.Cameras);
            if (doomed.Count == 0)
                Ui.Hint("Nothing to delete: no spawned actors, props, lights or cameras.");
            else
            {
                Ui.Hint("Deletes:");
                foreach (var line in doomed)
                    Ui.HintWrapped($"- {line}");
            }
        }

        ImGui.Spacing();
        Ui.SectionHeader("Position");
        var map = open.Map;
        Ui.StatusDot("Saved in", map.Same ? Theme.Current.Palette.Success : Theme.Current.Palette.Warning, map.Saved);
        Ui.StatusDot("You're in", map.Same ? Theme.Current.Palette.Success : Theme.Current.Palette.Warning, map.Now);
        var whereSaved = remembered.WhereSaved;
        var shown = SceneLoadChoices.Effective(remembered, map.Same).WhereSaved;
        if (ImGui.RadioButton("Around you##scene-here", !shown))
            whereSaved = false;
        Ui.Tooltip("Place the scene around your character, turned to face your way.");
        ImGui.SameLine();
        using (Ui.Disabled(!map.Same))
        {
            if (ImGui.RadioButton("Where saved##scene-where-saved", shown))
                whereSaved = true;
        }
        Ui.Tooltip(map.WhereSavedRefusal ?? "Put everything back where it was saved. Only in the zone it was saved in.");
        if (map.WhereSavedRefusal is { } why)
            Ui.HintWrapped(why);

        Remembered = new SceneLoadOptions(parts, replace, whereSaved);

        // An MCDF goes on a new spawn only: with the actors and their links loaded.
        if ((parts & (SceneParts.Actors | SceneParts.Links)) == (SceneParts.Actors | SceneParts.Links) && open.Mcdf.Checks.Count > 0)
            DrawMcdfs(open, dialogs);

        // What the file itself left out at save: worth a look, rarely long, folded.
        if (open.Read.LeftOut.Count > 0 && ImGui.CollapsingHeader($"Not in the file ({open.Read.LeftOut.Count})###scene-file-left-out"))
            foreach (var item in open.Read.LeftOut)
                Ui.HintWrapped($"- {item}");

        ImGui.Spacing();
        var options = SceneLoadChoices.Effective(Remembered, map.Same);
        if (Ui.PrimaryButton("Load", FontAwesomeIcon.FileImport, options.Parts != SceneParts.None))
        {
            Problem = Loader.Start(open.Read, open.Folder, options, open.Mcdf.Picks);
            if (Problem == null)
            {
                pending = null;
                reporting = true;
                opened = open.FullPath;
            }
        }
        if (options.Parts == SceneParts.None)
            Ui.Tooltip("Tick at least one part.");
        ImGui.SameLine();
        if (ImGui.Button("Cancel##scene-load-cancel"))
        {
            pending = null;
            Problem = null;
        }
    }

    /// <summary>
    /// Each spawn's MCDF: found, missing or another size beside the scene, picked or ignored. One not found gets Choose… (the MCDF filter,
    /// from the folder last picked from, else the last MCDF read's, else the scene's) and Skip; Reset takes a choice back. A cancelled
    /// dialog changes nothing: the spawn then takes its .chara look, as without a pick.
    /// </summary>
    private void DrawMcdfs(Pending open, FileDialogManager dialogs)
    {
        ImGui.Spacing();
        Ui.SectionHeader("MCDF files");
        Ui.HintWrapped("Looked for beside the scene file. An actor without one gets its .chara look.");
        var palette = Theme.Current.Palette;
        var choices = open.Mcdf;
        foreach (var (actor, check) in choices.Checks)
        {
            var mcdf = actor.Links!.Mcdf!;
            // A GPose Together member's name (G4a) shown as "Actor N" while Hide player names is on.
            var label = SceneLoads.Label(actor, open.Scene.Actors.ToList().IndexOf(actor) + 1, session.HidePlayerNames);
            // The value kept short, so the buttons beside it stay in view; the whole reason in the tooltip.
            var (colour, value, tooltip) = check.Status switch
            {
                SceneMcdfStatus.Found => (palette.Success, $"{mcdf.Name}, found", "Found beside the scene file, the size it was saved with."),
                SceneMcdfStatus.Picked => (check.Note == null ? palette.Success : palette.Warning, $"{Path.GetFileName(check.Path)}, chosen",
                    $"{check.Path}{(check.Note != null ? $"\n{check.Note}." : "")}"),
                SceneMcdfStatus.Ignored => (palette.Muted, $"{mcdf.Name}, skipped", $"{check.Problem}. The actor gets its .chara look."),
                SceneMcdfStatus.WrongSize => (palette.Warning, $"{mcdf.Name}, wrong size", $"{check.Problem}."),
                _ => (palette.Warning, $"{mcdf.Name}, missing", $"{check.Problem}."),
            };
            Ui.StatusDot(label, colour, value, tooltip);
            var id = actor.Id;
            if (check.Status is SceneMcdfStatus.Missing or SceneMcdfStatus.WrongSize)
            {
                ImGui.SameLine();
                if (ImGui.Button($"Choose…##scene-mcdf-pick-{id}"))
                    dialogs.OpenFileDialog($"Choose the MCDF file for {label} ({mcdf.Name})", McdfFilter, (ok, paths) =>
                    {
                        if (!ok || paths.Count == 0)
                            return;
                        pickFolder = Path.GetDirectoryName(paths[0]);
                        choices.Set(id, paths[0]);
                    }, 1, pickFolder ?? mcdfFolder() ?? open.Folder, false);
                Ui.Tooltip("Choose the file to use instead. Its name and size don't have to match.");
                ImGui.SameLine();
                if (ImGui.Button($"Skip##scene-mcdf-ignore-{id}"))
                    choices.Set(id, SceneLoads.Ignore);
                Ui.Tooltip("Load without it. The actor gets its .chara look.");
            }
            else if (check.Status is SceneMcdfStatus.Picked or SceneMcdfStatus.Ignored)
            {
                ImGui.SameLine();
                if (ImGui.Button($"Reset##scene-mcdf-undo-{id}"))
                    choices.Set(id, null);
                Ui.Tooltip("Look for the file beside the scene again.");
            }
        }
    }

    private void DrawProgress()
    {
        var stage = Loader.Stage;
        var frames = Loader.StageFrames;
        Ui.Spinner();
        ImGui.SameLine();
        Ui.HintWrapped($"Loading the scene. {SceneLoadChoices.Progress(stage)}");
        if (SceneLoadChoices.Cap(stage) is { } cap)
            ImGui.ProgressBar(Math.Clamp(frames / (float)cap, 0, 1), new Vector2(-1, 0), string.Empty);
        if (ImGui.Button("Cancel##scene-load-stop"))
            Loader.Cancel();
        Ui.Tooltip("Stop here. What's loaded so far stays.");
    }

    private void DrawReport()
    {
        var report = Loader.Report;
        switch (report.Stage)
        {
            case SceneLoadStage.Done:
                Ui.Banner("scene-load-done", Severity.Success, "Scene loaded.");
                break;
            case SceneLoadStage.Cancelled:
                Ui.Banner("scene-load-cancelled", Severity.Info, "Load cancelled. What was loaded stays.");
                break;
            case SceneLoadStage.Stopped:
                Ui.Banner("scene-load-stopped", Severity.Error, report.Problem ?? "The load stopped.");
                break;
            default:
                return;
        }
        if (report.Warning is { } warning)
            Ui.Banner("scene-load-warning", Severity.Warning, warning);
        // What wasn't loaded stays in view; what was, and the stages, fold away.
        if (report.LeftOut.Count > 0)
        {
            Ui.Hint("Not loaded:");
            foreach (var item in report.LeftOut)
                Ui.HintWrapped($"- {item}");
        }
        if ((report.Done.Count > 0 || report.Stages.Count > 0) && ImGui.CollapsingHeader($"Loaded ({report.Done.Count})###scene-load-done-list"))
        {
            foreach (var item in report.Done)
                Ui.HintWrapped($"- {item}");
            if (report.Stages.Count > 0)
                Ui.HintWrapped($"Steps run: {string.Join(", ", report.Stages.Select(stage => SceneLoadChoices.Doing(stage.Stage)))}.");
        }
        if (ImGui.Button("Close##scene-load-report"))
            reporting = false;
    }

    private static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
}
