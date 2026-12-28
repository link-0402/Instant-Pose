using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Together;

namespace InstantPose.Tests;

/// <summary>
/// GPose Together's animation sync (together-animation-sync-plan): the anim, offsets and clock payloads, the shared clock from the relay's
/// stamps (on its own and over the loopback relay, within 2 ms on an uneven path), where a clip should be, the feed's playback words, and the
/// receiver on a fake player: play, overlay a tick later, the edits riding the motion, corrections, pause and speed, a refusal tried again, the
/// stop settling before the kept pose goes on again, a stand-in made again, the freeze kept off meanwhile, and a session without it ignoring it.
/// </summary>
internal static partial class TogetherScenarios
{
    static void RunAnim()
    {
        Scenarios.Run(AnimCodec);
        Scenarios.Run(RelayClockMaths);
        Scenarios.Run(ClockOverRelay);
        Scenarios.Run(AnimTimingMaths);
        Scenarios.Run(FeedSendsPlayback);
        Scenarios.Run(AnimPlaysAndCorrects);
        Scenarios.Run(AnimOverlayAndRefusal);
        Scenarios.Run(AnimStopSettles);
        Scenarios.Run(AnimFollowsStandInRemake);
        Scenarios.Run(AnimStaleVersionDropped);
        Scenarios.Run(AnimFreezeExemption);
        Scenarios.Run(AnimOldClientIgnores);
        Scenarios.Run(AnimWindowRows);
        Scenarios.Run(AnimLibraryShared);
        Scenarios.Run(AnimPoseStops);
        Scenarios.Run(FeedOwesStops);
        Scenarios.Run(AnimStopFrameLost);
        Scenarios.Run(AnimStopOverGPose);
        Scenarios.Run(AnimStopDuringDrop);
        Scenarios.Run(AnimMotionFreeze);
        Scenarios.Run(FrozenPair);
        Scenarios.Run(AnimOverlayReplacement);
        Scenarios.Run(AnimStopAndPlayTogether);
        Scenarios.Run(AnimRefusedBodySettles);
        Scenarios.Run(AnimMovesActor);
        Scenarios.Run(AnimLeaverSpawns);
        Scenarios.Run(AnimOneShotEnd);
    }

    const ushort Dance = 100, Twirl = 101, Wave = 1000;
    const long FrameMs = 16;

    static readonly BoneOffset Nod = new(new Vector3(0.01f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f), Vector3.Zero);

    /// <summary>
    /// The game's player as the receiver drives it: each actor's body clip and overlay with their times, speed and pause, the freeze, the edits;
    /// <see cref="Run"/> moves the clips on as frames pass. Timelines in <see cref="Overlays"/> play over the body; a body clip ends the overlay.
    /// </summary>
    sealed class AnimTarget : IRemoteAnimTarget
    {
        public readonly List<(int Index, ushort Timeline)> Plays = [];
        public readonly List<int> Stops = [], Cleared = [];
        public readonly List<(int Index, float Seconds, bool Overlay)> Seeks = [];
        public readonly Dictionary<int, IReadOnlyDictionary<string, BoneOffset>> Offsets = [];
        public readonly Dictionary<(int Index, bool Overlay), double> Clips = [];
        public readonly Dictionary<int, (float Speed, bool Paused)> Rates = [];
        public readonly HashSet<int> FrozenActors = [];
        public readonly HashSet<ushort> Overlays = [Wave];
        public string? Refuse;
        public double Duration = 2;
        public bool Loop = true;

        public ApplyResult Play(int objectIndex, ushort timeline, out string? problem)
        {
            problem = Refuse;
            if (Refuse != null)
                return ApplyResult.Failed;
            Plays.Add((objectIndex, timeline));
            FrozenActors.Remove(objectIndex);
            var overlay = Overlays.Contains(timeline);
            if (!overlay)
                Clips.Remove((objectIndex, true));
            Clips[(objectIndex, overlay)] = 0;
            Rates[objectIndex] = (Rates.TryGetValue(objectIndex, out var rate) ? rate.Speed : 1, false);
            return ApplyResult.Applied;
        }

        public void Stop(int objectIndex)
        {
            Stops.Add(objectIndex);
            Clips.Remove((objectIndex, false));
            Clips.Remove((objectIndex, true));
            Rates.Remove(objectIndex);
        }

        public void SetSpeed(int objectIndex, float speed) => Rates[objectIndex] = (speed, Rates.TryGetValue(objectIndex, out var rate) && rate.Paused);

        public void SetPaused(int objectIndex, bool paused) => Rates[objectIndex] = (Rates.TryGetValue(objectIndex, out var rate) ? rate.Speed : 1, paused);

        public AnimClip? Time(int objectIndex, bool overlay) =>
            Clips.TryGetValue((objectIndex, overlay), out var time) ? new AnimClip((float)time, (float)Duration, Loop) : null;

        public bool Seek(int objectIndex, float seconds, bool overlay)
        {
            if (!Clips.ContainsKey((objectIndex, overlay)))
                return false;
            Seeks.Add((objectIndex, seconds, overlay));
            Clips[(objectIndex, overlay)] = seconds;
            return true;
        }

        public bool Playing(int objectIndex) => Clips.Keys.Any(key => key.Index == objectIndex);

        /// <summary>Who is at each index, when set; else the same actor at each index for good.</summary>
        public Func<int, nint>? AddressOf;

        public nint Address(int objectIndex) => AddressOf?.Invoke(objectIndex) ?? 0x1000 + objectIndex;

        public bool Frozen(int objectIndex) => FrozenActors.Contains(objectIndex);

        public void ClearEdits(int objectIndex)
        {
            Cleared.Add(objectIndex);
            Offsets.Remove(objectIndex);
        }

        public bool ApplyOffsets(int objectIndex, IReadOnlyDictionary<string, BoneOffset> offsets)
        {
            Offsets[objectIndex] = offsets;
            return true;
        }

        public void Run(double seconds)
        {
            foreach (var key in Clips.Keys.ToArray())
            {
                var (speed, paused) = Rates.TryGetValue(key.Index, out var rate) ? rate : (1f, false);
                if (!paused)
                    Clips[key] = Move(Clips[key] + seconds * speed, Duration, Loop);
            }
        }
    }

    static double Move(double time, double duration, bool loop) => loop ? time % duration : Math.Min(time, duration);

    /// <summary>The sender's Animation window on its character: what plays, its clip's time, whether it loops, and GPose's motion freeze holding it.</summary>
    sealed class SenderClip
    {
        public ushort Body, Overlay;
        public float Speed = 1;
        public bool Paused, Frozen, Loop = true;
        public int Plays;
        public double Time;

        public void Play(ushort body, ushort overlay = 0)
        {
            (Body, Overlay) = (body, overlay);
            Plays++;
            Time = 0;
        }

        public void Stop() => (Body, Overlay) = ((ushort)0, (ushort)0);

        public TogetherAnimation? Read(int objectIndex)
        {
            if (objectIndex != You || Body == 0 && Overlay == 0)
                return null;
            float? time = (float)Time;
            return new TogetherAnimation(Body, Overlay, Speed, Paused, Plays, Body != 0 ? time : null, Overlay != 0 ? time : null);
        }

        public void Run(long ms)
        {
            if (!Paused && !Frozen && (Body != 0 || Overlay != 0))
                Time = Move(Time + ms / 1000.0 * Speed, 2, Loop);
        }
    }

    /// <summary>
    /// <paramref name="rounds"/> frames of <see cref="FrameMs"/>: every player's clock moves on together, each ticks (stand-ins, spawns, session,
    /// a writer frame), then the clips play on for the frame's time.
    /// </summary>
    static void Step(Player[] players, SenderClip? clip = null, int rounds = 1)
    {
        for (var round = 0; round < rounds; round++)
        {
            foreach (var player in players)
                player.Now += FrameMs;
            foreach (var player in players)
            {
                player.StandIns?.Tick(player.Session);
                player.Actors?.Tick(player.Session.InLobby);
                player.Session.Tick();
                player.Frame();
            }
            clip?.Run(FrameMs);
            foreach (var player in players)
                player.AnimTarget.Run(FrameMs / 1000.0);
        }
    }

    /// <summary>A lobby made by the first player, the others joining, all stepped together till the hellos are through.</summary>
    static Player[] AnimLobby(params Player[] players)
    {
        var code = players[0].Session.Create(players[0].Me);
        Step(players);
        foreach (var player in players[1..])
        {
            player.Session.Join(code, player.Me);
            Step(players, rounds: 3);
        }
        Step(players, rounds: 5);
        return players;
    }

    /// <summary>
    /// Two players on a relay whose clock reads the players' plus <paramref name="skew"/> plus half a frame (a frame's uplink, the downlink the
    /// rest of the frame); the second sees the first's character at 202. The relay's stamps put the shared clock at the players' plus the skew.
    /// </summary>
    static (Player A, Player B, Player[] Players) AnimPair(long skew = 50_000_000, long up = FrameMs / 2, bool bAnims = true)
    {
        var (a, b, players, _) = AnimRelayPair(skew, up, bAnims);
        return (a, b, players);
    }

    /// <summary><see cref="AnimPair"/> with its relay, for a dropped connection.</summary>
    static (Player A, Player B, Player[] Players, LoopbackRelay Relay) AnimRelayPair(long skew = 50_000_000, long up = FrameMs / 2, bool bAnims = true)
    {
        Player? first = null;
        var relay = new LoopbackRelay(() => first!.Now + skew + up);
        var (a, b) = (new Player(relay, "Ada Ace", 1), new Player(relay, "Bea Bee", 2, anims: bAnims));
        first = a;
        b.Sees(a);
        var players = AnimLobby(a, b);
        // The clock settled on a full set of acks each, as the clock payloads and the traffic give it in a while.
        for (var i = 0; i < RelayClock.AckSamples; i++)
        {
            a.Session.Send(new ClockPayload());
            b.Session.Send(new ClockPayload());
            Step(players);
        }
        return (a, b, players, relay);
    }

    static void AnimCodec()
    {
        var id = Guid.Parse("6b1f0c3e-2a44-4c1e-9d0a-5e7f3b2c1a90");
        var anim = new AnimPayload(id, 1_765_000_000_123, Dance, Wave, 0.5f, true, 3, 1.25f, 0.75f, 1_765_000_000_123_456);
        var json = Encoding.UTF8.GetString(TogetherCodec.Encode(anim));
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(anim)) is AnimPayload back && back == anim && json.Contains("\"k\":\"anim\"", StringComparison.Ordinal),
            $"an anim payload round-trips: {json}");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new AnimPayload(id, 2, 0, 0, 1, false, 3, 0, 0, 0))) is AnimPayload { Playing: false, Plays: 3 },
            "a stop (both timelines 0) round-trips and reads as not playing");
        Assertions.Check(TogetherCodec.Decode("""{"v":1,"k":"anim","a":"6b1f0c3e-2a44-4c1e-9d0a-5e7f3b2c1a90","ver":1,"body":70000,"over":0,"speed":1,"n":1,"at":0}"""u8) == null &&
                         TogetherCodec.Decode("""{"v":1,"k":"anim","a":"6b1f0c3e-2a44-4c1e-9d0a-5e7f3b2c1a90","body":1,"over":0,"speed":1,"n":1,"at":0}"""u8) == null,
            "an anim with a timeline past 65535 or no version: refused");
        Assertions.Check(TogetherCodec.Decode("""{"v":1,"k":"anim","a":"6b1f0c3e-2a44-4c1e-9d0a-5e7f3b2c1a90","ver":1,"body":1,"over":0,"speed":9,"n":1,"at":0}"""u8) is AnimPayload { Speed: 4, BodyTime: 0 },
            "a speed past the player's range is clamped, a missing time reads 0");
        var offsets = new OffsetsPayload(id, new Dictionary<string, BoneOffset> { ["0/0/j_kao"] = Nod, ["0/0/j_kosi"] = new(Vector3.Zero, Quaternion.Identity, new Vector3(0.2f)) }, true);
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(offsets)) is OffsetsPayload { End: true } read && read.Actor == id && read.Bones.Count == 2 &&
                         Vector3.Distance(read.Bones["0/0/j_kao"].Position, Nod.Position) < 1e-6f && Math.Abs(Quaternion.Dot(read.Bones["0/0/j_kao"].Rotation, Nod.Rotation)) > 0.99999f &&
                         read.Bones["0/0/j_kosi"].Scale == new Vector3(0.2f), "an offsets payload round-trips, scale as a delta");
        Assertions.Check(TogetherCodec.Decode("""{"v":1,"k":"offsets","a":"6b1f0c3e-2a44-4c1e-9d0a-5e7f3b2c1a90","b":{"x":[0,0,0,0,0,0,1,0,0,0],"0/0/a":[0,0,0,0,0,0,1,101,0,0],"0/0/b":[0,0,0,0,0,0,0,0,0,0]},"end":false}"""u8)
                is OffsetsPayload { End: false } bad && bad.Bones.Keys.SequenceEqual(["0/0/b"]) && bad.Bones["0/0/b"].Rotation == Quaternion.Identity,
            "offsets: a bad key and a scale past the limit skipped, a zero rotation read as none");
        Assertions.Check(TogetherCodec.Decode(TogetherCodec.Encode(new ClockPayload())) is ClockPayload, "a clock payload round-trips");
    }

    static void RelayClockMaths()
    {
        var clock = new RelayClock();
        Assertions.Check(clock.Offset == null && clock.ServerNow(5) == null && clock.Stale(0), "no samples: no estimate, and stale");
        clock.Heard((1000 + 500) * 1000, 1000);
        clock.Heard((2000 + 480) * 1000, 2000);
        Assertions.Check(clock.Offset == 500 && clock.Frames == 2 && clock.Stale(2000),
            "data frames only: the largest bound (each frame's way down only lowers its own), still stale with no ack");
        for (var i = 1; i <= 5; i++)
        {
            var sent = 3000 + i * 100L;
            clock.Sent(i, sent);
            clock.Acked(i, (sent + 10 + 300) * 1000, sent + 20);
        }
        Assertions.Check(clock.Offset == 300 && clock.Acks == 5 && clock.RoundTrip == 20 && clock.LastAck == 3520, "acks take over: their median, timed at half the trip");
        clock.Sent(6, 4000);
        clock.Acked(6, (4000 + 200 + 300) * 1000, 4210);
        Assertions.Check(clock.Offset == 300, "one trip slow one way doesn't move the median");
        clock.Sent(7, 5000);
        clock.Forget(7);
        clock.Acked(7, 999_999_000, 5010);
        clock.Acked(99, 1_000_000, 5010);
        Assertions.Check(clock.Acks == 6, "the answer to an errored frame, or to an unknown ref: no sample");
        Assertions.Check(!clock.Stale(4210 + 4999) && clock.Stale(4210 + RelayClock.AskAfter), "stale 5 s after the newest ack");
        clock.Sent(8, 6000);
        clock.Reset();
        clock.Acked(8, 1_000_000, 6010);
        Assertions.Check(clock.Acks == 6 && clock.Offset == 300 && clock.ServerNow(1000) == 1300, "a new connection forgets the frames in flight, keeps the samples");
        clock.Clear();
        Assertions.Check(clock.Offset == null && clock.Acks == 0 && clock.Frames == 0 && clock.LastAck == null, "cleared: nothing kept");
        for (var i = 1; i <= 12; i++)
        {
            clock.Sent(i, i * 100L);
            clock.Acked(i, (i * 100L + i) * 1000, i * 100L);
        }
        Assertions.Check(clock.Acks == RelayClock.AckSamples && clock.Offset == 8, "the median of the last 9 acks only (4 to 12)");
    }

    static void ClockOverRelay()
    {
        const long skew = 123_456_789;
        // A frame's uplink 9 ms and its downlink 7: the estimate is off by half the difference, 1 ms.
        var (a, b, players) = AnimPair(skew, 9);
        for (var i = 0; i < 12; i++)
        {
            a.Session.Send(new ClockPayload());
            b.Session.Send(new ClockPayload());
            Step(players);
        }
        Assertions.Check(a.Session.Clock.Offset is { } ao && Math.Abs(ao - skew) <= 2 && b.Session.Clock.Offset is { } bo && Math.Abs(bo - skew) <= 2,
            $"each client's estimate of the relay's clock within 2 ms on an uneven path: {a.Session.Clock.Offset - skew}, {b.Session.Clock.Offset - skew}");
        Assertions.Check(a.Session.Clock.Acks == RelayClock.AckSamples && a.Session.Clock.RoundTrip == FrameMs && a.Session.LastAckAge == 0 &&
                         a.Session.ServerNow is { } now && Math.Abs(now - (a.Now + skew)) <= 2, $"the samples, round trip and the relay's time now as the Bridge reads them: {a.Session.Clock.Acks} {a.Session.Clock.RoundTrip} {a.Session.LastAckAge} {a.Session.ServerNow - (a.Now + skew)}");
        Assertions.Check(b.Session.Ignored == 0 && a.Session.Ignored == 0, "a clock payload is taken silently");
        a.Session.Leave();
        Assertions.Check(a.Session.Clock.Offset == null && a.Session.ServerNow == null, "leaving forgets the clock");
    }

    static void AnimTimingMaths()
    {
        static bool Near(double a, double b) => Math.Abs(a - b) < 1e-9;
        Assertions.Check(Near(AnimTiming.Expected(1.0, 1_000_000, 1500, 1, false, 4, true), 1.5) && Near(AnimTiming.Expected(1.0, 1_000_000, 1500, 0.5, false, 4, true), 1.25) &&
                         Near(AnimTiming.Expected(1.0, 1_000_000, 1500, 1, true, 4, true), 1.0), "half a second on: at speed 1, at half speed, paused");
        Assertions.Check(Near(AnimTiming.Expected(1.8, 1_000_000, 1500, 1, false, 2, true), 0.3) && Near(AnimTiming.Expected(1.8, 1_000_000, 1500, 1, false, 2, false), 2) &&
                         Near(AnimTiming.Expected(0.2, 1_000_000, 500, 1, false, 2, true), 1.7), "a loop wraps (both ways), a one-shot clip holds its end");
        Assertions.Check(Near(AnimTiming.Difference(0.05, 1.95, 2, true), 0.1) && Near(AnimTiming.Difference(1.95, 0.05, 2, true), -0.1) &&
                         Near(AnimTiming.Difference(0.05, 1.95, 2, false), -1.9), "the difference goes the short way round a loop only");
        Assertions.Check(AnimTiming.Place(5, 0, true) == 0 && AnimTiming.Place(double.NaN, 2, true) == 0 && AnimTiming.Tolerance < 1.0 / 60,
            "a clip with no length or a time that isn't one: 0; the tolerance under a frame at 60 fps");
    }

    /// <summary>The feed's side alone: one owned actor, what it plays and its edits.</summary>
    sealed class AnimGame(EditStore store) : ITogetherGame
    {
        public TogetherAnimation? Playing;

        public bool Owned(int objectIndex) => objectIndex == You;

        public IEnumerable<int> OwnedActors => [You];

        public IReadOnlyDictionary<string, MotionTransform>? FullPose(int objectIndex) =>
            new Dictionary<string, MotionTransform>(StringComparer.Ordinal) { ["0/0/j_kosi"] = new(Vector3.Zero, Quaternion.Identity, Vector3.One) };

        public ActorTransform? ModelNow(int objectIndex) => null;

        public TogetherAnimation? Animation(int objectIndex) => objectIndex == You ? Playing : null;

        public IReadOnlyDictionary<string, BoneOffset> Offsets(int objectIndex)
        {
            var offsets = new Dictionary<string, BoneOffset>(StringComparer.Ordinal);
            foreach (var edit in EditStore.ActorEdits(store.Snapshot, objectIndex))
                offsets[TogetherCodec.BoneKey(edit.Key.Slot, edit.Key.Partial, edit.Key.Bone)] = edit.Offset;
            return offsets;
        }
    }

    static void FeedSendsPlayback()
    {
        long now = 1000;
        var captures = new PoseCaptures();
        var store = new EditStore();
        var gestures = new PoseGestures(store, new PoseHistory(), captures);
        var game = new AnimGame(store);
        using var feed = new ChangeFeed(gestures, new ActorTransforms(), captures, game, new SyncIds(new NoActorResolver()), () => now) { Active = true };
        var all = new List<TogetherPayload>();
        List<TogetherPayload> Take(long at)
        {
            now = at;
            captures.Frame++;
            var taken = feed.Take();
            all.AddRange(taken);
            return taken;
        }
        List<AnimPayload> Anims(long at) => [.. Take(at).OfType<AnimPayload>()];

        Assertions.Check(Take(1000).Count == 0, "nothing played: nothing sent");
        game.Playing = new TogetherAnimation(Dance, 0, 1, false, 1);
        var first = Take(1010);
        Assertions.Check(first is [AnimPayload { Body: Dance, Overlay: 0, BodyTime: 0, Plays: 1, At: 0, Version: 1010 }, OffsetsPayload { End: true, Bones.Count: 0 }],
            "a play: its playback at time 0 (its clip not bound yet), no time stamp (the session's), and its edits, none");
        Assertions.Check(Take(1020).Count == 0, "unchanged: nothing more");
        game.Playing = game.Playing.Value with { BodyTime = 0.49f };
        Assertions.Check(Anims(1509).Count == 0 && Anims(1510) is [{ BodyTime: 0.49f }], "the first beat half a second after the play, with the time read then");
        Assertions.Check(Take(3010) is [OffsetsPayload] && Anims(3509).Count == 0 && Anims(3510) is [{ BodyTime: 0.49f }], "then the edits and the playback every 2 s");
        game.Playing = game.Playing.Value with { Speed = 0.5f, BodyTime = 1.0f };
        Assertions.Check(Anims(3540).Count == 0 && Anims(3560) is [{ Speed: 0.5f, BodyTime: 1.0f }], "a speed change goes at once, but no sooner than 50 ms after the last word");
        game.Playing = game.Playing.Value with { Paused = true, BodyTime = null };
        Assertions.Check(Anims(3580).Count == 0 && Anims(3610) is [{ Paused: true } paused] && Math.Abs(paused.BodyTime - 1.025f) < 1e-4f,
            "a pause with the time unread: the last time moved on at the speed told");
        game.Playing = game.Playing.Value with { Paused = false, Plays = 2 };
        Assertions.Check(Anims(3700) is [{ Plays: 2, BodyTime: 0, Paused: false }], "a restart: a fresh play, from 0");
        store.Set(new BoneKey(You, SkeletonSlot.Body, 0, "j_kao"), Nod);
        feed.SendAll();
        var again = Take(3800);
        Assertions.Check(again.OfType<AnimPayload>().Count() == 1 && again.OfType<OffsetsPayload>().Single().Bones["0/0/j_kao"] == Nod && !again.OfType<PosePayload>().Any(),
            "a member came: the playback again and the edits as offsets, never a whole pose while it plays");
        game.Playing = null;
        var stop = Take(4000);
        Assertions.Check(stop.OfType<AnimPayload>().Single() is { Playing: false, Plays: 2 } && !stop.OfType<PosePayload>().Any() &&
                         Take(4100).OfType<PosePayload>().ToList() is [{ Full: true, End: true }], "a stop: the members stop it, then the whole pose, absolute again, a frame later");
        var versions = all.OfType<AnimPayload>().Select(payload => payload.Version).ToList();
        Assertions.Check(versions.Zip(versions.Skip(1)).All(pair => pair.Second > pair.First) && !all.Take(all.Count - 1).OfType<PosePayload>().Any(),
            "versions only grow; no absolute pose went while it played");
    }

    static void AnimPlaysAndCorrects()
    {
        var (a, b, players) = AnimPair();
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        a.Store.Set(new BoneKey(You, SkeletonSlot.Body, 0, "j_kao"), Nod);
        var poses = b.Recorder.Poses.Count;
        Assertions.Require(poses > 0, "the hello brought a's whole pose onto its character at 202");
        clip.Play(Dance);
        Step(players, clip);
        Assertions.Check(b.AnimTarget.Plays.SequenceEqual([(Other, Dance)]) && b.AnimTarget.Cleared.SequenceEqual([Other]) && b.Anims!.Animating(Other) && b.Anims!.Holds(a.Character) &&
                         b.Anims!.Statuses.Single() is { Body: Dance, ObjectIndex: Other, Refusal: null }, "a's clip plays on its character here, the edits from its poses forgotten");
        Assertions.Check(b.AnimTarget.Offsets[Other] is { Count: 1 } edits && edits["0/0/j_kao"] == Nod && b.AnimTarget.Rates[Other] == (1f, false),
            "its edits ride the motion, as offsets; speed 1, playing");
        Step(players, clip, 60);
        Assertions.Check(b.AnimTarget.Seeks.Count == 0 && Math.Abs(b.AnimTarget.Clips[(Other, false)] - clip.Time) < 1e-3 && b.Recorder.Poses.Count == poses,
            $"a second on: in step with no correction, and no absolute pose landed: {b.AnimTarget.Clips[(Other, false)]} against {clip.Time}");
        b.AnimTarget.Clips[(Other, false)] += 0.3;
        Step(players, clip);
        Assertions.Check(b.AnimTarget.Seeks.Count == 1 && b.Anims!.Statuses.Single() is { Corrections: 1, LastCorrection: { } off } && Math.Abs(off - 0.3) < 0.002 &&
                         Math.Abs(b.AnimTarget.Clips[(Other, false)] - clip.Time) < 1e-3, $"a clip 0.3 s off is moved back to where the sender's clock puts it: seeks {b.AnimTarget.Seeks.Count}, {b.Anims!.Statuses.Single()}, at {b.AnimTarget.Clips[(Other, false)]} against {clip.Time}; offsets {a.Session.Clock.Offset} {b.Session.Clock.Offset} rtt {a.Session.Clock.RoundTrip} {b.Session.Clock.RoundTrip}");
        Step(players, clip, 150);
        Assertions.Check(b.AnimTarget.Seeks.Count == 1 && Math.Abs(b.AnimTarget.Clips[(Other, false)] - clip.Time) < 1e-3, "then in step again, round the loop's end too");
        clip.Speed = 0.5f;
        Step(players, clip, 40);
        Assertions.Check(b.AnimTarget.Rates[Other] == (0.5f, false) && b.AnimTarget.Seeks.Count == 1 && Math.Abs(b.AnimTarget.Clips[(Other, false)] - clip.Time) < 1e-3,
            "half speed: set here, still in step");
        clip.Paused = true;
        Step(players, clip, 10);
        Assertions.Check(b.AnimTarget.Rates[Other].Paused && Math.Abs(b.AnimTarget.Clips[(Other, false)] - clip.Time) < 1e-3 && b.Anims!.Statuses.Single().Corrections == 1,
            "paused: held on the sender's frame, which doesn't count as a correction");
        clip.Paused = false;
        Step(players, clip, 20);
        Assertions.Check(!b.AnimTarget.Rates[Other].Paused && Math.Abs(b.AnimTarget.Clips[(Other, false)] - clip.Time) < 1e-3, "resumed in step");
        a.Store.Set(new BoneKey(You, SkeletonSlot.Body, 0, "j_kao"), BoneOffset.Identity);
        Step(players, clip, 130);
        Assertions.Check(b.AnimTarget.Offsets[Other].Count == 0, "an edit taken off goes there too, by the 2 s beat at the latest");
    }

    static void AnimOverlayAndRefusal()
    {
        var (a, b, players) = AnimPair();
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        clip.Play(Dance, Wave);
        Step(players, clip);
        Assertions.Check(b.AnimTarget.Plays.SequenceEqual([(Other, Dance)]), "body and overlay: the body clip first");
        Step(players, clip);
        Assertions.Check(b.AnimTarget.Plays.SequenceEqual([(Other, Dance), (Other, Wave)]) && b.AnimTarget.Clips.ContainsKey((Other, true)),
            "the overlay a tick later, since a body clip ends one");
        clip.Plays++;
        Step(players, clip, 5);
        Assertions.Check(b.AnimTarget.Plays.Count == 4 && b.AnimTarget.Plays[2] == (Other, Dance) && b.AnimTarget.Plays[3] == (Other, Wave), "a restart plays both again");
        clip.Play(Dance);
        Step(players, clip, 5);
        Assertions.Check(b.AnimTarget.Plays.Count == 5 && !b.AnimTarget.Clips.ContainsKey((Other, true)), "the overlay gone: the body clip played again, which ends it");

        var (c, d, pair) = AnimPair();
        var second = new SenderClip();
        c.Game.Anim = second.Read;
        d.AnimTarget.Refuse = AnimationRules.Mounted;
        second.Play(Dance);
        Step(pair, second, 5);
        Assertions.Check(d.Anims!.RefusalOf(c.Session.You) == AnimationRules.Mounted && !d.Anims!.Animating(Other) && !d.Anims!.Holds(c.Character) &&
                         d.AnimTarget.Plays.Count == 0 && d.Logs.Count(line => line.Contains("didn't play", StringComparison.Ordinal)) == 1,
            "refused here: the member's row says why, the actor stays on their absolute poses, logged once");
        d.AnimTarget.Refuse = null;
        Step(pair, second, 70);
        Assertions.Check(d.AnimTarget.Plays.SequenceEqual([(Other, Dance)]) && d.Anims!.RefusalOf(c.Session.You) == null && d.Anims!.Animating(Other),
            "tried again a second later: it plays, the reason gone");
    }

    static void AnimStopSettles()
    {
        var (a, b, players) = AnimPair();
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        clip.Play(Dance);
        Step(players, clip, 10);
        var poses = b.Recorder.Poses.Count;
        clip.Stop();
        Step(players, clip, 5);
        Assertions.Check(b.AnimTarget.Stops.SequenceEqual([Other]) && b.AnimTarget.Cleared.Count(index => index == Other) == 2 && !b.Anims!.Animating(Other) &&
                         b.Anims!.Holds(a.Character) && b.Recorder.Poses.Count == poses, "stopped: its playback and offsets go; their pose waits for the freeze");
        b.AnimTarget.FrozenActors.Add(Other);
        Step(players, clip, 2);
        Assertions.Check(b.Recorder.Poses.Count > poses && !b.Anims!.Holds(a.Character), "frozen again: the pose goes on it, absolute");

        clip.Play(Dance);
        Step(players, clip, 10);
        poses = b.Recorder.Poses.Count;
        clip.Stop();
        Step(players, clip, 150);
        Assertions.Check(b.Recorder.Poses.Count == poses && b.Anims!.Holds(a.Character), "stopped and never frozen: held for 3 s");
        Step(players, clip, 50);
        Assertions.Check(b.Recorder.Poses.Count > poses && !b.Anims!.Holds(a.Character), "3 s on: the pose goes on anyway");
    }

    static void AnimFollowsStandInRemake()
    {
        var (a, b, players) = AnimPair();
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        clip.Play(Dance);
        Step(players, clip, 5);
        b.Resolver.Map.Remove((a.Me.Name, a.Me.World));
        Step(players, clip, 2);
        Assertions.Check(b.Anims!.Statuses.Single().ObjectIndex == null && !b.Anims!.Animating(Other), "the stand-in gone: played nowhere meanwhile");
        b.Resolver.Map[(a.Me.Name, a.Me.World)] = 203;
        Step(players, clip, 2);
        Assertions.Check(b.AnimTarget.Plays.SequenceEqual([(Other, Dance), (203, Dance)]) && b.AnimTarget.Cleared.Contains(203) && b.Anims!.Animating(203) &&
                         Math.Abs(b.AnimTarget.Clips[(203, false)] - clip.Time) < 1e-3, $"made again at 203: played there and moved to where the clip is now: {string.Join(", ", b.AnimTarget.Plays)}");
        // GPose left and entered again: the player forgot it, and the new stand-in came at the same index.
        b.AnimTarget.Clips.Remove((203, false));
        Step(players, clip, 2);
        Assertions.Check(b.AnimTarget.Plays.Count == 3 && b.AnimTarget.Plays[2] == (203, Dance) && Math.Abs(b.AnimTarget.Clips[(203, false)] - clip.Time) < 1e-3,
            "a new stand-in at the same index, the player's playback gone: played again there");
    }

    static void AnimStaleVersionDropped()
    {
        var ids = new SyncIds(new NoActorResolver());
        var target = new AnimTarget();
        var anims = new RemoteAnims(target, ids, new RemoteApply(new Recorder(), ids), () => 0);
        var id = Guid.NewGuid();
        anims.Enqueue(new AnimPayload(id, 10, Dance, 0, 1, false, 1, 0, 0, 0), 5_000_000);
        anims.Enqueue(new AnimPayload(id, 9, Wave, 0, 1, false, 1, 0, 0, 0), 5_100_000);
        anims.Tick(5000);
        Assertions.Check(anims.Stale == 1 && anims.Statuses.Single() is { Body: Dance, ObjectIndex: null } && !anims.Showing && target.Plays.Count == 0,
            "an older version is dropped; with no actor for the id nothing plays");
        anims.Clear();
        Assertions.Check(anims.Statuses.Count == 0 && anims.Stale == 0, "cleared");
    }

    static void AnimFreezeExemption()
    {
        var world = new StandInWorld { InGPose = true, AutoReady = true };
        world.Sources[("Bea", 40)] = BeaSource;
        var standIns = new StandIns(world, () => 0);
        var late = 0;
        standIns.FrozeLate += (_, _) => late++;
        var bea = new[] { Member(2, "Bea") };
        for (var i = 0; i < 10 && standIns.Resolve("Bea", 40) == null; i++)
            standIns.Reconcile(bea);
        Assertions.Require(standIns.Resolve("Bea", 40) == Other, "the stand-in resolved");
        var animating = true;
        standIns.Animating = index => animating && index == Other;
        var frozen = world.Frozen.Count;
        world.FreezeOff = true;
        standIns.Reconcile(bea);
        standIns.Reconcile(bea);
        Assertions.Check(world.Frozen.Count == frozen && standIns.Resolve("Bea", 40) == Other && standIns.StatusOf(2) is { State: StandInState.Ready } &&
                         !standIns.Statuses.Single().Text.Contains("not frozen", StringComparison.Ordinal), "playing a member's clip: its freeze isn't kept, it still resolves");
        animating = false;
        world.FreezeOff = false;
        standIns.Reconcile(bea);
        Assertions.Check(world.Frozen.Count == frozen + 1 && late == 0, "stopped: frozen again, and no late-freeze re-apply (the stop's own does it)");

        long now = 0;
        var actorWorld = new ActorWorld();
        var actors = new RemoteActors(actorWorld, _ => Guid.NewGuid(), () => now);
        var id = Guid.NewGuid();
        actors.Apply(id, 2, null, ActorRecord("Pip"), out _);
        for (var i = 0; i < 20 && actors.Resolve(id) == null; i++)
        {
            now += 100;
            actors.Tick(true);
        }
        Assertions.Require(actors.Resolve(id) != null, "the member's spawn resolved");
        var spawn = actors.Resolve(id)!.Value;
        var playing = true;
        actors.Animating = index => playing && index == spawn;
        actorWorld.Frozen.Clear();
        for (var i = 0; i < 3; i++)
            actors.Tick(true);
        Assertions.Check(actorWorld.Frozen.Count == 0 && actors.Resolve(id) == spawn, "a member's spawn playing their clip: its freeze isn't kept, it still resolves");
        playing = false;
        actors.Tick(true);
        Assertions.Check(actorWorld.Frozen.Count == 1, "stopped: frozen again");
    }

    static void AnimOldClientIgnores()
    {
        var (a, b, players) = AnimPair(bAnims: false);
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        var ignored = b.Session.Ignored;
        clip.Play(Dance);
        Step(players, clip, 3);
        Assertions.Check(b.Session.Ignored > ignored && b.Session.Problem == null && b.AnimTarget.Plays.Count == 0 && b.Session.State == TogetherState.Joined,
            "a session without animation sync ignores the new kinds, as an older version does");
    }

    static void AnimWindowRows()
    {
        Assertions.Check(AnimationRules.PlayedBy("Bea Bee") == "Played by Bea Bee" && AnimationRules.PlayedBy(null) == "Played by another member" &&
                         AnimationRules.PlayedBy("") == "Played by another member", "a member's actor in the Animation window: who plays it");
    }

    static void AnimLibraryShared()
    {
        using var gate = new ManualResetEventSlim();
        var reads = 0;
        var cache = new AnimationLibraryCache(() =>
        {
            Interlocked.Increment(ref reads);
            gate.Wait(5000);
            return [new(AnimationLibraryGroup.Dances, Dance, "Dance", "", "a", 0), new(AnimationLibraryGroup.Dances, Dance, "Dance 2", "", "b", 0), new(AnimationLibraryGroup.Emotes, Wave, "Wave", "", "c", 0)];
        });
        Assertions.Check(cache.Find(Dance) == null && cache.Loading(), "while it is read: nothing found");
        gate.Set();
        for (var i = 0; i < 500 && cache.Loading(); i++)
            Thread.Sleep(10);
        Assertions.Check(cache.Find(Dance)?.Name == "Dance" && cache.Find(Wave)?.Name == "Wave" && cache.Find(7) == null && reads == 1 && cache.Items.Length == 3,
            "read once: a timeline's first row found");
        var failing = new AnimationLibraryCache(() => throw new InvalidDataException("bad sheet"));
        for (var i = 0; i < 500 && failing.Loading(); i++)
            Thread.Sleep(10);
        Assertions.Check(failing.Error == "bad sheet" && failing.Find(Dance) == null && !failing.Loading(), "a failed read: its reason kept, not read again");
    }

    static void AnimPoseStops()
    {
        var ids = new SyncIds(new NoActorResolver());
        var anims = new RemoteAnims(new AnimTarget(), ids, new RemoteApply(new Recorder(), ids), () => 0);
        var id = Guid.NewGuid();
        anims.Enqueue(new AnimPayload(id, 10, Dance, 0, 1, false, 1, 0, 0, 0), 5_000_000);
        anims.Posed(id, 4_900_000);
        Assertions.Check(anims.Statuses.Single().Body == Dance, "an absolute pose from a frame before the play: it still plays");
        anims.Posed(id, 5_100_000);
        Assertions.Check(anims.Statuses.Single() is { Body: 0, Overlay: 0 }, "an absolute pose after it: the sender stopped (its stop lost)");
        anims.Enqueue(new AnimPayload(id, 9, Dance, 0, 1, false, 1, 0, 0, 0), 5_200_000);
        Assertions.Check(anims.Statuses.Single().Body == 0 && anims.Stale == 1, "an older version after it: still dropped");
        anims.Enqueue(new AnimPayload(id, 11, Dance, 0, 1, false, 2, 0, 0, 0), 5_300_000);
        Assertions.Check(anims.Statuses.Single().Body == Dance, "a newer play: plays again");
        anims.Posed(Guid.NewGuid(), 6_000_000);
        Assertions.Check(anims.Statuses.Count == 1, "a pose of an id with no playback: nothing kept for it");
    }

    static void FeedOwesStops()
    {
        long now = 1000;
        var captures = new PoseCaptures();
        var store = new EditStore();
        var game = new AnimGame(store);
        var ids = new SyncIds(new NoActorResolver());
        using var feed = new ChangeFeed(new PoseGestures(store, new PoseHistory(), captures), new ActorTransforms(), captures, game, ids, () => now) { Active = true };
        var versions = new List<long>();
        List<AnimPayload> Anims(long at)
        {
            now = at;
            captures.Frame++;
            var taken = feed.Take().OfType<AnimPayload>().ToList();
            versions.AddRange(taken.Select(anim => anim.Version));
            return taken;
        }

        game.Playing = new TogetherAnimation(Dance, 0, 1, false, 1);
        Assertions.Require(Anims(1010) is [{ Playing: true }], "a play goes out");
        feed.Active = false;
        game.Playing = null;
        Assertions.Check(Anims(1100).Count == 0, "the connection lost: nothing goes");
        feed.Active = true;
        Assertions.Check(Anims(1200) is [{ Playing: false, Plays: 1 }] && Anims(1300).Count == 0, "back: the stop owed from meanwhile goes, once");
        feed.SendAll();
        Assertions.Check(Anims(1400) is [{ Playing: false, Plays: 1 }], "a member came: told the actor, which played before, plays nothing");
        game.Playing = new TogetherAnimation(Dance, 0, 1, false, 2);
        Anims(1500);
        feed.SendAll();
        Assertions.Check(Anims(1600) is [{ Playing: true }], "a member came while it plays: the playback, no stop");
        feed.Forget(You);
        game.Playing = null;
        Assertions.Check(Anims(1700) is [{ Playing: false, Plays: 2 }], "a stop after the actor's feed was forgotten still goes");
        game.Playing = new TogetherAnimation(Dance, 0, 1, false, 3);
        Anims(1800);
        feed.ForgetPlays();
        game.Playing = null;
        Assertions.Check(Anims(1900).Count == 0, "the lobby left for good: no stop owed to the next");
        Assertions.Check(versions.Zip(versions.Skip(1)).All(pair => pair.Second > pair.First), "versions only grow, over the feeds forgotten too");
    }

    static void AnimStopFrameLost()
    {
        var (a, b, players) = AnimPair();
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        clip.Play(Dance);
        Step(players, clip, 10);
        Assertions.Require(b.Anims!.Animating(Other), "a's clip plays on its character here");
        var poses = b.Recorder.Poses.Count;
        a.Wire!.LoseNext = 1;
        clip.Stop();
        Step(players, clip);
        Assertions.Check(a.Wire.LoseNext == 0 && b.Anims!.Animating(Other), "the stop's frame lost: it still plays here");
        Step(players, clip, 3);
        Assertions.Check(b.AnimTarget.Stops.SequenceEqual([Other]) && !b.Anims!.Animating(Other) && b.Anims!.Holds(a.Character) && b.Recorder.Poses.Count == poses,
            "the whole pose sent after it stops it; the pose waits for the freeze");
        b.AnimTarget.FrozenActors.Add(Other);
        Step(players, clip, 4);
        Assertions.Check(b.Recorder.Poses.Count > poses && !b.Anims!.Holds(a.Character), "frozen again: the pose goes on it");
    }

    static void AnimStopOverGPose()
    {
        var (a, b, players) = AnimPair();
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        clip.Play(Dance);
        Step(players, clip, 10);
        // GPose left: the player forgets the clip, and the character isn't a's to send.
        a.Game.Owns.Remove(You);
        clip.Stop();
        Step(players, clip, 3);
        Assertions.Check(b.AnimTarget.Stops.SequenceEqual([Other]) && !b.Anims!.Animating(Other) && b.Anims!.Statuses.Single().Body == 0, "a left GPose: the stop still goes");
        a.Game.Owns.Add(You);
        Step(players, clip, 10);
        Assertions.Check(b.AnimTarget.Plays.Count == 1 && !b.Anims!.Animating(Other), "back in GPose: nothing plays again");
        clip.Play(Dance);
        Step(players, clip, 10);
        a.Session.ActorRemoved(You);
        clip.Stop();
        Step(players, clip, 3);
        Assertions.Check(b.AnimTarget.Plays.Count == 2 && b.AnimTarget.Stops.Count(index => index == Other) == 2 && !b.Anims!.Animating(Other),
            "a stop as the actor stops being tracked still goes");
    }

    static void AnimStopDuringDrop()
    {
        var (a, b, players, relay) = AnimRelayPair();
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        clip.Play(Dance);
        Step(players, clip, 10);
        Assertions.Require(b.Anims!.Animating(Other), "a's clip plays on its character here");
        DropWire(relay, b);
        Step(players, clip, 2);
        clip.Stop();
        Step(players, clip, 5);
        for (var i = 0; i < 2000 && b.Session.State != TogetherState.Joined; i++)
            Step(players, clip);
        Step(players, clip, 30);
        Assertions.Check(b.Session.State == TogetherState.Joined && !b.Anims!.Animating(Other) && b.Anims!.Statuses.Single().Body == 0 &&
                         !b.AnimTarget.Clips.ContainsKey((Other, false)),
            $"b back after a stopped during the drop: stopped here too (plays {b.AnimTarget.Plays.Count}, stops {b.AnimTarget.Stops.Count})");
    }

    static void AnimMotionFreeze()
    {
        var (a, b, players) = AnimPair();
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        clip.Play(Dance);
        Step(players, clip, 20);
        var poses = b.Recorder.Poses.Count;
        clip.Frozen = true;
        a.Game.MotionFrozen.Add(You);
        a.Bases[You] = PoseFixture.Model(PoseFixture.Locals(83));
        Step(players, clip);
        b.AnimTarget.FrozenActors.Add(Other);
        Step(players, clip, 2);
        Assertions.Check(b.AnimTarget.Stops.SequenceEqual([Other]) && b.Anims!.Holds(a.Character) && b.Recorder.Poses.Count == poses,
            "motion freeze stops remote playback and waits for the restored base to finish blending");
        Step(players, clip, 150);
        Assertions.Check(!b.AnimTarget.Playing(Other) && b.AnimTarget.Plays.Count == 1 && PoseDifference(a, b, Other) == null,
            "past several beats the actual frozen pose holds without restarting the timeline");
        clip.Frozen = false;
        a.Game.MotionFrozen.Remove(You);
        Step(players, clip, 20);
        Assertions.Check(!b.AnimTarget.Rates[Other].Paused && Math.Abs(b.AnimTarget.Clips[(Other, false)] - clip.Time) < 1e-3, "unfrozen: playing again, in step");
    }

    static void FrozenPair()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var a = new Player(relay, "Ada", 1, realApply: true);
        var b = new Player(relay, "Bea", 2, realApply: true);
        a.Sees(b);
        b.Sees(a);
        var players = AnimLobby(a, b);
        // Neither clip has a readable clock. Each player moves their own actor and freezes a different frame.
        a.Game.Anim = _ => new TogetherAnimation(Dance, Wave, 1, false, 1);
        b.Game.Anim = _ => new TogetherAnimation(Twirl, 0, 1, false, 1);
        Step(players, rounds: 8);
        var left = Origin with { Position = new Vector3(3, 0.1f, 4) };
        var right = Origin with { Position = new Vector3(4, 0.2f, 4), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f) };
        a.Transforms.Set(You, Origin, left);
        b.Transforms.Set(You, Origin, right);
        Step(players, rounds: 6);
        // A stand-in lost its override without raising Changed. A matching wire checksum alone can't repair that.
        b.Transforms.Forget(Other);
        foreach (var player in players)
        {
            var frame = PoseFixture.Locals(player.Seed + 10);
            player.Bases[You] = PoseFixture.Model([.. PoseFixture.Locals(player.Seed).Select((bone, i) => bone with { Rotation = frame[i].Rotation })]);
            player.Game.MotionFrozen.Add(You);
            player.AnimTarget.FrozenActors.Add(Other);
        }
        Step(players, rounds: 12);
        Assertions.Check(a.AnimTarget.Stops.SequenceEqual([Other]) && b.AnimTarget.Stops.SequenceEqual([Other]) &&
                         !a.AnimTarget.Playing(Other) && !b.AnimTarget.Playing(Other), "both timelines and the overlay ended on the stand-ins");
        Assertions.Check(a.Transforms.Get(Other)?.Value.IsApproximately(right) == true && b.Transforms.Get(Other)?.Value.IsApproximately(left) == true,
            "the freeze restores both owners' positions and turns, including the lost override");
        Assertions.Check(PoseFixture.FirstDifference(a.Final(You), b.Final(Other)) == -1 && PoseFixture.FirstDifference(b.Final(You), a.Final(Other)) == -1,
            "both actual frozen frames land through the same pose planning the game uses");
        a.Session.Dispose();
        b.Session.Dispose();
    }

    static void AnimOverlayReplacement()
    {
        var (a, b, players) = AnimPair();
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        clip.Play(0, Wave);
        Step(players, clip, 6);
        Assertions.Require(b.AnimTarget.Playing(Other), "an overlay plays alone");
        b.AnimTarget.Refuse = AnimationRules.Mounted;
        clip.Play(Twirl);
        Step(players, clip, 6);
        Assertions.Check(b.AnimTarget.Stops.SequenceEqual([Other]) && !b.AnimTarget.Playing(Other) && !b.Anims!.Animating(Other),
            "a refused replacement still releases the previous overlay");
    }

    static void AnimStopAndPlayTogether()
    {
        var (a, b, players) = AnimPair();
        var play = new AnimPayload(a.Character, 1, Dance, 0, 1, false, 1, 0, 0, 0);
        a.Session.Send(play);
        Step(players);
        a.Session.Send(play with { Version = 2, Body = 0 });
        a.Session.Send(play with { Version = 3 });
        Step(players, rounds: 2);
        Assertions.Check(b.AnimTarget.Stops.SequenceEqual([Other]) && b.AnimTarget.Plays.SequenceEqual([(Other, Dance), (Other, Dance)]),
            "stop and replay of the same timeline received together: the old playback ends exactly once");
    }

    static void AnimRefusedBodySettles()
    {
        var (a, b, players) = AnimPair();
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        a.Store.Set(new BoneKey(You, SkeletonSlot.Body, 0, "j_kao"), Nod);
        clip.Play(Dance);
        Step(players, clip, 10);
        Assertions.Require(b.AnimTarget.Offsets[Other].Count == 1, "a's clip plays here with its edits");
        var poses = b.Recorder.Poses.Count;
        b.AnimTarget.Refuse = AnimationRules.Mounted;
        clip.Play(Twirl);
        Step(players, clip, 5);
        Assertions.Check(b.AnimTarget.Stops.SequenceEqual([Other]) && !b.AnimTarget.Offsets.ContainsKey(Other) && b.Anims!.RefusalOf(a.Session.You) == AnimationRules.Mounted &&
                         b.Anims!.Holds(a.Character) && b.Recorder.Poses.Count == poses, "a body clip refused while the last plays: that one stops with its edits; the pose waits for the freeze");
        b.AnimTarget.FrozenActors.Add(Other);
        Step(players, clip, 2);
        Assertions.Check(b.Recorder.Poses.Count > poses && !b.Anims!.Holds(a.Character) && !b.Anims!.Animating(Other), "frozen again: the kept pose goes back on");
    }

    static void AnimMovesActor()
    {
        var (a, b, players) = AnimPair();
        var clip = new SenderClip();
        a.Game.Anim = clip.Read;
        clip.Play(Dance);
        Step(players, clip, 5);
        // The id shows on another actor here; the one at 202 is still there.
        b.Resolver.Map[(a.Me.Name, a.Me.World)] = 203;
        Step(players, clip, 2);
        Assertions.Check(b.AnimTarget.Stops.SequenceEqual([Other]) && b.AnimTarget.Plays.SequenceEqual([(Other, Dance), (203, Dance)]) && b.Anims!.Animating(203) &&
                         !b.Anims!.Animating(Other), "shown on another actor: the old one stops, the clip plays on the new one");
        // Another actor at 203 now, and the id shows nowhere.
        b.AnimTarget.AddressOf = index => index == 203 ? 0x9999 : 0x1000 + index;
        b.Resolver.Map.Remove((a.Me.Name, a.Me.World));
        Step(players, clip, 2);
        Assertions.Check(b.AnimTarget.Stops.SequenceEqual([Other]) && b.Anims!.Statuses.Single().ObjectIndex == null, "shown nowhere, another actor at its index: that one is left alone");
        b.AnimTarget.AddressOf = null;
        b.Resolver.Map[(a.Me.Name, a.Me.World)] = 204;
        Step(players, clip, 2);
        b.Resolver.Map.Remove((a.Me.Name, a.Me.World));
        Step(players, clip, 2);
        Assertions.Check(b.AnimTarget.Stops.SequenceEqual([Other, 204]) && !b.Anims!.Animating(204), "shown nowhere, the same actor still there: it stops");
    }

    static void AnimLeaverSpawns()
    {
        var relay = new LoopbackRelay(() => Epoch);
        var (a, aWorld) = WithActors(relay, "Ada", 1);
        var (b, bWorld) = WithActors(relay, "Bea", 2);
        var players = Lobby(relay, a, b);
        var id = ReadySpawn(a, aWorld, players);
        var clone = bWorld.Single.ObjectIndex;
        b.AnimTarget.AddressOf = index => bWorld.Live.FirstOrDefault(spawn => spawn.ObjectIndex == index).Address;
        var clip = new SenderClip();
        a.Game.Anim = index => index == Spawn ? clip.Read(You) : null;
        clip.Play(Dance);
        Tick(players, 3);
        Assertions.Require(b.AnimTarget.Plays.SequenceEqual([(clone, Dance)]) && b.Anims!.Animating(clone), "Ada's clip plays on her spawn here");
        a.Session.Leave();
        Tick(players, 3);
        Assertions.Check(b.AnimTarget.Stops.SequenceEqual([clone]) && !b.Anims!.Animating(clone) && bWorld.Live.Count == 1 && b.Ids.Resolve(id) == clone,
            "Ada left: the clip on her spawn, which stays, stops");
        a.Session.Dispose();
        b.Session.Dispose();

        var second = new LoopbackRelay(() => Epoch);
        var (c, cWorld) = WithActors(second, "Cid", 3);
        var (d, dWorld) = WithActors(second, "Dee", 4);
        var pair = Lobby(second, c, d);
        ReadySpawn(c, cWorld, pair);
        var made = dWorld.Single.ObjectIndex;
        d.AnimTarget.AddressOf = index => dWorld.Live.FirstOrDefault(spawn => spawn.ObjectIndex == index).Address;
        var other = new SenderClip();
        c.Game.Anim = index => index == Spawn ? other.Read(You) : null;
        other.Play(Dance);
        Tick(pair, 3);
        Assertions.Require(d.Anims!.Animating(made), "Cid's clip plays on his spawn here");
        c.Game.Owns.Remove(Spawn);
        cWorld.Own.Remove(Spawn);
        Tick(pair, 4);
        Assertions.Check(dWorld.Live.Count == 0 && d.Anims!.Statuses.Count == 0 && !d.Anims!.Animating(made),
            $"Cid deletes it: its playback goes with it (live {dWorld.Live.Count}, held {d.Actors!.Count}, {string.Join(", ", d.Anims!.Statuses)})");
        c.Session.Dispose();
        d.Session.Dispose();
    }

    static void AnimOneShotEnd()
    {
        var (a, b, players) = AnimPair();
        var clip = new SenderClip { Loop = false };
        b.AnimTarget.Loop = false;
        a.Game.Anim = clip.Read;
        clip.Play(Dance);
        Step(players, clip, 100);
        Assertions.Require(b.AnimTarget.Seeks.Count == 0, "a play-once clip in step");
        Step(players, clip, 40);
        var seeks = b.AnimTarget.Seeks.Count;
        // The game starts it again by itself, as the base.
        b.AnimTarget.Clips[(Other, false)] = 0.1;
        Step(players, clip, 140);
        Assertions.Check(b.AnimTarget.Seeks.Count == seeks, $"past its end: never moved, though it started again here ({b.AnimTarget.Seeks.Count - seeks} seeks)");
        clip.Play(Dance);
        Step(players, clip, 5);
        b.AnimTarget.Clips[(Other, false)] += 0.3;
        Step(players, clip);
        Assertions.Check(b.AnimTarget.Plays.Count == 2 && b.AnimTarget.Seeks.Count == seeks + 1 && Math.Abs(b.AnimTarget.Clips[(Other, false)] - clip.Time) < 1e-3,
            "played again: corrected again");
    }
}
