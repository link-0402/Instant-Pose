using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// The main window's pick (R1a, R1b): the overlay draws lights only for a light or the world lights, each kind keeps its details tab, and the list's height leaves the details their room without changing the stored height.
/// </summary>
internal static class ScenePickScenarios
{
    public static void Run()
    {
        Scenarios.Run(LightsShown);
        Scenarios.Run(AppearanceActor);
        Scenarios.Run(StudioRemoval);
        Scenarios.Run(Tabs);
        Scenarios.Run(ListHeight);
    }

    static void LightsShown()
    {
        Assertions.Check(ScenePicks.LightsShown(ScenePick.Light) && ScenePicks.LightsShown(ScenePick.WorldLights), "a light or the world lights: the lights show");
        foreach (var pick in new[] { ScenePick.None, ScenePick.World, ScenePick.Camera, ScenePick.Actor, ScenePick.Prop, ScenePick.StudioSet, ScenePick.LightFolder })
            Assertions.Check(!ScenePicks.LightsShown(pick), $"{pick}: the bones show, not the lights");
    }

    static void AppearanceActor()
    {
        Assertions.Check(ScenePicks.AppearanceActor(ScenePick.Actor, 205, 202) == 205, "Appearance keeps the picked actor");
        Assertions.Check(ScenePicks.AppearanceActor(ScenePick.Actor, null, 202) == 202, "a missing actor falls back to your GPose copy");
        Assertions.Check(ScenePicks.AppearanceActor(ScenePick.None, null, 202) == 202, "no pick shows your GPose copy");
        Assertions.Check(ScenePicks.AppearanceActor(ScenePick.Camera, 205, 202) == 202, "a camera pick ignores the previously posed actor");
        Assertions.Check(ScenePicks.AppearanceActor(ScenePick.None, 205, -1) == -1, "without your copy there is no fallback actor");
    }

    static void StudioRemoval()
    {
        Assertions.Check(ScenePicks.SceneUndo(ScenePick.StudioSet), "studio set changes use the scene history");
        Assertions.Check(ScenePicks.ResolveStudio(ScenePick.StudioSet, true) == ScenePick.StudioSet, "an active set stays selected");
        var after = ScenePicks.ResolveStudio(ScenePick.StudioSet, false);
        Assertions.Check(after == ScenePick.Prop && ScenePicks.SceneUndo(after), "removing the selected set keeps scene undo in Props");
        Assertions.Check(ScenePicks.ResolveStudio(ScenePick.World, false) == ScenePick.World, "a set removed elsewhere leaves World selected");
    }

    static void Tabs()
    {
        var tabs = new DetailTabs();
        Assertions.Check(tabs.Get(ScenePick.Light, 4) == 0, "nothing set: the first tab");
        tabs.Set(ScenePick.Light, 2, 4);
        Assertions.Check(tabs.Get(ScenePick.World, 4) == 0, "World starts on Zone");
        tabs.Set(ScenePick.World, 1, 4);
        Assertions.Check(tabs.Get(ScenePick.Light, 4) == 2 && tabs.Get(ScenePick.World, 4) == 1, "World and Light keep independent tabs");
        Assertions.Check(tabs.Get(ScenePick.Light, 4) == 2, "set: the tab holds for the next light row");
        Assertions.Check(tabs.Get(ScenePick.Camera, 5) == 0, "another kind keeps its own tab");
        tabs.Set(ScenePick.Camera, 3, 5);
        Assertions.Check(tabs.Get(ScenePick.Light, 4) == 2 && tabs.Get(ScenePick.Camera, 5) == 3, "picking back and forth: each kind's tab holds");
        Assertions.Check(tabs.Get(ScenePick.Light, 2) == 1, "fewer tabs than the kept one: the last");
        Assertions.Check(tabs.Get(ScenePick.Light, 4) == 2, "the clamp on reading doesn't change the kept tab");
        Assertions.Check(tabs.Get(ScenePick.Light, 0) == 0, "no tabs: 0");
        tabs.Set(ScenePick.Prop, 9, 1);
        Assertions.Check(tabs.Get(ScenePick.Prop, 3) == 0, "a set past the count is kept clamped");
        tabs.Set(ScenePick.Prop, -2, 3);
        Assertions.Check(tabs.Get(ScenePick.Prop, 3) == 0, "a negative set: the first tab");
    }

    static void ListHeight()
    {
        Assertions.Check(ScenePicks.ListHeight(300, 700, 120, 200) == 300, "room for both: the stored height");
        Assertions.Check(ScenePicks.ListHeight(60, 700, 120, 200) == 120, "a stored height under the list's minimum: the minimum");
        Assertions.Check(ScenePicks.ListHeight(650, 700, 120, 200) == 500, "a stored height that would squeeze the details: they keep their minimum");
        Assertions.Check(ScenePicks.ListHeight(300, 250, 120, 200) == 50, "a window too short for both: the details keep theirs, the list gets the rest");
        Assertions.Check(ScenePicks.ListHeight(300, 150, 120, 200) == 1, "shorter than the details' minimum: the list keeps a pixel");
        var stored = 650f;
        _ = ScenePicks.ListHeight(stored, 700, 120, 200);
        Assertions.Check(stored == 650, "the clamp doesn't touch the stored height");
    }
}
