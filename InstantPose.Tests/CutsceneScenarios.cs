using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Tests.Support;
using InstantPose.Windows;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// The .xcp cutscene camera (P5.6): the reader on synthetic files (every keyframe read, the last one too; a short, cut, long, foreign, empty or
/// broken file refused with its reason; the file closed), the sampler (keyframe times exact, the blend between them, slerp the short way, the
/// loop's wrap, scale, offset and base, the view matrix against Brio's own formula, which way a keyframe's rotation faces), the player on the
/// fake game of <see cref="CameraScenarios"/> (the scene view hook on only while it plays, the zoom written and put back on stop, the end shown
/// then stopped, the loop, pause and seek, GPose end leaving the zoom to the baseline's restore, the camera list refused while it plays, a camera
/// that changed ending it) and the cutscene's hotkeys.
/// </summary>
internal static class CutsceneScenarios
{
    public static void Run()
    {
        Scenarios.Run(ReaderReadsEveryKeyframe);
        Scenarios.Run(ReaderRefuses);
        Scenarios.Run(ReaderClosesFile);
        Scenarios.Run(SamplerKeyframesExact);
        Scenarios.Run(SamplerBlends);
        Scenarios.Run(SlerpShortWay);
        Scenarios.Run(LoopWraps);
        Scenarios.Run(PlaceMaths);
        Scenarios.Run(MatchesBrioMatrix);
        Scenarios.Run(RotationIsTheCamera);
        Scenarios.Run(PlayDrivesTheView);
        Scenarios.Run(StopRestores);
        Scenarios.Run(EndShowsLastThenStops);
        Scenarios.Run(LoopKeepsPlaying);
        Scenarios.Run(PauseAndSeek);
        Scenarios.Run(GPoseEndRestores);
        Scenarios.Run(PlayRefusals);
        Scenarios.Run(CameraChangedEnds);
        Scenarios.Run(InvalidViewEnds);
        Scenarios.Run(FoVOff);
        Scenarios.Run(KeyBindings);
    }

    private const float Tolerance = 1e-5f;
    private const double Frame = 1 / CutsceneMaths.FrameRate;

    /// <summary>The hooks as the control drives them: the scene view hook on while the plan needs it, and what a cutscene's refusal would be.</summary>
    private sealed class FakeHooks : ICameraSwitches
    {
        public CameraPlan Plan = CameraPlan.None;
        public bool SceneViewOn;
        public string? Blocked;

        public void Apply(CameraPlan plan)
        {
            Plan = plan;
            SceneViewOn = plan.NeedsSceneView;
        }

        public string? CutsceneProblem => Blocked;
    }

    private static (FakeGame Game, CameraBaseline Baseline, FakeHooks Hooks, CameraControl Control, CutscenePlayer Player) Fixture(int keys = 4)
    {
        var game = new FakeGame();
        var baseline = new CameraBaseline(game);
        baseline.Take();
        var hooks = new FakeHooks();
        var control = new CameraControl(game, baseline, hooks);
        var player = new CutscenePlayer(control);
        player.Load(Path(keys), "test.xcp");
        return (game, baseline, hooks, control, player);
    }

    private static readonly CutsceneBase Origin = new(new Vector3(10, 0, 5), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2));

    /// <summary>Synthetic keyframes: each moved, turned about Y and widened a little from the one before.</summary>
    private static CutsceneKey[] Keys(int count) => [.. Enumerable.Range(0, count).Select(i =>
        new CutsceneKey(new Vector3(0.01f * i, 1 + 0.002f * i, 0.25f - 0.003f * i), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.05f * i), 0.6f + 0.01f * i))];

    private static CutscenePath Path(int count) => XcpReader.Read(Xcp(Keys(count))).Path!;

    /// <summary>An .xcp's bytes: the magic, the count (the keyframes' own unless given) and one record per keyframe, written as given.</summary>
    private static byte[] Xcp(IReadOnlyList<CutsceneKey> keys, uint? count = null, string magic = XcpReader.Magic)
    {
        var bytes = new byte[XcpReader.HeaderSize + XcpReader.RecordSize * keys.Count];
        Encoding.ASCII.GetBytes(magic).AsSpan(0, 4).CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), count ?? (uint)keys.Count);
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            float[] fields = [key.Position.X, key.Position.Y, key.Position.Z, key.Rotation.X, key.Rotation.Y, key.Rotation.Z, key.Rotation.W, key.FoV];
            for (var field = 0; field < fields.Length; field++)
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(XcpReader.HeaderSize + XcpReader.RecordSize * i + 4 * field), fields[field]);
        }
        return bytes;
    }

    private static bool Near(float a, float b, float tolerance = Tolerance) => MathF.Abs(a - b) < tolerance;

    private static bool Near(Vector3 a, Vector3 b, float tolerance = Tolerance) => Vector3.Distance(a, b) < tolerance;

    /// <summary>Two turns the same (either sign of the quaternion).</summary>
    private static bool Same(Quaternion a, Quaternion b, float tolerance = Tolerance) => 1 - MathF.Abs(Quaternion.Dot(a, b)) < tolerance;

    private static bool Near(Matrix4x4 a, Matrix4x4 b, float tolerance = Tolerance)
    {
        var difference = a - b;
        float[] cells = [difference.M11, difference.M12, difference.M13, difference.M14, difference.M21, difference.M22, difference.M23, difference.M24,
            difference.M31, difference.M32, difference.M33, difference.M34, difference.M41, difference.M42, difference.M43, difference.M44];
        return cells.All(cell => MathF.Abs(cell) < tolerance);
    }

    /// <summary>Where a view matrix puts the eye, and the way it looks (System.Numerics' row vectors: the third column is the eye's back).</summary>
    private static (Vector3 Eye, Vector3 Forward) Eye(Matrix4x4 view)
    {
        Matrix4x4.Invert(view, out var inverse);
        return (inverse.Translation, Vector3.Normalize(-new Vector3(view.M13, view.M23, view.M33)));
    }

    static void ReaderReadsEveryKeyframe()
    {
        var keys = Keys(460);
        var (path, problem) = XcpReader.Read(Xcp(keys));
        Assertions.Check(problem == null && path != null && path.Keys.Count == 460, "reader: a header of 460 gives 460 keyframes (Brio's reader gives 459)");
        Assertions.Check(path!.Keys[0].Position == keys[0].Position && path.Keys[0].FoV == keys[0].FoV && Same(path.Keys[0].Rotation, keys[0].Rotation),
            "reader: the first keyframe as written");
        Assertions.Check(path.Keys[459].Position == keys[459].Position && path.Keys[459].FoV == keys[459].FoV && Same(path.Keys[459].Rotation, keys[459].Rotation),
            "reader: the last keyframe as written");
        Assertions.Check(Near((float)path.Duration, 459 / 30f), "reader: the duration is 459 thirtieths of a second");
        var (one, oneProblem) = XcpReader.Read(Xcp(Keys(1)));
        Assertions.Check(oneProblem == null && one!.Keys.Count == 1 && one.Duration == 0, "reader: one keyframe reads, with no duration");
        var (scaled, _) = XcpReader.Read(Xcp([new CutsceneKey(Vector3.Zero, new Quaternion(0, 0, 0, 2), 0.7f)]));
        Assertions.Check(scaled!.Keys[0].Rotation == Quaternion.Identity, "reader: a rotation is normalised");
    }

    static void ReaderRefuses()
    {
        var good = Xcp(Keys(3));
        void Refused(byte[] bytes, string word, string name)
        {
            var (path, problem) = XcpReader.Read(bytes);
            Assertions.Check(path == null && problem != null && problem.Contains(word, StringComparison.OrdinalIgnoreCase), $"reader refuses {name}: {problem}");
        }
        Refused(good[..5], "too short", "a file shorter than the header");
        Refused(Xcp(Keys(3), magic: "XCP2"), "isn't an XAT", "another magic");
        Refused(Xcp([], count: 0), "no keyframes", "a count of 0");
        Refused(good[..^1], "incomplete", "a file a byte short");
        Refused(good[..^XcpReader.RecordSize], "incomplete", "a file a whole keyframe short (Brio would read it)");
        Refused(Xcp(Keys(3), count: uint.MaxValue), "incomplete", "a count far past the file");
        Refused([.. good, 0], "longer", "a file with a byte more than its header says");
        Refused(Xcp([new CutsceneKey(new Vector3(float.NaN, 0, 0), Quaternion.Identity, 0.7f)]), "invalid value", "a position that isn't a number");
        Refused(Xcp([new CutsceneKey(Vector3.Zero, Quaternion.Identity, float.PositiveInfinity)]), "invalid value", "an infinite FoV");
        Refused(Xcp([new CutsceneKey(Vector3.Zero, new Quaternion(0, 0, 0, 0), 0.7f)]), "length 0", "a rotation of length 0");
        Refused(Xcp([new CutsceneKey(Vector3.Zero, new Quaternion(1e30f, 0, 0, 1), 0.7f)]), "invalid value", "a rotation too large to normalise");
    }

    static void ReaderClosesFile()
    {
        var file = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"InstantPose-{Guid.NewGuid():N}.xcp");
        File.WriteAllBytes(file, Xcp(Keys(5)));
        var (path, problem) = XcpReader.ReadFile(file);
        Assertions.Check(problem == null && path!.Keys.Count == 5, "file: read whole");
        // Opened for writing with no sharing: fails while any stream is still open on it.
        var closed = true;
        try
        {
            using var check = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            closed = false;
        }
        Assertions.Check(closed, "file: closed after the read");
        File.Delete(file);
        var (missing, why) = XcpReader.ReadFile(file);
        Assertions.Check(missing == null && why != null && why.Contains("Couldn't read the file"), $"file: a missing file refused: {why}");
    }

    static void SamplerKeyframesExact()
    {
        var path = Path(6);
        Assertions.Check(CutsceneMaths.Sample(path, 0) == path.Keys[0], "sample: time 0 is the first keyframe exactly");
        Assertions.Check(CutsceneMaths.Sample(path, path.Duration) == path.Keys[5], "sample: the duration is the last keyframe exactly");
        Assertions.Check(Enumerable.Range(0, 6).All(i => CutsceneMaths.Sample(path, i * Frame) == path.Keys[i]), "sample: each keyframe's own time gives it exactly");
        Assertions.Check(CutsceneMaths.Sample(path, path.Duration + 3) == path.Keys[5] && CutsceneMaths.Sample(path, -1) == path.Keys[0],
            "sample: past the ends, the ends");
        Assertions.Check(CutsceneMaths.Frame(path, 2.5 * Frame) is (2, var blend) && Near(blend, 0.5f), "frame: halfway between keyframes 2 and 3");
    }

    static void SamplerBlends()
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var path = new CutscenePath([new CutsceneKey(Vector3.Zero, Quaternion.Identity, 0.5f), new CutsceneKey(new Vector3(2, 4, 6), turn, 0.9f)]);
        var half = CutsceneMaths.Sample(path, 0.5 * Frame);
        Assertions.Check(Near(half.Position, new Vector3(1, 2, 3)), "blend: the position halfway");
        Assertions.Check(Near(half.FoV, 0.7f), "blend: the FoV halfway");
        Assertions.Check(Same(half.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4)), "blend: the rotation halfway by slerp (45 degrees)");
        var quarter = CutsceneMaths.Sample(path, 0.25 * Frame);
        Assertions.Check(Same(quarter.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 8)), "blend: a quarter of the way turns a quarter (slerp, not a straight blend)");
    }

    static void SlerpShortWay()
    {
        var twenty = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 20 * MathF.PI / 180);
        // The same turn with the other sign: a straight blend of the numbers would swing the long way round.
        var flipped = new Quaternion(-twenty.X, -twenty.Y, -twenty.Z, -twenty.W);
        var path = new CutscenePath([new CutsceneKey(Vector3.Zero, Quaternion.Identity, 0.7f), new CutsceneKey(Vector3.Zero, flipped, 0.7f)]);
        var half = CutsceneMaths.Sample(path, 0.5 * Frame);
        Assertions.Check(Same(half.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 10 * MathF.PI / 180)), "slerp: a sign flip between keyframes turns 10 degrees, not 170");
        Assertions.Check(Near(half.Rotation.Length(), 1), "slerp: the blend is a unit turn");
    }

    static void LoopWraps()
    {
        Assertions.Check(Math.Abs(CutsceneMaths.Wrap(1.1, 1, true) - 0.1) < 1e-9, "wrap: past the end comes round from the start");
        Assertions.Check(Math.Abs(CutsceneMaths.Wrap(2.25, 1, true) - 0.25) < 1e-9, "wrap: two rounds on");
        Assertions.Check(Math.Abs(CutsceneMaths.Wrap(-0.25, 1, true) - 0.75) < 1e-9, "wrap: before the start comes round from the end");
        Assertions.Check(CutsceneMaths.Wrap(1.1, 1, false) == 1 && CutsceneMaths.Wrap(-1, 1, false) == 0, "wrap: without loop, held at the ends");
        Assertions.Check(CutsceneMaths.Wrap(5, 0, true) == 0 && CutsceneMaths.Wrap(double.NaN, 1, true) == 0, "wrap: no duration or no number gives 0");
    }

    static void PlaceMaths()
    {
        var key = new CutsceneKey(new Vector3(0, 0, 1), Quaternion.Identity, 0.7f);
        var settings = CutsceneSettings.Default with { Scale = new Vector3(2), Offset = new Vector3(0, 0.5f, 0) };
        var (position, rotation) = CutsceneMaths.Place(key, settings, Origin);
        // Scaled to (0, 0, 2), offset to (0, 0.5, 2), turned a quarter about Y to (2, 0.5, 0), moved by (10, 0, 5).
        Assertions.Check(Near(position, new Vector3(12, 0.5f, 5)), $"place: scale, then offset, then the base's turn and position ({position})");
        Assertions.Check(Same(rotation, Origin.Rotation), "place: the turn is the base's after the keyframe's");
        var (eye, forward) = Eye(CutsceneMaths.View(position, rotation));
        Assertions.Check(Near(eye, position, 1e-4f), "view: its eye is the camera's position");
        Assertions.Check(Near(forward, new Vector3(-1, 0, 0), 1e-4f), $"view: it looks along the base-turned -Z ({forward})");
        var scaledOnly = CutsceneMaths.Place(key, CutsceneSettings.Default with { Scale = new Vector3(1, 1, 3) }, new CutsceneBase(Vector3.Zero, Quaternion.Identity));
        Assertions.Check(Near(scaledOnly.Position, new Vector3(0, 0, 3)), "place: the scale is per axis");
        Assertions.Check(Near(CutsceneMaths.Zoom(0.6911f, 0.78f), -0.0889f), "zoom: the keyframe's FoV less the camera's own");
    }

    /// <summary>Brio's <c>CameraExtensions.RotatePosition</c>, as written.</summary>
    private static Vector3 BrioRotate(Quaternion left, Vector3 right)
    {
        float num = left.X * 2f, num2 = left.Y * 2f, num3 = left.Z * 2f;
        float num4 = left.X * num, num5 = left.Y * num2, num6 = left.Z * num3;
        float num7 = left.X * num2, num8 = left.X * num3, num9 = left.Y * num3;
        float num10 = left.W * num, num11 = left.W * num2, num12 = left.W * num3;
        return new Vector3(
            (1f - (num5 + num6)) * right.X + (num7 - num12) * right.Y + (num8 + num11) * right.Z,
            (num7 + num12) * right.X + (1f - (num4 + num6)) * right.Y + (num9 - num10) * right.Z,
            (num8 - num11) * right.X + (num9 + num10) * right.Y + (1f - (num4 + num5)) * right.Z);
    }

    static void MatchesBrioMatrix()
    {
        var key = new CutsceneKey(new Vector3(0.18f, 0.64f, 0.19f), Quaternion.Normalize(new Quaternion(-0.0351f, 0.712f, 0.0357f, 0.7004f)), 0.6911f);
        var origin = new CutsceneBase(new Vector3(-31.5f, 2.25f, 104.75f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 2.1f));
        var settings = CutsceneSettings.Default with { Scale = new Vector3(1.1f, 0.95f, 1.1f), Offset = new Vector3(0.05f, -0.1f, 0.2f) };
        // Brio's CutsceneManager.UpdateCamera, lines 234 to 249.
        var adjusted = key.Position * settings.Scale + settings.Offset;
        var rotatedLocal = BrioRotate(origin.Rotation, adjusted);
        Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(origin.Rotation * key.Rotation), out var inverted);
        var brio = Matrix4x4.CreateTranslation(-origin.Position) * (Matrix4x4.CreateTranslation(-rotatedLocal) * inverted);
        Assertions.Check(Near(CutsceneMaths.View(key, settings, origin), brio, 5e-4f), "view: Brio's matrix for the same keyframe, base and settings");
    }

    static void RotationIsTheCamera()
    {
        var origin = new CutsceneBase(Vector3.Zero, Quaternion.Identity);
        // As the sample's keyframe 229: no turn, a quarter metre in front of the actor (who faces +Z) at head height.
        var front = CutsceneMaths.View(new CutsceneKey(new Vector3(0, 1.2f, 0.25f), Quaternion.Identity, 0.7f), CutsceneSettings.Default, origin);
        Assertions.Check(Near(Eye(front).Forward, new Vector3(0, 0, -1), 1e-4f), "rotation: no turn looks along -Z, back at the actor");
        var side = CutsceneMaths.View(new CutsceneKey(new Vector3(0.2f, 0.6f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), 0.7f),
            CutsceneSettings.Default, origin);
        // The camera's own turn: a quarter about Y turns -Z to -X, so a camera at +X looks back at the actor.
        Assertions.Check(Near(Eye(side).Forward, new Vector3(-1, 0, 0), 1e-4f), $"rotation: the keyframe's turn is the camera's, not the view's ({Eye(side).Forward})");
    }

    static void PlayDrivesTheView()
    {
        var (game, baseline, hooks, control, player) = Fixture();
        var list = new CameraList(control);
        Assertions.Check(!hooks.SceneViewOn, "play: the scene view hook is off before");
        Assertions.Check(player.Play(Origin) == null && player.State == CutsceneState.Playing, "play: starts");
        Assertions.Check(hooks.SceneViewOn && hooks.Plan.Cutscene == player.View && control.Cutscene == player.View, "play: the scene view hook is on, with the cutscene's view");
        var path = player.Path!;
        Assertions.Check(player.View!.Frame is { } first && first.Time == 0 && Near(first.View, CutsceneMaths.View(path.Keys[0], player.Settings, Origin)),
            "play: the first keyframe's view is handed over at once");
        var expected = CutsceneMaths.Zoom(path.Keys[0].FoV, Found.FoV);
        Assertions.Check(Near(game.Cameras[GPoseCamera].Zoom, expected) && (baseline.Touched & CameraFields.Zoom) != 0,
            "play: the zoom is the keyframe's FoV less the camera's, touched first");
        player.Tick(Frame);
        Assertions.Check(player.Frame is (1, 0) && Near(player.View.Frame!.View, CutsceneMaths.View(path.Keys[1], player.Settings, Origin)), "tick: a frame on, the next keyframe");
        Assertions.Check(Near(game.Cameras[GPoseCamera].Zoom, CutsceneMaths.Zoom(path.Keys[1].FoV, Found.FoV)), "tick: the zoom follows the keyframes");
        Assertions.Check(control.Problem == CameraControl.CutscenePlaying, "play: the camera says why it can't be set");
        Assertions.Check(list.Create() == CameraControl.CutscenePlaying && list.Cameras.Count == 1, "play: no camera is made from the cutscene's view");
        Assertions.Check(control.SetZoom(0.3f) == CameraControl.CutscenePlaying, "play: a property is refused");
        Assertions.Check(game.SceneWrites.Count == 0, "play: the scene camera's position and look-at are left alone");
    }

    static void StopRestores()
    {
        var (game, baseline, hooks, control, player) = Fixture();
        control.SetZoom(0.1f);
        player.Play(Origin);
        player.Tick(Frame);
        Assertions.Check(!Near(game.Cameras[GPoseCamera].Zoom, 0.1f), "stop: the zoom moved while playing");
        player.Stop();
        Assertions.Check(Near(game.Cameras[GPoseCamera].Zoom, 0.1f), "stop: the camera's own zoom back, not the baseline's");
        Assertions.Check(!hooks.SceneViewOn && control.Cutscene == null && control.Problem == null, "stop: the hook off, the camera free again");
        Assertions.Check(player.State == CutsceneState.Stopped && player.Time == 0 && player.View == null, "stop: stopped at 0");

        var (game2, baseline2, _, _, player2) = Fixture();
        player2.Play(Origin);
        player2.Tick(Frame);
        player2.Stop();
        Assertions.Check(game2.Cameras[GPoseCamera].Zoom == Found.Zoom && (baseline2.Touched & CameraFields.Zoom) == 0,
            "stop: an untouched zoom back as the baseline's, untouched again");
        Assertions.Check(player2.Play(Origin) == null && player2.Time == 0, "stop: plays again from the start");
    }

    static void EndShowsLastThenStops()
    {
        var (game, _, hooks, _, player) = Fixture(keys: 4);
        var path = player.Path!;
        player.Play(Origin);
        player.Tick(0.5 * Frame);
        Assertions.Check(player.Frame is (0, var blend) && Near(blend, 0.5f), "end: halfway into the first keyframe");
        player.Tick(10);
        Assertions.Check(player.State == CutsceneState.Playing && player.View!.Frame is { } last && last.Time == path.Duration &&
                         Near(last.View, CutsceneMaths.View(path.Keys[3], player.Settings, Origin)), "end: the tick past the end shows the last keyframe itself");
        Assertions.Check(hooks.SceneViewOn, "end: the hook still on for that frame");
        player.Tick(Frame);
        Assertions.Check(player.State == CutsceneState.Stopped && player.Note == CutscenePlayer.Ended && !hooks.SceneViewOn, "end: the next tick stops");
        Assertions.Check(game.Cameras[GPoseCamera].Zoom == Found.Zoom, "end: the zoom back");
    }

    static void LoopKeepsPlaying()
    {
        var (_, _, hooks, _, player) = Fixture(keys: 4);
        player.SetSettings(player.Settings with { Loop = true });
        player.Play(Origin);
        var duration = player.Path!.Duration;
        player.Tick(duration + 0.5 * Frame);
        Assertions.Check(player.State == CutsceneState.Playing && Math.Abs(player.Time - 0.5 * Frame) < 1e-9, "loop: past the end comes round, still playing");
        Assertions.Check(player.View!.Frame!.Time == player.Time, "loop: the frame shown is the wrapped time's, not the game's camera");
        for (var i = 0; i < 20; i++)
            player.Tick(Frame);
        Assertions.Check(player.State == CutsceneState.Playing && hooks.SceneViewOn && player.Time < duration, "loop: many rounds on, still playing inside the path");
    }

    static void PauseAndSeek()
    {
        var (_, _, hooks, _, player) = Fixture(keys: 6);
        Assertions.Check(player.Pause() == CutscenePlayer.NotPlaying, "pause: nothing to pause while stopped");
        Assertions.Check(player.Seek(2 * Frame, Origin) == null && player.State == CutsceneState.Paused && player.Frame is (2, 0) && hooks.SceneViewOn,
            "seek: from stopped, held still at that time, the camera driven");
        player.Tick(1);
        Assertions.Check(player.Frame is (2, 0), "pause: the time holds over ticks");
        Assertions.Check(player.Play(null) == null && player.State == CutsceneState.Playing, "play: goes on from the pause with the base kept");
        player.Tick(Frame);
        Assertions.Check(player.Frame is (3, 0), "play: from where it was held");
        player.Pause();
        Assertions.Check(player.Seek(1000, null) == null && player.Time == player.Path!.Duration, "seek: held inside the path");
        player.Tick(1);
        Assertions.Check(player.State == CutsceneState.Paused, "seek: paused at the end, it doesn't end");
        Assertions.Check(player.Seek(double.NaN, null) == CameraControl.NotFinite, "seek: a time that isn't a number refused");
    }

    static void GPoseEndRestores()
    {
        var (game, baseline, hooks, control, player) = Fixture();
        var list = new CameraList(control);
        control.SetDistance(9);
        player.Play(Origin);
        player.Tick(Frame);
        var writes = game.Writes.Count;
        // PoseSession's order when GPose ends.
        player.Abort("GPose ended");
        list.Clear();
        control.Clear();
        Assertions.Check(game.Writes.Count == writes, "GPose end: the cutscene ends with no write");
        Assertions.Check(!hooks.SceneViewOn && player.State == CutsceneState.Stopped && player.Note == "Stopped: GPose ended.", "GPose end: the hook off, stopped");
        baseline.Restore("GPose ended");
        Assertions.Check(game.Cameras[GPoseCamera] == Found, "GPose end: the restore puts the zoom and the rest back");
    }

    static void PlayRefusals()
    {
        var game = new FakeGame();
        var baseline = new CameraBaseline(game);
        var hooks = new FakeHooks();
        var control = new CameraControl(game, baseline, hooks);
        var player = new CutscenePlayer(control);
        Assertions.Check(player.Play(Origin) == CutscenePlayer.NoFile && player.Seek(0, Origin) == CutscenePlayer.NoFile, "refuse: no file");
        player.Load(Path(3), "test.xcp");
        Assertions.Check(player.Play(null) == CutscenePlayer.NoBase, "refuse: no base actor");
        Assertions.Check(player.Play(Origin) == CameraControl.NoBaseline && !hooks.SceneViewOn, "refuse: before the baseline");
        baseline.Take();
        Assertions.Check(player.Play(new CutsceneBase(new Vector3(float.NaN), Quaternion.Identity)) == CameraControl.NotFinite, "refuse: a base that isn't finite");
        Assertions.Check(player.SetSettings(player.Settings with { Scale = new Vector3(float.PositiveInfinity) }) == CameraControl.NotFinite, "refuse: a scale that isn't finite");
        hooks.Blocked = "no hook";
        Assertions.Check(player.Play(Origin) == "no hook" && !hooks.SceneViewOn && player.State == CutsceneState.Stopped, "refuse: the hooks can't play one");
        hooks.Blocked = null;
        var view = control.View!.Value;
        Assertions.Check(control.Fly(new CameraSetup(), view, new FreeState(new FreePose(Vector3.Zero, 0, 0), 1, false, true)) == null, "refuse: a free camera flies");
        Assertions.Check(player.Play(Origin) == CameraControl.CutsceneForFree && player.State == CutsceneState.Stopped, "refuse: not over a free camera");
        control.ToDefault();
        game.ActiveCamera = OtherCamera;
        Assertions.Check(player.Play(Origin) == CameraControl.OtherCamera, "refuse: another camera active");
        game.ActiveCamera = GPoseCamera;
        Assertions.Check(player.Play(Origin) == null && control.StartCutscene(new CutsceneView()) == CameraControl.CutscenePlaying, "refuse: one cutscene at a time");
    }

    static void CameraChangedEnds()
    {
        var (game, _, hooks, _, player) = Fixture();
        player.Play(Origin);
        game.ActiveCamera = OtherCamera;
        player.Tick(Frame);
        Assertions.Check(player.State == CutsceneState.Stopped && player.Note == CameraControl.OtherCamera && !hooks.SceneViewOn, "changed: another camera ends it");
        Assertions.Check(game.Writes.All(write => write.Camera == GPoseCamera), "changed: nothing written to the other camera");
    }

    /// <summary>Finite values that overflow once turned or scaled: the frame is never handed over, playback ends and the FoV goes back.</summary>
    static void InvalidViewEnds()
    {
        var (game, baseline, hooks, control, player) = Fixture();
        var far = XcpReader.Read(Xcp([Keys(1)[0], new CutsceneKey(new Vector3(3e38f), Quaternion.Identity, 0.9f)])).Path!;
        player.Load(far, "far.xcp");
        var turned = new CutsceneBase(new Vector3(10, 0, 5), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4));
        Assertions.Check(player.Play(turned) == null && !Near(game.Cameras[GPoseCamera].Zoom, Found.Zoom), "invalid view: the keyframe before it plays, its FoV on");
        var view = player.View!;
        var shown = view.Frame;
        player.Tick(Frame);
        Assertions.Check(view.Frame == shown, "invalid view: never handed to the hook");
        Assertions.Check(player.State == CutsceneState.Stopped && player.Note == CutscenePlayer.InvalidView && !hooks.SceneViewOn && control.Cutscene == null,
            $"invalid view: playback ends, saying why ({player.State}, {player.Note})");
        Assertions.Check(game.Cameras[GPoseCamera].Zoom == Found.Zoom && (baseline.Touched & CameraFields.Zoom) == 0, "invalid view: the FoV offset back as playback found it");
        Assertions.Check(player.Seek(Frame, turned) == CutscenePlayer.InvalidView && player.State == CutsceneState.Stopped && !hooks.SceneViewOn, "invalid view: a seek there from stopped is refused");

        var (_, _, hooks2, _, scaled) = Fixture();
        scaled.Play(Origin);
        scaled.SetSettings(scaled.Settings with { Scale = new Vector3(float.MaxValue), Offset = new Vector3(float.MaxValue) });
        scaled.Tick(Frame);
        Assertions.Check(scaled.State == CutsceneState.Stopped && scaled.Note == CutscenePlayer.InvalidView && !hooks2.SceneViewOn, "invalid view: a scale and offset that overflow end it too");
    }

    static void FoVOff()
    {
        var (game, baseline, _, _, player) = Fixture();
        player.SetSettings(player.Settings with { FoV = false });
        player.Play(Origin);
        player.Tick(Frame);
        Assertions.Check(game.Writes.Count == 0 && (baseline.Touched & CameraFields.Zoom) == 0, "FoV off: the zoom never written");
        player.SetSettings(player.Settings with { FoV = true });
        player.Tick(Frame);
        Assertions.Check(game.Cameras[GPoseCamera].Zoom != Found.Zoom, "FoV on again: the zoom follows");
        player.SetSettings(player.Settings with { FoV = false });
        player.Tick(Frame);
        Assertions.Check(game.Cameras[GPoseCamera].Zoom == Found.Zoom && player.State == CutsceneState.Playing, "FoV off mid-play: the zoom back, still playing");
    }

    static void KeyBindings()
    {
        var table = new Dictionary<HotkeyAction, HotkeyBinding>(Hotkeys.Defaults);
        Assertions.Check(Hotkeys.Of(table, HotkeyAction.CutsceneStop) == new HotkeyBinding(Hotkeys.B, Shift: true), "keys: stop is Shift+B, as Brio's");
        Assertions.Check(!Hotkeys.Of(table, HotkeyAction.CutscenePlayStop).IsBound, "keys: play or stop is unbound by default");
        Assertions.Check(Hotkeys.Cutscene.SequenceEqual([HotkeyAction.CutscenePlayStop, HotkeyAction.CutsceneStop]) && !Hotkeys.Pressing.Any(Hotkeys.IsCutscene) &&
                         !Hotkeys.Flight.Any(Hotkeys.IsCutscene), "keys: the cutscene's are apart from the window's and the free camera's");
        Assertions.Check(Hotkeys.Match(table, Hotkeys.B, false, true, false) == null, "keys: the window's own key handling never runs them");
        var stop = Hotkeys.Of(table, HotkeyAction.CutsceneStop);
        bool Down(int key, params int[] held) => held.Contains(key);
        Assertions.Check(Hotkeys.Pressed(stop, false, key => Down(key, Hotkeys.B, Hotkeys.ShiftKey)), "keys: Shift+B pressed");
        Assertions.Check(!Hotkeys.Pressed(stop, true, key => Down(key, Hotkeys.B, Hotkeys.ShiftKey)), "keys: held from the tick before isn't a new press");
        Assertions.Check(!Hotkeys.Pressed(stop, false, key => Down(key, Hotkeys.B)), "keys: B without Shift is the game's");
        Assertions.Check(!Hotkeys.Pressed(stop, false, key => Down(key, Hotkeys.B, Hotkeys.ShiftKey, Hotkeys.ControlKey)), "keys: Ctrl+Shift+B isn't it");
        table[HotkeyAction.CutscenePlayStop] = new HotkeyBinding(Hotkeys.Z, Ctrl: true);
        Assertions.Check(Hotkeys.Conflicts(table).Contains((HotkeyAction.Undo, HotkeyAction.CutscenePlayStop)), "keys: a cutscene key on Undo's is a shared key");
        Assertions.Check(Hotkeys.Name(HotkeyAction.CutsceneStop) == "Cutscene: stop", "keys: named");
    }
}
