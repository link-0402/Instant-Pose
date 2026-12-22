using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>Which object indices are tracked, and when a partial skeleton's bone data is rebuilt.</summary>
internal static class TrackingScenarios
{
    public static void Run()
    {
        Scenarios.Run(IndexRange);
        Scenarios.Run(AttachRules);
        Scenarios.Run(NamelessObjects);
        Scenarios.Run(FirstRead);
        Scenarios.Run(SamePartial);
        Scenarios.Run(ChangedPartial);
        Scenarios.Run(MissingPose);
    }

    static void IndexRange()
    {
        Assertions.Check(GPoseIndices.InRange(200) && GPoseIndices.InRange(201) && GPoseIndices.InRange(242) && GPoseIndices.InRange(439),
            "200, 201, 242 and 439 are in range");
        Assertions.Check(!GPoseIndices.InRange(0) && !GPoseIndices.InRange(199) && !GPoseIndices.InRange(440), "0, 199 and 440 are out of range");
        Assertions.Check(GPoseIndices.RangeText == "200 to 439" && GPoseIndices.Count == 240, "range text and size");
        Assertions.Check(GPoseIndices.Number(201) == 1 && GPoseIndices.Number(200) == 0 && GPoseIndices.Number(439) == 239,
            "numbering: 201 stays Actor 1, as names saved before 200 was tracked have it; 200 is Actor 0");
    }

    static void AttachRules()
    {
        Assertions.Check(GPoseIndices.ShouldTrack(201, isCharacter: true, isOrnament: false, isPlayer: true), "a character at 201 is tracked");
        Assertions.Check(GPoseIndices.ShouldTrack(202, isCharacter: true, isOrnament: false, isPlayer: false), "a non-player character at 202 is too");
        Assertions.Check(GPoseIndices.ShouldTrack(200, isCharacter: true, isOrnament: false, isPlayer: true), "a player character at 200 is tracked (your copy at a crowded spot)");
        Assertions.Check(!GPoseIndices.ShouldTrack(200, isCharacter: true, isOrnament: false, isPlayer: false), "the usual nameless EventNpc at 200 is not (Brio)");
        Assertions.Check(!GPoseIndices.ShouldTrack(0, true, false, true) && !GPoseIndices.ShouldTrack(199, true, false, true), "0 and 199 never are");
        Assertions.Check(!GPoseIndices.ShouldTrack(202, isCharacter: false, isOrnament: false, isPlayer: false), "a non-character is not");
        Assertions.Check(!GPoseIndices.ShouldTrack(202, isCharacter: true, isOrnament: true, isPlayer: false), "an ornament is not");
        Assertions.Check(!GPoseIndices.ShouldTrack(12, true, false, true), "an overworld character is not");
    }

    /// <summary>Another plugin's props on character objects have no name: they are no actors. A mount or minion may have none either.</summary>
    static void NamelessObjects()
    {
        Assertions.Check(!GPoseIndices.ShouldTrack(210, isCharacter: true, isOrnament: false, isPlayer: true, isNamed: false), "a nameless player character at 210 (a prop of Slappy's) is not tracked");
        Assertions.Check(!GPoseIndices.ShouldTrack(214, isCharacter: true, isOrnament: false, isPlayer: false, isNamed: false), "a nameless character of another kind isn't either");
        Assertions.Check(!GPoseIndices.ShouldTrack(200, isCharacter: true, isOrnament: false, isPlayer: true, isNamed: false), "nor one at 200");
        Assertions.Check(GPoseIndices.ShouldTrack(210, isCharacter: true, isOrnament: false, isPlayer: true, isNamed: true), "a named one there is");
        Assertions.Check(GPoseIndices.ShouldTrack(202, isCharacter: true, isOrnament: false, isPlayer: false, isNamed: false, isMountOrMinion: true), "a nameless mount or minion is");
        Assertions.Check(!GPoseIndices.ShouldTrack(440, true, false, false, isNamed: false, isMountOrMinion: true) && !GPoseIndices.ShouldTrack(202, true, true, false, isNamed: true, isMountOrMinion: true),
            "the other rules hold for those too");
    }

    static void FirstRead()
    {
        Assertions.Check(PartialIdentity.Compare(null, 7, true, 0x1000, 80) == PartialChange.Rebuild, "a first readable pose builds");
        Assertions.Check(PartialIdentity.Compare(null, 7, false, 0, 0) == PartialChange.Clear, "a first read without a pose records an empty partial");
    }

    static void SamePartial()
    {
        var known = new PartialIdentity(7, 0x1000, 80);
        Assertions.Check(PartialIdentity.Compare(known, 7, true, 0x1000, 80) == PartialChange.Keep, "the same resource, skeleton and bone count keeps the bones");
    }

    static void ChangedPartial()
    {
        var known = new PartialIdentity(7, 0x1000, 80);
        Assertions.Check(PartialIdentity.Compare(known, 8, true, 0x1000, 80) == PartialChange.Rebuild, "a new resource id rebuilds");
        Assertions.Check(PartialIdentity.Compare(known, 7, true, 0x2000, 80) == PartialChange.Rebuild, "a new Havok skeleton under the same id rebuilds");
        Assertions.Check(PartialIdentity.Compare(known, 7, true, 0x1000, 81) == PartialChange.Rebuild, "a new bone count rebuilds");
    }

    static void MissingPose()
    {
        var known = new PartialIdentity(7, 0x1000, 80);
        Assertions.Check(PartialIdentity.Compare(known, 7, false, 0, 0) == PartialChange.Keep, "a pose gone for a frame under the same resource keeps the bones");
        Assertions.Check(PartialIdentity.Compare(known, 9, false, 0, 0) == PartialChange.Clear, "a new resource without a pose clears them");
        var cleared = new PartialIdentity(9, 0, 0);
        Assertions.Check(PartialIdentity.Compare(cleared, 9, false, 0, 0) == PartialChange.Keep, "a cleared partial stays cleared without churn");
        Assertions.Check(PartialIdentity.Compare(cleared, 9, true, 0x3000, 60) == PartialChange.Rebuild, "its pose arriving builds it");
    }
}
