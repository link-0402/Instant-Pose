using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using InstantPose.Game;
using RenderSkeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace InstantPose.Posing;

/// <summary>
/// Writes the stored bone edits into the live poses, once per frame from the <c>UpdateBonePhysics</c> detour, after the
/// game's own update: ride-along, on top of whatever the game posed this frame, with no frozen pose and no stored
/// baseline. Adapted from Brio's <c>SkeletonService.BeginSkeletonUpdate</c>, <c>ApplySnapshot</c> and
/// <c>ReparentPartials</c>. Each pose is fetched again with <c>GetHavokPose(0)</c> and checked against the identity the
/// tracker read this tick; an actor whose draw object or skeleton changed since then is skipped for the frame.
/// Framework thread only (a call from any other thread is counted and skipped).
/// </summary>
internal sealed unsafe class PoseWriter(ActorTracker tracker, EditStore store)
{
    public const int ProbeSamples = 60;

    private static readonly Comparison<(int Index, BoneOffset Offset)> ByIndex = (a, b) => a.Index.CompareTo(b.Index);

    private readonly List<(int Index, BoneOffset Offset)> partialEdits = [];

    /// <summary>Frames the writer ran in GPose.</summary>
    public long Frames { get; private set; }

    public long ActorsWritten { get; private set; }

    public long BonesWritten { get; private set; }

    /// <summary>Edited partials skipped: gone, no pose, no bones, or rebuilt since the tick read them.</summary>
    public long SkippedPartials { get; private set; }

    /// <summary>Edited actors skipped: not tracked, no longer at their index, or their draw object changed.</summary>
    public long SkippedActors { get; private set; }

    /// <summary>Edits whose bone name the partial doesn't have.</summary>
    public long MissingBones { get; private set; }

    /// <summary>Edits on a slot the actor has nothing in (no weapon drawn, no ornament), skipped each frame.</summary>
    public long AbsentSlotEdits { get; private set; }

    public long OffThreadSkips { get; private set; }

    public int LastFrameActors { get; private set; }

    public int LastFrameBones { get; private set; }

    /// <summary>The bone measured before and after each frame's writes, or null.</summary>
    public BoneKey? Probe { get; private set; }

    public SampleRing<ProbeSample> ProbeRing { get; } = new(ProbeSamples);

    public void SetProbe(BoneKey? probe)
    {
        Probe = probe;
        ProbeRing.Clear();
    }

    /// <summary>Called from the detour after the game's update, in GPose only.</summary>
    public void Write()
    {
        if (Environment.CurrentManagedThreadId != HookStatus.FrameworkThreadId)
        {
            OffThreadSkips++;
            return;
        }
        Frames++;
        LastFrameActors = 0;
        LastFrameBones = 0;

        var probe = Probe;
        Vector3 beforePosition = default, beforeScale = default;
        var beforeRotation = Quaternion.Identity;
        var probed = probe.HasValue && ReadBone(probe.Value, out beforePosition, out beforeRotation, out beforeScale);

        var edits = store.Snapshot;
        var start = 0;
        while (start < edits.Length)
        {
            var end = start;
            var objectIndex = edits[start].Key.ObjectIndex;
            while (end < edits.Length && edits[end].Key.ObjectIndex == objectIndex)
                end++;
            var actor = tracker.Find(objectIndex);
            var character = actor != null ? tracker.Validate(actor) : null;
            if (character == null || !WriteActor(actor!, character, edits, start, end))
                SkippedActors++;
            else
            {
                ActorsWritten++;
                LastFrameActors++;
            }
            start = end;
        }

        if (probed && ReadBone(probe!.Value, out var afterPosition, out var afterRotation, out var afterScale))
            ProbeRing.Add(new ProbeSample(Frames, beforePosition, beforeRotation, beforeScale, afterPosition, afterRotation, afterScale));
    }

    /// <summary>Writes one actor's edits, slot by slot. False when a slot changed since the tick and the actor was skipped.</summary>
    private bool WriteActor(ActorPose actor, Character* character, BoneEdit[] edits, int start, int end)
    {
        // Check every edited slot first, so an actor half-way through a redraw is left alone as a whole.
        for (var i = start; i < end; i++)
        {
            if (i > start && edits[i].Key.Slot == edits[i - 1].Key.Slot)
                continue;
            var slot = actor.Slots[(int)edits[i].Key.Slot];
            var chara = ActorPose.ResolveSlot(character, slot.Slot);
            // A slot that is empty now and was empty at the tick (no weapon drawn, no ornament) is skipped below.
            if (chara == null && slot.DrawObject == 0)
                continue;
            if (chara == null || (nint)chara != slot.DrawObject || (nint)chara->Skeleton != slot.RenderSkeleton || chara->Skeleton == null)
                return false;
        }

        var slotStart = start;
        while (slotStart < end)
        {
            var slotEnd = slotStart;
            var slotKind = edits[slotStart].Key.Slot;
            while (slotEnd < end && edits[slotEnd].Key.Slot == slotKind)
                slotEnd++;
            var slot = actor.Slots[(int)slotKind];
            var chara = ActorPose.ResolveSlot(character, slotKind);
            if (chara == null)
            {
                AbsentSlotEdits += slotEnd - slotStart;
            }
            else
            {
                WriteSlot(slot, chara->Skeleton, edits, slotStart, slotEnd);
                Reparent(slot, chara->Skeleton);
            }
            slotStart = slotEnd;
        }
        return true;
    }

    private void WriteSlot(SlotSkeleton slot, RenderSkeleton* render, BoneEdit[] edits, int start, int end)
    {
        var partialCount = SkeletonReader.PartialCount(render);
        var partialStart = start;
        while (partialStart < end)
        {
            var partialEnd = partialStart;
            var partialIndex = edits[partialStart].Key.Partial;
            while (partialEnd < end && edits[partialEnd].Key.Partial == partialIndex)
                partialEnd++;
            var known = slot.Model.Partial(partialIndex);
            var pose = partialIndex < partialCount ? LivePose(render, known) : null;
            if (pose == null)
            {
                SkippedPartials++;
                partialStart = partialEnd;
                continue;
            }

            // Parents before children, as Brio walks bones in index order, so a parent's change reaches the child first.
            partialEdits.Clear();
            for (var i = partialStart; i < partialEnd; i++)
            {
                var index = known!.IndexOf(edits[i].Key.Bone);
                if (index < 0)
                    MissingBones++;
                else
                    partialEdits.Add((index, edits[i].Offset));
            }
            partialEdits.Sort(ByIndex);
            foreach (var (index, offset) in partialEdits)
            {
                Apply(pose, index, offset);
                BonesWritten++;
                LastFrameBones++;
            }
            partialStart = partialEnd;
        }
    }

    /// <summary>
    /// Brio's <c>ApplySnapshot</c>: move, then turn, each carried to the children (Havok's propagate), then scale on
    /// the bone alone (Brio's default components). A zero part is skipped.
    /// </summary>
    private static void Apply(hkaPose* pose, int index, BoneOffset offset)
    {
        if (offset.Position != Vector3.Zero)
        {
            var bone = pose->AccessBoneModelSpace(index, hkaPose.PropagateOrNot.Propagate);
            var position = offset.ApplyPosition(SkeletonReader.Position(*bone));
            bone->Translation.X = position.X;
            bone->Translation.Y = position.Y;
            bone->Translation.Z = position.Z;
        }
        if (offset.Rotation != Quaternion.Identity)
        {
            var bone = pose->AccessBoneModelSpace(index, hkaPose.PropagateOrNot.Propagate);
            var rotation = offset.ApplyRotation(SkeletonReader.Rotation(*bone));
            bone->Rotation.X = rotation.X;
            bone->Rotation.Y = rotation.Y;
            bone->Rotation.Z = rotation.Z;
            bone->Rotation.W = rotation.W;
        }
        if (offset.Scale != Vector3.Zero)
        {
            var bone = pose->AccessBoneModelSpace(index, hkaPose.PropagateOrNot.DontPropagate);
            var scale = offset.ApplyScale(SkeletonReader.Scale(*bone));
            bone->Scale.X = scale.X;
            bone->Scale.Y = scale.Y;
            bone->Scale.Z = scale.Z;
        }
    }

    /// <summary>
    /// Brio's <c>ReparentPartials</c>: each partial's root takes the model transform of the body bone it hangs from
    /// (the face's and hair's <c>j_kao</c> follow the body's), carried to its children.
    /// </summary>
    private void Reparent(SlotSkeleton slot, RenderSkeleton* render)
    {
        var partialCount = SkeletonReader.PartialCount(render);
        var bodyKnown = slot.Model.Partial(0);
        var body = partialCount > 0 ? LivePose(render, bodyKnown) : null;
        if (body == null)
            return;
        for (var p = 1; p < partialCount; p++)
        {
            var known = slot.Model.Partial(p);
            if (known == null || known.RootBones.Count == 0)
                continue;
            var pose = LivePose(render, known);
            if (pose == null)
                continue;
            foreach (var root in known.RootBones)
            {
                if (root.Parent is not { PartialIndex: 0 } parent || parent.Index >= bodyKnown!.Bones.Length)
                    continue;
                var source = *body->AccessBoneModelSpace(parent.Index, hkaPose.PropagateOrNot.DontPropagate);
                var target = pose->AccessBoneModelSpace(root.Index, hkaPose.PropagateOrNot.Propagate);
                target->Translation = source.Translation;
                target->Rotation = source.Rotation;
                target->Scale = source.Scale;
            }
        }
    }

    /// <summary>
    /// The partial's pose this frame when it still matches what the tick read (<paramref name="known"/>): same Havok
    /// skeleton, same bone count, bones present. Null otherwise.
    /// </summary>
    private static hkaPose* LivePose(RenderSkeleton* render, PartialSkeleton? known)
    {
        if (known == null || known.Bones.Length == 0)
            return null;
        var pose = render->PartialSkeletons[known.Index].GetHavokPose(0);
        var havok = SkeletonReader.Readable(pose);
        if (havok == null || (nint)havok != known.Identity.HavokSkeleton || havok->Bones.Length != known.Identity.BoneCount)
            return null;
        return pose;
    }

    /// <summary>A bone's model-space transform right now, through the same checks as the writes.</summary>
    private bool ReadBone(BoneKey key, out Vector3 position, out Quaternion rotation, out Vector3 scale)
    {
        position = default;
        rotation = Quaternion.Identity;
        scale = default;
        var actor = tracker.Find(key.ObjectIndex);
        var character = actor != null ? tracker.Validate(actor) : null;
        if (character == null)
            return false;
        var slot = actor!.Slots[(int)key.Slot];
        var chara = ActorPose.ResolveSlot(character, key.Slot);
        if (chara == null || (nint)chara != slot.DrawObject || (nint)chara->Skeleton != slot.RenderSkeleton)
            return false;
        var render = chara->Skeleton;
        if (key.Partial >= SkeletonReader.PartialCount(render))
            return false;
        var known = slot.Model.Partial(key.Partial);
        var pose = LivePose(render, known);
        var index = known?.IndexOf(key.Bone) ?? -1;
        if (pose == null || index < 0)
            return false;
        var model = SkeletonReader.ModelSpace(pose, out var count);
        if (model == null || index >= count)
            return false;
        position = SkeletonReader.Position(model[index]);
        rotation = SkeletonReader.Rotation(model[index]);
        scale = SkeletonReader.Scale(model[index]);
        return true;
    }
}

/// <summary>A probed bone's model-space transform just before and just after one frame's writes.</summary>
internal readonly record struct ProbeSample(long Frame, Vector3 BeforePosition, Quaternion BeforeRotation, Vector3 BeforeScale,
    Vector3 AfterPosition, Quaternion AfterRotation, Vector3 AfterScale);
