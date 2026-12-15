namespace InstantPose.Game;

/// <summary>
/// The game side of <see cref="YourCopy"/>: the tracker's actors and its change count, your character's name, and Penumbra's cutscene parent,
/// asked only while Penumbra is available. Framework thread only.
/// </summary>
internal sealed class YourCopyGame(ActorTracker tracker, ISpawnCollections collections, Func<int, bool> ours, Func<string?> localName) : IYourCopyGame
{
    public int Version => tracker.Version;

    public IEnumerable<(int Index, bool Player, bool Ours, string Name)> Tracked =>
        tracker.Actors.Select(actor => (actor.ObjectIndex, actor.IsPlayer, ours(actor.ObjectIndex), actor.Name));

    public string? LocalName => localName();

    public int ParentOf(int objectIndex) => collections.Available ? collections.ParentOf(objectIndex) : int.MinValue;
}
