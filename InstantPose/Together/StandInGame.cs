using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using InstantPose.Game;
using InstantPose.Posing;
using Penumbra.Api.IpcSubscribers;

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
/// the next model tick), and its motion freeze taken off only when it read off before any toggle of ours (one never read was never toggled).
/// <see cref="ShowAll"/> shows every source still hidden and puts back every
/// copy still adopted, whatever the stand-ins' state (stop and unload). <paramref name="busy"/>: whether a scene load runs; <see cref="Busy"/>
/// also holds while GPose's own actors aren't there yet. A source's redraws are Penumbra's <c>GameObjectRedrawn</c> (<see cref="TakeRedrawn"/>), its
/// look and a clone's the appearance reader's drawn look (<see cref="LookPrint"/>, a read only). Framework thread only.
/// </summary>
internal sealed unsafe class StandInGame(PoseSession session, IObjectTable objects, Func<bool> busy, IDalamudPluginInterface pi, IPluginLog log) : IStandInGame, IDisposable
{
    private readonly SourceRedraws redraws = new(pi);

    // Each source hidden here: the character it must still be, the draw object hidden, the character's own weapon slots hidden
    // (ActorActions.WeaponSlotsHidden) and the ornament draw object hidden here, or 0.
    private readonly Dictionary<StandInActor, (string Name, uint World, nint Drawn, byte Weapons, nint Ornament)> hidden = [];
    // Stand-ins whose freeze toggled but didn't take, and whether it was given up on (StandInFreeze); forgotten once it reads on, and once the
    // actor stops standing in (Release), as its slot is reused.
    private readonly Dictionary<StandInActor, StandInFreeze.Tries> freezeTries = [];
    // Each adopted copy: the tracker's entry for it, whether its motion was frozen before any toggle of ours (null until first read: a copy
    // adopted in GPose's first frame may not be readable yet) and its model transform's override at adoption (null for none).
    private readonly Dictionary<StandInActor, (ActorPose? Pose, bool? Frozen, ModelPose? Model)> adopted = [];
    // Only undo hides we made. A copy hidden by the user before the change stays hidden.
    private readonly HashSet<StandInActor> covered = [];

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

    public (StandInActor? Spawned, string? Problem) Clone(StandInActor source, int? followParent = null)
    {
        if (followParent != null && (!StillThere(source) || session.Collections.ParentOf(source.ObjectIndex) != followParent))
            return (null, "The GPose copy or its parent changed.");
        var (view, problem) = followParent != null
            ? session.Spawns.Clone(source.ObjectIndex, copyPosition: true, copyLook: false, followParent: followParent)
            : session.Spawns.AddWorld(source.ObjectIndex, source.Address, follow: true);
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
        // Keyed on the spawn's own record too: a new spawn in its slot at the same address isn't the clone.
        return (new StandInActor(view.Actor.ObjectIndex, view.Actor.Address, session.Spawns.Instance(view.Actor.ObjectIndex)), null);
    }

    public bool Follow(StandInActor spawn, StandInActor source) => session.Spawns.Follow(spawn.ObjectIndex, spawn.Address, source.ObjectIndex);

    public void Unfollow(StandInActor spawn) => session.Spawns.Unfollow(spawn.ObjectIndex, spawn.Address);

    public bool Alive(StandInActor spawn) =>
        spawn.Instance != null ? ReferenceEquals(session.Spawns.Instance(spawn.ObjectIndex), spawn.Instance) : View(spawn) != null;

    public bool Ready(StandInActor spawn) => Alive(spawn) && View(spawn) is { Stage: SpawnStage.Ready, Settled: true };

    public void Delete(StandInActor spawn)
    {
        if (Alive(spawn))
            session.Spawns.Delete(spawn.ObjectIndex);
    }

    public void KeepFrozen(StandInActor actor)
    {
        if (!InGPose || session.Tracker.Find(actor.ObjectIndex) is not { } pose || pose.Address != actor.Address)
            return;
        var character = session.Tracker.Validate(pose);
        // A status add clears the marker of a frozen actor for a couple of ticks: a toggle then would free it.
        if (character == null)
            return;
        var now = Environment.TickCount64;
        StandInFreeze.Tries? tries = freezeTries.TryGetValue(actor, out var tried) ? tried : null;
        var unread = adopted.TryGetValue(actor, out var was) && was.Frozen == null;
        // The draw object read before the toggle: a copy whose body hasn't loaded gives up later.
        var decision = StandInFreeze.Decide(GPoseService.MotionFrozen(character), session.StatusGame.Thawing(new ActorId(actor.ObjectIndex, actor.Address)),
            character->GameObject.DrawObject != null, tries, now, unread);
        // An adopted copy's own freeze, kept before any toggle of ours: Restore puts it back by it.
        if (unread && decision.Own is { } own)
            adopted[actor] = was with { Frozen = own };
        // Not reached (no controller or target system this tick): tried again next tick, nothing counted.
        if (decision.Toggle && !GPoseService.ToggleMotionFreeze(character))
            return;
        if (decision.Toggle && GPoseService.MotionFrozen(character))
            decision = StandInFreeze.Decide(true, false, true, tries, now);
        if (decision.State is { } state)
            freezeTries[actor] = state;
        else
            freezeTries.Remove(actor);
        if (decision.GaveUp)
            log.Warning($"GPose Together: the stand-in at {actor.ObjectIndex} hasn't frozen after {(now - decision.State!.Value.First) / 1000} s; a pose on it rides its animation until it does.");
        if (decision.FrozeAfterAll)
            log.Information($"GPose Together: the stand-in at {actor.ObjectIndex} froze after all.");
    }

    // Read as KeepFrozen reads it, never toggling: false while the actor isn't tracked at that address or its marker is cleared (a status add).
    public bool FreezeSettled(StandInActor actor) => freezeTries.TryGetValue(actor, out var tries) && tries.GivenUp || Frozen(actor);

    public bool Frozen(StandInActor actor)
    {
        if (!InGPose || session.Tracker.Find(actor.ObjectIndex) is not { } pose || pose.Address != actor.Address)
            return false;
        var character = session.Tracker.Validate(pose);
        return character != null && GPoseService.MotionFrozen(character);
    }

    // Read as Frozen reads the actor: false while it isn't tracked at that address.
    public bool BodyFinal(StandInActor actor)
    {
        if (!InGPose || session.Tracker.Find(actor.ObjectIndex) is not { } pose || pose.Address != actor.Address)
            return false;
        var character = session.Tracker.Validate(pose);
        return character != null && AnimationFit.BodyFinal(character);
    }

    public void Release(StandInActor actor)
    {
        freezeTries.Remove(actor);
        covered.Remove(actor);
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
            if (CopyParent(copy, name, world) is { } parent)
                copies.Add((copy, parent.ObjectIndex));
        }
        return copies;
    }

    public StandInActor? CopyParent(StandInActor copy, string name, uint world)
    {
        if (!session.Collections.Available)
            return null;
        var index = session.Collections.ParentOf(copy.ObjectIndex);
        return index is > 0 and < GPoseIndices.First - 1 && objects[index] is IPlayerCharacter pc && Is(index, pc.Address, name, world)
            ? new StandInActor(index, pc.Address) : null;
    }

    public void Adopt(StandInActor copy)
    {
        // Unread (not tracked there, or its marker cleared by a status add): left unknown, read by KeepFrozen before it toggles anything.
        bool? frozen = null;
        var pose = session.Tracker.Find(copy.ObjectIndex) is { } found && found.Address == copy.Address ? found : null;
        if (pose != null)
        {
            var character = session.Tracker.Validate(pose);
            if (character != null && GPoseService.MotionFrozen(character) is var own && (own || !session.StatusGame.Thawing(new ActorId(copy.ObjectIndex, copy.Address))))
                frozen = own;
        }
        adopted[copy] = (pose, frozen, session.Transforms.Get(copy.ObjectIndex));
    }

    // The tracker makes a new entry for each actor it starts tracking: the same entry means the same actor, whatever the slot's address.
    public bool StillThere(StandInActor copy) =>
        Tracked(copy.ObjectIndex) == copy && adopted.TryGetValue(copy, out var was) && was.Pose != null && ReferenceEquals(session.Tracker.Find(copy.ObjectIndex), was.Pose);

    // Each part on its own, so one that throws doesn't keep the others from running; never throws.
    public void Restore(StandInActor copy)
    {
        Show(copy);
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
            // Unknown: never read, so never toggled here, nothing to take off.
            if (was.Frozen == false && InGPose && session.Tracker.Find(index) is { } pose && pose.Address == copy.Address)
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
        if (adopted.ContainsKey(source))
        {
            if (!StillThere(source))
                return false;
            if (!session.Actions.Hidden(source.ObjectIndex) && session.Actions.SetVisible(source.ObjectIndex, false) == null)
                covered.Add(source);
            return true;
        }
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
        if (covered.Remove(source) && StillThere(source) && session.Actions.Hidden(source.ObjectIndex))
            session.Actions.SetVisible(source.ObjectIndex, true);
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
        freezeTries.Clear();
    }

    public bool TakeRedrawn(StandInActor source) => redraws.Take(source);

    // The drawn look as the appearance reader gives it (a human's draw object, else DrawData), but for the weapon-hidden flag and the alpha, and
    // nothing a source's hide writes (its draw object's visible flag, its weapon slots' hide bits).
    public string? LookPrint(StandInActor actor)
    {
        if (session.AppearanceGame.Read(new LookActor(actor.ObjectIndex, actor.Address)) is not { Drawn: var look })
            return null;
        return $"{Convert.ToHexString(look.Customize)}|{string.Join(",", look.Gear)}|{string.Join(",", look.Weapons)}|{string.Join(",", look.Glasses)}|" +
               $"{look.ModelId}|{look.HatHidden}|{look.VisorToggled}|{look.VieraEarsHidden}";
    }

    // Enabled and drawing (no render flags, as a copy's source must be) with a draw object, and ready to draw: not in a redraw's disable.
    public bool SourceSettled(StandInActor source)
    {
        if (source.ObjectIndex is <= 0 or >= GPoseIndices.First - 1 || objects[source.ObjectIndex] is not IPlayerCharacter pc || pc.Address != source.Address)
            return false;
        var character = (Character*)source.Address;
        return character->GameObject.RenderFlags == 0 && character->GameObject.DrawObject != null && character->GameObject.IsReadyToDraw();
    }

    public LookRead? ReadLook(StandInActor actor) => session.AppearanceGame.Read(new LookActor(actor.ObjectIndex, actor.Address));

    // The route the probe of 2026-12-19 measured, in one block with no await or tick in it: the link cut (the stand-in its own parent), the
    // customize through Human.UpdateDrawData and each gear slot through SetEquipmentSlotModel (no DrawData write, no Glamourer log line, the
    // source and other copies untouched), the link made again. A re-link three frames later lost the mods for the gear's file loads, so it is
    // never put off. Weapons (LoadWeapon writes DrawData, through Glamourer's hook) and glasses are never asked here (StandInLooks). Only on a
    // spawn of ours (the probe's, named Pose N): an adopted copy carries its player's own name and home world, so Glamourer (Penumbra's
    // GameData identifies a copy with no parent by itself) would take the writes as that player's, linked or not.
    public (bool Written, LookFields Skipped, string? Problem) Dress(StandInActor actor, ActorLook look, LookFields fields)
    {
        if (!session.Spawns.Owns(actor.ObjectIndex) || !Alive(actor))
            return (false, LookFields.None, "it isn't one of our clones.");
        var collections = session.Collections;
        var appearance = session.AppearanceGame;
        var target = new LookActor(actor.ObjectIndex, actor.Address);
        if (!InGPose || appearance.Read(target) is not { Human: true } drawn)
            return (false, LookFields.None, "it isn't drawn as a human now.");
        if (!collections.Available)
            return (false, LookFields.None, "Penumbra isn't available, so its link to its source can't be cut for the change.");
        var skipped = LookFields.None;
        // A hairstyle with no model (a modded one the sender has) would leave the head bald: the stand-in keeps its own.
        var hair = LookBits.CustomizeByte(LookFiles.Hairstyle);
        if ((fields & hair) != 0 && LookFiles.Problem(look.Customize, hair, look.ModelId, appearance.FileExists) != null)
        {
            skipped |= hair;
            look = look.Merge(drawn.Drawn, hair);
        }
        var parent = collections.ParentOf(actor.ObjectIndex);
        if (parent == int.MinValue)
            return (false, skipped, "Penumbra didn't say what it is linked to.");
        // Unlinked already (its source unloaded): written as it is.
        var linked = parent >= 0 && parent != actor.ObjectIndex;
        if (linked && collections.SetParent(actor.ObjectIndex, actor.ObjectIndex).Status != AssignStatus.Applied)
            return (false, skipped, "Penumbra wouldn't cut its link to its source for the change.");
        string? problem = null;
        var wrote = false;
        try
        {
            if ((fields & LookFields.Customize & ~skipped) != LookFields.None)
            {
                if (appearance.UpdateCustomize(target, look.Customize))
                    wrote = true;
                else
                    skipped |= fields & LookFields.Customize;
            }
            for (var slot = 0; slot < ActorLook.GearSlots; slot++)
                if ((fields & LookBits.GearSlot(slot)) != LookFields.None)
                {
                    if (appearance.SetGear(target, slot, look.Gear[slot]))
                        wrote = true;
                    else
                        skipped |= LookBits.GearSlot(slot);
                }
        }
        finally
        {
            if (linked && collections.SetParent(actor.ObjectIndex, parent).Status != AssignStatus.Applied)
            {
                problem = $"Penumbra wouldn't link it to {parent} again; its mods may not load until it is.";
                log.Warning($"GPose Together: the stand-in at {actor.ObjectIndex} wasn't linked to {parent} again after its member's look went on.");
            }
        }
        return (wrote, skipped, problem ?? (wrote ? null : "the game took none of it."));
    }

    public void Dispose() => redraws.Dispose();

    /// <summary>
    /// Penumbra's word of each overworld object it redrew (<c>GameObjectRedrawn</c>), by index and address, kept until a stand-in asks: at most one
    /// per index from 1 to 199 (a player character's address is fixed per index). Locked, though Penumbra raises it on the framework thread.
    /// </summary>
    private sealed class SourceRedraws : IDisposable
    {
        private readonly HashSet<(int Index, nint Address)> redrawn = [];
        private readonly IDisposable subscriber;

        public SourceRedraws(IDalamudPluginInterface pi) => subscriber = GameObjectRedrawn.Subscriber(pi, OnRedrawn);

        public bool Take(StandInActor source)
        {
            lock (redrawn)
                return redrawn.Remove((source.ObjectIndex, source.Address));
        }

        private void OnRedrawn(nint address, int index)
        {
            if (index is <= 0 or >= GPoseIndices.First - 1)
                return;
            lock (redrawn)
                redrawn.Add((index, address));
        }

        public void Dispose() => subscriber.Dispose();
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
