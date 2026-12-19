using System.Numerics;
using InstantPose.Game;

namespace InstantPose.Together;

/// <summary>
/// Your own GPose character's look as GPose Together sends it (gpose-together-map section 3.11, own looks): read at most once every
/// <see cref="ReadMilliseconds"/> (<paramref name="read"/>: your GPose copy's drawn look as an export writes it, null while it can't be read
/// whole, being redrawn say: that read is skipped) and handed out when it differs from the last one handed out, without the nickname or
/// shader colours (a stand-in takes neither). Away (<paramref name="away"/>: out of GPose, or your copy not there) it is withdrawn once: a
/// null look handed out and <see cref="Current"/> dropped, so no newcomer gets a stale one; back, the look is handed out again. After
/// <see cref="Reset"/> (a welcome) either goes once more. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class LookFeed(Func<CharaFile?> read, Func<bool> away, Func<long>? clockMilliseconds = null, Action<string>? log = null)
{
    public const long ReadMilliseconds = 1000;

    // What was last handed out for a withdrawal.
    private const string Withdrawn = "";

    private readonly Func<long> clock = clockMilliseconds ?? (() => Environment.TickCount64);
    // The last look handed out, as its file's text (Withdrawn for a withdrawal, null for none since a reset); and the clock's time from which
    // the next read may come.
    private string? sent;
    private long due;

    /// <summary>The look last handed out while it stands (not withdrawn since), for a newcomer; null otherwise.</summary>
    public CharaFile? Current { get; private set; }

    /// <summary>The next <see cref="Take"/> reads at once and hands out what it finds even when that is what was last handed out.</summary>
    public void Reset()
    {
        sent = null;
        due = 0;
    }

    /// <summary>
    /// Whether there is something to send, when a read is due: your look when it differs from the last handed out, or (null) its withdrawal
    /// once you are away.
    /// </summary>
    public bool Take(out CharaFile? look)
    {
        look = null;
        var now = clock();
        if (now < due)
            return false;
        due = now + ReadMilliseconds;
        if (away())
        {
            Current = null;
            if (sent == Withdrawn)
                return false;
            sent = Withdrawn;
            log?.Invoke("GPose Together: your look withdrawn (out of GPose).");
            return true;
        }
        if (read() is not { } file)
            return false;
        var mine = file with { Nickname = null, Held = new Dictionary<HeldField, Vector4>() };
        string text;
        try
        {
            text = CharaFiles.Write(mine);
        }
        catch (ArgumentException)
        {
            // A number JSON can't hold: nothing the codec could send either.
            return false;
        }
        if (text == sent)
            return false;
        sent = text;
        look = Current = mine;
        log?.Invoke("GPose Together: your look changed; sent to the lobby.");
        return true;
    }
}

/// <summary>
/// What of a member's own look goes on their stand-in here (section 3.11, own looks): only what a human's draw object takes in place, with no
/// redraw and nothing written to the character's own <c>DrawData</c> (the probe of 2026-12-19): the customize bytes through
/// <c>Human.UpdateDrawData</c> and the gear through <c>SetEquipmentSlotModel</c>, but the bytes that need a redraw
/// (<see cref="LookPlanner.HumanRedrawCustomize"/>). A redraw gives the stand-in its source's look again (Glamourer's, through Penumbra's link),
/// and Glamourer reads a linked copy's <c>DrawData</c> (weapons, glasses ids, toggles) into its player's state, so the weapons, glasses,
/// toggles, model id and alpha are left off too, said once per look. A look of another race, sex or tribe leaves its customize off whole: its
/// other bytes are that body's. No game access: the offline tests compile this file.
/// </summary>
internal static class StandInLooks
{
    /// <summary>The parts that may go on in place.</summary>
    public const LookFields InPlace = LookFields.Customize | LookFields.Gear;

    /// <summary>The customize bytes that make another body.</summary>
    public static readonly LookFields Body = LookBits.CustomizeByte(ActorLook.Race) | LookBits.CustomizeByte(ActorLook.Sex) | LookBits.CustomizeByte(ActorLook.Tribe);

    /// <summary>The parts of <paramref name="look"/> (those it has) that differ from what the stand-in shows: those put on, and those left off.</summary>
    public static (LookFields Put, LookFields Skipped) Plan(CharaFile look, LookRead drawn)
    {
        if (look.Look.Problem != null || drawn.Drawn.Problem != null)
            return (LookFields.None, LookFields.None);
        var changed = drawn.Drawn.Diff(look.Look) & look.Present;
        // Another model (or none to take it in place): nothing goes on.
        if (!drawn.Human || (changed & LookFields.ModelId) != 0)
            return (LookFields.None, changed);
        var skipped = changed & ~InPlace;
        skipped |= changed & ((changed & Body) != 0 ? LookFields.Customize : LookPlanner.HumanRedrawCustomize);
        return (changed & ~skipped, skipped);
    }
}
