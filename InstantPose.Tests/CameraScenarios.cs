using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The game camera's baseline (<see cref="CameraBaseline"/>) on a fake game: taken from the active camera, kept once taken, none without a
/// camera; a restore that puts back only the touched fields and leaves the game's own changes, writes nothing when nothing was touched, nothing
/// when the active camera is another one, and nothing twice; the unload path; a touch refused without a baseline or on another camera; a write
/// that throws.
/// </summary>
internal static class CameraScenarios
{
    public static void Run()
    {
        Scenarios.Run(TakeReadsActive);
        Scenarios.Run(TakeNeedsCamera);
        Scenarios.Run(RestoresOnlyTouched);
        Scenarios.Run(UntouchedWritesNothing);
        Scenarios.Run(OtherCameraWritesNothing);
        Scenarios.Run(NotTwice);
        Scenarios.Run(UnloadPath);
        Scenarios.Run(TouchRefused);
        Scenarios.Run(WriteThrows);
    }

    internal const nint GPoseCamera = 0x5000;
    internal const nint OtherCamera = 0x6000;

    internal static readonly CameraValues Found = new(6, 6, 1.5f, 20, 0.78f, 0.5f, -0.2f, -1.4835f, 0.7854f, 0, new Vector2(0, 0), 0, new Vector2(20, 20));

    /// <summary>A game with cameras by address, the active one, and every write it was asked for.</summary>
    internal sealed class FakeGame : ICameraGame
    {
        public readonly Dictionary<nint, CameraValues> Cameras = new() { [GPoseCamera] = Found, [OtherCamera] = Found with { Distance = 3 } };
        public readonly List<(nint Camera, CameraFields Fields)> Writes = [];
        public nint ActiveCamera { get; set; } = GPoseCamera;
        public bool ThrowWrite;

        public CameraValues? Read(nint camera) => Cameras.TryGetValue(camera, out var values) ? values : null;

        public void Write(nint camera, CameraValues values, CameraFields fields)
        {
            Writes.Add((camera, fields));
            if (ThrowWrite)
                throw new InvalidOperationException("no camera");
            var now = Cameras[camera];
            Cameras[camera] = now with
            {
                Distance = (fields & CameraFields.Distance) != 0 ? values.Distance : now.Distance,
                InterpDistance = (fields & CameraFields.InterpDistance) != 0 ? values.InterpDistance : now.InterpDistance,
                MinDistance = (fields & CameraFields.MinDistance) != 0 ? values.MinDistance : now.MinDistance,
                MaxDistance = (fields & CameraFields.MaxDistance) != 0 ? values.MaxDistance : now.MaxDistance,
                FoV = (fields & CameraFields.FoV) != 0 ? values.FoV : now.FoV,
                DirH = (fields & CameraFields.DirH) != 0 ? values.DirH : now.DirH,
                DirV = (fields & CameraFields.DirV) != 0 ? values.DirV : now.DirV,
                DirVMin = (fields & CameraFields.DirVMin) != 0 ? values.DirVMin : now.DirVMin,
                DirVMax = (fields & CameraFields.DirVMax) != 0 ? values.DirVMax : now.DirVMax,
                Zoom = (fields & CameraFields.Zoom) != 0 ? values.Zoom : now.Zoom,
                Pan = (fields & CameraFields.Pan) != 0 ? values.Pan : now.Pan,
                Roll = (fields & CameraFields.Roll) != 0 ? values.Roll : now.Roll,
                Collide = (fields & CameraFields.Collide) != 0 ? values.Collide : now.Collide,
                IsOrtho = (fields & CameraFields.IsOrtho) != 0 ? values.IsOrtho : now.IsOrtho,
                OrthoHeight = (fields & CameraFields.OrthoHeight) != 0 ? values.OrthoHeight : now.OrthoHeight,
            };
        }

        /// <summary>A camera feature, or the game, changes the camera.</summary>
        public void Change(nint camera, Func<CameraValues, CameraValues> change) => Cameras[camera] = change(Cameras[camera]);

        /// <summary>Each camera's scene view (the game's own unless written), the scene writes, the zoom modes and the view matrices' eyes.</summary>
        public readonly Dictionary<nint, CameraScene> Scenes = new()
        {
            [GPoseCamera] = new CameraScene(new Vector3(0, 1.6f, -6), new Vector3(0, 1.6f, 0), Vector3.UnitY),
            [OtherCamera] = new CameraScene(new Vector3(5, 2, 5), new Vector3(0, 2, 0), Vector3.UnitY),
        };

        public readonly List<(nint Camera, CameraScene Scene)> SceneWrites = [];
        public readonly Dictionary<nint, int> ZoomModes = [];
        public readonly Dictionary<nint, Vector3> Eyes = [];

        public CameraScene? ReadScene(nint camera) => Scenes.TryGetValue(camera, out var scene) ? scene : null;

        public void WriteScene(nint camera, CameraScene scene)
        {
            SceneWrites.Add((camera, scene));
            Scenes[camera] = scene;
        }

        public int ZoomMode(nint camera) => ZoomModes.GetValueOrDefault(camera);

        /// <summary>The eye set for the camera, else its scene position (no roll, no offset: the matrix's eye is where the scene puts it).</summary>
        public Vector3? Eye(nint camera) => Eyes.TryGetValue(camera, out var eye) ? eye : Scenes.TryGetValue(camera, out var scene) ? scene.Position : null;
    }

    private static (FakeGame Game, CameraBaseline Baseline, List<string> Warnings) Fixture()
    {
        var game = new FakeGame();
        var warnings = new List<string>();
        return (game, new CameraBaseline(game, warnings.Add), warnings);
    }

    static void TakeReadsActive()
    {
        var (game, baseline, _) = Fixture();
        Assertions.Check(!baseline.Taken && baseline.Address == 0 && baseline.Values == null, "take: nothing before");
        Assertions.Check(baseline.Take() && baseline.Address == GPoseCamera && baseline.Values == Found && baseline.Touched == CameraFields.None,
            "take: the active camera's address and values, nothing touched");
        game.Change(GPoseCamera, values => values with { Distance = 9 });
        Assertions.Check(baseline.Take() && baseline.Values == Found, "take: a baseline taken is kept, not taken again");
        Assertions.Check(game.Writes.Count == 0, "take: nothing written");
    }

    static void TakeNeedsCamera()
    {
        var (game, baseline, _) = Fixture();
        game.ActiveCamera = 0;
        Assertions.Check(!baseline.Take() && !baseline.Taken, "take: no baseline without a camera");
        game.ActiveCamera = 0x7000;
        Assertions.Check(!baseline.Take() && !baseline.Taken, "take: no baseline from a camera that can't be read");
        Assertions.Check(baseline.Restore("GPose ended") == CameraFields.None && game.Writes.Count == 0, "take: a restore without a baseline writes nothing");
    }

    static void RestoresOnlyTouched()
    {
        var (game, baseline, _) = Fixture();
        baseline.Take();
        // A feature writes the distance and the roll; the user turns the camera and the game moves its collision.
        Assertions.Check(baseline.Touch(CameraFields.Distance | CameraFields.Roll), "restore: the touch is taken");
        game.Change(GPoseCamera, values => values with { Distance = 40, Roll = 0.3f, DirH = 2, Collide = new Vector2(5, 5) });
        var restored = baseline.Restore("GPose ended");
        Assertions.Check(restored == (CameraFields.Distance | CameraFields.Roll), "restore: the touched fields are named");
        Assertions.Check(game.Writes.Count == 1 && game.Writes[0] == (GPoseCamera, CameraFields.Distance | CameraFields.Roll), "restore: one write of the touched fields only");
        Assertions.Check(game.Cameras[GPoseCamera] is { Distance: 6, Roll: 0, DirH: 2 } after && after.Collide == new Vector2(5, 5),
            "restore: distance and roll back, the game's own turn and collision kept");
        Assertions.Check(game.Cameras[OtherCamera].Distance == 3, "restore: no other camera written");
        Assertions.Check(!baseline.Taken && baseline.Touched == CameraFields.None, "restore: the baseline is gone");
    }

    static void UntouchedWritesNothing()
    {
        var (game, baseline, _) = Fixture();
        baseline.Take();
        game.Change(GPoseCamera, values => values with { Distance = 12, DirV = 0.4f });
        Assertions.Check(baseline.Restore("GPose ended") == CameraFields.None && game.Writes.Count == 0, "untouched: GPose ends with no write");
        Assertions.Check(game.Cameras[GPoseCamera] is { Distance: 12, DirV: 0.4f }, "untouched: the camera as the game left it");
        Assertions.Check(!baseline.Taken, "untouched: the baseline is gone");
    }

    static void OtherCameraWritesNothing()
    {
        var (game, baseline, warnings) = Fixture();
        baseline.Take();
        baseline.Touch(CameraFields.Zoom | CameraFields.Pan);
        game.Change(GPoseCamera, values => values with { Zoom = 0.4f });
        game.ActiveCamera = OtherCamera;
        Assertions.Check(baseline.Restore("GPose ended") == CameraFields.None && game.Writes.Count == 0, "other camera: nothing written when the active camera is another");
        Assertions.Check(warnings.Count == 1 && warnings[0].Contains("camera changed"), "other camera: with a warning");
        Assertions.Check(!baseline.Taken, "other camera: the baseline is dropped");
        game.ActiveCamera = GPoseCamera;
        Assertions.Check(baseline.Restore("the plugin unloads") == CameraFields.None && game.Writes.Count == 0, "other camera: nor later, when it comes back");
        game.ActiveCamera = 0;
        baseline.Take();
        Assertions.Check(!baseline.Taken, "other camera: no camera, no baseline");
    }

    static void NotTwice()
    {
        var (game, baseline, _) = Fixture();
        baseline.Take();
        baseline.Touch(CameraFields.DirVMin | CameraFields.DirVMax);
        game.Change(GPoseCamera, values => values with { DirVMin = -1.5f, DirVMax = 1.5f });
        Assertions.Check(baseline.Restore("GPose ended") == (CameraFields.DirVMin | CameraFields.DirVMax), "twice: the first restore writes");
        game.Change(GPoseCamera, values => values with { DirVMin = -1, DirVMax = 1 });
        Assertions.Check(baseline.Restore("the plugin unloads") == CameraFields.None && game.Writes.Count == 1, "twice: the second writes nothing");
        Assertions.Check(game.Cameras[GPoseCamera] is { DirVMin: -1, DirVMax: 1 }, "twice: what came after is left");
    }

    static void UnloadPath()
    {
        var (game, baseline, _) = Fixture();
        // Loaded in GPose: the tick takes the baseline; a feature changes the FoV; the plugin unloads in GPose.
        baseline.Take();
        baseline.Touch(CameraFields.FoV | CameraFields.Collide);
        game.Change(GPoseCamera, values => values with { FoV = 1.2f, Collide = new Vector2(30, 30) });
        Assertions.Check(baseline.Restore("the plugin unloads") == (CameraFields.FoV | CameraFields.Collide), "unload: in GPose, the touched fields go back");
        Assertions.Check(game.Cameras[GPoseCamera] == Found, "unload: the camera as found");
        // Unloading outside GPose: the baseline went at GPose end, so nothing more.
        Assertions.Check(baseline.Restore("the plugin unloads") == CameraFields.None && game.Writes.Count == 1, "unload: outside GPose nothing is written");
        // The next GPose takes a new baseline, nothing touched from before.
        game.Change(GPoseCamera, values => values with { Distance = 8 });
        baseline.Take();
        Assertions.Check(baseline.Values is { Distance: 8 } && baseline.Touched == CameraFields.None, "unload: a new GPose takes the camera as it is then");
    }

    static void TouchRefused()
    {
        var (game, baseline, _) = Fixture();
        Assertions.Check(!baseline.Touch(CameraFields.Roll) && baseline.Touched == CameraFields.None, "touch: refused without a baseline");
        baseline.Take();
        game.ActiveCamera = OtherCamera;
        Assertions.Check(!baseline.Touch(CameraFields.Roll) && baseline.Touched == CameraFields.None, "touch: refused on another camera");
        game.ActiveCamera = GPoseCamera;
        Assertions.Check(baseline.Touch(CameraFields.Roll) && baseline.Touch(CameraFields.Pan) && baseline.Touched == (CameraFields.Roll | CameraFields.Pan),
            "touch: touches add up");
        Assertions.Check(baseline.Touch((CameraFields)(1 << 20)) && baseline.Touched == (CameraFields.Roll | CameraFields.Pan), "touch: an unknown bit is ignored");
    }

    static void WriteThrows()
    {
        var (game, baseline, warnings) = Fixture();
        baseline.Take();
        baseline.Touch(CameraFields.Distance);
        game.ThrowWrite = true;
        Assertions.Check(baseline.Restore("GPose ended") == CameraFields.None && warnings.Any(warning => warning.Contains("no camera")), "throws: reported, not thrown");
        Assertions.Check(!baseline.Taken, "throws: the baseline is gone");
    }
}
