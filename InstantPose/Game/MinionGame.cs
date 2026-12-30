using System.Text;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// A private GPose client character for a skinned model and its effects. The normal guard, self-copy and delayed first draw
/// apply. Check both the slot and the generated name before touching it, as the game can reuse the same address.
/// </summary>
internal sealed unsafe class MinionGame(ActorSpawner spawner, PenumbraCollections collections, MinionCatalog catalog, Func<int> yourCopy) : IMinionGame
{
    private readonly Dictionary<SpawnedActor, byte[]> owned = [];

    public ISpawnTemporaryCollections Collections => collections;

    public Task<MinionLoad> Load(MinionChoice choice, CancellationToken stop) => catalog.Load(choice, stop);

    public bool Owns(int index, nint address)
    {
        foreach (var actor in owned.Keys)
            if (actor.ObjectIndex == index && actor.Address == address && Exists(actor))
                return true;
        return false;
    }

    private Character* Held(SpawnedActor actor)
    {
        if (!owned.TryGetValue(actor, out var name))
            return null;
        var character = ActorSpawner.Held(actor);
        return character != null && character->GameObject.Name[..name.Length].SequenceEqual(name) ? character : null;
    }

    public bool Exists(SpawnedActor actor) => Held(actor) != null;

    public (SpawnedActor? Actor, string? Problem) Spawn(int modelId, ActorTransform transform)
    {
        if (!spawner.InGPose || spawner.GuardProblem != null)
            return (null, "GPose actor spawning isn't available.");
        if (catalog.Refusal is { } refusal)
            return (null, refusal);
        var name = "Prop M" + Random.Shared.GetString("abcdefghijklmnopqrstuvwxyz", 12);
        var (made, problem) = spawner.Spawn(yourCopy(), name, true);
        if (made is not { } actor)
            return (null, problem);
        if (!owned.TryAdd(actor, Encoding.ASCII.GetBytes(name + '\0')))
        {
            spawner.Delete(actor);
            return (null, "The game reused a minion slot. Retry the prop.");
        }
        spawner.MinionsLive = true;
        try
        {
            var character = Held(actor);
            if (character == null)
                throw new InvalidOperationException("The prop's actor identity changed.");
            character->ModelContainer.ModelCharaId = modelId;
            character->DrawData.EquipmentModelIds.Clear();
            for (var slot = 0; slot < ActorLook.WeaponSlots; slot++)
                character->DrawData.Weapon((DrawDataContainer.WeaponSlot)slot).ModelId = default;
            ActorActions.HideWeaponSlots(character);
            Move(character, transform);
            return (actor, null);
        }
        catch
        {
            Delete(actor);
            throw;
        }
    }

    public bool Assign(SpawnedActor actor, Guid collection)
    {
        var index = actor.ObjectIndex;
        var parent = collections.ParentOf(index);
        return (parent == index || parent == -1) && Exists(actor) && collections.AssignProp(collection, index).Status == AssignStatus.Applied;
    }

    public bool Ready(SpawnedActor actor, Guid collection) =>
        catalog.Refusal == null && collections.Current(actor.ObjectIndex)?.Id == collection && spawner.ReadyToDraw(actor);

    public void Draw(SpawnedActor actor)
    {
        if (Exists(actor))
            spawner.Draw(actor);
    }

    private static void Move(Character* character, ActorTransform transform)
    {
        character->GameObject.Position = transform.Position;
        character->GameObject.DefaultPosition = transform.Position;
        character->GameObject.DrawOffset = default;
    }

    public bool Place(SpawnedActor actor, ActorTransform transform)
    {
        var character = Held(actor);
        if (character == null)
            return false;
        Move(character, transform);
        var body = ActorPose.ResolveSlot(character, SkeletonSlot.Body);
        if (body == null)
            return false;
        var place = &body->DrawObject.Object;
        (place->Position, place->Rotation, place->Scale) = (transform.Position, transform.Rotation, transform.Scale);
        ModelTransformService.CarrySkeleton(body);
        return true;
    }

    public void Delete(SpawnedActor actor)
    {
        if (Exists(actor))
            spawner.Delete(actor);
        owned.Remove(actor);
        spawner.MinionsLive = owned.Count > 0;
    }
}
