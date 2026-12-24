using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// What a scene gives back (review findings 3 and 5 to 11): the pose's positions and weights by the rest poses it was saved on, fog and effects placed
/// and following what the load made, toggles, tints and wetness, your character's own model transform and hide taken off, the game camera's angle,
/// a copied world light's original; then a whole scene loaded, captured again and compared key by key, here and at another place and yaw.
/// </summary>
internal static partial class SceneLoadScenarios
{
    private static void RunRoundTrips()
    {
        Scenarios.Run(EffectsAlone);
        Scenarios.Run(EffectsPlaced);
        Scenarios.Run(EffectsFollow);
        Scenarios.Run(PosePositions);
        Scenarios.Run(PoseWaitsForYourLook);
        Scenarios.Run(YoursPutBack);
        Scenarios.Run(WornPutBack);
        Scenarios.Run(GlamourerStatePutBack);
        Scenarios.Run(GameCameraAngle);
        Scenarios.Run(WorldLightsBack);
        Scenarios.Run(SaveLoadCompare);
    }

    private static readonly PostFxRecord Rays = new(GodRays: GodRaySettings.Default with { Enabled = true });

    /// <summary>Where a world place saved at <see cref="SavedOrigin"/> goes when the scene is loaded around you.</summary>
    private static Vector3 Carried(Vector3 world) => YouAt + Vector3.Transform(world - SavedOrigin.Position, ScenePlacement.Turn(YourYaw - SavedOrigin.Yaw));

    static void EffectsAlone()
    {
        var bare = Scene() with { Environment = null, Props = [], Lights = [], Cameras = [], Fog = HeightFogSettings.Default with { Enabled = true, FloorY = 2 }, Effects = Rays };
        var fog = new Rig();
        fog.Start(bare, new SceneLoadOptions(SceneParts.Environment));
        fog.Run();
        Assertions.Check(fog.Calls.SequenceEqual(["fog 0"]) && Has(fog.Loader.Report.Done, "Applied the fog"), "effects alone: fog in a scene with nothing else to place still goes on" + fog.Log);
        var effects = new Rig();
        effects.Start(bare, new SceneLoadOptions(SceneParts.Effects));
        effects.Run();
        Assertions.Check(effects.Calls.SequenceEqual(["effects"]) && effects.Game.EffectsOn is { GodRays.Enabled: true }, "effects alone: so do effects" + effects.Log);
        var off = new Rig();
        off.Start(bare with { Fog = null, Effects = null }, new SceneLoadOptions(SceneParts.Environment | SceneParts.Effects));
        off.Run();
        Assertions.Check(off.Calls.Count == 0, "effects alone: with neither there is nothing to place" + off.Log);
        var cancelled = new Rig();
        cancelled.Start(bare, new SceneLoadOptions(SceneParts.Poses | SceneParts.Effects));
        cancelled.RunUntil(() => cancelled.Loader.Stage == SceneLoadStage.Posing);
        cancelled.Loader.Cancel();
        Assertions.Check(Has(cancelled.Loader.Report.LeftOut, "environment and effects weren't loaded"),
            $"effects alone: a cancel before them says they weren't loaded ({string.Join(" / ", cancelled.Loader.Report.LeftOut)})");
    }

    static void EffectsPlaced()
    {
        var at = new Vector3(12, 3, -4);
        var aim = Vector3.Normalize(new Vector3(0.3f, -0.5f, 0.8f));
        var effects = new PostFxRecord(
            GodRaySettings.Default with { Enabled = true, SourceMode = GodRaySourceMode.WorldSpot, WorldPos = at, HasWorldPos = true },
            DofSettings.Default with { Enabled = true, FocusMode = DofFocusMode.WorldSpot, WorldPos = at + Vector3.UnitX, HasWorldPos = true },
            ShaderLights: ShaderLightsSettings.Default with { Enabled = true, Lights = [new ShaderLightItem { Position = at + Vector3.UnitZ, Direction = aim }] });
        var scene = Scene() with { Effects = effects };
        var here = new Rig();
        here.Start(scene);
        here.Run();
        var turn = ScenePlacement.Turn(YourYaw - SavedOrigin.Yaw);
        Assertions.Check(here.Game.EffectsOn is { GodRays: { } rays, BokehDof: { } dof, ShaderLights.Lights: [var light] } && Near(rays.WorldPos, Carried(at)) &&
                         Near(dof.WorldPos, Carried(at + Vector3.UnitX)) && Near(light.Position, Carried(at + Vector3.UnitZ)) && Near(light.Direction, Vector3.Transform(aim, turn)),
            "effects placed: here, the god rays' and focus spots and the shader lights move and turn with the scene");
        var saved = new Rig();
        saved.Start(scene, SceneLoadOptions.Default with { WhereSaved = true });
        saved.Run();
        Assertions.Check(saved.Game.EffectsOn is { GodRays: { } back, ShaderLights.Lights: [var same] } && Near(back.WorldPos, at) && Near(same.Position, at + Vector3.UnitZ) && Near(same.Direction, aim),
            "effects placed: where saved, they stay where they were");
        var unset = new Rig();
        unset.Start(scene with { Effects = Rays });
        unset.Run();
        Assertions.Check(unset.Game.EffectsOn is { GodRays: { HasWorldPos: false } none } && none.WorldPos == Vector3.Zero, "effects placed: a spot never set stays unset");
    }

    static void EffectsFollow()
    {
        var scene = Scene();
        var other = new SceneLightEntry(Guid.NewGuid(), scene.Lights[0].Light with { Name = "Fill" });
        var effects = new PostFxRecord(GodRaySettings.Default with { Enabled = true, SourceMode = GodRaySourceMode.Light },
            DofSettings.Default with { Enabled = true, FocusMode = DofFocusMode.TargetEyeAF });
        scene = scene with { Lights = [other, scene.Lights[0]], Effects = effects, EffectLinks = new SceneEffectLinks(scene.Lights[0].Id, OneScene) };
        var rig = new Rig();
        rig.Start(scene);
        rig.Run();
        Assertions.Check(rig.Game.EffectsOn is { GodRays.LinkedLightId: 2, BokehDof.TargetActorIndex: 202 } && !Has(rig.Loader.Report.LeftOut, "Effects:"),
            $"effects follow: the light this load made and the actor it spawned for the scene's ({rig.Game.EffectsOn?.GodRays?.LinkedLightId}, {rig.Game.EffectsOn?.BokehDof?.TargetActorIndex})");

        var alone = new Rig();
        alone.Start(scene, new SceneLoadOptions(SceneParts.Effects));
        alone.Run();
        Assertions.Check(alone.Game.EffectsOn is { GodRays.LinkedLightId: null, BokehDof.TargetActorIndex: null } && Has(alone.Loader.Report.LeftOut, "the light the god rays followed wasn't loaded") &&
                         Has(alone.Loader.Report.LeftOut, "the actor the depth of field focused on wasn't loaded"),
            $"effects follow: with neither loaded they follow nothing, listed ({string.Join(" / ", alone.Loader.Report.LeftOut)})");

        // An older file holds the ids of the session it was saved in: 1 and 202 name something else in this one.
        var older = new Rig();
        older.Start(scene with { EffectLinks = null, Effects = effects with { GodRays = effects.GodRays! with { LinkedLightId = 1 }, BokehDof = effects.BokehDof! with { TargetActorIndex = 202 } } });
        older.Run();
        Assertions.Check(older.Game.EffectsOn is { GodRays.LinkedLightId: null, BokehDof.TargetActorIndex: null } && older.Loader.Report.LeftOut.Count(line => line.StartsWith("Effects: ", StringComparison.Ordinal)) == 2,
            "effects follow: an older file's ids aren't used, listed");
        var idle = new Rig();
        idle.Start(scene with { EffectLinks = null, Effects = Rays with { GodRays = Rays.GodRays! with { LinkedLightId = 1 } } });
        idle.Run();
        Assertions.Check(idle.Game.EffectsOn is { GodRays.LinkedLightId: null } && !Has(idle.Loader.Report.LeftOut, "Effects:"), "effects follow: one not in use goes without a line");
    }

    /// <summary>A Miqo'te F's drawn look (race and sex id 801) with the face, body type, tribe and hat (0 for none).</summary>
    private static ActorLook Miqote(byte face = 1, byte bodyType = LookSanitizer.Normal, byte tribe = 7, ushort hat = 100)
    {
        var look = AppearanceScenarios.Look();
        var bytes = (byte[])look.Customize.Clone();
        (bytes[ActorLook.Race], bytes[ActorLook.Sex], bytes[ActorLook.Tribe], bytes[ActorLook.BodyType]) = (LookSanitizer.Miqote, LookSanitizer.Feminine, tribe, bodyType);
        bytes[ActorLook.Face] = face;
        var gear = look.Gear.ToArray();
        gear[GearSlot.Head] = hat == 0 ? default : new LookGear(hat, 1, 0, 0);
        return look with { Customize = bytes, Gear = [.. gear] };
    }

    private static CharaFile Whole(ActorLook look) => new(look, CharaFiles.Exported, new Dictionary<HeldField, Vector4>());

    private static PoseFile FacePose() => new("Instant", Pose().Bones.Add("j_f_mayu_l", new MotionTransform(new Vector3(0, 1.6f, 0.1f), Quaternion.Identity, Vector3.One)));

    /// <summary>An actor's rest poses as a file holds them: the body (0), the face (1), the hair (2) and a robe's bones (4), one of them another with its number in <paramref name="other"/>.</summary>
    private static Dictionary<int, string> Rests(params int[] other) =>
        new[] { 0, 1, 2, 4 }.ToDictionary(partial => partial, partial => $"{(other.Contains(partial) ? "ABCDEF" : "012345")}000000000{partial}");

    /// <summary>What a load takes of the saved actor's positions (<see cref="SceneLoads.Positions"/>): the partials with every one, then those that rest otherwise.</summary>
    private static string Taken(SceneActor saved, Dictionary<int, string>? rests, ActorLook? now)
    {
        var (every, others) = SceneLoads.Positions(saved, rests, now);
        return $"{string.Join(",", every.Order())} / {string.Join(",", others)}";
    }

    static void PosePositions()
    {
        var saved = Scene().Actors[0] with { Look = Whole(Miqote()), Rests = Rests() };
        foreach (var (what, rests, now, expected) in new (string, Dictionary<int, string>?, ActorLook?, string)[]
                 {
                     ("the rest poses it was saved on", Rests(), Miqote(), "0,1,2,4 / "),
                     ("the same ones under another look", Rests(), Miqote(face: 2, tribe: 8), "0,1,2,4 / "),
                     ("another face", Rests(1), Miqote(), "0,2,4 / 1"),
                     ("other hair and gear", Rests(2, 4), Miqote(), "0,1 / 2,4"),
                     ("the robe off, a hat on", new Dictionary<int, string>(Rests().Where(rest => rest.Key != 4)) { [3] = "0123450000000003" }, Miqote(), "0,1,2 / "),
                     ("no rest poses to compare", null, Miqote(), " / "),
                 })
            Assertions.Check(Taken(saved, rests, now) == expected, $"positions: {what}: {expected} ({Taken(saved, rests, now)})");
        var older = saved with { Rests = null };
        foreach (var (what, actor, now, expected) in new (string, SceneActor, ActorLook?, string)[]
                 {
                     ("the saved face", older, Miqote(hat: 500), "1 / "),
                     ("another face", older, Miqote(face: 2), " / 1"),
                     ("the other tribe's face of the same number", older, Miqote(tribe: 8), " / 1"),
                     ("a look that can't be read", older, null, " / "),
                     ("no saved look, the weights' face", older with { Look = null }, Miqote(), "1 / "),
                     ("no saved look, another face than the weights'", older with { Look = null }, Miqote(face: 2), " / 1"),
                     ("no saved look, a young body the weights aren't for", older with { Look = null }, Miqote(bodyType: LookSanitizer.Young), " / 1"),
                     ("no saved look or weights", older with { Look = null, Expressions = null }, Miqote(), " / "),
                     ("a saved look without a face, the weights'", older with { Look = Look() }, Miqote(), "1 / "),
                     ("a model that isn't a person's", older, Miqote() with { ModelId = 400 }, " / 1"),
                 })
            Assertions.Check(Taken(actor, Rests(), now) == expected, $"positions, older file: {what}: {expected} ({Taken(actor, Rests(), now)})");

        var scene = Scene();
        scene = scene with { Actors = [saved with { Pose = FacePose() }, scene.Actors[1], scene.Actors[2]] };
        Rig On(SceneRecord loaded, params int[] other)
        {
            var rig = new Rig();
            rig.Game.RestsNow[201] = Rests(other);
            rig.Start(loaded);
            rig.Run();
            return rig;
        }
        var same = On(scene);
        Assertions.Check(same.Game.Poses[201] is { Every.Count: 4 } one && one.Expressions == YourWeights && !Has(same.Loader.Report.LeftOut, "the pose was saved on"),
            "positions: loaded on the rest poses it was saved on, every position and the weights go on");
        var face = On(scene, 1);
        Assertions.Check(face.Game.Poses[201] is { Every.Count: 3, Expressions: null } && Has(face.Loader.Report.LeftOut, "Hero: its face isn't the one the pose was saved on") &&
                         !Has(face.Loader.Report.LeftOut, "Hero: its hair") && !Has(face.Loader.Report.LeftOut, "Hero: its gear"),
            "positions: on another face the weights stay off and the report says so");
        var dressed = On(scene, 2, 4);
        Assertions.Check(dressed.Game.Poses[201].Expressions == YourWeights && Has(dressed.Loader.Report.LeftOut, "Hero: its hair and gear aren't the ones the pose was saved on") &&
                         !Has(dressed.Loader.Report.LeftOut, "its face isn't the one"),
            "positions: in other hair and gear the face and its weights go on, the rest said in one line");
        Assertions.Check(Has(On(scene, 2).Loader.Report.LeftOut, "Hero: its hair isn't the one") && Has(On(scene, 4).Loader.Report.LeftOut, "Hero: its gear isn't the one"),
            "positions: other hair or gear alone is named alone");
        var body = On(scene with { Actors = [saved, scene.Actors[1], scene.Actors[2]] }, 1);
        Assertions.Check(!Has(body.Loader.Report.LeftOut, "its face isn't the one"), "positions: a pose without face bones needs no line");
    }

    /// <summary>Your look goes on in place: the pose waits a moment for its hair and gear skeletons, and goes on without them when they don't come.</summary>
    static void PoseWaitsForYourLook()
    {
        var scene = Scene();
        scene = scene with { Actors = [scene.Actors[0] with { Look = Whole(Miqote()), Rests = Rests() }, scene.Actors[1], scene.Actors[2]] };
        Rig At(SceneParts parts)
        {
            var rig = new Rig();
            rig.Game.RestsNow[201] = Rests(2);
            rig.Start(scene, new SceneLoadOptions(parts));
            rig.RunUntil(() => rig.Loader.Stage == SceneLoadStage.Posing);
            return rig;
        }
        var late = At(SceneParts.All);
        late.Ticks(10);
        Assertions.Check(!late.Calls.Contains("pose 201"), "your look: the pose waits while the hair is still the old one" + late.Log);
        late.Game.RestsNow[201] = Rests();
        late.Run();
        Assertions.Check(late.Game.Poses[201] is { Every.Count: 4 } && !Has(late.Loader.Report.LeftOut, "the pose was saved on"), "your look: and goes on whole once it is there");
        var never = At(SceneParts.All);
        var ticks = never.RunUntil(() => never.Calls.Contains("pose 201"));
        Assertions.Check(ticks is > 0 and <= SceneLoader.DressFrames + 1 && never.Game.Poses[201] is { Every.Count: 3 } && Has(never.Loader.Report.LeftOut, "Hero: its hair isn't the one"),
            $"your look: a hairstyle that never comes is waited for {SceneLoader.DressFrames} frames ({ticks})");
        var kept = At(SceneParts.All & ~SceneParts.YourLook);
        kept.Ticks(1);
        Assertions.Check(kept.Calls.Contains("pose 201"), "your look: left as it is, there is nothing to wait for" + kept.Log);
    }

    static void YoursPutBack()
    {
        var place = new ActorPlace(YouAt, Vector3.Zero, YourYaw);
        var scene = Scene();
        SceneRecord With(SceneActor you) => scene with { Actors = [you, scene.Actors[1], scene.Actors[2]] };
        var bare = scene.Actors[0] with { Pose = null, Model = null };
        var poses = new SceneLoadOptions(SceneParts.Poses);

        var moved = new Rig();
        moved.Game.You = (YouId, place, YourModel);
        moved.Start(With(bare), poses);
        moved.Run();
        Assertions.Check(moved.Calls.SequenceEqual(["pose 201", "stop watching"]) && moved.Game.Poses[201] is { Pose: null, Model: null, ResetModel: true },
            "yours put back: saved without a model transform, the one you have now comes off, even with no pose" + moved.Log);
        var still = new Rig();
        still.Start(With(bare), poses);
        still.Run();
        Assertions.Check(!still.Calls.Contains("pose 201"), "yours put back: with none now there is nothing to do" + still.Log);
        var both = new Rig();
        both.Game.You = (YouId, place, YourModel);
        both.Start(scene, poses);
        both.Run();
        Assertions.Check(both.Game.Poses[201] is { ResetModel: false, Model: not null }, "yours put back: a saved one goes on instead");
        var cancelled = new Rig();
        cancelled.Game.You = (YouId, place, YourModel);
        cancelled.Start(With(bare), poses);
        cancelled.Loader.Cancel();
        Assertions.Check(Has(cancelled.Loader.Report.LeftOut, "some poses, model transforms and motion freezes weren't applied"), "yours put back: a cancel before it says so");

        var actors = new SceneLoadOptions(SceneParts.Actors);
        var hidden = new Rig();
        hidden.Game.Concealed.Add(201);
        hidden.Start(scene, actors);
        hidden.Run();
        Assertions.Check(hidden.Calls.Contains("hidden 201 False") && !hidden.Game.Concealed.Contains(201), "yours put back: hidden now but saved shown, you are shown" + hidden.Log);
        var shown = new Rig();
        shown.Start(scene, actors);
        shown.Run();
        Assertions.Check(!shown.Calls.Any(call => call.StartsWith("hidden 201", StringComparison.Ordinal)), "yours put back: shown already, no call" + shown.Log);
        var notActors = new Rig();
        notActors.Game.Concealed.Add(201);
        notActors.Start(scene, poses);
        notActors.Run();
        Assertions.Check(notActors.Game.Concealed.Contains(201), "yours put back: without the actors part your hide stays");
    }

    private static readonly Dictionary<HeldField, Vector4> Wet = new()
    {
        [HeldField.CharacterTint] = new Vector4(0.5f, 0.25f, 1, 0.75f), [HeldField.MainHandTint] = new Vector4(1, 0.5f, 0.5f, 1), [HeldField.SwimmingWetness] = new Vector4(0.6f, 0, 0, 0),
    };

    static void WornPutBack()
    {
        var look = SceneLooks.With(Whole(Miqote() with { HatHidden = true }), Wet);
        var scene = Scene();
        scene = scene with { Actors = [scene.Actors[0], scene.Actors[1] with { Look = look }, scene.Actors[2] with { Look = look }] };
        var rig = new Rig();
        rig.Start(scene);
        rig.Run();
        Assertions.Check(rig.Calls.Contains("look 203 redraw=True") && rig.Game.Worn[203] == look, "worn: a spawn's look goes on with its toggles, tints and wetness" + rig.Log);
        Assertions.Check(rig.Calls.Contains("look 202 redraw=False") && rig.Game.Worn[202] is { Present: LookFields.None } held && held.Held.Count == 3 &&
                         held.Held.All(pair => Wet[pair.Key] == pair.Value) && Has(rig.Loader.Report.Done, "its tints and wetness"),
            "worn: one whose MCDF went on gets its tints and wetness alone, with no redraw" + rig.Log);
        var dry = new Rig();
        dry.Start(scene with { Actors = [scene.Actors[0], scene.Actors[1] with { Look = SceneLooks.With(Whole(Miqote()), []) }] });
        dry.Run();
        Assertions.Check(!dry.Calls.Any(call => call.StartsWith("look 202", StringComparison.Ordinal)), "worn: with none held an MCDF spawn gets no look call" + dry.Log);
    }

    /// <summary>
    /// A spawn's look goes on with a redraw, which drops the Glamourer state its links put on: once that redraw is over, the colours set in
    /// Glamourer's advanced customization (a white hair over a black hair byte) go on again, as nothing else the scene holds has them. The state's
    /// gear doesn't: a piece changed in place since isn't in it, and came off again (seen 2026-12-24).
    /// </summary>
    static void GlamourerStatePutBack()
    {
        const string apply = "glamourer apply 203 ";
        static string State(bool white) => ActorScenarios.State(new JsonObject
        {
            ["Equipment"] = new JsonObject { ["Body"] = new JsonObject { ["ItemId"] = 1, ["Apply"] = true, ["ApplyStain"] = true } },
            ["Customize"] = new JsonObject { ["HairColor"] = new JsonObject { ["Value"] = 7, ["Apply"] = true } },
            ["Parameters"] = new JsonObject { ["HairDiffuse"] = new JsonObject { ["Red"] = 0.8, ["Green"] = 0.7, ["Blue"] = 0.7, ["Apply"] = white } },
        });
        static SceneRecord With(string state)
        {
            var made = Scene();
            return made with { Actors = [made.Actors[0], made.Actors[1], made.Actors[2] with { Links = new SceneLinks(null, null, null, state, null) }] };
        }
        var whole = State(true);
        var scene = With(whole);
        Rig Looked()
        {
            var made = new Rig();
            made.Start(scene);
            made.RunUntil(() => made.Calls.Contains("look 203 redraw=True"));
            made.Game.Busy.Add(203);
            return made;
        }
        static int Count(Rig rig, string call) => rig.Calls.Count(made => made.StartsWith(call, StringComparison.Ordinal));

        var rig = Looked();
        rig.Ticks(SceneLoader.QuietFrames * 3);
        Assertions.Check(Count(rig, apply) == 1, "Glamourer state: not again while the look still redraws" + rig.Log);
        rig.Game.Busy.Clear();
        rig.Run();
        var again = rig.Calls.FindLastIndex(call => call.StartsWith(apply, StringComparison.Ordinal));
        Assertions.Check(rig.Calls.Contains(apply + whole) && ActorScenarios.Applied(rig.Calls[again][apply.Length..]) == "HairDiffuse",
            $"Glamourer state: whole at first, after the look only the colour ({ActorScenarios.Applied(rig.Calls[again][apply.Length..])})");
        Assertions.Check(Count(rig, apply) == 2 && again > rig.Calls.LastIndexOf("glamourer forget Pose Two") && again < rig.Calls.IndexOf("pose 203") &&
                         rig.Spawns.Views.Single(view => view.Actor.ObjectIndex == 203).Glamourer,
            "Glamourer state: on again after the look that dropped it, before the pose, and on the spawn at the end" + rig.Log);
        Assertions.Check(rig.Loader.Report.Done.Count(line => line == "Bard: applied its Glamourer state.") == 1 && !Has(rig.Loader.Report.LeftOut, "Bard: "),
            $"Glamourer state: listed once ({string.Join(" / ", rig.Loader.Report.Done)}, left {string.Join(" / ", rig.Loader.Report.LeftOut)})");
        Assertions.Check(Count(rig, "glamourer apply 202 AAEC") == 1, "Glamourer state: a spawn whose MCDF went on gets no look that drops it, so it goes on once" + rig.Log);

        var refused = Looked();
        refused.Glamourer.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 9);
        refused.Game.Busy.Clear();
        refused.Run();
        Assertions.Check(refused.Loader.Report.Stage == SceneLoadStage.Done && Count(refused, apply) == 2 && Has(refused.Loader.Report.LeftOut, "Bard: couldn't put back its Glamourer state"),
            $"Glamourer state: refused the second time it is listed and the load goes on ({string.Join(" / ", refused.Loader.Report.LeftOut)})");

        var never = new Rig();
        never.Glamourer.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 9);
        never.Start(scene);
        never.Run();
        Assertions.Check(Count(never, apply) == 1 && never.Loader.Report.LeftOut.Count(line => line.StartsWith("Bard: ", StringComparison.Ordinal)) == 1,
            $"Glamourer state: refused the first time it isn't tried again ({string.Join(" / ", never.Loader.Report.LeftOut)})");

        foreach (var (state, told) in new[] { (State(false), false), ("SAVED", true) })
        {
            var once = new Rig();
            once.Start(With(state));
            once.Run();
            Assertions.Check(Count(once, apply) == 1 && Has(once.Loader.Report.LeftOut, "Bard: couldn't put back its Glamourer state") == told,
                $"Glamourer state: with no colour of the user's it isn't put on again, one that can't be read is listed ({told})" + once.Log);
        }

        var stuck = Looked();
        stuck.Run();
        Assertions.Check(stuck.Loader.Report.Stage == SceneLoadStage.Done && Count(stuck, apply) == 2 && stuck.Loader.Report.LeftOut.Count(line => line.Contains("the looks' redraws took too long")) == 1,
            $"Glamourer state: after a redraw past its cap it still goes on, the cap listed once ({string.Join(" / ", stuck.Loader.Report.LeftOut)})");

        var plain = new Rig();
        plain.Start(scene, new SceneLoadOptions(SceneParts.All & ~SceneParts.Looks));
        plain.Run();
        Assertions.Check(Count(plain, apply) == 1, "Glamourer state: without the looks nothing drops it, so it goes on once" + plain.Log);
    }

    static void GameCameraAngle()
    {
        var here = new Rig();
        here.Start(Scene());
        here.Run();
        Assertions.Check(here.Game.CamerasMade.Count == 3 && here.Game.CamerasMade.All(made => Turned(made.Camera.View.Angle.X, View.Angle.X + YourYaw - SavedOrigin.Yaw) && made.Camera.View.Angle.Y == View.Angle.Y),
            "camera angle: a game camera looks at the scene from the same side, turned with it, its height kept");
        var saved = new Rig();
        saved.Start(Scene(), SceneLoadOptions.Default with { WhereSaved = true });
        saved.Run();
        Assertions.Check(saved.Game.CamerasMade.All(made => Turned(made.Camera.View.Angle.X, View.Angle.X)), "camera angle: where saved it is the saved one");
        var free = new CameraRecord(CameraKind.Free, "Fly", new CameraSetup(), View, new FreeState(new FreePose(new Vector3(1, 2, 3), 0.4f, 0), 1, false, false));
        Assertions.Check(SceneLoads.Camera(free, SavedOrigin, Here()) == Here().Camera(free), "camera angle: a free camera turns by its own yaw alone");
    }

    private static bool Turned(float angle, float expected) => MathF.Abs(CameraMaths.Wrap(angle - expected)) < 1e-4f;

    static void WorldLightsBack()
    {
        var original = new WorldLightSpot(new Vector3(3, 4, 5), (uint)LightShapeId.SpotLight);
        var scene = Scene();
        var key = scene.Lights[0];
        scene = scene with
        {
            Lights = [key with { World = original }, new SceneLightEntry(Guid.NewGuid(), key.Light with { Name = "Fill" }), new SceneLightEntry(Guid.NewGuid(), key.Light with { Name = "Cone" }, original)],
        };
        var here = new Rig();
        here.Start(scene);
        here.Run();
        Assertions.Check(here.Calls.Count(call => call.StartsWith("hide originals", StringComparison.Ordinal)) == 1 && here.Calls.IndexOf("hide originals 1,3") > here.Calls.IndexOf("light Cone") &&
                         here.Game.Originals[1] == original && here.Game.Originals.Count == 2,
            "world light: the zone's lights the copies were made from are turned off again in one go, at their own place wherever the scene goes" + here.Log);
        var elsewhere = new Rig();
        elsewhere.Game.Territory = Elsewhere;
        elsewhere.Start(scene);
        elsewhere.Run();
        Assertions.Check(elsewhere.Calls.Contains("light Key") && elsewhere.Game.Originals.Count == 0, "world light: in another zone only the copy is made" + elsewhere.Log);
        var gone = new Rig();
        gone.Game.OriginalRefused = "it isn't in the zone now";
        gone.Start(scene);
        gone.Run();
        Assertions.Check(Has(gone.Loader.Report.LeftOut, "Light 'Key': the world light it was copied from wasn't turned off: it isn't in the zone now."), "world light: one not found is listed");
        Assertions.Check(Has(gone.Loader.Report.LeftOut, "Light 'Cone'") && !Has(gone.Loader.Report.LeftOut, "Light 'Fill'"), "world light: each copy's own, none for a light that isn't one");
    }

    // ---- The whole scene, there and back ----

    /// <summary>A capture's reads from what a load put on the fakes.</summary>
    private sealed class LiveReads(LoadGame game) : ISceneReads
    {
        public PoseFile? Pose(int objectIndex, out string? problem)
        {
            problem = null;
            return game.Poses[objectIndex].Pose;
        }

        public IReadOnlyDictionary<int, string>? Rests(int objectIndex) => game.RestsNow.GetValueOrDefault(objectIndex);

        public CharaFile? Look(int objectIndex, out string? problem)
        {
            problem = null;
            return game.Worn[objectIndex];
        }

        public bool GlamourerAvailable => false;

        public LinkIdentity? Identity(ActorId actor) => null;

        public (LinkOutcome Outcome, string? State) Glamourer(int objectIndex) => (new LinkOutcome(LinkStatus.Nothing), null);

        public long? FileSize(string path) => null;
    }

    /// <summary>The scene loaded in the zone it was saved in with you at <paramref name="you"/>, then captured from what the load made; through the file both ways.</summary>
    private static SceneRecord LoadedAndSaved(SceneRecord scene, SceneOrigin you, string what)
    {
        var read = SceneRecords.Read(SceneRecords.Write(scene, out var unwritten) ?? throw new InvalidDataException($"{what}: {unwritten}"));
        Assertions.Require(read is { Scene: not null, LeftOut.Count: 0 }, $"{what}: the file reads back whole ({read.Problem}{string.Join(" / ", read.LeftOut)})");
        var rig = new Rig();
        rig.Game.You = (YouId, new ActorPlace(you.Position, Vector3.Zero, you.Yaw), null);
        foreach (var index in new[] { 201, 202, 203 })
            rig.Game.RestsNow[index] = Rests();
        rig.Start(read.Scene!, new SceneLoadOptions(SceneParts.All));
        rig.Run();
        Assertions.Require(rig.Loader.Report is { Stage: SceneLoadStage.Done, LeftOut: ["The environment: a note"] },
            $"{what}: loaded with nothing left out ({string.Join(" / ", rig.Loader.Report.LeftOut)})" + rig.Log);

        var game = rig.Game;
        var actors = rig.Loader.Actors.Select(id =>
        {
            var index = id.ObjectIndex;
            var view = id == YouId ? null : rig.Spawns.Views.Single(spawn => spawn.Actor.ObjectIndex == index) with { CollectionLink = game.Collected.GetValueOrDefault(index) };
            var (spot, yaw) = id == YouId ? (you.Position, you.Yaw) : game.Placed[index];
            var (name, player) = game.Renames.GetValueOrDefault(index);
            var model = game.Poses[index].Model is { } value ? new ModelPose(new ActorTransform(spot, ScenePlacement.Turn(yaw), Vector3.One), value) : (ModelPose?)null;
            return new CaptureActor(id, view == null ? ActorKind.Yours : ActorKind.Ours, view?.Name ?? "Player One", player ? null : name, new ActorPlace(spot, Vector3.Zero, yaw), model,
                game.Concealed.Contains(index), view, game.Poses[index].Expressions, player ? name : null, Frozen: game.FrozenActors.Contains(index));
        }).ToList();
        var captured = SceneCapture.Capture(new SceneCaptureInput(game.Territory, 2, actors,
            [.. game.PropsMade.Select((prop, i) => new PropView(i + 1, prop.Label, prop.Model, prop.Stain0, prop.Stain1, prop.Transform, prop.Hidden, 0x9000, false))],
            [.. game.LightsMade.Select((light, i) => new CaptureLight(light.Name, new LightRead(light.Values, 0, light.Visible), !light.Visible, i + 1, light.Gobo, light.Fixture,
                game.Originals.TryGetValue(i + 1, out var at) ? at : null))],
            [.. game.CamerasMade.Select((made, i) => new CaptureCamera(made.Camera.Name, made.Camera.Kind, made.Camera.Setup with
            {
                Orbit = made.Orbit, Track = made is { Track: { } tracked, Camera.Track: { } bones } ? new CameraTrack(bones.Mode, tracked, bones.Bones) : null,
            }, made.Camera.View, made.Camera.Free ?? default, game.Selected == i + 1, i + 1))],
            game.EnvironmentOn, game.Tree.Folders, game.Attached, game.Setups, game.EffectsOn, game.FogOn), new LiveReads(game), scene.Saved);
        Assertions.Require(captured is { Scene: not null, LeftOut.Count: 0 }, $"{what}: captured again with nothing left out ({captured.Problem}{string.Join(" / ", captured.LeftOut)})");
        return captured.Scene!;
    }

    /// <summary>Where the two scenes' files differ: each key's path; ids by the order they come in, numbers to a millimetre, a turn and its negative the same.</summary>
    private static List<string> Differences(SceneRecord a, SceneRecord b)
    {
        var differ = new List<string>();
        Dictionary<string, int> firstIds = new(StringComparer.Ordinal), secondIds = new(StringComparer.Ordinal);
        static JsonNode File(SceneRecord scene) => JsonNode.Parse(SceneRecords.Write(scene, out var problem) ?? throw new InvalidDataException(problem))!;
        static bool Number(JsonNode? node, out double value)
        {
            value = 0;
            return node is JsonValue number && number.GetValueKind() == System.Text.Json.JsonValueKind.Number && number.TryGetValue(out value);
        }
        static string Text(JsonNode? node, Dictionary<string, int> ids)
        {
            var text = node?.ToJsonString() ?? "null";
            return Guid.TryParse(text.Trim('"'), out _) ? $"id {(ids.TryGetValue(text, out var id) ? id : ids[text] = ids.Count)}" : text;
        }
        static bool Close(JsonArray x, JsonArray y, double sign) =>
            x.Zip(y).All(pair => Number(pair.First, out var p) && Number(pair.Second, out var q) && Math.Abs(p - sign * q) < 1e-3);
        void Compare(string path, JsonNode? x, JsonNode? y)
        {
            switch (x, y)
            {
                case (JsonObject first, JsonObject second):
                    foreach (var key in first.Select(pair => pair.Key).Union(second.Select(pair => pair.Key)))
                        if (first.ContainsKey(key) && second.ContainsKey(key))
                            Compare($"{path}/{key}", first[key], second[key]);
                        else
                            differ.Add($"{path}/{key} (only in the {(first.ContainsKey(key) ? "first" : "second")})");
                    break;
                case (JsonArray { Count: 4 } first, JsonArray { Count: 4 } second) when Close(first, second, 1) || Close(first, second, -1):
                    break;
                case (JsonArray first, JsonArray second) when first.Count == second.Count:
                    for (var i = 0; i < first.Count; i++)
                        Compare($"{path}/{i}", first[i], second[i]);
                    break;
                default:
                    if (!(Number(x, out var p) && Number(y, out var q) ? Math.Abs(p - q) < 1e-3 : Text(x, firstIds) == Text(y, secondIds)))
                        differ.Add($"{path} ({x?.ToJsonString() ?? "null"} and {y?.ToJsonString() ?? "null"})");
                    break;
            }
        }
        Compare("", File(a), File(b));
        return differ;
    }

    /// <summary>A scene with something in every part and key a load can bring back in the fakes: links by id, an MCDF and a Glamourer state are the other tests'.</summary>
    private static SceneRecord Full(SceneOrigin at)
    {
        Guid you = Guid.NewGuid(), one = Guid.NewGuid(), two = Guid.NewGuid(), key = Guid.NewGuid(), copy = Guid.NewGuid(), sword = Guid.NewGuid(), shield = Guid.NewGuid(),
            lamps = Guid.NewGuid(), inner = Guid.NewGuid(), things = Guid.NewGuid();
        var turn = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.4f, 0.9f, -0.3f));
        ModelPose Edited(Vector3 spot, float yaw) => new(new ActorTransform(spot, ScenePlacement.Turn(yaw), Vector3.One), new ActorTransform(spot + new Vector3(0.2f, 0.5f, -0.1f), turn, new Vector3(1.2f)));
        CharaFile Worn(string name) => SceneLooks.With(Whole(Miqote() with { HatHidden = true, VieraEarsHidden = true }) with
        {
            Nickname = name, Held = new Dictionary<HeldField, Vector4> { [HeldField.LipColor] = new(0.1f, 0.2f, 0.3f, 0.4f) },
        }, Wet);
        var fixture = LightFixtures.All.First(fixture => fixture.Shape == (uint)LightShapeId.SpotLight);
        var forward = new Vector3(3, 1.5f, 2);
        return new SceneRecord(new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc), SavedIn, 2, at,
            [
                new SceneActor(you, true, "Hero", Vector3.Zero, 0, Edited(Vector3.Zero, 0), FacePose(), Worn("Hero"), Expressions: YourWeights, Frozen: true, Rests: Rests()),
                new SceneActor(one, false, "Actor 2", new Vector3(2, 0.1f, 1), 1, Edited(new Vector3(2, 0.1f, 1), 1), Pose(), Worn("Actor 2"), true,
                    new SceneLinks(Collection, Design, Profile, null, null), Rests: Rests()),
                new SceneActor(two, false, "Bea Rivers", new Vector3(-2, 0, 1), -1, null, FacePose(), Worn("Bea Rivers"), Player: true, Rests: Rests()),
            ],
            [
                new ScenePropEntry(sword, new PropRecord("Sword", new PropModel(201, 5, 1), 3, 4, new ActorTransform(new Vector3(1, 0, 1), turn, new Vector3(1, 2, 1)), true,
                    new BoneLinkRecord(one, "j_te_r", new Vector3(0, 0.5f, 0), turn))),
                new ScenePropEntry(shield, new PropRecord("Shield", new PropModel(202, 6, 2), 0, 1, new ActorTransform(new Vector3(-1, 0, 1), turn, Vector3.One))),
            ],
            [
                new SceneLightEntry(key, new LightRecord("Key", fixture.Values() with { Position = new Vector3(0, 2, 1), Rotation = turn }, false,
                    Link: new BoneLinkRecord(you, "j_kao", new Vector3(0, 0.3f, 0.2f), turn), Gobo: "bgcommon/hou/window.tex", Fixture: fixture.Name)),
                new SceneLightEntry(copy, new LightRecord("World light 2", LightDefaults.For((uint)LightShapeId.PointLight)!.Value with { Position = new Vector3(4, 3, 1), Rotation = turn }),
                    new WorldLightSpot(new Vector3(20, 5, -7), (uint)LightShapeId.SpotLight)),
            ],
            [
                new SceneCameraEntry(Guid.NewGuid(), new CameraRecord(CameraKind.Free, "Fly", new CameraSetup { Portrait = true }, new CameraView(new Vector2(0.5f, -0.2f), Vector2.Zero, 9, 0.3f, -0.1f),
                    new FreeState(new FreePose(new Vector3(-1, 1.6f, 4), 1.2f, -0.3f), 2, true, true))),
                new SceneCameraEntry(Guid.NewGuid(), new CameraRecord(CameraKind.Game, "Close", new CameraSetup(new Vector3(0, 0.1f, 0), new Vector3(1, 2, 0.3f), true, false, true, false, Ortho: true, OrthoHeight: 4.25f),
                    new CameraView(new Vector2(0.5f, -0.2f), new Vector2(0.1f, 0.2f), 3, 0.2f, 0.1f), Track: new CameraTrackLink(CameraTrackMode.Follow, null, ["j_kao", "j_te_r"])), one, true, two),
            ],
            new EnvironmentRecord(new EnvironmentTime(600, 3), 2, [], true),
            [
                new SceneFolder(lamps, "Lamps", null, false, [key, inner], SceneGroup.Lights, new SceneLightSetup(new Vector3(0.5f, 1.6f, 1), 0.3f, 1.5f, 20, 2, one)),
                new SceneFolder(inner, "Zone", lamps, false, [copy], SceneGroup.Lights),
                new SceneFolder(things, "Things", null, true, [shield, sword], SceneGroup.Props),
            ],
            Effects: new PostFxRecord(
                GodRaySettings.Default with { Enabled = true, SourceMode = GodRaySourceMode.Light, WorldPos = at.Position + forward, HasWorldPos = true },
                DofSettings.Default with { Enabled = true, FocusMode = DofFocusMode.TargetEyeAF, WorldPos = at.Position - forward, HasWorldPos = true },
                ColorGrade: ColorGradeSettings.Default with { Enabled = true },
                ShaderLights: ShaderLightsSettings.Default with
                {
                    Enabled = true, Lights = [new ShaderLightItem { Position = at.Position + forward, Direction = Vector3.Normalize(new Vector3(0.3f, -0.5f, 0.8f)) }],
                }),
            Fog: HeightFogSettings.Default with { Enabled = true, FloorY = at.Position.Y - 0.5f },
            EffectLinks: new SceneEffectLinks(key, two));
    }

    static void SaveLoadCompare()
    {
        var there = new SceneOrigin(new Vector3(100, 7, 50), -0.8f);
        var full = Full(SavedOrigin);
        var same = LoadedAndSaved(full, SavedOrigin, "round trip, where saved");
        var kept = Differences(full, same);
        Assertions.Check(kept.Count == 0, $"round trip: loaded where it was saved and saved again, the file holds the same in every key ({string.Join(" / ", kept)})");

        // Elsewhere only what the file keeps as the world's differs, and it has to: it moved with the scene.
        var moved = LoadedAndSaved(same, there, "round trip, at another place and yaw");
        string[] world = ["/Origin/", "/Effects/", "/Fog/FloorY", "/Cameras/1/Camera/View/Angle"];
        var differ = Differences(same, moved);
        Assertions.Check(differ.All(path => world.Any(key => path.StartsWith(key, StringComparison.Ordinal))),
            $"round trip: at another place and yaw every part keeps its place in the scene ({string.Join(" / ", differ)})");
        Assertions.Check(world.All(key => differ.Any(path => path.StartsWith(key, StringComparison.Ordinal))),
            $"round trip: the fog, the effects and the game camera's angle went along ({string.Join(" / ", differ)})");

        var back = Differences(same, LoadedAndSaved(moved, SavedOrigin, "round trip, back again"));
        Assertions.Check(back.Count == 0, $"round trip: loaded back at the first place, the file is the first one again ({string.Join(" / ", back)})");
    }
}
