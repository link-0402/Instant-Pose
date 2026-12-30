using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Undo and redo of the scene (<see cref="SceneHistory"/> and its parts in <c>SceneUndo.cs</c>) on the fake games of the features' own scenarios:
/// a drag is one step, made once the scene stood still or right before an undo; a new step clears redo; the history keeps at most its limit; a
/// step held by another member is refused and stays; a member's changes make no step; a deleted light or prop comes back with its id, folder, link
/// and gobo; only the fields a step changed are written; an actor that went is never linked again; the world's locks, sections, Darken
/// surroundings and the effects go back; a stage still being read becomes no step of its own.
/// </summary>
internal static class SceneUndoScenarios
{
    public static void Run()
    {
        Scenarios.Run(DragIsOneStep);
        Scenarios.Run(UndoTakesTheChangeUnderWay);
        Scenarios.Run(NewStepClearsRedo);
        Scenarios.Run(LimitCaps);
        Scenarios.Run(HeldRefuses);
        Scenarios.Run(MembersChangesAreNoStep);
        Scenarios.Run(MembersLinkLeavesYourChange);
        Scenarios.Run(QuietLobbyReadsNothing);
        Scenarios.Run(OnlyChangedFields);
        Scenarios.Run(DeletedLightComesBack);
        Scenarios.Run(GoneLightSkipped);
        Scenarios.Run(PropComesBack);
        Scenarios.Run(MinionComesBack);
        Scenarios.Run(FollowingIsNoStep);
        Scenarios.Run(ActorGoneNeverLinkedAgain);
        Scenarios.Run(CopiedWorldLight);
        Scenarios.Run(WorldLightsOff);
        Scenarios.Run(CameraLight);
        Scenarios.Run(LocksAndSections);
        Scenarios.Run(DarkenGoesBack);
        Scenarios.Run(Effects);
        Scenarios.Run(StageShownAndHidden);
        Scenarios.Run(StageStillRead);
        Scenarios.Run(StudioSet);
        Scenarios.Run(GPoseEndClears);
    }

    private static readonly ActorId One = new(202, 0x2000);

    private const string Hand = "j_te_r";

    private static readonly PropModel Meol = new(9001, 269, 1);

    private sealed class BoneGame : IBoneLinkGame
    {
        public readonly HashSet<ActorId> Actors = [One];
        public WorldPlace Place = new(new Vector3(2, 1, 0), Quaternion.Identity);
        public bool InGPose => true;

        public bool Tracked(ActorId actor) => Actors.Contains(actor);

        public WorldPlace? Bone(ActorId actor, string bone) => Actors.Contains(actor) && bone == Hand ? Place : null;
    }

    /// <summary>A history over some parts, its clock and GPose, and the frames the plugin gives it.</summary>
    private class Bench
    {
        public SceneHistory History = null!;
        public readonly List<string> Warnings = [];
        public bool GPosing = true;
        private long now = 1000;

        protected void Use(params ISceneParts[] parts)
        {
            History = new SceneHistory(parts, () => GPosing, Warnings.Add, () => now);
            History.Tick(false);
        }

        public void Frame(bool busy = false, long milliseconds = 16)
        {
            now += milliseconds;
            History.Tick(busy);
        }

        /// <summary>Half a second with nothing held.</summary>
        public void Rest()
        {
            for (var i = 0; i < 32; i++)
                Frame();
        }

        /// <summary>One change and the rest after it: one step.</summary>
        public void Step(Action change)
        {
            change();
            Rest();
        }

        /// <summary>Another member's change, said right before as the lobby's scene sync says it.</summary>
        public void Member(Action change) => History.Absorb(() =>
        {
            History.Changing();
            change();
        });
    }

    /// <summary>One number as a scene part, and how often it was read.</summary>
    private sealed class Counted : Bench, ISceneParts
    {
        public int Value = 1;
        public int Reads;

        public Counted() => Use(this);

        public bool Settled => true;

        public void Read(Dictionary<SceneKey, object> state)
        {
            Reads++;
            state[new SceneKey(ScenePart.Void)] = Value;
        }

        public void Rebase(Dictionary<SceneKey, object> kept, IReadOnlyDictionary<SceneKey, object> now)
        {
        }

        public string? Refusal(SceneKey key) => null;

        public string? Put(SceneChange change)
        {
            Value = (int)change.To!;
            return null;
        }
    }

    /// <summary>The lights, props, folders and links on their fake games.</summary>
    private sealed class Objects : Bench
    {
        public readonly LightScenarios.FakeGame LightGame = new();
        public readonly PropScenarios.FakeGame PropGame = new();
        public readonly BoneGame Bones = new();
        public readonly LightList Lights;
        public readonly PropSpawns Props;
        public readonly SceneTree Tree;
        public readonly LightSetupGroups Groups;
        public readonly BoneLinkList Links;
        public string? Held;

        public Objects()
        {
            Lights = new LightList(LightGame);
            Props = new PropSpawns(PropGame);
            Tree = new SceneTree();
            Groups = new LightSetupGroups(Lights, Tree);
            Links = new BoneLinkList(Bones, Lights, Props);
            Use(new SceneObjectParts(Lights, Props, Tree, Groups, Links, _ => Held));
        }

        public int Light()
        {
            var id = Lights.Add((uint)LightShapeId.SpotLight).Light!.Id;
            Rest();
            return id;
        }

        public LightValues Values(int id) => Lights.Read(id)!.Value.Values;

        public void Brightness(int id, float value) => Lights.Set(id, default(LightValues) with { Intensity = value }, LightFields.Intensity);

        public void Move(int id, Vector3 to) => Lights.Set(id, default(LightValues) with { Position = to }, LightFields.Position);
    }

    static void DragIsOneStep()
    {
        var f = new Objects();
        var id = f.Light();
        Assertions.Check(f.History.UndoCount == 1, $"drag: a light added is one step ({f.History.UndoCount})");
        var before = f.Values(id);
        for (var i = 1; i <= 40; i++)
        {
            f.Move(id, new Vector3(i, 0, 0));
            f.Frame(busy: true);
        }
        Assertions.Check(f.History.UndoCount == 1, "drag: no step while the mouse is down, however long");
        f.Rest();
        Assertions.Check(f.History.UndoCount == 2 && f.History.CanUndo, $"drag: one step once let go ({f.History.UndoCount})");
        Assertions.Check(f.History.Undo() == (true, null) && f.Values(id) == before, "drag: undo puts it back where the drag began");
        Assertions.Check(f.History.Redo() == (true, null) && f.Values(id).Position == new Vector3(40, 0, 0), "drag: redo puts it where the drag ended");
        f.Rest();
        Assertions.Check(f.History is { UndoCount: 2, RedoCount: 0 }, "drag: an undo and a redo make no step of their own");
        Assertions.Check(f.History.Undo().Done && f.History.Undo().Done && f.Lights.Count == 0, "drag: undone past the add, the light is gone");
        Assertions.Check(f.History.Undo() == (false, SceneHistory.NothingToUndo) && f.History.Problem == null, "drag: nothing left to undo");
    }

    static void UndoTakesTheChangeUnderWay()
    {
        var f = new Objects();
        var id = f.Light();
        var before = f.Values(id);
        f.Brightness(id, 7);
        Assertions.Check(f.History.Undo().Done && f.Values(id) == before && f.History.UndoCount == 1, "at once: an undo right after a change undoes that change");
        Assertions.Check(f.History.Redo().Done && f.Values(id).Intensity == 7, "at once: and it can be redone");
    }

    static void NewStepClearsRedo()
    {
        var f = new Objects();
        var id = f.Light();
        f.Step(() => f.Brightness(id, 7));
        f.History.Undo();
        Assertions.Check(f.History.CanRedo, "redo: there after an undo");
        f.Step(() => f.Brightness(id, 9));
        Assertions.Check(f.History is { CanRedo: false, RedoCount: 0 } && f.History.Redo() == (false, SceneHistory.NothingToRedo) && f.Values(id).Intensity == 9,
            "redo: a new change clears it");
    }

    static void LimitCaps()
    {
        var f = new Objects();
        var id = f.Light();
        for (var i = 1; i <= SceneHistory.Limit + 5; i++)
        {
            f.Brightness(id, i);
            f.History.Commit();
        }
        Assertions.Check(f.History.UndoCount == SceneHistory.Limit, $"limit: at most {SceneHistory.Limit} steps ({f.History.UndoCount})");
        while (f.History.Undo().Done)
        {
        }
        Assertions.Check(f.Values(id).Intensity == 5, $"limit: the oldest steps went ({f.Values(id).Intensity})");
    }

    static void HeldRefuses()
    {
        var f = new Objects();
        var id = f.Light();
        f.Step(() => f.Brightness(id, 7));
        f.Held = "Alice is editing it.";
        Assertions.Check(f.History.Undo() == (false, "Alice is editing it.") && f.Values(id).Intensity == 7 && f.History.UndoCount == 2 && f.History.Problem != null,
            "held: refused with who holds it, the step kept");
        f.Held = null;
        Assertions.Check(f.History.Undo().Done && f.Values(id).Intensity != 7 && f.History.Problem == null, "held: undone once let go");
    }

    static void MembersChangesAreNoStep()
    {
        var f = new Objects();
        var mine = f.Light();
        var before = f.Values(mine);
        var theirs = 0;
        f.Brightness(mine, 7);
        f.Member(() =>
        {
            theirs = f.Lights.Add((uint)LightShapeId.SpotLight).Light!.Id;
            f.Brightness(theirs, 3);
        });
        f.Rest();
        Assertions.Check(f.History.UndoCount == 2, $"members: only your own change is a step ({f.History.UndoCount})");
        Assertions.Check(f.History.Undo().Done && f.Values(mine) == before && f.Lights.Find(theirs) != null && f.Values(theirs).Intensity == 3,
            "members: undo leaves their light alone");
        // A member dragging meanwhile doesn't hold your steps up, and a change cut short is still theirs.
        f.Brightness(mine, 9);
        for (var i = 0; i < 40; i++)
        {
            f.Member(() => f.Move(theirs, new Vector3(i, 0, 0)));
            f.Frame();
        }
        Assertions.Check(f.History is { UndoCount: 2, RedoCount: 0 }, "members: your change becomes a step while they drag");
        f.History.Undo();
        try
        {
            f.Member(() =>
            {
                f.Brightness(theirs, 5);
                throw new InvalidOperationException("cut short");
            });
        }
        catch (InvalidOperationException)
        {
        }
        f.Rest();
        Assertions.Check(f.History is { UndoCount: 1, RedoCount: 1 }, "members: what they changed before a failure is no step");
        f.Member(() => f.Brightness(mine, 4));
        Assertions.Check(f.History is { UndoCount: 1, RedoCount: 1 }, "members: their change to your light keeps your redo");
    }

    /// <summary>A member's link goes on a light and a prop while you change them: your change is a step still, and undone without the link.</summary>
    static void MembersLinkLeavesYourChange()
    {
        var f = new Objects();
        var light = f.Light();
        var prop = f.Props.Add(Meol, 3, 7, "Gigantic Meol").Prop!.Id;
        f.Rest();
        var steps = f.History.UndoCount;
        var before = f.Values(light).Intensity;
        void Link() => f.Member(() =>
        {
            f.Links.Attach(BoneLinkTarget.Light(light), One, Hand);
            f.Links.Attach(BoneLinkTarget.Prop(prop), One, Hand);
        });
        // Dragged on after it, then once let go but not a step yet.
        foreach (var dragging in new[] { true, false })
        {
            f.Brightness(light, 5);
            f.Props.SetHidden(prop, true);
            f.Frame(busy: dragging, milliseconds: 120);
            Link();
            Assertions.Require(f.Links.Links.Count == 2, "a member's link: on both");
            if (dragging)
                f.Brightness(light, 7);
            f.Rest();
            Assertions.Check(f.History.UndoCount == steps + 1, $"a member's link: your change is a step ({f.History.UndoCount - steps}, dragging {dragging})");
            Assertions.Check(f.History.Undo().Done && f.Values(light).Intensity == before && !f.Props.Find(prop)!.Hidden && f.Links.Links.Count == 2,
                $"a member's link: undone from its start, the links left on ({f.Values(light).Intensity}, dragging {dragging})");
            f.Member(() =>
            {
                f.Links.Detach(BoneLinkTarget.Light(light));
                f.Links.Detach(BoneLinkTarget.Prop(prop));
            });
            f.Rest();
            Assertions.Require(f.Links.Links.Count == 0 && f.History.UndoCount == steps, "a member's link: off again, no step");
        }
    }

    static void QuietLobbyReadsNothing()
    {
        var f = new Counted();
        f.Reads = 0;
        for (var i = 0; i < 100; i++)
            f.History.Absorb(() => { });
        Assertions.Check(f.Reads == 0, $"quiet lobby: a tick that changes nothing reads nothing ({f.Reads} reads)");
        f.History.Absorb(() =>
        {
            for (var i = 0; i < 5; i++)
            {
                f.History.Changing();
                f.Value++;
            }
        });
        Assertions.Check(f.Reads == 2, $"quiet lobby: a tick with changes reads once before the first and once after the last ({f.Reads} reads)");
        f.Rest();
        Assertions.Check(f.History.UndoCount == 0, "quiet lobby: all five are the member's");
        // Outside a member's tick it says nothing: the next change is yours.
        f.Reads = 0;
        f.History.Changing();
        Assertions.Check(f.Reads == 0, "quiet lobby: nothing read outside a member's tick");
        f.Step(() => f.Value = 20);
        Assertions.Check(f.History.UndoCount == 1 && f.History.Undo().Done && f.Value == 6, $"quiet lobby: your own change is a step still ({f.Value})");
        f.GPosing = false;
        f.Reads = 0;
        f.History.Absorb(f.History.Changing);
        Assertions.Check(f.Reads == 0, "quiet lobby: nothing read out of GPose");
    }

    static void OnlyChangedFields()
    {
        var f = new Objects();
        var id = f.Light();
        f.Step(() => f.Brightness(id, 7));
        f.Member(() => f.Move(id, new Vector3(5, 5, 5)));
        f.LightGame.Calls.Clear();
        f.History.Undo();
        var writes = f.LightGame.Calls.Where(call => call.StartsWith("write", StringComparison.Ordinal)).ToArray();
        Assertions.Check(writes.Length == 1 && writes[0].EndsWith(" Intensity", StringComparison.Ordinal) && f.Values(id).Position == new Vector3(5, 5, 5),
            $"fields: only the brightness is written back ({string.Join(", ", writes)})");
        f.Step(() => f.Lights.SetVisible(id, false));
        Assertions.Check(f.History.Undo().Done && !f.Lights.Find(id)!.Hidden && f.History.Redo().Done && f.Lights.Find(id)!.Hidden, "fields: hidden and shown again");
    }

    static void DeletedLightComesBack()
    {
        var f = new Objects();
        int first = f.Light(), second = f.Light(), third = f.Light();
        var folder = Guid.Empty;
        f.Step(() =>
        {
            folder = f.Tree.Create("Key lights", SceneGroup.Lights).Folder!.Value;
            f.Tree.Move(SceneNode.Of(SceneItem.Light(second)), folder);
        });
        f.Step(() => f.Links.Attach(BoneLinkTarget.Light(second), One, Hand));
        f.Step(() => f.Brightness(second, 7));
        var before = f.Lights.Find(second)!;
        var values = f.Values(second);
        var steps = f.History.UndoCount;
        f.Step(() =>
        {
            f.Lights.Delete(second);
            f.Links.Step();
        });
        Assertions.Check(f.History.UndoCount == steps + 1 && f.Links.Links.Count == 0, "delete: one step");
        Assertions.Check(f.History.Undo() == (true, null) && f.Lights.Find(second) is { } back && back.Label == before.Label && f.Values(second) == values,
            "delete: undo makes the light again with its id, name and values");
        Assertions.Check(f.Lights.Views.Select(light => light.Id).SequenceEqual([first, second, third]), "delete: at its old place in the list");
        Assertions.Check(f.Tree.Find(folder) is { Children: [{ IsFolder: false } child] } && child.Item == SceneItem.Light(second), "delete: in its folder again");
        Assertions.Check(f.Links.Find(BoneLinkTarget.Light(second)) is { Link: { } link } && link.Actor == One && link.Bone == Hand, "delete: on its bone again");
        // The steps before it still name it.
        Assertions.Check(f.History.Undo().Done && f.Values(second).Intensity != 7 && f.History.Undo().Done && f.Links.Links.Count == 0, "delete: earlier steps undo on it too");
        Assertions.Check(f.History.Undo().Done && f.Tree.Folders.Count == 0, "delete: the folder made goes with its step");
        for (var i = 0; i < 4; i++)
            Assertions.Check(f.History.Redo() == (true, null), $"delete: redo {i + 1} of 4");
        Assertions.Check(f.Lights.Find(second) == null && f.Lights.Count == 2, "delete: all redone, the light is deleted again");
        var added = f.Light();
        Assertions.Check(added > third && f.LightGame.Violations.Count == 0, "delete: a new light gets an id of its own");
    }

    static void GoneLightSkipped()
    {
        var f = new Objects();
        int first = f.Light(), second = f.Light();
        f.Step(() =>
        {
            f.Brightness(first, 7);
            f.Brightness(second, 7);
        });
        f.Member(() => f.Lights.Delete(first));
        var (done, problem) = f.History.Undo();
        Assertions.Check(done && problem != null && problem.Contains("gone", StringComparison.Ordinal) && f.History.Problem == problem && f.Values(second).Intensity != 7 &&
                         f.Lights.Count == 1, $"gone: a member deleted it: said, the rest undone ({problem})");
    }

    static void PropComesBack()
    {
        var f = new Objects();
        var id = 0;
        f.Step(() => id = f.Props.Add(Meol, 3, 7, "Gigantic Meol").Prop!.Id);
        f.Step(() => f.Props.SetTransform(id, new ActorTransform(new Vector3(4, 5, 6), Quaternion.Identity, new Vector3(2))));
        f.Step(() => f.Props.Restain(id, 1, 2));
        f.Step(() => f.Props.SetHidden(id, true));
        var before = f.Props.Find(id)!;
        f.Step(() => f.Props.Delete(id));
        Assertions.Check(f.History.Undo() == (true, null) && f.Props.Find(id) is { } back && back with { Address = before.Address, Reloading = before.Reloading } == before,
            "prop: made again as it was, hidden");
        Assertions.Check(f.History.Undo().Done && !f.Props.Find(id)!.Hidden, "prop: shown again");
        Assertions.Check(f.History.Undo().Done && f.Props.Find(id) is { Stain0: 3, Stain1: 7 }, "prop: its stains back");
        Assertions.Check(f.History.Undo().Done && f.Props.Find(id)!.Transform.Scale == Vector3.One, "prop: its place and size back");
        Assertions.Check(f.History.Undo().Done && f.Props.Count == 0 && f.PropGame.Violations.Count == 0, "prop: gone with its add");
    }

    static void MinionComesBack()
    {
        var f = new Objects();
        var original = MinionPropScenarios.Room;
        var edited = original with { Options = [1, 2] };
        var id = 0;
        f.Step(() => id = f.Props.Add(default, minion: original).Prop!.Id);
        f.Step(() => f.Props.SetOptions(id, edited));
        f.Step(() => f.Props.Delete(id));
        Assertions.Check(f.History.Undo().Done && f.Props.Find(id)?.Minion == edited, "minion undo restores the prop and its options");
        Assertions.Check(f.History.Undo().Done && f.Props.Find(id)?.Minion == original, "minion undo restores just the previous choices");
        Assertions.Check(f.History.Redo().Done && f.Props.Find(id)?.Minion == edited && f.PropGame.Calls.Count == 0,
            "minion redo never passes a minion to the weapon backend");
    }

    static void FollowingIsNoStep()
    {
        var f = new Objects();
        var id = f.Light();
        var before = f.Values(id);
        f.Step(() => f.Links.Attach(BoneLinkTarget.Light(id), One, Hand));
        var steps = f.History.UndoCount;
        for (var i = 1; i <= 40; i++)
        {
            f.Bones.Place = new WorldPlace(new Vector3(2, 1, i), Quaternion.Identity);
            f.Links.Step();
            f.Frame();
        }
        f.Rest();
        Assertions.Check(f.Values(id).Position != before.Position && f.History.UndoCount == steps, "follow: a light its bone moves makes no steps");
        Assertions.Check(f.History.Undo().Done && f.Links.Links.Count == 0 && f.Values(id) == before, "follow: undoing the attach puts it back where it was attached from");
    }

    static void ActorGoneNeverLinkedAgain()
    {
        var f = new Objects();
        var id = f.Light();
        f.Step(() => f.Links.Attach(BoneLinkTarget.Light(id), One, Hand));
        f.Step(() => f.Links.Detach(BoneLinkTarget.Light(id)));
        f.History.Undo();
        var steps = f.History.UndoCount;
        // The actor goes, and another takes its index and address.
        f.Bones.Actors.Remove(One);
        f.Links.ActorGone(One.ObjectIndex);
        f.History.Rewrite(value => SceneObjectParts.ForgetActor(value, One.ObjectIndex));
        f.Rest();
        Assertions.Check(f.History.UndoCount == steps, "actor gone: the link the game dropped is no step");
        f.Bones.Actors.Add(One);
        f.History.Undo();
        var (done, problem) = f.History.Redo();
        Assertions.Check(done && problem != null && f.Links.Links.Count == 0 && f.Lights.Find(id) != null, $"actor gone: redo doesn't attach to the next actor there ({problem})");

        // Dropped by the link's own step, before the actor's end is heard.
        var g = new Objects();
        id = g.Light();
        g.Step(() => g.Links.Attach(BoneLinkTarget.Light(id), One, Hand));
        g.Bones.Actors.Remove(One);
        g.Links.Step();
        g.Rest();
        Assertions.Check(g.Links.Links.Count == 0 && g.History.UndoCount == 2, "actor gone: nor is one its own step dropped");
    }

    static void CopiedWorldLight()
    {
        var f = new Objects();
        var world = f.LightGame.WorldOn(default(LightValues) with { LightShape = (uint)LightShapeId.SpotLight, Position = new Vector3(1, 2, 3), Rotation = Quaternion.Identity, Scale = Vector2.One, Intensity = 2 });
        var id = 0;
        f.Lights.WalkWorld();
        f.Step(() => id = f.Lights.Import(world).Light!.Id);
        Assertions.Check(f.LightGame.Hidden.Contains(world), "copy: the world light is off under its copy");
        Assertions.Check(f.History.Undo().Done && f.Lights.Find(id) == null && !f.LightGame.Hidden.Contains(world), "copy: undone, the world light is back on");
        Assertions.Check(f.History.Redo() == (true, null) && f.Lights.Find(id) is { Imported: true } && f.LightGame.Hidden.Contains(world), "copy: redone, off under its copy again");
    }

    static void WorldLightsOff()
    {
        var f = new Objects();
        LightValues At(float x) => default(LightValues) with { LightShape = (uint)LightShapeId.SpotLight, Position = new Vector3(x, 0, 0), Rotation = Quaternion.Identity, Scale = Vector2.One };
        nint a = f.LightGame.WorldOn(At(1)), b = f.LightGame.WorldOn(At(2));
        f.Lights.WalkWorld();
        f.Step(() => f.Lights.SetWorldOnMany([a, b], false));
        Assertions.Check(f.Lights.WorldOff.Count == 2 && f.History.UndoCount == 1, "world lights: turned off, one step");
        Assertions.Check(f.History.Undo().Done && f.Lights.WorldOff.Count == 0 && f.LightGame.Hidden.Count == 0, "world lights: on again");

        // Another light stands at the address of one of them now.
        f.LightGame.Live[b] = At(50);
        Assertions.Check(f.History.Redo().Done && f.Lights.WorldOff.Keys.SequenceEqual([a]), "world lights: only one still where it was is turned off again");

        // The game unloads one that is off, with a change of yours undone.
        var g = new Objects();
        (a, b) = (g.LightGame.WorldOn(At(1)), g.LightGame.WorldOn(At(2)));
        g.Lights.WalkWorld();
        g.Step(() => g.Lights.SetWorldOnMany([a, b], false));
        g.Light();
        g.History.Undo();
        g.LightGame.Vanish(b);
        g.Lights.KeepOriginalsHidden();
        g.Rest();
        Assertions.Check(g.Lights.WorldOff.Keys.SequenceEqual([a]) && g.History is { UndoCount: 1, RedoCount: 1 },
            $"world lights: one the game unloads is no step and keeps the redo ({g.History.UndoCount} and {g.History.RedoCount})");
        g.Step(() => g.Lights.SetWorldOnMany([a], true));
        Assertions.Check(g.History is { UndoCount: 2, RedoCount: 0 }, "world lights: one you turn on yourself is a step");
    }

    static void CameraLight()
    {
        var f = new Objects();
        f.LightGame.CameraOn(1, default(LightValues) with { LightShape = (uint)LightShapeId.SpotLight, Intensity = 2, Range = 5, Rotation = Quaternion.Identity, Scale = Vector2.One });
        f.Lights.Step();
        f.Rest();
        Assertions.Check(f.History.UndoCount == 0, "camera light: the game's own, no step");
        f.Step(() => f.Lights.SetCamera(1, default(LightValues) with { Intensity = 8 }, LightFields.Intensity));
        Assertions.Check(f.History.Undo() == (true, null) && f.Lights.ReadCamera(1)!.Value.Values.Intensity == 2 && f.Lights.CameraViews[1].Touched == LightFields.None,
            "camera light: the game's brightness back, nothing left changed");
        Assertions.Check(f.History.Redo() == (true, null) && f.Lights.ReadCamera(1)!.Value.Values.Intensity == 8, "camera light: redone");
        f.LightGame.CameraOn(1, default(LightValues) with { LightShape = (uint)LightShapeId.SpotLight, Intensity = 3, Rotation = Quaternion.Identity, Scale = Vector2.One });
        f.Lights.Step();
        f.Rest();
        Assertions.Check(f.History.UndoCount == 1, $"camera light: another light in its slot is no step ({f.History.UndoCount})");
    }

    /// <summary>The World tab's classes on the environment record's fake game, with Darken surroundings and no festivals.</summary>
    private sealed class World : Bench
    {
        public readonly EnvironmentRecordScenarios.Fixture Env = new();
        public readonly DarkenSurroundings Darken;
        public string? Held;

        public World()
        {
            Darken = new DarkenSurroundings(Env.Sections, Env.Water);
            var festivals = new WorldFestivalEdits(Env.Game, Env.Baseline, FestivalCatalog.Load(), () => GPosing, () => null);
            Use(new SceneWorldParts(Env.Locks, Env.Sections, Env.Water, Darken, festivals, () => Held));
        }

        public void Fog(float distance) => Set(values => values with { Fog = values.Fog with { Distance = distance } });

        private void Set(Func<EnvLayout, EnvLayout> change) => Env.Plan = Env.Plan with { Values = change(Env.Plan.Values) };
    }

    static void LocksAndSections()
    {
        var f = new World();
        f.Step(() => f.Env.Locks.SetTime(5000));
        f.Step(() => f.Env.Locks.SetTime(9000));
        f.Step(() => f.Env.Locks.SetWeather(3));
        f.Step(() => f.Env.Sections.SwitchOn(WorldParts.Fog));
        var found = f.Env.Plan.Values.Fog.Distance;
        f.Step(() => f.Fog(77));
        f.Step(() => f.Env.Water.Freeze());
        Assertions.Check(f.History.UndoCount == 6, $"world: each change a step ({f.History.UndoCount})");
        Assertions.Check(f.History.Undo().Done && !f.Env.Water.WaterFrozen, "world: the water flows again");
        Assertions.Check(f.History.Undo().Done && f.Env.Plan.Values.Fog.Distance == found && f.Env.Sections.On == WorldParts.Fog, "world: the fog back, its section still on");
        Assertions.Check(f.History.Undo().Done && f.Env.Sections.On == WorldParts.None, "world: the section off");
        Assertions.Check(f.History.Undo().Done && !f.Env.Locks.WeatherLocked && f.Env.Locks.HeldTime == 9000, "world: the weather let go, the time still held");
        Assertions.Check(f.History.Undo().Done && f.Env.Locks.HeldTime == 5000, "world: the time before");
        Assertions.Check(f.History.Undo().Done && !f.Env.Locks.TimeLocked, "world: the time let go");
        for (var i = 0; i < 6; i++)
            f.History.Redo();
        Assertions.Check(f.Env.Locks is { HeldTime: 9000, HeldWeather: 3 } && f.Env.Plan.Values.Fog.Distance == 77 && f.Env.Water.WaterFrozen && f.History.UndoCount == 6,
            "world: all redone");
        f.Held = "Alice has control.";
        Assertions.Check(f.History.Undo() == (false, "Alice has control.") && f.Env.Water.WaterFrozen, "world: refused while another member has control");
    }

    static void DarkenGoesBack()
    {
        var f = new World();
        f.Step(() => f.Darken.Set(40));
        var held = f.Env.Plan.Values;
        f.Step(() => f.Darken.Set(80));
        Assertions.Check(f.History.Undo().Done && f.Darken.Percent == 40 && f.Env.Plan.Values.Lighting.SunLightColor == held.Lighting.SunLightColor, "darken: back at 40, its colours too");
        f.Darken.Step();
        Assertions.Check(f.Darken.Percent == 40, "darken: the slider still knows what it wrote");
        f.Rest();
        Assertions.Check(f.History.Undo().Done && f.Darken.Percent == 0 && f.Env.Sections.On == WorldParts.None, "darken: at 0, the sections it switched on are off");
        Assertions.Check(f.History.Redo().Done && f.Darken.Percent == 40 && f.Darken.Set(0) == null && f.Env.Sections.On == WorldParts.None, "darken: redone, it still ends by itself at 0");
    }

    private sealed class Fx : Bench
    {
        public readonly PostFxController Effects = new(new PostFxScenarios.FakePostFxHost { InGPose = true });
        public string? Held;

        public Fx() => Use(new SceneEffectParts(Effects, () => Held));
    }

    static void Effects()
    {
        var f = new Fx();
        f.Step(() => f.Effects.SetSsgi(f.Effects.Ssgi with { Enabled = true }));
        f.Step(() => f.Effects.SetShaderLights(f.Effects.ShaderLights with { Enabled = true, Lights = [.. f.Effects.ShaderLights.Lights] }));
        Assertions.Check(f.History.UndoCount == 2, $"effects: each a step ({f.History.UndoCount})");
        f.Step(() => f.Effects.SetShaderLights(f.Effects.ShaderLights with { }));
        f.Step(() => f.Effects.SetBypass(true));
        Assertions.Check(f.History.UndoCount == 2, "effects: the same settings set again, and the bypass, are no steps");
        f.Held = "Alice has control.";
        Assertions.Check(!f.History.Undo().Done, "effects: the shader lights are shared, so refused");
        f.Held = null;
        Assertions.Check(f.History.Undo().Done && f.Effects is { ShaderLights.Enabled: false, Ssgi.Enabled: true }, "effects: the shader lights off, the rest left");
        f.Held = "Alice has control.";
        Assertions.Check(f.History.Undo().Done && !f.Effects.Ssgi.Enabled, "effects: one that isn't shared is yours to undo");
    }

    private sealed class Sets : Bench
    {
        public readonly StageScenarios.LayeredDuty Duty = new();
        public readonly StageScenarios.Fixture Stage;
        public readonly StudioSetScenarios.Fixture Studio = new();

        public Sets()
        {
            var config = new Configuration();
            Stage = new StageScenarios.Fixture(Duty.Generate, []);
            Stage.Stage.LayerChoices = new StageLayerChoices(() => config.StageLayerSets, () => { });
            Use(new SceneSetParts(Stage.Stage, Studio.Sets, Stage.Void, () => null));
        }

        /// <summary>Frames until the stage asked for stands.</summary>
        public void Stand()
        {
            for (var i = 0; i < 50 && Stage.Stage.PendingShow != null; i++)
            {
                Stage.Frame();
                Frame();
            }
            Rest();
        }
    }

    static void StageShownAndHidden()
    {
        var f = new Sets();
        f.Stage.Stage.Request("tt997");
        f.Stand();
        Assertions.Check(f.Stage.Stage.Scene?.Id == "tt997" && f.Stage.Void.On && f.History.UndoCount == 1, $"stage: shown, one step with its void ({f.History.UndoCount})");
        var offset = f.Stage.Stage.Offset;
        f.Step(() => f.Stage.Stage.MoveTo(offset + new Vector3(3, 0, 0)));
        f.Step(() => f.Stage.Stage.SetLayer(997, 2, true));
        Assertions.Check(f.History.Undo().Done && !f.Stage.Stage.Scene!.Layers![2].On, "stage: the layer off again");
        Assertions.Check(f.History.Undo().Done && f.Stage.Stage.Offset == offset, "stage: moved back");
        Assertions.Check(f.History.Undo().Done && !f.Stage.Stage.On && !f.Stage.Void.On, "stage: hidden, the zone back");
        f.Rest();
        Assertions.Check(f.History is { UndoCount: 0, RedoCount: 3 }, "stage: undone without a new step");
        for (var i = 0; i < 3; i++)
        {
            f.History.Redo();
            f.Stand();
        }
        Assertions.Check(f.Stage.Stage.Offset == offset + new Vector3(3, 0, 0) && f.Stage.Stage.Scene!.Layers![2].On && f.Stage.Void.On && f.History is { UndoCount: 3, RedoCount: 0 },
            $"stage: all redone ({f.History.UndoCount} and {f.History.RedoCount})");
    }

    static void StageStillRead()
    {
        var f = new Sets();
        f.Stage.Stage.Request("tt997");
        f.Stand();
        var offset = f.Stage.Stage.Offset;
        f.Step(() => f.Stage.Stage.SetSkyWeather(2));
        f.Step(() => f.Stage.Stage.Hide());
        Assertions.Check(f.History.UndoCount == 3, $"reading: shown, another sky and hidden are three steps ({f.History.UndoCount})");
        f.Duty.Reading = true;
        f.History.Undo();
        for (var i = 0; i < 40; i++)
        {
            f.Stage.Frame();
            f.Frame();
        }
        Assertions.Check(f.History is { UndoCount: 2, RedoCount: 1 }, "reading: no step while the stage's files are read");
        f.Duty.Reading = false;
        f.Stand();
        Assertions.Check(f.Stage.Stage.On && f.Stage.Stage.Offset == offset && f.Stage.Void.On && f.Stage.Sky.Weather == 2 && f.History is { UndoCount: 2, RedoCount: 1 },
            $"reading: it stands where it was, its void and sky with it, and redo is still there ({f.History.UndoCount} and {f.History.RedoCount})");
        Assertions.Check(f.History.Redo().Done && !f.Stage.Stage.On && !f.Stage.Void.On, "reading: hidden again by redo");
    }

    static void StudioSet()
    {
        var f = new Sets();
        f.Step(() => f.Studio.Sets.Place("Low-key"));
        var origin = f.Studio.Sets.Origin;
        f.Step(() => f.Studio.Sets.SetChoice("Paper colour", "white"));
        f.Step(() => f.Studio.Sets.Clear("test"));
        Assertions.Check(f.History.UndoCount == 3, $"studio: placed, a choice and cleared are three steps ({f.History.UndoCount})");
        Assertions.Check(f.History.Undo().Done && f.Studio.Sets.Layout?.Name == "Low-key" && f.Studio.Sets.Origin == origin && f.Studio.Sets.Choice("Paper colour") == "white",
            "studio: the set back where it stood, with its choice");
        Assertions.Check(f.History.Undo().Done && f.Studio.Sets.Choice("Paper colour") == "black", "studio: the choice back");
        Assertions.Check(f.History.Undo().Done && f.Studio.Sets.Layout == null, "studio: gone");
    }

    static void GPoseEndClears()
    {
        var f = new Objects();
        f.Light();
        f.GPosing = false;
        Assertions.Check(f.History.Undo() == (false, SceneHistory.NotInGPose), "GPose end: refused outside GPose");
        f.Frame();
        f.GPosing = true;
        f.Rest();
        Assertions.Check(f.History is { UndoCount: 0, CanUndo: false }, "GPose end: every step dropped, what is there now is the start");
    }
}
