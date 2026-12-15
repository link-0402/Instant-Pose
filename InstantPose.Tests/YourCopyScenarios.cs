using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Which tracked actor is your posed copy (<see cref="YourCopy"/>), without the game: the objects in the GPose range go through the tracker's
/// rules (<see cref="GPoseIndices.ShouldTrack"/>) first, then Penumbra's cutscene parent picks the copy. The layouts measured 2026-12-15: the usual
/// one (a nameless EventNpc at 200, your copy at 201) and a crowded venue's (your copy at 200, another player's at 201); Penumbra away, with your name or without; the
/// answer kept until the tracked actors change or a recheck.
/// </summary>
internal static class YourCopyScenarios
{
    public static void Run()
    {
        Scenarios.Run(CrowdedVenue);
        Scenarios.Run(UsualLayout);
        Scenarios.Run(PenumbraAway);
        Scenarios.Run(NoneOfThem);
        Scenarios.Run(SpawnsNeverYours);
        Scenarios.Run(KeptUntilChange);
        Scenarios.Run(CopyAt202);
        Scenarios.Run(NpcAt201NeverYou);
    }

    private sealed record Thing(int Index, bool Character, bool Ornament, bool Player, int Parent, bool Ours = false, string Name = "");

    /// <summary>The object table's GPose range and Penumbra's parents; what the tracker would track (<see cref="GPoseIndices.ShouldTrack"/>) is handed over.</summary>
    private sealed class FakeGame : IYourCopyGame
    {
        public readonly List<Thing> Objects = [];
        public bool Penumbra = true;
        public int Asked;

        public int Version { get; set; }

        public string? LocalName { get; set; }

        public IEnumerable<(int Index, bool Player, bool Ours, string Name)> Tracked => Objects
            .Where(thing => GPoseIndices.ShouldTrack(thing.Index, thing.Character, thing.Ornament, thing.Player))
            .OrderBy(thing => thing.Index).Select(thing => (thing.Index, thing.Player, thing.Ours, thing.Name));

        public int ParentOf(int objectIndex)
        {
            Asked++;
            return !Penumbra ? int.MinValue : Objects.FirstOrDefault(thing => thing.Index == objectIndex)?.Parent ?? -1;
        }
    }

    /// <summary>
    /// Your copy at 200 (parent 0, your name), another player's at 201 (parent 62), more players' copies up to 230 and the EventNpc moved to
    /// 205; a spawn of ours at 231 named as you.
    /// </summary>
    private static FakeGame Venue()
    {
        var game = new FakeGame { LocalName = "Ada Ashe" };
        game.Objects.Add(new Thing(200, true, false, true, 0, Name: "Ada Ashe"));
        game.Objects.Add(new Thing(201, true, false, true, 62, Name: "Bea Birch"));
        for (var index = 202; index <= 230; index++)
            game.Objects.Add(index == 205 ? new Thing(205, true, false, false, -1) : new Thing(index, true, false, true, index - 150, Name: $"Player {index}"));
        game.Objects.Add(new Thing(231, true, false, true, -1, Ours: true, Name: "Ada Ashe"));
        return game;
    }

    /// <summary>The nameless EventNpc at 200, your copy at 201.</summary>
    private static FakeGame Usual()
    {
        var game = new FakeGame();
        game.Objects.Add(new Thing(200, true, false, false, -1));
        game.Objects.Add(new Thing(201, true, false, true, 0));
        return game;
    }

    static void CrowdedVenue()
    {
        var game = Venue();
        var copy = new YourCopy(game);
        copy.Step();
        Assertions.Check(copy.Index == 200 && copy.Named, "venue: your copy at 200 is found by its parent 0");
        Assertions.Check(ActorRules.Kind(200, false, copy.Index) == ActorKind.Yours && ActorRules.Kind(201, false, copy.Index) == ActorKind.NotOurs,
            "venue: 200 is Yours and the other player's copy at 201 is NotOurs");
        Assertions.Check(game.Tracked.First() == (200, true, false, "Ada Ashe"), "venue: a player character at 200 is tracked");
    }

    static void UsualLayout()
    {
        var game = Usual();
        Assertions.Check(game.Tracked.All(thing => thing.Index != 200) && !GPoseIndices.ShouldTrack(200, true, false, false), "usual: the EventNpc at 200 isn't tracked");
        var copy = new YourCopy(game);
        copy.Step();
        Assertions.Check(copy.Index == 201 && copy.Named && ActorRules.Kind(201, false, copy.Index) == ActorKind.Yours, "usual: your copy is 201");
    }

    static void PenumbraAway()
    {
        var venue = Venue();
        venue.Penumbra = false;
        var copy = new YourCopy(venue);
        copy.Step();
        Assertions.Check(copy.Index == 200 && !copy.Named, "no Penumbra, a crowded venue: your copy at 200 is found by your name, not Named");
        venue.LocalName = "Cid Cole";
        Assertions.Check(YourCopy.Resolve(venue) == (201, false), "no Penumbra and no copy with your name: falls back to 201, as before");
        venue.LocalName = null;
        Assertions.Check(YourCopy.Resolve(venue) == (201, false), "no Penumbra, your name not known yet: 201");
        var tied = Venue();
        tied.Objects[0] = tied.Objects[0] with { Parent = -1 };
        tied.Objects[1] = tied.Objects[1] with { Name = "Ada Ashe" };
        Assertions.Check(YourCopy.Resolve(tied) == (200, false), "Penumbra knows no parent for 200: your name finds it, not 201 that Penumbra ties to another player (same name)");
        var usual = Usual();
        usual.Penumbra = false;
        Assertions.Check(YourCopy.Resolve(usual) == (201, false), "no Penumbra, the usual layout: 201");
        var unknown = Usual();
        unknown.Objects[1] = unknown.Objects[1] with { Parent = -1 };
        Assertions.Check(YourCopy.Resolve(unknown) == (201, false), "Penumbra knows no parent (loaded after GPose began): 201");
        Assertions.Check(YourCopy.Resolve(new FakeGame()) == (201, false), "nothing tracked yet: 201, which isn't there");
    }

    /// <summary>Measured 2026-12-15: your copy at 202, the EventNpc at 201 (a nameless one at 200 too).</summary>
    static void CopyAt202()
    {
        var game = new FakeGame();
        game.Objects.Add(new Thing(200, true, false, false, -1));
        game.Objects.Add(new Thing(201, true, false, false, -1));
        game.Objects.Add(new Thing(202, true, false, true, 0));
        game.Objects.Add(new Thing(203, true, false, true, 40));
        var copy = new YourCopy(game);
        copy.Step();
        Assertions.Check(copy.Index == 202 && copy.Named, "202: your copy is found by its parent 0 anywhere in the range");
        Assertions.Check(ActorRules.Kind(202, false, copy.Index) == ActorKind.Yours && ActorRules.Kind(201, false, copy.Index) == ActorKind.NotOurs &&
                         ActorRules.Kind(203, false, copy.Index) == ActorKind.NotOurs, "202: Yours; the EventNpc at 201 and the player at 203 are NotOurs");
        Assertions.Check(game.Tracked.Any(thing => thing.Index == 201) && game.Tracked.All(thing => thing.Index != 200),
            "202: an EventNpc at 201 is tracked (as another actor), the one at 200 isn't");
    }

    /// <summary>An NPC or a spawn of ours is never your copy: not by Penumbra's parent 0, not as the 201 fallback.</summary>
    static void NpcAt201NeverYou()
    {
        var game = new FakeGame();
        game.Objects.Add(new Thing(201, true, false, false, 0));
        game.Objects.Add(new Thing(202, true, false, true, 0));
        Assertions.Check(YourCopy.Resolve(game) == (202, true), "an EventNpc at 201 that Penumbra ties to you is skipped: the player at 202 is");
        game.Penumbra = false;
        Assertions.Check(YourCopy.Resolve(game) == (YourCopy.None, false), "no Penumbra and an EventNpc at 201: no copy, never the NPC");
        var spawn = new FakeGame { Penumbra = false };
        spawn.Objects.Add(new Thing(201, true, false, true, -1, Ours: true));
        Assertions.Check(YourCopy.Resolve(spawn) == (YourCopy.None, false), "no Penumbra and our spawn at 201: no copy, never the spawn");
    }

    static void NoneOfThem()
    {
        var game = Venue();
        game.Objects[0] = game.Objects[0] with { Parent = 3 };
        Assertions.Check(YourCopy.Resolve(game) == (YourCopy.None, false), "Penumbra says 201 is another player's copy and names none yours: no copy, never 201");
        Assertions.Check(ActorRules.Kind(201, false, YourCopy.None) == ActorKind.NotOurs, "and no actor is marked yours");
    }

    static void SpawnsNeverYours()
    {
        var game = new FakeGame();
        game.Objects.Add(new Thing(200, true, false, true, 0, Ours: true));
        game.Objects.Add(new Thing(201, true, false, true, 0));
        Assertions.Check(YourCopy.Resolve(game) == (201, true), "a spawn of ours Penumbra ties to you is never your copy");
    }

    static void KeptUntilChange()
    {
        var game = Usual();
        var copy = new YourCopy(game);
        copy.Step();
        var asked = game.Asked;
        copy.Step();
        copy.Step();
        Assertions.Check(game.Asked == asked && copy.Index == 201, "kept: no Penumbra call while the tracked actors stay the same");
        // The crowded layout comes in: the tracker's change count goes up.
        game.Objects.Clear();
        game.Objects.AddRange(Venue().Objects);
        game.Version++;
        copy.Step();
        Assertions.Check(copy.Index == 200 && game.Asked > asked, "a change to the tracked actors: found again");
        game.Penumbra = false;
        copy.Step();
        Assertions.Check(copy.Index == 200, "Penumbra going isn't seen until a recheck");
        copy.Recheck();
        copy.Step();
        Assertions.Check(copy.Index == 201 && !copy.Named, "a recheck: asked again, the fallback without Penumbra");
    }
}
