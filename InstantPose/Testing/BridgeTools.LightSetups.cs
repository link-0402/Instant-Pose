using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The lighting setups tool (lighting-setups-map L2 and L4), through <see cref="LightSetupActions"/> as the Scene window's folder panel uses it:
/// list (read-only) the built-in setups and yours; get (read-only) the Lights folders with their centres and lights, and Darken surroundings;
/// place a setup (by name from either list, or a record given whole) at the subject; set_centre, size, turn, strength, turn_to_camera and
/// move_to_actor on a Lights folder; save a folder as your setup, rename and delete yours, each only in the store's unsaved copy
/// (release_settings drops it, so a test never writes <c>LightSetups.json</c>); darken reads or sets the slider (<see cref="DarkenSurroundings"/>), a set refused while another GPose Together member has control of the scene.
/// </summary>
internal sealed partial class BridgeTools
{
    private LightSetupActions? lightSetupGlue;

    /// <summary>The lighting setups' game side, as the panel will use it.</summary>
    private LightSetupActions LightSetupGlue => lightSetupGlue ??= new LightSetupActions(session, roster);

    /// <summary>Runs on the bridge's worker thread: a change waits two frames, so the reply shows what the game holds then.</summary>
    private JsonNode LightSetupTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "list";
        switch (action)
        {
            case "list":
            {
                var category = String(arguments, "category");
                var search = String(arguments, "search");
                return OnFramework(() => LightSetupsNode(null, category, search));
            }
            case "get":
                return OnFramework(() => LightGroupsNode(arguments, null));
            case "place":
            {
                var (folder, message) = OnFramework(() =>
                {
                    var setup = SetupArgument(arguments);
                    var (made, problem, note) = LightSetupGlue.Place(setup, Int(arguments, "index"));
                    if (made is not { } id)
                        throw new ArgumentException(problem);
                    return (id, $"Placed the lighting setup {setup.Name} as folder {id}." + (note != null ? $" Note: {note}" : string.Empty));
                });
                return LightGroupChange(arguments, message, folder);
            }
            case "set_centre":
            {
                var (folder, message) = OnFramework(() =>
                {
                    var id = FolderArgument(arguments);
                    var (problem, note) = LightSetupGlue.SetCentre(id, Int(arguments, "index"));
                    Refuse(problem);
                    return (id, "Centre set." + (note != null ? $" Note: {note}" : string.Empty));
                });
                return LightGroupChange(arguments, message, folder);
            }
            case "size" or "turn" or "strength":
            {
                var value = Float(arguments, "value");
                var (folder, message) = OnFramework(() =>
                {
                    var id = FolderArgument(arguments);
                    Refuse(session.LightGroups.Held(id));
                    Refuse(action switch
                    {
                        "size" => session.LightGroups.SetSize(id, value),
                        "turn" => session.LightGroups.SetTurn(id, value),
                        _ => session.LightGroups.SetStrength(id, value),
                    });
                    return (id, $"{action} set to {value} (held to its range).");
                });
                return LightGroupChange(arguments, message, folder);
            }
            case "turn_to_camera":
            {
                var (folder, message) = OnFramework(() =>
                {
                    var id = FolderArgument(arguments);
                    Refuse(session.LightGroups.Held(id));
                    var (problem, note) = LightSetupGlue.TurnToCamera(id);
                    Refuse(problem);
                    return (id, "Turned to the camera." + (note != null ? $" Note: {note}" : string.Empty));
                });
                return LightGroupChange(arguments, message, folder);
            }
            case "move_to_actor":
            {
                var (folder, message) = OnFramework(() =>
                {
                    var id = FolderArgument(arguments);
                    Refuse(session.LightGroups.Held(id));
                    Refuse(LightSetupGlue.MoveToActor(id, Int(arguments, "index")));
                    return (id, "Moved to the actor's head.");
                });
                return LightGroupChange(arguments, message, folder);
            }
            case "save":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("save: give the setup's name.");
                return OnFramework(() =>
                {
                    var (setup, why) = LightSetupGlue.Save(FolderArgument(arguments), name, String(arguments, "description") ?? string.Empty, persist: false);
                    if (setup == null)
                        throw new ArgumentException(why);
                    var node = LightSetupsNode($"Saved the folder as the lighting setup {setup.Name} (not to the file).");
                    node["setup"] = LightSetupRecords.Write(setup);
                    return node;
                });
            }
            case "rename":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("rename: give the setup's name.");
                var to = String(arguments, "new_name") ?? throw new ArgumentException("rename: give new_name.");
                return OnFramework(() => session.LightSetups.Rename(name, to, persist: false) is { } why
                    ? throw new ArgumentException(why)
                    : LightSetupsNode($"Renamed the lighting setup {name} to {to.Trim()} (not in the file)."));
            }
            case "delete":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("delete: give the setup's name.");
                return OnFramework(() => session.LightSetups.Delete(name, persist: false) is { } why
                    ? throw new ArgumentException(why)
                    : LightSetupsNode($"Deleted the lighting setup {name} (not from the file)."));
            }
            case "darken":
            {
                var set = arguments["value"] != null;
                var value = set ? Float(arguments, "value") : 0;
                var message = OnFramework(() =>
                {
                    if (!set)
                        return null;
                    // It sets the environment's sections, which the lobby shares.
                    SceneRefused();
                    Refuse(session.Darken.Set(value));
                    return $"Darken surroundings set to {session.Darken.Percent} % (held to 0 to 100).";
                });
                if (set)
                    framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => new JsonObject { ["message"] = message, ["darken"] = DarkenNode() });
            }
            default:
                throw new ArgumentException(
                    $"Unknown action '{action}': list, get, place, set_centre, size, turn, strength, turn_to_camera, move_to_actor, save, rename, delete or darken.");
        }
    }

    /// <summary>
    /// Darken surroundings: the slider, the sections it switched on (switchedOn: the Lighting section among them), the Lighting section's
    /// switch and which of its three sections are on, the base it scales and the colours now where every section is on (sun, moon, ambient,
    /// fog, cloud, cloud shadow), and indoors the house's brightness base and the value it set (null outdoors). Framework thread.
    /// </summary>
    private JsonObject DarkenNode()
    {
        var darken = session.Darken;
        var on = session.WorldSections.On & DarkenSurroundings.Sections;
        var values = session.WorldSections.Values;
        return new JsonObject
        {
            ["percent"] = Round(darken.Percent),
            ["switchedOn"] = darken.SwitchedOn,
            ["switched"] = PartsNode(darken.Switched),
            ["lightingOn"] = (on & WorldParts.Lighting) != 0,
            ["sectionsOn"] = PartsNode(on),
            ["base"] = darken.Base is { } found ? new JsonArray([.. found.Select(colour => (JsonNode)Vector(colour))]) : null,
            ["now"] = on == DarkenSurroundings.Sections
                ? new JsonArray(Vector(values.Lighting.SunLightColor), Vector(values.Lighting.MoonLightColor), Vector(values.Lighting.Ambient),
                    Vector(new System.Numerics.Vector3(values.Fog.Color.X, values.Fog.Color.Y, values.Fog.Color.Z)), Vector(values.Clouds.CloudColor), Vector(values.Clouds.Color2))
                : null,
            ["brightnessBase"] = darken.BrightnessBase is { } brightnessBase ? Finite(brightnessBase) : null,
            ["brightnessWritten"] = darken.BrightnessWritten is { } brightnessWritten ? Finite(brightnessWritten) : null,
        };
    }

    /// <summary>place's setup: a record given whole (setup), else name from the built-in list (built_in true) or yours. Framework thread.</summary>
    private LightSetupRecord SetupArgument(JsonObject arguments)
    {
        if (arguments["setup"] is { } given)
            return LightSetupRecords.Read(given, out var why) ?? throw new ArgumentException(why);
        var name = String(arguments, "name") ?? throw new ArgumentException("place: give name (with built_in for the built-in list) or setup.");
        return LightSetupGlue.Find(name, Bool(arguments, "built_in")) ?? throw new ArgumentException(LightSetupStore.NoSetup);
    }

    /// <summary>folder: a folder's id, or the name of a Lights folder (the first, case ignored). Framework thread.</summary>
    private Guid FolderArgument(JsonObject arguments)
    {
        var text = String(arguments, "folder") ?? throw new ArgumentException("Give folder: a Lights folder's id or name, as get gives it.");
        if (Guid.TryParse(text, out var id))
            return id;
        return session.Tree.Folders.FirstOrDefault(folder => folder.Kind == SceneGroup.Lights && string.Equals(folder.Name, text.Trim(), StringComparison.OrdinalIgnoreCase))?.Id
               ?? throw new ArgumentException($"There is no Lights folder named {text}.");
    }

    /// <summary>
    /// The built-in setups and yours (the test's unsaved copy or the file's), only those listed with <paramref name="category"/> and
    /// <paramref name="search"/> when given (<see cref="LightSetupList.Listed"/>), each with its file's problem, and the subject a place would use
    /// now. Framework thread.
    /// </summary>
    private JsonObject LightSetupsNode(string? message, string? category = null, string? search = null)
    {
        var store = session.LightSetups;
        var (subject, why) = LightSetupGlue.Subject(null);
        return new JsonObject
        {
            ["message"] = message,
            ["file"] = LightSetupStore.FileName,
            ["unsaved"] = store.Unsaved,
            ["problem"] = store.Problem,
            ["builtInProblem"] = session.BuiltInLightSetups.Problem,
            ["subject"] = subject is { } actor ? new JsonObject { ["index"] = actor.ObjectIndex, ["address"] = Hex(actor.Address) } : null,
            ["subjectProblem"] = why,
            ["builtIn"] = new JsonArray([.. session.BuiltInLightSetups.Setups.Where(setup => LightSetupList.Listed(setup, category, search)).Select(setup => SetupNode(setup, false))]),
            ["yours"] = new JsonArray([.. store.Setups.Where(setup => LightSetupList.Listed(setup, category, search, yours: true)).Select(setup => SetupNode(setup, true))]),
        };
    }

    /// <summary>
    /// A setup's JSON (its Category null for none) with listedUnder: the heading the list shows it under (<see cref="LightSetupList.Heading"/>:
    /// a built-in one's category, Other for none; Yours for one of yours).
    /// </summary>
    private static JsonNode SetupNode(LightSetupRecord setup, bool yours)
    {
        var node = LightSetupRecords.Write(setup);
        node["listedUnder"] = LightSetupList.Heading(setup, yours);
        return node;
    }

    /// <summary>A change ran on the framework thread: waits two frames, then replies with the folder changed.</summary>
    private JsonObject LightGroupChange(JsonObject arguments, string message, Guid folder)
    {
        framework.DelayTicks(2).GetAwaiter().GetResult();
        return OnFramework(() => LightGroupsNode(arguments, message, folder));
    }

    /// <summary>
    /// get: gposing, the camera (position, and its level right: where +X of a setup should land) and every Lights folder (or only
    /// <paramref name="only"/>, or folder's) with its centre and the lights it holds. Framework thread.
    /// </summary>
    private JsonObject LightGroupsNode(JsonObject arguments, string? message, Guid? only = null)
    {
        var wanted = only ?? (String(arguments, "folder") != null ? FolderArgument(arguments) : null);
        var pose = session.LightGame.CameraPose;
        return new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["camera"] = pose is { } camera && FreeCameraMotion.Finite(camera)
                ? new JsonObject { ["position"] = Vector(camera.Position), ["right"] = Vector(FreeCameraMotion.Right(camera)), ["yawDegrees"] = Round(camera.Yaw * 180 / MathF.PI) }
                : null,
            ["folders"] = new JsonArray([.. session.Tree.Folders.Where(folder => folder.Kind == SceneGroup.Lights && (wanted == null || folder.Id == wanted))
                .Select(folder => (JsonNode)LightGroupNode(folder))]),
            ["darken"] = DarkenNode(),
        };
    }

    private JsonObject LightGroupNode(SceneTreeFolder folder)
    {
        var group = session.LightGroups.Find(folder.Id);
        var node = new JsonObject
        {
            ["folder"] = folder.Id.ToString(),
            ["name"] = folder.Name,
            ["hidden"] = folder.Hidden,
            ["centre"] = group == null ? null : new JsonObject
            {
                ["position"] = Vector(group.Centre),
                ["yawDegrees"] = Round(group.Yaw * 180 / MathF.PI),
                ["frontDegrees"] = Round(CameraMaths.Wrap(group.Front) * 180 / MathF.PI),
                ["size"] = Round(group.Size),
                ["turn"] = Round(group.Turn),
                ["strength"] = Round(group.Strength),
                ["subject"] = group.Subject is { } actor
                    ? new JsonObject { ["index"] = actor.ObjectIndex, ["address"] = Hex(actor.Address), ["tracked"] = session.Tracker.Resolve(actor) != 0 }
                    : null,
                ["headNow"] = group.Subject is { } subject && session.Bones?.Bone(subject, LightSetupActions.HeadBone) is { } head ? Vector(head.Position) : null,
            },
        };
        var lights = new JsonArray();
        foreach (var id in session.LightGroups.Lights(folder.Id))
        {
            if (session.Lights.Find(id) is not { } view || session.Lights.Read(id) is not { } read)
                continue;
            var values = read.Values;
            var light = new JsonObject
            {
                ["id"] = id,
                ["label"] = view.Label,
                ["hidden"] = view.Hidden,
                ["gobo"] = view.Gobo,
                ["shape"] = ShapeName(values.LightShape),
                ["position"] = Vector(values.Position),
                ["rotationDegrees"] = Vector(BoneOffset.ToEuler(values.Rotation)),
                ["range"] = Finite(values.Range),
                ["intensity"] = Finite(values.Intensity),
            };
            if (group != null)
            {
                // Where the light stands in the group's frame (Size 1, the front as it stands): +X the shot's right, +Y up, +Z towards the camera.
                var local = LightSetupMath.Capture(values, group.Centre, group.Front, group.Size);
                light["local"] = Vector(local.Position);
                light["localRotationDegrees"] = Vector(BoneOffset.ToEuler(local.Rotation));
            }
            lights.Add(light);
        }
        node["lights"] = lights;
        return node;
    }
}
