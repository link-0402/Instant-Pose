using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Windows;

/// <summary>
/// The animations a scene load starts (<see cref="SceneAnimation"/>), through <see cref="AnimationPlayer"/>: each clip played, then held at the
/// time it was saved at, so the pose goes on over the frame it was made on; let run once the poses are on. Framework thread only.
/// </summary>
internal sealed class SceneAnimating(PoseSession session)
{
    /// <summary>The ticks a clip is held at its time before the pose may go on: the pose is made over a frame drawn that way.</summary>
    private const int HoldTicks = 3;

    private sealed class Run(SceneAnimation animation)
    {
        public readonly SceneAnimation Animation = animation;
        public int Started, Held;
        public bool Done;
    }

    private readonly Dictionary<ActorId, Run> runs = [];

    /// <summary>The next step for the actor, one a tick; whether its clips are held at their time, or can't play.</summary>
    public bool Step(ActorPose actor, SceneAnimation animation)
    {
        var id = new ActorId(actor.ObjectIndex, actor.Address);
        if (!runs.TryGetValue(id, out var run))
            runs[id] = run = new Run(animation);
        if (run.Done)
            return true;
        var player = session.Animations;
        if (run.Started < animation.Clips.Count)
        {
            if (session.AnimationList.Loading())
                return false;
            // A clip a tick, the body's first: it ends the one over it as it starts.
            if (session.AnimationList.Find(animation.Clips[run.Started].Timeline) is not { } item || player.Play(actor, item) != null)
                return run.Done = true;
            run.Started++;
            return false;
        }
        if (player.Playing(actor) is not { } playing)
            return run.Done = true;
        bool Over(SceneClip clip) => clip.Timeline == playing.Overlay;
        if (run.Held == 0 && animation.Clips.Any(clip => player.ReadTime(actor, Over(clip)) == null))
            return false;
        player.SetPaused(actor, true);
        foreach (var clip in animation.Clips)
            player.Seek(actor, clip.Time, Over(clip));
        return run.Done = ++run.Held > HoldTicks;
    }

    /// <summary>Lets the actor's clips run at their saved speed, or stay paused when they were; nothing for an actor none was started on.</summary>
    public void RunOn(ActorPose actor)
    {
        if (!runs.Remove(new ActorId(actor.ObjectIndex, actor.Address), out var run) || run.Started == 0)
            return;
        session.Animations.SetSpeed(actor, run.Animation.Speed);
        session.Animations.SetPaused(actor, run.Animation.Paused);
    }

    /// <summary>Lets every actor's clips run, in one tick so they stay in step.</summary>
    public void RunAll()
    {
        foreach (var id in runs.Keys.ToList())
            if (session.Tracker.Find(id.ObjectIndex) is { } actor && actor.Address == id.Address)
                RunOn(actor);
        runs.Clear();
    }

    /// <summary>What the actor plays, for a scene; null for nothing, or while a clip's time can't be read.</summary>
    public static SceneAnimation? Read(AnimationPlayer player, ActorPose actor)
    {
        if (player.Playing(actor) is not { Waiting: false } playing)
            return null;
        var clips = new List<SceneClip>();
        foreach (var (timeline, over) in new[] { (playing.Body, false), (playing.Overlay, true) })
            if (timeline != 0 && player.ReadTime(actor, over) is { } time)
                clips.Add(new SceneClip(timeline, MathF.Max(0, time.Time)));
        return clips.Count == 0 ? null : new SceneAnimation(clips, playing.Speed, playing.Paused);
    }
}
