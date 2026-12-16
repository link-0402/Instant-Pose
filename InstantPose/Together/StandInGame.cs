using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Together;

/// <summary>
/// The game side of GPose Together's stand-ins (<see cref="IStandInGame"/>, gpose-together-map section 3.11). The source is found among the
/// spawner's actors from the world (<see cref="ActorSpawner.WorldActors"/>: drawn and copyable) at indices 1 to 199, a player character whose
/// name and home world (Dalamud's <see cref="IPlayerCharacter.HomeWorld"/>) match; the clone is <see cref="ActorSpawns.AddWorld"/>'s, following
/// its source through Penumbra's parent link (<see cref="ActorSpawns.Follow"/>), known by its spawn's index and address. The freeze is GPose's own, toggled only while <see cref="GPoseService.MotionFrozen"/> reads it off. A source
/// is hidden through the object table, since the tracker never sees an overworld index: its body by its draw object's visible flag, its weapons
/// by each weapon slot's hide bit (<see cref="ActorActions.HideWeaponSlots"/>; never <c>HideWeapons</c>, which Glamourer hooks and may veto
/// on a character with its state, a synced player; the weapon-hidden flag stays the character's own), set again every tick (a redraw under
/// a Glamourer state clears it) and put back to the character's own slots on show. Its ornament (a parasol: its own game object, drawn on
/// when the body is hidden) is hidden by its
/// draw object's visible flag (<see cref="ActorActions.HideOrnament"/>). It is touched only while the index still holds the character of that name
/// and world, and its body and ornament shown again only on the draw objects hidden here. A player character's object address is fixed per index, so the name and
/// world tell another player at the index apart. A member's GPose copy (<see cref="Copies"/>) is told by Penumbra's cutscene parent (the wrapper
/// <see cref="ActorSpawns"/> and <see cref="YourCopy"/> use), never by its name; an adopted copy is known by the tracker's own entry for it,
/// so a slot handed to another actor at the same address counts as the copy gone (<see cref="StillThere"/>). It is put back
/// (<see cref="Restore"/>) through the session's own stores: the remote pose dropped (its edits forgotten, those made on it while adopted too,
/// its stash kept: the copy returns to its own animation frame), its model transform's override as it was at adoption (an original goes back at
/// the next model tick), and its motion freeze taken off only when it was off at adoption. <see cref="ShowAll"/> shows every source still hidden and puts back every
/// copy still adopted, whatever the stand-ins' state (stop and unload). <paramref name="busy"/>: whether a scene load runs; <see cref="Busy"/>
/// also holds while GPose's own actors aren't there yet. Framework thread only.
/// </summary>
internal sealed unsafe class StandInGame(PoseSession session, IObjectTable objects, Func<bool> busy, IPluginLog log) : IStandInGame
{
    // Each source hidden here: the character it must still be, the draw object hidden, the character's own weapon slots hidden
    // (ActorActions.WeaponSlotsHidden) and the ornament draw object hidden here, or 0.
    private readonly Dictionary<StandInActor, (string Name, uint World, nint Drawn, byte Weapons, nint Ornament)> hidden = [];
    // Stand-ins whose freeze toggled but didn't take: tried again a second later (a clone made in GPose's first moments doesn't take the first
    // toggle, measured 3 of 3 at entry), given up after FreezeTries so a freeze that won't hold isn't flipped every tick; forgotten once the
    // actor stops standing in (Release), as its slot is reused.
    private const int FreezeTries = 5;
    private const long FreezeRetryMilliseconds = 1000;
    private readonly Dictionary<StandInActor, (int Tries, long Next)> freezeTries = [];
    private readonly HashSet<StandInActor> unfreezable = [];
    // Each adopted copy: the tracker's entry for it, whether its motion was frozen at adoption and its model transform's override then (null for none).
    private readonly Dictionary<StandInActor, (ActorPose? Pose, bool Frozen, ModelPose? Model)> adopted = [];

    public bool InGPose => session.GPose.IsGPosing;

    // Also until the tracker has your GPose copy (YourCopy, usually 201): the game makes GPose's own actors some 600 ms after the GPose start, and a clone made
    // before them takes 200, outside the tracked range.
    public bool Busy => busy() || session.Tracker.Find(session.YourCopy.Index) == null;

    /// <summary>The sources hidden now.</summary>
    public int HiddenCount => hidden.Count;

    public StandInActor? FindSource(string name, uint world)
    {
        foreach (var actor in session.Spawner.WorldActors())
            if (actor.Kind == WorldKind.Pc && actor.ObjectIndex < GPoseIndices.First - 1 && actor.Name == name && Is(actor.ObjectIndex, actor.Address, name, world))
                return new StandInActor(actor.ObjectIndex, actor.Address);
        return null;
    }

    public (StandInActor? Spawned, string? Problem) Clone(StandInActor source)
    {
        // Following its source, the clone takes its mods and Glamourer look through Penumbra, as a synced player's can't be copied.
        var (view, problem) = session.Spawns.AddWorld(source.ObjectIndex, source.Address, follow: true);
        if (view == null)
            return (null, problem);
        // A source still hidden here has its weapon slots hidden by us: the clone gets the character's own slots, whatever the copy took.
        // Never throws, so the spawn is always handed back (and deleted when it goes).
        if (hidden.TryGetValue(source, out var was))
        {
            try
            {
                ActorActions.ShowWeaponSlots((Character*)view.Actor.Address, was.Weapons);
            }
            catch (Exception error)
            {
                log.Warning(error, $"GPose Together: couldn't set the weapons of {was.Name}'s stand-in at {view.Actor.ObjectIndex} as the character has them.");
            }
        }
        return (new StandInActor(view.Actor.ObjectIndex, view.Actor.Address), null);
    }

    public bool Follow(StandInActor spawn, StandInActor source) => session.Spawns.Follow(spawn.ObjectIndex, spawn.Address, source.ObjectIndex);

    public void Unfollow(StandInActor spawn) => session.Spawns.Unfollow(spawn.ObjectIndex, spawn.Address);

    public bool Alive(StandInActor spawn) => View(spawn) != null;

    public bool Ready(StandInActor spawn) => View(spawn) is { Stage: SpawnStage.Ready, Settled: true };

    public void Delete(StandInActor spawn)
    {
        if (View(spawn) != null)
            session.Spawns.Delete(spawn.ObjectIndex);
    }

    public void KeepFrozen(StandInActor actor)
    {
        if (!InGPose || unfreezable.Contains(actor) || session.Tracker.Find(actor.ObjectIndex) is not { } pose || pose.Address != actor.Address)
            return;
        var character = session.Tracker.Validate(pose);
        // A status add clears the marker of a frozen actor for a couple of ticks: a toggle then would free it.
        if (character == null)
            return;
        if (GPoseService.MotionFrozen(character))
        {
            freezeTries.Remove(actor);
            return;
        }
        var now = Environment.TickCount64;
        if (session.StatusGame.Thawing(new ActorId(actor.ObjectIndex, actor.Address)) || freezeTries.TryGetValue(actor, out var tried) && now < tried.Next)
            return;
        // Not reached (no controller or target system this tick): tried again next tick.
        if (!GPoseService.ToggleMotionFreeze(character) || GPoseService.MotionFrozen(character))
            return;
        var tries = tried.Tries + 1;
        if (tries < FreezeTries)
        {
            freezeTries[actor] = (tries, now + FreezeRetryMilliseconds);
            return;
        }
        freezeTries.Remove(actor);
        unfreezable.Add(actor);
        log.Warning($"GPose Together: the stand-in at {actor.ObjectIndex} couldn't be frozen after {FreezeTries} tries; a pose on it rides its animation.");
    }

    // Read as KeepFrozen reads it, never toggling: false while the actor isn't tracked at that address or its marker is cleared (a status add).
    public bool FreezeSettled(StandInActor actor)
    {
        if (unfreezable.Contains(actor))
            return true;
        if (!InGPose || session.Tracker.Find(actor.ObjectIndex) is not { } pose || pose.Address != actor.Address)
            return false;
        var character = session.Tracker.Validate(pose);
        return character != null && GPoseService.MotionFrozen(character);
    }

    public void Release(StandInActor actor)
    {
        unfreezable.Remove(actor);
        freezeTries.Remove(actor);
        adopted.Remove(actor);
    }

    // Read whole before the stand-ins act on it: an adoption deletes a clone. One Penumbra call per tracked player character, each second at most.
    public IEnumerable<(StandInActor Copy, int Source)> Copies(string name, uint world)
    {
        var copies = new List<(StandInActor, int)>();
        if (!InGPose || !session.Collections.Available)
            return copies;
        foreach (var actor in session.Tracker.Actors.Where(actor => actor.IsPlayer).OrderBy(actor => actor.ObjectIndex))
        {
            if (session.Spawns.Owns(actor.ObjectIndex) || Tracked(actor.ObjectIndex) is not { } copy)
                continue;
            var parent = session.Collections.ParentOf(actor.ObjectIndex);
            if (parent is > 0 and < GPoseIndices.First - 1 && objects[parent] is IPlayerCharacter pc && Is(parent, pc.Address, name, world))
                copies.Add((copy, parent));
        }
        return copies;
    }

    public void Adopt(StandInActor copy)
    {
        // Unread (not tracked there, or its marker cleared by a status add): taken as frozen, so its freeze is never taken off.
        var frozen = true;
        var pose = session.Tracker.Find(copy.ObjectIndex) is { } found && found.Address == copy.Address ? found : null;
        if (pose != null && !session.StatusGame.Thawing(new ActorId(copy.ObjectIndex, copy.Address)))
        {
            var character = session.Tracker.Validate(pose);
            if (character != null)
                frozen = GPoseService.MotionFrozen(character);
        }
        adopted[copy] = (pose, frozen, session.Transforms.Get(copy.ObjectIndex));
    }

    // The tracker makes a new entry for each actor it starts tracking: the same entry means the same actor, whatever the slot's address.
    public bool StillThere(StandInActor copy) =>
        Tracked(copy.ObjectIndex) == copy && adopted.TryGetValue(copy, out var was) && was.Pose != null && ReferenceEquals(session.Tracker.Find(copy.ObjectIndex), was.Pose);

    // Each part on its own, so one that throws doesn't keep the others from running; never throws.
    public void Restore(StandInActor copy)
    {
        if (!StillThere(copy) || !adopted.Remove(copy, out var was))
        {
            adopted.Remove(copy);
            return;
        }
        var index = copy.ObjectIndex;
        try
        {
            // The user's stash on it stays theirs.
            session.ForgetEdits(index, keepStash: true);
        }
        catch (Exception error)
        {
            log.Warning(error, $"GPose Together: couldn't forget the edits on the GPose copy at {index}.");
        }
        try
        {
            // Through the store, never written here: an override taken away has its original written back at the next model tick, only to the
            // draw object it was taken from.
            if (!ActorTransforms.SameValue(session.Transforms.Get(index), was.Model))
                session.Transforms.Restore(index, was.Model);
        }
        catch (Exception error)
        {
            log.Warning(error, $"GPose Together: couldn't put the model transform of the GPose copy at {index} back.");
        }
        try
        {
            if (!was.Frozen && InGPose && session.Tracker.Find(index) is { } pose && pose.Address == copy.Address)
            {
                var character = session.Tracker.Validate(pose);
                if (character != null && GPoseService.MotionFrozen(character))
                    GPoseService.ToggleMotionFreeze(character);
            }
        }
        catch (Exception error)
        {
            log.Warning(error, $"GPose Together: couldn't take the motion freeze off the GPose copy at {index}.");
        }
    }

    public bool Hide(StandInActor source, string name, uint world)
    {
        if (!Is(source.ObjectIndex, source.Address, name, world))
        {
            // Unloaded or another character at the index: what was hidden went with it.
            hidden.Remove(source);
            return false;
        }
        var character = (Character*)source.Address;
        var drawObject = character->GameObject.DrawObject;
        if (drawObject == null)
            return true;
        drawObject->IsVisible = false;
        // The character's own slots, from the first hide (kept over a redraw or the weapon drawn, which may rewrite them): put back on show.
        var weapons = hidden.TryGetValue(source, out var was) ? was.Weapons : ActorActions.WeaponSlotsHidden(character);
        ActorActions.HideWeaponSlots(character);
        // Hidden again every tick, like the body: a new ornament too (whether the game shows one again by itself is unmeasured).
        hidden[source] = (name, world, (nint)drawObject, weapons, ActorActions.HideOrnament(character, was.Ornament));
        return true;
    }

    public void Show(StandInActor source)
    {
        if (!hidden.Remove(source, out var was))
            return;
        try
        {
            if (!Is(source.ObjectIndex, source.Address, was.Name, was.World))
                return;
            var character = (Character*)source.Address;
            // The body and ornament only on the draw objects hidden here (a redraw's new body the game shows itself); the weapon slots back to
            // the character's own.
            if (character->GameObject.DrawObject != null && (nint)character->GameObject.DrawObject == was.Drawn)
                character->GameObject.DrawObject->IsVisible = true;
            ActorActions.ShowWeaponSlots(character, was.Weapons);
            ActorActions.ShowOrnament(character, was.Ornament);
        }
        catch (Exception error)
        {
            log.Warning(error, $"GPose Together: couldn't show {was.Name} at {source.ObjectIndex} again.");
        }
    }

    /// <summary>Every source still hidden shown again and every copy still adopted put back, all forgotten; never throws.</summary>
    public void ShowAll()
    {
        foreach (var source in hidden.Keys.ToArray())
            Show(source);
        foreach (var copy in adopted.Keys.ToArray())
            Restore(copy);
        unfreezable.Clear();
        freezeTries.Clear();
    }

    public StandInActor? Tracked(int objectIndex) =>
        objectIndex is >= GPoseIndices.Special and <= GPoseIndices.Last && objectIndex != session.YourCopy.Index && session.Tracker.Find(objectIndex) is { } actor
            ? new StandInActor(objectIndex, actor.Address) : null;

    private SpawnView? View(StandInActor spawn) =>
        session.Spawns.Views.FirstOrDefault(view => view.Actor.ObjectIndex == spawn.ObjectIndex && view.Actor.Address == spawn.Address);

    // Whether the object at the index is still the player character of that name and home world, at that address.
    private bool Is(int objectIndex, nint address, string name, uint world) =>
        objectIndex is > 0 and < GPoseIndices.First - 1 && objects[objectIndex] is IPlayerCharacter pc && pc.Address == address &&
        pc.Name.TextValue == name && pc.HomeWorld.RowId == world;
}
