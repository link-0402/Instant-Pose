using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin.Services;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// Make thumbnails (pose-thumbnails-map): each library pose without a thumbnail applied in turn on the editor's actor through the pose file
/// panel's preview (<see cref="ImportPreview.LoadPreviewOnly"/>, never kept), left to land and settle, then a square of the screen around the
/// actor's body bones (<see cref="PoseThumbnailPlan.Crop"/>) taken before the plugin windows draw, made at most
/// <see cref="PoseThumbnailPlan.Edge"/> pixels and saved as a PNG beside the pose, never over an image there; then the preview is cancelled,
/// so the actor's own pose is back after each. It waits while the game's UI shows (the shot would hold it) and stops on Stop, GPose's end,
/// another actor picked or the actor gone, an edit begun, a GPose Together lobby and unloading, cancelling the preview; files written stay.
/// The camera is never moved. Ticked on the framework; framework thread only, but for the shot's scale and save, which run on a task.
/// </summary>
internal sealed class PoseThumbnailJob(PoseSession session, PoseEditor editor, ImportPreview import, ITextureProvider textures,
    ITextureReadbackProvider readback, Func<bool> uiHidden, Func<bool> together, IPluginLog log) : IDisposable
{
    private const string DebugName = "InstantPose.Thumbnails";
    // Writer frames a pose that landed is left before its shot, so the frame shot shows it.
    private const int SettleFrames = 2;
    // A pose not landed in this long is skipped.
    private static readonly TimeSpan LandTime = TimeSpan.FromSeconds(3);
    // A shot not taken and saved in this long is dropped and its pose skipped.
    private static readonly TimeSpan ShotTime = TimeSpan.FromSeconds(5);
    // PNG's WIC container (GUID_ContainerFormatPng).
    private static readonly Guid Png = new("1b7cfaf4-713f-473c-bbcd-6137425faeaf");

    public const string HideUi = "Hide the game UI to continue.";
    private const string TakenOver = "Stopped: another pose was loaded.";

    private enum Step
    {
        Load,
        Land,
        Settle,
        Shoot,
    }

    private readonly LiveSlot live = new();
    private readonly List<Vector2> points = [];
    private readonly List<(string Name, string Why)> skipped = [];
    private List<string> poses = [];
    private int index;
    private Step step;
    private DateTime stepStart;
    private long landedFrame;
    private DateTime landedAt;
    private TimeSpan hairWait;
    private int actor = -1;
    private Task<string?>? shot;
    private CancellationTokenSource? shotCancel;
    private Action<string>? onWritten;

    /// <summary>Whether a run is under way.</summary>
    public bool Running { get; private set; }

    /// <summary>The poses of the run, made or not.</summary>
    public int Total => poses.Count;

    /// <summary>The poses the run is done with, made or skipped.</summary>
    public int Done => index;

    public int Made { get; private set; }

    /// <summary>The poses skipped, by name, with why.</summary>
    public IReadOnlyList<(string Name, string Why)> Skipped => skipped;

    /// <summary>What the run waits for (the game's UI hidden), null when it doesn't.</summary>
    public string? Waiting { get; private set; }

    /// <summary>How the last run ended: what it made and skipped, or why it stopped. Null before the first.</summary>
    public string? Message { get; private set; }

    /// <summary>Goes up as each thumbnail is written and as a run ends, so the library is read again.</summary>
    public int Written { get; private set; }

    /// <summary>Goes up as each run ends.</summary>
    public int Runs { get; private set; }

    /// <summary>The pose being made now, null between runs.</summary>
    public string? Current => Running && index < poses.Count ? poses[index] : null;

    /// <summary>Why a run can't start now, or null when it can.</summary>
    public string? Refusal =>
        Running ? "Already making thumbnails."
        : !session.GPose.IsGPosing ? "Enter GPose to make thumbnails."
        : editor.Actor == null ? "No actor to pose yet."
        : together() ? "Leave GPose Together first: the others would see every pose."
        : session.Gestures.Active != null || editor.ModelEditing || session.Gestures.Group is { Yields: false } ? "Finish the current edit first."
        : null;

    /// <summary>
    /// Starts a run over <paramref name="list"/> (<see cref="PoseThumbnailPlan.Missing"/>'s poses) on the editor's actor, waiting
    /// <paramref name="seconds"/> for hair after each pose lands; <paramref name="written"/> hears each thumbnail's path as it is saved (the
    /// Bridge tool's, to delete them again). Null when it started, else why not.
    /// </summary>
    public string? Start(IReadOnlyList<string> list, float seconds, Action<string>? written = null)
    {
        if (Refusal is { } refused)
            return refused;
        if (list.Count == 0)
            return "Every pose here has a thumbnail.";
        poses = [.. list];
        index = 0;
        Made = 0;
        skipped.Clear();
        hairWait = TimeSpan.FromSeconds(PoseThumbnailPlan.ClampHairWait(seconds));
        actor = editor.ActorIndex;
        step = Step.Load;
        Waiting = null;
        Message = null;
        onWritten = written;
        Running = true;
        // The user's open preview kept, the run's options in use, every other source refused until the end.
        import.BeginThumbnails();
        return null;
    }

    /// <summary>The Stop button: the preview cancelled, the thumbnails written kept.</summary>
    public void Stop()
    {
        if (Running)
            End("Stopped.");
    }

    public void Tick(IFramework _)
    {
        if (!Running)
            return;
        try
        {
            Advance();
        }
        catch (Exception error)
        {
            log.Error(error, "Making thumbnails failed.");
            End($"Stopped: {error.Message}");
        }
    }

    private void Advance()
    {
        editor.Refresh();
        if (StopReason() is { } why)
        {
            End(why);
            return;
        }
        // The preview lives while its panel counts as shown; the job keeps it so, drawn or not.
        import.Seen();
        var now = DateTime.UtcNow;
        switch (step)
        {
            case Step.Load:
            {
                if (index >= poses.Count)
                {
                    End(null);
                    return;
                }
                // Nothing is applied while the game's UI shows: the shot would hold it.
                if (!uiHidden())
                {
                    Waiting = HideUi;
                    return;
                }
                Waiting = null;
                var pose = poses[index];
                if (!File.Exists(pose))
                {
                    Skip(PoseThumbnailPlan.Gone);
                    return;
                }
                if (PoseThumbnailPlan.HasImage(pose))
                {
                    Skip(PoseThumbnailPlan.HasOne);
                    return;
                }
                import.LoadPreviewOnly(pose);
                step = Step.Land;
                stepStart = now;
                return;
            }
            case Step.Land:
                // Landed: read, begun and sent to every partial; then two writer frames, so the frame shot shows it. A read that failed
                // names the source before it, so it is checked first.
                if (import is { Loading: false, Error: not null })
                    Skip(PoseThumbnailPlan.NotApplied);
                else if (!Ours())
                    End(TakenOver);
                else if (import is { Previewing: true, Pending: false, Loading: false, Sent: true })
                {
                    landedFrame = session.Captures.Frame;
                    landedAt = now;
                    step = Step.Settle;
                }
                else if (now - stepStart > LandTime)
                    Skip(PoseThumbnailPlan.NotApplied);
                return;
            case Step.Settle:
            {
                if (Dropped())
                    return;
                if (session.Captures.Frame < landedFrame + SettleFrames || now - landedAt < hairWait)
                    return;
                if (!uiHidden())
                {
                    Waiting = HideUi;
                    return;
                }
                Waiting = null;
                if (Frame(out var viewport, out var framing) is not { } crop)
                {
                    Skip(framing ?? PoseThumbnailPlan.OffScreen);
                    return;
                }
                shotCancel = new CancellationTokenSource();
                shot = Shoot(viewport, crop, poses[index], shotCancel.Token);
                stepStart = now;
                step = Step.Shoot;
                return;
            }
            case Step.Shoot:
            {
                // The pose must still show until the shot is taken: another source or a dropped preview drops the shot with it.
                if (Dropped())
                    return;
                if (shot is not { IsCompleted: true } done)
                {
                    if (now - stepStart > ShotTime)
                        Skip(PoseThumbnailPlan.NoShot);
                    return;
                }
                DropShot();
                if (done.IsCompletedSuccessfully && done.Result == null)
                {
                    Made++;
                    Written++;
                    onWritten?.Invoke(PoseThumbnailPlan.TargetPath(poses[index]));
                    Next();
                }
                else
                {
                    if (done.Exception is { } failed)
                        log.Warning(failed.InnerException ?? failed, $"Couldn't save the thumbnail of {poses[index]}.");
                    Skip(done.IsCompletedSuccessfully ? done.Result! : "couldn't save the thumbnail");
                }
                return;
            }
        }
    }

    /// <summary>Whether the pose file panel still shows this run's load of the pose being made: false once another source took it over.</summary>
    private bool Ours() => import.PreviewOnly && string.Equals(import.Path, poses[index], StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the landed pose no longer shows, the run then ended or the pose skipped: another source took the panel over (the run ends,
    /// its shot dropped), or the preview dropped by itself (a redraw, a weapon drawn), which skips the pose as not applied.
    /// </summary>
    private bool Dropped()
    {
        if (!Ours())
        {
            End(TakenOver);
            return true;
        }
        if (import.Previewing)
            return false;
        Skip(PoseThumbnailPlan.NotApplied);
        return true;
    }

    /// <summary>Why the run must stop now, or null.</summary>
    private string? StopReason()
    {
        if (!session.GPose.IsGPosing)
            return "Stopped: GPose ended.";
        if (session.Tracker.Find(actor) == null)
            return "Stopped: the actor is gone.";
        if (editor.ActorIndex != actor || editor.Actor == null)
            return "Stopped: another actor was picked.";
        if (session.Gestures.Active != null || editor.ModelEditing || session.Gestures.Group is { Yields: false })
            return "Stopped: an edit started.";
        return together() ? "Stopped: GPose Together connected." : null;
    }

    /// <summary>
    /// The square of the main viewport around the actor's body bones, every partial of its body skeleton (no weapons or props), projected as
    /// the overlay projects its dots. Null, with why in <paramref name="skip"/>, when it can't be framed.
    /// </summary>
    private ThumbnailCrop? Frame(out uint viewport, out string? skip)
    {
        var main = ImGui.GetMainViewport();
        viewport = main.ID;
        skip = PoseThumbnailPlan.OffScreen;
        if (!session.Writer.ReadLive(actor, SkeletonSlot.Body, live) || live.Model is not { } model || GameCamera.Read() is not { } camera)
            return null;
        var toClip = PoseGizmo.World(live.Position, live.Rotation, live.Scale) * camera.View * camera.Projection;
        points.Clear();
        var behind = false;
        foreach (var partial in model.Partials)
        {
            if (partial == null)
                continue;
            foreach (var bone in partial.Bones)
            {
                if (!live.TryGet(bone, out var transform))
                    continue;
                if (PoseGizmo.Project(transform.Position, toClip, Vector2.Zero, main.Size, out var at))
                    points.Add(at);
                else
                    behind = true;
            }
        }
        return PoseThumbnailPlan.Crop(points, behind, main.Size, out skip);
    }

    /// <summary>
    /// Takes the crop of the main viewport before the plugin windows draw, makes it at most <see cref="PoseThumbnailPlan.Edge"/> pixels and saves
    /// it as a PNG beside <paramref name="pose"/>, never over a file there: written to <c>&lt;target&gt;.tmp</c> (not an image, so the library
    /// never lists it), then moved into place only while the target isn't there; the temporary file is deleted whatever happens. Null when
    /// saved, else why not (an image there since). Disposes every texture it makes.
    /// </summary>
    private async Task<string?> Shoot(uint viewport, ThumbnailCrop crop, string pose, CancellationToken token)
    {
        var args = new ImGuiViewportTextureArgs
        {
            ViewportId = viewport,
            TakeBeforeImGuiRender = true,
            KeepTransparency = false,
            Uv0 = crop.Uv0,
            Uv1 = crop.Uv1,
        };
        using var full = await textures.CreateFromImGuiViewportAsync(args, DebugName, token).ConfigureAwait(false);
        var (width, height) = PoseThumbnailPlan.OutputSize(full.Width, full.Height);
        IDalamudTextureWrap? small = null;
        try
        {
            if (width != full.Width || height != full.Height)
                small = await textures.CreateFromExistingTextureAsync(full, new TextureModificationArgs { NewWidth = width, NewHeight = height }, true,
                    DebugName, token).ConfigureAwait(false);
            // Never over an image put beside the pose since it was counted.
            if (PoseThumbnailPlan.HasImage(pose))
                return PoseThumbnailPlan.HasOne;
            var target = PoseThumbnailPlan.TargetPath(pose);
            var temporary = target + ".tmp";
            try
            {
                await readback.SaveToFileAsync(small ?? full, Png, temporary, null, true, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                // The move refuses a target that is there, so a file put there meanwhile is never replaced.
                File.Move(temporary, target, overwrite: false);
                return null;
            }
            finally
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.Warning(e, $"Couldn't delete {temporary}.");
                }
            }
        }
        finally
        {
            small?.Dispose();
        }
    }

    private void Skip(string why)
    {
        skipped.Add((Path.GetFileNameWithoutExtension(poses[index]), why));
        Next();
    }

    /// <summary>The pose done: its preview cancelled, the actor's own pose back; the next one loads on a later tick.</summary>
    private void Next()
    {
        DropShot();
        import.CancelPreviewOnly();
        index++;
        step = Step.Load;
    }

    private void DropShot()
    {
        // A shot still being taken or saved stops: no thumbnail of the pose restored is written.
        shotCancel?.Cancel();
        shotCancel?.Dispose();
        shotCancel = null;
        shot = null;
    }

    /// <summary>Ends the run: the shot under way dropped, the preview cancelled; <paramref name="why"/> it stopped, or null when it finished.</summary>
    private void End(string? why)
    {
        DropShot();
        // The run's load cancelled, the user's options and sources back.
        import.EndThumbnails();
        Running = false;
        Waiting = null;
        onWritten = null;
        var summary = PoseThumbnailPlan.Summary(Made, skipped.Count);
        Message = why == null ? summary : $"{why} {summary}";
        Written++;
        Runs++;
    }

    public void Dispose()
    {
        if (Running)
            End("Stopped.");
    }
}
