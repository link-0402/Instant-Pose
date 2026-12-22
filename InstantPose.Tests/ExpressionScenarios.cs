using System.Collections.Immutable;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// P9.8b's face expression sliders: the embedded data and its reader, the blend against a transcription of Ktisis's <c>ApplyBlend</c>, a gizmo
/// edit kept under a slider, the weights in undo and redo, the changes that set them to 0, and scenes keeping them. The weights per bone: a
/// locked bone, and resets, imports and clear all on some of a slider's bones, each with its undo and redo, and scenes keeping them.
/// </summary>
internal static class ExpressionScenarios
{
    public static void Run()
    {
        Scenarios.Run(DataReads);
        Scenarios.Run(CorruptDataRefused);
        Scenarios.Run(LipBite);
        Scenarios.Run(LipBiteRefused);
        Scenarios.Run(BlendMatchesKtisis);
        Scenarios.Run(DragsThroughTheGesture);
        Scenarios.Run(GizmoEditKept);
        Scenarios.Run(WeightsInUndoAndRedo);
        Scenarios.Run(ImportsZero);
        Scenarios.Run(ResetsZero);
        Scenarios.Run(LockedBoneKeepsItsWeight);
        Scenarios.Run(ResetsOnSomeBones);
        Scenarios.Run(ResetToReferenceOnSomeBones);
        Scenarios.Run(SelectedImportOnSomeBones);
        Scenarios.Run(PreviewWeightsFollowEachSend);
        Scenarios.Run(ImportsTakeTheSlidersOff);
        Scenarios.Run(LivePosesTakeTheSlidersOff);
        Scenarios.Run(FacePositionsGoOn);
        Scenarios.Run(ClearAllWithoutEdits);
        Scenarios.Run(Refusals);
        Scenarios.Run(SceneKeepsWeights);
        Scenarios.Run(SceneKeepsBoneWeights);
        Scenarios.Run(SceneKeepsLipBite);
    }

    static readonly IReadOnlyDictionary<ushort, ExpressionSet> Data = ExpressionData.Load();

    const ushort MiqoF = 801;

    // A Miqo'te F face byte Blink has no bones for: the probe's character (p9-map row 47).
    const byte ProbeFace = 7;

    static readonly PartialKey FaceKey = new(PoseFixture.Key.ObjectIndex, SkeletonSlot.Body, 1);

    static int Slider(string id) => ExpressionData.IndexOf(id);

    // ---- The face fixture ----

    /// <summary>
    /// A face partial holding every bone Miqo'te F's sliders name, under <c>j_kao</c> and <c>j_f_face</c>; every fourth bone hangs under the one
    /// before it, so a slider's move carries bones below. Its rest locals are turned and moved, the root turned too.
    /// </summary>
    static PartialSkeleton FacePartial(bool dawntrail = true, bool chain = false)
    {
        // Reversed: the skeleton's order isn't the data's.
        var bones = Data[MiqoF].Expressions.SelectMany(entry => entry.Bones.Concat(entry.Faces.SelectMany(face => face.Bones))).Select(bone => bone.Bone).Distinct().Reverse();
        string[] names = [.. new[] { "j_kao", dawntrail ? ExpressionSliders.DawntrailFace : "j_f_old" }.Concat(bones)];
        var parents = new short[names.Length];
        parents[0] = -1;
        for (var b = 1; b < names.Length; b++)
            parents[b] = (short)(chain || b % 4 == 0 ? b - 1 : b == 1 ? 0 : 1);
        var random = new Random(3);
        var reference = new MotionTransform[names.Length];
        for (var b = 0; b < names.Length; b++)
            reference[b] = new MotionTransform(PoseFixture.RandomVector(random, 0.03f), PoseFixture.RandomTurn(random, 0.6f), Vector3.One);
        return PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, names.Length), "face.sklb", names, parents, PoseFixture.Head, 0, reference);
    }

    static Skeleton SkeletonOf(params PartialSkeleton[] partials)
    {
        var skeleton = new Skeleton();
        foreach (var partial in partials)
            skeleton.Set(partial);
        skeleton.Link();
        return skeleton;
    }

    /// <summary>The face's model pose: its rest locals under a head moved and turned.</summary>
    static MotionTransform[] BasePose(PartialSkeleton face)
    {
        var locals = face.Description!.Bones.Select(bone => MotionTransform.From(bone.Reference)).ToArray();
        locals[0] = new MotionTransform(new Vector3(0.1f, 1.6f, 0.05f), Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(0.3f, 1, 0.2f)), 0.7f), Vector3.One);
        return MotionMath.ModelSpace(face.Description!, locals);
    }

    /// <summary>The sliders' whole path: the writer's stand-in, the edit store, the history and gestures holding the weights.</summary>
    sealed class Rig
    {
        public readonly PartialSkeleton Face = FacePartial();
        public readonly Skeleton Skeleton;
        public readonly MotionTransform[] Base;
        public readonly PoseCaptures Captures = new();
        public readonly EditStore Store = new();
        public readonly ExpressionStore Weights = new(raceSexId => Data.GetValueOrDefault(raceSexId));
        public readonly BoneLocks Locks = new();
        public readonly PoseHistory History;
        public readonly PoseGestures Gestures;
        public readonly ExpressionSet Set = Data[MiqoF];
        public readonly byte FaceByte;

        public Rig(byte face = ProbeFace)
        {
            FaceByte = face;
            Skeleton = SkeletonOf(PoseFixture.Partial(), Face);
            Base = BasePose(Face);
            History = new PoseHistory(null, Weights);
            Gestures = new PoseGestures(Store, History, Captures, null, Weights);
            Frame();
        }

        public int Index => FaceKey.ObjectIndex;

        /// <summary>One writer frame: the final pose it shows.</summary>
        public MotionTransform[] Frame() => (MotionTransform[])PoseFixture.Frame(Captures, Store, Face, Base, FaceKey).Final.Clone();

        public float[] Now => Weights.For(Index, Set.RaceSexId, FaceByte);

        /// <summary>One drag of every slider whose weight <paramref name="to"/> changes (<see cref="Drag(float?[], int)"/>).</summary>
        public bool Drag(float[] to, int steps = 3)
        {
            var now = Now;
            return Drag(to.Select((weight, i) => weight != now[i] ? weight : (float?)null).ToArray(), steps);
        }

        /// <summary>
        /// One slider drag of the sliders <paramref name="to"/> gives a weight, sent in <paramref name="steps"/> updates as a mouse would, the face's
        /// locked bones held as the editor holds them: true when it left a step.
        /// </summary>
        public bool Drag(float?[] to, int steps = 3)
        {
            var from = Now;
            Assertions.Check(Gestures.Begin(FaceKey), "the slider's gesture begins");
            var partial = Gestures.Active!.Partial;
            for (var s = 1; s <= steps; s++)
            {
                var at = to.Select((weight, i) => weight is { } end ? from[i] + (end - from[i]) * s / steps : (float?)null).ToArray();
                if (s == steps)
                    at = (float?[])to.Clone();
                Assertions.Check(ExpressionSliders.Send(Gestures, Weights, FaceKey, Set, FaceByte, at, Locked(partial)), "the slider's update goes through");
                Frame();
            }
            return Gestures.End();
        }

        /// <summary>Whether bone <c>b</c> of the face partial is locked, as the editor's <c>LockedIn</c> asks.</summary>
        public Func<int, bool> Locked(PartialSkeleton partial) => b => Locks.IsLocked(Key(partial.Bones[b].Name));

        public BoneKey Key(string bone) => new(Index, SkeletonSlot.Body, FaceKey.Partial, bone);

        /// <summary>
        /// The face's bones in this frame: each one's place and turn under its parent, and its own scale (a slider's scale is the bone's alone, as
        /// Havok's; the bones below don't take it).
        /// </summary>
        public MotionTransform[] Locals()
        {
            var model = Frame();
            var locals = MotionMath.LocalSpace(Face.Description!, model);
            for (var b = 0; b < locals.Length; b++)
                locals[b] = locals[b] with { Scale = model[b].Scale };
            return locals;
        }
    }

    /// <summary>The sliders named moved to their weights, the others left (null).</summary>
    static float?[] Move(params (string Id, float Weight)[] set)
    {
        var to = new float?[ExpressionData.Ids.Length];
        foreach (var (id, weight) in set)
            to[Slider(id)] = weight;
        return to;
    }

    /// <summary>The blend with every slider whose weight differs between <paramref name="from"/> and <paramref name="to"/> moved, every bone from its slider's.</summary>
    static MotionTransform[] Blend(PartialSkeleton face, MotionTransform[] pose, ExpressionSet set, byte faceByte, float[] from, float[] to,
        Func<int, bool>? locked = null) =>
        ExpressionBlend.Target(face, pose, set, faceByte, (e, _) => from[e], to.Select((weight, e) => weight != from[e] ? weight : (float?)null).ToArray(), locked);

    static float[] Weights(params (string Id, float Weight)[] set)
    {
        var weights = new float[ExpressionData.Ids.Length];
        foreach (var (id, weight) in set)
            weights[Slider(id)] = weight;
        return weights;
    }

    // ---- Ktisis's ApplyBlend, transcribed (Editor/Expressions/Handlers/ExpressionController.cs lines 120 to 178, HavokPosing.Propagate) ----

    /// <summary>Ktisis's controller on a model pose: each slider's last delta per bone kept as it goes, as its <c>ExpressionState.Blend</c> does.</summary>
    sealed class Ktisis(PartialSkeleton partial, ExpressionSet set, byte face)
    {
        private readonly Dictionary<(int, string), (Vector3 Position, Quaternion Rotation, Vector3 Scale)> blend = [];

        public void ApplyBlend(MotionTransform[] model, string id, float weight)
        {
            var e = Slider(id);
            var targets = set.Expressions[e].For(face).ToDictionary(bone => bone.Bone, bone => bone.Target);
            for (var i = 1; i < partial.Bones.Length; i++)
            {
                var name = partial.Bones[i].Name;
                if (!targets.TryGetValue(name, out var target))
                    continue;
                var last = blend.GetValueOrDefault((e, name), (Vector3.Zero, Quaternion.Identity, Vector3.One));
                var pos = Vector3.Lerp(Vector3.Zero, target.Position, weight);
                var rot = Quaternion.Slerp(Quaternion.Identity, target.Rotation, weight);
                var scale = Vector3.Lerp(Vector3.One, target.Scale, weight);
                var (tPos, tRot, tScale) = (pos, rot, scale);
                var (lPos, lRot, lScale) = last;
                var parent = partial.Bones[i].ParentIndex;
                if (parent != -1)
                {
                    var tParent = model[parent];
                    tPos = tParent.Position + Vector3.Transform(tPos, tParent.Rotation);
                    tRot = tParent.Rotation * tRot;
                    lPos = tParent.Position + Vector3.Transform(lPos, tParent.Rotation);
                    lRot = tParent.Rotation * lRot;
                }
                var initial = model[i];
                tPos = initial.Position - lPos + tPos;
                tRot = initial.Rotation / lRot * tRot;
                tScale = initial.Scale / lScale * tScale;
                model[i] = new MotionTransform(tPos, tRot, tScale);
                Propagate(model, i, model[i], initial);
                blend[(e, name)] = (pos, rot, scale);
            }
        }

        private void Propagate(MotionTransform[] model, int boneIx, MotionTransform target, MotionTransform initial)
        {
            var sourcePos = target.Position;
            var deltaPos = sourcePos - initial.Position;
            var deltaRot = Quaternion.Normalize(target.Rotation / initial.Rotation);
            for (var i = boneIx; i < model.Length; i++)
            {
                if (!Descends(i, boneIx))
                    continue;
                var trans = model[i];
                model[i] = new MotionTransform(sourcePos + Vector3.Transform(trans.Position - (sourcePos - deltaPos), deltaRot),
                    Quaternion.Normalize(deltaRot * trans.Rotation), trans.Scale);
            }
        }

        private bool Descends(int bone, int parent)
        {
            for (var p = partial.Bones[bone].ParentIndex; p != -1; p = partial.Bones[p].ParentIndex)
                if (p == parent)
                    return true;
            return false;
        }
    }

    static bool Near(MotionTransform[] a, MotionTransform[] b) => PoseFixture.FirstDifference(a, b) < 0;

    // ---- Data ----

    static void DataReads()
    {
        Assertions.Check(Data.Count == 18, $"the data holds 18 races and sexes ({Data.Count})");
        Assertions.Check(ExpressionData.Ids.Length == ExpressionData.FileIds.Length + 2 && ExpressionData.Ids.Take(ExpressionData.FileIds.Length).SequenceEqual(ExpressionData.FileIds),
            "the sliders are the file's and then the lip bite pair");
        Assertions.Check(Data.Values.All(set => set.Expressions.Select(entry => entry.Id).SequenceEqual(ExpressionData.Ids)), "each holds every slider in order");
        Assertions.Check(Data.Values.All(set => set.Expressions.All(entry => entry.Faces.IsEmpty != entry.Id.StartsWith("Blink", StringComparison.Ordinal))),
            "Blink alone has its bones per face");
        byte[] Keys(ushort race) => [.. Data[race].Expressions[Slider("BlinkL")].Faces.Select(face => face.Face)];
        Assertions.Check(Keys(MiqoF).SequenceEqual(new byte[] { 1, 2, 3, 4 }) && Keys(1601).SequenceEqual(new byte[] { 5, 6, 7, 8 }) &&
                         Keys(301).SequenceEqual(new byte[] { 101, 102, 103, 104 }) && Keys(401).SequenceEqual(new byte[] { 101, 102, 103, 104 }),
            "Blink's faces: 1 to 4, Hrothgar F 5 to 8, Highlander 101 to 104");
        var blink = Data[MiqoF].Expressions[Slider("BlinkL")];
        Assertions.Check(blink.FaceKey(ProbeFace) == 1 && blink.FaceKey(3) == 3 && blink.For(ProbeFace) == blink.For(1) && blink.For(3) != blink.For(1),
            "a face byte Blink doesn't list takes the first face's bones; a listed one its own");
        Assertions.Check(Data[MiqoF].Expressions[Slider("JawOpen")].FaceKey(ProbeFace) == null, "a slider the same on every face has no face key");
        var entry = Data[MiqoF].Expressions[Slider("BrowUpL")];
        Assertions.Check(entry.Priority == 0 && entry.Pair == "BrowUpR" && Data[MiqoF].Expressions[Slider("JawOpen")].Pair == null &&
                         Data[MiqoF].Expressions[Slider("JawOpen")].Priority == 19, "priorities and pairs as Ktisis's files give them");
        var brow = entry.Bones.Single(bone => bone.Bone == "j_f_mayu_l").Target;
        Assertions.Check(brow.Position == new Vector3(4.4558197E-05f, 0.0017247237f, 0.00036219135f) &&
                         brow.Rotation == new Quaternion(-0.013816398f, -0.003799502f, 0.055265587f, 0.9983689f) && brow.Scale == new Vector3(1, 0.9373886f, 1),
            "Miqo'te F's BrowUpL on j_f_mayu_l, bit for bit as the JSON has it");
        var again = ExpressionData.Read(new MemoryStream(ExpressionData.Write([.. Data.Values])));
        Assertions.Check(again.Count == 18 && again.All(pair => pair.Value.Expressions.Length == ExpressionData.Ids.Length && Same(pair.Value, Data[pair.Key])),
            "written and read again, every slider and number comes back bit for bit");
        Assertions.Check(ExpressionData.Label("BrowUpL") == "Brow up (L)" && ExpressionData.Label("BrowUpL", false) == "Brow up" &&
                         ExpressionData.Label("UpperLipOpen") == "Upper lip open", "labels in Ktisis's words");
    }

    static bool Same(ExpressionSet a, ExpressionSet b) =>
        a.RaceSexId == b.RaceSexId && a.Expressions.Zip(b.Expressions).All(pair =>
            pair.First.Id == pair.Second.Id && pair.First.Priority == pair.Second.Priority && pair.First.Pair == pair.Second.Pair &&
            pair.First.Bones.SequenceEqual(pair.Second.Bones) &&
            pair.First.Faces.Length == pair.Second.Faces.Length &&
            pair.First.Faces.Zip(pair.Second.Faces).All(face => face.First.Face == face.Second.Face && face.First.Bones.SequenceEqual(face.Second.Bones)));

    static void CorruptDataRefused()
    {
        var good = ExpressionData.Write([.. Data.Values]);
        static byte[] Body(byte[] file)
        {
            using var inflate = new DeflateStream(new MemoryStream(file, 5, file.Length - 5), CompressionMode.Decompress);
            using var copy = new MemoryStream();
            inflate.CopyTo(copy);
            return copy.ToArray();
        }
        static byte[] Pack(byte[] body)
        {
            using var file = new MemoryStream();
            file.Write("IPEX"u8);
            file.WriteByte(ExpressionData.Version);
            using (var deflate = new DeflateStream(file, CompressionLevel.Fastest, true))
                deflate.Write(body);
            return file.ToArray();
        }
        static bool Refused(byte[] file)
        {
            try
            {
                ExpressionData.Read(new MemoryStream(file));
                return false;
            }
            catch (InvalidDataException)
            {
                return true;
            }
        }
        var body = Body(good);
        Assertions.Check(!Refused(Pack(body)), "the body packed again reads");
        Assertions.Check(Refused([.. "IPEZ"u8, .. good[4..]]), "another magic is refused");
        Assertions.Check(Refused([.. good[..4], 2, .. good[5..]]), "another version is refused");
        Assertions.Check(Refused(good[..^40]), "a file cut short is refused");
        Assertions.Check(Refused([.. good[..5], .. Enumerable.Repeat((byte)0xFF, 64)]), "a stream that doesn't unpack is refused");
        Assertions.Check(Refused(Pack([.. body, 0])), "a byte left over is refused");
        Assertions.Check(Refused(Pack(body[..^7])), "a body that ends too soon is refused");

        var nan = (byte[])body.Clone();
        var at = nan.AsSpan().IndexOf(BitConverter.GetBytes(4.4558197E-05f));
        Assertions.Check(at > 0, "the pinned brow number is in the body");
        BitConverter.GetBytes(float.NaN).CopyTo(nan, at);
        Assertions.Check(Refused(Pack(nan)), "a number that isn't finite is refused");

        // BrowUpL's head: its name, then its priority and its pair (BrowUpR, 1); pairing it with itself is refused.
        var pair = (byte[])body.Clone();
        byte[] head = [7, .. "BrowUpL"u8];
        var name = pair.AsSpan().IndexOf(head);
        Assertions.Check(name > 0 && pair[name + 9] == 1, "BrowUpL's pair is found");
        pair[name + 9] = 0;
        Assertions.Check(Refused(Pack(pair)), "a pair that doesn't pair back is refused");
        pair[name + 9] = 1;
        pair[name + 1] = (byte)'X';
        Assertions.Check(Refused(Pack(pair)), "a slider other than Ktisis's is refused");
    }

    // ---- Lip bite: the pair made from each race and sex's own Ktisis sliders ----

    static readonly string[] LowerLip = ["j_f_dlip_01", "j_f_dlip_02", "j_f_dmlip_01", "j_f_dmlip_02", "j_f_dslip"];
    static readonly string[] UpperLip = ["j_f_ulip_01", "j_f_ulip_02", "j_f_umlip_01", "j_f_umlip_02"];

    static MotionTransform? TargetOf(ExpressionSet set, string id, string bone) =>
        set.Expressions[Slider(id)].Bones.FirstOrDefault(entry => entry.Bone == bone) is { Bone: not null } found ? found.Target : null;

    /// <summary>How far a <c>_l</c> bone's move is from its <c>_r</c> twin's mirrored across the face (z flips, as in Ktisis's rows); 0 for a bone the row lacks.</summary>
    static float Asymmetry(ExpressionSet set, string id, string bone)
    {
        var left = TargetOf(set, id, bone + "_l")?.Position ?? Vector3.Zero;
        var right = TargetOf(set, id, bone + "_r")?.Position ?? Vector3.Zero;
        return Vector3.Distance(left, right with { Z = -right.Z });
    }

    static void LipBite()
    {
        foreach (var (race, set) in Data.OrderBy(pair => pair.Key))
        {
            var left = set.Expressions[Slider("LipBiteL")];
            var right = set.Expressions[Slider("LipBiteR")];
            Assertions.Check(left.Pair == "LipBiteR" && right.Pair == "LipBiteL" && left.Priority == 20 && right.Priority == 21 && left.Faces.IsEmpty && right.Faces.IsEmpty,
                $"{race}: Lip bite L and R pair up, priorities 20 and 21, one list of bones each");
            HashSet<string> Expected(string side) => [.. LowerLip.Concat(UpperLip).Select(bone => bone + side), "j_f_ago"];
            Assertions.Check(left.Bones.Select(bone => bone.Bone).ToHashSet().SetEquals(Expected("_l")) && right.Bones.Select(bone => bone.Bone).ToHashSet().SetEquals(Expected("_r")),
                $"{race}: each side moves its own five lower and four upper lip bones and j_f_ago ({string.Join(" ", left.Bones.Select(bone => bone.Bone))})");
            Assertions.Check(TargetOf(set, "LipBiteL", "j_f_ago") == TargetOf(set, "LipBiteR", "j_f_ago") &&
                             Vector3.Dot(TargetOf(set, "LipBiteL", "j_f_ago")!.Value.Position, TargetOf(set, "JawOpen", "j_f_ago")!.Value.Position) > 0,
                $"{race}: both sides open the jaw the same little way JawOpen does");

            // Positions are sums of the rows' scaled moves, so each side's mirror can be off by no more than its rows' own (z is across the face).
            var unmirrored = new List<string>();
            foreach (var bone in LowerLip.Concat(UpperLip))
            {
                var l = TargetOf(set, "LipBiteL", bone + "_l")!.Value.Position;
                var r = TargetOf(set, "LipBiteR", bone + "_r")!.Value.Position;
                var off = Vector3.Distance(l, r with { Z = -r.Z });
                var allowed = LowerLip.Contains(bone)
                    ? Asymmetry(set, "LowerLipOpen", bone) + Asymmetry(set, "LipPucker", bone)
                    : Asymmetry(set, "UpperLipOpen", bone);
                if (off > allowed + 1e-7f)
                    unmirrored.Add($"{bone} {off:E2} against {allowed:E2}");
            }
            Assertions.Check(unmirrored.Count == 0, $"{race}: Lip bite L mirrors R as closely as Ktisis's rows do ({string.Join(", ", unmirrored)})");

            // The lip goes up: j_f_dlip_01, the lower lip's main bone, against LowerLipOpen on y; the upper lip the way UpperLipOpen takes it.
            var wrong = new List<string>();
            foreach (var side in new[] { "_l", "_r" })
            {
                var bite = set.Expressions[Slider(side == "_l" ? "LipBiteL" : "LipBiteR")];
                var open = TargetOf(set, "LowerLipOpen", "j_f_dlip_01" + side)!.Value.Position.Y;
                var lift = TargetOf(set, bite.Id, "j_f_dlip_01" + side)!.Value.Position.Y;
                if (open == 0 || MathF.Sign(lift) != -MathF.Sign(open))
                    wrong.Add($"j_f_dlip_01{side} {lift:E2} against {open:E2}");
                foreach (var bone in UpperLip.Select(bone => bone + side))
                    if (Vector3.Dot(TargetOf(set, bite.Id, bone)!.Value.Position, TargetOf(set, "UpperLipOpen", bone)!.Value.Position) <= 0)
                        wrong.Add(bone);
            }
            Assertions.Check(wrong.Count == 0, $"{race}: the lower lip goes up against LowerLipOpen, the upper lip the way UpperLipOpen takes it ({string.Join(", ", wrong)})");
        }

        // On Miqo'te F every lower lip bone LowerLipOpen moves goes the other way on y.
        var miqo = Data[MiqoF];
        var lifts = new List<string>();
        var opposite = true;
        foreach (var side in new[] { "_l", "_r" })
            foreach (var bone in LowerLip.Select(bone => bone + side))
                if (TargetOf(miqo, "LowerLipOpen", bone) is { } open)
                {
                    var lift = TargetOf(miqo, side == "_l" ? "LipBiteL" : "LipBiteR", bone)!.Value.Position.Y;
                    opposite &= MathF.Sign(lift) == -MathF.Sign(open.Position.Y);
                    lifts.Add($"{bone} {lift:E2} against {open.Position.Y:E2}");
                }
        Assertions.Check(opposite && lifts.Count == 8, $"Miqo'te F: each of the 8 lower lip bones LowerLipOpen moves goes the other way on y ({string.Join(", ", lifts)})");

        // The file holds Ktisis's sliders only: a set written with or without the pair is the same file, and reading it makes the pair again.
        var full = ExpressionData.Write([.. Data.Values]);
        var filed = ExpressionData.Write([.. Data.Values.Select(set => set with { Expressions = [.. set.Expressions.Take(ExpressionData.FileIds.Length)] })]);
        Assertions.Check(full.SequenceEqual(filed), "Write leaves the lip bite pair out");
        var again = ExpressionData.Read(new MemoryStream(full));
        Assertions.Check(again.Values.All(set => set.Expressions.Length == ExpressionData.Ids.Length &&
                                                 set.Expressions[^2].Bones.SequenceEqual(Data[set.RaceSexId].Expressions[^2].Bones) &&
                                                 set.Expressions[^1].Bones.SequenceEqual(Data[set.RaceSexId].Expressions[^1].Bones)),
            "read again, every race and sex has 22 sliders and the same lip bite targets");
    }

    static void LipBiteRefused()
    {
        // A lip move at float's largest on both rows Lip bite undoes sums past it: the made target isn't finite, refused naming the bone.
        static ExpressionSet Moved(ExpressionSet set, string id, string bone, Vector3 position) => set with
        {
            Expressions = [.. set.Expressions.Select(entry => entry.Id != id ? entry : new ExpressionEntry(entry.Id, entry.Priority, entry.Pair,
                [.. entry.Bones.Select(found => found.Bone == bone ? found with { Target = found.Target with { Position = position } } : found)], entry.Faces))],
        };
        var huge = new Vector3(float.MaxValue, 0, 0);
        var broken = Moved(Moved(Data[MiqoF], "LowerLipOpen", "j_f_dlip_01_l", huge), "LipPucker", "j_f_dlip_01_l", huge);
        string? why = null;
        try
        {
            ExpressionData.Read(new MemoryStream(ExpressionData.Write([broken])));
        }
        catch (InvalidDataException e)
        {
            why = e.Message;
        }
        Assertions.Check(why != null && why.Contains("LipBiteL", StringComparison.Ordinal) && why.Contains("j_f_dlip_01_l", StringComparison.Ordinal),
            $"a lip bite target that isn't finite is refused, naming the slider and bone ({why})");
    }

    // ---- The blend ----

    static void BlendMatchesKtisis()
    {
        BlendMatchesKtisis(FacePartial());
        // Every bone under the one before: a slider's bones carry one another all the way down.
        BlendMatchesKtisis(FacePartial(chain: true));
    }

    static void BlendMatchesKtisis(PartialSkeleton face)
    {
        var basePose = BasePose(face);
        var set = Data[MiqoF];
        foreach (var id in new[] { "BrowUpL", "BlinkL", "JawOpen", "SmileR", "LipBiteL" })
        {
            var ktisis = new Ktisis(face, set, ProbeFace);
            var model = (MotionTransform[])basePose.Clone();
            var ours = basePose;
            var weight = 0f;
            foreach (var next in new[] { 0.5f, 1f, 0f })
            {
                ktisis.ApplyBlend(model, id, next);
                ours = Blend(face, ours, set, ProbeFace, Weights((id, weight)), Weights((id, next)));
                weight = next;
                Assertions.Check(Near(ours, model), $"{id} at {next}: the pose is Ktisis's (first bone off: {PoseFixture.FirstDifference(ours, model)})");
            }
            Assertions.Check(Near(ours, basePose), $"{id} back at 0 leaves no residue");
            Assertions.Check(PoseFixture.FirstDifference(Blend(face, basePose, set, ProbeFace, Weights((id, 0)), Weights((id, 1))), basePose) >= 0,
                $"{id} at 1 moves the face");
        }
        var mixed = Weights(("BrowUpL", 0.5f), ("SmileL", 0.7f), ("JawOpen", 1), ("BlinkR", 0.3f));
        var both = new Ktisis(face, set, ProbeFace);
        var oracle = (MotionTransform[])basePose.Clone();
        foreach (var id in ExpressionData.Ids.Where(id => mixed[Slider(id)] != 0))
            both.ApplyBlend(oracle, id, mixed[Slider(id)]);
        Assertions.Check(Near(Blend(face, basePose, set, ProbeFace, new float[mixed.Length], mixed), oracle),
            "several sliders at once go in the data's order, as Ktisis's would one after the other");
        Assertions.Check(ReferenceEquals(Blend(face, basePose, set, ProbeFace, mixed, mixed), basePose), "the same weights hand the pose back untouched");
        var blinkBones = set.Expressions[Slider("BlinkL")].For(ProbeFace).Select(bone => face.IndexOf(bone.Bone)).ToHashSet();
        var locked = Blend(face, basePose, set, ProbeFace, Weights(), Weights(("BlinkL", 1)), blinkBones.Contains);
        Assertions.Check(Near(locked, basePose), "Blink's bones locked: the slider moves none of them");
    }

    static void DragsThroughTheGesture()
    {
        var rig = new Rig();
        var ktisis = new Ktisis(rig.Face, rig.Set, ProbeFace);
        var model = (MotionTransform[])rig.Base.Clone();
        Assertions.Check(rig.Drag(Weights(("BrowUpL", 1), ("BrowUpR", 1))), "a linked drag leaves one step");
        ktisis.ApplyBlend(model, "BrowUpL", 1);
        ktisis.ApplyBlend(model, "BrowUpR", 1);
        Assertions.Check(Near(rig.Frame(), model), "the writer shows Ktisis's pose");
        Assertions.Check(rig.Now[Slider("BrowUpL")] == 1 && rig.Now[Slider("BrowUpR")] == 1 && rig.History.UndoCount(rig.Index) == 1, "the weights are kept, one undo step");
        Assertions.Check(rig.Drag(Weights(("BrowUpL", 1), ("BrowUpR", 1), ("JawOpen", 0.4f))), "another slider joins");
        ktisis.ApplyBlend(model, "JawOpen", 0.4f);
        Assertions.Check(Near(rig.Frame(), model), "the jaw adds on");
        Assertions.Check(rig.Drag(Weights()), "every slider back to 0");
        Assertions.Check(Near(rig.Frame(), rig.Base) && rig.Weights.Get(rig.Index) == null, "back at 0 the face is as it was, no weights kept");
        Assertions.Check(!rig.Drag(Weights()), "a drag that changes nothing leaves no step");
        var other = new Rig(face: 3);
        other.Drag(Weights(("BlinkL", 1)));
        Assertions.Check(other.Weights.For(other.Index, MiqoF, ProbeFace).All(weight => weight == 0) && other.Weights.For(other.Index, MiqoF, 3)[Slider("BlinkL")] == 1,
            "weights made on one face read 0 on another");
    }

    static void GizmoEditKept()
    {
        var rig = new Rig();
        var bones = rig.Set.Expressions[Slider("BrowUpL")].Bones.Select(bone => rig.Face.IndexOf(bone.Bone)).ToHashSet();
        // A bone of the slider with nothing below it and a parent the slider doesn't move, so the gizmo's turn is the bone's alone.
        var leaf = bones.First(b => !Enumerable.Range(0, rig.Face.Bones.Length).Any(c => rig.Face.Bones[c].ParentIndex == b) &&
                                    !bones.Contains(rig.Face.Bones[b].ParentIndex));
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f);
        rig.Drag(Weights(("BrowUpL", 1)));
        Assertions.Check(rig.Gestures.Begin(FaceKey) && rig.Gestures.Update(pose =>
        {
            pose[leaf] = pose[leaf] with { Rotation = turn * pose[leaf].Rotation };
            return pose;
        }) && rig.Gestures.End(), "a gizmo turn on one of the slider's bones");
        rig.Frame();
        Assertions.Check(rig.Drag(Weights()), "the slider back to 0");
        var final = rig.Frame();
        var ktisis = new Ktisis(rig.Face, rig.Set, ProbeFace);
        var model = (MotionTransform[])rig.Base.Clone();
        ktisis.ApplyBlend(model, "BrowUpL", 1);
        model[leaf] = model[leaf] with { Rotation = turn * model[leaf].Rotation };
        ktisis.ApplyBlend(model, "BrowUpL", 0);
        Assertions.Check(Near(final, model), "the slider took off its own delta only, as Ktisis's does");
        Assertions.Check(PoseFixture.Near(final[leaf].Rotation, turn * rig.Base[leaf].Rotation, 1e-5f) && PoseFixture.Near(final[leaf].Position, rig.Base[leaf].Position),
            "the gizmo's turn stays on the bone");
        Assertions.Check(PoseFixture.FirstDifference(final, rig.Base, leaf) < 0, "every other bone is back as it was");
    }

    static void WeightsInUndoAndRedo()
    {
        var rig = new Rig();
        rig.Drag(Weights(("SmileL", 0.6f)));
        var first = rig.Frame();
        rig.Drag(Weights(("SmileL", 1)));
        var second = rig.Frame();
        Assertions.Check(rig.Gestures.Undo(rig.Index) && rig.Now[Slider("SmileL")] == 0.6f && Near(rig.Frame(), first), "undo puts the slider and the face back to 0.6");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && rig.Weights.Get(rig.Index) == null && Near(rig.Frame(), rig.Base), "undo again: 0 and the face as it was");
        Assertions.Check(rig.Gestures.Redo(rig.Index) && rig.Now[Slider("SmileL")] == 0.6f && Near(rig.Frame(), first), "redo: 0.6");
        Assertions.Check(rig.Gestures.Redo(rig.Index) && rig.Now[Slider("SmileL")] == 1 && Near(rig.Frame(), second), "redo: 1");
        rig.Gestures.Undo(rig.Index);
        rig.Frame();
        rig.Drag(Weights());
        Assertions.Check(Near(rig.Frame(), rig.Base), "after an undo the slider takes off the delta the undone-to weight left: no residue");
        Assertions.Check(rig.Gestures.Begin(FaceKey) && ExpressionSliders.Send(rig.Gestures, rig.Weights, FaceKey, rig.Set, ProbeFace, Move(("GrinR", 1))) &&
                         rig.Gestures.Cancel() && rig.Weights.Get(rig.Index) == null && Near(rig.Frame(), rig.Base), "a cancelled drag puts the weights back with the edits");
    }

    // ---- Set to 0 (row 89) ----

    static readonly ImmutableArray<BoneCategory> Categories = BoneCategories.Load();

    static void ImportsZero()
    {
        var rig = new Rig();
        var bodyModel = PoseFixture.Model(PoseFixture.Locals(5));
        var faceBones = new[] { (ExpressionSliders.DawntrailFace, bodyModel[PoseFixture.Head]), ("j_f_mayu_l", bodyModel[PoseFixture.Head]) };
        var file = new PoseFile("Test", PoseFixture.Names.Select((name, b) => (name, bodyModel[b])).Concat(faceBones)
            .ToImmutableDictionary(bone => bone.Item1, bone => bone.Item2, StringComparer.Ordinal));
        bool Zeroes(ImportMode mode, Skeleton skeleton) =>
            ExpressionSliders.ImportWrites(ImportChoice.Plan(file, new ImportOptions { Mode = mode }, skeleton, [], Categories), skeleton).Count > 0;
        Assertions.Check(Zeroes(ImportMode.All, rig.Skeleton) && Zeroes(ImportMode.Face, rig.Skeleton), "a full import and a face import take the face: weights to 0");
        Assertions.Check(!Zeroes(ImportMode.Body, rig.Skeleton), "a body import leaves the weights");
        var old = SkeletonOf(PoseFixture.Partial(), FacePartial(dawntrail: false));
        Assertions.Check(!Zeroes(ImportMode.All, old), "on a face without j_f_face (the face guard's case) there are no sliders to zero");

        // The import's group: the face's edits and the zeroing in one step, undone together.
        rig.Drag(Weights(("FrownL", 0.8f)));
        var weights = rig.Weights.Get(rig.Index);
        Assertions.Check(rig.Gestures.BeginGroup([FaceKey]) && rig.Gestures.Update(FaceKey, pose => pose) && rig.Gestures.ZeroExpressions(rig.Index) &&
                         rig.Gestures.EndGroup() && rig.History.UndoCount(rig.Index) == 2 && rig.Weights.Get(rig.Index) == null,
            "a group that only zeroes the weights still leaves its step");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && rig.Weights.Get(rig.Index) == weights, "undo brings the weights back");
        rig.Frame();
        Assertions.Check(rig.Gestures.BeginGroup([FaceKey]) && rig.Gestures.ZeroExpressions(rig.Index) && rig.Gestures.CancelGroup() &&
                         rig.Weights.Get(rig.Index) == weights, "a cancelled preview puts the weights back");
    }

    static void ResetsZero()
    {
        var rig = new Rig();
        rig.Drag(Weights(("CheekRaiseL", 1)));
        var weights = rig.Weights.Get(rig.Index);
        Assertions.Check(rig.Gestures.Clear(rig.Index, PoseTargets.OnePartial(FaceKey), FaceKey.Partial) > 0 && rig.Weights.Get(rig.Index) == null &&
                         rig.History.UndoCount(rig.Index) == 2, "the face reset drops the face's edits and the weights in one step");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && rig.Weights.Get(rig.Index) == weights, "its undo brings both back");
        Assertions.Check(rig.Gestures.Clear(rig.Index, PoseTargets.OnePartial(PoseFixture.Key), FaceKey.Partial) == 0 && rig.Weights.Get(rig.Index) == weights &&
                         rig.History.UndoCount(rig.Index) == 1, "the body's reset leaves the weights");
        Assertions.Check(rig.Gestures.ResetActor(rig.Index) && rig.Weights.Get(rig.Index) == null, "the IPC's reset zeroes them");
        rig.Gestures.Undo(rig.Index);
        Assertions.Check(rig.Weights.Get(rig.Index) == weights && rig.Gestures.Replace(rig.Index, []) && rig.Weights.Get(rig.Index) == null,
            "the stash's replace zeroes them");
        rig.Gestures.Undo(rig.Index);
        Assertions.Check(rig.Gestures.ClearAll() > 0 && rig.Weights.Get(rig.Index) == null, "clear all zeroes them");
        Assertions.Check(ExpressionSliders.ReferenceZeroes(FaceKey, rig.Skeleton) && !ExpressionSliders.ReferenceZeroes(PoseFixture.Key, rig.Skeleton) &&
                         !ExpressionSliders.ReferenceZeroes(FaceKey with { Slot = SkeletonSlot.MainHand }, rig.Skeleton),
            "reset to reference zeroes them on the body's face partial only");
    }

    // ---- Weights per bone: a change on some of a slider's bones ----

    static bool NearLocals(MotionTransform[] a, MotionTransform[] b) => PoseFixture.FirstDifference(a, b) < 0;

    static void LockedBoneKeepsItsWeight()
    {
        var rig = new Rig();
        const string lid = "j_f_mabup_01_l";
        var blink = Slider("BlinkL");
        var bones = rig.Set.Expressions[blink].For(ProbeFace).Select(bone => bone.Bone).ToArray();
        Assertions.Check(bones.Contains(lid) && bones.Length > 1, "Blink L moves the upper lid and other bones");
        var lidIndex = rig.Face.IndexOf(lid);
        var rest = rig.Locals();
        rig.Locks.Set(rig.Key(lid), true);
        Assertions.Check(rig.Drag(Move(("BlinkL", 1))), "Blink L to 1 with the lid locked");
        var blinked = rig.Frame();
        var held = rig.Weights.Get(rig.Index)!;
        Assertions.Check(PoseFixture.Near(rig.Locals()[lidIndex], rest[lidIndex]) && rig.Now[blink] == 1 && held.At(blink, lid) == 0 &&
                         bones.Where(bone => bone != lid).All(bone => held.At(blink, bone) == 1),
            "the locked lid stays and holds 0; the slider and its other bones are at 1");
        rig.Locks.Set(rig.Key(lid), false);
        Assertions.Check(rig.Drag(Move(("BlinkL", 0))), "unlocked, Blink L back to 0");
        Assertions.Check(Near(rig.Frame(), rig.Base) && rig.Weights.Get(rig.Index) == null, "the lid ends at rest, not opened past it; no weights left");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && Near(rig.Frame(), blinked) && ExpressionWeights.Same(rig.Weights.Get(rig.Index), held),
            "undo: blinked, the lid holding 0");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && Near(rig.Frame(), rig.Base) && rig.Weights.Get(rig.Index) == null, "undo again: as it was");
        Assertions.Check(rig.Gestures.Redo(rig.Index) && Near(rig.Frame(), blinked) && ExpressionWeights.Same(rig.Weights.Get(rig.Index), held),
            "redo: the lid's 0 comes back with the blink");
        Assertions.Check(rig.Gestures.Redo(rig.Index) && Near(rig.Frame(), rig.Base) && rig.Weights.Get(rig.Index) == null, "redo again: at rest");
        rig.Gestures.Undo(rig.Index);
        rig.Frame();
        Assertions.Check(rig.Drag(Move(("BlinkL", 1))) && Near(rig.Frame(), Blend(rig.Face, rig.Base, rig.Set, ProbeFace, Weights(), Weights(("BlinkL", 1)))) &&
                         rig.Weights.Get(rig.Index) is { Bones.IsEmpty: true }, "unlocked and taken to 1 again: the lid catches up, the whole blink on once");

        // A bone apart keeps its own weight through moves it takes no part in, and a reset of it changes that weight alone.
        var part = new Rig();
        part.Drag(Move(("BlinkL", 0.5f)));
        part.Locks.Set(part.Key(lid), true);
        part.Drag(Move(("BlinkL", 1)));
        Assertions.Check(part.Weights.Get(part.Index)!.At(blink, lid) == 0.5f, "locked at 0.5, the lid holds 0.5 under a slider at 1");
        part.Drag(Move(("BlinkL", 0.8f)));
        Assertions.Check(part.Weights.Get(part.Index)!.At(blink, lid) == 0.5f && part.Now[blink] == 0.8f, "moved again, still locked: the lid keeps 0.5, not its slider's 1");
        part.Locks.Set(part.Key(lid), false);
        part.Drag(Move(("JawOpen", 1)));
        Assertions.Check(part.Weights.Get(part.Index)!.At(blink, lid) == 0.5f && part.Now[blink] == 0.8f, "another slider's move leaves the lid's 0.5 as it is");
        part.Gestures.Clear(part.Index, part.Locks.Except(key => key == part.Key(lid)), FaceKey.Partial);
        Assertions.Check(part.Weights.Get(part.Index) is { } lidReset && lidReset.At(blink, lid) == 0 && lidReset.Bones.Count == 1 && part.Now[blink] == 0.8f,
            "Reset bones on the lid: it holds 0 now, the slider keeps 0.8");
        Assertions.Check(part.Drag(Move(("BlinkL", 0))) && part.Drag(Move(("JawOpen", 0))) && Near(part.Frame(), part.Base) && part.Weights.Get(part.Index) == null,
            "both sliders to 0: the face as it was");

        // Every bone of the slider locked: the slider still shows where it was taken, and its bones keep 0.
        var all = new Rig();
        foreach (var bone in bones)
            all.Locks.Set(all.Key(bone), true);
        Assertions.Check(all.Drag(Move(("BlinkL", 1))) && all.Now[blink] == 1 && bones.All(bone => all.Weights.Get(all.Index)!.At(blink, bone) == 0),
            "every bone locked: the slider shows 1, its bones hold 0");
        Assertions.Check(Near(all.Frame(), all.Base), "every bone locked: the face doesn't move");
        Assertions.Check(all.Gestures.Clear(all.Index, PoseTargets.OnePartial(PoseFixture.Key), FaceKey.Partial) == 0 && all.History.UndoCount(all.Index) == 1 &&
                         all.Now[blink] == 1, "a reset that reaches none of its bones leaves the slider where it shows, and no step");
    }

    static void ResetsOnSomeBones()
    {
        var rig = new Rig();
        var smile = Slider("SmileL");
        var bones = rig.Set.Expressions[smile].For(ProbeFace).Select(bone => bone.Bone).ToArray();
        // The lower lip's bones: Smile L moves both lips.
        var lips = bones.Where(bone => bone.StartsWith("j_f_d", StringComparison.Ordinal)).ToHashSet();
        Assertions.Check(lips.Count > 1 && lips.Count < bones.Length, $"Smile L moves {lips.Count} lower lip bones and others");
        var lipKeys = lips.Select(rig.Key).ToHashSet();
        rig.Drag(Move(("SmileL", 1)));
        var smiled = rig.Frame();
        var uniform = rig.Weights.Get(rig.Index);
        // The editor's Reset bones: the selected bones' keys, the locked ones left out, the face partial given.
        Assertions.Check(rig.Gestures.Clear(rig.Index, rig.Locks.Except(lipKeys.Contains), FaceKey.Partial) > 0 && rig.History.UndoCount(rig.Index) == 2,
            "Reset bones on the lips: one step");
        var reset = rig.Weights.Get(rig.Index)!;
        var afterReset = rig.Frame();
        Assertions.Check(rig.Now[smile] == 1 && lips.All(lip => reset.At(smile, lip) == 0) && bones.Except(lips).All(bone => reset.At(smile, bone) == 1),
            "the reset lips hold 0; the slider and its other bones stay at 1");
        Assertions.Check(rig.Drag(Move(("SmileL", 0))) && Near(rig.Frame(), rig.Base) && rig.Weights.Get(rig.Index) == null,
            "Smile L to 0: the lips aren't pushed past rest, the face is as it was");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && Near(rig.Frame(), afterReset) && ExpressionWeights.Same(rig.Weights.Get(rig.Index), reset),
            "undo the drag: the lips at rest, holding 0");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && Near(rig.Frame(), smiled) && rig.Weights.Get(rig.Index) == uniform, "undo the reset: the whole smile, every bone at 1");
        Assertions.Check(rig.Gestures.Redo(rig.Index) && Near(rig.Frame(), afterReset) && ExpressionWeights.Same(rig.Weights.Get(rig.Index), reset), "redo the reset");
        Assertions.Check(rig.Drag(Move(("SmileL", 1))) && Near(rig.Frame(), smiled) && rig.Weights.Get(rig.Index) is { Bones.IsEmpty: true },
            "Smile L taken to 1 again: the lips catch up, the smile on once and not twice");

        // A locked lip keeps its edit and its weight through the reset.
        var locked = new Rig();
        locked.Drag(Move(("SmileL", 1)));
        var kept = lips.Order(StringComparer.Ordinal).First();
        locked.Locks.Set(locked.Key(kept), true);
        locked.Gestures.Clear(locked.Index, locked.Locks.Except(lipKeys.Contains), FaceKey.Partial);
        var keptWeights = locked.Weights.Get(locked.Index)!;
        Assertions.Check(keptWeights.At(smile, kept) == 1 && lips.Where(lip => lip != kept).All(lip => keptWeights.At(smile, lip) == 0), "a locked lip keeps its 1");
        locked.Locks.Set(locked.Key(kept), false);
        Assertions.Check(locked.Drag(Move(("SmileL", 0))) && Near(locked.Frame(), locked.Base), "unlocked, Smile L to 0: the face as it was");

        // The face reset with one bone locked: the slider keeps its value; Reset all with nothing locked: the slider at 0 (row 89).
        var face = new Rig();
        face.Drag(Move(("SmileL", 1), ("JawOpen", 0.5f)));
        var both = face.Weights.Get(face.Index);
        var hold = bones.Except(lips).Except(face.Set.Expressions[Slider("JawOpen")].Bones.Select(bone => bone.Bone)).Order(StringComparer.Ordinal).First();
        face.Locks.Set(face.Key(hold), true);
        face.Gestures.Clear(face.Index, face.Locks.Except(PoseTargets.OnePartial(FaceKey)), FaceKey.Partial);
        var partly = face.Weights.Get(face.Index)!;
        Assertions.Check(face.Now[smile] == 1 && partly.At(smile, hold) == 1 && bones.Where(bone => bone != hold).All(bone => partly.At(smile, bone) == 0) &&
                         face.Now[Slider("JawOpen")] == 0, "the face reset: Smile L keeps 1 on its locked bone and shows 1; the jaw, all of it reset, shows 0");
        var faceReset = face.Frame();
        Assertions.Check(face.Gestures.Undo(face.Index) && face.Weights.Get(face.Index) == both && face.Now[smile] == 1 && face.Now[Slider("JawOpen")] == 0.5f &&
                         face.Gestures.Redo(face.Index) && ExpressionWeights.Same(face.Weights.Get(face.Index), partly) && Near(face.Frame(), faceReset),
            "the face reset's undo brings every weight back, its redo the held bone's alone");
        Assertions.Check(face.Gestures.Clear(face.Index, face.Locks.Except(PoseTargets.WholeActor), FaceKey.Partial) == 0 && face.History.UndoCount(face.Index) == 2,
            "Reset all with the bone still locked drops nothing more and leaves no step");
        face.Locks.Set(face.Key(hold), false);
        Assertions.Check(face.Gestures.Clear(face.Index, face.Locks.Except(PoseTargets.WholeActor), FaceKey.Partial) > 0 && face.Weights.Get(face.Index) == null &&
                         Near(face.Frame(), face.Base), "Reset all unlocked: no weights, the face at rest");
        Assertions.Check(face.Gestures.Undo(face.Index) && ExpressionWeights.Same(face.Weights.Get(face.Index), partly) && Near(face.Frame(), faceReset),
            "its undo brings the held bone's weight back");
        Assertions.Check(face.Gestures.Redo(face.Index) && face.Weights.Get(face.Index) == null && Near(face.Frame(), face.Base), "its redo takes it again");
    }

    /// <summary>The editor's reset to the reference pose on the face's <paramref name="names"/>: their expression off, then at rest, their weights to 0, one step.</summary>
    static bool ResetToReference(Rig rig, params string[] names)
    {
        if (!rig.Gestures.Begin(FaceKey))
            return false;
        var active = rig.Gestures.Active!;
        var locked = rig.Locked(active.Partial);
        var bones = names.Select(active.Partial.IndexOf).Where(bone => bone >= 0 && !locked(bone)).ToArray();
        var weights = active.WeightsStart;
        var sent = rig.Gestures.Update(pose =>
        {
            MotionTransform[]? target = ExpressionSliders.TakeOff(active.Partial, pose, rig.Set, rig.FaceByte, weights, bones.Contains);
            foreach (var bone in bones)
                if (target != null)
                    target = PoseTargets.AtRest(active.Partial, target, bone);
            return target;
        });
        if (!sent)
        {
            rig.Gestures.Cancel();
            return false;
        }
        var replaced = bones.Select(bone => active.Partial.Bones[bone].Name).ToHashSet(StringComparer.Ordinal);
        rig.Gestures.ExpressionsReplaced(rig.Index, replaced.Contains);
        rig.Gestures.End();
        rig.Frame();
        return true;
    }

    static void ResetToReferenceOnSomeBones()
    {
        // Smile 1, a face bone the smile doesn't move to reference (the jaw's), Smile taken to 1 again: the smile's weights untouched, on once.
        var rig = new Rig();
        var smile = Slider("SmileL");
        Assertions.Check(rig.Set.Expressions[smile].For(ProbeFace).All(bone => bone.Bone != "j_f_ago"), "Smile L doesn't move j_f_ago");
        rig.Drag(Move(("SmileL", 1)));
        var smiled = rig.Frame();
        var uniform = rig.Weights.Get(rig.Index);
        Assertions.Check(ResetToReference(rig, "j_f_ago") && rig.Weights.Get(rig.Index) == uniform, "j_f_ago to reference: the smile's weights stay as they were");
        Assertions.Check(!rig.Drag(Move(("SmileL", 1))) && Near(rig.Frame(), smiled), "Smile L taken to 1 again: nothing to add, no step, the smile once and not twice");
        // A bone of the smile to reference (a scaled one): it holds 0; taken to 1 again it catches up; to 0 the face is as it was.
        const string lip = "j_f_dlip_02_l";
        Assertions.Check(rig.Set.Expressions[smile].For(ProbeFace).Single(bone => bone.Bone == lip).Target.Scale != Vector3.One, "Smile L scales j_f_dlip_02_l");
        Assertions.Check(ResetToReference(rig, lip) && rig.Weights.Get(rig.Index)!.At(smile, lip) == 0 && rig.Now[smile] == 1,
            "j_f_dlip_02_l to reference: it holds 0, the slider keeps 1");
        Assertions.Check(rig.Drag(Move(("SmileL", 1))) && Near(rig.Frame(), smiled), "Smile L taken to 1 again: the lip catches up, the smile once and not twice");
        rig.Gestures.Undo(rig.Index);
        rig.Frame();
        Assertions.Check(rig.Drag(Move(("SmileL", 0))) && Near(rig.Frame(), rig.Base), "Smile L to 0 instead: the face as it was");

        // A bone whose expression scales it: the reset keeps a bone's scale, so the expression comes off first.
        var brow = new Rig();
        var browUp = Slider("BrowUpL");
        var mayu = brow.Face.IndexOf("j_f_mayu_l");
        Assertions.Check(brow.Set.Expressions[browUp].Bones.Single(bone => bone.Bone == "j_f_mayu_l").Target.Scale != Vector3.One, "Brow up scales j_f_mayu_l");
        var restLocals = brow.Locals();
        brow.Drag(Move(("BrowUpL", 1)));
        var browed = brow.Frame();
        var weights = brow.Weights.Get(brow.Index);
        Assertions.Check(ResetToReference(brow, "j_f_mayu_l") && PoseFixture.Near(brow.Locals()[mayu], restLocals[mayu]), "j_f_mayu_l at reference, its scale included");
        var reset = brow.Weights.Get(brow.Index)!;
        var afterReset = brow.Frame();
        Assertions.Check(reset.At(browUp, "j_f_mayu_l") == 0 && brow.Now[browUp] == 1, "it holds 0, the slider 1");
        Assertions.Check(brow.Drag(Move(("BrowUpL", 0))) && Near(brow.Frame(), brow.Base), "Brow up to 0: the face as it was, no scale left on the brow");
        Assertions.Check(brow.Gestures.Undo(brow.Index) && brow.Gestures.Undo(brow.Index) && Near(brow.Frame(), browed) && brow.Weights.Get(brow.Index) == weights,
            "undo twice: the brow up whole, every bone at 1");
        Assertions.Check(brow.Gestures.Redo(brow.Index) && Near(brow.Frame(), afterReset) && ExpressionWeights.Same(brow.Weights.Get(brow.Index), reset), "redo the reset");
        Assertions.Check(brow.Drag(Move(("BrowUpL", 1))) && Near(brow.Frame(), browed), "Brow up taken to 1 again: on once, its scale once");

        // Every bone of a slider reset: the slider shows 0 (row 89).
        var all = new Rig();
        all.Drag(Move(("JawOpen", 1)));
        Assertions.Check(ResetToReference(all, [.. all.Set.Expressions[Slider("JawOpen")].Bones.Select(bone => bone.Bone)]) && all.Weights.Get(all.Index) == null &&
                         Near(all.Frame(), all.Base), "every bone of the jaw to reference: the slider at 0, the face at rest");
    }

    static void SelectedImportOnSomeBones()
    {
        var rig = new Rig();
        var bodyModel = PoseFixture.Model(PoseFixture.Locals(5));
        var at = new MotionTransform(bodyModel[PoseFixture.Head].Position + new Vector3(0.01f, 0.02f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f), Vector3.One);
        var faceBones = new[] { (ExpressionSliders.DawntrailFace, bodyModel[PoseFixture.Head]), ("j_f_mayu_l", at), ("j_f_mayu_r", at) };
        var file = new PoseFile("Test", PoseFixture.Names.Select((name, b) => (name, bodyModel[b])).Concat(faceBones)
            .ToImmutableDictionary(bone => bone.Item1, bone => bone.Item2, StringComparer.Ordinal));
        ImportPlan Plan(ImportOptions options, params string[] selection) => ImportChoice.Plan(file, options, rig.Skeleton, selection, Categories);
        var selected = Plan(new ImportOptions { SelectedBones = true, Scale = true }, "j_f_mayu_l");
        Assertions.Check(ExpressionSliders.ImportWrites(selected, rig.Skeleton).SetEquals(["j_f_mayu_l"]), "a selected-bones import writes the selected face bone only");
        Assertions.Check(ExpressionSliders.ImportWrites(Plan(new ImportOptions()), rig.Skeleton).IsSupersetOf(["j_f_mayu_l", "j_f_mayu_r"]),
            "a full import writes every face bone of the file");
        Assertions.Check(ExpressionSliders.ImportWrites(Plan(new ImportOptions { Rotation = false, Position = false }), rig.Skeleton).Count == 0,
            "an import taking no component writes none");

        var browUp = Slider("BrowUpL");
        var mayu = rig.Face.IndexOf("j_f_mayu_l");
        var rest = rig.Locals();
        rig.Drag(Move(("BrowUpL", 1)));
        var browed = rig.Frame();
        var weights = rig.Weights.Get(rig.Index);
        // The preview's Apply: the group's targets, then the bones the import writes to 0, in the same step.
        Assertions.Check(rig.Gestures.BeginGroup([FaceKey]) && rig.Gestures.Update(FaceKey, pose => ImportChoice.Target(selected, rig.Gestures.Group!.Members[0].Partial, pose)) &&
                         rig.Gestures.ExpressionsReplaced(rig.Index, ExpressionSliders.ImportWrites(selected, rig.Skeleton).Contains) && rig.Gestures.EndGroup(),
            "the selected-bones import: one step");
        var imported = rig.Locals();
        var importedFrame = rig.Frame();
        var after = rig.Weights.Get(rig.Index)!;
        Assertions.Check(!PoseFixture.Near(imported[mayu], rest[mayu]) && after.At(browUp, "j_f_mayu_l") == 0 && rig.Now[browUp] == 1 &&
                         rig.Set.Expressions[browUp].Bones.Where(bone => bone.Bone != "j_f_mayu_l").All(bone => after.At(browUp, bone.Bone) == 1),
            "the imported brow holds 0; the slider and its other bones keep 1");
        Assertions.Check(rig.Drag(Move(("BrowUpL", 0))), "Brow up to 0");
        var final = rig.Locals();
        Assertions.Check(PoseFixture.Near(final[mayu], imported[mayu]) && PoseFixture.FirstDifference(final, rest, mayu) < 0,
            "the imported bone keeps the file's pose; every other bone is back at rest");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && Near(rig.Frame(), importedFrame) && rig.Gestures.Undo(rig.Index) && Near(rig.Frame(), browed) &&
                         rig.Weights.Get(rig.Index) == weights, "undo twice: the brow up whole before the import");
        Assertions.Check(rig.Gestures.Redo(rig.Index) && Near(rig.Frame(), importedFrame) && ExpressionWeights.Same(rig.Weights.Get(rig.Index), after), "redo the import");

        // The review's case: a selected-bones import of body bones only writes no face bone and leaves the weights.
        var body = Plan(new ImportOptions { SelectedBones = true }, PoseFixture.Names[PoseFixture.Hand]);
        Assertions.Check(body.Takes(FaceKey.Partial) && ExpressionSliders.ImportWrites(body, rig.Skeleton).Count == 0, "a body bone selected: the import writes no face bone");
        var before = rig.Weights.Get(rig.Index);
        Assertions.Check(rig.Gestures.BeginGroup([FaceKey]) && rig.Gestures.Update(FaceKey, pose => ImportChoice.Target(body, rig.Gestures.Group!.Members[0].Partial, pose)) &&
                         !rig.Gestures.ExpressionsReplaced(rig.Index, ExpressionSliders.ImportWrites(body, rig.Skeleton).Contains) && rig.Gestures.CancelGroup() &&
                         rig.Weights.Get(rig.Index) == before, "through the group the weights stay as they were");
    }

    static void PreviewWeightsFollowEachSend()
    {
        var rig = new Rig();
        var bodyModel = PoseFixture.Model(PoseFixture.Locals(5));
        var at = new MotionTransform(bodyModel[PoseFixture.Head].Position + new Vector3(0.01f, 0.02f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f), Vector3.One);
        var file = new PoseFile("Test", PoseFixture.Names.Select((name, b) => (name, bodyModel[b]))
            .Concat([(ExpressionSliders.DawntrailFace, bodyModel[PoseFixture.Head]), ("j_f_mayu_l", at), ("j_f_mayu_r", at)])
            .ToImmutableDictionary(bone => bone.Item1, bone => bone.Item2, StringComparer.Ordinal));
        ImportPlan Plan(ImportOptions options, params string[] selection) => ImportChoice.Plan(file, options, rig.Skeleton, selection, Categories);
        var brow = Plan(new ImportOptions { SelectedBones = true, Scale = true }, "j_f_mayu_l");
        var body = Plan(new ImportOptions { SelectedBones = true }, PoseFixture.Names[PoseFixture.Hand]);
        var browUp = Slider("BrowUpL");
        // The import preview's send (ImportPreview.SendWeights): the targets, then the weights from the group's start with the bones it writes at 0.
        bool Send(ImportPlan plan)
        {
            var written = ExpressionSliders.ImportWrites(plan, rig.Skeleton);
            var sent = rig.Gestures.Update(FaceKey, pose => Import(rig, plan, pose, written));
            rig.Gestures.SetExpressions(rig.Index, rig.Gestures.Group!.WeightsStart);
            rig.Gestures.ExpressionsReplaced(rig.Index, written.Contains);
            return sent;
        }

        rig.Drag(Move(("BrowUpL", 1)));
        rig.Frame();
        var start = rig.Weights.Get(rig.Index);
        Assertions.Check(rig.Gestures.BeginGroup([FaceKey], yields: true) && Send(brow) && rig.Weights.Get(rig.Index)!.At(browUp, "j_f_mayu_l") == 0,
            "while the preview is open the brow it writes holds 0, as a scene saved now would store it");
        Assertions.Check(Send(body) && rig.Weights.Get(rig.Index) == start, "an option change that no longer writes the brow gives it its weight back");
        Assertions.Check(Send(brow) && rig.Weights.Get(rig.Index)!.At(browUp, "j_f_mayu_l") == 0 && rig.Gestures.CancelGroup() && rig.Weights.Get(rig.Index) == start,
            "written again, then cancelled: the weights as they began");
        rig.Frame();
        Assertions.Check(rig.Gestures.BeginGroup([FaceKey], yields: true) && Send(brow) && Send(brow) && rig.Gestures.EndGroup() &&
                         rig.Weights.Get(rig.Index)!.At(browUp, "j_f_mayu_l") == 0, "sent twice and kept: the brow at 0 in the step, not applied twice");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && rig.Weights.Get(rig.Index) == start, "its undo gives the weights back");
    }

    /// <summary>An import's target in the open group, as the preview, a scene load and the pose IPC build it.</summary>
    static MotionTransform[] Import(Rig rig, ImportPlan plan, MotionTransform[] pose, IReadOnlySet<string> written) =>
        ExpressionSliders.ImportTarget(plan, SkeletonSlot.Body, rig.Gestures.Group!.Members[0].Partial, pose, rig.Set, rig.FaceByte, rig.Gestures.Group!.WeightsStart, written);

    /// <summary>A pose file of a body and the face's model pose <paramref name="face"/>, planned as a scene load plans it.</summary>
    static ImportPlan ScenePlan(Rig rig, MotionTransform[] face, bool every = false, params int[] everyOf)
    {
        var body = PoseFixture.Model(PoseFixture.Locals(5));
        var bones = PoseFixture.Names.Select((name, b) => (Name: name, Transform: body[b])).ToDictionary(bone => bone.Name, bone => bone.Transform, StringComparer.Ordinal);
        for (var b = 0; b < face.Length; b++)
            bones[rig.Face.Bones[b].Name] = face[b];
        return ImportChoice.Plan(new PoseFile("Test", bones.ToImmutableDictionary(StringComparer.Ordinal)),
            new ImportOptions { Position = true, Scale = true, LeftOut = [], FaceGuard = false, EveryPosition = every, EveryPositionOf = everyOf.ToHashSet() }, rig.Skeleton, [], Categories);
    }

    static float Farthest(Rig rig, MotionTransform[] a, MotionTransform[] b)
    {
        var (first, second) = (MotionMath.LocalSpace(rig.Face.Description!, a), MotionMath.LocalSpace(rig.Face.Description!, b));
        return first.Zip(second).Skip(1).Max(pair => Vector3.Distance(pair.First.Position, pair.Second.Position));
    }

    /// <summary>Review finding 4: a face import puts the weights at 0, so the moves the sliders made have to go too, though the file's positions don't replace them.</summary>
    static void ImportsTakeTheSlidersOff()
    {
        var rig = new Rig();
        rig.Drag(Move(("BrowUpL", 1), ("JawOpen", 0.5f)));
        var slid = rig.Frame();
        var plan = ScenePlan(rig, rig.Base);
        var written = ExpressionSliders.ImportWrites(plan, rig.Skeleton);
        Assertions.Check(Farthest(rig, ImportChoice.Target(plan, rig.Face, slid), rig.Base) > 1e-3f, "the import alone keeps the sliders' moves: a face bone's position isn't one the file moved");
        Assertions.Check(rig.Gestures.BeginGroup([FaceKey]), "the import's group begins");
        // Sent twice, as the preview does while its options change.
        for (var send = 0; send < 2; send++)
            Assertions.Check(rig.Gestures.Update(FaceKey, pose => Import(rig, plan, pose, written)), "the import is sent");
        rig.Gestures.ExpressionsReplaced(rig.Index, written.Contains);
        Assertions.Check(rig.Gestures.EndGroup() && Near(rig.Frame(), rig.Base) && rig.Now.All(weight => weight == 0), "with the sliders' share off first, the face is the file's and every slider at 0");
        rig.Drag(Move(("BrowUpL", 1), ("JawOpen", 0.5f)));
        Assertions.Check(Near(rig.Frame(), slid), "the sliders moved again give the same face, not twice the move");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && rig.Gestures.Undo(rig.Index) && Near(rig.Frame(), slid) && rig.Now[Slider("BrowUpL")] == 1, "undone: the face and the weights as before the import");
    }

    /// <summary>The same for a .livepose: its adjustments keep the parts they don't set as the edits had them, the sliders' moves among them.</summary>
    static void LivePosesTakeTheSlidersOff()
    {
        var rig = new Rig();
        rig.Drag(Move(("BrowUpL", 1), ("JawOpen", 0.5f)));
        var slid = rig.Frame();
        var brow = rig.Face.IndexOf("j_f_mayu_l");
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.2f);
        PoseBone Turned(string bone) => new(new PoseBoneId(bone, rig.Face.Index), [new PoseStack(Vector3.Zero, turn, Vector3.Zero, PoseComponents.Position | PoseComponents.Rotation, false)]);
        var plan = ImportChoice.Plan(LivePoses.Source("x", [Turned("j_f_mayu_l")]), new ImportOptions(), rig.Skeleton, [], Categories);
        var written = ExpressionSliders.ImportWrites(plan, rig.Skeleton);
        Assertions.Check(written.SetEquals(["j_f_mayu_l"]) && rig.Gestures.BeginGroup([FaceKey]), "the .livepose writes the brow alone, and its group begins");
        IReadOnlySet<string> Writes(ImportOptions options, params PoseStack[] stacks) => ExpressionSliders.ImportWrites(
            ImportChoice.Plan(LivePoses.Source("x", [Turned("j_f_mayu_l"), new PoseBone(new PoseBoneId("j_f_ago", rig.Face.Index), [.. stacks])]), options, rig.Skeleton, [], Categories), rig.Skeleton);
        PoseStack scaled = new(Vector3.Zero, Quaternion.Identity, new Vector3(0.1f), PoseComponents.Scale, false), ik = new(Vector3.Zero, turn, Vector3.Zero, PoseComponents.Rotation, true);
        Assertions.Check(Writes(new ImportOptions(), scaled).SetEquals(["j_f_mayu_l"]) && Writes(new ImportOptions { Scale = true }, scaled).SetEquals(["j_f_mayu_l", "j_f_ago"]) &&
                         Writes(new ImportOptions(), ik).SetEquals(["j_f_mayu_l"]) && Writes(new ImportOptions()).SetEquals(["j_f_mayu_l"]),
            "a bone it only scales, with scale not taken, only has IK for, or sets nothing on keeps its slider");
        for (var send = 0; send < 2; send++)
            Assertions.Check(rig.Gestures.Update(FaceKey, pose => ExpressionSliders.LiveTarget(plan, rig.Face, rig.Captures.Latest(FaceKey)!.Base, rig.Gestures.Group!.Members[0].StartOffsets, pose,
                rig.Set, rig.FaceByte, rig.Gestures.Group!.WeightsStart, written)), "the .livepose is sent");
        rig.Gestures.ExpressionsReplaced(rig.Index, written.Contains);
        Assertions.Check(rig.Gestures.EndGroup(), "it leaves a step");
        MotionTransform Local(MotionTransform[] model, int bone) => MotionMath.LocalSpace(rig.Face.Description!, model)[bone];
        var (rest, was, now) = (Local(rig.Base, brow), Local(slid, brow), Local(rig.Frame(), brow));
        Assertions.Check(Vector3.Distance(was.Position, rest.Position) > 1e-3f && Vector3.Distance(now.Position, rest.Position) < 1e-4f,
            $"the brow keeps none of the slider's move, as its weight is 0 now ({Vector3.Distance(now.Position, rest.Position)})");
        var jaw = rig.Face.IndexOf("j_f_ago");
        Assertions.Check(jaw >= 0 && Vector3.Distance(Local(rig.Frame(), jaw).Position, Local(slid, jaw).Position) < 1e-4f && MathF.Abs(Quaternion.Dot(Local(rig.Frame(), jaw).Rotation, Local(slid, jaw).Rotation)) > 0.99999f,
            "a bone it doesn't write keeps its slider's");
        var plain = new Rig();
        var unslid = plain.Frame();
        Assertions.Check(plain.Gestures.BeginGroup([FaceKey]) && plain.Gestures.Update(FaceKey, pose => ExpressionSliders.LiveTarget(plan, plain.Face, plain.Captures.Latest(FaceKey)!.Base,
                             plain.Gestures.Group!.Members[0].StartOffsets, pose, plain.Set, plain.FaceByte, plain.Gestures.Group!.WeightsStart, written)) && plain.Gestures.EndGroup() &&
                         Near(plain.Frame(), LivePoses.Target(plan, plain.Face, plain.Base, new BoneOffset[plain.Face.Bones.Length].Select(_ => BoneOffset.Identity).ToArray(), unslid)),
            "with no slider used it is the .livepose's own target");
        Assertions.Check(Vector3.Distance(Local(plain.Frame(), brow).Position, now.Position) < 1e-4f && MathF.Abs(Quaternion.Dot(Local(plain.Frame(), brow).Rotation, now.Rotation)) > 0.99999f,
            "and the brow ends the same either way");
    }

    /// <summary>Review finding 3: a face bone moved by hand is in the scene's pose, and goes back on the face it was saved on.</summary>
    static void FacePositionsGoOn()
    {
        var rig = new Rig();
        var locals = MotionMath.LocalSpace(rig.Face.Description!, rig.Base);
        var brow = rig.Face.IndexOf("j_f_mayu_l");
        locals[brow] = locals[brow] with { Position = locals[brow].Position + new Vector3(0.01f, 0.02f, 0) };
        var shaped = MotionMath.ModelSpace(rig.Face.Description!, locals);
        Assertions.Check(Farthest(rig, ImportChoice.Target(ScenePlan(rig, shaped), rig.Face, rig.Base), rig.Base) < 1e-5f, "by the ordinary import's rule the moved brow stays where the face has it");
        Assertions.Check(Near(ImportChoice.Target(ScenePlan(rig, shaped, everyOf: rig.Face.Index), rig.Face, rig.Base), shaped), "with every position of the face the brow goes where it was saved");
        Assertions.Check(Farthest(rig, ImportChoice.Target(ScenePlan(rig, shaped, everyOf: 2), rig.Face, rig.Base), rig.Base) < 1e-5f, "with another partial's it stays");
        Assertions.Check(Near(ImportChoice.Target(ScenePlan(rig, shaped, every: true), rig.Face, rig.Base), shaped), "with every position too");
        var body = PoseFixture.Partial();
        var pose = PoseFixture.Model(PoseFixture.Locals(9));
        Assertions.Check(ImportChoice.Target(ScenePlan(rig, shaped, everyOf: rig.Face.Index), body, pose).AsSpan().SequenceEqual(ImportChoice.Target(ScenePlan(rig, shaped), body, pose)),
            "the face's positions change nothing on the body");
    }

    static void ClearAllWithoutEdits()
    {
        var rig = new Rig();
        var other = rig.Index + 1;
        var weights = ExpressionWeights.Of(MiqoF, ProbeFace, Weights(("JawOpen", 0.5f)));
        rig.Weights.Restore(other, weights);
        Assertions.Check(rig.Gestures.ClearAll() == 0 && rig.Weights.Get(other) == null && rig.History.UndoCount(other) == 1,
            "clear all with no edits anywhere: the weights of an actor with none still go, as a step");
        Assertions.Check(rig.Gestures.Undo(other) && rig.Weights.Get(other) == weights, "its undo brings them back");
        Assertions.Check(rig.Gestures.Redo(other) && rig.Weights.Get(other) == null, "its redo takes them again");
        rig.Gestures.Undo(other);
        rig.Drag(Move(("SmileL", 1)));
        Assertions.Check(rig.Gestures.ClearAll() > 0 && rig.Weights.Get(other) == null && rig.Weights.Get(rig.Index) == null && Near(rig.Frame(), rig.Base),
            "clear all: the actor with edits and the one without both lose their weights");
    }

    static void Refusals()
    {
        var good = SkeletonOf(PoseFixture.Partial(), FacePartial());
        Assertions.Check(ExpressionSliders.FacePartial(good) == 1 && ExpressionSliders.Refusal(true, MiqoF, good, Data) == null, "a Miqo'te F with a Dawntrail face has sliders");
        Assertions.Check(ExpressionSliders.Refusal(false, MiqoF, good, Data) != null && ExpressionSliders.Refusal(true, 0, good, Data) != null, "not a human: off");
        Assertions.Check(ExpressionSliders.Refusal(true, 1404, good, Data) is { } race && race.Contains("this race and sex", StringComparison.Ordinal), "a race and sex without data: off, named");
        var old = SkeletonOf(PoseFixture.Partial(), FacePartial(dawntrail: false));
        Assertions.Check(ExpressionSliders.FacePartial(old) == null && ExpressionSliders.Refusal(true, MiqoF, old, Data) is { } face && face.Contains("Dawntrail", StringComparison.Ordinal),
            "a face without j_f_face: off, saying why");
        Assertions.Check(ExpressionWeights.Of(MiqoF, 1, new float[ExpressionData.Ids.Length]) == null &&
                         ExpressionWeights.Same(null, new ExpressionWeights(MiqoF, 1, [.. new float[ExpressionData.Ids.Length]])),
            "all 0 is no weights");
    }

    // ---- Scenes ----

    static void SceneKeepsWeights()
    {
        var kept = ExpressionWeights.Of(MiqoF, ProbeFace, Weights(("BrowUpL", 0.25f), ("LipPucker", 1), ("BlinkR", 0.123456f)))!;
        var scene = new SceneRecord(new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc), 132, 2, new SceneOrigin(Vector3.Zero, 0),
        [
            new SceneActor(Guid.NewGuid(), true, "Hero", Vector3.Zero, 0, null, null, null, Expressions: kept),
            new SceneActor(Guid.NewGuid(), false, "Plain", new Vector3(1, 0, 1), 0, null, null, null),
        ], [], [], [], null, []);
        var bytes = SceneRecords.Write(scene, out var problem)!;
        Assertions.Check(problem == null, $"the scene is written ({problem})");
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read.Scene is { } back && back.Actors[0].Expressions is { } weights && weights.RaceSexId == MiqoF && weights.Face == ProbeFace &&
                         weights.Weights.SequenceEqual(kept.Weights) && back.Actors[1].Expressions == null && read.LeftOut.Count == 0,
            "the weights and their face come back exactly; an actor without has none");
        // Every bone at its slider's: written as 06ddca8 wrote it, without Bones, and such a file reads with every bone at its slider's weight.
        Assertions.Check(JsonNode.Parse(bytes)!["Actors"]![0]!["Expressions"]!.AsObject().Select(pair => pair.Key).Order(StringComparer.Ordinal)
                             .SequenceEqual(["Face", "RaceSexId", "Weights"]) &&
                         read.Scene!.Actors[0].Expressions is { Bones.IsEmpty: true } uniform && uniform.At(Slider("LipPucker"), "j_f_dlip_a") == 1,
            "weights only: no Bones written, and read every bone holds its slider's weight");

        // An older scene: no Expressions key at all.
        var root = JsonNode.Parse(bytes)!.AsObject();
        foreach (var actor in root["Actors"]!.AsArray())
            actor!.AsObject().Remove("Expressions");
        var older = SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
        Assertions.Check(older.Scene is { } plain && plain.Actors.All(actor => actor.Expressions == null) && older.LeftOut.Count == 0, "an older scene reads with weights 0");

        Assertions.Check(LeftOut(bytes, "LipPucker", 1.5) && LeftOut(bytes, "Sneer", 0.5), "a weight past 1 or an unknown slider leaves the actor out, said");
        Assertions.Check(SceneRecords.Write(scene with { Actors = [scene.Actors[0] with { Expressions = kept with { Weights = [.. new float[ExpressionData.Ids.Length - 1]] } }] }, out var bad) == null &&
                         bad != null, "weights that aren't one per slider aren't written");
    }

    static void SceneKeepsBoneWeights()
    {
        // A slider at 1 with one bone reset to 0, and a slider at 0 with one bone still at 1 (it was locked when the slider went back).
        var kept = new ExpressionWeights(MiqoF, ProbeFace, [.. Weights(("SmileL", 1), ("BrowUpL", 0.25f))])
        {
            Bones = ImmutableDictionary<(int Slider, string Bone), float>.Empty.Add((Slider("SmileL"), "j_f_hana"), 0).Add((Slider("BlinkL"), "j_f_mabup_01_l"), 1),
        };
        Assertions.Check(!kept.IsZero && new ExpressionWeights(MiqoF, ProbeFace, [.. Weights()]) { Bones = kept.Bones.Remove((Slider("SmileL"), "j_f_hana")) } is { IsZero: false },
            "a bone holding a weight under a slider at 0 isn't no weights");
        var scene = new SceneRecord(new DateTime(2026, 12, 6, 10, 0, 0, DateTimeKind.Utc), 132, 2, new SceneOrigin(Vector3.Zero, 0),
            [new SceneActor(Guid.NewGuid(), true, "Hero", Vector3.Zero, 0, null, null, null, Expressions: kept)], [], [], [], null, []);
        var bytes = SceneRecords.Write(scene, out var problem)!;
        Assertions.Check(problem == null, $"the scene is written ({problem})");
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read.Scene?.Actors[0].Expressions is { } back && ExpressionWeights.Same(back, kept) && back.At(Slider("SmileL"), "j_f_hana") == 0 &&
                         back.At(Slider("SmileL"), "j_f_lip_l") == 1 && back.At(Slider("BlinkL"), "j_f_mabup_01_l") == 1 && back.At(Slider("BlinkL"), "j_f_mab_l") == 0 &&
                         read.LeftOut.Count == 0, "every bone's weight comes back exactly");
        var written = JsonNode.Parse(bytes)!["Actors"]![0]!["Expressions"]!;
        Assertions.Check(written["Bones"]!.AsObject().Count == 2 && written["Bones"]!["SmileL"]!.AsObject().Count == 1, "only the bones apart from their slider are written");
        // Only a slider at 0 with a bone apart: still written.
        var only = kept with { Weights = [.. Weights()], Bones = kept.Bones.Remove((Slider("SmileL"), "j_f_hana")) };
        Assertions.Check(SceneRecords.Read(SceneRecords.Write(scene with { Actors = [scene.Actors[0] with { Expressions = only }] }, out _)!).Scene?.Actors[0].Expressions is { } alone &&
                         ExpressionWeights.Same(alone, only), "every slider at 0 with one bone apart is written and read back");

        bool Edited(Action<JsonObject> edit, bool leftOut)
        {
            var root = JsonNode.Parse(bytes)!.AsObject();
            edit(root["Actors"]![0]!["Expressions"]!.AsObject());
            var again = SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
            return again.Scene is { } edited && (leftOut ? edited.Actors.Count == 0 && again.LeftOut.Count == 1 : edited.Actors.Count == 1 && again.LeftOut.Count == 0);
        }
        Assertions.Check(Edited(node => node["Bones"]!["SmileL"]!["j_f_hana"] = 1.5, true) && Edited(node => node["Bones"]!["SmileL"]!["j_f_hana"] = -0.1, true) &&
                         Edited(node => node["Bones"]!["SmileL"]!["j_f_hana"] = null, true) && Edited(node => node["Bones"]!["Sneer"] = new JsonObject { ["j_f_hana"] = 0 }, true) &&
                         Edited(node => node["Bones"]!["SmileL"] = 0.5, true) && Edited(node => node["Bones"] = 3, true) &&
                         Edited(node => node["Bones"]!["SmileL"]![""] = 0.5, true),
            "a bone weight past 0 to 1, null, under an unknown slider, not under an object or without a name leaves the actor out, said");
        Assertions.Check(Edited(node => node.Remove("Bones"), false) && Edited(node => node["Bones"] = null, false), "no Bones, or null: every bone at its slider's");
        var atSlider = JsonNode.Parse(bytes)!.AsObject();
        atSlider["Actors"]![0]!["Expressions"]!["Bones"]!["SmileL"]!["j_f_lip_l"] = 1;
        Assertions.Check(SceneRecords.Read(Encoding.UTF8.GetBytes(atSlider.ToJsonString())).Scene?.Actors[0].Expressions is { } same && ExpressionWeights.Same(same, kept),
            "a bone written at its slider's own weight reads as no exception");
        Assertions.Check(SceneRecords.Write(scene with { Actors = [scene.Actors[0] with { Expressions = kept with { Bones = kept.Bones.SetItem((Slider("SmileL"), "j_f_hana"), 2) } }] },
                             out var bad) == null && bad != null, "a bone weight past 1 isn't written");
    }

    static void SceneKeepsLipBite()
    {
        var kept = ExpressionWeights.Of(MiqoF, ProbeFace, Weights(("LipBiteL", 0.75f), ("SmileR", 0.5f)))!;
        var scene = new SceneRecord(new DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc), 132, 2, new SceneOrigin(Vector3.Zero, 0),
            [new SceneActor(Guid.NewGuid(), true, "Hero", Vector3.Zero, 0, null, null, null, Expressions: kept)], [], [], [], null, []);
        var bytes = SceneRecords.Write(scene, out var problem)!;
        Assertions.Check(problem == null && JsonNode.Parse(bytes)!["Actors"]![0]!["Expressions"]!["Weights"]!["LipBiteL"]!.GetValue<float>() == 0.75f,
            $"a scene writes Lip bite L by its id ({problem})");
        Assertions.Check(SceneRecords.Read(bytes).Scene?.Actors[0].Expressions is { } back && ExpressionWeights.Same(back, kept) && back.Weights[Slider("LipBiteL")] == 0.75f,
            "and reads it back to the same slider");
    }

    static bool LeftOut(byte[] bytes, string id, double weight)
    {
        var root = JsonNode.Parse(bytes)!.AsObject();
        root["Actors"]![0]!["Expressions"]!["Weights"]![id] = weight;
        var read = SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
        return read.Scene is { } scene && scene.Actors.Count == 1 && read.LeftOut.Count == 1;
    }
}
