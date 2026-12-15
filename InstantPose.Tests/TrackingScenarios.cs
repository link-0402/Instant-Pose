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
