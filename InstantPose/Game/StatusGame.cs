using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using ObjectKind = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectKind;

namespace InstantPose.Game;

/// <summary>
/// The game side of <see cref="ActorStatuses"/>: Brio's calls (<c>Capabilities/Actor/StatusEffectCapability.cs</c> and
/// <c>Game/Actor/Extensions/StatusManagerExtensions.cs</c>, GPL-3.0) on a tracked actor's status manager, which the game keeps on the client
/// only: <c>Character.GetStatusManager()</c>, <c>StatusManager.AddStatus(id)</c> and <c>StatusManager.RemoveStatus(slot)</c>. The 60 slots
/// are read from ClientStructs' <c>Status</c> array rather than through the game's <c>GetStatusId</c>. Every call is made only on an actor that
/// still sits at its index, is a player character or a battle NPC and has a status manager, with an id read from the Status sheet and a slot
/// in range; without the add or the remove function (ClientStructs' signatures), <see cref="Problem"/> says so and every change is refused.
/// Framework thread only.
/// </summary>
internal sealed unsafe class StatusGame(ActorTracker tracker, StatusCatalog catalog, Func<bool> gposing) : IStatusGame
{
    public bool InGPose => gposing();

    public string? Problem =>
        StatusManager.MemberFunctionPointers.AddStatus == null ? "the game's AddStatus wasn't found"
        : StatusManager.MemberFunctionPointers.RemoveStatus == null ? "the game's RemoveStatus wasn't found"
        : null;

    public bool Tracked(ActorId actor) => actor.Address != 0 && tracker.FindAddress(actor.Address)?.ObjectIndex == actor.ObjectIndex;

    /// <summary>
    /// Brio's rule (<c>StatusEffectCapability.CreateIfEligible</c>: <c>IBattleChara</c>, which Dalamud makes for a player character or a battle
    /// NPC only), and a status manager to call.
    /// </summary>
    public string? Refusal(ActorId actor)
    {
        var character = CharacterOf(actor);
        if (character == null)
            return "This actor can't have status effects right now.";
        var kind = character->GameObject.ObjectKind;
        if (kind is not (ObjectKind.Pc or ObjectKind.BattleNpc))
            return $"Status effects only work on players and battle NPCs; this actor is a {kind}.";
        return character->GetStatusManager() == null ? "This actor can't have status effects." : null;
    }

    public string? Name(ushort id) => catalog.Find(id)?.Name;

    public IReadOnlyList<StatusSlot>? Read(ActorId actor)
    {
        var manager = Manager(actor);
        if (manager == null)
            return null;
        var slots = manager->Status;
        var read = new List<StatusSlot>();
        for (var i = 0; i < slots.Length; i++)
        {
            ref var status = ref slots[i];
            if (status.StatusId != 0)
                read.Add(new StatusSlot(i, status.StatusId, status.Param, status.RemainingTime, status.SourceObject));
        }
        return read;
    }

    public void Add(ActorId actor, ushort id)
    {
        if (id == 0 || catalog.Find(id) == null)
            throw new ArgumentException($"Status {id} isn't in the Status sheet.");
        var manager = Manager(actor);
        if (manager == null)
            throw new InvalidOperationException($"Object {actor.ObjectIndex} has no status manager to call.");
        // A frozen actor's new status VFX never starts drawing: the motion-freeze marker is cleared for the frame after the add (measured
        // 2026-12-07; clearing it before or after that frame doesn't work, and it holds or frees nothing), then set again by Tick.
        var character = CharacterOf(actor);
        var pending = thawed.FindIndex(thaw => thaw.Actor == actor);
        if (pending >= 0)
            thawed[pending] = (actor, 0);
        else if (GPoseService.MotionFrozen(character))
        {
            GPoseService.SetFreezeMarker(character, false);
            thawed.Add((actor, 0));
        }
        // Brio's call, with its defaults: param 0 and no third argument.
        manager->AddStatus(id);
    }

    /// <summary>
    /// Once a tick, after the statuses' step: a frozen actor's marker cleared by an add is set again <see cref="ThawTicks"/> ticks later, only while
    /// the actor is still there and the marker still clear (the user may have unfrozen it meanwhile).
    /// </summary>
    public void Tick()
    {
        for (var i = thawed.Count - 1; i >= 0; i--)
        {
            var (actor, ticks) = thawed[i];
            if (ticks + 1 < ThawTicks)
            {
                thawed[i] = (actor, ticks + 1);
                continue;
            }
            thawed.RemoveAt(i);
            var character = CharacterOf(actor);
            if (character != null && !GPoseService.MotionFrozen(character))
                GPoseService.SetFreezeMarker(character, true);
        }
    }

    /// <summary>Sets every cleared marker again now (unload) or forgets them (GPose ended: the actors went with it).</summary>
    public void EndThaws(bool restore)
    {
        if (restore)
            foreach (var (actor, _) in thawed)
                if (CharacterOf(actor) is var character && character != null && !GPoseService.MotionFrozen(character))
                    GPoseService.SetFreezeMarker(character, true);
        thawed.Clear();
    }

    /// <summary>Whether a status add cleared the actor's freeze marker and <see cref="Tick"/> hasn't set it again yet: the actor is frozen though the marker reads it free.</summary>
    public bool Thawing(ActorId actor) => thawed.Exists(thaw => thaw.Actor == actor);

    /// <summary>How many ticks a frozen actor's marker stays cleared after a status add: one sufficed in game, two leave a margin.</summary>
    public const int ThawTicks = 2;

    private readonly List<(ActorId Actor, int Ticks)> thawed = [];

    public void Remove(ActorId actor, int slot)
    {
        var manager = Manager(actor);
        if (manager == null)
            throw new InvalidOperationException($"Object {actor.ObjectIndex} has no status manager to call.");
        if ((uint)slot >= (uint)manager->Status.Length)
            throw new ArgumentOutOfRangeException(nameof(slot), $"Slot {slot} is out of range.");
        manager->RemoveStatus(slot);
    }

    private Character* CharacterOf(ActorId actor) =>
        tracker.FindAddress(actor.Address) is { } pose && pose.ObjectIndex == actor.ObjectIndex ? tracker.Validate(pose) : null;

    // The checks of Refusal again, so no call is ever made past them.
    private StatusManager* Manager(ActorId actor)
    {
        var character = CharacterOf(actor);
        if (character == null || character->GameObject.ObjectKind is not (ObjectKind.Pc or ObjectKind.BattleNpc))
            return null;
        return character->GetStatusManager();
    }
}
