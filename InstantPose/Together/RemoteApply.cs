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
/// back out. What was applied is kept per id (every bone's newest applied value, the newest model transform) with the actor it landed on; when
/// the id shows on another actor (a stand-in made again, gpose-together-map section 3.11) it is applied there again, under anything newer that
/// waits. An id that resolves to no actor forgets where it landed, so a stand-in made again at the same index counts as another actor too.
/// A face's or hair's bones waiting without any of the body's load under the body's kept bones (<see cref="WithKept"/>). Framework thread only.
/// No game access: the offline tests compile this file.
/// </summary>
internal sealed class RemoteApply(IRemoteApplyTarget target, SyncIds ids, ChangeFeed? feed = null, Action<string>? log = null)
{
    /// <summary>How many refusals a waiting change gets before it is dropped.</summary>
    public const int Attempts = 3;

    private readonly Dictionary<Guid, Dictionary<string, MotionTransform>> poses = [];
    private readonly Dictionary<Guid, ActorTransform> models = [];
    private readonly Dictionary<(Guid Id, bool Model), int> refusals = [];
    // What was applied per id, and the actor each part last landed on (or was given up on).
    private readonly Dictionary<Guid, Dictionary<string, MotionTransform>> keptPoses = [];
    private readonly Dictionary<Guid, ActorTransform> keptModels = [];
    private readonly Dictionary<(Guid Id, bool Model), int> landed = [];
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

    /// <summary>Applies what can be applied now, the kept state first queued again for an id that shows on another actor.</summary>
    public void Tick()
    {
        Again();
        foreach (var (id, bones) in poses.ToArray())
            if (ids.Resolve(id) is { } objectIndex && bones.Count > 0)
            {
                var file = TogetherCodec.ToPoseFile(WithKept(id, bones));
                var result = Run(() => target.ApplyPose(objectIndex, file));
                if (result == ApplyResult.Applied)
                {
                    if (!keptPoses.TryGetValue(id, out var kept))
                        keptPoses[id] = kept = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
                    foreach (var (key, value) in bones)
                        kept[key] = value;
                }
                Done(poses.Remove, id, false, objectIndex, result);
            }
            else if (bones.Count == 0)
                poses.Remove(id);
        foreach (var (id, value) in models.ToArray())
            if (ids.Resolve(id) is { } objectIndex)
            {
                var result = Run(() => target.ApplyModel(objectIndex, value));
                if (result == ApplyResult.Applied)
                    keptModels[id] = value;
                Done(models.Remove, id, true, objectIndex, result);
            }
    }

    /// <summary>
    /// The bones to load for the id: those waiting and, when they hold bones of a slot's later partials (a face's, a hair's) but none of its
    /// first, the first partial's bones last applied for it, under them. A later partial's roots are never sent, and the load places the
    /// partial under the first partial's bone of its root's name (<c>j_kao</c>): without the sender's, that is the stand-in's own head as its
    /// animation has it, and the face would turn against the head.
    /// </summary>
    private IReadOnlyDictionary<string, MotionTransform> WithKept(Guid id, Dictionary<string, MotionTransform> bones)
    {
        if (!keptPoses.TryGetValue(id, out var kept))
            return bones;
        HashSet<SkeletonSlot>? later = null, first = null;
        foreach (var key in bones.Keys)
        {
            if (!TogetherCodec.TryBone(key, out var slot, out var partial, out _))
                continue;
            if (partial == 0)
                (first ??= []).Add(slot);
            else
                (later ??= []).Add(slot);
        }
        if (later == null)
            return bones;
        Dictionary<string, MotionTransform>? merged = null;
        foreach (var (key, value) in kept)
            if (TogetherCodec.TryBone(key, out var slot, out var partial, out _) && partial == 0 && later.Contains(slot) && first?.Contains(slot) != true)
                (merged ??= new Dictionary<string, MotionTransform>(bones, StringComparer.Ordinal)).TryAdd(key, value);
        return merged ?? bones;
    }

    /// <summary>
    /// The kept pose and model transform of each id queued again when the id shows on an actor other than the one they last landed on, under
    /// what waits for it already (newer); an id showing on none forgets where they landed.
    /// </summary>
    private void Again()
    {
        foreach (var id in keptPoses.Keys.Concat(keptModels.Keys).Distinct().ToArray())
        {
            var objectIndex = ids.Resolve(id);
            if (keptPoses.TryGetValue(id, out var kept) && Moved(id, false, objectIndex))
            {
                if (!poses.TryGetValue(id, out var bones))
                    poses[id] = bones = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
                foreach (var (key, value) in kept)
                    bones.TryAdd(key, value);
            }
            if (keptModels.TryGetValue(id, out var model) && Moved(id, true, objectIndex))
                models.TryAdd(id, model);
        }
    }

    private bool Moved(Guid id, bool model, int? objectIndex)
    {
        if (objectIndex is not { } now)
        {
            landed.Remove((id, model));
            return false;
        }
        return !landed.TryGetValue((id, model), out var at) || at != now;
    }

    /// <summary>
    /// Where the id's kept pose and model transform landed is forgotten, so the next tick queues them again for the actor it shows on (under
    /// anything newer waiting): a stand-in that froze only after they landed, which its animation carried away.
    /// </summary>
    public void Reapply(Guid id)
    {
        landed.Remove((id, false));
        landed.Remove((id, true));
    }

    /// <summary>What waited for these ids goes (their member left, or the id is someone else's now), and what was kept for them.</summary>
    public void Drop(IEnumerable<Guid> gone)
    {
        foreach (var id in gone)
        {
            poses.Remove(id);
            models.Remove(id);
            keptPoses.Remove(id);
            keptModels.Remove(id);
            foreach (var model in new[] { false, true })
            {
                refusals.Remove((id, model));
                landed.Remove((id, model));
            }
        }
    }

    public void Clear()
    {
        poses.Clear();
        models.Clear();
        refusals.Clear();
        keptPoses.Clear();
        keptModels.Clear();
        landed.Clear();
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

    // Applied or given up on at objectIndex: the kept state isn't queued again for that actor.
    private void Done(Func<Guid, bool> remove, Guid id, bool model, int objectIndex, ApplyResult result)
    {
        if (result == ApplyResult.Deferred)
            return;
        if (result == ApplyResult.Applied)
        {
            remove(id);
            refusals.Remove((id, model));
            landed[(id, model)] = objectIndex;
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
        landed[(id, model)] = objectIndex;
        Failed++;
        Problem = $"Another player's {(model ? "model transform" : "pose")} couldn't be applied {Attempts} times and was dropped.";
        log?.Invoke($"GPose Together: {Problem} (actor {id}{(thrown is { } message ? $", last error: {message}" : "")})");
        thrown = null;
    }
}
