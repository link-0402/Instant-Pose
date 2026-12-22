using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// An actor kept in place and in its pose over a redraw (<see cref="RedrawHold"/>), against a fake game that loses what the real one was measured
/// to lose: the clips start at 0, a one-shot and an expression are dropped, the draw offset goes to 0. Then the actor list's Redraw
/// (<see cref="ActorAppearances.Redraw"/>).
/// </summary>
internal static class RedrawHoldScenarios
{
    public static void Run()
    {
        Scenarios.Run(FrozenLoop);
        Scenarios.Run(PlayingLoop);
        Scenarios.Run(FrozenOneShotAndExpression);
        Scenarios.Run(SeekedMeanwhile);
        Scenarios.Run(PlaceAndHeels);
        Scenarios.Run(MovedMeanwhile);
        Scenarios.Run(NewHeels);
        Scenarios.Run(TransformsPlaceLeft);
        Scenarios.Run(RedrawnTwice);
        Scenarios.Run(RedrawnBetweenTicks);
        Scenarios.Run(OtherBody);
        Scenarios.Run(AnimationWindowsClips);
        Scenarios.Run(NothingToHold);
        Scenarios.Run(NeverBack);
        Scenarios.Run(RedrawCommand);
        Scenarios.Run(RedrawRefused);
        Scenarios.Run(Offered);
    }

    private const int You = 201;
    private const ushort Idle = 3, Wave = 706, Smile = 605;
    private static readonly LookActor Actor = new(You, 0x10000);
    private static readonly Vector3 Spot = new(1, 2, 3), Heels = new(0, 0.095f, 0);

    /// <summary>One clip of the fake: how long it is.</summary>
    private static float Length(ushort timeline) => timeline switch { Idle => 14.53f, Wave => 4.63f, _ => 2f };

    private sealed class FakeGame : IRedrawHoldGame
    {
        public readonly List<string> Calls = [];
        public readonly HeldState Live = new() { ObjectPosition = Spot, Offset = Heels, Position = Spot + Heels };
        public bool Tracked = true, Frozen = true, Fits = true;
        public ushort Base = Idle;
        public long Clock;
        private nint next = 0x100;

        public bool InGPose { get; set; } = true;

        public IEnumerable<LookActor> Actors => Tracked ? [Actor] : [];

        public RedrawHold Hold(Func<LookActor, bool>? skip = null) => new(this, () => Clock, skip);

        /// <summary>The timeline in its slot with a control bound at 0, not started yet, as the game does it.</summary>
        public void Start(ushort timeline)
        {
            var slot = timeline == Smile ? 2 : 0;
            Live.Timelines[slot] = timeline;
            Live.Clips.RemoveAll(clip => clip.Partial == slot);
            Live.Clips.Add(new HeldClip(next++, slot, 0, Length(timeline), 1, 0));
        }

        /// <summary>One frame of the game: controls bound last frame start at 0, running ones move on unless frozen.</summary>
        private readonly HashSet<nint> started = [];

        public void Frame()
        {
            Clock += 100;
            for (var i = 0; i < Live.Clips.Count; i++)
            {
                var clip = Live.Clips[i];
                var speed = Frozen ? 0 : 1;
                Live.Clips[i] = started.Add(clip.Control) ? clip with { Time = 0, Speed = speed } : clip with { Time = clip.Time + 0.1f * speed, Speed = speed };
            }
        }

        public void Gone()
        {
            Live.Body = HeldBody.None;
            Live.Clips.Clear();
        }

        /// <summary>The new body: the base clip bound, no expression, no draw offset, drawn at the game object's spot.</summary>
        public void Back()
        {
            Live.Body = HeldBody.Final;
            Array.Clear(Live.Timelines);
            Live.Offset = Vector3.Zero;
            Live.Position = Live.ObjectPosition;
            Start(Base);
        }

        public void ReadPlace(LookActor actor, HeldState into)
        {
            Read(actor, into);
            if (into.Body == HeldBody.Final)
                into.Body = HeldBody.Drawn;
        }

        public void Read(LookActor actor, HeldState into)
        {
            into.Body = Live.Body;
            into.Identity = Live.Identity;
            into.Kind = Live.Kind;
            into.ObjectPosition = Live.ObjectPosition;
            into.ObjectRotation = Live.ObjectRotation;
            into.Offset = Live.Offset;
            into.Position = Live.Position;
            into.Rotation = Live.Rotation;
            into.Overridden = Live.Overridden;
            into.Play = Live.Play;
            Live.Timelines.CopyTo(into.Timelines, 0);
            into.Clips.Clear();
            into.Clips.AddRange(Live.Clips);
        }

        public void SetPlace(LookActor actor, Vector3 position, Quaternion rotation)
        {
            Calls.Add("place");
            (Live.Position, Live.Rotation) = (position, rotation);
        }

        public bool PlayTimeline(LookActor actor, ushort timeline)
        {
            if (!Fits)
                return false;
            Calls.Add($"play {timeline}");
            Start(timeline);
            return true;
        }

        /// <summary>Simple Heels sets its height: added to the offset it finds, which it takes for the actor's own.</summary>
        public void SimpleHeels(Vector3 height)
        {
            Live.Offset += height;
            Live.Position = Live.ObjectPosition + Live.Offset;
        }

        public void SetTime(LookActor actor, HeldClip clip, float time)
        {
            Calls.Add("time");
            var at = Live.Clips.FindIndex(now => now.Control == clip.Control);
            Live.Clips[at] = Live.Clips[at] with { Time = time };
        }

        public float Time(int slot = 0) => Live.Clips.Single(clip => clip.Partial == slot).Time;
    }

    /// <summary>An actor standing with <paramref name="timelines"/> playing at 1.7 seconds, seen by the hold.</summary>
    private static (FakeGame Game, RedrawHold Hold) Standing(params ushort[] timelines)
    {
        var game = new FakeGame();
        game.Live.Body = HeldBody.Final;
        foreach (var timeline in timelines)
            game.Start(timeline);
        game.Frame();
        for (var i = 0; i < game.Live.Clips.Count; i++)
            game.Live.Clips[i] = game.Live.Clips[i] with { Time = 1.7f };
        var hold = game.Hold();
        hold.Step();
        Assertions.Check(game.Calls.Count == 0 && !hold.Restoring(You), "a standing actor is only read");
        return (game, hold);
    }

    private static void Tick(FakeGame game, RedrawHold hold, int ticks = 1)
    {
        for (var i = 0; i < ticks; i++)
        {
            game.Frame();
            hold.Step();
        }
    }

    private static void Redraw(FakeGame game, RedrawHold hold)
    {
        game.Gone();
        Tick(game, hold, 3);
        game.Back();
        hold.Step();
    }

    private static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-4f;

    private static void FrozenLoop()
    {
        var (game, hold) = Standing(Idle);
        Redraw(game, hold);
        Assertions.Check(Near(game.Time(), 1.7f), "the clip is moved to its time in the tick the body is there");
        Tick(game, hold, 2);
        Assertions.Check(Near(game.Time(), 1.7f), "the game's start put it back to 0: moved again");
        Tick(game, hold, 12);
        Assertions.Check(Near(game.Time(), 1.7f) && !hold.Restoring(You) && hold.Restored == 1, "it stays there, and the hold is done");
        Assertions.Check(!game.Calls.Any(call => call.StartsWith("play", StringComparison.Ordinal)), "the base clip isn't started a second time");
    }

    private static void PlayingLoop()
    {
        var (game, hold) = Standing(Idle);
        game.Frozen = false;
        Tick(game, hold);
        Assertions.Check(Near(game.Time(), 1.8f), "playing on");
        Redraw(game, hold);
        Tick(game, hold);
        Assertions.Check(Near(game.Time(), 1.8f), "started, it goes on from where it was");
        Tick(game, hold, 4);
        Assertions.Check(Near(game.Time(), 2.2f), "and isn't held back after that");
    }

    private static void FrozenOneShotAndExpression()
    {
        var (game, hold) = Standing(Wave, Smile);
        Redraw(game, hold);
        Assertions.Check(game.Calls.Count(call => call == $"play {Wave}") == 1 && game.Calls.Count(call => call == $"play {Smile}") == 1, "the wave and the smile the redraw dropped start again, once");
        Tick(game, hold, 2);
        game.Live.Timelines[2] = 0;
        game.Live.Clips.RemoveAll(clip => clip.Partial == 2);
        Tick(game, hold, 12);
        Assertions.Check(Near(game.Time(), 1.7f) && Near(game.Time(2), 1.7f) && !hold.Restoring(You), "both at the time they had, the smile after the game cleared it once more");
        Assertions.Check(game.Calls.Count(call => call == $"play {Wave}") == 1 && game.Calls.Count(call => call == $"play {Smile}") == 2, "nothing else is started twice");

        var (small, refused) = Standing(Wave);
        small.Fits = false;
        Redraw(small, refused);
        Tick(small, refused, 12);
        Assertions.Check(small.Live.Timelines[0] == Idle && small.Calls.All(call => call == "place"), "a file with bones the skeleton lacks isn't started: the game's base clip stays");
    }

    private static void SeekedMeanwhile()
    {
        var (game, hold) = Standing(Idle);
        Redraw(game, hold);
        Tick(game, hold, 2);
        game.Live.Clips[0] = game.Live.Clips[0] with { Time = 5 };
        Tick(game, hold, 10);
        Assertions.Check(Near(game.Time(), 5), "a clip something else moved since stays where that put it");
    }

    private static void PlaceAndHeels()
    {
        var (game, hold) = Standing(Idle);
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1);
        game.Live.Rotation = turned;
        Tick(game, hold);
        game.Gone();
        Tick(game, hold, 2);
        Assertions.Check(game.Calls.Count == 0, "with no body nothing is written");
        game.Back();
        game.Live.Body = HeldBody.Drawn;
        game.Live.Rotation = Quaternion.Identity;
        hold.Step();
        Assertions.Check(game.Live.Position == Spot + Heels && game.Live.Rotation == turned, "drawn where it was, heels' height and all, before the body is animated");
        game.Live.Body = HeldBody.Final;
        Tick(game, hold, 20);
        Assertions.Check(!hold.Restoring(You) && game.Live.Position == Spot + Heels && game.Live.Offset == Vector3.Zero, "it stays up after the pose is back, the offset left to Simple Heels");
        (game.Live.Position, game.Live.Rotation) = (Spot, Quaternion.Identity);
        hold.StepLate();
        Assertions.Check(game.Live.Position == Spot + Heels && game.Live.Rotation == turned, "put on its spot by the game after the tick: back in the same frame");
        game.Gone();
        Tick(game, hold, 2);
        hold.StepLate();
        game.Back();
        Tick(game, hold, 20);
        Assertions.Check(game.Live.Position == Spot + Heels, "redrawn again before Simple Heels came: still at the first height");
        game.SimpleHeels(Heels);
        Tick(game, hold, 2);
        Assertions.Check(game.Live.Offset == Heels && game.Live.Position == Spot + Heels, "Simple Heels sets its height once, not on top of ours");
        var calls = game.Calls.Count(call => call == "place");
        game.Live.Position = Spot;
        Tick(game, hold, 2);
        hold.StepLate();
        Assertions.Check(game.Calls.Count(call => call == "place") == calls, "from then on the place is the game's again");

        var (flat, barefoot) = Standing(Idle);
        Redraw(flat, barefoot);
        Tick(flat, barefoot, RedrawHold.HeightTicks + 20);
        Assertions.Check(flat.Live.Position == Spot, "a new look without heels ends on the ground");
    }

    private static void MovedMeanwhile()
    {
        var (game, hold) = Standing(Idle);
        game.Gone();
        Tick(game, hold);
        game.Live.ObjectPosition = new Vector3(9, 0, 9);
        game.Back();
        hold.StepLate();
        Tick(game, hold, 8);
        Assertions.Check(game.Live.Position == new Vector3(9, 0, 9) && game.Live.Offset == Vector3.Zero, "an actor moved meanwhile stays where it was moved");
        Assertions.Check(Near(game.Time(), 1.7f), "and still has its pose");
    }

    private static void NewHeels()
    {
        var (game, hold) = Standing(Idle);
        Redraw(game, hold);
        var higher = new Vector3(0, 0.2f, 0);
        (game.Live.Offset, game.Live.Position) = (higher, Spot + higher);
        Tick(game, hold, 8);
        Assertions.Check(game.Live.Offset == higher && game.Live.Position == Spot + higher, "a height Simple Heels sets for the new body wins");
    }

    private static void TransformsPlaceLeft()
    {
        var (game, hold) = Standing(Idle);
        game.Live.Overridden = true;
        Tick(game, hold);
        Redraw(game, hold);
        Assertions.Check(!game.Calls.Contains("place"), "an actor transform's place is written by its own service");
        var (other, later) = Standing(Idle);
        other.Gone();
        Tick(other, later);
        other.Live.Overridden = true;
        other.Back();
        later.Step();
        Assertions.Check(!other.Calls.Contains("place"), "also when it was set while the body was gone");
    }

    private static void RedrawnTwice()
    {
        var (game, hold) = Standing(Wave);
        Redraw(game, hold);
        Tick(game, hold);
        Redraw(game, hold);
        Tick(game, hold, 12);
        Assertions.Check(Near(game.Time(), 1.7f) && game.Live.Timelines[0] == Wave && game.Live.Position == Spot + Heels, "redrawn again before it settled: the first body's pose and place still hold");
        Assertions.Check(hold.Restored == 1 && game.Calls.Count(call => call == $"play {Wave}") == 2, "the wave started once on each body");
    }

    private static void RedrawnBetweenTicks()
    {
        var (game, hold) = Standing(Idle);
        game.Live.Identity = (0x900, 0x901);
        game.Back();
        hold.Step();
        Assertions.Check(hold.Restoring(You) && Near(game.Time(), 1.7f), "another body with no gap seen counts as a redraw");
    }

    private static void OtherBody()
    {
        var (game, hold) = Standing(Wave, Smile);
        game.Gone();
        Tick(game, hold);
        game.Live.Kind = (90, 0, 1301);
        game.Back();
        Tick(game, hold, 8);
        Assertions.Check(!game.Calls.Any(call => call.StartsWith("play", StringComparison.Ordinal)), "a look change to another race starts no timeline unchecked");
        Assertions.Check(game.Live.Position == Spot + Heels && Near(game.Time(), 0), "the place holds; a clip of another length isn't moved");
    }

    private static void AnimationWindowsClips()
    {
        var (game, hold) = Standing(Wave);
        game.Live.Play = new HeldPlay(Wave, 0, 1, false);
        Tick(game, hold);
        game.Gone();
        game.Live.Play = new HeldPlay(Wave, 0, 1, true);
        Tick(game, hold);
        game.Back();
        hold.Step();
        Assertions.Check(!game.Calls.Contains($"play {Wave}") && !game.Calls.Contains("time"), "its clip is left to it to start");
        game.Start(Wave);
        game.Live.Play = new HeldPlay(Wave, 0, 2, false);
        Tick(game, hold, 4);
        Assertions.Check(!game.Calls.Contains($"play {Wave}") && Near(game.Time(), 1.7f), "started by it, the clip gets its time");
        game.Start(Wave);
        game.Live.Play = new HeldPlay(Wave, 0, 3, false);
        Tick(game, hold, 4);
        Assertions.Check(Near(game.Time(), 0), "restarted by the user meanwhile: it plays from its start");

        var (other, later) = Standing(Wave);
        other.Live.Play = new HeldPlay(Wave, 0, 1, false);
        Tick(other, later);
        other.Gone();
        Tick(other, later);
        other.Live.Play = default;
        other.Back();
        Tick(other, later, 8);
        Assertions.Check(!other.Calls.Contains($"play {Wave}") && Near(other.Time(), 0), "stopped or refused meanwhile: nothing of it comes back");
    }

    private static void NothingToHold()
    {
        var game = new FakeGame();
        game.Live.Body = HeldBody.None;
        var hold = game.Hold();
        hold.Step();
        game.Back();
        Tick(game, hold, 3);
        Assertions.Check(game.Calls.Count == 0 && !hold.Restoring(You), "an actor drawn for the first time is left as the game draws it");

        var spawning = true;
        var held = game.Hold(_ => spawning);
        held.Step();
        game.Gone();
        held.Step();
        spawning = false;
        game.Back();
        held.Step();
        Assertions.Check(game.Calls.Count == 0 && !held.Restoring(You), "a spawn still being set up isn't held");
        spawning = true;
        Redraw(game, held);
        Assertions.Check(held.Restoring(You), "once set up it is, also over its spawner's next redraw for a new look");

        var (gone, forgets) = Standing(Idle);
        forgets.Forget(You);
        Redraw(gone, forgets);
        Assertions.Check(gone.Calls.Count == 0, "an actor forgotten leaves nothing to the next one at its index");

        var (ended, after) = Standing(Idle);
        ended.InGPose = false;
        after.Step();
        ended.InGPose = true;
        Redraw(ended, after);
        Assertions.Check(ended.Calls.Count == 0, "GPose's end forgets everything");
    }

    private static void NeverBack()
    {
        var (game, hold) = Standing(Idle);
        game.Gone();
        Tick(game, hold);
        Assertions.Check(hold.Restoring(You), "waiting for the body");
        game.Clock += RedrawHold.WaitTime;
        Tick(game, hold);
        Assertions.Check(!hold.Restoring(You), "given up on after a while");
        game.Back();
        hold.Step();
        Assertions.Check(game.Calls.Count == 0, "a body long after is a new start");
    }

    private static void RedrawCommand()
    {
        var game = new AppearanceScenarios.FakeGame();
        game.Add(You, Actor.Address);
        var looks = new ActorAppearances(game);
        var before = game.Actors[You].DrawObject;
        Assertions.Check(looks.Redraw(You) == null && looks.Redrawing(You) != null && game.Calls.SequenceEqual([$"DisableDraw {You}"]), "the body is taken away, no look written");
        Assertions.Check(looks.Redraw(You) == ActorAppearances.AlreadyRedrawing, "one redraw at a time");
        for (var frame = 0; frame < 4; frame++)
            looks.Step();
        Assertions.Check(looks.Redrawing(You) == null && game.Actors[You].DrawObject != before && game.Calls.SequenceEqual([$"DisableDraw {You}", $"EnableDraw {You}"]), "drawn again, nothing else called");
        Assertions.Check(looks.Baseline.Count == 0, "it counts as no look change");
    }

    private static void RedrawRefused()
    {
        var game = new AppearanceScenarios.FakeGame();
        game.Add(You, Actor.Address);
        game.Add(5, 0x20000);
        var looks = new ActorAppearances(game, standIn: index => index == You);
        Assertions.Check(looks.Redraw(5) != null && looks.Redraw(210) != null, "nothing outside the GPose actors, no actor that isn't there");
        game.Actors[You].DrawObject = 0;
        Assertions.Check(looks.Redraw(You) != null && game.Calls.Count == 0, "an actor not drawn isn't redrawn");
        game.Actors[You].DrawObject = 0x1;
        Assertions.Check(looks.Redraw(You) == null && looks.Redrawing(You)!.Target == null, "a stand-in is redrawn too, with no toggle to set");
        for (var frame = 0; frame < 4; frame++)
            looks.Step();
        Assertions.Check(looks.Redrawing(You) == null && game.Calls.Count == 2, "and finishes");
        game.InGPose = false;
        Assertions.Check(looks.Redraw(You) != null, "only in GPose");
    }

    private static void Offered()
    {
        Assertions.Check(Enum.GetValues<ActorKind>().All(kind => ActorRules.Refusal(kind, ActorAction.Redraw) == null), "Redraw is offered on every kind of actor");
        Assertions.Check(!Hotkeys.Of(Hotkeys.Defaults, HotkeyAction.RedrawActors).IsBound && Hotkeys.Pressing.Contains(HotkeyAction.RedrawActors), "its hotkey is unbound by default and pressed like the others");
    }
}
