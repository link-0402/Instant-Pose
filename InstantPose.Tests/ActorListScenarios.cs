using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The actor list's pure parts (<c>Game/ActorList.cs</c>): the list's names with an index handed out again, the GPose target sync's
/// decisions (which side wins, a target that isn't tracked, a set that didn't take, the target's actor gone, only a pick setting the target,
/// a busy editor), the picked rows and their pruning, the row actions only our spawns allow, Move to camera's height, Bring here's row in
/// front of the free camera (<see cref="ActorRules.InFrontOfCamera"/>: distance, spacing, order, height, facing), and Move to you's
/// override (<see cref="ActorTransforms.Place"/>) and its undo after a reset (<see cref="ActorTransforms.GamePlace"/>).
/// </summary>
internal static class ActorListScenarios
{
    public static void Run()
    {
        Scenarios.Run(NamesKeptAndCleared);
        Scenarios.Run(NamesIndexReused);
        Scenarios.Run(TargetFollowed);
        Scenarios.Run(TargetNotTracked);
        Scenarios.Run(TargetEditorBusy);
        Scenarios.Run(PickSetsTarget);
        Scenarios.Run(TargetSetFails);
        Scenarios.Run(TargetActorGone);
        Scenarios.Run(PickWins);
        Scenarios.Run(TargetSetOnlyByPicks);
        Scenarios.Run(TargetSyncOff);
        Scenarios.Run(PicksClicks);
        Scenarios.Run(PicksPruned);
        Scenarios.Run(RowRules);
        Scenarios.Run(CameraHeight);
        Scenarios.Run(BringOne);
        Scenarios.Run(BringRow);
        Scenarios.Run(BringLongRow);
        Scenarios.Run(BringFacing);
        Scenarios.Run(MoveToYouOverride);
        Scenarios.Run(MoveToYouUndoAfterReset);
    }

    private static readonly ActorId Player = new(201, 0x1000);
    private static readonly ActorId Spawn = new(202, 0x2000);
    private static readonly ActorId Brio = new(240, 0x3000);

    static void NamesKeptAndCleared()
    {
        var names = new ActorNames();
        Assertions.Check(names.Shown(Spawn, "Pose One") == "Pose One", "names: the game's name before a rename");
        var version = names.Version;
        Assertions.Check(names.Set(Spawn, "  Bride  ") && names.Get(Spawn) == "Bride" && names.Shown(Spawn, "Pose One") == "Bride" && names.Version > version,
            "names: a rename is trimmed and shown in place of the game's");
        Assertions.Check(!names.Set(Spawn, "Bride"), "names: the same name again changes nothing");
        Assertions.Check(names.Set(Spawn, new string('x', 80)) && names.Get(Spawn)!.Length == ActorNames.MaxLength, "names: a long name is cut to the limit");
        Assertions.Check(names.Set(Spawn, " ") && names.Get(Spawn) == null && names.Count == 0, "names: an empty name goes back to the game's");
        Assertions.Check(!names.Set(Spawn, null), "names: clearing a name that isn't set changes nothing");
        names.Set(Spawn, "Bride");
        names.Set(Player, "Me");
        names.Forget(202);
        Assertions.Check(names.Get(Spawn) == null && names.Get(Player) == "Me", "names: the tracker dropping an actor clears its name only");
        names.Clear();
        Assertions.Check(names.Count == 0, "names: GPose's end clears them all");

        // A scene load's GPose Together member's name (G4a): a player character's, hidden while Hide player names is on.
        Assertions.Check(names.Set(Spawn, "Bea Rivers", player: true) && names.Player(Spawn) && names.Get(Spawn) == "Bea Rivers" &&
                         names.Get(Spawn, hidePlayers: false) == "Bea Rivers" && names.Get(Spawn, hidePlayers: true) == "Actor 2",
            "names: a player character's name is kept, but given as Actor N while Hide player names is on");
        Assertions.Check(ShownNames.Of(names.Get(Spawn, true), "Pose One", true, false, Spawn.ObjectIndex) == "Actor 2" &&
                         ShownNames.Of(names.Get(Spawn, false), "Pose One", false, false, Spawn.ObjectIndex) == "Bea Rivers" &&
                         TargetNames.Text(names.Get(Spawn, true), true, false, Spawn.ObjectIndex) == "Actor 2" &&
                         SceneNames.ForIndex(names.Get(Spawn, true), "Pose One", Spawn.ObjectIndex) == "Actor 2",
            "names: the lists, the target window and a .chara nickname show it as Actor N while hidden, a spawn though it is (no player to the game)");
        names.Set(Player, "Me");
        Assertions.Check(!names.Player(Player) && names.Get(Player, true) == "Me" && !names.Player(Spawn with { Address = 0x9990 }) &&
                         names.Get(Spawn with { Address = 0x9990 }, true) == null,
            "names: a rename of the user's own is no player's: shown whatever the setting; another actor at the index isn't the player-named one");
        var before = names.Version;
        Assertions.Check(names.Set(Spawn, "Bea Rivers") && !names.Player(Spawn) && names.Get(Spawn, true) == "Bea Rivers" && names.Version > before,
            "names: the user renaming it to the same text makes it their own name, shown again");
    }

    static void NamesIndexReused()
    {
        var names = new ActorNames();
        names.Set(Spawn, "Bride");
        Assertions.Check(names.Get(Spawn with { Address = 0x9990 }) == null, "names: another actor at the index, at another address, doesn't inherit the name");
        // The game hands the same slot out again at the same address: the tracker's removal is what clears it.
        names.Forget(Spawn.ObjectIndex);
        Assertions.Check(names.Get(Spawn) == null, "names: a respawn at the same index and address, after the removal, starts with the game's name");
    }

    /// <summary>A sync with fakes: the tracked actors, and every target set asked for and pick made. A set fails, leaving the target, when <see cref="SetFails"/>.</summary>
    private sealed class SyncRig
    {
        public readonly TargetSync Sync = new();
        public readonly HashSet<ActorId> Tracked = [Player, Spawn, Brio];
        public readonly List<ActorId> Targets = [];
        public readonly List<ActorId> Picks = [];
        public bool EditorBusy;
        public bool SetFails;
        public ActorId Target;
        public bool PickSetsTarget;
        public bool TargetPicks = true;

        public void Step() => Sync.Step(Target, PickSetsTarget, TargetPicks, Tracked.Contains, actor =>
        {
            Targets.Add(actor);
            if (!SetFails)
                Target = actor;
            return Target;
        }, actor =>
        {
            if (EditorBusy)
                return false;
            Picks.Add(actor);
            return true;
        });
    }

    static void TargetFollowed()
    {
        var rig = new SyncRig { Target = Player };
        rig.Step();
        Assertions.Check(rig.Picks.SequenceEqual([Player]), "target: GPose's first target is posed");
        rig.Step();
        Assertions.Check(rig.Picks.Count == 1, "target: an unchanged target isn't picked again");
        rig.Target = Brio;
        rig.Step();
        Assertions.Check(rig.Picks.SequenceEqual([Player, Brio]) && rig.Targets.Count == 0,
            "target: a new target (another tool's actor too) is posed, and nothing is targeted back");
        rig.Target = default;
        rig.Step();
        rig.Target = Brio;
        rig.Step();
        Assertions.Check(rig.Picks.Count == 3, "target: the same actor targeted again after no target is posed again");
        rig.Sync.Reset();
        rig.Step();
        Assertions.Check(rig.Picks.Count == 4, "target: after GPose ends, the next GPose's target is posed afresh");
    }

    static void TargetNotTracked()
    {
        var stranger = new ActorId(250, 0x7770);
        var rig = new SyncRig { Target = stranger };
        rig.Step();
        rig.Step();
        Assertions.Check(rig.Picks.Count == 0, "invalid target: an actor the tracker doesn't have is never posed");
        rig.Tracked.Add(stranger);
        rig.Step();
        Assertions.Check(rig.Picks.SequenceEqual([stranger]), "invalid target: once the tracker has it, it is posed");
    }

    static void TargetEditorBusy()
    {
        var rig = new SyncRig { Target = Spawn, EditorBusy = true };
        rig.Step();
        Assertions.Check(rig.Picks.Count == 0, "busy: a gesture under way refuses the pick");
        rig.EditorBusy = false;
        rig.Step();
        Assertions.Check(rig.Picks.SequenceEqual([Spawn]), "busy: the target is posed once the gesture is over");
    }

    static void PickSetsTarget()
    {
        var rig = new SyncRig { Target = Player, PickSetsTarget = true };
        rig.Step();
        rig.Picks.Clear();
        rig.Sync.Picked(Spawn);
        rig.Step();
        Assertions.Check(rig.Targets.SequenceEqual([Spawn]) && rig.Target == Spawn && rig.Picks.Count == 0, "pick: with the setting on, the actor picked becomes the target");
        rig.Step();
        Assertions.Check(rig.Targets.Count == 1 && rig.Picks.Count == 0, "pick: the target set isn't followed back as a new target");
        rig.Sync.Picked(Spawn);
        rig.Step();
        Assertions.Check(rig.Targets.Count == 1, "pick: picking the target again sets nothing");
        rig.Sync.Picked(new ActorId(250, 0x7770));
        rig.Step();
        Assertions.Check(rig.Targets.Count == 1, "pick: an actor that isn't tracked is never made the target");

        var off = new SyncRig { Target = Player };
        off.Step();
        off.Sync.Picked(Spawn);
        off.Step();
        Assertions.Check(off.Targets.Count == 0, "pick: with the setting off (the default), a pick leaves the target alone");
    }

    static void TargetSetFails()
    {
        var rig = new SyncRig { Target = Player, PickSetsTarget = true, SetFails = true };
        rig.Step();
        rig.Picks.Clear();
        rig.Sync.Picked(Spawn);
        rig.Step();
        Assertions.Check(rig.Targets.SequenceEqual([Spawn]) && rig.Target == Player, "set fails: the target set was asked for and didn't take");
        rig.Step();
        rig.Step();
        Assertions.Check(rig.Picks.Count == 0, "set fails: the old target, still there, isn't posed back over the pick on the next ticks");
        rig.Target = Brio;
        rig.Step();
        Assertions.Check(rig.Picks.SequenceEqual([Brio]), "set fails: the next target the user makes is followed");
    }

    static void TargetActorGone()
    {
        var rig = new SyncRig { Target = Spawn };
        rig.Step();
        Assertions.Check(rig.Picks.SequenceEqual([Spawn]), "gone: the target is posed");
        rig.Sync.ActorGone(Brio.ObjectIndex);
        rig.Step();
        Assertions.Check(rig.Picks.Count == 1, "gone: another actor going changes nothing");
        // The spawn is deleted and a new one takes the same slot at the same address, the game's target still on it.
        rig.Sync.ActorGone(Spawn.ObjectIndex);
        rig.Step();
        Assertions.Check(rig.Picks.SequenceEqual([Spawn, Spawn]), "gone: the actor that took the target's slot at the same address is posed afresh");
        var moved = Spawn with { Address = 0x9990 };
        rig.Tracked.Add(moved);
        rig.Target = moved;
        rig.Step();
        Assertions.Check(rig.Picks.SequenceEqual([Spawn, Spawn, moved]), "gone: a target at the same index and another address is a new target");
    }

    static void PickWins()
    {
        var rig = new SyncRig { Target = Player, PickSetsTarget = true };
        rig.Step();
        rig.Picks.Clear();
        // The user clicks a row as the target changes in the game, in the same tick.
        rig.Sync.Picked(Spawn);
        rig.Target = Brio;
        rig.Step();
        rig.Step();
        Assertions.Check(rig.Targets.SequenceEqual([Spawn]) && rig.Picks.Count == 0, "both: the pick wins and becomes the target");

        var off = new SyncRig { Target = Player };
        off.Step();
        off.Picks.Clear();
        off.Sync.Picked(Spawn);
        off.Target = Brio;
        off.Step();
        off.Step();
        Assertions.Check(off.Picks.Count == 0 && off.Targets.Count == 0, "both: with the pick setting off, the pick still wins; the target change isn't followed");
        off.Target = Player;
        off.Step();
        Assertions.Check(off.Picks.SequenceEqual([Player]), "both: the next target change is followed again");
    }

    /// <summary>
    /// Only <see cref="TargetSync.Picked"/> asks for a target set: the tracker gaining or losing actors sets nothing. That a spawn or the
    /// editor's own fallback never calls it is structural (only <c>PoseEditor.PickActor</c> raises <c>ActorPicked</c>) and is checked in the game.
    /// </summary>
    static void TargetSetOnlyByPicks()
    {
        var rig = new SyncRig { Target = Player, PickSetsTarget = true };
        rig.Step();
        rig.Picks.Clear();
        rig.Tracked.Add(new ActorId(203, 0x4000));
        rig.Step();
        rig.Tracked.Remove(Spawn);
        rig.Sync.ActorGone(Spawn.ObjectIndex);
        rig.Step();
        Assertions.Check(rig.Targets.Count == 0 && rig.Picks.Count == 0, "no pick: actors tracked or dropped without a pick never set the target");
    }

    static void TargetSyncOff()
    {
        var rig = new SyncRig { Target = Player, TargetPicks = false };
        rig.Step();
        rig.Target = Brio;
        rig.Step();
        Assertions.Check(rig.Picks.Count == 0, "off: with the target setting off, a target is never posed");
        rig.TargetPicks = true;
        rig.Step();
        Assertions.Check(rig.Picks.Count == 0, "off: turned on, the target that was already there isn't posed until it changes");
        rig.Target = Spawn;
        rig.Step();
        Assertions.Check(rig.Picks.SequenceEqual([Spawn]), "off: turned on, the next target is posed");
    }

    static void PicksClicks()
    {
        var picks = new ActorPicks();
        var third = new ActorId(203, 0x2100);
        ActorId[] order = [Player, Spawn, third, Brio];
        picks.Click(Spawn, false, false, order);
        Assertions.Check(picks.Picked.SequenceEqual([Spawn]) && picks.Anchor == Spawn, "picks: a plain click picks one row");
        picks.Click(Brio, true, false, order);
        Assertions.Check(picks.Picked.SequenceEqual([Spawn, Brio]), "picks: Ctrl+click adds a row");
        picks.Click(Spawn, true, false, order);
        Assertions.Check(picks.Picked.SequenceEqual([Brio]), "picks: Ctrl+click on a picked row takes it out");
        picks.Click(Player, false, false, order);
        picks.Click(third, false, true, order);
        Assertions.Check(picks.Picked.SequenceEqual([Player, Spawn, third]) && picks.Anchor == Player, "picks: Shift+click picks the run from the last click, in the list's order");
        picks.Click(Brio, true, true, order);
        Assertions.Check(picks.Count == 4, "picks: Ctrl+Shift+click adds the run");
        picks.Click(Spawn, false, false, order);
        Assertions.Check(picks.Picked.SequenceEqual([Spawn]), "picks: a plain click starts over");
    }

    static void PicksPruned()
    {
        var picks = new ActorPicks();
        ActorId[] order = [Player, Spawn, Brio];
        picks.Click(Player, false, false, order);
        picks.Click(Brio, false, true, order);
        // The spawn at 202 was deleted and another took its index at a new address.
        HashSet<ActorId> tracked = [Player, Brio, Spawn with { Address = 0x9990 }];
        Assertions.Check(picks.Prune(tracked.Contains) == 1 && picks.Picked.SequenceEqual([Player, Brio]),
            "prune: a picked actor no longer tracked at its address is dropped on the tick");
        picks.Click(Spawn with { Address = 0x9990 }, true, false, order);
        picks.Forget(202);
        Assertions.Check(picks.Picked.SequenceEqual([Player, Brio]) && picks.Anchor == null, "prune: the tracker's removal drops the index, the anchor with it");
        tracked.Clear();
        picks.Prune(tracked.Contains);
        Assertions.Check(picks.Count == 0, "prune: nothing tracked, nothing picked");
    }

    static void RowRules()
    {
        Assertions.Check(ActorRules.Kind(201, false, 201) == ActorKind.Yours && ActorRules.Kind(202, true, 201) == ActorKind.Ours &&
                         ActorRules.Kind(203, false, 201) == ActorKind.NotOurs && ActorRules.Kind(240, false, 201) == ActorKind.NotOurs,
            "rules: you at 201, our spawns, and everything else not ours");
        Assertions.Check(ActorRules.Kind(200, false, 200) == ActorKind.Yours && ActorRules.Kind(201, false, 200) == ActorKind.NotOurs,
            "rules: your copy at 200, another player's copy at 201 isn't yours");
        Assertions.Check(ActorRules.Kind(201, false, YourCopy.None) == ActorKind.NotOurs, "rules: no copy found, no actor is yours");
        Assertions.Check(ActorRules.Refusal(ActorKind.Ours, ActorAction.Delete) == null, "rules: our spawn can be deleted");
        Assertions.Check(ActorRules.Refusal(ActorKind.NotOurs, ActorAction.Delete) != null && ActorRules.Refusal(ActorKind.Yours, ActorAction.Delete) != null,
            "rules: another tool's actor and your copy can't be deleted");
        Assertions.Check(ActorRules.Refusal(ActorKind.Yours, ActorAction.MoveToYou) != null, "rules: your own copy isn't moved to itself");
        var others = new[] { ActorAction.Pick, ActorAction.Rename, ActorAction.Hide, ActorAction.MoveToYou, ActorAction.MoveToCamera, ActorAction.Clone, ActorAction.Redraw };
        Assertions.Check(others.All(action => ActorRules.Refusal(ActorKind.NotOurs, action) == null && ActorRules.Refusal(ActorKind.Ours, action) == null),
            "rules: every other action is offered on any tracked actor, ours or not");
        Assertions.Check(ActorRules.Label(ActorKind.NotOurs) == "Other", "rules: another tool's actor is marked not ours");
        Assertions.Check(ActorRules.Dimmed(false, false) && ActorRules.Dimmed(false, null) && !ActorRules.Dimmed(false, true),
            "rules: an actor the game isn't drawing (flag off, or no draw object) is greyed, a drawn one isn't");
        Assertions.Check(!ActorRules.Dimmed(true, false) && !ActorRules.Dimmed(true, null), "rules: an actor the user hid isn't greyed, the eye shows it");
        Assertions.Check(ActorRules.Kind(202, true, 201, standIn: true) == ActorKind.Together && ActorRules.Kind(204, false, 201, standIn: true) == ActorKind.Together &&
                         ActorRules.Kind(202, true, 201, standIn: false) == ActorKind.Ours,
            "rules: a GPose Together stand-in is its own kind, our clone or the member's GPose copy alike");
        Assertions.Check(ActorRules.Refusal(ActorKind.Together, ActorAction.Delete) == ActorRules.StandInDelete &&
                         ActorRules.Refusal(ActorKind.Together, ActorAction.Rename) == ActorRules.StandInRename,
            "rules: a stand-in is neither deleted (it would be made again) nor renamed (named after its member)");
        Assertions.Check(new[] { ActorAction.Pick, ActorAction.Hide, ActorAction.MoveToYou, ActorAction.MoveToCamera, ActorAction.Clone }
                             .All(action => ActorRules.Refusal(ActorKind.Together, action) == null),
            "rules: a stand-in can still be picked, hidden here (the eye), moved and cloned");
        Assertions.Check(ActorRules.Label(ActorKind.Together) == "Together" && ActorRules.StandInTip("Bea Rivers") == "Stands in for Bea Rivers (GPose Together).",
            "rules: a stand-in is marked Together, its tooltip naming the member");
        Assertions.Check(ShownNames.Game("Bea Rivers", true, true, 204) == "Actor 4" && ShownNames.Game("Bea Rivers", false, true, 204) == "Bea Rivers",
            "rules: a stand-in's member name is hidden as any player's is, by its GPose index, and shown as it is with the setting off");
    }

    static void CameraHeight()
    {
        var placed = ActorRules.UnderCamera(new Vector3(1, 0.25f, 2), new Vector3(5, 3.5f, -4));
        Assertions.Check(placed == new Vector3(5, 0.25f, -4), "camera: under the camera at the actor's own height");
    }

    static void BringOne()
    {
        var camera = new FreePose(new Vector3(3, 6, -2), 0.7f, -0.6f);
        var (spot, _) = ActorRules.InFrontOfCamera(camera, 0, 1, 0.25f);
        var level = new Vector3(MathF.Sin(0.7f), 0, MathF.Cos(0.7f));
        Assertions.Check(PoseFixture.Near(spot, new Vector3(3, 0.25f, -2) + level * ActorRules.RowDistance),
            "bring: one actor lands the row distance ahead on the level forward, at its own height, the camera's pitch left out");
    }

    static void BringRow()
    {
        // Yaw 0 looks along +Z, and the screen's right is -X then: the first of two is on +X.
        var straight = new FreePose(Vector3.Zero, 0, 0);
        Assertions.Check(PoseFixture.Near(ActorRules.InFrontOfCamera(straight, 0, 2, 0).Spot, new Vector3(0.5f, 0, 2.5f)) &&
                         PoseFixture.Near(ActorRules.InFrontOfCamera(straight, 1, 2, 0).Spot, new Vector3(-0.5f, 0, 2.5f)),
            "bring: two actors 1 m apart, centred, the first on the camera's left");
        var camera = new FreePose(new Vector3(1, 2, 3), -1.2f, 0.4f);
        var right = FreeCameraMotion.Right(camera);
        var spots = Enumerable.Range(0, 3).Select(i => ActorRules.InFrontOfCamera(camera, i, 3, 2).Spot).ToArray();
        var centre = new Vector3(1, 2, 3) + FreeCameraMotion.Level(camera) * ActorRules.RowDistance;
        Assertions.Check(PoseFixture.Near(spots[1], centre) && PoseFixture.Near(spots[1] - spots[0], right * ActorRules.RowSpacing) &&
                         PoseFixture.Near(spots[2] - spots[1], right * ActorRules.RowSpacing),
            "bring: three actors spaced along the screen's right, the middle one on the row's centre, the first leftmost");
    }

    static void BringLongRow()
    {
        var camera = new FreePose(Vector3.Zero, 0, 0);
        Assertions.Check(MathF.Abs(ActorRules.InFrontOfCamera(camera, 0, 3, 0).Spot.Z - ActorRules.RowDistance) < 1e-4f,
            "bring: a row of three keeps the short distance");
        // Seven actors: 3 m either side of the centre, so 3 × 1.8 = 5.4 m away.
        var (first, _) = ActorRules.InFrontOfCamera(camera, 0, 7, 0);
        var (last, _) = ActorRules.InFrontOfCamera(camera, 6, 7, 0);
        Assertions.Check(PoseFixture.Near(first, new Vector3(3, 0, 5.4f)) && PoseFixture.Near(last, new Vector3(-3, 0, 5.4f)),
            "bring: a long row moves back so its ends stay inside a 60° view");
        Assertions.Check(MathF.Atan2(3, 5.4f) < MathF.PI / 6, "bring: the row's end is inside half of a 60° view");
    }

    static void BringFacing()
    {
        var camera = new FreePose(new Vector3(-4, 1, 7), 2.1f, 0.5f);
        var (spot, turn) = ActorRules.InFrontOfCamera(camera, 1, 3, 1);
        var facing = Vector3.Transform(Vector3.UnitZ, turn);
        var toCamera = Vector3.Normalize((camera.Position - spot) with { Y = 0 });
        Assertions.Check(PoseFixture.Near(facing, -FreeCameraMotion.Level(camera)) && PoseFixture.Near(facing, toCamera),
            "bring: the middle actor's +Z turns toward the camera");
        Assertions.Check(PoseFixture.Near(turn, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 2.1f + MathF.PI)) && MathF.Abs(facing.Y) < 1e-5f,
            "bring: the turn is a pure yaw, the camera's pitch left out");
    }

    static void MoveToYouOverride()
    {
        var transforms = new ActorTransforms();
        var start = new ActorTransform(new Vector3(0, 0, 0), Quaternion.Identity, Vector3.One);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1);
        Assertions.Check(!transforms.Place(202, Vector3.UnitX, turn), "move to you: without an override nothing is placed");
        transforms.Set(202, start, start with { Position = new Vector3(4, 0, 4), Scale = new Vector3(1.5f) });
        var before = transforms.Get(202);
        Assertions.Check(transforms.Place(202, new Vector3(1, 0, 2), turn), "move to you: an override is placed");
        var after = transforms.Get(202)!.Value;
        Assertions.Check(after.Value.Position == new Vector3(1, 0, 2) && after.Value.Scale == new Vector3(1.5f) && after.Original.Position == new Vector3(1, 0, 2) &&
                         after.Original.Scale == Vector3.One && MathF.Abs(Quaternion.Dot(after.Value.Rotation, turn)) > 0.9999f,
            "move to you: the override goes to your spot and turn with its scale, and its original with it");
        Assertions.Check(!transforms.Place(202, new Vector3(float.NaN), turn) && transforms.Get(202) == after, "move to you: a place that isn't valid changes nothing");
        transforms.Restore(202, before);
        Assertions.Check(transforms.Get(202)!.Value.Value.Position == new Vector3(4, 0, 4) && transforms.Get(202)!.Value.Original.Position == new Vector3(1, 0, 2),
            "move to you: its undo puts the override back, the game's new place kept as the original");
        transforms.Reset(202);
        Assertions.Check(transforms.TakeRestores().Single().Original.Position == new Vector3(1, 0, 2), "move to you: a reset then leaves the actor where the game has it now");
        Assertions.Check(!transforms.Place(202, Vector3.Zero, turn), "move to you: nothing for an actor without an override");
    }

    /// <summary>
    /// Move to you on an actor without an override moves it in the game alone, no undo step: an undo back to an override from before
    /// takes its original from where the game has the actor now (<see cref="ActorTransforms.GamePlace"/>), so a reset after doesn't
    /// put it back where it stood before the move.
    /// </summary>
    static void MoveToYouUndoAfterReset()
    {
        var transforms = new ActorTransforms();
        var start = new ActorTransform(Vector3.Zero, Quaternion.Identity, Vector3.One);
        var game = start;
        transforms.GamePlace = objectIndex => objectIndex == 202 ? game : null;
        transforms.Set(202, start, start with { Position = new Vector3(4, 0, 4) });
        var set = transforms.Get(202);
        transforms.Reset(202);
        transforms.TakeRestores();
        // Move to you: no override, so the game alone is moved.
        var you = new Vector3(1, 0, 2);
        Assertions.Check(!transforms.Place(202, you, Quaternion.Identity), "undo after move: without an override the place is the game's alone");
        game = start with { Position = you };
        transforms.Restore(202, set);
        Assertions.Check(transforms.Get(202)!.Value.Value.Position == new Vector3(4, 0, 4) && transforms.Get(202)!.Value.Original.Position == you,
            "undo after move: the override comes back with the game's place now as its original");
        transforms.Reset(202);
        Assertions.Check(transforms.TakeRestores().Single().Original.Position == you, "undo after move: a reset leaves the actor where Move to you put it");

        game = start with { Position = new Vector3(float.NaN) };
        transforms.Restore(202, set);
        Assertions.Check(transforms.Get(202)!.Value.Original == set!.Value.Original, "undo after move: a game place that can't be read falls back to the step's original");
        transforms.Reset(202);
        transforms.TakeRestores();
        transforms.GamePlace = null;
        transforms.Restore(202, set);
        Assertions.Check(transforms.Get(202)!.Value.Original == set!.Value.Original, "undo after move: without the game, the step's original");
    }
}
