using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The high-quality still's run (<see cref="StillRun"/> with <see cref="StillCapture"/>) on a fake camera and a fake pile: every shift waits its
/// frames and is taken once, the picture is saved; the refusals; and every way a run stops (the camera moved, GPose's end, a cutscene, the
/// orthographic view, a new size, another camera, no camera, Stop, a frame that can't be taken, frames that stop coming, a shift the game never
/// took, an exception, unload), each leaving the camera put back, the frames dropped and the effects' hooks let go.
/// </summary>
internal static class StillRunScenarios
{
    public static void Run()
    {
        Scenarios.Run(TakesEveryShift);
        Scenarios.Run(PhotoWithoutCompanion);
        Scenarios.Run(PhotoWithCompanion);
        Scenarios.Run(WithEffects);
        Scenarios.Run(InterruptedEffects);
        Scenarios.Run(LateDrawing);
        Scenarios.Run(WaitsForTheCamera);
        Scenarios.Run(Refusals);
        Scenarios.Run(Stops);
        Scenarios.Run(Watchdog);
        Scenarios.Run(FailedPictures);
        Scenarios.Run(Throwing);
        Scenarios.Run(Unload);
        Scenarios.Run(HooksKept);
    }

    private sealed class FakePile(Fixture fixture) : IStillPile
    {
        public string? Stage(nint context, nint backbuffer, uint width, uint height, bool forEffects, out nint scene)
        {
            scene = 4;
            return fixture.AddProblem;
        }

        public void AddStaged(nint context)
        {
            if (fixture.AddThrows)
                throw new InvalidOperationException("the device was removed");
            fixture.Added.Add(fixture.Drawn!.Value);
        }

        public StillPicture? Read(nint context, out string? problem)
        {
            problem = fixture.ReadProblem;
            return problem == null ? new StillPicture(1, 1, [1, 2, 3, 4]) : null;
        }

        public void Dispose() => fixture.Piles--;
    }

    private sealed class Effects : IStillEffects
    {
        public int Began, Ended;
        public bool Copied = true;

        public bool Begin(nint context, nint backbuffer, nint scene)
        {
            Began++;
            return context == 2 && backbuffer == 3 && scene == 4;
        }

        public bool End()
        {
            Ended++;
            return Copied;
        }
    }

    private sealed class Fixture : IStillGame
    {
        public readonly StillCapture Capture;
        public readonly StillRun Run;
        public readonly List<StillShift> Added = [];
        public readonly List<(StillPicture Picture, string Folder)> Saves = [];
        public readonly List<string> Warnings = [];
        public TaskCompletionSource<PictureSaved> Save = new();
        public DofSettings Dof = DofSettings.Default;
        public StillView? Camera = new StillView(10, 20, StillOpticsScenarios.View(), StillOpticsScenarios.Projection(), false, 3440, 1440);
        public StillShot? Aimed;
        public StillShift? Drawn;
        public bool Held, Capturing, HoldWorks = true, ShiftsApply = true, Draws = true, AddThrows, ReleaseThrows;
        public string? AddProblem, ReadProblem, DrawProblem;
        public int Piles, Releases;

        public Fixture()
        {
            Capture = new StillCapture(_ =>
            {
                Piles++;
                return new FakePile(this);
            });
            Run = new StillRun(this, Capture, () => Dof, _ => null, on => Capturing = on, (picture, folder) =>
            {
                Saves.Add((picture, folder));
                return Save.Task;
            }, (error, message) => Warnings.Add($"{message} {error.Message}")) { DrawProblem = () => DrawProblem };
        }

        public bool InGPose { get; set; } = true;
        public bool CutsceneOn { get; set; }
        public string? Problem { get; set; }
        public int Unfrozen { get; set; }
        public StillView? Read() => Camera;

        public bool Hold() => Held = HoldWorks;

        public void Aim(StillShot shot) => Aimed = shot;

        public void Release()
        {
            Releases++;
            Held = false;
            Aimed = null;
            if (ReleaseThrows)
                throw new InvalidOperationException("no");
        }

        public bool LetGo => !Held && Aimed == null && Capture.Shot == null && Capture.Picture == null && Piles == 0 && !Capturing;

        /// <summary>One frame of the game: the tick, the matrix load, then the picture.</summary>
        public void Frame()
        {
            Run.Tick();
            Load();
            Draw();
            if (Capture.BeforePresent(2, 3) is { } presenting)
                Capture.AfterPresent(presenting, 2, true);
        }

        public void Load()
        {
            if (!Held || !ShiftsApply || Aimed is not { } shot)
                return;
            Drawn = shot.Shift;
            shot.MarkApplied();
        }

        public void Draw()
        {
            if (Draws)
                Capture.OnPicture(1, 2, 3);
        }

        public void Until(Func<bool> done, int most = 5000)
        {
            for (var i = 0; i < most && !done(); i++)
                Frame();
        }

        public Fixture Started(int frames = 16, int settle = 2, bool realDof = false, int taken = 3)
        {
            Run.Start(new StillOptions(frames, settle, realDof, "folder"));
            Until(() => Run.Taken >= taken);
            return this;
        }
    }

    private static void TakesEveryShift()
    {
        foreach (var settle in new[] { 1, 2, 5 })
        {
            var game = new Fixture();
            Assertions.Check(game.Run.Start(new StillOptions(16, settle, true, "folder")) == null && game.Run.Running, "a run starts");
            var frames = 0;
            game.Until(() => { frames++; return game.Run.State == StillState.Taking; });
            Assertions.Check(game.Held && game.Capturing, "the camera is held and the picture hooks kept while it runs");
            frames = 0;
            game.Until(() => { frames++; return game.Run.State == StillState.Saving; });
            Assertions.Check(game.Added.Count == 16 && game.Added.SequenceEqual(StillOptics.Shifts(16, StillOptics.LensRadius(game.Dof, StillOpticsScenarios.Projection()), game.Dof)),
                $"every shift is taken once, in order (wait {settle})");
            Assertions.Check(Math.Abs(frames - 16 * (settle + 1)) <= 2, $"each waits {settle} frames before its own ({frames} frames in all)");
            Assertions.Check(game.LetGo && game.Saves.Count == 1 && game.Saves[0].Folder == "folder" && game.Saves[0].Picture.Rgba.Length == 4, "the camera is back before the picture is saved");
            Assertions.Check(game.Run.Refusal(false) != null, "no second run while the picture is saved");
            game.Save.SetResult(new PictureSaved(Path.Combine("folder", "a.png"), null));
            game.Frame();
            Assertions.Check(game.Run.State == StillState.Idle && game.Run is { Failed: false, LastPath: not null } && game.Run.Message!.Contains("a.png"), "the saved file is named");
            Assertions.Check(game.Run.Refusal(false) == null, "the next run may start");
        }
    }

    // As StillKeys.TakePhoto starts it.
    private static void PhotoWithoutCompanion()
    {
        var game = new Fixture { Dof = DofSettings.Default with { FocusMode = DofFocusMode.ScreenPoint } };
        game.Run.FindEffects = () => null;
        var photo = new StillOptions(1, StillOptics.MinSettle, false, "folder");
        Assertions.Check(game.Run.Start(photo) == null && game.Run.Total == 1, "a photo starts, whatever the depth of field effect focuses on");
        var frames = 0;
        game.Until(() => { frames++; return game.Run.State == StillState.Saving; });
        Assertions.Check(game.Added.Count == 1 && game.Added[0] == default && frames < 12, $"one frame is taken, the camera not shifted, within a few frames ({frames})");
        Assertions.Check(game.LetGo && game.Saves.Count == 1 && game.Saves[0].Folder == "folder", "everything is let go and the picture saved in the stills' folder");
        Assertions.Check(game.Run.Start(photo) == "The last still is being saved.", "a second photo meanwhile is refused, with why");
        game.Save.SetResult(new PictureSaved(Path.Combine("folder", "a.png"), null));
        game.Frame();
        Assertions.Check(game.Run is { State: StillState.Idle, Failed: false, Message: "Saved a.png." }, "the saved file is named");

        game = new Fixture().Started();
        Assertions.Check(game.Run.Start(photo) == "A still is being taken." && game.Run is { Running: true, Total: 16, Taken: 3 }, "during a still a photo is refused and the still goes on");
    }

    private static void PhotoWithCompanion()
    {
        var photo = new StillOptions(1, StillOptics.MinSettle, false, "folder");
        var game = new Fixture();
        var effects = new Effects();
        game.Run.FindEffects = () => effects;
        game.Run.Start(photo);
        game.Until(() => !game.Run.Running);
        Assertions.Check(effects.Began == photo.Settle + 1 && effects.Ended == effects.Began, "the companion processes the settling frames and the photo");
        Assertions.Check(game.Added.Count == 1 && game.Added[0] == default && game.Saves.Count == 1 && game.LetGo, "one unshifted photo is saved and the camera released");

        game = new Fixture();
        effects = new Effects { Copied = false };
        game.Run.FindEffects = () => effects;
        game.Run.Start(photo);
        game.Until(() => !game.Run.Running);
        Assertions.Check(game.Run.Failed && game.Run.Message!.Contains("ReShade") && game.Saves.Count == 0 && game.LetGo,
            "a missing callback reports the problem without saving a photo missing its effects");
    }

    private static void WithEffects()
    {
        var game = new Fixture();
        var effects = new Effects();
        game.Run.FindEffects = () => effects;
        game.Started();
        game.Run.FindEffects = () => null;
        game.Until(() => !game.Run.Running);
        Assertions.Check(effects.Began == 16 * 3 && effects.Ended == effects.Began, "every shifted frame, including both settling frames, goes through the same companion");
        Assertions.Check(game.Added.Count == 16 && game.Saves.Count == 1 && game.LetGo, "only the settled frames go into one saved still");
    }

    private static void InterruptedEffects()
    {
        var game = new Fixture();
        var effects = new Effects();
        game.Run.FindEffects = () => effects;
        game.Started();
        effects.Copied = false;
        game.Until(() => !game.Run.Running);
        Assertions.Check(game.Run.Failed && game.Run.Message!.Contains("ReShade") && game.Saves.Count == 0 && game.LetGo,
            "a missing effects callback stops a partly accumulated run without saving");

        effects.Copied = true;
        game.Run.Start(new StillOptions(16, 1, false, "folder"));
        game.Until(() => game.Run.State == StillState.Taking);
        game.Draw();
        var pending = game.Capture.BeforePresent(2, 3)!;
        Assertions.Check(pending != null && !pending.Taken && game.Capture.BeforePresent(2, 3) == null, "the clean scene waits for its own Present and cannot be consumed twice");
        game.Run.Cancel();
        game.Started(taken: 1);
        var count = game.Added.Count;
        game.Capture.AfterPresent(pending!, 2, true);
        Assertions.Check(effects.Began == effects.Ended && game.Added.Count == count, "a late result releases the old frame and leaves the new run alone");
        game.Draw();
        Assertions.Check(game.Capture.BeforePresent(2, 99) == null && game.Capture.Problem != null, "a changed backbuffer never receives the old scene");
        game.Run.Tick();
        Assertions.Check(game.LetGo && game.Saves.Count == 0, "a buffer change cleans up without saving");
    }

    // A frame the graphics card draws after the next shift was written still shows the one before.
    private static void LateDrawing()
    {
        var game = new Fixture();
        var plan = new StillPlan(1, 2, 8, 8, 1, false, 1, StillOptics.Shifts(16, 0, DofSettings.Default));
        var shot = game.Capture.Begin(plan);
        game.Drawn = shot.Shift;
        game.Draw();
        Assertions.Check(!shot.Taken && shot.Frames == 0, "a frame before the shift was written counts for nothing");
        shot.MarkApplied();
        game.Draw();
        Assertions.Check(!shot.Taken, "the frame on its way is passed by");
        game.Draw();
        Assertions.Check(shot.Taken && game.Added.Count == 1, "the next is taken");
        game.Draw();
        Assertions.Check(game.Added.Count == 1, "and only once");
        game.Capture.End();
        Assertions.Check(game.Piles == 0 && game.Capture.Shot == null, "ending lets the frames go");
    }

    private static void WaitsForTheCamera()
    {
        var game = new Fixture();
        game.Run.Start(new StillOptions(16, 2, false, "folder"));
        for (var i = 0; i < 20; i++)
        {
            game.Camera = game.Camera!.Value with { View = StillOpticsScenarios.View() * Matrix4x4.CreateTranslation(0.01f * (20 - i), 0, 0) };
            game.Frame();
        }
        Assertions.Check(game.Run.State == StillState.Waiting && !game.Held && !game.Capturing, "a camera still easing is waited for, nothing held");
        game.Until(() => game.Run.State == StillState.Taking, 10);
        Assertions.Check(game.Run.State == StillState.Taking, "it starts once the camera stands still");

        game = new Fixture();
        game.Run.Start(new StillOptions(16, 2, false, "folder"));
        for (var i = 0; i < 400 && game.Run.Running; i++)
        {
            game.Camera = game.Camera!.Value with { View = StillOpticsScenarios.View() * Matrix4x4.CreateTranslation(0.01f * i, 0, 0) };
            game.Frame();
        }
        Assertions.Check(game.Run is { State: StillState.Idle, Failed: true } && game.LetGo, "a camera that never stands still ends the wait");
    }

    private static void Refusals()
    {
        void Refused(string what, Action<Fixture> make, bool realDof = false)
        {
            var game = new Fixture();
            make(game);
            var why = game.Run.Refusal(realDof);
            Assertions.Check(why != null && game.Run.Start(new StillOptions(16, 2, realDof, "folder")) == why && !game.Run.Running && !game.Held && !game.Capturing, $"refused {what}: {why}");
        }

        Refused("outside GPose", game => game.InGPose = false);
        Refused("while a cutscene is on", game => game.CutsceneOn = true);
        Refused("with the orthographic view", game => game.Camera = game.Camera!.Value with { IsOrtho = true });
        Refused("with a projection that isn't the perspective", game => game.Camera = game.Camera!.Value with { Projection = Matrix4x4.Identity });
        Refused("without a camera", game => game.Camera = null);
        Refused("without the hook", game => game.Problem = "unavailable");
        Refused("focused on a screen point", game => game.Dof = game.Dof with { FocusMode = DofFocusMode.ScreenPoint }, realDof: true);
        var game = new Fixture { Dof = DofSettings.Default with { FocusMode = DofFocusMode.ScreenPoint } };
        Assertions.Check(game.Run.Refusal(false) == null, "a screen point is fine without real depth of field");
        game = new Fixture().Started();
        Assertions.Check(game.Run.Start(new StillOptions(16, 2, false, "folder")) != null && game.Run is { Running: true, Taken: 3 }, "a second run is refused and the first goes on");
        game = new Fixture { Unfrozen = 2 };
        game.Frame();
        Assertions.Check(game.Run.Unfrozen == 2 && game.Run.Refusal(false) == null, "actors not frozen are a warning, not a refusal");
        game = new Fixture { HoldWorks = false };
        game.Run.Start(new StillOptions(16, 2, false, "folder"));
        game.Until(() => !game.Run.Running, 20);
        Assertions.Check(game.Run is { State: StillState.Idle, Failed: true } && game.LetGo, "a hook that doesn't turn on ends the run");
    }

    private static void Stops()
    {
        void Stopped(string what, Action<Fixture> change)
        {
            var game = new Fixture().Started();
            Assertions.Check(game.Held && game.Piles == 1 && game.Run.Taken == 3, $"running before {what}");
            change(game);
            game.Frame();
            Assertions.Check(game.Run is { State: StillState.Idle, Message: not null } && game.LetGo && game.Saves.Count == 0 && game.Releases == 1, $"{what} stops it, the camera back: {game.Run.Message}");
            var (added, releases) = (game.Added.Count, game.Releases);
            for (var i = 0; i < 10; i++)
                game.Frame();
            Assertions.Check(game.Added.Count == added && game.Releases == releases && game.LetGo, $"nothing goes on after {what}");
        }

        Stopped("the camera moving", game => game.Camera = game.Camera!.Value with { View = StillOpticsScenarios.View() * Matrix4x4.CreateTranslation(0.001f, 0, 0) });
        Stopped("the zoom changing", game => game.Camera = game.Camera!.Value with { Projection = StillOpticsScenarios.Projection(1.21f) });
        Stopped("another camera", game => game.Camera = game.Camera!.Value with { Camera = 11 });
        Stopped("another render camera", game => game.Camera = game.Camera!.Value with { RenderCamera = 21 });
        Stopped("the orthographic view", game => game.Camera = game.Camera!.Value with { IsOrtho = true });
        Stopped("a new window size", game => game.Camera = game.Camera!.Value with { Width = 1920, Height = 1080 });
        Stopped("the camera gone", game => game.Camera = null);
        Stopped("GPose's end seen by the tick", game => game.InGPose = false);
        Stopped("GPose's end told at once", game => game.Run.Stop("GPose ended"));
        Stopped("a zone change", game => game.Run.Stop("the zone changed"));
        Stopped("a cutscene", game => game.CutsceneOn = true);
        Stopped("Stop or Escape", game => game.Run.Cancel());
        Stopped("unload", game => game.Run.Close());

        var sheared = new Fixture().Started();
        sheared.Camera = sheared.Camera!.Value with { Projection = StillOpticsScenarios.Projection() with { M31 = 0.01f, M32 = 0.02f } };
        sheared.Frame();
        Assertions.Check(sheared.Run.Running, "the run's own shear isn't a camera move");
        sheared.Run.Cancel();
        Assertions.Check(sheared.Run is { Failed: false, Message: "Stopped." }, "Stop isn't a failure");

        var idle = new Fixture();
        idle.Run.Stop("GPose ended");
        Assertions.Check(idle.Run.Message == null && idle.Releases == 0, "without a run a stop does nothing");
    }

    private static void Watchdog()
    {
        var game = new Fixture().Started();
        game.Draws = false;
        var frames = 0;
        game.Until(() => { frames++; return !game.Run.Running; });
        Assertions.Check(game.LetGo && game.Run.Failed && frames <= StillRun.Watchdog + 6, $"pictures that stop coming end it after {frames} ticks: {game.Run.Message}");

        game = new Fixture { DrawProblem = "a shader failed." }.Started();
        game.Draws = false;
        game.Until(() => !game.Run.Running);
        Assertions.Check(game.Run.Message == "No picture came: a shader failed.", "an effect that can't draw is named as the reason");

        game = new Fixture { ShiftsApply = false };
        game.Run.Start(new StillOptions(16, 2, false, "folder"));
        game.Until(() => !game.Run.Running);
        Assertions.Check(game.LetGo && game.Run.Failed && game.Added.Count == 0, $"a shift the game never took ends it, no frame taken: {game.Run.Message}");
    }

    private static void FailedPictures()
    {
        var game = new Fixture().Started();
        game.AddProblem = "its format changed.";
        game.Until(() => !game.Run.Running, 10);
        Assertions.Check(game.LetGo && game.Run is { State: StillState.Idle, Failed: true } && game.Run.Message!.Contains("format"), $"a frame that can't be added ends it: {game.Run.Message}");

        game = new Fixture().Started();
        game.AddThrows = true;
        game.Until(() => !game.Run.Running, 10);
        Assertions.Check(game.LetGo && game.Run.Failed && game.Run.Message!.Contains("removed"), "a frame that throws ends it, and doesn't throw at the game");

        game = new Fixture { ReadProblem = "it couldn't be read." };
        game.Run.Start(new StillOptions(16, 1, false, "folder"));
        game.Until(() => !game.Run.Running);
        Assertions.Check(game.LetGo && game.Run.Failed && game.Saves.Count == 0, "an average that can't be read ends it");

        game = new Fixture();
        game.Save.SetResult(new PictureSaved(null, "the disk is full"));
        game.Run.Start(new StillOptions(16, 1, false, "folder"));
        game.Until(() => game.Run.State == StillState.Idle);
        Assertions.Check(game.LetGo && game.Run.Failed && game.Run.Message!.Contains("disk"), $"a failed save is said: {game.Run.Message}");
        game = new Fixture();
        game.Save.SetException(new IOException("no"));
        game.Run.Start(new StillOptions(16, 1, false, "folder"));
        game.Until(() => game.Run.State == StillState.Idle);
        Assertions.Check(game.LetGo && game.Run is { Failed: true, LastPath: null }, "a save that throws is said too");
    }

    private static void Throwing()
    {
        var game = new Fixture().Started();
        game.ReleaseThrows = true;
        game.InGPose = false;
        game.Run.Tick();
        Assertions.Check(game.Run.State == StillState.Idle && game.Capture.Shot == null && game.Piles == 0 && !game.Capturing && game.Warnings.Count == 1,
            "a put back that throws doesn't keep the rest from being let go");

        var thrown = false;
        var fixture = new Fixture();
        var run = new StillRun(fixture, fixture.Capture, () => thrown ? throw new InvalidOperationException("settings") : DofSettings.Default, _ => null, on => fixture.Capturing = on,
            (_, _) => fixture.Save.Task, (error, message) => fixture.Warnings.Add(message));
        run.Start(new StillOptions(16, 2, false, "folder"));
        thrown = true;
        for (var i = 0; i < 20 && run.Running; i++)
            run.Tick();
        Assertions.Check(run is { State: StillState.Idle, Failed: true } && fixture.LetGo && fixture.Warnings.Count == 1, "an exception in the tick ends the run and lets everything go");
    }

    private static void Unload()
    {
        var game = new Fixture();
        game.Run.Start(new StillOptions(16, 1, false, "folder"));
        game.Until(() => game.Run.State == StillState.Saving);
        var written = false;
        _ = Task.Run(async () =>
        {
            await Task.Delay(50);
            written = true;
            game.Save.SetResult(new PictureSaved("a.png", null));
        });
        game.Run.Close();
        Assertions.Check(written && game.LetGo, "unload waits for the picture being written");
    }

    private sealed class FakeHost : IPostFxHost
    {
        public bool On;
        public bool InGPose => true;
        public void SyncHooks(bool anyActive) => On = anyActive;
        public void Disable() => On = false;
        public PostFxStatus Status => new(On, false, false, 0, 0, 0, 0, 0, 0, false, false, null);
    }

    private static void HooksKept()
    {
        var host = new FakeHost();
        var fx = new PostFxController(host);
        fx.SetCapturing(true);
        Assertions.Check(host.On && fx is { NeedsHost: true, AnyEnabled: false, ActiveCount: 0 } && fx.CaptureRecord() == null, "a still keeps the hooks on with no effect enabled, and counts as none");
        fx.SetColorGrade(fx.ColorGrade with { Enabled = true });
        fx.ResetEffects();
        Assertions.Check(host.On, "resetting the effects meanwhile keeps them on");
        fx.SetCapturing(false);
        Assertions.Check(!host.On && !fx.NeedsHost, "they go off after it");
        fx.SetColorGrade(fx.ColorGrade with { Enabled = true });
        fx.SetCapturing(true);
        fx.SetCapturing(false);
        Assertions.Check(host.On, "an enabled effect keeps them on after a still");
    }
}
