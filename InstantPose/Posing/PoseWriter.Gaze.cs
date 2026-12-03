using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using FFXIVClientStructs.Havok.Animation.Rig;
using InstantPose.Game;
using RenderSkeleton = FFXIVClientStructs.FFXIV.Client.Graphics.Render.Skeleton;

namespace InstantPose.Posing;

/// <summary>One actor's last frame of the gaze overlay: the writer's frame, whether it turned any bone, the turns in degrees, and why it couldn't, or null.</summary>
internal readonly record struct GazeWrite(long Frame, bool Wrote, GazeTurns Turns, string? Problem);

/// <summary>
/// The gaze overlay: each frame, after an aimed actor's base pose is copied and before its edits are written, its back, neck and head are
/// turned toward the spot (<see cref="GazeRig"/>), then its eyes (<see cref="GazeEyes"/>), each set as a model rotation carried to the
/// children. No edit holds it (the gestures convert against the base pose without it): the game poses the bones again each frame, so the turn
/// holds only while the gaze is published, whether motion is frozen or not, and stops the frame it isn't. The edits written after it add on
/// top. Per actor, only the side a spot near straight behind turns to is kept (<see cref="GazeSides"/>), dropped with the gaze. Framework thread only.
/// </summary>
internal sealed unsafe partial class PoseWriter
{
    private static readonly IReadOnlyDictionary<nint, GazeAim> NoAims = new Dictionary<nint, GazeAim>();
    private static readonly Comparison<(int At, BoneOffset Offset)> ByAt = (a, b) => a.At.CompareTo(b.At);

    private readonly Dictionary<int, GazeRigs> gazeRigs = [];
    private readonly Dictionary<int, GazeWrite> gazeResults = [];
    private readonly List<(int At, BoneOffset Offset)> gazeEdits = [];
    private readonly List<int> gazeGone = [];
    private readonly GazeFrame gazeFrame = new();
    private IReadOnlyDictionary<nint, GazeAim> gazeAims = NoAims;

    /// <summary>Actors the gaze turned, since start and in the last frame.</summary>
    public long GazeActorsWritten { get; private set; }

    public int GazeLastFrameActors { get; private set; }

    /// <summary>Aimed actors skipped: not tracked, not valid, or their body changed since the tick.</summary>
    public long GazeSkips { get; private set; }

    /// <summary>The aims the overlay turns toward from the next frame, by character address (<see cref="ActorGazes"/>); what it kept of an actor no longer aimed goes.</summary>
    public void PublishGaze(IReadOnlyDictionary<nint, GazeAim> aims)
    {
        gazeAims = aims;
        gazeGone.Clear();
        foreach (var index in gazeResults.Keys.Concat(gazeRigs.Keys))
            if (!Aimed(index))
                gazeGone.Add(index);
        foreach (var index in gazeGone)
        {
            gazeResults.Remove(index);
            gazeRigs.Remove(index);
        }
    }

    /// <summary>The actor's last frame of the overlay, or null when it had none since it was aimed.</summary>
    public GazeWrite? GazeWritten(int objectIndex) => gazeResults.TryGetValue(objectIndex, out var write) ? write : null;

    private bool Aimed(int objectIndex)
    {
        foreach (var aim in gazeAims.Values)
            if (aim.ObjectIndex == objectIndex)
                return true;
        return false;
    }

    /// <summary>This frame's gaze on the actor's body: its rigs, kept while its skeleton's partials stay, and the spot in the body's model space.</summary>
    private GazeFrame GazeFor(int objectIndex, SlotSkeleton slot, RenderSkeleton* render, GazeAim aim)
    {
        var body = slot.Model.Partial(0);
        var eyes = GazeEyes.In(slot.Model);
        if (!gazeRigs.TryGetValue(objectIndex, out var rigs) || rigs.Body != body || rigs.EyePartial != eyes)
            gazeRigs[objectIndex] = rigs = new GazeRigs(body, eyes);
        var place = render->Transform;
        gazeFrame.Rigs = rigs;
        gazeFrame.Parts = aim.Parts;
        gazeFrame.Aim = GazeRig.ToModel(aim.Point, place.Position, place.Rotation, place.Scale);
        gazeFrame.Turns = default;
        return gazeFrame;
    }

    /// <summary>The gaze's turn of one partial, before its base pose is copied: the back, neck and head in the body, the eyes in theirs. True when a bone turned.</summary>
    private bool GazePartial(GazeFrame gaze, SlotSkeleton slot, RenderSkeleton* render, int partial, hkaPose* pose, PartialSkeleton known, BoneEdit[] edits,
        int start, int end)
    {
        var turned = false;
        if (partial == 0 && gaze.Rigs.Rig is { } rig && (gaze.Parts & (GazeParts.Body | GazeParts.Head)) != 0)
            turned |= TurnBody(gaze, rig, pose, known, edits, start, end);
        if (gaze.Rigs.Eyes is { } eyes && (gaze.Parts & GazeParts.Eyes) != 0 && partial == gaze.Rigs.EyePartial!.Index)
            turned |= TurnEyes(gaze, eyes, slot, render, partial, pose, known, edits, start, end);
        return turned;
    }

    /// <summary>The partial's edits on a gaze chain's bones (<paramref name="bones"/>: each chain place's index in the partial), by chain place, parents first.</summary>
    private Span<(int At, BoneOffset Offset)> GazeEdits(ImmutableArray<int> bones, PartialSkeleton known, BoneEdit[] edits, int start, int end)
    {
        gazeEdits.Clear();
        for (var i = start; i < end; i++)
            if (known.IndexOf(edits[i].Key.Bone) is var index and >= 0 && bones.IndexOf(index) is var place and >= 0)
                gazeEdits.Add((place, edits[i].Offset));
        gazeEdits.Sort(ByAt);
        return CollectionsMarshal.AsSpan(gazeEdits);
    }

    private bool TurnBody(GazeFrame gaze, GazeRig rig, hkaPose* pose, PartialSkeleton known, BoneEdit[] edits, int start, int end)
    {
        var model = SkeletonReader.ModelSpace(pose, out var count);
        if (model == null || count != known.Bones.Length)
            return false;
        Span<MotionTransform> live = stackalloc MotionTransform[rig.Bones.Length];
        for (var k = 0; k < live.Length; k++)
        {
            if ((uint)rig.Bones[k] >= (uint)count)
                return false;
            live[k] = SkeletonReader.Transform(model[rig.Bones[k]]);
        }
        // The edits on the chain: those above the turned bones are played before the solve, so the aim holds under them.
        var chainEdits = GazeEdits(rig.Bones, known, edits, start, end);
        Span<(int Bone, Quaternion Rotation)> writes = stackalloc (int, Quaternion)[3];
        var turns = rig.Solve(live, chainEdits, gaze.Aim, gaze.Parts, ref gaze.Rigs.Sides, writes, out var written);
        gaze.Turns = gaze.Turns with { Body = turns.Body, Head = turns.Head };
        for (var w = 0; w < written; w++)
            SetRotation(pose, writes[w].Bone, writes[w].Rotation);
        return written > 0;
    }

    private bool TurnEyes(GazeFrame gaze, GazeEyes eyes, SlotSkeleton slot, RenderSkeleton* render, int partial, hkaPose* pose, PartialSkeleton known,
        BoneEdit[] edits, int start, int end)
    {
        var model = SkeletonReader.ModelSpace(pose, out var count);
        if (model == null || count != known.Bones.Length)
            return false;
        Span<MotionTransform> live = stackalloc MotionTransform[eyes.Bones.Length];
        for (var k = 0; k < live.Length; k++)
        {
            if ((uint)eyes.Bones[k] >= (uint)count)
                return false;
            live[k] = SkeletonReader.Transform(model[eyes.Bones[k]]);
        }
        // The body bone this partial's j_kao takes after the edits (Reparent): the eyes are aimed for the face as it will stand.
        MotionTransform? bodyHead = null;
        if (partial != 0 && known.Bones[eyes.Bones[eyes.HeadAt]] is { IsPartialRoot: true, Parent: { PartialIndex: 0 } parent })
        {
            var body = LivePose(render, slot.Model.Partial(0));
            var bodyCount = 0;
            var bodyModel = body != null ? SkeletonReader.ModelSpace(body, out bodyCount) : null;
            if (bodyModel == null || parent.Index >= bodyCount)
                return false;
            bodyHead = SkeletonReader.Transform(bodyModel[parent.Index]);
        }
        var rig = gaze.Rigs.Rig!;
        // The edits between the j_kao and the eyes are played before the solve, so the eyes aim right under them.
        var chainEdits = GazeEdits(eyes.Bones, known, edits, start, end);
        var degrees = eyes.Solve(live, chainEdits, bodyHead, gaze.Aim, rig.HeadForward, rig.HeadUp, out var left, out var right);
        if (degrees == null)
            return false;
        gaze.Turns = gaze.Turns with { Eyes = degrees };
        SetRotation(pose, eyes.LeftIndex, left);
        SetRotation(pose, eyes.RightIndex, right);
        return true;
    }

    /// <summary>The actor's frame of the overlay, kept for the Bridge.</summary>
    private void GazeDone(int objectIndex, GazeFrame gaze, bool turned)
    {
        gazeResults[objectIndex] = new GazeWrite(Frames, turned, gaze.Turns, gaze.Rigs.Problem);
        if (!turned)
            return;
        GazeActorsWritten++;
        GazeLastFrameActors++;
    }

    /// <summary>Sets a bone's model rotation, its children carried with it (Havok's propagate), as an edit's turn is set.</summary>
    private static void SetRotation(hkaPose* pose, int index, Quaternion rotation)
    {
        var bone = pose->AccessBoneModelSpace(index, hkaPose.PropagateOrNot.Propagate);
        bone->Rotation.X = rotation.X;
        bone->Rotation.Y = rotation.Y;
        bone->Rotation.Z = rotation.Z;
        bone->Rotation.W = rotation.W;
    }

    /// <summary>One actor's gaze rigs for the partials they were built from: the body's chain and the eyes, or why not.</summary>
    private sealed class GazeRigs
    {
        public GazeRigs(PartialSkeleton? body, PartialSkeleton? eyePartial)
        {
            Body = body;
            EyePartial = eyePartial;
            Rig = GazeRig.Build(body?.Description, out var problem);
            if (Rig != null && eyePartial != null)
                Eyes = GazeEyes.Build(eyePartial.Description, Rig.HeadForward, out problem);
            Problem = problem;
        }

        public PartialSkeleton? Body { get; }

        public PartialSkeleton? EyePartial { get; }

        public GazeRig? Rig { get; }

        public GazeEyes? Eyes { get; }

        /// <summary>Why the body or the eyes can't be turned, or null.</summary>
        public string? Problem { get; }

        /// <summary>The sides the back and head keep near straight behind; gone with the rigs when the actor's gaze goes.</summary>
        public GazeSides Sides;
    }

    /// <summary>One actor's gaze for the slot being written: reused, framework thread only.</summary>
    private sealed class GazeFrame
    {
        public GazeRigs Rigs = null!;
        public GazeParts Parts;
        public Vector3 Aim;
        public GazeTurns Turns;

        /// <summary>Whether the gaze turns bones in the partial: the body's chain in partial 0, the eyes in theirs.</summary>
        public bool Covers(int partial) =>
            partial == 0 && Rigs.Rig != null && (Parts & (GazeParts.Body | GazeParts.Head)) != 0 ||
            Rigs.Eyes != null && (Parts & GazeParts.Eyes) != 0 && partial == Rigs.EyePartial!.Index;
    }
}
