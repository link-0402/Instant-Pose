using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// The game side of <see cref="SlappyAlign"/> over the pose session: GPose's own motion freeze, the model transform overrides
/// (<see cref="ModelTransformService"/>, never <c>GameObject.SetPosition</c>) with their undo steps, and the body bones as the bone links read
/// them. A frame counts as drawn once the pose writer ran in it. Framework thread only.
/// </summary>
/// <param name="busy">Why an actor can't be moved now for an edit outside the gestures (a field being typed in, a scene load), or null.</param>
/// <param name="locked">Whether the actor at an object index isn't ours to move or freeze (a GPose Together stand-in); null while none is.</param>
internal sealed unsafe class SlappyAlignBody(PoseSession session, Func<string?> busy, Func<int, bool>? locked = null) : IAlignBody
{
    public bool InGPose => session.GPose.IsGPosing;

    public long Frame => session.Writer.Frames;

    public string? Blocked =>
        !InGPose ? "Enter GPose first." :
        session.Gestures.Active != null || session.Gestures.Group is { Yields: false } ? "Finish the current edit first." : busy();

    public bool Yield() => session.Gestures.Yield();

    public ActorId? Find(int actor) => session.Tracker.Find(actor) is { } pose && session.Tracker.Validate(pose) != null ? new ActorId(actor, pose.Address) : null;

    public bool Allowed(int actor) => AnimationPlayer.SlappyPairs(Character(actor));

    public bool Locked(int actor) => locked?.Invoke(actor) == true;

    public bool CanMove(int actor) => !Locked(actor) && Place(actor) != null;

    // An actor whose freeze marker a status add cleared for a moment is frozen all the same.
    public bool IsFrozen(int actor) =>
        GPoseService.MotionFrozen(Character(actor)) || (Find(actor) is { } id && session.StatusGame.Thawing(id));

    public bool SetFrozen(int actor, bool frozen) =>
        IsFrozen(actor) == frozen || (GPoseService.ToggleMotionFreeze(Character(actor)) && IsFrozen(actor) == frozen);

    public ActorTransform? Place(int actor) =>
        session.Tracker.Find(actor) is not { } pose ? null
        : session.Transforms.Get(actor) is { } model ? model.Value
        : session.Transforms.Waiting(actor) ?? session.Models.Read(pose);

    public ModelPose? Model(int actor) => session.Transforms.Get(actor);

    public bool Move(int actor, ActorTransform place) => session.Tracker.Find(actor) is { } pose && session.Models.Set(pose, place);

    // Written to the game by the model service's next tick.
    public void Restore(int actor, ModelPose? model) => session.Transforms.Restore(actor, model);

    public Vector3? Bone(int actor, string name) => Find(actor) is { } id ? session.Bones?.Bone(id, name)?.Position : null;

    public void PushUndo(int actor, ModelPose? before) => session.History.PushModel(actor, before, session.Transforms.Get(actor));

    private Character* Character(int actor) => session.Tracker.Find(actor) is { } pose ? session.Tracker.Validate(pose) : null;
}
