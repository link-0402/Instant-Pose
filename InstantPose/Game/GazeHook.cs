using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using InstantPose.Camera;
using InstantPose.Posing;
using ObjectKind = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;

namespace InstantPose.Game;

/// <summary>
/// The game side of <see cref="ActorGazes"/>: Brio's look-at hook (<c>Game/Actor/ActorLookAtService.cs</c>, GPL-3.0). The game calls the
/// hooked function once per look-at container per frame; for a GPose actor with a gaze, the detour first calls the game's look-at function
/// once per part (body 0, head 1, eyes 2) with a spot in the world, then the game's own function, as Brio's does. Both addresses come from
/// Brio's signatures and are found at start: without either, the hook isn't made, <see cref="HookProblem"/> says why and every gaze is refused.
/// The detour reads only the aims <see cref="ActorGazes"/> published (an immutable set, swapped whole); with none, or outside GPose, it calls the
/// game's function and nothing else. It acts only on a container that is its owner's own look-at container (Ktisis's address check,
/// <c>Scene/Modules/Actors/ActorModule.cs</c> <c>ControlGazeDetour</c>, GPL-3.0) and whose owner sits at the index the aim was made for.
/// Ktisis's two signatures are scanned too, never hooked or called, to compare with Brio's (p3-map open check 5). Framework thread only, but
/// for the detour.
/// </summary>
internal sealed unsafe class GazeHook : IGazeGame, IDisposable
{
    // Brio's signatures (ActorLookAtService.cs, lines 50 and 53), unchanged: the look-at function, and the call in the per-container loop.
    private const string LookAtSignature = "E8 ?? ?? ?? ?? 8B D7 48 8B CB E8 ?? ?? ?? ?? 41 ?? ?? 8B D7 48 ?? ?? 48 ?? ?? ?? ?? 48 83 ?? ?? 5F";
    private const string LookAtLoopSignature = "E8 ?? ?? ?? ?? 48 83 C3 08 48 83 EF 01 75 CF 48 ?? ?? ?? ?? 48";

    // Ktisis's (ActorModule.cs, lines 233 and 237): scanned for the comparison only.
    private const string KtisisLookAtSignature = "E8 ?? ?? ?? ?? 8B D6 48 8B CF E8 ?? ?? ?? ?? EB 2A";
    private const string KtisisLookAtLoopSignature = "E8 ?? ?? ?? ?? 48 83 C3 08 48 83 EF 01 75 CF";

    private static readonly IReadOnlyDictionary<nint, GazeAim> NoAims = new Dictionary<nint, GazeAim>();

    private delegate nint LookAtLoopDelegate(nint container);

    /// <summary>
    /// ClientStructs' <c>CharacterLookAtTargetParam</c> (0x28 bytes) with its spot, which ClientStructs keeps internal as <c>Unk10</c>: the type
    /// at +0x08 and the spot at +0x10, as Brio's <c>LookAtTarget</c> and Ktisis's <c>Gaze</c> (<c>Structs/Actors/ActorGaze.cs</c>) lay it out.
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 0x28)]
    private struct LookAtTarget
    {
        [FieldOffset(0x08)] public CharacterLookAtTargetParam.TargetInfoType Type;
        [FieldOffset(0x10)] public Vector3 Position;
    }

    private readonly ActorTracker tracker;
    private readonly PoseWriter writer;
    private readonly Func<bool> gposing;
    private readonly IPluginLog log;
    private readonly delegate* unmanaged<CharacterLookAtController*, LookAtTarget*, uint, nint, void> lookAt;
    private readonly Hook<LookAtLoopDelegate>? hook;
    // What the detour aims, swapped whole by the tick; read on whatever thread the game runs the loop.
    private volatile IReadOnlyDictionary<nint, GazeAim> published = NoAims;
    private long applied;
    private long appliedAtRoll;

    public GazeHook(ActorTracker tracker, PoseWriter writer, Func<bool> gposing, ISigScanner scanner, HookFactory hooks, IPluginLog log)
    {
        this.tracker = tracker;
        this.writer = writer;
        this.gposing = gposing;
        this.log = log;
        var module = scanner.Module.BaseAddress;
        KtisisLookAtOffset = scanner.TryScanText(KtisisLookAtSignature, out var ktisisLookAt) ? ktisisLookAt - module : null;
        KtisisLoopOffset = scanner.TryScanText(KtisisLookAtLoopSignature, out var ktisisLoop) ? ktisisLoop - module : null;
        // The function first: the hook is never made without it.
        if (!scanner.TryScanText(LookAtSignature, out var function) || function == 0)
        {
            Hook.MarkUnavailable("look-at function signature not found");
            log.Warning($"{Hook.Name}: the look-at function's signature wasn't found; gaze is off.");
            return;
        }
        lookAt = (delegate* unmanaged<CharacterLookAtController*, LookAtTarget*, uint, nint, void>)function;
        LookAtOffset = function - module;
        hook = hooks.FromSignature<LookAtLoopDelegate>(Hook, LookAtLoopSignature, Detour);
        hooks.Enable(Hook, hook);
    }

    public HookStatus Hook { get; } = new("Look-at loop (gaze)", "Brio signature");

    /// <summary>The look-at function Brio's signature found, relative to the game module, or null.</summary>
    public nint? LookAtOffset { get; }

    /// <summary>Where Ktisis's look-at function signature lands, or null when it isn't found.</summary>
    public nint? KtisisLookAtOffset { get; }

    /// <summary>Where Ktisis's look-at loop signature lands, or null when it isn't found.</summary>
    public nint? KtisisLoopOffset { get; }

    /// <summary>Look-at function calls the detour made, since start and between the last two ticks.</summary>
    public long AppliedTotal => Interlocked.Read(ref applied);

    public int AppliedLastFrame { get; private set; }

    public bool InGPose => gposing();

    public string? HookProblem => Hook.State == HookState.Installed ? null : Hook.Reason ?? Hook.State.ToString().ToLowerInvariant();

    public bool Tracked(ActorId actor) => actor.Address != 0 && tracker.FindAddress(actor.Address)?.ObjectIndex == actor.ObjectIndex;

    /// <summary>
    /// Brio's rule (<c>ActorDynamicPoseCapability.CreateIfEligible</c>, GPL-3.0: <c>IBattleChara</c>, which Dalamud makes for a player
    /// character or a battle NPC only): ClientStructs types the look-at controller's owner as a <c>BattleChara</c>, and Ktisis aims other
    /// kinds with no part but "all". Minions, mounts, ornaments and other NPCs are refused.
    /// </summary>
    public string? Refusal(ActorId actor)
    {
        var character = CharacterOf(actor);
        if (character == null)
            return $"Object {actor.ObjectIndex} isn't a valid character now.";
        var kind = character->GameObject.ObjectKind;
        return kind is ObjectKind.Pc or ObjectKind.BattleNpc
            ? null
            : $"Gaze works on player characters and battle NPCs only, as Brio offers it; this actor is a {kind}.";
    }

    public Vector3? CameraPosition => GameCamera.Read() is { } camera ? GameCamera.Position(camera.View) : null;

    public Vector3? AimPoint(ActorId actor)
    {
        if (tracker.FindAddress(actor.Address) is not { } pose || pose.ObjectIndex != actor.ObjectIndex)
            return null;
        var character = tracker.Validate(pose);
        if (character == null)
            return null;
        var drawn = character->GameObject.DrawObject;
        var feet = drawn != null ? drawn->Object.Position : character->GameObject.Position;
        return GazeRules.AimPoint(BoneWorld(pose, "j_f_eye_l"), BoneWorld(pose, "j_f_eye_r"), BoneWorld(pose, "j_kao"), feet);
    }

    /// <summary>A spot one metre ahead of the actor's eyes, along its facing, or null when it can't be read.</summary>
    public Vector3? Ahead(ActorId actor) =>
        AimPoint(actor) is { } eyes && tracker.FindAddress(actor.Address) is { RootValid: true } pose ? GazeRules.Ahead(eyes, pose.Rotation) : null;

    public void Publish(IReadOnlyDictionary<nint, GazeAim> aims) => published = aims;

    /// <summary>Once a tick: the look-at calls made since the last one.</summary>
    public void Roll()
    {
        var now = AppliedTotal;
        AppliedLastFrame = (int)Math.Min(int.MaxValue, now - appliedAtRoll);
        appliedAtRoll = now;
    }

    /// <summary>The actor's body, head and eyes look-at targets as the game holds them now (type and the spot at +0x10), or null. Framework thread.</summary>
    public (CharacterLookAtTargetParam.TargetInfoType Type, Vector3 Position)[]? PartsNow(ActorId actor)
    {
        var character = CharacterOf(actor);
        if (character == null)
            return null;
        var parameters = character->LookAt.Controller.Params;
        var parts = new (CharacterLookAtTargetParam.TargetInfoType, Vector3)[3];
        for (var i = 0; i < parts.Length; i++)
        {
            var target = (LookAtTarget*)Unsafe.AsPointer(ref parameters[i].TargetParam);
            parts[i] = (target->Type, target->Position);
        }
        return parts;
    }

    private Character* CharacterOf(ActorId actor) =>
        tracker.FindAddress(actor.Address) is { } pose && pose.ObjectIndex == actor.ObjectIndex ? tracker.Validate(pose) : null;

    /// <summary>A body bone's place in the world as last drawn (after the writer), or null.</summary>
    private Vector3? BoneWorld(ActorPose pose, string name)
    {
        if (!pose.RootValid || pose.Body.Model.FirstVisible(name) is not { } bone)
            return null;
        if (!writer.ReadLive(new BoneKey(pose.ObjectIndex, SkeletonSlot.Body, bone.PartialIndex, name), out var transform))
            return null;
        return Vector3.Transform(transform.Position, PoseGizmo.World(pose.Position, pose.Rotation, pose.Scale));
    }

    private nint Detour(nint container)
    {
        try
        {
            Hook.Record();
            var aims = published;
            if (aims.Count != 0 && container != 0 && gposing())
            {
                var owner = ((ContainerInterface*)container)->OwnerObject;
                // Brio's owner, with Ktisis's check that this is the owner's own look-at container: one aim per actor, never another container.
                if (owner != null && (nint)(&owner->LookAt) == container &&
                    ActorGazes.For(aims, true, (nint)owner, owner->GameObject.ObjectIndex) is { } aim)
                    Aim(owner, aim);
            }
        }
        catch (Exception error)
        {
            Hook.Fail(error, log);
        }
        return hook!.OriginalDisposeSafe(container);
    }

    /// <summary>Brio's calls, in its order: body (0), head (1), eyes (2), each with the spot; a part past the controller's own count is skipped.</summary>
    private void Aim(Character* owner, GazeAim aim)
    {
        var controller = &owner->LookAt.Controller;
        if ((aim.Parts & GazeParts.Body) != 0)
            Call(controller, 0, aim.Point);
        if ((aim.Parts & GazeParts.Head) != 0)
            Call(controller, 1, aim.Point);
        if ((aim.Parts & GazeParts.Eyes) != 0)
            Call(controller, 2, aim.Point);
    }

    private void Call(CharacterLookAtController* controller, uint part, Vector3 point)
    {
        // ClientStructs' ParamCount (+0xB64): the parts this controller has; never call past them.
        if (part >= controller->ParamCount)
            return;
        // A fresh, zeroed target for each call, as Brio passes a copy: type 3 with a spot in the world at +0x10 (Brio's LookMode.Position).
        var target = default(LookAtTarget);
        target.Type = CharacterLookAtTargetParam.TargetInfoType.Unk3;
        target.Position = point;
        lookAt(controller, &target, part, 0);
        Interlocked.Increment(ref applied);
    }

    public void Dispose()
    {
        published = NoAims;
        hook?.Dispose();
        Hook.MarkDisposed();
    }
}
