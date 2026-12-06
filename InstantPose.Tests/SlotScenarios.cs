using System.Collections.Immutable;
using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.PoseFixture;

namespace InstantPose.Tests;

/// <summary>
/// Pose files' weapons, props and actor transform (P2.3b): Brio's export maths, the slots' routing on import, the actor transform as part
/// of the import's one undo step, and a file written and read back.
/// </summary>
internal static class SlotScenarios
{
    public static void Run()
    {
        Scenarios.Run(ExportMaths);
        Scenarios.Run(ExportWritesSlotsAndTransform);
        Scenarios.Run(SlotRouting);
        Scenarios.Run(SlotTargets);
        Scenarios.Run(SlotsInOneUndoStep);
        Scenarios.Run(TransformPlan);
        Scenarios.Run(TransformInOneUndoStep);
        Scenarios.Run(TransformCancel);
        Scenarios.Run(TransformNone);
        Scenarios.Run(TransformKeepsNewOriginal);
        Scenarios.Run(OptionsAndPresets);
        Scenarios.Run(RoundTrip);
    }

    static readonly ImmutableArray<BoneCategory> Categories = BoneCategories.Load();

    static readonly PartialKey WeaponKey = new(Key.ObjectIndex, SkeletonSlot.MainHand, 0);

    static readonly string[] WeaponNames = ["n_root", "j_buki_a", "j_buki_b"];

    static readonly short[] WeaponParents = [-1, 0, 1];

    static readonly MotionTransform[] WeaponReference =
    [
        MotionTransform.Identity,
        new(new Vector3(0, 0.1f, 0.02f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.2f), Vector3.One),
        new(new Vector3(0, 0.3f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.1f), Vector3.One),
    ];

    /// <summary>A weapon's skeleton: attached to the body, so its root shows (P1.5b).</summary>
    static PartialSkeleton WeaponPartial() =>
        PartialSkeleton.Build(0, new PartialIdentity(3, 0x300, WeaponNames.Length), "weapon.sklb", WeaponNames, WeaponParents, -1, -1, WeaponReference, attached: true);

    static MotionTransform[] WeaponModel(MotionTransform[] locals)
    {
        var model = new MotionTransform[locals.Length];
        for (var b = 0; b < locals.Length; b++)
            model[b] = WeaponParents[b] < 0 ? locals[b] : MotionMath.Compose(model[WeaponParents[b]], locals[b]);
        return model;
    }

    /// <summary>The file's weapon: the root moved and turned in the hand, the blade bones turned.</summary>
    static MotionTransform[] WeaponFileLocals() =>
    [
        new(new Vector3(0.03f, -0.02f, 0.05f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f), Vector3.One),
        WeaponReference[1] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.5f) },
        WeaponReference[2] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f) },
    ];

    static ImmutableDictionary<string, MotionTransform> Named(string[] names, MotionTransform[] model) =>
        names.Select((name, b) => (name, model[b])).ToImmutableDictionary(bone => bone.name, bone => bone.Item2, StringComparer.Ordinal);

    /// <summary>A file of the body at its own proportions with other turns, and a main hand and a prop.</summary>
    static PoseFile SlotFile()
    {
        var reference = Locals();
        var turns = Locals(11);
        var body = Model([.. reference.Select((local, b) => local with { Rotation = turns[b].Rotation })]);
        var weapon = Named(WeaponNames, WeaponModel(WeaponFileLocals()));
        return new PoseFile("Test", Named(Names, body)) { MainHand = weapon, Prop = weapon };
    }

    static Skeleton SkeletonOf(params PartialSkeleton[] partials)
    {
        var skeleton = new Skeleton();
        foreach (var partial in partials)
            skeleton.Set(partial);
        skeleton.Link();
        return skeleton;
    }

    static ActorTransform Place(float x, float y, float z, float turn = 0, float scale = 1) =>
        new(new Vector3(x, y, z), Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn), new Vector3(scale));

    static bool Near(ActorTransform a, ActorTransform b) =>
        PoseFixture.Near(a.Position, b.Position) && PoseFixture.Near(a.Rotation, b.Rotation, 1e-5f) && PoseFixture.Near(a.Scale, b.Scale);

    /// <summary>A body and a main hand weapon in one writer, an edit store, an undo history with model transforms and the gestures.</summary>
    sealed record Rig(PoseCaptures Captures, EditStore Store, ActorTransforms Models, PoseHistory History, PoseGestures Gestures, PartialSkeleton Body,
        PartialSkeleton Weapon, Skeleton BodySkeleton, Skeleton WeaponSkeleton, MotionTransform[] BodyBase, MotionTransform[] WeaponBase)
    {
        /// <summary>One writer frame copying both partials.</summary>
        public void Write()
        {
            Captures.Frame++;
            foreach (var (key, partial, basePose) in new[] { (Key, Body, BodyBase), (WeaponKey, Weapon, WeaponBase) })
            {
                var capture = Captures.For(key, partial);
                basePose.CopyTo(capture.Base, 0);
                OffsetConverter.Apply(partial, basePose, Stored(Store, key, partial)).CopyTo(capture.Final, 0);
                capture.Frame = Captures.Frame;
            }
        }

        public ImportPlan Plan(PoseFile file, ImportOptions options, bool weaponOut = true, bool transformable = true) =>
            ImportChoice.Plan(file, options, BodySkeleton, [], Categories, slot => slot == SkeletonSlot.MainHand && weaponOut ? WeaponSkeleton : null, transformable);

        /// <summary>Sends the body and the weapon their targets, as the preview does.</summary>
        public bool Send(ImportPlan plan) => SendBody(plan) & Gestures.Update(WeaponKey, pose => ImportChoice.Target(plan, SkeletonSlot.MainHand, Weapon, pose));

        public bool SendBody(ImportPlan plan) => Gestures.Update(Key, pose => ImportChoice.Target(plan, SkeletonSlot.Body, Body, pose));

        public BoneEdit[] Edits => EditStore.ActorEdits(Store.Snapshot, Key.ObjectIndex).ToArray();
    }

    static Rig NewRig()
    {
        var captures = new PoseCaptures();
        var store = new EditStore();
        var models = new ActorTransforms();
        var history = new PoseHistory(models);
        var body = Partial(Locals());
        var weapon = WeaponPartial();
        var rig = new Rig(captures, store, models, history, new PoseGestures(store, history, captures, models), body, weapon, SkeletonOf(body),
            SkeletonOf(weapon), Model(Locals()), WeaponModel(WeaponReference));
        rig.Write();
        return rig;
    }

    // ---- Export ----

    static void ExportMaths()
    {
        var original = new ActorTransform(new Vector3(1, 2, 3), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), Vector3.One);
        var value = new ActorTransform(new Vector3(2, 2, 5), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI), new Vector3(1.2f));
        var difference = new ModelPose(original, value).Difference();
        // Brio's CalculateDiff written out: the value minus the original, the original's conjugate times the value's rotation.
        var brio = new MotionTransform(value.Position - original.Position, Quaternion.Normalize(Quaternion.Conjugate(original.Rotation) * value.Rotation),
            value.Scale - original.Scale);
        Assertions.Check(difference == brio, "the difference is Brio's CalculateDiff");
        Assertions.Check(PoseFixture.Near(difference.Position, new Vector3(1, 0, 2)) && PoseFixture.Near(difference.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)) &&
                         PoseFixture.Near(difference.Scale, new Vector3(0.2f)), "a move of (1, 0, 2), a quarter turn and a fifth larger");
        // Brio's operator + written out: positions and scales added, the difference on the right.
        var moved = original.Moved(difference);
        Assertions.Check(moved == new ActorTransform(original.Position + difference.Position, Quaternion.Normalize(original.Rotation * difference.Rotation),
            original.Scale + difference.Scale), "an import adds the difference as Brio's operator + does");
        Assertions.Check(Near(moved, value), "the difference added to the original gives the value back");

        var turned = new ActorTransform(new Vector3(-4, 0, 1), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1), new Vector3(0.9f));
        var tilted = new ActorTransform(new Vector3(-3, 0.5f, 1), Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f) * turned.Rotation), new Vector3(1.1f, 1, 1));
        Assertions.Check(Near(turned.Moved(new ModelPose(turned, tilted).Difference()), tilted), "the same with a tilt and an uneven scale");
        Assertions.Check(turned.AsMotion() == new MotionTransform(turned.Position, turned.Rotation, turned.Scale), "the absolute values are the transform itself");
    }

    static void ExportWritesSlotsAndTransform()
    {
        var file = SlotFile();
        var weapon = file.MainHand;
        var exported = new PoseFile("Instant", file.Bones).WithSlot(SkeletonSlot.MainHand, weapon).WithSlot(SkeletonSlot.Ornament, weapon)
            .WithSlot(SkeletonSlot.Body, ImmutableDictionary<string, MotionTransform>.Empty);
        Assertions.Check(exported.MainHand == weapon && exported.Ornament == weapon && exported.OffHand.Count == 0 && exported.Prop.Count == 0 &&
                         exported.Bones == file.Bones, "each slot is written into its own dictionary, the body's bones untouched");
        Assertions.Check(ImportChoice.OtherSlots.All(slot => exported.SlotBones(slot) == slot switch
        {
            SkeletonSlot.MainHand => exported.MainHand,
            SkeletonSlot.OffHand => exported.OffHand,
            SkeletonSlot.Prop => exported.Prop,
            _ => exported.Ornament,
        }) && exported.SlotBones(SkeletonSlot.Body) == exported.Bones, "the slots map as Brio maps them");

        var pose = new ModelPose(Place(10, 0, -5, 0.5f), Place(11, 0.5f, -5, 1.2f, 1.1f));
        var moved = exported with { ModelDifference = pose.Difference(), ModelAbsoluteValues = pose.Value.AsMotion() };
        var back = PoseFiles.Parse(PoseFiles.Write(moved));
        Assertions.Check(back.MainHand.Count == WeaponNames.Length && back.Ornament.Count == WeaponNames.Length && back.OffHand.Count == 0 && back.Prop.Count == 0,
            "the written file has the main hand and the ornament, the empty slots empty");
        Assertions.Check(back.ModelDifference is { } difference && PoseFixture.Near(difference, pose.Difference()) &&
                         back.ModelAbsoluteValues is { } absolute && PoseFixture.Near(absolute, pose.Value.AsMotion()), "the difference and the absolute values read back");
        Assertions.Check(back.Position is { } position && PoseFixture.Near(position, pose.Value.Position) && back.Rotation is { } rotation &&
                         PoseFixture.Near(rotation, pose.Value.Rotation, 1e-5f) && back.Scale is { } scale && PoseFixture.Near(scale, pose.Value.Scale),
            "the legacy root transform is the absolute one");
        var still = PoseFiles.Parse(PoseFiles.Write(exported));
        Assertions.Check(still.ModelDifference == new MotionTransform(Vector3.Zero, Quaternion.Identity, Vector3.Zero) && still.ModelAbsoluteValues == MotionTransform.Identity,
            "an actor not moved is written as Brio's identity: no move, no turn, a zero scale difference");
    }

    // ---- Slot routing ----

    static void SlotRouting()
    {
        var rig = NewRig();
        var file = SlotFile();

        var off = rig.Plan(file, new ImportOptions());
        Assertions.Check(off.Slots.Count == 0 && !off.Notes.Any(note => note.Contains("weapon", StringComparison.Ordinal) || note.Contains("prop", StringComparison.Ordinal)),
            "off by default: no slot is taken and nothing is said");
        var untouched = ImportChoice.Target(off, SkeletonSlot.MainHand, rig.Weapon, rig.WeaponBase);
        Assertions.Check(FirstDifference(untouched, rig.WeaponBase) < 0 && !ReferenceEquals(untouched, rig.WeaponBase), "with the option off the weapon's target is its pose, copied");

        var on = rig.Plan(file, new ImportOptions { Weapons = true, Prop = true, Ornament = true });
        Assertions.Check(on.Slots.SequenceEqual([SkeletonSlot.MainHand]), "the main hand, which the file has and the actor has out, is taken");
        Assertions.Check(on.Notes.Count(note => note.Contains("prop", StringComparison.Ordinal) && note.Contains("skipped", StringComparison.Ordinal)) == 1,
            "the file's prop, which the actor hasn't out, is noted and left out");
        Assertions.Check(!on.Notes.Any(note => note.Contains("off hand", StringComparison.Ordinal) || note.Contains("ornament", StringComparison.Ordinal)),
            "slots the file doesn't pose aren't mentioned");

        var put = rig.Plan(file, new ImportOptions { Weapons = true }, weaponOut: false);
        Assertions.Check(put.Slots.Count == 0 && put.Notes.Any(note => note.Contains("main hand", StringComparison.Ordinal)), "a weapon put away: noted and skipped");
        var empty = ImportChoice.Plan(file, new ImportOptions { Weapons = true }, rig.BodySkeleton, [], Categories,
            slot => slot == SkeletonSlot.MainHand ? new Skeleton() : null);
        Assertions.Check(empty.Slots.Count == 0, "a slot whose skeleton has no bones yet counts as nothing out");
        var restless = SkeletonOf(PartialSkeleton.Build(0, new PartialIdentity(4, 0x400, WeaponNames.Length), "weapon.sklb", WeaponNames, WeaponParents, -1, -1, null, attached: true));
        var noRest = ImportChoice.Plan(file, new ImportOptions { Weapons = true }, rig.BodySkeleton, [], Categories, slot => slot == SkeletonSlot.MainHand ? restless : null);
        Assertions.Check(noRest.Slots.Count == 0 && noRest.Notes.Any(note => note.Contains("rest pose", StringComparison.Ordinal)),
            "a weapon without a rest pose can't be posed: noted and left out");

        var face = rig.Plan(file, new ImportOptions { Weapons = true, Mode = ImportMode.Face });
        var selected = rig.Plan(file, new ImportOptions { Weapons = true, SelectedBones = true });
        Assertions.Check(face.Slots.Count == 0 && face.Notes.Any(note => note.Contains("Face imports", StringComparison.Ordinal)) &&
                         selected.Slots.Count == 0 && selected.Notes.Any(note => note.Contains("selected bones", StringComparison.Ordinal)),
            "a face import and an import of the selected bones leave the weapons out, and say so");
        var body = rig.Plan(file, new ImportOptions { Weapons = true, Mode = ImportMode.Body, LeftOut = ["weapon", "ex"] });
        Assertions.Check(body.Slots.SequenceEqual([SkeletonSlot.MainHand]), "a body import takes them; the body's weapon category doesn't decide the slots");

        var builtIn = ImportChoice.Plan(new ImportSource(SourceKind.Builtin, "A-pose", file), new ImportOptions { Weapons = true, ModelTransform = true },
            rig.BodySkeleton, [], Categories, _ => rig.WeaponSkeleton);
        Assertions.Check(builtIn.Slots.Count == 0 && builtIn.ModelDifference == null && !builtIn.Options.Weapons && !builtIn.Options.ModelTransform,
            "Brio's A-pose and T-pose never pose the weapons or move the actor");
        var live = ImportChoice.Plan(new ImportSource(SourceKind.LivePose, "x.livepose", file) { Live = [] }, new ImportOptions { Weapons = true }, rig.BodySkeleton, [],
            Categories, _ => rig.WeaponSkeleton);
        Assertions.Check(live.Slots.Count == 0, "a .livepose's adjustments are the body's only");

        // The preview checks the slots every tick through the same routing: a weapon drawn or put away changes them, which begins it again.
        var source = ImportSource.Of(file);
        var armed = new ImportOptions { Weapons = true, Prop = true };
        Assertions.Check(ImportChoice.TakenSlots(source, armed, slot => slot == SkeletonSlot.MainHand ? rig.WeaponSkeleton : null).SequenceEqual(on.Slots) &&
                         ImportChoice.TakenSlots(source, armed, _ => null).Count == 0, "the tick's slots are the plan's, and none once the weapon is put away");
    }

    static void SlotTargets()
    {
        var rig = NewRig();
        var file = SlotFile();
        var fileModel = WeaponModel(WeaponFileLocals());
        var plan = rig.Plan(file, new ImportOptions { Weapons = true });
        var target = ImportChoice.Target(plan, SkeletonSlot.MainHand, rig.Weapon, rig.WeaponBase);
        Assertions.Check(Enumerable.Range(0, WeaponNames.Length).All(b => PoseFixture.Near(target[b].Position, fileModel[b].Position) &&
                                                                          PoseFixture.Near(target[b].Rotation, fileModel[b].Rotation, 1e-5f)),
            "every weapon bone lands on the file's, its root's place in the hand included");
        Assertions.Check(rig.Weapon.Bones[0] is { IsSkeletonRoot: true, IsHidden: false }, "the weapon's root is its skeleton's own and shows (the attached root)");

        var turnsOnly = ImportChoice.Target(rig.Plan(file, new ImportOptions { Weapons = true, Position = false }), SkeletonSlot.MainHand, rig.Weapon, rig.WeaponBase);
        Assertions.Check(PoseFixture.Near(turnsOnly[0].Position, rig.WeaponBase[0].Position) && PoseFixture.Near(turnsOnly[0].Rotation, fileModel[0].Rotation, 1e-5f) &&
                         PoseFixture.Near(turnsOnly[2].Rotation, fileModel[2].Rotation, 1e-5f), "with positions off the weapon only turns");
        var noTurns = ImportChoice.Target(rig.Plan(file, new ImportOptions { Weapons = true, Rotation = false }), SkeletonSlot.MainHand, rig.Weapon, rig.WeaponBase);
        Assertions.Check(PoseFixture.Near(noTurns[0].Position, fileModel[0].Position) && PoseFixture.Near(noTurns[0].Rotation, rig.WeaponBase[0].Rotation, 1e-5f),
            "with rotations off it only moves");

        // The ears and the categories are the body's: with every category left out the weapon still comes.
        var named = ImportChoice.Plan(file, new ImportOptions { Weapons = true, ExcludeEars = true, LeftOut = [.. Categories.Where(category => !category.IsGroup).Select(category => category.Id)] },
            rig.BodySkeleton, [], Categories, slot => slot == SkeletonSlot.MainHand ? rig.WeaponSkeleton : null);
        var all = ImportChoice.Target(named, SkeletonSlot.MainHand, rig.Weapon, rig.WeaponBase);
        Assertions.Check(Enumerable.Range(0, WeaponNames.Length).All(b => PoseFixture.Near(all[b].Rotation, fileModel[b].Rotation, 1e-5f)),
            "every category left out and the ears excluded, the weapon's bones are still chosen");
        var bodyTarget = ImportChoice.Target(named, SkeletonSlot.Body, rig.Body, rig.BodyBase);
        Assertions.Check(FirstDifference(bodyTarget, rig.BodyBase) < 0, "while the body, every category out, is left as it is");
    }

    static void SlotsInOneUndoStep()
    {
        var rig = NewRig();
        var file = SlotFile();
        var plan = rig.Plan(file, new ImportOptions { Weapons = true });
        var before = rig.Store.Snapshot;

        Assertions.Check(rig.Gestures.BeginGroup([Key, WeaponKey], yields: true) && rig.Send(plan), "the preview begins on the body and the weapon");
        Assertions.Check(rig.Edits.Any(edit => edit.Key.Slot == SkeletonSlot.MainHand) && rig.Edits.Any(edit => edit.Key.Slot == SkeletonSlot.Body),
            "both slots have edits");
        rig.Write();
        var weaponFinal = rig.Captures.Latest(WeaponKey)!.Final;
        var fileModel = WeaponModel(WeaponFileLocals());
        Assertions.Check(Enumerable.Range(0, WeaponNames.Length).All(b => PoseFixture.Near(weaponFinal[b].Position, fileModel[b].Position) &&
                                                                          PoseFixture.Near(weaponFinal[b].Rotation, fileModel[b].Rotation, 1e-5f)),
            "the writer puts the weapon where the file had it");
        Assertions.Check(rig.Gestures.CancelGroup() && EditStore.SameActor(rig.Store.Snapshot, before, Key.ObjectIndex) && rig.History.UndoCount(Key.ObjectIndex) == 0,
            "cancel takes the weapon's edits back with the body's");

        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key, WeaponKey]) && rig.Send(plan) && rig.Gestures.EndGroup() && rig.History.UndoCount(Key.ObjectIndex) == 1,
            "applied, the body and the weapon are one undo step");
        var after = rig.Store.Snapshot;
        Assertions.Check(rig.Gestures.Undo(Key.ObjectIndex) && rig.Edits.Length == 0, "undo takes both back");
        Assertions.Check(rig.Gestures.Redo(Key.ObjectIndex) && EditStore.SameActor(rig.Store.Snapshot, after, Key.ObjectIndex), "redo brings both back");

        // The option off: the weapon member sends its pose unchanged and keeps no edits.
        rig.Write();
        Assertions.Check(rig.Gestures.Undo(Key.ObjectIndex) && rig.Gestures.BeginGroup([Key, WeaponKey]) && rig.Send(rig.Plan(file, new ImportOptions())) &&
                         rig.Gestures.EndGroup() && !rig.Edits.Any(edit => edit.Key.Slot == SkeletonSlot.MainHand), "with weapons off the weapon keeps no edits");
    }

    // ---- The actor transform ----

    static void TransformPlan()
    {
        var rig = NewRig();
        var difference = new MotionTransform(new Vector3(1, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f), Vector3.Zero);
        var file = SlotFile() with { ModelDifference = difference };
        Assertions.Check(rig.Plan(file, new ImportOptions()).ModelDifference == null, "off by default: the actor stays");
        Assertions.Check(rig.Plan(file, new ImportOptions { ModelTransform = true }).ModelDifference == difference, "on: the file's difference is taken");
        var none = rig.Plan(file with { ModelDifference = null }, new ImportOptions { ModelTransform = true });
        Assertions.Check(none.ModelDifference == null && none.Notes.Any(note => note.Contains("no actor transform", StringComparison.Ordinal)), "a file without one: noted");
        var hookless = rig.Plan(file, new ImportOptions { ModelTransform = true }, transformable: false);
        Assertions.Check(hookless.ModelDifference == null && hookless.Notes.Any(note => note.Contains("transform can't be set", StringComparison.Ordinal)),
            "without the SetPosition hook the transform isn't taken, and that is said");
    }

    static void TransformInOneUndoStep()
    {
        var rig = NewRig();
        var index = Key.ObjectIndex;
        var start = Place(5, 0, 5, 0.3f);
        var difference = new MotionTransform(new Vector3(0.5f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f), new Vector3(0.1f));
        var plan = rig.Plan(SlotFile() with { ModelDifference = difference }, new ImportOptions { ModelTransform = true });

        // What the preview does: the bones sent, the actor set to where it stood plus the difference (ModelTransformService.Set stores it).
        Assertions.Check(rig.Gestures.BeginGroup([Key, WeaponKey], yields: true) && rig.Send(plan) && rig.Gestures.Group!.ModelStart == null, "the import begins on an actor not moved");
        var moved = start.Moved(plan.ModelDifference!.Value);
        Assertions.Check(rig.Models.Set(index, start, moved) && rig.Models.Set(index, start, moved), "the preview moves the actor, sending again sets the same place");
        Assertions.Check(rig.Gestures.EndGroup() && rig.History.UndoCount(index) == 1, "apply: the bones and the move are one undo step");
        var after = rig.Store.Snapshot;
        var model = rig.Models.Get(index);
        Assertions.Check(model is { } pose && pose.Original == start && Near(pose.Value, moved), "the actor stands where the file moves it, its original kept");

        Assertions.Check(rig.Gestures.Undo(index) && rig.Edits.Length == 0 && rig.Models.Get(index) == null &&
                         rig.Models.TakeRestores() is [(var restored, var original)] && restored == index && original == start,
            "undo takes the bones and the move back at once, the original written back");
        Assertions.Check(rig.Gestures.Redo(index) && EditStore.SameActor(rig.Store.Snapshot, after, index) && rig.Models.Get(index) == model,
            "redo brings both back");

        // A move alone, the bones as they were: still one step, and its undo keeps the bones.
        rig.Write();
        var only = rig.Plan(SlotFile() with { ModelDifference = difference }, new ImportOptions { ModelTransform = true, Rotation = false, Position = false });
        var edits = rig.Store.Snapshot;
        Assertions.Check(rig.Gestures.BeginGroup([Key], yields: true) && rig.SendBody(only) && rig.Gestures.Group!.ModelStart == model,
            "an import that only moves the actor begins on the moved actor");
        var further = model!.Value.Value.Moved(difference);
        rig.Models.Set(index, start, further);
        Assertions.Check(rig.Gestures.EndGroup() && rig.History.UndoCount(index) == 2, "the move alone is an undo step of the import");
        Assertions.Check(rig.Gestures.Undo(index) && rig.Models.Get(index) == model && EditStore.SameActor(rig.Store.Snapshot, edits, index),
            "its undo puts the actor back and leaves the bones' edits");

        // Bone edits and moves of the actor made outside imports keep their own steps around it.
        rig.History.PushModel(index, model, null);
        rig.Models.Restore(index, null);
        Assertions.Check(rig.Gestures.Undo(index) && rig.Models.Get(index) == model && EditStore.SameActor(rig.Store.Snapshot, edits, index),
            "a reset's own model step still undoes alone, the bones kept");
    }

    static void TransformCancel()
    {
        var rig = NewRig();
        var index = Key.ObjectIndex;
        var start = Place(-2, 0, 3);
        var plan = rig.Plan(SlotFile(), new ImportOptions());

        // An actor not moved before the preview: cancel drops the override and queues the original.
        Assertions.Check(rig.Gestures.BeginGroup([Key], yields: true) && rig.SendBody(plan), "a preview begins");
        rig.Models.Set(index, start, Place(-1, 0, 3));
        Assertions.Check(rig.Gestures.CancelGroup() && rig.Models.Get(index) == null && rig.Models.TakeRestores() is [(_, var back)] && back == start,
            "cancel puts the actor back exactly where the game had it");

        // An actor already moved: cancel puts its override back as it was, original and all.
        rig.Models.Set(index, start, Place(0, 0, 3, 0.2f));
        var held = rig.Models.Get(index);
        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key], yields: true) && rig.Gestures.Group!.ModelStart == held, "a preview begins on the moved actor");
        rig.Models.Set(index, start, Place(1, 1, 1, 1, 2));
        Assertions.Check(rig.Gestures.RestoreGroupModel() && rig.Models.Get(index) == held && !rig.Gestures.RestoreGroupModel(),
            "switching the transform off puts the actor back as the preview began, once");
        rig.Models.Set(index, start, Place(1, 1, 1, 1, 2));
        // Another tool beginning cancels the preview through Yield, never through the panel: the actor comes back all the same.
        Assertions.Check(rig.Gestures.Begin(Key) && rig.Gestures.Group == null && rig.Models.Get(index) == held && rig.Models.TakeRestores().Count == 0,
            "a gesture beginning cancels the preview and its move");
        rig.Gestures.Cancel();
        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key], yields: true), "a preview begins again");
        rig.Models.Set(index, start, Place(3, 3, 3));
        Assertions.Check(rig.Gestures.Undo(index) && rig.Models.Get(index) == held && rig.History.UndoCount(index) == 0, "an undo with the preview open cancels its move too");
    }

    static void TransformNone()
    {
        // A rotation as the game may hold it, not of unit length: normalising it alone changes it, which must set nothing.
        var start = new ActorTransform(new Vector3(-2, 0, 3), new Quaternion(0.1f, 0.2f, 0.3f, 0.9f), Vector3.One);
        var none = new MotionTransform(Vector3.Zero, Quaternion.Identity, Vector3.Zero);
        Assertions.Check(start.Moved(none) != start, "the raw rotation comes back normalised from a move of none");
        Assertions.Check(ActorTransform.Imported(start, none) == null && ActorTransform.Imported(start.Normalized(), none) == null,
            "a difference of none moves the actor nowhere, raw rotation or not");
        Assertions.Check(ActorTransform.Imported(start, new MotionTransform(new Vector3(5e-7f, 0, -5e-7f), new Quaternion(0, 0, 0, -1), new Vector3(1e-7f))) == null,
            "nor does one within Brio's tolerance, the identity's negative included");
        var forward = ActorTransform.Imported(start, new MotionTransform(new Vector3(0, 0, 1), Quaternion.Identity, Vector3.Zero));
        Assertions.Check(forward is { } ahead && Near(ahead, start.Normalized() with { Position = new Vector3(-2, 0, 4) }), "a real move moves it");
        Assertions.Check(ActorTransform.Imported(start, new MotionTransform(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f), Vector3.Zero)) != null &&
                         ActorTransform.Imported(start, new MotionTransform(Vector3.Zero, Quaternion.Identity, new Vector3(0.1f))) != null, "so do a turn and a scale alone");

        // The preview's choice on a file whose difference is none: no override and no undo step.
        var rig = NewRig();
        var index = Key.ObjectIndex;
        var plan = rig.Plan(SlotFile() with { ModelDifference = none }, new ImportOptions { ModelTransform = true });
        Assertions.Check(plan.ModelDifference == none && rig.Gestures.BeginGroup([Key], yields: true), "a preview begins with the file's difference of none");
        if (ActorTransform.Imported(start, plan.ModelDifference!.Value) is { } moved)
            rig.Models.Set(index, start, moved);
        else
            rig.Gestures.RestoreGroupModel();
        Assertions.Check(!rig.Gestures.EndGroup() && rig.Models.Get(index) == null && rig.History.UndoCount(index) == 0, "the apply sets nothing and records nothing");
    }

    static void TransformKeepsNewOriginal()
    {
        var rig = NewRig();
        var index = Key.ObjectIndex;
        var first = Place(-2, 0, 3);
        var redrawn = Place(5, 0, -1, 0.7f).Normalized();

        // An actor moved before the preview, redrawn while it is open: the cancel puts the move back on the redraw's original.
        rig.Models.Set(index, first, Place(0, 0, 3, 0.2f));
        var held = rig.Models.Get(index)!.Value;
        Assertions.Check(rig.Gestures.BeginGroup([Key], yields: true), "a preview begins on the moved actor");
        rig.Models.Set(index, first, Place(1, 1, 1, 1, 2));
        rig.Models.Reoriginate(index, redrawn);
        Assertions.Check(rig.Gestures.CancelGroup() && rig.Models.Get(index) is { } back && back.Value == held.Value && back.Original == redrawn,
            "cancel puts the value back and keeps the new original");

        // A redraw alone while it is open: nothing to put back, the new original stays.
        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key], yields: true), "a preview begins again");
        rig.Models.Reoriginate(index, first);
        Assertions.Check(rig.Gestures.CancelGroup() && rig.Models.Get(index) is { } kept && kept.Value == held.Value && kept.Original == first.Normalized(),
            "a redraw alone is no change to put back");

        // An actor not moved before: the cancel writes back the redraw's original, not the one from before.
        rig.Models.Reset(index);
        rig.Models.TakeRestores();
        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key], yields: true), "a preview begins on the actor where the game has it");
        rig.Models.Set(index, first, Place(1, 0, 0));
        rig.Models.Reoriginate(index, redrawn);
        Assertions.Check(rig.Gestures.CancelGroup() && rig.Models.Get(index) == null && rig.Models.TakeRestores() is [(_, var restored)] && restored == redrawn,
            "cancel writes the new original back");

        // Undo after a redraw: the step's value on the new original, and the last undo writes that original back.
        rig.Models.Set(index, first, Place(0, 0, 1));
        rig.History.PushModel(index, null, rig.Models.Get(index));
        var one = rig.Models.Get(index);
        rig.Models.Set(index, first, Place(0, 0, 2));
        rig.History.PushModel(index, one, rig.Models.Get(index));
        rig.Models.Reoriginate(index, redrawn);
        Assertions.Check(rig.Gestures.Undo(index) && rig.Models.Get(index) is { } undone && undone.Value == one!.Value.Value && undone.Original == redrawn,
            "an undo puts the step's value back on the new original");
        Assertions.Check(rig.Gestures.Undo(index) && rig.Models.Get(index) == null && rig.Models.TakeRestores() is [(_, var home)] && home == redrawn,
            "the last undo writes the new original back");
        rig.History.PushModel(index, null, null);
        Assertions.Check(rig.History.UndoCount(index) == 0, "a step that changes nothing isn't recorded");
    }

    // ---- Options ----

    static void OptionsAndPresets()
    {
        var options = new ImportOptions();
        Assertions.Check(!options.Weapons && !options.Prop && !options.Ornament && !options.ModelTransform, "every new option is off by default, as Brio's");
        Assertions.Check(ImportPresets.BuiltInNames.All(name => ImportPresets.BuiltIn(name, Categories) is { Weapons: false, Prop: false, Ornament: false, ModelTransform: false }),
            "the built-in presets keep them off");
        var presets = new Dictionary<string, ImportOptions>();
        var chosen = options with { Weapons = true, Ornament = true, ModelTransform = true };
        ImportPresets.Save(presets, "Armed", chosen);
        Assertions.Check(ImportPresets.Find(presets, "Armed", Categories) is { Weapons: true, Prop: false, Ornament: true, ModelTransform: true },
            "a saved preset carries them");
        Assertions.Check(ImportPresets.Applied(presets["Armed"], new ImportOptions { ApplyOnSelect = true }) is { Weapons: true, ModelTransform: true, ApplyOnSelect: true },
            "applying it takes them, the apply-on-open switch kept");
        Assertions.Check(ImportChoice.Wants(chosen, SkeletonSlot.MainHand) && ImportChoice.Wants(chosen, SkeletonSlot.OffHand) && !ImportChoice.Wants(chosen, SkeletonSlot.Prop) &&
                         ImportChoice.Wants(chosen, SkeletonSlot.Ornament), "the main and off hand go together, the prop and the ornament alone");
        var cmp = new ImportSource(SourceKind.Cmp, "x.cmp", SlotFile()).Effective(chosen);
        Assertions.Check(cmp is { Weapons: false, Ornament: false, ModelTransform: false }, "a .cmp never poses the weapons or moves the actor");
    }

    // ---- Round trip ----

    static void RoundTrip()
    {
        var rig = NewRig();
        var index = Key.ObjectIndex;
        // An actor posed: its weapon in the file's place, its transform moved from where the game had it.
        var weapon = Named(WeaponNames, WeaponModel(WeaponFileLocals()));
        var game = Place(20, 1, -7, 0.7f);
        var pose = new ModelPose(game, Place(21, 1, -6.5f, 1.5f, 1.05f));
        var exported = new PoseFile("Instant", SlotFile().Bones).WithSlot(SkeletonSlot.MainHand, weapon) with
        {
            ModelDifference = pose.Difference(),
            ModelAbsoluteValues = pose.Value.AsMotion(),
        };
        var read = PoseFiles.Parse(PoseFiles.Write(exported));
        var fromClipboard = PoseClipboard.Decode(PoseClipboard.Encode(exported));

        foreach (var (file, label) in new[] { (read, "file"), (fromClipboard, "clipboard") })
        {
            // Imported on the same actor standing where the game had it: the weapon and the actor land where they were.
            var plan = rig.Plan(file, new ImportOptions { Weapons = true, ModelTransform = true });
            rig.Write();
            Assertions.Check(rig.Gestures.BeginGroup([Key, WeaponKey], yields: true) && rig.Send(plan), $"{label}: the import begins");
            rig.Write();
            var final = rig.Captures.Latest(WeaponKey)!.Final;
            Assertions.Check(WeaponNames.Select((name, b) => (name, b)).All(bone => PoseFixture.Near(final[bone.b].Position, weapon[bone.name].Position) &&
                                                                                    PoseFixture.Near(final[bone.b].Rotation, weapon[bone.name].Rotation, 1e-5f)),
                $"{label}: the weapon reads back where it was exported");
            var landed = game.Moved(plan.ModelDifference!.Value);
            Assertions.Check(Near(landed, pose.Value), $"{label}: the actor moved by the file's difference lands where it was exported");
            rig.Models.Set(index, game, landed);
            Assertions.Check(rig.Gestures.CancelGroup() && rig.Models.Get(index) == null && rig.Edits.Length == 0, $"{label}: cancelled, nothing is left");
            rig.Models.TakeRestores();
        }
    }
}
