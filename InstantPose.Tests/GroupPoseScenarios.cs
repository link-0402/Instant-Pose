using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// Group poses: the file's round trip and refusals, places at any yaw, tilt and heel height, who takes which pose with a swap, and a load on
/// several actors as one undo step for all of them (through the real gestures, edits, history and transforms).
/// </summary>
internal static class GroupPoseScenarios
{
    private const ushort MiqoF = 801;
    private const float Millimetre = 0.001f;

    private static readonly ImmutableArray<BoneCategory> Categories = BoneCategories.Load();

    public static void Run()
    {
        Scenarios.Run(RoundTrip);
        Scenarios.Run(HostileFiles);
        Scenarios.Run(PlacesAtAnyYaw);
        Scenarios.Run(Assigning);
        Scenarios.Run(LoadAndUndo);
        Scenarios.Run(UndoWithAMemberGone);
        Scenarios.Run(LaterEditsStay);
        Scenarios.Run(OverlappingLoads);
        Scenarios.Run(BarredMember);
        Scenarios.Run(AllOrNone);
        Scenarios.Run(FinalRefusal);
        Scenarios.Run(NoBody);
        Scenarios.Run(LoadRefusals);
        Scenarios.Run(FaceLeftAlone);
        Scenarios.Run(OtherBody);
        Scenarios.Run(Library);
    }

    // ---- Fixtures ----

    private static readonly string[] FaceNames = ["j_kao", "j_f_face", "j_f_mayu_l"];

    private static MotionTransform[] Rest(int seed, int count)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(_ => new MotionTransform(PoseFixture.RandomVector(random, 0.3f), PoseFixture.RandomTurn(random, 0.5f), Vector3.One))];
    }

    private static Skeleton Body(int seed = 1)
    {
        var skeleton = new Skeleton();
        skeleton.Set(PoseFixture.Partial(Rest(seed, PoseFixture.Names.Length)));
        skeleton.Set(PartialSkeleton.Build(1, new PartialIdentity(2, 0x200, FaceNames.Length), "face.sklb", FaceNames, [-1, 0, 1], PoseFixture.Head, 0, Rest(seed + 50, FaceNames.Length)));
        skeleton.Link();
        return skeleton;
    }

    private static MotionTransform[] Model(PartialSkeleton partial, MotionTransform[] locals) => MotionMath.ModelSpace(partial.Description!, locals);

    /// <summary>A pose on <paramref name="body"/> with every bone turned and moved, by name in model space.</summary>
    private static PoseFile Pose(Skeleton body, int seed)
    {
        var bones = ImmutableDictionary.CreateBuilder<string, MotionTransform>(StringComparer.Ordinal);
        foreach (var partial in body.Partials)
        {
            var model = Model(partial!, Rest(seed + partial!.Index, partial.Bones.Length));
            for (var b = 0; b < model.Length; b++)
                bones.TryAdd(partial.Bones[b].Name, model[b]);
        }
        return new PoseFile("Test", bones.ToImmutable()) { RaceSexId = "801", Author = "Somebody Secret", Description = "Hidden", Tags = ["tagged"] };
    }

    private static ExpressionWeights Weights()
    {
        var weights = new float[ExpressionData.Ids.Length];
        weights[0] = 0.25f;
        weights[^1] = 1;
        // An adjusted expression under the sliders. Only bones with an actual change count as worn.
        var face = NamedFaceCatalog.Load().Find("ahegao-slappy")!;
        var worn = new WornFace(face, null, false, 1.25f).Adjust(FaceAdjustment.Blend, .5f);
        return ExpressionWeights.Of(MiqoF, 3, weights)! with
        {
            Worn = worn with
            {
                Bones = worn.Changes.Where(bone => bone.Value != MotionTransform.Identity)
                    .ToImmutableSortedDictionary(bone => bone.Key, bone => new WornBone(WornFaces.At(bone.Value, worn.Strength)), StringComparer.Ordinal),
            },
        };
    }

    private static GroupStand Stand(Random random, float tilt = 0) => new(
        new ActorTransform(new Vector3(PoseFixture.Between(random, -900, 900), PoseFixture.Between(random, -50, 50), PoseFixture.Between(random, -900, 900)),
            ScenePlacement.Turn(PoseFixture.Between(random, -MathF.PI, MathF.PI)) * PoseFixture.RandomTurn(random, tilt), Vector3.One),
        new Vector3(0, PoseFixture.Between(random, 0, 0.12f), 0));

    private static GroupPose Group(int people, bool weights = true, int seed = 10)
    {
        var random = new Random(seed);
        var body = Body();
        var first = Stand(random);
        return GroupPoses.Of([.. Enumerable.Range(0, people).Select(i => (Pose(body, seed + i * 7), weights ? Weights() : null,
            (IReadOnlyDictionary<int, string>?)body.Rests(),
            i == 0 ? first : first with { Drawn = first.Drawn with { Position = first.Drawn.Position + PoseFixture.RandomVector(random, 1.5f), Rotation = ScenePlacement.Turn(i * 1.3f) } }))],
            Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4]));
    }

    private static byte[] Bytes(GroupPose group) => GroupPoses.Write(group, out var problem) ?? throw new InvalidDataException(problem);

    private static float Degrees(Quaternion a, Quaternion b)
    {
        var turn = Quaternion.Normalize(Quaternion.Conjugate(Quaternion.Normalize(a)) * Quaternion.Normalize(b));
        return 2 * MathF.Atan2(new Vector3(turn.X, turn.Y, turn.Z).Length(), MathF.Abs(turn.W)) * 180 / MathF.PI;
    }

    // ---- The file ----

    private static void RoundTrip()
    {
        var group = Group(3);
        var bytes = Bytes(group);
        var read = GroupPoses.Read(bytes);
        Assertions.Check(read is { Group: not null, Problem: null }, $"a group pose reads back ({read.Problem})");
        if (read.Group is not { } back)
            return;
        // Rotations are made unit ones again at each write, so the last digit may differ.
        Assertions.Check(back.People.Zip(group.People).All(pair => pair.First.Pose.Bones.All(bone => PoseFixture.Near(bone.Value, pair.Second.Pose.Bones[bone.Key]))),
            "every bone comes back");
        Assertions.Check(back.People.Count == 3 && back.Image == group.Image && back.People.Zip(group.People).All(pair =>
                pair.First.Spot == pair.Second.Spot && pair.First.Turn == pair.Second.Turn && ExpressionWeights.Same(pair.First.Expressions, pair.Second.Expressions) &&
                pair.First.Rests!.OrderBy(rest => rest.Key).SequenceEqual(pair.Second.Rests!.OrderBy(rest => rest.Key)) && pair.First.Pose.Bones.Count == pair.Second.Pose.Bones.Count),
            "the people in order with their places, poses, weights and rest poses, and the thumbnail");
        Assertions.Check(back.People[0].Spot == Vector3.Zero && GroupPoses.BodyLabel(back.People[0].Pose) == "Miqo'te F", "the first person is the centre, the race a hint");
        var text = Encoding.UTF8.GetString(bytes);
        Assertions.Check(!text.Contains("Somebody Secret") && !text.Contains("Hidden") && !text.Contains("tagged"), "a pose's author, description and tags aren't in the file");
        Assertions.Check(GroupPoses.Read([0xEF, 0xBB, 0xBF, .. bytes]).Group != null, "a byte order mark is skipped");

        var temp = Path.Combine(Path.GetTempPath(), $"group-pose-{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var path = Path.Combine(temp, "Hug.ipgroup");
            Assertions.Check(GroupPoses.Save(path, group) == null && GroupPoses.ReadFile(path).Group?.People.Count == 3 && Directory.GetFiles(temp).Length == 1,
                "saved whole, with no temporary file left");
            Assertions.Check(GroupPoses.Save(Path.Combine(temp, "a?.ipgroup"), group) != null && GroupPoses.ReadFile(Path.Combine(temp, "gone.ipgroup")).Problem != null,
                "a bad name and a missing file say so");
            Assertions.Check(GroupPoses.TestPathProblem(path, Path.GetTempPath()) == null && GroupPoses.TestPathProblem(Path.Combine(temp, "a.pose"), Path.GetTempPath()) != null &&
                             GroupPoses.TestPathProblem(@"C:\a.ipgroup", temp) != null, "a Bridge test keeps to group poses in the temp folder");
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }

    private static void HostileFiles()
    {
        var good = Bytes(Group(2));
        void Refused(string what, Action<JsonObject> change)
        {
            var root = JsonNode.Parse(good)!.AsObject();
            change(root);
            var read = GroupPoses.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
            Assertions.Check(read is { Group: null, Problem.Length: > 0 }, $"refused: {what} ({read.Problem})");
        }
        static JsonObject Person(JsonObject root, int index) => root["People"]![index]!.AsObject();

        Refused("another type", root => root["TypeName"] = "Instant Pose Scene");
        Refused("a newer version", root => root["Version"] = 2);
        Refused("no people", root => root.Remove("People"));
        Refused("people that aren't an array", root => root["People"] = "two");
        Refused("one person", root => root["People"]!.AsArray().RemoveAt(1));
        Refused("nine people", root =>
        {
            for (var i = 0; i < 7; i++)
                root["People"]!.AsArray().Add(Person(root, 1).DeepClone());
        });
        Refused("a person that isn't an object", root => root["People"]![1] = 5);
        Refused("a person without a pose", root => Person(root, 1)["Pose"] = null);
        Refused("a pose without bones", root => Person(root, 1)["Pose"]!["Bones"] = new JsonObject());
        Refused("a bone 5 km out", root => Person(root, 1)["Pose"]!["Bones"]!["j_te_l"]!["Position"] = "5000, 0, 0");
        Refused("a bone that isn't a number", root => Person(root, 1)["Pose"]!["Bones"]!["j_te_l"]!["Position"] = "NaN, 0, 0");
        Refused("a bone scaled out of all bounds", root => Person(root, 1)["Pose"]!["Bones"]!["j_te_l"]!["Scale"] = "1, 1e30, 1");
        Refused("too many bones", root =>
        {
            var bones = Person(root, 1)["Pose"]!["Bones"]!.AsObject();
            for (var i = 0; i <= GroupPoses.MaxBones; i++)
                bones[$"x{i}"] = bones["j_te_l"]!.DeepClone();
        });
        Refused("a place 200 m away", root => Person(root, 1)["Spot"] = new JsonArray(200, 0, 0));
        Refused("a place past a float", root => Person(root, 1)["Spot"] = new JsonArray(1e300, 0, 0));
        Refused("a place of two numbers", root => Person(root, 1)["Spot"] = new JsonArray(0, 0));
        Refused("a rotation of zero", root => Person(root, 1)["Turn"] = new JsonArray(0, 0, 0, 0));
        Refused("a rotation that isn't a unit one", root => Person(root, 1)["Turn"] = new JsonArray(0, 0, 0, 50));
        Refused("a first person off the centre", root => Person(root, 0)["Spot"] = new JsonArray(3, 0, 0));
        Refused("a first person turned off the centre", root => Person(root, 0)["Turn"] = new JsonArray(0, 1, 0, 0));
        Refused("an expression weight of 9", root => Person(root, 1)["Expressions"]!["Weights"]![ExpressionData.Ids[0]] = 9);
        Refused("an unknown expression", root => Person(root, 1)["Expressions"]!["Weights"]!["Wink"] = 1);
        Refused("rest poses that aren't hashes", root => Person(root, 1)["Rests"]!["0"] = "zz");

        var text = Encoding.UTF8.GetString(good);
        Assertions.Check(GroupPoses.Read(Encoding.UTF8.GetBytes(text.Replace("\"Version\":1", "\"Version\":1,\"Version\":1"))).Problem?.Contains("repeated") == true, "refused: a repeated key");
        Assertions.Check(GroupPoses.Read("[]"u8.ToArray()).Group == null && GroupPoses.Read("{"u8.ToArray()).Group == null && GroupPoses.Read([]).Group == null, "refused: what isn't an object");
        Assertions.Check(GroupPoses.Read(new byte[GroupPoses.MaximumBytes + 1]).Problem?.Contains("MB") == true, "refused: a file over the size");

        var picture = JsonNode.Parse(good)!.AsObject();
        picture["Image"] = "not a picture";
        Assertions.Check(GroupPoses.Read(Encoding.UTF8.GetBytes(picture.ToJsonString())).Group is { Image: null, People.Count: 2 }, "a bad thumbnail is left out alone");
        var group = Group(2);
        Assertions.Check(GroupPoses.Write(group with { People = [group.People[0]] }, out var one) == null && one != null &&
                         GroupPoses.Write(group with { People = [group.People[0], group.People[1] with { Spot = new Vector3(float.NaN) }] }, out var nan) == null && nan != null,
            "what a read refuses isn't written");
    }

    // ---- Places ----

    private static void PlacesAtAnyYaw()
    {
        var random = new Random(4);
        float worst = 0, worstTurn = 0, moved = 0;
        for (var round = 0; round < 200; round++)
        {
            // Half the rounds with everyone tilted, a lying actor included.
            var tilt = round % 2 == 0 ? 0 : 1.6f;
            var saved = Enumerable.Range(0, 3).Select(_ => Stand(random, tilt)).ToArray();
            for (var i = 1; i < 3; i++)
                saved[i] = saved[i] with { Drawn = saved[i].Drawn with { Position = saved[0].Drawn.Position + PoseFixture.RandomVector(random, 2) } };
            var pose = Pose(Body(), 1);
            var file = GroupPoses.Read(Bytes(GroupPoses.Of([.. saved.Select(stand => (pose, (ExpressionWeights?)null, (IReadOnlyDictionary<int, string>?)null, stand))], null)));
            if (file.Group is not { } group)
            {
                Assertions.Fail($"round {round}: {file.Problem}");
                return;
            }
            // Loaded anywhere else, on actors with heels of their own.
            var now = Enumerable.Range(0, 3).Select(_ => Stand(random)).ToArray();
            var origin = GroupPlaces.Origin(now[0]);
            var placed = now.Select((stand, i) => stand with { Drawn = GroupPlaces.Place(origin, group.People[i], stand) }).ToArray();
            moved = MathF.Max(moved, Vector3.Distance(placed[0].Drawn.Position, now[0].Drawn.Position));
            var (was, isNow) = (saved.Select(Grounded).ToArray(), placed.Select(Grounded).ToArray());
            for (var i = 0; i < 3; i++)
                for (var j = 0; j < 3; j++)
                {
                    // Seen from person i: where j stands and how it is turned.
                    var before = Vector3.Transform(was[j] - was[i], Quaternion.Conjugate(saved[i].Drawn.Rotation));
                    var after = Vector3.Transform(isNow[j] - isNow[i], Quaternion.Conjugate(placed[i].Drawn.Rotation));
                    worst = MathF.Max(worst, Vector3.Distance(before, after));
                    worstTurn = MathF.Max(worstTurn, Degrees(Quaternion.Conjugate(saved[i].Drawn.Rotation) * saved[j].Drawn.Rotation, Quaternion.Conjugate(placed[i].Drawn.Rotation) * placed[j].Drawn.Rotation));
                }
        }
        Assertions.Check(worst < Millimetre && worstTurn < 0.1f, $"the relative places come back within a millimetre and 0.1 degrees ({worst * 1000:0.000} mm, {worstTurn:0.000} degrees)");
        Assertions.Check(moved < Millimetre, $"the first actor stays where it stands ({moved * 1000:0.000} mm)");

        var turn = PoseFixture.RandomTurn(random, 1.2f);
        Assertions.Check(MathF.Abs(CameraMaths.Wrap(GroupPlaces.Yaw(ScenePlacement.Turn(2.5f) * turn) - GroupPlaces.Yaw(turn) - 2.5f)) < 1e-4f &&
                         GroupPlaces.Yaw(new Quaternion(1, 0, 0, 0)) == 0, "a turn about Y adds to the yaw whatever the tilt; upside down reads 0");

        static Vector3 Grounded(GroupStand stand) => ScenePlacement.Grounded(stand.Drawn.Position, stand.DrawOffset);
    }

    // ---- Who takes which pose ----

    private static void Assigning()
    {
        ActorId a = new(201, 1), b = new(202, 2), c = new(203, 3);
        var two = new GroupAssignment(2);
        two.Follow([]);
        Assertions.Check(two.Missing == 2 && GroupAssignment.MissingText(two.Missing) == "Pick 2 more actors in the actor list.", "nobody picked: it says how many are missing");
        two.Follow([a]);
        Assertions.Check(two.Missing == 1 && GroupAssignment.MissingText(two.Missing) == "Pick 1 more actor in the actor list.", "one picked: one missing");
        two.Follow([a, b]);
        Assertions.Check(two.Missing == 0 && GroupAssignment.MissingText(0) == null && two.Actors.SequenceEqual([a, b]), "two picked: in the order picked");
        two.Swap(0, 1);
        two.Follow([a, b]);
        Assertions.Check(two.Actors.SequenceEqual([b, a]), "a swap holds while the picks stay");
        two.Follow([c, a, b]);
        Assertions.Check(two.Actors.SequenceEqual([c, a]), "other picks start the order again, the first two taken");
    }

    // ---- Loading ----

    /// <summary>What an actor has, weights compared by what they hold: a redo may bring back another load's equal ones.</summary>
    private readonly record struct ActorState(string Edits, ActorTransform? Place, ExpressionWeights? Weights)
    {
        public bool Equals(ActorState other) => Edits == other.Edits && Place == other.Place && ExpressionWeights.Same(Weights, other.Weights);

        public override int GetHashCode() => Edits.GetHashCode();
    }

    /// <summary>The game's stand-in: every actor on the same synthetic body, its poses through the real gestures as <c>SceneLoading.ApplyPose</c> sends them.</summary>
    private sealed class Game : IGroupPoseGame
    {
        public readonly List<ActorId> Actors = [];
        public readonly Dictionary<int, Skeleton> Bodies = [];
        public readonly Dictionary<int, ActorTransform> Drawn = [];
        public readonly PoseCaptures Captures = new();
        public readonly EditStore Store = new();
        public readonly ActorTransforms Models = new();
        public readonly ExpressionStore Weights = new(_ => null);
        public readonly PoseHistory History;
        public readonly PoseGestures Gestures;
        public readonly List<int> Replaced = [];
        public readonly HashSet<int> Others = [];
        public int NotReadyFrames;
        public int? Refuses;
        // The actor that never takes its pose, and how often one was asked to take one.
        public int? Never;
        public int Applied;
        public int Stopped;

        public Game(int actors, int bodySeed = 1)
        {
            History = new PoseHistory(Models, Weights);
            Gestures = new PoseGestures(Store, History, Captures, Models, Weights) { Barred = Others.Contains };
            Gestures.Changed += change =>
            {
                if (change.Change == GestureChange.Replaced)
                    Replaced.Add(change.ObjectIndex);
            };
            var random = new Random(99);
            for (var i = 0; i < actors; i++)
            {
                var id = new ActorId(201 + i, 1000 + i);
                Actors.Add(id);
                Bodies[id.ObjectIndex] = Body(bodySeed);
                Drawn[id.ObjectIndex] = GroupPoseScenarios.Stand(random).Drawn;
            }
            Frame();
        }

        /// <summary>One writer frame over every actor.</summary>
        public void Frame()
        {
            Captures.Frame++;
            foreach (var (index, body) in Bodies)
                foreach (var partial in body.Partials)
                {
                    var key = new PartialKey(index, SkeletonSlot.Body, partial!.Index);
                    var capture = Captures.For(key, partial);
                    var basePose = Base(partial);
                    basePose.CopyTo(capture.Base, 0);
                    OffsetConverter.Apply(partial, basePose, PoseFixture.Stored(Store, key, partial)).CopyTo(capture.Final, 0);
                    capture.Frame = Captures.Frame;
                }
        }

        public static MotionTransform[] Base(PartialSkeleton partial) => Model(partial, Rest(500 + partial.Index, partial.Bones.Length));

        public MotionTransform[] Shown(int index, int partial)
        {
            var on = Bodies[index].Partial(partial)!;
            return OffsetConverter.Apply(on, Base(on), PoseFixture.Stored(Store, new PartialKey(index, SkeletonSlot.Body, partial), on));
        }

        public ActorTransform Place(int index) => Models.Get(index)?.Value ?? Drawn[index].Normalized();

        /// <summary>What the actor has now: its edits, place and weights.</summary>
        public ActorState State(int index) =>
            new(string.Join("|", Store.Snapshot.Where(edit => edit.Key.ObjectIndex == index).OrderBy(edit => edit.Key.ToString(), StringComparer.Ordinal)), Models.Get(index)?.Value, Weights.Get(index));

        /// <summary>Whether the actor is as it was before anything was loaded.</summary>
        public bool Untouched(int index) => Models.Get(index) == null && Weights.Get(index) == null && !Store.Snapshot.Any(edit => edit.Key.ObjectIndex == index);

        /// <summary>Whether the partial shows the pose's bones, places and turns; the face's from its root, which the head carries in the game.</summary>
        public bool Shows(int index, int partial, PoseFile pose)
        {
            var on = Bodies[index].Partial(partial)!;
            var shown = MotionMath.LocalSpace(on.Description!, Shown(index, partial));
            var file = MotionMath.LocalSpace(on.Description!, [.. on.Bones.Select(bone => pose.Bones[bone.Name])]);
            return Enumerable.Range(0, shown.Length).Where(b => partial == 0 || b > 0).All(b =>
                PoseFixture.Near(shown[b].Position, file[b].Position) && PoseFixture.Near(shown[b].Rotation, file[b].Rotation, 1e-5f));
        }

        public void Leave(int index)
        {
            Actors.RemoveAll(actor => actor.ObjectIndex == index);
            Bodies.Remove(index);
            Store.ClearActor(index);
            Gestures.Drop(index);
            History.Clear(index);
            Weights.Clear(index);
            Models.Forget(index);
        }

        /// <summary>An edit of the user's on the actor: one bone turned.</summary>
        public void Edit(int index, float turn = 0.8f)
        {
            var key = new PartialKey(index, SkeletonSlot.Body, 0);
            Assertions.Check(Gestures.Begin(key) && Gestures.Update(pose => PoseTargets.Turned(Bodies[index].Partial(0)!, pose, PoseFixture.Arm, Quaternion.CreateFromAxisAngle(Vector3.UnitX, turn))) &&
                             Gestures.End(), $"an edit on actor {index}");
            Frame();
        }

        public bool InGPose { get; set; } = true;

        public string? Refusal { get; set; }

        public bool Tracked(ActorId actor) => Actors.Contains(actor);

        public bool Theirs(ActorId actor) => Others.Contains(actor.ObjectIndex);

        public GroupStand? Stand(ActorId actor) => new GroupStand(Place(actor.ObjectIndex), new Vector3(0, 0.05f, 0));

        Skeleton? IGroupPoseGame.Body(ActorId actor) => Bodies.GetValueOrDefault(actor.ObjectIndex);

        public bool PoseReady(ActorId actor) => NotReadyFrames <= 0;

        public (bool Retry, string? Problem) ApplyPose(ActorId actor, ScenePose pose, ImportOptions options)
        {
            Applied++;
            var body = Bodies[actor.ObjectIndex];
            var plan = ImportChoice.Plan(pose.Pose!, options with { EveryPositionOf = pose.Every }, body, [], Categories);
            if (!Gestures.BeginGroup([.. body.Partials.Select(partial => new PartialKey(actor.ObjectIndex, SkeletonSlot.Body, partial!.Index))]))
                return (true, null);
            foreach (var member in Gestures.Group!.Members)
                Gestures.Update(member.Key, current => ImportChoice.Target(plan, member.Partial, current));
            if (Refuses == actor.ObjectIndex)
                return (true, null);
            if (ExpressionSliders.ImportWrites(plan, body).Count > 0)
                Gestures.SetExpressions(actor.ObjectIndex, pose.Expressions);
            if (pose.Model is { } model)
                Models.Set(actor.ObjectIndex, Drawn[actor.ObjectIndex], model);
            Gestures.EndGroup();
            // As a refused model transform: the pose is on by then.
            return (false, Never == actor.ObjectIndex ? "its model transform was refused" : null);
        }

        public bool Joint(Func<bool> change) => Gestures.Joint(change);

        public void StopWatching() => Stopped++;
    }

    private static GroupPoseLoader Loaded(Game game, GroupPose group, bool move = true, bool expressions = true, IReadOnlyList<ActorId>? actors = null)
    {
        var loader = new GroupPoseLoader(game);
        var refused = loader.Start(group, actors ?? game.Actors, move, expressions, "Hug");
        Assertions.Check(refused == null, $"the load starts ({refused})");
        loader.Tick();
        game.Frame();
        return loader;
    }

    private static void LoadAndUndo()
    {
        var game = new Game(3);
        var group = Group(3);
        var firstPlace = game.Place(201);
        game.NotReadyFrames = 1;
        var loader = new GroupPoseLoader(game);
        Assertions.Check(loader.Start(group, game.Actors, true, true, "Hug") == null && loader.Running, "the load starts");
        loader.Tick();
        Assertions.Check(loader.Running && game.Actors.All(actor => game.Untouched(actor.ObjectIndex)), "nothing changes until everyone's pose is copied");
        game.NotReadyFrames = 0;
        loader.Tick();
        game.Frame();
        Assertions.Check(!loader.Running && loader.Problem == null && loader.Message == "Loaded Hug." && game.Stopped == 1, $"then all are posed in one tick ({loader.Message}{loader.Problem})");
        Assertions.Check(game.Actors.All(actor => game.Shows(actor.ObjectIndex, 0, group.People[actor.ObjectIndex - 201].Pose) && game.Shows(actor.ObjectIndex, 1, group.People[actor.ObjectIndex - 201].Pose)),
            "each shows its own person's pose, face included");
        Assertions.Check(game.Actors.All(actor => ExpressionWeights.Same(game.Weights.Get(actor.ObjectIndex), Weights())), "with the expression weights");
        Assertions.Check(game.Place(201).IsApproximately(firstPlace) && game.Models.Get(201) == null, "the first actor isn't moved");
        var origin = GroupPlaces.Origin(new GroupStand(firstPlace, new Vector3(0, 0.05f, 0)));
        var (spot, turn) = GroupPlaces.Of(origin, game.Stand(game.Actors[2])!.Value);
        Assertions.Check(Vector3.Distance(spot, group.People[2].Spot) < Millimetre && Degrees(turn, group.People[2].Turn) < 0.1f, "the third stands in its place around the first");

        // One undo, from any member.
        game.Replaced.Clear();
        Assertions.Check(game.Gestures.Undo(202) && game.Actors.All(actor => game.Untouched(actor.ObjectIndex)), "one undo puts every member back, place and expression included");
        Assertions.Check(game.Replaced.Order().SequenceEqual([201, 202, 203]) && game.History.UndoCount(201) == 0 && game.History.RedoCount(203) == 1, "each is told of, with one step to redo");
        Assertions.Check(!game.Gestures.Undo(203), "there is nothing left to undo");
        game.Frame();
        Assertions.Check(game.Gestures.Redo(203) && game.Shows(201, 0, group.People[0].Pose) && game.Shows(202, 0, group.People[1].Pose) && game.Models.Get(202) != null, "one redo poses them all again");

        // Swapped actors take each other's pose.
        var swapped = new Game(2);
        var duo = Group(2);
        Loaded(swapped, duo, actors: [swapped.Actors[1], swapped.Actors[0]]);
        Assertions.Check(swapped.Shows(202, 0, duo.People[0].Pose) && swapped.Shows(201, 0, duo.People[1].Pose) && swapped.Models.Get(202) == null && swapped.Models.Get(201) != null,
            "swapped: each takes the other's pose, and the other actor is the centre");

        var still = new Game(2);
        Loaded(still, duo, move: false);
        Assertions.Check(still.Shows(202, 0, duo.People[1].Pose) && still.Models.Count == 0, "with moving off the poses load where the actors stand");
    }

    private static void UndoWithAMemberGone()
    {
        var game = new Game(3);
        Loaded(game, Group(3));
        game.Leave(202);
        Assertions.Check(game.Gestures.Undo(201) && game.Untouched(201) && game.Untouched(203), "a member gone: the others still go back");
        // Another actor takes its slot.
        game.Bodies[202] = Body();
        game.Frame();
        game.Edit(202);
        Assertions.Check(game.Gestures.Redo(203) && !game.Untouched(201) && game.History.UndoCount(202) == 1, "the next actor in its slot has no part in it");
    }

    private static void LaterEditsStay()
    {
        var game = new Game(3);
        Loaded(game, Group(3));
        var loaded = game.State(202);
        for (var i = 0; i < 40; i++)
            game.Edit(201, 0.1f + i * 0.02f);
        var edited = game.State(201);
        Assertions.Check(game.Gestures.Undo(202) && game.Untouched(202) && game.Untouched(203) && game.State(201) == edited, "undone on the second: the third goes back, the first, edited 40 times since, stays");
        Assertions.Check(game.History.UndoCount(201) == 41 && game.History.RedoCount(201) == 0 && game.Gestures.ChangedSince.SequenceEqual([201]), "with all its steps, and it is named as changed since");
        Assertions.Check(game.Gestures.Redo(202) && game.State(202) == loaded && game.State(201) == edited && game.History.UndoCount(201) == 41 && !game.Untouched(203),
            "redone on the second: it and the third as loaded, the first untouched");
        game.Frame();
        game.Edit(201);
        for (var i = 0; i < 41; i++)
            Assertions.Check(game.Gestures.Undo(201), "the first's own edits undo one by one");
        Assertions.Check(!game.Untouched(201) && game.State(202) == loaded, "alone");
        Assertions.Check(game.Gestures.Undo(201) && game.Gestures.ChangedSince.Count == 0 && game.Actors.All(actor => game.Untouched(actor.ObjectIndex)), "then the load on everyone");

        Assertions.Check(PoseGestures.UndoneText([]) == "Undone." && PoseGestures.UndoneText(["Lyra"]) == "Undone. Lyra was changed since and stays as is." &&
                         PoseGestures.UndoneText(["Lyra", "Wes"]) == "Undone. 2 actors were changed since and stay as they are.", "the status line says who stayed");
    }

    /// <summary>A and B loaded, then B and C: undone and redone from any actor in any order it ends where it started.</summary>
    private static void OverlappingLoads()
    {
        int[] all = [201, 202, 203];
        int walks = 0, wrong = 0, stuck = 0;
        for (var order = 0; order < 81; order++)
        {
            // Four actors to undo on, one after the other, in base three; then whatever is left, and the same for redo.
            int[] picks = [.. Enumerable.Range(0, 4).Select(i => all[order / (int)Math.Pow(3, i) % 3])];
            var game = new Game(3);
            Loaded(game, Group(2), actors: [game.Actors[0], game.Actors[1]]);
            Loaded(game, Group(2, seed: 30), actors: [game.Actors[1], game.Actors[2]]);
            var loaded = all.Select(game.State).ToArray();
            void Walk(Func<int, bool> step)
            {
                foreach (var index in picks)
                    step(index);
                foreach (var index in all.Concat(all))
                    step(index);
            }
            for (var round = 0; round < 2; round++)
            {
                walks++;
                Walk(game.Gestures.Undo);
                stuck += all.Count(index => game.History.UndoCount(index) > 0);
                wrong += all.Count(index => !game.Untouched(index));
                Walk(game.Gestures.Redo);
                stuck += all.Count(index => game.History.RedoCount(index) > 0);
                wrong += all.Zip(loaded).Count(pair => game.State(pair.First) != pair.Second);
            }
        }
        Assertions.Check(wrong == 0 && stuck == 0, $"overlapping loads undone and redone in {walks} orders end where they started ({wrong} actors wrong, {stuck} with steps left)");

        var one = new Game(3);
        Loaded(one, Group(2), actors: [one.Actors[0], one.Actors[1]]);
        Loaded(one, Group(2, seed: 30), actors: [one.Actors[1], one.Actors[2]]);
        var second = one.State(202);
        Assertions.Check(one.Gestures.Undo(201) && one.Untouched(201) && one.State(202) == second && one.Gestures.ChangedSince.SequenceEqual([202]), "undone on the first: the second, loaded on again since, stays");
        Assertions.Check(one.Gestures.Undo(203) && one.Untouched(203) && !one.Untouched(202) && one.State(202) != second, "undone on the third: the second goes back to the first load");
        Assertions.Check(one.Gestures.Undo(202) && one.Untouched(202) && one.Gestures.Redo(201) && !one.Untouched(202) && one.Untouched(203), "and with the first load again when that is redone");
    }

    private static void BarredMember()
    {
        var game = new Game(2);
        Loaded(game, Group(2));
        game.Others.Add(202);
        Assertions.Check(game.Gestures.Undo(201) && game.Untouched(201) && !game.Untouched(202) && game.History.UndoCount(202) == 1, "an actor another member took over since is left alone by the undo");
        Assertions.Check(new GroupPoseLoader(game).Start(Group(2), game.Actors, true, true, "Hug") == GroupPoseLoader.TheirActor, "and can't be loaded on");
    }

    private static void AllOrNone()
    {
        var game = new Game(3) { Refuses = 203 };
        var loader = Loaded(game, Group(3));
        Assertions.Check(loader.Running && game.Actors.All(actor => game.Untouched(actor.ObjectIndex)) && game.Gestures.Group == null &&
                         game.History.UndoCount(201) == 0 && game.History.RedoCount(201) == 0, "the last can't take its pose: everyone is put back with nothing to undo or redo");
        for (var i = 0; i < GroupPoseLoader.WaitFrames; i++)
            loader.Tick();
        Assertions.Check(!loader.Running && loader.Problem == GroupPoseLoader.NotReady && loader.Message == null && game.Actors.All(actor => game.Untouched(actor.ObjectIndex)),
            "it is tried again for a while, then says why");

        var threw = new Game(2);
        try
        {
            threw.Gestures.Joint(() =>
            {
                threw.ApplyPose(threw.Actors[0], new ScenePose(Group(2).People[0].Pose, null), new ImportOptions());
                throw new InvalidOperationException("mid load");
            });
        }
        catch (InvalidOperationException)
        {
        }
        Assertions.Check(threw.Untouched(201) && threw.History.UndoCount(201) == 0, "an error part of the way puts everyone back too");
        threw.Edit(201);
        threw.Edit(202);
        Assertions.Check(threw.Gestures.Undo(201) && !threw.Untouched(202), "and later edits aren't joined");
    }

    private static void FinalRefusal()
    {
        var game = new Game(2);
        // The first has a full history, the second one step to undo and one to redo; both have been moved before.
        for (var i = 0; i < PoseHistory.Limit; i++)
            game.Edit(201, 0.1f + i * 0.01f);
        game.Gestures.Undo(201);
        game.Models.Set(201, game.Drawn[201], game.Drawn[201] with { Position = game.Drawn[201].Position + Vector3.UnitX });
        game.History.PushModel(201, null, game.Models.Get(201));
        game.Edit(202);
        game.Edit(202, 0.3f);
        game.Gestures.Undo(202);
        game.Frame();
        var before = new[] { game.State(201), game.State(202) };
        game.Never = 202;
        var loader = Loaded(game, Group(2));
        Assertions.Check(!loader.Running && loader.Message == null && loader.Problem == "Nothing was loaded. Actor 2: its model transform was refused." && game.Applied == 2 && game.Stopped == 1,
            $"a refusal by the second: the load stops after one try and says why ({loader.Problem}, {game.Applied} applied)");
        Assertions.Check(game.State(201) == before[0] && game.State(202) == before[1], "both are as they were");
        Assertions.Check(game.History.UndoCount(201) == PoseHistory.Limit && game.History.RedoCount(202) == 1 && game.History.UndoCount(202) == 1, "with every step to undo and to redo");
        Assertions.Check(game.Gestures.Redo(202) && game.State(202) != before[1] && game.Gestures.Undo(202) && game.State(202) == before[1], "which still redo and undo");
        for (var i = 0; i < PoseHistory.Limit; i++)
            game.Gestures.Undo(201);
        Assertions.Check(game.Untouched(201) && game.History.RedoCount(201) == PoseHistory.Limit, "the oldest step of the full history included");
        game.Frame();
        loader = Loaded(game, Group(2));
        Assertions.Check(game.History.RedoCount(201) == PoseHistory.Limit && game.Untouched(201) && loader.Problem != null, "a refusal keeps a full stack to redo too");
    }

    private static void NoBody()
    {
        var game = new Game(2);
        var body = game.Bodies[202];
        var bare = new Skeleton();
        bare.Set(PartialSkeleton.Build(0, new PartialIdentity(1, 0x100, PoseFixture.Names.Length), "body.sklb", PoseFixture.Names, PoseFixture.Parents, -1, -1));
        bare.Link();
        game.Bodies[202] = bare;
        var loader = new GroupPoseLoader(game);
        loader.Start(Group(2), game.Actors, true, true, "Hug");
        loader.Tick();
        Assertions.Check(loader.Running && game.Applied == 0, "a body with no rest pose is waited for, with nobody changed");
        for (var i = 0; i < GroupPoseLoader.WaitFrames; i++)
            loader.Tick();
        Assertions.Check(!loader.Running && game.Applied == 0 && loader.Problem == "Nothing was loaded. Actor 2: it has no skeleton to pose.", $"then the load says who has none ({loader.Problem})");
        loader.Start(Group(2), game.Actors, true, true, "Hug");
        loader.Tick();
        game.Bodies[202] = body;
        game.Frame();
        loader.Tick();
        Assertions.Check(!loader.Running && loader.Problem == null && game.Applied == 2, "a body that comes in time is posed");
    }

    private static void LoadRefusals()
    {
        var game = new Game(2);
        var loader = new GroupPoseLoader(game);
        var group = Group(2);
        Assertions.Check(loader.Start(Group(3), game.Actors, true, true, "Trio") == "Pick 1 more actor in the actor list." && !loader.Running, "too few actors: it says how many are missing");
        Assertions.Check(loader.Start(group, [game.Actors[0], game.Actors[0]], true, true, "Hug") != null, "one actor can't take two poses");
        Assertions.Check(loader.Start(group, [game.Actors[0], new ActorId(202, 5)], true, true, "Hug") == GroupPoseLoader.Gone, "another actor at the index isn't the one picked");
        game.Refusal = "Finish the current edit first.";
        Assertions.Check(loader.Start(group, game.Actors, true, true, "Hug") == game.Refusal, "an edit under way is finished first");
        game.Refusal = null;

        game.NotReadyFrames = 1;
        Assertions.Check(loader.Start(group, game.Actors, true, true, "Hug") == null && loader.Start(group, game.Actors, true, true, "Hug") != null, "one load at a time");
        game.Leave(202);
        loader.Tick();
        Assertions.Check(!loader.Running && loader.Problem == GroupPoseLoader.Gone && game.Untouched(201), "an actor gone while it waits: nothing is loaded");

        var ended = new Game(2) { NotReadyFrames = 1 };
        var waiting = new GroupPoseLoader(ended);
        waiting.Start(group, ended.Actors, true, true, "Hug");
        ended.InGPose = false;
        waiting.Tick();
        Assertions.Check(!waiting.Running && ended.Stopped == 1 && ended.Untouched(201), "GPose's end stops it");
    }

    private static void FaceLeftAlone()
    {
        var game = new Game(2);
        var group = Group(2);
        game.Weights.Restore(202, ExpressionWeights.Of(MiqoF, 1, [.. Enumerable.Repeat(0.5f, ExpressionData.Ids.Length)]));
        var weights = game.Weights.Get(202);
        Loaded(game, group, expressions: false);
        Assertions.Check(game.Shows(202, 0, group.People[1].Pose), "with expressions off the body and the head take the pose");
        Assertions.Check(!game.Store.Snapshot.Any(edit => edit.Key.Partial == 1) && ExpressionWeights.Same(game.Weights.Get(202), weights), "and the face and its weights stay");
    }

    private static void OtherBody()
    {
        var other = Body(2);
        var person = Group(2).People[1];
        var (pose, options) = GroupPoseLoader.PoseOn(person, other, true);
        Assertions.Check(pose.Every is { Count: 0 } && pose.Expressions == null && options.ScaleOf == null && !options.Scale, "on another body and face: no position it didn't move, no weights, no scales");
        (pose, options) = GroupPoseLoader.PoseOn(person, Body(), true);
        Assertions.Check(pose.Every!.SetEquals([0, 1]) && ExpressionWeights.Same(pose.Expressions, person.Expressions) && options.ScaleOf!.SetEquals([1]) && !options.Scale && options.Position == true,
            "on the one it was saved on: every position however many moved, and the face's weights with its scales");
        (pose, options) = GroupPoseLoader.PoseOn(person with { Rests = new Dictionary<int, string> { [0] = "0011223344556677", [1] = person.Rests![1] } }, Body(), true);
        Assertions.Check(pose.Expressions == null && options is { Position: null, ScaleOf: null }, "the same face on another body: the import decides on positions, no weights");
        (pose, _) = GroupPoseLoader.PoseOn(person with { Rests = null }, Body(), true);
        Assertions.Check(pose.Every == null && pose.Expressions == null, "a file without rest poses: the plain import, no weights");
        var game = new Game(2, bodySeed: 2);
        var loader = Loaded(game, Group(2));
        Assertions.Check(loader.Message == "Loaded Hug. 2 actors have different bodies, so contact may be off.", $"the load says so ({loader.Message}{loader.Problem})");
    }

    // ---- The library ----

    private static void Library()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"group-library-{Guid.NewGuid():N}");
        var library = Path.Combine(temp, "Poses");
        Directory.CreateDirectory(Path.Combine(library, "Duos"));
        try
        {
            var hug = Path.Combine(library, "Duos", "Hug.ipgroup");
            Assertions.Check(GroupPoses.Save(hug, Group(2)) == null, "a group pose in a library folder");
            File.WriteAllBytes(Path.Combine(library, "Duos", "Hug.png"), [1]);
            File.WriteAllBytes(Path.Combine(library, "Duos", "Alone.pose"), PoseFiles.Write(Pose(Body(), 1)));
            File.WriteAllText(Path.Combine(library, "Duos", "Set.ipscene"), "{}");
            var state = new PoseLibraryState([library], [], [], () => { }, Path.Combine(temp, "AutoSaves"), also: GroupPoses.Extension);
            var listed = state.Listing(Path.Combine(library, "Duos"), "", false)(CancellationToken.None);
            Assertions.Check(listed.Select(entry => entry.Name).SequenceEqual(["Alone", "Hug"]) && listed[1].Group && !listed[0].Group && listed[1].Own?.EndsWith("Hug.png") == true,
                "it is listed beside the poses with its own thumbnail; scenes aren't");
            Assertions.Check(listed[0].Own == null && listed[0].Shared == null, "its thumbnail isn't its neighbours', the folder's only picture or not");
            Assertions.Check(state.Listing(null, "hug", false)(CancellationToken.None) is [{ Group: true }], "the search finds it");
            state.SetFavourite(hug);
            Assertions.Check(state.IsFavourite(hug) && state.Listing(library, "", true)(CancellationToken.None) is [{ Name: "Hug" }], "it can be a favourite");
            Assertions.Check(PoseLibrary.AllPoses(library, _ => true, CancellationToken.None) is [var only] && only.EndsWith("Alone.pose"), "a random pose is never a group's");
            Assertions.Check(new PoseLibraryState([library], [], [], () => { }, Path.Combine(temp, "AutoSaves"), SceneRecords.Extension).Listing(library, "hug", false)(CancellationToken.None).Count == 0,
                "the scene library doesn't list it");

            var counts = new GroupPeopleCounts();
            int? people = null;
            for (var tries = 0; tries < 500 && people == null; tries++)
            {
                people = counts.Get(hug, listed[1].Written);
                if (people == null)
                    Thread.Sleep(10);
            }
            Assertions.Check(people == 2, "its people are counted");
        }
        finally
        {
            Directory.Delete(temp, true);
        }
    }
}
