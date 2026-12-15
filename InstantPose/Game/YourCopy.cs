namespace InstantPose.Game;

/// <summary>What finding your GPose copy needs from the game (<c>YourCopyGame</c>, or a test's). Framework thread only.</summary>
internal interface IYourCopyGame
{
    /// <summary>Goes up whenever an actor starts or stops being tracked (<c>ActorTracker.Version</c>).</summary>
    int Version { get; }

    /// <summary>The tracked GPose actors, lowest index first: whether each is a player character (<c>ObjectKind.Pc</c>), one of Instant Pose's spawns, and its name.</summary>
    IEnumerable<(int Index, bool Player, bool Ours, string Name)> Tracked { get; }

    /// <summary>Your character's name (<c>IObjectTable.LocalPlayer</c>), or null before it is loaded.</summary>
    string? LocalName { get; }

    /// <summary>Penumbra's cutscene parent of the object (<c>GetCutsceneParentIndex</c>): -1 for none, <see cref="int.MinValue"/> without Penumbra.</summary>
    int ParentOf(int objectIndex);
}

/// <summary>
/// Which tracked GPose actor is your posed copy. It is usually object 201, but it can be any GPose index: at a crowded spot the game copies
/// nearby players into GPose too and yours landed at 200 with another player's copy at 201, and another time at 202 with the EventNpc at 201
/// (measured 2026-12-15). The copy is the lowest tracked player character, not a spawn of ours, whose Penumbra cutscene parent is 0 (you); an
/// NPC or a spawn of ours never is. Without that answer (no Penumbra, or no parent known for any of them) it is the lowest such actor with your
/// character's name that Penumbra doesn't tie to anyone else; failing that <see cref="GPoseIndices.First"/> as before, unless 201 holds
/// something that can't be you (an NPC, a spawn of ours, or a copy Penumbra ties to someone else): then there is none (<see cref="None"/>).
/// Worked out again only after the tracked actors change (<see cref="Step"/>) or a plugin recheck
/// (<see cref="Recheck"/>), never per caller. No game access: the offline tests compile this file. <see cref="Index"/> may be read from any
/// thread; the rest is framework thread only.
/// </summary>
internal sealed class YourCopy(IYourCopyGame game)
{
    /// <summary>No tracked actor is your copy.</summary>
    public const int None = -1;

    private int version = int.MinValue;
    private volatile bool stale = true;
    private volatile int index = GPoseIndices.First;

    /// <summary>Your copy's object index: the one Penumbra names, else the one with your name, else <see cref="GPoseIndices.First"/>, or <see cref="None"/>.</summary>
    public int Index => index;

    /// <summary>Whether Penumbra named the copy, rather than a fallback (your name, or 201).</summary>
    public bool Named { get; private set; }

    /// <summary>Each tick after the tracker's: works the copy out again when the tracked actors changed since, or after a recheck.</summary>
    public void Step()
    {
        if (!stale && game.Version == version)
            return;
        stale = false;
        version = game.Version;
        (index, Named) = Resolve(game);
    }

    /// <summary>The next <see cref="Step"/> asks again (Penumbra may have loaded or gone); any thread.</summary>
    public void Recheck() => stale = true;

    /// <summary>Your copy's index and whether Penumbra named it.</summary>
    public static (int Index, bool Named) Resolve(IYourCopyGame game)
    {
        // Whether 201, the fallback, could be you: untracked (nothing is there yet), or a player character not ours that Penumbra doesn't tie to anyone else.
        var usualFits = true;
        int? byName = null;
        var localName = game.LocalName;
        foreach (var (candidate, player, ours, name) in game.Tracked)
        {
            if (!player || ours)
            {
                if (candidate == GPoseIndices.First)
                    usualFits = false;
                continue;
            }
            var parent = game.ParentOf(candidate);
            if (parent == 0)
                return (candidate, true);
            if (parent > 0)
            {
                if (candidate == GPoseIndices.First)
                    usualFits = false;
                continue;
            }
            // No parent known: your copy carries your character's name (another player's copy may too, from another world: the lowest wins).
            if (byName == null && !string.IsNullOrEmpty(localName) && string.Equals(name, localName, StringComparison.Ordinal))
                byName = candidate;
        }
        return (byName ?? (usualFits ? GPoseIndices.First : None), false);
    }
}
