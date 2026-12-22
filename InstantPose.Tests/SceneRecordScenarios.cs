using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The scene record (P8.1, p8-map section 4): a scene with every part written and read back to the same bytes, every whole-file refusal and
/// every part left out with its references cleared, the same refusals on the write side, the frame maths (saved at one spot and yaw, placed at
/// another, and "where saved" back to the world's values), the name rules (decision 9: a rename, else "Actor N", never the game's name, in the
/// look's nickname too) and the folders' checks.
/// </summary>
internal static class SceneRecordScenarios
{
    public static void Run()
    {
        Scenarios.Run(RoundTrip);
        Scenarios.Run(WholeRefusals);
        Scenarios.Run(PartsLeftOut);
        Scenarios.Run(OldCompanions);
        Scenarios.Run(WriteRefusals);
        Scenarios.Run(FrameMaths);
        Scenarios.Run(NameRules);
        Scenarios.Run(Folders);
        Scenarios.Run(PropRecordAlone);
        Scenarios.Run(TrackedBones);
        Scenarios.Run(OrthoView);
        Scenarios.Run(LightSetups);
        Scenarios.Run(LightSetupFrame);
        Scenarios.Run(MotionFreeze);
        Scenarios.Run(RestsKept);
        Scenarios.Run(WornKept);
        Scenarios.Run(WornAsShown);
        Scenarios.Run(WorldLightKept);
        Scenarios.Run(EffectLinksKept);
    }

    /// <summary>An actor's motion freeze: written only when set and read back so; an older file without the key reads as running; a value that isn't a bool leaves the actor out.</summary>
    static void MotionFreeze()
    {
        var scene = Scene();
        var frozen = scene with { Actors = [scene.Actors[0], scene.Actors[1] with { Frozen = true }, scene.Actors[2]] };
        var bytes = Bytes(frozen);
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read is { Scene: { } back, LeftOut.Count: 0 } && back.Actors.Select(actor => actor.Frozen).SequenceEqual([false, true, false]) &&
                         Bytes(back).AsSpan().SequenceEqual(bytes),
            $"freeze: a frozen actor reads back frozen, the others not, and writes the same bytes ({read.Problem})");
        Assertions.Check(Encoding.UTF8.GetString(bytes).Split("\"Frozen\"").Length - 1 == 1 && !Encoding.UTF8.GetString(Bytes(scene)).Contains("\"Frozen\"", StringComparison.Ordinal),
            "freeze: the key is written for the frozen actor alone");
        Assertions.Check(SceneRecords.Read(Bytes(scene)) is { Scene: { } older, LeftOut.Count: 0 } && older.Actors.All(actor => !actor.Frozen),
            "freeze: an older file without the key reads as running");
        Assertions.Check(SceneRecords.Read(Tampered(root => Actor(root, 2)["Frozen"] = null)) is { Scene.Actors: [_, _, { Frozen: false }], LeftOut.Count: 0 },
            "freeze: a null reads as running");
        LeftOut(Tampered(root => Actor(root, 2)["Frozen"] = "yes"), "a Frozen that isn't true or false",
            kept => kept.Actors.Count == 2 && kept.Actors.All(actor => actor.Id != Spawn2));
    }

    private static SceneLightSetup Centred => new(new Vector3(Tenth, 1.5f, Third), 0.4f, 1.5f, -30, 2, Spawn);

    /// <summary>The good scene with its inner folder a Lights folder holding <paramref name="setup"/>.</summary>
    private static SceneRecord WithSetup(SceneLightSetup? setup)
    {
        var scene = Scene();
        return scene with { Folders = [scene.Folders[0], scene.Folders[1] with { Kind = SceneGroup.Lights, Setup = setup }] };
    }

    /// <summary>The scene with a setup's file with <paramref name="change"/> made to the inner folder's JSON.</summary>
    private static byte[] SetupTampered(Action<JsonObject> change)
    {
        var root = JsonNode.Parse(Bytes(WithSetup(Centred)))!.AsObject();
        change(root["Folders"]![1]!.AsObject());
        return Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    static void LightSetups()
    {
        var bytes = Bytes(WithSetup(Centred));
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read is { Scene: { } back, LeftOut.Count: 0 } && back.Folders[1].Setup == Centred && back.Folders[0].Setup == null && Bytes(back).AsSpan().SequenceEqual(bytes),
            $"setups: a Lights folder's centre, yaw, Size, Turn, Strength and actor by id are written and read back whole ({read.Problem})");
        Assertions.Check(SceneRecords.Read(Bytes(WithSetup(Centred with { Subject = null }))).Scene?.Folders[1].Setup is { Subject: null },
            "setups: one set on no actor reads back so");

        var older = SceneRecords.Read(Tampered(root => { foreach (var folder in root["Folders"]!.AsArray()) folder!.AsObject().Remove("Setup"); }));
        Assertions.Check(older is { Scene: { } plain, LeftOut.Count: 0 } && plain.Folders.Count == 2 && plain.Folders.All(folder => folder.Setup == null),
            "setups: an older scene's folders, with no Setup key, read as plain folders at the same file version");
        Assertions.Check(JsonNode.Parse(Bytes(Scene()))!["Folders"]![0]!.AsObject().ContainsKey("Setup") && JsonNode.Parse(Bytes(Scene()))!["Folders"]![0]!["Setup"] == null,
            "setups: a folder without one is written with none");

        // The actor it was set on: skipped, it goes and the centre stays; naming no actor at all, the scene is refused.
        var root = JsonNode.Parse(Bytes(WithSetup(Centred)))!.AsObject();
        Actor(root, 1)["Yaw"] = 3.5f;
        var skipped = SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
        Assertions.Check(skipped is { Scene: { } kept } && kept.Actors.All(actor => actor.Id != Spawn) && kept.Folders[1].Setup == Centred with { Subject = null } &&
                         Has(skipped.LeftOut, "its lighting setup was set on a skipped actor"),
            $"setups: an actor left out of the file takes the setup's actor with it, the centre kept, listed ({string.Join(" / ", skipped.LeftOut)})");
        Refused(SetupTampered(folder => folder["Setup"]!["Subject"] = Guid.NewGuid().ToString()), "a lighting setup set on an id that is no actor of the scene");

        // A setup that can't be read or kept is skipped, the folder kept plain.
        foreach (var (what, change) in new (string, Action<JsonObject>)[]
                 {
                     ("not an object", folder => folder["Setup"] = 5),
                     ("no centre", folder => folder["Setup"]!.AsObject().Remove("Centre")),
                     ("a Size of 0", folder => folder["Setup"]!["Size"] = 0f),
                     ("a negative Strength", folder => folder["Setup"]!["Strength"] = -1f),
                     ("a Turn past 180", folder => folder["Setup"]!["Turn"] = 200f),
                     ("a yaw past pi", folder => folder["Setup"]!["Yaw"] = 3.5f),
                     ("a centre that isn't finite", folder => folder["Setup"]!["Centre"] = JsonNode.Parse("[1, 1e39, 0]")),
                     ("one on a folder that isn't a Lights folder", folder => folder["Kind"] = "Props"),
                 })
        {
            var bad = SceneRecords.Read(SetupTampered(change));
            Assertions.Check(bad is { Scene: { } plainFolder } && plainFolder.Folders[1].Setup == null && plainFolder.Folders[1].Children.SequenceEqual([Light]) &&
                             Has(bad.LeftOut, "Folder 'Inner': skipped its lighting setup"),
                $"setups: {what} is skipped with a note, the folder kept ({string.Join(" / ", bad.LeftOut)}{bad.Problem})");
        }

        Assertions.Check(SceneRecords.Problem(WithSetup(Centred with { Size = 0 })) is { } size && size.Contains("lighting setup") &&
                         SceneRecords.Problem(WithSetup(Centred with { Subject = Guid.Empty })) != null &&
                         SceneRecords.Problem(Scene() with { Folders = [Scene().Folders[0], Scene().Folders[1] with { Kind = SceneGroup.Props, Setup = Centred }] }) != null,
            "setups: a scene holding a bad one, an empty actor id or one on another group's folder isn't written");
    }

    private static bool Has(IEnumerable<string> items, string part) => items.Any(item => item.Contains(part, StringComparison.Ordinal));

    static void LightSetupFrame()
    {
        // A setup and a light it holds, saved at SavedAt and placed by another origin, or where saved.
        var now = new SceneOrigin(new Vector3(-40, 12, 5.5f), -2.1f);
        var into = ScenePlacement.Into(SavedAt);
        var setup = new SceneLightSetup(new Vector3(101, -1.6f, 78), 2.6f, 1.5f, 40, 2);
        var light = LightDefaults.For((uint)LightShapeId.SpotLight)!.Value with { Position = new Vector3(102, -1, 79.5f), Rotation = Pitched };
        var local = LightSetupMath.Capture(light, setup.Centre, setup.Yaw + LightSetupMath.Radians(setup.Turn), setup.Size);
        foreach (var (where, frame) in new[] { ("here", ScenePlacement.OutOf(now)), ("where saved", ScenePlacement.OutOf(SavedAt)) })
        {
            var placed = frame.Setup(SceneRecords.Read(Bytes(WithSetup(into.Setup(setup) with { Subject = Spawn }))).Scene!.Folders[1].Setup!);
            var lit = frame.Light(into.Light(new LightRecord("Key", light))).Values;
            Assertions.Check(Near(placed.Centre, frame.Point(into.Point(setup.Centre))) && SameAngle(placed.Yaw, frame.Facing(into.Facing(setup.Yaw))) &&
                             placed.Size == setup.Size && placed.Turn == setup.Turn && placed.Strength == setup.Strength,
                $"setup frame {where}: through a file, the centre lands as a light's position does and the yaw turns as a facing does; the controls kept");
            var again = LightSetupMath.Capture(lit, placed.Centre, placed.Yaw + LightSetupMath.Radians(placed.Turn), placed.Size);
            Assertions.Check(Near(again.Position, local.Position) && Near(again.Rotation, local.Rotation),
                $"setup frame {where}: the light stands in the placed setup's frame as it stood in the saved one, the yaw turned with the lights");
        }
        Assertions.Check(Near(ScenePlacement.OutOf(SavedAt).Setup(into.Setup(setup)).Centre, setup.Centre), "setup frame: where saved, the world's centre comes back");
    }

    /// <summary>P9.9: a camera's orthographic view and height in a scene: the round trip, an older scene without the keys reading as perspective, a height that isn't finite refused.</summary>
    static void OrthoView()
    {
        var scene = Scene();
        var flat = scene with { Cameras = [scene.Cameras[0] with { Camera = GameRecord with { Setup = GameRecord.Setup with { Ortho = true, OrthoHeight = 4.25f } } }, scene.Cameras[1]] };
        var bytes = Bytes(flat);
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read.Scene is { } back && read.LeftOut.Count == 0 && back.Cameras[0] == flat.Cameras[0] && back.Cameras[0].Camera.Setup is { Ortho: true, OrthoHeight: 4.25f } &&
                         Bytes(back).AsSpan().SequenceEqual(bytes), $"ortho: the orthographic view and its height read back the same ({read.Problem})");

        var old = JsonNode.Parse(Bytes(scene))!.AsObject();
        foreach (var camera in old["Cameras"]!.AsArray())
        {
            camera!["Camera"]!["Setup"]!.AsObject().Remove("Ortho");
            camera["Camera"]!["Setup"]!.AsObject().Remove("OrthoHeight");
        }
        var older = SceneRecords.Read(Encoding.UTF8.GetBytes(old.ToJsonString()));
        Assertions.Check(older.Scene is { } before && older.LeftOut.Count == 0 && before.Cameras[0] == scene.Cameras[0] && !before.Cameras[0].Camera.Setup.Ortho,
            "ortho: an older scene without the keys reads as perspective");

        WriteRefused(flat with { Cameras = [flat.Cameras[0] with { Camera = GameRecord with { Setup = GameRecord.Setup with { Ortho = true, OrthoHeight = float.NaN } } }, scene.Cameras[1]] },
            "an orthographic height that isn't finite");
    }

    /// <summary>P9.6: a camera's tracked bones kept by the actor's id: the round trip, gone with the actor left out, an older file without them, the write refusals.</summary>
    static void TrackedBones()
    {
        var scene = Scene();
        var bones = new CameraTrackLink(CameraTrackMode.Follow, null, ["j_kao", "j_te_r"]);
        var tracked = scene with { Cameras = [scene.Cameras[0] with { Track = Spawn, Camera = GameRecord with { Track = bones } }, scene.Cameras[1]] };
        var bytes = Bytes(tracked);
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read.Scene is { } back && read.LeftOut.Count == 0 && back.Cameras[0] == tracked.Cameras[0] && Bytes(back).AsSpan().SequenceEqual(bytes),
            $"tracked: the bones and their actor's id read back the same ({read.Problem}{string.Join(" / ", read.LeftOut)})");

        var root = JsonNode.Parse(bytes)!.AsObject();
        Actor(root, 1)["Links"]!["Mcdf"]!["Name"] = @"C:\Users\Someone\char.mcdf";
        var dropped = SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
        Assertions.Check(dropped.Scene is { } left && left.Cameras.Count == 2 && left.Cameras[0].Track == null && left.Cameras[0].Camera.Track == null &&
                         dropped.LeftOut.Any(line => line.Contains("tracked a skipped actor's bones", StringComparison.Ordinal)),
            "tracked: with the actor left out the camera stays and tracks nothing, listed");

        var old = JsonNode.Parse(Bytes(scene))!.AsObject();
        foreach (var camera in old["Cameras"]!.AsArray())
        {
            camera!.AsObject().Remove("Track");
            camera["Camera"]!["Setup"]!.AsObject().Remove("Track");
        }
        var older = SceneRecords.Read(Encoding.UTF8.GetBytes(old.ToJsonString()));
        Assertions.Check(older.Scene is { } before && older.LeftOut.Count == 0 && before.Cameras[0] == scene.Cameras[0], "tracked: an older scene without the keys reads as before");

        WriteRefused(tracked with { Cameras = [tracked.Cameras[0] with { Camera = GameRecord with { Track = bones with { Actor = new CameraOrbitLink(true, GameName) } } }, scene.Cameras[1]] },
            "tracked bones by name, which would keep a game name");
        WriteRefused(tracked with { Cameras = [tracked.Cameras[0] with { Track = null }, scene.Cameras[1]] }, "tracked bones without their actor");
        WriteRefused(tracked with { Cameras = [tracked.Cameras[0] with { Track = Guid.NewGuid() }, scene.Cameras[1]] }, "tracked bones of no actor");
        WriteRefused(tracked with { Cameras = [scene.Cameras[0], scene.Cameras[1] with { Track = Spawn, Camera = scene.Cameras[1].Camera with { Track = bones } }] },
            "a free camera tracking bones");
    }

    /// <summary>The rest poses an actor's pose was made on: the round trip, none in an older file, what is refused.</summary>
    static void RestsKept()
    {
        var scene = Scene();
        SceneRecord With(Dictionary<int, string>? rests) => scene with { Actors = [scene.Actors[0], scene.Actors[1] with { Rests = rests }, scene.Actors[2]] };
        var bytes = Bytes(With(new Dictionary<int, string> { [2] = "FEDCBA9876543210", [0] = "0123456789ABCDEF" }));
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read is { Scene: { } back, LeftOut.Count: 0 } && back.Actors[1].Rests is { Count: 2 } rests && rests[0] == "0123456789ABCDEF" && rests[2] == "FEDCBA9876543210" &&
                         back.Actors[0].Rests == null && Bytes(back).AsSpan().SequenceEqual(bytes),
            $"rest poses: they read back by partial, and the file is the same written again ({read.Problem}{string.Join(" / ", read.LeftOut)})");
        Assertions.Check(!Encoding.UTF8.GetString(Bytes(scene)).Contains("\"Rests\"", StringComparison.Ordinal) && SceneRecords.Read(Bytes(scene)).Scene!.Actors.All(actor => actor.Rests == null),
            "rest poses: an older file has none");
        foreach (var (what, value) in new (string, JsonNode)[]
                 {
                     ("that aren't an object", 1), ("of a partial that isn't a number", new JsonObject { ["face"] = "0123456789ABCDEF" }), ("of a partial below 0", new JsonObject { ["-1"] = "0123456789ABCDEF" }),
                     ("of one partial twice", new JsonObject { ["1"] = "0123456789ABCDEF", ["01"] = "0123456789ABCDEF" }), ("too short", new JsonObject { ["1"] = "0123" }),
                     ("that isn't text", new JsonObject { ["1"] = 5 }), ("that isn't a fingerprint", new JsonObject { ["1"] = "not one, 16 long" }), ("that is null", new JsonObject { ["1"] = null }),
                 })
            LeftOut(Tampered(root => Actor(root, 2)["Rests"] = value), $"rest poses {what}", kept => kept.Actors.Count == 2 && kept.Actors.All(actor => actor.Id != Spawn2));
        WriteRefused(With(new Dictionary<int, string> { [0] = "0123" }), "rest poses that aren't fingerprints");
    }

    /// <summary>The toggles a save keeps are what shows, not the game's flags, and a load lets go of what the look doesn't hold.</summary>
    static void WornAsShown()
    {
        var bare = Look();
        var hat = bare with { Look = bare.Look with { Gear = [new LookGear(100, 1, 0, 0), .. bare.Look.Gear[1..]] } };
        CharaFile Flagged(CharaFile look) => look with { Look = look.Look with { HatHidden = true, WeaponHidden = true } };
        Assertions.Check(SceneLooks.With(Flagged(hat), []).Look is { HatHidden: true, WeaponHidden: true } hidden && hidden.Gear[0] == hat.Look.Gear[0], "worn as shown: a hidden hat is saved with its toggle");
        Assertions.Check(SceneLooks.With(Flagged(bare), [], hat: hat.Look.Gear[0]).Look is { HatHidden: true } filled && filled.Gear[0] == hat.Look.Gear[0], "worn as shown: the hat a .chara leaves out is put back");
        Assertions.Check(!SceneLooks.With(bare, []).Look.HatHidden, "worn as shown: no hat at all isn't a hidden one");
        Assertions.Check(!SceneLooks.With(Flagged(bare), [], false).Look.WeaponHidden && SceneLooks.With(bare, [], true).Look.WeaponHidden, "worn as shown: the weapons by the slot that draws them, not the flag");

        var held = HeldFields.CharacterTint | HeldFields.MainHandTint | HeldFields.LipColor;
        var tinted = SceneLooks.With(bare with { Held = new Dictionary<HeldField, Vector4> { [HeldField.LipColor] = Vector4.One } }, [KeyValuePair.Create(HeldField.CharacterTint, Vector4.One)]);
        Assertions.Check(SceneLooks.Released(tinted, held) == HeldFields.MainHandTint && SceneLooks.Released(SceneLooks.With(bare, []), held) == held && SceneLooks.Released(tinted, HeldFields.None) == HeldFields.None,
            "released: what is held now and the scene's look doesn't hold");
        Assertions.Check(SceneLooks.Released(bare, held) == HeldFields.None && SceneLooks.Released(SceneLooks.HeldOnly(tinted)!, held) == HeldFields.None, "released: nothing for an older file's look, or beside an MCDF's");
    }

    /// <summary>The toggles, tints and wetness a scene keeps beside an actor's <c>.chara</c>: the round trip, off as well as on, older files without them, what is refused.</summary>
    static void WornKept()
    {
        var held = new Dictionary<HeldField, Vector4>
        {
            [HeldField.CharacterTint] = new(Third, Tenth, 1, 0.75f), [HeldField.OffHandTint] = new(1, 0.5f, 0.25f, 1), [HeldField.ForcedWetness] = new(0.6f, 0, 0, 0),
        };
        var plain = Look();
        SceneRecord With(CharaFile look) => Scene() with { Actors = [Scene().Actors[0], Scene().Actors[1] with { Look = look }, Scene().Actors[2]] };
        var worn = With(SceneLooks.With(plain with { Look = plain.Look with { HatHidden = true, WeaponHidden = true } }, held));
        var bytes = Bytes(worn);
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read is { Scene: { } back, LeftOut.Count: 0 } && Bytes(back).AsSpan().SequenceEqual(bytes) && back.Actors[1].Look is { } look &&
                         look.Look is { HatHidden: true, VisorToggled: false, WeaponHidden: true, VieraEarsHidden: false } && (look.Present & LookFields.Toggles) == LookFields.Toggles &&
                         held.All(pair => look.Held[pair.Key] == pair.Value) && look.Held.Count == held.Count,
            $"worn: the toggles, tints and wetness read back the same ({read.Problem}{string.Join(" / ", read.LeftOut)})");
        var off = SceneRecords.Read(Bytes(With(SceneLooks.With(plain, []))));
        Assertions.Check(off.Scene?.Actors[1].Look is { Look: { HatHidden: false, VisorToggled: false } } shown && (shown.Present & LookFields.Toggles) == LookFields.Toggles && shown.Held.Count == 0,
            "worn: toggles that are off are kept as off, so a load puts a hat back on");
        var older = SceneRecords.Read(Bytes(Scene()));
        Assertions.Check(!Encoding.UTF8.GetString(Bytes(Scene())).Contains("\"Toggles\"", StringComparison.Ordinal) && older.Scene!.Actors[1].Look is { } old && (old.Present & LookFields.Toggles) == LookFields.None,
            "worn: an older file's look says nothing of them");
        Assertions.Check(CharaFiles.Read(Encoding.UTF8.GetBytes(CharaFiles.Write(worn.Actors[1].Look!)), out _) is { } exported && (exported.Present & LookFields.Toggles) == LookFields.None &&
                         exported.Held.Count == 0,
            "worn: a .chara file still holds none of them");

        foreach (var (what, change) in new (string, Action<JsonObject>)[]
                 {
                     ("a toggle that isn't one", actor => actor["Toggles"] = new JsonArray("Cloak")),
                     ("toggles that aren't a list", actor => actor["Toggles"] = 1),
                     ("a held value that isn't a tint", actor => actor["Held"] = new JsonObject { ["LipColor"] = new JsonArray(1, 1, 1, 1) }),
                     ("a tint of three numbers", actor => actor["Held"] = new JsonObject { ["CharacterTint"] = new JsonArray(1, 1, 1) }),
                     ("a wetness that isn't finite", actor => actor["Held"] = new JsonObject { ["ForcedWetness"] = JsonNode.Parse("[1e39]") }),
                 })
        {
            var root = JsonNode.Parse(bytes)!.AsObject();
            change(Actor(root, 1));
            var bad = SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
            Assertions.Check(bad is { Scene.Actors.Count: 2, LeftOut.Count: > 0 }, $"worn: {what} leaves the actor out, listed ({bad.Problem}{string.Join(" / ", bad.LeftOut)})");
        }
        WriteRefused(With(SceneLooks.With(plain, new Dictionary<HeldField, Vector4> { [HeldField.CharacterTint] = new(float.NaN) })), "a tint that isn't finite");
    }

    static void WorldLightKept()
    {
        var at = new WorldLightSpot(new Vector3(Third, -12.5f, 300), (uint)LightShapeId.SpotLight);
        var scene = Scene() with { Lights = [Scene().Lights[0] with { World = at }] };
        var bytes = Bytes(scene);
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read is { Scene: { } back, LeftOut.Count: 0 } && back.Lights[0].World is { } world && Bits(world.Position, at.Position) && world.LightShape == at.LightShape && Bytes(back).AsSpan().SequenceEqual(bytes),
            $"world light: where the copied light stands reads back to the bit, with its shape ({read.Problem})");
        Assertions.Check(SceneRecords.Read(Bytes(Scene())).Scene!.Lights[0].World == null && !JsonNode.Parse(Bytes(Scene()))!["Lights"]![0]!.AsObject().ContainsKey("World"),
            "world light: a light that isn't a copy has none");
        foreach (var (what, json) in new[]
                 {
                     ("a place that isn't finite", """{"Position": [1, 1e39, 0], "LightShape": 2}"""), ("no shape", """{"Position": [1, 2, 0]}"""), ("no place", """{"LightShape": 2}"""), ("a bare place", "[1, 2, 0]"),
                 })
        {
            var bad = SceneRecords.Read(Tampered(root => root["Lights"]![0]!["World"] = JsonNode.Parse(json)));
            Assertions.Check(bad is { Scene.Lights.Count: 0, LeftOut.Count: > 0 }, $"world light: {what} leaves the light out, listed ({bad.Problem}{string.Join(" / ", bad.LeftOut)})");
        }
        WriteRefused(Scene() with { Lights = [Scene().Lights[0] with { World = new WorldLightSpot(new Vector3(float.NaN), 2) }] }, "a world light's place that isn't finite");
    }

    static void EffectLinksKept()
    {
        var effects = new PostFxRecord(GodRaySettings.Default with { Enabled = true, SourceMode = GodRaySourceMode.Light }, DofSettings.Default with { Enabled = true });
        var scene = Scene() with { Effects = effects, EffectLinks = new SceneEffectLinks(Light, Spawn) };
        var bytes = Bytes(scene);
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read is { Scene: { } back, LeftOut.Count: 0 } && back.EffectLinks == scene.EffectLinks && Bytes(back).AsSpan().SequenceEqual(bytes),
            $"effect links: the light and the actor followed read back by the scene's ids ({read.Problem}{string.Join(" / ", read.LeftOut)})");
        Assertions.Check(SceneRecords.Read(Bytes(scene with { EffectLinks = null })).Scene is { EffectLinks: null } && !JsonNode.Parse(Bytes(Scene()))!.AsObject().ContainsKey("EffectLinks"),
            "effect links: none are written for a scene without them, as in an older file");

        SceneRead Changed(Action<JsonObject> change)
        {
            var root = JsonNode.Parse(bytes)!.AsObject();
            change(root);
            return SceneRecords.Read(Encoding.UTF8.GetBytes(root.ToJsonString()));
        }
        var dropped = Changed(root =>
        {
            Actor(root, 1)["Yaw"] = 3.5f;
            root["Lights"]![0]!["Light"]!.AsObject().Remove("Name");
        });
        Assertions.Check(dropped.Scene is { EffectLinks: null or { Light: null, Actor: null } } && Has(dropped.LeftOut, "god rays followed a skipped light") && Has(dropped.LeftOut, "focused on a skipped actor"),
            $"effect links: with the light and actor skipped they go, listed ({dropped.Problem}{string.Join(" / ", dropped.LeftOut)})");
        var broken = Changed(root => root["EffectLinks"] = 5);
        Assertions.Check(broken.Scene is { EffectLinks: null, Effects: not null } && Has(broken.LeftOut, "Skipped what the effects follow"), "effect links: ones that can't be read are skipped, the effects kept");
        Assertions.Check(Changed(root => root["EffectLinks"]!["Light"] = Guid.NewGuid().ToString()).Scene == null, "effect links: an id that is no light of the scene refuses the file");
        WriteRefused(scene with { EffectLinks = new SceneEffectLinks(Spawn, null) }, "god rays following an actor's id");
        WriteRefused(scene with { EffectLinks = new SceneEffectLinks(null, Light) }, "a focus on a light's id");
    }

    private const float Tolerance = 1e-4f;

    private const string GameName = "Wol Light";

    private static readonly Guid You = new("00000000-0000-0000-0000-0000000000a1"), Spawn = new("00000000-0000-0000-0000-0000000000a2"),
        Spawn2 = new("00000000-0000-0000-0000-0000000000a3"), Prop = new("00000000-0000-0000-0000-0000000000b1"), Light = new("00000000-0000-0000-0000-0000000000c1"),
        GameCamera = new("00000000-0000-0000-0000-0000000000d1"), FreeCamera = new("00000000-0000-0000-0000-0000000000d2"),
        Outer = new("00000000-0000-0000-0000-0000000000e1"), Inner = new("00000000-0000-0000-0000-0000000000e2");

    private const float Third = 1f / 3, Tenth = 0.1f;

    private static readonly Quaternion Pitched = Quaternion.Normalize(Quaternion.CreateFromYawPitchRoll(0.4f, 0.9f, -0.3f));

    private static readonly SceneOrigin SavedAt = new(new Vector3(100.5f, -3.25f, 77.125f), 0.75f);

    private static PoseFile Pose() => new("Instant", ImmutableDictionary.CreateRange(StringComparer.Ordinal, new Dictionary<string, MotionTransform>
    {
        ["j_kosi"] = new(new Vector3(Third, Tenth, 0), new Quaternion(0, 1, 0, 0), Vector3.One),
        ["j_sebo_a"] = new(new Vector3(0.5f, 1.25f, -2), new Quaternion(0.5f, 0.5f, 0.5f, 0.5f), new Vector3(1, 1.5f, 1)),
        // Captured turns are unit only to the float: the pose files normalise them on both write and read.
        ["j_sebo_b"] = new(new Vector3(-Tenth, 0.75f, Third), Pitched, Vector3.One),
        ["j_kubi"] = new(Vector3.Zero, Quaternion.Normalize(new Quaternion(0.1f, -0.7f, 0.3f, 0.64f)), Vector3.One),
    }));

    /// <summary>A look as a capture would read it: its nickname the game's name, which no scene may keep.</summary>
    private static CharaFile Look() =>
        CharaFiles.Read(Encoding.UTF8.GetBytes($"{{\"Race\":\"Hyur\",\"Gender\":\"Feminine\",\"Tribe\":\"Midlander\",\"ModelType\":0,\"Nickname\":\"{GameName}\"}}"), out _)!;

    private static string Png() => Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4]);

    private static CameraRecord FreeRecord(Vector3 position, float yaw) => new(CameraKind.Free, "Fly", new CameraSetup { Portrait = true },
        new CameraView(new Vector2(0.5f, -0.2f), Vector2.Zero, 9f, Third, -Tenth), new FreeState(new FreePose(position, yaw, -0.3f), 2f, true, true), null, CameraAnchor.None);

    private static readonly CameraRecord GameRecord = new(CameraKind.Game, "Close",
        new CameraSetup(new Vector3(0, Tenth, 0), new Vector3(1, 2, Third), true, false, true, false), new CameraView(new Vector2(0.5f, -0.2f), Vector2.Zero, 3, 0, 0),
        null, null, CameraAnchor.None);

    private static SceneRecord Scene() => new(new DateTime(2026, 12, 5, 10, 30, 15, DateTimeKind.Utc).AddTicks(1234567), 132, 2, SavedAt,
        [
            new SceneActor(You, true, SceneNames.Saved(null, GameName, 1), Vector3.Zero, 0,
                new ModelPose(new ActorTransform(Vector3.Zero, Quaternion.Identity, Vector3.One), new ActorTransform(new Vector3(0.25f, 0, -0.5f), Pitched, new Vector3(1.1f))),
                Pose(), Look()),
            new SceneActor(Spawn, false, SceneNames.Saved("Pose Partner", "Pose One", 2), new Vector3(1.5f, 0.02f, Third), -2.5f, null, Pose(), Look(), true,
                new SceneLinks(new PartnerLink(new Guid("11111111-2222-3333-4444-555555555555"), "MCPTest"), new PartnerLink(new Guid("21111111-2222-3333-4444-555555555555"), "Red dress"),
                    null, "AAEC", new SceneMcdf("char.mcdf", 123456789))),
            new SceneActor(Spawn2, false, "Actor 3", new Vector3(-1, 0, 2), 3.1f, null, null, null),
        ],
        [new ScenePropEntry(Prop, new PropRecord("Sword", new PropModel(201, 5, 1), 3, 0, new ActorTransform(new Vector3(Tenth, 1, 2), Pitched, new Vector3(1, 2, 1)), true))],
        [new SceneLightEntry(Light, new LightRecord("Key", LightDefaults.For((uint)LightShapeId.PointLight)!.Value with { Position = new Vector3(1, 2, 3), Rotation = Pitched }))],
        [new SceneCameraEntry(GameCamera, GameRecord, Spawn), new SceneCameraEntry(FreeCamera, FreeRecord(new Vector3(-Third, 1.6f, 4), 1.2f), null, true)],
        new EnvironmentRecord(new EnvironmentTime(600, 3), 2, [], true),
        [new SceneFolder(Outer, "Group", null, false, [Spawn, Inner, Prop]), new SceneFolder(Inner, "Inner", Outer, true, [Light])],
        Png());

    private static byte[] Bytes(SceneRecord scene) => SceneRecords.Write(scene, out var problem) ?? throw new InvalidDataException(problem);

    private static bool Bits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    private static bool Bits(Vector3 a, Vector3 b) => Bits(a.X, b.X) && Bits(a.Y, b.Y) && Bits(a.Z, b.Z);

    private static bool Bits(Quaternion a, Quaternion b) => Bits(a.X, b.X) && Bits(a.Y, b.Y) && Bits(a.Z, b.Z) && Bits(a.W, b.W);

    private static bool Bits(ActorTransform a, ActorTransform b) => Bits(a.Position, b.Position) && Bits(a.Rotation, b.Rotation) && Bits(a.Scale, b.Scale);

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < Tolerance;

    private static bool Near(Quaternion a, Quaternion b) => MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))) > 1 - Tolerance;

    private static bool SameAngle(float a, float b) => MathF.Abs(CameraMaths.Wrap(a - b)) < Tolerance;

    /// <summary>The good scene's file with <paramref name="change"/> made to its JSON.</summary>
    private static byte[] Tampered(Action<JsonObject> change)
    {
        var root = JsonNode.Parse(Bytes(Scene()))!.AsObject();
        change(root);
        return Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    private static JsonObject Actor(JsonObject root, int index) => root["Actors"]![index]!.AsObject();

    static void RoundTrip()
    {
        var scene = Scene();
        var bytes = Bytes(scene);
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read.Scene != null && read.Problem == null && read.LeftOut.Count == 0, $"round trip: a scene with every part reads back whole ({read.Problem}{string.Join(" / ", read.LeftOut)})");
        if (read.Scene is not { } back)
            return;
        Assertions.Check(Bytes(back).AsSpan().SequenceEqual(bytes), "round trip: written again, the scene is the same bytes");
        Assertions.Check(back.Saved == scene.Saved && back.Saved.Kind == DateTimeKind.Utc && back.Territory == 132 && back.Map == 2 &&
                         Bits(back.Origin.Position, SavedAt.Position) && Bits(back.Origin.Yaw, SavedAt.Yaw),
            "round trip: the time to the tick (UTC), the territory, the map and the origin to the bit");
        var you = back.Actors[0];
        var spawn = back.Actors[1];
        Assertions.Check(you.You && !spawn.You && you.Name == "Actor 1" && spawn.Name == "Pose Partner" && back.Actors[2].Name == "Actor 3",
            "round trip: You and the spawns, by their saved names");
        Assertions.Check(you.Model is { } model && Bits(model.Value, scene.Actors[0].Model!.Value.Value) && Bits(model.Original, scene.Actors[0].Model!.Value.Original) &&
                         Bits(spawn.Spot, scene.Actors[1].Spot) && Bits(spawn.Yaw, -2.5f) && spawn.Model == null && spawn.Hidden && !you.Hidden,
            "round trip: spots, yaws and model transforms to the bit, hidden kept");
        Assertions.Check(spawn.Links is { } links && links.Collection == scene.Actors[1].Links!.Collection &&
                         links.Design == scene.Actors[1].Links!.Design && links.Profile == null && links.Glamourer == "AAEC" && links.Mcdf == new SceneMcdf("char.mcdf", 123456789),
            "round trip: a spawn's links by id and name, Glamourer state and MCDF by name and size");
        Assertions.Check(!Encoding.UTF8.GetString(bytes).Contains("Companion", StringComparison.Ordinal), "round trip: no Companion key is written");
        Assertions.Check(you.Pose is { } pose && pose.Bones.Count == 4 && pose.Bones["j_sebo_a"] == Pose().Bones["j_sebo_a"] && pose.ModelDifference == null &&
                         pose.ModelAbsoluteValues == null && back.Actors[2].Pose == null && back.Actors[2].Look == null,
            "round trip: the pose's bones exactly, no model transform inside it; an actor without pose or look keeps none");
        Assertions.Check(you.Look?.Nickname == "Actor 1" && spawn.Look?.Nickname == "Pose Partner" && you.Look.Look.Customize[0] == 1,
            "round trip: each look's nickname is the actor's saved name, its customize kept");
        Assertions.Check(!Encoding.UTF8.GetString(bytes).Contains(GameName, StringComparison.OrdinalIgnoreCase),
            "names: the captured look's game name is nowhere in the file");
        Assertions.Check(back.Props[0] == scene.Props[0] && back.Lights[0] == scene.Lights[0] && back.Cameras[0] == scene.Cameras[0] && back.Cameras[1] == scene.Cameras[1],
            "round trip: the prop, the light and both cameras (orbit by actor id, the current one marked) equal");
        Assertions.Check(back.Environment is { Time: { Minute: 600, Day: 3 }, Weather: 2, WaterFrozen: true } && back.Image == scene.Image,
            "round trip: the environment and the preview picture");
        Assertions.Check(back.Folders.Count == 2 && back.Folders[0].Children.SequenceEqual([Spawn, Inner, Prop]) && back.Folders[1] is { Parent: { } parent, Hidden: true } &&
                         parent == Outer && back.Folders[1].Children.SequenceEqual([Light]),
            "round trip: the folders, their parents, hidden and children in order");
        var bom = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(bytes).ToArray();
        Assertions.Check(SceneRecords.Read(bom).Scene != null, "round trip: a byte order mark is skipped");
    }

    private static void Refused(byte[] bytes, string what)
    {
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read.Scene == null && read.Problem != null && read.Problem.StartsWith("The scene can't be read:", StringComparison.Ordinal),
            $"refused whole: {what} ({read.Problem})");
    }

    static void WholeRefusals()
    {
        var large = new byte[SceneRecords.MaximumBytes + 1];
        Assertions.Check(SceneRecords.Read(large).Problem?.Contains("larger than 64 MB") == true, "refused whole: a file over 64 MB, by its size before it is parsed");
        Refused("{\"TypeName\":"u8.ToArray(), "not JSON");
        Refused("[1,2]"u8.ToArray(), "not an object");
        var text = Encoding.UTF8.GetString(Bytes(Scene()));
        Refused(Encoding.UTF8.GetBytes(text.Replace("\"Map\":", "\"Map\":2,\"Map\":")), "a key repeated at the top");
        Refused(Encoding.UTF8.GetBytes(text.Replace("\"You\":false", "\"You\":false,\"You\":false")), "a key repeated in an actor");
        Refused(Encoding.UTF8.GetBytes(ReplaceFirst(text, "\"j_kosi\":{", "\"j_kosi\":{\"Scale\":\"1, 1, 1\",")), "a key repeated inside an embedded pose's bone");
        Refused(Encoding.UTF8.GetBytes(ReplaceFirst(text, "\"Tribe\":", "\"Race\":\"Hyur\",\"Tribe\":")), "a key repeated inside an embedded look");
        Refused(Encoding.UTF8.GetBytes(text.Replace("\"Minute\":", "\"Day\":3,\"Minute\":")), "a key repeated inside the embedded environment");
        Refused(Tampered(root => root["TypeName"] = "Ktisis Scene"), "another type");
        Refused(Tampered(root => root["Version"] = 2), "a newer version");
        Refused(Tampered(root => root["Version"] = 0), "an older version");
        Refused(Tampered(root => root.Remove("Origin")), "no origin");
        Refused(Tampered(root => root["Origin"]!["Yaw"] = 4f), "an origin yaw past pi");
        Refused(Tampered(root => root["Origin"]!["Position"] = JsonNode.Parse("[1, 1e39, 0]")), "an origin that isn't finite");
        Refused(Tampered(root => root["Territory"] = -1), "a negative territory");
        Refused(Tampered(root => root["Territory"] = 1.5), "a territory that isn't whole");
        Refused(Tampered(root => root["Map"] = 5_000_000_000L), "a map past 32 bits");
        Refused(Tampered(root => root["Saved"] = "yesterday"), "a time that isn't one");
        Refused(Tampered(root => root["Actors"] = new JsonObject()), "actors that aren't an array");
        Refused(Tampered(root => Actor(root, 2)["You"] = true), "two Yous");
        Refused(Tampered(root => Actor(root, 2)["Id"] = Spawn.ToString()), "an actor id given twice");
        Refused(Tampered(root => root["Folders"]![0]!["Id"] = Prop.ToString()), "a folder id that is a prop's");
        Refused(Tampered(root => Actor(root, 2)["Id"] = Guid.Empty.ToString()), "an empty id");
        Refused(Tampered(root => root["Cameras"]![0]!["Current"] = true), "two current cameras");
        Refused(Tampered(root => root["Cameras"]![0]!["Orbit"] = Guid.NewGuid().ToString()), "an orbit naming no actor at all");
        Refused(Tampered(root =>
        {
            var props = root["Props"]!.AsArray();
            for (var i = 0; i < PropSpawns.MaxProps; i++)
                props.Add(new JsonObject { ["Id"] = Guid.NewGuid().ToString(), ["Prop"] = props[0]!["Prop"]!.DeepClone() });
        }), "more props than Instant Pose places");
        static byte[] More(string key, int count) => Tampered(root =>
        {
            var parts = root[key]!.AsArray();
            while (parts.Count < count)
            {
                var part = parts[0]!.DeepClone();
                part["Id"] = Guid.NewGuid().ToString();
                parts.Add(part);
            }
        });
        Refused(More("Lights", SceneRecords.MaxLights + 1), "more lights than a scene holds");
        Refused(More("Cameras", SceneRecords.MaxCameras + 1), "more cameras than a scene holds");
        Assertions.Check(SceneRecords.Read(More("Lights", SceneRecords.MaxLights)).Scene?.Lights.Count == SceneRecords.MaxLights &&
                         SceneRecords.Read(More("Cameras", SceneRecords.MaxCameras)).Scene?.Cameras.Count == SceneRecords.MaxCameras,
            "read: as many lights or cameras as a scene holds");
        Refused(Tampered(root => root["Folders"]![0]!["Children"]!.AsArray().Add(Guid.NewGuid().ToString())), "a folder child that isn't in the scene");
    }

    private static string ReplaceFirst(string text, string old, string replacement)
    {
        var at = text.IndexOf(old, StringComparison.Ordinal);
        return at < 0 ? throw new InvalidDataException($"'{old}' isn't in the text") : text[..at] + replacement + text[(at + old.Length)..];
    }

    private static void LeftOut(byte[] bytes, string what, Func<SceneRecord, bool> rest)
    {
        var read = SceneRecords.Read(bytes);
        Assertions.Check(read.Scene is { } scene && read.Problem == null && read.LeftOut.Count > 0 && rest(scene),
            $"left out: {what} ({read.Problem}{string.Join(" / ", read.LeftOut)})");
    }

    static void PartsLeftOut()
    {
        static bool NoThird(SceneRecord scene) => scene.Actors.Count == 2 && scene.Actors.All(actor => actor.Id != Spawn2) && scene.Props.Count == 1;
        LeftOut(Tampered(root => Actor(root, 2)["Name"] = new string('x', ActorNames.MaxLength + 1)), "an actor's name over 64 characters", NoThird);
        LeftOut(Tampered(root => Actor(root, 2)["Name"] = "  "), "an actor without a name", NoThird);
        LeftOut(Tampered(root => Actor(root, 2)["Yaw"] = 3.5f), "a yaw past pi", NoThird);
        LeftOut(Tampered(root => Actor(root, 2)["Spot"] = JsonNode.Parse("[0, 0]")), "a spot that isn't three numbers", NoThird);
        LeftOut(Tampered(root => Actor(root, 2)["Spot"] = JsonNode.Parse("[0, -1e39, 0]")), "a spot that isn't finite", NoThird);
        LeftOut(Tampered(root => Actor(root, 2).Remove("Hidden")), "an actor missing a key", NoThird);
        LeftOut(Tampered(root => Actor(root, 2)["Model"] = new JsonObject { ["Original"] = SceneRecords.Write(new ActorTransform(Vector3.Zero, Quaternion.Identity, Vector3.One)),
            ["Value"] = SceneRecords.Write(new ActorTransform(Vector3.Zero, Quaternion.Identity, Vector3.Zero)) }), "a model transform scaled to nothing", NoThird);
        LeftOut(Tampered(root => Actor(root, 2)["Pose"] = new JsonObject { ["Bones"] = new JsonObject() }), "a pose without bones", NoThird);
        LeftOut(Tampered(root => Actor(root, 2)["Look"] = new JsonObject { ["Race"] = "Hyur", ["Gender"] = "Nobody" }), "a look its reader refuses", NoThird);
        LeftOut(Tampered(root => Actor(root, 0)["Pose"]!["Bones"]!["j_bad"] = new JsonObject { ["Position"] = "NaN, 0, 0", ["Rotation"] = "0, 0, 0, 1", ["Scale"] = "1, 1, 1" }),
            "a pose bone that isn't finite, which the pose reader would skip", scene => scene.Actors.Count == 2 && scene.Actors.All(actor => !actor.You));
        LeftOut(Tampered(root => Actor(root, 1)["Pose"]!["MainHand"]!["j_buki"] = new JsonObject { ["Position"] = "5000, 0, 0", ["Rotation"] = "0, 0, 0, 1" }),
            "a weapon bone more than 1000 m out", scene => scene.Actors.Count == 2 && scene.Actors.All(actor => actor.Id != Spawn));
        LeftOut(Tampered(root => Actor(root, 2)["Links"] = new JsonObject { ["Collection"] = null, ["Design"] = null, ["Profile"] = null, ["Glamourer"] = "not base64!", ["Mcdf"] = null }),
            "a Glamourer state that isn't base64", NoThird);
        LeftOut(Tampered(root => Actor(root, 2)["Links"] = new JsonObject
        {
            ["Collection"] = new JsonObject { ["Id"] = Guid.Empty.ToString(), ["Name"] = "MCPTest" }, ["Design"] = null, ["Profile"] = null, ["Glamourer"] = null, ["Mcdf"] = null,
        }), "a link with an empty id", NoThird);

        static bool NoSpawn(SceneRecord scene) => scene.Actors.Count == 2 && scene.Cameras[0].Orbit == null && !scene.Folders[0].Children.Contains(Spawn) &&
                                                  scene.Folders[0].Children.SequenceEqual([Inner, Prop]);
        LeftOut(Tampered(root => Actor(root, 1)["Links"]!["Mcdf"]!["Name"] = @"C:\Users\Someone\char.mcdf"), "an MCDF kept with its path; its camera orbit and folder place go with it",
            NoSpawn);
        LeftOut(Tampered(root => Actor(root, 1)["Links"]!["Mcdf"]!["Name"] = "char.pmp"), "an MCDF name that isn't .mcdf", NoSpawn);
        LeftOut(Tampered(root => Actor(root, 1)["Links"]!["Mcdf"]!["Size"] = 0), "an MCDF of no bytes", NoSpawn);
        LeftOut(Tampered(root => Actor(root, 1)["Links"]!["Mcdf"]!["Size"] = McdfFiles.MaxSourceBytes + 1), "an MCDF over the reader's size", NoSpawn);
        LeftOut(Tampered(root => Actor(root, 0)["Links"] = Actor(root, 1)["Links"]!.DeepClone()), "You with plugin links",
            scene => scene.Actors.Count == 2 && scene.Actors.All(actor => !actor.You));

        LeftOut(Tampered(root => root["Props"]![0]!["Prop"]!["Model"] = JsonNode.Parse("[0, 5, 1]")), "a prop of model set 0, and its folder place",
            scene => scene.Props.Count == 0 && scene.Folders[0].Children.SequenceEqual([Spawn, Inner]));
        LeftOut(Tampered(root => root["Props"]![0]!["Prop"]!["Stains"] = JsonNode.Parse("[256, 0]")), "a stain past 255", scene => scene.Props.Count == 0);
        LeftOut(Tampered(root => root["Lights"]![0]!["Light"]!["Anchor"] = "You"), "a light with an anchor",
            scene => scene.Lights.Count == 0 && scene.Folders[1].Children.Count == 0);
        LeftOut(Tampered(root => root["Lights"]![0]!["Light"]!["LightShape"] = "Line"), "a light its own reader refuses", scene => scene.Lights.Count == 0);
        LeftOut(Tampered(root => root["Cameras"]![1]!["Camera"]!["Anchor"] = "Target"), "a camera with an anchor",
            scene => scene.Cameras.Count == 1 && scene.Cameras[0].Id == GameCamera);
        LeftOut(Tampered(root => root["Cameras"]![0]!["Camera"]!["Setup"]!["Orbit"] = new JsonObject { ["You"] = false, ["Name"] = GameName }),
            "a camera orbiting by name", scene => scene.Cameras.Count == 1 && scene.Cameras[0].Id == FreeCamera);
        LeftOut(Tampered(root => root["Cameras"]![1]!["Orbit"] = Spawn.ToString()), "a free camera with an orbit", scene => scene.Cameras.Count == 1);
        LeftOut(Tampered(root => root["Cameras"]![1]!["Camera"]!["Kind"] = "Default"), "a camera kind the record doesn't take", scene => scene.Cameras.Count == 1);
        LeftOut(Tampered(root => root["Environment"]!["Weather"] = 0), "the environment its reader refuses", scene => scene.Environment == null && scene.Actors.Count == 3);
        LeftOut(Tampered(root => root["Image"] = "%%%"), "a picture that isn't base64", scene => scene.Image == null);
        LeftOut(Tampered(root => root["Image"] = Convert.ToBase64String("GIF89a"u8.ToArray())), "a picture that isn't a PNG or JPEG", scene => scene.Image == null);
        LeftOut(Tampered(root => root["Actors"]!.AsArray().Add(7)), "an actor that isn't an object", scene => scene.Actors.Count == 3);
        LeftOut(Tampered(root => Actor(root, 2)["Id"] = "nobody"), "an actor whose id isn't one", NoThird);
        var nickname = SceneRecords.Read(Tampered(root => Actor(root, 0)["Look"]!["Nickname"] = GameName));
        Assertions.Check(nickname.Scene?.Actors[0].Look?.Nickname == "Actor 1" && nickname.LeftOut.Count == 0,
            "names: a look whose nickname was edited to another name reads back with the actor's saved name");
    }

    /// <summary>
    /// Older files kept a spawn's minion, mount or ornament as Companion {Kind, Id} (null for none) on every actor: whatever its shape, the
    /// actor reads and a note says what isn't restored; null says nothing; an actor refused for another reason gets only its skip.
    /// </summary>
    static void OldCompanions()
    {
        static string[] Notes(Action<JsonObject> change) => [.. SceneRecords.Read(Tampered(change)).LeftOut];
        const string Gone = "isn't restored: companions are no longer spawned.";
        Assertions.Check(SceneRecords.Read(Tampered(root =>
                         {
                             foreach (var index in new[] { 0, 1, 2 })
                                 Actor(root, index)["Companion"] = null;
                         })) is { Scene.Actors.Count: 3, LeftOut.Count: 0, Problem: null },
            "old companion: null on every actor, as older files wrote it, reads with no note");
        Assertions.Check(Notes(root => Actor(root, 1)["Companion"] = new JsonObject { ["Kind"] = "Mount", ["Id"] = 12 }).SequenceEqual([$"Pose Partner's mount {Gone}"]) &&
                         Notes(root => Actor(root, 2)["Companion"] = new JsonObject { ["Kind"] = "Companion", ["Id"] = 3 }).SequenceEqual([$"Actor 3's minion {Gone}"]) &&
                         Notes(root => Actor(root, 2)["Companion"] = new JsonObject { ["Kind"] = "Ornament", ["Id"] = 4 }).SequenceEqual([$"Actor 3's ornament {Gone}"]),
            "old companion: a minion, mount or ornament is named in its actor's note");
        static bool AllKept(SceneRecord scene) => scene.Actors.Count == 3;
        LeftOut(Tampered(root => Actor(root, 2)["Companion"] = new JsonObject { ["Kind"] = "Pet", ["Id"] = 1 }), "an old companion of an unknown kind keeps its actor", AllKept);
        LeftOut(Tampered(root => Actor(root, 2)["Companion"] = new JsonObject { ["Kind"] = 3, ["Id"] = 70000 }), "an old companion kind as a number, an id past 65535", AllKept);
        LeftOut(Tampered(root => Actor(root, 2)["Companion"] = 7), "an old companion that isn't an object", AllKept);
        LeftOut(Tampered(root => Actor(root, 0)["Companion"] = new JsonObject { ["Kind"] = "Mount", ["Id"] = 1 }), "You with an old companion stays",
            scene => scene.Actors.Count(actor => actor.You) == 1);
        Assertions.Check(Notes(root => Actor(root, 2)["Companion"] = new JsonObject { ["Kind"] = "Pet" })[0] == $"Actor 3's companion {Gone}",
            "old companion: a kind that can't be read is said as a companion");
        var skipped = Notes(root =>
        {
            Actor(root, 2)["Companion"] = new JsonObject { ["Kind"] = "Mount", ["Id"] = 12 };
            Actor(root, 2)["Yaw"] = 3.5f;
        });
        Assertions.Check(skipped.Any(note => note.StartsWith("Skipped actor 3", StringComparison.Ordinal)) && !skipped.Any(note => note.Contains(Gone, StringComparison.Ordinal)),
            $"old companion: an actor skipped for another reason gets only its skip ({string.Join(" / ", skipped)})");
    }

    private static void WriteRefused(SceneRecord scene, string what)
    {
        var bytes = SceneRecords.Write(scene, out var problem);
        Assertions.Check(bytes == null && problem != null && SceneRecords.Problem(scene) != null, $"write refused: {what} ({problem})");
    }

    static void WriteRefusals()
    {
        var scene = Scene();
        SceneActor With(int index, Func<SceneActor, SceneActor> change) => change(scene.Actors[index]);
        SceneRecord Actors(params SceneActor[] actors) => scene with { Actors = actors };
        WriteRefused(Actors(scene.Actors[0], scene.Actors[1], With(2, actor => actor with { You = true })), "two Yous");
        WriteRefused(Actors(scene.Actors[0], scene.Actors[1], With(2, actor => actor with { Yaw = float.NaN })), "a yaw that isn't a number");
        WriteRefused(Actors(scene.Actors[0], scene.Actors[1], With(2, actor => actor with { Spot = new Vector3(float.PositiveInfinity) })), "a spot that isn't finite");
        WriteRefused(Actors(With(0, actor => actor with { Links = scene.Actors[1].Links }), scene.Actors[1], scene.Actors[2]), "You with links");
        WriteRefused(Actors(scene.Actors[0], With(1, actor => actor with { Links = actor.Links! with { Mcdf = new SceneMcdf("dir/char.mcdf", 5) } }), scene.Actors[2]),
            "an MCDF name with a folder");
        WriteRefused(Actors(scene.Actors[0], With(1, actor => actor with { Links = actor.Links! with { Mcdf = new SceneMcdf("char?.mcdf", 5) } }), scene.Actors[2]),
            "an MCDF name a file can't have");
        WriteRefused(Actors(scene.Actors[0], With(1, actor => actor with { Links = actor.Links! with { Mcdf = new SceneMcdf("char.mcdf", 0) } }), scene.Actors[2]),
            "an MCDF of no bytes");
        WriteRefused(Actors(scene.Actors[0], scene.Actors[1], With(2, actor => actor with { Pose = new PoseFile("Instant", ImmutableDictionary<string, MotionTransform>.Empty) })),
            "a pose without bones");
        WriteRefused(Actors(With(0, actor => actor with { Pose = actor.Pose! with { Bones = actor.Pose.Bones.SetItem("j_nan", new MotionTransform(new Vector3(float.NaN), Quaternion.Identity, Vector3.One)) } }),
            scene.Actors[1], scene.Actors[2]), "a pose bone that isn't finite");
        WriteRefused(Actors(With(0, actor => actor with { Look = actor.Look! with { Look = actor.Look.Look with { Alpha = float.NaN }, Present = actor.Look.Present | LookFields.Alpha } }), scene.Actors[1], scene.Actors[2]),
            "a look whose transparency isn't a number");
        WriteRefused(Actors(With(0, actor => actor with { Look = actor.Look! with { Look = actor.Look.Look with { Customize = new byte[ActorLook.CustomizeSize] }, Present = LookFields.ModelId } }),
            scene.Actors[1], scene.Actors[2]), "a look that holds no character, which its reader refuses");
        WriteRefused(scene with { Origin = new SceneOrigin(Vector3.Zero, 3.2f) }, "an origin yaw past pi");
        WriteRefused(scene with { Props = [scene.Props[0] with { Prop = scene.Props[0].Prop with { Model = new PropModel(0, 1, 1) } }] }, "a prop of no model");
        WriteRefused(scene with { Lights = [scene.Lights[0] with { Light = scene.Lights[0].Light with { Anchor = CameraAnchor.Target } }] }, "a light with an anchor");
        WriteRefused(scene with { Cameras = [scene.Cameras[0] with { Camera = GameRecord with { Orbit = new CameraOrbitLink(true, GameName) } }, scene.Cameras[1]] },
            "a camera orbit by name, which would keep a game name");
        WriteRefused(scene with { Cameras = [scene.Cameras[0] with { Orbit = Guid.NewGuid() }, scene.Cameras[1]] }, "an orbit naming no actor");
        WriteRefused(scene with { Cameras = [scene.Cameras[0] with { Current = true }, scene.Cameras[1]] }, "two current cameras");
        WriteRefused(scene with { Environment = new EnvironmentRecord(new EnvironmentTime(1440, 1), null, [], false) }, "an environment minute past the day");
        WriteRefused(scene with { Image = Convert.ToBase64String(new byte[] { 1, 2, 3 }) }, "a picture that isn't one");
        WriteRefused(scene with { Props = [.. Enumerable.Range(0, PropSpawns.MaxProps + 1).Select(_ => scene.Props[0] with { Id = Guid.NewGuid() })], Folders = [] },
            "more than 50 props");
        WriteRefused(scene with { Lights = [.. Enumerable.Range(0, SceneRecords.MaxLights + 1).Select(_ => scene.Lights[0] with { Id = Guid.NewGuid() })], Folders = [] },
            "more lights than a scene holds");
        WriteRefused(scene with { Cameras = [.. Enumerable.Range(0, SceneRecords.MaxCameras + 1).Select(_ => scene.Cameras[0] with { Id = Guid.NewGuid() })], Folders = [] },
            "more cameras than a scene holds");
        Assertions.Check(SceneRecords.Write(scene with { Folders = [], Cameras = [], Props = [], Lights = [], Environment = null, Image = null, Actors = [] }, out _) is { } empty &&
                         SceneRecords.Read(empty).Scene is { Actors.Count: 0 }, "write: an empty scene (no You at all) is written and read");
    }

    static void FrameMaths()
    {
        var now = new SceneOrigin(new Vector3(-40, 12, 5.5f), -2.1f);
        var into = ScenePlacement.Into(SavedAt);
        var here = ScenePlacement.OutOf(now);
        var turn = ScenePlacement.Turn(now.Yaw - SavedAt.Yaw);
        var spot = new Vector3(102, -3.25f, 80);
        var expected = now.Position + Vector3.Transform(spot - SavedAt.Position, turn);
        Assertions.Check(Near(here.Point(into.Point(spot)), expected), "frame: a spot saved at one place and yaw lands at the same offset turned by the new yaw");
        var east = ScenePlacement.Into(new SceneOrigin(new Vector3(5, 0, 5), MathF.PI / 2));
        Assertions.Check(Near(east.Point(new Vector3(6, 0.5f, 5)), new Vector3(0, 0.5f, 1)), "frame: facing +X, a spot a metre east is a metre in front (+Z), its height kept");
        Assertions.Check(Near(ScenePlacement.ToLocal(new Vector3(1, 0.5f, 0), MathF.PI / 2), new Vector3(0, 0.5f, 1)) &&
                         Near(ScenePlacement.ToWorld(ScenePlacement.ToLocal(spot, 0.75f), 0.75f), spot),
            "frame: Instant Edit's ToLocal (facing +X, east is in front) and ToWorld undo each other");
        var other = new Vector3(98, -2, 75);
        Assertions.Check(MathF.Abs(Vector3.Distance(here.Point(into.Point(spot)), here.Point(into.Point(other))) - Vector3.Distance(spot, other)) < Tolerance,
            "frame: distances between parts are kept");
        Assertions.Check(SameAngle(here.Facing(into.Facing(2.9f)), 2.9f + now.Yaw - SavedAt.Yaw) && MathF.Abs(into.Facing(-3.1f)) <= MathF.PI,
            "frame: a yaw turns by the difference of the yaws, wrapped to -pi to pi");
        var facing = Vector3.Transform(Vector3.UnitZ, ScenePlacement.Turn(here.Facing(into.Facing(0.4f))));
        Assertions.Check(Near(facing, Vector3.Transform(Vector3.Transform(Vector3.UnitZ, ScenePlacement.Turn(0.4f)), turn)), "frame: an actor's facing turns as its spot does");
        var v = new Vector3(0.3f, -0.5f, 1);
        var rotated = here.Rotation(into.Rotation(Pitched));
        Assertions.Check(Near(Vector3.Transform(v, rotated), Vector3.Transform(Vector3.Transform(v, Pitched), turn)),
            "frame: a pitched rotation is turned about world Y before it (pre-multiplied), not after");
        var whereSaved = ScenePlacement.OutOf(SavedAt);
        Assertions.Check(Near(whereSaved.Point(into.Point(spot)), spot) && Near(whereSaved.Rotation(into.Rotation(Pitched)), Pitched) && SameAngle(whereSaved.Facing(into.Facing(1)), 1),
            "where saved: placed by the scene's own origin, the world's values come back");
        var transform = new ActorTransform(spot, Pitched, new Vector3(1, 2, 3));
        var placed = here.Transform(into.Transform(transform));
        Assertions.Check(Near(placed.Position, expected) && Near(placed.Rotation, Quaternion.Normalize(turn * Pitched)) && placed.Scale == transform.Scale,
            "frame: a transform's place and turn move, its scale stays");
        var model = here.Model(into.Model(new ModelPose(transform, transform with { Position = other })));
        Assertions.Check(Near(model.Original.Position, expected) && Near(model.Value.Position, here.Point(into.Point(other))), "frame: a model transform's original and value both move");
        var prop = here.Prop(into.Prop(new PropRecord("Sword", new PropModel(1, 1, 1), 0, 0, transform)));
        var light = here.Light(into.Light(new LightRecord("Key", LightDefaults.For((uint)LightShapeId.SpotLight)!.Value with { Position = spot, Rotation = Pitched })));
        Assertions.Check(Near(prop.Transform.Position, expected) && Near(light.Values.Position, expected) && Near(light.Values.Rotation, Quaternion.Normalize(turn * Pitched)),
            "frame: a prop and a light move and turn with the scene");
        var free = FreeRecord(spot, 0.3f);
        var flown = here.Camera(into.Camera(free));
        Assertions.Check(Near(flown.Free!.Value.Pose.Position, expected) &&
                         Near(FreeCameraMotion.Level(flown.Free.Value.Pose), Vector3.Transform(FreeCameraMotion.Level(free.Free!.Value.Pose), turn)) &&
                         Bits(flown.Free.Value.Pose.Pitch, -0.3f),
            "frame: a free camera's position moves and its yaw turns the way it looks, its pitch kept");
        var game = GameRecord with { Setup = GameRecord.Setup with { Fixed = spot } };
        var fixedAt = here.Camera(into.Camera(game));
        Assertions.Check(Near(fixedAt.Setup.Fixed!.Value, expected) && fixedAt.View == game.View && fixedAt.Setup.Offset == game.Setup.Offset && fixedAt.Free == null,
            "frame: a game camera's fixed position moves; the file's angle stays the world's (a load turns it) and its offset the camera's own");
        Assertions.Check(ScenePlacement.Grounded(new Vector3(1, 2, 3), new Vector3(0.1f, 0.25f, 0.3f)) == new Vector3(1, 1.75f, 3), "frame: grounded takes off the draw offset's height only");
        var scene = Scene();
        Assertions.Check(ScenePlacement.WhereSavedAllowed(scene, 132) && !ScenePlacement.WhereSavedAllowed(scene, 133) && !ScenePlacement.WhereSavedAllowed(scene with { Territory = 0 }, 0),
            "where saved: offered only in the territory the scene was saved in");
        // Through a file: saved in the frame, written, read, placed by another origin.
        var saved = scene with { Actors = [scene.Actors[0], scene.Actors[1] with { Spot = into.Point(spot), Yaw = into.Facing(0.4f) }, scene.Actors[2]] };
        var back = SceneRecords.Read(Bytes(saved)).Scene!.Actors[1];
        Assertions.Check(Near(here.Point(back.Spot), expected) && SameAngle(here.Facing(back.Yaw), 0.4f + now.Yaw - SavedAt.Yaw),
            "frame: a spot and yaw saved in the frame, through a file, land where the maths says");
    }

    static void NameRules()
    {
        Assertions.Check(SceneNames.Saved(null, GameName, 4) == "Actor 4" && SceneNames.Saved("   ", GameName, 4) == "Actor 4" && SceneNames.Fallback(7) == "Actor 7",
            "names: no rename is \"Actor N\"");
        Assertions.Check(SceneNames.Saved("  Hero ", GameName, 1) == "Hero", "names: a rename is kept, trimmed");
        Assertions.Check(SceneNames.Saved(" wol LIGHT ", GameName, 2) == "Actor 2", "names: a rename that is the game's name again, case ignored, counts as none");
        Assertions.Check(SceneNames.Saved(new string('x', 70), null, 1) == new string('x', ActorNames.MaxLength), "names: a rename is cut to the rename's 64 characters");
        Assertions.Check(SceneNames.ForIndex(null, GameName, 201) == "Actor 1" && SceneNames.ForIndex(null, GameName, 203) == "Actor 3" &&
            SceneNames.ForIndex(GameName, GameName, 202) == "Actor 2" && SceneNames.ForIndex("Hero", GameName, 205) == "Hero" &&
            SceneNames.ForIndex(null, GameName, 12) == "Actor 12", "names: outside a scene an actor is numbered by its GPose index (201 is Actor 1), never its game name");
        Assertions.Check(SceneNames.Look(Look(), "Actor 1").Nickname == "Actor 1", "names: the look's nickname becomes the saved name");
        Assertions.Check(SceneRecords.McdfReference(@"C:\Users\Someone\Desktop\char.mcdf", 5) == new SceneMcdf("char.mcdf", 5), "names: an MCDF is kept by its file name, never its folder");
        var renamed = Scene();
        renamed = renamed with { Actors = [renamed.Actors[0] with { Name = "  Spaced  " }, renamed.Actors[1], renamed.Actors[2]] };
        var back = SceneRecords.Read(Bytes(renamed)).Scene;
        Assertions.Check(back?.Actors[0] is { Name: "Spaced", Look.Nickname: "Spaced" }, "names: a name is written trimmed, the look's nickname with it");
    }

    /// <summary>A chain of empty folders, each inside the one before.</summary>
    private static SceneFolder[] Nested(int levels)
    {
        var ids = Enumerable.Range(0, levels).Select(_ => Guid.NewGuid()).ToArray();
        return [.. ids.Select((id, i) => new SceneFolder(id, $"Level {i + 1}", i > 0 ? ids[i - 1] : null, false, i + 1 < levels ? [ids[i + 1]] : [], SceneGroup.Actors))];
    }

    private static string? FolderProblem(params SceneFolder[] folders) => SceneRecords.Problem(Scene() with { Folders = folders });

    static void Folders()
    {
        var a = new Guid("00000000-0000-0000-0000-0000000000f1");
        var b = new Guid("00000000-0000-0000-0000-0000000000f2");
        var c = new Guid("00000000-0000-0000-0000-0000000000f3");
        Assertions.Check(FolderProblem(new SceneFolder(a, "A", null, false, [b, You]), new SceneFolder(b, "B", a, false, [c, Spawn]), new SceneFolder(c, "C", b, true, [Light, GameCamera]))
                         == null, "folders: three levels deep, items of every kind, pass");
        Assertions.Check(FolderProblem() == null && FolderProblem(new SceneFolder(a, "Empty", null, false, [])) == null, "folders: none, or an empty one, pass");
        Assertions.Check(FolderProblem(new SceneFolder(a, "A", b, false, [])) != null, "folders: a parent that isn't a folder is refused");
        Assertions.Check(FolderProblem(new SceneFolder(a, "A", a, false, [a])) != null, "folders: a folder its own parent is refused");
        Assertions.Check(FolderProblem(new SceneFolder(a, "A", b, false, [b]), new SceneFolder(b, "B", a, false, [a])) is { } cycle && cycle.Contains("inside itself"),
            "folders: two folders each other's parent are refused as a cycle");
        Assertions.Check(FolderProblem(new SceneFolder(a, "A", c, false, [b]), new SceneFolder(b, "B", a, false, [c]), new SceneFolder(c, "C", b, false, [a])) is { } ring &&
                         ring.Contains("inside itself"), "folders: a ring of three is refused as a cycle");
        Assertions.Check(FolderProblem(new SceneFolder(a, "A", null, false, [Guid.NewGuid()])) != null, "folders: a child that isn't in the scene is refused");
        Assertions.Check(FolderProblem(new SceneFolder(a, "A", null, false, [Spawn]), new SceneFolder(b, "B", null, false, [Spawn])) != null,
            "folders: an item in two folders is refused");
        Assertions.Check(FolderProblem(new SceneFolder(a, "A", null, false, [Spawn, Spawn])) != null, "folders: an item listed twice in one folder is refused");
        Assertions.Check(FolderProblem(new SceneFolder(a, "A", null, false, []), new SceneFolder(b, "B", a, false, [])) != null,
            "folders: a folder missing from its parent's children is refused");
        Assertions.Check(FolderProblem(new SceneFolder(a, "A", null, false, [b]), new SceneFolder(b, "B", null, false, [])) != null,
            "folders: a folder listed under one whose child it says it isn't is refused");
        Assertions.Check(FolderProblem(new SceneFolder(a, " ", null, false, [])) != null && FolderProblem(new SceneFolder(a, new string('n', SceneRecords.MaxText + 1), null, false, [])) != null,
            "folders: no name, or one too long, is refused");
        Assertions.Check(FolderProblem(new SceneFolder(Spawn, "A", null, false, [])) != null && FolderProblem(new SceneFolder(Guid.Empty, "A", null, false, [])) != null,
            "folders: an id that is an actor's, or empty, is refused");
        Assertions.Check(FolderProblem(Nested(SceneRecords.MaxFolderDepth)) == null && FolderProblem(Nested(SceneRecords.MaxFolderDepth + 1)) is { } deep && deep.Contains("levels deep"),
            "folders: as many levels as allowed pass, one more is refused");
        var chain = Tampered(root => root["Folders"] = new JsonArray([.. Nested(20_000).Select(folder => (JsonNode)new JsonObject
        {
            ["Id"] = folder.Id.ToString("D"), ["Name"] = folder.Name, ["Parent"] = folder.Parent?.ToString("D"), ["Hidden"] = false,
            ["Children"] = new JsonArray([.. folder.Children.Select(child => (JsonNode)child.ToString("D"))]),
        })]));
        Refused(chain, "folders 20,000 levels deep");
        Refused(Tampered(root => root["Folders"]![1]!["Parent"] = null), "a folder whose parent lists it, but which says it has none");
        Refused(Tampered(root => root["Folders"]![0]!["Children"] = JsonNode.Parse("[null]")), "a folder child that is null");

        // U2: a folder keeps its group; older files have none, and this version's reader takes them as they are.
        var grouped = Scene() with { Folders = [new SceneFolder(a, "Lamps", null, false, [Light], SceneGroup.Lights), new SceneFolder(b, "Empty", null, true, [], SceneGroup.Props)] };
        Assertions.Check(SceneRecords.Read(Bytes(grouped)).Scene is { } kept && kept.Folders[0].Kind == SceneGroup.Lights && kept.Folders[1].Kind == SceneGroup.Props,
            "folders: each folder's group is written and read back");
        Assertions.Check(JsonNode.Parse(Bytes(Scene()))!["Folders"]![0]!["Kind"] == null && SceneRecords.Read(Bytes(Scene())).Scene!.Folders.All(folder => folder.Kind == null),
            "folders: a folder without a group is written with none and read back so");
        var older = SceneRecords.Read(Tampered(root => root["Folders"]![0]!.AsObject().Remove("Kind")));
        Assertions.Check(older.Scene is { } read && read.Folders.Count == 2 && read.Folders[0].Kind == null && older.LeftOut.Count == 0,
            "folders: an older file's folders, with no Kind key, read whole");
        Assertions.Check(SceneRecords.Read(Tampered(root => root["Folders"]![0]!["Kind"] = "Hats")).Scene?.Folders[0].Kind == null &&
                         SceneRecords.Read(Tampered(root => root["Folders"]![0]!["Kind"] = "2")).Scene?.Folders[0].Kind == null &&
                         SceneRecords.Read(Tampered(root => root["Folders"]![0]!["Kind"] = 2)).Scene?.Folders[0].Kind == null,
            "folders: a group this version doesn't know, or a number, counts as none (the load works it out from the children)");
        Assertions.Check(FolderProblem(new SceneFolder(a, "A", null, false, [Spawn, Light, GameCamera], SceneGroup.Actors)) == null,
            "folders: a folder holding another group's parts still reads and writes: the load splits it");
    }

    static void PropRecordAlone()
    {
        var record = new PropRecord("  Lantern ", new PropModel(9001, 2, 65535), 255, 1, new ActorTransform(new Vector3(Third, -0f, 1e-30f), new Quaternion(0, 0, 0.6f, 0.8f), new Vector3(0.5f)));
        var back = PropRecords.Read(JsonNode.Parse(PropRecords.Write(record).ToJsonString()), out var problem);
        Assertions.Check(back is { } read && read.Label == "Lantern" && read.Model == record.Model && read.Stain0 == 255 && read.Stain1 == 1 && Bits(read.Transform, record.Transform) && !read.Hidden,
            $"prop record: every field to the bit, negative zero and the largest ids included; the label trimmed ({problem})");
        Assertions.Check(PropRecords.Read(JsonNode.Parse("{\"Version\":2}"), out var newer) == null && newer!.Contains("newer"), "prop record: a newer version is refused");
        Assertions.Check(PropRecords.Read(JsonNode.Parse(PropRecords.Write(record).ToJsonString().Replace("[9001,2,65535]", "[9001,2,65536]")), out _) == null,
            "prop record: an id past 65535 is refused");
        Assertions.Check(PropRecords.Problem(record with { Transform = record.Transform with { Rotation = default } }) != null && PropRecords.Problem(record with { Label = "" }) != null &&
                         PropRecords.Problem(record with { Label = new string('l', PropRecords.MaxLabel + 1) }) != null, "prop record: no turn, no label or a label too long is refused");
    }
}
