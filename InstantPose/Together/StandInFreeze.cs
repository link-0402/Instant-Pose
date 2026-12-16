namespace InstantPose.Together;

/// <summary>
/// When <c>StandInGame.KeepFrozen</c> toggles GPose's motion freeze on a stand-in, decided from what it read (gpose-together-map section 3.11).
/// A toggle that doesn't take is tried again <see cref="RetryMilliseconds"/> later: a clone made in GPose's first moments doesn't take the first
/// toggle (measured 3 of 3 at entry), and a venue's GPose copies made at entry take none until their bodies load, some 6 s in. The freeze is
/// given up on (the stand-in resolves riding its animation) <see cref="GiveUpDrawnMilliseconds"/> after the first try made while the actor had
/// its draw object, or <see cref="GiveUpMilliseconds"/> after the first try at all (a copy whose body never loads), whichever comes first; then
/// tried again after <see cref="GivenUpFirstRetryMilliseconds"/>, the wait doubling up to <see cref="GivenUpMaxRetryMilliseconds"/> (a toggle
/// that doesn't stick may still move the animation, so it isn't flipped often). A freeze that reads on forgets the tries, given up or not. No
/// toggle while a status add clears the marker (a toggle then would free a frozen actor), nor on an adopted copy before its own freeze is read.
/// Once the freeze settled, resolving also waits for the body (<see cref="BodyWait"/>). No game access: the offline tests compile this file.
/// </summary>
internal static class StandInFreeze
{
    public const long RetryMilliseconds = 1000;
    public const long GiveUpDrawnMilliseconds = 20000;
    public const long GiveUpMilliseconds = 60000;
    public const long GivenUpFirstRetryMilliseconds = 2000;
    public const long GivenUpMaxRetryMilliseconds = 30000;

    /// <summary>
    /// A stand-in's tries since its freeze last read on: the first try, the first made on its drawn body (or null), when the next may come, the
    /// wait before it, and whether the freeze was given up on.
    /// </summary>
    internal readonly record struct Tries(long First, long? FirstDrawn, long Next, long Wait, bool GivenUp);

    /// <summary>
    /// What to do: <see cref="Toggle"/> or not; <see cref="State"/>, the tries to keep (null: none), for a toggle the state should it not take;
    /// <see cref="GaveUp"/>, given up on at this try; <see cref="FrozeAfterAll"/>, the freeze read on after it was given up on; and
    /// <see cref="Own"/>, an adopted copy's own freeze read now, to keep (null when there is none to keep).
    /// </summary>
    internal readonly record struct Decision(bool Toggle, Tries? State, bool GaveUp, bool FrozeAfterAll, bool? Own);

    /// <summary>
    /// The decision for one tick. <paramref name="frozen"/>: the freeze reads on; <paramref name="thawing"/>: a status add clears the marker now;
    /// <paramref name="drawn"/>: the actor has its draw object; <paramref name="ownUnknown"/>: an adopted copy whose own freeze isn't read yet.
    /// After a toggle that reads on at once, ask again with <paramref name="frozen"/> set and the same <paramref name="tries"/>.
    /// </summary>
    public static Decision Decide(bool frozen, bool thawing, bool drawn, Tries? tries, long now, bool ownUnknown = false)
    {
        // A cleared marker reads as off: an adopted copy's own freeze is read only once it can be trusted, and nothing is toggled before.
        if (ownUnknown && !frozen && thawing)
            return new Decision(false, tries, false, false, null);
        bool? own = ownUnknown ? frozen : null;
        if (frozen)
            return new Decision(false, null, false, tries?.GivenUp == true, own);
        if (thawing || tries is { } waiting && now < waiting.Next)
            return new Decision(false, tries, false, false, own);
        var first = tries?.First ?? now;
        var firstDrawn = tries?.FirstDrawn ?? (drawn ? now : null);
        var givenUp = tries?.GivenUp == true;
        var gaveUp = !givenUp && (drawn && firstDrawn is { } since && now - since >= GiveUpDrawnMilliseconds || now - first >= GiveUpMilliseconds);
        var wait = gaveUp ? GivenUpFirstRetryMilliseconds
            : givenUp ? Math.Min(tries!.Value.Wait * 2, GivenUpMaxRetryMilliseconds)
            : RetryMilliseconds;
        return new Decision(true, new Tries(first, firstDrawn, now + wait, wait, givenUp || gaveUp), gaveUp, false, own);
    }

    /// <summary>
    /// Whether a stand-in or member spawn whose freeze settled may resolve: once its body read final (its animation attached,
    /// <c>BodyFinal</c>) at the last tick and this one, both from the tick its freeze first settled. A fresh clone's animation attaches some
    /// frames after its skeleton, after the freeze took and the spawn settled, and a pose applied in that tick lands some 32 degrees off and
    /// stays so (measured 2026-12-16; the body was final that frame in 6 of 7 runs, the next in 1). A body that never reads final (a model with
    /// no animation) resolves anyway <see cref="GiveUpMilliseconds"/> after the freeze first settled; should it hold final for a tick after all,
    /// <see cref="CameLate"/> says so once, so the member's kept pose goes on it again. Reset (<c>default</c>) with the resolution it gates.
    /// </summary>
    internal struct BodyWait
    {
        public const long GiveUpMilliseconds = 5000;

        private long? settledAt;
        private bool final;
        // Given up on, its body not held final since.
        private bool late;

        /// <summary>
        /// After a give-up, one tick's read once resolved: whether its body has now read final at the last tick and this one, said once (the
        /// member's pose landed on a body not final goes on again). False when it passed on its body.
        /// </summary>
        public bool CameLate(bool bodyFinal)
        {
            if (!late)
                return false;
            var held = final && bodyFinal;
            final = bodyFinal;
            if (!held)
                return false;
            late = false;
            return true;
        }

        /// <summary>
        /// One tick's reads: whether it may resolve now. <paramref name="gaveUp"/>: only because the wait ran out (the body never held final);
        /// asked no more once it passed, it says so once.
        /// </summary>
        public bool Passed(bool settled, bool bodyFinal, long now, out bool gaveUp)
        {
            gaveUp = false;
            if (settledAt == null)
            {
                if (!settled)
                    return false;
                settledAt = now;
                final = bodyFinal;
                return false;
            }
            var held = final && bodyFinal;
            final = bodyFinal;
            if (held)
                return true;
            gaveUp = now - settledAt.Value >= GiveUpMilliseconds;
            late = gaveUp;
            return gaveUp;
        }
    }
}
