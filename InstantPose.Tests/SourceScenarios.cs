using System.Collections.Immutable;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.PoseFixture;

namespace InstantPose.Tests;

/// <summary>
/// The import's other sources (P2.2): Brio's clipboard format both ways, .cmp files, .livepose files read and played as edits, Brio's
/// A-pose and T-pose, the importer presets, the stash's one-step restore and the export's metadata.
/// </summary>
internal static class SourceScenarios
{
    public static void Run()
    {
        Scenarios.Run(ClipboardRoundTrip);
        Scenarios.Run(ClipboardFromBrio);
        Scenarios.Run(ClipboardRefusals);
        Scenarios.Run(CmpDecode);
        Scenarios.Run(CmpImportsRotationsOnly);
        Scenarios.Run(LivePoseRead);
        Scenarios.Run(LivePoseStacks);
        Scenarios.Run(LivePoseLeftOut);
        Scenarios.Run(LivePoseThroughGestures);
        Scenarios.Run(BuiltInPosesRotationOnly);
        Scenarios.Run(PresetsSaveAndApply);
        Scenarios.Run(StashRestoresAsOneStep);
        Scenarios.Run(MetadataAndImages);
    }

    static readonly ImmutableArray<BoneCategory> Categories = BoneCategories.Load();

    static PoseFile FileOf(IEnumerable<(string Name, MotionTransform Model)> bones) =>
        new("Test", bones.ToImmutableDictionary(bone => bone.Name, bone => bone.Model, StringComparer.Ordinal));

    static Skeleton SkeletonOf(params PartialSkeleton[] partials)
    {
        var skeleton = new Skeleton();
        foreach (var partial in partials)
            skeleton.Set(partial);
        skeleton.Link();
        return skeleton;
    }

    static bool Near(Quaternion a, Quaternion b) => PoseFixture.Near(a, b, 1e-5f);

    static bool Same(MotionTransform a, MotionTransform b) => PoseFixture.Near(a.Position, b.Position, 1e-6f) && PoseFixture.Near(a.Scale, b.Scale, 1e-6f) && Near(a.Rotation, b.Rotation);

    // ---- Clipboard ----

    static void ClipboardRoundTrip()
    {
        var model = Model(Locals(3));
        var file = FileOf(Names.Select((name, b) => (name, model[b]))) with
        {
            MainHand = ImmutableDictionary<string, MotionTransform>.Empty.Add("n_root", new MotionTransform(new Vector3(0.1f, 0.2f, 0.3f), Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f)), Vector3.One)),
            ModelDifference = new MotionTransform(new Vector3(0.5f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f), new Vector3(0.1f, 0.1f, 0.1f)),
            ModelAbsoluteValues = new MotionTransform(new Vector3(-120.5f, 3, 88.25f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.1f), Vector3.One),
            RaceSexId = "1801",
            FaceId = 3,
            GameVersion = "2026.06.18.0000.0000",
        };
        var text = PoseClipboard.Encode(file);
        var back = PoseClipboard.Decode(text);
        Assertions.Check(back.Bones.Count == file.Bones.Count && file.Bones.All(bone => Same(back.Bones[bone.Key], bone.Value)), "clipboard round trip: every bone reads back");
        Assertions.Check(Same(back.MainHand["n_root"], file.MainHand["n_root"]) && back.ModelDifference is { } difference && Same(difference, file.ModelDifference.Value) &&
                         back.ModelAbsoluteValues is { } absolute && Same(absolute, file.ModelAbsoluteValues.Value),
            "clipboard round trip: the slots and the actor transform read back");
        Assertions.Check(back.RaceSexId == "1801" && back.FaceId == 3 && back.GameVersion == file.GameVersion && back.TypeName == "Instant Pose",
            "clipboard round trip: the metadata Brio's clipboard keeps reads back");

        // Unpacked as Brio's FromCompressedBase64 does: the version byte, then JSON its PoseFile deserialises with object vectors.
        var raw = Unpack(text);
        Assertions.Check(raw[0] == 1, "clipboard: Brio's version byte 1 leads");
        var brio = JsonSerializer.Deserialize<BrioPoseFile>(Encoding.UTF8.GetString(raw, 1, raw.Length - 1), BrioOptions)!;
        Assertions.Check(brio.Bones.Count == file.Bones.Count && file.Bones.All(bone => brio.Bones[bone.Key].Position == bone.Value.Position &&
                                                                                       Near(brio.Bones[bone.Key].Rotation, bone.Value.Rotation)) &&
                         brio.ModelAbsoluteValues.Position == file.ModelAbsoluteValues.Value.Position && brio.RaceSexId == "1801" && brio.FaceID == 3 &&
                         brio.MainHand.ContainsKey("n_root"), "clipboard: Brio's own types read Instant Pose's copy");

        // A .pose file's JSON pasted as text.
        var plain = PoseClipboard.Decode("  " + Encoding.UTF8.GetString(PoseFiles.Write(file)) + "\n");
        Assertions.Check(plain.Bones.Count == file.Bones.Count && Same(plain.Bones["j_te_l"], file.Bones["j_te_l"]), "a .pose file's text pastes as a pose");
    }

    static void ClipboardFromBrio()
    {
        // Built as Brio's ToCompressedBase64 builds it: its PoseFile serialised with IncludeFields, a version byte, GZip, base64.
        var turn = Quaternion.Normalize(new Quaternion(0.2f, -0.1f, 0.3f, 0.9f));
        var pose = new BrioPoseFile
        {
            TypeName = "Brio Pose",
            RaceSexId = "101",
            Bones =
            {
                ["Waist"] = new BrioBone { Position = new Vector3(0, 1, 0), Rotation = Quaternion.Identity, Scale = Vector3.One },
                ["j_kosi"] = new BrioBone { Position = new Vector3(0, 1.05f, 0.01f), Rotation = turn, Scale = Vector3.One },
            },
            OffHand = { ["n_root"] = new BrioBone { Position = Vector3.UnitX, Rotation = Quaternion.Identity, Scale = Vector3.One } },
            ModelDifference = new BrioBone { Position = new Vector3(0.5f, 0, 0), Rotation = Quaternion.Identity, Scale = Vector3.Zero },
            ModelAbsoluteValues = new BrioBone { Position = new Vector3(10, 0, -4), Rotation = Quaternion.Identity, Scale = Vector3.One },
            Position = new Vector3(10, 0, -4),
            Rotation = Quaternion.Identity,
            Scale = Vector3.One,
        };
        var text = BrioCompress(pose, 1);
        var file = PoseClipboard.Decode(text);
        Assertions.Check(file.Tool == "Brio" && file.Bones["j_kosi"].Position == new Vector3(0, 1.05f, 0.01f) && Near(file.Bones["j_kosi"].Rotation, turn),
            "Brio's clipboard bytes: a bone's object vectors and turn are read");
        Assertions.Check(file.OffHand.Count == 1 && file.ModelDifference is { } difference && difference.Position == new Vector3(0.5f, 0, 0) && difference.Scale == Vector3.Zero &&
                         file.ModelAbsoluteValues?.Position == new Vector3(10, 0, -4) && file.RaceSexId == "101" && file.FaceId == null,
            "Brio's clipboard bytes: the slots, the actor transform and the metadata are read");
        Assertions.Check(file.Bones.Count == 1, "Brio's clipboard bytes: Anamnesis's Waist becomes j_kosi, as on a file (the later one wins)");
        Assertions.Check(PoseClipboard.Decode(BrioCompress(pose, 2)).Bones.Count == 1, "another version byte is read all the same, as Brio's pose paste does");
    }

    static void ClipboardRefusals()
    {
        Assertions.Reject(() => PoseClipboard.Decode(""), "empty clipboard text is refused");
        Assertions.Reject(() => PoseClipboard.Decode("not base64 !"), "text that is neither a pose nor base64 is refused");
        Assertions.Reject(() => PoseClipboard.Decode(Convert.ToBase64String(Encoding.UTF8.GetBytes("plain bytes"))), "base64 that isn't GZip is refused");
        Assertions.Reject(() => PoseClipboard.Decode(new string('A', PoseFiles.MaximumBytes + 1)), "text larger than a pose file is refused");
        // A small paste that unpacks past the cap: refused while unpacking.
        using var packed = new MemoryStream();
        using (var zip = new GZipStream(packed, CompressionLevel.Fastest))
        {
            var zeros = new byte[1 << 20];
            for (var i = 0; i < PoseFiles.MaximumBytes / zeros.Length + 1; i++)
                zip.Write(zeros);
        }
        var bomb = Convert.ToBase64String(packed.ToArray());
        try
        {
            PoseClipboard.Decode(bomb);
            Assertions.Fail("a paste that unpacks larger than a pose file is refused (it was read)");
        }
        catch (InvalidDataException e)
        {
            Assertions.Check(e.Message.Contains("too large", StringComparison.Ordinal), "a paste that unpacks larger than a pose file is refused as too large");
        }
    }

    static readonly JsonSerializerOptions BrioOptions = new() { IncludeFields = true };

    /// <summary>Brio's <c>Clipboard.ToCompressedBase64</c>, line for line.</summary>
    static string BrioCompress<T>(T data, byte version)
    {
        var json = JsonSerializer.Serialize(data, BrioOptions);
        var bytes = Encoding.UTF8.GetBytes(json);
        using var compressedStream = new MemoryStream();
        using (var zipStream = new GZipStream(compressedStream, CompressionMode.Compress))
        {
            // Brio: new ReadOnlySpan<byte>(&version, 1), without the unsafe block.
            zipStream.Write(new ReadOnlySpan<byte>(in version));
            zipStream.Write(bytes, 0, bytes.Length);
        }
        return Convert.ToBase64String(compressedStream.ToArray());
    }

    static byte[] Unpack(string base64)
    {
        using var zip = new GZipStream(new MemoryStream(Convert.FromBase64String(base64)), CompressionMode.Decompress);
        using var result = new MemoryStream();
        zip.CopyTo(result);
        return result.ToArray();
    }

    /// <summary>Brio's <c>PoseData.Bone</c> as its clipboard serialises it.</summary>
    sealed class BrioBone
    {
        public Vector3 Position { get; set; }
        public Quaternion Rotation { get; set; }
        public Vector3 Scale { get; set; }
    }

    /// <summary>Brio's <c>PoseFile</c> (<c>Files/PoseFile.cs</c> with <c>JsonDocumentBase</c>'s metadata), its tags left null as its clipboard copy has them.</summary>
    sealed class BrioPoseFile
    {
        public string? Author { get; set; }
        public string? Description { get; set; }
        public string? Version { get; set; }
        public string? Base64Image { get; set; }
        public object? Tags { get; set; }
        public BrioBone ModelDifference { get; set; } = new() { Rotation = Quaternion.Identity };
        public BrioBone ModelAbsoluteValues { get; set; } = new() { Rotation = Quaternion.Identity, Scale = Vector3.One };
        public Dictionary<string, BrioBone> Bones { get; set; } = [];
        public Dictionary<string, BrioBone> MainHand { get; set; } = [];
        public Dictionary<string, BrioBone> OffHand { get; set; } = [];
        public Dictionary<string, BrioBone> Prop { get; set; } = [];
        public Dictionary<string, BrioBone> Ornament { get; set; } = [];
        public Vector3 Position { get; set; }
        public Quaternion Rotation { get; set; }
        public Vector3 Scale { get; set; }
        public string FileExtension => ".pose";
        public int FileVersion { get; set; } = 3;
        public string TypeName { get; set; } = "Brio Pose";
        public int ModelId { get; set; }
        public string? RaceSexId { get; set; }
        public int? FaceID { get; set; }
        public string GameVersion { get; set; } = "2026.06.18.0000.0000";
    }

    // ---- .cmp ----

    static string Hex(params float[] values) =>
        string.Join(" ", values.SelectMany(BitConverter.GetBytes).Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));

    static void CmpDecode()
    {
        var waist = Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f));
        var text = $$"""
            { "Race": "8", "Type": "x",
              "Waist": "{{Hex(waist.X * 2, waist.Y * 2, waist.Z * 2, waist.W * 2)}}", "WaistSize": "{{Hex(1, 1.5f, 1)}}",
              "Neck": "null", "Head": "{{Hex(0, 0, 0, 0)}}", "SpineA": null,
              "ClothSideALeft": "{{Hex(0, 0, 0, 1)}}", "ClothSideALefSizet": "{{Hex(2, 2, 2)}}",
              "HrothBrowLeft": "{{Hex(0, 0, 0, 1)}}", "VieraEar01ALeft": "{{Hex(0, 0.6f, 0, 0.8f)}}",
              "ArmLeftSize": "{{Hex(1, 2, 3)}}" }
            """;
        var file = CmpFiles.Parse(Encoding.UTF8.GetBytes(text));
        Assertions.Check(file.Tool == "CMTool" && Near(file.Bones["j_kosi"].Rotation, waist) && file.Bones["j_kosi"].Scale == new Vector3(1, 1.5f, 1) &&
                         file.Bones["j_kosi"].Position == Vector3.Zero, "cmp: hex turns and scales are read by Anamnesis's names, positions zero");
        Assertions.Check(!file.Bones.ContainsKey("j_kubi") && !file.Bones.ContainsKey("j_kao") && !file.Bones.ContainsKey("j_sebo_a"),
            "cmp: a missing, \"null\" or zero turn is not in the file (never a zero quaternion)");
        Assertions.Check(!file.Bones.ContainsKey("j_ude_a_l") && file.Bones.Count == 3, "cmp: a scale without a turn is not a bone of the file");
        Assertions.Check(file.Bones["j_sk_s_a_l"].Scale == new Vector3(2, 2, 2), "cmp: ClothSideALeft's scale is read from CMTool's misspelt key");
        Assertions.Check(file.Bones.ContainsKey("j_zera_a_l") && !file.Bones.Keys.Any(name => name.StartsWith("Hroth", StringComparison.Ordinal) || name == "j_f_mayu_l"),
            "cmp: on a Viera file the Viera bones are kept and the Hrothgar ones dropped");
        var hroth = CmpFiles.Parse(Encoding.UTF8.GetBytes(text.Replace("\"Race\": \"8\"", "\"Race\": 7")));
        Assertions.Check(!hroth.Bones.ContainsKey("j_zera_a_l") && hroth.Bones.Count == 3, "cmp: on a Hrothgar file the Viera bones are dropped and the Hrothgar ones kept");
        Assertions.Reject(() => CmpFiles.Parse(Encoding.UTF8.GetBytes($$"""{ "Waist": "{{Hex(0, 0, 0, 1)}}" }""")), "cmp: a file without a race is refused");
        Assertions.Reject(() => CmpFiles.Parse(Encoding.UTF8.GetBytes("""{ "Race": "1", "Waist": "zz 00" }""")), "cmp: a value that isn't hex bytes is refused");
        Assertions.Reject(() => CmpFiles.Parse(Encoding.UTF8.GetBytes("""{ "Race": "1", "Waist": "00 00 80 3F" }""")), "cmp: a turn shorter than sixteen bytes is refused");
        Assertions.Reject(() => CmpFiles.Parse(Encoding.UTF8.GetBytes("""{ "Race": "1", "Neck": "null" }""")), "cmp: a file without a turn is refused");
        Assertions.Reject(() => CmpFiles.Parse(Encoding.UTF8.GetBytes("[1]")), "cmp: JSON that isn't an object is refused");
    }

    static void CmpImportsRotationsOnly()
    {
        var reference = Locals();
        var body = Partial(reference);
        var skeleton = SkeletonOf(body);
        var turns = Locals(11);
        var fileModel = Model([.. reference.Select((local, b) => local with { Rotation = turns[b].Rotation })]);
        var file = FileOf(Names.Select((name, b) => (name, fileModel[b] with { Position = Vector3.Zero }))) with { Tool = "CMTool" };
        var source = new ImportSource(SourceKind.Cmp, "pose.cmp", file);
        var plan = ImportChoice.Plan(source, new ImportOptions { Rotation = false, Position = true, Scale = true }, skeleton, [], Categories);
        Assertions.Check(plan.Options.Rotation && plan.Options.Position == false && !plan.Options.Scale && !plan.Positions && !plan.OtherProportions,
            "cmp import: rotations only, whatever the options say, and no proportions judged on its zero positions");
        Assertions.Check(plan.Notes.Any(note => note.Contains(".cmp", StringComparison.Ordinal)) && !plan.Notes.Any(note => note.Contains("Positions are off", StringComparison.Ordinal)),
            "cmp import: the note says why");
        var pose = Model(Locals(5));
        var target = ImportChoice.Target(plan, body, pose);
        var before = MotionMath.LocalSpace(body.Description!, pose);
        var after = MotionMath.LocalSpace(body.Description!, target);
        Assertions.Check(Enumerable.Range(0, Names.Length).All(b => Near(target[b].Rotation, fileModel[b].Rotation) && PoseFixture.Near(after[b].Position, before[b].Position) &&
                                                                    target[b].Scale == pose[b].Scale),
            "cmp import: the file's turns land, the positions under each parent and the scales stay");
    }

    // ---- .livepose ----

    // Instant Edit's test rig: n_root ─ j_kosi ─ j_sebo_a ─ j_kubi, j_kosi ─ j_asi_a_l.
    static readonly string[] RigNames = ["n_root", "j_kosi", "j_sebo_a", "j_kubi", "j_asi_a_l"];
    static readonly short[] RigParents = [-1, 0, 1, 2, 1];
    const int RigRoot = 0, RigHips = 1, RigSpine = 2, RigNeck = 3, RigLeg = 4;

    static MotionTransform T(float y = 0) => new(new Vector3(0, y, 0), Quaternion.Identity, Vector3.One);

    static PartialSkeleton Rig() =>
        PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, 5), "body.sklb", RigNames, RigParents, -1, -1, [T(), T(1), T(.1f), T(.4f), T(-.1f)]);

    static PoseStack Stack(Vector3? position = null, Quaternion? rotation = null, Vector3? scale = null,
        PoseComponents propagate = PoseComponents.Position | PoseComponents.Rotation, bool ik = false) =>
        new(position ?? Vector3.Zero, rotation ?? Quaternion.Identity, scale ?? Vector3.Zero, propagate, ik);

    static PoseBone Bone(string name, int partial = 0, params PoseStack[] stacks) => new(new PoseBoneId(name, partial), [.. stacks]);

    /// <summary>
    /// The rig's target for <paramref name="bones"/> on its rest pose, with <paramref name="current"/> as its edits (none by default), and the
    /// pose it was built on.
    /// </summary>
    static (MotionTransform[] Pose, MotionTransform[] Target, ImportPlan Plan) Live(ImportOptions options, BoneOffset[]? current, params PoseBone[] bones) =>
        LiveOn([], options, current, bones);

    /// <summary><see cref="Live"/> with <paramref name="selection"/> as the selected bones.</summary>
    static (MotionTransform[] Pose, MotionTransform[] Target, ImportPlan Plan) LiveOn(string[] selection, ImportOptions options, BoneOffset[]? current, params PoseBone[] bones)
    {
        var rig = Rig();
        var basePose = MotionMath.ModelSpace(rig.Description!, [.. rig.Description!.Bones.Select(bone => MotionTransform.From(bone.Reference))]);
        current ??= [.. Enumerable.Repeat(BoneOffset.Identity, 5)];
        var plan = ImportChoice.Plan(LivePoses.Source("test.livepose", [.. bones]), options, SkeletonOf(rig), selection, Categories);
        var pose = OffsetConverter.Placed(rig, basePose, current);
        return (pose, LivePoses.Target(plan, rig, basePose, current, pose), plan);
    }

    static void LivePoseRead()
    {
        // Instant Edit's TimelineToolsFixture.LivePoseFiles, as it is.
        const string file = """
        {
          "TypeName": "Live Pose",
          "Data": [
            { "BonePoseInfoId": { "BoneName": "j_te_l", "Partial": 0, "Slot": 0 },
              "Stacks": [ { "Transform": { "Position": { "X": 0.0, "Y": 0.0, "Z": 0.0 },
                "Rotation": { "X": -0.12590674, "Y": 0.0035848762, "Z": -0.019161014, "W": 0.99185055, "IsIdentity": false },
                "Scale": { "X": 7.1525574E-07, "Y": 1.5497208E-06, "Z": 1.1920929E-07 } }, "Propogate": 3 } ] },
            { "BonePoseInfoId": { "BoneName": "j_kao", "Partial": 0, "Slot": 0 }, "Stacks": [] },
            { "BonePoseInfoId": { "BoneName": "j_kubi", "Partial": 0, "Slot": 0 },
              "Stacks": [ { "Transform": { "Position": { "X": 0.1, "Y": 0, "Z": 0 }, "Rotation": { "X": 0, "Y": 0, "Z": 0, "W": 0 },
                "Scale": { "X": 0, "Y": 0, "Z": 0 } }, "IK_Enabled": true } ] }
          ]
        }
        """;
        var bones = LivePoses.ReadFile(file);
        Assertions.Check(bones.Length == 2 && bones[0].Id == new PoseBoneId("j_te_l", 0) && bones[0].Stacks[0].Propagate == (PoseComponents)3 &&
                         Math.Abs(bones[0].Stacks[0].Rotation.W - .99185055f) < 1e-5f,
            "a .livepose file reads as LivePose's own stacks; a bone without stacks is skipped");
        Assertions.Check(bones[1].Stacks[0].Rotation == Quaternion.Identity && bones[1].Stacks[0].Ik &&
                         bones[1].Stacks[0].Propagate == (PoseComponents.Position | PoseComponents.Rotation),
            "an all-zero rotation reads as none, IK is kept as on, and a missing Propogate reaches the children as LivePose's default");
        Assertions.Reject(() => LivePoses.ReadFile("{ \"Bones\": {} }"), "a .pose file is not a LivePose file");
        Assertions.Reject(() => LivePoses.ReadFile("not json"), "text that isn't JSON");
        Assertions.Reject(() => LivePoses.ReadFile("""{ "Data": [ 1 ] }"""), "a bone entry that isn't an object is refused as a file that is not a LivePose file");
        Assertions.Reject(() => LivePoses.ReadFile("""{ "Data": [ { "BonePoseInfoId": { "BoneName": 7 } } ] }"""), "a bone name that isn't text is refused the same way");
        Assertions.Reject(() => LivePoses.ReadFile("""{ "Data": [ { "BonePoseInfoId": { "BoneName": "a" }, "Stacks": [ { "Transform": { "Rotation": { "X": "x" } } } ] } ] }"""),
            "an adjustment that can't be read");
        Assertions.Check(LivePoses.Parse([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(file)]).Length == 2, "a .livepose with a byte order mark is read");
        Assertions.Reject(() => LivePoses.Parse([0x7B, 0xFF, 0x7D]), "bytes that aren't UTF-8 are not a LivePose file");

        // Valid JSON of the wrong shape inside a stack: each refused as not a LivePose file, never an InvalidOperationException.
        static string Stacks(string stacks) => $$"""{ "Data": [ { "BonePoseInfoId": { "BoneName": "a" }, "Stacks": {{stacks}} } ] }""";
        foreach (var (stacks, what) in new[]
                 {
                     ("[ 1 ]", "a stack that isn't an object"), ("""[ { "Transform": 5 } ]""", "a transform that isn't an object"),
                     ("""[ { "Transform": { "Position": 3 } } ]""", "a position that isn't an object"),
                     ("""[ { "Transform": { "Rotation": [ 0, 0, 0, 1 ] } } ]""", "a rotation that is an array"),
                     ("""[ { "Transform": { "Scale": null } } ]""", "a null scale"),
                 })
        {
            var json = Stacks(stacks);
            Assertions.Reject(() => LivePoses.ReadFile(json), $"{what} is not a LivePose file");
            Assertions.Reject(() => LivePoses.Parse(Encoding.UTF8.GetBytes(json)), $"{what}, read from bytes, is not a LivePose file");
        }
    }

    static void LivePoseStacks()
    {
        var turnA = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f);
        var turnB = Quaternion.CreateFromAxisAngle(Vector3.UnitX, .2f);

        // Instant Edit's TimelineToolsFixture.LivePose cases, on the target pose rather than an offset layer.
        var (rest, summed, _) = Live(new ImportOptions(), null, Bone("j_kubi", 0, Stack(rotation: turnA), Stack(rotation: turnB, position: new Vector3(0, .01f, 0))));
        Assertions.Check(Near(summed[RigNeck].Rotation, turnA * turnB) && PoseFixture.Near(summed[RigNeck].Position, rest[RigNeck].Position + new Vector3(0, .01f, 0)) &&
                         summed[RigNeck].Scale == Vector3.One,
            "a bone's stacks add up in order: turns one after the other in its own axes, moves summed in character space");
        Assertions.Check(Enumerable.Range(0, RigNeck).Concat([RigLeg]).All(b => summed[b] == rest[b]), "the bones the file doesn't adjust stay bit for bit");

        var (_, scaled, _) = Live(new ImportOptions { Scale = true }, null, Bone("j_sebo_a", 0, Stack(scale: new Vector3(.25f, 0, 0))));
        Assertions.Check(PoseFixture.Near(scaled[RigSpine].Scale, new Vector3(1.25f, 1, 1)) && PoseFixture.Near(scaled[RigNeck].Scale, Vector3.One) &&
                         PoseFixture.Near(scaled[RigNeck].Position, rest[RigNeck].Position),
            "LivePose's added scale stays on its bone (its default): the child keeps its scale and its place");
        var (_, unscaled, _) = Live(new ImportOptions(), null, Bone("j_sebo_a", 0, Stack(scale: new Vector3(.25f, 0, 0))));
        Assertions.Check(unscaled.SequenceEqual(rest), "with Scale off a scale-only adjustment changes nothing");

        var (_, kept, _) = Live(new ImportOptions(), null, Bone("j_kosi", 0, Stack(position: new Vector3(.1f, 0, 0), propagate: PoseComponents.Rotation)));
        Assertions.Check(PoseFixture.Near(kept[RigHips].Position, rest[RigHips].Position + new Vector3(.1f, 0, 0)) &&
                         new[] { RigSpine, RigNeck, RigLeg }.All(b => PoseFixture.Near(kept[b].Position, rest[b].Position)),
            "a move kept from the children leaves every bone below where it was");

        var (_, turned, _) = Live(new ImportOptions(), null, Bone("j_sebo_a", 0, Stack(rotation: turnA, propagate: PoseComponents.Position)));
        Assertions.Check(Near(turned[RigSpine].Rotation, turnA) && Same(turned[RigNeck], rest[RigNeck]),
            "a turn kept from the children turns the bone alone: the bones below keep their place and turn (Instant Edit could only name it)");

        var (_, carried, _) = Live(new ImportOptions(), null, Bone("j_sebo_a", 0, Stack(rotation: turnA)));
        Assertions.Check(Near(carried[RigNeck].Rotation, turnA) && PoseFixture.Near(carried[RigNeck].Position, rest[RigSpine].Position + Vector3.Transform(new Vector3(0, .4f, 0), turnA)),
            "a turn that reaches the children carries them round with it");

        // An imported child under an imported parent starts from the frame the parent's stacks let it see (Instant Edit's Offsets).
        var (_, keptMove, _) = Live(new ImportOptions(), null,
            Bone("j_kosi", 0, Stack(position: new Vector3(.1f, 0, 0), propagate: PoseComponents.Rotation)), Bone("j_sebo_a", 0, Stack(rotation: turnA)));
        Assertions.Check(PoseFixture.Near(keptMove[RigHips].Position, rest[RigHips].Position + new Vector3(.1f, 0, 0)) &&
                         PoseFixture.Near(keptMove[RigSpine].Position, rest[RigSpine].Position) && Near(keptMove[RigSpine].Rotation, turnA) &&
                         PoseFixture.Near(keptMove[RigNeck].Position, rest[RigSpine].Position + Vector3.Transform(new Vector3(0, .4f, 0), turnA)),
            "an imported parent's move kept from its children doesn't move an imported child: it turns in place");
        var (_, keptTurn, _) = Live(new ImportOptions(), null,
            Bone("j_kosi", 0, Stack(rotation: turnB, propagate: PoseComponents.Position)), Bone("j_sebo_a", 0, Stack(rotation: turnA)));
        Assertions.Check(Near(keptTurn[RigHips].Rotation, turnB) && PoseFixture.Near(keptTurn[RigSpine].Position, rest[RigSpine].Position) &&
                         Near(keptTurn[RigSpine].Rotation, turnA) && PoseFixture.Near(keptTurn[RigLeg].Position, rest[RigLeg].Position),
            "an imported parent's turn kept from its children doesn't turn an imported child: it takes its own turn alone");
        var (_, passed, _) = Live(new ImportOptions(), null,
            Bone("j_kosi", 0, Stack(position: new Vector3(.1f, 0, 0))), Bone("j_sebo_a", 0, Stack(rotation: turnA)));
        Assertions.Check(PoseFixture.Near(passed[RigSpine].Position, rest[RigSpine].Position + new Vector3(.1f, 0, 0)) && Near(passed[RigSpine].Rotation, turnA),
            "a parent's move that reaches the children takes an imported child with it");

        // Anchors: the top of a selected run keeps its place and only turns, as ImportChoice.Target keeps it.
        var anchoredOptions = new ImportOptions { SelectedBones = true, Anchors = true };
        var spineStack = Bone("j_sebo_a", 0, Stack(position: new Vector3(.1f, 0, 0), rotation: turnA));
        var (_, anchored, _) = LiveOn(["j_sebo_a", "j_kubi"], anchoredOptions, null, spineStack);
        Assertions.Check(PoseFixture.Near(anchored[RigSpine].Position, rest[RigSpine].Position) && Near(anchored[RigSpine].Rotation, turnA) &&
                         PoseFixture.Near(anchored[RigNeck].Position, rest[RigSpine].Position + Vector3.Transform(new Vector3(0, .4f, 0), turnA)),
            "an anchored bone keeps its position and takes the turn; the bones below turn with it");
        var (_, unanchored, _) = LiveOn(["j_sebo_a", "j_kubi"], anchoredOptions with { Anchors = false }, null, spineStack);
        Assertions.Check(PoseFixture.Near(unanchored[RigSpine].Position, rest[RigSpine].Position + new Vector3(.1f, 0, 0)),
            "without anchors the same selected bone takes the move");

        // An edit on the adjusted bone is replaced, not added to; an edit elsewhere stays.
        var edits = Enumerable.Repeat(BoneOffset.Identity, 5).ToArray();
        edits[RigNeck] = new BoneOffset(new Vector3(0, 0, .05f), turnB, Vector3.Zero);
        edits[RigLeg] = new BoneOffset(Vector3.Zero, turnB, Vector3.Zero);
        var (_, replaced, _) = Live(new ImportOptions(), edits, Bone("j_kubi", 0, Stack(rotation: turnA)));
        Assertions.Check(Near(replaced[RigNeck].Rotation, turnA) && PoseFixture.Near(replaced[RigNeck].Position, rest[RigNeck].Position + new Vector3(0, 0, .05f)) &&
                         Near(replaced[RigLeg].Rotation, turnB),
            "the adjusted bone's turn replaces its edit's (its move, which the file doesn't set, stays); another bone keeps its edit");
        var (_, noTurn, _) = Live(new ImportOptions { Rotation = false }, null, Bone("j_kubi", 0, Stack(rotation: turnA)));
        Assertions.Check(noTurn.SequenceEqual(rest), "with Rotation off a turn-only adjustment changes nothing");
    }

    static void LivePoseLeftOut()
    {
        var turnA = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f);
        var bones = new[]
        {
            Bone("iv_nothere", 0, Stack(rotation: turnA)), Bone("j_kubi", 0, Stack(rotation: turnA, ik: true)),
            Bone("j_kosi", 1, Stack(rotation: turnA)), Bone("j_kosi", 0, Stack()), new PoseBone(new PoseBoneId("n_root", 0, 1), [Stack(rotation: turnA)]),
        };
        var (rest, target, plan) = Live(new ImportOptions(), null, bones);
        Assertions.Check(target.SequenceEqual(rest), "bones the skeleton lacks, IK stacks, another partial's and empty stacks change nothing");
        Assertions.Check(plan.Missing == 1 && plan.Notes.Any(note => note.Contains("iv_nothere", StringComparison.Ordinal)) &&
                         plan.Notes.Any(note => note.Contains("IK", StringComparison.Ordinal) && note.Contains("j_kubi", StringComparison.Ordinal)) &&
                         plan.Notes.Any(note => note.Contains("weapon or prop", StringComparison.Ordinal)),
            "the missing bone, the IK setting and the weapon's adjustment are named in the notes");
        Assertions.Check(!plan.OtherProportions && plan.Positions && !plan.FaceGuarded, "adjustments say nothing of proportions: positions on by default");
        Assertions.Reject(() => LivePoses.Source("x", [Bone("j_kubi", 0, Stack(ik: true))]), "a file with only IK settings has nothing to import");
        var (_, selected, _) = Live(new ImportOptions { SelectedBones = true }, null, Bone("j_kubi", 0, Stack(rotation: turnA)));
        Assertions.Check(selected.SequenceEqual(rest), "the import's choices apply: with no bone selected nothing is imported");
    }

    static void LivePoseThroughGestures()
    {
        var rig = Rig();
        var key = new PartialKey(Key.ObjectIndex, SkeletonSlot.Body, 0);
        var basePose = MotionMath.ModelSpace(rig.Description!, [.. rig.Description!.Bones.Select(bone => MotionTransform.From(bone.Reference))]);
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var gestures = new PoseGestures(store, history, captures);
        store.Set(new BoneKey(key.ObjectIndex, key.Slot, 0, "j_asi_a_l"), new BoneOffset(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitX, .4f), Vector3.Zero));
        PoseFixture.Frame(captures, store, rig, basePose, key);
        var plan = ImportChoice.Plan(LivePoses.Source("x", [Bone("j_sebo_a", 0, Stack(rotation: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f), position: new Vector3(.02f, 0, 0)))]),
            new ImportOptions(), SkeletonOf(rig), [], Categories);

        bool Send() => gestures.Update(key, pose => LivePoses.Target(plan, rig, captures.Latest(key)!.Base, gestures.Group!.Member(key)!.StartOffsets, pose));
        Assertions.Check(gestures.BeginGroup([key], yields: true) && Send(), "a .livepose preview begins and sends");
        var once = store.Snapshot;
        Assertions.Check(Send() && EditStore.SameActor(once, store.Snapshot, key.ObjectIndex), "sent again it gives the same edits, not twice the adjustment");
        Assertions.Check(gestures.EndGroup() && history.UndoCount(key.ObjectIndex) == 1, "applied, it is one undo step");
        PoseFixture.Frame(captures, store, rig, basePose, key);
        var final = captures.Latest(key)!.Final;
        Assertions.Check(Near(final[RigSpine].Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .3f)) &&
                         PoseFixture.Near(final[RigSpine].Position, basePose[RigSpine].Position + new Vector3(.02f, 0, 0)) &&
                         Near(final[RigLeg].Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitX, .4f)),
            "the writer lands the bone where LivePose puts it, and the other bone keeps its edit");
        Assertions.Check(gestures.BeginGroup([key], yields: true) && Send() && !gestures.EndGroup() && EditStore.SameActor(once, store.Snapshot, key.ObjectIndex),
            "reapplied over itself it changes nothing and leaves no undo step");
    }

    // ---- A-pose and T-pose ----

    static void BuiltInPosesRotationOnly()
    {
        var a = BuiltInPoses.Load(BuiltInPoses.APose);
        var t = BuiltInPoses.Load(BuiltInPoses.TPose);
        Assertions.Check(a.Kind == SourceKind.Builtin && a.File.Bones.Count > 200 && t.File.Bones.Count > 200 && a.RotationOnly && a.Label == "A-pose" && t.Label == "T-pose",
            "Brio's A-pose and T-pose are embedded and parse, each with its body's bones");
        Assertions.Check(!Near(a.File.Bones["j_ude_a_l"].Rotation, t.File.Bones["j_ude_a_l"].Rotation), "the A-pose and the T-pose hold the arm differently");
        Assertions.Reject(() => BuiltInPoses.Load("Nope"), "an unknown built-in pose is refused");

        var reference = Locals();
        var body = Partial(reference);
        var face = PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, 2), "face.sklb", ["j_kao", "j_f_a"], [-1, 0], Head, 0, [MotionTransform.Identity, T(.05f)]);
        var skeleton = SkeletonOf(body, face);
        var plan = ImportChoice.Plan(a, new ImportOptions { Rotation = false, Position = true, Scale = true, Mode = ImportMode.All }, skeleton, [], Categories);
        Assertions.Check(plan.Options.Rotation && plan.Options.Position == false && !plan.Options.Scale && plan.Options.Mode == ImportMode.Body &&
                         plan.Takes(0) && !plan.Takes(1) && plan.Notes.Any(note => note.Contains("A-pose", StringComparison.Ordinal)),
            "the A-pose imports rotations only, on the body, and says so");
        var pose = Model(Locals(5));
        var target = ImportChoice.Target(plan, body, pose);
        var before = MotionMath.LocalSpace(body.Description!, pose);
        var after = MotionMath.LocalSpace(body.Description!, target);
        Assertions.Check(Near(target[Arm].Rotation, a.File.Bones["j_ude_a_l"].Rotation) && Enumerable.Range(0, Names.Length).All(b => PoseFixture.Near(after[b].Position, before[b].Position)),
            "its targets take the file's turns and keep the positions under each parent");
    }

    // ---- Presets ----

    static void PresetsSaveAndApply()
    {
        var presets = new Dictionary<string, ImportOptions>();
        Assertions.Check(ImportPresets.Names(presets).SequenceEqual(["Default", "Body", "Expression"]), "the built-in presets are listed first");
        var standard = ImportPresets.Find(presets, ImportPresets.Default, Categories)!;
        Assertions.Check(standard.Rotation && standard.Position == false && !standard.Scale && standard.LeftOut.Contains("ex") && standard.LeftOut.Contains("weapon"),
            "Default: rotations, with weapons and ex left out (Brio's default)");
        var body = ImportPresets.Find(presets, ImportPresets.Body, Categories)!;
        Assertions.Check(body.Rotation && body.Position == true && !body.Scale && new[] { "head", "ears", "hair", "face", "eyes", "lips", "jaw", "legacy" }.All(body.LeftOut.Contains) &&
                         !body.LeftOut.Contains("body"), "Body: rotations and positions without the head's categories");
        var expression = ImportPresets.Find(presets, ImportPresets.Expression, Categories)!;
        Assertions.Check(expression.Rotation && expression.Position == true && expression.Scale && expression.LeftOut.Contains("body") && expression.LeftOut.Contains("legs") &&
                         !expression.LeftOut.Contains("face") && !expression.LeftOut.Contains("head") && !expression.LeftOut.Contains("headCategory"),
            "Expression: every component of the head's categories only");

        var mine = new ImportOptions { Rotation = true, Position = true, Mode = ImportMode.Face, ExcludeEars = true, LeftOut = ["hair"] };
        Assertions.Check(ImportPresets.Save(presets, "  Mine ", mine) == "Mine" && presets.ContainsKey("Mine"), "a preset saves under its trimmed name");
        Assertions.Check(!ReferenceEquals(presets["Mine"].LeftOut, mine.LeftOut), "a saved preset doesn't share the options' category array");
        Assertions.Reject(() => ImportPresets.Save(presets, "body", mine), "a built-in's name can't be saved over");
        Assertions.Reject(() => ImportPresets.Save(presets, " ", mine), "a blank name is refused");
        var found = ImportPresets.Find(presets, "Mine", Categories)!;
        Assertions.Check(found.Mode == ImportMode.Face && found.ExcludeEars && found.LeftOut.SequenceEqual(["hair"]) && !ReferenceEquals(found.LeftOut, presets["Mine"].LeftOut),
            "a found preset is a copy with the same values");
        var applied = ImportPresets.Applied(found, new ImportOptions { ApplyOnSelect = true });
        Assertions.Check(applied.ApplyOnSelect && applied.Mode == ImportMode.Face, "applying a preset keeps the panel's apply-on-open switch");
        Assertions.Check(ImportPresets.Rename(presets, "Mine", "Yours") == null && presets.ContainsKey("Yours") && !presets.ContainsKey("Mine"), "a preset renames");
        ImportPresets.Save(presets, "Other", mine);
        Assertions.Check(ImportPresets.Rename(presets, "Yours", "Other") != null && ImportPresets.Rename(presets, "Default", "X") != null &&
                         ImportPresets.Rename(presets, "Nope", "X") != null && ImportPresets.Rename(presets, "Yours", "Expression") != null,
            "renaming onto a taken or built-in name, a built-in or a missing preset is refused");
        Assertions.Check(!ImportPresets.Delete(presets, "Default") && ImportPresets.Delete(presets, "Yours") && !presets.ContainsKey("Yours"), "saved presets delete, built-ins don't");
        Assertions.Check(ImportPresets.Names(presets).SequenceEqual(["Default", "Body", "Expression", "Other"]), "the saved ones follow the built-ins");
        presets["body"] = mine;
        Assertions.Check(ImportPresets.BuiltIn(" body ", Categories) is { Position: true, Mode: ImportMode.All } &&
                         ImportPresets.Find(presets, "BODY", Categories)!.LeftOut.Contains("head") && ImportPresets.BuiltIn("expression", Categories) != null,
            "a built-in's name in any case finds the built-in, as IsBuiltIn names it, not a stored preset of that name");
    }

    // ---- Stash ----

    static void StashRestoresAsOneStep()
    {
        var partial = Partial();
        var basePose = Model(Locals());
        var captures = new PoseCaptures();
        var store = new EditStore();
        var history = new PoseHistory();
        var gestures = new PoseGestures(store, history, captures);
        var hips = new BoneKey(Key.ObjectIndex, SkeletonSlot.Body, 0, "j_kosi");
        var arm = new BoneKey(Key.ObjectIndex, SkeletonSlot.Body, 0, "j_ude_a_l");
        var other = new BoneKey(Key.ObjectIndex + 1, SkeletonSlot.Body, 0, "j_kosi");
        store.Set(hips, new BoneOffset(new Vector3(0, .05f, 0), Quaternion.Identity, Vector3.Zero));
        store.Set(arm, new BoneOffset(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .5f), Vector3.Zero));
        var stash = store.Snapshot;
        store.ClearActor(Key.ObjectIndex);
        store.Set(hips, new BoneOffset(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitX, .2f), Vector3.Zero));
        store.Set(other, new BoneOffset(Vector3.UnitY, Quaternion.Identity, Vector3.Zero));
        var changed = store.Snapshot;

        Assertions.Check(gestures.Replace(Key.ObjectIndex, stash) && EditStore.SameActor(store.Snapshot, stash, Key.ObjectIndex) && history.UndoCount(Key.ObjectIndex) == 1,
            "loading from the stash gives the actor its stashed edits as one undo step");
        Assertions.Check(store.Get(other) == changed.Single(edit => edit.Key == other).Offset, "another actor keeps its edits");
        Assertions.Check(!gestures.Replace(Key.ObjectIndex, stash) && history.UndoCount(Key.ObjectIndex) == 1, "loading it again changes nothing and leaves no step");
        Assertions.Check(gestures.Undo(Key.ObjectIndex) && EditStore.SameActor(store.Snapshot, changed, Key.ObjectIndex), "undo puts back the edits from before the load");

        PoseFixture.Frame(captures, store, partial, basePose);
        Assertions.Check(gestures.BeginGroup([Key], yields: true) && gestures.Replace(Key.ObjectIndex, stash) && gestures.Group == null &&
                         EditStore.SameActor(store.Snapshot, stash, Key.ObjectIndex), "a preview open is cancelled, then the stash loads");
        PoseFixture.Frame(captures, store, partial, basePose);
        Assertions.Check(gestures.Begin(Key) && !gestures.Replace(Key.ObjectIndex, changed), "under a gesture the stash doesn't load");
        gestures.Cancel();
    }

    // ---- Metadata ----

    static void MetadataAndImages()
    {
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2];
        Assertions.Check(PoseFiles.ImageProblem(png) == null && PoseFiles.ImageProblem(jpeg) == null, "a PNG and a JPEG make a preview picture");
        Assertions.Check(PoseFiles.ImageProblem([0x47, 0x49, 0x46, 0x38]) != null && PoseFiles.ImageProblem([]) != null &&
                         PoseFiles.ImageProblem([.. png, .. new byte[PoseFiles.MaximumImageBytes]]) != null, "another format, an empty or a too large picture is refused");
        Assertions.Check(PoseFiles.SplitTags(" sit, chair ,,Sit, outdoor ").SequenceEqual(["sit", "chair", "outdoor"]), "tags split at commas, trimmed, repeats left out");

        var model = Model(Locals(3));
        var metadata = new PoseMetadata(" me ", "1.2", "", PoseFiles.SplitTags("a, b"), Convert.ToBase64String(png));
        var back = PoseFiles.Parse(PoseFiles.Write(metadata.ApplyTo(FileOf(Names.Select((name, b) => (name, model[b]))))));
        Assertions.Check(back.Author == "me" && back.Version == "1.2" && back.Description == null && back.Tags.SequenceEqual(["a", "b"]) &&
                         back.Base64Image == Convert.ToBase64String(png), "the metadata is written and read back, a blank field left out, the picture stored as it was");
    }
}
