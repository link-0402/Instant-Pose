using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using InstantPose.Camera;
using InstantPose.Posing;
using SceneObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object;

namespace InstantPose.Game;

/// <summary>
/// The game calls behind <see cref="PropSpawns"/>, Brio's prop object (<c>Game/WorldObjects/Objects/BrioPropObject.cs</c>, GPL-3.0): a weapon
/// model made with <c>Weapon.Create</c>, placed, added to the world (<c>World.AddChild</c>, <c>OnAddedToWorld</c>); moved by writing its
/// position, turn and scale and telling the scene (<c>IsTransformChanged</c>, <c>NotifyTransformChanged</c>, <c>UpdateTransforms(false)</c>);
/// restained by building it again with the new ids (<c>CleanupRender</c>, <c>Initialize</c>, then placed and added again, Brio's <c>Reload</c>);
/// hidden by its transparency (1 hides, 0 shows); destroyed by <c>CleanupRender</c> then <c>Dtor(1)</c>. There is no object table for these, so
/// an address is touched only while it is one this game made (its own list), the world's child list still holds it (walked from the world,
/// once a frame, without reading our address first) and its first word is still the virtual table it had at the create. A failure part way
/// through a create or a build frees what it made. Framework thread only.
/// </summary>
internal sealed unsafe class PropGame(IObjectTable objects, Func<bool> gposing, Func<bool> unloading, Func<long> frame, Func<int> yourCopy, IPluginLog log) : IPropGame
{
    // A guard on the world's child list walk, far past any scene's size.
    private const int MaxWorldChildren = 1 << 16;

    // Each prop this game made, by address, with the virtual table it had at the create.
    private readonly Dictionary<nint, nint> made = [];
    // The world's children as walked in one frame, and that frame; dropped by every create, build and destroy.
    private HashSet<nint>? children;
    private long childrenFrame = -1;

    public bool InGPose => gposing();

    public bool Unloading => unloading();

    public Vector3? YourSpot
    {
        get
        {
            var index = yourCopy();
            var you = index >= 0 ? (GameObject*)objects.GetObjectAddress(index) : null;
            if (you == null)
                return null;
            return you->DrawObject != null ? you->DrawObject->Object.Position : you->Position;
        }
    }

    public Vector3? CameraSpot => GameCamera.Read() is { } camera ? GameCamera.Position(camera.View) : null;

    /// <summary>Whether this game made the address and hasn't destroyed it.</summary>
    public bool Made(nint address) => made.ContainsKey(address);

    /// <summary>Whether the world's child list holds this game's prop at the address this frame (false for any other address).</summary>
    public bool InWorld(nint address) => Children().Contains(address);

    public (nint Address, string? Problem) Create(PropModel model, byte stain0, byte stain1, ActorTransform transform)
    {
        var world = World.Instance();
        if (world == null)
            return (0, "The game world isn't ready.");
        var info = Info(model, stain0, stain1);
        var weapon = Weapon.Create(&info);
        if (weapon == null)
            return (0, $"Couldn't create model {model}.");
        var address = (nint)weapon;
        made[address] = *(nint*)weapon;
        children = null;
        try
        {
            Place(weapon, transform);
            world->AddChild((SceneObject*)weapon);
            weapon->OnAddedToWorld();
            // A prop the world's child list doesn't hold would read as gone and be forgotten while still drawn: refused instead.
            children = null;
            if (!Children().Contains(address))
                throw new InvalidOperationException("the world's child list doesn't hold the new model");
            return (address, null);
        }
        catch (Exception e)
        {
            log.Warning(e, $"Prop create failed: {model}");
            made.Remove(address);
            Free(weapon);
            return (0, $"Couldn't place model {model}.");
        }
    }

    public bool Alive(nint address) =>
        made.TryGetValue(address, out var table) && Children().Contains(address) && *(nint*)address == table;

    public bool SetTransform(nint address, ActorTransform transform)
    {
        if (!Alive(address))
            return false;
        Place((Weapon*)address, transform);
        return true;
    }

    /// <summary>Brio's <c>Reload</c>. A build the game refuses frees the prop and throws, so nothing half built is left.</summary>
    public bool Reload(nint address, PropModel model, byte stain0, byte stain1, ActorTransform transform, bool hidden)
    {
        if (!Alive(address))
            return false;
        var world = World.Instance();
        var weapon = (Weapon*)address;
        children = null;
        weapon->CleanupRender();
        var info = Info(model, stain0, stain1);
        if (world == null || !weapon->Initialize(&info))
        {
            // The render part is cleaned up already: only the destructor is left.
            made.Remove(address);
            Free(weapon, cleaned: true);
            throw new InvalidOperationException($"the game couldn't build the model {model} again");
        }
        Place(weapon, transform);
        world->AddChild((SceneObject*)weapon);
        weapon->OnAddedToWorld();
        children = null;
        if (!Children().Contains(address))
        {
            made.Remove(address);
            Free(weapon);
            throw new InvalidOperationException($"the world's child list doesn't hold the model {model} after the build");
        }
        if (hidden)
            weapon->SetTransparency(1f);
        return true;
    }

    public bool SetHidden(nint address, bool hidden)
    {
        if (!Alive(address))
            return false;
        ((Weapon*)address)->SetTransparency(hidden ? 1f : 0f);
        return true;
    }

    public void Destroy(nint address)
    {
        if (!Alive(address))
        {
            // Gone already: only forgotten.
            made.Remove(address);
            return;
        }
        made.Remove(address);
        children = null;
        Free((Weapon*)address);
    }

    public PropRead? Read(nint address)
    {
        if (!Alive(address))
            return null;
        var weapon = (Weapon*)address;
        return new PropRead(new PropModel(weapon->ModelSetId, weapon->SecondaryId, weapon->Variant), weapon->Stain0, weapon->Stain1,
            weapon->GetTransparency(), new ActorTransform(weapon->Position, weapon->Rotation, weapon->Scale));
    }

    private static WeaponCreateInfo Info(PropModel model, byte stain0, byte stain1)
    {
        var info = new WeaponCreateInfo();
        info.WeaponModelId.Id = model.Set;
        info.WeaponModelId.Type = model.Secondary;
        info.WeaponModelId.Variant = model.Variant;
        info.WeaponModelId.Stain0 = stain0;
        info.WeaponModelId.Stain1 = stain1;
        return info;
    }

    private static void Place(Weapon* weapon, ActorTransform transform)
    {
        weapon->Position = transform.Position;
        weapon->Rotation = transform.Rotation;
        weapon->Scale = transform.Scale;
        weapon->IsTransformChanged = true;
        weapon->NotifyTransformChanged();
        weapon->UpdateTransforms(false);
    }

    private void Free(Weapon* weapon, bool cleaned = false)
    {
        try
        {
            if (!cleaned)
                weapon->CleanupRender();
            weapon->Dtor(1);
        }
        catch (Exception e)
        {
            log.Warning(e, "Prop destroy failed");
        }
    }

    /// <summary>
    /// Which of this game's props the world's children hold (a ring, as Ktisis walks it in <c>Scene/Entities/World/WorldEntity.cs</c>, GPL-3.0),
    /// read once a frame; the walk stops once every prop is found.
    /// </summary>
    private HashSet<nint> Children()
    {
        var now = frame();
        if (children != null && childrenFrame == now)
            return children;
        var found = new HashSet<nint>();
        var world = World.Instance();
        if (world != null && made.Count > 0)
        {
            var first = world->ChildObject;
            var cursor = first;
            for (var count = 0; cursor != null && count < MaxWorldChildren && found.Count < made.Count; count++)
            {
                if (made.ContainsKey((nint)cursor))
                    found.Add((nint)cursor);
                cursor = cursor->NextSiblingObject;
                if (cursor == first)
                    break;
            }
        }
        childrenFrame = now;
        return children = found;
    }
}
