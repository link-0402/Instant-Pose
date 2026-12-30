using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The named expressions: the embedded list, a captured face put on the rest skeleton as Slappy &amp; Grabby composes it and as Instant Pose does,
/// on and off again bit for bit whatever happened in between, strengths that don't drift, the sliders and the gizmo's edits on top, undo and
/// redo, locked bones, two combined, a face that lacks bones, the alternate Hrothgar rig, resets and imports, scenes, and your own.
/// </summary>
internal static class NamedFaceScenarios
{
    public static void Run()
    {
        Scenarios.Run(ListReads);
        Scenarios.Run(StyleParts);
        Scenarios.Run(StyleEdits);
        Scenarios.Run(CorruptListRefused);
        Scenarios.Run(CaptureBothWays);
        Scenarios.Run(OnAndOffExactly);
        Scenarios.Run(StrengthDoesNotDrift);
        Scenarios.Run(OtherEditsStay);
        Scenarios.Run(SlidersOnTop);
        Scenarios.Run(HeadTurnedSince);
        Scenarios.Run(UndoRedoCancel);
        Scenarios.Run(LockedBones);
        Scenarios.Run(Combined);
        Scenarios.Run(MissingBones);
        Scenarios.Run(HrothgarRig);
        Scenarios.Run(RaceChangedAndBack);
        Scenarios.Run(ResetsAndImports);
        Scenarios.Run(ResetsAtZero);
        Scenarios.Run(ScenesKeepIt);
        Scenarios.Run(StrongFaceInScene);
        Scenarios.Run(SavedFromTheFace);
        Scenarios.Run(StoreKeepsYours);
        Scenarios.Run(StoreSharedByClients);
    }

    const ushort MiqoF = 801;
    const byte FaceByte = 1;

    static readonly IReadOnlyDictionary<ushort, ExpressionSet> Sliders = ExpressionData.Load();
    static readonly NamedFaceCatalog Catalog = NamedFaceCatalog.Load();
    static readonly PartialKey FaceKey = new(PoseFixture.Key.ObjectIndex, SkeletonSlot.Body, 1);

    static NamedFace Face(string name) => Catalog.Faces.Single(face => face.Name == name);

    static WornFace Whole(string name, float strength = 1) => new(Face(name), null, false, strength);

    // ---- The faces ----

    /// <summary>A real face skeleton (<c>Fixtures</c>), its rest pose as the reference; without the bones <paramref name="leave"/> picks (and those below them).</summary>
    static PartialSkeleton FaceOf(string fixture, Func<string, bool>? leave = null)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture)));
        var names = new List<string>();
        var parents = new List<short>();
        var rests = new List<MotionTransform>();
        var at = new List<int>();
        foreach (var bone in document.RootElement.GetProperty("bones").EnumerateArray())
        {
            var (name, parent) = (bone.GetProperty("name").GetString()!, bone.GetProperty("parent").GetInt32());
            if (leave?.Invoke(name) == true || parent >= 0 && at[parent] < 0)
            {
                at.Add(-1);
                continue;
            }
            at.Add(names.Count);
            names.Add(name);
            parents.Add((short)(parent < 0 ? -1 : at[parent]));
            var v = bone.GetProperty("local").EnumerateArray().Select(value => value.GetSingle()).ToArray();
            // The head at the origin: the face's millimetres keep their digits.
            rests.Add(new MotionTransform(parent < 0 ? Vector3.Zero : new Vector3(v[0], v[1], v[2]), Quaternion.Normalize(new Quaternion(v[3], v[4], v[5], v[6])), Vector3.One));
        }
        return PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, names.Count), "face.sklb", names, parents, PoseFixture.Head, 0, rests);
    }

    static readonly PartialSkeleton Miqote = FaceOf("miqote-f-face-rig.json");
    static readonly PartialSkeleton Hrothgar = FaceOf("hrothgar-f-face6-rig.json");

    static MotionTransform[] Rest(PartialSkeleton face) =>
        MotionMath.ModelSpace(face.Description!, face.Description!.Bones.Select(bone => MotionTransform.From(bone.Reference)).ToArray());

    /// <summary>The face as an animation has it: the rest pose with every bone moved, turned and sized a little.</summary>
    static MotionTransform[] Animated(PartialSkeleton face, int seed)
    {
        var random = new Random(seed);
        return MotionMath.ModelSpace(face.Description!, face.Description!.Bones.Select((bone, b) =>
        {
            var rest = MotionTransform.From(bone.Reference);
            return new MotionTransform(rest.Position + PoseFixture.RandomVector(random, b == 0 ? .2f : .002f), rest.Rotation * PoseFixture.RandomTurn(random, b == 0 ? 1 : .1f),
                b == 0 ? Vector3.One : Vector3.One + PoseFixture.RandomVector(random, .03f));
        }).ToArray());
    }

    /// <summary>The editor's whole path: the writer's stand-in, the edit store, the history and gestures holding what is worn.</summary>
    sealed class Rig
    {
        public PartialSkeleton Face;
        public readonly Skeleton Skeleton = new();
        public MotionTransform[] Base;
        public readonly PoseCaptures Captures = new();
        public readonly EditStore Store = new();
        public readonly ExpressionStore Weights = new(raceSexId => Sliders.GetValueOrDefault(raceSexId));
        public readonly PoseHistory History;
        public readonly PoseGestures Gestures;
        public readonly HashSet<string> Locked = [];

        public Rig(PartialSkeleton? face = null, int seed = 1)
        {
            Face = face ?? Miqote;
            Skeleton.Set(PoseFixture.Partial());
            Skeleton.Set(Face);
            Skeleton.Link();
            Base = Animated(Face, seed);
            History = new PoseHistory(null, Weights);
            Gestures = new PoseGestures(Store, History, Captures, null, Weights);
            Frame();
        }

        /// <summary>The animation goes on to another frame, the head turned with it.</summary>
        public void Turned(int seed)
        {
            Base = Animated(Face, seed);
            Frame();
        }

        /// <summary>The head turned alone, the face's own animation where it was.</summary>
        public void HeadTurned(Quaternion turn)
        {
            Base = [.. Base.Select(bone => bone with { Position = Vector3.Transform(bone.Position, turn), Rotation = Quaternion.Normalize(turn * bone.Rotation) })];
            Frame();
        }

        /// <summary>The actor's race is changed in place: another face at the same partial, the edits and what is worn staying.</summary>
        public void Swap(PartialSkeleton face, int seed)
        {
            Face = face;
            Skeleton.Set(face);
            Skeleton.Link();
            Turned(seed);
        }

        public int Index => FaceKey.ObjectIndex;

        public WornFace? Worn => Weights.Get(Index)?.Worn;

        public BoneOffset[] Offsets => PoseFixture.Stored(Store, FaceKey, Face);

        public MotionTransform[] Frame() => (MotionTransform[])PoseFixture.Frame(Captures, Store, Face, Base, FaceKey).Final.Clone();

        /// <summary>One gesture wearing each of <paramref name="faces"/> in turn, as a strength drag does. True when it left a step.</summary>
        public bool Wear(params WornFace?[] faces)
        {
            Assertions.Require(Gestures.Begin(FaceKey), "the expression's gesture begins");
            foreach (var face in faces)
            {
                if (!WornFaces.Send(Gestures, Weights, FaceKey, MiqoF, FaceByte, face, b => Locked.Contains(Face.Bones[b].Name)))
                    Assertions.Fail("the expression's update is refused");
                Frame();
            }
            return Gestures.End();
        }

        public void Slide(string id, float weight)
        {
            var to = new float?[ExpressionData.Ids.Length];
            to[ExpressionData.IndexOf(id)] = weight;
            Assertions.Require(Gestures.Begin(FaceKey) && ExpressionSliders.Send(Gestures, Weights, FaceKey, Sliders[MiqoF], FaceByte, to) && Gestures.End(), $"{id} to {weight}");
            Frame();
        }

        /// <summary>A gizmo edit of one bone: a turn, a move and a size, the bones below following the first two.</summary>
        public void Edit(string bone, Quaternion turn, Vector3 move, Vector3 size)
        {
            var b = Face.IndexOf(bone);
            Assertions.Require(Gestures.Begin(FaceKey) && Gestures.Update(pose =>
            {
                var before = pose[b];
                var after = new MotionTransform(before.Position + move, Quaternion.Normalize(turn * before.Rotation), before.Scale + size);
                for (var c = b + 1; c < pose.Length; c++)
                    if (Below(Face, c, b))
                        pose[c] = MotionMath.Compose(after with { Scale = Vector3.One }, MotionMath.Relative(before with { Scale = Vector3.One }, pose[c]));
                pose[b] = after;
                return pose;
            }) && Gestures.End(), $"a gizmo edit on {bone}");
            Frame();
        }
    }

    static bool Below(PartialSkeleton face, int bone, int above)
    {
        for (var b = bone; b >= 0; b = face.Bones[b].ParentIndex)
            if (b == above)
                return true;
        return false;
    }

    /// <summary>The biggest difference between two poses: metres, degrees and size.</summary>
    static (float Move, float Turn, float Size) Apart(MotionTransform[] a, MotionTransform[] b, Func<int, bool>? which = null)
    {
        float move = 0, turn = 0, size = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (which?.Invoke(i) == false)
                continue;
            move = MathF.Max(move, Vector3.Distance(a[i].Position, b[i].Position));
            var between = Quaternion.Normalize(Quaternion.Inverse(Quaternion.Normalize(a[i].Rotation)) * Quaternion.Normalize(b[i].Rotation));
            turn = MathF.Max(turn, 2 * MathF.Asin(MathF.Min(1, new Vector3(between.X, between.Y, between.Z).Length())) * 180 / MathF.PI);
            size = MathF.Max(size, Vector3.Distance(a[i].Scale, b[i].Scale));
        }
        return (move, turn, size);
    }

    /// <summary>The same to the eye and far below: 2 µm, 0.03 degrees (a dropped turn is up to 0.016), 0.00002 of the size.</summary>
    static bool Close(MotionTransform[] a, MotionTransform[] b) => Apart(a, b) is { Move: < 2e-6f, Turn: < .03f, Size: < 2e-5f };

    static readonly Quaternion Turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(.2f, 1, .4f)), .3f);

    // ---- The list ----

    static void ListReads()
    {
        Assertions.Check(Catalog.Problem == null && Catalog.Faces.Count == 65 && Catalog.Faces.Count(face => face.Accent == null) == 57,
            $"57 single expressions and eight paired styles read whole ({Catalog.Faces.Count}, {Catalog.Problem})");
        Assertions.Check(Catalog.Faces.Select(face => face.Name).SequenceEqual(Catalog.Faces.Select(face => face.Name).Order(StringComparer.Ordinal)) &&
                         Catalog.Faces.Select(face => face.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 65, "by name, each once");
        Assertions.Check(Catalog.Faces.All(face => face.Bones.Count > 10 && face.Bones.Keys.Where(NamedFaces.Kept).SequenceEqual(
            face.Id is "ahegao-slappy" or "eyes-rolling-back-slappy" ? ["j_f_eye_l", "j_f_eye_r"] : Array.Empty<string>())),
            "only two styles roll the eyes, none touches the head or iris");
        Assertions.Check(Catalog.Faces.SelectMany(face => face.Bones.Keys).Distinct().All(bone => Miqote.IndexOf(bone) >= 0), "every bone is on the face they were captured on");
        Assertions.Check(Catalog.Faces.All(face => face.Bones.Concat(face.Accent ?? face.Bones.Clear()).All(pair =>
            pair.Value.Position.Length() < (pair.Key == "j_f_bero_01" ? .045f : .03f) && MathF.Abs(pair.Value.Rotation.Length() - 1) < 1e-6f &&
            pair.Value.Scale.X is > .5f and < 2 && pair.Value.Scale.Y is > .5f and < 2 && pair.Value.Scale.Z is > .5f and < 2)),
            "both endpoints: under 3 cm (tongue root 4.5 cm), unit turns, sizes from half to double");
        foreach (var name in new[] { "Judging", "Unimpressed", "Suspicious", "Mischievous", "Cocky", "Flustered", "Embarrassed", "Bored", "Puppy eyes", "Sulking", "Smile", "Shut eyes" })
            Assertions.Check(Catalog.Faces.Any(face => face.Name == name), $"{name} is listed");
        Assertions.Check(NamedFaces.Matches(Face("Puppy eyes"), " EYES ") && !NamedFaces.Matches(Face("Smile"), "eyes") && NamedFaces.Matches(Face("Smile"), ""),
            "the search is by name, trimmed, case ignored");
        Assertions.Check(Catalog.Faces.All(face => !NamedFaces.Matches(face, "Slappy")) &&
            Catalog.Faces.Count(face => face.DisplayName == "Smirk") == 2, "Custom and Vanilla share plain display names and search");
        var own = Face("Smirk") with { Id = "own-1", Name = "Mine (Slappy)" };
        Assertions.Check(own.DisplayName == own.Name, "a saved expression keeps its chosen name");
        Assertions.Check(Catalog.Faces.All(face => Catalog.Find(face.Id) == face), "each is found by its id");
    }

    static void StyleParts()
    {
        foreach (var face in Catalog.Faces.Where(face => face.Accent != null))
        {
            var start = Whole(face.Name);
            var end = start.Adjust(FaceAdjustment.Blend, 1);
            var middle = start.Adjust(FaceAdjustment.Blend, .5f);
            Assertions.Require(face.Accent != null && start.Changes.SequenceEqual(face.Bones) && end.Changes.SequenceEqual(face.Accent) &&
                !start.Changes.SequenceEqual(end.Changes), $"{face.Name}: both endpoints reproduced exactly");
            Assertions.Check(middle.Changes.All(pair => Vector3.Distance(pair.Value.Position,
                (face.Bones[pair.Key].Position + face.Accent![pair.Key].Position) / 2) < 1e-7f && MathF.Abs(pair.Value.Rotation.Length() - 1) < 1e-6f),
                $"{face.Name}: a half blend has halfway moves and unit turns");
            foreach (var rig in new[] { new Rig(), new Rig(Hrothgar) })
            {
                var before = rig.Offsets;
                rig.Wear(start, middle, end);
                Assertions.Check(!Exactly(before, rig.Offsets) && rig.Gestures.Undo(rig.Index) && Exactly(before, rig.Offsets),
                    $"{face.Name}: the whole drag undoes in one step");
            }
        }
        var style = Whole("Ahegao (Slappy)").Adjust(FaceAdjustment.Blend, .65f);
        foreach (var (part, bone) in new[] { (FaceAdjustment.Jaw, "j_f_ago"), (FaceAdjustment.Tongue, "j_f_bero_01"),
                     (FaceAdjustment.EyeRoll, "j_f_eye_l"), (FaceAdjustment.Brows, "j_f_mayu_r"), (FaceAdjustment.Eyelids, "j_f_mab_l"),
                     (FaceAdjustment.Cheeks, "j_f_hoho_l"), (FaceAdjustment.UpperLip, "j_f_ulip_01_l"), (FaceAdjustment.LowerLip, "j_f_dlip_01_r") })
        {
            var off = style.Adjust(part, 0).Changes.ToDictionary();
            var other = part == FaceAdjustment.Jaw ? "j_f_eye_l" : "j_f_ago";
            Assertions.Check(off[bone] == MotionTransform.Identity && off[other] == style.Changes.ToDictionary()[other] && off[other] != MotionTransform.Identity,
                $"{part} can be left out independently");
        }
        var combined = style with { Combine = true, Mouth = Face("Eepy (Slappy)") };
        var tuned = combined.Adjust(FaceAdjustment.EyeRoll, .4f).Adjust(FaceAdjustment.Jaw, 0);
        Assertions.Check(tuned.KeepHalf(false).Keys.SequenceEqual([FaceAdjustment.Blend, FaceAdjustment.EyeRoll]) &&
            tuned.KeepHalf(true).Keys.SequenceEqual([FaceAdjustment.Blend, FaceAdjustment.Jaw]), "Combine preserves the opposite half and shared blend");
        Assertions.Check(WornFace.Problem(style.Adjust(FaceAdjustment.Blend, 2)) != null &&
            NamedFaceFiles.Problem(style.Eyes! with { Accent = style.Eyes!.Bones.Clear() }) != null, "invalid weights and mismatched endpoints refused");
    }

    static void StyleEdits()
    {
        var rig = new Rig();
        rig.Edit("j_f_eye_l", Turn, Vector3.Zero, Vector3.Zero);
        var before = rig.Offsets;
        var style = Whole("Ahegao (Slappy)").Adjust(FaceAdjustment.Blend, .45f).Adjust(FaceAdjustment.Brows, .7f)
            .Adjust(FaceAdjustment.TongueUp, 15).Adjust(FaceAdjustment.TongueSide, -22);
        rig.Wear(style);
        var bytes = SceneRecords.Write(Scene(rig.Weights.Get(rig.Index)), out var problem)!;
        var back = SceneRecords.Read(bytes).Scene?.Actors[0].Expressions?.Worn;
        Assertions.Check(problem == null && back != null && back.Adjustments.SequenceEqual(style.Adjustments) &&
            back.Changes.SequenceEqual(style.Changes) && NamedFace.Same(back.Eyes, style.Eyes), "scene keeps both poses, blend, region weight and tongue tilt");
        var saved = WornFaces.Taken(Miqote, rig.Base, rig.Offsets, "own-style", "Custom", rig.Worn)!;
        Assertions.Check(saved.Eyes!.Accent == null && saved.Eyes.Bones["j_f_eye_l"] == style.Changes.ToDictionary()["j_f_eye_l"],
            "saving the mixed still includes the preset's eye roll alone");
        var other = new Rig();
        other.Wear(saved with { Bones = saved.Bones.Clear() });
        var direct = new Rig();
        direct.Wear(style);
        Assertions.Check(Close(other.Frame(), direct.Frame()), "saved still reproduces the adjusted preset without copying manual gaze");
        rig.Weights.Restore(rig.Index, ExpressionWeights.With(null, saved, MiqoF, FaceByte));
        rig.Wear((WornFace?)null);
        Assertions.Check(Exactly(before, rig.Offsets), "removing the saved still leaves manual gaze exactly");
    }

    const string Twice = """{"Id":"b","Name":"B","Bones":{"j_f_dlip_l":[0,0.001,0,0,0,0,1,1,1,1],"j_f_dlip_l":[0,0.002,0,0,0,0,1,1,1,1]}}""";

    static NamedFaceCatalog Reads(string json) => NamedFaceCatalog.Read(new MemoryStream(Encoding.UTF8.GetBytes(json)));

    static void CorruptListRefused()
    {
        const string good = """{"Id":"a","Name":"A","Bones":{"j_f_dlip_l":[0,0.001,0,0,0,0,1,1,1,1]}}""";
        Assertions.Check(Reads($$"""{"Faces":[{{good}}]}""") is { Problem: null, Faces.Count: 1 }, "a good face reads");
        foreach (var (bad, what) in new[]
                 {
                     (good.Replace("\"Id\":\"a\"", "\"Id\":\"\""), "no id"), (good.Replace("\"Name\":\"A\"", "\"Name\":\"  \""), "no name"),
                     (good.Replace("0.001,", ""), "nine numbers"), (good.Replace("0.001", "\"x\""), "a word for a number"), (good.Replace("0.001", "null"), "a null"),
                     (good.Replace("0.001", "5"), "a move of 5 m"), (good.Replace("0,1,1,1,1", "0,0,1,1,1"), "no turn"), (good.Replace("1,1,1]", "1,0,1]"), "a size of 0"),
                     (good.Replace("1,1,1]", "1,1e9,1]"), "a size of 1e9"), ("3", "not a face"), ("""{"Id":"b","Name":"B"}""", "no bones"),
                     (Twice, "a bone twice"),
                 })
            Assertions.Check(Reads($$"""{"Faces":[{{bad}},{{good}}]}""") is { Problem: not null, Faces.Count: 1 }, $"{what}: skipped and said, the other kept");
        foreach (var bad in new[] { "", "[]", "{}", """{"Faces":3}""" })
            Assertions.Check(Reads(bad) is { Problem: not null, Faces.Count: 0 }, $"'{bad}' is refused, nothing listed");
    }

    // ---- The same meaning on both sides ----

    /// <summary>
    /// A captured face on the rest pose as Slappy &amp; Grabby puts it (<c>Faces.cs</c>: the change on the bone's local, <c>Compose</c> with the parent's
    /// size on the bone's place and size).
    /// </summary>
    static MotionTransform[] Composed(PartialSkeleton face, IReadOnlyDictionary<string, MotionTransform> capture)
    {
        var model = new MotionTransform[face.Bones.Length];
        for (var b = 0; b < model.Length; b++)
        {
            var rest = MotionTransform.From(face.Description!.Bones[b].Reference);
            var change = capture.GetValueOrDefault(face.Bones[b].Name, MotionTransform.Identity);
            var local = new MotionTransform(rest.Position + change.Position, Quaternion.Normalize(rest.Rotation * change.Rotation), rest.Scale * change.Scale);
            var parent = face.Bones[b].ParentIndex;
            model[b] = parent < 0 ? local : new MotionTransform(model[parent].Position + Vector3.Transform(local.Position * model[parent].Scale, model[parent].Rotation),
                Quaternion.Normalize(model[parent].Rotation * local.Rotation), model[parent].Scale * local.Scale);
        }
        return model;
    }

    static void CaptureBothWays()
    {
        var raw = JsonNode.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "taunt-capture.json")))!["bones"]!.AsObject()
            .ToDictionary(bone => bone.Key, bone =>
            {
                var v = bone.Value!.AsArray().Select(value => value!.GetValue<float>()).ToArray();
                return new MotionTransform(new Vector3(v[0], v[1], v[2]), Quaternion.Normalize(new Quaternion(v[3], v[4], v[5], v[6])), new Vector3(v[7], v[8], v[9]));
            });
        var rig = new Rig { Base = Rest(Miqote) };
        rig.Frame();
        var theirs = Composed(Miqote, raw);
        rig.Wear(Whole("Taunt"));
        var ours = rig.Frame();
        Assertions.Check(Close(ours, theirs), $"Taunt on the rest pose is the same composed by either ({Apart(ours, theirs)})");
        var moved = Apart(ours, rig.Base);
        Assertions.Check(moved.Move > .002f && moved.Turn > 3 && moved.Size > .01f, $"and it moves the face ({moved})");
        // The proof the conversion is needed, and that this compares closely enough to see it: the capture taken as it is.
        rig.Wear(new WornFace(new NamedFace("raw", "Raw", Face("Taunt").Bones.Clear().AddRange(raw)), null, false, 1));
        var inner = new[] { "j_f_miken_02_l", "j_f_miken_02_r" }.Select(Miqote.IndexOf).ToArray();
        Assertions.Check(!Close(rig.Frame(), theirs) && Apart(rig.Frame(), theirs, inner.Contains).Size > .01f && Apart(rig.Frame(), theirs, b => !inner.Contains(b)) is { Move: < 2e-6f, Size: < 2e-5f },
            "without the script's conversion only the bones under the sized brow ridges differ");
    }

    // ---- On and off ----

    static bool Exactly(BoneOffset[] a, BoneOffset[] b) => a.AsSpan().SequenceEqual(b);

    static void OnAndOffExactly()
    {
        foreach (var edited in new[] { false, true })
        {
            var rig = new Rig();
            if (edited)
            {
                rig.Edit("j_f_mabup_01_l", Turn, new Vector3(.001f, .002f, 0), new Vector3(.1f));
                rig.Edit("j_f_mab_l", Quaternion.Inverse(Turn), new Vector3(0, .001f, .001f), Vector3.Zero);
                rig.Edit("j_f_ulip_01_l", Turn, new Vector3(0, 0, .002f), new Vector3(0, .2f, 0));
                rig.Edit("j_f_miken_02_l", Turn, new Vector3(.001f, 0, 0), new Vector3(-.1f));
                rig.Slide("SmileL", .7f);
            }
            var (before, pose, weights) = (rig.Offsets, rig.Frame(), rig.Weights.Get(rig.Index));
            var random = new Random(5);
            for (var i = 0; i < 150; i++)
            {
                // The animation goes on underneath.
                rig.Base = Animated(Miqote, 100 + i);
                rig.Frame();
                var eyes = Catalog.Faces[random.Next(Catalog.Faces.Count)];
                var mouth = Catalog.Faces[random.Next(Catalog.Faces.Count)];
                rig.Wear(new WornFace(random.Next(8) == 0 ? null : eyes, mouth, random.Next(2) == 0, (float)random.NextDouble() * WornFace.MaxStrength));
            }
            rig.Base = Animated(Miqote, 1);
            rig.Frame();
            Assertions.Check(!Exactly(rig.Offsets, before) || rig.Worn is { IsNone: true }, "the face changed");
            rig.Wear((WornFace?)null);
            Assertions.Check(Exactly(rig.Offsets, before) && rig.Worn == null && ExpressionWeights.Same(rig.Weights.Get(rig.Index), weights),
                $"150 changes, then None: every bone's edit is back bit for bit ({(edited ? "with edits and a slider under way" : "none left")})");
            Assertions.Check(rig.Frame().AsSpan().SequenceEqual(pose), "and the pose with it");
            Assertions.Check(edited || rig.Store.Snapshot.Length == 0 && rig.Weights.Get(rig.Index) == null, "nothing is left of it");
        }
    }

    static void StrengthDoesNotDrift()
    {
        var (dragged, direct) = (new Rig(), new Rig());
        dragged.Edit("j_f_dmlip_01_l", Turn, new Vector3(.001f), Vector3.Zero);
        direct.Edit("j_f_dmlip_01_l", Turn, new Vector3(.001f), Vector3.Zero);
        dragged.Wear(Whole("Laugh"));
        for (var i = 0; i < 40; i++)
            dragged.Wear([.. Enumerable.Range(0, 5).Select(step => Whole("Laugh", (i * 7 + step * 13) % 151 / 100f))]);
        dragged.Wear(Whole("Laugh", .8f));
        direct.Wear(Whole("Laugh", .8f));
        Assertions.Check(Exactly(dragged.Offsets, direct.Offsets), "80 % after 200 drags is 80 % straight away, bit for bit");
        Assertions.Check(dragged.Wear(Whole("Laugh", 0)) && dragged.Worn is { IsNone: false, Strength: 0 }, "at 0 % the expression is still chosen");
        direct.Wear((WornFace?)null);
        Assertions.Check(Exactly(dragged.Offsets, direct.Offsets), "and shows nothing");

        // Past 100 %: half as far again, in the same direction, and a size never below a tenth.
        var change = new MotionTransform(new Vector3(.002f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, .2f), new Vector3(1.2f, .3f, 1));
        var past = WornFaces.At(change, 1.5f);
        Assertions.Check(PoseFixture.Near(past.Position, new Vector3(.003f, 0, 0), 1e-7f) && PoseFixture.Near(past.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitX, .3f)) &&
                         PoseFixture.Near(past.Scale, new Vector3(1.3f, .1f, 1), 1e-6f), "150 % goes half as far again, a size stopping at a tenth");
        Assertions.Check(WornFaces.At(change, 0) == MotionTransform.Identity && WornFaces.At(change, 1) == change, "0 % is nothing, 100 % the change itself");
    }

    // ---- The other edits ----

    static void OtherEditsStay()
    {
        // Edits made while an expression is worn: what they are without it is what they'd be had it never been on.
        var rig = new Rig();
        rig.Wear(Whole("Angry"));
        rig.Edit("j_f_mayu_l", Turn, Vector3.Zero, Vector3.Zero);
        rig.Edit("j_f_miken_01_l", Quaternion.Identity, Vector3.Zero, new Vector3(.2f));
        rig.Edit("j_f_dlip_01_l", Quaternion.Identity, new Vector3(0, .003f, 0), Vector3.Zero);
        var worn = rig.Frame();
        var edits = rig.Offsets;
        rig.Wear(Whole("Smile"), Whole("Sad", 1.2f));
        rig.Wear(Whole("Angry"));
        Assertions.Check(Close(rig.Frame(), worn), $"other expressions and back: the edited face is the same ({Apart(rig.Frame(), worn)})");
        rig.Wear((WornFace?)null);
        var bare = rig.Offsets;
        var (brow, ridge, lip) = (Miqote.IndexOf("j_f_mayu_l"), Miqote.IndexOf("j_f_miken_01_l"), Miqote.IndexOf("j_f_dlip_01_l"));
        Assertions.Check(Enumerable.Range(0, bare.Length).All(b => b == brow || b == ridge || b == lip || bare[b].IsIdentity), "None: only the bones edited by hand keep an edit");
        Assertions.Check(!bare[brow].IsIdentity && bare[brow].Position == Vector3.Zero && bare[brow].Scale == Vector3.Zero, "the brow keeps its turn alone");
        // The game's turn, then the expression's, then the hand's.
        var angry = Face("Angry").Bones;
        Assertions.Check(PoseFixture.Near(bare[brow].Rotation, Quaternion.Inverse(angry["j_f_mayu_l"].Rotation) * edits[brow].Rotation), "exactly the hand's part of it");
        Assertions.Check(bare[ridge].Position == Vector3.Zero && Vector3.Distance(bare[ridge].Scale, (rig.Base[ridge].Scale + edits[ridge].Scale) / angry["j_f_miken_01_l"].Scale - rig.Base[ridge].Scale) < 1e-6f,
            "the ridge keeps its size");
        Assertions.Check(MathF.Abs(bare[lip].Position.Length() - .003f) < 2e-6f && bare[lip].Rotation == Quaternion.Identity, "the lip keeps its 3 mm, turned with the jaw it hangs on");

        // An edit on a bone above others: the bones below it come back too.
        var above = new Rig();
        above.Wear(Whole("Scared"));
        above.Edit("j_f_mab_l", Turn, new Vector3(0, .001f, 0), Vector3.Zero);
        above.Wear((WornFace?)null);
        var mab = Miqote.IndexOf("j_f_mab_l");
        Assertions.Check(Enumerable.Range(0, Miqote.Bones.Length).All(b => above.Offsets[b].IsIdentity == (b != mab)), "the eyelids below an edited bone are left with no edit of their own");
    }

    static void SlidersOnTop()
    {
        var plain = new Rig();
        plain.Slide("SmileL", .6f);
        plain.Slide("JawOpen", .4f);
        var slid = plain.Frame();

        var rig = new Rig();
        rig.Slide("SmileL", .6f);
        rig.Wear(Whole("Annoyed"));
        rig.Slide("JawOpen", .4f);
        Assertions.Check(rig.Worn?.Eyes?.Name == "Annoyed" && rig.Weights.For(rig.Index, MiqoF, FaceByte) is var weights && weights[ExpressionData.IndexOf("SmileL")] == .6f &&
                         weights[ExpressionData.IndexOf("JawOpen")] == .4f, "the sliders keep their weights with an expression on, and the expression stays when one moves");
        Assertions.Check(!Close(rig.Frame(), slid), "the expression shows");
        rig.Wear((WornFace?)null);
        Assertions.Check(Close(rig.Frame(), slid), $"None: the sliders alone, as without it ({Apart(rig.Frame(), slid)})");
        rig.Slide("SmileL", 0);
        rig.Slide("JawOpen", 0);
        Assertions.Check(Close(rig.Frame(), rig.Base) && rig.Weights.Get(rig.Index) == null, "the sliders to 0: the face as it was, nothing kept");

        // The sliders put back first: the expression then comes off exactly.
        rig = new Rig();
        rig.Wear(Whole("Annoyed"));
        rig.Slide("SmileL", 1);
        rig.Slide("SmileL", 0);
        Assertions.Check(rig.Worn != null, "every slider back at 0 leaves the expression on");
        rig.Wear((WornFace?)null);
        Assertions.Check(rig.Store.Snapshot.Length == 0, "None after a slider went up and down: no edit left at all");

        // Weights made on another face read 0; the expression holds on any.
        rig = new Rig();
        rig.Slide("SmileL", 1);
        rig.Weights.Restore(rig.Index, rig.Weights.Get(rig.Index)! with { Face = 3 });
        rig.Wear(Whole("Sad"));
        Assertions.Check(rig.Weights.Get(rig.Index) is { Face: FaceByte, SlidersAtZero: true, Worn: not null }, "the actor's face now is the one kept, with the expression");
    }

    /// <summary>The animation goes on and the head turns between putting an expression on and taking it off, before the other edits or after them.</summary>
    static void HeadTurnedSince()
    {
        foreach (var first in new[] { false, true })
        {
            var when = first ? "the head turned, then the edits" : "the edits, then the head turned";
            void Both(Rig rig, Action edits)
            {
                if (first)
                    rig.Turned(50);
                edits();
                if (!first)
                    rig.HeadTurned(Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, .5f, -.3f)), .6f));
            }

            var rig = new Rig();
            rig.Wear(Whole("Angry"));
            Both(rig, () =>
            {
                rig.Edit("j_f_mayu_l", Turn, Vector3.Zero, Vector3.Zero);
                rig.Edit("j_f_miken_01_l", Quaternion.Identity, Vector3.Zero, new Vector3(.2f));
                rig.Edit("j_f_dlip_01_l", Quaternion.Identity, new Vector3(0, .003f, 0), Vector3.Zero);
            });
            rig.Wear((WornFace?)null);
            var left = rig.Offsets;
            var (brow, ridge, lip) = (Miqote.IndexOf("j_f_mayu_l"), Miqote.IndexOf("j_f_miken_01_l"), Miqote.IndexOf("j_f_dlip_01_l"));
            Assertions.Check(Enumerable.Range(0, left.Length).All(b => b == brow || b == ridge || b == lip || left[b].IsIdentity), $"{when}: None leaves an edit on the bones edited by hand alone");
            Assertions.Check(left[brow].Rotation != Quaternion.Identity && left[brow].Position == Vector3.Zero && left[brow].Scale == Vector3.Zero, $"{when}: the brow keeps its turn alone ({left[brow]})");
            Assertions.Check(left[ridge].Position == Vector3.Zero && Vector3.Distance(left[ridge].Scale, new Vector3(.2f) / Face("Angry").Bones["j_f_miken_01_l"].Scale) < 1e-6f, $"{when}: the ridge keeps its size ({left[ridge]})");
            Assertions.Check(MathF.Abs(left[lip].Position.Length() - .003f) < 2e-6f && left[lip].Rotation == Quaternion.Identity, $"{when}: the lip keeps its 3 mm ({left[lip]})");

            var above = new Rig();
            above.Wear(Whole("Scared"));
            Both(above, () => above.Edit("j_f_mab_l", Turn, new Vector3(0, .001f, 0), Vector3.Zero));
            above.Wear((WornFace?)null);
            var mab = Miqote.IndexOf("j_f_mab_l");
            Assertions.Check(Enumerable.Range(0, Miqote.Bones.Length).All(b => above.Offsets[b].IsIdentity == (b != mab)), $"{when}: the eyelids below an edited bone are left with no edit of their own");
            Assertions.Check(MathF.Abs(above.Offsets[mab].Position.Length() - .001f) < 2e-6f, $"{when}: the lid's bone keeps its 1 mm ({above.Offsets[mab]})");

            var (plain, slid) = (new Rig(), new Rig());
            slid.Wear(Whole("Laugh"));
            foreach (var one in new[] { plain, slid })
                Both(one, () =>
                {
                    one.Slide("SmileL", .6f);
                    one.Slide("JawOpen", .4f);
                });
            slid.Wear((WornFace?)null);
            // A slider multiplies the size the animation has by then, where an edit adds to it: that part is 0.01 % off.
            Assertions.Check(Apart(slid.Frame(), plain.Frame()) is { Move: < 2e-6f, Turn: < .03f, Size: < 2e-4f }, $"{when}: None leaves the sliders alone, as without it ({Apart(slid.Frame(), plain.Frame())})");
        }

        // The face's own animation going on after an edit that turned a bone above others: near enough not to see.
        var animated = new Rig();
        animated.Wear(Whole("Scared"));
        animated.Edit("j_f_mab_l", Turn, new Vector3(0, .001f, 0), Vector3.Zero);
        animated.Turned(50);
        animated.Wear((WornFace?)null);
        var most = animated.Offsets.Where((_, b) => b != Miqote.IndexOf("j_f_mab_l")).Max(offset => offset.Position.Length());
        Assertions.Check(most < 5e-5f && animated.Offsets.Where((_, b) => b != Miqote.IndexOf("j_f_mab_l")).All(offset => offset.Rotation == Quaternion.Identity && offset.Scale == Vector3.Zero),
            $"edits, then every bone animated on: at most 0.05 mm is left below the edited one ({most * 1000} mm)");

        var again = new Rig();
        again.Wear(Whole("Angry"));
        again.Turned(50);
        Assertions.Check(!again.Wear(Whole("Angry")) && again.History.UndoCount(again.Index) == 1, "the same expression again on another frame is no undo step");
    }

    // ---- Undo, locks ----

    static void UndoRedoCancel()
    {
        var rig = new Rig();
        Assertions.Check(rig.Wear(Whole("Smile")) && rig.History.UndoCount(rig.Index) == 1, "a pick is one undo step");
        var smile = rig.Offsets;
        Assertions.Check(rig.Wear(Whole("Smile", .3f), Whole("Smile", .9f), Whole("Smile", .5f)) && rig.History.UndoCount(rig.Index) == 2, "a strength drag is one more");
        var half = rig.Offsets;
        Assertions.Check(!rig.Wear(Whole("Smile", .5f)) && rig.History.UndoCount(rig.Index) == 2, "the same again is none");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && Exactly(rig.Offsets, smile) && rig.Worn?.Strength == 1, "undo: 100 % again, on the face and in the picker");
        rig.Frame();
        Assertions.Check(rig.Gestures.Undo(rig.Index) && rig.Store.Snapshot.Length == 0 && rig.Worn == null, "undo: none");
        rig.Frame();
        Assertions.Check(rig.Gestures.Redo(rig.Index) && rig.Gestures.Redo(rig.Index) && Exactly(rig.Offsets, half) && rig.Worn?.Strength == .5f, "redo twice: 50 %");
        rig.Frame();
        rig.Wear((WornFace?)null);
        Assertions.Check(rig.Store.Snapshot.Length == 0, "None after undo and redo leaves nothing");
        rig.Gestures.Undo(rig.Index);
        rig.Frame();
        Assertions.Check(rig.Gestures.Begin(FaceKey) && WornFaces.Send(rig.Gestures, rig.Weights, FaceKey, MiqoF, FaceByte, Whole("Sad")) && rig.Gestures.Cancel() &&
                         Exactly(rig.Offsets, half) && rig.Worn?.Eyes?.Name == "Smile", "a cancelled pick puts the last one back");
        Assertions.Check(!WornFaces.Send(rig.Gestures, rig.Weights, FaceKey, MiqoF, FaceByte, Whole("Sad")) && Exactly(rig.Offsets, half), "without a gesture nothing is sent");
    }

    static void LockedBones()
    {
        var rig = new Rig();
        var brow = Miqote.IndexOf("j_f_mayu_l");
        rig.Wear(Whole("Angry"));
        var angry = rig.Offsets;
        rig.Locked.Add("j_f_mayu_l");
        rig.Wear(Whole("Surprised"));
        Assertions.Check(rig.Offsets[brow] == angry[brow] && rig.Offsets[Miqote.IndexOf("j_f_mayu_r")] != angry[Miqote.IndexOf("j_f_mayu_r")], "a locked brow keeps Angry, the other takes Surprised");
        rig.Wear((WornFace?)null);
        Assertions.Check(rig.Store.Snapshot.Length == 1 && rig.Offsets[brow] == angry[brow] && rig.Worn is { IsNone: true, Bones.Count: 1 }, "None with it locked: the brow alone is left, still known");
        rig.Locked.Clear();
        rig.Wear((WornFace?)null);
        Assertions.Check(rig.Store.Snapshot.Length == 0 && rig.Worn == null, "unlocked, None takes it off too");
    }

    // ---- Combine, other faces ----

    static void Combined()
    {
        var (both, eyes, mouth) = (new Rig(), new Rig(), new Rig());
        both.Wear(new WornFace(Face("Surprised"), Face("Grin"), true, 1));
        eyes.Wear(Whole("Surprised"));
        mouth.Wear(Whole("Grin"));
        var regions = Enumerable.Range(0, Miqote.Bones.Length).ToLookup(b => NamedFaces.OfMouth(Miqote.Bones[b].Name));
        Assertions.Check(regions[true].All(b => both.Offsets[b] == mouth.Offsets[b]) && regions[false].All(b => both.Offsets[b] == eyes.Offsets[b]),
            "each half is its own expression's, exactly");
        foreach (var (bone, ofMouth) in new[] { ("j_f_mayu_l", false), ("j_f_mab_r", false), ("j_f_miken_02_l", false), ("j_f_dlip_01_l", true), ("j_f_ago", true), ("j_ago", true), ("j_f_hoho_l", true), ("j_f_bero_02", true) })
            Assertions.Check(NamedFaces.OfMouth(bone) == ofMouth, $"{bone} goes with the {(ofMouth ? "mouth" : "eyes")}");
        both.Wear(new WornFace(null, Face("Grin"), true, 1));
        Assertions.Check(regions[false].All(b => both.Offsets[b].IsIdentity) && regions[true].All(b => both.Offsets[b] == mouth.Offsets[b]), "None for the eyes: the mouth alone");
        both.Wear(new WornFace(Face("Grin"), Face("Grin"), true, 1));
        Assertions.Check(Exactly(both.Offsets, mouth.Offsets), "the same for both is the whole face");
    }

    static void MissingBones()
    {
        // No cheeks, no upper lids (nor what hangs on them), one lip.
        var sparse = FaceOf("miqote-f-face-rig.json", name => name.Contains("hoho") || name.StartsWith("j_f_mabup") || name == "j_f_ulip_01_l");
        Assertions.Check(sparse.Bones.Length < Miqote.Bones.Length - 6, $"the face lacks {Miqote.Bones.Length - sparse.Bones.Length} bones");
        var rig = new Rig(sparse);
        rig.Wear(Whole("Laugh"));
        Assertions.Check(rig.Worn!.Bones.Keys.All(bone => sparse.IndexOf(bone) >= 0) && rig.Store.Snapshot.Length > 20, "the bones it has take the expression");
        rig.Wear((WornFace?)null);
        Assertions.Check(rig.Store.Snapshot.Length == 0, "and give it back");

        // Worn on a whole face that then lost bones (a redraw): None goes by those left.
        var whole = new Rig();
        whole.Wear(Whole("Laugh"));
        var on = whole.Worn!;
        var (offsets, worn) = WornFaces.Wear(sparse, Animated(sparse, 1), [.. sparse.Bones.Select(bone => on.Bones.TryGetValue(bone.Name, out var held) ? held.Put!.Value : BoneOffset.Identity)], on, null);
        Assertions.Check(offsets.All(offset => offset.IsIdentity), "a face that lost bones since gives the rest back");
        Assertions.Check(worn is { IsNone: true } && worn.Bones.SequenceEqual(on.Bones.Where(bone => sparse.IndexOf(bone.Key) < 0)), "and what the lost ones hold is still known, as it was");
    }

    static void RaceChangedAndBack()
    {
        var sparse = FaceOf("miqote-f-face-rig.json", name => name.Contains("hoho") || name.StartsWith("j_f_mabup") || name == "j_f_ulip_01_l");
        foreach (var (other, what) in new[] { (Hrothgar, "the other rig"), (sparse, "a face that lacks bones") })
            foreach (var there in new[] { null, Whole("Sad") })
                foreach (var next in new[] { null, Whole("Annoyed", .7f) })
                {
                    var name = $"Smile, {what}, {there?.Eyes!.Name ?? "None"}, back";
                    Rig rig = new(), fresh = new(other, 2), direct = new();
                    rig.Wear(Whole("Smile"));
                    rig.Swap(other, 2);
                    rig.Wear(there);
                    fresh.Wear(there);
                    Assertions.Check(Exactly(rig.Offsets, fresh.Offsets), $"{name}: there the face wears what was picked there alone");
                    rig.Swap(Miqote, 1);
                    rig.Wear(next);
                    direct.Wear(next);
                    Assertions.Check(Exactly(rig.Offsets, direct.Offsets), $"{name}, {next?.Eyes!.Name ?? "None"}: Smile is gone");
                    rig.Swap(other, 2);
                    rig.Wear((WornFace?)null);
                    rig.Swap(Miqote, 1);
                    rig.Wear((WornFace?)null);
                    Assertions.Check(rig.Store.Snapshot.Length == 0 && rig.Worn == null, $"{name}, None on both: nothing is left");
                }

        // An edit made by hand on a bone the other face lacks is still there after it.
        var edited = new Rig();
        edited.Edit("j_f_hoho_l", Turn, new Vector3(.001f, 0, 0), Vector3.Zero);
        var before = edited.Offsets;
        edited.Wear(Whole("Smile"));
        edited.Swap(sparse, 2);
        edited.Wear((WornFace?)null);
        edited.Swap(Miqote, 1);
        edited.Wear((WornFace?)null);
        Assertions.Check(Exactly(edited.Offsets, before) && edited.Worn == null, "a cheek edited by hand before keeps that alone");

        // Saving the face as it stands there doesn't bake it in either.
        var saved = new Rig();
        saved.Wear(Whole("Smile"));
        saved.Swap(sparse, 2);
        saved.Weights.Restore(saved.Index, ExpressionWeights.With(null, WornFaces.Taken(sparse, saved.Base, saved.Offsets, "own-1", "Mine", saved.Worn), MiqoF, FaceByte));
        saved.Swap(Miqote, 1);
        saved.Wear((WornFace?)null);
        Assertions.Check(saved.Store.Snapshot.Length == 0, "nor does saving the face while it lacks them");
    }

    static void HrothgarRig()
    {
        var rig = new Rig(Hrothgar);
        Assertions.Check(Hrothgar.IndexOf("j_f_face") < 0 && NamedFaces.Alternate(Hrothgar) && !NamedFaces.Alternate(Miqote), "the alternate rig is told from the others");
        Assertions.Check(ExpressionSliders.FacePartial(rig.Skeleton) == 1 && NamedFaces.Refusal(true, rig.Skeleton) == null &&
                         ExpressionSliders.Refusal(true, MiqoF, rig.Skeleton, Sliders) is { } off && !off.Contains("older"), "expressions work on it, the sliders say they don't");
        rig.Wear(Whole("Laugh"));
        var jaw = Hrothgar.IndexOf("j_jaw");
        Assertions.Check(rig.Offsets[jaw].Rotation != Quaternion.Identity && rig.Offsets[Hrothgar.IndexOf("j_mayu_l")] != BoneOffset.Identity, "its jaw and brows take the expression by their own names");
        Assertions.Check(Hrothgar.Bones.Where((_, b) => !rig.Offsets[b].IsIdentity).All(bone => bone.Name is not ("j_kao" or "j_face" or "n_faceroot" or "n_faceattach") &&
                                                                                              !bone.Name.Contains("iris") && bone.Name is not ("j_eye_l" or "j_eye_r" or "j_f_eye_l" or "j_f_eye_r")),
            "its roots, eyes and iris don't");
        var share = Face("Laugh").Bones.Keys.Count(bone => NamedFaces.IndexIn(Hrothgar, bone) >= 0) / (float)Face("Laugh").Bones.Count;
        Assertions.Check(share > .8f, $"{share:P0} of Laugh's bones are on it");
        Assertions.Check(Hrothgar.Bones.All(bone => NamedFaces.NameOf(Hrothgar, bone.Index) is not { } name || NamedFaces.IndexIn(Hrothgar, name) == bone.Index), "every name leads back to its bone");
        rig.Wear((WornFace?)null);
        Assertions.Check(rig.Store.Snapshot.Length == 0, "None gives the face back");

        Assertions.Check(NamedFaces.Refusal(false, rig.Skeleton) != null, "not on a monster");
        var old = new Skeleton();
        old.Set(PoseFixture.Partial());
        old.Set(FaceOf("miqote-f-face-rig.json", name => name == "j_f_face"));
        old.Link();
        Assertions.Check(NamedFaces.Refusal(true, old) is { } older && older.Contains("older"), "not on an older face, said why");
    }

    // ---- Resets, imports, scenes ----

    static void ResetsAndImports()
    {
        var rig = new Rig();
        rig.Wear(Whole("Sad"));
        var sad = rig.Offsets;
        Assertions.Check(rig.Gestures.Clear(rig.Index, PoseTargets.OnePartial(FaceKey), FaceKey.Partial) > 0 && rig.Worn == null, "the face reset takes the expression with the edits");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && Exactly(rig.Offsets, sad) && rig.Worn?.Eyes?.Name == "Sad", "its undo brings both back");
        rig.Frame();
        rig.Gestures.Clear(rig.Index, key => key.Bone == "j_f_mayu_l", FaceKey.Partial);
        Assertions.Check(rig.Worn is { } less && !less.Bones.ContainsKey("j_f_mayu_l") && less.Bones.ContainsKey("j_f_mayu_r"), "one brow reset: it wears nothing, the rest still does");
        rig.Frame();
        rig.Wear((WornFace?)null);
        Assertions.Check(rig.Store.Snapshot.Length == 0, "None then doesn't push the reset brow past where it was");

        // What an import and a reset to the reference pose take off first (ExpressionSliders.TakeOff), with sliders on top.
        var both = new Rig();
        both.Wear(Whole("Laugh", 1.3f));
        both.Slide("SmileL", .8f);
        var off = ExpressionSliders.TakeOff(Miqote, both.Frame(), Sliders[MiqoF], FaceByte, both.Weights.Get(both.Index), _ => true);
        Assertions.Check(Close(off, both.Base), $"the sliders and the expression come off the pose ({Apart(off, both.Base)})");
        var alone = new Rig();
        alone.Wear(Whole("Laugh"));
        Assertions.Check(Close(ExpressionSliders.TakeOff(Miqote, alone.Frame(), null, FaceByte, alone.Weights.Get(alone.Index), _ => true), alone.Base), "for a race without sliders too");
        var lips = ExpressionSliders.TakeOff(Miqote, alone.Frame(), null, FaceByte, alone.Weights.Get(alone.Index), b => Miqote.Bones[b].Name.Contains("lip"));
        Assertions.Check(Apart(lips, alone.Frame(), b => Miqote.Bones[b].Name.Contains("mayu") || Miqote.Bones[b].Name.Contains("mab")) is { Move: 0, Turn: < .001f, Size: 0 } && !Close(lips, alone.Frame()), "only off the bones an import writes");
        var without = alone.Offsets.Select((offset, b) => Miqote.Bones[b].Name.Contains("lip") ? BoneOffset.Identity : offset).ToArray();
        var hang = OffsetConverter.Apply(Miqote, alone.Base, without);
        Assertions.Check(Close(lips, hang), $"the lips end up where the jaw and the face, the expression still on them, carry them ({Apart(lips, hang)})");
        Assertions.Check(alone.Gestures.ResetActor(alone.Index) && alone.Weights.Get(alone.Index) == null && alone.Gestures.Undo(alone.Index) && alone.Worn != null, "reset all, and its undo");
    }

    static void ResetsAtZero()
    {
        var rig = new Rig();
        rig.Wear(Whole("Sad", 0));
        rig.Gestures.Clear(rig.Index, PoseTargets.OnePartial(PoseFixture.Key), FaceKey.Partial);
        Assertions.Check(rig.Worn is { IsNone: false, Strength: 0 } && rig.History.UndoCount(rig.Index) == 1, "at 0 %, a body reset with nothing to reset keeps the expression and is no undo step");
        rig.Store.ReplacePartial(PoseFixture.Key, [(PoseFixture.Names[1], new BoneOffset(new Vector3(.01f), Turn, Vector3.Zero))]);
        Assertions.Check(rig.Gestures.Clear(rig.Index, key => key.Bone == PoseFixture.Names[1], FaceKey.Partial) == 1 && rig.Worn is { IsNone: false } && rig.History.UndoCount(rig.Index) == 2, "nor does one that resets an arm lose it");
        rig.Frame();
        rig.Edit("j_f_mayu_l", Turn, Vector3.Zero, Vector3.Zero);
        rig.Wear(Whole("Sad", 1), Whole("Sad", 0));
        Assertions.Check(rig.Gestures.Clear(rig.Index, key => key.Bone == "j_f_mayu_l", FaceKey.Partial) == 1 && rig.Worn is { IsNone: false }, "nor does a brow turned by hand");
        rig.Frame();
        rig.Wear(Whole("Sad"));
        var direct = new Rig();
        direct.Wear(Whole("Sad"));
        Assertions.Check(Exactly(rig.Offsets, direct.Offsets), "its strength back up: Sad as it is");
    }

    static SceneRecord Scene(ExpressionWeights? expressions) => new(new DateTime(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc), 132, 2, new SceneOrigin(Vector3.Zero, 0),
        [new SceneActor(Guid.NewGuid(), true, "Hero", Vector3.Zero, 0, null, null, null, Expressions: expressions)], [], [], [], null, []);

    static void ScenesKeepIt()
    {
        var rig = new Rig();
        rig.Edit("j_f_dlip_01_l", Turn, new Vector3(.001f), new Vector3(.1f));
        var before = rig.Frame();
        rig.Wear(new WornFace(Face("Taunt"), Face("Laugh"), true, 1.25f));
        var kept = rig.Weights.Get(rig.Index)!;
        var bytes = SceneRecords.Write(Scene(kept), out var problem)!;
        Assertions.Check(problem == null, $"a scene with an expression and no slider is written ({problem})");
        var read = SceneRecords.Read(bytes);
        var back = read.Scene?.Actors[0].Expressions;
        Assertions.Check(read.LeftOut.Count == 0 && back?.Worn is { Combine: true, Strength: 1.25f } worn && NamedFace.Same(worn.Eyes, Face("Taunt")) && NamedFace.Same(worn.Mouth, Face("Laugh")) &&
                         worn.Bones.Keys.SequenceEqual(kept.Worn!.Bones.Where(bone => bone.Value.Change != MotionTransform.Identity).Select(bone => bone.Key)), "it comes back whole");
        // The loaded face has the edits; only what is worn was read from the file.
        rig.Weights.Restore(rig.Index, back);
        rig.Wear((WornFace?)null);
        Assertions.Check(Close(rig.Frame(), before), $"None after a load: the face as it was before ({Apart(rig.Frame(), before)})");

        var plain = SceneRecords.Write(Scene(ExpressionWeights.Of(MiqoF, FaceByte, [.. ExpressionData.Ids.Select(id => id == "SmileL" ? .5f : 0)])), out _)!;
        Assertions.Check(!Encoding.UTF8.GetString(plain).Contains("\"Worn\"") && SceneRecords.Read(plain).Scene?.Actors[0].Expressions is { Worn: null, SlidersAtZero: false }, "sliders alone are written, and read, as before");
        Assertions.Check(!Encoding.UTF8.GetString(SceneRecords.Write(Scene(null), out _)!).Contains("\"Worn\""), "none, nothing written");

        bool LeftOut(Action<JsonObject> edit)
        {
            var root = JsonNode.Parse(bytes)!.AsObject();
            edit(root["Actors"]![0]!["Expressions"]!["Worn"]!.AsObject());
            return SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString())) is { Scene.Actors.Count: 0, LeftOut.Count: 1 };
        }
        Assertions.Check(LeftOut(node => node["Bones"]!["j_f_ago"]![0] = 1.6) && LeftOut(node => node["Eyes"]!["Bones"]!["j_f_mayu_l"]![0] = 1.2), "a move past what 150 % can give, or a face's own past 100 %, leaves it out too");
        Assertions.Check(!LeftOut(_ => { }) && LeftOut(node => node["Strength"] = 1.6) && LeftOut(node => node["Strength"] = -.1) && LeftOut(node => node["Bones"]!["j_f_ago"] = 3) &&
                         LeftOut(node => node["Bones"]!["j_f_ago"]![0] = 50) && LeftOut(node => node["Bones"]!["j_f_ago"]![6] = 9) && LeftOut(node => node["Eyes"] = 3) &&
                         LeftOut(node => node["Eyes"]!["Bones"]!["j_f_mayu_l"]![8] = 0) && LeftOut(node => node.Remove("Bones")), "a wrong value leaves the actor out, said");
        Assertions.Check(SceneRecords.Write(Scene(kept with { Worn = kept.Worn! with { Strength = float.NaN } }), out var bad) == null && bad != null, "a wrong strength isn't written");
    }

    static void StrongFaceInScene()
    {
        // As far as a saved face may go, at the most strength.
        var strong = new NamedFace("own-1", "Strong", Face("Smile").Bones.Clear()
            .Add("j_f_dlip_01_l", new MotionTransform(new Vector3(.6f, -.8f, 0), Turn, new Vector3(100, .01f, 1)))
            .Add("j_f_mayu_l", new MotionTransform(new Vector3(0, .9f, 0), Quaternion.Identity, new Vector3(1, 80, 1))));
        Assertions.Check(NamedFaceFiles.Problem(strong) == null, "a strong face can be saved");
        foreach (var strength in new[] { 1, 1.5f })
        {
            var rig = new Rig();
            rig.Wear(new WornFace(strong, null, false, strength));
            var kept = rig.Weights.Get(rig.Index)!;
            // What Save scene and the autosave ask before an actor goes in.
            Assertions.Check(SceneRecords.ActorProblem(Scene(kept).Actors[0]) == null, $"worn at {strength:P0} the actor can go in a scene ({SceneRecords.ActorProblem(Scene(kept).Actors[0])})");
            var bytes = SceneRecords.Write(Scene(kept), out var problem);
            var read = bytes != null ? SceneRecords.Read(bytes) : null;
            Assertions.Check(problem == null && read is { LeftOut.Count: 0 } && read.Scene?.Actors[0].Expressions?.Worn is { } back && back.Strength == strength && NamedFace.Same(back.Eyes, strong) &&
                             back.Bones.Select(bone => (bone.Key, bone.Value.Change)).SequenceEqual(kept.Worn!.Bones.Where(bone => bone.Value.Change != MotionTransform.Identity).Select(bone => (bone.Key, bone.Value.Change))),
                $"and it is written and read back whole ({problem})");
        }
    }

    // ---- Yours ----

    static void SavedFromTheFace()
    {
        var rig = new Rig();
        rig.Wear(Whole("Flustered", 1.1f));
        rig.Slide("BrowUpL", .6f);
        rig.Edit("j_f_ulip_01_l", Turn, new Vector3(0, .002f, 0), new Vector3(.1f));
        rig.Edit("j_f_eye_l", Turn, Vector3.Zero, Vector3.Zero);
        var (offsets, pose) = (rig.Offsets, rig.Frame());
        var taken = WornFaces.Taken(Miqote, rig.Base, offsets, "own-1", "Mine")!;
        Assertions.Check(taken.Eyes!.Name == "Mine" && !taken.Eyes.Bones.Keys.Any(NamedFaces.Kept) && NamedFaceFiles.Problem(taken.Eyes) == null, "the face is saved, without the turn of the eye");
        // As the editor does it: the edits untouched, what is worn replaced, one step.
        Assertions.Check(rig.Gestures.Begin(FaceKey), "begins");
        rig.Weights.Restore(rig.Index, ExpressionWeights.With(null, taken, MiqoF, FaceByte));
        Assertions.Check(rig.Gestures.End() && Exactly(rig.Offsets, offsets) && rig.Weights.Get(rig.Index) is { SlidersAtZero: true, Worn.Eyes.Name: "Mine" },
            "the actor wears it, the face unchanged, the sliders at 0, one step");
        rig.Frame();
        rig.Wear(taken with { Strength = .5f });
        rig.Wear(taken);
        Assertions.Check(Close(rig.Frame(), pose), $"its strength down and up again: the same face ({Apart(rig.Frame(), pose)})");
        rig.Wear((WornFace?)null);
        Assertions.Check(rig.Store.Snapshot.Length == 1 && rig.Store.Snapshot[0].Key.Bone == "j_f_eye_l", "None: the eye's own turn alone is left");
        rig.Gestures.Undo(rig.Index);
        rig.Gestures.Undo(rig.Index);
        rig.Gestures.Undo(rig.Index);
        Assertions.Check(rig.Gestures.Undo(rig.Index) && Exactly(rig.Offsets, offsets) && rig.Worn?.Eyes?.Name == "Flustered" && rig.Weights.Get(rig.Index) is { SlidersAtZero: false },
            "undone past the save: the expression and the slider are back");

        // On another actor in the same pose it is the same face; the eye's turn isn't part of it.
        var other = new Rig();
        other.Wear(taken with { Bones = taken.Bones.Clear() });
        Assertions.Check(Apart(other.Frame(), pose, b => !Below(Miqote, b, Miqote.IndexOf("j_f_eye_l"))) is { Move: < 2e-6f, Turn: < .03f, Size: < 2e-5f }, "worn by another actor, the same face");
        var hrothgar = new Rig(Hrothgar);
        hrothgar.Edit("j_mayu_l", Turn, Vector3.Zero, Vector3.Zero);
        var fromHrothgar = WornFaces.Taken(Hrothgar, hrothgar.Base, hrothgar.Offsets, "own-2", "Brow")!;
        Assertions.Check(fromHrothgar.Eyes!.Bones.Keys.SequenceEqual(["j_f_mayu_l"]) && fromHrothgar.Bones.Keys.SequenceEqual(["j_mayu_l"]), "one saved on the alternate rig goes by the usual names");
        Assertions.Check(WornFaces.Taken(Miqote, rig.Base, new Rig().Offsets, "own-3", "Nothing") == null, "an unedited face isn't one");
    }

    static void StoreKeepsYours()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ip-faces-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new SavedFaceStore(temp);
            var file = Path.Combine(temp, SavedFaceStore.FileName);
            Assertions.Check(store.Faces.Count == 0 && store.Problem == null && !File.Exists(file), "none yet, no file");
            var mine = Face("Smile") with { Id = "own-1", Name = " Mine " };
            Assertions.Check(store.Save(mine) == null && store.Save(Face("Sad") with { Id = "own-2", Name = "Other" }) == null &&
                             new SavedFaceStore(temp).Faces is [{ Name: "Mine" } first, { Name: "Other" }] && first.Bones.SequenceEqual(mine.Bones), "saved and read back exactly, the name trimmed");
            Assertions.Check(store.Save(Face("Grin") with { Id = "own-1", Name = "MINE" }) == null && store.Faces.Count == 2 && store.Faces[0].Bones.SequenceEqual(Face("Grin").Bones), "the same name is replaced in place");
            Assertions.Check(store.Save(mine with { Name = " " }) != null && store.Save(mine with { Name = new string('x', 33) }) != null && store.Faces.Count == 2, "no name or a long one is refused");
            Assertions.Check(store.Rename("own-2", "mine") == SavedFaceStore.Taken && store.Rename("own-2", "Third") == null && store.Rename("own-9", "x") == SavedFaceStore.NoFace &&
                             new SavedFaceStore(temp).Named("third")?.Id == "own-2", "renamed, unless the name is taken");
            Assertions.Check(store.Delete("own-1", persist: false) == null && store.Unsaved && store.Faces.Count == 1 && new SavedFaceStore(temp).Faces.Count == 2, "a test's delete isn't written");
            store.DropUnsaved();
            Assertions.Check(store.Faces.Count == 2 && store.Delete("own-1") == null && store.Delete("own-1") == SavedFaceStore.NoFace && new SavedFaceStore(temp).Faces.Count == 1, "dropped; a delete is");

            File.WriteAllText(file, "{ not json");
            var warnings = new List<string>();
            var broken = new SavedFaceStore(temp, warnings.Add);
            Assertions.Check(broken.Faces.Count == 0 && broken.Problem != null && warnings.Count == 1 && File.ReadAllText(file + ".bak") == "{ not json", "a file that can't be read is backed up, said");
            // One face with a bone twice among good ones: it alone is lost, and only from the file, not from its backup.
            File.Delete(file + ".bak");
            var good = NamedFaceFiles.Write(mine).ToJsonString();
            var twice = $$"""{"Version":1,"Faces":[{{good}},{{Twice}},{{good.Replace("own-1", "own-3").Replace(" Mine ", "Third")}}]}""";
            File.WriteAllText(file, twice);
            var some = new SavedFaceStore(temp);
            Assertions.Check(some.Faces.Select(face => face.Id).SequenceEqual(["own-1", "own-3"]) && some.Problem != null && File.ReadAllText(file + ".bak") == twice, "a face with a bone twice is skipped and said, the others loaded, the file backed up");
            Assertions.Check(some.Save(Face("Sad") with { Id = "own-4", Name = "New" }) == null && new SavedFaceStore(temp) is { Problem: null } all &&
                             all.Faces.Select(face => face.Id).SequenceEqual(["own-1", "own-3", "own-4"]), "and the next save keeps them");
            File.Delete(file + ".bak");
            File.WriteAllText(file, "{ not json");
            broken = new SavedFaceStore(temp);
            Assertions.Check(broken.Save(mine) == null && broken.Problem == null && new SavedFaceStore(temp).Faces.Count == 1 && File.ReadAllText(file + ".bak") == "{ not json", "and only then written over");
        }
        finally
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, true);
        }
    }

    /// <summary>Two game clients, each with the expressions in memory: a save, rename or delete in one keeps what the other saved.</summary>
    static void StoreSharedByClients()
    {
        var temp = Path.Combine(Path.GetTempPath(), "ip-faces-" + Guid.NewGuid().ToString("N"));
        try
        {
            var file = Path.Combine(temp, SavedFaceStore.FileName);
            static NamedFace Named(string name) => Face("Smile") with { Id = "own-" + name, Name = name };
            string[] Saved() => [.. new SavedFaceStore(temp).Faces.Select(face => face.Name)];
            var warnings = new List<string>();
            var mine = new SavedFaceStore(temp, warnings.Add);
            var other = new SavedFaceStore(temp, warnings.Add);
            Assertions.Check(mine.Save(Named("Mine")) == null && other.Save(Named("Theirs")) == null && Saved().SequenceEqual(["Mine", "Theirs"]) &&
                             other.Faces.Count == 2, "two clients: each saves one, both are kept");
            Assertions.Check(mine.Rename("own-Theirs", "Shared") == null && other.Delete("own-Mine") == null && Saved().SequenceEqual(["Shared"]) &&
                             mine.Delete("own-Mine") == SavedFaceStore.NoFace && mine.Problem == null && other.Problem == null && warnings.Count == 0,
                "two clients: a rename and a delete go on top of the other's changes");
            Assertions.Check(mine.Save(Named("Test"), persist: false) == null && mine.Faces.Count == 2 && Saved().SequenceEqual(["Shared"]), "two clients: a test's change is still not written");

            other.Save(Named("Later"));
            string? told;
            using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                told = mine.Save(Named("Tight"));
            Assertions.Check(told is { } busy && busy.Contains("Try again", StringComparison.Ordinal) && mine.Problem == told && !File.Exists(file + ".bak") && Saved().SequenceEqual(["Shared", "Later"]),
                $"two clients: a changed file that can't be opened isn't written over, and the save says so ({told})");
            Assertions.Check(mine.Save(Named("Tight")) == null && mine.Problem == null && Saved().SequenceEqual(["Shared", "Later", "Tight"]), "two clients: tried again, both are in it");

            // The other renamed the expression this one replaces by its name: both stay, each with its own id.
            other.Rename("own-Later", "Renamed");
            Assertions.Check(mine.Save(Named("Later")) == null && mine.Named("Later") is { } again && again.Id != "own-Later" && mine.Named("Renamed")?.Id == "own-Later" &&
                             Saved().SequenceEqual(["Shared", "Renamed", "Tight", "Later"]), "two clients: one renamed meanwhile and the one saved under its old name are both kept");
            Assertions.Check(mine.Delete("own-Later") == null && Saved().SequenceEqual(["Shared", "Tight", "Later"]), "two clients: and each is deleted alone");

            // Held by a program that reads it, unchanged since: it can't be replaced, and the save says that too.
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                told = mine.Save(Named("Held"));
            Assertions.Check(told != null && mine.Problem == told && Saved().SequenceEqual(["Shared", "Tight", "Later"]), $"two clients: a file that can't be replaced is said by the save ({told})");
            Assertions.Check(mine.Save(Named("Held")) == null && mine.Delete("own-Held") == null && Saved().SequenceEqual(["Shared", "Tight", "Later"]), "two clients: tried again, it is saved");

            // In use, then gone: nothing holds it any more.
            other.Save(Named("Gone"));
            using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                told = mine.Save(Named("Gone"));
            File.Delete(file);
            Assertions.Check(told != null && mine.Save(Named("Gone")) == null && mine.Delete("own-Gone") == null && Saved().SequenceEqual(["Shared", "Tight", "Later"]),
                "two clients: a file in use and then deleted is written again");

            // A file broken since: this client's own stay, and it is backed up before they are written over it.
            File.WriteAllText(file, "{ not json");
            Assertions.Check(mine.Save(Named("Last")) == null && mine.Problem != null && File.ReadAllText(file + ".bak") == "{ not json" &&
                             Saved().SequenceEqual(["Shared", "Tight", "Later", "Last"]), $"two clients: a file broken meanwhile loses none of this client's, and is backed up ({mine.Problem})");
        }
        finally
        {
            if (Directory.Exists(temp))
                Directory.Delete(temp, true);
        }
    }
}
