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
/// edit kept under a slider, the weights in undo and redo, the changes that set them to 0, and scenes keeping them.
/// </summary>
internal static class ExpressionScenarios
{
    public static void Run()
    {
        Scenarios.Run(DataReads);
        Scenarios.Run(CorruptDataRefused);
        Scenarios.Run(BlendMatchesKtisis);
        Scenarios.Run(DragsThroughTheGesture);
        Scenarios.Run(GizmoEditKept);
        Scenarios.Run(WeightsInUndoAndRedo);
        Scenarios.Run(ImportsZero);
        Scenarios.Run(ResetsZero);
        Scenarios.Run(Refusals);
        Scenarios.Run(SceneKeepsWeights);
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
        public readonly ExpressionStore Weights = new();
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

        /// <summary>One slider drag to <paramref name="to"/>, sent in <paramref name="steps"/> updates as a mouse would: true when it left a step.</summary>
        public bool Drag(float[] to, int steps = 3)
        {
            var from = Now;
            Assertions.Check(Gestures.Begin(FaceKey), "the slider's gesture begins");
            for (var s = 1; s <= steps; s++)
            {
                var at = from.Select((weight, i) => weight + (to[i] - weight) * s / steps).ToArray();
                if (s == steps)
                    at = (float[])to.Clone();
                Assertions.Check(ExpressionSliders.Send(Gestures, Weights, FaceKey, Set, FaceByte, from, at), "the slider's update goes through");
                Frame();
            }
            return Gestures.End();
        }
    }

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
        Assertions.Check(Data.Values.All(set => set.Expressions.Select(entry => entry.Id).SequenceEqual(ExpressionData.Ids)), "each holds the 20 sliders in order");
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
        Assertions.Check(again.Count == 18 && again.All(pair => Same(pair.Value, Data[pair.Key])), "written and read again, every number comes back bit for bit");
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
        foreach (var id in new[] { "BrowUpL", "BlinkL", "JawOpen", "SmileR" })
        {
            var ktisis = new Ktisis(face, set, ProbeFace);
            var model = (MotionTransform[])basePose.Clone();
            var ours = basePose;
            var weight = 0f;
            foreach (var next in new[] { 0.5f, 1f, 0f })
            {
                ktisis.ApplyBlend(model, id, next);
                ours = ExpressionBlend.Target(face, ours, set, ProbeFace, Weights((id, weight)), Weights((id, next)));
                weight = next;
                Assertions.Check(Near(ours, model), $"{id} at {next}: the pose is Ktisis's (first bone off: {PoseFixture.FirstDifference(ours, model)})");
            }
            Assertions.Check(Near(ours, basePose), $"{id} back at 0 leaves no residue");
            Assertions.Check(PoseFixture.FirstDifference(ExpressionBlend.Target(face, basePose, set, ProbeFace, Weights((id, 0)), Weights((id, 1))), basePose) >= 0,
                $"{id} at 1 moves the face");
        }
        var mixed = Weights(("BrowUpL", 0.5f), ("SmileL", 0.7f), ("JawOpen", 1), ("BlinkR", 0.3f));
        var both = new Ktisis(face, set, ProbeFace);
        var oracle = (MotionTransform[])basePose.Clone();
        foreach (var id in ExpressionData.Ids.Where(id => mixed[Slider(id)] != 0))
            both.ApplyBlend(oracle, id, mixed[Slider(id)]);
        Assertions.Check(Near(ExpressionBlend.Target(face, basePose, set, ProbeFace, new float[mixed.Length], mixed), oracle),
            "several sliders at once go in the data's order, as Ktisis's would one after the other");
        Assertions.Check(ReferenceEquals(ExpressionBlend.Target(face, basePose, set, ProbeFace, mixed, mixed), basePose), "the same weights hand the pose back untouched");
        var blinkBones = set.Expressions[Slider("BlinkL")].For(ProbeFace).Select(bone => face.IndexOf(bone.Bone)).ToHashSet();
        var locked = ExpressionBlend.Target(face, basePose, set, ProbeFace, Weights(), Weights(("BlinkL", 1)), blinkBones.Contains);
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
        Assertions.Check(rig.Gestures.Begin(FaceKey) && ExpressionSliders.Send(rig.Gestures, rig.Weights, FaceKey, rig.Set, ProbeFace, rig.Now, Weights(("GrinR", 1))) &&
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
            ExpressionSliders.ImportZeroes(ImportChoice.Plan(file, new ImportOptions { Mode = mode }, skeleton, [], Categories), skeleton);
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
        Assertions.Check(rig.Gestures.Clear(rig.Index, PoseTargets.OnePartial(FaceKey), zeroExpressions: true) > 0 && rig.Weights.Get(rig.Index) == null &&
                         rig.History.UndoCount(rig.Index) == 2, "the face reset drops the face's edits and the weights in one step");
        Assertions.Check(rig.Gestures.Undo(rig.Index) && rig.Weights.Get(rig.Index) == weights, "its undo brings both back");
        Assertions.Check(rig.Gestures.Clear(rig.Index, PoseTargets.OnePartial(FaceKey)) > 0 && rig.Weights.Get(rig.Index) == weights,
            "a clear that isn't a face reset leaves the weights");
        rig.Gestures.Undo(rig.Index);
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

    static void Refusals()
    {
        var good = SkeletonOf(PoseFixture.Partial(), FacePartial());
        Assertions.Check(ExpressionSliders.FacePartial(good) == 1 && ExpressionSliders.Refusal(true, MiqoF, good, Data) == null, "a Miqo'te F with a Dawntrail face has sliders");
        Assertions.Check(ExpressionSliders.Refusal(false, MiqoF, good, Data) != null && ExpressionSliders.Refusal(true, 0, good, Data) != null, "not a human: off");
        Assertions.Check(ExpressionSliders.Refusal(true, 1404, good, Data) is { } race && race.Contains("c1404", StringComparison.Ordinal), "a race and sex without data: off, named");
        var old = SkeletonOf(PoseFixture.Partial(), FacePartial(dawntrail: false));
        Assertions.Check(ExpressionSliders.FacePartial(old) == null && ExpressionSliders.Refusal(true, MiqoF, old, Data) is { } face && face.Contains("Dawntrail", StringComparison.Ordinal),
            "a face without j_f_face: off, saying why");
        Assertions.Check(ExpressionWeights.Of(MiqoF, 1, new float[20]) == null && ExpressionWeights.Same(null, new ExpressionWeights(MiqoF, 1, [.. new float[20]])),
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

        // An older scene: no Expressions key at all.
        var root = JsonNode.Parse(bytes)!.AsObject();
        foreach (var actor in root["Actors"]!.AsArray())
            actor!.AsObject().Remove("Expressions");
        var older = SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
        Assertions.Check(older.Scene is { } plain && plain.Actors.All(actor => actor.Expressions == null) && older.LeftOut.Count == 0, "an older scene reads with weights 0");

        Assertions.Check(LeftOut(bytes, "LipPucker", 1.5) && LeftOut(bytes, "Sneer", 0.5), "a weight past 1 or an unknown slider leaves the actor out, said");
        Assertions.Check(SceneRecords.Write(scene with { Actors = [scene.Actors[0] with { Expressions = kept with { Weights = [.. new float[19]] } }] }, out var bad) == null &&
                         bad != null, "weights that aren't one per slider aren't written");
    }

    static bool LeftOut(byte[] bytes, string id, double weight)
    {
        var root = JsonNode.Parse(bytes)!.AsObject();
        root["Actors"]![0]!["Expressions"]!["Weights"]![id] = weight;
        var read = SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
        return read.Scene is { } scene && scene.Actors.Count == 1 && read.LeftOut.Count == 1;
    }
}
