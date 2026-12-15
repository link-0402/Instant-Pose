namespace InstantPose.Game;

/// <summary>What an actor from the world is, for the copy rules: a player character, a battle NPC, an event NPC, a minion or a mount, or anything else.</summary>
internal enum WorldKind
{
    Other,
    Pc,
    BattleNpc,
    EventNpc,
    Companion,
    Mount,
}

/// <summary>
/// An actor from the world (outside the GPose range) a spawn can copy: its object index, its address (an identity key only, never followed),
/// its name and kind, and how far it stands from your GPose character (null when that can't be read).
/// </summary>
internal readonly record struct WorldActor(int ObjectIndex, nint Address, string Name, WorldKind Kind, float? Distance);

/// <summary>
/// Which actors from the world a spawn copies, after Ktisis's overworld list (<c>Services/Game/ActorService.cs</c>, <c>GetOverworldActors</c>,
/// and <c>Common/Extensions/GameObjectEx.cs</c>, <c>IsEnabled</c> and <c>IsDrawing</c>, GPL-3.0): an object outside the GPose range, a
/// character, enabled and drawing (its render flags all clear), here also with a visible draw object. Ktisis copies minions and mounts too;
/// here they are refused, as the native copy of a minion or mount object isn't supported: the + menu's Minion and Mount entries spawn one
/// as its own actor from the NPC library instead. Unlike Ktisis's, whose spawn is its own GPose event, the
/// copy is Instant Pose's native spawn with the actor as its source (<see cref="ActorSpawns.AddWorld"/>). No game access: the offline tests
/// compile this file.
/// </summary>
internal static class WorldSources
{
    public const string Ours = "This is a spawned actor. Clone it from its row instead.";

    public static string You => "That's your own character. Its GPose copy is already in the list.";

    public static string Empty(int objectIndex) => "That actor is gone.";

    public static string Replaced(int objectIndex) => "That actor has changed. Refresh the list.";

    /// <summary>
    /// Whether the index is outside the GPose range and not your own character: 0 is you (your GPose copy is in the range), and 200 to
    /// <see cref="GPoseIndices.Last"/> are the GPose actors the tracker follows (200, the object Brio skips as special, only when it holds a
    /// player character).
    /// </summary>
    public static bool InWorld(int objectIndex) => objectIndex > 0 && objectIndex is < GPoseIndices.Special or > GPoseIndices.Last;

    /// <summary>Why the object at the index can't be copied, or null when it can: <paramref name="drawn"/> is enabled, drawing and with a visible draw object.</summary>
    public static string? Refusal(int objectIndex, bool character, WorldKind kind, bool drawn)
    {
        if (objectIndex == 0)
            return You;
        if (!InWorld(objectIndex))
            return "That's a GPose actor. Clone it from its row instead.";
        if (!character || kind == WorldKind.Other)
            return "Only players, battle NPCs and event NPCs can be copied.";
        if (kind is WorldKind.Companion or WorldKind.Mount)
            return kind == WorldKind.Mount
                ? "That's a mount, which can't be copied. Use + > Mount... to spawn one."
                : "That's a minion, which can't be copied. Use + > Minion... to spawn one.";
        if (!drawn)
            return "That actor isn't loaded.";
        return null;
    }

    /// <summary>
    /// Whether a copy takes the source's Glamourer state and Customize+ profile by default: only from another player. A player's look may
    /// come from Glamourer and Customize+, as a clone's does, and the copy is a player of its own name. An NPC's game look comes with the
    /// native copy, and whether Glamourer and Customize+ see its copy as "Pose N" or as the NPC isn't known yet (p3-map open check 3), so a
    /// state or profile put on it could land on the NPC too.
    /// </summary>
    public static bool CopiesLook(WorldKind kind) => kind == WorldKind.Pc;

    /// <summary>The kind as the list shows it.</summary>
    public static string Label(WorldKind kind) => kind switch
    {
        WorldKind.Pc => "Player",
        WorldKind.BattleNpc => "Battle NPC",
        WorldKind.EventNpc => "NPC",
        WorldKind.Companion => "Minion",
        WorldKind.Mount => "Mount",
        _ => "Other",
    };

    /// <summary>
    /// The actors whose name or kind (its label, or its name as the Bridge gives it) holds <paramref name="search"/> (case ignored; empty keeps
    /// all), nearest first, those with no distance last, then by index.
    /// </summary>
    public static List<WorldActor> Shown(IEnumerable<WorldActor> actors, string? search)
    {
        search = search?.Trim() ?? string.Empty;
        return [.. actors
            .Where(actor => search.Length == 0 || actor.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                            Label(actor.Kind).Contains(search, StringComparison.OrdinalIgnoreCase) ||
                            actor.Kind.ToString().Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(actor => actor.Distance ?? float.MaxValue)
            .ThenBy(actor => actor.ObjectIndex)];
    }
}
