using Dalamud.Plugin.Services;
using ObjectKind = Dalamud.Game.ClientState.Objects.Enums.ObjectKind;

namespace InstantPose.Game;

/// <summary>
/// The game reads behind <see cref="ActorLinks"/>: the tracked GPose actors and Penumbra's redraw through <see cref="AppearanceGame"/>, and
/// the player Glamourer and Customize+ tie an actor to. That is Penumbra's cutscene parent (<c>GetCutsceneParentIndex</c>, which Glamourer
/// follows; object 0 for your GPose character), else the actor itself; our spawn that is its own parent is its own name. Only a player (<c>ObjectKind.Pc</c>) with a
/// name counts: Glamourer puts a state back by name only for players. Framework thread only.
/// </summary>
internal sealed class LinkGame(AppearanceGame appearance, PenumbraCollections collections, IObjectTable objects, Func<int, string?> spawnName) : ILinkGame
{
    public bool InGPose => appearance.InGPose;

    public LookActor? Tracked(int objectIndex) => appearance.Tracked(objectIndex);

    public bool Exists(LookActor actor) => appearance.Exists(actor);

    public bool Redraw(LookActor actor) => appearance.PenumbraRedraw(actor);

    public LinkIdentity? Identity(LookActor actor)
    {
        var parent = collections.Available ? collections.ParentOf(actor.ObjectIndex) : -1;
        if (parent == int.MinValue)
            return null;
        // Our spawn is its own player only while Penumbra gives it its own identity; tied to another object, it is that object's.
        if ((parent == actor.ObjectIndex || parent == -1) && spawnName(actor.ObjectIndex) is { } spawn)
            return new LinkIdentity(spawn, false);
        var index = parent >= 0 ? parent : actor.ObjectIndex;
        if (objects[index] is not { ObjectKind: ObjectKind.Pc } owner || owner.Name.TextValue is not { Length: > 0 } name)
            return null;
        return new LinkIdentity(name, index == 0 || string.Equals(name, objects.LocalPlayer?.Name.TextValue, StringComparison.Ordinal));
    }
}
