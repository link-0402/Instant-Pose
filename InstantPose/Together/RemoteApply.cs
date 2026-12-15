using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Together;

/// <summary>What applying another player's change did: done, put off to a later tick, or refused (given up after <see cref="RemoteApply.Attempts"/>).</summary>
internal enum ApplyResult
{
    Applied,
    Deferred,
    Failed,
}

/// <summary>Where another player's pose and model transform land on a local actor (the game's, or a test's).</summary>
internal interface IRemoteApplyTarget
{
    /// <summary>Loads the bones of <paramref name="pose"/> (absolute model space) on the actor, leaving no undo step.</summary>
    ApplyResult ApplyPose(int objectIndex, PoseFile pose);

    /// <summary>Sets the actor's model transform, leaving no undo step.</summary>
    ApplyResult ApplyModel(int objectIndex, ActorTransform value);
}

/// <summary>
/// Another player's pose applied through the same planning as <see cref="PoseApi.LoadPoseJson"/> (the game side's <see cref="IPoseApiGame.PlanLoad"/>
/// with <see cref="Options"/>: every part, the face guard off; one group gesture over the partials it poses, the face bones it writes losing their
/// expression weight), never as offsets: each client froze its own animation frame. Unlike the IPC it isn't switched off with it, leaves no undo
/// step (undo holds only your own steps, gpose-together-map section 3.2), and waits rather than refusing: while any gesture or group is open here
/// (an import's preview too, which a load would otherwise end), while the game side is busy (a model or field edit, a scene load), out of GPose,
/// before the actor is tracked or before its copies are there. The model transform goes through the game side's <see cref="IPoseApiGame.SetModel"/>
/// on the same terms. No game access: the offline tests compile this file.
/// </summary>
internal sealed class PoseApiRemoteTarget(IPoseApiGame game, PoseGestures gestures) : IRemoteApplyTarget
{
    /// <summary>
    /// The load's options for every part, the face guard off: the stand-in shows the same character, and a payload of changed bones holding
    /// face bones but not <c>j_f_face</c> would otherwise skip the face.
    /// </summary>
    public static readonly ImportOptions Options = PoseApi.Options(PoseLoadParts.All) with { FaceGuard = false };

    public ApplyResult ApplyPose(int objectIndex, PoseFile pose)
    {
        if (Waits(objectIndex) || !game.Copied(objectIndex))
            return ApplyResult.Deferred;
        // A tracked actor with no skeleton to pose yet (its body still loading) or a plan the game side can't make now: tried again.
        if (game.PlanLoad(objectIndex, pose, Options, out _) is not { Keys.Count: > 0 } plan)
            return ApplyResult.Deferred;
        if (!gestures.BeginGroup(plan.Keys))
            return ApplyResult.Deferred;
        var group = gestures.Group;
        try
        {
            foreach (var member in group!.Members)
            {
                var partial = member.Partial;
                var built = false;
                if (gestures.Update(member.Key, current =>
                    {
                        built = true;
                        return plan.Target(member.Key, partial, current);
                    }))
                    continue;
                // Never left open across frames. Refused before the target was built: the partial's copies changed (tried again); after:
                // the target itself (not finite once composed, refused by the store), counted towards giving up.
                gestures.CancelGroup();
                return built ? ApplyResult.Failed : ApplyResult.Deferred;
            }
            if (plan.Face is { Count: > 0 } face)
                gestures.ExpressionsReplaced(objectIndex, face.Contains);
            gestures.EndGroup(record: false);
            return ApplyResult.Applied;
        }
        catch
        {
            if (gestures.Group == group)
                gestures.CancelGroup();
            throw;
        }
    }

    public ApplyResult ApplyModel(int objectIndex, ActorTransform value)
    {
        // A refusal is the draw object changing this frame: tried again while the actor is tracked.
        if (Waits(objectIndex) || !game.SetModel(objectIndex, value))
            return ApplyResult.Deferred;
        return ApplyResult.Applied;
    }

    private bool Waits(int objectIndex) =>
        !game.Ready || !game.InGPose || !game.Tracked(objectIndex) || gestures.Active != null || gestures.Group != null || game.Busy != null;
}

/// <summary>
/// Other players' pose and model transform changes waiting to be applied (gpose-together-map section 3.8), on the framework thread from
/// <see cref="Tick"/>. Values are absolute, so what waits for one actor is merged: the newest value of each bone, the newest model transform. A
/// change waits while its id has no local actor (<see cref="SyncIds.Resolve"/>) or the target defers it, and goes once applied or once the
/// target refused it <see cref="Attempts"/> times (logged once). Every apply runs inside <see cref="ChangeFeed.Remote"/>, so it is never sent
/// back out. Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class RemoteApply(IRemoteApplyTarget target, SyncIds ids, ChangeFeed? feed = null, Action<string>? log = null)
{
    /// <summary>How many refusals a waiting change gets before it is dropped.</summary>
    public const int Attempts = 3;

    private readonly Dictionary<Guid, Dictionary<string, MotionTransform>> poses = [];
    private readonly Dictionary<Guid, ActorTransform> models = [];
    private readonly Dictionary<(Guid Id, bool Model), int> refusals = [];
    private string? thrown;

    /// <summary>The actors with a pose or a model transform waiting.</summary>
    public int Pending => poses.Count + models.Count;

    /// <summary>Changes applied and changes given up on, since the lobby was joined.</summary>
    public int Applied { get; private set; }

    public int Failed { get; private set; }

    /// <summary>The last change given up on, said in words; null when none.</summary>
    public string? Problem { get; private set; }

    public void Enqueue(PosePayload pose)
    {
        if (!poses.TryGetValue(pose.Actor, out var bones))
            poses[pose.Actor] = bones = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
        foreach (var (key, value) in pose.Bones)
            bones[key] = value;
    }

    public void Enqueue(ModelPayload model) => models[model.Actor] = model.Value;

    /// <summary>Applies what can be applied now.</summary>
    public void Tick()
    {
        foreach (var (id, bones) in poses.ToArray())
            if (ids.Resolve(id) is { } objectIndex && bones.Count > 0)
                Done(poses.Remove, id, false, Run(() => target.ApplyPose(objectIndex, TogetherCodec.ToPoseFile(bones))));
            else if (bones.Count == 0)
                poses.Remove(id);
        foreach (var (id, value) in models.ToArray())
            if (ids.Resolve(id) is { } objectIndex)
                Done(models.Remove, id, true, Run(() => target.ApplyModel(objectIndex, value)));
    }

    /// <summary>What waited for these ids goes (their member left, or the id is someone else's now).</summary>
    public void Drop(IEnumerable<Guid> gone)
    {
        foreach (var id in gone)
        {
            poses.Remove(id);
            models.Remove(id);
            refusals.Remove((id, false));
            refusals.Remove((id, true));
        }
    }

    public void Clear()
    {
        poses.Clear();
        models.Clear();
        refusals.Clear();
        Applied = Failed = 0;
        Problem = null;
    }

    // A target that throws counts as a refusal: the change can't hold the tick up for ever.
    private ApplyResult Run(Func<ApplyResult> apply)
    {
        using (feed?.Remote())
        {
            try
            {
                return apply();
            }
            catch (Exception error)
            {
                thrown = error.Message;
                return ApplyResult.Failed;
            }
        }
    }

    private void Done(Func<Guid, bool> remove, Guid id, bool model, ApplyResult result)
    {
        if (result == ApplyResult.Deferred)
            return;
        if (result == ApplyResult.Applied)
        {
            remove(id);
            refusals.Remove((id, model));
            Applied++;
            return;
        }
        var count = refusals.GetValueOrDefault((id, model)) + 1;
        if (count < Attempts)
        {
            refusals[(id, model)] = count;
            return;
        }
        remove(id);
        refusals.Remove((id, model));
        Failed++;
        Problem = $"Another player's {(model ? "model transform" : "pose")} couldn't be applied {Attempts} times and was dropped.";
        log?.Invoke($"GPose Together: {Problem} (actor {id}{(thrown is { } message ? $", last error: {message}" : "")})");
        thrown = null;
    }
}
