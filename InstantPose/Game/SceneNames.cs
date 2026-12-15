namespace InstantPose.Game;

/// <summary>
/// The names files hold for actors (p8-map decision 9, the user's ruling of 2026-12-05): never a player character's game name, whatever the
/// Hide player names setting. An actor is saved under its rename, else "Actor N"; a rename that is the game's name again counts as none. A
/// <c>.chara</c> written inside a scene takes the same name as its nickname (Ktisis's nickname is the actor's name). No game access: the
/// offline tests compile this file.
/// </summary>
internal static class SceneNames
{
    /// <summary>The name for an actor without a rename: "Actor 1", "Actor 2", by the number the caller gives.</summary>
    public static string Fallback(int number) => $"Actor {number}";

    /// <summary>
    /// The name a file holds for an actor: <paramref name="rename"/> trimmed and cut to <see cref="ActorNames.MaxLength"/>, unless it is blank
    /// or the game's name (<paramref name="gameName"/>, case ignored); else <see cref="Fallback"/>.
    /// </summary>
    public static string Saved(string? rename, string? gameName, int number)
    {
        var name = rename?.Trim() ?? "";
        if (name.Length > ActorNames.MaxLength)
            name = name[..ActorNames.MaxLength].TrimEnd();
        if (name.Length == 0 || string.Equals(name, gameName?.Trim(), StringComparison.OrdinalIgnoreCase))
            return Fallback(number);
        return name;
    }

    /// <summary>
    /// <see cref="Saved"/> for an actor outside a scene (a .chara export, a camera preset's orbit target), numbered by its GPose index as the
    /// target window counts (<see cref="GPoseIndices.Number"/>: 201 is "Actor 1", 200 "Actor 0"); an index outside the GPose range is numbered as it is.
    /// </summary>
    public static string ForIndex(string? rename, string? gameName, int objectIndex) =>
        Saved(rename, gameName, GPoseIndices.InRange(objectIndex) ? GPoseIndices.Number(objectIndex) : objectIndex);

    /// <summary>The look with its nickname set to the actor's saved name, never the one it was read or captured with.</summary>
    public static CharaFile Look(CharaFile look, string savedName) => look with { Nickname = savedName };
}
