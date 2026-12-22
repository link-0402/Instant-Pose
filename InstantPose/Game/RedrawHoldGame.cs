using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Playback.Control.Default;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The game behind <see cref="RedrawHold"/>. Every call finds the actor through the tracker again and touches it only while it still sits at its
/// index with its address. A clip's time is <c>hkaDefaultAnimationControl.LocalTime</c>, on the controls of every partial skeleton in both
/// animated-skeleton buffers, as <see cref="AnimationPlayer"/> reads the body's; a control is written only in the tick it was read in, and only if
/// it is still in one of those lists. Framework thread only.
/// </summary>
internal sealed unsafe class RedrawHoldGame(ActorTracker tracker, ActorTransforms transforms, AnimationPlayer animations, AnimationFit fit, Func<bool> gposing) : IRedrawHoldGame
{
    // Counts past these are taken for unreadable, as AnimationPlayer's.
    private const int MaximumPartials = 32, MaximumControls = 64;

    private readonly List<HeldClip> live = [];

    public bool InGPose => gposing();

    public IEnumerable<LookActor> Actors => tracker.Actors.Select(actor => new LookActor(actor.ObjectIndex, actor.Address));

    public void Read(LookActor actor, HeldState into)
    {
        into.Clips.Clear();
        if (ReadPlace(actor, into, out var tracked) is var character && character == null)
            return;
        var ids = character->Timeline.TimelineSequencer.TimelineIds;
        for (var slot = 0; slot < HeldState.Slots; slot++)
            into.Timelines[slot] = ids[slot];
        var playing = animations.Playing(tracked!);
        into.Play = new HeldPlay(playing?.Body ?? 0, playing?.Overlay ?? 0, playing?.Plays ?? 0, animations.Starting(tracked!));

        if (into.Body == HeldBody.None || !AnimationFit.BodyFinal(character) || AnimationFit.PartialSize(character, 0) is not { } size)
            return;
        var body = ActorPose.ResolveSlot(character, SkeletonSlot.Body);
        var raceSex = body->GetModelType() == CharacterBase.ModelType.Human ? ((Human*)body)->RaceSexId : (ushort)0;
        into.Kind = (size.Bones, size.Floats, raceSex);
        ReadClips(body, into.Clips);
        into.Body = HeldBody.Final;
    }

    public void ReadPlace(LookActor actor, HeldState into) => ReadPlace(actor, into, out _);

    private Character* ReadPlace(LookActor actor, HeldState into, out ActorPose? tracked)
    {
        into.Body = HeldBody.Gone;
        var character = CharacterAt(actor, out tracked);
        if (character == null)
            return null;
        into.ObjectPosition = character->GameObject.Position;
        into.ObjectRotation = character->GameObject.Rotation;
        into.Offset = character->GameObject.DrawOffset;
        into.Overridden = transforms.Get(actor.ObjectIndex) != null;
        into.Body = HeldBody.None;
        var body = ActorPose.ResolveSlot(character, SkeletonSlot.Body);
        if (body == null)
            return character;
        into.Body = HeldBody.Drawn;
        into.Identity = ((nint)body, (nint)body->Skeleton);
        into.Position = body->DrawObject.Object.Position;
        into.Rotation = body->DrawObject.Object.Rotation;
        return character;
    }

    public void SetPlace(LookActor actor, Vector3 position, Quaternion rotation)
    {
        var body = ActorPose.ResolveSlot(CharacterAt(actor, out _), SkeletonSlot.Body);
        if (body == null)
            return;
        body->DrawObject.Object.Position = position;
        body->DrawObject.Object.Rotation = rotation;
        ModelTransformService.CarrySkeleton(body);
    }

    public bool PlayTimeline(LookActor actor, ushort timeline)
    {
        var character = CharacterAt(actor, out _);
        if (character == null || !fit.Fits(actor.ObjectIndex, character, timeline))
            return false;
        character->Timeline.TimelineSequencer.PlayTimeline(timeline);
        return true;
    }

    public void SetTime(LookActor actor, HeldClip clip, float time)
    {
        var body = ActorPose.ResolveSlot(CharacterAt(actor, out _), SkeletonSlot.Body);
        if (body == null)
            return;
        live.Clear();
        ReadClips(body, live);
        foreach (var now in live)
            if (now.Control == clip.Control && now.Duration == clip.Duration)
            {
                ((hkaDefaultAnimationControl*)now.Control)->LocalTime = Math.Clamp(time, 0, now.Duration);
                return;
            }
    }

    private Character* CharacterAt(LookActor actor, out ActorPose? tracked)
    {
        tracked = tracker.Find(actor.ObjectIndex);
        return tracked != null && tracked.Address == actor.Address ? tracker.Validate(tracked) : null;
    }

    /// <summary>Every live control with an animation of a readable length, each once.</summary>
    private static void ReadClips(CharacterBase* body, List<HeldClip> into)
    {
        var skeleton = body->Skeleton;
        if (skeleton == null || skeleton->PartialSkeletonCount is <= 0 or > MaximumPartials || skeleton->PartialSkeletons == null)
            return;
        for (var partial = 0; partial < skeleton->PartialSkeletonCount; partial++)
            for (var buffer = 0; buffer < 2; buffer++)
            {
                var animated = skeleton->PartialSkeletons[partial].GetHavokAnimatedSkeleton(buffer);
                if (animated == null)
                    continue;
                var controls = animated->AnimationControls;
                if (controls.Length is < 0 or > MaximumControls || controls.Length > 0 && controls.Data == null)
                    continue;
                for (var i = 0; i < controls.Length; i++)
                {
                    var control = controls[i].Value;
                    if (control == null || control->Binding.ptr == null || control->Binding.ptr->Animation.ptr == null || Holds(into, (nint)control))
                        continue;
                    var duration = control->Binding.ptr->Animation.ptr->Duration;
                    if (float.IsFinite(duration) && duration > 0 && float.IsFinite(control->LocalTime))
                        into.Add(new HeldClip((nint)control, partial, control->LocalTime, duration, control->Weight, control->PlaybackSpeed));
                }
            }
    }

    private static bool Holds(List<HeldClip> clips, nint control)
    {
        foreach (var clip in clips)
            if (clip.Control == control)
                return true;
        return false;
    }
}
