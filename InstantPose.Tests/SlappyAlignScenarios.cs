using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The Slappy window's line-up and nudge (<see cref="SlappyAlign"/>) on actors whose points move rigidly with their model transforms, drawn a
/// frame at a time, over the real transform store and undo steps: the passes, the refusals, the freeze, the undo and the stops.
/// </summary>
internal static class SlappyAlignScenarios
{
    private const int Doer = 201, Other = 202;
    private const int Pussy = 0, Anus = 1, Oral = 2;
    private const float Degree = MathF.PI / 180f;

    public static void Run()
    {
        Scenarios.Run(LinesUp);
        Scenarios.Run(LearnsTheGain);
        Scenarios.Run(LateDraws);
        Scenarios.Run(Noise);
        Scenarios.Run(KeepsTheBestPlace);
        Scenarios.Run(TooFarApart);
        Scenarios.Run(MovesTheOther);
        Scenarios.Run(Freezes);
        Scenarios.Run(LeavesALockedFreeze);
        Scenarios.Run(CancelGoesBack);
        Scenarios.Run(WaitsForADrawnFrame);
        Scenarios.Run(FallsBackToBones);
        Scenarios.Run(Refuses);
        Scenarios.Run(StopsMidWay);
        Scenarios.Run(Nudges);
    }

    /// <summary>Offsets and turns all round end within 1 mm in 10 passes, the doer facing as the other does, as one undo step.</summary>
    static void LinesUp()
    {
        foreach (var at in new Vector3[] { new(1, 0, 1), new(-2, 0.3f, 0.5f), new(0, -0.2f, 3), new(4, 0, -3), new(0.4f, 0, 0) })
            for (var turn = -180; turn < 180; turn += 45)
            {
                var game = new Game();
                game.Actors[Doer].Base = Stand(at, turn * Degree);
                game.Actors[Other].Base = Stand(new Vector3(0, 0, 0), 30 * Degree);
                game.Align.Align(Doer, Other, Pussy);
                Assertions.Require(game.Align.Busy && game.Align.Status == SlappyAlign.Running, "slappy align: it says it is under way");
                game.Run();
                var name = $"slappy align: from {at} turned {turn}";
                Assertions.Require(!game.Align.Busy && game.Align.Status == SlappyAlign.Done, $"{name} is lined up ({game.Align.Status})");
                Assertions.Require(game.Gap() <= SlappyAlign.Tolerance * 1.01f, $"{name} ends within 1 mm ({game.Gap() * 1000:0.00} mm)");
                Assertions.Require(game.Moves is > 0 and <= SlappyAlign.MaxPasses, $"{name} takes at most 10 passes ({game.Moves})");
                Assertions.Require(game.Actors[Other].Drawn == game.Actors[Other].Base, $"{name} leaves the other where it was");
                Assertions.Require(game.History.UndoCount(Doer) == 1 && game.History.UndoCount(Other) == 0, $"{name} is one undo step");
                Assertions.Require(FacesAlike(game), $"{name} ends facing as the other does ({Yaw(game.Actors[Doer].Drawn) / Degree:0.0} degrees)");
                game.History.Undo(Doer, game.Edits);
                game.Draw();
                Assertions.Require(Same(game.Actors[Doer].Drawn, game.Actors[Doer].Base), $"{name} goes back with one undo");
            }

        // Already there: nothing moves and there is no undo step.
        var there = new Game();
        there.Actors[Doer].Base = Stand(there.Point(Other) - there.Actors[Doer].Point, 0);
        there.Draw();
        there.Align.Align(Doer, Other, Pussy);
        there.Run();
        Assertions.Require(there.Align.Status == SlappyAlign.Done && there.Moves == 0 && there.History.UndoCount(Doer) == 0,
            "slappy align: a pair already lined up isn't moved and has no undo step");

        // The points meet but the facings don't: turned, then moved back onto the spot.
        var crossed = new Game();
        crossed.Actors[Doer].Base = Stand(crossed.Point(Other) - Vector3.Transform(crossed.Actors[Doer].Point, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 40 * Degree)), 40 * Degree);
        crossed.Draw();
        crossed.Align.Align(Doer, Other, Pussy);
        crossed.Run();
        Assertions.Require(crossed.Align.Status == SlappyAlign.Done && FacesAlike(crossed) && crossed.Gap() <= SlappyAlign.Tolerance * 1.01f,
            "slappy align: points that meet with the facings apart are turned and lined up again");

        // The 6 m are asked before the turn, which may take the point further off.
        var edge = new Game();
        edge.Actors[Doer].Point = new Vector3(0, 0.8f, 1);
        edge.Actors[Doer].Base = Stand(new Vector3(0, 0, -6.5f), 0);
        edge.Actors[Other].Base = Stand(Vector3.Zero, 180 * Degree);
        edge.Draw();
        edge.Align.Align(Doer, Other, Pussy);
        edge.Run();
        Assertions.Require(edge.Align.Status == SlappyAlign.Done && FacesAlike(edge), $"slappy align: a turn past 6 m doesn't stop it ({edge.Align.Status})");
    }

    /// <summary>Moves that do more or less than asked are learned.</summary>
    static void LearnsTheGain()
    {
        foreach (var gain in new[] { 0.5f, 0.8f, 1.3f, 1.6f })
        {
            var game = new Game { MoveGain = gain };
            game.Actors[Doer].Base = Stand(new Vector3(1.5f, 0.1f, -1), 100 * Degree);
            game.Align.Align(Doer, Other, Pussy);
            game.Run();
            Assertions.Require(game.Align.Status == SlappyAlign.Done && game.Gap() <= SlappyAlign.Tolerance * 1.01f && game.Moves <= SlappyAlign.MaxPasses,
                $"slappy align: a gain of {gain} still lines up ({game.Align.Status}, {game.Moves} passes, {game.Gap() * 1000:0.00} mm)");
        }
    }

    /// <summary>A pass that shows frames later isn't made twice.</summary>
    static void LateDraws()
    {
        foreach (var late in new[] { 1, 2 })
        {
            var game = new Game { Late = late };
            game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 90 * Degree);
            for (var i = 0; i <= late; i++)
                game.Draw();
            game.Align.Align(Doer, Other, Pussy);
            game.Run();
            Assertions.Require(game.Align.Status == SlappyAlign.Done && game.Moves <= 3, $"slappy align: a move drawn {late} frames late isn't repeated ({game.Moves} passes)");
        }
    }

    static void Noise()
    {
        for (var seed = 0; seed < 20; seed++)
        {
            var game = new Game { Noise = 0.0002f, Random = new Random(seed), MoveGain = 1.2f };
            game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), -120 * Degree);
            game.Align.Align(Doer, Other, Pussy);
            game.Run();
            Assertions.Require(game.Align.Status == SlappyAlign.Done && game.Gap() < 0.0015f, $"slappy align: points a little unsteady still line up ({game.Align.Status}, seed {seed})");
        }
    }

    /// <summary>Points that never settle: the best place stays when near enough, else the doer goes back.</summary>
    static void KeepsTheBestPlace()
    {
        var game = new Game { Noise = 0.02f, Random = new Random(3) };
        game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 0);
        game.Align.Align(Doer, Other, Pussy);
        game.Run();
        Assertions.Require(game.Align.Status!.StartsWith("Lined up to within ", StringComparison.Ordinal) && game.Gap() < 0.1f && game.History.UndoCount(Doer) == 1,
            $"slappy align: unsteady points keep the best place ({game.Align.Status})");

        game = new Game { Noise = 1, Random = new Random(3) };
        game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 0);
        game.Align.Align(Doer, Other, Pussy);
        game.Run();
        game.Draw();
        Assertions.Require(game.Align.Status == SlappyAlign.KeepsMoving && game.Actors[Doer].Drawn == game.Actors[Doer].Base && game.History.UndoCount(Doer) == 0,
            $"slappy align: points that won't settle put the doer back ({game.Align.Status})");
    }

    static void TooFarApart()
    {
        var game = new Game();
        game.Actors[Doer].Base = Stand(new Vector3(0, 0, 7), 0);
        game.Align.Align(Doer, Other, Pussy);
        game.Run();
        Assertions.Require(game.Align.Status == SlappyAlign.TooFar && game.Moves == 0 && game.Frozen.Count == 0 && game.History.UndoCount(Doer) == 0,
            "slappy align: more than 6 m apart is refused with nothing moved");
    }

    static void MovesTheOther()
    {
        var game = new Game();
        game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 60 * Degree);
        game.Actors[Doer].Locked = true;
        game.Align.Align(Doer, Other, Pussy);
        game.Run();
        Assertions.Require(game.Align.Status == SlappyAlign.Done && game.Gap() <= SlappyAlign.Tolerance * 1.01f && game.Actors[Doer].Drawn == game.Actors[Doer].Base,
            "slappy align: a doer that can't be moved has the other moved to it");
        Assertions.Require(FacesAlike(game) && MathF.Abs(Yaw(game.Actors[Other].Drawn) - 60 * Degree) < 1e-3f, "slappy align: the other moved takes the doer's facing");
        Assertions.Require(game.History.UndoCount(Other) == 1 && game.History.UndoCount(Doer) == 0, "slappy align: the undo step is the moved actor's");

        game = new Game();
        game.Actors[Doer].Locked = game.Actors[Other].Locked = true;
        game.Align.Align(Doer, Other, Pussy);
        Assertions.Require(!game.Align.Busy && game.Align.Status == SlappyAlign.CantMove && game.Frozen.Count == 0, "slappy align: with neither movable nothing starts");
    }

    /// <summary>Both are frozen while it runs, and each has its own state back after a finish, a stop and a failure.</summary>
    static void Freezes()
    {
        foreach (var ending in new[] { "finish", "cancel", "failure" })
            foreach (var before in new int[][] { [], [Doer], [Other], [Doer, Other] })
            {
                var game = new Game();
                game.Actors[Doer].Base = Stand(new Vector3(ending == "failure" ? 8 : 1, 0, 0), 0);
                game.Frozen.UnionWith(before);
                game.Align.Align(Doer, Other, Pussy);
                Assertions.Require(game.Frozen.SetEquals([Doer, Other]), "slappy align: both are frozen while it runs");
                game.Tick();
                if (ending == "cancel")
                    game.Align.Cancel();
                else
                    game.Run();
                Assertions.Require(!game.Align.Busy && game.Frozen.SetEquals(before), $"slappy align: a {ending} gives the freezes [{string.Join(", ", before)}] back");
            }

        var stuck = new Game { FreezeFails = Other };
        stuck.Align.Align(Doer, Other, Pussy);
        Assertions.Require(!stuck.Align.Busy && stuck.Frozen.Count == 0, "slappy align: a freeze that doesn't take starts nothing and frees the first");
    }

    /// <summary>A locked actor's freeze is never changed, frozen or not, and a partner left moving still ends the line-up.</summary>
    static void LeavesALockedFreeze()
    {
        foreach (var frozen in new[] { false, true })
            foreach (var ending in new[] { "finish", "cancel" })
            {
                var game = new Game();
                game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 60 * Degree);
                game.Actors[Other].Locked = true;
                if (frozen)
                    game.Frozen.Add(Other);
                game.Align.Align(Doer, Other, Pussy);
                Assertions.Require(game.Frozen.Contains(Doer) && game.Frozen.Contains(Other) == frozen, "slappy align: only the actor that is ours is frozen");
                game.Tick();
                if (ending == "cancel")
                    game.Align.Cancel();
                else
                    game.Run();
                Assertions.Require(!game.Align.Busy && !game.FreezeCalls.Contains(Other) && !game.Frozen.Contains(Doer) && game.Frozen.Contains(Other) == frozen &&
                                   game.Transforms.Get(Other) == null, $"slappy align: a {ending} leaves the locked partner's freeze ({frozen}) and place alone");
            }

        // Left moving: 1 cm to and fro ends near, half a metre says so.
        foreach (var (sway, near) in new[] { (0.01f, true), (0.5f, false) })
        {
            var game = new Game();
            game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 0);
            game.Actors[Other].Locked = true;
            game.Align.Align(Doer, Other, Pussy);
            for (var i = 0; i < 200 && game.Align.Busy; i++)
            {
                game.Actors[Other].Base = Stand(new Vector3(sway * MathF.Sin(i * 1.7f), 0, 0), 0);
                game.Tick();
            }
            Assertions.Require(!game.Align.Busy && !game.FreezeCalls.Contains(Other) && (near ? game.Align.Status!.StartsWith("Lined up", StringComparison.Ordinal) : game.Align.Status == SlappyAlign.KeepsMoving),
                $"slappy align: a locked partner moving by {sway} m still ends it ({game.Align.Status})");
        }

        // The mover becomes a member's half way: nothing of it is touched from then on.
        var taken = new Game();
        taken.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 60 * Degree);
        taken.Align.Align(Doer, Other, Pussy);
        taken.Tick();
        taken.Actors[Doer].Locked = true;
        var (moves, before) = (taken.Moves, taken.Transforms.Get(Doer));
        taken.Tick();
        Assertions.Require(!taken.Align.Busy && taken.Align.Status == SlappyAlign.LockedMeanwhile && taken.Moves == moves && ActorTransforms.SameValue(taken.Transforms.Get(Doer), before) &&
                           !taken.Frozen.Contains(Other), "slappy align: an actor locked half way is left as it is, the other freed");
    }

    static void CancelGoesBack()
    {
        // No override before: none after.
        var game = new Game();
        game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 90 * Degree);
        game.Align.Align(Doer, Other, Pussy);
        game.Tick();
        game.Tick();
        Assertions.Require(game.Moves > 0 && game.Align.Busy, "slappy align: under way before the stop");
        game.Align.Cancel();
        game.Draw();
        Assertions.Require(!game.Align.Busy && game.Align.Status == SlappyAlign.Stopped && game.Transforms.Get(Doer) == null &&
                           game.Actors[Doer].Drawn == game.Actors[Doer].Base && game.History.UndoCount(Doer) == 0,
            "slappy align: a stop puts the doer back with no override and no undo step");
        game.Align.Cancel();
        Assertions.Require(game.Align.Status == null, "slappy align: a cancel with nothing under way clears the note");

        // An override before: that one again.
        game = new Game();
        game.Move(Doer, Stand(new Vector3(1, 0.2f, 1), 1));
        var before = game.Transforms.Get(Doer);
        game.Draw();
        game.Align.Align(Doer, Other, Pussy);
        game.Tick();
        game.Tick();
        game.Align.Cancel();
        Assertions.Require(ActorTransforms.SameValue(game.Transforms.Get(Doer), before), "slappy align: a stop puts the doer's own transform back");
    }

    static void WaitsForADrawnFrame()
    {
        var game = new Game();
        game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 90 * Degree);
        game.Align.Align(Doer, Other, Pussy);
        for (var i = 0; i < 5; i++)
            game.Align.Step();
        Assertions.Require(game.Reads == 0 && game.Moves == 0, "slappy align: nothing is read before a frame was drawn");
        game.Draw();
        game.Align.Step();
        Assertions.Require(game.Reads == 1 && game.Moves == 1, "slappy align: a drawn frame gives one read and one pass");
        for (var i = 0; i < 5; i++)
            game.Align.Step();
        Assertions.Require(game.Reads == 1 && game.Moves == 1, "slappy align: a pass isn't read again before it was drawn");
        for (var i = 0; i < 1000 && game.Align.Busy; i++)
            game.Align.Step();
        Assertions.Require(!game.Align.Busy && game.Frozen.Count == 0 && game.Transforms.Get(Doer) == null, "slappy align: with no frame drawn for long it gives up and puts everything back");
    }

    /// <summary>Without Slappy's points a pussy or anus action goes by the bones; the others, and bodies without them, are refused.</summary>
    static void FallsBackToBones()
    {
        foreach (var action in new[] { Pussy, Anus })
        {
            var game = new Game { NoPoints = int.MaxValue };
            game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 90 * Degree);
            game.Align.Align(Doer, Other, action);
            game.Run();
            Assertions.Require(game.Align.Status == SlappyAlign.Done && game.Gap(action) <= SlappyAlign.Tolerance * 1.01f,
                $"slappy align: action {action} goes by the bones without Slappy's points ({game.Align.Status})");
        }
        var oral = new Game { NoPoints = int.MaxValue };
        oral.Align.Align(Doer, Other, Oral);
        oral.Run();
        Assertions.Require(oral.Align.Status == SlappyAlign.CantRead && oral.Moves == 0 && oral.Frozen.Count == 0, "slappy align: a mouth needs Slappy's points");
        var bare = new Game { NoPoints = int.MaxValue };
        bare.Actors[Doer].Bones.Clear();
        bare.Align.Align(Doer, Other, Pussy);
        bare.Run();
        Assertions.Require(bare.Align.Status == SlappyAlign.CantRead && bare.Frozen.Count == 0, "slappy align: a body without the bones can't be lined up");

        // A link just made: Slappy's points come a frame later, and are the ones used.
        var fresh = new Game { NoPoints = 2 };
        fresh.Align.Align(Doer, Other, Pussy);
        fresh.Run();
        Assertions.Require(fresh.Align.Status == SlappyAlign.Done && fresh.BoneReads == 0, "slappy align: Slappy's points are waited for before the bones are tried");

        Assertions.Require(SlappyAlign.Hole("Pussy") == "iv_omanko" && SlappyAlign.Hole("Vagina") == "iv_omanko" && SlappyAlign.Hole("Anus") == "iv_koumon",
            "slappy align: the two spots have their bones");
        foreach (var name in new[] { "Oral", "Tits", "Rimjob", "R Finger Anus", "Carry", "", null })
            Assertions.Require(SlappyAlign.Hole(name) == null, $"slappy align: \"{name}\" has no bones of its own");
    }

    static void Refuses()
    {
        var game = new Game();
        game.Align.Align(Doer, Doer, Pussy);
        Assertions.Require(!game.Align.Busy && game.Align.Status != null, "slappy align: an actor isn't lined up with itself");
        game.Align.Align(Doer, 230, Pussy);
        Assertions.Require(!game.Align.Busy && game.Align.Status == SlappyAlign.Gone, "slappy align: an actor that isn't there is refused");
        foreach (var actor in new[] { Doer, Other })
        {
            game = new Game();
            game.Actors[actor].Child = true;
            game.Align.Align(Doer, Other, Pussy);
            Assertions.Require(!game.Align.Busy && game.Align.Status == SlappyAlign.NotAllowed && game.Frozen.Count == 0, "slappy align: only adult bodies are lined up");
            game.Align.Nudge(actor, Vector3.UnitX, 0);
            Assertions.Require(game.Align.Status == SlappyAlign.NotAllowed && game.Moves == 0, "slappy align: only adult bodies are nudged");
        }
        game = new Game { Blocked = "Busy." };
        game.Align.Align(Doer, Other, Pussy);
        Assertions.Require(!game.Align.Busy && game.Align.Status == "Busy." && game.Yields == 0, "slappy align: another edit under way refuses it");
    }

    /// <summary>What changes while it runs ends it: GPose, an actor or its body, another edit, and another move of the doer, which stays.</summary>
    static void StopsMidWay()
    {
        var game = Started();
        game.InGPose = false;
        game.Tick();
        Assertions.Require(!game.Align.Busy && game.Align.Status == null, "slappy align: GPose's end forgets it");

        game = Started();
        game.Actors.Remove(Other);
        game.Tick();
        game.Draw();
        Assertions.Require(game.Align.Status == SlappyAlign.Gone && game.Frozen.SetEquals([Other]) && Same(game.Actors[Doer].Drawn, game.Actors[Doer].Base),
            "slappy align: an actor that goes ends it, the doer freed and back, the gone one not touched");

        game = Started();
        game.Actors[Other].Child = true;
        game.Tick();
        Assertions.Require(game.Align.Status == SlappyAlign.NotAllowed && game.Transforms.Get(Doer) == null, "slappy align: a body that becomes a child's ends it");

        game = Started();
        game.Blocked = "Busy.";
        game.Tick();
        Assertions.Require(game.Align.Status == "Busy." && game.Transforms.Get(Doer) == null && game.Frozen.Count == 0, "slappy align: another edit ends it");

        game = Started();
        var elsewhere = Stand(new Vector3(2, 0, 2), 0);
        game.Transforms.Set(Doer, game.Actors[Doer].Base, elsewhere);
        game.Tick();
        Assertions.Require(game.Align.Status == SlappyAlign.MovedMeanwhile && Same(game.Transforms.Get(Doer)!.Value.Value, elsewhere) && game.Frozen.Count == 0,
            "slappy align: a doer moved by something else stays there");

        static Game Started()
        {
            var game = new Game();
            game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 90 * Degree);
            game.Align.Align(Doer, Other, Pussy);
            game.Tick();
            Assertions.Require(game.Align.Busy && game.Transforms.Get(Doer) != null, "slappy align: under way before the change");
            return game;
        }
    }

    static void Nudges()
    {
        var game = new Game();
        game.Actors[Doer].Base = Stand(new Vector3(1, 0, 1), 90 * Degree);
        // Facing +X: forward is +X, its left is -Z.
        game.Align.Nudge(Doer, new Vector3(0.1f, 0.2f, 0.3f), 10 * Degree);
        game.Draw();
        var at = game.Actors[Doer].Drawn;
        Assertions.Require(Vector3.Distance(at.Position, new Vector3(1.3f, 0.2f, 0.9f)) < 1e-5f, $"slappy align: a nudge goes by the actor's own facing ({at.Position})");
        Assertions.Require(MathF.Abs(Yaw(at) - 100 * Degree) < 1e-4f, "slappy align: a nudge turns the actor");
        Assertions.Require(game.History.UndoCount(Doer) == 1 && game.Yields == 1, "slappy align: a nudge is one undo step, an import's preview kept first");
        game.Align.Nudge(Doer, Vector3.UnitY, 0);
        Assertions.Require(game.History.UndoCount(Doer) == 2, "slappy align: each nudge is its own undo step");
        game.History.Undo(Doer, game.Edits);
        game.History.Undo(Doer, game.Edits);
        game.Draw();
        Assertions.Require(Same(game.Actors[Doer].Drawn, game.Actors[Doer].Base), "slappy align: undone, the nudges are gone");
        game.Align.Nudge(Doer, Vector3.Zero, 0);
        Assertions.Require(game.History.UndoCount(Doer) == 0, "slappy align: a nudge by nothing is no undo step");

        game.Align.Align(Doer, Other, Pussy);
        var moves = game.Moves;
        game.Align.Nudge(Doer, Vector3.UnitY, 0);
        Assertions.Require(game.Moves == moves && game.Align.Status == SlappyAlign.Running, "slappy align: a nudge while it lines up does nothing");
        game.Align.Cancel();
        game.Actors[Doer].Locked = true;
        game.Align.Nudge(Doer, Vector3.UnitY, 0);
        Assertions.Require(game.Moves == moves && game.History.UndoCount(Doer) == 0, "slappy align: an actor that can't be moved isn't nudged");
    }

    static ActorTransform Stand(Vector3 at, float yaw) => new(at, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), Vector3.One);

    static float Yaw(ActorTransform place)
    {
        var forward = Vector3.Transform(Vector3.UnitZ, place.Rotation);
        return MathF.Atan2(forward.X, forward.Z);
    }

    static bool FacesAlike(Game game) =>
        MathF.Abs(MathF.IEEERemainder(Yaw(game.Actors[Doer].Drawn) - Yaw(game.Actors[Other].Drawn), MathF.Tau)) < 0.11f * Degree;

    static bool Same(ActorTransform a, ActorTransform b) =>
        Vector3.Distance(a.Position, b.Position) < 1e-5f && MathF.Abs(Quaternion.Dot(a.Rotation, b.Rotation)) > 1 - 1e-5f;

    /// <summary>An actor: where the game put it, where it was last drawn, Slappy's point on it and its bones, all in its own space.</summary>
    private sealed class FakeActor
    {
        public ActorTransform Base = Stand(Vector3.Zero, 0);
        public ActorTransform Drawn = Stand(Vector3.Zero, 0);
        public Vector3 Point;
        public Dictionary<string, Vector3> Bones = [];
        public bool Locked, Child;
    }

    private sealed class Game : IAlignBody
    {
        private readonly Queue<Dictionary<int, ActorTransform>> drawing = new();

        public Game()
        {
            Actors[Doer] = new FakeActor { Point = new Vector3(0, 0.9f, 0.2f), Bones = { [SlappyAlign.ShaftBone] = new Vector3(0, 0.9f, 0.15f) } };
            Actors[Other] = new FakeActor
            {
                Point = new Vector3(0.02f, 0.8f, -0.1f),
                Bones = { ["iv_omanko"] = new Vector3(0, 0.8f, -0.08f), ["iv_koumon"] = new Vector3(0, 0.85f, -0.12f) },
            };
            Actors[Doer].Base = Stand(new Vector3(0, 0, -1), 0);
            History = new PoseHistory(Transforms);
            Align = new SlappyAlign(this, Points, action => action switch { Pussy => "Pussy", Anus => "Anus", Oral => "Oral", _ => null });
            Draw();
            Frame = 0;
        }

        public Dictionary<int, FakeActor> Actors { get; } = [];
        public ActorTransforms Transforms { get; } = new();
        public EditStore Edits { get; } = new();
        public PoseHistory History { get; }
        public SlappyAlign Align { get; }
        public HashSet<int> Frozen { get; } = [];
        public List<int> FreezeCalls { get; } = [];
        public Random Random { get; init; } = new(1);

        // What a move really does, how unsteady the points read, and how many frames late a move is drawn.
        public float MoveGain { get; init; } = 1;
        public float Noise { get; init; }
        public int Late { get; init; }
        // The reads for which Slappy has no points yet.
        public int NoPoints { get; set; }
        public int FreezeFails { get; init; } = -1;

        public int Reads { get; private set; }
        public int BoneReads { get; private set; }
        public int Moves { get; private set; }
        public int Yields { get; private set; }

        public bool InGPose { get; set; } = true;
        public long Frame { get; private set; }
        public string? Blocked { get; set; }

        public bool Yield()
        {
            Yields++;
            return true;
        }

        public ActorId? Find(int actor) => Actors.ContainsKey(actor) ? new ActorId(actor, actor * 16) : null;

        public bool Allowed(int actor) => !Actors[actor].Child;

        public bool Locked(int actor) => Actors[actor].Locked;

        public bool CanMove(int actor) => !Locked(actor);

        public bool IsFrozen(int actor) => Frozen.Contains(actor);

        public bool SetFrozen(int actor, bool frozen)
        {
            FreezeCalls.Add(actor);
            if (actor == FreezeFails)
                return false;
            _ = frozen ? Frozen.Add(actor) : Frozen.Remove(actor);
            return true;
        }

        public ActorTransform? Place(int actor) => Transforms.Get(actor)?.Value ?? Actors[actor].Base;

        public ModelPose? Model(int actor) => Transforms.Get(actor);

        public bool Move(int actor, ActorTransform place)
        {
            Moves++;
            return Transforms.Set(actor, Actors[actor].Base, place);
        }

        public void Restore(int actor, ModelPose? model) => Transforms.Restore(actor, model);

        public Vector3? Bone(int actor, string name)
        {
            BoneReads++;
            return Actors[actor].Bones.TryGetValue(name, out var at) ? World(actor, at) : null;
        }

        public void PushUndo(int actor, ModelPose? before) => History.PushModel(actor, before, Transforms.Get(actor));

        public Vector3 Point(int actor) => World(actor, Actors[actor].Point);

        /// <summary>How far apart the points really are: Slappy's, or an action's bones.</summary>
        public float Gap(int? action = null) => action is { } spot
            ? Vector3.Distance(World(Doer, Actors[Doer].Bones[SlappyAlign.ShaftBone]), World(Other, Actors[Other].Bones[spot == Anus ? "iv_koumon" : "iv_omanko"]))
            : Vector3.Distance(Point(Doer), Point(Other));

        /// <summary>A frame drawn, with the transforms of <see cref="Late"/> frames ago.</summary>
        public void Draw()
        {
            Transforms.TakeRestores();
            drawing.Enqueue(Actors.ToDictionary(actor => actor.Key, actor => Really(actor.Key)));
            while (drawing.Count > Late + 1)
                drawing.Dequeue();
            foreach (var (actor, place) in drawing.Peek())
                if (Actors.TryGetValue(actor, out var drawn))
                    drawn.Drawn = place;
            Frame++;
        }

        public void Tick()
        {
            Draw();
            Align.Step();
        }

        public void Run()
        {
            for (var i = 0; i < 200 && Align.Busy; i++)
                Tick();
        }

        private ActorTransform Really(int actor)
        {
            var from = Actors[actor].Base;
            if (Transforms.Get(actor) is not { } pose)
                return from;
            var to = pose.Value;
            return MoveGain == 1 ? to : to with { Position = from.Position + (to.Position - from.Position) * MoveGain };
        }

        private Vector3 World(int actor, Vector3 at) => Actors[actor].Drawn.Position + Vector3.Transform(at, Actors[actor].Drawn.Rotation);

        private (bool Ok, Vector3 From, Vector3 To) Points(int doer, int other, int action)
        {
            Reads++;
            return Reads <= NoPoints ? (false, default, default) : (true, Point(doer) + Shake(), Point(other) + Shake());
        }

        private Vector3 Shake() => Noise == 0 ? Vector3.Zero : new Vector3(Random.NextSingle() - 0.5f, Random.NextSingle() - 0.5f, Random.NextSingle() - 0.5f) * Noise;
    }
}
