using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Instant Pose's own IPC (P8.6) through <see cref="PoseApi"/>, the handlers the gates call: the refusals one by one in their order, the
/// arguments checked before the actor's copies are asked for, the codes, one undo step per change (none when nothing changed), the switch
/// off refusing everything, and the game side's exceptions kept from the caller. On the real gestures, history, edit store and model
/// transforms, with a fake game side and the fixture's partial at 201.
/// </summary>
internal static class IpcScenarios
{
    public static void Run()
    {
        Scenarios.Run(RefusalOrder);
        Scenarios.Run(BusyRefusesWithoutCancelling);
        Scenarios.Run(LoadArgumentsChecked);
        Scenarios.Run(LoadIsOneUndoStep);
        Scenarios.Run(LoadTakesTheBodysPlace);
        Scenarios.Run(ResetIsOneUndoStep);
        Scenarios.Run(ModelTransformIsOneUndoStep);
        Scenarios.Run(PoseJsonRead);
        Scenarios.Run(SwitchOffRefuses);
        Scenarios.Run(FailuresStayInside);
    }

    const int You = 201;

    static readonly IReadOnlyDictionary<ushort, ExpressionSet> Expressions = ExpressionData.Load();

    const string SampleJson = """{"Bones":{"j_kosi":{"Position":"0, 1, 0","Rotation":"0, 0, 0, 1","Scale":"1, 1, 1"}}}""";

    sealed class FakeGame(ActorTransforms transforms) : IPoseApiGame
    {
        public bool Ready { get; set; } = true;
        public bool InGPose { get; set; } = true;
        public HashSet<int> Actors { get; } = [You, 202];
        public string? Busy { get; set; }
        public bool CopiedNow { get; set; } = true;
        public int CopiedCalls { get; private set; }
        public string? Json { get; set; } = SampleJson;
        public PoseLoadPlan? Plan { get; set; }
        /// <summary>Plans each load from its file and options instead of answering <see cref="Plan"/>, when set.</summary>
        public Func<PoseFile, ImportOptions, PoseLoadPlan>? Planner { get; set; }
        public ImportOptions? Options { get; private set; }
        public PoseFile? File { get; private set; }
        public bool RefuseModel { get; set; }
        public Exception? Throw { get; set; }
        public ActorTransform Game { get; } = new(new Vector3(1, 2, 3), Quaternion.Identity, Vector3.One);

        public bool Tracked(int objectIndex) => Actors.Contains(objectIndex);

        public bool Copied(int objectIndex)
        {
            CopiedCalls++;
            return CopiedNow;
        }

        public string? PoseJson(int objectIndex, out string? problem)
        {
            if (Throw != null)
                throw Throw;
            problem = Json == null ? "no pose" : null;
            return Json;
        }

        public PoseLoadPlan? PlanLoad(int objectIndex, PoseFile pose, ImportOptions options, out string? problem)
        {
            if (Throw != null)
                throw Throw;
            File = pose;
            Options = options;
            var plan = Planner?.Invoke(pose, options) ?? Plan;
            problem = plan == null ? "no plan" : null;
            return plan;
        }

        public ActorTransform? ModelNow(int objectIndex) => transforms.Get(objectIndex)?.Value ?? Game;

        public bool SetModel(int objectIndex, ActorTransform value) => !RefuseModel && transforms.Set(objectIndex, Game, value);
    }

    sealed class Rig
    {
        public readonly EditStore Store = new();
        public readonly PoseCaptures Captures = new();
        public readonly ActorTransforms Transforms = new();
        public readonly ExpressionStore Weights = new(raceSexId => Expressions.GetValueOrDefault(raceSexId));
        public readonly PoseHistory History;
        public readonly PoseGestures Gestures;
        public readonly FakeGame Game;
        public readonly PoseApi Api;
        public readonly PartialSkeleton Partial;
        public readonly MotionTransform[] Base;
        public bool Enabled = true;
        public readonly List<Exception> Logged = [];

        /// <summary>A rig on <paramref name="partial"/> frozen on <paramref name="basePose"/> (model space), by default the fixture's.</summary>
        public Rig(PartialSkeleton? partial = null, MotionTransform[]? basePose = null)
        {
            Partial = partial ?? PoseFixture.Partial();
            Base = basePose ?? PoseFixture.Model(PoseFixture.Locals(11));
            History = new PoseHistory(Transforms, Weights);
            Gestures = new PoseGestures(Store, History, Captures, Transforms, Weights);
            Game = new FakeGame(Transforms) { Plan = TurnHand(0.4f) };
            Api = new PoseApi(Game, Gestures, History, Transforms, () => Enabled, Logged.Add);
        }

        /// <summary>One writer frame of 201's body partial.</summary>
        public void Frame() => PoseFixture.Frame(Captures, Store, Partial, Base);

        public int Steps => History.UndoCount(You);

        public int Edits(int objectIndex = You) => Store.Snapshot.Count(edit => edit.Key.ObjectIndex == objectIndex);
    }

    /// <summary>A plan on 201's body partial that turns the hand by <paramref name="radians"/> about Z in model space.</summary>
    static PoseLoadPlan TurnHand(float radians) => new([PoseFixture.Key], (key, partial, current) =>
    {
        var target = (MotionTransform[])current.Clone();
        target[PoseFixture.Hand] = target[PoseFixture.Hand] with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, radians) * target[PoseFixture.Hand].Rotation };
        return target;
    });

    static PoseApiCode Load(Rig rig, int index = You, string? json = SampleJson, int parts = 7) => rig.Api.LoadPoseJson(index, json, parts).Code;

    /// <summary>Every handler's code at <paramref name="index"/>.</summary>
    static PoseApiCode[] All(Rig rig, int index) =>
    [
        rig.Api.GetPoseJson(index).Result.Code, Load(rig, index), rig.Api.ResetPose(index).Code, rig.Api.GetModelTransform(index).Result.Code,
        rig.Api.SetModelTransform(index, Vector3.One, Quaternion.Identity, Vector3.One).Code,
    ];

    static bool Every(PoseApiCode[] codes, PoseApiCode code) => codes.All(each => each == code);

    static void RefusalOrder()
    {
        var rig = new Rig();
        rig.Frame();
        rig.Enabled = false;
        Assertions.Check(Every(All(rig, You), PoseApiCode.Disabled) && Every(All(rig, 200), PoseApiCode.Disabled) && !rig.Api.IsReady && !rig.Api.InGPose,
            "switched off: every call is Disabled, before any other check, and IsReady and InGPose are false");
        rig.Enabled = true;
        rig.Game.Ready = false;
        Assertions.Check(Every(All(rig, You), PoseApiCode.NotReady) && Every(All(rig, 200), PoseApiCode.NotReady) && !rig.Api.IsReady,
            "the posing core not running: NotReady, before the index");
        rig.Game.Ready = true;
        rig.Game.InGPose = false;
        Assertions.Check(Every(All(rig, 199), PoseApiCode.IndexRefused) && Every(All(rig, 0), PoseApiCode.IndexRefused) && Every(All(rig, -1), PoseApiCode.IndexRefused)
                         && Every(All(rig, 440), PoseApiCode.IndexRefused), "0, 199, -1 and 440 are refused by index, in GPose or not");
        Assertions.Check(Every(All(rig, You), PoseApiCode.NotInGPose) && rig.Api.IsReady && !rig.Api.InGPose, "outside GPose: NotInGPose at 201; IsReady but not InGPose");
        rig.Game.InGPose = true;
        Assertions.Check(Every(All(rig, 203), PoseApiCode.NotTracked) && rig.Api.InGPose, "no tracked actor at 203: NotTracked");
        Assertions.Check(Every(All(rig, 200), PoseApiCode.NotTracked), "no tracked actor at 200 (the usual EventNpc): NotTracked");
        Assertions.Check(rig.Steps == 0 && rig.Edits() == 0 && rig.Transforms.Count == 0 && rig.Game.CopiedCalls == 0 && rig.Game.File == null,
            "no refusal changed anything or asked for the actor's copies");
        Assertions.Check(All(rig, You).All(code => code == PoseApiCode.Ok) && rig.Steps == 3,
            "with nothing in the way every call answers Ok, the load, the reset and the model set one step each");
        Assertions.Check(Enum.GetValues<PoseApiCode>().Select(code => (int)code).SequenceEqual(Enumerable.Range(0, 12)), "the codes are 0 to 11, in order");
    }

    static void BusyRefusesWithoutCancelling()
    {
        var rig = new Rig();
        rig.Frame();
        Assertions.Check(rig.Gestures.Begin(PoseFixture.Key), "a drag begins");
        Assertions.Check(Load(rig) == PoseApiCode.Busy && rig.Api.ResetPose(You).Code == PoseApiCode.Busy &&
                         rig.Api.SetModelTransform(You, Vector3.One, Quaternion.Identity, Vector3.One).Code == PoseApiCode.Busy, "a drag under way: every change is Busy");
        Assertions.Check(rig.Api.GetPoseJson(You).Result.IsOk && rig.Api.GetModelTransform(You).Result.IsOk && rig.Gestures.Active != null,
            "the reads still answer, and the drag goes on");
        rig.Gestures.Cancel();
        rig.Frame();
        // An import's open preview is the pose applied (its owner keeps it as an undo step): the reads take it as it shows.
        var kept = 0;
        void Keep()
        {
            kept++;
            rig.Gestures.EndGroup();
        }
        Assertions.Check(rig.Gestures.BeginGroup([PoseFixture.Key], yields: true, yieldCommit: Keep), "an import's preview opens");
        Assertions.Check(rig.Api.GetPoseJson(You).Result.IsOk && rig.Api.GetModelTransform(You).Result.IsOk && rig.Gestures.Group is { Yields: true } && kept == 0,
            "an open preview: the pose read and the model read answer, the preview left open");
        Assertions.Check(rig.Api.ResetPose(You).IsOk && rig.Gestures.Group == null && kept == 1, "a change keeps the preview first, then runs");
        rig.Game.Busy = "A scene is loading.";
        var busy = rig.Api.LoadPoseJson(You, SampleJson, 7);
        Assertions.Check(busy.Code == PoseApiCode.Busy && busy.Reason == "A scene is loading." && rig.Api.GetPoseJson(You).Result.IsOk,
            "the game side's busy (a model edit, a scene load) refuses changes with its reason, not the pose read");
        Assertions.Check(rig.Steps == 0 && rig.Edits() == 0 && rig.Transforms.Count == 0, "nothing changed");

        rig.Game.Busy = null;
        rig.Frame();
        Assertions.Check(rig.Gestures.BeginGroup([PoseFixture.Key], yields: true, yieldCommit: Keep) &&
                         rig.Api.SetModelTransform(You, Vector3.One, Quaternion.Identity, Vector3.One).IsOk && rig.Gestures.Group == null && kept == 2,
            "a model transform set keeps the preview first, then runs");
    }

    static void LoadArgumentsChecked()
    {
        var rig = new Rig();
        rig.Frame();
        Assertions.Check(Load(rig, json: null) == PoseApiCode.InvalidArgument && Load(rig, json: "") == PoseApiCode.InvalidArgument &&
                         Load(rig, json: "   ") == PoseApiCode.InvalidArgument, "no JSON: InvalidArgument");
        Assertions.Check(Load(rig, json: new string(' ', PoseFiles.MaximumBytes) + "{}") == PoseApiCode.InvalidArgument, "JSON over the size limit: InvalidArgument");
        Assertions.Check(Load(rig, parts: 0) == PoseApiCode.InvalidArgument && Load(rig, parts: 8) == PoseApiCode.InvalidArgument &&
                         Load(rig, parts: 15) == PoseApiCode.InvalidArgument && Load(rig, parts: -1) == PoseApiCode.InvalidArgument, "no part, or unknown option bits: InvalidArgument");
        Assertions.Check(Load(rig, json: "{not json") == PoseApiCode.InvalidJson && Load(rig, json: "{}") == PoseApiCode.InvalidJson &&
                         Load(rig, json: "[]") == PoseApiCode.InvalidJson && Load(rig, json: """{"Bones":{}}""") == PoseApiCode.InvalidJson &&
                         Load(rig, json: @"C:\poses\a.pose") == PoseApiCode.InvalidJson, "text that isn't a pose's JSON (a file path included): InvalidJson");
        Assertions.Check(rig.Game.CopiedCalls == 0 && rig.Game.File == null && rig.Steps == 0 && rig.Edits() == 0 && rig.Gestures.Group == null,
            "every bad argument is refused before the actor's copies are asked for, and changes nothing");
    }

    static void LoadIsOneUndoStep()
    {
        var rig = new Rig();
        rig.Game.CopiedNow = false;
        Assertions.Check(Load(rig) == PoseApiCode.NotCopiedYet && rig.Game.CopiedCalls == 1 && rig.Game.File == null, "not copied yet: NotCopiedYet, nothing planned");
        rig.Game.CopiedNow = true;
        Assertions.Check(Load(rig) == PoseApiCode.NotCopiedYet && rig.Gestures.Group == null && rig.Steps == 0,
            "copies said ready but none from the writer's latest frame: NotCopiedYet, no group left open");
        rig.Frame();
        var loaded = rig.Api.LoadPoseJson(You, SampleJson, (int)PoseLoadParts.Rotation);
        Assertions.Check(loaded.IsOk && rig.Steps == 1 && rig.Edits() > 0 && rig.Gestures.Group == null, "a load: Ok, exactly one undo step, the edits in, no group left open");
        var options = rig.Game.Options!;
        Assertions.Check(options is { Rotation: true, Position: false, Scale: false, Mode: ImportMode.All, FaceGuard: true, Weapons: true, Prop: true, Ornament: true, ModelTransform: false }
                         && options.LeftOut.Length == 0 && rig.Game.File!.Bones.ContainsKey("j_kosi"), "rotation only: the options the plan gets, every bone, the weapons, no actor transform");
        rig.Frame();
        Assertions.Check(Load(rig, parts: 6) == PoseApiCode.Ok && rig.Game.Options is { Rotation: false, Position: true, Scale: true } && rig.Steps == 2,
            "position and scale: the next load is the next single step");
        Assertions.Check(rig.Gestures.Undo(You) && rig.Steps == 1 && rig.Gestures.Undo(You) && rig.Edits() == 0, "each load undoes as one step");
        rig.Frame();
        rig.Game.Plan = new PoseLoadPlan([PoseFixture.Key], (_, _, current) => current);
        var same = rig.Api.LoadPoseJson(You, SampleJson, 7);
        Assertions.Check(same.IsOk && same.Reason.Contains("no undo step") && rig.Steps == 0, "a load that changes nothing: Ok, no undo step");
        rig.Frame();
        rig.Game.Plan = new PoseLoadPlan([PoseFixture.Key], (_, _, _) => null);
        Assertions.Check(Load(rig) == PoseApiCode.NotCopiedYet && rig.Gestures.Group == null && rig.Steps == 0 && rig.Edits() == 0,
            "a target that can't be built: the group cancelled, NotCopiedYet");
        rig.Game.Plan = null;
        Assertions.Check(Load(rig) == PoseApiCode.Failed && rig.Steps == 0, "no plan: Failed");
        rig.Game.Plan = new PoseLoadPlan([], (_, _, current) => current);
        Assertions.Check(Load(rig) == PoseApiCode.Failed && rig.Gestures.Group == null, "a plan with no partial: Failed");

        // The face bones a load writes hold no expression weight after, in its step; the others keep theirs.
        var face = new Rig();
        face.Frame();
        var smile = ExpressionData.IndexOf("SmileL");
        var weights = ExpressionWeights.Of(801, 7, [.. ExpressionData.Ids.Select(id => id == "SmileL" ? 1f : 0f)]);
        face.Weights.Restore(You, weights);
        face.Game.Plan = TurnHand(0.4f) with { Face = new HashSet<string>(StringComparer.Ordinal) { "j_f_dlip_02_l" } };
        Assertions.Check(Load(face) == PoseApiCode.Ok && face.Weights.Get(You) is { } after && after.At(smile, "j_f_dlip_02_l") == 0 && after.At(smile, "j_f_ulip_02_l") == 1 &&
                         after.Weights[smile] == 1 && face.Steps == 1, "a load writing one face bone: it holds 0, the slider and its other bones 1, one step");
        Assertions.Check(face.Gestures.Undo(You) && face.Weights.Get(You) == weights && face.Gestures.Redo(You) && face.Weights.Get(You)!.At(smile, "j_f_dlip_02_l") == 0,
            "its undo brings the bone's weight back, its redo takes it again");
        Assertions.Check(face.Api.ResetPose(You).IsOk && face.Weights.Get(You) == null && face.Gestures.Undo(You) && face.Weights.Get(You)!.At(smile, "j_f_dlip_02_l") == 0,
            "the IPC reset takes every weight, its undo brings them back");
    }

    static readonly ImmutableArray<BoneCategory> Categories = BoneCategories.Load();

    /// <summary>
    /// A load puts the body (n_hara) where the file has it in model space, and every bone below it with it, also when the file's body sits
    /// within a few centimetres of its rest place and the frozen animation moved it elsewhere (measured in game 2026-12-15: a standing pose's
    /// n_hara 5 mm from rest was dropped, so the whole body stayed 70 mm off). Through the real planning (<see cref="ImportChoice.Plan"/> and
    /// <see cref="ImportChoice.Target"/>, as <c>PoseIpc.PlanLoad</c>), on the fixture with the hips renamed n_hara.
    /// </summary>
    static void LoadTakesTheBodysPlace()
    {
        const int Body = PoseFixture.Hips;
        string[] names = [.. PoseFixture.Names.Select((name, b) => b == Body ? "n_hara" : name)];
        // Unscaled bones, the root at the origin and the body standing 1 m up, as on a real skeleton.
        var reference = PoseFixture.Locals().Select(local => local with { Scale = Vector3.One }).ToArray();
        reference[PoseFixture.Root] = MotionTransform.Identity;
        reference[Body] = new MotionTransform(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One);
        // The file: other turns, the body 5 mm from rest and tilted a little (the hips facing with it), every other bone at its rest offset.
        var turns = PoseFixture.Locals(13);
        var fileLocals = reference.Select((local, b) => local with { Rotation = turns[b].Rotation }).ToArray();
        fileLocals[PoseFixture.Root] = MotionTransform.Identity;
        fileLocals[Body] = new MotionTransform(new Vector3(0, 0.995f, -0.0005f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.0575f), Vector3.One);
        fileLocals[PoseFixture.Spine] = fileLocals[PoseFixture.Spine] with { Rotation = reference[PoseFixture.Spine].Rotation };
        var fileModel = PoseFixture.Model(fileLocals);
        var json = Encoding.UTF8.GetString(PoseFiles.Write(new PoseFile("Test",
            names.Select((name, b) => (name, fileModel[b])).ToImmutableDictionary(bone => bone.name, bone => bone.Item2, StringComparer.Ordinal))));

        // The pose loaded on a frozen frame of other turns whose body stands at basePlace; the writer's next final pose.
        MotionTransform[] Loaded(Vector3 basePlace)
        {
            var frame = PoseFixture.Locals(5);
            var baseLocals = reference.Select((local, b) => local with { Rotation = frame[b].Rotation }).ToArray();
            baseLocals[PoseFixture.Root] = MotionTransform.Identity;
            baseLocals[Body] = baseLocals[Body] with { Position = basePlace };
            var partial = PoseFixture.Partial(reference, names);
            var skeleton = new Skeleton();
            skeleton.Set(partial);
            skeleton.Link();
            var rig = new Rig(partial, PoseFixture.Model(baseLocals));
            rig.Game.Planner = (file, options) =>
            {
                var plan = ImportChoice.Plan(ImportSource.Of(file, "IPC"), options, skeleton, [], Categories, _ => null, true);
                return new PoseLoadPlan([PoseFixture.Key], (key, part, current) => ImportChoice.Target(plan, key.Slot, part, current));
            };
            rig.Frame();
            Assertions.Check(rig.Api.LoadPoseJson(You, json, 7).IsOk && rig.Steps == 1, "the load: Ok, one undo step");
            rig.Frame();
            return rig.Captures.Latest(PoseFixture.Key)!.Final;
        }

        bool Lands(MotionTransform[] final) => Enumerable.Range(0, names.Length)
            .All(b => PoseFixture.Near(final[b].Position, fileModel[b].Position) && PoseFixture.Near(final[b].Rotation, fileModel[b].Rotation, 1e-5f));
        var far = Loaded(new Vector3(0, 0.935f, 0.037f));
        Assertions.Check(PoseFixture.Near(far[Body].Position, fileModel[Body].Position),
            $"the body lands on the file's place, not the frozen frame's 70 mm away (at {far[Body].Position}, the file's {fileModel[Body].Position})");
        Assertions.Check(PoseFixture.Near(far[PoseFixture.Hand].Position, fileModel[PoseFixture.Hand].Position) && Lands(far),
            "every bone below it lands on the file's model-space place and turn");
        var near = Loaded(new Vector3(0, 1.005f, 0));
        Assertions.Check(PoseFixture.Near(near[Body].Position, fileModel[Body].Position) && Lands(near),
            "a frozen frame whose body is only 10 mm from the file's: the file's place all the same");
    }

    static void ResetIsOneUndoStep()
    {
        var rig = new Rig();
        rig.Frame();
        rig.Store.Set(new BoneKey(202, SkeletonSlot.Body, 0, "j_kao"), new BoneOffset(Vector3.UnitY, Quaternion.Identity, Vector3.Zero));
        Assertions.Check(Load(rig) == PoseApiCode.Ok && rig.Api.SetModelTransform(You, new Vector3(4, 0, 0), Quaternion.Identity, Vector3.One).IsOk && rig.Steps == 2,
            "201 has a loaded pose and a model transform, two steps");
        var edits = rig.Edits();
        var reset = rig.Api.ResetPose(You);
        Assertions.Check(reset.IsOk && rig.Steps == 3 && rig.Edits() == 0 && rig.Transforms.Get(You) == null && rig.Transforms.Waiting(You) == rig.Game.Game,
            "the reset drops the edits and the override as one step, the original queued to be written back");
        Assertions.Check(rig.Edits(202) == 1, "another actor's edits stay");
        Assertions.Check(rig.Gestures.Undo(You) && rig.Steps == 2 && rig.Edits() == edits && rig.Transforms.Get(You)?.Value.Position == new Vector3(4, 0, 0),
            "one undo puts the edits and the model transform back together");
        Assertions.Check(rig.Api.ResetPose(You).IsOk && rig.Steps == 3, "reset again");
        var nothing = rig.Api.ResetPose(You);
        Assertions.Check(nothing.IsOk && nothing.Reason.Contains("Nothing") && rig.Steps == 3, "nothing left to reset: Ok, no undo step");
        Assertions.Check(rig.Api.ResetPose(202).IsOk && rig.Edits(202) == 0 && rig.History.UndoCount(202) == 1, "a reset of 202 alone is one step on 202");
    }

    static void ModelTransformIsOneUndoStep()
    {
        var rig = new Rig();
        var (read, now) = rig.Api.GetModelTransform(You);
        Assertions.Check(read.IsOk && now == rig.Game.Game && read.Reason.Contains("game"), "the model read gives where the game has the actor");
        Assertions.Check(rig.Api.SetModelTransform(You, new Vector3(float.NaN, 0, 0), Quaternion.Identity, Vector3.One).Code == PoseApiCode.InvalidArgument &&
                         rig.Api.SetModelTransform(You, Vector3.Zero, Quaternion.Identity, new Vector3(1, 0, 1)).Code == PoseApiCode.InvalidArgument &&
                         rig.Api.SetModelTransform(You, Vector3.Zero, default, Vector3.One).Code == PoseApiCode.InvalidArgument &&
                         rig.Api.SetModelTransform(You, Vector3.Zero, Quaternion.Identity, new Vector3(float.PositiveInfinity)).Code == PoseApiCode.InvalidArgument,
            "a position not finite, a scale of zero, a rotation of no length, an infinite scale: InvalidArgument");
        Assertions.Check(rig.Steps == 0 && rig.Transforms.Count == 0, "and nothing set");
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1);
        var set = rig.Api.SetModelTransform(You, new Vector3(5, 6, 7), turn, new Vector3(2));
        Assertions.Check(set.IsOk && rig.Steps == 1 && rig.Transforms.Get(You)?.Value == new ActorTransform(new Vector3(5, 6, 7), turn, new Vector3(2)).Normalized(),
            "a set: Ok, one undo step, the override");
        Assertions.Check(rig.Api.GetModelTransform(You) is ({ IsOk: true } result, { } back) && back.Position == new Vector3(5, 6, 7) && result.Reason.Contains("Instant Pose"),
            "the model read gives the override");
        var again = rig.Api.SetModelTransform(You, new Vector3(5, 6, 7), turn, new Vector3(2));
        Assertions.Check(again.IsOk && again.Reason.Contains("no undo step") && rig.Steps == 1, "the same transform again: Ok, no undo step");
        rig.Game.RefuseModel = true;
        Assertions.Check(rig.Api.SetModelTransform(You, Vector3.One, Quaternion.Identity, Vector3.One).Code == PoseApiCode.Failed && rig.Steps == 1, "the game refusing: Failed, no step");
        Assertions.Check(rig.Gestures.Undo(You) && rig.Transforms.Get(You) == null, "one undo takes the override away");
    }

    static void PoseJsonRead()
    {
        var rig = new Rig();
        rig.Game.CopiedNow = false;
        Assertions.Check(rig.Api.GetPoseJson(You) is ({ Code: PoseApiCode.NotCopiedYet }, null) && rig.Game.CopiedCalls == 1, "not copied yet: NotCopiedYet, no JSON");
        rig.Game.CopiedNow = true;
        Assertions.Check(rig.Api.GetPoseJson(You) is ({ IsOk: true }, SampleJson), "copied: Ok with the game side's JSON");
        rig.Game.Json = null;
        Assertions.Check(rig.Api.GetPoseJson(You) is ({ Code: PoseApiCode.Failed, Reason: "no pose" }, null), "the game side can't make it: Failed with its reason");
    }

    static void SwitchOffRefuses()
    {
        var rig = new Rig();
        rig.Frame();
        Assertions.Check(Load(rig) == PoseApiCode.Ok && rig.Steps == 1, "on: a load goes through");
        rig.Enabled = false;
        rig.Frame();
        Assertions.Check(Every(All(rig, You), PoseApiCode.Disabled) && rig.Steps == 1 && rig.Transforms.Count == 0 && !rig.Api.IsReady,
            "switched off: every call refused, nothing changed");
        rig.Enabled = true;
        Assertions.Check(rig.Api.ResetPose(You).IsOk && rig.Steps == 2 && rig.Api.IsReady, "on again: calls go through");
    }

    static void FailuresStayInside()
    {
        var rig = new Rig();
        rig.Frame();
        rig.Game.Throw = new InvalidOperationException("boom");
        var failed = rig.Api.LoadPoseJson(You, SampleJson, 7);
        var read = rig.Api.GetPoseJson(You);
        Assertions.Check(failed.Code == PoseApiCode.Failed && failed.Reason.Contains("boom") && read.Result.Code == PoseApiCode.Failed && rig.Logged.Count == 2,
            "a game side that throws: Failed with the message, logged, nothing thrown to the caller");
        rig.Game.Throw = null;
        rig.Game.Plan = new PoseLoadPlan([PoseFixture.Key], (_, _, _) => throw new InvalidOperationException("target"));
        var thrown = rig.Api.LoadPoseJson(You, SampleJson, 7);
        Assertions.Check(thrown.Code == PoseApiCode.Failed && rig.Gestures.Group == null && rig.Steps == 0 && rig.Edits() == 0,
            "a target that throws inside the group: Failed, the group cancelled, nothing changed");
    }
}
