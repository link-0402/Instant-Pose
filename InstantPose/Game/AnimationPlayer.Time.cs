using System.Diagnostics;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.Havok.Animation.Playback.Control.Default;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>What an actor plays, for GPose Together: the body and overlay timelines (0 for none), speed, pause, a redraw's wait, and how many plays it had.</summary>
internal readonly record struct AnimationPlaying(ushort Body, ushort Overlay, float Speed, bool Paused, bool Waiting, int Plays);

/// <summary>A clip's time on an actor: seconds into it, its length in seconds, and whether its row loops.</summary>
internal readonly record struct AnimationClipTime(float Time, float Duration, bool Loop);

/// <summary>
/// The clips' time on the actors (together-animation-sync-plan section 2), ported from Instant Edit's <c>AnimationPlayback</c> (<c>ReadTime</c>,
/// <c>WriteTime</c>, <c>Matching</c>, <c>SeekOnStart</c>): a clip's time is <c>hkaDefaultAnimationControl.LocalTime</c> on its live controls, on the
/// body's partial skeleton in both animated-skeleton buffers. Instant Edit finds a clip's controls by its binding's fingerprint; here they are
/// learned instead: the controls that come after a play (on a later tick, as the game binds them a frame after) hold the clip, and their bindings
/// name it from then on, also across a restart or a redraw's replay of the same timeline (which plays the overlay a tick after the body clip, so
/// the two are learned apart). A time is read from the newest control holding the clip whose animation is as long as the clip's longest learned
/// one, and written to every one, clamped to its length; a seek in the frame the controls bind (not started: speed 0) is written again, moved on
/// by the time since, once they run. Framework thread only.
/// </summary>
internal sealed unsafe partial class AnimationPlayer
{
    /// <summary>How long a play's own controls are waited for, and a seek before the game started them is kept, in milliseconds.</summary>
    private const long LearnWait = 2000, StartSeekWait = 1000;

    // Pointer checks only, so a walk never throws: partials and controls past these counts are taken for unreadable.
    private const int MaximumPartials = 32, MaximumControls = 64;

    /// <summary>How close a control's animation length is to the clip's to be taken for it, in seconds.</summary>
    private const float LengthTolerance = 1e-3f;

    /// <summary>A millisecond clock finer than <see cref="Environment.TickCount64"/>'s 16 ms steps, as GPose Together's session keeps.</summary>
    private static readonly Stopwatch Watch = Stopwatch.StartNew();

    private static long Milliseconds => Watch.ElapsedMilliseconds;

    /// <summary>What the actor plays (an overlay waiting for the tick after its body clip included), or null.</summary>
    public AnimationPlaying? Playing(ActorPose actor) => Find(actor) is { } session
        ? new AnimationPlaying(session.Body?.Timeline ?? 0, (session.OverlayItem ?? session.PendingOverlay)?.Timeline ?? 0, session.Speed, session.Paused, session.Released,
            session.Plays)
        : null;

    /// <summary>Whether a redraw's replay isn't done: the clips are held back, or the overlay waits for the tick after its body clip.</summary>
    public bool Starting(ActorPose actor) => Find(actor) is { } session && (session.Released || session.PendingOverlay != null);

    /// <summary>
    /// The body clip's (or the overlay's) time now; null while it isn't there to read (a play's controls not come yet, which a restart's old
    /// round would stand in for, a redraw, no clip).
    /// </summary>
    public AnimationClipTime? ReadTime(ActorPose actor, bool overlay)
    {
        if (Find(actor) is not { Released: false } session || (overlay ? session.OverlayItem : session.Body) is not { } item ||
            session.Before != null && session.LearnOverlay == overlay || tracker.Validate(actor) is var character && character == null)
            return null;
        var newest = Newest(Controls(character, Bindings(session, overlay)), Length(session, overlay));
        if (newest == null || !float.IsFinite(newest->LocalTime))
            return null;
        return new AnimationClipTime(newest->LocalTime, newest->Binding.ptr->Animation.ptr->Duration, item.Loop);
    }

    /// <summary>
    /// Moves the body clip (or the overlay) to <paramref name="seconds"/>, clamped to its length; false when none of its controls is there. Its
    /// controls bound but not started yet: written again once they run.
    /// </summary>
    public bool Seek(ActorPose actor, float seconds, bool overlay)
    {
        if (Find(actor) is not { Released: false } session || (overlay ? session.OverlayItem : session.Body) == null ||
            tracker.Validate(actor) is var character && character == null)
            return false;
        var matches = Controls(character, Bindings(session, overlay));
        if (matches.Count == 0)
            return false;
        Write(matches, seconds);
        // A play binds its controls a frame before the game starts them at 0, which would undo this (Instant Edit, measured in game 2026-11-26).
        session.StartSeek = !session.Paused && Newest(matches, Length(session, overlay))->PlaybackSpeed == 0 ? (seconds, overlay, Milliseconds) : null;
        return true;
    }

    /// <summary>
    /// After a play: the controls there before it kept, so the next ticks learn the clip's own. The same timeline played in that place again
    /// keeps the bindings learned for it (a restart may reuse its controls). A play still learning is settled first with what came so far.
    /// </summary>
    private static void Learn(Character* character, Session session, List<nint> before, bool overlay, ushort timeline)
    {
        if (session.Before != null)
        {
            Collect(character, session);
            session.Before = null;
        }
        session.StartSeek = null;
        if ((overlay ? session.OverlayLearned : session.BodyLearned) != timeline)
        {
            Bindings(session, overlay).Clear();
            if (overlay)
                (session.OverlayLearned, session.OverlayLength) = (timeline, 0);
            else
                (session.BodyLearned, session.BodyLength) = (timeline, 0);
        }
        session.Before = [.. before];
        session.LearnOverlay = overlay;
        session.LearnSince = Milliseconds;
    }

    /// <summary>
    /// The bindings of the controls that came since the play still learning, added to its clip's, and the clip's length taken as its longest
    /// control's; whether there were any.
    /// </summary>
    private static bool Collect(Character* character, Session session)
    {
        if (session.Before is not { } before)
            return false;
        var bindings = Bindings(session, session.LearnOverlay);
        var found = false;
        var length = Length(session, session.LearnOverlay);
        foreach (var address in Controls(character, null))
            if (!before.Contains(address))
            {
                var binding = ((hkaDefaultAnimationControl*)address)->Binding.ptr;
                bindings.Add((nint)binding);
                if (float.IsFinite(binding->Animation.ptr->Duration))
                    length = Math.Max(length, binding->Animation.ptr->Duration);
                found = true;
            }
        if (session.LearnOverlay)
            session.OverlayLength = length;
        else
            session.BodyLength = length;
        return found;
    }

    /// <summary>Each tick of a playback: a play's own controls learned once they came (given up on after a while), and a seek the start undid written again.</summary>
    private void StepTime(int index, Character* character, Session session)
    {
        if (session.Before != null)
        {
            if (Collect(character, session))
                session.Before = null;
            else if (Milliseconds - session.LearnSince > LearnWait)
            {
                if (Bindings(session, session.LearnOverlay).Count == 0)
                    log.Information($"Actor {index}'s new clip showed no controls of its own; its time can't be read or synced.");
                session.Before = null;
            }
        }
        if (session.StartSeek is not { } pending)
            return;
        var since = Milliseconds - pending.At;
        if (session.Paused || since > StartSeekWait)
        {
            session.StartSeek = null;
            return;
        }
        var matches = Controls(character, Bindings(session, pending.Overlay));
        if (matches.Count == 0 || Newest(matches, Length(session, pending.Overlay))->PlaybackSpeed == 0)
            return;
        session.StartSeek = null;
        Write(matches, pending.Seconds + since / 1000f * session.Speed);
    }

    private static HashSet<nint> Bindings(Session session, bool overlay) => overlay ? session.OverlayBindings : session.BodyBindings;

    private static float Length(Session session, bool overlay) => overlay ? session.OverlayLength : session.BodyLength;

    private static void Write(List<nint> controls, float seconds)
    {
        foreach (var address in controls)
        {
            var control = (hkaDefaultAnimationControl*)address;
            var duration = control->Binding.ptr->Animation.ptr->Duration;
            control->LocalTime = !float.IsFinite(duration) || duration <= 0 || float.IsNaN(seconds) ? 0 : Math.Clamp(seconds, 0, duration);
        }
    }

    /// <summary>
    /// The control added last (Havok keeps them oldest first: the round the latest play started) whose animation is the clip's
    /// <paramref name="length"/>, so another clip's control that came in the same tick never gives the time; the last one when none is, or the
    /// length isn't known.
    /// </summary>
    private static hkaDefaultAnimationControl* Newest(List<nint> controls, float length)
    {
        if (controls.Count == 0)
            return null;
        if (length > 0)
            for (var i = controls.Count - 1; i >= 0; i--)
            {
                var control = (hkaDefaultAnimationControl*)controls[i];
                if (Math.Abs(control->Binding.ptr->Animation.ptr->Duration - length) < LengthTolerance)
                    return control;
            }
        return (hkaDefaultAnimationControl*)controls[^1];
    }

    /// <summary>
    /// Every live control with an animation on the body's partial skeleton (the first: a face's or hair's controls never hold a clip's time),
    /// in both animated-skeleton buffers, whose binding is one of <paramref name="bindings"/> (any, when null), each once, in Havok's order.
    /// </summary>
    private static List<nint> Controls(Character* character, HashSet<nint>? bindings)
    {
        var found = new List<nint>();
        var drawn = character == null ? null : character->GetCharacterBase();
        if (drawn == null || drawn->Skeleton == null || bindings is { Count: 0 })
            return found;
        var skeleton = drawn->Skeleton;
        if (skeleton->PartialSkeletonCount is <= 0 or > MaximumPartials || skeleton->PartialSkeletons == null)
            return found;
        for (var buffer = 0; buffer < 2; buffer++)
        {
            var animated = skeleton->PartialSkeletons[0].GetHavokAnimatedSkeleton(buffer);
            if (animated == null)
                continue;
            var controls = animated->AnimationControls;
            if (controls.Length is < 0 or > MaximumControls || controls.Length > 0 && controls.Data == null)
                continue;
            for (var i = 0; i < controls.Length; i++)
            {
                var control = controls[i].Value;
                if (control == null || control->Binding.ptr == null || control->Binding.ptr->Animation.ptr == null)
                    continue;
                if ((bindings == null || bindings.Contains((nint)control->Binding.ptr)) && !found.Contains((nint)control))
                    found.Add((nint)control);
            }
        }
        return found;
    }
}
