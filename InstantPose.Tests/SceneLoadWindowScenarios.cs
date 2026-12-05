using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The load window's pure rules (P8.3b, <see cref="SceneLoadChoices"/>): "Where saved" offered only in the territory the scene was saved in,
/// with the map line's place names and why it is off; a remembered "Where saved" loading "Here" elsewhere without being forgotten; the list of
/// exactly what Replace would delete, built from fakes (the default camera never in it); the options remembered and read back; the parts'
/// checkboxes; each stage's cap and the progress line.
/// </summary>
internal static class SceneLoadWindowScenarios
{
    public static void Run()
    {
        Scenarios.Run(WhereSavedGating);
        Scenarios.Run(EffectiveKeepsRemembered);
        Scenarios.Run(ReplaceListFromFakes);
        Scenarios.Run(RememberedRoundTrip);
        Scenarios.Run(PartCheckboxes);
        Scenarios.Run(CapsAndProgress);
    }

    private const uint Limsa = 128, Gridania = 132;

    private static string? Names(uint territory) => territory switch
    {
        Limsa => "Limsa Lominsa Upper Decks",
        Gridania => "New Gridania",
        _ => null,
    };

    private static SceneRecord Scene(uint territory) =>
        new(new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), territory, 2, new SceneOrigin(Vector3.Zero, 0), [], [], [], [], null, []);

    static void WhereSavedGating()
    {
        var same = SceneLoadChoices.MapLine(Scene(Limsa), Limsa, Names);
        Assertions.Check(same is { Same: true, WhereSavedRefusal: null, Saved: "Limsa Lominsa Upper Decks (territory 128)", Now: "Limsa Lominsa Upper Decks (territory 128)" },
            $"map line: in the saved territory \"Where saved\" is offered, both places named ({same})");
        var other = SceneLoadChoices.MapLine(Scene(Limsa), Gridania, Names);
        Assertions.Check(other is { Same: false, Saved: "Limsa Lominsa Upper Decks (territory 128)", Now: "New Gridania (territory 132)" } &&
                         other.WhereSavedRefusal is { } why && why.Contains("Limsa Lominsa Upper Decks (territory 128)", StringComparison.Ordinal) &&
                         why.Contains("New Gridania (territory 132)", StringComparison.Ordinal),
            $"map line: in another territory \"Where saved\" is off, the reason naming both places ({other.WhereSavedRefusal})");
        var unknown = SceneLoadChoices.MapLine(Scene(999), 999, Names);
        Assertions.Check(unknown is { Same: true, Saved: "territory 999" }, "map line: a territory the sheet doesn't name shows its id");
        var nowhere = SceneLoadChoices.MapLine(Scene(0), 0, Names);
        Assertions.Check(nowhere is { Same: false, Now: "no territory" } && nowhere.WhereSavedRefusal is { } zero && zero.Contains("can't be read", StringComparison.Ordinal),
            "map line: territory 0 never allows \"Where saved\"");
        Assertions.Check(SceneLoadChoices.Place(Gridania, _ => "") == "territory 132" && SceneLoadChoices.Place(0, Names) == "no territory",
            "place: an empty name shows the id");
        var asked = new List<uint>();
        SceneLoadChoices.MapLine(Scene(Limsa), Gridania, territory =>
        {
            asked.Add(territory);
            return null;
        });
        Assertions.Check(asked.SequenceEqual([Limsa, Gridania]), "map line: each place looked up once");
    }

    static void EffectiveKeepsRemembered()
    {
        var remembered = new SceneLoadOptions(SceneParts.Poses | SceneParts.Props, Replace: true, WhereSaved: true);
        Assertions.Check(SceneLoadChoices.Effective(remembered, true) == remembered, "effective: where saved, allowed, stays");
        Assertions.Check(SceneLoadChoices.Effective(remembered, false) == remembered with { WhereSaved = false },
            "effective: where saved, not allowed, loads here with the rest as remembered");
        var here = remembered with { WhereSaved = false };
        Assertions.Check(SceneLoadChoices.Effective(here, true) == here && SceneLoadChoices.Effective(here, false) == here, "effective: here stays here");
        Assertions.Check(remembered.WhereSaved, "effective: the remembered choice itself is left as it is");
    }

    static void ReplaceListFromFakes()
    {
        VirtualCamera[] cameras = [new(0, CameraKind.Default, CameraList.DefaultName), new(3, CameraKind.Game, "Close"), new(4, CameraKind.Free, "Free camera 4")];
        var list = SceneLoadChoices.ReplaceList(["Pose 1", "Bard"], ["Sword"], ["Key", "Light 2"], cameras);
        Assertions.Check(list.SequenceEqual(["2 spawns: Pose 1, Bard", "1 prop: Sword", "2 lights: Key, Light 2", "2 cameras: Close, Free camera 4"]),
            $"replace list: our spawns, props, lights and cameras, each named; never the default camera ({string.Join(" / ", list)})");
        var some = SceneLoadChoices.ReplaceList([], ["Sword"], [], [cameras[0]]);
        Assertions.Check(some.SequenceEqual(["1 prop: Sword"]), "replace list: a kind with none isn't listed; the default camera alone is nothing");
        Assertions.Check(SceneLoadChoices.ReplaceList([], [], [], [cameras[0]]).Count == 0, "replace list: nothing made, nothing listed");
    }

    static void RememberedRoundTrip()
    {
        var all = true;
        for (var bits = 0; bits <= (int)SceneParts.All; bits++)
            foreach (var replace in new[] { false, true })
            foreach (var whereSaved in new[] { false, true })
            {
                var options = new SceneLoadOptions((SceneParts)bits, replace, whereSaved);
                var (parts, storedReplace, storedWhere) = SceneLoadChoices.ToStored(options);
                all &= SceneLoadChoices.FromStored(parts, storedReplace, storedWhere) == options && parts == bits && storedReplace == replace && storedWhere == whereSaved;
            }
        Assertions.Check(all, "remembered: every set of parts, Keep or Replace, Here or Where saved reads back as stored");
        Assertions.Check(SceneLoadChoices.FromStored(-1, false, false).Parts == SceneParts.All && SceneLoadChoices.FromStored(1 << 20 | 2, false, false).Parts == SceneParts.Looks,
            "remembered: bits no part has are dropped");
        var stored = SceneLoadChoices.ToStored(SceneLoadOptions.Default);
        Assertions.Check(SceneLoadChoices.FromStored(stored.Parts, stored.Replace, stored.WhereSaved) == SceneLoadOptions.Default &&
                         (stored.Parts & (int)SceneParts.YourLook) == 0 && !stored.Replace && !stored.WhereSaved,
            "remembered: the first default is all but your look, Keep, Here");
    }

    static void PartCheckboxes()
    {
        var union = SceneLoadChoices.Each.Aggregate(SceneParts.None, (sum, part) => sum | part);
        Assertions.Check(union == SceneParts.All && SceneLoadChoices.Each.Distinct().Count() == SceneLoadChoices.Each.Length &&
                         SceneLoadChoices.Each.All(part => (part & (part - 1)) == 0),
            "parts: one checkbox for each part, once");
        Assertions.Check(SceneLoadChoices.Each.Select(SceneLoadChoices.Name).Distinct().Count() == SceneLoadChoices.Each.Length &&
                         SceneLoadChoices.Each.All(part => SceneLoadChoices.Help(part).Length > 0) && SceneLoadChoices.Name(SceneParts.YourLook) == "Your look",
            "parts: each named and explained");
    }

    static void CapsAndProgress()
    {
        Assertions.Check(SceneLoadChoices.Cap(SceneLoadStage.Replacing) == SceneLoader.ReplaceFrames && SceneLoadChoices.Cap(SceneLoadStage.Spawning) == SceneLoader.SpawnFrames &&
                         SceneLoadChoices.Cap(SceneLoadStage.Linking) == 3600 && SceneLoadChoices.Cap(SceneLoadStage.Looking) == SceneLoader.LookFrames &&
                         SceneLoadChoices.Cap(SceneLoadStage.Posing) == SceneLoader.PoseFrames,
            "progress: each waiting stage's cap is the loader's, Linking's 3600 frames");
        Assertions.Check(SceneLoadChoices.Cap(SceneLoadStage.Placing) == null && SceneLoadChoices.Cap(SceneLoadStage.Done) == null && SceneLoadChoices.Cap(SceneLoadStage.Idle) == null,
            "progress: Placing takes one frame and an ended load has no cap");
        var linking = SceneLoadChoices.Progress(SceneLoadStage.Linking, 120);
        Assertions.Check(linking.StartsWith("Linking: ", StringComparison.Ordinal) && linking.EndsWith("(frame 120 of at most 3600)", StringComparison.Ordinal),
            $"progress: the stage, what it waits for, and its frames against its cap ({linking})");
        Assertions.Check(SceneLoadChoices.Progress(SceneLoadStage.Placing, 1).EndsWith("(frame 1)", StringComparison.Ordinal), "progress: no cap shown where there is none");
    }
}
