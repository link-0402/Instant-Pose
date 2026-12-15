using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The names the lists and pickers show (<see cref="ShownNames"/>, P8.7b): a rename wins, a player character is "Actor N" with Hide player
/// names on and its game name with it off, an NPC is never hidden, the number is the object index's (the GPose target window's) so it stays
/// put while other actors come and go, the actor pickers, the Add from the world list and the plugin identity lines follow the same rule, and
/// files keep their own names whatever the setting.
/// </summary>
internal static class ShownNameScenarios
{
    public static void Run()
    {
        Scenarios.Run(RenameWins);
        Scenarios.Run(PlayersHiddenOnlyWithTheSetting);
        Scenarios.Run(NpcsNeverHidden);
        Scenarios.Run(NumberingStable);
        Scenarios.Run(PickersAndTargetWindowAgree);
        Scenarios.Run(WorldList);
        Scenarios.Run(PluginIdentity);
        Scenarios.Run(FilesUnchanged);
    }

    private const string Player = "Alice Example", Other = "Bob Sample", Npc = "Hildibrand";

    /// <summary>A tracked actor as the lists see it: index, game name, player or not, and the Actors list's rename.</summary>
    private sealed record Fixture(int Index, string GameName, bool IsPlayer, string? Rename = null);

    private static readonly Fixture[] Actors =
    [
        new(201, Player, true),
        new(202, Other, true),
        new(203, Npc, false),
        new(204, Other, true, "Partner"),
        new(205, "Pose One", true),
    ];

    private static string Shown(Fixture actor, bool hide) => ShownNames.Of(actor.Rename, actor.GameName, hide, actor.IsPlayer, actor.Index);

    static void RenameWins()
    {
        foreach (var hide in new[] { false, true })
        {
            Assertions.Check(ShownNames.Of("Partner", Other, hide, true, 204) == "Partner", $"a rename shows on a player, hide {hide}");
            Assertions.Check(ShownNames.Of("Guide", Npc, hide, false, 203) == "Guide", $"a rename shows on an NPC, hide {hide}");
            Assertions.Check(ShownNames.Picker("Partner", Other, hide, true, 204) == "Partner (204)", $"the picker shows the rename, hide {hide}");
        }
    }

    static void PlayersHiddenOnlyWithTheSetting()
    {
        Assertions.Check(ShownNames.Of(null, Player, false, true, 201) == Player, "the setting off shows a player's game name");
        Assertions.Check(ShownNames.Of(null, Player, true, true, 201) == "Actor 1", "the setting on shows your copy, 201, as Actor 1");
        Assertions.Check(ShownNames.Of(null, Other, true, true, 202) == "Actor 2", "and 202 as Actor 2");
        Assertions.Check(ShownNames.Game(Player, true, true, 201) == "Actor 1" && ShownNames.Game(Player, false, true, 201) == Player,
            "the game's name in a tooltip is hidden the same way");
        Assertions.Check(ShownNames.Hidden(true, true, 201) == "Actor 1" && ShownNames.Hidden(false, true, 201) == null && ShownNames.Hidden(true, false, 201) == null,
            "hidden only for a player with the setting on");
        Assertions.Check(ShownNames.Of(null, Player, true, true, 200) == "Actor 0", "a player at 200 (your copy at a crowded spot) is hidden too, as Actor 0");
        Assertions.Check(ShownNames.Of(null, Player, true, true, 199) == Player && ShownNames.Of(null, Player, true, true, GPoseIndices.Last + 1) == Player,
            "outside the GPose range there is no Actor N: the name stays");
        var shown = Actors.Select(actor => Shown(actor, true)).ToArray();
        Assertions.Check(!shown.Contains(Player) && !shown.Contains(Other), "with the setting on, no list entry holds a player's game name");
        Assertions.Check(Actors.Select(actor => Shown(actor, false)).SequenceEqual([Player, Other, Npc, "Partner", "Pose One"]),
            "with the setting off, every entry is its rename or its game name");
    }

    static void NpcsNeverHidden()
    {
        Assertions.Check(ShownNames.Of(null, Npc, true, false, 203) == Npc, "an NPC keeps its name with the setting on");
        Assertions.Check(ShownNames.Picker(null, Npc, true, false, 203) == $"{Npc} (203)", "in a picker too");
        Assertions.Check(ShownNames.World(Npc, WorldKind.EventNpc, 40, true) == Npc && ShownNames.World("Ifrit", WorldKind.BattleNpc, 41, true) == "Ifrit",
            "an NPC from the world keeps its name");
    }

    static void NumberingStable()
    {
        var before = Actors.ToDictionary(actor => actor.Index, actor => Shown(actor, true));
        var after = Actors.Where(actor => actor.Index != 202).ToDictionary(actor => actor.Index, actor => Shown(actor, true));
        Assertions.Check(after.All(pair => before[pair.Key] == pair.Value), "deleting 202 changes no other actor's label");
        Assertions.Check(before[205] == "Actor 5", "205 is Actor 5 whatever comes before it");
        Assertions.Check(ReferenceEquals(ShownNames.Of(null, Other, true, true, 207), ShownNames.Of(null, Player, true, true, 207)),
            "the label depends on the index only, made once");
        Assertions.Check(before.Values.Distinct().Count() == before.Count, "each actor's label differs from the others'");
    }

    static void PickersAndTargetWindowAgree()
    {
        foreach (var actor in Actors)
            foreach (var hide in new[] { false, true })
            {
                var shown = Shown(actor, hide);
                Assertions.Check((TargetNames.Text(actor.Rename, hide, actor.IsPlayer, actor.Index) ?? actor.GameName) == shown,
                    $"{actor.Index}, hide {hide}: the target window shows what the lists show");
                Assertions.Check(ShownNames.Picker(actor.Rename, actor.GameName, hide, actor.IsPlayer, actor.Index) == $"{shown} ({actor.Index})",
                    $"{actor.Index}, hide {hide}: the pickers (Pose, Appearance, orbit, gaze, cutscene base) show it with the index");
            }
    }

    static void WorldList()
    {
        Assertions.Check(ShownNames.World(Player, WorldKind.Pc, 12, true) == "Player 12", "a player around you is Player and its object number");
        Assertions.Check(ShownNames.World(Player, WorldKind.Pc, 12, false) == Player, "its name with the setting off");
        Assertions.Check(ShownNames.World(string.Empty, WorldKind.EventNpc, 9, true) == "(no name)", "a nameless one is (no name)");
        WorldActor[] world = [new(12, 0x10, Player, WorldKind.Pc, 2f), new(30, 0x20, Npc, WorldKind.EventNpc, 3f)];
        var hidden = world.Select(actor => actor with { Name = ShownNames.World(actor.Name, actor.Kind, actor.ObjectIndex, true) }).ToArray();
        Assertions.Check(WorldSources.Shown(hidden, "Alice").Count == 0, "a search never finds a hidden player by its name");
        Assertions.Check(WorldSources.Shown(hidden, "Player 12").Count == 1 && WorldSources.Shown(hidden, Npc).Count == 1, "it finds the shown names");
    }

    static void PluginIdentity()
    {
        Assertions.Check(ShownNames.Identity(Player, true) == ShownNames.HiddenIdentity && !ShownNames.HiddenIdentity.Contains(Player),
            "Glamourer's and Customize+'s player is hidden with the setting on");
        Assertions.Check(ShownNames.Identity(Player, false) == Player, "and named with it off");
    }

    static void FilesUnchanged()
    {
        // Files take SceneNames, which has no setting: never a player's game name, never a list's hidden label by accident.
        Assertions.Check(SceneNames.Saved(null, Player, 1) == "Actor 1" && SceneNames.Saved(Player, Player, 2) == "Actor 2",
            "a scene saves a player without a rename as Actor N, whatever the setting");
        Assertions.Check(SceneNames.Saved("Partner", Other, 3) == "Partner", "and a rename as it is");
    }
}
