namespace InstantPose.Together;

/// <summary>
/// The checks that keep every member's actors and scene the same. Changes go out once each, so one that is lost on the way (refused by the relay
/// for now, dropped here while two members named one character, crossing a move of the controller role) would leave this client showing something
/// else for good. So each member says, <see cref="CheckQuiet"/> after its last change (at the latest <see cref="CheckLongest"/> into a run of
/// them), what everyone should hold of its actors by now (<see cref="CheckPayload"/>, <see cref="ActorSums"/>), and the controller what the scene
/// should be; a member's check has the controller say its own once more, since the member may have changed the scene too. The relay keeps the
/// frames in order, so a number that differs here means something is missing here: the actor's owner is asked for all of it
/// (<see cref="AgainPayload"/>), or the controller for a snapshot, again at growing waits until the numbers agree. An actor no longer yours
/// (GPose ended) can't be sent again: the check lists it as one with no clip, statuses or look left, which ends them here. The last check goes
/// twice more (<see cref="CheckRepeats"/>), should a member have lost that one too; then a lobby where nothing changes sends nothing. What was
/// changed here by hand on another member's actor is put back the same way, at most once a second for each.
/// </summary>
internal sealed partial class TogetherSession
{
    /// <summary>How long after your last change a check goes, and how long into a run of changes with no pause one goes anyway, in milliseconds.</summary>
    public const long CheckQuiet = 2000, CheckLongest = 10_000;

    /// <summary>How long after a check it is said again while nothing changed, once each, in milliseconds.</summary>
    private static readonly long[] CheckRepeats = [10_000, 60_000];

    /// <summary>How long after something missing was asked for it is asked for again, and the longest that wait grows to, in milliseconds.</summary>
    public const long MissingWait = 5000, MissingLongest = 600_000;

    /// <summary>How soon an actor of yours is sent whole again when asked twice, and another member's put back when changed twice, in milliseconds.</summary>
    public const long AgainEvery = 1000;

    // What you sent of your actors to everyone, and what was taken of each member's, on this connection.
    private readonly ActorSums mine = new();
    private readonly Dictionary<int, ActorSums> theirs = [];
    // The members whose check came, and what differed from it here: its number, how often it was asked for, and when it is next.
    private readonly HashSet<int> checkedMembers = [];
    private readonly Dictionary<(int Member, Guid Actor), (ulong Sum, int Tries, long At)> differs = [];
    private readonly Dictionary<Guid, long> sentAgain = [];
    // The newest relay seq heard on this connection.
    private long heard;
    // Your first change not checked yet and the last one; whether your last check as the controller had to go without the scene, and when that is
    // looked at again.
    private long? changedSince;
    private long changedAt, sceneLookAt;
    private bool sceneOwed;
    // How often your last check was said again, and when it went.
    private int repeats = CheckRepeats.Length;
    private long checkedAt;
    // The controller's word on the scene not yet found true here and when it is next looked at, how often a snapshot was asked for over it, and
    // when one is next.
    private SceneSum? sceneThere;
    private int sceneTries;
    private long sceneAt, sceneAskAt;
    // Other members' actors changed here by hand, and when each index was last put back.
    private readonly HashSet<int> strays = [];
    private readonly Dictionary<int, long> putBack = [];

    /// <summary>
    /// Whether everything the member sent of their actors is here: false while something of it is missing (asked for), null before their first
    /// check.
    /// </summary>
    public bool? InStep(int member) => checkedMembers.Contains(member) ? differs.Keys.All(key => key.Member != member) : null;

    /// <summary>Whether the lobby's scene is the one here: false while something of it is missing (asked for), null before the controller's first word on it.</summary>
    public bool? SceneInStep { get; private set; }

    /// <summary>The times an actor or the scene was asked for because something of it was missing here, since the lobby was joined.</summary>
    public int Missed { get; private set; }

    /// <summary>The newest relay seq everything up to which was taken here; 0 while a member's payloads wait for their hello.</summary>
    private long HeardTo => early.Count > 0 ? 0 : heard;

    /// <summary>You changed something the others hold, or someone needs your word on it: a check is due.</summary>
    private void Changed()
    {
        changedAt = clock();
        changedSince ??= changedAt;
    }

    /// <summary>Once a tick, with no frames held back: your check when it is due, then what is missing here asked for.</summary>
    private void Checks(long now)
    {
        SendCheck(now);
        AskMissing(now);
        CompareScene(now);
    }

    private void SendCheck(long now)
    {
        if (members.Count < 2)
        {
            // Nobody to hear it: a newcomer's hello makes one due.
            changedSince = null;
            repeats = CheckRepeats.Length;
            return;
        }
        var since = changedSince;
        var again = since == null && repeats < CheckRepeats.Length && now - checkedAt >= CheckRepeats[repeats];
        if (since is { } first ? now - changedAt < CheckQuiet && now - first < CheckLongest : !(sceneOwed || again) || now < sceneLookAt)
            return;
        sceneLookAt = now + 1000;
        var sum = IsController ? scene?.Sum(HeardTo) : null;
        var owed = IsController && scene != null && sum == null;
        // The scene can't be told yet (a change of yours not acked): waited for, but not for ever.
        if (owed && (since is not { } began || now - began < CheckLongest))
            return;
        changedSince = null;
        repeats = since != null ? 0 : again ? repeats + 1 : repeats;
        checkedAt = now;
        sceneOwed = owed;
        var owned = feed.OwnedIds.ToHashSet();
        var actors = owned.Where(mine.Has).Take(TogetherCodec.MaxCheckActors).ToDictionary(id => id, mine.Of);
        Guid[] ended = [.. mine.Ended.Where(id => !owned.Contains(id)).Take(TogetherCodec.MaxCheckActors - actors.Count)];
        Send(new CheckPayload(actors, sum, ended), sent: seq =>
        {
            if (seq < 0)
                Changed();
        });
    }

    /// <summary>A member's check: each actor of theirs whose number differs here is asked for (one they no longer list isn't), the scene's looked at.</summary>
    private void Checked(int from, CheckPayload check)
    {
        var now = clock();
        checkedMembers.Add(from);
        foreach (var key in differs.Keys.Where(key => key.Member == from && !check.Actors.ContainsKey(key.Actor)).ToArray())
            differs.Remove(key);
        var taken = theirs.GetValueOrDefault(from);
        foreach (var (id, sum) in check.Actors)
        {
            // Nothing of an actor that isn't theirs, or that two members name, is taken here.
            if (!ids.Claim(id, from) || (taken?.Of(id) ?? 0) == sum)
                differs.Remove((from, id));
            else if (!differs.TryGetValue((from, id), out var missing))
                differs[(from, id)] = (sum, 0, now);
            // Changed since it was last asked for: not left to a wait that has grown long.
            else if (missing.Sum != sum)
                differs[(from, id)] = (sum, missing.Tries, Math.Min(missing.At, now + MissingWait));
        }
        foreach (var id in check.Ended)
            if (ids.Claim(id, from))
                End(from, id);
        if (from == Controller && check.Scene is { } there)
        {
            if (sceneThere is not { } before || (before.Count, before.Sum) != (there.Count, there.Sum))
                sceneAskAt = Math.Min(sceneAskAt, now + (sceneTries == 0 ? 0 : MissingWait));
            (sceneThere, sceneAt) = (there, now);
        }
        if (IsController)
            Changed();
    }

    /// <summary>An actor of the member's that isn't theirs any more (GPose ended): a clip, statuses or a look still here ends, its last frame lost.</summary>
    private void End(int from, Guid id)
    {
        if (!theirs.TryGetValue(from, out var taken) || !taken.End(id, out var look))
            return;
        apply.Enqueue(new StatusPayload(id, []));
        anims?.Posed(id, long.MaxValue);
        if (look && members.TryGetValue(from, out var wearer) && wearer.Hello is { } worn)
            LookReceived?.Invoke(worn.Name, worn.World, null);
    }

    private void AskMissing(long now)
    {
        if (differs.Count == 0)
            return;
        foreach (var asked in differs.Where(missing => now >= missing.Value.At).GroupBy(missing => missing.Key.Member).ToArray())
        {
            foreach (var (key, (sum, tries, _)) in asked)
            {
                differs[key] = (sum, tries + 1, now + Wait(tries));
                // What comes is whole: a split whose last part was lost doesn't go on into it.
                theirs.GetValueOrDefault(key.Member)?.Restart(key.Actor);
            }
            Missed++;
            Send(new AgainPayload([.. asked.Select(missing => missing.Key.Actor)]), asked.Key);
        }
    }

    private void CompareScene(long now)
    {
        if (sceneThere is not { } there || scene == null || now < sceneAt)
            return;
        sceneAt = now + AgainEvery;
        // Nothing can be told while a change of yours is on its way, or one is here the controller hadn't heard: its next check says.
        if (early.Count > 0 || scene.Sum(there.To) is not { } here)
            return;
        SceneInStep = here == there;
        if (here == there)
        {
            sceneThere = null;
            sceneTries = 0;
            return;
        }
        if (now < sceneAskAt)
            return;
        Missed++;
        sceneAskAt = now + Wait(sceneTries++);
        scene.Repair();
    }

    /// <summary>
    /// A member misses something of these actors of yours: all of each goes to everyone once more (a frame the relay refused reached nobody, and
    /// they all ask at once), and a check after.
    /// </summary>
    private void SendAgain(AgainPayload again)
    {
        var now = clock();
        var owned = feed.OwnedIds.ToHashSet();
        foreach (var id in again.Actors.Where(owned.Contains))
        {
            if (sentAgain.TryGetValue(id, out var at) && now - at < AgainEvery)
                continue;
            sentAgain[id] = now;
            feed.SendAgain(id);
            if (id == ids.Self && looks != null)
                Send(new LookPayload(id, looks.Current));
        }
        // One that isn't yours any more too: your check no longer lists it, which ends their asking.
        Changed();
    }

    /// <summary>Another member's actors changed here by hand since the last tick: what they last sent goes on again.</summary>
    private void PutBack(long now)
    {
        strays.UnionWith(feed.TakeStrays());
        if (strays.Count == 0)
            return;
        foreach (var index in strays.Where(index => !putBack.TryGetValue(index, out var at) || now - at >= AgainEvery).ToArray())
        {
            strays.Remove(index);
            if (apply.PutBack(index))
                putBack[index] = now;
        }
    }

    /// <summary>A payload of an actor's taken from its owner: counted in what is held of it here.</summary>
    private void Count(int from, TogetherPayload payload, ulong hash)
    {
        if (!theirs.TryGetValue(from, out var sums))
            theirs[from] = sums = new ActorSums();
        sums.Note(payload, hash);
    }

    /// <summary>What was applied for these ids was dropped: nothing of them is held here, whoever sent it.</summary>
    private void ForgetNoted(List<Guid> gone)
    {
        foreach (var sums in theirs.Values)
            foreach (var id in gone)
                sums.Forget(id);
    }

    private void ForgetChecks(int member)
    {
        theirs.Remove(member);
        checkedMembers.Remove(member);
        foreach (var key in differs.Keys.Where(key => key.Member == member).ToArray())
            differs.Remove(key);
    }

    private void ResetChecks()
    {
        mine.Clear();
        theirs.Clear();
        checkedMembers.Clear();
        differs.Clear();
        sentAgain.Clear();
        strays.Clear();
        putBack.Clear();
        heard = 0;
        changedSince = null;
        repeats = CheckRepeats.Length;
        sceneOwed = false;
        sceneThere = null;
        sceneTries = 0;
        SceneInStep = null;
    }

    private static long Wait(int tries) => Math.Min(MissingLongest, MissingWait << Math.Min(tries, 7));
}
