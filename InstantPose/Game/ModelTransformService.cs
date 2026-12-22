using System.Numerics;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// Puts each actor's model transform (<see cref="ActorTransforms"/>) on its body draw object. Adapted from Brio's
/// <c>Game/Posing/ModelTransformService.cs</c> and <c>Capabilities/Posing/ModelPosingCapability.cs</c>: the draw object's position, rotation
/// and scale are written, the game's <c>GameObject.SetPosition</c> is hooked so a GPose move of an overridden actor puts the override back
/// instead (Brio skips the game's function then, so the object's own position, the original, stays), and a reset writes the original
/// back. Brio re-applies after its redraw event; there is none here, so every tick puts the override back where the draw object lost it,
/// and a new draw object (a redraw) gives a fresh original first. Each write checks that the actor still sits at its index and that its
/// body draw object is the one the tracker read this tick; an original goes back only to the object and draw object it was taken from.
/// Framework thread only, the detour included (a call from another thread runs the game's function untouched).
/// </summary>
internal sealed unsafe class ModelTransformService : IDisposable
{
    private readonly ActorTracker tracker;
    private readonly IObjectTable objects;
    private readonly ActorTransforms store;
    private readonly Func<bool> gposing;
    private readonly IPluginLog log;
    private readonly Hook<GameObject.Delegates.SetPosition>? setPositionHook;

    // Where each override was last written: the character and its body draw object, as identities, and where the game had the character itself.
    private readonly Dictionary<int, (nint Address, nint DrawObject, Vector3 Position, float Rotation)> written = [];

    public ModelTransformService(ActorTracker tracker, IObjectTable objects, ActorTransforms store, Func<bool> gposing, HookFactory hooks, IPluginLog log)
    {
        this.tracker = tracker;
        this.objects = objects;
        this.store = store;
        this.gposing = gposing;
        this.log = log;
        // An undo of a step whose override is gone takes the actor's original from where the game has it now.
        store.GamePlace = objectIndex => tracker.Find(objectIndex) is { } actor ? Read(actor) : null;
        setPositionHook = hooks.FromAddress<GameObject.Delegates.SetPosition>(SetPositionHook, (nint)GameObject.Addresses.SetPosition.Value, SetPositionDetour);
        hooks.Enable(SetPositionHook, setPositionHook);
    }

    public HookStatus SetPositionHook { get; } = new("GameObject SetPosition", "ClientStructs GameObject address");

    /// <summary>Overrides written back after the game moved or lost them, since the plugin started.</summary>
    public long Reapplied { get; private set; }

    /// <summary>The actor's model transform as the game has it now (its body draw object), or null when it can't be read.</summary>
    public ActorTransform? Read(ActorPose actor)
    {
        var body = Body(actor, out _);
        return body != null ? ReadFrom(body) : null;
    }

    /// <summary>Sets the actor's override (its original read from the game the first time) and writes it now. False when refused.</summary>
    public bool Set(ActorPose actor, ActorTransform value)
    {
        var body = Body(actor, out var character);
        if (body == null || !store.Set(actor.ObjectIndex, ReadFrom(body), value))
            return false;
        Write(actor.ObjectIndex, character, body, store.Get(actor.ObjectIndex)!.Value.Value);
        return true;
    }

    /// <summary>
    /// Called every framework tick after the tracker's: writes back the originals of overrides taken away, then puts every override on its
    /// actor's draw object where it isn't (a redraw first takes the new draw object's place as the original).
    /// </summary>
    public void Tick()
    {
        foreach (var (objectIndex, original) in store.TakeRestores())
            WriteBack(objectIndex, original);
        if (!gposing() || store.Count == 0)
            return;
        foreach (var objectIndex in store.Actors.ToArray())
        {
            var actor = tracker.Find(objectIndex);
            if (actor == null)
                continue;
            var body = Body(actor, out var character);
            if (body == null)
                continue;
            if (written.TryGetValue(objectIndex, out var last) && last.DrawObject != (nint)body)
            {
                // A character that hasn't moved keeps its original's place: the new body may stand without its draw offset yet.
                var fresh = ReadFrom(body);
                store.Reoriginate(objectIndex, last.Address == (nint)character && last.Position == (Vector3)character->GameObject.Position &&
                    last.Rotation == character->GameObject.Rotation
                    ? store.Get(objectIndex)!.Value.Original with { Scale = fresh.Scale }
                    : fresh);
            }
            var value = store.Get(objectIndex)!.Value.Value;
            if (ReadFrom(body) != value)
            {
                Write(objectIndex, character, body, value);
                Reapplied++;
            }
            else
                written[objectIndex] = At(character, body);
        }
    }

    /// <summary>
    /// Every frame after the game's own update, before it is rendered: an override the game took off in this frame goes back on, as it does in the frame it
    /// shows a redrawn body (one frame at the original place, measured). Only on a body <see cref="Tick"/> has seen, which keeps the originals.
    /// </summary>
    public void Late()
    {
        if (!gposing() || store.Count == 0)
            return;
        foreach (var objectIndex in store.Actors)
        {
            var actor = tracker.Find(objectIndex);
            var body = actor != null ? Body(actor, out _) : null;
            if (body == null || !written.TryGetValue(objectIndex, out var last) || last.DrawObject != (nint)body)
                continue;
            var value = store.Get(objectIndex)!.Value.Value;
            if (ReadFrom(body) == value)
                continue;
            (body->DrawObject.Object.Position, body->DrawObject.Object.Rotation, body->DrawObject.Object.Scale) = (value.Position, value.Rotation, value.Scale);
            CarrySkeleton(body);
            Reapplied++;
        }
    }

    /// <summary>
    /// The body's place on the skeleton the game renders it from; the game copies it there itself, but earlier in the frame than <see cref="Late"/>. Not the
    /// size: the skeleton's has the character's height in it.
    /// </summary>
    public static void CarrySkeleton(CharacterBase* body)
    {
        if (body->Skeleton == null)
            return;
        var place = &body->DrawObject.Object;
        (body->Skeleton->Transform.Position, body->Skeleton->Transform.Rotation) = (place->Position, place->Rotation);
    }

    /// <summary>Takes every override away and writes the originals back now, as when GPose ends or the plugin unloads.</summary>
    public void RestoreAll()
    {
        store.ResetAll();
        foreach (var (objectIndex, original) in store.TakeRestores())
            WriteBack(objectIndex, original);
        written.Clear();
    }

    /// <summary>The actor stopped being tracked: its override is forgotten, nothing is written.</summary>
    public void Forget(int objectIndex)
    {
        store.Forget(objectIndex);
        written.Remove(objectIndex);
    }

    /// <summary>The actor's body draw object when the actor still sits at its index and the draw object is the one the tracker read.</summary>
    private CharacterBase* Body(ActorPose actor, out Character* character)
    {
        character = tracker.Validate(actor);
        if (character == null)
            return null;
        var body = ActorPose.ResolveSlot(character, SkeletonSlot.Body);
        return body != null && (nint)body == actor.Body.DrawObject ? body : null;
    }

    private static ActorTransform ReadFrom(CharacterBase* body)
    {
        var place = &body->DrawObject.Object;
        return new ActorTransform(place->Position, place->Rotation, place->Scale);
    }

    private static (nint, nint, Vector3, float) At(Character* character, CharacterBase* body) =>
        ((nint)character, (nint)body, character->GameObject.Position, character->GameObject.Rotation);

    private void Write(int objectIndex, Character* character, CharacterBase* body, ActorTransform value)
    {
        var place = &body->DrawObject.Object;
        place->Position = value.Position;
        place->Rotation = value.Rotation;
        place->Scale = value.Scale;
        written[objectIndex] = At(character, body);
    }

    /// <summary>Writes an original back to the object and draw object it was taken from, when both are still there.</summary>
    private void WriteBack(int objectIndex, ActorTransform original)
    {
        if (!written.Remove(objectIndex, out var last) || objects.GetObjectAddress(objectIndex) != last.Address)
            return;
        var gameObject = (GameObject*)last.Address;
        if (!gameObject->IsCharacter())
            return;
        var body = ActorPose.ResolveSlot((Character*)gameObject, SkeletonSlot.Body);
        if (body == null || (nint)body != last.DrawObject)
            return;
        var place = &body->DrawObject.Object;
        place->Position = original.Position;
        place->Rotation = original.Rotation;
        place->Scale = original.Scale;
    }

    private void SetPositionDetour(GameObject* gameObject, float x, float y, float z)
    {
        var overridden = false;
        try
        {
            SetPositionHook.Record();
            if (Environment.CurrentManagedThreadId == HookStatus.FrameworkThreadId && gposing() && store.Count > 0)
            {
                foreach (var actor in tracker.Actors)
                {
                    if (actor.Address != (nint)gameObject || store.Get(actor.ObjectIndex) is not { } pose)
                        continue;
                    var body = Body(actor, out var character);
                    if (body != null)
                    {
                        Write(actor.ObjectIndex, character, body, pose.Value);
                        overridden = true;
                    }
                    break;
                }
            }
        }
        catch (Exception error)
        {
            SetPositionHook.Fail(error, log);
        }
        if (!overridden)
            setPositionHook!.OriginalDisposeSafe(gameObject, x, y, z);
    }

    public void Dispose()
    {
        store.GamePlace = null;
        setPositionHook?.Dispose();
        SetPositionHook.MarkDisposed();
    }
}
