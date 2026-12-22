using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>A scene's Slappy &amp; Grabby setup in a load: the animations held before the poses go on, and the links handed over at the end.</summary>
internal static partial class SceneLoadScenarios
{
    private static SceneRecord Linked() => Scene() with
    {
        Slappy = new SceneSlappy([new SceneSlappyLink(OneScene, YouScene, "Kiss", string.Empty, string.Empty)],
            [new SceneSlappyActor(OneScene, "{}", 0, new SceneAnimation([new SceneClip(3112, 1)], 1, false)), new SceneSlappyActor(YouScene, "{}", 1, null)]),
    };

    static void SlappyLinks()
    {
        var rig = new Rig();
        rig.Game.AnimateSteps = 5;
        rig.Start(Linked());
        rig.RunUntil(() => !rig.Loader.Running);
        var calls = rig.Calls;
        var one = rig.Game.Slappy?.Live.GetValueOrDefault(OneScene).ObjectIndex ?? -1;
        Assertions.Check(rig.Loader.Stage == SceneLoadStage.Done && calls.Contains("prepare animations"), "slappy load: the animations are made ready as the load starts");
        Assertions.Check(calls.Count(call => call == $"animate {one}") == 5 && calls.FindLastIndex(call => call == $"animate {one}") < calls.IndexOf($"pose {one}"),
            $"slappy load: an actor's pose waits until its animation is held{Detail(calls)}");
        Assertions.Check(!calls.Contains("animate 201") && calls.IndexOf("pose 201") < calls.IndexOf($"pose {one}"), "slappy load: an actor that played nothing doesn't wait");
        Assertions.Check(calls[^1] == "slappy" && rig.Game.Slappy is { Scene.Links.Count: 1, Live.Count: 3 }, "slappy load: the links are handed over last, with every actor loaded");

        // The frozen one is posed while the other's animation is still being held.
        var scene = Linked();
        var frozen = new Rig();
        frozen.Game.StepsOf[203] = 2;
        frozen.Game.StepsOf[202] = 8;
        frozen.Start(scene with
        {
            Actors = [.. scene.Actors.Select(actor => actor with { Frozen = actor.Id == TwoScene })],
            Slappy = scene.Slappy! with { Actors = [.. new[] { OneScene, TwoScene }.Select(id => new SceneSlappyActor(id, "{}", 0, new SceneAnimation([new SceneClip(3112, 1)], 1, false)))] },
        });
        frozen.RunUntil(() => !frozen.Loader.Running);
        Assertions.Check(frozen.Calls.IndexOf("freeze 203") < frozen.Calls.FindLastIndex(call => call == "animate 202") && frozen.Calls.Count(call => call == "animate 203") == 2 &&
                         frozen.Game.FrozenActors.SetEquals([203]), $"slappy load: an actor posed and frozen stays frozen while another's animation is still held{Detail(frozen.Calls)}");

        Assertions.Check(rig.Game.SlappyStops == 1, "slappy load: a load drops what the last one still had to put back");
        var refused = new Rig();
        refused.Start(Linked(), new SceneLoadOptions(SceneParts.None));
        Assertions.Check(refused.Game.SlappyStops == 0, "slappy load: a refused load drops nothing");

        var stuck = new Rig();
        stuck.Game.AnimateSteps = int.MaxValue;
        stuck.Start(Linked());
        stuck.RunUntil(() => !stuck.Loader.Running);
        Assertions.Check(stuck.Loader.Stage == SceneLoadStage.Done && stuck.Game.Poses.Count == 3, "slappy load: an animation that never starts doesn't keep the pose off");

        var unticked = new Rig();
        unticked.Start(Linked(), new SceneLoadOptions(SceneParts.Actors | SceneParts.Poses));
        unticked.RunUntil(() => !unticked.Loader.Running);
        Assertions.Check(unticked.Game.Slappy == null && !Has(unticked.Calls, "animat"), "slappy load: without the plugin links none of it is taken");

        var cancelled = new Rig();
        cancelled.Start(Linked());
        cancelled.Loader.Cancel();
        Assertions.Check(cancelled.Game.Slappy == null && Has(cancelled.Loader.Report.LeftOut, "Slappy"), "slappy load: a cancel leaves the links out and lists them");
    }
}
