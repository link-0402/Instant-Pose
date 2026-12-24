using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.Assertions;

namespace InstantPose.Tests;

/// <summary>
/// The appearance foundation (P7.1) on a fake game: the look's diff and merge; the plan (which parts go in place and which redraw, for a human
/// and another draw object, forced); Brio's sanitizer (tribe, sex, body type, Viera ears; Viera men and Hrothgar women allowed; only when asked);
/// the 201 guard (0, 200, 440, untracked, a changed address, out of GPose: refused with no game call); the setter (in place, the
/// <c>UpdateDrawData</c> refusal falling back to a redraw, a redraw writing the whole drawn look into <c>DrawData</c>, its frames: the wait for
/// <c>IsReadyToDraw</c>, the time-out, the toggles set again); the baseline (first touch kept, only touched parts back, the same actor only,
/// <c>DrawData</c> back as first read); the exits (unload by Penumbra or back to back; GPose's end, zone change and logout
/// forgetting, our spawns left, a disabled actor enabled exactly once, an actor going).
/// </summary>
internal static class AppearanceScenarios
{
    public static void Run()
    {
        Scenarios.Run(DiffAndMerge);
        Scenarios.Run(PlanHuman);
        Scenarios.Run(PlanOther);
        Scenarios.Run(SanitizerFits);
        Scenarios.Run(SanitizerRefuses);
        Scenarios.Run(SanitizerOnlyWhenAsked);
        Scenarios.Run(GuardRefuses);
        Scenarios.Run(SetInPlace);
        Scenarios.Run(HatShownAgain);
        Scenarios.Run(HatVetoed);
        Scenarios.Run(HatHiddenByPlugin);
        Scenarios.Run(HatChangedUnderPlugin);
        Scenarios.Run(HatPickedUnderPlugin);
        Scenarios.Run(HatShownJustNow);
        Scenarios.Run(LookPutOver);
        Scenarios.Run(SetNothing);
        Scenarios.Run(UpdateRefusedRedraws);
        Scenarios.Run(RedrawWritesDrawnLook);
        Scenarios.Run(RedrawFrames);
        Scenarios.Run(RedrawTimesOut);
        Scenarios.Run(RedrawBlocksSet);
        Scenarios.Run(FirstTouchKept);
        Scenarios.Run(RestoresOnlyTouched);
        Scenarios.Run(RestoresDataAsFound);
        Scenarios.Run(SameActorOnly);
        Scenarios.Run(ExitWhileWaitingForDraw);
        Scenarios.Run(RestoreFallsBackToRedraw);
        Scenarios.Run(RestoreTogglesFirst);
        Scenarios.Run(UnloadRoutes);
        Scenarios.Run(ZoneChangeForgets);
        Scenarios.Run(SpawnsLeft);
        Scenarios.Run(UnloadEnablesOnce);
        Scenarios.Run(ActorGoing);
        Scenarios.Run(StepOutsideGPose);
        Scenarios.Run(ValuesRefused);
    }

    private const int You = 201;
    private const nint YourAddress = 0x10000;

    /// <summary>A Midlander woman: race 1, sex 1, body type 1, height 50, tribe 1, face 1, hair 5, skin 3, eyes 7, hair colour 20.</summary>
    private static byte[] Customize()
    {
        var bytes = new byte[ActorLook.CustomizeSize];
        bytes[ActorLook.Race] = 1;
        bytes[ActorLook.Sex] = 1;
        bytes[ActorLook.BodyType] = 1;
        bytes[3] = 50;
        bytes[ActorLook.Tribe] = 1;
        bytes[ActorLook.Face] = 1;
        bytes[6] = 5;
        bytes[8] = 3;
        bytes[9] = 7;
        bytes[10] = 20;
        bytes[15] = 7;
        return bytes;
    }

    internal static ActorLook Look() => new()
    {
        Customize = Customize(),
        Gear = [.. Enumerable.Range(0, ActorLook.GearSlots).Select(slot => new LookGear((ushort)(100 + slot), 1, 0, 0))],
        Weapons = [new LookWeapon(2001, 5, 1, 0, 0), new LookWeapon(0, 0, 0, 0, 0)],
        Glasses = [0, 0],
        Alpha = 1,
    };

    private static ActorLook WithByte(ActorLook look, int index, byte value)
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

    /// <summary>One actor of the fake: what <c>DrawData</c> holds (and the parts kept once), and a human's drawn customize and gear.</summary>
    internal sealed class FakeActor(nint address, ActorLook data, bool human)
    {
        public nint Address = address;
        public ActorLook Data = data;
        public byte[] DrawnCustomize = data.Customize;
        public LookGear[] DrawnGear = data.Gear;
        public bool Human = human;
        public nint DrawObject = address + 0x100;
        public bool Disabled;

        public ActorLook Drawn => Human ? Data with { Customize = DrawnCustomize, Gear = DrawnGear } : Data;

        /// <summary>A redraw: a new draw object rebuilt from DrawData.</summary>
        public void Rebuild()
        {
            DrawnCustomize = Data.Customize;
            DrawnGear = Data.Gear;
            if (Data.HatHidden)
                DrawHead(default);
            DrawObject += 0x1000;
        }

        /// <summary>The head slot drawn: as the game draws it, empty while the hat is hidden.</summary>
        public void DrawHead(LookGear head)
        {
            DrawnGear = (LookGear[])DrawnGear.Clone();
            DrawnGear[GearSlot.Head] = head;
        }
    }

    /// <summary>A game with actors by object index, the tracked ones, GPose, and every call made.</summary>
    internal sealed class FakeGame : IAppearanceGame
    {
        public readonly Dictionary<int, FakeActor> Actors = [];
        public readonly HashSet<int> Untracked = [];
        // The address the tracker names for an index, where it differs from the object table's.
        public readonly Dictionary<int, nint> TrackedAt = [];
        public readonly List<string> Calls = [];
        public bool InGPose { get; set; } = true;
        public bool UpdateAnswer = true;
        public bool Ready = true;
        public bool PenumbraThere = true;
        // Whether an enable makes the new draw object at once.
        public bool DrawsOnEnable = true;
        public bool VetoesHat;

        public FakeActor Add(int index, nint address, ActorLook? data = null, bool human = true) => Actors[index] = new FakeActor(address, data ?? Look(), human);

        public LookActor? Tracked(int objectIndex) =>
            Untracked.Contains(objectIndex) ? null
            : TrackedAt.TryGetValue(objectIndex, out var address) ? new LookActor(objectIndex, address)
            : Actors.TryGetValue(objectIndex, out var actor) ? new LookActor(objectIndex, actor.Address)
            : null;

        public bool Exists(LookActor actor) => Actors.TryGetValue(actor.ObjectIndex, out var held) && held.Address == actor.Address;

        public LookRead? Read(LookActor actor) => Exists(actor) && At(actor) is var held
            ? new LookRead(held.Drawn, held.Data, held.Human, held.DrawObject, held.Disabled ? 1 : 0)
            : null;

        public bool UpdateCustomize(LookActor actor, byte[] customize)
        {
            Calls.Add($"UpdateCustomize {actor.ObjectIndex}");
            if (UpdateAnswer)
                At(actor).DrawnCustomize = (byte[])customize.Clone();
            return UpdateAnswer;
        }

        public bool SetGear(LookActor actor, int slot, LookGear gear)
        {
            Calls.Add($"SetGear {actor.ObjectIndex} {slot}");
            var held = At(actor);
            var all = (LookGear[])held.DrawnGear.Clone();
            all[slot] = gear;
            held.DrawnGear = all;
            return true;
        }

        public void SetWeapon(LookActor actor, int slot, LookWeapon weapon)
        {
            Calls.Add($"SetWeapon {actor.ObjectIndex} {slot}");
            var held = At(actor);
            var all = (LookWeapon[])held.Data.Weapons.Clone();
            all[slot] = weapon;
            held.Data = held.Data with { Weapons = all };
        }

        public void SetGlasses(LookActor actor, int slot, ushort id)
        {
            Calls.Add($"SetGlasses {actor.ObjectIndex} {slot}");
            var held = At(actor);
            var all = (ushort[])held.Data.Glasses.Clone();
            all[slot] = id;
            held.Data = held.Data with { Glasses = all };
        }

        public void SetHatHidden(LookActor actor, bool hidden, LookGear head)
        {
            Calls.Add($"SetHatHidden {actor.ObjectIndex} {hidden}");
            if (VetoesHat)
                return;
            At(actor).Data = At(actor).Data with { HatHidden = hidden };
            At(actor).DrawHead(hidden ? default : head);
        }

        public void SetVisor(LookActor actor, bool toggled)
        {
            Calls.Add($"SetVisor {actor.ObjectIndex} {toggled}");
            At(actor).Data = At(actor).Data with { VisorToggled = toggled };
        }

        public void SetWeaponHidden(LookActor actor, bool hidden)
        {
            Calls.Add($"SetWeaponHidden {actor.ObjectIndex} {hidden}");
            At(actor).Data = At(actor).Data with { WeaponHidden = hidden };
        }

        public void SetVieraEarsHidden(LookActor actor, bool hidden)
        {
            Calls.Add($"SetVieraEarsHidden {actor.ObjectIndex} {hidden}");
            At(actor).Data = At(actor).Data with { VieraEarsHidden = hidden };
        }

        public void SetAlpha(LookActor actor, float alpha)
        {
            Calls.Add($"SetAlpha {actor.ObjectIndex}");
            At(actor).Data = At(actor).Data with { Alpha = alpha };
        }

        public void WriteData(LookActor actor, ActorLook data)
        {
            Calls.Add($"WriteData {actor.ObjectIndex}");
            At(actor).Data = At(actor).Data.Merge(data, LookPlanner.Rebuilt);
        }

        public void DisableDraw(LookActor actor)
        {
            Calls.Add($"DisableDraw {actor.ObjectIndex}");
            At(actor).Disabled = true;
            At(actor).DrawObject = 0;
        }

        public bool IsReadyToDraw(LookActor actor) => Ready;

        public void EnableDraw(LookActor actor)
        {
            Calls.Add($"EnableDraw {actor.ObjectIndex}");
            var held = At(actor);
            held.Disabled = false;
            if (DrawsOnEnable)
                held.Rebuild();
        }

        public bool HasDrawObject(LookActor actor) => At(actor).DrawObject != 0;

        public bool PenumbraRedraw(LookActor actor)
        {
            if (!PenumbraThere)
                return false;
            Calls.Add($"PenumbraRedraw {actor.ObjectIndex}");
            At(actor).Rebuild();
            return true;
        }

        // The game's files; null: every file is there.
        public HashSet<string>? Files;

        public bool FileExists(string path) => Files == null || Files.Contains(path);

        public int Count(string call) => Calls.Count(made => made == call);

        // Every call is checked by the fake too: only an actor still at its index, inside the GPose range.
        private FakeActor At(LookActor actor)
        {
            if (!GPoseIndices.InRange(actor.ObjectIndex))
                throw new InvalidOperationException($"call on object {actor.ObjectIndex}");
            if (!Actors.TryGetValue(actor.ObjectIndex, out var held) || held.Address != actor.Address)
                throw new InvalidOperationException($"call on a stale actor {actor.ObjectIndex}");
            return held;
        }
    }

    private static (FakeGame Game, ActorAppearances Looks, List<string> Warnings) Make()
    {
        var game = new FakeGame();
        game.Add(You, YourAddress);
        var warnings = new List<string>();
        return (game, new ActorAppearances(game, warnings.Add), warnings);
    }

    private static void DiffAndMerge()
    {
        var look = Look();
        var other = WithGear(WithByte(look, 6, 9), 3, new LookGear(7, 2, 1, 0)) with { HatHidden = true, Alpha = 0.5f };
        var diff = look.Diff(other);
        Check(diff == (LookBits.CustomizeByte(6) | LookBits.GearSlot(3) | LookFields.HatHidden | LookFields.Alpha), "Diff: exactly the hair, the legs, the hat and the alpha");
        var merged = look.Merge(other, LookBits.CustomizeByte(6) | LookFields.Alpha);
        Check(merged.Customize[6] == 9 && merged.Alpha == 0.5f && merged.Gear[3] == look.Gear[3] && !merged.HatHidden, "Merge: only the parts asked for");
        Check(look.Customize[6] == 5, "Merge: the source look unchanged");
        Check(Look().Equals(Look()) && Look().GetHashCode() == Look().GetHashCode(), "Equal looks by value, with the same hash");
        Check(!look.Equals(other), "Different looks differ");
        Check((look with { Alpha = float.NaN }).Diff(look with { Alpha = float.NaN }) == LookFields.None, "A NaN alpha read twice is the same");
        Check(ActorLook.Describe(LookBits.CustomizeByte(0) | LookBits.GearSlot(9) | LookBits.WeaponSlot(1) | LookFields.ModelId) == "Race, LFinger, OffHand, ModelId",
            "Names in order: customize, gear, weapons, model id");
        Check(look.Problem == null && (look with { Glasses = [1] }).Problem != null, "A look with a wrong-sized array has a problem");
        Check((LookFields.All & ~(LookFields.Customize | LookFields.Gear | LookFields.Weapons | LookFields.Glasses | LookFields.Toggles | LookFields.ModelId | LookFields.Alpha)) == 0
            && LookBits.Alpha < 64, "Every part has its own bit inside 64");
    }

    private static void PlanHuman()
    {
        var hair = LookPlanner.Plan(LookBits.CustomizeByte(6), human: true);
        Check(!hair.Redraw && hair.InPlace == LookBits.CustomizeByte(6) && hair.AfterRedraw == LookFields.None, "Human hair: in place");
        foreach (var index in new[] { ActorLook.Race, ActorLook.Sex, ActorLook.BodyType, ActorLook.Tribe, ActorLook.Face })
        {
            var plan = LookPlanner.Plan(LookBits.CustomizeByte(index) | LookBits.CustomizeByte(6), human: true);
            Check(plan.Redraw && plan.RedrawCause == LookBits.CustomizeByte(index), $"Human {ActorLook.CustomizeNames[index]}: redraw, caused by it alone");
        }
        Check(!LookPlanner.Plan(LookFields.Gear, human: true).Redraw, "Human gear: in place (SetEquipmentSlotModel)");
        Check(LookPlanner.Plan(LookFields.ModelId, human: true).RedrawCause == LookFields.ModelId, "Model id: redraw");
        var direct = LookFields.Weapons | LookFields.Glasses | LookFields.Toggles | LookFields.Alpha;
        var inPlace = LookPlanner.Plan(direct, human: true);
        Check(!inPlace.Redraw && inPlace.InPlace == direct, "Weapons, glasses, toggles and alpha: in place");
        var both = LookPlanner.Plan(LookBits.CustomizeByte(ActorLook.Race) | direct, human: true);
        Check(both.Redraw && both.InPlace == LookFields.Alpha && both.AfterRedraw == LookFields.Toggles,
            "With a redraw only the alpha goes in place, the toggles after it");
        var forced = LookPlanner.Plan(LookBits.CustomizeByte(6), human: true, forceRedraw: true);
        Check(forced.Redraw && forced.RedrawCause == LookFields.None, "Forced: a redraw with no cause");
    }

    private static void PlanOther()
    {
        Check(LookPlanner.Plan(LookBits.CustomizeByte(6), human: false).RedrawCause == LookBits.CustomizeByte(6), "Not a human: customize redraws");
        Check(LookPlanner.Plan(LookBits.GearSlot(2), human: false).RedrawCause == LookBits.GearSlot(2), "Not a human: gear redraws");
        Check(!LookPlanner.Plan(LookFields.Weapons | LookFields.Alpha, human: false).Redraw, "Not a human: weapons and alpha in place");
    }

    private static string? Fit(byte[] customize, params int[] asked) =>
        LookSanitizer.Sanitize(customize, asked.Aggregate(LookFields.None, (fields, index) => fields | LookBits.CustomizeByte(index)));

    private static void SanitizerFits()
    {
        var toViera = Customize();
        toViera[ActorLook.Race] = LookSanitizer.Viera;
        toViera[ActorLook.TailShape] = 6;
        Check(Fit(toViera, ActorLook.Race) == null && toViera[ActorLook.Tribe] == 15 && toViera[ActorLook.TailShape] == 1,
            "A race change takes the race's first tribe, and Viera ears out of 1 to 4 become 1");
        var byTribe = Customize();
        byTribe[ActorLook.Tribe] = 12;
        Check(Fit(byTribe, ActorLook.Tribe) == null && byTribe[ActorLook.Race] == LookSanitizer.AuRa, "A tribe change takes its race (Xaela: Au Ra)");
        var old = Customize();
        old[ActorLook.BodyType] = LookSanitizer.Old;
        Check(Fit(old, ActorLook.BodyType) == null && old[ActorLook.BodyType] == LookSanitizer.Old, "Midlanders may be old");
        old[ActorLook.Race] = LookSanitizer.Miqote;
        Check(Fit(old, ActorLook.Race) == null && old[ActorLook.Tribe] == 7 && old[ActorLook.BodyType] == LookSanitizer.Normal,
            "A race change that the old body type doesn't fit takes Normal");
        var young = Customize();
        young[ActorLook.Race] = LookSanitizer.Miqote;
        young[ActorLook.Tribe] = 8;
        young[ActorLook.BodyType] = LookSanitizer.Young;
        Check(Fit(young, ActorLook.Race, ActorLook.Tribe, ActorLook.BodyType) == null, "A young Miqo'te woman is allowed");
        var hrothgar = Customize();
        hrothgar[ActorLook.Race] = LookSanitizer.Hrothgar;
        hrothgar[ActorLook.Sex] = LookSanitizer.Feminine;
        Check(Fit(hrothgar, ActorLook.Race, ActorLook.Sex) == null && hrothgar[ActorLook.Tribe] == 13 && hrothgar[ActorLook.Sex] == LookSanitizer.Feminine,
            "A Hrothgar woman is allowed (playable since 7.0)");
        var viera = Customize();
        viera[ActorLook.Race] = LookSanitizer.Viera;
        viera[ActorLook.Sex] = LookSanitizer.Masculine;
        viera[ActorLook.TailShape] = 3;
        Check(Fit(viera, ActorLook.Race, ActorLook.Sex) == null && viera[ActorLook.Sex] == LookSanitizer.Masculine && viera[ActorLook.TailShape] == 3,
            "A Viera man is allowed (playable since 6.0), his ears kept");
        Check(LookSanitizer.BodyTypes(9, LookSanitizer.Masculine).SequenceEqual(new[] { LookSanitizer.Normal }), "Roegadyn: Normal only");
        Check(LookSanitizer.BodyTypes(13, LookSanitizer.Feminine).SequenceEqual(new[] { LookSanitizer.Normal }), "Hrothgar: Normal only");
        Check(LookSanitizer.BodyTypes(3, LookSanitizer.Masculine).Length == 3 && LookSanitizer.BodyTypes(2, LookSanitizer.Feminine).Length == 1,
            "Elezen may be old or young; Highlanders not");
    }

    private static void SanitizerRefuses()
    {
        var both = Customize();
        both[ActorLook.Race] = LookSanitizer.Elezen;
        both[ActorLook.Tribe] = 15;
        Check(Fit(both, ActorLook.Race, ActorLook.Tribe) != null, "A race and a tribe asked for that don't fit: refused");
        var roe = Customize();
        roe[ActorLook.Race] = 5;
        roe[ActorLook.Tribe] = 9;
        roe[ActorLook.BodyType] = LookSanitizer.Old;
        Check(Fit(roe, ActorLook.Race, ActorLook.Tribe, ActorLook.BodyType) != null, "An old Roegadyn asked for: refused");
        var youngMan = Customize();
        youngMan[ActorLook.Race] = LookSanitizer.Miqote;
        youngMan[ActorLook.Sex] = LookSanitizer.Masculine;
        youngMan[ActorLook.BodyType] = LookSanitizer.Young;
        Check(Fit(youngMan, ActorLook.Race, ActorLook.Sex, ActorLook.BodyType) != null, "A young Miqo'te man asked for: refused");
        var ears = Customize();
        ears[ActorLook.Race] = LookSanitizer.Viera;
        ears[ActorLook.Tribe] = 16;
        ears[ActorLook.TailShape] = 5;
        Check(Fit(ears, ActorLook.TailShape) != null, "Viera ears 5 asked for: refused");
        ears[ActorLook.TailShape] = 0;
        Check(Fit(ears, ActorLook.TailShape) != null, "Viera ears 0 asked for: refused");
        var race = Customize();
        race[ActorLook.Race] = 9;
        Check(Fit(race, ActorLook.Race) is { } nine && nine.Contains("isn't a race"), "Race 9: refused as not a race");
        race[ActorLook.Race] = 0;
        Check(Fit(race, ActorLook.Race) != null, "Race 0: refused");
        var tribe = Customize();
        tribe[ActorLook.Tribe] = 17;
        Check(Fit(tribe, ActorLook.Tribe) != null, "Tribe 17: refused");
        var sex = Customize();
        sex[ActorLook.Sex] = 2;
        Check(Fit(sex, ActorLook.Sex) != null, "Sex 2: refused");
    }

    private static void SanitizerOnlyWhenAsked()
    {
        var npc = new byte[ActorLook.CustomizeSize];
        npc[ActorLook.Race] = 0;
        npc[ActorLook.BodyType] = 9;
        var before = (byte[])npc.Clone();
        Check(LookSanitizer.Sanitize(npc, LookBits.CustomizeByte(6) | LookFields.Gear) == null && npc.SequenceEqual(before),
            "A change that asks for none of race, sex, tribe, body type or ears leaves an NPC's customize alone");
        var (game, looks, _) = Make();
        game.Actors[You].Data = game.Actors[You].Data with { Customize = npc };
        game.Actors[You].DrawnCustomize = npc;
        var target = WithGear(game.Actors[You].Drawn, 0, new LookGear(5, 1, 0, 0));
        var (outcome, problem) = looks.Set(You, target, LookBits.GearSlot(0));
        Check(problem == null && outcome!.Changed == LookBits.GearSlot(0) && outcome.Fitted == LookFields.None, "A gear set on it changes the gear only");
    }

    private static void GuardRefuses()
    {
        var (game, looks, _) = Make();
        foreach (var index in new[] { 0, 1, 199, 440, -1 })
        {
            game.Add(index, 0x900 + index);
            var (outcome, problem) = looks.Set(index, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6));
            Check(outcome == null && problem != null && problem.Contains("never"), $"Object {index}: refused as not a GPose actor");
        }
        Check(looks.Set(200, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6)).Problem != null, "An untracked 200 (the usual EventNpc): refused");
        game.Untracked.Add(You);
        Check(looks.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6)).Problem != null, "An untracked 201: refused");
        game.Untracked.Clear();
        // The tracker still names the old address while another character sits at the index.
        game.TrackedAt[You] = YourAddress;
        game.Add(You, YourAddress + 0x8000);
        Check(looks.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6)).Problem is { } stale && stale.Contains("The actor is gone"),
            "A 201 no longer at its tracked address: refused by the guard");
        game.TrackedAt.Clear();
        game.InGPose = false;
        Check(looks.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6)).Problem == ActorAppearances.NotGPosing, "Out of GPose: refused");
        Check(game.Calls.Count == 0 && looks.Baseline.Count == 0, "No game call and no baseline for any refusal");
        Check(ActorAppearances.OutOfRange(200) == null && ActorAppearances.OutOfRange(439) == null && ActorAppearances.OutOfRange(199) != null,
            "The range is 200 to 439");
    }

    private static void SetInPlace()
    {
        var (game, looks, _) = Make();
        var (outcome, problem) = looks.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6));
        Check(problem == null && outcome!.Path == "in place" && outcome.UpdateDrawData == true && !outcome.Redrawing, "Hair: in place, UpdateDrawData answered yes");
        Check(game.Calls.SequenceEqual(["UpdateCustomize 201"]), "Only UpdateDrawData was called: no DrawData write, no redraw");
        Check(game.Actors[You].Drawn.Customize[6] == 9 && game.Actors[You].Data.Customize[6] == 5, "The draw object has the hair; DrawData keeps its own");
        var baseline = looks.Baseline.Find(You)!;
        Check(baseline.Touched == LookBits.CustomizeByte(6) && baseline.DataWritten == LookFields.None, "The baseline: the hair touched, DrawData not written");
        var gear = looks.Set(You, WithGear(game.Actors[You].Drawn, 4, new LookGear(9, 2, 3, 0)), LookBits.GearSlot(4)).Outcome!;
        Check(gear.Gear.SequenceEqual([(4, true)]) && game.Count("SetGear 201 4") == 1, "Gear: SetEquipmentSlotModel per slot, its answer reported");
        var hat = looks.Set(You, game.Actors[You].Drawn with { HatHidden = true, Alpha = 0.5f }, LookFields.HatHidden | LookFields.Alpha).Outcome!;
        Check(hat.Path == "in place" && game.Count("SetHatHidden 201 True") == 1 && game.Count("SetAlpha 201") == 1, "Hat and alpha: their own calls");
    }

    /// <summary>Glamourer's hook answers the hat toggle with its own state's value: the outcome says which toggle didn't take, and only then.</summary>
    private static void HatVetoed()
    {
        var (game, looks, _) = Make();
        ActorLook Now() => looks.Read(You)!.Drawn;
        var taken = looks.Set(You, Now() with { WeaponHidden = true }, LookFields.WeaponHidden).Outcome!;
        Check(taken is { Refused: LookFields.None, RefusedNote: null }, "Vetoed: nothing said of a toggle that took");
        game.VetoesHat = true;
        var kept = looks.Set(You, Now() with { HatHidden = true, WeaponHidden = false }, LookFields.HatHidden | LookFields.WeaponHidden).Outcome!;
        Check(kept.Refused == LookFields.HatHidden && kept.RefusedNote is { } note && note.Contains("the hat as"), "Vetoed: the hat named, not the weapons that took");
        game.VetoesHat = false;
        Check(looks.Set(You, Now() with { HatHidden = true }, LookFields.HatHidden).Outcome!.Refused == LookFields.None, "Vetoed: gone once the call takes");
    }

    /// <summary>A hidden hat is drawn as an empty head slot and stays in the look read: picked, redrawn, put back or shown, it is the one that was hidden.</summary>
    private static void HatShownAgain()
    {
        var head = LookBits.GearSlot(GearSlot.Head);
        LookGear mine = Look().Gear[GearSlot.Head], other = new(77, 1, 0, 0);
        LookGear Drawn(FakeGame game) => game.Actors[You].Drawn.Gear[GearSlot.Head];
        ActorLook Now(ActorAppearances looks) => looks.Read(You)!.Drawn;
        void Toggle(ActorAppearances looks, bool hidden) => looks.Set(You, Now(looks) with { HatHidden = hidden }, LookFields.HatHidden);
        void Redrawn(ActorAppearances looks)
        {
            for (var frame = 0; frame < 5; frame++)
                looks.Step();
            Check(looks.Redrawing(You) == null, "The redraw ended");
        }
        (FakeGame, ActorAppearances) Hatless(LookGear? worn = null)
        {
            var (game, looks, _) = Make();
            if (worn is { } hat)
                looks.Set(You, WithGear(Now(looks), 0, hat), head);
            Toggle(looks, true);
            Check(game.Actors[You].Data.HatHidden && Drawn(game) == default, "Hidden: the head drawn bare");
            Check(Now(looks) is { HatHidden: true } read && read.Gear[GearSlot.Head] == (worn ?? mine), "and the hat hidden stays in the look read");
            return (game, looks);
        }

        var (game, looks) = Hatless();
        Toggle(looks, false);
        Check(Drawn(game) == mine && !Now(looks).HatHidden, "The toggle alone: the actor's own hat is back");
        (game, looks) = Hatless(other);
        Toggle(looks, false);
        Check(Drawn(game) == other && Now(looks).Gear[GearSlot.Head] == other, "One picked before it was hidden: that one is back, not DrawData's");
        (game, looks) = Hatless(default(LookGear));
        Toggle(looks, false);
        Check(Drawn(game) == default, "The slot emptied before: still bare, though the toggle draws DrawData's");
        (game, looks) = Hatless();
        looks.Set(You, WithGear(Now(looks), 0, other) with { HatHidden = false }, LookFields.HatHidden | LookFields.Gear);
        Check(Drawn(game) == other, "A look with a hat shown, in place: its own hat");
        (game, looks) = Hatless();
        looks.Set(You, WithGear(Now(looks), 0, other), head);
        Check(Drawn(game) == other && !game.Actors[You].Data.HatHidden && !Now(looks).HatHidden, "A hat picked while one is hidden: shown");
        (game, looks) = Hatless();
        looks.Set(You, WithGear(Now(looks), 0, other), LookFields.HatHidden | head);
        Check(Drawn(game) == default && Now(looks) is { HatHidden: true } kept && kept.Gear[GearSlot.Head] == other, "A look with another hat hidden: still bare, that hat read");
        Toggle(looks, false);
        Check(Drawn(game) == other, "and shown with the toggle");
        (game, looks) = Hatless();
        looks.Set(You, WithGear(Now(looks), 0, other) with { HatHidden = false }, LookFields.HatHidden | LookFields.Gear, forceRedraw: true);
        Redrawn(looks);
        Check(Drawn(game) == other && !game.Actors[You].Data.HatHidden, "And by a redraw, drawn bare until the toggle");

        (game, looks) = Hatless(other);
        looks.Set(You, WithByte(Now(looks), 6, 9), LookBits.CustomizeByte(6), forceRedraw: true);
        Redrawn(looks);
        Check(Drawn(game) == default && game.Actors[You].Data.Gear[GearSlot.Head] == other && Now(looks).Gear[GearSlot.Head] == other, "Redrawn while hidden: bare, the hat kept in DrawData");
        Toggle(looks, false);
        Check(Drawn(game) == other, "and shown again");

        // Glamourer shows a hat without the game's flag. A hat just hidden is still named by its slot for some frames.
        (game, looks) = Hatless();
        game.Actors[You].DrawHead(mine);
        Check(Now(looks).HatHidden, "Just hidden, the slot still naming it: hidden");
        for (var frame = 0; frame < ActorAppearances.HatFrames; frame++)
            looks.Step();
        Check(!Now(looks).HatHidden && Now(looks).Gear[GearSlot.Head] == mine, "Drawn later than that: another plugin shows it");
        game.Actors[You].DrawHead(other);
        Check(!Now(looks).HatHidden && Now(looks).Gear[GearSlot.Head] == other && Now(looks).AsShown().Gear[GearSlot.Head] == other, "and whichever it draws is the one read, exported too");
        looks.Set(You, WithByte(Now(looks), 6, 9), LookBits.CustomizeByte(6));
        Check(Drawn(game) == other && Now(looks).Gear[GearSlot.Head] == other, "Another part changed: that hat stays");
        game.Actors[You].DrawHead(default);
        Check(Now(looks) is { HatHidden: true } under && under.Gear[GearSlot.Head] == mine, "Hidden by that plugin again: the actor's own hat under it");
        (game, looks, _) = Make();
        game.Actors[You].Data = game.Actors[You].Data with { HatHidden = true };
        game.Actors[You].DrawHead(default);
        looks.Set(You, WithByte(Now(looks), 6, 9), LookBits.CustomizeByte(6));
        game.Actors[You].DrawHead(other);
        Check(!Now(looks).HatHidden && Now(looks).Gear[GearSlot.Head] == other, "One that came hidden and wasn't touched here, shown by a plugin: read as shown at once");
        (game, looks, _) = Make();
        game.Actors[You].Data = game.Actors[You].Data with { HatHidden = true };
        Check(!Now(looks).HatHidden && Now(looks).Gear[GearSlot.Head] == mine, "Drawn over the flag: read as shown");
        Toggle(looks, true);
        Check(Drawn(game) == default && Now(looks).HatHidden, "and hidden all the same where no plugin vetoes it, though the flag doesn't change");
        looks.Set(You, Now(looks) with { HatHidden = false }, LookFields.HatHidden);
        Check(Drawn(game) == mine && !game.Actors[You].Data.HatHidden, "and shown again");

        (game, looks) = Hatless();
        looks.Set(You, WithByte(Now(looks), 6, 9), LookBits.CustomizeByte(6));
        Check(Drawn(game) == default, "Another part changed: the hat stays hidden");
        Check(looks.Revert(You).Problem == null && Drawn(game) == mine && !game.Actors[You].Data.HatHidden, "Reverted: the hat it had is back");
        (game, looks) = Hatless(other);
        Check(looks.Revert(You).Problem == null && Drawn(game) == mine, "Reverted after another hat was picked and hidden: the hat it had");
        (game, looks) = Hatless();
        looks.Set(You, WithGear(Now(looks), 0, other) with { HatHidden = false }, LookFields.HatHidden | head);
        looks.Exit(LookExit.Unload);
        Check(Drawn(game) == mine, "Put back after another hat was shown: the hat it had");
        foreach (var unload in new[] { false, true })
        {
            (game, looks, _) = Make();
            game.Actors[You].Data = game.Actors[You].Data with { HatHidden = true };
            game.Actors[You].DrawHead(default);
            looks.Set(You, WithGear(Now(looks), 0, other), head);
            Check(Drawn(game) == other, "One that came with its hat hidden, given another: shown");
            if (unload)
                looks.Exit(LookExit.Unload);
            else
                looks.Revert(You);
            Check(Drawn(game) == default && game.Actors[You].Data.HatHidden && Now(looks).Gear[GearSlot.Head] == mine, $"{(unload ? "Put back" : "Reverted")}: hidden again, its own hat under it");
        }
    }

    /// <summary>
    /// A hat the plugins route had Glamourer hide is drawn as none without the game's flag: the one drawn before stays in the look read, still as
    /// shown, so a redraw writes it into DrawData, and an export leaves it out. An empty head slot nothing was sent for stays empty.
    /// </summary>
    private static void HatHiddenByPlugin()
    {
        // The hat Glamourer drew, not DrawData's.
        var mine = new LookGear(77, 1, 0, 0);
        foreach (var sent in new[] { true, false })
        {
            var game = new FakeGame();
            game.Add(You, YourAddress);
            var looks = new ActorAppearances(game, hiddenHat: index => index == You && sent ? mine : null);
            game.Actors[You].DrawHead(default);
            Check(looks.Read(You)!.Drawn is { HatHidden: false } read && read.Gear[GearSlot.Head] == (sent ? mine : default), $"Hidden by a plugin: the hat in the look read (sent {sent})");
            Check(looks.Read(You)!.Shown.Gear[GearSlot.Head] == default, $"and none in the look as it shows (sent {sent})");
            looks.Set(You, WithByte(looks.Read(You)!.Drawn, 6, 9), LookBits.CustomizeByte(6), forceRedraw: true);
            Check(game.Actors[You].Data.Gear[GearSlot.Head] == (sent ? mine : default) && game.Count("SetGear 201 0") == 0, $"and what a redraw writes, not drawn here (sent {sent})");
        }
    }

    /// <summary>
    /// The head slot changed while the plugins route has Glamourer hide the hat: not drawn, but kept as the hidden hat, emptied too, and the
    /// revert puts the first one back under it. A set right after the toggle does the same though the old hat is still drawn.
    /// </summary>
    private static void HatChangedUnderPlugin()
    {
        var head = LookBits.GearSlot(GearSlot.Head);
        LookGear mine = Look().Gear[GearSlot.Head], other = new(88, 2, 0, 0);
        LookGear? hidden = mine;
        var game = new FakeGame();
        game.Add(You, YourAddress);
        var looks = new ActorAppearances(game, hiddenHat: _ => hidden, hatUnder: (_, hat) => hidden = hat);
        game.Actors[You].DrawHead(default);
        foreach (var hat in new[] { other, default })
        {
            var (outcome, _) = looks.Set(You, looks.Read(You)!.Drawn.WithHead(hat), head);
            Check(outcome is { Changed: var changed, Gear.Count: 0 } && changed == head && hidden == hat && looks.Read(You)!.Drawn.Gear[GearSlot.Head] == hat,
                $"Changed under a plugin's hidden hat: kept, not drawn (set {hat.Id})");
        }
        looks.Revert(You);
        Check(hidden == mine && game.Count("SetGear 201 0") == 0 && looks.Read(You)!.Drawn.Gear[GearSlot.Head] == mine, "and the revert puts the first back under it");
        game.Actors[You].DrawHead(mine);
        looks.Set(You, Look().WithHead(other), head, worn: mine);
        Check(hidden == other && game.Count("SetGear 201 0") == 0, "hidden just now, the old one still drawn: kept too");
        hidden = null;
        looks.Set(You, Look().WithHead(other), head, worn: mine);
        Check(game.Count("SetGear 201 0") == 1, "a hat toggle that hid nothing: drawn");
        looks.DrawHat(You, mine);
        Check(game.Actors[You].Drawn.Gear[GearSlot.Head] == mine, "the changed hat drawn once it shows again");
        Check(looks.OwnHat(You, other) && !looks.OwnHat(You, mine) && !looks.OwnHat(You + 1, other), "own hat: the one a set put on, no other and on no other actor");
        looks.Redraw(You);
        looks.DrawHat(You, other);
        Check(game.Count("SetGear 201 0") == 2, "but not on an actor redrawing");
    }

    /// <summary>
    /// A hat picked while the plugins route has Glamourer hide one: shown and drawn, whichever way it was picked, and the revert knows the one
    /// before. Where Glamourer can't show it, it is kept under, said so, and the rest of the gear goes on. No hat shows nothing.
    /// </summary>
    private static void HatPickedUnderPlugin()
    {
        LookFields head = LookBits.GearSlot(GearSlot.Head), body = LookBits.GearSlot(GearSlot.Body);
        LookGear mine = Look().Gear[GearSlot.Head], other = new(88, 2, 0, 0), shirt = new(99, 1, 0, 0);
        foreach (var shows in new[] { true, false })
        {
            LookGear? hidden = mine;
            var asks = 0;
            var game = new FakeGame();
            game.Add(You, YourAddress);
            var looks = new ActorAppearances(game, hiddenHat: _ => hidden, hatUnder: (_, hat) => hidden = hat, showHat: (_, _) =>
            {
                asks++;
                hidden = shows ? null : hidden;
                return shows;
            });
            game.Actors[You].DrawHead(default);
            looks.Set(You, looks.Read(You)!.Drawn.WithHead(default), head);
            hidden = mine;
            Check(asks == 0, $"Picked under a plugin's hidden hat: no hat asks for no show (shows {shows})");
            looks.Revert(You);
            var target = looks.Read(You)!.Drawn.WithHead(other);
            var gear = target.Gear.ToArray();
            gear[GearSlot.Body] = shirt;
            var (outcome, problem) = looks.Set(You, target with { Gear = gear }, head | body);
            Check(problem == null && asks == 1 && game.Actors[You].Drawn.Gear[GearSlot.Body] == shirt && game.Actors[You].Drawn.Gear[GearSlot.Head] == (shows ? other : default),
                $"the hat drawn only where it shows, the rest either way (shows {shows})");
            Check(outcome!.HatKept == !shows && (outcome.RefusedNote == null) == shows && hidden == (shows ? null : other), $"said when it stays hidden (shows {shows})");
            looks.Revert(You);
            Check(shows ? game.Actors[You].Drawn.Gear[GearSlot.Head] == mine : hidden == mine, $"the revert goes back to the hat before (shows {shows})");
        }
    }

    /// <summary>A hat Glamourer was told to show just now, its slot still empty: a set knows it from the one worn before, so it can take it off and the revert has it.</summary>
    private static void HatShownJustNow()
    {
        var head = LookBits.GearSlot(GearSlot.Head);
        LookGear mine = Look().Gear[GearSlot.Head], other = new(88, 2, 0, 0);
        foreach (var hat in new[] { default, other })
        {
            var game = new FakeGame();
            game.Add(You, YourAddress);
            var looks = new ActorAppearances(game, hiddenHat: _ => null);
            game.Actors[You].DrawHead(default);
            looks.Set(You, looks.Read(You)!.Drawn.WithHead(hat), head, worn: mine);
            Check(game.Count("SetGear 201 0") == 1 && game.Actors[You].Drawn.Gear[GearSlot.Head] == hat, $"Shown just now: the head set over it (set {hat.Id})");
            looks.Revert(You);
            Check(game.Actors[You].Drawn.Gear[GearSlot.Head] == mine, $"and reverted to it (set {hat.Id})");
        }
    }

    /// <summary>
    /// A Glamourer look put on an actor of its own over an edit: a later redraw replays nothing of the edit, and the next edit goes back to that
    /// look, but for the transparency, which Glamourer doesn't hold.
    /// </summary>
    private static void LookPutOver()
    {
        var (game, looks, _) = Make();
        looks.Set(You, WithByte(Look(), 6, 9) with { Alpha = .5f }, LookBits.CustomizeByte(6) | LookFields.Alpha);
        looks.LookPut(You);
        game.Actors[You].DrawnCustomize = WithByte(Look(), 6, 12).Customize;
        Check(looks.Overrides.Count == 0 && looks.Baseline.Find(You) is { OnlyAlpha: true }, "A look put over an edit: nothing left to replay, only the transparency to put back");
        looks.Set(You, WithByte(looks.Read(You)!.Drawn, 3, 70), LookBits.CustomizeByte(3), forceRedraw: true);
        for (var frame = 0; frame < 5; frame++)
            looks.Step();
        Check(game.Actors[You].Drawn.Customize[6] == 12 && looks.Overrides.Find(You)!.Fields == LookBits.CustomizeByte(3), "The next edit by a redraw keeps that look's hair");
        looks.Revert(You);
        Check(game.Actors[You].Drawn is { Alpha: 1 } back && back.Customize[6] == 12 && back.Customize[3] == 50, "The revert goes back to that look, the transparency to its first");
        looks.LookPut(202);
    }

    private static void SetNothing()
    {
        var (game, looks, _) = Make();
        var (outcome, _) = looks.Set(You, Look(), LookBits.CustomizeByte(6));
        Check(outcome!.Path == "nothing changed" && game.Calls.Count == 0 && looks.Baseline.Count == 0, "Nothing changed: no call, no baseline");
    }

    private static void UpdateRefusedRedraws()
    {
        var (game, looks, _) = Make();
        game.UpdateAnswer = false;
        var (outcome, _) = looks.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6));
        Check(outcome!.UpdateDrawData == false && outcome.Redrawing && outcome.Path.Contains("refused"), "UpdateDrawData refused: the redraw instead");
        Check(game.Calls.SequenceEqual(["UpdateCustomize 201", "WriteData 201", "DisableDraw 201"]), "Then DrawData written and the actor disabled");
        Check(game.Actors[You].Data.Customize[6] == 9 && looks.Baseline.Find(You)!.DataWritten == LookBits.CustomizeByte(6),
            "DrawData holds the hair, marked written");
    }

    private static void RedrawWritesDrawnLook()
    {
        var (game, looks, _) = Make();
        var actor = game.Actors[You];
        // Glamourer drew another hair colour: DrawData keeps the game's 20.
        actor.DrawnCustomize = WithByte(Look(), 10, 33).Customize;
        var target = WithByte(actor.Drawn, ActorLook.Race, LookSanitizer.Elezen);
        var (outcome, _) = looks.Set(You, target, LookBits.CustomizeByte(ActorLook.Race));
        Check(outcome!.Redrawing && outcome.RedrawCause == (LookBits.CustomizeByte(ActorLook.Race) | LookBits.CustomizeByte(ActorLook.Tribe)),
            "A race change redraws (its tribe made to fit too)");
        Check(outcome.Fitted == LookBits.CustomizeByte(ActorLook.Tribe), "The tribe reported as made to fit");
        Check(actor.Data.Customize[10] == 33 && actor.Data.Customize[ActorLook.Race] == LookSanitizer.Elezen && actor.Data.Customize[ActorLook.Tribe] == 3,
            "DrawData gets the whole drawn look with the change: Glamourer's hair colour kept through the redraw");
        Check(looks.Baseline.Find(You)!.DataWritten == (LookBits.CustomizeByte(10) | LookBits.CustomizeByte(ActorLook.Race) | LookBits.CustomizeByte(ActorLook.Tribe)),
            "DrawData's written parts: the hair colour, race and tribe");
        Check(looks.Baseline.Find(You)!.First.Data.Customize[10] == 20, "The baseline keeps DrawData as found");
    }

    private static void RedrawFrames()
    {
        var (game, looks, _) = Make();
        var target = WithByte(Look(), ActorLook.Face, 3) with { HatHidden = true };
        looks.Set(You, target, LookBits.CustomizeByte(ActorLook.Face) | LookFields.HatHidden);
        Check(game.Count("SetHatHidden 201 True") == 0, "The hat waits for the redraw");
        looks.Step();
        Check(game.Count("EnableDraw 201") == 0 && looks.Redrawing(You) is { Enabled: false }, "Frame 1: still disabled (Brio waits two frames)");
        looks.Step();
        Check(game.Count("EnableDraw 201") == 1 && looks.Redrawing(You) is { Enabled: true }, "Frame 2: ready, enabled");
        looks.Step();
        Check(looks.Redrawing(You) == null && looks.RedrawsDone == 1, "Frame 3: drawn, the redraw done");
        Check(game.Count("SetHatHidden 201 True") == 1 && game.Actors[You].Drawn.Customize[ActorLook.Face] == 3, "The hat set after the redraw; the face drawn");
        looks.Set(You, game.Actors[You].Drawn with { HatHidden = true, Customize = WithByte(game.Actors[You].Drawn, ActorLook.Face, 4).Customize },
            LookBits.CustomizeByte(ActorLook.Face));
        game.DrawsOnEnable = false;
        for (var frame = 0; frame < 3; frame++)
            looks.Step();
        Check(looks.Redrawing(You) is { Enabled: true } && game.Count("SetHatHidden 201 True") == 1, "No draw object yet: the redraw waits");
        game.Actors[You].Rebuild();
        looks.Step();
        Check(looks.Redrawing(You) == null && game.Count("SetHatHidden 201 True") == 1, "A toggle that reads as wanted isn't set again");
    }

    private static void RedrawTimesOut()
    {
        var (game, looks, warnings) = Make();
        game.Ready = false;
        looks.Set(You, WithByte(Look(), ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        for (var frame = 1; frame < ActorAppearances.MaxWaitFrames; frame++)
            looks.Step();
        Check(game.Count("EnableDraw 201") == 0, "Not ready: waits up to the frame cap");
        looks.Step();
        Check(game.Count("EnableDraw 201") == 1 && looks.Redrawing(You) is { TimedOut: true } && looks.RedrawsTimedOut == 1 && warnings.Count == 1,
            "At the cap: enabled anyway, reported");
        game.DrawsOnEnable = false;
        game.Actors[You].DrawObject = 0;
        for (var frame = 0; frame < ActorAppearances.MaxWaitFrames; frame++)
            looks.Step();
        Check(looks.Redrawing(You) == null && looks.RedrawsTimedOut == 2, "No draw object by the cap: the wait ends, reported");
    }

    private static void RedrawBlocksSet()
    {
        var (game, looks, _) = Make();
        looks.Set(You, WithByte(Look(), ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        var calls = game.Calls.Count;
        var (outcome, problem) = looks.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6));
        Check(outcome == null && problem!.Contains("redrawing") && game.Calls.Count == calls, "A set during a redraw: refused, no call");
    }

    private static void FirstTouchKept()
    {
        var (game, looks, _) = Make();
        looks.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6));
        looks.Set(You, WithByte(game.Actors[You].Drawn, 9, 2), LookBits.CustomizeByte(9));
        var baseline = looks.Baseline.Find(You)!;
        Check(baseline.First.Drawn.Equals(Look()) && baseline.Touched == (LookBits.CustomizeByte(6) | LookBits.CustomizeByte(9)),
            "A second touch adds to the touched parts and keeps the first read");
        looks.Set(You, WithByte(game.Actors[You].Drawn, ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        looks.Step();
        looks.Step();
        looks.Step();
        looks.Set(You, WithByte(game.Actors[You].Drawn, 8, 1), LookBits.CustomizeByte(8));
        Check((looks.Baseline.Find(You)!.DataWritten & LookBits.CustomizeByte(ActorLook.Face)) != 0,
            "An in place set after a redraw keeps the DrawData parts the redraw wrote");
    }

    private static void ExitWhileWaitingForDraw()
    {
        var (game, looks, _) = Make();
        var foundData = game.Actors[You].Data;
        game.DrawsOnEnable = false;
        looks.Set(You, WithByte(Look(), ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        looks.Step();
        looks.Step();
        Check(looks.Redrawing(You) is { Enabled: true } && game.Count("EnableDraw 201") == 1, "Enabled, waiting for the draw object");
        var result = looks.Exit(LookExit.Unload).Single();
        Check(game.Count("EnableDraw 201") == 1, "The exit doesn't enable an actor already enabled");
        Check(result.Path == "in place" && result.Data == LookBits.CustomizeByte(ActorLook.Face) && game.Actors[You].Data.Equals(foundData),
            "The drawn face never changed: DrawData alone put back as first read, in place");
    }

    private static void RestoreFallsBackToRedraw()
    {
        var (game, looks, _) = Make();
        looks.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6));
        game.UpdateAnswer = false;
        game.Calls.Clear();
        var result = looks.Exit(LookExit.UnloadWithoutPenumbra).Single();
        Check(result.Path.Contains("back to back") && game.Calls.SequenceEqual(["UpdateCustomize 201", "WriteData 201", "DisableDraw 201", "EnableDraw 201"]),
            "A put back UpdateDrawData refuses: DrawData written and redrawn");
        Check(game.Actors[You].Drawn.Customize[6] == 5, "The hair drawn back");
    }

    private static void RestoreTogglesFirst()
    {
        var (game, looks, _) = Make();
        looks.Set(You, WithByte(Look(), ActorLook.Face, 3) with { HatHidden = true }, LookBits.CustomizeByte(ActorLook.Face) | LookFields.HatHidden);
        looks.Step();
        looks.Step();
        looks.Step();
        game.Calls.Clear();
        looks.Exit(LookExit.UnloadWithoutPenumbra);
        Check(game.Calls.SequenceEqual(["SetHatHidden 201 False", "WriteData 201", "DisableDraw 201", "EnableDraw 201"]),
            "A put back that redraws without waiting sets the toggles first");
    }

    private static void RestoresOnlyTouched()
    {
        var (game, looks, _) = Make();
        looks.Set(You, WithByte(Look(), 6, 9) with { HatHidden = true }, LookBits.CustomizeByte(6) | LookFields.HatHidden);
        // The game (or another plugin) changes the eyes and the body after.
        game.Actors[You].DrawnCustomize = WithByte(game.Actors[You].Drawn, 9, 2).Customize;
        game.Actors[You].DrawnGear = WithGear(game.Actors[You].Drawn, 1, new LookGear(55, 1, 0, 0)).Gear;
        game.Calls.Clear();
        var results = looks.Exit(LookExit.Unload);
        var actor = game.Actors[You];
        Check(results.Single().Path == "in place" && results.Single().Drawn == (LookBits.CustomizeByte(6) | LookFields.HatHidden), "In place: the hair and hat");
        Check(actor.Drawn.Customize[6] == 5 && !actor.Data.HatHidden && actor.Drawn.Gear[GearSlot.Head] == Look().Gear[GearSlot.Head], "The hair and the hat back");
        Check(actor.Drawn.Customize[9] == 2 && actor.Drawn.Gear[1].Id == 55, "The game's own changes stay");
        Check(game.Count("DisableDraw 201") == 0 && game.Count("WriteData 201") == 0, "No redraw and no DrawData write");
        Check(looks.Baseline.Count == 0 && looks.Exit(LookExit.Unload).Count == 0, "The baseline is gone: a second exit does nothing");
    }

    private static void RestoresDataAsFound()
    {
        var (game, looks, _) = Make();
        var actor = game.Actors[You];
        actor.DrawnCustomize = WithByte(Look(), 10, 33).Customize;
        var foundData = actor.Data;
        looks.Set(You, WithByte(actor.Drawn, ActorLook.Race, LookSanitizer.Elezen), LookBits.CustomizeByte(ActorLook.Race));
        looks.Step();
        looks.Step();
        looks.Step();
        game.Calls.Clear();
        var result = looks.Exit(LookExit.UnloadWithoutPenumbra).Single();
        Check(result.Path.Contains("back to back"), "Unload without Penumbra: a redraw back to back");
        Check(game.Calls.SequenceEqual(["WriteData 201", "DisableDraw 201", "EnableDraw 201"]), "DrawData written, then disable and enable");
        Check(actor.Data.Equals(foundData), "DrawData exactly as first read (the hair colour too)");
        Check(actor.Drawn.Customize[ActorLook.Race] == 1 && !actor.Disabled, "Drawn again from it, not left disabled");
    }

    private static void SameActorOnly()
    {
        var (game, looks, warnings) = Make();
        looks.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6));
        game.Add(You, YourAddress + 0x8000);
        game.Calls.Clear();
        var result = looks.Exit(LookExit.Unload).Single();
        Check(result.Path.StartsWith("left") && game.Calls.Count == 0 && warnings.Count == 1, "Another actor at the index: nothing written, reported");
        var (game2, looks2, _) = Make();
        looks2.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6));
        game2.Untracked.Add(You);
        game2.Calls.Clear();
        Check(looks2.Exit(LookExit.Unload).Single().Path.StartsWith("left") && game2.Calls.Count == 0, "An actor no longer tracked: nothing written");
        var (game3, looks3, _) = Make();
        looks3.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6));
        game3.Add(You, YourAddress + 0x8000);
        looks3.Set(You, WithByte(Look(), 9, 1), LookBits.CustomizeByte(9));
        var baseline = looks3.Baseline.Find(You)!;
        Check(baseline.Actor.Address == YourAddress + 0x8000 && baseline.Touched == LookBits.CustomizeByte(9),
            "A touch from another actor at the index starts its own baseline");
    }

    private static void UnloadRoutes()
    {
        foreach (var (exit, penumbra, expect) in new[]
        {
            (LookExit.Unload, true, "PenumbraRedraw 201"),
            (LookExit.Unload, false, "DisableDraw 201"),
            (LookExit.UnloadWithoutPenumbra, true, "DisableDraw 201"),
        })
        {
            var (game, looks, _) = Make();
            game.PenumbraThere = penumbra;
            looks.Set(You, WithByte(Look(), ActorLook.Sex, 0), LookBits.CustomizeByte(ActorLook.Sex));
            looks.Step();
            looks.Step();
            looks.Step();
            game.Calls.Clear();
            var result = looks.Exit(exit).Single();
            Check(game.Calls.Contains(expect) && game.Actors[You].Drawn.Customize[ActorLook.Sex] == 1 && !game.Actors[You].Disabled,
                $"{exit} with Penumbra {(penumbra ? "there" : "gone")}: {expect} ({result.Path})");
            Check(game.Count("PenumbraRedraw 201") == 0 || game.Count("DisableDraw 201") == 0, $"{exit}: one redraw route, not both");
        }
    }

    private static void ZoneChangeForgets()
    {
        foreach (var exit in new[] { LookExit.ZoneChanged, LookExit.Logout, LookExit.GPoseEnded })
        {
            var (game, looks, _) = Make();
            looks.Set(You, WithByte(Look(), ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
            game.Calls.Clear();
            Check(looks.Exit(exit).Count == 0 && game.Calls.Count == 0 && looks.Baseline.Count == 0 && looks.Redraws.Count == 0,
                $"{exit}: baselines and redraws forgotten, no call");
        }
    }

    private static void SpawnsLeft()
    {
        var (game, looks, _) = Make();
        game.Add(202, 0x20000);
        looks.Set(You, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6));
        looks.Set(202, WithByte(Look(), 6, 9), LookBits.CustomizeByte(6));
        game.Calls.Clear();
        var results = looks.Exit(LookExit.Unload, index => index == 202);
        Check(results.Single(result => result.Actor.ObjectIndex == 202).Path.Contains("spawn") && game.Calls.All(call => !call.EndsWith("202")),
            "Our spawn: forgotten unwritten (its delete comes next)");
        Check(game.Count("UpdateCustomize 201") == 1, "The other actor is put back");
    }

    private static void UnloadEnablesOnce()
    {
        var (game, looks, _) = Make();
        looks.Set(You, WithByte(Look(), ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        Check(game.Actors[You].Disabled, "A redraw under way: the actor disabled");
        var results = looks.Exit(LookExit.Unload);
        Check(game.Count("EnableDraw 201") == 1 && game.Count("DisableDraw 201") == 1, "Unload: the disabled actor enabled once, never disabled again");
        Check(game.Count("PenumbraRedraw 201") == 1 && results.Single().Path == "redraw (Penumbra)", "Then put back by Penumbra's redraw");
        Check(looks.Redraws.Count == 0 && !game.Actors[You].Disabled, "No redraw left, the actor drawn");
        var (game2, looks2, _) = Make();
        looks2.Set(You, WithByte(Look(), ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        looks2.Exit(LookExit.UnloadWithoutPenumbra);
        Check(game2.Calls.SequenceEqual(["WriteData 201", "DisableDraw 201", "EnableDraw 201", "WriteData 201", "DisableDraw 201", "EnableDraw 201"]),
            "Unload without Penumbra: the pending redraw enabled, then the put back back to back");
    }

    private static void ActorGoing()
    {
        var (game, looks, _) = Make();
        looks.Set(You, WithByte(Look(), ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        looks.ActorGone(You);
        Check(game.Count("EnableDraw 201") == 1 && looks.Redraws.Count == 0 && looks.Baseline.Count == 0,
            "Dropped while still there (GPose's end): enabled, baseline forgotten");
        var (game2, looks2, _) = Make();
        looks2.Set(You, WithByte(Look(), ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        game2.Actors.Remove(You);
        game2.Calls.Clear();
        looks2.ActorGone(You);
        Check(game2.Calls.Count == 0 && looks2.Redraws.Count == 0, "Gone from the table: no call");
        var (game3, looks3, _) = Make();
        looks3.Set(You, WithByte(Look(), ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        game3.Add(You, YourAddress + 0x8000);
        game3.Calls.Clear();
        looks3.Step();
        Check(game3.Calls.Count == 0 && looks3.Redraws.Count == 0, "Another actor at the index: the redraw dropped with no call");
    }

    private static void StepOutsideGPose()
    {
        var (game, looks, _) = Make();
        looks.Set(You, WithByte(Look(), ActorLook.Face, 3), LookBits.CustomizeByte(ActorLook.Face));
        game.InGPose = false;
        looks.Step();
        Check(game.Count("EnableDraw 201") == 1 && looks.Redraws.Count == 0, "Outside GPose a redraw is finished at once: enabled");
    }

    private static void ValuesRefused()
    {
        var (game, looks, _) = Make();
        Check(looks.Set(You, Look() with { Alpha = 1.5f }, LookFields.Alpha).Problem != null, "Alpha 1.5: refused");
        Check(looks.Set(You, Look() with { Alpha = float.NaN }, LookFields.Alpha).Problem != null, "Alpha NaN: refused");
        Check(looks.Set(You, Look() with { ModelId = -1 }, LookFields.ModelId).Problem != null, "Model id -1: refused");
        Check(looks.Set(You, Look() with { Gear = [new LookGear(1, 1, 0, 0)] }, LookFields.Gear).Problem != null, "A look with one gear slot: refused");
        var bad = Customize();
        bad[ActorLook.Race] = 12;
        Check(looks.Set(You, Look() with { Customize = bad }, LookBits.CustomizeByte(ActorLook.Race)).Problem != null, "Race 12: refused by the sanitizer");
        Check(game.Calls.Count == 0 && looks.Baseline.Count == 0, "No call and no baseline for a refused value");
        var model = looks.Set(You, Look() with { ModelId = 5 }, LookFields.ModelId).Outcome!;
        Check(model.Redrawing && game.Actors[You].Data.ModelId == 5, "A model id: written into the model container and redrawn");
    }
}
