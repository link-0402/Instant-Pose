using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.Assertions;
using FakeGame = InstantPose.Tests.AppearanceScenarios.FakeGame;

namespace InstantPose.Tests;

/// <summary>
/// The redraw override layer (P7.2) on the appearance fakes: the table (add, merge, another actor at the index, update only what it holds,
/// remove, clear; nothing outside 201 to 439), the hooks' switch (on exactly while the table holds an entry, a snapshot per change), the replay
/// into the create call (only the parts held, the rest as the game passed them, weapons not carried, the head yielding, the 201 guard), Ktisis's
/// face and hair paths and the refusal of a look without its model files (Highlander faces through the +100 files, Hrothgar faces 5 to 8, only
/// when asked, model id 0 only), what the setter registers (the parts each set changed, in place or by a redraw, not Glamourer's look a redraw
/// wrote into DrawData; every held part a set asks for takes its value, changed or not: the 2026-12-05 round's failures 3 and 4), and every
/// exit emptying the table before any game call; an actor going leaves it before its enable.
/// </summary>
internal static class OverrideScenarios
{
    public static void Run()
    {
        Scenarios.Run(TableAddsAndMerges);
        Scenarios.Run(TableUpdatesOnlyHeld);
        Scenarios.Run(TableRemovesAndClears);
        Scenarios.Run(TableRefusesOutsideRange);
        Scenarios.Run(HooksOnWhileNotEmpty);
        Scenarios.Run(ReplayOnlyHeld);
        Scenarios.Run(ReplayHeadYields);
        Scenarios.Run(ReplayGuard);
        Scenarios.Run(DataIds);
        Scenarios.Run(FilePaths);
        Scenarios.Run(FileRefusals);
        Scenarios.Run(SetRefusesMissingFiles);
        Scenarios.Run(RedrawRegisters);
        Scenarios.Run(InPlaceUpdatesHeld);
        Scenarios.Run(InPlaceThenRedrawKeepsBoth);
        Scenarios.Run(AskedPartsReplaceHeld);
        Scenarios.Run(ExitsClearFirst);
        Scenarios.Run(ActorGoneLeavesFirst);
    }

    private const int You = 201;
    private const nint YourAddress = 0x10000;

    private static readonly LookActor YourActor = new(You, YourAddress);

    /// <summary>The fake's actors' look: a Midlander woman, face 1, hair 5, hair colour 20.</summary>
    private static ActorLook Look() => AppearanceScenarios.Look();

    private static ActorLook With(ActorLook look, int index, byte value)
    {
        var bytes = (byte[])look.Customize.Clone();
        bytes[index] = value;
        return look with { Customize = bytes };
    }

    private static ActorLook WithGear(ActorLook look, int slot, LookGear gear)
    {
        var all = (LookGear[])look.Gear.Clone();
        all[slot] = gear;
        return look with { Gear = all };
    }

    private static LookFields Bytes(params int[] indices) => indices.Aggregate(LookFields.None, (fields, index) => fields | LookBits.CustomizeByte(index));

    /// <summary>The fakes with the table's switch written into the game's call list, so its order against the game calls shows.</summary>
    private static (FakeGame Game, ActorAppearances Looks, List<LookOverride[]> Switches) Make()
    {
        var game = new FakeGame();
        game.Add(You, YourAddress);
        var switches = new List<LookOverride[]>();
        var looks = new ActorAppearances(game, null, snapshot =>
        {
            switches.Add(snapshot);
            game.Calls.Add($"Overrides {snapshot.Length}");
        });
        return (game, looks, switches);
    }

    private static void TableAddsAndMerges()
    {
        var table = new LookOverrides();
        var race = With(Look(), ActorLook.Race, 2);
        var entry = table.Register(YourActor, race, Bytes(ActorLook.Race) | LookFields.Alpha | LookFields.HatHidden)!;
        Check(entry.Fields == Bytes(ActorLook.Race), "Register: only the parts an entry keeps (no alpha, no toggle)");
        Check(entry.Values.Customize[ActorLook.Race] == 2 && table.Count == 1, "Register: the values taken");
        var gear = WithGear(Look(), 3, new LookGear(9, 2, 4, 5));
        var merged = table.Register(YourActor, gear, LookBits.GearSlot(3) | LookFields.Weapons)!;
        Check(merged.Fields == (Bytes(ActorLook.Race) | LookBits.GearSlot(3) | LookFields.Weapons), "A second register adds its parts");
        Check(merged.Values.Customize[ActorLook.Race] == 2 && merged.Values.Gear[3] == new LookGear(9, 2, 4, 5),
            "The parts held before keep their values; the new ones take theirs, dyes with them");
        Check(merged.Replayed == (Bytes(ActorLook.Race) | LookBits.GearSlot(3)), "Replayed: the weapons are held, not replayed");
        Check(table.Register(YourActor, Look(), LookFields.Alpha) == merged && table.Find(You) == merged, "A register with nothing it keeps changes nothing");
        var other = new LookActor(You, YourAddress + 0x8000);
        var fresh = table.Register(other, Look(), LookBits.CustomizeByte(LookFiles.Hairstyle))!;
        Check(fresh.Actor == other && fresh.Fields == LookBits.CustomizeByte(LookFiles.Hairstyle) && table.Count == 1,
            "Another actor at the index starts its own entry, the old one dropped");
        Check(table.Register(new LookActor(202, 0x20000), Look(), LookFields.ModelId) != null && table.Snapshot.Select(item => item.Actor.ObjectIndex).SequenceEqual([201, 202]),
            "The snapshot lists the entries by object index");
    }

    private static void TableUpdatesOnlyHeld()
    {
        var table = new LookOverrides();
        table.Register(YourActor, With(Look(), ActorLook.Face, 3), Bytes(ActorLook.Face));
        var later = With(With(Look(), ActorLook.Face, 4), LookFiles.Hairstyle, 9);
        Check(table.Update(YourActor, later, Bytes(ActorLook.Face, LookFiles.Hairstyle)), "Update: a part held changes");
        var entry = table.Find(You)!;
        Check(entry.Values.Customize[ActorLook.Face] == 4 && entry.Fields == Bytes(ActorLook.Face), "Update: the face held takes the new value; the hair isn't added");
        Check(!table.Update(YourActor, later, Bytes(LookFiles.Hairstyle)), "Update of parts not held: nothing");
        Check(!table.Update(new LookActor(You, YourAddress + 1), later, Bytes(ActorLook.Face)), "Update from another actor at the index: nothing");
        Check(!table.Update(new LookActor(202, 0x20000), later, Bytes(ActorLook.Face)), "Update of an actor without an entry: nothing");
        Check(table.Find(You)!.Values.Customize[ActorLook.Face] == 4, "The entry is as the first update left it");
    }

    private static void TableRemovesAndClears()
    {
        var table = new LookOverrides();
        table.Register(YourActor, Look(), LookFields.ModelId);
        table.Register(new LookActor(202, 0x20000), Look(), LookFields.ModelId);
        Check(table.Remove(You) && table.Find(You) == null && table.Count == 1, "Remove: that actor's entry only");
        Check(!table.Remove(You), "Remove of an index without an entry: nothing");
        Check(table.Clear() == 1 && table.Count == 0 && table.Snapshot.Length == 0, "Clear: every entry, the count given");
        Check(table.Clear() == 0, "Clear of an empty table: none");
    }

    private static void TableRefusesOutsideRange()
    {
        var table = new LookOverrides();
        foreach (var index in new[] { 0, 1, 199, 440, -1 })
            Check(table.Register(new LookActor(index, 0x900), Look(), LookFields.ModelId) == null, $"Object {index}: never in the table");
        Check(table.Count == 0, "The table stays empty");
        Check(table.Register(new LookActor(200, 0x900), Look(), LookFields.ModelId) != null && table.Remove(200), "Object 200 (your copy at a crowded spot): in the table");
        Check(table.Register(new LookActor(439, 0x900), Look(), LookFields.ModelId) != null, "Object 439: in the table");
    }

    private static void HooksOnWhileNotEmpty()
    {
        var switches = new List<LookOverride[]>();
        var table = new LookOverrides(switches.Add);
        Check(!LookOverrides.WantsHooks(table.Snapshot), "An empty table: hooks off");
        table.Register(YourActor, Look(), LookFields.ModelId);
        Check(switches.Count == 1 && LookOverrides.WantsHooks(switches[^1]), "The first entry: hooks on");
        table.Register(new LookActor(202, 0x20000), Look(), LookFields.ModelId);
        table.Remove(You);
        Check(switches.Count == 3 && LookOverrides.WantsHooks(switches[^1]), "One entry left: still on");
        table.Remove(202);
        Check(switches.Count == 4 && !LookOverrides.WantsHooks(switches[^1]), "The last entry gone: hooks off");
        table.Remove(202);
        table.Clear();
        table.Register(YourActor, Look(), LookFields.Alpha);
        Check(switches.Count == 4, "Nothing changed: no new snapshot");
        table.Register(YourActor, Look(), LookFields.ModelId);
        table.Clear();
        Check(switches.Count == 6 && !LookOverrides.WantsHooks(switches[^1]) && switches[^2].Length == 1, "Clear: one snapshot, empty, hooks off");
        Check(LookOverrides.WantsHooks([new LookOverride(YourActor, Look(), LookFields.None)]), "On exactly when the snapshot holds an entry");
    }

    private static (uint Model, byte[] Customize, LookGear[] Gear) Game()
    {
        var look = Look();
        return (0, (byte[])look.Customize.Clone(), (LookGear[])look.Gear.Clone());
    }

    private static void ReplayOnlyHeld()
    {
        var ours = WithGear(With(With(Look(), ActorLook.Race, 2), ActorLook.Tribe, 3), 1, new LookGear(55, 3, 7, 8)) with { ModelId = 9, Alpha = 0.2f };
        ours = ours with { Weapons = [new LookWeapon(9999, 1, 1, 0, 0), ours.Weapons[1]] };
        var entry = new LookOverride(YourActor, ours, Bytes(ActorLook.Race, ActorLook.Tribe) | LookBits.GearSlot(1) | LookFields.ModelId | LookFields.Weapons | LookFields.Alpha);
        var (model, customize, gear) = Game();
        // The game passed Glamourer's hair colour and another face: not ours, so they stay.
        customize[10] = 33;
        customize[ActorLook.Face] = 2;
        var (written, differed) = LookReplay.Apply(entry, ref model, customize, gear, false);
        Check(customize[ActorLook.Race] == 2 && customize[ActorLook.Tribe] == 3 && gear[1] == new LookGear(55, 3, 7, 8) && model == 9,
            "The parts held are written: race, tribe, the body with its dyes, the model id");
        Check(customize[10] == 33 && customize[ActorLook.Face] == 2 && customize[LookFiles.Hairstyle] == 5, "Every customize byte not held stays as the game passed it");
        Check(gear.Where((_, slot) => slot != 1).SequenceEqual(Look().Gear.Where((_, slot) => slot != 1)), "Every other gear slot stays as the game passed it");
        Check(written == (Bytes(ActorLook.Race, ActorLook.Tribe) | LookBits.GearSlot(1) | LookFields.ModelId), "Written: only the carried parts held (no weapons, no alpha)");
        Check(differed == written, "Each differed from what the game passed");
        var (written2, differed2) = LookReplay.Apply(entry, ref model, customize, gear, false);
        Check(written2 == written && differed2 == LookFields.None, "A second replay writes the same and changes nothing");
        Check(LookReplay.Apply(entry, ref model, customize.AsSpan(0, 3), gear.AsSpan(0, 1), false).Written == (Bytes(ActorLook.Race) | LookFields.ModelId),
            "Short arguments: only what they hold");
    }

    private static void ReplayHeadYields()
    {
        var entry = new LookOverride(YourActor, WithGear(WithGear(Look(), 0, new LookGear(70, 1, 0, 0)), 4, new LookGear(71, 1, 0, 0)), LookBits.GearSlot(0) | LookBits.GearSlot(4));
        var (model, customize, gear) = Game();
        gear[0] = default;
        var (written, _) = LookReplay.Apply(entry, ref model, customize, gear, true);
        Check(gear[0] == default && gear[4].Id == 71 && written == LookBits.GearSlot(4), "The head yields to what the game passed; the feet are replayed");
        LookReplay.Apply(entry, ref model, customize, gear, false);
        Check(gear[0].Id == 70, "Not yielding: the head is replayed");
    }

    private static void ReplayGuard()
    {
        foreach (var index in new[] { 0, 199, 440 })
        {
            var entry = new LookOverride(new LookActor(index, 0x900), With(Look(), ActorLook.Race, 2) with { ModelId = 5 }, LookFields.Customize | LookFields.Gear | LookFields.ModelId);
            var (model, customize, gear) = Game();
            var before = ((byte[])customize.Clone(), (LookGear[])gear.Clone());
            Check(LookReplay.Apply(entry, ref model, customize, gear, false) == (LookFields.None, LookFields.None) && model == 0
                && customize.SequenceEqual(before.Item1) && gear.SequenceEqual(before.Item2), $"Object {index}: nothing replayed");
        }
    }

    private static void DataIds()
    {
        var expected = new[] { 101, 201, 301, 401, 501, 601, 501, 601, 1101, 1201, 1101, 1201, 701, 801, 701, 801, 901, 1001, 901, 1001, 1301, 1401, 1301, 1401,
            1501, 1601, 1501, 1601, 1701, 1801, 1701, 1801 };
        var got = new List<int>();
        for (byte tribe = 1; tribe <= 16; tribe++)
        {
            got.Add(LookFiles.DataId(tribe, LookSanitizer.Masculine));
            got.Add(LookFiles.DataId(tribe, LookSanitizer.Feminine));
        }
        Check(got.SequenceEqual(expected), $"The model folders per tribe and sex are Ktisis's (got {string.Join(", ", got)})");
    }

    private static void FilePaths()
    {
        Check(LookFiles.FacePath(201, 1) == "chara/human/c0201/obj/face/f0001/model/c0201f0001_fac.mdl", "The face model path");
        Check(LookFiles.HairPath(1801, 105) == "chara/human/c1801/obj/hair/h0105/model/c1801h0105_hir.mdl", "The hair model path");
    }

    /// <summary>The game's files of the 2026-12-04 probe for the folders the scenarios use: faces and a few hairs.</summary>
    private static Func<string, bool> Files()
    {
        var files = new HashSet<string>();
        foreach (var face in new[] { 1, 2, 3, 4, 5, 91, 92 })
            files.Add(LookFiles.FacePath(201, face));
        foreach (var face in new[] { 101, 102, 103, 104, 201, 202 })
            files.Add(LookFiles.FacePath(401, face));
        foreach (var face in new[] { 5, 6, 7, 8, 201 })
            files.Add(LookFiles.FacePath(1601, face));
        foreach (var hair in new[] { 1, 2, 3, 4, 5, 6 })
            files.Add(LookFiles.HairPath(201, hair));
        foreach (var hair in new[] { 1, 2, 3, 4, 5 })
            files.Add(LookFiles.HairPath(401, hair));
        foreach (var hair in new[] { 9, 10, 11 })
            files.Add(LookFiles.HairPath(1601, hair));
        return files.Contains;
    }

    private static void FileRefusals()
    {
        var exists = Files();
        var midlander = Look().Customize;
        Check(LookFiles.Problem(midlander, Bytes(ActorLook.Face), 0, exists) == null, "A Midlander woman's face 1: there");
        Check(LookFiles.Problem(With(Look(), ActorLook.Face, 9).Customize, Bytes(ActorLook.Face), 0, exists) is { } nine && nine.Contains("Face 9") && nine.Contains("doesn't exist for this tribe and sex"),
            "Face 9: refused, the folder named");
        var highlander = With(Look(), ActorLook.Tribe, 2).Customize;
        Check(LookFiles.Problem(highlander, Bytes(ActorLook.Tribe), 0, exists) == null, "A Highlander woman's face 1: there through f0101 (the game's faces are 1 to 4)");
        Check(LookFiles.Problem(With(With(Look(), ActorLook.Tribe, 2), ActorLook.Face, 101).Customize, Bytes(ActorLook.Face), 0, exists) == null, "Face 101 itself: there");
        Check(LookFiles.Problem(With(With(Look(), ActorLook.Tribe, 2), ActorLook.Face, 5).Customize, Bytes(ActorLook.Face), 0, exists) != null,
            "A Highlander's face 5: neither f0005 nor f0105, refused");
        var hrothgar = With(With(Look(), ActorLook.Race, LookSanitizer.Hrothgar), ActorLook.Tribe, 13);
        Check(LookFiles.Problem(hrothgar.Customize, Bytes(ActorLook.Race, ActorLook.Tribe), 0, exists) is { } woman && woman.Contains("doesn't exist for this tribe and sex"),
            "A Hrothgar woman with face 1: refused (her faces are 5 to 8)");
        var fitted = With(With(hrothgar, ActorLook.Face, 5), LookFiles.Hairstyle, 9).Customize;
        Check(LookFiles.Problem(fitted, Bytes(ActorLook.Race, ActorLook.Tribe, ActorLook.Face, LookFiles.Hairstyle), 0, exists) == null,
            "With face 5 and hair 9: there");
        Check(LookFiles.Problem(With(With(hrothgar, ActorLook.Face, 5), LookFiles.Hairstyle, 5).Customize, Bytes(ActorLook.Race), 0, exists) is { } hair
            && hair.StartsWith("Hairstyle 5"), "Her hair 5: refused");
        Check(LookFiles.Problem(With(Look(), LookFiles.Hairstyle, 7).Customize, Bytes(LookFiles.Hairstyle), 0, exists) != null, "A hair with no model, asked for: refused");
        Check(LookFiles.Problem(With(Look(), LookFiles.Hairstyle, 7).Customize, Bytes(ActorLook.Face), 0, exists) == null, "The hair isn't checked for a face change");
        Check(LookFiles.Problem(With(Look(), ActorLook.Face, 9).Customize, Bytes(LookFiles.Hairstyle), 0, exists) == null, "The face isn't checked for a hair change");
        Check(LookFiles.Problem(With(Look(), ActorLook.Face, 9).Customize, Bytes(10) | LookFields.Gear, 0, exists) == null, "Not asked for: no check");
        Check(LookFiles.Problem(With(Look(), ActorLook.Face, 9).Customize, Bytes(ActorLook.Face), 3, exists) == null, "Model id 3 (not a player race): no check");
        Check(LookFiles.Problem(With(Look(), ActorLook.Race, 0).Customize, Bytes(ActorLook.Face), 0, _ => false) == null, "Race 0 (an NPC's customize): no check");
    }

    private static void SetRefusesMissingFiles()
    {
        var (game, looks, switches) = Make();
        game.Files = [LookFiles.FacePath(201, 1), LookFiles.HairPath(201, 5)];
        var (outcome, problem) = looks.Set(You, With(Look(), ActorLook.Face, 9), Bytes(ActorLook.Face));
        Check(outcome == null && problem!.Contains("Face 9"), "A face with no model: refused with a note");
        Check(game.Calls.Count == 0 && looks.Baseline.Count == 0 && switches.Count == 0, "Nothing written, no baseline, no override");
        Check(looks.Set(You, With(Look(), LookFiles.Hairstyle, 6), Bytes(LookFiles.Hairstyle)).Problem!.Contains("Hairstyle 6"), "A hair with no model: refused");
        game.Files.Add(LookFiles.HairPath(201, 6));
        Check(looks.Set(You, With(Look(), LookFiles.Hairstyle, 6), Bytes(LookFiles.Hairstyle)).Problem == null, "Its file there: set");
    }

    private static void RedrawRegisters()
    {
        var (game, looks, switches) = Make();
        var actor = game.Actors[You];
        // Glamourer drew another hair colour; the redraw writes it into DrawData, but it isn't ours to replay.
        actor.DrawnCustomize = With(Look(), 10, 33).Customize;
        var target = With(actor.Drawn, ActorLook.Race, LookSanitizer.Elezen) with { Weapons = [new LookWeapon(3001, 2, 1, 0, 0), actor.Drawn.Weapons[1]], Alpha = 0.5f };
        looks.Set(You, target, Bytes(ActorLook.Race) | LookFields.Weapons | LookFields.Alpha);
        var entry = looks.Overrides.Find(You)!;
        Check(entry.Actor == YourActor && entry.Fields == (Bytes(ActorLook.Race, ActorLook.Tribe) | LookBits.WeaponSlot(0)),
            "A redraw registers the parts it changed: race, the tribe made to fit, the main hand; not the alpha");
        Check(entry.Values.Customize[ActorLook.Tribe] == 3 && entry.Values.Weapons[0].Id == 3001, "With the values set");
        Check((entry.Fields & LookBits.CustomizeByte(10)) == 0 && actor.Data.Customize[10] == 33, "Glamourer's hair colour went into DrawData but isn't in the table");
        Check(game.Calls.IndexOf("Overrides 1") < game.Calls.IndexOf("DisableDraw 201") && switches.Count == 1, "The table (hooks on) before the disable");
        var (game2, looks2, switches2) = Make();
        looks2.Set(You, With(Look(), LookFiles.Hairstyle, 6), Bytes(LookFiles.Hairstyle));
        Check(looks2.Overrides.Find(You)?.Fields == Bytes(LookFiles.Hairstyle) && switches2.Count == 1 && game2.Count("DisableDraw 201") == 0,
            "An in place set: its change held too, for a later redraw");
        game2.UpdateAnswer = false;
        looks2.Set(You, With(game2.Actors[You].Drawn, 8, 4), Bytes(8));
        Check(looks2.Overrides.Find(You)?.Fields == Bytes(LookFiles.Hairstyle, 8), "UpdateDrawData refused: the redraw registers its change");
        var (game3, looks3, _) = Make();
        looks3.Set(You, Look(), LookFields.None, forceRedraw: true);
        Check(game3.Count("DisableDraw 201") == 1 && looks3.Overrides.Count == 0, "A forced redraw that changes nothing: nothing in the table");
        var (_, looks4, _) = Make();
        looks4.Set(You, Look() with { ModelId = 7 }, LookFields.ModelId);
        Check(looks4.Overrides.Find(You)?.Fields == LookFields.ModelId && looks4.Overrides.Find(You)!.Values.ModelId == 7, "A model id: registered");
    }

    private static void InPlaceUpdatesHeld()
    {
        var (game, looks, _) = Make();
        looks.Set(You, With(Look(), ActorLook.Face, 3), Bytes(ActorLook.Face));
        looks.Step();
        looks.Step();
        looks.Step();
        Check(looks.Overrides.Find(You)?.Fields == Bytes(ActorLook.Face), "The face redrew and is held");
        // Gear in place on a slot not held, then a face redraw again, then the hair in place.
        looks.Set(You, WithGear(game.Actors[You].Drawn, 2, new LookGear(8, 1, 0, 0)), LookBits.GearSlot(2));
        Check(looks.Overrides.Find(You)?.Fields == (Bytes(ActorLook.Face) | LookBits.GearSlot(2)), "Gear in place on a slot not held: added");
        looks.Set(You, With(game.Actors[You].Drawn, ActorLook.Face, 4), Bytes(ActorLook.Face));
        looks.Step();
        looks.Step();
        looks.Step();
        Check(looks.Overrides.Find(You)!.Values.Customize[ActorLook.Face] == 4, "A second redraw of the face: the table holds the newer face");
        var (game2, looks2, _) = Make();
        // A redraw of race takes the hair along only when the set changes it; then an in place hair change must update the held hair.
        looks2.Set(You, With(With(Look(), ActorLook.Race, LookSanitizer.Elezen), LookFiles.Hairstyle, 3), Bytes(ActorLook.Race, LookFiles.Hairstyle));
        looks2.Step();
        looks2.Step();
        looks2.Step();
        Check(looks2.Overrides.Find(You)!.Values.Customize[LookFiles.Hairstyle] == 3, "The race redraw holds the hair it changed");
        looks2.Set(You, With(game2.Actors[You].Drawn, LookFiles.Hairstyle, 4), Bytes(LookFiles.Hairstyle));
        Check(game2.Count("UpdateCustomize 201") == 1 && looks2.Overrides.Find(You)!.Values.Customize[LookFiles.Hairstyle] == 4,
            "The hair changed in place: the held hair updated, so the next redraw doesn't put the old one back");
    }

    /// <summary>
    /// The 2026-12-05 round on 201: Height 60, skin colour 30 and right eye 40 set in place, then Face 3 with a head and body by a redraw; the
    /// redraw drew Glamourer's 50, 17 and 34 because the table held only the redrawing set's parts. Every part changed is held and replayed.
    /// </summary>
    private static void InPlaceThenRedrawKeepsBoth()
    {
        const int height = 3, skin = 8, rightEye = 9;
        var (game, looks, _) = Make();
        looks.Set(You, With(With(With(Look(), height, 60), skin, 30), rightEye, 40), Bytes(height, skin, rightEye));
        Check(game.Count("UpdateCustomize 201") == 1 && game.Count("DisableDraw 201") == 0, "Height, skin and eye: in place");
        Check(looks.Overrides.Find(You) is { } held && held.Fields == Bytes(height, skin, rightEye) && held.Values.Customize[height] == 60,
            "The in place change is held already");
        var redraw = WithGear(WithGear(With(game.Actors[You].Drawn, ActorLook.Face, 3), 0, new LookGear(6121, 12, 0, 0)), 1, new LookGear(279, 1, 0, 0));
        looks.Set(You, redraw, Bytes(ActorLook.Face) | LookBits.GearSlot(0) | LookBits.GearSlot(1));
        var entry = looks.Overrides.Find(You)!;
        Check(entry.Fields == (Bytes(height, skin, rightEye, ActorLook.Face) | LookBits.GearSlot(0) | LookBits.GearSlot(1)),
            "After the redraw the table holds the in place parts and the redrawn ones");
        // Glamourer's look as the create call passed it at the next redraw.
        var (model, customize, gear) = Game();
        customize[height] = 50;
        customize[skin] = 17;
        customize[rightEye] = 34;
        LookReplay.Apply(entry, ref model, customize, gear, false);
        Check(customize[height] == 60 && customize[skin] == 30 && customize[rightEye] == 40 && customize[ActorLook.Face] == 3 && gear[1].Id == 279,
            "The replay writes the in place values with the redrawn ones");
        looks.Step();
        looks.Step();
        looks.Step();
        looks.Set(You, WithGear(game.Actors[You].Drawn, 2, new LookGear(8, 1, 0, 0)), LookBits.GearSlot(2));
        Check((looks.Overrides.Find(You)!.Fields & LookBits.GearSlot(2)) != 0 && looks.Overrides.Find(You)!.Values.Gear[2].Id == 8,
            "Gear in place on a slot not held: added too");
    }

    /// <summary>
    /// The 2026-12-05 round: an NPC's gear by a redraw, then a .chara file whose body is 0; the table kept the NPC's body because the file's
    /// body equalled what was drawn then, so it wasn't a change. A set replaces every held part it asks for, changed or not, even when
    /// nothing changed at all; a part it asks for that isn't held stays out.
    /// </summary>
    private static void AskedPartsReplaceHeld()
    {
        var (game, looks, _) = Make();
        var npc = WithGear(WithGear(With(Look(), ActorLook.Face, 3), 1, new LookGear(9049, 1, 0, 0)), 2, new LookGear(5, 139, 0, 0));
        looks.Set(You, npc, Bytes(ActorLook.Face) | LookBits.GearSlot(1) | LookBits.GearSlot(2));
        looks.Step();
        looks.Step();
        looks.Step();
        Check(looks.Overrides.Find(You)!.Values.Gear[1].Id == 9049, "The NPC's body is held");
        // A redraw's read comes early: the body reads 0, as the file's does.
        var actor = game.Actors[You];
        actor.DrawnGear = [.. actor.DrawnGear.Select((gear, slot) => slot == 1 ? default : gear)];
        var file = WithGear(With(actor.Drawn, ActorLook.Face, 4), 2, new LookGear(16, 104, 0, 0));
        looks.Set(You, file, Bytes(ActorLook.Face) | LookBits.GearSlot(1) | LookBits.GearSlot(2) | LookBits.GearSlot(3));
        var entry = looks.Overrides.Find(You)!;
        Check(entry.Values.Gear[1] == default && entry.Values.Gear[2].Id == 16 && entry.Values.Customize[ActorLook.Face] == 4,
            "The file's body 0 replaces the NPC's though it wasn't a change; the hands and face changed");
        Check((entry.Fields & LookBits.GearSlot(3)) == 0, "The legs, asked for, unchanged and not held: not added");
        looks.Step();
        looks.Step();
        looks.Step();
        actor.DrawnGear = [.. actor.DrawnGear.Select((gear, slot) => slot == 2 ? new LookGear(5, 139, 0, 0) : gear)];
        var (outcome, _) = looks.Set(You, WithGear(actor.Drawn, 2, new LookGear(5, 139, 0, 0)), LookBits.GearSlot(2));
        Check(outcome?.Path == "nothing changed" && looks.Overrides.Find(You)!.Values.Gear[2] == new LookGear(5, 139, 0, 0),
            "A set that changes nothing still replaces the held part it asks for");
    }

    private static void ExitsClearFirst()
    {
        foreach (var exit in new[] { LookExit.GPoseEnded, LookExit.Unload, LookExit.UnloadWithoutPenumbra, LookExit.ZoneChanged, LookExit.Logout })
        {
            var (game, looks, switches) = Make();
            looks.Set(You, With(Look(), ActorLook.Face, 3), Bytes(ActorLook.Face));
            looks.Step();
            looks.Step();
            looks.Step();
            game.Calls.Clear();
            looks.Exit(exit);
            Check(looks.Overrides.Count == 0 && !LookOverrides.WantsHooks(switches[^1]), $"{exit}: the table empty, the hooks off");
            Check(game.Calls.Count > 0 && game.Calls[0] == "Overrides 0", $"{exit}: emptied before any game call ({string.Join(", ", game.Calls)})");
        }
        var (game2, looks2, switches2) = Make();
        looks2.Set(You, With(Look(), ActorLook.Face, 3), Bytes(ActorLook.Face));
        looks2.Exit(LookExit.UnloadWithoutPenumbra);
        Check(game2.Calls.IndexOf("Overrides 0") < game2.Calls.LastIndexOf("EnableDraw 201") && game2.Calls.IndexOf("Overrides 0") < game2.Calls.LastIndexOf("WriteData 201"),
            "A redraw under way at the unload: the table emptied before its enable and the put back");
        var count = switches2.Count;
        looks2.Exit(LookExit.Unload);
        Check(switches2.Count == count, "An exit with an empty table: no switch");
    }

    private static void ActorGoneLeavesFirst()
    {
        var (game, looks, _) = Make();
        game.Add(202, 0x20000);
        looks.Set(You, With(Look(), ActorLook.Face, 3), Bytes(ActorLook.Face));
        looks.Set(202, With(Look(), ActorLook.Face, 3), Bytes(ActorLook.Face));
        game.Calls.Clear();
        looks.ActorGone(You);
        Check(game.Calls.SequenceEqual(["Overrides 1", "EnableDraw 201"]), "The actor leaves the table before the enable that finishes its redraw");
        Check(looks.Overrides.Find(You) == null && looks.Overrides.Find(202) != null, "Only that actor's entry goes");
        looks.ActorGone(202);
        Check(looks.Overrides.Count == 0 && game.Calls.Contains("Overrides 0"), "The last one gone: the hooks off");
    }
}
