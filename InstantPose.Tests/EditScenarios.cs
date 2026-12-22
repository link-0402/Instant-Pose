using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>Bone offsets, the edit store, the physics patch's byte checks and the probe's sample ring.</summary>
internal static class EditScenarios
{
    public static void Run()
    {
        Scenarios.Run(OffsetIdentity);
        Scenarios.Run(OffsetApply);
        Scenarios.Run(OffsetComposition);
        Scenarios.Run(EulerRoundTrip);
        Scenarios.Run(OffsetValidity);
        Scenarios.Run(StoreKeys);
        Scenarios.Run(StoreClearing);
        Scenarios.Run(StoreOrder);
        Scenarios.Run(PhysicsDecisions);
        Scenarios.Run(Ring);
        Scenarios.Run(IndexByName);
    }

    static bool Near(Vector3 a, Vector3 b, float tolerance = 1e-4f) => Vector3.Distance(a, b) < tolerance;

    // q and -q are the same turn.
    static bool Near(Quaternion a, Quaternion b, float tolerance = 1e-4f) => MathF.Abs(MathF.Abs(Quaternion.Dot(a, b)) - 1) < tolerance;

    static void OffsetIdentity()
    {
        var identity = BoneOffset.Identity;
        Assertions.Check(identity.IsIdentity && identity.Scale == Vector3.Zero && identity.Rotation == Quaternion.Identity, "identity: zero move, identity turn, zero scale delta");
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f);
        Assertions.Check(identity.ApplyPosition(new Vector3(1, 2, 3)) == new Vector3(1, 2, 3)
            && Near(identity.ApplyRotation(rotation), rotation) && identity.ApplyScale(Vector3.One) == Vector3.One, "identity changes nothing");
        Assertions.Check(BoneOffset.FromParts(Vector3.Zero, Vector3.Zero, Vector3.Zero).IsIdentity, "all-zero parts make the identity");
    }

    static void OffsetApply()
    {
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f);
        var offset = new BoneOffset(new Vector3(0, 0.1f, 0), turn, new Vector3(0.5f));
        var current = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f);
        Assertions.Check(Near(offset.ApplyPosition(new Vector3(1, 1, 1)), new Vector3(1, 1.1f, 1)), "the move is added");
        Assertions.Check(Near(offset.ApplyRotation(current), Quaternion.Normalize(current * turn)), "the turn multiplies on the right, as Brio's Rotation *= delta");
        Assertions.Check(Near(offset.ApplyScale(Vector3.One), new Vector3(1.5f)), "the scale delta is added");
    }

    static void OffsetComposition()
    {
        var a = new BoneOffset(new Vector3(1, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f), new Vector3(0.1f));
        var b = new BoneOffset(new Vector3(0, 2, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f), new Vector3(0.2f));
        var both = a.Then(b);
        Assertions.Check(Near(both.Position, new Vector3(1, 2, 0)) && Near(both.Scale, new Vector3(0.3f)), "moves and scale deltas add");
        Assertions.Check(Near(both.Rotation, a.Rotation * b.Rotation), "turns multiply in order");
        var current = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f);
        Assertions.Check(Near(both.ApplyRotation(current), b.ApplyRotation(a.ApplyRotation(current))), "applying the sum equals applying one then the other");
        Assertions.Check(a.Then(BoneOffset.Identity) == a with { Rotation = Quaternion.Normalize(a.Rotation) }, "the identity leaves an offset as it was");
    }

    static void EulerRoundTrip()
    {
        Vector3[] cases = [new(0, 0, 0), new(30, 0, 0), new(0, 45, 0), new(0, 0, -60), new(20, -70, 110), new(-89, 10, 5), new(45, 170, -170)];
        foreach (var degrees in cases)
        {
            var back = BoneOffset.ToEuler(BoneOffset.FromEuler(degrees));
            Assertions.Check(Near(back, degrees, 1e-2f), $"euler {degrees} round trip");
        }
        Assertions.Check(Near(BoneOffset.FromEuler(new Vector3(0, 90, 0)), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)), "Y is a turn about the Y axis");
        Assertions.Check(Near(BoneOffset.FromEuler(new Vector3(90, 0, 0)), Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2)), "X is a turn about the X axis");
        var straightUp = BoneOffset.FromEuler(new Vector3(90, 30, 0));
        Assertions.Check(Near(BoneOffset.FromEuler(BoneOffset.ToEuler(straightUp)), straightUp), "pitch at 90 still gives back the same turn");
    }

    static void OffsetValidity()
    {
        Assertions.Check(BoneOffset.Identity.IsValid, "identity is valid");
        Assertions.Check(!(BoneOffset.Identity with { Position = new Vector3(float.NaN, 0, 0) }).IsValid, "NaN is invalid");
        Assertions.Check(!(BoneOffset.Identity with { Rotation = new Quaternion(0, 0, 0, 2) }).IsValid, "a non-unit rotation is invalid");
    }

    static void StoreKeys()
    {
        var store = new EditStore();
        var neck = new BoneKey(201, SkeletonSlot.Body, 0, "j_kubi");
        var turn = BoneOffset.FromParts(Vector3.Zero, new Vector3(0, 20, 0), Vector3.Zero);
        Assertions.Check(store.Set(neck, turn) && store.Count == 1 && store.Get(neck) == turn, "set and get by name");
        Assertions.Check(store.Get(neck with { Partial = 1 }).IsIdentity && store.Get(neck with { Slot = SkeletonSlot.MainHand }).IsIdentity
            && store.Get(neck with { ObjectIndex = 202 }).IsIdentity, "partial, slot and actor are part of the key");
        var bigger = BoneOffset.FromParts(Vector3.Zero, new Vector3(0, 40, 0), Vector3.Zero);
        store.Set(neck, bigger);
        Assertions.Check(store.Count == 1 && store.Get(neck) == bigger, "a new edit replaces the old one");
        Assertions.Check(store.Set(neck, BoneOffset.Identity) && store.Count == 0, "an identity edit removes it");
        Assertions.Check(!store.Set(neck, BoneOffset.Identity with { Scale = new Vector3(float.PositiveInfinity) }) && store.Count == 0, "an invalid edit is refused");
        Assertions.Check(!store.Set(neck with { Bone = "" }, turn), "a nameless bone is refused");
        Assertions.Check(!store.Set(neck with { Slot = (SkeletonSlot)7 }, turn) && !store.Set(neck with { Partial = -1 }, turn)
            && !store.Set(neck with { ObjectIndex = -1 }, turn) && store.Count == 0, "a slot that doesn't exist or a negative index is refused");
        var before = store.Snapshot;
        store.Set(neck, turn);
        Assertions.Check(before.Length == 0 && store.Snapshot.Length == 1, "a snapshot never changes once handed out");
    }

    static void StoreClearing()
    {
        var store = new EditStore();
        var move = BoneOffset.Identity with { Position = Vector3.UnitY };
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "j_kubi"), move);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 1, "j_f_face"), move);
        store.Set(new BoneKey(202, SkeletonSlot.Body, 0, "j_kubi"), move);
        Assertions.Check(store.ClearActor(201) == 2 && store.Count == 1 && store.Snapshot[0].Key.ObjectIndex == 202, "clearing an actor keeps the others");
        Assertions.Check(store.ClearActor(201) == 0, "clearing it again finds nothing");
        Assertions.Check(store.Clear(new BoneKey(202, SkeletonSlot.Body, 0, "j_kubi")) && store.Count == 0, "clear one bone");
        store.Set(new BoneKey(203, SkeletonSlot.Prop, 0, "n_root"), move);
        Assertions.Check(store.ClearAll() == 1 && store.Count == 0, "clear all");
    }

    static void StoreOrder()
    {
        var store = new EditStore();
        var move = BoneOffset.Identity with { Position = Vector3.UnitX };
        store.Set(new BoneKey(202, SkeletonSlot.Body, 0, "a"), move);
        store.Set(new BoneKey(201, SkeletonSlot.MainHand, 0, "a"), move);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 1, "a"), move);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "b"), move);
        store.Set(new BoneKey(201, SkeletonSlot.Body, 0, "a"), move);
        var keys = store.Snapshot.Select(edit => edit.Key).ToArray();
        Assertions.Check(keys.SequenceEqual([
            new BoneKey(201, SkeletonSlot.Body, 0, "a"), new BoneKey(201, SkeletonSlot.Body, 0, "b"), new BoneKey(201, SkeletonSlot.Body, 1, "a"),
            new BoneKey(201, SkeletonSlot.MainHand, 0, "a"), new BoneKey(202, SkeletonSlot.Body, 0, "a")]), "ordered by actor, slot, partial, then name, so the writer walks runs");
    }

    static void PhysicsDecisions()
    {
        byte[] originalAt = [0x0F, 0x11, 0x48, 0x10];
        byte[] originalBefore = [0x0F, 0x11, 0x00];
        byte[] nopsAt = [0x90, 0x90, 0x90, 0x90];
        byte[] nopsBefore = [0x90, 0x90, 0x90];
        Assertions.Check(PhysicsSite.Classify(originalAt, originalBefore) == PhysicsSiteBytes.Original, "the game's bytes are original");
        Assertions.Check(PhysicsSite.Classify(nopsAt, nopsBefore) == PhysicsSiteBytes.Frozen, "single-byte NOPs at both places are another plugin's");
        Assertions.Check(PhysicsSite.Classify(PhysicsSite.NopAtMatch, PhysicsSite.NopBefore) == PhysicsSiteBytes.Ours, "our long NOPs are ours");
        Assertions.Check(PhysicsSite.Classify(PhysicsSite.NopAtMatch, nopsBefore) == PhysicsSiteBytes.Unknown, "half ours is unknown");
        Assertions.Check(PhysicsSite.Classify(nopsAt, originalBefore) == PhysicsSiteBytes.Unknown, "half frozen is unknown");
        Assertions.Check(PhysicsSite.Classify([0x0F, 0x11, 0x48, 0x18], originalBefore) == PhysicsSiteBytes.Unknown, "changed code is unknown");
        Assertions.Check(PhysicsSite.Classify([0x90, 0x90], nopsBefore) == PhysicsSiteBytes.Unknown, "a short read is unknown");
        Assertions.Check(PhysicsSite.CanFreeze(PhysicsSiteBytes.Original) && !PhysicsSite.CanFreeze(PhysicsSiteBytes.Frozen)
            && !PhysicsSite.CanFreeze(PhysicsSiteBytes.Unknown), "patch only the game's bytes; another plugin's NOPs are left alone");
        Assertions.Check(PhysicsSite.CanRevert(PhysicsSiteBytes.Ours), "our NOPs still there: restore");
        Assertions.Check(!PhysicsSite.CanRevert(PhysicsSiteBytes.Frozen), "someone else's NOPs: don't restore");
        Assertions.Check(!PhysicsSite.CanRevert(PhysicsSiteBytes.Original) && !PhysicsSite.CanRevert(PhysicsSiteBytes.Unknown),
            "ours replaced by someone else: don't write");
        Assertions.Check(PhysicsSite.OriginalAtMatch.Length == 4 && PhysicsSite.OriginalBefore.Length == 3 && PhysicsSite.SecondOffset == -9, "patch sizes and offset");
        Assertions.Check(PhysicsSite.NopAtMatch.Length == 4 && PhysicsSite.NopBefore.Length == 3, "our NOPs are as long as what they replace");
    }

    static void Ring()
    {
        var ring = new SampleRing<int>(3);
        Assertions.Check(ring.Latest(5).Count == 0, "empty");
        ring.Add(1);
        ring.Add(2);
        Assertions.Check(ring.Latest(5).SequenceEqual([1, 2]), "oldest first");
        ring.Add(3);
        ring.Add(4);
        Assertions.Check(ring.Count == 3 && ring.Latest(3).SequenceEqual([2, 3, 4]), "keeps the newest when full");
        Assertions.Check(ring.Latest(2).SequenceEqual([3, 4]), "a limit takes the newest");
        ring.Clear();
        Assertions.Check(ring.Count == 0 && ring.Latest(3).Count == 0, "clear");
    }

    static void IndexByName()
    {
        var partial = PartialSkeleton.Build(0, default, "", ["n_root", "j_kosi", "j_kosi"], [-1, 0, 0], -1, -1);
        Assertions.Check(partial.IndexOf("j_kosi") == 1 && partial.IndexOf("n_root") == 0 && partial.IndexOf("nope") == -1, "bone index by name, first one wins");
    }
}
