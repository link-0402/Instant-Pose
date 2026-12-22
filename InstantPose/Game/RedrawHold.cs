using System.Numerics;

namespace InstantPose.Game;

/// <summary>How much of an actor's body is there this tick.</summary>
internal enum HeldBody
{
    /// <summary>The actor is gone from its index, or can't be read.</summary>
    Gone,

    /// <summary>No body draw object: the first frames of a redraw.</summary>
    None,

    /// <summary>A body draw object whose animation isn't attached yet.</summary>
    Drawn,

    /// <summary>The body with its animation controls: what it plays can be read and moved.</summary>
    Final,
}

/// <summary>One live animation control: its address (good for this tick only), partial skeleton, time and length in seconds, weight and speed.</summary>
internal readonly record struct HeldClip(nint Control, int Partial, float Time, float Duration, float Weight, float Speed);

/// <summary>What the Animation window plays on an actor (timelines, 0 for none), how many plays it had, and whether it is still starting it again after a redraw.</summary>
internal readonly record struct HeldPlay(ushort Body, ushort Overlay, int Plays, bool Starting);

/// <summary>An actor's body as one tick reads it: which body it is, where it stands and what it plays.</summary>
internal sealed class HeldState
{
    /// <summary>The timeline slots kept: base, upper body, facial and additive.</summary>
    public const int Slots = 4;

    public HeldBody Body { get; set; }

    /// <summary>The draw object and its skeleton, as identities. A redraw may hand the same addresses out again.</summary>
    public (nint Drawn, nint Skeleton) Identity { get; set; }

    /// <summary>The body skeleton's bone and float counts and the race and sex: a timeline is only started again on a body of the same kind.</summary>
    public (int Bones, int Floats, ushort RaceSex) Kind { get; set; }

    /// <summary>The game object's own position and yaw, which a redraw leaves alone.</summary>
    public Vector3 ObjectPosition { get; set; }

    public float ObjectRotation { get; set; }

    /// <summary>The game object's draw offset (Simple Heels' height, a seat's). Simple Heels takes its own off while the body is gone.</summary>
    public Vector3 Offset { get; set; }

    /// <summary>Where the body is drawn, and whether an actor transform of Instant Pose's puts it there.</summary>
    public Vector3 Position { get; set; }

    public Quaternion Rotation { get; set; } = Quaternion.Identity;

    public bool Overridden { get; set; }

    public ushort[] Timelines { get; } = new ushort[Slots];

    public List<HeldClip> Clips { get; } = [];

    public HeldPlay Play { get; set; }
}

/// <summary>The game calls behind <see cref="RedrawHold"/> (<c>RedrawHoldGame</c>). Framework thread only.</summary>
internal interface IRedrawHoldGame
{
    bool InGPose { get; }

    /// <summary>The tracked actors.</summary>
    IEnumerable<LookActor> Actors { get; }

    /// <summary>Reads the actor's body into <paramref name="into"/>, <see cref="HeldState.Body"/> included.</summary>
    void Read(LookActor actor, HeldState into);

    /// <summary>Reads only where the actor and its body are: <see cref="HeldState.Body"/> as Gone, None or Drawn, the places, the offset, Overridden.</summary>
    void ReadPlace(LookActor actor, HeldState into);

    /// <summary>Writes where the body is drawn, this frame too.</summary>
    void SetPlace(LookActor actor, Vector3 position, Quaternion rotation);

    /// <summary>Starts a timeline in its slot; false when its file has bones the actor's skeleton lacks, or the actor is gone.</summary>
    bool PlayTimeline(LookActor actor, ushort timeline);

    /// <summary>Moves a control read this tick to <paramref name="time"/>.</summary>
    void SetTime(LookActor actor, HeldClip clip, float time);
}

/// <summary>
/// Keeps an actor where it was and in its pose over any redraw: ours, Penumbra's, Glamourer's or the game's. Bone edits need no help, they are
/// written over the game's pose every frame; that pose is what a redraw loses. Measured in game 2026-12-22: the new body starts its clips at 0,
/// a one-shot emote and an expression are dropped for the base clip, and Simple Heels takes its height off (a draw offset of 0) for some
/// seconds. So every tick each body that is whole is read, and one that goes keeps its last read. Once the new body is there it is drawn where the
/// last one was, until the height is set again: only the drawn place is written, since Simple Heels takes an offset it finds for the actor's own
/// and adds its height to it. Once the body's animation is there the timelines it lost are started again (one tick), then each clip is moved to the
/// time it had: on a frozen actor that gives the pose back exactly, a playing one goes on from there. Let go of: the place when the actor was moved
/// or another height came, the clips when the Animation window plays something meanwhile, everything when no whole body comes back. What the Animation
/// window plays is started by it alone, through its skeleton checks. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="milliseconds">A clock.</param>
/// <param name="skip">Whether the actor isn't held yet: a spawn being set up the first time, whose redraws are its spawner's. Not asked again once it was.</param>
internal sealed class RedrawHold(IRedrawHoldGame game, Func<long> milliseconds, Func<LookActor, bool>? skip = null)
{
    /// <summary>How long the new body is looked after once its animation is there, in milliseconds and ticks: the clips started again come and fade in.</summary>
    public const long SettleTime = 1000;
    public const int SettleTicks = 6;

    /// <summary>
    /// How long the drawn place is held for a height that hasn't come back, in milliseconds and ticks (Simple Heels looks at 10 actors a frame, measured
    /// 2.5 to 3.7 s): after it the new look has none, and the actor is put on its own spot.
    /// </summary>
    public const long HeightTime = 5000;
    public const int HeightTicks = 90;

    /// <summary>How often an expression or another overlay is started again on one body: the game may clear it once more (measured up to 0.7 s after).</summary>
    private const int MaximumPlays = 3;

    /// <summary>How long a new body is waited for, in milliseconds.</summary>
    public const long WaitTime = 15000;

    /// <summary>How close two lengths are to be the same clip's, in seconds.</summary>
    private const float LengthTolerance = 1e-3f;

    private const float SamePlace = 1e-4f;

    private readonly Dictionary<int, Hold> holds = [];
    private readonly HeldState late = new();

    /// <summary>Where the last body was drawn, and the actor's own spot and draw offset then.</summary>
    private readonly record struct DrawnPlace(Vector3 ObjectPosition, float ObjectRotation, Vector3 Offset, Vector3 Position, Quaternion Rotation);

    private sealed class Hold(LookActor actor)
    {
        public LookActor Actor { get; } = actor;
        public bool Ready { get; set; }
        public HeldState Kept { get; set; } = new();
        public HeldState Now { get; set; } = new();
        public bool HasKept { get; set; }

        // The redraw under way.
        public bool Restoring { get; set; }
        public long Since { get; set; }
        public long FinalSince { get; set; }
        public int FinalTicks { get; set; }
        public bool ClipsGone { get; set; }
        public int Plays { get; set; }
        public int[] Played { get; } = new int[HeldState.Slots];

        // The place held, past the restoring until its height is back.
        public DrawnPlace? Place { get; set; }
        public long PlaceSince { get; set; }
        public int PlaceTicks { get; set; }

        // The controls written, by address and length: true once written while running, when nothing sets it back to 0 any more.
        public Dictionary<(nint Control, float Duration), bool> Written { get; } = [];
    }

    /// <summary>Redraws an actor was held over since the plugin started.</summary>
    public int Restored { get; private set; }

    /// <summary>Whether the actor's pose is being put back after a redraw now. A wait for its height alone doesn't count.</summary>
    public bool Restoring(int objectIndex) => holds.TryGetValue(objectIndex, out var hold) && hold.Restoring;

    /// <summary>Every tick after the redraws' step and before the actor transforms are written.</summary>
    public void Step()
    {
        if (!game.InGPose)
        {
            holds.Clear();
            return;
        }
        foreach (var actor in game.Actors)
        {
            if (!holds.TryGetValue(actor.ObjectIndex, out var hold) || hold.Actor != actor)
                holds[actor.ObjectIndex] = hold = new Hold(actor);
            hold.Ready = hold.Ready || skip?.Invoke(actor) != true;
            if (hold.Ready)
                Step(hold);
        }
    }

    /// <summary>
    /// Every frame after the game's own update, before it is rendered: the game puts the body back on the actor's spot in the frame it shows it, and again
    /// as it starts another clip, which was one frame at the wrong place (measured).
    /// </summary>
    public void StepLate()
    {
        if (!game.InGPose)
            return;
        foreach (var hold in holds.Values)
        {
            if (hold.Place is not { } place)
                continue;
            game.ReadPlace(hold.Actor, late);
            if (late.Body == HeldBody.Drawn && Holds(place, late) && (late.Position != place.Position || late.Rotation != place.Rotation))
                game.SetPlace(hold.Actor, place.Position, place.Rotation);
        }
    }

    /// <summary>The actor is gone: nothing of it is kept for the next one at its index.</summary>
    public void Forget(int objectIndex) => holds.Remove(objectIndex);

    public void Clear() => holds.Clear();

    private void Step(Hold hold)
    {
        game.Read(hold.Actor, hold.Now);
        var now = hold.Now;
        if (now.Body == HeldBody.Gone)
        {
            Drop(hold);
            return;
        }
        if (!hold.Restoring)
        {
            if (now.Body == HeldBody.Final && (!hold.HasKept || now.Identity == hold.Kept.Identity))
            {
                Place(hold);
                Keep(hold);
                return;
            }
            if (!hold.HasKept)
                return;
            hold.Restoring = true;
            hold.Since = milliseconds();
            hold.ClipsGone = false;
            var kept = hold.Kept;
            // Redrawn again before its height was back: the first place still holds.
            hold.Place ??= kept.Overridden ? null : new DrawnPlace(kept.ObjectPosition, kept.ObjectRotation, kept.Offset, kept.Position, kept.Rotation);
            BodyGone(hold);
        }
        if (now.Body != HeldBody.None)
            Place(hold);
        if (now.Body != HeldBody.Final)
        {
            // Redrawn again before it settled: what was kept still holds, on the next body.
            BodyGone(hold);
            if (milliseconds() - hold.Since > WaitTime)
                Drop(hold);
            return;
        }
        // The Animation window starts its own clips first; its overlay comes a tick after its body clip.
        if (now.Play.Starting)
            return;
        if (hold.FinalTicks++ == 0)
        {
            hold.FinalSince = milliseconds();
            hold.Plays = now.Play.Plays;
        }
        Clips(hold);
        if (hold.FinalTicks >= SettleTicks && milliseconds() - hold.FinalSince >= SettleTime)
        {
            Restored++;
            hold.Restoring = false;
            hold.PlaceSince = milliseconds();
            hold.PlaceTicks = 0;
            Keep(hold);
        }
    }

    private static void Keep(Hold hold)
    {
        (hold.Kept, hold.Now) = (hold.Now, hold.Kept);
        hold.HasKept = true;
    }

    private static void Drop(Hold hold)
    {
        hold.HasKept = false;
        hold.Restoring = false;
        hold.Place = null;
    }

    private static void BodyGone(Hold hold)
    {
        hold.FinalTicks = 0;
        Array.Clear(hold.Played);
        hold.Written.Clear();
    }

    /// <summary>
    /// The body drawn where the last one was, while the actor itself hasn't moved, no actor transform holds it and no other height came. Once the pose
    /// is back it ends as the height is set again, or gives the height up after a while.
    /// </summary>
    private void Place(Hold hold)
    {
        if (hold.Place is not { } place)
            return;
        var now = hold.Now;
        if (!Holds(place, now))
        {
            hold.Place = null;
            return;
        }
        var position = place.Position;
        if (!hold.Restoring)
        {
            if (now.Offset == place.Offset)
                hold.Place = null;
            else if (++hold.PlaceTicks >= HeightTicks && milliseconds() - hold.PlaceSince >= HeightTime)
            {
                hold.Place = null;
                position -= place.Offset;
            }
        }
        if (now.Position != position || now.Rotation != place.Rotation)
            game.SetPlace(hold.Actor, position, place.Rotation);
    }

    /// <summary>Whether the place still is the actor's: not moved, by no actor transform either, and no other height set.</summary>
    private static bool Holds(DrawnPlace place, HeldState now) =>
        !now.Overridden && Vector3.Distance(place.ObjectPosition, now.ObjectPosition) <= SamePlace && MathF.Abs(place.ObjectRotation - now.ObjectRotation) <= SamePlace &&
        (now.Offset == Vector3.Zero || now.Offset == place.Offset);

    private void Clips(Hold hold)
    {
        var (kept, now) = (hold.Kept, hold.Now);
        if (now.Play.Body != kept.Play.Body || now.Play.Overlay != kept.Play.Overlay || now.Play.Plays != hold.Plays)
            hold.ClipsGone = true;
        if (hold.ClipsGone || Replay(hold))
            return;
        foreach (var clip in now.Clips)
            if (KeptClip(kept, clip) is { } was)
                Move(hold, clip, was.Time);
    }

    /// <summary>
    /// Starts the timelines the redraw dropped, on a body of the same kind; whether there were any (their controls come a tick later). An overlay the
    /// game clears once more is started again on a frozen actor only: on a playing one it may have ended.
    /// </summary>
    private bool Replay(Hold hold)
    {
        var (kept, now) = (hold.Kept, hold.Now);
        if (kept.Kind != now.Kind)
            return false;
        var first = hold.FinalTicks == 1;
        if (!first && kept.Clips.Any(clip => clip.Speed != 0))
            return false;
        var played = false;
        for (var slot = 0; slot < HeldState.Slots; slot++)
        {
            var timeline = kept.Timelines[slot];
            if (timeline == 0 || timeline == now.Timelines[slot] || timeline == kept.Play.Body || timeline == kept.Play.Overlay)
                continue;
            if (!first && (slot == 0 || now.Timelines[slot] != 0 || hold.Played[slot] is 0 or >= MaximumPlays))
                continue;
            if (!game.PlayTimeline(hold.Actor, timeline))
            {
                hold.Played[slot] = MaximumPlays;
                continue;
            }
            hold.Played[slot]++;
            played = true;
        }
        return played;
    }

    /// <summary>The clip kept that this control plays again: on the same partial and as long, the heaviest where two were being blended.</summary>
    private static HeldClip? KeptClip(HeldState kept, HeldClip clip)
    {
        HeldClip? found = null;
        foreach (var was in kept.Clips)
            if (was.Partial == clip.Partial && MathF.Abs(was.Duration - clip.Duration) < LengthTolerance && !(was.Weight <= found?.Weight))
                found = was;
        return found;
    }

    /// <summary>
    /// Moves a control once, and again where the game's start put it back to 0: a control comes bound at speed 0 and is started at 0 a frame
    /// later. A time something else moved it to since is left alone.
    /// </summary>
    private void Move(Hold hold, HeldClip clip, float time)
    {
        var key = (clip.Control, clip.Duration);
        var running = clip.Speed != 0;
        if (hold.Written.TryGetValue(key, out var ran) && (ran || !running && clip.Time != 0))
            return;
        hold.Written[key] = running;
        if (clip.Time != time)
            game.SetTime(hold.Actor, clip, time);
    }
}
