using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The spawns' bookkeeping (<see cref="ActorSpawns"/>) on a fake game, a fake Penumbra, a fake Glamourer and a fake Customize+, in the style
/// of Instant Edit's <c>Tests/AnimationRegression/PartnerFixture.cs</c>: the frame steps, deletes of ours only, the GPose-end cleanup, a
/// stale slot refused, the collection given and put back, an assignment left behind taken over or left to the user, its file, no Penumbra,
/// the guard hook missing or held past GPose, the same slot and address handed out again, the autosave marks, locks and mirror modes
/// forgetting an actor that went, and the source's look: applied after Ready, undone in reverse on every delete path, missing plugins,
/// nothing to copy, a redraw during the apply or a frame after it, an actor gone with no Penumbra or game call, a clone of a clone, the copy
/// off, refusals, a spawn tied to another object with no look call, and failed clears and undos reported. And a minion, mount or ornament
/// on a spawn with a companion slot: who may have one, set up then drawn once ready, destroyed before the delete on every path, a setup
/// that fails leaving nothing out, one replaced by another, and a spawn gone by itself getting no call. And a copy of an actor from the
/// world: the address read now passed to the spawn, its collection, its look only from a player by default, its record kept as at the spawn,
/// the refusals before any spawn call, and one gone between the read and the spawn.
/// </summary>
internal static partial class ActorScenarios
{
    public static void Run()
    {
        Scenarios.Run(Names);
        Scenarios.Run(StepsWithCollection);
        Scenarios.Run(StepsWithoutAssignment);
        Scenarios.Run(DrawTimeout);
        Scenarios.Run(CompanionFlags);
        Scenarios.Run(OursOnlyDelete);
        Scenarios.Run(GPoseEndCleanup);
        Scenarios.Run(StaleSlotRefused);
        Scenarios.Run(TrackerDropsOurs);
        Scenarios.Run(CollectionPutBack);
        Scenarios.Run(CollectionNoneBefore);
        Scenarios.Run(CollectionAlreadySame);
        Scenarios.Run(CollectionRefused);
        Scenarios.Run(ParentNotSelf);
        Scenarios.Run(NoPenumbra);
        Scenarios.Run(GuardMissing);
        Scenarios.Run(RefusedOutsideGPose);
        Scenarios.Run(MarksForget);
        Scenarios.Run(CaptureStateDropped);
        Scenarios.Run(GuardHeldWhileLive);
        Scenarios.Run(StepSweepsOutsideGPose);
        Scenarios.Run(SameSlotSameAddress);
        Scenarios.Run(LeftoverTakenOver);
        Scenarios.Run(LeftoverNameFirst);
        Scenarios.Run(LeftoverUserChanged);
        Scenarios.Run(LeftoverKept);
        Scenarios.Run(AssignmentsFile);
        Scenarios.Run(LocksAndMirrorsForget);
        Scenarios.Run(LookAppliedAfterReady);
        Scenarios.Run(LookUndoneInReverse);
        Scenarios.Run(LookPluginsMissing);
        Scenarios.Run(LookNothingToCopy);
        Scenarios.Run(LookRedraw);
        Scenarios.Run(LookActorGone);
        Scenarios.Run(LookCloneOfOurs);
        Scenarios.Run(LookNotCopied);
        Scenarios.Run(LookRefused);
        Scenarios.Run(LookParented);
        Scenarios.Run(LookRedrawLate);
        Scenarios.Run(LookUndoFailed);
        Scenarios.Run(LookDroppedForFile);
        Scenarios.Run(LookDroppedByRedrawingSets);
        Scenarios.Run(LookDroppedReverts);
        Scenarios.Run(CompanionRules);
        Scenarios.Run(CompanionSetupWaitDraw);
        Scenarios.Run(CompanionDestroyedBeforeDelete);
        Scenarios.Run(CompanionSetupFailed);
        Scenarios.Run(CompanionReplaced);
        Scenarios.Run(CompanionSharedSlot);
        Scenarios.Run(CompanionStepThrows);
        Scenarios.Run(CompanionLost);
        Scenarios.Run(WorldAdded);
        Scenarios.Run(WorldLook);
        Scenarios.Run(WorldRefused);
        Scenarios.Run(PanelCollection);
        Scenarios.Run(PanelDesign);
        Scenarios.Run(PanelProfile);
        Scenarios.Run(PanelRefused);
        RunMcdf();
        RunSwitches();
    }

    // Old is set further down, after these initialisers run: read when used.
    private static PartnerLink OldLink => new(Old, "Old");
    private static readonly PartnerLink DesignLink = new(Guid.NewGuid(), "Dress"), ProfileLink = new(Guid.NewGuid(), "Tall");

    /// <summary>P7.8: the collection picked on a spawn is its own assignment, back to the name's own with none, nothing left for the delete.</summary>
    static void PanelCollection()
    {
        var (spawns, _, collections, _) = Make();
        collections.Assigned[202] = new CollectionInfo(true, Default, "Default");
        spawns.Clone(201, false, true);
        Settle(spawns);
        collections.Calls.Clear();
        var (changed, problem) = spawns.SetCollection(202, OldLink);
        Assertions.Check(changed && problem == null && collections.Calls.SequenceEqual(["assign 202 Old create=True delete=True"]) &&
                         store.Owned("Pose One") is { Set: var set, Previous: var previous } && set == Old && previous == Default && spawns.Views[0].Collection == "Old",
            "panel collection: assigned as the spawn's own, the name's assignment before ours kept" + Detail(collections.Calls));
        (changed, problem) = spawns.SetCollection(202, null);
        Assertions.Check(changed && problem == null && collections.Calls.Last() == "assign 202 Default create=False delete=False" && store.Owned("Pose One") == null,
            "panel collection: none puts the name's own back and forgets ours" + Detail(collections.Calls));
        (changed, problem) = spawns.SetCollection(202, null);
        Assertions.Check(!changed && problem != null && collections.Calls.Count == 2, "panel collection: none again has nothing to take back");
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Count == 2, "panel collection: the delete has no assignment left to put back");

        var (fresh, _, freshCollections, _) = Make();
        fresh.Clone(201, false, true);
        Settle(fresh);
        fresh.SetCollection(202, OldLink);
        fresh.Delete(202);
        Assertions.Check(freshCollections.Calls.Last() == "assign 202 none create=False delete=True" && store.Owned("Pose One") == null,
            "panel collection: the delete puts the picked one back to the name's none" + Detail(freshCollections.Calls));

        // The name has the user's own assignment, the source's collection already: the spawn made none, so the pick reads it first.
        var (own, _, ownCollections, _) = Make();
        ownCollections.Assigned.Remove(201);
        ownCollections.Assigned[202] = new CollectionInfo(true, Default, "Default");
        own.Clone(201, false, true);
        Settle(own);
        own.SetCollection(202, OldLink);
        own.SetCollection(202, null);
        Assertions.Check(ownCollections.Calls.SequenceEqual(["assign 202 Old create=True delete=True", "assign 202 Default create=False delete=False"]),
            "panel collection: the user's own assignment, read at the first pick, goes back" + Detail(ownCollections.Calls));
    }

    /// <summary>P8.2: a scene capture's Glamourer read on a spawn with no look applied makes a state for its name: the delete drops it too.</summary>
    static void CaptureStateDropped()
    {
        var (plain, _, _, _) = MakeLooked();
        plain.Clone(201, false, true, copyLook: false);
        Settle(plain);
        looks.Calls.Clear();
        plain.Delete(202);
        Assertions.Check(!looks.Calls.Contains("glamourer forget Pose One"), "capture read: without a read or a look the delete leaves Glamourer alone" + Detail(looks.Calls));

        var (read, _, _, _) = MakeLooked();
        read.Clone(201, false, true, copyLook: false);
        Settle(read);
        read.GlamourerStateRead(202);
        looks.Calls.Clear();
        read.Delete(202);
        Assertions.Check(looks.Calls.Contains("glamourer forget Pose One"), "capture read: the delete drops the state the read made" + Detail(looks.Calls));
    }

    /// <summary>P7.8: a design on a spawn, its state read before the first pick and applied again with none; the delete drops the name's state.</summary>
    static void PanelDesign()
    {
        var (spawns, spawnsGame, _, _) = MakeLooked();
        spawns.Clone(201, false, true);
        Settle(spawns);
        looks.Calls.Clear();
        Assertions.Check(spawns.SetDesign(202, null) != null && looks.Calls.Count == 0, "panel design: none before a pick is refused with no call");
        Assertions.Check(spawns.SetDesign(202, DesignLink) == null && looks.Calls.SequenceEqual(["glamourer read 202", "glamourer design 202"]) &&
                         spawns.Views[0].Design == "Dress",
            "panel design: the state read, then the design applied" + Detail(looks.Calls));
        var cleared = spawnsGame.Calls.Count(call => call == "clear offset 202");
        Assertions.Check(!spawns.Views[0].Settled, "panel design: the offset clear waits for the design's redraw again");
        Settle(spawns);
        Assertions.Check(spawnsGame.Calls.Count(call => call == "clear offset 202") == cleared + 1 && spawns.Views[0].Settled, "panel design: then the offset is cleared again");
        spawns.SetDesign(202, DesignLink);
        Assertions.Check(looks.Calls.Count(call => call == "glamourer read 202") == 1, "panel design: the state before is read once");
        Assertions.Check(spawns.SetDesign(202, null) == null && looks.Calls.Last() == "glamourer apply 202 G201" && spawns.Views[0].Design == null,
            "panel design: none applies the state from before" + Detail(looks.Calls));
        spawns.Delete(202);
        Assertions.Check(looks.Calls.Last() == "glamourer forget Pose One", "panel design: the delete drops the name's state");

        var (missing, _, _, _) = MakeLooked();
        missing.Clone(201, false, true);
        Settle(missing);
        looks.ApplyAnswer = new LinkOutcome(LinkStatus.Missing);
        Assertions.Check(missing.SetDesign(202, DesignLink) is { } gone && gone.Contains("no longer exists") && missing.Views[0].Design == null,
            "panel design: a design gone is reported, nothing picked");
    }

    /// <summary>P7.8: a profile on a spawn replaces its temporary one; none puts the one from before back; the delete removes the last.</summary>
    static void PanelProfile()
    {
        var (spawns, _, _, _) = MakeLooked();
        spawns.Clone(201, false, true);
        Settle(spawns);
        profiles.Calls.Clear();
        profiles.ById = "PX";
        Assertions.Check(spawns.SetProfile(202, ProfileLink) == null &&
                         profiles.Calls.SequenceEqual(["profile read by id", "profile apply 202 PX", "profile remove t1"]) && spawns.Views[0].Profile == "Tall",
            "panel profile: read by id, put on as a temporary one, the one before removed" + Detail(profiles.Calls));
        Assertions.Check(spawns.SetProfile(202, null) == null && profiles.Calls.Skip(3).SequenceEqual(["profile apply 202 P0", "profile remove t2"]),
            "panel profile: none puts the profile from before back" + Detail(profiles.Calls));
        spawns.Delete(202);
        Assertions.Check(profiles.Calls.Last() == "profile remove t3", "panel profile: the delete removes the temporary profile on it");

        var (bare, _, _, _) = Make();
        bare.Clone(201, false, true);
        Settle(bare);
        profiles.ById = "PX";
        bare.SetProfile(202, ProfileLink);
        Assertions.Check(bare.SetProfile(202, null) == null && profiles.Calls.Last() == "profile remove t1" && bare.Views[0] is { CustomizePlus: false, Profile: null },
            "panel profile: none on a spawn that had no profile takes ours off" + Detail(profiles.Calls));
    }

    /// <summary>
    /// p7-map decision 2's fallback (the 2026-12-05 round's failure 2): the look copied onto our spawn dropped by its name for a redrawing set,
    /// only on our spawn at its address with a look of ours on it, once; the delete still drops the state Glamourer made since.
    /// </summary>
    static void LookDroppedForFile()
    {
        var (spawns, _, _, _) = MakeLooked();
        var (spawned, _) = spawns.Clone(201, false, true);
        Settle(spawns);
        var address = spawned!.Actor.Address;
        Assertions.Check(spawns.Views[0].Glamourer && spawns.CarriesLook(202, address), "drop: the source's look is on the spawn");
        looks.Calls.Clear();
        Assertions.Check(!spawns.CarriesLook(201, 0x1000) && !spawns.CarriesLook(202, address + 8), "drop: not our spawn, or another actor at its index: no look of ours");
        Assertions.Check(spawns.DropLook(201, 0x1000) == null && spawns.DropLook(202, address + 8) == null && looks.Calls.Count == 0,
            "drop: not our spawn, or another actor at its index: no call" + Detail(looks.Calls));
        Assertions.Check(spawns.DropLook(202, address) == null && looks.Calls.SequenceEqual(["glamourer forget Pose One"]) && !spawns.Views[0].Glamourer
                         && !spawns.CarriesLook(202, address),
            "drop: the name's state dropped, the look no longer counted as on" + Detail(looks.Calls));
        Assertions.Check(spawns.DropLook(202, address) == null && looks.Calls.Count == 1, "drop: once");
        spawns.Delete(202);
        Assertions.Check(looks.Calls.Count == 2 && looks.Calls[1] == "glamourer forget Pose One", "drop: the delete drops the state Glamourer made since" + Detail(looks.Calls));

        var (plain, _, _, _) = MakeLooked();
        var (bare, _) = plain.Clone(201, false, true, copyLook: false);
        Settle(plain);
        looks.Calls.Clear();
        Assertions.Check(!plain.CarriesLook(202, bare!.Actor.Address) && plain.DropLook(202, bare.Actor.Address) == null && looks.Calls.Count == 0,
            "drop: no look of ours on the spawn: no call");

        var (failing, _, _, _) = MakeLooked();
        var (made, _) = failing.Clone(201, false, true);
        Settle(failing);
        looks.ForgetAnswer = new LinkOutcome(LinkStatus.Failed, 9);
        Assertions.Check(failing.DropLook(202, made!.Actor.Address) is { } why && why.Contains("couldn't clear the copied look") && failing.Views[0].Glamourer
                         && failing.CarriesLook(202, made.Actor.Address),
            "drop: a failure is said, the look still counted as on");
    }

    /// <summary>
    /// The drop wired as the session wires it (the setter's redraw asks <see cref="ActorSpawns.DropLook"/>, and redraws a spawn
    /// <see cref="ActorSpawns.CarriesLook"/> names for any change): a change on our spawn with a copied look, in place otherwise too, redraws
    /// with the whole drawn look in DrawData and drops it once, before the enable (the recheck of ba99eae, check 3); a set that changes nothing,
    /// 201 in place or redrawn, and a later set on the spawn drop nothing, and the later change in place goes in place again.
    /// </summary>
    static void LookDroppedByRedrawingSets()
    {
        var (spawns, _, _, _) = MakeLooked();
        var (spawned, _) = spawns.Clone(201, false, true);
        Settle(spawns);
        var game = new AppearanceScenarios.FakeGame();
        game.Add(201, 0x7000);
        game.Add(202, spawned!.Actor.Address);
        var setter = new ActorAppearances(game, null, null, actor => spawns.DropLook(actor.ObjectIndex, actor.Address),
            actor => spawns.CarriesLook(actor.ObjectIndex, actor.Address));
        static ActorLook With(ActorLook look, int index, byte value)
        {
            var bytes = (byte[])look.Customize.Clone();
            bytes[index] = value;
            return look with { Customize = bytes };
        }
        void Settled()
        {
            for (var i = 0; i < 5; i++)
                setter.Step();
        }
        var face = LookBits.CustomizeByte(ActorLook.Face);
        var height = LookBits.CustomizeByte(3);
        // The copied look as Glamourer draws it: hair 2 on the draw object over DrawData's 5.
        game.Actors[202].DrawnCustomize = With(game.Actors[202].Drawn, 6, 2).Customize;
        looks.Calls.Clear();
        var (same, _) = setter.Set(202, game.Actors[202].Drawn, height);
        Assertions.Check(same?.Path == "nothing changed" && game.Calls.Count == 0 && looks.Calls.Count == 0 && spawns.Views[0].Glamourer,
            "redrawing sets: a set that changes nothing on the spawn drops nothing" + Detail(game.Calls));
        setter.Set(201, With(game.Actors[201].Drawn, 3, 80), height);
        Assertions.Check(game.Count("UpdateCustomize 201") == 1 && game.Count("DisableDraw 201") == 0 && looks.Calls.Count == 0,
            "redrawing sets: 201 in place stays in place and drops nothing" + Detail(game.Calls));
        setter.Set(201, With(game.Actors[201].Drawn, ActorLook.Face, 3), face);
        Settled();
        Assertions.Check(game.Count("DisableDraw 201") == 1 && looks.Calls.Count == 0, "redrawing sets: a redraw of 201 drops nothing" + Detail(looks.Calls));
        var (first, _) = setter.Set(202, With(game.Actors[202].Drawn, 3, 80), height);
        Assertions.Check(first?.Path == "redraw (drops the copied Glamourer look)" && first.Redrawing && game.Count("UpdateCustomize 202") == 0
                         && game.Count("DisableDraw 202") == 1 && game.Count("EnableDraw 202") == 0 && looks.Calls.SequenceEqual(["glamourer forget Pose One"])
                         && !spawns.Views[0].Glamourer,
            "redrawing sets: a height change on our spawn with its copied look redraws, the look dropped before the enable" + Detail(game.Calls) + Detail(looks.Calls));
        Settled();
        Assertions.Check(game.Actors[202].Drawn.Customize[3] == 80 && game.Actors[202].Drawn.Customize[6] == 2 && game.Actors[202].Data.Customize[6] == 2,
            "redrawing sets: drawn with the new height and the copied hair, which DrawData now holds for a later redraw");
        setter.Set(202, With(game.Actors[202].Drawn, 3, 70), height);
        Assertions.Check(game.Count("UpdateCustomize 202") == 1 && game.Count("DisableDraw 202") == 1 && looks.Calls.Count == 1,
            "redrawing sets: a second change on the spawn goes in place and drops nothing more" + Detail(looks.Calls));
        setter.Set(202, With(game.Actors[202].Drawn, ActorLook.Face, 3), face);
        Settled();
        Assertions.Check(game.Count("DisableDraw 202") == 2 && looks.Calls.Count == 1, "redrawing sets: a later redraw drops nothing more" + Detail(looks.Calls));
    }

    /// <summary>
    /// The recheck of 23c52ad, check 5: once a set dropped the Glamourer look copied onto our spawn, the revert (the Appearance tab's and the
    /// Bridge's) and the put back (restore_check's unload, with Penumbra or without) write the drawn look as first touched into DrawData, so a
    /// later redraw from outside draws the copied look, not the game's own that DrawData held at the first touch; a revert by redraw, and a
    /// forced redraw that changed nothing, too. A drop that failed, and 201, put DrawData back as first read, as before.
    /// </summary>
    static void LookDroppedReverts()
    {
        var height = LookBits.CustomizeByte(3);
        var face = LookBits.CustomizeByte(ActorLook.Face);
        static ActorLook With(ActorLook look, int index, byte value)
        {
            var bytes = (byte[])look.Customize.Clone();
            bytes[index] = value;
            return look with { Customize = bytes };
        }
        static void Settled(ActorAppearances setter)
        {
            for (var i = 0; i < 5; i++)
                setter.Step();
        }
        // Our spawn with the copied look drawn (height 60, hair 2, gear 900 on) over DrawData's own (height 50, hair 5, gear 100 on); 201 the same,
        // as Glamourer draws its state over the game's own look there too. The copied look and the game's own as first read.
        static (ActorSpawns Spawns, AppearanceScenarios.FakeGame Game, ActorAppearances Setter, ActorLook Copied, ActorLook Own) Rig()
        {
            var (spawns, _, _, _) = MakeLooked();
            var (spawned, _) = spawns.Clone(201, false, true);
            Settle(spawns);
            var game = new AppearanceScenarios.FakeGame();
            foreach (var actor in new[] { game.Add(201, 0x7000), game.Add(202, spawned!.Actor.Address) })
            {
                actor.DrawnCustomize = With(With(actor.Drawn, 3, 60), 6, 2).Customize;
                actor.DrawnGear = [.. Enumerable.Range(0, ActorLook.GearSlots).Select(slot => new LookGear((ushort)(900 + slot), 1, 0, 0))];
            }
            var setter = new ActorAppearances(game, null, null, actor => spawns.DropLook(actor.ObjectIndex, actor.Address),
                actor => spawns.CarriesLook(actor.ObjectIndex, actor.Address));
            return (spawns, game, setter, game.Actors[202].Drawn, game.Actors[202].Data);
        }

        // DrawData's own height: a change of the drawn look that leaves DrawData's height as first read.
        var (spawns, game, setter, copied, _) = Rig();
        var (first, _) = setter.Set(202, With(game.Actors[202].Drawn, 3, 50), height);
        Settled(setter);
        Assertions.Check(first?.Path == "redraw (drops the copied Glamourer look)" && !spawns.CarriesLook(202, game.Actors[202].Address)
                         && setter.Baseline.Find(202)?.CopiedLookDropped == true && game.Actors[202].Data.Customize[6] == 2,
            "dropped revert: the first change redraws and drops the copied look, which DrawData holds" + Detail(game.Calls));
        var gear = (LookGear[])game.Actors[202].Drawn.Gear.Clone();
        gear[2] = new LookGear(7, 2, 1, 0);
        setter.Set(202, game.Actors[202].Drawn with { Gear = gear }, LookBits.GearSlot(2));
        var (back, _) = setter.Revert(202);
        Assertions.Check(back?.Path == "revert in place" && setter.Overrides.Find(202) == null && game.Actors[202].Drawn.Equals(copied)
                         && game.Actors[202].Data.Equals(copied),
            "dropped revert: in place, drawn and DrawData the copied look as first touched, no override left" + Detail(game.Calls));
        game.Actors[202].Rebuild();
        Assertions.Check(game.Actors[202].Drawn.Equals(copied), "dropped revert: a redraw from outside then draws the copied look, not the game's own");

        // A face change: the revert redraws.
        (_, game, setter, copied, _) = Rig();
        setter.Set(202, With(game.Actors[202].Drawn, ActorLook.Face, 3), face);
        Settled(setter);
        var (redrawn, _) = setter.Revert(202);
        Settled(setter);
        Assertions.Check(redrawn?.Path == "revert by redraw" && game.Actors[202].Drawn.Equals(copied) && game.Actors[202].Data.Equals(copied),
            "dropped revert by redraw: drawn from DrawData holding the copied look" + Detail(game.Calls));

        // restore_check's put back runs on our spawns (no deletedNext): by Penumbra's redraw, and in place without Penumbra.
        (_, game, setter, copied, _) = Rig();
        setter.Set(202, With(game.Actors[202].Drawn, ActorLook.Face, 3), face);
        Settled(setter);
        var unload = setter.Exit(LookExit.Unload);
        Assertions.Check(unload.Count == 1 && unload[0].Path == "redraw (Penumbra)" && game.Actors[202].Drawn.Equals(copied),
            "dropped put back: Penumbra redraws the copied look" + Detail(game.Calls));
        (_, game, setter, copied, _) = Rig();
        setter.Set(202, With(game.Actors[202].Drawn, 3, 70), height);
        Settled(setter);
        game.PenumbraThere = false;
        var bare = setter.Exit(LookExit.UnloadWithoutPenumbra);
        game.Actors[202].Rebuild();
        Assertions.Check(bare.Count == 1 && bare[0].Path == "in place" && game.Actors[202].Drawn.Equals(copied),
            "dropped put back in place: a redraw from outside then draws the copied look" + Detail(game.Calls));

        // A forced redraw that changes nothing drops the copied look too; a later change in place, then the revert.
        (spawns, game, setter, copied, _) = Rig();
        var (asked, _) = setter.Set(202, game.Actors[202].Drawn, height, forceRedraw: true);
        Settled(setter);
        setter.Set(202, With(game.Actors[202].Drawn, 3, 70), height);
        setter.Revert(202);
        game.Actors[202].Rebuild();
        Assertions.Check(asked?.Path == "redraw (asked for)" && !spawns.CarriesLook(202, game.Actors[202].Address) && game.Actors[202].Drawn.Equals(copied),
            "dropped by a forced redraw: the revert keeps the copied look through a redraw" + Detail(game.Calls));

        // A drop that fails: the copied state stays on (Glamourer draws it again in game), DrawData goes back as first read.
        (spawns, game, setter, _, var own) = Rig();
        looks.ForgetAnswer = new LinkOutcome(LinkStatus.Failed, 9);
        setter.Set(202, With(game.Actors[202].Drawn, 3, 50), height);
        Settled(setter);
        Assertions.Check(spawns.CarriesLook(202, game.Actors[202].Address) && setter.Baseline.Find(202)?.CopiedLookDropped == false,
            "failed drop: the copied state still counted as on");
        setter.Revert(202);
        Assertions.Check(game.Actors[202].Data.Equals(own), "failed drop: DrawData back as first read" + Detail(game.Calls));

        // 201: DrawData back as first read, as before (Glamourer puts its own state back on it at a redraw).
        (_, game, setter, _, _) = Rig();
        var you = game.Actors[201].Data;
        setter.Set(201, With(game.Actors[201].Drawn, ActorLook.Face, 3), face);
        Settled(setter);
        Assertions.Check(setter.Baseline.Find(201)?.CopiedLookDropped == false && game.Actors[201].Data.Customize[6] == 2, "201: a redraw writes the drawn look, nothing dropped");
        setter.Revert(201);
        Settled(setter);
        Assertions.Check(game.Actors[201].Data.Equals(you) && game.Actors[201].Drawn.Equals(you), "201: the revert puts DrawData back as first read" + Detail(game.Calls));
        // A part changed in place only: DrawData, changed since by someone else, is left as it is, as before.
        (_, game, setter, _, _) = Rig();
        setter.Set(201, With(game.Actors[201].Drawn, 9, 20), LookBits.CustomizeByte(9));
        game.Actors[201].Data = With(game.Actors[201].Data, 9, 33);
        setter.Revert(201);
        Assertions.Check(game.Actors[201].Drawn.Customize[9] == 7 && game.Actors[201].Data.Customize[9] == 33,
            "201: a part changed in place goes back drawn, DrawData not written there" + Detail(game.Calls));
    }

    /// <summary>P7.8: not ours, not drawn yet, tied to another object or a plugin missing: refused with no call.</summary>
    static void PanelRefused()
    {
        var (spawns, _, collections, _) = Make();
        Assertions.Check(spawns.SetDesign(240, DesignLink) != null && spawns.SetCollection(240, OldLink).Problem != null && spawns.SetProfile(201, ProfileLink) != null,
            "panel refused: an actor that isn't our spawn");
        spawns.Clone(201, false, true);
        collections.Calls.Clear();
        Assertions.Check(spawns.SetCollection(202, OldLink) is { Changed: false, Problem: not null } && spawns.SetDesign(202, DesignLink) != null &&
                         collections.Calls.Count == 0 && !looks.Calls.Contains("glamourer design 202"),
            "panel refused: a spawn not drawn yet");
        Settle(spawns);
        looks.Available = false;
        profiles.Available = false;
        collections.Available = false;
        Assertions.Check(spawns.SetDesign(202, DesignLink) != null && spawns.SetProfile(202, ProfileLink) != null && spawns.SetCollection(202, OldLink).Problem != null &&
                         collections.Calls.Count == 0,
            "panel refused: a plugin that isn't there");
        collections.Available = true;
        collections.Parents[202] = 0;
        Assertions.Check(spawns.SetCollection(202, OldLink).Problem != null && collections.Calls.Count == 0, "panel refused: Penumbra ties it to another object now");
    }

    private static readonly Guid Users = Guid.NewGuid();
    private static readonly Guid Default = Guid.NewGuid();
    private static readonly Guid Old = Guid.NewGuid();

    /// <summary>
    /// A game with the player's copy at 201 and another tool's actor at 240, slots handed out from 2 (object 202), each slot always at the
    /// same address, as the game hands slot 2 out again at the same address (vault, 2026-12-02).
    /// </summary>
    private sealed class FakeGame(List<string> order) : ISpawnGame
    {
        public readonly List<string> Calls = [];
        // Client slot to address: what GetObjectByIndex finds now.
        public readonly Dictionary<uint, nint> Slots = [];
        public readonly Dictionary<int, SpawnSource> Sources = new() { [201] = new SpawnSource("Player One", false), [240] = new SpawnSource("Brio One", false) };
        public readonly HashSet<nint> Ready = [];
        public readonly HashSet<nint> Drawn = [];
        public readonly HashSet<string> Taken = new(StringComparer.OrdinalIgnoreCase) { "Player One", "Brio One" };
        public bool InGPose { get; set; } = true;
        public string? GuardProblem { get; set; }
        public string? PlayerName => "Player One";
        public bool ReadyAtOnce = true;
        public bool CompanionReady = true;
        // What ActorSpawns last said: a spawn of ours lives, so the guard keeps skipping.
        public bool Live;

        public static nint AddressOf(uint slot) => (nint)(0x1000 + slot * 0x10);

        public SpawnSource? Source(int objectIndex) => Sources.GetValueOrDefault(objectIndex);

        // The actors from the world the object table holds now, by index; runs at the start of a spawn, as the table may change before it.
        public readonly Dictionary<int, WorldActor> World = [];
        public Action? Spawning;

        public (WorldActor? Actor, string? Problem) WorldSource(int objectIndex, nint address)
        {
            if (!World.TryGetValue(objectIndex, out var actor))
                return (null, WorldSources.Empty(objectIndex));
            return address != 0 && address != actor.Address ? (null, WorldSources.Replaced(objectIndex)) : (actor, null);
        }

        public bool NameTaken(string name) => Taken.Contains(name);

        public (SpawnedActor? Actor, string? Problem) Spawn(int sourceIndex, string name, bool reserveCompanion, bool copyCompanion, bool copyPosition,
            nint worldAddress = 0)
        {
            Spawning?.Invoke();
            Add($"spawn {sourceIndex} {name} reserve={reserveCompanion} companion={copyCompanion} position={copyPosition}" +
                (worldAddress != 0 ? $" world=0x{worldAddress:X}" : ""));
            // As the spawner, the source from the world is read again at the spawn.
            if (worldAddress != 0 && WorldSource(sourceIndex, worldAddress) is { Actor: null } gone)
                return (null, gone.Problem);
            uint slot = 2;
            while (Slots.ContainsKey(slot))
                slot++;
            var address = AddressOf(slot);
            Slots[slot] = address;
            if (ReadyAtOnce)
                Ready.Add(address);
            Out.Remove(address);
            if (reserveCompanion)
                Slotted.Add(address);
            else
                Slotted.Remove(address);
            if (copyCompanion)
                Out[address] = SourceCompanion;
            return (new SpawnedActor(slot, (ushort)(200 + slot), address), null);
        }

        public bool Exists(SpawnedActor actor) => Slots.TryGetValue(actor.Slot, out var address) && address == actor.Address;

        public bool ReadyToDraw(SpawnedActor actor) => Exists(actor) && Ready.Contains(actor.Address);

        public void Draw(SpawnedActor actor)
        {
            Add($"draw {actor.ObjectIndex}");
            Drawn.Add(actor.Address);
        }

        public bool IsDrawn(SpawnedActor actor) => Exists(actor) && Drawn.Contains(actor.Address);

        // A redraw that builds its draw object at another address bumps the actor's generation.
        public readonly Dictionary<nint, int> Generations = [];

        public nint DrawObjectOf(SpawnedActor actor) =>
            IsDrawn(actor) ? 0x100000 + actor.Address * 16 + Generations.GetValueOrDefault(actor.Address) : 0;

        public bool DrawCompanion(SpawnedActor actor)
        {
            Add($"companion {actor.ObjectIndex}");
            return CompanionReady;
        }

        // The companion slot: the actors spawned with one, what each has out, whether a setup takes (shows in the containers) or throws after
        // it took, whether the slot's object is ready to draw, and the source's companion a copy takes.
        public readonly HashSet<nint> Slotted = [];
        public readonly Dictionary<nint, CompanionsOut> Out = [];
        public bool SetupTakes = true;
        public bool SetupThrows;
        public bool ChildReady = true;
        public bool ChildDrawn;
        public bool ReadyThrows;
        // The kinds share one slot object: a destroy of any kind takes every kind out.
        public bool SharedSlot;
        public CompanionsOut SourceCompanion = new(7, 0, 0);

        public CompanionsOut CompanionsOf(SpawnedActor actor) => Exists(actor) ? Out.GetValueOrDefault(actor.Address) : default;

        public bool SetupCompanion(SpawnedActor actor, CompanionKind kind, ushort id)
        {
            Add($"companion setup {actor.ObjectIndex} {kind} {id}");
            if (!Exists(actor) || !Slotted.Contains(actor.Address))
                return false;
            if (id == 0 && SharedSlot)
                Out[actor.Address] = default;
            else if (id == 0 || SetupTakes)
            {
                var now = Out.GetValueOrDefault(actor.Address);
                Out[actor.Address] = kind switch
                {
                    CompanionKind.Companion => now with { Companion = id },
                    CompanionKind.Mount => now with { Mount = id },
                    CompanionKind.Ornament => now with { Ornament = id },
                    _ => now,
                };
            }
            if (SetupThrows && id != 0)
                throw new InvalidOperationException("setup broke");
            return true;
        }

        public bool CompanionReadyToDraw(SpawnedActor actor) =>
            ReadyThrows ? throw new InvalidOperationException("ready check broke") : Exists(actor) && ChildReady;

        public bool CompanionDrawn(SpawnedActor actor) => Exists(actor) && ChildDrawn;

        public void EnableCompanionDraw(SpawnedActor actor) => Add($"companion draw {actor.ObjectIndex}");

        public void ClearDrawOffset(SpawnedActor actor) => Add($"clear offset {actor.ObjectIndex}");

        public void Delete(SpawnedActor actor)
        {
            Add($"delete {actor.ObjectIndex}");
            if (!Exists(actor))
                return;
            Slots.Remove(actor.Slot);
            Drawn.Remove(actor.Address);
        }

        // How many calls had been made when the guard last heard that no spawn of ours lives.
        public int LiveOffAt = -1;

        public void SpawnsLive(bool live)
        {
            Live = live;
            if (!live)
                LiveOffAt = order.Count;
        }

        private void Add(string call)
        {
            Calls.Add(call);
            order.Add(call);
        }
    }

    private sealed class FakeCollections(List<string> order) : ISpawnCollections
    {
        public readonly List<string> Calls = [];
        public bool Available { get; set; } = true;
        public readonly Dictionary<int, CollectionInfo> Assigned = [];
        public readonly Dictionary<int, int> Parents = [];
        public AssignOutcome? Refuse;
        public CollectionInfo Fallback = new(false, Default, "Default");

        public int ParentOf(int objectIndex) => Parents.GetValueOrDefault(objectIndex, objectIndex);

        public CollectionInfo? Current(int objectIndex) => Assigned.TryGetValue(objectIndex, out var own) ? own : Fallback;

        public AssignOutcome Assign(int objectIndex, Guid? collection, bool allowCreate, bool allowDelete)
        {
            Calls.Add($"assign {objectIndex} {Label(collection)} create={allowCreate} delete={allowDelete}");
            order.Add(Calls[^1]);
            if (Refuse is { } refused)
                return refused;
            if (collection is { } id)
                Assigned[objectIndex] = new CollectionInfo(true, id, Label(id));
            else
                Assigned.Remove(objectIndex);
            return new AssignOutcome(AssignStatus.Applied);
        }

        public static string Label(Guid? id) => id == null ? "none" : id == Users ? "Users" : id == Default ? "Default" : id == Old ? "Old" : id.ToString()!;
    }

    /// <summary>Glamourer: a state per object (none means nothing to copy); the apply puts it on the object.</summary>
    private sealed class FakeLooks(List<string> order) : ISpawnLooks
    {
        public readonly List<string> Calls = [];
        public readonly Dictionary<int, string> States = [];
        public bool Available { get; set; } = true;
        public LinkOutcome? ReadAnswer;
        public LinkOutcome ApplyAnswer = new(LinkStatus.Done);
        public LinkOutcome ForgetAnswer = new(LinkStatus.Done);
        // Runs inside the apply, as Glamourer's redraw of a body-changing state would start.
        public Action<int>? Applying;

        public (LinkOutcome Outcome, string? State) Read(int objectIndex)
        {
            Add($"glamourer read {objectIndex}");
            if (ReadAnswer is { } answer)
                return (answer, null);
            return States.TryGetValue(objectIndex, out var state) ? (new LinkOutcome(LinkStatus.Done), state) : (new LinkOutcome(LinkStatus.Nothing), null);
        }

        public LinkOutcome Apply(int objectIndex, string state)
        {
            Add($"glamourer apply {objectIndex} {state}");
            Applying?.Invoke(objectIndex);
            if (ApplyAnswer.Status == LinkStatus.Done)
                States[objectIndex] = state;
            return ApplyAnswer;
        }

        public LinkOutcome Forget(string name)
        {
            Add($"glamourer forget {name}");
            return ForgetAnswer;
        }

        // Presets: PresetScenarios.
        public LinkOutcome ApplyDesign(int objectIndex, Guid design)
        {
            Add($"glamourer design {objectIndex}");
            return ApplyAnswer;
        }

        private void Add(string call)
        {
            Calls.Add(call);
            order.Add(call);
        }
    }

    /// <summary>Customize+: an active profile per object (none means nothing to copy); temporary profiles labelled t1, t2...</summary>
    private sealed class FakeProfiles(List<string> order) : ISpawnProfiles
    {
        public readonly List<string> Calls = [];
        public readonly Dictionary<int, string> Active = [];
        public readonly List<Guid> Made = [];
        public bool Available { get; set; } = true;
        public LinkOutcome? ApplyAnswer;
        public LinkOutcome RemoveAnswer = new(LinkStatus.Done);
        public LinkOutcome ClearAnswer = new(LinkStatus.Nothing);

        public (LinkOutcome Outcome, string? Profile) Read(int objectIndex)
        {
            Add($"profile read {objectIndex}");
            return Active.TryGetValue(objectIndex, out var profile) ? (new LinkOutcome(LinkStatus.Done), profile) : (new LinkOutcome(LinkStatus.Nothing), null);
        }

        public (LinkOutcome Outcome, Guid? Temporary) Apply(int objectIndex, string profile)
        {
            Add($"profile apply {objectIndex} {profile}");
            if (ApplyAnswer is { } answer)
                return (answer, null);
            Made.Add(Guid.NewGuid());
            return (new LinkOutcome(LinkStatus.Done), Made[^1]);
        }

        public LinkOutcome Remove(Guid temporary)
        {
            Add($"profile remove t{Made.IndexOf(temporary) + 1}");
            return RemoveAnswer;
        }

        public LinkOutcome Clear(int objectIndex)
        {
            Add($"profile clear {objectIndex}");
            return ClearAnswer;
        }

        // Presets: PresetScenarios; the Appearance tab's pick (P7.8) reads ById when set.
        public string? ById;

        public (LinkOutcome Outcome, string? Profile) ReadProfile(Guid profile)
        {
            Add("profile read by id");
            return ById is { } json ? (new LinkOutcome(LinkStatus.Done), json) : (new LinkOutcome(LinkStatus.Missing), null);
        }

        private void Add(string call)
        {
            Calls.Add(call);
            order.Add(call);
        }
    }

    // Every call any fake took, in order, the assignments made, kept in memory, and the fake Glamourer and Customize+ of the last Make.
    private static List<string> order = [];
    private static SpawnAssignments store = new(null);
    private static FakeLooks looks = new([]);
    private static FakeProfiles profiles = new([]);

    private static (ActorSpawns Spawns, FakeGame Game, FakeCollections Collections, List<string> Warnings) Make()
    {
        order = [];
        var game = new FakeGame(order);
        var collections = new FakeCollections(order);
        // The player's copy has the user's own collection.
        collections.Assigned[201] = new CollectionInfo(false, Users, "Users");
        var warnings = new List<string>();
        store = new SpawnAssignments(null);
        looks = new FakeLooks(order);
        profiles = new FakeProfiles(order);
        return (new ActorSpawns(game, collections, looks, profiles, store, warnings.Add), game, collections, warnings);
    }

    /// <summary>
    /// A game whose source has a look to copy: Glamourer has the player's state on 201, Customize+ the player's profile on object 0, which
    /// Penumbra gives 201 the identity of (Customize+ answers none for 201 itself, measured 2026-11-21).
    /// </summary>
    private static (ActorSpawns Spawns, FakeGame Game, FakeCollections Collections, List<string> Warnings) MakeLooked()
    {
        var made = Make();
        looks.States[201] = "G201";
        profiles.Active[0] = "P0";
        made.Collections.Parents[201] = 0;
        return made;
    }

    // Past the draw, the apply and the wait for its redraw.
    private static void Settle(ActorSpawns spawns)
    {
        for (var i = 0; i < 8 + ActorSpawns.RedrawFrames; i++)
            spawns.Step();
    }

    static void Names()
    {
        Assertions.Check(ActorSpawns.Name(1) == "Pose One" && ActorSpawns.Name(19) == "Pose Nineteen" && ActorSpawns.Name(20) == "Pose Twenty" &&
                         ActorSpawns.Name(21) == "Pose Twentyone" && ActorSpawns.Name(99) == "Pose Ninetynine", "spawn names: Pose One to Pose Ninetynine, one word after Pose");
        var (spawns, game, _, _) = Make();
        game.Taken.Add("Pose One");
        var (first, _) = spawns.Clone(201, false, true);
        var (second, _) = spawns.Clone(201, false, true);
        Assertions.Check(first?.Name == "Pose Two" && second?.Name == "Pose Three", "spawn names: a name the player or a tracked actor has is skipped, and ours are never shared");
    }

    static void StepsWithCollection()
    {
        var (spawns, game, collections, _) = Make();
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(problem == null && spawned is { Stage: SpawnStage.Waiting, Collection: "Users", Actor.ObjectIndex: 202 },
            "steps: a clone of 201 lands at 202 waiting, with the source's collection");
        Assertions.Check(collections.Calls.SequenceEqual(["assign 202 Users create=True delete=True"]), "steps: the source's collection is assigned to the new index");
        spawns.Step();
        spawns.Step();
        Assertions.Check(!game.Calls.Contains("draw 202"), "steps: two frames pass without a draw while Penumbra builds the collection");
        spawns.Step();
        Assertions.Check(game.Calls.Contains("draw 202") && spawns.Views[0].Stage == SpawnStage.Drawing, "steps: the third frame draws it");
        spawns.Step();
        Assertions.Check(spawns.Views[0].Stage == SpawnStage.Ready && !game.Calls.Contains("clear offset 202"), "steps: drawn, it is Ready, the offset not cleared yet");
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call == "clear offset 202") == 1 && spawns.Views[0].Settled, "steps: the frame after Ready clears the Simple Heels offset");
        spawns.Step();
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call == "clear offset 202") == 1, "steps: the offset is cleared once only");
    }

    static void StepsWithoutAssignment()
    {
        var (spawns, game, collections, _) = Make();
        collections.Available = false;
        spawns.Clone(201, false, true);
        spawns.Step();
        Assertions.Check(game.Calls.Contains("draw 202"), "steps: with no collection assigned the first frame draws it");
    }

    static void DrawTimeout()
    {
        var (spawns, game, collections, _) = Make();
        collections.Available = false;
        game.ReadyAtOnce = false;
        spawns.Clone(201, false, true);
        for (var i = 0; i < ActorSpawns.DrawFrames; i++)
            spawns.Step();
        Assertions.Check(!game.Calls.Contains("draw 202"), "draw timeout: not drawn while the game isn't ready");
        spawns.Step();
        Assertions.Check(game.Calls.Contains("draw 202") && spawns.Views[0].Notes.Any(note => note.Contains("shown anyway")),
            "draw timeout: drawn anyway after the wait, with a note");
    }

    static void CompanionFlags()
    {
        var (spawns, game, _, _) = Make();
        game.Sources[201] = new SpawnSource("Player One", true);
        spawns.Clone(201, false, true);
        spawns.Clone(201, true, false);
        game.Sources[201] = new SpawnSource("Player One", false);
        spawns.Clone(201, true, true);
        Assertions.Check(game.Calls.Contains("spawn 201 Pose One reserve=False companion=False position=True") &&
                         game.Calls.Contains("spawn 201 Pose Two reserve=True companion=True position=False") &&
                         game.Calls.Contains("spawn 201 Pose Three reserve=True companion=False position=True"),
            "companion: copied only into a reserved slot from a source that has one out" + Detail(game.Calls));
        game.CompanionReady = false;
        for (var i = 0; i < 10; i++)
            spawns.Step();
        Assertions.Check(game.Calls.Contains("companion 203") && !game.Calls.Contains("companion 202") && !game.Calls.Contains("companion 204") &&
                         !spawns.Views.Single(view => view.Actor.ObjectIndex == 203).Settled,
            "companion: only the spawn with a companion copied waits to draw it");
        game.CompanionReady = true;
        spawns.Step();
        Assertions.Check(spawns.Views.All(view => view.Settled), "companion: drawn, the spawn settles");
    }

    static void OursOnlyDelete()
    {
        var (spawns, game, collections, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Clone(201, false, true);
        var refused = spawns.Delete(240);
        Assertions.Check(refused != null && !game.Calls.Any(call => call.StartsWith("delete")), "ours only: another tool's actor is refused and never touched");
        Assertions.Check(spawns.Delete(201) != null && spawns.Count == 2, "ours only: the player's copy is refused");
        Assertions.Check(spawns.Delete(202) == null && spawns.Count == 1 && game.Calls.Contains("delete 202") && !spawns.Owns(202), "ours only: our spawn is deleted");
        Assertions.Check(spawns.Delete(202) != null, "ours only: a spawn deleted already is no longer ours");
        Assertions.Check(spawns.DeleteAll() == 1 && spawns.Count == 0 && game.Calls.Count(call => call.StartsWith("delete")) == 2 && !game.Calls.Contains("delete 240"),
            "ours only: delete all deletes the rest of ours and nothing else");
        var unassign = order.IndexOf("assign 203 none create=False delete=True");
        Assertions.Check(unassign >= 0 && order.IndexOf("delete 203") == unassign + 1,
            "ours only: each delete takes the collection assignment back first" + Detail(order));
    }

    static void GPoseEndCleanup()
    {
        var (spawns, game, _, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Clone(240, false, true);
        spawns.Step();
        // PoseSession.OnGPoseChanged(false): our spawns go, newest first.
        game.InGPose = false;
        Assertions.Check(spawns.DeleteAll() == 2 && spawns.Count == 0, "GPose end: every spawn of ours is deleted");
        var deletes = game.Calls.Where(call => call.StartsWith("delete")).ToArray();
        Assertions.Check(deletes.SequenceEqual(["delete 203", "delete 202"]), "GPose end: newest first, and only ours" + Detail(deletes));
        Assertions.Check(spawns.Clone(201, false, true).Problem == ActorSpawns.NotInGPose, "GPose end: no spawn outside GPose");
    }

    static void StaleSlotRefused()
    {
        var (spawns, game, collections, warnings) = Make();
        var (spawned, _) = spawns.Clone(201, false, true);
        var actor = spawned!.Actor;
        // Another tool deleted it and something else holds the slot now, at another address.
        game.Slots[actor.Slot] = 0x9990;
        collections.Calls.Clear();
        Assertions.Check(spawns.Delete(actor.ObjectIndex) == null && spawns.Count == 0, "stale slot: the spawn is forgotten");
        Assertions.Check(!game.Calls.Contains("delete 202") && collections.Calls.Count == 0 && game.Slots[actor.Slot] == 0x9990,
            "stale slot: no delete and no Penumbra call reach the slot's new object" + Detail(collections.Calls));
        Assertions.Check(warnings.Any(warning => warning.Contains("keeps its collection assignment")), "stale slot: the assignment left in Penumbra is reported");

        var (spawnsTwo, gameB, collectionsB, _) = Make();
        spawnsTwo.Clone(201, false, true);
        gameB.Slots.Remove(2);
        spawnsTwo.Step();
        Assertions.Check(spawnsTwo.Count == 0 && !gameB.Calls.Any(call => call.StartsWith("draw") || call.StartsWith("delete")) && collectionsB.Calls.Count == 1,
            "stale slot: a step forgets a spawn whose slot went, with no call");
    }

    static void TrackerDropsOurs()
    {
        var (spawns, game, collections, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Step();
        // Another tool deleted ours and made its own in the same slot at the same address; the tracker dropped ours.
        spawns.ActorGone(202);
        Assertions.Check(spawns.Count == 0, "tracker: an actor of ours the tracker dropped is forgotten, even when its slot holds the same address again");
        Assertions.Check(spawns.DeleteAll() == 0 && !game.Calls.Any(call => call.StartsWith("delete")) && collections.Calls.Count == 1,
            "tracker: the actor now in its slot is never deleted or unassigned");

        var (fresh, gameTwo, collectionsTwo, _) = Make();
        // Without Penumbra each spawn draws on its first step.
        collectionsTwo.Available = false;
        fresh.Clone(201, false, true);
        fresh.Step();
        fresh.Delete(202);
        // A new spawn takes the slot before the tracker's next tick drops the one deleted.
        fresh.Clone(201, false, true);
        fresh.ActorGone(202);
        Assertions.Check(fresh.Count == 1 && fresh.Owns(202), "tracker: a removal for the slot's old actor leaves a spawn made since the last step alone");
        fresh.Step();
        Assertions.Check(gameTwo.Calls.Count(call => call == "draw 202") == 2, "tracker: the new spawn goes on to its draw");
    }

    static void CollectionPutBack()
    {
        var (spawns, _, collections, _) = Make();
        // The user has an assignment for the spawn's name already.
        collections.Assigned[202] = new CollectionInfo(true, Old, "Old");
        spawns.Clone(201, false, true);
        spawns.Delete(202);
        Assertions.Check(collections.Calls.SequenceEqual(["assign 202 Users create=True delete=True", "assign 202 Old create=False delete=False"]) &&
                         collections.Assigned[202].Id == Old,
            "collection: the user's own assignment is put back as it was" + Detail(collections.Calls));
    }

    static void CollectionNoneBefore()
    {
        var (spawns, _, collections, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Last() == "assign 202 none create=False delete=True" && !collections.Assigned.ContainsKey(202),
            "collection: an assignment the spawn made is removed");
    }

    static void CollectionAlreadySame()
    {
        var (spawns, game, collections, _) = Make();
        collections.Assigned.Remove(201);
        var (spawned, _) = spawns.Clone(201, false, true);
        spawns.Step();
        Assertions.Check(collections.Calls.Count == 0 && spawned?.Collection == "Default" && game.Calls.Contains("draw 202"),
            "collection: a spawn that has the source's collection already isn't assigned and draws at once");
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Count == 0, "collection: nothing to put back");
    }

    static void CollectionRefused()
    {
        var (spawns, game, collections, warnings) = Make();
        collections.Refuse = new AssignOutcome(AssignStatus.Failed, 7);
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(problem == null && spawned!.Notes.Any(note => note.Contains("error 7")) && warnings.Count == 1,
            "collection: Penumbra's refusal is reported and the spawn stays");
        spawns.Step();
        Assertions.Check(game.Calls.Contains("draw 202"), "collection: not assigned, it draws without the wait");
        collections.Calls.Clear();
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Count == 0, "collection: nothing assigned, nothing taken back");
    }

    static void ParentNotSelf()
    {
        var (spawns, _, collections, _) = Make();
        collections.Parents[202] = 201;
        var (spawned, _) = spawns.Clone(201, false, true);
        Assertions.Check(collections.Calls.Count == 0 && spawned!.Notes.Any(note => note.Contains("links the actor to another actor")),
            "parent: a spawn Penumbra ties to another object gets no assignment, which would land on that object's");
        collections.Parents[203] = int.MinValue;
        var (unknown, _) = spawns.Clone(201, false, true);
        Assertions.Check(collections.Calls.Count == 0 && unknown!.Notes.Any(note => note.Contains("couldn't identify")), "parent: an unknown parent gets none either");
        collections.Parents[204] = -1;
        spawns.Clone(201, false, true);
        Assertions.Check(collections.Calls.SequenceEqual(["assign 204 Users create=True delete=True"]), "parent: no parent (-1) is the spawn's own identity");
    }

    static void NoPenumbra()
    {
        var (spawns, game, collections, _) = Make();
        collections.Available = false;
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(problem == null && spawned!.Notes.Contains(ActorSpawns.DefaultLook) && spawned.Collection == null,
            "no Penumbra: it spawns and says it has the default look");
        spawns.Step();
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Count == 0 && game.Calls.Contains("draw 202") && game.Calls.Contains("delete 202"),
            "no Penumbra: no collection call at spawn or delete");
    }

    static void GuardMissing()
    {
        var (spawns, game, _, _) = Make();
        game.GuardProblem = "signature not found";
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(spawned == null && problem!.Contains("a safety check didn't load") && game.Calls.Count == 0,
            "guard: without the HeightScaleUpdate hook no spawn is made, and why is said");
    }

    static void RefusedOutsideGPose()
    {
        var (spawns, game, _, _) = Make();
        game.InGPose = false;
        Assertions.Check(spawns.Clone(201, false, true).Problem == ActorSpawns.NotInGPose && game.Calls.Count == 0, "GPose: no spawn outside it");
        game.InGPose = true;
        Assertions.Check(spawns.Clone(205, false, true).Problem is { } why && why.Contains("isn't loaded in GPose") && game.Calls.Count == 0, "source: an untracked index is refused");
    }

    static void MarksForget()
    {
        var marks = new AutoSaveMarks();
        var edit = new BoneEdit(new BoneKey(202, SkeletonSlot.Body, 0, "j_kubi"), BoneOffset.Identity);
        marks.Saved(202, [edit], null);
        Assertions.Check(!marks.Due(202, [edit], null), "autosave marks: a saved actor isn't due again");
        marks.Forget(202);
        Assertions.Check(marks.Due(202, [edit], null), "autosave marks: an actor that went is forgotten, so the next at its index is saved");
    }

    static void GuardHeldWhileLive()
    {
        var (spawns, game, _, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Clone(201, false, true);
        Assertions.Check(game.Live, "guard: held while a spawn of ours lives");
        spawns.Step();
        spawns.ActorGone(202);
        Assertions.Check(game.Live, "guard: still held while one is left");
        spawns.Delete(203);
        Assertions.Check(!game.Live, "guard: let go once the last one is gone");
    }

    static void StepSweepsOutsideGPose()
    {
        var (spawns, game, _, _) = Make();
        spawns.Clone(201, false, true);
        spawns.Clone(201, false, true);
        // GPose ended and the session's delete didn't run (a throw before it): the next step deletes them.
        game.InGPose = false;
        spawns.Step();
        Assertions.Check(spawns.Count == 0 && game.Calls.Contains("delete 202") && game.Calls.Contains("delete 203") && !game.Live,
            "sweep: a step outside GPose deletes every spawn left and lets the guard go");
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call.StartsWith("delete")) == 2, "sweep: nothing more to do after");
    }

    static void SameSlotSameAddress()
    {
        var (spawns, game, collections, _) = Make();
        collections.Available = false;
        var (first, _) = spawns.Clone(201, false, true);
        spawns.Step();
        spawns.Delete(202);
        var (second, _) = spawns.Clone(201, false, true);
        Assertions.Check(first!.Actor == second!.Actor && second.Actor.Address == FakeGame.AddressOf(2),
            "same address: the respawn takes the same slot at the same address");
        // The tracker's tick drops the deleted one: the respawn made since the last step stays ours.
        spawns.ActorGone(202);
        spawns.Step();
        Assertions.Check(spawns.Owns(202) && game.Calls.Count(call => call == "draw 202") == 2, "same address: the respawn is kept and drawn");
        // Another tool deletes it and makes its own there, same address: Exists can't tell, the tracker's removal does.
        spawns.Step();
        spawns.ActorGone(202);
        Assertions.Check(!spawns.Owns(202) && spawns.DeleteAll() == 0 && game.Calls.Count(call => call == "delete 202") == 1,
            "same address: the other tool's actor at our old address is never deleted");
    }

    static void LeftoverTakenOver()
    {
        var (spawns, _, collections, _) = Make();
        // An earlier "Pose One" left the player's collection on the name, over the user's Old.
        store.Own("Pose One", Users, Old);
        collections.Assigned[202] = new CollectionInfo(true, Users, "Users");
        var (spawned, _) = spawns.Clone(201, false, true);
        Assertions.Check(spawned is { Name: "Pose One", Collection: "Users" } && collections.Calls.Count == 0 && spawned.Notes.Any(note => note.Contains("Reused the collection assignment")),
            "leftover: the respawn of the name takes the assignment over, already the source's, with no call");
        spawns.Delete(202);
        Assertions.Check(collections.Calls.SequenceEqual(["assign 202 Old create=False delete=False"]) && store.Owned("Pose One") == null,
            "leftover: its delete puts back what the name had before ours and forgets the name" + Detail(collections.Calls));

        var (again, _, collectionsTwo, _) = Make();
        store.Own("Pose One", Old, null);
        collectionsTwo.Assigned[202] = new CollectionInfo(true, Old, "Old");
        again.Clone(201, false, true);
        Assertions.Check(collectionsTwo.Calls.SequenceEqual(["assign 202 Users create=True delete=True"]) && store.Owned("Pose One") == (Users, null),
            "leftover: taken over with another collection, the new one is set and still recorded as ours with nothing before it");
        again.Delete(202);
        Assertions.Check(collectionsTwo.Calls.Last() == "assign 202 none create=False delete=True" && !collectionsTwo.Assigned.ContainsKey(202) && store.Names.Count == 0,
            "leftover: its delete removes it");
    }

    static void LeftoverNameFirst()
    {
        var (spawns, _, _, _) = Make();
        store.Own("Pose Seven", Users, null);
        var (spawned, _) = spawns.Clone(201, false, true);
        Assertions.Check(spawned?.Name == "Pose Seven", "leftover: a name left behind is the next spawn's, so it gets cleared");
        Assertions.Check(store.Owned("Pose Seven") == (Users, null), "leftover: gone from Penumbra already, the name is assigned afresh and recorded");
    }

    static void LeftoverUserChanged()
    {
        var (spawns, _, collections, _) = Make();
        store.Own("Pose One", Users, null);
        // The user set the name to Old since.
        collections.Assigned[202] = new CollectionInfo(true, Old, "Old");
        spawns.Clone(201, false, true);
        Assertions.Check(store.Owned("Pose One") == (Users, Old), "user changed: the assignment is the user's again, kept as the one to put back");
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Last() == "assign 202 Old create=False delete=False" && collections.Assigned[202].Id == Old && store.Names.Count == 0,
            "user changed: the user's assignment is left as they set it");
    }

    static void LeftoverKept()
    {
        var (spawns, game, collections, warnings) = Make();
        spawns.Clone(201, false, true);
        collections.Available = false;
        spawns.Delete(202);
        Assertions.Check(store.Owned("Pose One") == (Users, null) && game.Calls.Contains("delete 202") && collections.Calls.Count == 1 &&
                         warnings.Any(warning => warning.Contains("takes it over")),
            "kept: Penumbra away at the delete, the actor goes and the assignment stays recorded as ours");

        var (parented, _, collectionsTwo, _) = Make();
        parented.Clone(201, false, true);
        collectionsTwo.Parents[202] = 201;
        parented.Delete(202);
        Assertions.Check(collectionsTwo.Calls.Count == 1 && store.Owned("Pose One") != null,
            "kept: tied to another object at the delete, no restore lands on that object's identity; the name stays ours");

        var (refused, _, collectionsThree, _) = Make();
        refused.Clone(201, false, true);
        collectionsThree.Refuse = new AssignOutcome(AssignStatus.Failed, 3);
        refused.Delete(202);
        Assertions.Check(store.Owned("Pose One") != null, "kept: a restore Penumbra refuses keeps the name ours");

        var (lost, gameFour, _, _) = Make();
        lost.Clone(201, false, true);
        lost.Step();
        gameFour.Slots.Remove(2);
        lost.Step();
        Assertions.Check(lost.Count == 0 && store.Owned("Pose One") != null, "kept: a spawn gone by itself leaves its name ours for the next spawn");
    }

    static void AssignmentsFile()
    {
        var folder = Path.Combine(Path.GetTempPath(), "ip-spawn-assignments-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var warnings = new List<string>();
            var file = Path.Combine(folder, SpawnAssignments.FileName);
            var saved = new SpawnAssignments(folder, warnings.Add);
            saved.Own("Pose One", Users, Old);
            saved.Own("Pose Two", Default, null);
            var read = new SpawnAssignments(folder, warnings.Add);
            Assertions.Check(read.Owned("pose one") == (Users, Old) && read.Owned("Pose Two") == (Default, null) && read.Names.Count == 2 && warnings.Count == 0,
                "file: the assignments are read back by a new store, case ignored");
            read.Forget("Pose One");
            Assertions.Check(new SpawnAssignments(folder).Names.SequenceEqual(["Pose Two"]), "file: a forgotten name is gone after a reload");
            Assertions.Check(Directory.GetFiles(folder).SequenceEqual([file]), "file: written atomically, no temporary file left");
            File.WriteAllText(file, "not json");
            var broken = new SpawnAssignments(folder, warnings.Add);
            Assertions.Check(broken.Names.Count == 0 && warnings.Count == 1 && File.ReadAllText(file + ".bak") == "not json",
                "file: one that isn't JSON loads empty, warns and is kept as .bak");
        }
        finally { Directory.Delete(folder, true); }
    }

    static void LocksAndMirrorsForget()
    {
        var locks = new BoneLocks();
        var mirrors = new MirrorModes();
        var gone = new BoneKey(202, SkeletonSlot.Body, 0, "j_kubi");
        var kept = new BoneKey(201, SkeletonSlot.Body, 0, "j_kubi");
        locks.Set(gone, true);
        locks.Set(kept, true);
        mirrors.Set(gone, MirrorMode.Mirror);
        mirrors.Set(kept, MirrorMode.Copy);
        var version = locks.Version;
        locks.ForgetActor(202);
        mirrors.ForgetActor(202);
        Assertions.Check(!locks.IsLocked(gone) && locks.IsLocked(kept) && locks.Version > version, "forget: an actor that went loses its locks, the others keep theirs");
        Assertions.Check(mirrors.Get(gone) == MirrorMode.None && mirrors.Get(kept) == MirrorMode.Copy, "forget: and its mirror modes");
    }

    static void LookAppliedAfterReady()
    {
        var (spawns, game, _, warnings) = MakeLooked();
        var (spawned, _) = spawns.Clone(201, false, true);
        Assertions.Check(order.SequenceEqual(["spawn 201 Pose One reserve=False companion=False position=True", "assign 202 Users create=True delete=True",
                "glamourer forget Pose One", "glamourer read 201", "profile clear 202", "profile read 0"]),
            "look: the spawn clears what its name holds, then reads the source's state and the profile of the object it takes its identity from" + Detail(order));
        Assertions.Check(spawned is { Glamourer: false, CustomizePlus: false }, "look: nothing applied before the draw");
        for (var i = 0; i < 3; i++)
            spawns.Step();
        Assertions.Check(!order.Any(call => call.Contains("apply")) && game.Calls.Contains("draw 202"), "look: drawn, the look waits for its draw object");
        spawns.Step();
        var draw = order.IndexOf("draw 202");
        var state = order.IndexOf("glamourer apply 202 G201");
        var profile = order.IndexOf("profile apply 202 P0");
        Assertions.Check(draw >= 0 && state > draw && profile == state + 1 && spawns.Views[0] is { Stage: SpawnStage.Ready, Glamourer: true, CustomizePlus: true },
            "look: once drawn it is Ready with the state, then the profile, applied" + Detail(order));
        Assertions.Check(!game.Calls.Contains("clear offset 202"), "look: the offset isn't cleared in the apply's step");
        for (var i = 0; i < ActorSpawns.RedrawFrames; i++)
            spawns.Step();
        Assertions.Check(!game.Calls.Contains("clear offset 202") && !spawns.Views[0].Settled,
            "look: with the draw object from before the apply, the clear waits for a redraw that may start late");
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call == "clear offset 202") == 1 && spawns.Views[0].Settled && order.Last() == "clear offset 202",
            "look: no redraw came, so the offset is cleared after the wait and it settles" + Detail(order));
        Settle(spawns);
        Assertions.Check(order.Count(call => call.Contains("apply")) == 2 && warnings.Count == 0 && spawns.Views[0].Notes.Count == 0,
            "look: applied once, with no note");

        var (unparented, _, collections, _) = MakeLooked();
        collections.Available = false;
        unparented.Clone(201, false, true);
        Assertions.Check(profiles.Calls.SequenceEqual(["profile clear 202", "profile read 0"]),
            "look: without Penumbra's answer the player's copy still takes the player's profile" + Detail(profiles.Calls));
    }

    static void LookUndoneInReverse()
    {
        string[] undo = ["profile remove t1", "glamourer forget Pose One", "assign 202 none create=False delete=True", "delete 202"];
        foreach (var (path, delete) in new (string, Action<ActorSpawns, FakeGame>)[]
                 {
                     ("delete", (spawns, _) => spawns.Delete(202)),
                     // Also GPose's end (PoseSession.OnGPoseChanged(false)) and the unload or hot reload (PoseSession.Dispose): both call this
                     // DeleteAll, which doesn't look at GPose, so neither has a case of its own.
                     ("delete all", (spawns, _) => spawns.DeleteAll()),
                     // Out of GPose, the step's own sweep when that delete didn't run.
                     ("sweep", (spawns, game) => { game.InGPose = false; spawns.Step(); }),
                 })
        {
            var (spawns, game, _, warnings) = MakeLooked();
            spawns.Clone(201, false, true);
            Settle(spawns);
            var before = order.Count;
            delete(spawns, game);
            var calls = order.Skip(before).ToArray();
            Assertions.Check(calls.SequenceEqual(undo) && spawns.Count == 0 && warnings.Count == 0,
                $"undo, {path}: the temporary profile, the Glamourer state, the collection assignment, then the actor" + Detail(calls));
        }
    }

    static void LookPluginsMissing()
    {
        var (spawns, game, _, warnings) = MakeLooked();
        looks.Available = false;
        profiles.Available = false;
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(problem == null && spawned!.Notes.SequenceEqual([ActorSpawns.NoGlamourer, ActorSpawns.NoCustomizePlus]),
            "missing: without Glamourer or Customize+ it still spawns, with a note saying what it lacks");
        Settle(spawns);
        spawns.Delete(202);
        Assertions.Check(looks.Calls.Count == 0 && profiles.Calls.Count == 0 && game.Calls.Contains("draw 202") && game.Calls.Contains("delete 202") &&
                         spawns.Views.Count == 0 && warnings.Count == 2,
            "missing: no call to either at the spawn, the steps or the delete" + Detail(order));

        var (only, _, _, _) = MakeLooked();
        profiles.Available = false;
        only.Clone(201, false, true);
        Settle(only);
        Assertions.Check(only.Views[0] is { Glamourer: true, CustomizePlus: false } view && view.Notes.SequenceEqual([ActorSpawns.NoCustomizePlus]),
            "missing: Glamourer's part still applies without Customize+");
    }

    static void LookNothingToCopy()
    {
        var (spawns, _, _, warnings) = Make();
        spawns.Clone(201, false, true);
        Settle(spawns);
        Assertions.Check(spawns.Views[0] is { Settled: true, Glamourer: false, CustomizePlus: false, Notes.Count: 0 } && warnings.Count == 0,
            "nothing: a source with no state or profile spawns with no note");
        spawns.Delete(202);
        Assertions.Check(looks.Calls.SequenceEqual(["glamourer forget Pose One", "glamourer read 201"]) &&
                         profiles.Calls.SequenceEqual(["profile clear 202", "profile read 201"]),
            "nothing: nothing applied and nothing undone, only the name cleared and the source read" + Detail(order));
    }

    static void LookRedraw()
    {
        var (spawns, game, _, _) = MakeLooked();
        var address = FakeGame.AddressOf(2);
        // A body-changing state: Glamourer redraws the actor, which has no draw object for a while.
        looks.Applying = _ => game.Drawn.Remove(address);
        spawns.Clone(201, false, true);
        for (var i = 0; i < 4; i++)
            spawns.Step();
        Assertions.Check(order.Contains("glamourer apply 202 G201") && !game.IsDrawn(spawns.Views[0].Actor), "redraw: the apply starts a redraw");
        for (var i = 0; i < 5; i++)
            spawns.Step();
        Assertions.Check(!game.Calls.Contains("clear offset 202") && spawns.Views[0] is { Stage: SpawnStage.Ready, Settled: false, CustomizePlus: true },
            "redraw: while it has no draw object the offset clear waits and it isn't settled");
        game.Drawn.Add(address);
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call == "clear offset 202") == 1 && spawns.Views[0].Settled && game.Calls.Count(call => call == "draw 202") == 1,
            "redraw: drawn again, the offset is cleared once and it settles; Instant Pose doesn't draw it again itself");

        var (stuck, gameTwo, _, _) = MakeLooked();
        looks.Applying = _ => gameTwo.Drawn.Remove(FakeGame.AddressOf(2));
        stuck.Clone(201, false, true);
        for (var i = 0; i < 4 + ActorSpawns.DrawFrames; i++)
            stuck.Step();
        Assertions.Check(!gameTwo.Calls.Contains("clear offset 202"), "redraw: not cleared while the wait lasts");
        stuck.Step();
        Assertions.Check(gameTwo.Calls.Contains("clear offset 202") && stuck.Views[0].Settled && stuck.Views[0].Notes.Any(note => note.Contains("clear its height offset")),
            "redraw: never drawn again, the offset is cleared after the wait, with a note");
    }

    static void LookActorGone()
    {
        var (spawns, _, _, warnings) = MakeLooked();
        spawns.Clone(201, false, true);
        Settle(spawns);
        var before = order.Count;
        spawns.ActorGone(202);
        Assertions.Check(spawns.Count == 0 && order.Skip(before).SequenceEqual(["profile remove t1", "glamourer forget Pose One"]),
            "gone: an actor the tracker dropped is forgotten, its profile removed by id and its state by name, with no Penumbra or game call" +
            Detail(order.Skip(before)));
        Assertions.Check(warnings.Count == 1 && warnings[0].Contains("Penumbra keeps its collection assignment"), "gone: the assignment left on its name is reported");
        before = order.Count;
        // Its slot still holds an actor, so the respawn lands at 203 under the same name.
        spawns.Clone(201, false, true);
        var calls = order.Skip(before).ToArray();
        Assertions.Check(calls.Contains("glamourer forget Pose One") && calls.Contains("profile clear 203") &&
                         Array.IndexOf(calls, "glamourer forget Pose One") < Array.IndexOf(calls, "glamourer read 201"),
            "gone: the next spawn of the name clears what Glamourer and Customize+ kept for it before reading" + Detail(calls));
    }

    static void LookCloneOfOurs()
    {
        var (spawns, game, _, _) = MakeLooked();
        spawns.Clone(201, false, true);
        Settle(spawns);
        game.Sources[202] = new SpawnSource("Pose One", false);
        spawns.Clone(202, false, true);
        Settle(spawns);
        Assertions.Check(order.Contains("glamourer read 202") && !order.Contains("profile read 202") && order.Contains("profile apply 203 P0") &&
                         order.Contains("glamourer apply 203 G201") && spawns.Views[1] is { Glamourer: true, CustomizePlus: true },
            "clone of ours: Glamourer's state is read from it, the profile it wears comes from the spawn, as Customize+ returns no temporary profile" +
            Detail(order));
        spawns.DeleteAll();
        Assertions.Check(order.IndexOf("profile remove t2") < order.IndexOf("delete 203") && order.IndexOf("delete 203") < order.IndexOf("profile remove t1"),
            "clone of ours: delete all undoes the newest first" + Detail(order));
    }

    static void LookNotCopied()
    {
        var (spawns, _, _, _) = MakeLooked();
        var (spawned, _) = spawns.Clone(201, false, true, copyLook: false);
        Settle(spawns);
        spawns.Delete(202);
        Assertions.Check(looks.Calls.SequenceEqual(["glamourer forget Pose One"]) && profiles.Calls.SequenceEqual(["profile clear 202"]) && spawned!.Notes.Count == 0,
            "copy off: only the name is cleared, nothing read, applied or undone" + Detail(order));

        var (missing, _, _, _) = Make();
        looks.Available = false;
        profiles.Available = false;
        Assertions.Check(missing.Clone(201, false, true, copyLook: false).Spawned!.Notes.Count == 0, "copy off: missing plugins need no note");
    }

    static void LookRefused()
    {
        var (spawns, _, _, _) = MakeLooked();
        looks.ReadAnswer = new LinkOutcome(LinkStatus.Locked, 6);
        var (spawned, _) = spawns.Clone(201, false, true);
        Assertions.Check(spawned!.Notes.Any(note => note.Contains("has locked the source's Glamourer state")), "refused: a source locked by another plugin is said");
        Settle(spawns);
        Assertions.Check(!looks.Calls.Any(call => call.StartsWith("glamourer apply")) && spawns.Views[0] is { Glamourer: false, CustomizePlus: true },
            "refused: no state to apply, the profile still is");

        var (failed, _, _, _) = MakeLooked();
        looks.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 7);
        profiles.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 2);
        failed.Clone(201, false, true);
        Settle(failed);
        var before = order.Count;
        failed.Delete(202);
        Assertions.Check(failed.Count == 0 && order.Skip(before).SequenceEqual(["assign 202 none create=False delete=True", "delete 202"]),
            "refused: an apply either plugin refused is noted and has nothing to undo" + Detail(order.Skip(before)));
    }

    static void LookParented()
    {
        var (spawns, game, collections, _) = MakeLooked();
        collections.Parents[202] = 201;
        var (spawned, _) = spawns.Clone(201, false, true);
        Settle(spawns);
        spawns.Delete(202);
        Assertions.Check(looks.Calls.Count == 0 && profiles.Calls.Count == 0 && game.Calls.Contains("delete 202") && spawns.Count == 0,
            "parented: a spawn Penumbra ties to another object makes no Glamourer or Customize+ call, at the spawn or the delete" + Detail(order));
        Assertions.Check(spawned!.Notes.Any(note => note.Contains("weren't copied")), "parented: the look not copied is said");

        var (off, _, offCollections, _) = MakeLooked();
        offCollections.Parents[202] = 201;
        var (plain, _) = off.Clone(201, false, true, copyLook: false);
        Assertions.Check(looks.Calls.Count == 0 && profiles.Calls.Count == 0 && !plain!.Notes.Any(note => note.Contains("weren't copied")),
            "parented: with the copy off it needs no note either");
    }

    static void LookRedrawLate()
    {
        var (spawns, game, _, warnings) = MakeLooked();
        var address = FakeGame.AddressOf(2);
        spawns.Clone(201, false, true);
        for (var i = 0; i < 4; i++)
            spawns.Step();
        Assertions.Check(order.Contains("glamourer apply 202 G201") && game.IsDrawn(spawns.Views[0].Actor), "late redraw: applied, the old draw object still there");
        spawns.Step();
        Assertions.Check(!game.Calls.Contains("clear offset 202"), "late redraw: the old draw object doesn't clear the offset");
        game.Drawn.Remove(address);
        spawns.Step();
        Assertions.Check(!game.Calls.Contains("clear offset 202"), "late redraw: the redraw starts a frame after the apply, and the clear waits");
        game.Generations[address] = 1;
        game.Drawn.Add(address);
        spawns.Step();
        Assertions.Check(game.Calls.Count(call => call == "clear offset 202") == 1 && spawns.Views[0] is { Settled: true, Notes.Count: 0 } && warnings.Count == 0,
            "late redraw: the new draw object clears the offset once, before the wait for a redraw ends, with no note");

        var (moved, movedGame, _, _) = MakeLooked();
        moved.Clone(201, false, true);
        for (var i = 0; i < 5; i++)
            moved.Step();
        Assertions.Check(!movedGame.Calls.Contains("clear offset 202"), "late redraw: not cleared on the old draw object");
        movedGame.Generations[address] = 1;
        moved.Step();
        Assertions.Check(movedGame.Calls.Count(call => call == "clear offset 202") == 1 && moved.Views[0].Settled,
            "late redraw: a draw object at another address with no gap between also clears it");
    }

    static void LookUndoFailed()
    {
        var (spawns, game, _, warnings) = MakeLooked();
        looks.ForgetAnswer = new LinkOutcome(LinkStatus.Failed, 5);
        profiles.ClearAnswer = new LinkOutcome(LinkStatus.Failed, 4);
        var (spawned, problem) = spawns.Clone(201, false, true);
        Assertions.Check(problem == null && warnings.Count == 2 &&
                         warnings.Any(warning => warning.Contains("Glamourer couldn't drop the state left on its name")) &&
                         warnings.Any(warning => warning.Contains("Customize+ couldn't remove the temporary profile left on its name")),
            "undo failed: a clear before the draw that fails is reported and the spawn goes on" + Detail(warnings));
        Settle(spawns);
        Assertions.Check(spawns.Views[0] is { Glamourer: true, CustomizePlus: true }, "undo failed: the look still applies");
        profiles.RemoveAnswer = new LinkOutcome(LinkStatus.Failed, 9);
        spawns.Delete(202);
        Assertions.Check(warnings.Count == 4 &&
                         warnings.Any(warning => warning.Contains("Customize+ couldn't remove its temporary profile")) &&
                         warnings.Any(warning => warning.Contains("Glamourer couldn't drop its state")),
            "undo failed: a profile removal or state drop that fails at the delete is reported" + Detail(warnings));
        Assertions.Check(spawns.Count == 0 && order.Skip(order.IndexOf("profile remove t1")).SequenceEqual(
                             ["profile remove t1", "glamourer forget Pose One", "assign 202 none create=False delete=True", "delete 202"]) &&
                         !game.Exists(spawned!.Actor),
            "undo failed: the collection is still put back and the actor deleted" + Detail(order));
    }

    /// <summary>A rig with no Penumbra (each spawn draws on its first step) and a settled spawn at 202 made with a companion slot.</summary>
    private static (ActorSpawns Spawns, FakeGame Game, List<string> Warnings) MakeSlotted()
    {
        var (spawns, game, collections, warnings) = Make();
        collections.Available = false;
        spawns.Clone(201, true, true);
        Settle(spawns);
        return (spawns, game, warnings);
    }

    private static SpawnView ViewAt(ActorSpawns spawns, int objectIndex) => spawns.Views.Single(view => view.Actor.ObjectIndex == objectIndex);

    private static string[] Setups(IEnumerable<string> calls) => [.. calls.Where(call => call.StartsWith("companion setup") || call.StartsWith("companion draw"))];

    static void CompanionRules()
    {
        Assertions.Check(ActorRules.CompanionRefusal(ActorKind.Ours, true) == null, "companion rules: a spawn of ours with a companion slot can have one");
        Assertions.Check(ActorRules.CompanionRefusal(ActorKind.Ours, false) == ActorRules.NoCompanionSlot &&
                         ActorRules.CompanionRefusal(ActorKind.Yours, true) == ActorRules.NotOursCompanion &&
                         ActorRules.CompanionRefusal(ActorKind.NotOurs, true) == ActorRules.NotOursCompanion &&
                         ActorRules.CompanionRefusal(ActorKind.OursCompanion, true) is { } itself && itself.Contains("This is a companion"),
            "companion rules: refused for a spawn without a slot, your copy, another tool's actor and a companion");

        var (spawns, game, collections, _) = Make();
        collections.Available = false;
        spawns.Clone(201, false, true);
        spawns.Clone(201, true, true);
        Assertions.Check(spawns.SetCompanion(203, CompanionKind.Mount, 5) == "The actor is still loading." && Setups(game.Calls).Length == 0,
            "companion rules: a spawn still being drawn is refused");
        Settle(spawns);
        Assertions.Check(spawns.SetCompanion(201, CompanionKind.Mount, 5) == ActorRules.NotOursCompanion &&
                         spawns.SetCompanion(240, CompanionKind.Mount, 5) == ActorRules.NotOursCompanion &&
                         spawns.SetCompanion(202, CompanionKind.Mount, 5) == ActorRules.NoCompanionSlot && Setups(game.Calls).Length == 0,
            "companion rules: the player's copy, another tool's actor and our spawn without a slot are refused with no game call" + Detail(game.Calls));
        game.InGPose = false;
        Assertions.Check(spawns.SetCompanion(203, CompanionKind.Mount, 5) is { } outside && outside.Contains("GPose") && Setups(game.Calls).Length == 0,
            "companion rules: none outside GPose");
        game.InGPose = true;
        Assertions.Check(spawns.SetCompanion(203, CompanionKind.Mount, 5) == null && Setups(game.Calls).SequenceEqual(["companion setup 203 Mount 5"]),
            "companion rules: our spawn with a slot gets the setup");
        Assertions.Check(ViewAt(spawns, 203).CompanionSlot && !ViewAt(spawns, 202).CompanionSlot, "companion rules: the list says which spawn has a slot");
    }

    static void CompanionSetupWaitDraw()
    {
        var (spawns, game, warnings) = MakeSlotted();
        // Without Penumbra the spawn has its default-look note already.
        var warned = warnings.Count;
        var noted = ViewAt(spawns, 202).Notes.Count;
        var before = order.Count;
        Assertions.Check(spawns.SetCompanion(202, CompanionKind.Mount, 5) == null && order.Skip(before).SequenceEqual(["companion setup 202 Mount 5"]),
            "setup: with nothing out, only the setup is called" + Detail(order.Skip(before)));
        Assertions.Check(ViewAt(spawns, 202) is { CompanionPending: { Kind: CompanionKind.Mount, Id: 5 }, Companions.Mount: 5, Settled: true },
            "setup: it waits to draw, shows what is out, and the spawn stays settled");
        spawns.Step();
        Assertions.Check(!game.Calls.Contains("companion draw 202"), "setup: not drawn in the first step, even when ready (Brio waits a frame)");
        game.ChildReady = false;
        for (var i = 0; i < 5; i++)
            spawns.Step();
        Assertions.Check(!game.Calls.Contains("companion draw 202") && ViewAt(spawns, 202).CompanionPending != null, "setup: not drawn while it isn't ready");
        game.ChildReady = true;
        spawns.Step();
        var setup = order.IndexOf("companion setup 202 Mount 5");
        var draw = order.IndexOf("companion draw 202");
        Assertions.Check(setup >= 0 && draw > setup && game.Calls.Count(call => call == "companion draw 202") == 1 && ViewAt(spawns, 202).CompanionPending == null,
            "setup: ready, it is drawn once, after the setup" + Detail(order));
        Settle(spawns);
        Assertions.Check(game.Calls.Count(call => call == "companion draw 202") == 1 && warnings.Count == warned && ViewAt(spawns, 202).Notes.Count == noted,
            "setup: drawn once only, with no note" + Detail(warnings));

        // The game drew it by itself: it isn't ready to draw again, and needs no draw.
        game.ChildReady = false;
        game.ChildDrawn = true;
        spawns.SetCompanion(202, CompanionKind.Ornament, 2);
        spawns.Step();
        spawns.Step();
        Assertions.Check(ViewAt(spawns, 202) is { CompanionPending: null, Companions.Ornament: 2 } && game.Calls.Count(call => call == "companion draw 202") == 1,
            "setup: one with its draw object already counts as drawn, with no draw call");
    }

    static void CompanionDestroyedBeforeDelete()
    {
        string[] undo = ["companion setup 202 Mount 0", "profile remove t1", "glamourer forget Pose One", "assign 202 none create=False delete=True", "delete 202"];
        foreach (var (path, delete) in new (string, Action<ActorSpawns, FakeGame>)[]
                 {
                     ("delete", (spawns, _) => spawns.Delete(202)),
                     // Also GPose's end and the unload: PoseSession calls this DeleteAll for both.
                     ("delete all", (spawns, _) => spawns.DeleteAll()),
                     ("sweep", (spawns, game) => { game.InGPose = false; spawns.Step(); }),
                 })
        {
            var (spawns, game, _, warnings) = MakeLooked();
            spawns.Clone(201, true, true);
            Settle(spawns);
            spawns.SetCompanion(202, CompanionKind.Mount, 5);
            spawns.Step();
            spawns.Step();
            var before = order.Count;
            delete(spawns, game);
            var calls = order.Skip(before).ToArray();
            Assertions.Check(calls.SequenceEqual(undo) && spawns.Count == 0 && warnings.Count == 0,
                $"destroy, {path}: the mount first, then the profile, the state, the collection and the actor" + Detail(calls));
            Assertions.Check(!game.Live && game.LiveOffAt > order.LastIndexOf("delete 202") && game.LiveOffAt > before,
                $"destroy, {path}: the guard is let go only after the destroy and the delete (at call {game.LiveOffAt})" + Detail(calls));
        }

        var (copied, copiedGame, copiedCollections, _) = Make();
        copiedCollections.Available = false;
        copiedGame.Sources[201] = new SpawnSource("Player One", true);
        copied.Clone(201, true, true);
        Settle(copied);
        Assertions.Check(ViewAt(copied, 202).Companions == new CompanionsOut(7, 0, 0), "destroy: a clone shows the minion it copied");
        var start = order.Count;
        copied.Delete(202);
        Assertions.Check(order.Skip(start).SequenceEqual(["companion setup 202 Companion 0", "delete 202"]),
            "destroy: a minion copied from the source is destroyed before the delete too" + Detail(order.Skip(start)));

        var (preset, presetGame, presetCollections, _) = Make();
        presetGame.Sources[201] = new SpawnSource("Player One", true);
        presetCollections.Parents[202] = 0;
        var (refused, why) = preset.SpawnPreset(new PartnerPreset(Guid.NewGuid(), "Test Partner", null, null, null), reserveCompanion: true);
        Assertions.Check(refused == null && why == ActorSpawns.TreatedAsYou &&
                         order.SequenceEqual(["spawn 201 Test Partner reserve=True companion=True position=False", "companion setup 202 Companion 0", "delete 202"]),
            "destroy: a preset spawn refused as you has its copied minion destroyed before its delete" + Detail(order));
    }

    static void CompanionSetupFailed()
    {
        var (thrown, thrownGame, warnings) = MakeSlotted();
        thrownGame.SetupThrows = true;
        var before = order.Count;
        var problem = thrown.SetCompanion(202, CompanionKind.Mount, 5);
        Assertions.Check(problem is { } broke && broke.Contains("setup broke") && warnings.Any(warning => warning.Contains("setup broke")) &&
                         order.Skip(before).SequenceEqual(["companion setup 202 Mount 5", "companion setup 202 Mount 0"]) &&
                         thrownGame.CompanionsOf(ViewAt(thrown, 202).Actor) == default && ViewAt(thrown, 202).CompanionPending == null,
            "failed: a setup that throws is said, and what it left is destroyed" + Detail(order.Skip(before)));

        var (unseen, unseenGame, _) = MakeSlotted();
        unseenGame.SetupTakes = false;
        unseen.SetCompanion(202, CompanionKind.Mount, 5);
        for (var i = 0; i < ActorSpawns.CompanionSetupFrames; i++)
            unseen.Step();
        Assertions.Check(ViewAt(unseen, 202).CompanionPending != null, "failed: the setup is waited for");
        before = order.Count;
        unseen.Step();
        Assertions.Check(ViewAt(unseen, 202) is { CompanionPending: null, Companions.Any: false } view && view.Notes.Any(note => note.Contains("Couldn't add its")) &&
                         Setups(order.Skip(before)).Length == 0,
            "failed: a setup the game never shows is given up with a note and nothing to destroy" + Detail(order.Skip(before)));

        var (unready, unreadyGame, _) = MakeSlotted();
        unreadyGame.ChildReady = false;
        unready.SetCompanion(202, CompanionKind.Ornament, 2);
        for (var i = 0; i < ActorSpawns.CompanionSetupFrames; i++)
            unready.Step();
        before = order.Count;
        unready.Step();
        Assertions.Check(Setups(order.Skip(before)).Length == 0 &&
                         ViewAt(unready, 202) is { CompanionPending: null, Companions.Ornament: 2 } shown && shown.Notes.Any(note => note.Contains("stays hidden")) &&
                         !unreadyGame.Calls.Contains("companion draw 202"),
            "failed: one that reads back but is never ready to draw stays out with a note, as Brio leaves it" + Detail(order.Skip(before)));

        var (slotless, slotlessGame, _) = MakeSlotted();
        slotlessGame.Slotted.Clear();
        before = order.Count;
        Assertions.Check(slotless.SetCompanion(202, CompanionKind.Mount, 5) is { } noSlot && noSlot.Contains("no reserved companion") &&
                         order.Skip(before).SequenceEqual(["companion setup 202 Mount 5"]) && ViewAt(slotless, 202).CompanionPending == null,
            "failed: the game side refusing the setup (no slot object) leaves nothing to wait for" + Detail(order.Skip(before)));
    }

    static void CompanionReplaced()
    {
        var (spawns, game, _) = MakeSlotted();
        spawns.SetCompanion(202, CompanionKind.Companion, 3);
        spawns.Step();
        spawns.Step();
        var before = order.Count;
        Assertions.Check(spawns.SetCompanion(202, CompanionKind.Mount, 5) == null &&
                         order.Skip(before).SequenceEqual(["companion setup 202 Companion 0", "companion setup 202 Mount 5"]) &&
                         ViewAt(spawns, 202).Companions == new CompanionsOut(0, 5, 0),
            "replace: the minion out is destroyed, then the mount set up (Brio's order)" + Detail(order.Skip(before)));
        spawns.Step();
        spawns.Step();
        before = order.Count;
        Assertions.Check(spawns.SetCompanion(202, CompanionKind.Mount, 5) == null && order.Count == before, "replace: the same one again changes nothing");

        game.ChildReady = false;
        spawns.SetCompanion(202, CompanionKind.Ornament, 2);
        before = order.Count;
        spawns.SetCompanion(202, CompanionKind.Companion, 4);
        Assertions.Check(order.Skip(before).SequenceEqual(["companion setup 202 Ornament 0", "companion setup 202 Companion 4"]) &&
                         ViewAt(spawns, 202).CompanionPending == new CompanionPick(CompanionKind.Companion, 4),
            "replace: one still waiting to draw is destroyed and replaced" + Detail(order.Skip(before)));

        before = order.Count;
        Assertions.Check(spawns.SetCompanion(202, CompanionKind.None, 0) == null && order.Skip(before).SequenceEqual(["companion setup 202 Companion 0"]) &&
                         ViewAt(spawns, 202) is { CompanionPending: null, Companions.Any: false },
            "replace: None destroys what is out and stops the wait" + Detail(order.Skip(before)));
        before = order.Count;
        Assertions.Check(spawns.SetCompanion(202, CompanionKind.None, 0) == null && order.Count == before, "replace: None with nothing out calls nothing");
    }

    static void CompanionSharedSlot()
    {
        var (shared, sharedGame, _) = MakeSlotted();
        var address = FakeGame.AddressOf(2);
        // Every container reads as out, though they share one slot object: one destroy takes them all.
        sharedGame.Out[address] = new CompanionsOut(3, 5, 2);
        sharedGame.SharedSlot = true;
        var before = order.Count;
        shared.Delete(202);
        Assertions.Check(order.Skip(before).SequenceEqual(["companion setup 202 Ornament 0", "delete 202"]),
            "shared slot: one destroy, in Brio's order, then a read again finds nothing more" + Detail(order.Skip(before)));

        var (apart, apartGame, warnings) = MakeSlotted();
        apartGame.Out[address] = new CompanionsOut(3, 5, 2);
        before = order.Count;
        apart.Delete(202);
        Assertions.Check(order.Skip(before).SequenceEqual(["companion setup 202 Ornament 0", "companion setup 202 Mount 0", "companion setup 202 Companion 0", "delete 202"]) &&
                         !warnings.Any(warning => warning.Contains("still has")),
            "shared slot: kinds apart are destroyed one at a time, ornament, mount, minion" + Detail(order.Skip(before)));
    }

    static void CompanionStepThrows()
    {
        var (spawns, game, _) = MakeSlotted();
        spawns.SetCompanion(202, CompanionKind.Mount, 5);
        game.ReadyThrows = true;
        spawns.Step();
        var before = order.Count;
        spawns.Step();
        Assertions.Check(order.Skip(before).SequenceEqual(["companion setup 202 Mount 0"]) && game.CompanionsOf(ViewAt(spawns, 202).Actor) == default &&
                         ViewAt(spawns, 202) is { CompanionPending: null } view && view.Notes.Any(note => note.Contains("ready check broke")),
            "step throws: a step that fails while a setup waits destroys what is out, with a note" + Detail(order.Skip(before)));
        game.ReadyThrows = false;
        before = order.Count;
        spawns.Step();
        Assertions.Check(Setups(order.Skip(before)).Length == 0, "step throws: nothing more is tried after");
    }

    static void CompanionLost()
    {
        var (spawns, game, warnings) = MakeSlotted();
        spawns.SetCompanion(202, CompanionKind.Mount, 5);
        spawns.Step();
        spawns.Step();
        var before = order.Count;
        game.Slots.Remove(2);
        spawns.Step();
        Assertions.Check(spawns.Count == 0 && Setups(order.Skip(before)).Length == 0 && warnings.Last().Contains("mount 5"),
            "lost: a spawn whose slot went gets no destroy call, and the warning names the mount it had out" + Detail(warnings));

        var (tracked, _, trackedWarnings) = MakeSlotted();
        tracked.SetCompanion(202, CompanionKind.Ornament, 2);
        tracked.Step();
        tracked.Step();
        before = order.Count;
        tracked.ActorGone(202);
        Assertions.Check(tracked.Count == 0 && Setups(order.Skip(before)).Length == 0 && trackedWarnings.Last().Contains("ornament 2"),
            "lost: one the tracker dropped gets none either, as its index may hold another actor" + Detail(trackedWarnings));
    }

    private static readonly WorldActor Npc = new(12, 0x7000, "Some Merchant", WorldKind.EventNpc, 3.5f);
    private static readonly WorldActor Stranger = new(14, 0x7100, "Other Player", WorldKind.Pc, 6f);

    /// <summary>A looked rig with an event NPC at 12 and another player at 14 in the world, each with a look and a collection of its own.</summary>
    private static (ActorSpawns Spawns, FakeGame Game, FakeCollections Collections, List<string> Warnings) MakeWorld()
    {
        var made = MakeLooked();
        made.Game.World[Npc.ObjectIndex] = Npc;
        made.Game.World[Stranger.ObjectIndex] = Stranger;
        made.Collections.Assigned[Npc.ObjectIndex] = new CollectionInfo(true, Old, "Old");
        made.Collections.Assigned[Stranger.ObjectIndex] = new CollectionInfo(false, Default, "Default");
        looks.States[Npc.ObjectIndex] = "G12";
        looks.States[Stranger.ObjectIndex] = "G14";
        profiles.Active[Npc.ObjectIndex] = "P12";
        profiles.Active[Stranger.ObjectIndex] = "P14";
        return made;
    }

    static void WorldAdded()
    {
        var (spawns, game, collections, warnings) = MakeWorld();
        var (spawned, problem) = spawns.AddWorld(Npc.ObjectIndex);
        Assertions.Check(problem == null && spawned is { Name: "Pose One", SourceIndex: 12, CompanionSlot: false, Collection: "Old", Actor.ObjectIndex: 202 } &&
                         spawned.World == Npc,
            "world: an NPC from the world is copied to 202 as Pose One, with its collection and its record");
        Assertions.Check(order.SequenceEqual(["spawn 12 Pose One reserve=False companion=False position=True world=0x7000", "assign 202 Old create=True delete=True",
                "glamourer forget Pose One", "profile clear 202"]),
            "world: the native spawn takes the address read now, at its drawn spot, no companion slot; the NPC's look isn't read by default" + Detail(order));
        // The table changes after the spawn: the record stays as it was.
        game.World[Npc.ObjectIndex] = Npc with { Name = "Someone Else", Address = 0x7800 };
        Settle(spawns);
        Assertions.Check(spawns.Views[0] is { Settled: true, Glamourer: false, CustomizePlus: false } view && view.World == Npc && warnings.Count == 0,
            "world: it settles as a clone, its record the actor as it was at the spawn");
        var before = order.Count;
        spawns.Delete(202);
        Assertions.Check(order.Skip(before).SequenceEqual(["assign 202 none create=False delete=True", "delete 202"]) &&
                         !collections.Calls.Any(call => call.StartsWith("assign 12")) && !order.Any(call => call.Contains(" 12") && !call.StartsWith("spawn 12")),
            "world: its delete undoes the spawn's own changes only; no call ever names the NPC's index but the spawn" + Detail(order));
    }

    static void WorldLook()
    {
        var (spawns, _, _, _) = MakeWorld();
        spawns.AddWorld(Stranger.ObjectIndex, Stranger.Address);
        Settle(spawns);
        Assertions.Check(order.Contains("glamourer read 14") && order.Contains("profile read 14") && order.Contains("glamourer apply 202 G14") &&
                         order.Contains("profile apply 202 P14") && spawns.Views[0] is { Glamourer: true, CustomizePlus: true, Collection: "Default" },
            "world look: another player's Glamourer state and Customize+ profile are read from its own index and put on the copy" + Detail(order));

        var (off, _, _, _) = MakeWorld();
        off.AddWorld(Stranger.ObjectIndex, copyLook: false);
        Settle(off);
        Assertions.Check(!order.Any(call => call.StartsWith("glamourer read") || call.StartsWith("profile read")) && off.Views[0] is { Glamourer: false, CustomizePlus: false },
            "world look: copy_look off reads nothing from the player" + Detail(order));

        var (on, _, _, _) = MakeWorld();
        on.AddWorld(Npc.ObjectIndex, copyLook: true);
        Settle(on);
        Assertions.Check(order.Contains("glamourer apply 202 G12") && order.Contains("profile apply 202 P12"),
            "world look: copy_look on takes the NPC's look too" + Detail(order));
    }

    static void WorldRefused()
    {
        var (spawns, game, _, _) = MakeWorld();
        game.InGPose = false;
        Assertions.Check(spawns.AddWorld(Npc.ObjectIndex).Problem == ActorSpawns.NotInGPose && order.Count == 0, "world refused: not outside GPose");
        game.InGPose = true;
        game.GuardProblem = "signature not found";
        Assertions.Check(spawns.AddWorld(Npc.ObjectIndex).Problem!.Contains("a safety check didn't load") && order.Count == 0, "world refused: not without the guard hook");
        game.GuardProblem = null;
        Assertions.Check(spawns.AddWorld(Npc.ObjectIndex, 0x7008).Problem == WorldSources.Replaced(12) && order.Count == 0 && spawns.Count == 0,
            "world refused: an index that holds another object than the address given makes no spawn");
        Assertions.Check(spawns.AddWorld(13).Problem == WorldSources.Empty(13) && order.Count == 0, "world refused: an index that holds nothing");

        spawns.Clone(201, false, true);
        game.World[202] = new WorldActor(202, FakeGame.AddressOf(2), "Pose One", WorldKind.Pc, 0f);
        var calls = order.Count;
        Assertions.Check(spawns.AddWorld(202).Problem == WorldSources.Ours && order.Count == calls && spawns.Count == 1,
            "world refused: one of our own spawns is cloned from its row, not copied from the world");

        // The object goes between the read and the spawn: the spawn's own read refuses it, and nothing is kept.
        game.Spawning = () => game.World.Remove(Npc.ObjectIndex);
        var (spawned, problem) = spawns.AddWorld(Npc.ObjectIndex);
        Assertions.Check(spawned == null && problem == WorldSources.Empty(12) && spawns.Count == 1 && !order.Contains("draw 203"),
            "world refused: the spawn reads the object again, and one gone by then makes no spawn" + Detail(order));
    }

    private static string Detail(IEnumerable<string> calls) => $" ({string.Join(" | ", calls)})";
}
