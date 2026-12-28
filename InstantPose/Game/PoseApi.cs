using System.Numerics;
using System.Text;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>What a call of Instant Pose's own IPC answered (p8-map rows 177 and 178). Other plugins read the numbers: never renumber them.</summary>
internal enum PoseApiCode
{
    Ok = 0,

    /// <summary>The user switched the IPC off in the Settings window.</summary>
    Disabled = 1,

    /// <summary>The posing core isn't running (it didn't start, or the plugin unloads).</summary>
    NotReady = 2,

    /// <summary>The object index is below 200 or above 439: Instant Pose never writes outside GPose's actors.</summary>
    IndexRefused = 3,

    NotInGPose = 4,

    /// <summary>No actor Instant Pose tracks sits at the index.</summary>
    NotTracked = 5,

    /// <summary>The user is changing the pose (a drag, a typed value, an import's preview, a model edit) or a scene loads: try later.</summary>
    Busy = 6,

    /// <summary>An argument is missing or out of range: no JSON, unknown option bits, a transform not finite or scaled to nothing.</summary>
    InvalidArgument = 7,

    /// <summary>The text isn't a pose file's JSON (or holds no bones).</summary>
    InvalidJson = 8,

    /// <summary>The actor's pose isn't copied by the writer yet: the call put a watch on it, so call again on a later frame.</summary>
    NotCopiedYet = 9,

    /// <summary>The game side refused or failed (no skeleton, a draw object that changed, an exception); the reason says which.</summary>
    Failed = 10,

    /// <summary>A call from another thread than the framework's waited too long for it and did nothing.</summary>
    Timeout = 11,
}

/// <summary>What a pose load takes from the JSON, as Ktisis's extended load: one bit each, every other bit refused.</summary>
[Flags]
internal enum PoseLoadParts
{
    None = 0,
    Rotation = 1,
    Position = 2,
    Scale = 4,
    All = Rotation | Position | Scale,
}

/// <summary>A call's code and why, never null.</summary>
internal readonly record struct PoseApiResult(PoseApiCode Code, string Reason)
{
    public bool IsOk => Code == PoseApiCode.Ok;
}

/// <summary>
/// A pose load worked out by the game side: the partials it poses (the group gesture's keys) and each one's target, built on the pose it is
/// handed (<see cref="PoseGestures.Update(PartialKey, Func{MotionTransform[], MotionTransform[]})"/>), and the face bones it writes, whose face
/// expression weights go to 0 in its step (<see cref="ExpressionSliders.ImportWrites"/>; null for none).
/// </summary>
internal sealed record PoseLoadPlan(IReadOnlyList<PartialKey> Keys, Func<PartialKey, PartialSkeleton, MotionTransform[], MotionTransform[]?> Target,
    IReadOnlySet<string>? Face = null);

/// <summary>
/// What holds changes back on the game side: the posing window's model edit or typed value and an import waiting to preview, all on the actor the
/// window works on (<paramref name="EditorActor"/>, -1 for none), and a scene load, on every actor.
/// </summary>
internal readonly record struct PoseBusy(int EditorActor = -1, bool ModelEditing = false, bool FieldEditing = false, bool ImportPending = false, bool SceneLoading = false)
{
    private const string SceneLoad = "A scene is loading: try again once it ends.";

    /// <summary>Why no change can run now, whichever its actor, or null (<see cref="IPoseApiGame.Busy"/>, the IPC's check).</summary>
    public string? Any =>
        ModelEditing ? "The actor's position is being edited in the main window: try again later." :
        FieldEditing ? "A value is being typed in the Posing window: try again later." :
        ImportPending ? "An import is about to open its preview in the Posing window: try again later." :
        SceneLoading ? SceneLoad : null;

    /// <summary>Why a change of the actor can't run now, or null: the window's edits only on its own actor, a scene load on every one.</summary>
    public string? On(int objectIndex) => objectIndex == EditorActor ? Any : SceneLoading ? SceneLoad : null;
}

/// <summary>The game side of <see cref="PoseApi"/>: the actors, the writer's copies, the import's plan, the model transforms.</summary>
internal interface IPoseApiGame
{
    /// <summary>Whether the posing core runs (false once the plugin unloads).</summary>
    bool Ready { get; }

    bool InGPose { get; }

    /// <summary>Whether a tracked actor sits at the index.</summary>
    bool Tracked(int objectIndex);

    /// <summary>Why a change can't run now outside the gestures (a model or field edit in the posing window, an import waiting to preview, a scene load), or null.</summary>
    string? Busy { get; }

    /// <summary>
    /// Why a change of this actor can't run now outside the gestures, or null: <see cref="Busy"/> narrowed to the actor, the posing window's edits
    /// holding back only the actor it works on (<see cref="PoseBusy.On"/>). Another player's change applied (GPose Together) asks this.
    /// </summary>
    string? BusyOn(int objectIndex) => Busy;

    /// <summary>Watches the actor's partials (a frame ahead) and says whether each one is copied in the writer's latest frame.</summary>
    bool Copied(int objectIndex);

    /// <summary>The actor's final pose as a pose file's JSON (Brio's shape), or null with why in <paramref name="problem"/>.</summary>
    string? PoseJson(int objectIndex, out string? problem);

    /// <summary>The load of <paramref name="pose"/> on the actor with <paramref name="options"/>, or null with why in <paramref name="problem"/>.</summary>
    PoseLoadPlan? PlanLoad(int objectIndex, PoseFile pose, ImportOptions options, out string? problem);

    /// <summary>Where the actor stands now: its override, else the original waiting to be written back, else the game's; null when it can't be read.</summary>
    ActorTransform? ModelNow(int objectIndex);

    /// <summary>Sets the actor's model transform override (its original read the first time) and writes it. False when refused.</summary>
    bool SetModel(int objectIndex, ActorTransform value);
}

/// <summary>
/// Instant Pose's own IPC (p8-map decision 8 b, rows 177 and 178): what each gate does, the same handlers the gates and the offline tests
/// call. Every call answers a code and a reason and never throws to its caller. The refusals come in one order: switched off, not ready, an
/// index outside 200 to 439, not in GPose, no tracked actor there, then for a change anything under way (a gesture, a group gesture that
/// doesn't yield, and the game side's <see cref="IPoseApiGame.Busy"/>). An import's open preview is the pose applied: a pose read takes it as
/// it shows, and a change keeps it first as its own undo step (<see cref="PoseGestures.Yield"/>). A change is exactly one
/// undo step on the actor, or none when it changed nothing: a load is one group gesture over the partials it poses, a reset drops the edits and
/// the model transform's override together (<see cref="PoseGestures.ResetActor"/>), a model transform set is one model step. Pose text is
/// JSON only, no file path. No spawn, MCDF, animation or absolute-pose call. Framework thread only; the gates hop to it. No game access: the
/// offline tests compile this file.
/// </summary>
internal sealed class PoseApi(IPoseApiGame game, PoseGestures gestures, PoseHistory history, ActorTransforms transforms, Func<bool> enabled,
    Action<Exception>? failure = null)
{
    public const int Major = 1, Minor = 0;

    /// <summary>What a call needs beyond a tracked actor: nothing (a read), no group that doesn't yield (a pose read: an import's preview is read as it shows), or nothing under way (a change).</summary>
    private enum Need
    {
        Read,
        PoseRead,
        Change,
    }

    /// <summary>Whether the IPC is on and the posing core runs.</summary>
    public bool IsReady => enabled() && game.Ready;

    /// <summary>Whether the posing core runs and the game is in GPose.</summary>
    public bool InGPose => IsReady && game.InGPose;

    /// <summary>
    /// The options a load runs with: <paramref name="parts"/>'s components, every bone of the JSON (no category left out), its weapons, prop
    /// and ornament where the actor has them out, the face guard on (the pose may come from another face), no actor transform (that is
    /// <see cref="SetModelTransform"/>'s).
    /// </summary>
    public static ImportOptions Options(PoseLoadParts parts) => new()
    {
        Rotation = parts.HasFlag(PoseLoadParts.Rotation),
        Position = parts.HasFlag(PoseLoadParts.Position),
        Scale = parts.HasFlag(PoseLoadParts.Scale),
        FitToBody = false,
        Mode = ImportMode.All,
        LeftOut = [],
        FaceGuard = true,
        Weapons = true,
        Prop = true,
        Ornament = true,
        ModelTransform = false,
    };

    /// <summary>The actor's final pose as a pose file's JSON (Brio's shape, with its weapons, prop, ornament and actor transform).</summary>
    public (PoseApiResult Result, string? Json) GetPoseJson(int objectIndex) => Guard(() =>
    {
        if (Refusal(objectIndex, Need.PoseRead) is { } refused)
            return (refused, null);
        if (!game.Copied(objectIndex))
            return (NotCopied, null);
        return game.PoseJson(objectIndex, out var problem) is { } json
            ? (Ok("The pose as JSON."), json)
            : (Failed(problem ?? "The pose couldn't be made."), (string?)null);
    }, failure => (failure, null));

    /// <summary>
    /// Loads a pose file's JSON on the actor, taking <paramref name="parts"/> (<see cref="PoseLoadParts"/> bits) of each bone, as one undo step.
    /// Bad arguments and bad JSON are refused before the actor's copies are asked for.
    /// </summary>
    public PoseApiResult LoadPoseJson(int objectIndex, string? json, int parts) => Guard(() =>
    {
        if (Refusal(objectIndex, Need.Change) is { } refused)
            return refused;
        if (string.IsNullOrWhiteSpace(json))
            return Invalid("No pose JSON was given.");
        // A char is at least a byte in UTF-8: longer text is over the limit before it is encoded.
        if (json.Length > PoseFiles.MaximumBytes)
            return Invalid($"The JSON is longer than {PoseFiles.MaximumBytes / (1024 * 1024)} MB.");
        if ((parts & ~(int)PoseLoadParts.All) != 0)
            return Invalid($"Unknown option bits 0x{parts & ~(int)PoseLoadParts.All:X}: 1 rotation, 2 position, 4 scale.");
        if (parts == 0)
            return Invalid("No part to load: give rotation (1), position (2), scale (4) or a sum of them.");
        PoseFile file;
        try
        {
            file = PoseFiles.Parse(Encoding.UTF8.GetBytes(json));
        }
        catch (InvalidDataException e)
        {
            return new PoseApiResult(PoseApiCode.InvalidJson, e.Message);
        }
        if (!game.Copied(objectIndex))
            return NotCopied;
        if (game.PlanLoad(objectIndex, file, Options((PoseLoadParts)parts), out var problem) is not { } plan)
            return Failed(problem ?? "The pose couldn't be planned.");
        if (plan.Keys.Count == 0)
            return Failed("The actor has no skeleton to pose.");
        if (!gestures.BeginGroup(plan.Keys))
            return NotCopied;
        var group = gestures.Group;
        try
        {
            foreach (var member in group!.Members)
            {
                var partial = member.Partial;
                if (gestures.Update(member.Key, current => plan.Target(member.Key, partial, current)))
                    continue;
                // Never left open across frames: an exit's reset would strand it.
                gestures.CancelGroup();
                return NotCopied;
            }
            if (plan.Face is { Count: > 0 } face)
                gestures.ExpressionsReplaced(objectIndex, face.Contains);
            return gestures.EndGroup() ? Ok("The pose was loaded: one undo step.") : Ok("The actor had this pose already: no undo step.");
        }
        catch
        {
            if (gestures.Group == group)
                gestures.CancelGroup();
            throw;
        }
    }, failure => failure);

    /// <summary>Drops the actor's bone edits and its model transform's override as one undo step.</summary>
    public PoseApiResult ResetPose(int objectIndex) => Guard(() =>
    {
        if (Refusal(objectIndex, Need.Change) is { } refused)
            return refused;
        return gestures.ResetActor(objectIndex) ? Ok("The pose was reset: one undo step.") : Ok("Nothing to reset: no undo step.");
    }, failure => failure);

    /// <summary>Where the actor stands, turns and is scaled in the world: its override, else where the game has it.</summary>
    public (PoseApiResult Result, ActorTransform? Transform) GetModelTransform(int objectIndex) => Guard(() =>
    {
        if (Refusal(objectIndex, Need.Read) is { } refused)
            return (refused, null);
        return game.ModelNow(objectIndex) is { } now
            ? (Ok(transforms.Get(objectIndex) != null ? "Instant Pose's model transform." : "The game's model transform."), now)
            : (Failed("The actor's model transform can't be read this frame."), (ActorTransform?)null);
    }, failure => (failure, null));

    /// <summary>Sets the actor's model transform (world position, rotation, scale) as one undo step.</summary>
    public PoseApiResult SetModelTransform(int objectIndex, Vector3 position, Quaternion rotation, Vector3 scale) => Guard(() =>
    {
        if (Refusal(objectIndex, Need.Change) is { } refused)
            return refused;
        var value = new ActorTransform(position, rotation, scale);
        if (!value.IsValid)
            return Invalid($"The transform must be finite, with a rotation of some length and every scale at least {ActorTransform.MinScale}.");
        // An import's open preview is kept first, as its own undo step: this one mustn't land inside it.
        gestures.Yield();
        var before = transforms.Get(objectIndex);
        if (!game.SetModel(objectIndex, value))
            return Failed("The model transform was refused: the actor's draw object can't be read or changed this frame.");
        var after = transforms.Get(objectIndex);
        if (ActorTransforms.SameValue(before, after))
            return Ok("The actor already has this transform: no undo step.");
        history.PushModel(objectIndex, before, after);
        return Ok("The model transform was set: one undo step.");
    }, failure => failure);

    /// <summary>Why the call can't run on the actor, or null; the order is fixed (see the class).</summary>
    private PoseApiResult? Refusal(int objectIndex, Need need)
    {
        if (!enabled())
            return new PoseApiResult(PoseApiCode.Disabled, "Instant Pose's IPC is switched off in its Settings window.");
        if (!game.Ready)
            return new PoseApiResult(PoseApiCode.NotReady, "Instant Pose's posing core isn't running.");
        if (!GPoseIndices.InRange(objectIndex))
            return new PoseApiResult(PoseApiCode.IndexRefused, $"Object {objectIndex} is refused: only GPose actors, {GPoseIndices.RangeText}.");
        if (!game.InGPose)
            return new PoseApiResult(PoseApiCode.NotInGPose, "The game isn't in GPose.");
        if (!game.Tracked(objectIndex))
            return new PoseApiResult(PoseApiCode.NotTracked, $"No actor Instant Pose tracks is at object {objectIndex}.");
        if (need == Need.Read)
            return null;
        // An import's open preview is the pose applied: a pose read takes it as it shows, and a change keeps it first as any tool does
        // (PoseGestures.Yield, in the change itself).
        if (gestures.Group is { Yields: false })
            return new PoseApiResult(PoseApiCode.Busy, "A pose change is under way: try again later.");
        if (need == Need.PoseRead)
            return null;
        if (gestures.Active != null)
            return new PoseApiResult(PoseApiCode.Busy, "A bone is being edited in the Posing window: try again later.");
        return game.Busy is { } busy ? new PoseApiResult(PoseApiCode.Busy, busy) : null;
    }

    /// <summary>Runs a handler; an exception from the game side becomes <see cref="PoseApiCode.Failed"/> (and goes to the log), never the caller's.</summary>
    private T Guard<T>(Func<T> run, Func<PoseApiResult, T> failed)
    {
        try
        {
            return run();
        }
        catch (Exception e)
        {
            failure?.Invoke(e);
            return failed(Failed($"Instant Pose failed: {e.GetType().Name}: {e.Message}"));
        }
    }

    private static PoseApiResult NotCopied => new(PoseApiCode.NotCopiedYet, "The actor's pose isn't copied yet: call again on a later frame.");

    private static PoseApiResult Ok(string reason) => new(PoseApiCode.Ok, reason);

    private static PoseApiResult Invalid(string reason) => new(PoseApiCode.InvalidArgument, reason);

    private static PoseApiResult Failed(string reason) => new(PoseApiCode.Failed, reason);
}
