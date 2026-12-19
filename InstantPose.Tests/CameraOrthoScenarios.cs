using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.CameraScenarios;

namespace InstantPose.Tests;

/// <summary>
/// The orthographic camera (P9.9, row 104) on the fake game of <see cref="CameraScenarios"/>: the starting height (2 × distance × tan(FoV/2),
/// the FoV with its offset, held inside 0.2 to 30 m); the update hook's write only for our camera while it is the active one, never ortho off;
/// on and off through the control, off putting back only what we wrote (another plugin's ortho handed back, not fought); camera switches,
/// the default camera, GPose end and unload putting the game's back; the free camera's and the cutscene's refusals; undo, redo and the resets;
/// the records and presets, older files reading as perspective; the gizmo's projection left alone in ortho and the perspective one unchanged.
/// </summary>
internal static class CameraOrthoScenarios
{
    public static void Run()
    {
        Scenarios.Run(StartHeight);
        Scenarios.Run(WriterOnlyOurs);
        Scenarios.Run(OnAndOff);
        Scenarios.Run(OtherPluginsOrtho);
        Scenarios.Run(Switches);
        Scenarios.Run(PutBackAtEnd);
        Scenarios.Run(Refusals);
        Scenarios.Run(UndoAndReset);
        Scenarios.Run(Records);
        Scenarios.Run(Gizmo);
    }

    private const float Tolerance = 1e-5f;

    private static bool Near(float a, float b) => MathF.Abs(a - b) < Tolerance;

    private sealed class FakeHooks : ICameraSwitches
    {
        public CameraPlan Plan = CameraPlan.None;
        public bool UpdateOn;

        public void Apply(CameraPlan plan)
        {
            Plan = plan;
            UpdateOn = plan.NeedsUpdate;
        }
    }

    private static (FakeGame Game, CameraBaseline Baseline, FakeHooks Hooks, CameraControl Control, CameraList List) Fixture(Func<CameraValues, CameraValues>? found = null)
    {
        var game = new FakeGame();
        if (found != null)
            game.Change(GPoseCamera, found);
        var baseline = new CameraBaseline(game);
        baseline.Take();
        var hooks = new FakeHooks();
        var control = new CameraControl(game, baseline, hooks);
        return (game, baseline, hooks, control, new CameraList(control));
    }

    /// <summary>One game update of <paramref name="caller"/>: the update hook's ortho write after it. Whether it wrote.</summary>
    private static bool Update(FakeGame game, FakeHooks hooks, nint caller = GPoseCamera) => CameraOrtho.After(hooks.Plan, game, caller);

    private static int OrthoWrites(FakeGame game) => game.Writes.Count(write => (write.Fields & CameraFields.Ortho) != 0);

    /// <summary>The plan's ortho comes with both fields touched in the baseline, so a restore puts them back.</summary>
    private static bool Covered(CameraBaseline baseline, FakeHooks hooks) => hooks.Plan.Ortho == null || (baseline.Touched & CameraFields.Ortho) == CameraFields.Ortho;

    static void StartHeight()
    {
        var expected = 2 * 6 * MathF.Tan(0.78f / 2);
        Assertions.Check(Near(CameraOrtho.Start(6, 0.78f), expected) && MathF.Abs(expected - 4.93f) < 0.01f, "start: 2 × distance × tan(FoV/2): 6 m at 0.78 rad shows 4.93 m");
        Assertions.Check(Near(CameraOrtho.Start(3, MathF.PI / 2), 6), "start: 3 m at 90 degrees shows 6 m");
        Assertions.Check(CameraOrtho.Start(100, 1.5f) == CameraOrtho.MaxHeight && CameraOrtho.Start(0.1f, 0.1f) == CameraOrtho.MinHeight, "start: held inside 0.2 to 30 m");
        var (game, _, _, control, _) = Fixture(values => values with { Zoom = 0.2f });
        Assertions.Check(control.SetOrtho(true) == null && Near(control.Setup.OrthoHeight, 2 * 6 * MathF.Tan((0.78f + 0.2f) / 2)) &&
                         game.Cameras[GPoseCamera] is { IsOrtho: true } now && now.OrthoHeight == control.Setup.OrthoHeight,
            "start: on without a height starts from the FoV the picture shows (the camera's plus its offset) at the distance, written at once");
    }

    static void WriterOnlyOurs()
    {
        var game = new FakeGame();
        var plan = new CameraPlan(GPoseCamera, Vector3.Zero, null, null, false, Ortho: 5);
        Assertions.Check(plan.NeedsUpdate && !(plan with { Ortho = null }).NeedsUpdate, "writer: an orthographic height alone turns the update hook on");
        Assertions.Check(CameraOrtho.After(plan, game, GPoseCamera) && game.Cameras[GPoseCamera] is { IsOrtho: true, OrthoHeight: 5 } &&
                         game.Writes.Count == 1 && game.Writes[0] == (GPoseCamera, CameraFields.Ortho),
            "writer: our camera while active: ortho on at the plan's height, only those two fields");
        Assertions.Check(!CameraOrtho.After(plan, game, GPoseCamera) && game.Writes.Count == 1, "writer: already so, nothing written again");
        game.Change(GPoseCamera, values => values with { OrthoHeight = 9 });
        Assertions.Check(CameraOrtho.After(plan, game, GPoseCamera) && game.Cameras[GPoseCamera].OrthoHeight == 5, "writer: a height changed under it is written back");
        var count = game.Writes.Count;
        Assertions.Check(!CameraOrtho.After(plan, game, OtherCamera) && !game.Cameras[OtherCamera].IsOrtho && game.Writes.Count == count,
            "writer: another camera sharing the update isn't touched");
        game.ActiveCamera = OtherCamera;
        game.Change(GPoseCamera, values => values with { IsOrtho = false });
        Assertions.Check(!CameraOrtho.After(plan, game, GPoseCamera) && game.Writes.Count == count, "writer: our camera while it isn't the active one isn't touched");
        game.ActiveCamera = GPoseCamera;
        Assertions.Check(!CameraOrtho.After(plan with { Ortho = null }, game, GPoseCamera) && game.Writes.Count == count, "writer: no height in the plan writes nothing, never ortho off");
        game.Change(GPoseCamera, values => values with { IsOrtho = true, OrthoHeight = 7 });
        Assertions.Check(!CameraOrtho.After(plan with { Ortho = null }, game, GPoseCamera) && game.Cameras[GPoseCamera] is { IsOrtho: true, OrthoHeight: 7 },
            "writer: nor off when the game is orthographic by someone else");
        Assertions.Check(!CameraOrtho.After(plan with { Camera = 0 }, game, GPoseCamera) && !CameraOrtho.After(CameraPlan.None, game, GPoseCamera) && game.Writes.Count == count,
            "writer: no camera in the plan, nothing");
    }

    static void OnAndOff()
    {
        var (game, baseline, hooks, control, _) = Fixture();
        Assertions.Check(control.SetOrtho(false) == null && game.Writes.Count == 0, "off: never turned on, nothing written");
        Assertions.Check(control.SetOrtho(true, 5) == null && control.Setup is { Ortho: true, OrthoHeight: 5 } && game.Cameras[GPoseCamera] is { IsOrtho: true, OrthoHeight: 5 },
            "on: written at once at the height given");
        Assertions.Check(hooks.Plan.Ortho == 5 && hooks.UpdateOn && Covered(baseline, hooks) && control.Changed(CameraProperty.Ortho),
            "on: the plan holds it, the update hook on, both fields touched first");
        Assertions.Check(!Update(game, hooks), "on: the update finds it so and writes nothing more");
        Assertions.Check(control.SetOrtho(true) == null && control.Setup.OrthoHeight == 5, "on: on again without a height keeps its own");
        Assertions.Check(control.SetOrtho(true, 50) == null && control.Setup.OrthoHeight == CameraOrtho.MaxHeight && game.Cameras[GPoseCamera].OrthoHeight == CameraOrtho.MaxHeight,
            "on: a height past the range is held at 30 m");
        Assertions.Check(control.SetOrtho(true, 0) == null && control.Setup.OrthoHeight == CameraOrtho.MinHeight, "on: and at 0.2 m");
        var writes = game.Writes.Count;
        Assertions.Check(control.SetOrtho(false) == null && control.Setup is { Ortho: false, OrthoHeight: 0 } && hooks.Plan.Ortho == null && !hooks.UpdateOn,
            "off: the plan lets it go, the hook off");
        Assertions.Check(game.Cameras[GPoseCamera] is { IsOrtho: false, OrthoHeight: 0 } && game.Writes.Count == writes + 1 && game.Writes[^1].Fields == CameraFields.Ortho &&
                         (baseline.Touched & CameraFields.Ortho) == 0, "off: the baseline's switch and height put back once, untouched again");
        Assertions.Check(!Update(game, hooks) && !game.Cameras[GPoseCamera].IsOrtho, "off: the update writes nothing");
        Assertions.Check(control.SetOrtho(false) == null && game.Writes.Count == writes + 1, "off: off again writes nothing");
    }

    static void OtherPluginsOrtho()
    {
        var (game, _, _, control, list) = Fixture(values => values with { IsOrtho = true, OrthoHeight = 7 });
        list.Create();
        var a = list.Current;
        list.Create();
        list.Select(a.Id);
        list.Select(0);
        Assertions.Check(OrthoWrites(game) == 0 && game.Cameras[GPoseCamera] is { IsOrtho: true, OrthoHeight: 7 },
            "another plugin's: switches between cameras that aren't ours in ortho never write it");
        list.Edit(camera => camera.SetOrtho(true, 3));
        Assertions.Check(game.Cameras[GPoseCamera] is { IsOrtho: true, OrthoHeight: 3 }, "another plugin's: ours takes over while on");
        list.Edit(camera => camera.SetOrtho(false));
        Assertions.Check(!control.Setup.Ortho && game.Cameras[GPoseCamera] is { IsOrtho: true, OrthoHeight: 7 },
            "another plugin's: ours turned off hands its switch and height back, not perspective");
    }

    static void Switches()
    {
        var (game, baseline, hooks, control, list) = Fixture();
        list.Edit(camera => camera.SetOrtho(true, 5));
        var a = list.Current;
        list.Create();
        var b = list.Current;
        Assertions.Check(b != a && !b.Setup.Ortho && !control.Setup.Ortho && hooks.Plan.Ortho == null && !game.Cameras[GPoseCamera].IsOrtho,
            "switch: a new camera from the view is perspective; the switch to it turns ours off");
        Assertions.Check(a.Setup is { Ortho: true, OrthoHeight: 5 }, "switch: the camera left keeps its ortho");
        list.Edit(camera => camera.SetOrtho(true, 8));
        list.Select(a.Id);
        Assertions.Check(game.Cameras[GPoseCamera] is { IsOrtho: true, OrthoHeight: 5 } && hooks.Plan.Ortho == 5 && Covered(baseline, hooks) && !Update(game, hooks),
            "switch: back to A, its height written by the switch at once, the plan holding it, touched");
        list.Select(b.Id);
        Assertions.Check(game.Cameras[GPoseCamera] is { IsOrtho: true, OrthoHeight: 8 } && hooks.Plan.Ortho == 8 && Covered(baseline, hooks),
            "switch: from one ortho camera to another, the other's height");
        Assertions.Check(list.Clone(a.Id) == null && control.Setup is { Ortho: true, OrthoHeight: 5 } && game.Cameras[GPoseCamera].OrthoHeight == 5, "switch: a clone keeps it");
        list.Select(0);
        Assertions.Check(game.Cameras[GPoseCamera] is { IsOrtho: false, OrthoHeight: 0 } && hooks.Plan.Ortho == null && (baseline.Touched & CameraFields.Ortho) == 0,
            "switch: the default camera puts the game's back");
    }

    static void PutBackAtEnd()
    {
        // GPose end and unload (PoseSession): the cameras forgotten, the control cleared with its hooks let go, then the baseline's restore.
        foreach (var reason in new[] { "GPose ended", "the plugin unloads" })
        {
            var (game, baseline, hooks, control, list) = Fixture();
            list.Edit(camera => camera.SetOrtho(true, 5));
            list.Clear();
            control.Clear();
            Assertions.Check(hooks.Plan.Ortho == null && !hooks.UpdateOn && !Update(game, hooks) && game.Cameras[GPoseCamera].IsOrtho,
                $"{reason}: the hook let go first, nothing written by it");
            Assertions.Check((baseline.Restore(reason) & CameraFields.Ortho) == CameraFields.Ortho && game.Cameras[GPoseCamera] is { IsOrtho: false, OrthoHeight: 0 },
                $"{reason}: the restore leaves the normal camera in perspective");
        }
    }

    static void Refusals()
    {
        var (game, _, hooks, control, _) = Fixture();
        Assertions.Check(control.SetOrtho(true, float.NaN) == CameraControl.NotFinite && control.SetOrtho(true, float.PositiveInfinity) == CameraControl.NotFinite &&
                         !control.Setup.Ortho && game.Writes.Count == 0, "refused: a height that isn't finite");
        game.ActiveCamera = OtherCamera;
        Assertions.Check(control.SetOrtho(true) == CameraControl.OtherCamera && !game.Cameras[OtherCamera].IsOrtho && game.Writes.Count == 0, "refused: another camera active");
        game.ActiveCamera = GPoseCamera;
        control.SetOrtho(true, 5);
        var view = new CameraView(new Vector2(0.5f, -0.2f), Vector2.Zero, 6, 0, 0);
        Assertions.Check(control.Fly(new CameraSetup { Ortho = true, OrthoHeight = 5 }, view, new FreeState(new FreePose(Vector3.Zero, 0, 0), 2, false, true)) == null &&
                         !control.Setup.Ortho && hooks.Plan.Ortho == null && !game.Cameras[GPoseCamera].IsOrtho, "free: a free camera flies in perspective, ours put back");
        Assertions.Check(control.SetOrtho(true) == CameraControl.NotForFree && control.SetOrtho(true, 3) == CameraControl.NotForFree &&
                         control.Reset(CameraProperty.Ortho) == CameraControl.NotForFree && !game.Cameras[GPoseCamera].IsOrtho, "free: ortho refused while a free camera flies");
        Assertions.Check(control.SetOrtho(false) == null && !control.Changed(CameraProperty.Ortho), "free: off is nothing to refuse");

        (game, _, _, control, _) = Fixture();
        control.SetOrtho(true, 5);
        Assertions.Check(control.StartCutscene(new CutsceneView()) == null && control.SetOrtho(false) == CameraControl.CutscenePlaying &&
                         control.SetOrtho(true, 3) == CameraControl.CutscenePlaying && game.Cameras[GPoseCamera] is { IsOrtho: true, OrthoHeight: 5 },
            "cutscene: refused while one plays, the view kept");
    }

    static void UndoAndReset()
    {
        var (game, _, hooks, control, list) = Fixture();
        list.Edit(camera => camera.SetOrtho(true));
        list.Commit();
        var start = control.Setup.OrthoHeight;
        list.Edit(camera => camera.SetOrtho(true, 10));
        list.Edit(camera => camera.SetOrtho(true, 12));
        list.Commit();
        Assertions.Check(list.History.UndoCount(list.Current.Id) == 2, "undo: on is one step, a height drag another");
        Assertions.Check(list.Undo() == null && control.Setup.OrthoHeight == start && game.Cameras[GPoseCamera].OrthoHeight == start, "undo: the drag undone to the start height");
        Assertions.Check(list.Undo() == null && !control.Setup.Ortho && !game.Cameras[GPoseCamera].IsOrtho && hooks.Plan.Ortho == null, "undo: on undone, the game's view back");
        Assertions.Check(list.Redo() == null && control.Setup is { Ortho: true } && control.Setup.OrthoHeight == start && game.Cameras[GPoseCamera].IsOrtho, "redo: on again at the same height");
        Assertions.Check(list.Redo() == null && control.Setup.OrthoHeight == 12 && game.Cameras[GPoseCamera].OrthoHeight == 12, "redo: the drag again");
        Assertions.Check(control.Changed(CameraProperty.Ortho) && list.Edit(camera => camera.Reset(CameraProperty.Ortho), reset: true) == null && !control.Setup.Ortho &&
                         !game.Cameras[GPoseCamera].IsOrtho && !control.Changed(CameraProperty.Ortho), "reset: the row's reset turns it off");
        list.Edit(camera => camera.SetOrtho(true, 4));
        Assertions.Check(list.Edit(camera => camera.ResetAll(), reset: true) == null && !control.Setup.Ortho && !game.Cameras[GPoseCamera].IsOrtho, "reset: Reset all too");
    }

    static void Records()
    {
        var view = new CameraView(new Vector2(0.5f, -0.2f), Vector2.Zero, 3, 0, 0);
        var record = CameraRecords.From(CameraKind.Game, "Plan", new CameraSetup { Ortho = true, OrthoHeight = 4.25f }, view, default, null, CameraAnchor.None, Vector3.Zero);
        Assertions.Check(record.Setup is { Ortho: true, OrthoHeight: 4.25f }, "record: kept from the setup");
        var json = CameraRecords.Write(record);
        Assertions.Check(json["Setup"]!["Ortho"]!.GetValue<bool>() && json["Setup"]!["OrthoHeight"]!.GetValue<float>() == 4.25f && json["Version"]!.GetValue<int>() == CameraRecords.Version,
            "record: two keys, the version the camera record's own");
        var back = CameraRecords.Read(JsonNode.Parse(json.ToJsonString()), out var problem);
        Assertions.Check(back == record && problem == null, $"record: written and read back the same ({problem})");
        Assertions.Check(CameraRecords.Place(back!, null) is { Setup: { Ortho: true, OrthoHeight: 4.25f } }, "record: placed with it");
        Assertions.Check(CameraRecords.From(CameraKind.Free, "Fly", record.Setup, view, default, null, CameraAnchor.None, Vector3.Zero).Setup.Ortho == false,
            "record: a free camera keeps none");

        var flat = CameraRecords.Write(record with { Setup = record.Setup with { Ortho = false, OrthoHeight = 0 } });
        Assertions.Check(flat["Setup"]!["OrthoHeight"] == null && CameraRecords.Read(flat, out _) is { Setup.Ortho: false }, "record: perspective writes no height");
        var old = JsonNode.Parse(flat.ToJsonString())!.AsObject();
        old["Setup"]!.AsObject().Remove("Ortho");
        old["Setup"]!.AsObject().Remove("OrthoHeight");
        Assertions.Check(CameraRecords.Read(old, out var oldProblem) is { Setup: { Ortho: false, OrthoHeight: 0 } } && oldProblem == null, "record: an older file without the keys reads as perspective");
        var noHeight = JsonNode.Parse(json.ToJsonString())!.AsObject();
        noHeight["Setup"]!.AsObject().Remove("OrthoHeight");
        Assertions.Check(CameraRecords.Read(noHeight, out var missing) == null && missing!.Contains("OrthoHeight"), "record: ortho without its height is refused");
        var badFlag = JsonNode.Parse(json.ToJsonString())!.AsObject();
        badFlag["Setup"]!["Ortho"] = "yes";
        Assertions.Check(CameraRecords.Read(badFlag, out _) == null, "record: an ortho that isn't true or false is refused");

        // A preset: the current camera saved, its JSON read back and loaded as a new camera.
        var (game, _, hooks, control, list) = Fixture();
        list.Edit(camera => camera.SetOrtho(true, 6));
        var saved = list.RecordCurrent("Top", _ => null, CameraAnchor.None, Vector3.Zero);
        list.Select(0);
        var reread = CameraRecords.Read(JsonNode.Parse(CameraRecords.Write(saved!).ToJsonString()), out _);
        Assertions.Check(saved?.Setup is { Ortho: true, OrthoHeight: 6 } && list.Load(reread!, null, null) == null && control.Setup is { Ortho: true, OrthoHeight: 6 } &&
                         game.Cameras[GPoseCamera] is { IsOrtho: true, OrthoHeight: 6 } && hooks.Plan.Ortho == 6, "preset: saved, read back and loaded as a new camera, orthographic at once");
        Assertions.Check(list.Load(reread! with { Setup = reread!.Setup with { OrthoHeight = 99 } }, null, null) == null && control.Setup.OrthoHeight == CameraOrtho.MaxHeight &&
                         game.Cameras[GPoseCamera].OrthoHeight == CameraOrtho.MaxHeight, "preset: a height past the range loads held at 30 m");
    }

    static void Gizmo()
    {
        const float near = 0.1f, far = 10000;
        const float aspect = 16f / 9;
        // The vault's measured layouts (row vectors): perspective with reversed depth toward an endless far plane, ortho with M44 1.
        var tall = 1 / MathF.Tan(0.78f / 2);
        var perspective = new Matrix4x4(tall / aspect, 0, 0, 0, 0, tall, 0, 0, 0, 0, 0, -1, 0, 0, near, 0);
        var ortho = new Matrix4x4(2f / 5 / aspect, 0, 0, 0, 0, 2f / 5, 0, 0, 0, 0, 1 / (500 - near), 0, 0, 0, 500 / (500 - near), 1);
        Assertions.Check(!PoseGizmo.IsOrtho(perspective) && PoseGizmo.IsOrtho(ortho), "gizmo: ortho told apart by the projection's last element");
        Assertions.Check(PoseGizmo.Projection(ortho, near, far) == ortho, "gizmo: an orthographic projection is left as it is");
        var expected = perspective;
        expected.M33 = -(far + near) / (far - near);
        expected.M43 = -(2f * far * near) / (far - near);
        Assertions.Check(PoseGizmo.Projection(perspective, near, far) == expected && !PoseGizmo.IsOrtho(expected), "gizmo: the perspective one as before, only its depth terms");
        Assertions.Check(PoseGizmo.Project(new Vector3(0, 2.5f, -10), ortho, Vector2.Zero, new Vector2(1600, 900), out var top) && Vector2.Distance(top, new Vector2(800, 0)) < 1e-3f,
            "gizmo: in ortho W stays 1, a point half the height up lands on the top edge");
    }
}
