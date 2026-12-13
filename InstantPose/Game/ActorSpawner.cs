using System.Numerics;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace InstantPose.Game;

/// <summary>
/// The game calls behind <see cref="ActorSpawns"/>, lifted from Instant Edit's <c>Services/Actors/ActorSpawner.cs</c>: a client battle
/// character copied from a tracked GPose actor and then onto itself (so Penumbra gives it its own identity), named, placed with its
/// defaults and no draw offset, and added to GPose; deleted by <c>RemoveCharacterFromGPose</c> then <c>DeleteObjectByIndex(slot, 0)</c>.
/// Brio's spawn flags (<c>Game/Actor/ActorSpawnService.cs</c>, GPL-3.0): a reserved companion slot (<c>CreateBattleCharacter</c> param 1,
/// with the companion, mount and ornament copied) and the source's drawn spot. Also Brio's <c>HeightScaleUpdate</c> guard
/// (<c>Game/GPose/GPoseService.cs</c>): the game's function is skipped in GPose, where it crashes on a spawn's null effect container
/// after GPose began in water, and also while a spawn of ours outlives GPose until its delete; spawning is refused without it. Brio's
/// companion calls (<c>Game/Actor/ActorSpawnService.cs</c> <c>CreateCompanion</c> and <c>publicSetCompanion</c>,
/// <c>Game/Actor/Extensions/CharacterExtensions.cs</c> <c>HasCompanionSlot</c> and <c>GetCompanionInfo</c>): a minion, mount or ornament set
/// up in a reserved companion slot, read back, and its object drawn once ready. Ktisis's overworld list (<c>Services/Game/ActorService.cs</c>,
/// <c>GetOverworldActors</c>, and <c>Common/Extensions/GameObjectEx.cs</c>, <c>IsEnabled</c> and <c>IsDrawing</c>, GPL-3.0, rules in
/// <see cref="WorldSources"/>): the actors from the world a spawn can copy, read from the whole object table, each the source of the same
/// native spawn rather than Ktisis's own GPose event. Addresses are identity keys only: every call looks the slot up again and
/// touches the actor only while the slot still holds that address. Framework thread only, but for the guard's detour.
/// </summary>
internal sealed unsafe class ActorSpawner : ISpawnGame, IDisposable
{
    // Brio's signature (its GPoseService), unchanged.
    private const string HeightScaleUpdateSignature = "48 89 74 24 10 57 48 83 EC 60 48 8B F9 0F 29 74 24 50 48 8B 49 08";
    private const uint NoSlot = 0xFFFFFFFF;

    private delegate void HeightScaleUpdateDelegate(nint effectContainer, float targetY);

    private readonly ActorTracker tracker;
    private readonly IObjectTable objects;
    private readonly Func<bool> gposing;
    private readonly IPluginLog log;
    private readonly Hook<HeightScaleUpdateDelegate>? guardHook;
    // Whether a spawn of ours lives; the guard's detour may run off the framework thread.
    private volatile bool spawnsLive;

    public ActorSpawner(ActorTracker tracker, IObjectTable objects, Func<bool> gposing, HookFactory hooks, IPluginLog log)
    {
        this.tracker = tracker;
        this.objects = objects;
        this.gposing = gposing;
        this.log = log;
        guardHook = hooks.FromSignature<HeightScaleUpdateDelegate>(GuardHook, HeightScaleUpdateSignature, GuardDetour);
        hooks.Enable(GuardHook, guardHook);
    }

    public HookStatus GuardHook { get; } = new("HeightScaleUpdate guard", "Brio signature");

    public bool InGPose => gposing();

    public string? GuardProblem => GuardHook.State == HookState.Installed ? null : GuardHook.Reason ?? GuardHook.State.ToString().ToLowerInvariant();

    public SpawnSource? Source(int objectIndex)
    {
        var character = SourceAt(objectIndex);
        return character == null ? null : new SpawnSource(tracker.Find(objectIndex)!.Name, HasCompanion(character));
    }

    public string? PlayerName => objects.LocalPlayer?.Name.TextValue;

    /// <summary>Every actor from the world a spawn can copy now (<see cref="WorldSources"/>), in object order.</summary>
    public List<WorldActor> WorldActors()
    {
        var found = new List<WorldActor>();
        var from = YourSpot();
        for (var index = 1; index < objects.Length; index++)
        {
            if (!WorldSources.InWorld(index))
                continue;
            var gameObject = (GameObject*)objects.GetObjectAddress(index);
            // One that isn't there or doesn't qualify is skipped; the rest of the table is still read.
            if (gameObject != null && Candidate(index, gameObject, from).Actor is { } actor)
                found.Add(actor);
        }
        return found;
    }

    public (WorldActor? Actor, string? Problem) WorldSource(int objectIndex, nint address)
    {
        if (objectIndex < 0 || objectIndex >= objects.Length)
            return (null, WorldSources.Empty(objectIndex));
        var gameObject = (GameObject*)objects.GetObjectAddress(objectIndex);
        if (gameObject == null)
            return (null, WorldSources.Empty(objectIndex));
        if (address != 0 && (nint)gameObject != address)
            return (null, WorldSources.Replaced(objectIndex));
        return Candidate(objectIndex, gameObject, YourSpot());
    }

    public bool NameTaken(string name) =>
        string.Equals(objects.LocalPlayer?.Name.TextValue, name, StringComparison.OrdinalIgnoreCase) ||
        tracker.Actors.Any(actor => string.Equals(actor.Name, name, StringComparison.OrdinalIgnoreCase));

    public (SpawnedActor? Actor, string? Problem) Spawn(int sourceIndex, string name, bool reserveCompanion, bool copyCompanion, bool copyPosition,
        nint worldAddress = 0)
    {
        string? refused = null;
        var source = worldAddress == 0 ? SourceAt(sourceIndex) : WorldAt(sourceIndex, worldAddress, out refused);
        if (source == null)
            return (null, refused ?? "That actor isn't loaded in GPose.");

        SpawnedActor actor;
        try
        {
            var manager = ClientObjectManager.Instance();
            if (manager == null)
                return (null, "Couldn't create the actor.");
            var slot = manager->CreateBattleCharacter(param: (byte)(reserveCompanion ? 1 : 0));
            if (slot == NoSlot)
                return (null, "No free actor slots.");
            var made = manager->GetObjectByIndex((ushort)slot);
            if (made == null)
                return (null, "Couldn't create the actor.");
            actor = new SpawnedActor(slot, made->GameObject.ObjectIndex, (nint)made);
        }
        catch (Exception e)
        {
            log.Warning(e, "Actor spawn failed: create");
            return (null, "Couldn't create the actor.");
        }

        var step = "copy";
        try
        {
            var character = (Character*)actor.Address;
            var flags = CharacterSetupContainer.CopyFlags.WeaponHiding;
            if (copyCompanion)
                flags |= CharacterSetupContainer.CopyFlags.Companion | CharacterSetupContainer.CopyFlags.Ornament | CharacterSetupContainer.CopyFlags.Mount;
            // The copy onto itself makes Penumbra record the actor as its own parent, so it gets its own identity.
            character->CharacterSetup.CopyFromCharacter(source, flags);
            character->CharacterSetup.CopyFromCharacter(character, CharacterSetupContainer.CopyFlags.None);

            step = "name";
            character->GameObject.SetName(name);

            // The source's drawn spot (Brio's CopyPosition) while it is drawn, else its game object's spot (Instant Edit's). The defaults too:
            // in GPose the game soon puts an actor back on its default spot. No draw offset: a redraw would add it again.
            step = "place";
            var from = &source->GameObject;
            var spot = copyPosition && from->DrawObject != null && from->DrawObject->IsVisible ? from->DrawObject->Object.Position : from->Position;
            character->GameObject.DrawOffset = default;
            character->GameObject.Position = spot;
            character->GameObject.DefaultPosition = spot;
            character->GameObject.Rotation = from->Rotation;
            character->GameObject.DefaultRotation = from->Rotation;

            step = "GPose";
            var events = EventFramework.Instance();
            if (events == null)
                throw new InvalidOperationException("No event framework.");
            events->EventSceneModule.EventGPoseController.AddCharacterToGPose(character);
            return (actor, null);
        }
        catch (Exception e)
        {
            log.Warning(e, $"Actor spawn failed: {step}");
            // A companion copied before the failure goes first, as on every other delete: one at a time, read again after each.
            if (reserveCompanion)
            {
                for (var round = 0; round < 3 && CompanionsOf(actor).Next is { } pick; round++)
                {
                    try
                    {
                        if (!SetupCompanion(actor, pick.Kind, 0))
                            break;
                    }
                    catch (Exception destroy)
                    {
                        log.Warning(destroy, $"Could not destroy the failed spawn's {pick}.");
                        break;
                    }
                }
            }
            Delete(actor);
            return (null, "Couldn't spawn the actor.");
        }
    }

    public bool Exists(SpawnedActor actor) => Held(actor) != null;

    public void SpawnsLive(bool live) => spawnsLive = live;

    public bool ReadyToDraw(SpawnedActor actor)
    {
        var character = Held(actor);
        return character != null && character->GameObject.IsReadyToDraw();
    }

    public void Draw(SpawnedActor actor)
    {
        var character = Held(actor);
        if (character != null)
            character->GameObject.EnableDraw();
    }

    public bool IsDrawn(SpawnedActor actor)
    {
        var character = Held(actor);
        return character != null && character->GameObject.DrawObject != null;
    }

    public nint DrawObjectOf(SpawnedActor actor)
    {
        var character = Held(actor);
        return character == null ? 0 : (nint)character->GameObject.DrawObject;
    }

    /// <summary>Brio draws a clone's companion once it is ready (<c>ActorSpawnService.CloneCharacter</c>).</summary>
    public bool DrawCompanion(SpawnedActor actor)
    {
        var character = Held(actor);
        if (character == null || character->ChildObject == null)
            return true;
        var child = &character->ChildObject->GameObject;
        if (child->DrawObject != null)
            return true;
        if (!child->IsReadyToDraw())
            return false;
        child->EnableDraw();
        return true;
    }

    /// <summary>
    /// Brio's <c>GetCompanionInfo</c>, with all three read: each kind whose object is out in the companion slot, by its row id. A minion is out
    /// while its object pointer is set; its id is the container's <c>CompanionId</c>, else its object's <c>BaseId</c> (Brio's) when that is 0.
    /// </summary>
    public CompanionsOut CompanionsOf(SpawnedActor actor)
    {
        var character = Held(actor);
        if (character == null || character->ChildObject == null)
            return default;
        var companion = character->CompanionData.CompanionObject;
        var companionId = character->CompanionData.CompanionId;
        return new CompanionsOut(
            companion == null ? (ushort)0 : companionId != 0 ? companionId : (ushort)companion->Character.GameObject.BaseId,
            character->Mount.MountObject != null ? character->Mount.MountId : (ushort)0,
            character->OrnamentData.OrnamentObject != null ? character->OrnamentData.OrnamentId : (ushort)0);
    }

    /// <summary>
    /// Brio's <c>ActorSpawnService.publicSetCompanion</c>: <c>SetupCompanion(id, 0)</c>, <c>CreateAndSetupMount(id, 0, 0, 0, 0, 0, 0)</c> or
    /// <c>SetupOrnament(id, 0)</c>; id 0 destroys. Only with the companion slot's child object there (Brio's <c>HasCompanionSlot</c>): the
    /// game's setup doesn't check for one.
    /// </summary>
    public bool SetupCompanion(SpawnedActor actor, CompanionKind kind, ushort id)
    {
        var character = Held(actor);
        if (character == null || character->ChildObject == null)
            return false;
        switch (kind)
        {
            case CompanionKind.Companion:
                character->CompanionData.SetupCompanion((short)id, 0);
                return true;
            case CompanionKind.Mount:
                character->Mount.CreateAndSetupMount((short)id, 0, 0, 0, 0, 0, 0);
                return true;
            case CompanionKind.Ornament:
                character->OrnamentData.SetupOrnament((short)id, 0);
                return true;
            default:
                return false;
        }
    }

    public bool CompanionReadyToDraw(SpawnedActor actor)
    {
        var character = Held(actor);
        return character != null && character->ChildObject != null && character->ChildObject->GameObject.IsReadyToDraw();
    }

    public bool CompanionDrawn(SpawnedActor actor)
    {
        var character = Held(actor);
        return character != null && character->ChildObject != null && character->ChildObject->GameObject.DrawObject != null;
    }

    public void EnableCompanionDraw(SpawnedActor actor)
    {
        var character = Held(actor);
        if (character != null && character->ChildObject != null)
            character->ChildObject->GameObject.EnableDraw();
    }

    /// <summary>
    /// Simple Heels copies the source's base draw offset onto a copy in the game's frame after the spawn (Instant Edit measured a partner
    /// 0.1172 under the floor, 2026-11-18). Written directly, as Instant Edit's <c>ClearDrawOffset</c> does: through SetDrawOffset Simple
    /// Heels would keep it as the actor's base. The field is zeroed even without a draw object (a redraw under way), so the next one is built
    /// without it.
    /// </summary>
    public void ClearDrawOffset(SpawnedActor actor)
    {
        var character = Held(actor);
        if (character == null)
            return;
        character->GameObject.DrawOffset = default;
        if (character->GameObject.DrawObject != null)
            character->GameObject.DrawObject->Object.Position = character->GameObject.Position;
    }

    /// <summary>Told the object index of a spawn about to be deleted, before any game call: what plays on it is forgotten (the animations).</summary>
    public Action<int>? BeforeDelete { get; set; }

    /// <summary>Takes the actor out of GPose and deletes it while its slot still holds it; never throws.</summary>
    public void Delete(SpawnedActor actor)
    {
        try
        {
            var character = Held(actor);
            if (character == null)
                return;
            BeforeDelete?.Invoke(actor.ObjectIndex);
            var events = EventFramework.Instance();
            if (events != null)
                events->EventSceneModule.EventGPoseController.RemoveCharacterFromGPose(character);
            ClientObjectManager.Instance()->DeleteObjectByIndex((ushort)actor.Slot, 0);
        }
        catch (Exception e)
        {
            log.Warning(e, "Actor delete failed");
        }
    }

    /// <summary>The tracked actor's character at the index when it is still there and drawn, else null.</summary>
    private Character* SourceAt(int objectIndex)
    {
        if (tracker.Find(objectIndex) is not { } actor)
            return null;
        var character = tracker.Validate(actor);
        return character != null && character->GameObject.DrawObject != null ? character : null;
    }

    /// <summary>The actor from the world at the index while it still holds <paramref name="address"/> and may be copied, else null with why.</summary>
    private Character* WorldAt(int objectIndex, nint address, out string? problem)
    {
        var (found, refused) = WorldSource(objectIndex, address);
        problem = refused;
        return found is { } actor ? (Character*)actor.Address : null;
    }

    /// <summary>
    /// The object at the index as a copy's source, or why not: a character of a kind the rules allow, enabled and drawing (Ktisis's
    /// <c>RenderFlags</c> all clear) with a visible draw object, its distance from your GPose character's spot.
    /// </summary>
    private (WorldActor? Actor, string? Problem) Candidate(int objectIndex, GameObject* gameObject, Vector3? from)
    {
        var character = gameObject->IsCharacter();
        var kind = gameObject->ObjectKind switch
        {
            ObjectKind.Pc => WorldKind.Pc,
            ObjectKind.BattleNpc => WorldKind.BattleNpc,
            ObjectKind.EventNpc => WorldKind.EventNpc,
            ObjectKind.Companion => WorldKind.Companion,
            ObjectKind.Mount => WorldKind.Mount,
            _ => WorldKind.Other,
        };
        var drawn = gameObject->RenderFlags == 0 && gameObject->DrawObject != null && gameObject->DrawObject->IsVisible;
        if (WorldSources.Refusal(objectIndex, character, kind, drawn) is { } refused)
            return (null, refused);
        var reference = objects[objectIndex];
        var name = reference != null && reference.Address == (nint)gameObject ? reference.Name.TextValue : string.Empty;
        var distance = from is { } spot ? Vector3.Distance(spot, gameObject->Position) : (float?)null;
        return (new WorldActor(objectIndex, (nint)gameObject, name, kind, distance), null);
    }

    /// <summary>Your GPose character's spot, or null when it isn't there.</summary>
    private Vector3? YourSpot()
    {
        var you = (GameObject*)objects.GetObjectAddress(GPoseIndices.First);
        return you == null ? null : you->Position;
    }

    /// <summary>Brio's <c>HasSpawnedCompanion</c>: a child object that is its companion, mount or ornament.</summary>
    private static bool HasCompanion(Character* character) =>
        character->ChildObject != null &&
        (character->OrnamentData.OrnamentObject != null || character->Mount.MountObject != null || character->CompanionData.CompanionObject != null);

    /// <summary>The actor's character, or null when its client slot no longer holds the recorded address.</summary>
    private static Character* Held(SpawnedActor actor)
    {
        var manager = ClientObjectManager.Instance();
        if (manager == null)
            return null;
        var character = manager->GetObjectByIndex((ushort)actor.Slot);
        return character != null && (nint)character == actor.Address ? character : null;
    }

    private void GuardDetour(nint effectContainer, float targetY)
    {
        var skip = false;
        try
        {
            GuardHook.Record();
            // Past GPose's end too while our spawns wait for their delete a tick later.
            skip = gposing() || spawnsLive;
        }
        catch (Exception error)
        {
            GuardHook.Fail(error, log);
        }
        if (!skip)
            guardHook!.OriginalDisposeSafe(effectContainer, targetY);
    }

    public void Dispose()
    {
        guardHook?.Dispose();
        GuardHook.MarkDisposed();
    }
}
