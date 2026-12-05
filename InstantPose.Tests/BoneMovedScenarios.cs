using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The Only moved bones box (P9.2, Instant Edit's IE-14): an edit counts as moved past Instant Edit's thresholds (0.5 degrees, 0.5 mm, 0.5 %
/// scale) on each part of it, the moved set read from an edit snapshot for one actor's slot, the rule that keeps selected bones shown, and the
/// selection's version the bone tree follows, which goes up only on a real change.
/// </summary>
internal static class BoneMovedScenarios
{
    public static void Run()
    {
        Scenarios.Run(TurnThreshold);
        Scenarios.Run(MoveThreshold);
        Scenarios.Run(ScaleThreshold);
        Scenarios.Run(MovedSetFromSnapshot);
        Scenarios.Run(SelectedKept);
        Scenarios.Run(SelectionVersion);
    }

    static BoneOffset Turn(Vector3 axis, float degrees) => BoneOffset.Identity with { Rotation = Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180) };

    static void TurnThreshold()
    {
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Normalize(new Vector3(1, -2, .5f)) })
        {
            Assertions.Check(!BoneMoved.Is(Turn(axis, .49f)) && !BoneMoved.Is(Turn(axis, -.49f)), $"a 0.49 degree turn about {axis} isn't moved, either way");
            Assertions.Check(BoneMoved.Is(Turn(axis, .51f)) && BoneMoved.Is(Turn(axis, -.51f)), $"a 0.51 degree turn about {axis} is, either way");
        }
        var small = Turn(Vector3.UnitY, .49f).Rotation;
        var big = Turn(Vector3.UnitY, .51f).Rotation;
        Assertions.Check(!BoneMoved.Is(BoneOffset.Identity with { Rotation = -small }) && BoneMoved.Is(BoneOffset.Identity with { Rotation = -big }),
            "the same turns as negated quaternions count the same");
        Assertions.Check(!BoneMoved.Is(BoneOffset.Identity), "no edit isn't moved");
    }

    static void MoveThreshold()
    {
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Normalize(new Vector3(1, 1, 1)) })
        {
            Assertions.Check(!BoneMoved.Is(BoneOffset.Identity with { Position = axis * .0004f }) && !BoneMoved.Is(BoneOffset.Identity with { Position = -axis * .0004f }),
                $"a 0.4 mm move along {axis} isn't moved, either way");
            Assertions.Check(BoneMoved.Is(BoneOffset.Identity with { Position = axis * .0006f }) && BoneMoved.Is(BoneOffset.Identity with { Position = -axis * .0006f }),
                $"a 0.6 mm move along {axis} is, either way");
        }
        Assertions.Check(BoneMoved.Is(BoneOffset.Identity with { Position = new Vector3(.0004f, .0004f, 0) }), "two 0.4 mm moves across each other make 0.57 mm: moved");
    }

    static void ScaleThreshold()
    {
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            Assertions.Check(!BoneMoved.Is(BoneOffset.Identity with { Scale = axis * .004f }) && !BoneMoved.Is(BoneOffset.Identity with { Scale = -axis * .004f }),
                $"a 0.4 % scale along {axis} isn't moved, up or down");
            Assertions.Check(BoneMoved.Is(BoneOffset.Identity with { Scale = axis * .006f }) && BoneMoved.Is(BoneOffset.Identity with { Scale = -axis * .006f }),
                $"a 0.6 % scale along {axis} is, up or down");
        }
    }

    static void MovedSetFromSnapshot()
    {
        var store = new EditStore();
        var big = Turn(Vector3.UnitX, 10);
        var small = Turn(Vector3.UnitX, .2f);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "j_kubi"), big);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "j_kosi"), small);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 1, "j_f_face"), BoneOffset.Identity with { Position = new Vector3(0, .01f, 0) });
        store.Set(new BoneKey(201, SkeletonSlot.MainHand, 0, "n_root"), big);
        store.Set(new BoneKey(202, SkeletonSlot.Body, 0, "j_sebo_a"), big);
        var moved = new HashSet<(int Partial, string Bone)> { (5, "stale") };
        BoneMoved.Collect(store.Snapshot, 201, SkeletonSlot.Body, moved);
        Assertions.Check(moved.SetEquals([(0, "j_kubi"), (1, "j_f_face")]), "the actor's body: its moved bones by partial, the 0.2 degree edit and the old contents left out");
        BoneMoved.Collect(store.Snapshot, 201, SkeletonSlot.MainHand, moved);
        Assertions.Check(moved.SetEquals([(0, "n_root")]), "its weapon's slot: only that slot's");
        BoneMoved.Collect(store.Snapshot, 202, SkeletonSlot.Body, moved);
        Assertions.Check(moved.SetEquals([(0, "j_sebo_a")]), "another actor: only its own");
        BoneMoved.Collect(store.Snapshot, 203, SkeletonSlot.Body, moved);
        Assertions.Check(moved.Count == 0, "an actor without edits: none");
        var before = store.Snapshot;
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "j_kosi"), big);
        BoneMoved.Collect(store.Snapshot, 201, SkeletonSlot.Body, moved);
        Assertions.Check(moved.Contains((0, "j_kosi")), "an edit grown past the threshold joins the set");
        BoneMoved.Collect(before, 201, SkeletonSlot.Body, moved);
        Assertions.Check(!moved.Contains((0, "j_kosi")), "and the snapshot before it (an undo) leaves it out again");
    }

    static void SelectedKept()
    {
        Assertions.Check(BoneMoved.Shown(false, false, false), "the box off: every bone the categories show stays");
        Assertions.Check(BoneMoved.Shown(true, true, false), "the box on: a moved bone shows");
        Assertions.Check(BoneMoved.Shown(true, false, true), "and a selected one, moved or not");
        Assertions.Check(!BoneMoved.Shown(true, false, false), "but not one neither moved nor selected");
    }

    static void SelectionVersion()
    {
        var selection = new PoseSelection();
        var version = selection.Version;
        selection.Clear();
        Assertions.Check(selection.Version == version, "clearing an empty selection changes nothing");
        selection.Click("j_kubi", false);
        Assertions.Check(selection.Version > version, "a click on a bone does");
        version = selection.Version;
        selection.Click("j_kubi", false);
        Assertions.Check(selection.Version == version, "a click on the only selected bone, again, doesn't");
        selection.Keep(_ => true);
        Assertions.Check(selection.Version == version, "nor does the editor's tick keeping every bone");
        selection.Set(["j_kubi"], true);
        Assertions.Check(selection.Version == version, "nor adding a bone already selected");
        selection.Click("j_kao", true);
        Assertions.Check(selection.Version > version, "a Ctrl+click adding a bone does");
        version = selection.Version;
        selection.Keep(name => name != "j_kao");
        Assertions.Check(selection.Version > version && selection.Primary == "j_kubi", "the tick dropping a bone the skeleton lost does");
        version = selection.Version;
        selection.Set(["j_sebo_a"], false);
        Assertions.Check(selection.Version > version, "selecting a group in its place does");
        version = selection.Version;
        selection.Clear();
        Assertions.Check(selection.Version > version && selection.Count == 0, "and clearing it does");
    }
}
