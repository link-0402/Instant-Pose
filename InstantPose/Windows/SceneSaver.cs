using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// Save scene (p8-map row P8.2; its buttons are the Scene window's top row since U2, its summary the main window's scene file view): the live session captured into a scene (<see cref="SceneCapture"/>), what it leaves out shown
/// with why, an optional picture picked from a file, and the file written through <see cref="SceneFiles.Save"/> once a dialog names it. The
/// poses come from the writer's copies, as the pose export's and the autosave's do: every saved actor's partials are watched for a few frames
/// (<see cref="CaptureFrames"/>), then the scene is built, and only the watches this put on are taken off. Refused while a gesture is open,
/// whose edits aren't the pose's yet, and outside GPose; an import's open preview is the pose applied and is saved as it shows. The capture reads only: nothing is written to the game or to a
/// plugin, and Glamourer is asked only as <see cref="SceneCapture.ReadsGlamourer"/> allows. No folder is remembered. The scene library (P8.5)
/// saves through the same capture into a file it names (<see cref="SaveTo"/>): Save as with a name, Save over the scene opened or saved last
/// (<see cref="Target"/>), keeping that file's picture when none was picked. Framework thread only, but for the file write, which runs on a task.
/// </summary>
internal sealed unsafe class SceneSaver(PoseSession session, ImportPreview import, ActorRoster roster, CharaFileActions charas, SceneTarget target) : IDisposable
{
    /// <summary>Frames a capture waits for the saved actors' pose copies before it goes on without the poses still missing.</summary>
    public const int CaptureFrames = 30;

    /// <summary>Frames a capture waits for a spawn still being made before it goes on without it.</summary>
    private const int SettleFrames = 600;

    private readonly HashSet<PartialKey> watched = [];
    // Ticks the capture has waited; -1 while none runs.
    private int ticks = -1;
    private Task<string?>? writing;
    private string writingName = string.Empty;
    private string writingPath = string.Empty;
    // The picture picked for the next save: base64 and the file's name.
    private string? image;
    private string? imageName;
    // The file the capture under way is written to once done (the library's saves), and whether it keeps that file's picture.
    private string? saveTo;
    private bool keepImage;
    private int leftOut;
    // What the last save over a file was refused for, and that file: saved again, it goes through with it. Asked afresh after each save.
    private readonly HashSet<string> accepted = [];
    private string? acceptedFor;
    // Ticks the capture has waited for spawns still being made.
    private int settling;

    /// <summary>The last capture, shown until it is saved or dropped.</summary>
    public SceneCaptured? Captured { get; private set; }

    public string? Message { get; private set; }

    public string? Problem { get; private set; }

    public bool Capturing => ticks >= 0;

    /// <summary>Whether a capture or a write is under way.</summary>
    public bool Busy => Capturing || writing != null;

    /// <summary>The scene Save writes over: the one opened or saved last.</summary>
    public SceneTarget Target => target;

    /// <summary>Goes up with each scene written, so the library reads its folder again.</summary>
    public int Saves { get; private set; }

    /// <summary>Why a capture can't start now, or null.</summary>
    public string? Refusal =>
        !session.GPose.IsGPosing ? "Enter GPose to save a scene."
        // An import's open preview is the pose applied: the scene takes it as it shows.
        : session.Gestures.Active != null || session.Gestures.Group is { Yields: false } ? "Finish the current edit first."
        // Make thumbnails' poses pass through the actor: none is the scene's.
        : import.MakingThumbnails ? PoseThumbnailPlan.Running
        // Half a scene would be written over the whole one.
        : Loading?.Invoke() == true ? StillLoading
        : null;

    /// <summary>Whether a scene is loading now.</summary>
    public Func<bool>? Loading { get; set; }

    private const string StillLoading = "Wait for the scene to finish loading.";

    /// <summary>Starts a capture, which the ticks finish; why not in <see cref="Problem"/>.</summary>
    public void Start()
    {
        Captured = null;
        Message = null;
        Problem = Refusal;
        if (Problem != null || Capturing)
            return;
        saveTo = null;
        leftOut = 0;
        ticks = 0;
        settling = 0;
        Watch(watched);
    }

    /// <summary>
    /// The library's save: a capture written to <paramref name="path"/> once done, with the picture picked, else with
    /// <paramref name="keep"/> the one the file there holds. Why it can't start, or null; the result in <see cref="Message"/> or <see cref="Problem"/>.
    /// </summary>
    public string? SaveTo(string path, bool keep)
    {
        if ((Busy ? "Still saving the scene." : Refusal) is { } refused)
            return refused;
        Start();
        if (Problem != null)
            return Problem;
        (saveTo, keepImage) = (path, keep);
        return null;
    }

    /// <summary>Save: the scene written over the one opened or saved last (<see cref="Target"/>), keeping its picture. Why not, or null.</summary>
    public string? SaveCurrent() => target.SaveProblem ?? (Busy ? "Still saving the scene." : Refusal) ?? target.Ask() ?? SaveTo(target.Current!, true);

    public void Tick(IFramework _)
    {
        Finish();
        if (!session.GPose.IsGPosing)
        {
            if (Capturing)
                Drop("The scene wasn't saved: GPose ended.");
            Captured = null;
            accepted.Clear();
            return;
        }
        if (!Capturing)
            return;
        if (Loading?.Invoke() == true)
        {
            Drop("The scene wasn't saved: another scene started loading.");
            return;
        }
        Watch(watched);
        // An actor still being made or redrawn would be left out: it gets longer, and its pose the usual wait after that.
        if (Settling() && ++settling <= SettleFrames)
        {
            ticks = 0;
            return;
        }
        if (!CopiesReady() && ++ticks <= CaptureFrames)
            return;
        Captured = Capture();
        Stop();
        if (saveTo is not { } path)
            return;
        saveTo = null;
        if (Captured.Scene is { } scene)
        {
            // Over a scene already there, what is missing is said once before it replaces what the file holds.
            if (acceptedFor != path)
                accepted.Clear();
            acceptedFor = path;
            var missing = File.Exists(path) ? Captured.Missing?.Where(accepted.Add).ToList() ?? [] : [];
            if (missing.Count > 0)
            {
                Problem = $"Not saved: {Path.GetFileNameWithoutExtension(path)} would lose something. {string.Join(" ", missing)} Save again to do it anyway.";
                Captured = null;
                return;
            }
            accepted.Clear();
            leftOut = Captured.LeftOut.Count;
            Save(path, scene, keepImage);
        }
        else
            Problem = Captured.Problem ?? "Nothing was captured.";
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

    /// <summary>Whether a spawn a scene saves is still being made.</summary>
    private bool Settling() => roster.Rows().Any(row => SceneCapture.Takes(row.Kind) && row.Spawn is { Settled: false });

    /// <summary>Ends the capture under way without a scene, saying why.</summary>
    private void Drop(string why)
    {
        Stop();
        saveTo = null;
        Problem = why;
    }

    private void Stop()
    {
        ticks = -1;
        Unwatch(watched);
    }

    private SceneCaptureInput Input()
    {
        var actors = roster.Rows().Select(row => new CaptureActor(row.Id, row.Kind, row.GameName, session.Names.Get(row.Id), session.Actions.Place(row.Index),
            session.Transforms.Get(row.Index), row.Hidden, row.Spawn, session.Expressions.Get(row.Index),
            // A player character's name: a stand-in's member's, or one a scene load gave a spawn (saved marked so again).
            row.Member ?? (session.Names.Player(row.Id) ? session.Names.Get(row.Id) : null), row.Creator, Frozen(row.Id))).ToList();
        var lightList = session.Lights;
        // A studio set's matching lights belong to the set, a duty stage's lights to the stage, not the scene.
        var lights = lightList.Views.Where(view => !view.Unsaved).Select(view =>new CaptureLight(view.Label, lightList.Read(view.Id), view.Hidden, view.Id, view.Gobo, view.Fixture,
            view.Import is { } import ? new WorldLightSpot(import.Position, import.LightShape) : null)).ToList();
        var cameraList = session.Cameras;
        var cameras = cameraList.Cameras.Select(camera =>
        {
            var saved = cameraList.Saved(camera);
            return new CaptureCamera(camera.Name, camera.Kind, saved?.Setup, saved?.View, cameraList.SavedFree(camera), camera == cameraList.Current, camera.Id);
        }).ToList();
        var map = AgentMap.Instance();
        return new SceneCaptureInput(session.WorldState.Territory, map != null ? map->CurrentMapId : 0, actors, session.Props.Views, lights, cameras,
            EnvironmentRecords.From(session.WorldLocks, session.WorldSections, session.WorldWaterHousing), session.Tree.Folders, session.BoneLinks.Links,
            session.LightGroups.All, session.PostFx.CaptureRecord(), session.PostFx.HeightFog is { Enabled: true } fog ? fog : null, lightList.WorldOff.Count,
            session.StageGame.GPoseTargetIndex, session.SlappySetup.Capture([.. actors.Where(actor => SceneCapture.Takes(actor.Kind)).Select(actor => actor.Id)], Animation));
    }

    private SceneAnimation? Animation(ActorId actor) =>
        session.Tracker.Find(actor.ObjectIndex) is { } pose && pose.Address == actor.Address ? SceneAnimating.Read(session.Animations, pose) : null;

    /// <summary>Whether GPose's motion freeze holds the actor: its marker set, or cleared for a moment by a status add (<see cref="StatusGame.Thawing"/>).</summary>
    private bool Frozen(ActorId actor) =>
        session.Tracker.Find(actor.ObjectIndex) is { } pose && pose.Address == actor.Address &&
        (GPoseService.MotionFrozen(session.Tracker.Validate(pose)) || session.StatusGame.Thawing(actor));

    /// <summary>
    /// Writes <paramref name="scene"/>, with the picture picked (else with <paramref name="keep"/> the one the file there holds), to
    /// <paramref name="path"/> on a task; the ticks take the result.
    /// </summary>
    private void Save(string path, SceneRecord scene, bool keep)
    {
        if (writing != null)
        {
            Problem = "The scene wasn't saved: another save was still under way. Save it again.";
            return;
        }
        var picked = image;
        Problem = null;
        Message = null;
        writingName = Path.GetFileName(path);
        writingPath = path;
        writing = Task.Run(() => SceneFiles.Save(path, scene with { Image = picked ?? (keep ? SceneLibrary.KeptImage(path) : null) }, out _));
    }

    private void Finish()
    {
        if (writing is not { IsCompleted: true } done)
            return;
        writing = null;
        Problem = done.IsCompletedSuccessfully ? done.Result : $"Couldn't save the scene: {done.Exception?.InnerException?.Message}";
        if (Problem != null)
            return;
        Message = $"Saved {writingName}.{(leftOut > 0 ? $" {leftOut} {(leftOut == 1 ? "part" : "parts")} left out; Save as lists them." : "")}";
        leftOut = 0;
        target.Set(writingPath);
        Saves++;
        Captured = null;
        (image, imageName) = (null, null);
    }

    /// <summary>
    /// The main window's Scene menu (R1a), drawn inside its popup: Save over the scene opened or saved last, Save as (a capture whose summary the
    /// scene file window shows), Load (<see cref="SceneLoadPanel.DrawMenuItem"/>) and the scene library (<paramref name="openLibrary"/>), each
    /// disabled with why. True on the frame Save as or Load was clicked, so the scene file window opens.
    /// </summary>
    public bool DrawMenu(SceneLoadPanel? load, FileDialogManager dialogs, Action openLibrary)
    {
        var current = target.Current;
        var why = target.SaveProblem ?? (Busy ? "Still saving the scene." : Refusal);
        if (UiHelpers.MenuItem("Save##scene-save", why, $"Save over {Path.GetFileNameWithoutExtension(current)}. Its thumbnail stays."))
            Problem = SaveCurrent();
        var refusal = Refusal ?? (Capturing || writing != null ? "Still saving the scene." : null);
        var show = false;
        if (UiHelpers.MenuItem("Save as...##scene-save-as", refusal, "Save as a new file. Shows what won't be saved first."))
        {
            Start();
            show = true;
        }
        if (load != null)
            show |= load.DrawMenuItem(dialogs);
        ImGui.Separator();
        if (ImGui.MenuItem("Scene library##scene-library"))
            openLibrary();
        return show;
    }

    /// <summary>Whether <see cref="DrawStatus"/> has anything to show: a save under way, the scene opened or saved last, or what the last save did.</summary>
    public bool HasStatus => Busy || target.Current != null || Message != null || Problem != null;

    /// <summary>The main window's line under its toolbar (R1a): a save under way or the scene opened or saved last, then what the last save did.</summary>
    public void DrawStatus()
    {
        if (Busy)
        {
            Ui.Spinner();
            ImGui.SameLine();
            Ui.Hint(Capturing ? "Reading…" : "Saving…");
        }
        else if (target.Current is { } current)
        {
            ImGui.AlignTextToFramePadding();
            Ui.Hint(Path.GetFileNameWithoutExtension(current));
            Ui.Tooltip(current);
        }
        if (Message != null)
            Ui.HintWrapped(Message);
        if (Problem != null)
            Ui.Banner("scene-problem", Severity.Error, Problem);
    }

    /// <summary>Whether <see cref="DrawCapture"/> has anything to show: a capture under way or waiting for Save as, or what the last save did.</summary>
    public bool HasCapture => Capturing || Captured != null || Message != null || Problem != null;

    /// <summary>
    /// The main window's scene file view (U2): what the capture holds and leaves out, the picture, and Save as or Cancel; then what the last save
    /// did.
    /// </summary>
    public void DrawCapture(FileDialogManager dialogs)
    {
        if (Capturing)
        {
            Ui.Spinner();
            ImGui.SameLine();
            Ui.Hint("Reading the scene…");
        }
        if (Captured is { } captured)
        {
            Ui.SectionHeader("Save scene as");
            if (captured.Scene != null)
                Ui.HintWrapped($"Holds {captured.Summary}.");
            // What won't be saved, open at first: worth reading before the save.
            if (captured.LeftOut.Count > 0 && ImGui.CollapsingHeader($"Won't be saved ({captured.LeftOut.Count})###scene-save-left-out", ImGuiTreeNodeFlags.DefaultOpen))
                foreach (var item in captured.LeftOut)
                    Ui.HintWrapped($"- {item}");
            if (captured.Scene is { } shown)
            {
                Ui.Label("Thumbnail", $"A PNG or JPEG up to {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB, shown in the scene library.");
                if (ImGui.Button(image == null ? "Add…##scene-thumbnail" : "Replace…##scene-thumbnail"))
                    dialogs.OpenFileDialog("Choose a thumbnail", "Images{.png,.jpg,.jpeg}", (ok, paths) =>
                    {
                        if (ok && paths.Count > 0)
                            Pick(paths[0]);
                    }, 1, null, false);
                if (imageName != null)
                {
                    ImGui.SameLine();
                    Ui.Hint(imageName);
                    ImGui.SameLine();
                    if (ImGui.Button("Remove##scene-thumbnail-remove"))
                        (image, imageName) = (null, null);
                }
                ImGui.Spacing();
                if (Ui.PrimaryButton("Save as…", FontAwesomeIcon.Save, writing == null))
                    dialogs.SaveFileDialog("Save the scene", "Scene files{.ipscene}", "Scene", SceneRecords.Extension, (ok, path) =>
                    {
                        // The scene shown when the name was asked for, also once GPose ended.
                        if (ok)
                            Save(path, shown, false);
                    }, null, false);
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
            Ui.Banner("scene-file-problem", Severity.Error, Problem);
    }

    /// <summary>Reads the picked picture; refused when it isn't a PNG or JPEG or is too large.</summary>
    private void Pick(string path)
    {
        try
        {
            if (new FileInfo(path).Length > PoseFiles.MaximumImageBytes)
            {
                Problem = $"The image is larger than {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB.";
                return;
            }
            var bytes = File.ReadAllBytes(path);
            Problem = PoseFiles.ImageProblem(bytes);
            if (Problem == null)
                (image, imageName) = (Convert.ToBase64String(bytes), Path.GetFileName(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"Couldn't read the image: {e.Message}";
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

        public IReadOnlyDictionary<int, string>? Rests(int objectIndex) => session.Tracker.Find(objectIndex)?.Body.Model.Rests();

        // A GPose Together stand-in's look is read too: a read makes no call Glamourer could take for the member's.
        public CharaFile? Look(int objectIndex, out string? problem) =>
            charas.Build(objectIndex, out problem, standIns: true) is { } look
                ? SceneLooks.With(look with { Look = session.Links.AsSent(objectIndex, look.Look) }, Held(objectIndex), WeaponsHidden(objectIndex), Hat(objectIndex)) : null;

        /// <summary>The actor's hat, hidden or not: one Glamourer hides is drawn as none with the game's flag saying shown, so it is the character data's.</summary>
        private LookGear? Hat(int objectIndex)
        {
            if (session.Appearances.Read(objectIndex) is not { } read)
                return null;
            var drawn = read.Drawn.Gear[GearSlot.Head];
            return drawn.Id == 0 && session.Links.AsSent(objectIndex, read.Drawn).HatHidden ? read.Data.Gear[GearSlot.Head] : drawn;
        }

        /// <summary>The tints and wetness held on the actor: the values held, as a weapon not drawn now can't be read.</summary>
        private IEnumerable<KeyValuePair<HeldField, Vector4>> Held(int objectIndex) =>
            session.Tracker.Find(objectIndex) is { } actor && session.Holds.Find(objectIndex) is { } entry && entry.Actor == new LookActor(objectIndex, actor.Address)
                ? entry.Fields.Where(pair => (HeldLayout.Bit(pair.Key) & HeldFields.Extended) != 0).Select(pair => KeyValuePair.Create(pair.Key, pair.Value.Value))
                : [];

        /// <summary>
        /// Whether the main hand's weapon is hidden by its slot's bit, which the game draws it by (the flag can say otherwise); on an actor hidden
        /// here its own slot's. Null when it can't be read.
        /// </summary>
        private unsafe bool? WeaponsHidden(int objectIndex)
        {
            if (session.Tracker.Find(objectIndex) is not { } actor)
                return null;
            var character = session.Tracker.Validate(actor);
            return character == null ? null : ((session.Actions.OwnWeaponSlots(objectIndex, actor.Address) ?? ActorActions.WeaponSlotsHidden(character)) & 1) != 0;
        }

        // Glamourer's read makes a state for a name without one, so a switched-off Glamourer isn't asked (P8.7a): the spawn is saved with its look only.
        public bool GlamourerAvailable => session.Switches.Allowed(LinkPlugin.Glamourer) && session.Looks.Available;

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
