using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.Havok.Animation.Rig;
using FFXIVClientStructs.Havok.Common.Base.Math.QsTransform;
using InstantPose.Game;
using FrameworkTask = FFXIVClientStructs.FFXIV.Client.System.Framework.Task;
using RenderSkeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace InstantPose.Posing;

/// <summary>
/// Writes the stored bone edits into the live poses, once per frame from the <c>UpdateBonePhysics</c> detour, after the
/// game's own update: ride-along, on top of whatever the game posed this frame, with no frozen pose and no stored
/// baseline. Adapted from Brio's <c>SkeletonService.BeginSkeletonUpdate</c>, <c>ApplySnapshot</c> and
/// <c>ReparentPartials</c>. Each pose is fetched again with <c>GetHavokPose(0)</c> and checked against the identity the
/// tracker read this tick; an actor whose draw object or skeleton changed since then is skipped for the frame.
/// For every partial with edits or watched in <see cref="PoseCaptures"/>, the model-space pose is copied out just
/// before the partial's edits (the base pose) and again after the actor's writes (the final pose); nothing is read for
/// the other partials. After every actor is written, the weapons, prop and ornament of each edited actor are moved to where their bone
/// now is (Brio's <c>ReparentAttachments</c>), so a weapon follows an edited hand. An actor with a gaze gets the gaze's turn after its
/// base pose is copied and before its edits are written (<c>PoseWriter.Gaze.cs</c>), so the edits add on top and none is converted against it. Framework thread only (a call from any other thread is
/// counted and skipped); the session runs it in GPose only.
/// </summary>
internal sealed unsafe partial class PoseWriter(ActorTracker tracker, EditStore store, PoseCaptures captures)
{
    public const int ProbeSamples = 60;

    private static readonly SkeletonSlot[] AllSlots = Enum.GetValues<SkeletonSlot>();
    private static readonly Comparison<(int Index, BoneOffset Offset)> ByIndex = (a, b) => a.Index.CompareTo(b.Index);

    private readonly List<(int Index, BoneOffset Offset)> partialEdits = [];

    /// <summary>This frame's actors: each one's object index and its run in the edit snapshot, empty for one only watched.</summary>
    private readonly List<(int ObjectIndex, int Start, int End)> visits = [];

    /// <summary>This frame's written actors with edits and their characters (as addresses, checked this frame), whose attachments follow.</summary>
    private readonly List<(ActorPose Actor, nint Character)> followers = [];

    /// <summary>The partials of the slot being written whose base pose was copied, waiting for their final pose.</summary>
    private readonly List<PoseCapture> pending = [];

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

    /// <summary>Attachment updates run (a weapon, prop or ornament moved to its bone), since the plugin started.</summary>
    public long AttachRuns { get; private set; }

    public int LastFrameAttachRuns { get; private set; }

    /// <summary>Attachments not updated because their attach data didn't name the slot's own skeleton and an owner.</summary>
    public long AttachSkips { get; private set; }

    /// <summary>Attachment updates that threw, and the last error.</summary>
    public long AttachErrors { get; private set; }

    public string? LastAttachError { get; private set; }

    /// <summary>The bone measured before and after each frame's writes, or null.</summary>
    public BoneKey? Probe { get; private set; }

    public SampleRing<ProbeSample> ProbeRing { get; } = new(ProbeSamples);

    public void SetProbe(BoneKey? probe)
    {
        Probe = probe;
        ProbeRing.Clear();
    }

    /// <summary>Runs at the end of each frame's <see cref="Write"/>, on the framework thread only: the bone links follow the bones as now written.</summary>
    public Action? AfterWrite { get; set; }

    /// <summary>Called from the detour after the game's update, in GPose only.</summary>
    public void Write()
    {
        if (Environment.CurrentManagedThreadId != HookStatus.FrameworkThreadId)
        {
            OffThreadSkips++;
            return;
        }
        Frames++;
        captures.Frame = Frames;
        LastFrameActors = 0;
        LastFrameBones = 0;
        LastFrameAttachRuns = 0;
        GazeLastFrameActors = 0;
        followers.Clear();

        var probe = Probe;
        var before = MotionTransform.Identity;
        var probed = probe.HasValue && ReadLive(probe.Value, out before);

        var edits = store.Snapshot;
        visits.Clear();
        var start = 0;
        while (start < edits.Length)
        {
            var end = start;
            var objectIndex = edits[start].Key.ObjectIndex;
            while (end < edits.Length && edits[end].Key.ObjectIndex == objectIndex)
                end++;
            visits.Add((objectIndex, start, end));
            start = end;
        }
        if (captures.Watched.Count > 0)
        {
            foreach (var key in captures.Watched)
                if (!Visiting(key.ObjectIndex))
                    visits.Add((key.ObjectIndex, 0, 0));
        }
        // An actor with a gaze is written even with no edit.
        if (gazeAims.Count > 0)
        {
            foreach (var aim in gazeAims.Values)
                if (!Visiting(aim.ObjectIndex))
                    visits.Add((aim.ObjectIndex, 0, 0));
        }

        foreach (var (objectIndex, first, last) in visits)
        {
            var edited = last > first;
            var actor = tracker.Find(objectIndex);
            var character = actor != null ? tracker.Validate(actor) : null;
            var aim = actor != null ? ActorGazes.For(gazeAims, true, actor.Address, objectIndex) : null;
            var gazed = false;
            if (character == null || !WriteActor(actor!, character, edits, first, last, aim, out gazed))
            {
                if (edited)
                    SkippedActors++;
                if (aim != null)
                    GazeSkips++;
                continue;
            }
            if (edited)
            {
                ActorsWritten++;
                LastFrameActors++;
            }
            // A turned back carries the arms, so the weapons follow it as they follow an edited hand.
            if (edited || gazed)
                followers.Add((actor!, (nint)character));
        }
        foreach (var (actor, character) in followers)
            FollowBones(actor, (Character*)character);

        if (probed && ReadLive(probe!.Value, out var after))
            ProbeRing.Add(new ProbeSample(Frames, before.Position, before.Rotation, before.Scale, after.Position, after.Rotation, after.Scale));
        AfterWrite?.Invoke();
    }

    /// <summary>
    /// Writes one actor's gaze (<paramref name="aim"/>, on the body) and edits and copies out its captured partials, slot by slot. False when
    /// an edited slot, or the body with a gaze, changed since the tick and the actor was skipped. <paramref name="gazed"/>: the gaze turned it.
    /// </summary>
    private bool WriteActor(ActorPose actor, Character* character, BoneEdit[] edits, int start, int end, GazeAim? aim, out bool gazed)
    {
        gazed = false;
        // Check every edited slot first, so an actor half-way through a redraw is left alone as a whole.
        for (var i = start; i < end; i++)
        {
            if (i > start && edits[i].Key.Slot == edits[i - 1].Key.Slot)
                continue;
            if (Changed(actor, character, edits[i].Key.Slot))
                return false;
        }
        if (aim != null && Changed(actor, character, SkeletonSlot.Body))
            return false;

        // Edits are ordered by slot, as the slots are listed.
        var slotEnd = start;
        foreach (var slotKind in AllSlots)
        {
            var slotStart = slotEnd;
            while (slotEnd < end && edits[slotEnd].Key.Slot == slotKind)
                slotEnd++;
            var edited = slotEnd > slotStart;
            var slotAim = slotKind == SkeletonSlot.Body ? aim : null;
            if (!edited && slotAim == null && !captures.IsWatched(actor.ObjectIndex, slotKind))
                continue;
            var slot = actor.Slots[(int)slotKind];
            var chara = ActorPose.ResolveSlot(character, slotKind);
            if (chara == null)
            {
                AbsentSlotEdits += slotEnd - slotStart;
                continue;
            }
            // A slot that is only watched wasn't checked above: one that changed since the tick is just not read.
            if (!edited && slotAim == null && ((nint)chara != slot.DrawObject || (nint)chara->Skeleton != slot.RenderSkeleton || chara->Skeleton == null))
                continue;
            if (WriteSlot(actor.ObjectIndex, slot, chara->Skeleton, edits, slotStart, slotEnd, slotAim))
                gazed = true;
        }
        return true;
    }

    /// <summary>
    /// Whether the actor's slot changed since the tick read it; a slot that is empty now and was empty then (no weapon drawn, no ornament)
    /// hasn't, and is skipped when written.
    /// </summary>
    private static bool Changed(ActorPose actor, Character* character, SkeletonSlot slotKind)
    {
        var slot = actor.Slots[(int)slotKind];
        var chara = ActorPose.ResolveSlot(character, slotKind);
        if (chara == null && slot.DrawObject == 0)
            return false;
        return chara == null || (nint)chara != slot.DrawObject || (nint)chara->Skeleton != slot.RenderSkeleton || chara->Skeleton == null;
    }

    /// <summary>
    /// Writes one slot's gaze and edits partial by partial: each edited or watched partial's base pose is copied, then the gaze's turn written
    /// (<paramref name="aim"/>, the body only) and the turned base copied, then the edits written. Then sets the partial roots on the body
    /// (when anything was written) and copies the final poses. True when the gaze turned the slot.
    /// </summary>
    private bool WriteSlot(int objectIndex, SlotSkeleton slot, RenderSkeleton* render, BoneEdit[] edits, int start, int end, GazeAim? aim)
    {
        var partialCount = SkeletonReader.PartialCount(render);
        pending.Clear();
        var gaze = aim is { } wanted ? GazeFor(objectIndex, slot, render, wanted) : null;
        var gazed = false;
        var i = start;
        for (var p = 0; p < partialCount; p++)
        {
            var runStart = i;
            while (i < end && edits[i].Key.Partial == p)
                i++;
            var key = new PartialKey(objectIndex, slot.Slot, p);
            var gazePartial = gaze != null && gaze.Covers(p);
            if (runStart == i && !gazePartial && !captures.IsWatched(key))
                continue;
            var known = slot.Model.Partial(p);
            var pose = LivePose(render, known);
            if (pose == null)
            {
                if (i > runStart)
                    SkippedPartials++;
                continue;
            }
            // The base pose the gestures convert against is copied before the gaze, so no edit holds its turn; the edits are written after it.
            var capture = runStart == i && !captures.IsWatched(key) ? null : captures.For(key, known!);
            var copied = capture != null && Copy(pose, capture.Base);
            var turned = gazePartial && GazePartial(gaze!, slot, render, p, pose, known!, edits, runStart, i);
            gazed |= turned;
            if (capture == null)
                continue;
            capture.GazeTurned = turned && Copy(pose, capture.GazeBase);
            if (copied)
                pending.Add(capture);
            if (i > runStart)
                WritePartial(pose, known!, edits, runStart, i);
        }
        // Edits on partials the skeleton doesn't have now, one count per partial.
        while (i < end)
        {
            var partial = edits[i].Key.Partial;
            while (i < end && edits[i].Key.Partial == partial)
                i++;
            SkippedPartials++;
        }
        // The face and hair follow a head the gaze turned, and the eyes were aimed for the face as it then stands.
        if (end > start || gazed)
            Reparent(slot, render);
        if (gaze != null)
            GazeDone(objectIndex, gaze, gazed);
        foreach (var capture in pending)
        {
            var pose = LivePose(render, capture.Partial);
            if (pose != null && Copy(pose, capture.Final))
                capture.Frame = Frames;
        }
        return gazed;
    }

    private void WritePartial(hkaPose* pose, PartialSkeleton known, BoneEdit[] edits, int start, int end)
    {
        // Parents before children, as Brio walks bones in index order, so a parent's change reaches the child first.
        partialEdits.Clear();
        for (var i = start; i < end; i++)
        {
            var index = known.IndexOf(edits[i].Key.Bone);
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
    }

    /// <summary>
    /// Brio's <c>ReparentAttachments</c> (<c>Game/Posing/SkeletonService.cs</c>): runs the attachment's own update of each non-body draw
    /// object, which places it on the bone it hangs from as that bone is now. ClientStructs has the <c>Attach</c> struct at
    /// <c>CharacterBase + 0xD8</c> but names nothing before its 0x50; Brio's layout (<c>Game/Actor/Interop/BrioCharacterBase.cs</c>) has a
    /// <c>Task</c> at its start, whose <c>Execute(null)</c> Brio calls. Each slot passes the writer's identity checks, and its attach data
    /// must name the slot's own skeleton and an owner. A managed exception is caught and counted (an access violation wouldn't be).
    /// </summary>
    private void FollowBones(ActorPose actor, Character* character)
    {
        foreach (var slotKind in AllSlots)
        {
            if (slotKind == SkeletonSlot.Body)
                continue;
            var slot = actor.Slots[(int)slotKind];
            var chara = ActorPose.ResolveSlot(character, slotKind);
            if (chara == null || (nint)chara != slot.DrawObject || chara->Skeleton == null || (nint)chara->Skeleton != slot.RenderSkeleton)
                continue;
            var attach = &chara->Attach;
            if (attach->TargetSkeleton != chara->Skeleton || attach->OwnerSkeleton == null)
            {
                AttachSkips++;
                continue;
            }
            try
            {
                ((FrameworkTask*)attach)->Execute(null);
                AttachRuns++;
                LastFrameAttachRuns++;
            }
            catch (Exception error)
            {
                AttachErrors++;
                LastAttachError = error.Message;
            }
        }
    }

    /// <summary>Copies the pose's model-space transforms into <paramref name="into"/>; false when they can't be read or the count differs.</summary>
    private static bool Copy(hkaPose* pose, MotionTransform[] into)
    {
        var model = SkeletonReader.ModelSpace(pose, out var count);
        if (model == null || count != into.Length)
            return false;
        for (var b = 0; b < count; b++)
            into[b] = SkeletonReader.Transform(model[b]);
        return true;
    }

    private bool Visiting(int objectIndex)
    {
        foreach (var visit in visits)
            if (visit.ObjectIndex == objectIndex)
                return true;
        return false;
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

    /// <summary>A bone's model-space transform right now, through the same checks as the writes. Framework thread only.</summary>
    public bool ReadLive(BoneKey key, out MotionTransform transform) => ReadLive(key, out transform, out _);

    /// <summary>
    /// A bone's model-space transform right now, through the same checks as the writes, and where its skeleton stands in the world
    /// (<paramref name="place"/>: model space is scaled, turned, then moved by it). Framework thread only.
    /// </summary>
    public bool ReadLive(BoneKey key, out MotionTransform transform, out MotionTransform place)
    {
        transform = MotionTransform.Identity;
        place = MotionTransform.Identity;
        var actor = tracker.Find(key.ObjectIndex);
        var character = actor != null ? tracker.Validate(actor) : null;
        if (character == null)
            return false;
        var slot = actor!.Slots[(int)key.Slot];
        var chara = ActorPose.ResolveSlot(character, key.Slot);
        if (chara == null || (nint)chara != slot.DrawObject || (nint)chara->Skeleton != slot.RenderSkeleton || chara->Skeleton == null)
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
        transform = SkeletonReader.Transform(model[index]);
        var world = render->Transform;
        place = new MotionTransform(world.Position, world.Rotation, world.Scale);
        return true;
    }

    /// <summary>
    /// Where one actor's slot skeleton stands in the world (its render skeleton's transform, <see cref="ReadLive(BoneKey, out MotionTransform, out MotionTransform)"/>'s
    /// place), through the same checks as the writes; no pose is read. Framework thread only.
    /// </summary>
    public bool ReadPlace(int objectIndex, SkeletonSlot slotKind, out MotionTransform place)
    {
        place = MotionTransform.Identity;
        var actor = tracker.Find(objectIndex);
        var character = actor != null ? tracker.Validate(actor) : null;
        if (character == null)
            return false;
        var slot = actor!.Slots[(int)slotKind];
        var chara = ActorPose.ResolveSlot(character, slotKind);
        if (chara == null || (nint)chara != slot.DrawObject || (nint)chara->Skeleton != slot.RenderSkeleton || chara->Skeleton == null)
            return false;
        var world = chara->Skeleton->Transform;
        place = new MotionTransform(world.Position, world.Rotation, world.Scale);
        return true;
    }

    /// <summary>
    /// Every partial of one actor's slot read live into <paramref name="into"/>, through the same checks as the writes,
    /// and where its skeleton stands. False, with <paramref name="into"/> cleared, when the slot isn't as the tracker last
    /// saw it. Framework thread only (the posing window and the overlay read at draw time).
    /// </summary>
    public bool ReadLive(int objectIndex, SkeletonSlot slotKind, LiveSlot into)
    {
        into.Clear();
        var actor = tracker.Find(objectIndex);
        var character = actor != null ? tracker.Validate(actor) : null;
        if (character == null)
            return false;
        var slot = actor!.Slots[(int)slotKind];
        var chara = ActorPose.ResolveSlot(character, slotKind);
        if (chara == null || (nint)chara != slot.DrawObject || (nint)chara->Skeleton != slot.RenderSkeleton || chara->Skeleton == null)
            return false;
        var render = chara->Skeleton;
        var partialCount = SkeletonReader.PartialCount(render);
        into.Begin(slot.Model, partialCount);
        for (var p = 0; p < partialCount; p++)
        {
            var known = slot.Model.Partial(p);
            var pose = LivePose(render, known);
            if (pose == null)
                continue;
            var model = SkeletonReader.ModelSpace(pose, out var count);
            if (model == null || count != known!.Bones.Length)
                continue;
            var transforms = into.Fill(p, count);
            for (var b = 0; b < count; b++)
                transforms[b] = SkeletonReader.Transform(model[b]);
        }
        var place = render->Transform;
        into.Place(place.Position, place.Rotation, place.Scale);
        return true;
    }
}

/// <summary>A probed bone's model-space transform just before and just after one frame's writes.</summary>
internal readonly record struct ProbeSample(long Frame, Vector3 BeforePosition, Quaternion BeforeRotation, Vector3 BeforeScale,
    Vector3 AfterPosition, Quaternion AfterRotation, Vector3 AfterScale);
