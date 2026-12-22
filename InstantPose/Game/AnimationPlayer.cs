using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>What an actor plays in the Animation window: the animations' names, whether paused, waiting for a redraw to end, and the speed.</summary>
internal readonly record struct AnimationStatus(string Name, bool Paused, bool Waiting, float Speed);

/// <summary>
/// Game animations played on GPose actors, one playback per actor, as Instant Edit's <c>Services/Animations/Preview/AnimationPlayback.cs</c>
/// plays its preview, after Brio's <c>Capabilities/Actor/ActionTimelineCapability.cs</c>: AnimLock, the timeline made the base override and
/// started (an upper-body or additive one plays over the actor's base instead), slot speeds 0 to 2 for the speed and 0 for a pause. The body
/// clip and the clip over it are kept apart, as Instant Edit's release keeps the held base and its replay plays it again (the clip over it a tick
/// later). The actor's mode, base
/// override and slot speeds are kept at its first play and go back at Stop, which plays its own base again (the idle without one). The skeleton
/// check (<see cref="AnimationFit"/>) runs before every play, the redraw's replay included: a redraw keeps the hold on the actor and the game
/// plays it on the new body unchecked, so the hold comes off as the body goes (or its bone counts change between ticks) and the clips play again
/// through the check once it is back. No hold or overlay is left set: Stop, an actor that goes (forgotten, never touched), a spawn's delete,
/// GPose's end (the fields written back, nothing played) and the unload (<see cref="RestoreAll"/>). A user's play unfreezes a frozen actor's
/// motion first; a redraw's replay keeps the freeze. GPose Together reads what plays, each clip's time, and seeks it (<c>AnimationPlayer.Time.cs</c>).
/// Without Instant Edit's sounds, held draw offsets, face rows and timeline fingerprints. Framework thread only.
/// </summary>
internal sealed unsafe partial class AnimationPlayer(ActorTracker tracker, Func<bool> gposing, AnimationFit fit, IPluginLog log)
{
    private static readonly uint[] SpeedSlots = [0, 1, 2];

    private readonly Dictionary<int, Session> sessions = [];
    private readonly Dictionary<int, (nint Address, string Text)> refusals = [];

    private sealed class Session
    {
        public required nint Address { get; init; }
        public required CharacterModes Mode { get; init; }
        public required byte ModeParam { get; init; }
        public required ushort BaseOverride { get; init; }
        public required float[] Speeds { get; init; }
        // The clip held as the base, and the upper body or additive clip over it; either may be missing.
        public AnimationLibraryItem? Body { get; set; }
        public AnimationLibraryItem? OverlayItem { get; set; }
        // A restart's or a replay's overlay, played the tick after its body clip.
        public AnimationLibraryItem? PendingOverlay { get; set; }
        // The overlay's slot and timeline, while it may still play there.
        public (uint Slot, ushort Timeline)? Overlay { get; set; }
        // The body skeleton's size the last play was checked against.
        public (int Bones, int Floats)? Size { get; set; }
        // The hold came off for a redraw; the clips play again once the body is back.
        public bool Released { get; set; }
        public bool Paused { get; set; }
        public float Speed { get; set; } = 1;
        // Whether the slot speeds were changed (a speed or a pause), so they go back at the stop.
        public bool SpeedSet { get; set; }
        // Plays and restarts, replays included: GPose Together tells a fresh play by it.
        public int Plays { get; set; }
        // The bindings of the body clip's and the overlay's Havok controls, and the timeline each set was learned for (AnimationPlayer.Time.cs).
        public HashSet<nint> BodyBindings { get; } = [];
        public HashSet<nint> OverlayBindings { get; } = [];
        public ushort BodyLearned { get; set; }
        public ushort OverlayLearned { get; set; }
        // The length of each clip's longest control learned, in seconds (0 while none was): its time is read from a control of that length.
        public float BodyLength { get; set; }
        public float OverlayLength { get; set; }
        // While a play's controls haven't come yet: the controls there before it, which clip it was, and when.
        public HashSet<nint>? Before { get; set; }
        public bool LearnOverlay { get; set; }
        public long LearnSince { get; set; }
        // A seek written while its clip's controls were bound but not started, written again once they run.
        public (float Seconds, bool Overlay, long At)? StartSeek { get; set; }
    }

    /// <summary>How many actors play an animation.</summary>
    public int Count => sessions.Count;

    /// <summary>What the actor plays, or null.</summary>
    public AnimationStatus? Status(ActorPose actor)
    {
        if (Find(actor) is not { } session)
            return null;
        var overlay = session.OverlayItem ?? session.PendingOverlay;
        var name = session.Body is { } body
            ? overlay is { } over ? $"{body.Name} + {over.Name}" : body.Name
            : overlay?.Name ?? "Starting…";
        return new AnimationStatus(name, session.Paused, session.Released, session.Speed);
    }

    /// <summary>Why the actor's last play was refused, until it plays or stops.</summary>
    public string? Refusal(ActorPose actor) => refusals.TryGetValue(actor.ObjectIndex, out var refusal) && refusal.Address == actor.Address ? refusal.Text : null;

    /// <summary>
    /// Plays <paramref name="item"/> on the actor through the checks; why not, or null. With <paramref name="unfreeze"/> (a user's play or
    /// restart) a frozen actor's motion is unfrozen first; a redraw's replay keeps the freeze. With <paramref name="keepPause"/> (a restart, a
    /// replay) a paused playback stays paused.
    /// </summary>
    public string? Play(ActorPose actor, AnimationLibraryItem item, bool keepPause = false, bool unfreeze = true)
    {
        var character = tracker.Validate(actor);
        if (Refuse(actor, character, item) is { } problem)
            return Refused(actor, problem);
        // Before the capture, so the stop doesn't put the freeze's speeds back.
        if (unfreeze && GPoseService.MotionFrozen(character))
        {
            GPoseService.ToggleMotionFreeze(character);
            if (GPoseService.MotionFrozen(character))
                return Refused(actor, AnimationRules.StillFrozen);
            log.Information($"Unfroze actor {actor.ObjectIndex}'s motion to play an animation.");
        }
        refusals.Remove(actor.ObjectIndex);
        var session = Find(actor) ?? Capture(actor, character);
        sessions[actor.ObjectIndex] = session;
        try
        {
            // Before the start, so a throw in it (a replay's included) restores the fields StartBody wrote.
            session.Released = false;
            session.PendingOverlay = null;
            var before = Controls(character, null);
            var overlay = StartBody(character, session, item.Timeline) > 0;
            if (overlay)
                session.OverlayItem = item;
            else
            {
                // A body clip ended the overlay as it started.
                session.Body = item;
                session.OverlayItem = null;
                session.OverlayBindings.Clear();
                session.OverlayLearned = 0;
                session.OverlayLength = 0;
            }
            session.Plays++;
            Learn(character, session, before, overlay, item.Timeline);
            session.Size = AnimationFit.PartialSize(character, 0);
            if (!keepPause)
                session.Paused = false;
            if (session.SpeedSet && !GPoseService.MotionFrozen(character))
                Apply(character, session);
            return null;
        }
        catch (Exception error)
        {
            log.Warning(error, $"Timeline {item.Timeline} couldn't start on actor {actor.ObjectIndex}; its playback stops.");
            sessions.Remove(actor.ObjectIndex);
            try { Restore(character, session); }
            catch (Exception restore) { log.Warning(restore, $"Could not restore actor {actor.ObjectIndex} after the failed start."); }
            return Refused(actor, AnimationRules.StartFailed);
        }
    }

    /// <summary>Plays each actor's clips again from their start through the checks, the body clip in this tick and the overlay in the next; a refused one stops.</summary>
    public void Restart(IEnumerable<ActorPose> actors)
    {
        foreach (var actor in actors)
            if (Find(actor) is { Released: false } session && !Replay(actor, session, unfreeze: true))
                Stop(actor, keepRefusal: true);
    }

    public void SetPaused(ActorPose actor, bool paused)
    {
        if (Find(actor) is not { } session)
            return;
        session.Paused = paused;
        session.SpeedSet = true;
        if (!session.Released && tracker.Validate(actor) is var character && character != null)
            Apply(character, session);
    }

    public void SetSpeed(ActorPose actor, float speed)
    {
        if (Find(actor) is not { } session)
            return;
        session.Speed = AnimationRules.ClampSpeed(speed);
        session.SpeedSet = true;
        if (!session.Released && tracker.Validate(actor) is var character && character != null)
            Apply(character, session);
    }

    /// <summary>The actor's speeds, base override and mode go back, and it plays its own base again.</summary>
    public void Stop(ActorPose actor, bool keepRefusal = false)
    {
        if (!keepRefusal)
            refusals.Remove(actor.ObjectIndex);
        if (Find(actor) is not { } session)
            return;
        sessions.Remove(actor.ObjectIndex);
        if (gposing() && tracker.Validate(actor) is var character && character != null)
            Restore(character, session);
    }

    /// <summary>
    /// Each tick after the tracker's: a playback whose actor is gone is forgotten, a redraw's body going (or a body of another size) releases
    /// the hold and its return plays the clips again through the checks, keeping a freeze, then the speeds are held.
    /// </summary>
    public void Step()
    {
        if (sessions.Count == 0)
            return;
        foreach (var (index, session) in sessions.ToArray())
        {
            var actor = tracker.Find(index);
            var character = actor != null && actor.Address == session.Address ? tracker.Validate(actor) : null;
            if (actor == null || character == null)
            {
                sessions.Remove(index);
                continue;
            }
            try
            {
                var size = AnimationFit.PartialSize(character, 0);
                // Not before the game started the actor's own base on the new body: started over the clip, it stayed on a frozen actor (measured).
                var back = size != null && (!session.Released || AnimationFit.BodyFinal(character));
                switch (AnimationRules.Redraw(true, session.Released, back, AnimationRules.BodyChanged(session.Size, size)))
                {
                    case RedrawStep.Release:
                        Release(character, session, size != null);
                        continue;
                    case RedrawStep.Wait:
                        continue;
                    case RedrawStep.Resume:
                        if (!Replay(actor, session, unfreeze: false))
                            Stop(actor, keepRefusal: true);
                        continue;
                }
                // GPose's motion freeze holds the clip while it is on: the speeds aren't written over it.
                if (session.PendingOverlay is { } next)
                {
                    session.PendingOverlay = null;
                    if (Play(actor, next, keepPause: true, unfreeze: false) != null)
                    {
                        Stop(actor, keepRefusal: true);
                        continue;
                    }
                }
                if (session.SpeedSet && !GPoseService.MotionFrozen(character))
                    Apply(character, session);
                StepTime(index, character, session);
            }
            catch (Exception error)
            {
                log.Warning(error, $"The animation on actor {index} failed; it stops.");
                sessions.Remove(index);
                try { Restore(character, session); }
                catch (Exception restore) { log.Warning(restore, $"Could not restore actor {index} after its animation failed."); }
            }
        }
    }

    /// <summary>The actor went (the tracker dropped it, or a spawn is deleted): its playback is forgotten with no game call.</summary>
    public void ActorGone(int objectIndex)
    {
        sessions.Remove(objectIndex);
        refusals.Remove(objectIndex);
    }

    /// <summary>
    /// GPose ended: on each actor still there, its speeds, base override and mode are written back as fields, with nothing played (the game
    /// takes the GPose actors down), and every playback is forgotten.
    /// </summary>
    public void GPoseEnded()
    {
        foreach (var (index, session) in sessions)
        {
            if (tracker.Find(index) is not { } actor || actor.Address != session.Address || tracker.Validate(actor) is var character && character == null)
                continue;
            try
            {
                RestoreSpeeds(character, session);
                if (!session.Released)
                    WriteBack(character, session);
            }
            catch (Exception error)
            {
                log.Warning(error, $"Could not restore actor {index} as GPose ended.");
            }
        }
        sessions.Clear();
        refusals.Clear();
    }

    /// <summary>The unload: every actor still there in GPose is restored as Stop restores it, then every playback is forgotten.</summary>
    public void RestoreAll()
    {
        if (gposing())
            foreach (var (index, session) in sessions)
            {
                if (tracker.Find(index) is not { } actor || actor.Address != session.Address || tracker.Validate(actor) is var character && character == null)
                    continue;
                try { Restore(character, session); }
                catch (Exception error) { log.Warning(error, $"Could not restore actor {index}'s animation at unload."); }
            }
        sessions.Clear();
        refusals.Clear();
    }

    /// <summary>
    /// The body clip played again through the checks, and the clip over it the next tick (<see cref="AnimationRules.ReplayOrder"/>), as GPose
    /// Together's receiver plays them, so each clip's own controls are learned apart; false when the first was refused.
    /// </summary>
    private bool Replay(ActorPose actor, Session session, bool unfreeze)
    {
        var order = AnimationRules.ReplayOrder(session.Body, session.OverlayItem ?? session.PendingOverlay);
        if (order.Count == 0)
            return true;
        if (Play(actor, order[0], keepPause: true, unfreeze: unfreeze) != null)
            return false;
        if (order.Count > 1)
            session.PendingOverlay = order[1];
        return true;
    }

    private Session? Find(ActorPose actor)
    {
        if (!sessions.TryGetValue(actor.ObjectIndex, out var session))
            return null;
        if (session.Address == actor.Address)
            return session;
        // Another actor at the index: the old playback's actor is gone.
        sessions.Remove(actor.ObjectIndex);
        return null;
    }

    private string Refused(ActorPose actor, string problem)
    {
        refusals[actor.ObjectIndex] = (actor.Address, problem);
        return problem;
    }

    /// <summary>Why the actor can't play now (Instant Edit's <c>Problem</c>, a human body, then the skeleton check); null when it can.</summary>
    private string? Refuse(ActorPose actor, Character* character, AnimationLibraryItem item)
    {
        var mounted = character != null && character->Mode is CharacterModes.Mounted or CharacterModes.RidingPillion;
        var drawn = character != null && AnimationFit.BodyDrawn(character);
        if (AnimationRules.PlayProblem(gposing(), character != null, actor.ObjectIndex, mounted, drawn, drawn && AnimationFit.RaceCode(character) != null) is { } problem)
            return problem;
        try
        {
            return fit.Check(actor.ObjectIndex, character, item);
        }
        catch (Exception error)
        {
            log.Warning(error, $"Could not check timeline {item.Timeline} against actor {actor.ObjectIndex}'s skeleton.");
            return null;
        }
    }

    private static Session Capture(ActorPose actor, Character* character)
    {
        var speeds = new float[SpeedSlots.Length];
        for (var i = 0; i < SpeedSlots.Length; i++)
            speeds[i] = character->Timeline.TimelineSequencer.TimelineSpeeds[(int)SpeedSlots[i]];
        return new Session
        {
            Address = actor.Address,
            Mode = character->Mode,
            ModeParam = character->ModeParam,
            BaseOverride = character->Timeline.BaseOverride,
            Speeds = speeds,
        };
    }

    /// <summary>
    /// AnimLock, the timeline made the base override and started; an upper body or additive one plays over the base the actor had instead.
    /// The slot it plays in: above 0 for one over the base.
    /// </summary>
    private static int StartBody(Character* character, Session session, ushort timeline)
    {
        var baseBefore = character->Timeline.BaseOverride;
        ClearOverlay(character, session);
        character->SetMode(CharacterModes.AnimLock, 0);
        character->Timeline.BaseOverride = timeline;
        character->Timeline.TimelineSequencer.PlayTimeline(timeline);
        // The game puts the timeline in its slot as it starts it.
        var slot = AnimationRules.SlotOf(character->Timeline.TimelineSequencer.TimelineIds, timeline);
        if (slot > 0)
        {
            character->Timeline.BaseOverride = baseBefore;
            session.Overlay = ((uint)slot, timeline);
        }
        return slot;
    }

    /// <summary>Holds the slot speeds: 0 while paused, else the playback's speed.</summary>
    private static void Apply(Character* character, Session session)
    {
        var speed = session.Paused ? 0 : session.Speed;
        ref var sequencer = ref character->Timeline.TimelineSequencer;
        foreach (var slot in SpeedSlots)
            if (sequencer.TimelineSpeeds[(int)slot] != speed)
                sequencer.SetSlotSpeed(slot, speed);
    }

    /// <summary>
    /// The actor's body went in a redraw (or another body took its place): its own base and mode go back at once, as fields only (nothing plays
    /// on a body that isn't there), so the game doesn't play the held timeline on the new body unchecked. A body swapped in between ticks
    /// (<paramref name="drawn"/>) already plays the held clips unchecked: the overlay ends and the actor's own base plays, as Stop plays it. The
    /// clips are kept for the replay.
    /// </summary>
    private static void Release(Character* character, Session session, bool drawn)
    {
        session.Released = true;
        WriteBack(character, session);
        if (!drawn)
            return;
        ClearOverlay(character, session);
        character->Timeline.TimelineSequencer.PlayTimeline(session.BaseOverride != 0 ? session.BaseOverride : AnimationRules.IdleTimeline);
    }

    /// <summary>Instant Edit's <c>StopSession(restore: true)</c>: speeds, the overlay ended, base override and mode back, then the actor's own base played.</summary>
    private static void Restore(Character* character, Session session)
    {
        RestoreSpeeds(character, session);
        ClearOverlay(character, session);
        // Released, the fields are back already and the game plays the actor's own base on the new body.
        if (session.Released)
            return;
        WriteBack(character, session);
        character->Timeline.TimelineSequencer.PlayTimeline(session.BaseOverride != 0 ? session.BaseOverride : AnimationRules.IdleTimeline);
    }

    private static void RestoreSpeeds(Character* character, Session session)
    {
        if (!session.SpeedSet)
            return;
        for (var i = 0; i < SpeedSlots.Length; i++)
            character->Timeline.TimelineSequencer.SetSlotSpeed(SpeedSlots[i], session.Speeds[i]);
    }

    private static void WriteBack(Character* character, Session session)
    {
        character->Timeline.BaseOverride = session.BaseOverride;
        character->Mode = session.Mode;
        character->ModeParam = session.ModeParam;
    }

    /// <summary>
    /// Ends the upper body or additive timeline played over the base while its slot still holds it, so it doesn't play on over the next clip or
    /// after a stop (Instant Edit's <c>ClearOverlay</c>).
    /// </summary>
    private static void ClearOverlay(Character* character, Session session)
    {
        if (session.Overlay is not { } overlay)
            return;
        session.Overlay = null;
        ref var sequencer = ref character->Timeline.TimelineSequencer;
        var slot = (int)overlay.Slot;
        if (sequencer.TimelineIds[slot] != overlay.Timeline)
            return;
        if (sequencer.TimelineIds2[slot] == overlay.Timeline)
            sequencer.TimelineIds2[slot] = 0;
        if (sequencer.TimelineIds3[slot] == overlay.Timeline)
            sequencer.TimelineIds3[slot] = 0;
        if (sequencer.TimelineIds4[slot] == overlay.Timeline)
            sequencer.TimelineIds4[slot] = 0;
        sequencer.SetSlotTimeline(overlay.Slot, 0);
    }

    /// <summary>
    /// Whether the actor is offered for a Slappy &amp; Grabby pair: an adult human body (<see cref="Game.SlappyPairs.Adult"/>), by the look it is drawn
    /// with and by the one it has, so a look about to be drawn counts too.
    /// </summary>
    public static bool SlappyPairs(Character* character)
    {
        var drawn = character == null ? null : character->GetCharacterBase();
        if (drawn == null || drawn->GetModelType() != CharacterBase.ModelType.Human)
            return false;
        var human = (Human*)drawn;
        var worn = human->Customize.Data;
        var own = character->DrawData.CustomizeData.Data;
        return Game.SlappyPairs.Adult(human->RaceSexId, worn[ActorLook.Race], worn[ActorLook.BodyType]) &&
            Game.SlappyPairs.Adult(human->RaceSexId, own[ActorLook.Race], own[ActorLook.BodyType]);
    }

    /// <summary>
    /// Whether the tracked actor at the index may not stay in a Slappy &amp; Grabby pair: a human body that isn't an adult's (<see cref="SlappyPairs"/>), or a
    /// child's look about to be drawn. An actor between two bodies is otherwise left until it is drawn.
    /// </summary>
    public bool SlappyBars(int objectIndex)
    {
        var character = tracker.Find(objectIndex) is { } actor ? tracker.Validate(actor) : null;
        if (character == null)
            return false;
        if (character->DrawData.CustomizeData.Data[ActorLook.BodyType] == LookSanitizer.Young)
            return true;
        var drawn = character->GetCharacterBase();
        return drawn != null && drawn->GetModelType() == CharacterBase.ModelType.Human && !SlappyPairs(character);
    }
}
