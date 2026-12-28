using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using System.Text.Json;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.PoseFixture;

namespace InstantPose.Tests;

/// <summary>Pose files (P2.1): reading and writing them, the import's choices bone by bone, and the group gesture a preview is.</summary>
internal static class ImportScenarios
{
    public static void Run()
    {
        Scenarios.Run(ParseBrio);
        Scenarios.Run(ParseKtisisAndAnamnesis);
        Scenarios.Run(ParseRefusals);
        Scenarios.Run(WriteReadRoundTrip);
        Scenarios.Run(RotationOnlyWholeBody);
        Scenarios.Run(SelectedUnderUnimportedParent);
        Scenarios.Run(DescendantsAndAnchors);
        Scenarios.Run(EarsLeftOut);
        Scenarios.Run(FaceGuard);
        Scenarios.Run(OtherProportions);
        Scenarios.Run(FitToBody);
        Scenarios.Run(MissingBonesKeepTheirPose);
        Scenarios.Run(FaceUnderATurnedNeck);
        Scenarios.Run(GroupGestureSteps);
        Scenarios.Run(GroupYieldsAndRefuses);
        Scenarios.Run(GroupCommitsOnYield);
        Scenarios.Run(StartAfterCancelIsFresh);
        Scenarios.Run(PartStrength);
    }

    static readonly PartialKey FaceKey = new(Key.ObjectIndex, SkeletonSlot.Body, 1);

    static readonly ImmutableArray<BoneCategory> Categories = BoneCategories.Load();

    static readonly MotionTransform[] FaceReference =
    [
        MotionTransform.Identity,
        new(new Vector3(0.05f, 0.02f, 0.08f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.2f), Vector3.One),
        new(new Vector3(-0.04f, 0.03f, 0.07f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.3f), Vector3.One),
    ];

    static PartialSkeleton FacePartial() =>
        PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, 3), "face.sklb", ["j_kao", "j_f_a", "j_f_b"], [-1, 0, 0], Head, 0, FaceReference);

    static Skeleton SkeletonOf(params PartialSkeleton[] partials)
    {
        var skeleton = new Skeleton();
        foreach (var partial in partials)
            skeleton.Set(partial);
        skeleton.Link();
        return skeleton;
    }

    static PoseFile FileOf(IEnumerable<(string Name, MotionTransform Model)> bones) =>
        new("Test", bones.ToImmutableDictionary(bone => bone.Name, bone => bone.Model, StringComparer.Ordinal));

    /// <summary>A file of the body fixture: the reference positions (nothing moved) with other turns.</summary>
    static MotionTransform[] FileLocals(MotionTransform[] reference, int seed = 11)
    {
        var turns = Locals(seed);
        return [.. reference.Select((local, b) => local with { Rotation = turns[b].Rotation })];
    }

    static PoseFile BodyFile(MotionTransform[] fileLocals) => FileOf(Names.Select((name, b) => (name, Model(fileLocals)[b])));

    static ImportPlan Plan(PoseFile file, ImportOptions options, Skeleton skeleton, params string[] selection) =>
        ImportChoice.Plan(file, options, skeleton, selection, Categories);

    static MotionTransform[] LocalsOf(PartialSkeleton partial, MotionTransform[] model) => MotionMath.LocalSpace(partial.Description!, model);

    static bool Near(Quaternion a, Quaternion b) => PoseFixture.Near(a, b, 1e-5f);

    /// <summary>The same transform once written and read: positions and scales bit for bit, rotations as near as normalising leaves them.</summary>
    static bool Same(MotionTransform a, MotionTransform b) => a.Position == b.Position && a.Scale == b.Scale && Near(a.Rotation, b.Rotation);

    static bool Same(MotionTransform? a, MotionTransform? b) => a is { } x && b is { } y ? Same(x, y) : a == null && b == null;

    static PoseFile ParseText(string text) => PoseFiles.Parse(Encoding.UTF8.GetBytes(text));

    static void PartStrength()
    {
        var face = FacePartial();
        var from = MotionMath.ModelSpace(face.Description!, FaceReference);
        // The root turns a quarter; the first bone turns too and grows; the second only follows.
        var turned = FaceReference.ToArray();
        turned[0] = turned[0] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2) };
        turned[1] = turned[1] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f), Scale = new Vector3(2) };
        var to = MotionMath.ModelSpace(face.Description!, turned);
        Assertions.Check(ReferenceEquals(PoseBlend.At(face, from, to, 1), to) && ReferenceEquals(PoseBlend.At(face, from, to, 0), from),
            "strength: all is the file's pose, none the actor's own, to the bit");
        var half = PoseBlend.At(face, from, to, 0.5f);
        var local = LocalsOf(face, half);
        Assertions.Check(Near(local[0].Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4)) && Near(local[1].Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f)) &&
                         Near(local[2].Rotation, FaceReference[2].Rotation) && half[1].Scale == new Vector3(1.5f) && half[2].Scale == Vector3.One,
            "strength: at a half each bone turns and grows half its own way, and one below only follows");
        Assertions.Check(Enumerable.Range(1, 2).All(b => MathF.Abs(Vector3.Distance(half[b].Position, half[0].Position) - FaceReference[b].Position.Length()) < 1e-6f),
            "strength: the bones keep their length on the way");
        turned = FaceReference.ToArray();
        turned[1] = turned[1] with { Rotation = Quaternion.Identity };
        to = from.ToArray();
        to[1] = MotionMath.Compose(from[0], turned[1]);
        half = PoseBlend.At(face, from, to, 0.5f);
        Assertions.Check(half[0] == from[0] && half[2] == from[2] && half[1] != from[1], "strength: a bone the import leaves alone stays exactly as it is");
    }

    // ---- Reading and writing ----

    static void ParseBrio()
    {
        var file = ParseText("""
            {
              "FileExtension": ".pose", "TypeName": "Brio Pose", "FileVersion": 3,
              "ModelId": 0, "RaceSexId": "101", "FaceID": 2, "GameVersion": "2026.06.18.0000.0000",
              "Author": "me", "Description": "a pose", "Version": "1", "Tags": ["sit", "chair"], "Base64Image": "AAAA",
              "ModelDifference": { "Position": "1, 0, 0", "Rotation": "0, 0, 0, 1", "Scale": "0, 0, 0" },
              "ModelAbsoluteValues": { "Position": "100, 2, -3", "Rotation": "0, 0.70710677, 0, 0.70710677", "Scale": "1, 1, 1" },
              "Position": "100, 2, -3", "Rotation": "0, 0.70710677, 0, 0.70710677", "Scale": "1, 1, 1",
              "Bones": { "j_kosi": { "Position": "0, 1, 0", "Rotation": "0, 0, 0, 2", "Scale": "1, 1, 1" },
                         "j_far": { "Position": "5000, 0, 0", "Rotation": "0, 0, 0, 1", "Scale": "1, 1, 1" } },
              "MainHand": { "n_root": { "Position": "0, 0, 0", "Rotation": "0, 0, 0, 1", "Scale": "1, 1, 1" } },
              "OffHand": {}, "Prop": {}, "Ornament": {}
            }
            """);
        Assertions.Check(file.Tool == "Brio" && file.TypeName == "Brio Pose" && file.FileVersion == 3, "Brio: the tool, type name and version are read");
        Assertions.Check(file.Bones.Count == 1 && file.Bones["j_kosi"].Rotation == Quaternion.Identity, "Brio: a far bone is skipped and rotations are normalised");
        Assertions.Check(file.MainHand.Count == 1 && file.OffHand.Count == 0 && file.Prop.Count == 0 && file.Ornament.Count == 0, "Brio: the weapon and prop slots are kept");
        Assertions.Check(file.ModelDifference is { } difference && difference.Position == Vector3.UnitX && difference.Scale == Vector3.Zero,
            "Brio: the model difference is kept, its scale a difference");
        Assertions.Check(file.ModelAbsoluteValues is { } absolute && absolute.Position == new Vector3(100, 2, -3) && file.Position == new Vector3(100, 2, -3) &&
                         file.Rotation is { } turn && Near(turn, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)) && file.Scale == Vector3.One,
            "Brio: the absolute values and the legacy root transform are kept, a world position uncapped");
        Assertions.Check(file.ModelId == 0 && file.RaceSexId == "101" && file.FaceId == 2 && file.GameVersion == "2026.06.18.0000.0000",
            "Brio: the model id, race and sex, face and game version are read");
        Assertions.Check(file.Author == "me" && file.Description == "a pose" && file.Version == "1" && file.Tags.SequenceEqual(["sit", "chair"]) &&
                         file.Base64Image == "AAAA", "Brio: the metadata is read");
    }

    static void ParseKtisisAndAnamnesis()
    {
        var ktisis = ParseText("""
            { "FileExtension": ".pose", "TypeName": "Ktisis Pose", "FileVersion": 2,
              "Position": "0, 0, 0", "Rotation": "0, 0, 0, 1", "Scale": "1, 1, 1",
              "Bones": { "j_kosi": { "Position": "0, 1, 0", "Rotation": "0, 0, 0, 1", "Scale": "1, 1, 1" } } }
            """);
        Assertions.Check(ktisis.Tool == "Ktisis" && ktisis.Bones.ContainsKey("j_kosi") && ktisis.ModelDifference == null && ktisis.MainHand.Count == 0,
            "Ktisis: the bones are read, the fields it doesn't write stay empty");

        // Anamnesis's names, with a byte order mark, a comment, a trailing comma and object vectors.
        var text = """
            { "TypeName": "Anamnesis Pose", // a comment
              "Bones": {
                "Waist": { "Position": "0, 1, 0", "Rotation": "0, 0, 0, 1", "Scale": "1, 1, 1" },
                "HandLeft": { "Position": { "X": 0.5, "Y": 1, "Z": 0 }, "Rotation": { "X": 0, "Y": 0, "Z": 0, "W": 1 } },
                "Head": { "Position": "0, 1.6, 0", "Rotation": "0, 0, 0, 1", "Scale": "1, 1, 1" },
                "j_custom": { "Position": "0, 0, 0", "Rotation": "0, 0, 0, 1", "Scale": "1, 1, 1" },
              }
            }
            """;
        var anamnesis = PoseFiles.Parse([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)]);
        Assertions.Check(anamnesis.Tool == "Anamnesis" && anamnesis.Bones.ContainsKey("j_kosi") && anamnesis.Bones.ContainsKey("j_te_l") &&
                         anamnesis.Bones.ContainsKey("j_kao") && anamnesis.Bones.ContainsKey("j_custom") && !anamnesis.Bones.ContainsKey("Waist"),
            "Anamnesis: its names become the game's, others pass through");
        Assertions.Check(anamnesis.Bones["j_te_l"].Position == new Vector3(0.5f, 1, 0) && anamnesis.Bones["j_te_l"].Scale == Vector3.One,
            "Anamnesis: object vectors are read, a missing scale is one");
        Assertions.Check(AnamnesisBoneNames.ToGame("RootHead") == "j_kao" && AnamnesisBoneNames.ToGame("VieraEar01ALeft") == "j_zera_a_l" &&
                         AnamnesisBoneNames.ToGame("j_kosi") == "j_kosi", "Anamnesis: the name table matches Brio's");
    }

    static void ParseRefusals()
    {
        Assertions.Reject(() => ParseText("not json"), "text that isn't JSON is refused");
        Assertions.Reject(() => ParseText("""{ "TypeName": "Brio Pose" }"""), "a file without bones is refused");
        Assertions.Reject(() => ParseText("""{ "Bones": { "j_kosi": { "Position": "0, 1", "Rotation": "0, 0, 0, 1" } } }"""), "a file whose bones can't be read is refused");
        Assertions.Reject(() => ParseText("[1, 2]"), "a JSON array is refused");
        // A bone name that isn't UTF-8: the reader's GetString throws InvalidOperationException, which comes out as the file not being a pose.
        byte[] broken = [.. Encoding.UTF8.GetBytes("{ \"Bones\": { \"j_"), 0xFF, 0xFE, .. Encoding.UTF8.GetBytes("\": { \"Position\": \"0, 0, 0\", \"Rotation\": \"0, 0, 0, 1\" } } }")];
        try
        {
            PoseFiles.Parse(broken);
            Assertions.Fail("a bone name that isn't UTF-8 is refused (it was read)");
        }
        catch (InvalidDataException)
        {
            Assertions.Check(true, "a bone name that isn't UTF-8 is refused as not a pose file");
        }
        Assertions.Reject(() => PoseFiles.Write(FileOf([])), "writing a pose without bones is refused");
    }

    static void WriteReadRoundTrip()
    {
        var bones = Names.Select((name, b) => (name, Model(Locals(3))[b])).ToArray();
        var hand = new MotionTransform(new Vector3(0.1f, -0.2f, 0.3f), Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f)), new Vector3(1, 1.5f, 1));
        var file = FileOf(bones) with
        {
            MainHand = ImmutableDictionary<string, MotionTransform>.Empty.Add("n_root", hand),
            Ornament = ImmutableDictionary<string, MotionTransform>.Empty.Add("n_root", MotionTransform.Identity),
            ModelDifference = new MotionTransform(new Vector3(0.5f, 0, -0.25f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f), new Vector3(0.1f, 0.1f, 0.1f)),
            ModelAbsoluteValues = new MotionTransform(new Vector3(-120.5f, 3, 88.25f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.1f), new Vector3(1.1f, 1.1f, 1.1f)),
            Author = "me",
            Tags = ["one", "two"],
            ModelId = 0,
            RaceSexId = "1801",
            FaceId = 3,
            GameVersion = "2026.06.18.0000.0000",
        };
        var bytes = PoseFiles.Write(file);
        var back = PoseFiles.Parse(bytes);
        Assertions.Check(back.TypeName == "Instant Pose" && back.Tool == "Instant" && back.FileVersion == 3, "round trip: Instant Pose's type name and Brio's version 3");
        Assertions.Check(back.Bones.Count == bones.Length && bones.All(bone => Same(back.Bones[bone.name], bone.Item2)), "round trip: every bone reads back the same");
        Assertions.Check(Same(back.MainHand["n_root"], hand) && back.Ornament.Count == 1 && back.OffHand.Count == 0 && back.Prop.Count == 0, "round trip: the slots read back");
        Assertions.Check(Same(back.ModelDifference, file.ModelDifference) && Same(back.ModelAbsoluteValues, file.ModelAbsoluteValues), "round trip: the actor transform reads back");
        Assertions.Check(back.Position == file.ModelAbsoluteValues.Value.Position && back.Rotation is { } rotation && Near(rotation, file.ModelAbsoluteValues.Value.Rotation) &&
                         back.Scale == file.ModelAbsoluteValues.Value.Scale, "round trip: the legacy root transform is the absolute one");
        Assertions.Check(back.Author == "me" && back.Tags.SequenceEqual(["one", "two"]) && back.ModelId == 0 && back.RaceSexId == "1801" && back.FaceId == 3 &&
                         back.GameVersion == file.GameVersion, "round trip: the metadata reads back");

        // Brio's shape: every vector "x, y, z" and quaternion "x, y, z, w" exactly, the header and the five bone objects there.
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        Assertions.Check(root.GetProperty("FileExtension").GetString() == ".pose" && root.GetProperty("FileVersion").GetInt32() == 3 &&
                         root.GetProperty("ModelId").ValueKind == JsonValueKind.Number && root.GetProperty("RaceSexId").ValueKind == JsonValueKind.String &&
                         root.GetProperty("FaceID").ValueKind == JsonValueKind.Number, "Brio's shape: the header and the metadata's types");
        var parts = true;
        foreach (var slot in new[] { "Bones", "MainHand", "OffHand", "Prop", "Ornament" })
            foreach (var bone in root.GetProperty(slot).EnumerateObject())
                parts &= bone.Value.GetProperty("Position").GetString()!.Split(", ").Length == 3 &&
                         bone.Value.GetProperty("Rotation").GetString()!.Split(", ").Length == 4 &&
                         bone.Value.GetProperty("Scale").GetString()!.Split(", ").Length == 3;
        Assertions.Check(parts, "Brio's shape: vectors have three parts and rotations four, joined by \", \"");

        var bare = PoseFiles.Parse(PoseFiles.Write(FileOf(bones)));
        Assertions.Check(bare.ModelDifference == new MotionTransform(Vector3.Zero, Quaternion.Identity, Vector3.Zero) &&
                         bare.ModelAbsoluteValues == MotionTransform.Identity && bare.MainHand.Count == 0,
            "an unmoved actor is written as an identity difference with a zero scale and empty slots");
    }

    // ---- The import's choices ----

    static void RotationOnlyWholeBody()
    {
        var reference = PoseFixture.Locals();
        var body = Partial(reference);
        var skeleton = SkeletonOf(body);
        var fileLocals = FileLocals(reference);
        // The file's positions moved, which the import must not take.
        fileLocals[Arm] = fileLocals[Arm] with { Position = fileLocals[Arm].Position + new Vector3(0.1f, 0, 0) };
        var file = BodyFile(fileLocals);
        var pose = Model(PoseFixture.Locals(5));
        var plan = Plan(file, new ImportOptions { Position = false }, skeleton);
        var target = ImportChoice.Target(plan, body, pose);
        var fileModel = Model(fileLocals);
        Assertions.Check(Enumerable.Range(0, Names.Length).All(b => Near(target[b].Rotation, fileModel[b].Rotation)), "rotation only: every bone lands on the file's rotation");
        var before = LocalsOf(body, pose);
        var after = LocalsOf(body, target);
        Assertions.Check(Enumerable.Range(0, Names.Length).All(b => PoseFixture.Near(after[b].Position, before[b].Position)), "rotation only: the positions under each parent are kept");
        Assertions.Check(Enumerable.Range(0, Names.Length).All(b => target[b].Scale == pose[b].Scale), "rotation only: the scales are kept exactly");
        Assertions.Check(!plan.Positions && plan.Notes.Any(note => note.Contains("only rotations are imported", StringComparison.Ordinal)), "rotation only: the note says bones only turn");
    }

    static void SelectedUnderUnimportedParent()
    {
        var reference = PoseFixture.Locals();
        var body = Partial(reference);
        var skeleton = SkeletonOf(body);
        var fileLocals = FileLocals(reference);
        fileLocals[Arm] = fileLocals[Arm] with { Position = fileLocals[Arm].Position + new Vector3(0.1f, 0, 0) };
        var pose = Model(PoseFixture.Locals(5));
        var plan = Plan(BodyFile(fileLocals), new ImportOptions { SelectedBones = true, Position = true }, skeleton, "j_ude_a_l");
        var target = ImportChoice.Target(plan, body, pose);
        var expected = MotionMath.Compose(pose[Spine], fileLocals[Arm]);
        Assertions.Check(PoseFixture.Near(target[Arm].Position, expected.Position) && Near(target[Arm].Rotation, expected.Rotation),
            "a selected bone under a parent left out takes its file-local pose under the current parent");
        var hand = MotionMath.Compose(target[Arm], LocalsOf(body, pose)[Hand]);
        Assertions.Check(PoseFixture.Near(target[Hand].Position, hand.Position) && Near(target[Hand].Rotation, hand.Rotation) && target[Hand].Scale == pose[Hand].Scale,
            "the bone below it, not selected, follows it with its own local pose");
        Assertions.Check(new[] { Root, Hips, Spine, Leg, Head }.All(b => target[b] == pose[b]), "the bones not selected nor below it stay bit for bit");
    }

    static void DescendantsAndAnchors()
    {
        var reference = PoseFixture.Locals();
        var body = Partial(reference);
        var skeleton = SkeletonOf(body);
        var fileLocals = FileLocals(reference);
        fileLocals[Arm] = fileLocals[Arm] with { Position = fileLocals[Arm].Position + new Vector3(0.1f, 0, 0) };
        fileLocals[Hand] = fileLocals[Hand] with { Position = fileLocals[Hand].Position + new Vector3(0, 0.1f, 0) };
        var file = BodyFile(fileLocals);
        var pose = Model(PoseFixture.Locals(5));
        var current = LocalsOf(body, pose);

        var alone = LocalsOf(body, ImportChoice.Target(Plan(file, new ImportOptions { SelectedBones = true }, skeleton, "j_ude_a_l"), body, pose));
        Assertions.Check(Near(alone[Hand].Rotation, current[Hand].Rotation), "without descendants the bone below keeps its own turn");
        var below = LocalsOf(body, ImportChoice.Target(Plan(file, new ImportOptions { SelectedBones = true, Descendants = true }, skeleton, "j_ude_a_l"), body, pose));
        Assertions.Check(Near(below[Hand].Rotation, fileLocals[Hand].Rotation) && PoseFixture.Near(below[Hand].Position, fileLocals[Hand].Position),
            "with descendants the bone below takes the file's pose");
        Assertions.Check(PoseFixture.Near(below[Arm].Position, fileLocals[Arm].Position), "without anchors the selected top bone takes the file's position");
        var anchored = LocalsOf(body, ImportChoice.Target(Plan(file, new ImportOptions { SelectedBones = true, Descendants = true, Anchors = true }, skeleton, "j_ude_a_l"), body, pose));
        Assertions.Check(PoseFixture.Near(anchored[Arm].Position, current[Arm].Position) && Near(anchored[Arm].Rotation, fileLocals[Arm].Rotation),
            "anchors: the top bone of the selection keeps its place and turns");
        Assertions.Check(PoseFixture.Near(anchored[Hand].Position, fileLocals[Hand].Position), "anchors: the bones below the top still take the file's positions");
        var none = Plan(file, new ImportOptions { SelectedBones = true }, skeleton);
        Assertions.Check(ImportChoice.Target(none, body, pose).SequenceEqual(pose) && none.Notes.Any(note => note.Contains("No bones", StringComparison.Ordinal)),
            "an empty selection imports nothing and says so");
    }

    static void EarsLeftOut()
    {
        string[] names = ["n_root", "j_kosi", "j_sebo_a", "j_kao", "j_mimi_l"];
        var reference = PoseFixture.Locals()[..5];
        var partial = PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, 5), "body.sklb", names, [-1, 0, 1, 2, 3], -1, -1, reference);
        var skeleton = SkeletonOf(partial);
        var turns = PoseFixture.Locals(11);
        var fileLocals = reference.Select((local, b) => local with { Rotation = turns[b].Rotation }).ToArray();
        var fileModel = MotionMath.ModelSpace(partial.Description!, fileLocals);
        var file = FileOf(names.Select((name, b) => (name, fileModel[b])));
        var pose = MotionMath.ModelSpace(partial.Description!, PoseFixture.Locals(5)[..5]);
        var current = LocalsOf(partial, pose);
        var kept = LocalsOf(partial, ImportChoice.Target(Plan(file, new ImportOptions { ExcludeEars = true }, skeleton), partial, pose));
        Assertions.Check(Near(kept[4].Rotation, current[4].Rotation) && Near(kept[3].Rotation, fileLocals[3].Rotation), "ears left out keep their own turn, the head takes the file's");
        var taken = LocalsOf(partial, ImportChoice.Target(Plan(file, new ImportOptions(), skeleton), partial, pose));
        Assertions.Check(Near(taken[4].Rotation, fileLocals[4].Rotation), "ears in take the file's turn");
        Assertions.Check(ImportChoice.EarBones.Contains("j_zerd_b_r") && ImportChoice.EarBones.Contains("n_ear_a_l"), "the ear list has Ktisis's ear and bunny ear bones");
    }

    static void FaceGuard()
    {
        var reference = PoseFixture.Locals();
        var body = Partial(reference);
        var face = FacePartial();
        var skeleton = SkeletonOf(body, face);
        var fileLocals = FileLocals(reference);
        var fileModel = Model(fileLocals);
        var file = FileOf(Names.Select((name, b) => (name, fileModel[b])).Append(("j_f_face", fileModel[Head])).Append(("j_f_a", fileModel[Head])));
        var pose = Model(PoseFixture.Locals(5));
        var facePose = MotionMath.ModelSpace(face.Description!, FaceReference);

        var guarded = Plan(file, new ImportOptions(), skeleton);
        Assertions.Check(guarded.FaceGuarded && !guarded.Takes(1) && guarded.Takes(0) && guarded.Notes.Any(note => note.Contains("Dawntrail", StringComparison.Ordinal)),
            "a file with a Dawntrail face on a character without one: the guard leaves the face out and says so");
        Assertions.Check(ImportChoice.Target(guarded, face, facePose).SequenceEqual(facePose), "the guarded face keeps its pose");
        var bodyLocals = LocalsOf(body, ImportChoice.Target(guarded, body, pose));
        Assertions.Check(Near(bodyLocals[Head].Rotation, LocalsOf(body, pose)[Head].Rotation) && Near(bodyLocals[Spine].Rotation, fileLocals[Spine].Rotation),
            "the guard leaves the head out too; the rest of the body is imported");
        var off = Plan(file, new ImportOptions { FaceGuard = false }, skeleton);
        Assertions.Check(!off.FaceGuarded && off.Takes(1) && Near(LocalsOf(body, ImportChoice.Target(off, body, pose))[Head].Rotation, fileLocals[Head].Rotation),
            "with the guard off the face and the head are imported");
        var same = Plan(FileOf(Names.Select((name, b) => (name, fileModel[b]))), new ImportOptions(), skeleton);
        Assertions.Check(!same.FaceGuarded, "neither face a Dawntrail one: no guard");
        // A body-only file on a Dawntrail face: nothing of a face to guard against, so the head turn is imported and no note.
        var withDawntrail = SkeletonOf(body, PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, 3), "face.sklb", ["j_kao", "j_f_face", "j_f_b"], [-1, 0, 0], Head, 0, FaceReference));
        var bodyFile = Plan(FileOf(Names.Select((name, b) => (name, fileModel[b]))), new ImportOptions(), withDawntrail);
        Assertions.Check(!bodyFile.FaceGuarded && bodyFile.Takes(1) && !bodyFile.Notes.Any(note => note.Contains("Dawntrail", StringComparison.Ordinal)) &&
                         Near(LocalsOf(body, ImportChoice.Target(bodyFile, body, pose))[Head].Rotation, fileLocals[Head].Rotation),
            "a file without face bones never fires the guard: its head turn is imported");
        var faceOnly = Plan(file, new ImportOptions { FaceGuard = false, Mode = ImportMode.Face }, skeleton);
        var bodyOnly = Plan(file, new ImportOptions { Mode = ImportMode.Body }, skeleton);
        Assertions.Check(faceOnly.Takes(1) && !faceOnly.Takes(0) && ImportChoice.Target(faceOnly, body, pose).SequenceEqual(pose) && bodyOnly.Takes(0) && !bodyOnly.Takes(1),
            "Face mode takes partials 1 and 2 only, Body mode the rest");
    }

    static void OtherProportions()
    {
        var reference = PoseFixture.Locals();
        var body = Partial(reference);
        var skeleton = SkeletonOf(body);
        // A body half again as long everywhere.
        var fileLocals = FileLocals(reference).Select(local => local with { Position = local.Position * 1.5f }).ToArray();
        var file = BodyFile(fileLocals);
        var auto = Plan(file, new ImportOptions(), skeleton);
        Assertions.Check(auto.OtherProportions && !auto.Positions && auto.Notes.Any(note => note.Contains("different body type", StringComparison.Ordinal)),
            "a file from other proportions turns positions off by default and says so");
        var pose = Model(PoseFixture.Locals(5));
        var after = LocalsOf(body, ImportChoice.Target(auto, body, pose));
        Assertions.Check(PoseFixture.Near(after[Arm].Position, LocalsOf(body, pose)[Arm].Position), "its positions are left out");
        var forced = Plan(file, new ImportOptions { Position = true }, skeleton);
        Assertions.Check(forced.OtherProportions && forced.Positions && !forced.Notes.Any(note => note.Contains("different body type", StringComparison.Ordinal)),
            "positions asked for by hand are taken all the same");
        Assertions.Check(!Plan(BodyFile(FileLocals(reference)), new ImportOptions(), skeleton).OtherProportions, "a file of the same proportions isn't flagged");
    }

    static void FitToBody()
    {
        var rig = RigFixture.Miqote;
        var bones = rig.Skeleton.Bones;
        var rest = bones.Select(b => MotionTransform.From(b.Reference)).ToArray();
        var body = PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, bones.Length), "modded.sklb",
            bones.Select(b => b.Name).ToArray(), bones.Select(b => b.Parent).ToArray(), -1, -1, rest, human: true);
        var skeleton = SkeletonOf(body);
        var start = MotionMath.ModelSpace(rig.Skeleton, rig.Start);
        var hara = rig.At("n_hara");
        var elbow = rig.At("j_ude_b_l");
        var hand = rig.At("j_te_l");
        var knee = rig.At("j_asi_b_l");
        var sit = new Vector3(.3f, .52f, -.4f);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .7f);
        int[] joints = [elbow, hand, knee, rig.At("j_asi_d_r"), rig.At("j_kubi"), rig.At("j_sebo_c")];

        PoseFile FileAt(float size)
        {
            // Only the major links change. The many matching extra bones used to outvote them.
            var locals = rest.ToArray();
            foreach (var (b, bone) in bones.Index())
                if (bone.Name.StartsWith("j_asi_", StringComparison.Ordinal) || bone.Name.StartsWith("j_ude_", StringComparison.Ordinal) ||
                    bone.Name.StartsWith("j_te_", StringComparison.Ordinal) || bone.Name.StartsWith("j_sebo_", StringComparison.Ordinal) || bone.Name is "j_kubi" or "j_kao")
                    locals[b] = locals[b] with { Position = locals[b].Position * size };
            locals[hara] = locals[hara] with { Position = sit with { Y = sit.Y * size } };
            locals[elbow] = locals[elbow] with { Rotation = turn };
            locals[hand] = locals[hand] with { Scale = new Vector3(1.7f) };
            var model = MotionMath.ModelSpace(rig.Skeleton, locals);
            return FileOf(bones.Select((bone, b) => (bone.Name, model[b])));
        }

        var options = new ImportOptions { Position = true, Scale = true };
        foreach (var size in new[] { .45f, 1.4f })
        {
            var file = FileAt(size);
            var auto = Plan(file, new ImportOptions(), skeleton);
            var plan = Plan(file, options, skeleton);
            Assertions.Check(auto is { OtherProportions: true, FitBody: true, Positions: true } && plan.FitBody &&
                             plan.Notes.Any(n => n.Contains("Fitted", StringComparison.Ordinal)), "fit is automatic even with Position on, without a race tag");
            var target = ImportChoice.Target(plan, body, start);
            var after = LocalsOf(body, target);
            Assertions.Check(joints.All(b => PoseFixture.Near(after[b].Position, rest[b].Position)) && Near(after[elbow].Rotation, turn) &&
                             target[hand].Scale == start[hand].Scale, "the actor keeps its joint spacing and scale under the file's rotations");
            Assertions.Check(PoseFixture.Near(after[hara].Position, sit), "fit adapts sitting height and keeps the file's horizontal placement");
            var written = OffsetConverter.Apply(body, start, OffsetConverter.ToOffsets(body, start, target));
            Assertions.Check(joints.All(b => PoseFixture.Near(written[b].Position, target[b].Position)), "the fitted joints survive the writer");
        }

        var tall = FileAt(1.4f);
        var raw = Plan(tall, options with { FitToBody = false }, skeleton);
        var stretched = ImportChoice.Target(raw, body, start);
        var before = LocalsOf(body, stretched);
        Assertions.Check(!raw.FitBody && PoseFixture.Near(before[hand].Position, rest[hand].Position * 1.4f) &&
                         stretched[hand].Scale == tall.Bones["j_te_l"].Scale, "opting out imports intentional stretching and scales");
        var match = FileAt(1);
        var move = match.Bones["j_te_l"] with { Position = match.Bones["j_te_l"].Position + .04f * Vector3.UnitZ };
        var same = Plan(match with { Bones = match.Bones.SetItem("j_te_l", move) }, options, skeleton);
        var repaired = ImportChoice.Target(same, body, stretched);
        Assertions.Check(!same.FitBody && !same.OtherProportions && PoseFixture.Near(repaired[hand].Position, move.Position) &&
                         PoseFixture.Near(LocalsOf(body, repaired)[knee].Position, rest[knee].Position),
            "a compatible file repairs stale lengths but still moves an individual wrist");
        var anchors = Plan(tall, options with { SelectedBones = true, Descendants = true, Anchors = true }, skeleton, "j_ude_b_l");
        var selected = LocalsOf(body, ImportChoice.Target(anchors, body, stretched));
        Assertions.Check(PoseFixture.Near(selected[elbow].Position, before[elbow].Position) && PoseFixture.Near(selected[hand].Position, rest[hand].Position) &&
                         PoseFixture.Near(selected[knee].Position, before[knee].Position), "fit respects anchors, descendants and the selection");
        var upper = Plan(tall with { Bones = tall.Bones.Remove("j_asi_c_r").Remove("j_asi_b_l") }, options, skeleton);
        Assertions.Check(upper.FitBody && MathF.Abs(LocalsOf(body, ImportChoice.Target(upper, body, start))[hara].Position.Y - rig.Start[hara].Position.Y) < .0001f,
            "without either complete leg the actor keeps its height");
        var sparse = tall with { Bones = tall.Bones.RemoveRange(tall.Bones.Keys.Except(["j_te_l", "j_te_r", "j_kao", "j_asi_d_l", "j_asi_d_r"])) };
        Assertions.Check(!Plan(sparse, options, skeleton).FitBody, "a missing parent never supplies evidence for a fit");
        var off = Plan(tall, new ImportOptions { Position = false }, skeleton);
        var turns = LocalsOf(body, ImportChoice.Target(off, body, stretched));
        Assertions.Check(!off.FitBody && joints.All(b => PoseFixture.Near(turns[b].Position, before[b].Position)), "rotation only leaves even a stretched pose alone");
        Assertions.Check(!Plan(tall, options with { Mode = ImportMode.Face }, skeleton).FitBody &&
                         !Plan(tall, options with { EveryPosition = true }, skeleton).FitBody &&
                         !Plan(tall, options with { EveryPositionOf = new HashSet<int> { 0 } }, skeleton).FitBody,
            "face-only and exact restores never fit the body");
    }

    static void MissingBonesKeepTheirPose()
    {
        var reference = PoseFixture.Locals();
        var body = Partial(reference);
        var skeleton = SkeletonOf(body);
        var fileLocals = FileLocals(reference);
        var fileModel = Model(fileLocals);
        var file = FileOf(Names.Select((name, b) => (name, fileModel[b])).Where(bone => bone.name != "j_te_l").Append(("j_extra", MotionTransform.Identity)));
        var pose = Model(PoseFixture.Locals(5));
        var plan = Plan(file, new ImportOptions(), skeleton);
        var after = LocalsOf(body, ImportChoice.Target(plan, body, pose));
        var before = LocalsOf(body, pose);
        Assertions.Check(Near(after[Hand].Rotation, before[Hand].Rotation) && PoseFixture.Near(after[Hand].Position, before[Hand].Position) &&
                         Near(after[Arm].Rotation, fileLocals[Arm].Rotation), "a bone the file lacks keeps its pose under its imported parent");
        Assertions.Check(plan.Missing == 1 && plan.Notes.Any(note => note.Contains("j_extra", StringComparison.Ordinal)), "a file bone the character lacks is counted and named");
        Assertions.Check(plan.MissingBones.SequenceEqual(["j_extra"]) && plan.MissingNote is { } note && plan.Notes.Contains(note) &&
                         Plan(FileOf(Names.Select((name, b) => (name, fileModel[b]))), new ImportOptions(), skeleton) is { MissingBones.Count: 0, MissingNote: null },
            "the missing bones are listed by name, with the note that names them");
    }

    // ---- Through the gestures ----

    /// <summary>One writer frame for the body and the face, with the writer's reparenting: the face root takes the body's final head.</summary>
    static void Write(PoseCaptures captures, EditStore store, PartialSkeleton body, MotionTransform[] bodyBase, PartialSkeleton face, MotionTransform[] faceBase)
    {
        captures.Frame++;
        var bodyCapture = captures.For(Key, body);
        bodyBase.CopyTo(bodyCapture.Base, 0);
        var bodyFinal = OffsetConverter.Apply(body, bodyBase, Stored(store, Key, body));
        bodyFinal.CopyTo(bodyCapture.Final, 0);
        bodyCapture.Frame = captures.Frame;
        var faceCapture = captures.For(FaceKey, face);
        faceBase.CopyTo(faceCapture.Base, 0);
        var applied = OffsetConverter.Apply(face, faceBase, Stored(store, FaceKey, face));
        var root = bodyFinal[Head];
        for (var b = 0; b < applied.Length; b++)
            faceCapture.Final[b] = b == 0 ? root : MotionMath.Compose(root, MotionMath.Relative(applied[0], applied[b]));
        faceCapture.Frame = captures.Frame;
    }

    sealed record Rig(PoseCaptures Captures, EditStore Store, PoseHistory History, PoseGestures Gestures, PartialSkeleton Body, PartialSkeleton Face,
        Skeleton Skeleton, MotionTransform[] BodyBase, MotionTransform[] FaceBase)
    {
        public void Write() => ImportScenarios.Write(Captures, Store, Body, BodyBase, Face, FaceBase);

        public int Edits => EditStore.ActorEdits(Store.Snapshot, Key.ObjectIndex).Length;

        /// <summary>Sends both partials their import targets.</summary>
        public bool Send(ImportPlan plan) =>
            Gestures.Update(Key, pose => ImportChoice.Target(plan, Body, pose)) & Gestures.Update(FaceKey, pose => ImportChoice.Target(plan, Face, pose));
    }

    static Rig NewRig()
    {
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var reference = PoseFixture.Locals();
        var body = Partial(reference);
        var face = FacePartial();
        var bodyBase = Model(reference);
        var faceBase = new MotionTransform[3];
        for (var b = 0; b < 3; b++)
            faceBase[b] = b == 0 ? bodyBase[Head] : MotionMath.Compose(bodyBase[Head], FaceReference[b]);
        var rig = new Rig(captures, store, history, new PoseGestures(store, history, captures), body, face, SkeletonOf(body, face), bodyBase, faceBase);
        rig.Write();
        return rig;
    }

    /// <summary>A file turning the neck and the head and the face bones, at the body's own proportions.</summary>
    static (PoseFile File, MotionTransform[] BodyModel, MotionTransform[] FaceLocals) NeckFile()
    {
        var reference = PoseFixture.Locals();
        var fileLocals = FileLocals(reference);
        fileLocals[Head] = fileLocals[Head] with { Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.7f) * fileLocals[Head].Rotation) };
        var bodyModel = Model(fileLocals);
        var faceLocals = FaceReference.Select((local, b) => b == 0 ? local : local with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.25f * b) }).ToArray();
        var file = FileOf(Names.Select((name, b) => (name, bodyModel[b]))
            .Append(("j_f_a", MotionMath.Compose(bodyModel[Head], faceLocals[1])))
            .Append(("j_f_b", MotionMath.Compose(bodyModel[Head], faceLocals[2]))));
        return (file, bodyModel, faceLocals);
    }

    static void FaceUnderATurnedNeck()
    {
        var rig = NewRig();
        var (file, bodyModel, faceLocals) = NeckFile();
        var plan = Plan(file, new ImportOptions(), rig.Skeleton);
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey], yields: true) && rig.Send(plan), "the import begins and sends on the body and the face");
        rig.Write();
        var bodyFinal = rig.Captures.Latest(Key)!.Final;
        var faceFinal = rig.Captures.Latest(FaceKey)!.Final;
        Assertions.Check(Enumerable.Range(0, Names.Length).All(b => Near(bodyFinal[b].Rotation, bodyModel[b].Rotation)), "the body lands on the file's turns, the neck turned");
        Assertions.Check(Near(faceFinal[0].Rotation, bodyModel[Head].Rotation), "the face root follows the new head");
        var landed = true;
        for (var b = 1; b < 3; b++)
        {
            var local = MotionMath.Relative(faceFinal[0], faceFinal[b]);
            // Face bones never take a file's positions (Instant Edit's rule): their turns are the file's, their places their own.
            landed &= Near(local.Rotation, faceLocals[b].Rotation) && PoseFixture.Near(local.Position, FaceReference[b].Position);
        }
        Assertions.Check(landed, "the face bones land at the file's local turns under the new head");
        Assertions.Check(rig.Gestures.EndGroup() && rig.History.UndoCount(Key.ObjectIndex) == 1, "the import ends as one undo step");
    }

    static void GroupGestureSteps()
    {
        var rig = NewRig();
        var plan = Plan(NeckFile().File, new ImportOptions(), rig.Skeleton);
        // An edit from before the import, which a cancel must put back.
        rig.Store.Set(new BoneKey(Key.ObjectIndex, SkeletonSlot.Body, 0, "j_kosi"), new BoneOffset(new Vector3(0, 0.05f, 0), Quaternion.Identity, Vector3.Zero));
        var before = rig.Store.Snapshot;
        rig.Write();

        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey]) && rig.Send(plan), "a group begins on two partials and updates each");
        var withImport = rig.Store.Snapshot;
        Assertions.Check(withImport.Any(edit => edit.Key.PartialKey == FaceKey) && withImport.Any(edit => edit.Key.PartialKey == Key && edit.Key.Bone != "j_kosi"),
            "both partials have edits");
        Assertions.Check(rig.Gestures.CancelGroup() && EditStore.SameActor(rig.Store.Snapshot, before, Key.ObjectIndex) && rig.Gestures.Group == null &&
                         rig.History.UndoCount(Key.ObjectIndex) == 0, "cancel puts the actor's edits back as they were, no undo step");
        Assertions.Check(!rig.Captures.IsWatched(Key) && !rig.Captures.IsWatched(FaceKey), "the group's watches come off");

        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey]) && rig.Send(plan) && rig.Gestures.EndGroup(), "a group ends");
        var after = rig.Store.Snapshot;
        Assertions.Check(rig.History.UndoCount(Key.ObjectIndex) == 1, "the whole import is one undo step");
        Assertions.Check(rig.Gestures.Undo(Key.ObjectIndex) && EditStore.SameActor(rig.Store.Snapshot, before, Key.ObjectIndex), "undo puts both partials back at once");
        Assertions.Check(rig.Gestures.Redo(Key.ObjectIndex) && EditStore.SameActor(rig.Store.Snapshot, after, Key.ObjectIndex), "redo brings both back");

        // A member left as it was (the face in Body mode) sends all the same, and keeps no edits.
        rig.Write();
        var bodyOnly = Plan(NeckFile().File, new ImportOptions { Mode = ImportMode.Body }, rig.Skeleton);
        var steps = rig.History.UndoCount(Key.ObjectIndex);
        Assertions.Check(rig.Gestures.Undo(Key.ObjectIndex) && rig.Gestures.BeginGroup([Key, FaceKey]) && rig.Send(bodyOnly) && rig.Gestures.EndGroup() &&
                         !rig.Store.Snapshot.Any(edit => edit.Key.PartialKey == FaceKey) && rig.History.UndoCount(Key.ObjectIndex) == steps,
            "a Body import sends the face unchanged: one step, no face edits");
    }

    static void GroupYieldsAndRefuses()
    {
        var rig = NewRig();
        var plan = Plan(NeckFile().File, new ImportOptions(), rig.Skeleton);

        Assertions.Check(!rig.Gestures.BeginGroup([Key, new PartialKey(Key.ObjectIndex, SkeletonSlot.Body, 5)]) && rig.Gestures.Group == null &&
                         !rig.Captures.IsWatched(Key), "a group with a partial not copied begins on none and leaves no watch");
        Assertions.Check(!rig.Gestures.BeginGroup([Key, new PartialKey(Key.ObjectIndex + 1, SkeletonSlot.Body, 0)]) && !rig.Gestures.BeginGroup([]) &&
                         !rig.Gestures.BeginGroup([Key, Key]), "a group spanning actors, empty or repeating a partial is refused");

        // A preview yields: a gesture beginning cancels it.
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey], yields: true) && rig.Send(plan), "a preview begins");
        Assertions.Check(rig.Gestures.Begin(Key) && rig.Gestures.Group == null && rig.Edits == 0, "a gesture beginning cancels the preview, its edits gone");
        rig.Gestures.Cancel();

        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey], yields: true) && rig.Send(plan), "a preview begins again");
        Assertions.Check(rig.Gestures.Undo(Key.ObjectIndex) && rig.Gestures.Group == null && rig.Edits == 0 && rig.History.UndoCount(Key.ObjectIndex) == 0,
            "undo with a preview open only cancels the preview");
        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey], yields: true) && rig.Send(plan) && rig.Gestures.Clear(Key.ObjectIndex, PoseTargets.WholeActor) == 0 &&
                         rig.Gestures.Group == null, "a reset cancels the preview first");

        // An apply on select doesn't yield: other tools wait for it.
        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey]) && rig.Send(plan), "a group that doesn't yield begins");
        Assertions.Check(!rig.Gestures.Begin(Key) && !rig.Gestures.Undo(Key.ObjectIndex) && !rig.Gestures.Yield() && rig.Gestures.Group != null,
            "it refuses a gesture and an undo");
        Assertions.Check(rig.Gestures.EndGroup() && rig.History.UndoCount(Key.ObjectIndex) == 1, "and ends as one undo step");
        Assertions.Check(rig.Gestures.Begin(Key) && !rig.Gestures.BeginGroup([Key, FaceKey]), "a group can't begin under a gesture");
        rig.Gestures.Cancel();
        rig.Gestures.Reset();
        Assertions.Check(rig.Gestures.Group == null && rig.Gestures.Active == null, "reset forgets every gesture");
    }

    static void GroupCommitsOnYield()
    {
        var rig = NewRig();
        var plan = Plan(NeckFile().File, new ImportOptions(), rig.Skeleton);
        var commits = 0;
        void Commit()
        {
            commits++;
            rig.Gestures.EndGroup();
        }

        // A preview whose owner keeps it (a pose import's, the pose applied): a gesture beginning has the owner end it as one undo step.
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey], yields: true, yieldCommit: Commit) && rig.Send(plan), "a preview that is kept begins");
        var sent = rig.Store.Snapshot;
        rig.Write();
        Assertions.Check(rig.Gestures.Begin(Key, GestureMode.Start) && commits == 1 && rig.Gestures.Group == null &&
                         rig.History.UndoCount(Key.ObjectIndex) == 1 && EditStore.SameActor(rig.Store.Snapshot, sent, Key.ObjectIndex),
            "a gesture beginning keeps the preview: one undo step, its edits kept");
        var expected = OffsetConverter.Placed(rig.Body, rig.BodyBase, Stored(rig.Store, Key, rig.Body));
        Assertions.Check(FirstDifference(rig.Gestures.Active!.Start, expected) < 0, "the gesture's start is the base with the kept edits");
        rig.Gestures.Cancel();
        Assertions.Check(EditStore.SameActor(rig.Store.Snapshot, sent, Key.ObjectIndex), "cancelling the gesture leaves the kept pose");

        // An undo still takes the preview back, without the owner.
        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey], yields: true, yieldCommit: Commit) && rig.Send(plan), "a kept preview begins again");
        Assertions.Check(rig.Gestures.Undo(Key.ObjectIndex) && rig.Gestures.Group == null && commits == 1 && rig.History.UndoCount(Key.ObjectIndex) == 1 &&
                         EditStore.SameActor(rig.Store.Snapshot, sent, Key.ObjectIndex), "undo with it open cancels it, the owner not asked");

        // An owner that doesn't end it leaves it cancelled.
        Assertions.Check(rig.Gestures.Undo(Key.ObjectIndex) && rig.Edits == 0, "undo takes the kept pose back");
        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey], yields: true, yieldCommit: () => commits++) && rig.Send(plan) && rig.Edits > 0, "a preview begins");
        Assertions.Check(rig.Gestures.Yield() && commits == 2 && rig.Gestures.Group == null && rig.Edits == 0 && rig.History.UndoCount(Key.ObjectIndex) == 0,
            "a yield whose owner didn't end it cancels it");

        // A redo with a kept preview open cancels it, as an undo does, so the step undone is still there to redo.
        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey], yields: true, yieldCommit: Commit) && rig.Send(plan), "a kept preview begins over the step undone");
        Assertions.Check(rig.Gestures.Redo(Key.ObjectIndex) && rig.Gestures.Group == null && commits == 2 && rig.History.UndoCount(Key.ObjectIndex) == 1 &&
                         EditStore.SameActor(rig.Store.Snapshot, sent, Key.ObjectIndex), "redo cancels the preview, not the owner, and redoes the step");

        // Nothing to redo (a redo hotkey pressed anyway): the preview stays open.
        rig.Write();
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey], yields: true, yieldCommit: Commit) && rig.Send(plan) && rig.History.RedoCount(Key.ObjectIndex) == 0,
            "a kept preview begins with nothing to redo");
        Assertions.Check(!rig.Gestures.Redo(Key.ObjectIndex) && rig.Gestures.Group is { Yields: true } && commits == 2, "a redo with nothing to redo leaves the preview open");
        rig.Gestures.CancelGroup();
    }

    static void StartAfterCancelIsFresh()
    {
        var rig = NewRig();
        var plan = Plan(NeckFile().File, new ImportOptions(), rig.Skeleton);
        Assertions.Check(rig.Gestures.BeginGroup([Key, FaceKey], yields: true) && rig.Send(plan), "a preview begins");
        rig.Write();
        var stale = rig.Captures.Latest(Key)!.Final.ToArray();
        // In the same frame as the copies that show the preview, a gesture cancels it and begins: its start is the pose without the preview.
        Assertions.Check(rig.Gestures.Begin(Key, GestureMode.Start), "a gesture begins over the preview");
        var start = rig.Gestures.Active!.Start;
        var expected = OffsetConverter.Placed(rig.Body, rig.BodyBase, Stored(rig.Store, Key, rig.Body));
        Assertions.Check(FirstDifference(start, expected) < 0 && FirstDifference(start, stale) >= 0,
            "its start pose is the base with the restored edits, not the frame's stale final pose");
        rig.Gestures.Cancel();
        rig.Write();
        Assertions.Check(rig.Gestures.Begin(Key, GestureMode.Start) && FirstDifference(rig.Gestures.Active!.Start, rig.Captures.Latest(Key)!.Final) < 0,
            "a frame later the start is the final pose again");
        rig.Gestures.Cancel();
    }
}
