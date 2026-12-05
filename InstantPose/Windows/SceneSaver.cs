using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The World tab's Save scene (p8-map row P8.2): the live session captured into a scene (<see cref="SceneCapture"/>), what it leaves out shown
/// with why, an optional picture picked from a file, and the file written through <see cref="SceneFiles.Save"/> once a dialog names it. The
/// poses come from the writer's copies, as the pose export's and the autosave's do: every saved actor's partials are watched for a few frames
/// (<see cref="CaptureFrames"/>), then the scene is built, and only the watches this put on are taken off. Refused while a pose preview or a
/// gesture is open, whose edits aren't the pose's yet, and outside GPose. The capture reads only: nothing is written to the game or to a
/// plugin, and Glamourer is asked only as <see cref="SceneCapture.ReadsGlamourer"/> allows. No folder is remembered. Framework thread only,
/// but for the file write, which runs on a task.
/// </summary>
internal sealed unsafe class SceneSaver(PoseSession session, ImportPreview import, ActorRoster roster, CharaFileActions charas) : IDisposable
{
    /// <summary>Frames a capture waits for the saved actors' pose copies before it goes on without the poses still missing.</summary>
    public const int CaptureFrames = 30;

    private readonly HashSet<PartialKey> watched = [];
    // Ticks the capture has waited; -1 while none runs.
    private int ticks = -1;
    private Task<string?>? writing;
    private string writingName = string.Empty;
    // The picture picked for the next save: base64 and the file's name.
    private string? image;
    private string? imageName;

    /// <summary>The last capture, shown until it is saved or dropped.</summary>
    public SceneCaptured? Captured { get; private set; }

    public string? Message { get; private set; }

    public string? Problem { get; private set; }

    public bool Capturing => ticks >= 0;

    /// <summary>Why a capture can't start now, or null.</summary>
    public string? Refusal =>
        !session.GPose.IsGPosing ? "Enter GPose to save a scene."
        : import.Previewing || import.Pending ? "Apply or cancel the pose preview first."
        : session.Gestures.Active != null || session.Gestures.Group != null ? "A gesture is open."
        : null;

    /// <summary>Starts a capture, which the ticks finish; why not in <see cref="Problem"/>.</summary>
    public void Start()
    {
        Captured = null;
        Message = null;
        Problem = Refusal;
        if (Problem != null || Capturing)
            return;
        ticks = 0;
        Watch(watched);
    }

    public void Tick(IFramework _)
    {
        Finish();
        if (!session.GPose.IsGPosing)
        {
            if (Capturing)
                Stop();
            Captured = null;
            return;
        }
        if (!Capturing)
            return;
        Watch(watched);
        if (!CopiesReady() && ++ticks <= CaptureFrames)
            return;
        Captured = Capture();
        Stop();
    }

    /// <summary>Puts a watch on every partial of the actors a scene saves, adding the ones this put on to <paramref name="into"/>.</summary>
    public void Watch(HashSet<PartialKey> into)
    {
        foreach (var row in roster.Rows())
            if (SceneCapture.Takes(row.Kind) && session.Tracker.Find(row.Index) is { } actor)
                foreach (var key in ImportPreview.PoseKeys(actor))
                    if (session.Captures.Watch(key))
                        into.Add(key);
    }

    /// <summary>Whether every partial of the actors a scene saves has its copy from the writer's latest frame.</summary>
    public bool CopiesReady() =>
        roster.Rows().Where(row => SceneCapture.Takes(row.Kind)).All(row => session.Tracker.Find(row.Index) is not { } actor || ImportPreview.PoseKeys(actor).All(key =>
            session.Captures.Latest(key) is { } capture && capture.Partial == actor.Slots[(int)key.Slot].Model.Partial(key.Partial)));

    /// <summary>Takes off the watches in <paramref name="keys"/> (the ones a capture put on) and forgets them.</summary>
    public void Unwatch(HashSet<PartialKey> keys)
    {
        foreach (var key in keys)
            session.Captures.Unwatch(key);
        keys.Clear();
    }

    /// <summary>The scene as the session holds it now. Reads only.</summary>
    public SceneCaptured Capture() => SceneCapture.Capture(Input(), new Reads(session, import, charas), DateTime.UtcNow);

    /// <summary>A tracked actor went: its watches are forgotten without unwatching, so the next actor at its index starts afresh.</summary>
    public void ActorRemoved(int objectIndex) => watched.RemoveWhere(key => key.ObjectIndex == objectIndex);

    private void Stop()
    {
        ticks = -1;
        Unwatch(watched);
    }

    private SceneCaptureInput Input()
    {
        var actors = roster.Rows().Select(row => new CaptureActor(row.Id, row.Kind, row.GameName, session.Names.Get(row.Id), session.Actions.Place(row.Index),
            session.Transforms.Get(row.Index), row.Visible == false, row.Spawn)).ToList();
        var lightList = session.Lights;
        var lights = lightList.Views.Select(view => new CaptureLight(view.Label, lightList.Read(view.Id), view.Hidden, view.Id)).ToList();
        var cameraList = session.Cameras;
        var cameras = cameraList.Cameras.Select(camera =>
        {
            var saved = cameraList.Saved(camera);
            return new CaptureCamera(camera.Name, camera.Kind, saved?.Setup, saved?.View, cameraList.SavedFree(camera), camera == cameraList.Current, camera.Id);
        }).ToList();
        var map = AgentMap.Instance();
        return new SceneCaptureInput(session.WorldState.Territory, map != null ? map->CurrentMapId : 0, actors, session.Props.Views, lights, cameras,
            EnvironmentRecords.From(session.WorldLocks, session.WorldSections, session.WorldWaterHousing), session.Tree.Folders);
    }

    /// <summary>Writes the last capture, with the picture picked, to <paramref name="path"/> on a task; the ticks take the result.</summary>
    private void Save(string path)
    {
        if (Captured?.Scene is not { } scene || writing != null)
            return;
        var pictured = scene with { Image = image };
        Problem = null;
        Message = null;
        writingName = Path.GetFileName(path);
        writing = Task.Run(() => SceneFiles.Save(path, pictured, out _));
    }

    private void Finish()
    {
        if (writing is not { IsCompleted: true } done)
            return;
        writing = null;
        Problem = done.IsCompletedSuccessfully ? done.Result : $"The scene can't be saved: {done.Exception?.InnerException?.Message}";
        if (Problem != null)
            return;
        Message = $"Saved {writingName}.";
        Captured = null;
        (image, imageName) = (null, null);
    }

    /// <summary>
    /// The World tab's Scene section: Save scene with Load scene beside it (<see cref="SceneLoadPanel"/>, P8.3b), then what the capture holds
    /// and leaves out, the picture, and Save as or Cancel; then the load's options, progress or report.
    /// </summary>
    public void Draw(FileDialogManager dialogs, SceneLoadPanel? load)
    {
        Ui.SectionHeader("Scene", "Your GPose character, Instant Pose's spawns, props, lights, cameras and the environment, in one file");
        var refusal = Refusal;
        if (Ui.IconTextButton(FontAwesomeIcon.Save, "Save scene...",
                refusal ?? "Reads the scene as it is now and shows what it leaves out, then asks where to save it. Other plugins' and the game's actors aren't saved.",
                enabled: refusal == null && !Capturing && writing == null))
            Start();
        if (load != null)
        {
            ImGui.SameLine();
            load.DrawButton(dialogs);
        }
        if (Capturing || writing != null)
        {
            ImGui.SameLine();
            Ui.Spinner();
            ImGui.SameLine();
            Ui.Hint(Capturing ? "Reading the scene..." : "Saving...");
        }
        if (Captured is { } captured)
        {
            if (captured.Scene != null)
                Ui.HintWrapped($"Captured: {captured.Summary}.");
            if (captured.LeftOut.Count > 0)
            {
                Ui.Hint("Left out:");
                foreach (var item in captured.LeftOut)
                    Ui.HintWrapped($"- {item}");
            }
            if (captured.Scene != null)
            {
                if (ImGui.Button(image == null ? "Add a picture" : "Replace the picture"))
                    dialogs.OpenFileDialog("Pick a picture", "Pictures{.png,.jpg,.jpeg}", (ok, paths) =>
                    {
                        if (ok && paths.Count > 0)
                            Pick(paths[0]);
                    }, 1, null, false);
                Ui.Tooltip($"A PNG or JPEG of up to {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB, kept in the scene file as its preview.");
                if (imageName != null)
                {
                    ImGui.SameLine();
                    Ui.Hint(imageName);
                    ImGui.SameLine();
                    if (ImGui.Button("Remove the picture"))
                        (image, imageName) = (null, null);
                }
                if (Ui.PrimaryButton("Save as...", FontAwesomeIcon.Save, writing == null))
                    dialogs.SaveFileDialog("Save the scene", "Scene files{.ipscene}", "Scene", SceneRecords.Extension, (ok, path) =>
                    {
                        if (ok)
                            Save(path);
                    }, null, false);
                Ui.Tooltip("Picks the file and writes the scene captured above.");
                ImGui.SameLine();
            }
            if (ImGui.Button("Cancel##scene-cancel"))
                Captured = null;
            if (captured.Problem is { } why)
                Ui.Banner("scene-capture", Severity.Error, why);
        }
        if (Message != null)
            Ui.Hint(Message);
        if (Problem != null)
            Ui.Banner("scene-problem", Severity.Error, Problem);
        load?.Draw();
    }

    /// <summary>Reads the picked picture; refused when it isn't a PNG or JPEG or is too large.</summary>
    private void Pick(string path)
    {
        try
        {
            if (new FileInfo(path).Length > PoseFiles.MaximumImageBytes)
            {
                Problem = $"The picture is larger than {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB.";
                return;
            }
            var bytes = File.ReadAllBytes(path);
            Problem = PoseFiles.ImageProblem(bytes);
            if (Problem == null)
                (image, imageName) = (Convert.ToBase64String(bytes), Path.GetFileName(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"The picture couldn't be read: {e.Message}";
        }
    }

    public void Dispose() => Stop();

    /// <summary>The capture's reads: the pose export's pose, the <c>.chara</c> export's look, and the plugin reads, none of which writes.</summary>
    private sealed class Reads(PoseSession session, ImportPreview import, CharaFileActions charas) : ISceneReads
    {
        public PoseFile? Pose(int objectIndex, out string? problem)
        {
            if (session.Tracker.Find(objectIndex) is not { } actor)
            {
                problem = "it isn't tracked";
                return null;
            }
            return import.PoseOf(actor, out problem);
        }

        public CharaFile? Look(int objectIndex, out string? problem) => charas.Build(objectIndex, out problem);

        public bool GlamourerAvailable => session.Looks.Available;

        public LinkIdentity? Identity(ActorId actor) => session.LinkGame.Identity(new LookActor(actor.ObjectIndex, actor.Address));

        public (LinkOutcome Outcome, string? State) Glamourer(int objectIndex)
        {
            // The read makes a state for the spawn's name when it had none: its delete drops it.
            session.Spawns.GlamourerStateRead(objectIndex);
            return session.Looks.Read(objectIndex);
        }

        public long? FileSize(string path)
        {
            try
            {
                var file = new FileInfo(path);
                return file.Exists ? file.Length : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }
    }
}
