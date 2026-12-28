using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Together;

/// <summary>What applying another player's change did: done, put off to a later tick, or refused (tried again, less and less often: <see cref="RemoteApply.RetryWait"/>).</summary>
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
/// with <see cref="Options"/>: every part, the face guard off; the partials it poses updated in one go outside the gesture slots,
/// <see cref="PoseGestures.ApplyOutside"/>, the face bones it writes losing their expression weight), never as offsets: each client froze its own
/// animation frame. Unlike the IPC it isn't switched off with it, leaves no undo step (undo holds only your own steps, gpose-together-map section
/// 3.2), and waits rather than refusing: while a gesture or group is open on the same actor, while the game side is busy with it (a model or field
/// edit or an import waiting on that actor, any scene load: <see cref="IPoseApiGame.BusyOn"/>), out of GPose, before the actor is tracked or before
/// its copies are there. A gesture, group or edit on another actor (your drag, an import's preview) doesn't hold it up and is left as it is.
/// The model transform goes through the game side's <see cref="IPoseApiGame.SetModel"/> on the same terms. No game access: the offline tests compile this file.
/// </summary>
internal sealed class PoseApiRemoteTarget(IPoseApiGame game, PoseGestures gestures) : IRemoteApplyTarget
{
    /// <summary>
    /// The load's options for every part, the face guard off: the stand-in shows the same character, and a payload of changed bones holding
    /// face bones but not <c>j_f_face</c> would otherwise skip the face. Every bone takes the sender's position (measured 2026-12-19: a
    /// stand-in's hips, neck and fingers kept positions a load had put wrong, as the poses after left those bones at rest).
    /// </summary>
    public static readonly ImportOptions Options = PoseApi.Options(PoseLoadParts.All) with { FaceGuard = false, EveryPosition = true };

    public ApplyResult ApplyPose(int objectIndex, PoseFile pose)
    {
        if (Waits(objectIndex) || !game.Copied(objectIndex))
            return ApplyResult.Deferred;
        // A tracked actor with no skeleton to pose yet (its body still loading) or a plan the game side can't make now: tried again.
        if (game.PlanLoad(objectIndex, pose, Options, out _) is not { Keys.Count: > 0 } plan)
            return ApplyResult.Deferred;
        // Refused before a target was built: the partials' copies changed (tried again); after: the target itself (not finite once composed,
        // refused by the store), counted towards giving up.
        if (!gestures.ApplyOutside(plan.Keys, plan.Target, out var built))
            return built ? ApplyResult.Failed : ApplyResult.Deferred;
        if (plan.Face is { Count: > 0 } face)
            gestures.ExpressionsReplaced(objectIndex, face.Contains);
        return ApplyResult.Applied;
    }

    public ApplyResult ApplyModel(int objectIndex, ActorTransform value)
    {
        // A refusal is the draw object changing this frame: tried again while the actor is tracked.
        if (Waits(objectIndex) || !game.SetModel(objectIndex, value))
            return ApplyResult.Deferred;
        return ApplyResult.Applied;
    }

    private bool Waits(int objectIndex) =>
        !game.Ready || !game.InGPose || !game.Tracked(objectIndex) || gestures.Active?.Key.ObjectIndex == objectIndex || gestures.Group?.ObjectIndex == objectIndex ||
        game.BusyOn(objectIndex) != null;
}

/// <summary>
/// Other players' pose and model transform changes waiting to be applied (gpose-together-map section 3.8), on the framework thread from
/// <see cref="Tick"/>. Values are absolute, so what waits for one actor is merged: the newest value of each bone, the newest model transform. A
/// change waits while its id has no local actor (<see cref="SyncIds.Resolve"/>) or the target defers it, and goes once applied. One the target
/// refuses is never dropped, or this client would show another pose than everyone else for good: after <see cref="Attempts"/> refusals it is
/// said (once), then tried again at a growing wait (<see cref="RetryWait"/>), and at once when a newer value comes. Every apply runs inside
/// <see cref="ChangeFeed.Remote"/>, so it is never sent back out; a change made here by hand on an actor that shows another member's is put
/// back (<see cref="PutBack"/>). What was applied is kept per id (every bone's newest applied value, the newest model transform) with the actor it landed on; when
/// the id shows on another actor (a stand-in made again, gpose-together-map section 3.11) it is applied there again, under anything newer that
/// waits. An id that resolves to no actor forgets where it landed, so a stand-in made again at the same index counts as another actor too.
/// Bones waiting load over the bones kept for the id (<see cref="WithKept"/>); a split pose's parts wait for its last (<see cref="Enqueue(PosePayload)"/>). The status effects
/// another member keeps on their actors go to <paramref name="statuses"/> (<see cref="StatusSync"/>), ticked, dropped and cleared with the rest.
/// Framework thread only. No game access: the offline tests compile this file.
/// </summary>
internal sealed class RemoteApply(IRemoteApplyTarget target, SyncIds ids, ChangeFeed? feed = null, Action<string>? log = null, StatusSync? statuses = null,
    Func<long>? clockMilliseconds = null)
{
    /// <summary>How many refusals in a row a waiting change gets before it is said and tried less often.</summary>
    public const int Attempts = 3;

    /// <summary>
    /// How long after its last refusal a change refused <paramref name="refusals"/> times in a row is tried again, in milliseconds: a second up to
    /// the <see cref="Attempts"/>th, then twice as long each time, 30 s at most.
    /// </summary>
    public static long RetryWait(int refusals) => Math.Min(30_000, 1000L << Math.Clamp(refusals - Attempts, 0, 5));

    /// <summary>
    /// The most bones kept for one actor over all its slots, as <see cref="GroupPoses.MaxBones"/> has it for a person: a whole actor has some
    /// hundreds (a modded body 172), and nothing else bounds how many names a member can send over many payloads.
    /// </summary>
    public const int MaxBones = 4096;

    /// <summary>The bones put over those held: a held one is always changed, a new one past <see cref="MaxBones"/> left out.</summary>
    public static void Merge<T>(Dictionary<string, T> held, IReadOnlyDictionary<string, T> bones)
    {
        foreach (var (key, value) in bones)
            if (held.Count < MaxBones || held.ContainsKey(key))
                held[key] = value;
    }

    private readonly Func<long> clock = clockMilliseconds ?? (() => Environment.TickCount64);

    private readonly Dictionary<Guid, Dictionary<string, MotionTransform>> poses = [];
    // The parts of a split pose in so far, until its last part comes.
    private readonly Dictionary<Guid, Dictionary<string, MotionTransform>> parts = [];
    private readonly Dictionary<Guid, ActorTransform> models = [];
    // The refusals in a row of what waits, the actor that refused it, and the time of the last (long past once a newer value came: tried at once).
    private readonly Dictionary<(Guid Id, bool Model), (int Count, int On, long At)> refusals = [];
    // What was applied per id, and the actor each part last landed on.
    private readonly Dictionary<Guid, Dictionary<string, MotionTransform>> keptPoses = [];
    private readonly Dictionary<Guid, ActorTransform> keptModels = [];
    private readonly Dictionary<(Guid Id, bool Model), int> landed = [];
    private string? thrown;

    /// <summary>The actors with a pose or a model transform waiting.</summary>
    public int Pending => poses.Count + models.Count;

    /// <summary>Changes applied, and changes refused <see cref="Attempts"/> times (tried on, some landed since), since the lobby was joined.</summary>
    public int Applied { get; private set; }

    public int Failed { get; private set; }

    /// <summary>The changes refused so far that still wait: what this client can't show as the others do.</summary>
    public int Refused => refusals.Values.Count(refusal => refusal.Count >= Attempts);

    /// <summary>The last change refused, said in words; null when none is refused now.</summary>
    public string? Problem { get; private set; }

    /// <summary>Whether poses for an id wait (its member's animation plays on it, or its stop hasn't settled: <see cref="RemoteAnims.Holds"/>); model transforms still go.</summary>
    public Func<Guid, bool>? Hold { get; set; }

    /// <summary>
    /// The pose waits to be applied; a part of a split marked <c>more</c> waits apart, and goes in with the split's last part, so the split's
    /// bones load together (a part alone leaves the other parts' bones at their old locals under parents already moved).
    /// </summary>
    public void Enqueue(PosePayload pose)
    {
        if (pose.More)
        {
            if (!parts.TryGetValue(pose.Actor, out var held))
                parts[pose.Actor] = held = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
            Merge(held, pose.Bones);
            return;
        }
        if (!poses.TryGetValue(pose.Actor, out var bones))
            poses[pose.Actor] = bones = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
        if (parts.Remove(pose.Actor, out var earlier))
            Merge(bones, earlier);
        Merge(bones, pose.Bones);
        Newer(pose.Actor, false);
    }

    public void Enqueue(ModelPayload model)
    {
        models[model.Actor] = model.Value;
        Newer(model.Actor, true);
    }

    // A newer value of a change being refused: tried at once, its refusals still counted (said once until something lands).
    private void Newer(Guid id, bool model)
    {
        if (refusals.TryGetValue((id, model), out var refusal))
            refusals[(id, model)] = refusal with { At = long.MinValue / 2 };
    }

    public void Enqueue(StatusPayload status) => statuses?.Enqueue(status);

    /// <summary>The synced status effects, or null when this apply carries poses and model transforms only.</summary>
    public StatusSync? Statuses => statuses;

    /// <summary>The tracker dropped this actor's edits and transform. A replacement can reuse its index before the next tick.</summary>
    public void ActorRemoved(int objectIndex)
    {
        statuses?.ActorRemoved(objectIndex);
        foreach (var part in landed.Where(part => part.Value == objectIndex).Select(part => part.Key).ToArray())
            landed.Remove(part);
    }

    /// <summary>Applies what can be applied now, the kept state first queued again for an id that shows on another actor.</summary>
    public void Tick()
    {
        using (feed?.Remote())
            statuses?.Tick();
        Again();
        foreach (var (id, bones) in poses.ToArray())
            if (Hold?.Invoke(id) == true)
                continue;
            else if (ids.Resolve(id) is { } objectIndex && bones.Count > 0)
            {
                if (Waits(id, false, objectIndex))
                    continue;
                var file = TogetherCodec.ToPoseFile(WithKept(id, bones));
                var result = Run(() => target.ApplyPose(objectIndex, file));
                if (result == ApplyResult.Applied)
                    Keep(id, bones);
                Done(poses.Remove, id, false, objectIndex, result);
            }
            else if (bones.Count == 0)
                poses.Remove(id);
        foreach (var (id, value) in models.ToArray())
            if (ids.Resolve(id) is { } objectIndex && !Waits(id, true, objectIndex))
            {
                var result = Run(() => target.ApplyModel(objectIndex, value));
                if (result == ApplyResult.Applied)
                    keptModels[id] = value;
                Done(models.Remove, id, true, objectIndex, result);
            }
    }

    /// <summary>
    /// The bones to load for the id: those waiting, over the first partial's bones last applied for it in the slots they pose. The load works
    /// out each bone's local from its parent in the file, else from the stand-in's own: a bone sent without its parent (a drag's changed bones;
    /// a face's, whose root hangs from the body's <c>j_kao</c>) would be placed against the stand-in's parent, which its other proportions and
    /// its animation put elsewhere, and the face would turn against the head or a finger go off the hand (measured 2026-12-19). A first
    /// partial's changes carry every bone they move, so its kept bones are current. A later partial's (the face, the hair) are not: the
    /// sender's body moving carries them along unsent, so kept ones would pin the face where it was while the head moves on (measured
    /// 2026-12-19, an import preview streaming the body alone); left out of the file, they keep their offsets and follow the head.
    /// </summary>
    private IReadOnlyDictionary<string, MotionTransform> WithKept(Guid id, Dictionary<string, MotionTransform> bones)
    {
        if (!keptPoses.TryGetValue(id, out var kept))
            return bones;
        var slots = new HashSet<SkeletonSlot>();
        foreach (var key in bones.Keys)
            if (TogetherCodec.TryBone(key, out var slot, out _, out _))
                slots.Add(slot);
        Dictionary<string, MotionTransform>? merged = null;
        foreach (var (key, value) in kept)
            if (TogetherCodec.TryBone(key, out var slot, out var partial, out _) && partial == 0 && slots.Contains(slot) && !bones.ContainsKey(key))
                (merged ??= new Dictionary<string, MotionTransform>(bones, StringComparer.Ordinal))[key] = value;
        return merged ?? bones;
    }

    /// <summary>
    /// <paramref name="bones"/> applied for the id, kept. A slot's first partial changed without any of its later partials' bones drops
    /// those kept: the sender's body carried them along unsent, and kept they would put the face back where it was when the pose is applied
    /// again (a stand-in made again). The next whole pose brings them back.
    /// </summary>
    private void Keep(Guid id, Dictionary<string, MotionTransform> bones)
    {
        if (!keptPoses.TryGetValue(id, out var kept))
            keptPoses[id] = kept = new Dictionary<string, MotionTransform>(StringComparer.Ordinal);
        Merge(kept, bones);
        HashSet<SkeletonSlot>? first = null, later = null;
        foreach (var key in bones.Keys)
            if (TogetherCodec.TryBone(key, out var slot, out var partial, out _))
                (partial == 0 ? first ??= [] : later ??= []).Add(slot);
        if (first == null)
            return;
        foreach (var key in kept.Keys.ToArray())
            if (TogetherCodec.TryBone(key, out var slot, out var partial, out _) && partial > 0 && first.Contains(slot) && later?.Contains(slot) != true)
                kept.Remove(key);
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
                    if (bones.Count < MaxBones)
                        bones.TryAdd(key, value);
            }
            if (keptModels.TryGetValue(id, out var model) && Moved(id, true, objectIndex))
                models.TryAdd(id, model);
        }
    }

    /// <summary>Whether what waits for the id was refused by this actor (not another shown for the id before) less than its wait ago.</summary>
    private bool Waits(Guid id, bool model, int objectIndex) =>
        refusals.TryGetValue((id, model), out var refusal) && refusal.Count >= Attempts && refusal.On == objectIndex && clock() - refusal.At < RetryWait(refusal.Count);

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

    /// <summary>
    /// The actor at the index was changed here by hand: what was applied to it for another member goes on again the next tick, as
    /// <see cref="Reapply"/> does; a pose not while its member's clip plays there (<see cref="Hold"/>: its edits come again by themselves). Whether
    /// it shows another member's at all.
    /// </summary>
    public bool PutBack(int objectIndex)
    {
        var back = false;
        foreach (var part in landed.Where(part => part.Value == objectIndex && (part.Key.Model || Hold?.Invoke(part.Key.Id) != true)).Select(part => part.Key).ToArray())
            back |= landed.Remove(part);
        return back;
    }

    /// <summary>What waited for these ids goes (their member left, or the id is someone else's now), and what was kept for them.</summary>
    public void Drop(IEnumerable<Guid> gone)
    {
        foreach (var id in gone)
        {
            statuses?.Drop(id);
            poses.Remove(id);
            parts.Remove(id);
            models.Remove(id);
            keptPoses.Remove(id);
            keptModels.Remove(id);
            foreach (var model in new[] { false, true })
            {
                refusals.Remove((id, model));
                landed.Remove((id, model));
            }
        }
        if (Refused == 0)
            Problem = null;
    }

    /// <summary>The lobby left: what waits and what was kept goes; the status effects synced onto other members' actors are taken off.</summary>
    public void Clear()
    {
        statuses?.Clear();
        poses.Clear();
        parts.Clear();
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

    // Applied at objectIndex: the kept state isn't queued again for that actor. Refused: it waits, and is said at the last of its first tries.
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
            if (Problem != null && Refused == 0)
                Problem = null;
            return;
        }
        var count = refusals.TryGetValue((id, model), out var before) && before.On == objectIndex ? before.Count + 1 : 1;
        refusals[(id, model)] = (count, objectIndex, clock());
        if (count != Attempts)
            return;
        Failed++;
        Problem = $"Another player's {(model ? "model transform" : "pose")} couldn't be applied {Attempts} times. It is still tried, less often.";
        log?.Invoke($"GPose Together: {Problem} (actor {id}{(thrown is { } message ? $", last error: {message}" : "")})");
        thrown = null;
    }
}
