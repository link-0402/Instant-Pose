using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The World tab's Load scene (p8-map row P8.3b, rows 167 and 170): a dialog picks an <c>.ipscene</c>, read off the framework thread
/// (<see cref="SceneLoading.ReadFile"/>), then its options are shown: the parts as checkboxes (your look off by default), Keep or Replace with
/// the list of exactly what Replace would delete, Here or Where saved with the map line (the saved place and the one you are in, from the
/// TerritoryType sheet, looked up once per territory, never in the draw; "Where saved" off in another territory, with why), and what the file
/// itself left out at save. The options are remembered (<see cref="SceneLoadChoices"/>); a remembered "Where saved" stays remembered but loads
/// "Here" where it isn't allowed. While a load runs: its stage, frames and cap, with Cancel; after it, the loader's report until closed.
/// A load started from a file makes it the scene Save writes over (<see cref="SceneTarget"/>, P8.5). Framework thread only, but for the file
/// read, which runs on a task.
/// </summary>
internal sealed class SceneLoadPanel(PoseSession session, SceneLoading loading, Configuration config, Action save, Func<uint, string?> placeName, SceneTarget target)
{
    /// <summary>A file read, waiting for its options: the read, its folder (where its MCDF files are looked for), its name, and its map line for the territory it was made in.</summary>
    private sealed record Pending(SceneRead Read, SceneRecord Scene, string Folder, string Name, SceneMapLine Map, uint Territory, string FullPath);

    private readonly Dictionary<uint, string?> places = [];
    private Task<SceneRead>? reading;
    private string readingPath = string.Empty;
    private Pending? pending;
    // Whether the loader's report is shown: set by a load started here, cleared by Close.
    private bool reporting;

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
        : Loader.Running ? "A scene is loading: cancel it or wait for it."
        : reading != null ? "A scene file is being read."
        : null;

    /// <summary>Once a tick: the file read taken once done, the map line made again when the territory changed; the options dropped when GPose ends.</summary>
    public void Tick(IFramework _)
    {
        if (reading is { IsCompleted: true } done)
        {
            reading = null;
            var read = done.IsCompletedSuccessfully ? done.Result : new SceneRead(null, [], $"The scene can't be read: {done.Exception?.InnerException?.Message}");
            Problem = read.Problem;
            if (read.Scene is { } scene)
            {
                var territory = session.WorldState.Territory;
                pending = new Pending(read, scene, Path.GetDirectoryName(readingPath) ?? string.Empty, Path.GetFileName(readingPath),
                    SceneLoadChoices.MapLine(scene, territory, Place), territory, readingPath);
                reporting = false;
            }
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

    /// <summary>The Load scene button, beside Save scene: picks the file and starts reading it.</summary>
    public void DrawButton(FileDialogManager dialogs)
    {
        var refusal = Refusal;
        if (Ui.IconTextButton(FontAwesomeIcon.FolderOpen, "Load scene...",
                refusal ?? "Picks a scene file, then shows what it holds and how to load it: the parts, Keep or Replace, Here or Where saved.",
                enabled: refusal == null))
            dialogs.OpenFileDialog("Load a scene", $"Scene files{{{SceneRecords.Extension}}}", (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    Read(paths[0]);
            }, 1, null, false);
    }

    /// <summary>
    /// The scene library's open (P8.5): reads the scene file at <paramref name="path"/>, whose options then show below the Scene section's
    /// buttons and in the Scene tab. Why not, or null; a file already being read or waiting for its options is left as it is.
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
    public void Draw()
    {
        if (reading != null)
        {
            Ui.Spinner();
            ImGui.SameLine();
            Ui.Hint($"Reading {Path.GetFileName(readingPath)}...");
        }
        if (Loader.Running)
            DrawProgress();
        else if (pending is { } open)
            DrawOptions(open);
        else if (reporting)
            DrawReport();
        if (Problem != null)
            Ui.Banner("scene-load-problem", Severity.Error, Problem);
    }

    private void DrawOptions(Pending open)
    {
        var scene = open.Scene;
        var spawns = scene.Actors.Count(actor => !actor.You);
        Ui.HintWrapped($"{open.Name}, saved {scene.Saved.ToLocalTime():g}: {(scene.Actors.Any(actor => actor.You) ? "you, " : "")}{Count(spawns, "spawn")}, " +
                       $"{Count(scene.Props.Count, "prop")}, {Count(scene.Lights.Count, "light")}, {Count(scene.Cameras.Count, "camera")}" +
                       $"{(scene.Environment != null ? ", the environment" : "")}.");
        var remembered = Remembered;

        Ui.Label("Load", "The parts of the scene to load; remembered for the next load.");
        var parts = remembered.Parts;
        for (var i = 0; i < SceneLoadChoices.Each.Length; i++)
        {
            var part = SceneLoadChoices.Each[i];
            if (i % 3 != 0)
                ImGui.SameLine();
            var on = (parts & part) != 0;
            if (ImGui.Checkbox($"{SceneLoadChoices.Name(part)}##scene-part-{part}", ref on))
                parts = on ? parts | part : parts & ~part;
            Ui.Tooltip(SceneLoadChoices.Help(part));
        }

        Ui.Label("What is there", "Keep adds the scene to what is there. Replace first deletes what Instant Pose made, and nothing else.");
        var replace = remembered.Replace;
        if (ImGui.RadioButton("Keep##scene-keep", !replace))
            replace = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("Replace##scene-replace", replace))
            replace = true;
        // Each spawn by the name the lists show (Hide player names applied).
        var doomed = SceneLoadChoices.ReplaceList(session.Spawns.Views.Select(view =>
                session.Tracker.Find(view.Actor.ObjectIndex) is { } actor && actor.Address == view.Actor.Address
                    ? session.ShownName(actor)
                    : session.Names.Get(new ActorId(view.Actor.ObjectIndex, view.Actor.Address)) ?? view.Name),
            session.Props.Views.Select(view => view.Label), session.Lights.Views.Select(view => view.Label), session.Cameras.Cameras);
        if (doomed.Count == 0)
            Ui.HintWrapped("Replace would delete nothing: Instant Pose has made no spawn, prop, light or camera.");
        else
        {
            Ui.HintWrapped("Replace would delete (never your GPose character, the default camera, the camera lights or other plugins' actors):");
            foreach (var line in doomed)
                Ui.HintWrapped($"- {line}");
        }

        Ui.Label("Place", "Here places the scene by your GPose character now, turned with it. Where saved puts it back where it was, only in the territory it was saved in.");
        var map = open.Map;
        Ui.StatusDot("Saved in", map.Same ? Theme.Current.Palette.Success : Theme.Current.Palette.Warning, map.Saved);
        Ui.StatusDot("You are in", map.Same ? Theme.Current.Palette.Success : Theme.Current.Palette.Warning, map.Now);
        var whereSaved = remembered.WhereSaved;
        var shown = SceneLoadChoices.Effective(remembered, map.Same).WhereSaved;
        if (ImGui.RadioButton("Here##scene-here", !shown))
            whereSaved = false;
        ImGui.SameLine();
        using (Ui.Disabled(!map.Same))
        {
            if (ImGui.RadioButton("Where saved##scene-where-saved", shown))
                whereSaved = true;
        }
        if (map.WhereSavedRefusal is { } why)
        {
            Ui.Tooltip(why);
            Ui.HintWrapped(why);
        }

        Remembered = new SceneLoadOptions(parts, replace, whereSaved);

        if (open.Read.LeftOut.Count > 0)
        {
            Ui.Hint("Left out when the scene was saved:");
            foreach (var item in open.Read.LeftOut)
                Ui.HintWrapped($"- {item}");
        }

        var options = SceneLoadChoices.Effective(Remembered, map.Same);
        if (Ui.PrimaryButton("Load", FontAwesomeIcon.FileImport, options.Parts != SceneParts.None))
        {
            Problem = Loader.Start(open.Read, open.Folder, options);
            if (Problem == null)
            {
                pending = null;
                reporting = true;
                // Save writes over this scene from now on, unless it is an autosave's.
                target.Set(open.FullPath);
            }
        }
        Ui.Tooltip(options.Parts == SceneParts.None ? "Tick at least one part." : "Loads the scene with the options above. A load can be cancelled; what is done by then stays.");
        ImGui.SameLine();
        if (ImGui.Button("Cancel##scene-load-cancel"))
        {
            pending = null;
            Problem = null;
        }
    }

    private void DrawProgress()
    {
        var stage = Loader.Stage;
        var frames = Loader.StageFrames;
        Ui.Spinner();
        ImGui.SameLine();
        Ui.HintWrapped($"Loading the scene. {SceneLoadChoices.Progress(stage, frames)}");
        if (SceneLoadChoices.Cap(stage) is { } cap)
            ImGui.ProgressBar(Math.Clamp(frames / (float)cap, 0, 1), new Vector2(-1, 0), $"{frames} / {cap} frames");
        if (ImGui.Button("Cancel the load##scene-load-stop"))
            Loader.Cancel();
        Ui.Tooltip("Stops the load: what is done stays, the rest is listed.");
    }

    private void DrawReport()
    {
        var report = Loader.Report;
        switch (report.Stage)
        {
            case SceneLoadStage.Done:
                Ui.Banner("scene-load-done", Severity.Success, "The scene is loaded.");
                break;
            case SceneLoadStage.Cancelled:
                Ui.Banner("scene-load-cancelled", Severity.Info, "The load was cancelled: what was done stays.");
                break;
            case SceneLoadStage.Stopped:
                Ui.Banner("scene-load-stopped", Severity.Error, report.Problem ?? "The load stopped.");
                break;
            default:
                return;
        }
        if (report.Warning is { } warning)
            Ui.Banner("scene-load-warning", Severity.Warning, warning);
        if (report.Done.Count > 0)
        {
            Ui.Hint("Done:");
            foreach (var item in report.Done)
                Ui.HintWrapped($"- {item}");
        }
        if (report.LeftOut.Count > 0)
        {
            Ui.Hint("Left out:");
            foreach (var item in report.LeftOut)
                Ui.HintWrapped($"- {item}");
        }
        if (report.Stages.Count > 0)
            Ui.HintWrapped($"Stages: {string.Join(", ", report.Stages.Select(stage => $"{stage.Stage} {stage.Frames} frames"))}.");
        if (ImGui.Button("Close##scene-load-report"))
            reporting = false;
    }

    private static string Count(int count, string what) => $"{count} {what}{(count == 1 ? "" : "s")}";
}
