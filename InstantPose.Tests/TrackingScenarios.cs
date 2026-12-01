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
        Assertions.Check(GPoseIndices.InRange(201) && GPoseIndices.InRange(242) && GPoseIndices.InRange(439), "201, 242 and 439 are in range");
        Assertions.Check(!GPoseIndices.InRange(0) && !GPoseIndices.InRange(200) && !GPoseIndices.InRange(440), "0, 200 and 440 are out of range");
        Assertions.Check(GPoseIndices.RangeText == "201 to 439", "range text");
    }

    static void AttachRules()
    {
        Assertions.Check(GPoseIndices.ShouldTrack(201, isCharacter: true, isOrnament: false), "a character at 201 is tracked");
        Assertions.Check(!GPoseIndices.ShouldTrack(0, true, false) && !GPoseIndices.ShouldTrack(200, true, false), "0 and 200 never are (Brio)");
        Assertions.Check(!GPoseIndices.ShouldTrack(202, isCharacter: false, isOrnament: false), "a non-character is not");
        Assertions.Check(!GPoseIndices.ShouldTrack(202, isCharacter: true, isOrnament: true), "an ornament is not");
        Assertions.Check(!GPoseIndices.ShouldTrack(12, true, false), "an overworld character is not");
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
