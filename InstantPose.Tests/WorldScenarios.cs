using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Which actors from the world a spawn copies (<see cref="WorldSources"/>), without the game: the index ranges (you, the special 200, the
/// GPose range and what lies past it), the kinds and the drawn test with each refusal's text, whose look a copy takes by default, and the
/// picker's search and order. The spawn itself is in <see cref="ActorScenarios"/>.
/// </summary>
internal static class WorldScenarios
{
    public static void Run()
    {
        Scenarios.Run(Ranges);
        Scenarios.Run(KindsAndDrawn);
        Scenarios.Run(LookDefault);
        Scenarios.Run(SearchAndOrder);
    }

    static void Ranges()
    {
        int[] inWorld = [1, 199, GPoseIndices.Last + 1, 489, 628];
        int[] outside = [0, 200, GPoseIndices.First, 242, GPoseIndices.Last];
        Assertions.Check(inWorld.All(WorldSources.InWorld) && !outside.Any(WorldSources.InWorld),
            "ranges: 1 to 199 and past the GPose range are the world's; 0 (you), 200 and 201 to 439 aren't");
        Assertions.Check(WorldSources.Refusal(0, true, WorldKind.Pc, true) == WorldSources.You && WorldSources.You.Contains("GPose copy"),
            "ranges: object 0 is you, whose GPose copy is 201");
        Assertions.Check(outside.Skip(1).All(index => WorldSources.Refusal(index, true, WorldKind.Pc, true) is { } why && why.Contains("GPose actor")),
            "ranges: 200 to 439 are refused as the GPose range, cloned from their rows");
        Assertions.Check(inWorld.All(index => WorldSources.Refusal(index, true, WorldKind.BattleNpc, true) == null), "ranges: a drawn battle NPC anywhere in the world qualifies");
    }

    static void KindsAndDrawn()
    {
        Assertions.Check(new[] { WorldKind.Pc, WorldKind.BattleNpc, WorldKind.EventNpc }.All(kind => WorldSources.Refusal(12, true, kind, true) == null),
            "kinds: players, battle NPCs and event NPCs are copied");
        Assertions.Check(WorldSources.Refusal(12, true, WorldKind.Other, true) is { } other && other.Contains("Only players, battle NPCs and event NPCs"),
            "kinds: any other kind is refused");
        Assertions.Check(WorldSources.Refusal(12, false, WorldKind.EventNpc, true) is { } notCharacter && notCharacter.Contains("Only players, battle NPCs and event NPCs"),
            "kinds: an object that isn't a character is refused, whatever its kind");
        Assertions.Check(WorldSources.Refusal(12, true, WorldKind.Companion, true) == "That's a minion, which can't be copied. Use + > Minion... to spawn one." &&
                         WorldSources.Refusal(12, true, WorldKind.Mount, true) == "That's a mount, which can't be copied. Use + > Mount... to spawn one.",
            "kinds: minions and mounts are refused, pointing to the + menu's Minion and Mount entries");
        Assertions.Check(WorldSources.Refusal(12, true, WorldKind.Pc, false) == "That actor isn't loaded.", "drawn: an actor not drawn is refused");
        Assertions.Check(WorldSources.Refusal(300, true, WorldKind.Pc, false)!.Contains("GPose actor") &&
                         WorldSources.Refusal(12, true, WorldKind.Mount, false)!.Contains("mount"),
            "order: the range is checked first, then the kind, then whether it is drawn");
        Assertions.Check(WorldSources.Replaced(12).Contains("changed") && WorldSources.Empty(12).Contains("gone") && WorldSources.Replaced(12) != WorldSources.Empty(12),
            "refusals: another object at the index and nothing there are told apart");
    }

    static void LookDefault()
    {
        Assertions.Check(WorldSources.CopiesLook(WorldKind.Pc) && !WorldSources.CopiesLook(WorldKind.BattleNpc) && !WorldSources.CopiesLook(WorldKind.EventNpc),
            "look: a copy takes the Glamourer and Customize+ look of a player only by default");
        var labels = Enum.GetValues<WorldKind>().Select(WorldSources.Label).ToArray();
        Assertions.Check(labels.Distinct().Count() == labels.Length && WorldSources.Label(WorldKind.Pc) == "Player", "labels: every kind has its own label");
    }

    static void SearchAndOrder()
    {
        WorldActor[] actors =
        [
            new(30, 0x30, "Far Merchant", WorldKind.EventNpc, 40f),
            new(5, 0x5, "Near Player", WorldKind.Pc, 2f),
            new(500, 0x500, "Striking Dummy", WorldKind.BattleNpc, null),
            new(7, 0x7, "Tied Player", WorldKind.Pc, 2f),
        ];
        Assertions.Check(WorldSources.Shown(actors, null).Select(actor => actor.ObjectIndex).SequenceEqual([5, 7, 30, 500]),
            "order: nearest first, the same distance by index, no distance last");
        Assertions.Check(WorldSources.Shown(actors, "  ").Count == 4, "search: blank keeps every actor");
        Assertions.Check(WorldSources.Shown(actors, "player").Select(actor => actor.ObjectIndex).SequenceEqual([5, 7]), "search: the name, case ignored");
        Assertions.Check(WorldSources.Shown(actors, "battle").Select(actor => actor.ObjectIndex).SequenceEqual([500]), "search: the kind's label");
        Assertions.Check(WorldSources.Shown(actors, "BattleNpc").Select(actor => actor.ObjectIndex).SequenceEqual([500]) &&
                         WorldSources.Shown(actors, "EventNpc").Select(actor => actor.ObjectIndex).SequenceEqual([30]),
            "search: the kind's name as the Bridge gives it");
        Assertions.Check(WorldSources.Shown(actors, "nobody").Count == 0, "search: nothing matches");
    }
}
