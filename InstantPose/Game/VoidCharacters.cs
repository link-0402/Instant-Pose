namespace InstantPose.Game;

/// <summary>
/// A character in the object table as read now: its index and address, its draw object (0 mid-redraw) and whether that is drawn visible, and
/// whether the actor list tracks it or it draws a private scene prop at that index and address.
/// </summary>
internal readonly record struct VoidCharacter(int Index, nint Address, nint Drawn, bool Visible, bool Tracked, bool Prop);

/// <summary>The object table's characters as the void needs them (<c>VoidCharacterGame</c>). Framework thread only.</summary>
internal interface IVoidCharacterGame
{
    /// <summary>Every character in the object table, read now; ornaments left out (one hides with its owner).</summary>
    IReadOnlyList<VoidCharacter> ReadCharacters();

    /// <summary>Which of the character's weapon slots are hidden now (<c>ActorActions.WeaponSlotsHidden</c>), on a character <see cref="ReadCharacters"/> just gave.</summary>
    byte WeaponSlots(nint character);

    /// <summary>
    /// Hides a character <see cref="ReadCharacters"/> just gave with that draw object: the draw object's visible flag off, every weapon slot's
    /// hide bit set, the ornament hidden (<c>ActorActions.HideOrnament</c> with <paramref name="ornamentBefore"/>). The ornament draw object
    /// hidden here, or 0.
    /// </summary>
    nint Hide(nint character, nint drawn, nint ornamentBefore);

    /// <summary>
    /// Shows a character <see cref="ReadCharacters"/> just gave: the draw object's visible flag on (none when <paramref name="drawn"/> is 0), the
    /// weapon slots' hide bits back to <paramref name="weapons"/>, the ornament hidden here shown.
    /// </summary>
    void Show(nint character, nint drawn, byte weapons, nint ornament);
}

/// <summary>
/// The void's characters: every visible character outside the scene (players, NPCs, minions, mounts, at any index) is
/// hidden every framework tick while the void is on, as the actor list hides one (<see cref="ActorActions"/>: the body by its draw object's
/// visible flag, the weapon slots by their hide bits, set again every tick, and the ornament). Kept per object index: the character, the draw
/// object hidden, the character's own weapon slots from the first hide and the ornament hidden. A tracked actor, and one not drawn when first
/// seen (the game's culling, or another feature's hide such as GPose Together's stand-ins), is never touched; one that becomes tracked while
/// hidden (added to the scene) is shown again and forgotten. A redraw's new draw object is hidden too; mid-redraw (no draw object) nothing is
/// written. Another character at the index, or none, forgets what was kept unwritten. Off shows each one still at its index as the same
/// character: the body only on the draw object hidden here, the weapon slots and ornament either way. No game access: the offline tests
/// compile this file. Framework thread only.
/// </summary>
internal sealed class VoidCharacters(IVoidCharacterGame game)
{
    private readonly record struct Kept(nint Character, nint Drawn, byte Weapons, nint Ornament);

    private readonly Dictionary<int, Kept> hidden = [];

    public int Count => hidden.Count;

    /// <summary>Whether the character at the index is hidden here.</summary>
    public bool Hides(int index) => hidden.ContainsKey(index);

    /// <summary>The tick: each untracked character drawn visible hidden, the ones hidden here hidden again, a newly tracked one shown and forgotten.</summary>
    public void Step()
    {
        var characters = game.ReadCharacters();
        var listed = new HashSet<int>(characters.Count);
        foreach (var character in characters)
        {
            // Private prop actors are absent from the roster. Forget any old occupant without writing to the prop.
            if (character.Prop)
                continue;
            listed.Add(character.Index);
            var kept = hidden.TryGetValue(character.Index, out var was) && was.Character == character.Address;
            // Another character at the index: what was kept for the old one goes unwritten.
            if (!kept)
                hidden.Remove(character.Index);
            if (character.Tracked)
            {
                // Added to the scene while hidden: shown again and forgotten.
                if (kept)
                {
                    hidden.Remove(character.Index);
                    game.Show(character.Address, character.Drawn == was.Drawn ? character.Drawn : 0, was.Weapons, was.Ornament);
                }
                continue;
            }
            if (character.Drawn == 0)
                continue;
            if (!kept)
            {
                if (!character.Visible)
                    continue;
                var weapons = game.WeaponSlots(character.Address);
                hidden[character.Index] = new Kept(character.Address, character.Drawn, weapons, game.Hide(character.Address, character.Drawn, 0));
                continue;
            }
            // Hidden again every tick: a body the game showed again, a redraw's new draw object, a weapon drawn, a new ornament.
            hidden[character.Index] = was with { Drawn = character.Drawn, Ornament = game.Hide(character.Address, character.Drawn, was.Ornament) };
        }
        // Gone from the table: nothing to write back to.
        if (hidden.Count > 0)
            foreach (var gone in hidden.Keys.Where(index => !listed.Contains(index)).ToList())
                hidden.Remove(gone);
    }

    /// <summary>Shows each character hidden here that still sits at its index, and forgets them all; how many were shown.</summary>
    public int Restore()
    {
        if (hidden.Count == 0)
            return 0;
        var kept = new Dictionary<int, Kept>(hidden);
        hidden.Clear();
        var shown = 0;
        foreach (var character in game.ReadCharacters())
            if (!character.Prop && kept.TryGetValue(character.Index, out var was) && was.Character == character.Address)
            {
                game.Show(character.Address, character.Drawn == was.Drawn ? character.Drawn : 0, was.Weapons, was.Ornament);
                shown++;
            }
        return shown;
    }

    /// <summary>Forgets every character hidden here, writing nothing (a zone change, logout).</summary>
    public void Forget() => hidden.Clear();
}
