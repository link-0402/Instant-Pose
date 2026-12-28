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
/// off, refusals, a spawn tied to another object with no look call, and failed clears and undos reported. And a copy of an actor from the
/// world: the address read now passed to the spawn, its collection, its look only from a player by default, its record kept as at the spawn,
/// the refusals before any spawn call, and one gone between the read and the spawn. And a GPose Together stand-in that follows its source
/// through Penumbra's parent: linked before its first draw with no assignment or look call, its parent put back at the delete, the copy path on
/// a refusal, and the link cut and made again as its source goes and comes back.
/// </summary>
internal static partial class ActorScenarios
{
    public static void Run()
    {
        Scenarios.Run(Names);
        Scenarios.Run(StepsWithCollection);
        Scenarios.Run(StepsWithoutAssignment);
        Scenarios.Run(DrawTimeout);
        Scenarios.Run(SpawnFlags);
        Scenarios.Run(ExternalNote);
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
        Scenarios.Run(LookOverAnEdit);
        Scenarios.Run(LookDroppedSaid);
        Scenarios.Run(ColoursRead);
        Scenarios.Run(ColoursBeyondLook);
        Scenarios.Run(ColoursChangedBy);
        Scenarios.Run(ColoursKept);
        Scenarios.Run(ColoursReverted);
        Scenarios.Run(ColoursSwitchedOff);
        Scenarios.Run(ColoursThroughDesign);
        Scenarios.Run(ColoursPickedAgain);
        Scenarios.Run(WorldAdded);
        Scenarios.Run(WorldLook);
        Scenarios.Run(WorldRefused);
        Scenarios.Run(StandInFollows);
        Scenarios.Run(StandInFromCopy);
        Scenarios.Run(StandInFollowRefused);
        Scenarios.Run(StandInRelinked);
        Scenarios.Run(StandInLookRefused);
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
        spawns.Clone(201, true);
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
        fresh.Clone(201, true);
        Settle(fresh);
        fresh.SetCollection(202, OldLink);
        fresh.Delete(202);
        Assertions.Check(freshCollections.Calls.Last() == "assign 202 none create=False delete=True" && store.Owned("Pose One") == null,
            "panel collection: the delete puts the picked one back to the name's none" + Detail(freshCollections.Calls));

        // The name has the user's own assignment, the source's collection already: the spawn made none, so the pick reads it first.
        var (own, _, ownCollections, _) = Make();
        ownCollections.Assigned.Remove(201);
        ownCollections.Assigned[202] = new CollectionInfo(true, Default, "Default");
        own.Clone(201, true);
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
        plain.Clone(201, true, copyLook: false);
        Settle(plain);
        looks.Calls.Clear();
        plain.Delete(202);
        Assertions.Check(!looks.Calls.Contains("glamourer forget Pose One"), "capture read: without a read or a look the delete leaves Glamourer alone" + Detail(looks.Calls));

        var (read, _, _, _) = MakeLooked();
        read.Clone(201, true, copyLook: false);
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
        spawns.Clone(201, true);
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
        missing.Clone(201, true);
        Settle(missing);
        looks.ApplyAnswer = new LinkOutcome(LinkStatus.Missing);
        Assertions.Check(missing.SetDesign(202, DesignLink) is { } gone && gone.Contains("no longer exists") && missing.Views[0].Design == null,
            "panel design: a design gone is reported, nothing picked");
    }

    /// <summary>P7.8: a profile on a spawn replaces its temporary one; none puts the one from before back; the delete removes the last.</summary>
    static void PanelProfile()
    {
        var (spawns, _, _, _) = MakeLooked();
        spawns.Clone(201, true);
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
        bare.Clone(201, true);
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
        var (spawned, _) = spawns.Clone(201, true);
        Settle(spawns);
        var address = spawned!.Actor.Address;
        var whole = new LookEdit(AppearanceScenarios.Look(), AppearanceScenarios.Look(), LookFields.All);
        Assertions.Check(spawns.Views[0].Glamourer && spawns.CarriesLook(202, address), "drop: the source's look is on the spawn");
        looks.Calls.Clear();
        Assertions.Check(!spawns.CarriesLook(201, 0x1000) && !spawns.CarriesLook(202, address + 8), "drop: not our spawn, or another actor at its index: no look of ours");
        Assertions.Check(spawns.DropLook(201, 0x1000, whole) == null && spawns.DropLook(202, address + 8, whole) == null && looks.Calls.Count == 0,
            "drop: not our spawn, or another actor at its index: no call" + Detail(looks.Calls));
        Assertions.Check(spawns.DropLook(202, address, whole) == null && looks.Calls.SequenceEqual(["glamourer read 202", "glamourer forget Pose One"]) && !spawns.Views[0].Glamourer
                         && !spawns.CarriesLook(202, address),
            "drop: the name's state dropped, the look no longer counted as on" + Detail(looks.Calls));
        Assertions.Check(spawns.DropLook(202, address, whole) == null && looks.Calls.Count == 2, "drop: once");
        spawns.Delete(202);
        Assertions.Check(looks.Calls.Count == 3 && looks.Calls[2] == "glamourer forget Pose One", "drop: the delete drops the state Glamourer made since" + Detail(looks.Calls));

        var (plain, _, _, _) = MakeLooked();
        var (bare, _) = plain.Clone(201, true, copyLook: false);
        Settle(plain);
        looks.Calls.Clear();
        Assertions.Check(!plain.CarriesLook(202, bare!.Actor.Address) && plain.DropLook(202, bare.Actor.Address, whole) == null && looks.Calls.Count == 0,
            "drop: no look of ours on the spawn: no call");

        var (failing, _, _, _) = MakeLooked();
        var (made, _) = failing.Clone(201, true);
        Settle(failing);
        looks.ForgetAnswer = new LinkOutcome(LinkStatus.Failed, 9);
        Assertions.Check(failing.DropLook(202, made!.Actor.Address, whole) is { } why && why.Contains("couldn't clear the copied look") && failing.Views[0].Glamourer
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
        var (spawned, _) = spawns.Clone(201, true);
        Settle(spawns);
        var game = new AppearanceScenarios.FakeGame();
        game.Add(201, 0x7000);
        game.Add(202, spawned!.Actor.Address);
        var setter = new ActorAppearances(game, null, null, (actor, edit) => spawns.DropLook(actor.ObjectIndex, actor.Address, edit),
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
                         && game.Count("DisableDraw 202") == 1 && game.Count("EnableDraw 202") == 0 && looks.Calls.SequenceEqual(["glamourer read 202", "glamourer forget Pose One"])
                         && !spawns.Views[0].Glamourer,
            "redrawing sets: a height change on our spawn with its copied look redraws, the look dropped before the enable" + Detail(game.Calls) + Detail(looks.Calls));
        Settled();
        Assertions.Check(game.Actors[202].Drawn.Customize[3] == 80 && game.Actors[202].Drawn.Customize[6] == 2 && game.Actors[202].Data.Customize[6] == 2,
            "redrawing sets: drawn with the new height and the copied hair, which DrawData now holds for a later redraw");
        setter.Set(202, With(game.Actors[202].Drawn, 3, 70), height);
        Assertions.Check(game.Count("UpdateCustomize 202") == 1 && game.Count("DisableDraw 202") == 1 && looks.Calls.Count == 2,
            "redrawing sets: a second change on the spawn goes in place and drops nothing more" + Detail(looks.Calls));
        setter.Set(202, With(game.Actors[202].Drawn, ActorLook.Face, 3), face);
        Settled();
        Assertions.Check(game.Count("DisableDraw 202") == 2 && looks.Calls.Count == 2, "redrawing sets: a later redraw drops nothing more" + Detail(looks.Calls));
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
            var (spawned, _) = spawns.Clone(201, true);
            Settle(spawns);
            var game = new AppearanceScenarios.FakeGame();
            foreach (var actor in new[] { game.Add(201, 0x7000), game.Add(202, spawned!.Actor.Address) })
            {
                actor.DrawnCustomize = With(With(actor.Drawn, 3, 60), 6, 2).Customize;
                actor.DrawnGear = [.. Enumerable.Range(0, ActorLook.GearSlots).Select(slot => new LookGear((ushort)(900 + slot), 1, 0, 0))];
            }
            var setter = new ActorAppearances(game, null, null, (actor, edit) => spawns.DropLook(actor.ObjectIndex, actor.Address, edit),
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

    /// <summary>
    /// A design, a saved state or an MCDF put on a spawn after an edit: the next edit, or a forced redraw, keeps that look rather than bringing
    /// the edited part back, and the revert goes back to it. With the look from before a design on again, the revert goes back to before the first
    /// edit, whatever was edited over the design.
    /// </summary>
    static void LookOverAnEdit()
    {
        const int Sex = ActorLook.Sex, Height = 3, Hair = 6;
        static ActorLook Byte(ActorLook look, int index, byte value)
        {
            var bytes = (byte[])look.Customize.Clone();
            bytes[index] = value;
            return look with { Customize = bytes };
        }
        static ActorLook With(ActorLook look, byte hair, ushort body)
        {
            var gear = (LookGear[])look.Gear.Clone();
            gear[1] = new LookGear(body, 1, 0, 0);
            return Byte(look, Hair, hair) with { Gear = gear };
        }
        static void Draw(AppearanceScenarios.FakeActor actor, ActorLook look) => (actor.DrawnCustomize, actor.DrawnGear) = (look.Customize, look.Gear);
        static void Settled(ActorAppearances setter)
        {
            for (var i = 0; i < 5; i++)
                setter.Step();
        }
        // Our spawn with its sex, hair and body edited, then a look with another hair and body and the same sex drawn over it by Glamourer. The
        // spawn as copied, as edited and with that look on.
        static (ActorSpawns Spawns, AppearanceScenarios.FakeActor Actor, ActorAppearances Setter, ActorLook First, ActorLook Edited, ActorLook Put) Rig(Func<ActorSpawns, string?> put)
        {
            var (spawns, _, _, _) = MakeLooked();
            var (spawned, _) = spawns.Clone(201, true);
            Settle(spawns);
            var game = new AppearanceScenarios.FakeGame();
            var actor = game.Add(202, spawned!.Actor.Address);
            var setter = new ActorAppearances(game, null, null, (each, edit) => spawns.DropLook(each.ObjectIndex, each.Address, edit),
                each => spawns.CarriesLook(each.ObjectIndex, each.Address));
            spawns.Baselines = setter.Baseline;
            var first = actor.Drawn;
            var other = (byte)(1 - first.Customize[Sex]);
            setter.Set(202, Byte(With(first, 3, 30), Sex, other), LookBits.CustomizeByte(Hair) | LookBits.CustomizeByte(Sex) | LookBits.GearSlot(1));
            Settled(setter);
            var edited = actor.Drawn;
            Assertions.Require(edited.Customize[Hair] == 3 && edited.Customize[Sex] == other && !spawns.CarriesLook(202, actor.Address), "look over an edit: the spawn is edited");
            Assertions.Require(put(spawns) == null && spawns.CarriesLook(202, actor.Address), "look over an edit: the look goes on");
            Draw(actor, With(edited, 9, 90));
            return (spawns, actor, setter, first, edited, actor.Drawn);
        }

        foreach (var (what, put) in new (string, Func<ActorSpawns, string?>)[]
                 { ("design", spawns => spawns.SetDesign(202, DesignLink)), ("saved state", spawns => spawns.ApplyState(202, "SAVED")) })
        {
            var (spawns, actor, setter, _, _, look) = Rig(put);
            Assertions.Check(setter.Baseline.Find(202) == null, $"{what} over an edit: nothing to revert until the next edit");
            setter.Set(202, Byte(look, Height, 77), LookBits.CustomizeByte(Height));
            var held = setter.Overrides.Find(202)!.Values;
            Settled(setter);
            Assertions.Check(held.Customize[Hair] == 9 && held.Gear[1].Id == 90 && actor.Drawn.Equals(Byte(look, Height, 77)) && !spawns.CarriesLook(202, actor.Address),
                $"{what} over an edit: the next edit replays its hair and gear, not the ones edited before ({held.Customize[Hair]}, {held.Gear[1].Id})");
            setter.Set(202, With(actor.Drawn, 5, 50), LookBits.CustomizeByte(Hair) | LookBits.GearSlot(1));
            setter.Revert(202);
            Settled(setter);
            actor.Rebuild();
            Assertions.Check(actor.Drawn.Equals(look), $"{what} over an edit: the revert goes back to it, through a redraw too");

            (_, actor, setter, _, _, look) = Rig(put);
            setter.Set(202, actor.Drawn, LookFields.None, forceRedraw: true);
            Settled(setter);
            Assertions.Check(setter.Overrides.Find(202)!.Values.Customize[Hair] == 9 && actor.Drawn.Equals(look), $"{what} over an edit: a forced redraw keeps it too");
        }

        // The transparency, which Glamourer doesn't hold: changed before the design, over it, or over it and then the design taken off, it goes
        // back alone, and with a later edit.
        foreach (var (when, over, off) in new[]
                 {
                     ("before a design", false, false), ("before a design taken off", false, true), ("over a design", true, false), ("over a design taken off", true, true),
                 })
            foreach (var later in new[] { false, true })
            {
                var (spawns, _, _, _) = MakeLooked();
                var (spawned, _) = spawns.Clone(201, true);
                Settle(spawns);
                var game = new AppearanceScenarios.FakeGame();
                var actor = game.Add(202, spawned!.Actor.Address);
                var setter = new ActorAppearances(game, null, null, (each, edit) => spawns.DropLook(each.ObjectIndex, each.Address, edit),
                    each => spawns.CarriesLook(each.ObjectIndex, each.Address));
                spawns.Baselines = setter.Baseline;
                var alpha = actor.Drawn.Alpha;
                void Fade()
                {
                    setter.Set(202, actor.Drawn with { Alpha = .5f }, LookFields.Alpha);
                    Settled(setter);
                }
                if (!over)
                    Fade();
                Assertions.Require(spawns.SetDesign(202, DesignLink) == null, "transparency: a design goes on");
                Draw(actor, With(actor.Drawn, 9, 90));
                if (over)
                    Fade();
                if (off)
                    Assertions.Require(spawns.SetDesign(202, null) == null, "transparency: the design comes off");
                var look = actor.Drawn;
                var carried = spawns.CarriesLook(202, actor.Address);
                Assertions.Require(look.Alpha == .5f && alpha != .5f, "transparency: it stays through the design");
                if (later)
                {
                    setter.Set(202, Byte(look, Height, 77), LookBits.CustomizeByte(Height));
                    Settled(setter);
                }
                setter.Revert(202);
                Settled(setter);
                Assertions.Check(actor.Drawn.Equals(look with { Alpha = alpha }), $"transparency changed {when}: the revert puts it back and leaves the look (a later edit {later})");
                Assertions.Check(later || spawns.CarriesLook(202, actor.Address) == carried, $"transparency changed {when}: the revert leaves Glamourer's state on");
            }

        // The design off again, at once or after more edits and another design: the edits from before it stand, and go back as without it.
        foreach (var more in new[] { false, true })
        {
            var (spawns, actor, setter, first, edited, _) = Rig(spawns => spawns.SetDesign(202, DesignLink));
            if (more)
            {
                setter.Set(202, Byte(actor.Drawn, Height, 77), LookBits.CustomizeByte(Height));
                Settled(setter);
                Assertions.Require(spawns.SetDesign(202, DesignLink) == null, "design taken off: another goes on first");
                Draw(actor, With(actor.Drawn, 12, 120));
                setter.Set(202, Byte(actor.Drawn, Height, 78), LookBits.CustomizeByte(Height));
                Settled(setter);
            }
            Assertions.Require(spawns.SetDesign(202, null) == null, "design taken off: the look before it goes on");
            Draw(actor, edited);
            setter.Set(202, Byte(actor.Drawn, Height, 79), LookBits.CustomizeByte(Height));
            Settled(setter);
            setter.Revert(202);
            Settled(setter);
            actor.Rebuild();
            Assertions.Check(actor.Drawn.Equals(first), $"design taken off: the revert goes back to before the first edit (edited over it {more})");
        }

        // The design off, then the revert with no edit between: the state from before the design holds the edits, so it goes with them (the game
        // round of 2026-12-23: a redraw brought the edited look back).
        foreach (var failing in new[] { false, true })
        {
            var (spawns, actor, setter, first, edited, _) = Rig(spawns => spawns.SetDesign(202, DesignLink));
            Assertions.Require(spawns.SetDesign(202, null) == null && spawns.CarriesLook(202, actor.Address), "design taken off: the look before it is on again");
            Draw(actor, edited);
            looks.Calls.Clear();
            if (failing)
                looks.ForgetAnswer = new LinkOutcome(LinkStatus.Failed, 9);
            var (back, _) = setter.Revert(202);
            Settled(setter);
            Assertions.Check(looks.Calls.Contains("glamourer forget Pose One") && spawns.CarriesLook(202, actor.Address) == failing && back?.Redrawing == true,
                $"design taken off, then reverted: Glamourer's state goes too, by a redraw (refused {failing})" + Detail(looks.Calls));
            actor.Rebuild();
            Assertions.Check(actor.Drawn.Equals(first), $"design taken off, then reverted: the look from before the first edit, through a redraw (refused {failing})");
        }
    }

    /// <summary>
    /// The toggles sent for the plugins route sit in the state a look edit drops: the drop says so once it went through, for a revert's too, and
    /// not when nothing was dropped or it failed.
    /// </summary>
    static void LookDroppedSaid()
    {
        var (spawns, _, _, _) = MakeLooked();
        var said = new List<int>();
        spawns.LookDropped = said.Add;
        var (spawned, _) = spawns.Clone(201, true);
        Settle(spawns);
        var address = spawned!.Actor.Address;
        var edit = new LookEdit(AppearanceScenarios.Look(), AppearanceScenarios.Look(), LookBits.GearSlot(1));
        looks.ForgetAnswer = new LinkOutcome(LinkStatus.Failed, 9);
        spawns.DropLook(202, address, edit);
        Assertions.Check(said.Count == 0, "drop said: not when Glamourer refused it");
        looks.ForgetAnswer = new LinkOutcome(LinkStatus.Done);
        spawns.DropLook(202, address, edit);
        spawns.DropLook(202, address, edit);
        Assertions.Check(said.SequenceEqual([202]), "drop said: once, for the one that dropped a state");
    }

    /// <summary>P7.8: not ours, not drawn yet, tied to another object or a plugin missing: refused with no call.</summary>
    static void PanelRefused()
    {
        var (spawns, _, collections, _) = Make();
        Assertions.Check(spawns.SetDesign(240, DesignLink) != null && spawns.SetCollection(240, OldLink).Problem != null && spawns.SetProfile(201, ProfileLink) != null,
            "panel refused: an actor that isn't our spawn");
        spawns.Clone(201, true);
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
    private static readonly Guid Synced = Guid.NewGuid();

    /// <summary>
    /// A game with the player's copy at 201 and another tool's actor at 240, slots handed out from 2 (object 202), each slot always at the
    /// same address, as the game hands slot 2 out again at the same address (vault, 2026-12-02).
    /// </summary>
    private sealed class FakeGame(List<string> order) : ISpawnGame
    {
        public readonly List<string> Calls = [];
        // Client slot to address: what GetObjectByIndex finds now.
        public readonly Dictionary<uint, nint> Slots = [];
        public readonly Dictionary<int, SpawnSource> Sources = new() { [201] = new SpawnSource("Player One"), [240] = new SpawnSource("Brio One") };
        public readonly HashSet<nint> Ready = [];
        public readonly HashSet<nint> Drawn = [];
        public readonly HashSet<string> Taken = new(StringComparer.OrdinalIgnoreCase) { "Player One", "Brio One" };
        public bool InGPose { get; set; } = true;
        public string? GuardProblem { get; set; }
        public string? PlayerName => "Player One";
        public bool ReadyAtOnce = true;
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

        public (SpawnedActor? Actor, string? Problem) Spawn(int sourceIndex, string name, bool copyPosition, nint worldAddress = 0)
        {
            Spawning?.Invoke();
            Add($"spawn {sourceIndex} {name} position={copyPosition}" +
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
        // Objects SetParent linked to another: Current answers through the parent, as Penumbra does for a copy. A parent set by hand doesn't.
        public readonly HashSet<int> Linked = [];
        public AssignOutcome? RefuseParent;

        public int ParentOf(int objectIndex) => Parents.GetValueOrDefault(objectIndex, objectIndex);

        public CollectionInfo? Current(int objectIndex) =>
            Linked.Contains(objectIndex) ? Current(Parents[objectIndex]) : Assigned.TryGetValue(objectIndex, out var own) ? own : Fallback;

        public AssignOutcome SetParent(int objectIndex, int parentIndex)
        {
            Calls.Add($"parent {objectIndex} {parentIndex}");
            order.Add(Calls[^1]);
            if (RefuseParent is { } refused)
                return refused;
            Parents[objectIndex] = parentIndex;
            if (parentIndex >= 0 && parentIndex != objectIndex)
                Linked.Add(objectIndex);
            else
                Linked.Remove(objectIndex);
            return new AssignOutcome(AssignStatus.Applied);
        }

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

        public static string Label(Guid? id) => id == null ? "none" : id == Users ? "Users" : id == Default ? "Default" : id == Old ? "Old" : id == Synced ? "Synced" : id.ToString()!;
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
        var (first, _) = spawns.Clone(201, true);
        var (second, _) = spawns.Clone(201, true);
        Assertions.Check(first?.Name == "Pose Two" && second?.Name == "Pose Three", "spawn names: a name the player or a tracked actor has is skipped, and ours are never shared");
    }

    static void StepsWithCollection()
    {
        var (spawns, game, collections, _) = Make();
        var (spawned, problem) = spawns.Clone(201, true);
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
        spawns.Clone(201, true);
        spawns.Step();
        Assertions.Check(game.Calls.Contains("draw 202"), "steps: with no collection assigned the first frame draws it");
    }

    static void DrawTimeout()
    {
        var (spawns, game, collections, _) = Make();
        collections.Available = false;
        game.ReadyAtOnce = false;
        spawns.Clone(201, true);
        for (var i = 0; i < ActorSpawns.DrawFrames; i++)
            spawns.Step();
        Assertions.Check(!game.Calls.Contains("draw 202"), "draw timeout: not drawn while the game isn't ready");
        spawns.Step();
        Assertions.Check(game.Calls.Contains("draw 202") && spawns.Views[0].Notes.Any(note => note.Contains("shown anyway")),
            "draw timeout: drawn anyway after the wait, with a note");
    }

    /// <summary>The position option reaches the spawn; no spawn waits on anything but its own draw and offset clear.</summary>
    static void SpawnFlags()
    {
        var (spawns, game, _, _) = Make();
        spawns.Clone(201, true);
        spawns.Clone(201, false);
        Assertions.Check(game.Calls.SequenceEqual(["spawn 201 Pose One position=True", "spawn 201 Pose Two position=False"]),
            "spawn flags: the position option as asked" + Detail(game.Calls));
        Settle(spawns);
        Assertions.Check(spawns.Views.All(view => view.Settled), "spawn flags: both settle once drawn and their offsets cleared");
    }

    /// <summary>A note from outside (a queued look that didn't go on) lands on our spawn at its address only, shown with its other notes.</summary>
    static void ExternalNote()
    {
        var (spawns, _, _, warnings) = Make();
        var (spawned, _) = spawns.Clone(201, true);
        var address = spawned!.Actor.Address;
        var warned = warnings.Count;
        Assertions.Check(!spawns.AddNote(201, 0x1000, "x") && !spawns.AddNote(240, 0x2000, "x") && !spawns.AddNote(202, address + 8, "x"),
            "external note: not our spawn, or another actor at its index: not taken");
        Assertions.Check(spawns.AddNote(202, address, "The NPC's look wasn't applied: no.") && spawns.Views[0].Notes.SequenceEqual(["The NPC's look wasn't applied: no."]) &&
                         warnings.Count == warned,
            "external note: on our spawn with its other notes, not warned again");
    }

    static void OursOnlyDelete()
    {
        var (spawns, game, collections, _) = Make();
        spawns.Clone(201, true);
        spawns.Clone(201, true);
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
        spawns.Clone(201, true);
        spawns.Clone(240, true);
        spawns.Step();
        // PoseSession.OnGPoseChanged(false): our spawns go, newest first.
        game.InGPose = false;
        Assertions.Check(spawns.DeleteAll() == 2 && spawns.Count == 0, "GPose end: every spawn of ours is deleted");
        var deletes = game.Calls.Where(call => call.StartsWith("delete")).ToArray();
        Assertions.Check(deletes.SequenceEqual(["delete 203", "delete 202"]), "GPose end: newest first, and only ours" + Detail(deletes));
        Assertions.Check(spawns.Clone(201, true).Problem == ActorSpawns.NotInGPose, "GPose end: no spawn outside GPose");
    }

    static void StaleSlotRefused()
    {
        var (spawns, game, collections, warnings) = Make();
        var (spawned, _) = spawns.Clone(201, true);
        var actor = spawned!.Actor;
        // Another tool deleted it and something else holds the slot now, at another address.
        game.Slots[actor.Slot] = 0x9990;
        collections.Calls.Clear();
        Assertions.Check(spawns.Delete(actor.ObjectIndex) == null && spawns.Count == 0, "stale slot: the spawn is forgotten");
        Assertions.Check(!game.Calls.Contains("delete 202") && collections.Calls.Count == 0 && game.Slots[actor.Slot] == 0x9990,
            "stale slot: no delete and no Penumbra call reach the slot's new object" + Detail(collections.Calls));
        Assertions.Check(warnings.Any(warning => warning.Contains("keeps its collection assignment")), "stale slot: the assignment left in Penumbra is reported");

        var (spawnsTwo, gameB, collectionsB, _) = Make();
        spawnsTwo.Clone(201, true);
        gameB.Slots.Remove(2);
        spawnsTwo.Step();
        Assertions.Check(spawnsTwo.Count == 0 && !gameB.Calls.Any(call => call.StartsWith("draw") || call.StartsWith("delete")) && collectionsB.Calls.Count == 1,
            "stale slot: a step forgets a spawn whose slot went, with no call");
    }

    static void TrackerDropsOurs()
    {
        var (spawns, game, collections, _) = Make();
        spawns.Clone(201, true);
        spawns.Step();
        // Another tool deleted ours and made its own in the same slot at the same address; the tracker dropped ours.
        spawns.ActorGone(202);
        Assertions.Check(spawns.Count == 0, "tracker: an actor of ours the tracker dropped is forgotten, even when its slot holds the same address again");
        Assertions.Check(spawns.DeleteAll() == 0 && !game.Calls.Any(call => call.StartsWith("delete")) && collections.Calls.Count == 1,
            "tracker: the actor now in its slot is never deleted or unassigned");

        var (fresh, gameTwo, collectionsTwo, _) = Make();
        // Without Penumbra each spawn draws on its first step.
        collectionsTwo.Available = false;
        fresh.Clone(201, true);
        fresh.Step();
        fresh.Delete(202);
        // A new spawn takes the slot before the tracker's next tick drops the one deleted.
        fresh.Clone(201, true);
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
        spawns.Clone(201, true);
        spawns.Delete(202);
        Assertions.Check(collections.Calls.SequenceEqual(["assign 202 Users create=True delete=True", "assign 202 Old create=False delete=False"]) &&
                         collections.Assigned[202].Id == Old,
            "collection: the user's own assignment is put back as it was" + Detail(collections.Calls));
    }

    static void CollectionNoneBefore()
    {
        var (spawns, _, collections, _) = Make();
        spawns.Clone(201, true);
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Last() == "assign 202 none create=False delete=True" && !collections.Assigned.ContainsKey(202),
            "collection: an assignment the spawn made is removed");
    }

    static void CollectionAlreadySame()
    {
        var (spawns, game, collections, _) = Make();
        collections.Assigned.Remove(201);
        var (spawned, _) = spawns.Clone(201, true);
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
        var (spawned, problem) = spawns.Clone(201, true);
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
        var (spawned, _) = spawns.Clone(201, true);
        Assertions.Check(collections.Calls.Count == 0 && spawned!.Notes.Any(note => note.Contains("links the actor to another actor")),
            "parent: a spawn Penumbra ties to another object gets no assignment, which would land on that object's");
        Assertions.Check(spawned is { Parented: true } && !spawns.FollowsSource(202), "parent: tied to another object but no stand-in, it keeps the plugins route");
        collections.Parents[203] = int.MinValue;
        var (unknown, _) = spawns.Clone(201, true);
        Assertions.Check(collections.Calls.Count == 0 && unknown!.Notes.Any(note => note.Contains("couldn't identify")), "parent: an unknown parent gets none either");
        collections.Parents[204] = -1;
        spawns.Clone(201, true);
        Assertions.Check(collections.Calls.SequenceEqual(["assign 204 Users create=True delete=True"]), "parent: no parent (-1) is the spawn's own identity");
    }

    static void NoPenumbra()
    {
        var (spawns, game, collections, _) = Make();
        collections.Available = false;
        var (spawned, problem) = spawns.Clone(201, true);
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
        var (spawned, problem) = spawns.Clone(201, true);
        Assertions.Check(spawned == null && problem!.Contains("a safety check didn't load") && game.Calls.Count == 0,
            "guard: without the HeightScaleUpdate hook no spawn is made, and why is said");
    }

    static void RefusedOutsideGPose()
    {
        var (spawns, game, _, _) = Make();
        game.InGPose = false;
        Assertions.Check(spawns.Clone(201, true).Problem == ActorSpawns.NotInGPose && game.Calls.Count == 0, "GPose: no spawn outside it");
        game.InGPose = true;
        Assertions.Check(spawns.Clone(205, true).Problem is { } why && why.Contains("isn't loaded in GPose") && game.Calls.Count == 0, "source: an untracked index is refused");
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
        spawns.Clone(201, true);
        spawns.Clone(201, true);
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
        spawns.Clone(201, true);
        spawns.Clone(201, true);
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
        var (first, _) = spawns.Clone(201, true);
        spawns.Step();
        spawns.Delete(202);
        var (second, _) = spawns.Clone(201, true);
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
        var (spawned, _) = spawns.Clone(201, true);
        Assertions.Check(spawned is { Name: "Pose One", Collection: "Users" } && collections.Calls.Count == 0 && spawned.Notes.Any(note => note.Contains("Reused the collection assignment")),
            "leftover: the respawn of the name takes the assignment over, already the source's, with no call");
        spawns.Delete(202);
        Assertions.Check(collections.Calls.SequenceEqual(["assign 202 Old create=False delete=False"]) && store.Owned("Pose One") == null,
            "leftover: its delete puts back what the name had before ours and forgets the name" + Detail(collections.Calls));

        var (again, _, collectionsTwo, _) = Make();
        store.Own("Pose One", Old, null);
        collectionsTwo.Assigned[202] = new CollectionInfo(true, Old, "Old");
        again.Clone(201, true);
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
        var (spawned, _) = spawns.Clone(201, true);
        Assertions.Check(spawned?.Name == "Pose Seven", "leftover: a name left behind is the next spawn's, so it gets cleared");
        Assertions.Check(store.Owned("Pose Seven") == (Users, null), "leftover: gone from Penumbra already, the name is assigned afresh and recorded");
    }

    static void LeftoverUserChanged()
    {
        var (spawns, _, collections, _) = Make();
        store.Own("Pose One", Users, null);
        // The user set the name to Old since.
        collections.Assigned[202] = new CollectionInfo(true, Old, "Old");
        spawns.Clone(201, true);
        Assertions.Check(store.Owned("Pose One") == (Users, Old), "user changed: the assignment is the user's again, kept as the one to put back");
        spawns.Delete(202);
        Assertions.Check(collections.Calls.Last() == "assign 202 Old create=False delete=False" && collections.Assigned[202].Id == Old && store.Names.Count == 0,
            "user changed: the user's assignment is left as they set it");
    }

    static void LeftoverKept()
    {
        var (spawns, game, collections, warnings) = Make();
        spawns.Clone(201, true);
        collections.Available = false;
        spawns.Delete(202);
        Assertions.Check(store.Owned("Pose One") == (Users, null) && game.Calls.Contains("delete 202") && collections.Calls.Count == 1 &&
                         warnings.Any(warning => warning.Contains("takes it over")),
            "kept: Penumbra away at the delete, the actor goes and the assignment stays recorded as ours");

        var (parented, _, collectionsTwo, _) = Make();
        parented.Clone(201, true);
        collectionsTwo.Parents[202] = 201;
        parented.Delete(202);
        Assertions.Check(collectionsTwo.Calls.Count == 1 && store.Owned("Pose One") != null,
            "kept: tied to another object at the delete, no restore lands on that object's identity; the name stays ours");

        var (refused, _, collectionsThree, _) = Make();
        refused.Clone(201, true);
        collectionsThree.Refuse = new AssignOutcome(AssignStatus.Failed, 3);
        refused.Delete(202);
        Assertions.Check(store.Owned("Pose One") != null, "kept: a restore Penumbra refuses keeps the name ours");

        var (lost, gameFour, _, _) = Make();
        lost.Clone(201, true);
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
            // Another game client's spawn, made since this one read the file.
            read.Own("Pose Three", Users, null);
            saved.Own("Pose Four", Users, null);
            Assertions.Check(new SpawnAssignments(folder).Names.SequenceEqual(["Pose Four", "Pose Three", "Pose Two"]) && !saved.Names.Contains("Pose Three"),
                "file: a change keeps what another game client wrote meanwhile, and brings back nothing it forgot");
            using (File.Open(Path.Combine(folder, SpawnAssignments.FileName), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                saved.Own("Pose Five", Users, null);
            saved.Own("Pose Six", Users, null);
            Assertions.Check(new SpawnAssignments(folder).Names.SequenceEqual(["Pose Five", "Pose Four", "Pose Six", "Pose Three", "Pose Two"]),
                "file: a name that couldn't be written goes in with the next");
            warnings.Clear();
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
        var (spawned, _) = spawns.Clone(201, true);
        Assertions.Check(order.SequenceEqual(["spawn 201 Pose One position=True", "assign 202 Users create=True delete=True",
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
        unparented.Clone(201, true);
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
            spawns.Clone(201, true);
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
        var (spawned, problem) = spawns.Clone(201, true);
        Assertions.Check(problem == null && spawned!.Notes.SequenceEqual([ActorSpawns.NoGlamourer, ActorSpawns.NoCustomizePlus]),
            "missing: without Glamourer or Customize+ it still spawns, with a note saying what it lacks");
        Settle(spawns);
        spawns.Delete(202);
        Assertions.Check(looks.Calls.Count == 0 && profiles.Calls.Count == 0 && game.Calls.Contains("draw 202") && game.Calls.Contains("delete 202") &&
                         spawns.Views.Count == 0 && warnings.Count == 2,
            "missing: no call to either at the spawn, the steps or the delete" + Detail(order));

        var (only, _, _, _) = MakeLooked();
        profiles.Available = false;
        only.Clone(201, true);
        Settle(only);
        Assertions.Check(only.Views[0] is { Glamourer: true, CustomizePlus: false } view && view.Notes.SequenceEqual([ActorSpawns.NoCustomizePlus]),
            "missing: Glamourer's part still applies without Customize+");
    }

    static void LookNothingToCopy()
    {
        var (spawns, _, _, warnings) = Make();
        spawns.Clone(201, true);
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
        spawns.Clone(201, true);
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
        stuck.Clone(201, true);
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
        spawns.Clone(201, true);
        Settle(spawns);
        var before = order.Count;
        spawns.ActorGone(202);
        Assertions.Check(spawns.Count == 0 && order.Skip(before).SequenceEqual(["profile remove t1", "glamourer forget Pose One"]),
            "gone: an actor the tracker dropped is forgotten, its profile removed by id and its state by name, with no Penumbra or game call" +
            Detail(order.Skip(before)));
        Assertions.Check(warnings.Count == 1 && warnings[0].Contains("Penumbra keeps its collection assignment"), "gone: the assignment left on its name is reported");
        before = order.Count;
        // Its slot still holds an actor, so the respawn lands at 203 under the same name.
        spawns.Clone(201, true);
        var calls = order.Skip(before).ToArray();
        Assertions.Check(calls.Contains("glamourer forget Pose One") && calls.Contains("profile clear 203") &&
                         Array.IndexOf(calls, "glamourer forget Pose One") < Array.IndexOf(calls, "glamourer read 201"),
            "gone: the next spawn of the name clears what Glamourer and Customize+ kept for it before reading" + Detail(calls));
    }

    static void LookCloneOfOurs()
    {
        var (spawns, game, _, _) = MakeLooked();
        spawns.Clone(201, true);
        Settle(spawns);
        game.Sources[202] = new SpawnSource("Pose One");
        spawns.Clone(202, true);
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
        var (spawned, _) = spawns.Clone(201, true, copyLook: false);
        Settle(spawns);
        spawns.Delete(202);
        Assertions.Check(looks.Calls.SequenceEqual(["glamourer forget Pose One"]) && profiles.Calls.SequenceEqual(["profile clear 202"]) && spawned!.Notes.Count == 0,
            "copy off: only the name is cleared, nothing read, applied or undone" + Detail(order));

        var (missing, _, _, _) = Make();
        looks.Available = false;
        profiles.Available = false;
        Assertions.Check(missing.Clone(201, true, copyLook: false).Spawned!.Notes.Count == 0, "copy off: missing plugins need no note");
    }

    static void LookRefused()
    {
        var (spawns, _, _, _) = MakeLooked();
        looks.ReadAnswer = new LinkOutcome(LinkStatus.Locked, 6);
        var (spawned, _) = spawns.Clone(201, true);
        Assertions.Check(spawned!.Notes.Any(note => note.Contains("has locked the source's Glamourer state")), "refused: a source locked by another plugin is said");
        Settle(spawns);
        Assertions.Check(!looks.Calls.Any(call => call.StartsWith("glamourer apply")) && spawns.Views[0] is { Glamourer: false, CustomizePlus: true },
            "refused: no state to apply, the profile still is");

        var (failed, _, _, _) = MakeLooked();
        looks.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 7);
        profiles.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 2);
        failed.Clone(201, true);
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
        var (spawned, _) = spawns.Clone(201, true);
        Settle(spawns);
        spawns.Delete(202);
        Assertions.Check(looks.Calls.Count == 0 && profiles.Calls.Count == 0 && game.Calls.Contains("delete 202") && spawns.Count == 0,
            "parented: a spawn Penumbra ties to another object makes no Glamourer or Customize+ call, at the spawn or the delete" + Detail(order));
        Assertions.Check(spawned!.Notes.Any(note => note.Contains("weren't copied")), "parented: the look not copied is said");

        var (off, _, offCollections, _) = MakeLooked();
        offCollections.Parents[202] = 201;
        var (plain, _) = off.Clone(201, true, copyLook: false);
        Assertions.Check(looks.Calls.Count == 0 && profiles.Calls.Count == 0 && !plain!.Notes.Any(note => note.Contains("weren't copied")),
            "parented: with the copy off it needs no note either");
    }

    static void LookRedrawLate()
    {
        var (spawns, game, _, warnings) = MakeLooked();
        var address = FakeGame.AddressOf(2);
        spawns.Clone(201, true);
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
        moved.Clone(201, true);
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
        var (spawned, problem) = spawns.Clone(201, true);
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
        Assertions.Check(problem == null && spawned is { Name: "Pose One", SourceIndex: 12, Collection: "Old", Actor.ObjectIndex: 202 } &&
                         spawned.World == Npc,
            "world: an NPC from the world is copied to 202 as Pose One, with its collection and its record");
        Assertions.Check(order.SequenceEqual(["spawn 12 Pose One position=True world=0x7000", "assign 202 Old create=True delete=True",
                "glamourer forget Pose One", "profile clear 202"]),
            "world: the native spawn takes the address read now, at its drawn spot; the NPC's look isn't read by default" + Detail(order));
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

        spawns.Clone(201, true);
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

    /// <summary>The world rig with the other player on a collection of its own (a synced player's temporary one, as far as the spawn can tell).</summary>
    private static (ActorSpawns Spawns, FakeGame Game, FakeCollections Collections, List<string> Warnings) MakeSynced()
    {
        var made = MakeWorld();
        made.Collections.Assigned[Stranger.ObjectIndex] = new CollectionInfo(false, Synced, "Synced");
        return made;
    }

    static void StandInFromCopy()
    {
        var (spawns, _, collections, _) = MakeSynced();
        var (clone, problem) = spawns.Clone(240, true, copyLook: false, followParent: Stranger.ObjectIndex);
        Settle(spawns);
        Assertions.Check(problem == null && clone is { Parented: true, Collection: "Synced" } && order.Any(call => call.StartsWith("spawn 240 ")) &&
                         order.IndexOf("parent 202 14") is >= 0 and var linked && linked < order.IndexOf("draw 202") &&
                         !order.Any(call => call.StartsWith("assign") || call.StartsWith("glamourer") || call.StartsWith("profile")),
            "venue: clone the tracked copy, linking directly to the synced overworld player before drawing" + Detail(order));
        spawns.Delete(202);
        collections.RefuseParent = new AssignOutcome(AssignStatus.Failed, 6);
        order.Clear();
        var refused = spawns.Clone(240, true, copyLook: false, followParent: Stranger.ObjectIndex);
        Assertions.Check(refused.Spawned == null && refused.Problem != null && spawns.Count == 0 && order.Contains("delete 202") &&
                         !order.Any(call => call.StartsWith("assign") || call.StartsWith("glamourer") || call.StartsWith("profile")),
            "venue: a refused link leaves no clone or assignment" + Detail(order));
    }

    static void StandInFollows()
    {
        var (spawns, _, collections, warnings) = MakeSynced();
        var (spawned, problem) = spawns.AddWorld(Stranger.ObjectIndex, Stranger.Address, follow: true);
        Assertions.Check(problem == null && spawned is { Collection: "Synced", Parented: true, Actor.ObjectIndex: 202, Notes: [var note] } &&
                         note.Contains("follow the player it stands in for") && note.Contains("Customize+ scaling isn't copied") && warnings.Count == 0,
            "stand-in: it shows the source's collection, with one note that it follows its source and no warning" + Detail(warnings));
        Settle(spawns);
        Assertions.Check(order.IndexOf("parent 202 14") is >= 0 and var linked && linked < order.IndexOf("draw 202") && spawns.Views[0].Settled &&
                         !order.Any(call => call.StartsWith("assign") || call.StartsWith("glamourer") || call.StartsWith("profile")),
            "stand-in: Penumbra's parent is set to the source before its first draw, with no assignment, Glamourer or Customize+ call" + Detail(order));
        Assertions.Check(spawns.SetDesign(202, DesignLink) != null && spawns.SetCollection(202, OldLink).Problem != null && !order.Any(call => call.StartsWith("assign")),
            "stand-in: the Appearance window's changes are refused on it, as on any spawn Penumbra ties to another object");
        Assertions.Check(spawns.FollowsSource(202) && !spawns.FollowsSource(240) && !spawns.FollowsSource(203), "stand-in: told as following its source, so the route keeps off it");
        var before = order.Count;
        spawns.Delete(202);
        Assertions.Check(order.Skip(before).SequenceEqual(["parent 202 202", "delete 202"]) && collections.ParentOf(202) == 202 && warnings.Count == 0,
            "stand-in: the delete puts back the parent read before (its own index), then deletes it" + Detail(order.Skip(before)));

        var (none, _, noneCollections, _) = MakeSynced();
        noneCollections.Parents[202] = -1;
        none.AddWorld(Stranger.ObjectIndex, Stranger.Address, follow: true);
        before = order.Count;
        none.Delete(202);
        Assertions.Check(order.Skip(before).SequenceEqual(["parent 202 -1", "delete 202"]), "stand-in: a parent of none (-1) read before is what goes back" + Detail(order));

        var (plain, _, _, _) = MakeSynced();
        plain.AddWorld(Stranger.ObjectIndex, Stranger.Address);
        Settle(plain);
        plain.Delete(202);
        Assertions.Check(!order.Any(call => call.StartsWith("parent")) && order.Contains("assign 202 Synced create=True delete=True") && order.Contains("glamourer apply 202 G14"),
            "a plain copy from the world: no parent call, its collection and look copied as before" + Detail(order));
    }

    static void StandInFollowRefused()
    {
        var (spawns, _, collections, warnings) = MakeSynced();
        collections.RefuseParent = new AssignOutcome(AssignStatus.Failed, 6);
        var (spawned, _) = spawns.AddWorld(Stranger.ObjectIndex, Stranger.Address, follow: true);
        Assertions.Check(spawned is { Parented: false, Collection: "Synced" } && spawned.Notes.Any(note => note.Contains("error 6") && note.Contains("copied instead")) &&
                         warnings.Count == 1,
            "follow refused: the code is said, and the collection is assigned as before" + Detail(spawned?.Notes ?? []));
        Settle(spawns);
        Assertions.Check(order.SkipWhile(call => call != "parent 202 14").Skip(1).Take(2).SequenceEqual(["assign 202 Synced create=True delete=True", "glamourer forget Pose One"]) &&
                         order.Contains("glamourer apply 202 G14") && order.Contains("profile apply 202 P14") && spawns.Views[0] is { Glamourer: true, CustomizePlus: true },
            "follow refused: the look is copied as for any copy from the world" + Detail(order));
        collections.RefuseParent = null;
        var address = FakeGame.AddressOf(2);
        var before = order.Count;
        Assertions.Check(spawns.Follow(202, address, 14) && spawns.Unfollow(202, address) && order.Count == before,
            "follow refused: it stands in without a link, none made later on a spawn whose collection and look stand on its own name");
        spawns.Delete(202);
        Assertions.Check(!order.Skip(before).Any(call => call.StartsWith("parent")) && order.Skip(before).Contains("assign 202 none create=False delete=True"),
            "follow refused: the delete puts back the assignment, with no parent call" + Detail(order.Skip(before)));

        var (_, offGame, offCollections, _) = MakeSynced();
        var off = new ActorSpawns(offGame, offCollections, looks, profiles, store, switches: new PluginSwitches(plugin => plugin != LinkPlugin.Penumbra));
        off.AddWorld(Stranger.ObjectIndex, Stranger.Address, follow: true);
        Assertions.Check(!order.Any(call => call.StartsWith("parent") || call.StartsWith("assign")) && off.Views[0] is { Parented: false, Collection: "Default" },
            "Penumbra switched off: no link either, and the spawn keeps its own collection" + Detail(order));
    }

    /// <summary>
    /// The setter wired as the session wires it: every look edit on a stand-in following its source refused before any game call (Glamourer's
    /// hooks take it for the real player), a revert and a .chara apply's guard too; a plain spawn and 201 as before.
    /// </summary>
    static void StandInLookRefused()
    {
        var (spawns, _, _, _) = MakeSynced();
        var (standIn, _) = spawns.AddWorld(Stranger.ObjectIndex, Stranger.Address, follow: true);
        var (plain, _) = spawns.Clone(201, true);
        Settle(spawns);
        var game = new AppearanceScenarios.FakeGame();
        game.Add(201, 0x7000);
        game.Add(202, standIn!.Actor.Address);
        game.Add(203, plain!.Actor.Address);
        var setter = new ActorAppearances(game, null, null, (actor, edit) => spawns.DropLook(actor.ObjectIndex, actor.Address, edit),
            actor => spawns.CarriesLook(actor.ObjectIndex, actor.Address), spawns.FollowsSource);
        var hat = game.Actors[202].Drawn with { HatHidden = !game.Actors[202].Drawn.HatHidden };
        Assertions.Check(setter.Set(202, hat, LookFields.HatHidden).Problem == ActorAppearances.StandInLook &&
                         setter.Set(202, game.Actors[202].Drawn, LookFields.None, forceRedraw: true).Problem == ActorAppearances.StandInLook &&
                         setter.Revert(202).Problem == ActorAppearances.StandInLook && setter.Resolve(202).Problem == ActorAppearances.StandInLook &&
                         game.Calls.Count == 0 && setter.Baseline.Find(202) == null,
            "stand-in look: a toggle, a forced redraw and a revert refused with no game call, no baseline taken" + Detail(game.Calls));
        Assertions.Check(setter.ResolveRead(202) is { Actor: { } read, Problem: null } && read.ObjectIndex == 202 && game.Calls.Count == 0,
            "stand-in look: a read only (a scene capture's) still takes it, with no game call");
        Assertions.Check(setter.Set(203, game.Actors[203].Drawn with { HatHidden = !game.Actors[203].Drawn.HatHidden }, LookFields.HatHidden).Problem == null &&
                         setter.Set(201, game.Actors[201].Drawn with { HatHidden = !game.Actors[201].Drawn.HatHidden }, LookFields.HatHidden).Problem == null &&
                         game.Calls.Count > 0 && game.Calls.All(call => call.Split(' ').ElementAtOrDefault(1) != "202"),
            "stand-in look: a plain spawn and 201 still take the edit" + Detail(game.Calls));
    }

    static void StandInRelinked()
    {
        var (spawns, game, collections, warnings) = MakeSynced();
        spawns.AddWorld(Stranger.ObjectIndex, Stranger.Address, follow: true);
        Settle(spawns);
        var address = FakeGame.AddressOf(2);
        var checkedAt = order.Count;
        Assertions.Check(spawns.Follow(202, address, 14) && order.Count == checkedAt, "link kept: Penumbra's parent still the source, no call");
        // A Penumbra reload in GPose resets the spawn's parent (its RecoverGPoseActors).
        collections.Parents[202] = -1;
        collections.Linked.Remove(202);
        Assertions.Check(spawns.Follow(202, address, 14) && order.Skip(checkedAt).SequenceEqual(["parent 202 14"]) && spawns.Views[0].Collection == "Synced",
            "link lost by Penumbra: made again at the next check" + Detail(order.Skip(checkedAt)));
        var before = order.Count;
        Assertions.Check(spawns.Unfollow(202, address) && order.Skip(before).SequenceEqual(["parent 202 202"]) && spawns.Views[0] is { Collection: "Default", Parented: true },
            "source lost: the link is cut, the parent from before put back; the spawn still gets no plugin call" + Detail(order.Skip(before)));
        Assertions.Check(spawns.Unfollow(202, address) && order.Count == before + 1, "source lost again: nothing left to cut, no call");
        collections.Assigned[40] = new CollectionInfo(false, Old, "Old");
        Assertions.Check(spawns.Follow(202, address, 40) && order.Skip(before + 1).SequenceEqual(["parent 202 40"]) && spawns.Views[0].Collection == "Old",
            "source found again at 40: linked there, its collection shown" + Detail(order.Skip(before)));
        Assertions.Check(spawns.Follow(202, address, 40) && !spawns.Follow(202, 0x9999, 41) && !spawns.Follow(203, address, 41) && order.Count == before + 2,
            "already following that index, or another address or index: no call");
        spawns.Delete(202);
        Assertions.Check(order.Skip(before + 2).SequenceEqual(["parent 202 202", "delete 202"]) && warnings.Count == 0,
            "the delete puts back the parent from before the first link, never a source's index" + Detail(order.Skip(before)));

        var (cut, _, _, _) = MakeSynced();
        cut.AddWorld(Stranger.ObjectIndex, Stranger.Address, follow: true);
        cut.Unfollow(202, address);
        before = order.Count;
        cut.Delete(202);
        Assertions.Check(order.Skip(before).SequenceEqual(["delete 202"]), "unlinked when deleted: no parent call" + Detail(order.Skip(before)));

        var (refused, _, refusedCollections, refusedWarnings) = MakeSynced();
        refused.AddWorld(Stranger.ObjectIndex, Stranger.Address, follow: true);
        refusedCollections.RefuseParent = new AssignOutcome(AssignStatus.Failed, 3);
        Assertions.Check(!refused.Unfollow(202, address) && refusedWarnings.Count == 1 && refusedWarnings[0].Contains("error 3"),
            "an unlink Penumbra refuses: warned, the link kept" + Detail(refusedWarnings));
        refusedCollections.RefuseParent = null;
        before = order.Count;
        refused.Delete(202);
        Assertions.Check(order.Skip(before).SequenceEqual(["parent 202 202", "delete 202"]), "and the delete tries again" + Detail(order.Skip(before)));

        var (once, _, onceCollections, onceWarnings) = MakeSynced();
        once.AddWorld(Stranger.ObjectIndex, Stranger.Address, follow: true);
        once.Unfollow(202, address);
        onceCollections.RefuseParent = new AssignOutcome(AssignStatus.Failed, 5);
        Assertions.Check(!once.Follow(202, address, 40) && !once.Follow(202, address, 40) && onceWarnings.Count(warning => warning.Contains("couldn't link it")) == 1,
            "a relink Penumbra refuses: false for the caller to try again, warned of once" + Detail(onceWarnings));
        onceCollections.RefuseParent = null;
        onceCollections.Available = false;
        before = order.Count;
        Assertions.Check(once.Follow(202, address, 40) && order.Count == before, "without Penumbra: nothing to link now, no call");
        onceCollections.Available = true;
        Assertions.Check(once.Follow(202, address, 40) && order.Skip(before).SequenceEqual(["parent 202 40"]), "Penumbra back: linked at the next check");

        var (gone, goneGame, _, goneWarnings) = MakeSynced();
        gone.AddWorld(Stranger.ObjectIndex, Stranger.Address, follow: true);
        goneGame.Slots.Remove(2);
        before = order.Count;
        gone.Step();
        Assertions.Check(gone.Count == 0 && gone.Unfollow(202, address) && order.Count == before && goneWarnings.Any(warning => warning.Contains("went by itself")),
            "a stand-in gone by itself: forgotten with no parent call, as its index may hold another actor" + Detail(order.Skip(before)));
    }

    private static string Detail(IEnumerable<string> calls) => $" ({string.Join(" | ", calls)})";
}
