using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// The first capture made ready ahead, as the first autosave of a session stopped the game for up to half a second: once in GPose, the code a
/// capture and an autosave run is compiled on a thread (<see cref="MethodWarmUp"/>), then your character's pose and look and the capture's input
/// are read once, one a tick, and a capture of them is made on a thread. That runs what only a call compiles. Nothing is kept or written.
/// </summary>
internal sealed unsafe partial class SceneSaver
{
    private static readonly Type[] CaptureCode =
    [
        typeof(PoseAutoSaver), typeof(PoseAutoSaves), typeof(AutoSaveMarks), typeof(SceneSaver), typeof(ImportPreview), typeof(CharaFileActions),
        typeof(SceneCapture), typeof(SceneCaptured), typeof(SceneCaptureInput), typeof(CaptureActor), typeof(CaptureLight), typeof(CaptureCamera),
        typeof(SceneRecords), typeof(SceneRecord), typeof(SceneActor), typeof(SceneLinks), typeof(SceneLooks), typeof(SceneNames), typeof(SceneTree),
        typeof(SceneItem), typeof(SceneSlappies), typeof(ScenePlacement), typeof(SceneFrame), typeof(SceneOrigin), typeof(PoseFile), typeof(PoseFiles),
        typeof(CharaFile), typeof(CharaFiles), typeof(EnvironmentRecords), typeof(PostFxRecords), typeof(LightRecords), typeof(CameraRecords), typeof(PropRecords),
    ];

    private enum WarmStep { Compile, Watch, Look, Input, Done }

    private readonly CancellationTokenSource warmStop = new();
    private readonly HashSet<PartialKey> warmWatched = [];
    private WarmStep warmStep;
    private int warmTicks;
    private Thread? warming;
    private PoseFile? warmPose;
    private CharaFile? warmLook;

    /// <summary>The next step of the warm-up, one a tick while in GPose; a failure ends it, and the first capture is slow as before.</summary>
    private void WarmUp()
    {
        if (warmStep == WarmStep.Done || warming is { IsAlive: true })
            return;
        try
        {
            switch (warmStep)
            {
                case WarmStep.Compile when warming == null:
                    Warm(() => MethodWarmUp.Compile(CaptureCode, warmStop.Token));
                    return;
                case WarmStep.Compile:
                    warmStep = WarmStep.Watch;
                    return;
                case WarmStep.Watch:
                    if (session.Tracker.Find(session.YourCopy.Index) == null)
                        return;
                    Watch(warmWatched);
                    if (!CopiesReady() && ++warmTicks <= CaptureFrames)
                        return;
                    warmPose = new Reads(session, import, charas).Pose(session.YourCopy.Index, out _);
                    Unwatch(warmWatched);
                    warmStep = WarmStep.Look;
                    return;
                case WarmStep.Look:
                    warmLook = new Reads(session, import, charas).Look(session.YourCopy.Index, out _);
                    warmStep = WarmStep.Input;
                    return;
                case WarmStep.Input:
                    // The lists the session goes on changing stay here.
                    var input = Input() with { Props = [], Folders = null, Links = null, Setups = null, Slappy = null };
                    var reads = new ReadBefore(warmPose, warmLook);
                    Warm(() => SceneCapture.Capture(input, reads, DateTime.UtcNow));
                    (warmPose, warmLook) = (null, null);
                    warmStep = WarmStep.Done;
                    return;
            }
        }
        catch (Exception error)
        {
            log.Warning(error, "The first scene capture couldn't be made ready, so it may stutter.");
            Unwatch(warmWatched);
            warmStep = WarmStep.Done;
        }
    }

    private void Warm(Action work)
    {
        warming = new Thread(() =>
        {
            try
            {
                work();
            }
            catch (Exception error)
            {
                log.Warning(error, "The first scene capture couldn't be made ready, so it may stutter.");
            }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Instant Pose capture warm-up" };
        warming.Start();
    }

    /// <summary>GPose ended: what was read of its actors is dropped, and read again in the next one.</summary>
    private void WarmUpLeft()
    {
        if (warmStep is WarmStep.Compile or WarmStep.Done)
            return;
        Unwatch(warmWatched);
        (warmPose, warmLook, warmTicks) = (null, null, 0);
        warmStep = WarmStep.Watch;
    }

    /// <summary>The unload waits for the thread, which runs the plugin's code.</summary>
    private void StopWarmUp()
    {
        warmStep = WarmStep.Done;
        warmStop.Cancel();
        warming?.Join();
        Unwatch(warmWatched);
    }

    /// <summary>The pose and look read on the framework thread, given for every actor.</summary>
    private sealed class ReadBefore(PoseFile? pose, CharaFile? look) : ISceneReads
    {
        public bool GlamourerAvailable => false;

        public PoseFile? Pose(int objectIndex, out string? problem)
        {
            problem = null;
            return pose;
        }

        public CharaFile? Look(int objectIndex, out string? problem)
        {
            problem = null;
            return look;
        }

        public IReadOnlyDictionary<int, string>? Rests(int objectIndex) => null;

        public LinkIdentity? Identity(ActorId actor) => null;

        public (LinkOutcome Outcome, string? State) Glamourer(int objectIndex) => (new LinkOutcome(LinkStatus.Nothing), null);

        public long? FileSize(string path) => null;
    }
}
