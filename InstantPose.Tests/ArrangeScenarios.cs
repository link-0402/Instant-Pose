using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The actor list's Arrange menu (<see cref="ActorArrange"/>): where each arrangement puts the actors and which way they face, actors on one spot, the
/// draw offset and a tilt kept, and the moves undone and redone as one step from any actor.
/// </summary>
internal static class ArrangeScenarios
{
    private const float Close = 1e-4f;

    public static void Run()
    {
        Scenarios.Run(Counts);
        Scenarios.Run(SwapPlaces);
        Scenarios.Run(LineUp);
        Scenarios.Run(SpaceEvenly);
        Scenarios.Run(Facing);
        Scenarios.Run(OnOneSpot);
        Scenarios.Run(DrawnPlaces);
        Scenarios.Run(OneUndoStep);
        Scenarios.Run(RefusedMove);
    }

    private static SceneOrigin At(float x, float y, float z, float yaw = 0) => new(new Vector3(x, y, z), yaw);

    private static SceneOrigin[] Places(Arrangement arrangement, params SceneOrigin[] now) => ActorArrange.Places(arrangement, now, new Vector3(0, 1.5f, 0));

    private static bool Same(SceneOrigin a, SceneOrigin b) => Vector3.Distance(a.Position, b.Position) < Close && MathF.Abs(CameraMaths.Wrap(a.Yaw - b.Yaw)) < Close;

    /// <summary>Whether the actor's front, +Z turned by its yaw, points at the spot, heights left out.</summary>
    private static bool Faces(SceneOrigin actor, Vector3 spot)
    {
        var to = spot - actor.Position;
        return Vector3.Dot(ScenePlacement.ToWorld(Vector3.UnitZ, actor.Yaw), Vector3.Normalize(to with { Y = 0 })) > 1 - 1e-5f;
    }

    static void Counts()
    {
        Assertions.Check(ActorArrange.Refusal(Arrangement.Swap, 1) != null && ActorArrange.Refusal(Arrangement.Swap, 2) == null && ActorArrange.Refusal(Arrangement.Swap, 3) != null,
            "a swap takes exactly two");
        Assertions.Check(new[] { Arrangement.LineUp, Arrangement.Space }.All(line => ActorArrange.Refusal(line, 2) != null && ActorArrange.Refusal(line, 3) == null),
            "a line takes three or more");
        Assertions.Check(new[] { Arrangement.FaceEachOther, Arrangement.SameFacing }.All(face => ActorArrange.Refusal(face, 1) != null && ActorArrange.Refusal(face, 2) == null) &&
                         ActorArrange.Refusal(Arrangement.FaceCamera, 0) != null && ActorArrange.Refusal(Arrangement.FaceCamera, 1) == null,
            "facing takes two, the camera one");
        Assertions.Check(Enum.GetValues<Arrangement>().All(arrangement => Places(arrangement).Length == 0), "nobody: nothing to place");
    }

    static void SwapPlaces()
    {
        SceneOrigin a = At(1, 0, 2, 0.5f), b = At(-3, 1, 4, -2);
        Assertions.Check(Places(Arrangement.Swap, a, b) is [var first, var second] && first == b && second == a, "each takes the other's spot, height and yaw");
    }

    static void LineUp()
    {
        // The ends are the second and the last; the others stand beside the line, at other heights.
        SceneOrigin[] now = [At(4, 1, 3, 1), At(0, 0, 0, 2), At(7, 2, -2, 3), At(10, 5, 0, -1)];
        var placed = Places(Arrangement.LineUp, now);
        Assertions.Check(Same(placed[0], At(4, 1, 0, 1)) && Same(placed[2], At(7, 2, 0, 3)), "the others step straight onto the line, height and yaw kept");
        Assertions.Check(Same(placed[1], now[1]) && Same(placed[3], now[3]), "the two furthest apart stay");
        var again = Places(Arrangement.LineUp, placed);
        Assertions.Check(again.Zip(placed).All(pair => Same(pair.First, pair.Second)), "lined up again, nobody moves");
        // Height counts for nothing: one high above the others isn't an end.
        var above = Places(Arrangement.LineUp, At(0, 0, 0), At(1, 50, 0.5f), At(3, 0, 0));
        Assertions.Check(Same(above[0], At(0, 0, 0)) && Same(above[2], At(3, 0, 0)) && Same(above[1], At(1, 50, 0)), "the ends are the furthest apart on the ground");
    }

    static void SpaceEvenly()
    {
        SceneOrigin[] now = [At(9, 1, 3, 1), At(0, 0, 0, 2), At(1, 2, -2, 3), At(12, 5, 0, -1)];
        var placed = Places(Arrangement.Space, now);
        Assertions.Check(Same(placed[1], now[1]) && Same(placed[2], At(4, 2, 0, 3)) && Same(placed[0], At(8, 1, 0, 1)) && Same(placed[3], now[3]),
            "equal gaps in the order they stood along the line, the ends, heights and yaws kept");
        // Two abreast: in the order given.
        var abreast = Places(Arrangement.Space, At(0, 0, 0), At(5, 0, 1), At(5, 0, -1), At(9, 0, 0));
        Assertions.Check(Same(abreast[1], At(3, 0, 0)) && Same(abreast[2], At(6, 0, 0)), "two abreast: the one picked first comes first");
    }

    static void Facing()
    {
        SceneOrigin a = At(1, 0, 1, 2), b = At(4, 3, -2, 1);
        var two = Places(Arrangement.FaceEachOther, a, b);
        Assertions.Check(Faces(two[0], b.Position) && Faces(two[1], a.Position) && two[0].Position == a.Position && two[1].Position == b.Position, "two face each other where they stand");
        Assertions.Check(Places(Arrangement.FaceEachOther, At(0, 0, 0, 1), At(0, 0, 5, 1)) is [{ Yaw: 0 }, _], "yaw 0 faces +Z");
        SceneOrigin[] group = [At(0, 0, 0), At(6, 0, 0), At(0, 0, 6), At(6, 9, 6)];
        Assertions.Check(Places(Arrangement.FaceEachOther, group).All(actor => Faces(actor, new Vector3(3, 0, 3))), "more face the group's middle");
        Assertions.Check(Places(Arrangement.FaceCamera, a, b).All(actor => Faces(actor, Vector3.Zero)), "everyone faces the camera");
        Assertions.Check(Places(Arrangement.SameFacing, a, b) is [var lead, var other] && lead == a && other == b with { Yaw = a.Yaw }, "the others take the first one's yaw");
    }

    static void OnOneSpot()
    {
        SceneOrigin[] pile = [At(2, 0, 2, 1), At(2, 0, 2, 2), At(2, 1, 2, 3)];
        foreach (var arrangement in new[] { Arrangement.LineUp, Arrangement.Space, Arrangement.FaceEachOther })
            Assertions.Check(Places(arrangement, pile).SequenceEqual(pile), $"{arrangement}: actors on one spot stay as they are");
        // The third stands in the middle of the others, far from the world's centre.
        SceneOrigin[] around = [At(-900.3f, 0, 700.1f), At(-898.3f, 0, 700.1f), At(-899.3f, 4, 700.1f, 2.5f)];
        Assertions.Check(Places(Arrangement.FaceEachOther, around)[2].Yaw == 2.5f, "one in the middle of the group keeps its yaw");
        Assertions.Check(Places(Arrangement.FaceCamera, At(0, 0, 0, 1.25f))[0].Yaw == 1.25f, "one right under the camera keeps its yaw");
        // Two on one end and one between: the line still has a direction.
        var shared = Places(Arrangement.Space, At(0, 0, 0), At(0, 0, 0), At(1, 0, 3), At(9, 0, 0));
        Assertions.Check(shared.All(actor => actor.IsValid) && shared.Select(actor => actor.Position.X).Order().Zip([0f, 3, 6, 9]).All(pair => MathF.Abs(pair.First - pair.Second) < Close),
            "two on one end are spread along the line");
    }

    static void DrawnPlaces()
    {
        var tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f);
        var heels = new GroupStand(new ActorTransform(new Vector3(1, 0.1f, 1), ScenePlacement.Turn(0.5f), new Vector3(1.1f)), new Vector3(0, 0.1f, 0));
        var flat = new GroupStand(new ActorTransform(new Vector3(5, 2, 1), ScenePlacement.Turn(-1) * tilt, Vector3.One), Vector3.Zero);
        var places = Places(Arrangement.Swap, GroupPlaces.Origin(heels), GroupPlaces.Origin(flat));
        var (a, b) = (ActorArrange.Drawn(heels, places[0]), ActorArrange.Drawn(flat, places[1]));
        Assertions.Check(a is { } lifted && Vector3.Distance(lifted.Position, new Vector3(5, 2.1f, 1)) < Close && lifted.Scale == new Vector3(1.1f), "heels lift only their own actor, the scale kept");
        Assertions.Check(b is { } low && Vector3.Distance(low.Position, new Vector3(1, 0, 1)) < Close, "the other stands on the floor");
        Assertions.Check(b is { } turned && MathF.Abs(Quaternion.Dot(turned.Rotation, ScenePlacement.Turn(0.5f) * tilt)) > 1 - 1e-5f, "turned about the vertical alone: the tilt stays");
        Assertions.Check(ActorArrange.Drawn(flat, GroupPlaces.Origin(flat)) == null, "one that is there already isn't moved");
    }

    // ---- Undo ----

    private sealed class Rig
    {
        public readonly EditStore Store = new();
        public readonly ActorTransforms Models = new();
        public readonly PoseHistory History;
        public readonly PoseGestures Gestures;
        public readonly Dictionary<int, ActorTransform> Game = [];

        public Rig(params SceneOrigin[] actors)
        {
            History = new PoseHistory(Models);
            Gestures = new PoseGestures(Store, History, new PoseCaptures(), Models);
            foreach (var actor in actors)
                Game[201 + Game.Count] = new ActorTransform(actor.Position, ScenePlacement.Turn(actor.Yaw), Vector3.One);
        }

        public ActorTransform Place(int index) => Models.Get(index)?.Value ?? Game[index];

        public bool Set(int index, ActorTransform place) => Models.Set(index, Game[index], place);

        public bool Arrange(Arrangement arrangement, int active, Func<int, ActorTransform, bool>? set = null, params int[] picked)
        {
            GroupStand[] stands = [.. picked.Select(index => new GroupStand(Place(index), Vector3.Zero))];
            var places = Places(arrangement, [.. stands.Select(GroupPlaces.Origin)]);
            return ActorArrange.Apply(Gestures, History, Models, [.. picked.Select((index, i) => (index, ActorArrange.Drawn(stands[i], places[i])))], active, set ?? Set);
        }
    }

    static void OneUndoStep()
    {
        SceneOrigin[] actors = [At(0, 0, 0, 1), At(2, 0, 1, 2), At(5, 0, 0, 3), At(9, 0, 9)];
        foreach (var from in new[] { 201, 202, 203 })
        {
            var rig = new Rig(actors);
            // The posed actor leads: it doesn't turn, yet an undo from it takes the others back.
            Assertions.Check(rig.Arrange(Arrangement.SameFacing, 201, null, 201, 202, 203) && rig.Models.Get(201) == null && rig.Models.Count == 2, "same facing: the first one isn't touched");
            Assertions.Check(rig.Gestures.Undo(from) && rig.Models.Count == 0 && rig.History.UndoCount(202) == 0 && rig.History.UndoCount(203) == 0, $"one undo from {from} puts everyone back");
            Assertions.Check(rig.Gestures.Redo(from) && rig.Models.Count == 2 && Same(GroupPlaces.Origin(new GroupStand(rig.Place(203), Vector3.Zero)), At(5, 0, 0, 1)), $"one redo from {from} turns them again");
        }

        var apart = new Rig(actors);
        apart.Models.Set(204, apart.Game[204], apart.Game[204] with { Position = Vector3.One });
        apart.History.PushModel(204, null, apart.Models.Get(204));
        Assertions.Check(apart.Arrange(Arrangement.Swap, 204, null, 201, 202) && apart.Gestures.Undo(204) && apart.Models.Get(201) == null && apart.Place(204).Position == Vector3.One,
            "an undo from the posed actor, not picked, takes the arrangement back and none of its own");
        Assertions.Check(apart.Gestures.Undo(204) && apart.Models.Get(204) == null, "then its own step");

        var still = new Rig(At(0, 0, 0), At(1, 0, 0), At(3, 0, 0));
        Assertions.Check(still.Arrange(Arrangement.LineUp, 201, null, 201, 202, 203) && still.Models.Count == 0 && still.History.UndoCount(201) == 0, "already lined up: nobody moves and there is nothing to undo");
    }

    static void RefusedMove()
    {
        var rig = new Rig(At(0, 0, 0, 1), At(2, 0, 1, 2));
        rig.Arrange(Arrangement.FaceCamera, 201, null, 202);
        var before = rig.Place(202);
        Assertions.Check(!rig.Arrange(Arrangement.Swap, 201, (index, place) => index != 201 && rig.Set(index, place), 202, 201), "one that can't be moved refuses the lot");
        Assertions.Check(rig.Place(202) == before && rig.Models.Get(201) == null && rig.History.UndoCount(202) == 1, "the one moved first is back, with its own steps");
    }
}
