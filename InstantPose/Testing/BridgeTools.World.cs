using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The world tool (P6.1 to P6.4b): the environment's time, weather, sections, housing and festivals as the game holds them, the time and weather
/// locks, the section switches, the water freeze, the house's edits and the festivals, the world plan the hooks follow, the baseline (touched
/// parts and their values as found), each world hook and signature scan with where it lands (p6-map open check 1); time and weather set, lock
/// and release through <see cref="WorldLocks"/>, the sections switched, set and released through <see cref="WorldSectionEdits"/>, the water and
/// the house through <see cref="WorldWaterHousing"/> and the festivals through <see cref="WorldFestivalEdits"/>, as the World editor does; a
/// compact reply for long runs (the default of section, water, housing and festival); probe
/// turns the state copy, update and water hooks on for some frames with nothing changed and reports their calls; restore_check reads, runs the
/// exit path GPose end runs, and reads again. env_record (read only) and env_apply (P6.7) give and apply the environment record
/// (<see cref="EnvironmentRecords"/>) through the same classes as the World editor's Copy and Paste environment. preset_list (read only),
/// preset_save, preset_apply, preset_rename and preset_delete work on the environment presets (<see cref="EnvironmentPresetStore"/>, each with
/// its fog when it has one) through <see cref="EnvironmentPresetActions"/> as the World editor does; changes go only to the store's unsaved
/// copy, which release_settings drops. The fog itself is set and read under instantpose_effects (fog), refused the same way.
/// void_get (read only), void_on and void_off read and switch the void (<see cref="WorldVoid"/>) as the World editor's checkbox does.
/// stage_get (read only), stage_on, stage_off, stage_floor, stage_move, stage_sky, stage_timeline and stage_set read, show, remove, switch the
/// floor of, move, switch the duty sky of, play or stop an animated state of, and set the radius and ground of the stage (<see cref="WorldStage"/>)
/// as the World editor's Stage section does, short unless compact is false; stage_on with territory shows a duty's stage (its curated file, else
/// generated). stage_layout (read only) reads a duty's generated stage in summary (<see cref="StageGenerator"/>). stage_layers reads a duty's
/// generated stage's layers, turns one on or off (layer, by index or name, and on) or puts the defaults back (reset), as the Stage section's
/// Layers do, kept for the duty in the settings unsaved (release_settings puts them back). While another GPose Together member has control of
/// the scene (<see cref="PoseSession.SceneHeldBy"/>), every change the lobby shares (time, weather, sections, water, release_all, the void, the
/// stage's show, removal, move, duty sky, radius and layers, env_apply, preset_apply) is refused with the same words the World editor shows;
/// the house, the festivals and the stage's floor, ground, duty weather and animated states aren't shared and go on.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: the report-only scans run here the first time, then the reads hop to the framework thread.</summary>
    private JsonNode WorldTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        var scans = session.WorldHooks.Scans;
        switch (action)
        {
            case "get":
                return OnFramework(() => WorldReply(arguments, scans, null, false));
            case "probe":
                return WorldProbe(arguments, scans);
            case "time":
                return OnFramework(() => WorldReply(arguments, scans, TimeAction(arguments), false));
            case "weather":
                return OnFramework(() => WorldReply(arguments, scans, WeatherAction(arguments), false));
            case "section":
                return OnFramework(() => WorldReply(arguments, scans, SectionAction(arguments), true));
            case "water":
                return OnFramework(() => WorldReply(arguments, scans, WaterAction(arguments), true));
            case "housing":
                return OnFramework(() => WorldReply(arguments, scans, HousingAction(arguments), true));
            case "festival":
                return OnFramework(() =>
                {
                    var node = WorldReply(arguments, scans, FestivalAction(arguments), true);
                    // The list only for list: it holds over a hundred festivals.
                    if (String(arguments, "op") == "list")
                        node["festivalList"] = new JsonArray([.. session.FestivalSheet.Search(String(arguments, "search") ?? string.Empty).Select(entry => (JsonNode)new JsonObject
                        {
                            ["id"] = entry.Id,
                            ["name"] = entry.Name,
                            ["phases"] = entry.Phases.Length == 0 ? null : new JsonArray([.. entry.Phases.Select(phase => (JsonNode)new JsonObject { ["id"] = phase.Id, ["name"] = phase.Name })]),
                            ["area"] = entry.Area is { } area ? new JsonObject { ["territory"] = area.Territory, ["reason"] = area.Reason } : null,
                        })]);
                    return (JsonNode)node;
                });
            case "release_all":
                return OnFramework(() =>
                {
                    SceneRefused();
                    var result = session.WorldLocks.ReleaseAll("instantpose_world release_all");
                    var shown = session.WorldVoid.Restore("instantpose_world release_all");
                    return WorldReply(arguments, scans, $"Released all world: put back {result.Written}, let go {result.LetGo}, left {result.Dropped}; "
                        + $"the void showed {shown.Shown} instances and raised {shown.Raised} plates.", false);
                });
            case "void_get":
            case "void_on":
            case "void_off":
            {
                // The four scans run (or are waited for) here the first time, off the framework thread.
                var voidScans = session.VoidGame.Scans;
                return OnFramework(() =>
                {
                    var scenery = session.WorldVoid;
                    if (action != "void_get")
                        SceneRefused();
                    string message;
                    if (action == "void_on")
                    {
                        Refuse(scenery.Enable());
                        message = "The zone is hidden.";
                    }
                    else if (action == "void_off")
                    {
                        var done = scenery.Restore("instantpose_world void_off");
                        message = done == default ? "The void wasn't on." : $"Showed {done.Shown} instances and {done.Characters} characters again, gave {done.Layers} layers "
                            + $"their re-apply back, raised {done.Raised} plates and grass cells, forgot {done.Dropped} unwritten.";
                    }
                    else
                        message = scenery.On ? "The zone is hidden." : "The void is off.";
                    return (JsonNode)VoidNode(message, voidScans);
                });
            }
            case "stage_get":
            case "stage_on":
            case "stage_off":
            case "stage_floor":
            case "stage_move":
            case "stage_sky":
            case "stage_timeline":
            case "stage_set":
            {
                // The six scans and the sky's two run (or are waited for) here the first time, off the framework thread.
                var stageScans = session.StageGame.Scans;
                var skyScans = session.StageEnvGame.Scans;
                var stageId = String(arguments, "stage");
                var territory = Int(arguments, "territory");
                if (territory is < 1)
                    throw new ArgumentException($"stage_on: {territory} isn't a zone id (a TerritoryType row).");
                // Short by default (a generated stage holds thousands of pieces): compact false adds every piece.
                var full = arguments["compact"] is JsonValue compactValue && compactValue.TryGetValue<bool>(out var compactFlag) && !compactFlag;
                bool? ice = arguments["ice"] is JsonValue iceValue && iceValue.TryGetValue<bool>(out var iceFlag) ? iceFlag : null;
                if (action == "stage_floor" && ice == null)
                    throw new ArgumentException("stage_floor: give ice, true for the ice floor or false for the dark floor.");
                bool? skyOn = arguments["on"] is JsonValue onValue && onValue.TryGetValue<bool>(out var onFlag) ? onFlag : null;
                var skyWeather = Int(arguments, "weather");
                if (action == "stage_sky" && skyOn == null && skyWeather == null)
                    throw new ArgumentException("stage_sky: give on (true or false) and/or weather (a weather id the duty's file has, 1-255).");
                if (skyWeather is < 1 or > byte.MaxValue)
                    throw new ArgumentException($"stage_sky: {skyWeather} isn't a weather id (1 to 255).");
                var timelineGroup = String(arguments, "group");
                var timelineSlot = Int(arguments, "slot");
                bool? play = arguments["play"] is JsonValue playValue && playValue.TryGetValue<bool>(out var playFlag) ? playFlag : null;
                if (action == "stage_timeline" && (timelineGroup == null || timelineSlot is not (>= 0 and < 16) || play == null))
                    throw new ArgumentException("stage_timeline: give group (a group's key), slot (0-15, one its timelines name) and play (true to play, false to stop).");
                float? radius = arguments["radius"] is JsonValue radiusValue && radiusValue.TryGetValue<double>(out var metres) ? (float)metres : null;
                bool? ground = arguments["ground"] is JsonValue groundValue && groundValue.TryGetValue<bool>(out var groundFlag) ? groundFlag : null;
                if (action == "stage_set" && radius == null && ground == null)
                    throw new ArgumentException($"stage_set: give radius (metres, {WorldStage.MinRadius}-{WorldStage.MaxRadius}) and/or ground (true or false).");
                return OnFramework(() =>
                {
                    var stage = session.Stage;
                    // What the lobby shares of the stage: its show, removal, place, duty sky and radius.
                    if (action is "stage_on" or "stage_off" or "stage_move" || action == "stage_sky" && skyOn != null || action == "stage_set" && radius != null)
                        SceneRefused();
                    string message;
                    switch (action)
                    {
                        case "stage_on":
                            Refuse(territory is { } zone ? stage.ShowTerritory((uint)zone) : stage.Show(stageId ?? stage.Selected));
                            message = $"Showing {stage.Scene?.Name} ({stage.Scene?.Id}) at offset {stage.Offset}.";
                            break;
                        case "stage_off":
                            var was = stage.On;
                            stage.Hide();
                            message = was ? "Removed the stage." : "No stage was shown.";
                            break;
                        case "stage_floor":
                            Refuse(stage.SetIceFloor(ice!.Value));
                            message = stage.On ? $"The {(ice.Value ? "ice" : "dark")} floor {(stage.FloorPending ? "waits for its group to load" : "was played")}."
                                : $"The {(ice.Value ? "ice" : "dark")} floor is picked for the next show.";
                            break;
                        case "stage_move":
                            Refuse(stage.On ? stage.Move() : "No stage is shown.");
                            message = $"Moved the stage to offset {stage.Offset}.";
                            break;
                        case "stage_sky":
                            if (skyOn is { } wanted)
                                Refuse(stage.SetDutySky(wanted));
                            if (skyWeather is { } weather)
                                Refuse(stage.SetSkyWeather((byte)weather));
                            message = $"The duty sky is {stage.Sky.State}{(stage.Sky.State == StageSkyState.Off ? string.Empty : $", weather {stage.Sky.Weather}")}.";
                            break;
                        case "stage_timeline":
                            var slot = (uint)timelineSlot!.Value;
                            Refuse(play!.Value ? stage.PlayTimeline(timelineGroup!, slot) : stage.StopTimeline(timelineGroup!, slot));
                            message = !play.Value ? $"Stopped {timelineGroup}'s slot {slot}."
                                : stage.PendingPlays.Contains((timelineGroup!, slot)) ? $"{timelineGroup}'s slot {slot} waits for its group." : $"Played {timelineGroup}'s slot {slot}.";
                            break;
                        case "stage_set":
                            if (radius is { } metresWanted)
                                Refuse(stage.SetRadius(metresWanted));
                            if (ground is { } groundWanted)
                                Refuse(stage.SetGround(groundWanted));
                            message = $"Radius {stage.Radius} m, ground {(stage.Ground ? "on" : "off")}.";
                            break;
                        default:
                            message = stage.On ? $"{stage.Scene!.Name} is shown." : "No stage is shown.";
                            break;
                    }
                    var node = StageNode(message, stageScans, full);
                    node["sky"] = StageSkyNode(skyScans);
                    return (JsonNode)node;
                });
            }
            case "stage_layout":
            {
                var asked = Int(arguments, "territory");
                if (asked is < 1)
                    throw new ArgumentException($"stage_layout: {asked} isn't a zone id (a TerritoryType row).");
                return OnFramework(() => (JsonNode)StageLayoutNode(asked is { } zone ? (uint)zone : session.WorldState.Territory));
            }
            case "stage_layers":
            {
                var stageScans = session.StageGame.Scans;
                var asked = Int(arguments, "territory");
                if (asked is < 1)
                    throw new ArgumentException($"stage_layers: {asked} isn't a zone id (a TerritoryType row).");
                // The layer by index or by name; with on, turned on or off; reset puts the builder's defaults back. Neither reads only.
                var layerNode = arguments["layer"] as JsonValue;
                int? layerIndex = layerNode != null && layerNode.TryGetValue<int>(out var index) ? index : null;
                var layerName = layerNode != null && layerNode.TryGetValue<string>(out var named) ? named : null;
                bool? layerOn = arguments["on"] is JsonValue onValue && onValue.TryGetValue<bool>(out var onFlag) ? onFlag : null;
                var reset = arguments["reset"] is JsonValue resetValue && resetValue.TryGetValue<bool>(out var resetFlag) && resetFlag;
                if (layerOn != null && layerIndex == null && layerName == null)
                    throw new ArgumentException("stage_layers: give layer (its index or name) with on.");
                if (layerOn == null && (layerIndex != null || layerName != null) && !reset)
                    throw new ArgumentException("stage_layers: give on (true or false) with layer.");
                return OnFramework(() =>
                {
                    var stage = session.Stage;
                    var zone = asked is { } given ? (uint)given : stage.Scene?.Territory ?? session.WorldState.Territory;
                    if (stage.Catalog.Scenes.Any(scene => scene.Territory == zone))
                        throw new ArgumentException($"stage_layers: zone {zone}: {WorldStage.HandMade}");
                    if (reset || layerOn != null)
                        SceneRefused();
                    string message;
                    if (reset)
                    {
                        Refuse(stage.ResetLayers(zone, persist: false));
                        message = $"Zone {zone}'s layers are back to their defaults.";
                    }
                    else if (layerOn is { } wanted)
                    {
                        var layers = stage.LayersOf(zone, out var why) ?? throw new ArgumentException(why);
                        string? unfound = null;
                        var at = layerIndex ?? WorldStage.FindLayer(layers, layerName!, out unfound);
                        if (at < 0)
                            throw new ArgumentException($"stage_layers: {unfound}");
                        Refuse(stage.SetLayer(zone, at, wanted, persist: false));
                        message = $"Turned zone {zone}'s layer {at} {(wanted ? "on" : "off")}.";
                    }
                    else
                        message = $"Zone {zone}'s layers.";
                    var node = StageNode(message, stageScans, false);
                    var shown = stage.LayersOf(zone, out var problem);
                    node["layersTerritory"] = zone;
                    node["layersProblem"] = problem;
                    node["layersSaved"] = stage.LayerChoices?.Kept(zone) is { } saved ? new JsonArray([.. saved.Select(layer => (JsonNode)layer)]) : null;
                    node["layers"] = shown == null ? null : new JsonArray([.. shown.Select((layer, at) => (JsonNode)new JsonObject
                    {
                        ["index"] = at,
                        ["file"] = layer.File,
                        ["name"] = layer.Name,
                        ["instances"] = layer.Instances,
                        ["pieces"] = layer.Pieces,
                        ["excluded"] = layer.Excluded,
                        ["duplicates"] = layer.Duplicates,
                        ["defaultOn"] = layer.DefaultOn,
                        ["on"] = layer.On,
                    })]);
                    return (JsonNode)node;
                });
            }
            case "restore_check":
                return OnFramework(() =>
                {
                    var before = WorldRestorable();
                    var result = session.RestoreWorld(WorldExit.GPoseEnded, "restore_check");
                    var after = WorldRestorable();
                    var node = WorldReply(arguments, scans, "Ran the world's exit path.", false);
                    node["restoreCheck"] = new JsonObject
                    {
                        ["written"] = PartsNode(result.Written),
                        ["letGo"] = PartsNode(result.LetGo),
                        ["dropped"] = PartsNode(result.Dropped),
                        ["before"] = before,
                        ["after"] = after,
                        ["changed"] = new JsonArray([.. before.Select(pair => pair.Key)
                            .Where(key => !JsonNode.DeepEquals(before[key], after[key])).Select(key => (JsonNode)key)]),
                    };
                    return (JsonNode)node;
                });
            case "env_record":
                return OnFramework(() =>
                {
                    var record = EnvironmentRecords.From(session.WorldLocks, session.WorldSections, session.WorldWaterHousing);
                    return EnvironmentRecords.Problem(record) is { } why
                        ? throw new ArgumentException($"The environment can't be recorded: {why}")
                        : new JsonObject { ["holdsAnything"] = record.HoldsAnything, ["record"] = EnvironmentRecords.Write(record) };
                });
            case "env_apply":
            {
                var record = arguments["record"] switch
                {
                    JsonObject json => EnvironmentRecords.Read(json, out var unread) ?? throw new ArgumentException(unread),
                    JsonValue value when value.TryGetValue<string>(out var text) => EnvironmentRecords.FromText(text, out var unparsed) ?? throw new ArgumentException(unparsed),
                    _ => throw new ArgumentException("env_apply: give record, the environment record as a JSON object or its text."),
                };
                return OnFramework(() =>
                {
                    if (!session.GPose.IsGPosing)
                        throw new ArgumentException(EnvironmentRecords.NotGPosing);
                    SceneRefused();
                    var applied = EnvironmentRecords.Apply(record, true, session.WorldLocks, session.WorldSections, session.WorldWaterHousing);
                    var node = WorldReply(arguments, scans, $"Applied {(applied.Applied == WorldParts.None ? "nothing" : applied.Applied.ToString())}"
                        + $"{(applied.Notes.Count > 0 ? $"; {applied.Notes.Count} part(s) refused" : string.Empty)}.", true);
                    node["applied"] = PartsNode(applied.Applied);
                    node["notes"] = new JsonArray([.. applied.Notes.Select(note => (JsonNode)note)]);
                    return (JsonNode)node;
                });
            }
            case "preset_list":
                return OnFramework(() => EnvironmentPresetsNode(null));
            case "preset_save":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("preset_save: give the preset's name.");
                return OnFramework(() =>
                {
                    var (preset, why) = EnvironmentPresetActions.Save(session, name, persist: false);
                    return preset == null ? throw new ArgumentException(why) : EnvironmentPresetsNode($"Saved the environment as the preset {preset.Name} (not to the file).");
                });
            }
            case "preset_apply":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("preset_apply: give the preset's name.");
                var builtIn = arguments["builtin"] is JsonValue flag && flag.TryGetValue<bool>(out var given) && given;
                return OnFramework(() =>
                {
                    if (!session.GPose.IsGPosing)
                        throw new ArgumentException(EnvironmentRecords.NotGPosing);
                    var (applied, why) = EnvironmentPresetActions.Apply(session, name, builtIn, "instantpose_world preset_apply");
                    if (applied == null)
                        throw new ArgumentException(why);
                    var node = WorldReply(arguments, scans, $"Applied the {(builtIn ? "built-in " : string.Empty)}preset {name}: "
                        + $"{(applied.Applied == WorldParts.None ? "nothing" : applied.Applied.ToString())} set{(applied.Notes.Count > 0 ? $", {applied.Notes.Count} note(s)" : string.Empty)}.", true);
                    node["applied"] = PartsNode(applied.Applied);
                    node["notes"] = new JsonArray([.. applied.Notes.Select(note => (JsonNode)note)]);
                    return (JsonNode)node;
                });
            }
            case "preset_rename":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("preset_rename: give the preset's name.");
                var to = String(arguments, "new_name") ?? throw new ArgumentException("preset_rename: give new_name.");
                return OnFramework(() => session.EnvironmentPresets.Rename(name, to, persist: false) is { } why
                    ? throw new ArgumentException(why)
                    : EnvironmentPresetsNode($"Renamed the preset {name} to {to.Trim()} (not in the file)."));
            }
            case "preset_delete":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("preset_delete: give the preset's name.");
                return OnFramework(() => session.EnvironmentPresets.Delete(name, persist: false) is { } why
                    ? throw new ArgumentException(why)
                    : EnvironmentPresetsNode($"Deleted the preset {name} (not from the file)."));
            }
            case "godrays_get":
                return OnFramework(() => GodRaysNode("God rays."));
            case "godrays_set":
            {
                if (arguments["forcePresent"] is JsonValue fpv && fpv.TryGetValue<bool>(out var fp))
                    session.PostFxHost.ForcePresent = fp;
                var next = ReadGodRaySettings(arguments, session.PostFx.GodRays);
                return OnFramework(() =>
                {
                    Refuse(session.PostFx.SetGodRays(next));
                    if (session.PostFx.AnyEnabled)
                        session.PostFxHost.Tick(session.PostFx, session.Lights, session.ResolveFocusEyeWorld, 0f, 0f);
                    return GodRaysNode("Updated god rays.");
                });
            }
            case "godrays_trace":
            {
                if (arguments["request"] is JsonValue reqV && reqV.TryGetValue<bool>(out var req) && req)
                    session.PostFxHost.RequestFrameTrace();
                return OnFramework(() => GodRaysTraceNode());
            }
            case "godrays_off":
                return OnFramework(() =>
                {
                    session.PostFxHost.ForcePresent = false;
                    session.PostFx.ResetEffects();
                    return GodRaysNode("God rays off.");
                });
            default:
                throw new ArgumentException($"Unknown action '{action}': get, time, weather, section, water, housing, festival, release_all, probe, restore_check, env_record, env_apply, "
                    + "preset_list, preset_save, preset_apply, preset_rename, preset_delete, void_get, void_on, void_off, stage_get, stage_on, stage_off, "
                    + "stage_floor, stage_move, stage_sky, stage_timeline, stage_set, stage_layout, stage_layers, godrays_get, godrays_set, godrays_trace or godrays_off.");
        }
    }

    /// <summary>
    /// The stage: on, the scene, the picker's id and the stages offered, the offset, the floor (ice, pending, the slot played and what the game
    /// returned), the duty lights and their ids, the problem and how many pieces failed, the minute, radius, ground, pieces made and queued,
    /// pieces dropped by a lenient check, whether the groups are still walked, each group's animated states (slots, last played, playing,
    /// waiting); each group (address, alive, loaded, its instances), model and plate (address, alive, load state, placed) and VFX (address,
    /// alive); the instances owned and how many the void passes by; ready, the game's problem and the six scans. Short (the default), the
    /// pieces and the animated states are counts and summaries (pieces: made, alive, loaded or placed); <paramref name="full"/> lists each.
    /// Framework thread.
    /// </summary>
    private JsonObject StageNode(string message, IReadOnlyList<WorldScan> scans, bool full)
    {
        var stage = session.Stage;
        var game = session.StageGame;
        // The world is read once for every check below.
        game.RereadWorld();
        var node = new JsonObject
        {
            ["message"] = message,
            ["on"] = stage.On,
            ["gposing"] = session.GPose.IsGPosing,
            ["scene"] = stage.Scene?.Id,
            ["selected"] = stage.Selected,
            ["pending"] = stage.PendingShow,
            ["pendingProblem"] = stage.PendingProblem,
            ["stages"] = new JsonArray([.. stage.Catalog.Scenes.Select(scene => (JsonNode)new JsonObject { ["id"] = scene.Id, ["name"] = scene.Name, ["territory"] = scene.Territory })]),
            ["catalogProblem"] = stage.Catalog.Problem,
            ["offset"] = stage.On ? new JsonArray(stage.Offset.X, stage.Offset.Y, stage.Offset.Z) : null,
            ["target"] = session.StageTarget() is { } spot ? new JsonArray(spot.X, spot.Y, spot.Z) : null,
            ["stageTerritory"] = stage.On ? stage.Territory : null,
            ["heldTime"] = session.WorldLocks.HeldTime,
            ["iceFloor"] = stage.IceFloor,
            ["floorPending"] = stage.FloorPending,
            ["floorPlayed"] = stage.FloorPlayed is { } played ? new JsonObject { ["slot"] = played.Slot, ["returned"] = played.Returned } : null,
            ["dutyLights"] = stage.DutyLights,
            ["lightIds"] = new JsonArray([.. stage.LightIds.Select(id => (JsonNode)id)]),
            ["problem"] = stage.Problem,
            ["failures"] = stage.Failures,
            ["minute"] = stage.Scene?.Minute,
            ["radius"] = stage.Radius,
            ["ground"] = stage.Ground,
            ["made"] = stage.Made,
            ["queued"] = stage.Queued,
            ["dropped"] = stage.Scene?.Dropped,
            ["generated"] = stage.Scene?.Layers != null,
            ["walking"] = stage.Walking,
            // The world's read stopped at its cap: a piece not found in it counts as still there.
            ["worldCapped"] = game.WorldCapped,
            ["owned"] = stage.Owned.Count,
            ["voidOn"] = session.WorldVoid.On,
            ["voidExcluded"] = session.WorldVoid.ExcludedCount,
            ["ready"] = game.Ready,
            ["gameProblem"] = game.Problem,
        };
        if (!full)
        {
            JsonObject Models(IReadOnlyList<StageSpawn> spawns) => new()
            {
                ["made"] = spawns.Count,
                ["alive"] = spawns.Count(spawn => spawn.Address != 0 && game.ModelAlive(spawn.Address)),
                ["loaded"] = spawns.Count(spawn => spawn.Address != 0 && game.ModelLoadState(spawn.Address) == WorldStage.ModelLoaded),
                ["placed"] = spawns.Count(spawn => spawn.Placed),
            };
            var timed = stage.Scene?.Groups.Where(group => group.Timelines is { Length: > 0 }).ToList() ?? [];
            node["timelines"] = new JsonObject
            {
                ["groups"] = timed.Count,
                ["slots"] = timed.Sum(group => group.Timelines!.Length),
                ["playing"] = stage.Playing.Count,
                ["pending"] = stage.PendingPlays.Count,
            };
            node["groups"] = new JsonObject
            {
                ["made"] = stage.Groups.Count,
                ["alive"] = stage.Groups.Count(group => group.Address != 0 && game.GroupAlive(group.Address)),
                ["fileLoaded"] = stage.Groups.Count(group => group.Address != 0 && game.GroupFileLoaded(group.Address)),
            };
            node["models"] = Models(stage.Models);
            node["plates"] = Models(stage.Plates);
            node["vfx"] = new JsonObject
            {
                ["made"] = stage.Vfx.Count,
                ["alive"] = stage.Vfx.Count(vfx => vfx.Address != 0 && game.VfxAlive(vfx.Address)),
            };
            node["scans"] = new JsonObject
            {
                ["count"] = scans.Count,
                ["asExpected"] = scans.Count(scan => scan.Scan.Problem == null && scan.Scan.Targets.Order().SequenceEqual(scan.Expected.Order())),
            };
            return node;
        }
        var lists = new JsonObject
        {
            ["timelines"] = stage.Scene is { } shown ? new JsonArray([.. shown.Groups.Where(group => group.Timelines is { Length: > 0 }).Select(group => (JsonNode)new JsonObject
            {
                ["group"] = group.Key,
                ["slots"] = new JsonArray([.. group.Timelines!.Select(timeline => (JsonNode)new JsonObject { ["slot"] = timeline.Slot, ["name"] = timeline.Name })]),
                ["lastPlayed"] = stage.LastPlayed.TryGetValue(group.Key, out var last) ? new JsonObject { ["slot"] = last.Slot, ["returned"] = last.Returned } : null,
                ["playing"] = new JsonArray([.. stage.Playing.Where(each => each.Group == group.Key).Select(each => (JsonNode)each.Slot)]),
                ["pending"] = new JsonArray([.. stage.PendingPlays.Where(each => each.Group == group.Key).Select(each => (JsonNode)each.Slot)]),
            })]) : null,
            ["groups"] = new JsonArray([.. stage.Groups.Select(group =>
            {
                var alive = group.Address != 0 && game.GroupAlive(group.Address);
                var instances = new HashSet<nint>();
                if (alive)
                    game.AddInstances(group.Address, instances);
                return (JsonNode)new JsonObject
                {
                    ["key"] = group.Key,
                    ["address"] = Hex(group.Address),
                    ["inGlobalLayout"] = group.Address != 0 && game.GroupInGlobalLayout(group.Address),
                    ["alive"] = alive,
                    ["loaded"] = alive && game.GroupLoaded(group.Address),
                    ["fileLoaded"] = alive && game.GroupFileLoaded(group.Address),
                    ["instances"] = instances.Count,
                };
            })]),
            ["models"] = new JsonArray([.. stage.Models.Select(model => (JsonNode)new JsonObject
            {
                ["key"] = model.Key,
                ["address"] = Hex(model.Address),
                ["alive"] = model.Address != 0 && game.ModelAlive(model.Address),
                ["loadState"] = model.Address != 0 ? game.ModelLoadState(model.Address) : null,
                ["placed"] = model.Placed,
            })]),
            ["plates"] = new JsonArray([.. stage.Plates.Select(plate => (JsonNode)new JsonObject
            {
                ["key"] = plate.Key,
                ["address"] = Hex(plate.Address),
                ["alive"] = plate.Address != 0 && game.ModelAlive(plate.Address),
                ["loadState"] = plate.Address != 0 ? game.ModelLoadState(plate.Address) : null,
                ["placed"] = plate.Placed,
            })]),
            ["vfx"] = new JsonArray([.. stage.Vfx.Select(vfx => (JsonNode)new JsonObject
            {
                ["key"] = vfx.Key,
                ["address"] = Hex(vfx.Address),
                ["alive"] = vfx.Address != 0 && game.VfxAlive(vfx.Address),
            })]),
            ["scans"] = new JsonArray([.. scans.Select(scan => (JsonNode)new JsonObject
            {
                ["name"] = scan.Name,
                ["source"] = scan.Source,
                ["signature"] = scan.Scan.Signature,
                ["matches"] = scan.Scan.Matches,
                ["targets"] = new JsonArray([.. scan.Scan.Targets.Select(target => (JsonNode?)Hex(target))]),
                ["offset"] = scan.Scan.Offset is { } offset ? Hex(offset) : null,
                ["expected"] = new JsonArray([.. scan.Expected.Select(target => (JsonNode?)Hex(target))]),
                ["asExpected"] = scan.Scan.Problem == null && scan.Scan.Targets.Order().SequenceEqual(scan.Expected.Order()),
                ["problem"] = scan.Scan.Problem,
            })]),
        };
        foreach (var (name, value) in lists.ToList())
        {
            lists.Remove(name);
            node[name] = value;
        }
        return node;
    }

    /// <summary>
    /// A duty's generated stage (<see cref="StageGenerator"/>), short: ready (false while its layout is still read, which the first ask starts),
    /// problem, the curated stage that wins for the zone, the name, folder and start, the layers (file, name, festival, instances, pieces,
    /// excluded, duplicates, on by default, on), the piece counts, plates and their width, the sky (with the weathers most likely first), the
    /// animated states' count, what was dropped, the groups whose nested group files an exclude pattern holds (nestedExcluded) and the layout's
    /// read problems. Framework thread.
    /// </summary>
    private JsonObject StageLayoutNode(uint territory)
    {
        var curated = session.Stage.Catalog.Scenes.FirstOrDefault(scene => scene.Territory == territory)?.Id;
        if (session.StageGenerator is not { } generator)
            return new JsonObject { ["territory"] = territory, ["ready"] = false, ["curated"] = curated, ["problem"] = "No duty's stage can be generated: the exclusions couldn't be read." };
        var build = generator.Get(territory);
        var layout = generator.Layout(territory);
        var node = new JsonObject
        {
            ["territory"] = territory,
            ["id"] = StageIds.Generated(territory),
            ["ready"] = build.Scene != null,
            ["problem"] = build.Problem ?? (build.Scene == null ? WorldStage.Scanning : null),
            ["curated"] = curated,
        };
        if (build.Scene is not { } scene)
            return node;
        node["name"] = scene.Name;
        node["bg"] = layout?.Bg;
        node["start"] = new JsonArray(scene.Start.X, scene.Start.Y, scene.Start.Z);
        node["layers"] = new JsonArray([.. (scene.Layers ?? []).Select((layer, index) => (JsonNode)new JsonObject
        {
            ["index"] = index,
            ["file"] = layer.File,
            ["name"] = layer.Name,
            ["festival"] = layer.Festival,
            ["instances"] = layer.Instances,
            ["pieces"] = layer.Pieces,
            ["excluded"] = layer.Excluded,
            ["duplicates"] = layer.Duplicates,
            ["defaultOn"] = layer.DefaultOn,
            ["on"] = layer.On,
        })]);
        node["groups"] = scene.Groups.Length;
        node["models"] = scene.Models.Length;
        node["vfx"] = scene.Vfx.Length;
        node["lights"] = scene.Lights.Length;
        node["plates"] = scene.Plates.Length;
        node["plateSize"] = scene.PlateSize;
        node["env"] = scene.Env is { } env
            ? new JsonObject { ["path"] = env.Path, ["weather"] = env.Weather, ["likely"] = new JsonArray([.. (env.Likely ?? []).Select(id => (JsonNode)id)]) }
            : null;
        node["weathers"] = layout == null ? null : new JsonArray([.. layout.Weathers.Select(weather => (JsonNode)new JsonObject { ["id"] = weather.Id, ["rate"] = weather.Rate })]);
        node["timelines"] = new JsonObject
        {
            ["groups"] = scene.Groups.Count(group => group.Timelines is { Length: > 0 }),
            ["slots"] = scene.Groups.Sum(group => group.Timelines?.Length ?? 0),
        };
        node["dropped"] = scene.Dropped;
        // Nested group files an exclude pattern holds, per group: made with the group all the same (the game round decides).
        node["nestedExcluded"] = new JsonArray([.. scene.Groups.Where(group => group.NestedExcluded is { Length: > 0 }).Select(group => (JsonNode)new JsonObject
        {
            ["group"] = group.Key,
            ["path"] = group.Path,
            ["count"] = group.NestedExcluded!.Length,
            ["paths"] = new JsonArray([.. group.NestedExcluded.Select(path => (JsonNode)path)]),
        })]);
        node["layoutProblems"] = layout == null ? null : new JsonArray([.. layout.Problems.Select(problem => (JsonNode)problem)]);
        return node;
    }

    /// <summary>
    /// The duty sky: dutySky (the switch), state, path, weather, defaultWeather, weathers (the file's sections, with names), handle (address,
    /// readState, loadState, refCount while held), loaded, section (its address) and sectionFound, active (the detour's flag), planDutySky (the
    /// plan's), copyOn, framesApplied, problem, ready, gameProblem and the two scans. Framework thread.
    /// </summary>
    private JsonObject StageSkyNode(IReadOnlyList<WorldScan> scans)
    {
        var sky = session.Stage.Sky;
        var game = session.StageEnvGame;
        var handle = sky.Handle != 0 ? game.HandleState(sky.Handle) : null;
        return new JsonObject
        {
            ["dutySky"] = session.Stage.DutySky,
            ["state"] = sky.State.ToString(),
            ["path"] = sky.Env?.Path,
            ["weather"] = sky.State == StageSkyState.Off ? null : sky.Weather,
            ["defaultWeather"] = sky.Env?.Weather,
            ["weathers"] = new JsonArray([.. sky.Weathers.Select(id => (JsonNode)WeatherEntryNode(id))]),
            ["handle"] = sky.Handle != 0 ? new JsonObject
            {
                ["address"] = Hex(sky.Handle),
                ["readState"] = handle?.ReadState,
                ["loadState"] = handle?.LoadState,
                ["refCount"] = handle?.RefCount,
            } : null,
            ["loaded"] = sky.Handle != 0 && game.Loaded(sky.Handle),
            ["section"] = sky.Section != 0 ? Hex(sky.Section) : null,
            ["sectionFound"] = sky.Section != 0,
            ["active"] = sky.Active,
            ["planDutySky"] = session.WorldHooks.Plan.DutySky,
            ["copyOn"] = session.WorldHooks.CopyOn,
            ["framesApplied"] = sky.FramesApplied,
            ["problem"] = sky.Problem,
            ["ready"] = game.Ready,
            ["gameProblem"] = game.Problem,
            ["scans"] = new JsonArray([.. scans.Select(scan => (JsonNode)new JsonObject
            {
                ["name"] = scan.Name,
                ["source"] = scan.Source,
                ["signature"] = scan.Scan.Signature,
                ["matches"] = scan.Scan.Matches,
                ["targets"] = new JsonArray([.. scan.Scan.Targets.Select(target => (JsonNode?)Hex(target))]),
                ["offset"] = scan.Scan.Offset is { } offset ? Hex(offset) : null,
                ["expected"] = new JsonArray([.. scan.Expected.Select(target => (JsonNode?)Hex(target))]),
                ["asExpected"] = scan.Scan.Problem == null && scan.Scan.Targets.Order().SequenceEqual(scan.Expected.Order()),
                ["problem"] = scan.Scan.Problem,
            })]),
        };
    }

    /// <summary>
    /// The void: on, gposing, territory now and the on's, hidden (instances switched off and kept, per kind), layersHeld (layers whose re-apply
    /// bit is cleared), charactersHidden (characters outside the actor list hidden), sunk (plates and grass cells, per kind), plateProblem,
    /// platesReady, grassProblem, grassReady, the terrain virtual table learned (and offline), the grass manager's pointer slot (and offline), and
    /// the seven scans with their matches, targets and the offline offsets expected. Framework thread.
    /// </summary>
    private JsonObject VoidNode(string message, IReadOnlyList<WorldScan> scans)
    {
        var scenery = session.WorldVoid;
        return new JsonObject
        {
            ["message"] = message,
            ["on"] = scenery.On,
            ["gposing"] = session.GPose.IsGPosing,
            ["territory"] = session.WorldState.Territory,
            ["voidTerritory"] = scenery.On ? scenery.Territory : null,
            ["hidden"] = new JsonObject { ["bgPart"] = scenery.Hidden(VoidKind.BgPart), ["vfx"] = scenery.Hidden(VoidKind.Vfx) },
            ["layersHeld"] = scenery.LayersHeld,
            ["charactersHidden"] = scenery.CharactersHidden,
            ["sunk"] = new JsonObject
            {
                ["terrain"] = scenery.Sunk(VoidPlateKind.Terrain), ["water"] = scenery.Sunk(VoidPlateKind.Water), ["grass"] = scenery.Sunk(VoidPlateKind.Grass),
            },
            ["plateProblem"] = scenery.PlateProblem,
            ["platesReady"] = session.VoidGame.PlatesReady,
            ["grassProblem"] = scenery.GrassProblem,
            ["grassReady"] = session.VoidGame.GrassReady,
            ["terrainTable"] = session.VoidGame.TerrainTable is var table and not 0 ? Hex(table - session.VoidGame.ModuleBase) : null,
            ["offlineTerrainTable"] = Hex((nint)VoidGame.OfflineTerrainTable),
            ["grassManagerSlot"] = session.VoidGame.GrassManagerSlot is var slot and not 0 ? Hex(slot - session.VoidGame.ModuleBase) : null,
            ["offlineGrassManagerSlot"] = Hex((nint)VoidGame.OfflineGrassManager),
            ["scans"] = new JsonArray([.. scans.Select(scan => (JsonNode)new JsonObject
            {
                ["name"] = scan.Name,
                ["source"] = scan.Source,
                ["signature"] = scan.Scan.Signature,
                ["matches"] = scan.Scan.Matches,
                ["targets"] = new JsonArray([.. scan.Scan.Targets.Select(target => (JsonNode?)Hex(target))]),
                ["offset"] = scan.Scan.Offset is { } offset ? Hex(offset) : null,
                ["expected"] = new JsonArray([.. scan.Expected.Select(target => (JsonNode?)Hex(target))]),
                ["asExpected"] = scan.Scan.Problem == null && scan.Scan.Targets.Order().SequenceEqual(scan.Expected.Order()),
                ["problem"] = scan.Scan.Problem,
            })]),
        };
    }

    /// <summary>The environment presets: the file, the test's unsaved copy or not, the file's problem, and the built-in and user lists with each record. Framework thread.</summary>
    private JsonObject EnvironmentPresetsNode(string? message)
    {
        var store = session.EnvironmentPresets;
        JsonArray List(IEnumerable<EnvironmentPreset> presets) => new([.. presets.Select(preset => (JsonNode)new JsonObject
        {
            ["name"] = preset.Name,
            ["record"] = EnvironmentRecords.Write(preset.Record),
            ["fog"] = preset.Fog is { } fog ? PostFxRecords.WriteHeightFog(fog) : null,
        })]);
        return new JsonObject
        {
            ["message"] = message,
            ["file"] = EnvironmentPresetStore.FileName,
            ["unsaved"] = store.Unsaved,
            ["problem"] = store.Problem,
            ["builtIn"] = List(store.BuiltIn),
            ["presets"] = List(store.Presets),
        };
    }

    /// <summary>festival: list, set (ids: [id or {id, phase}]), add (id, phase), remove (id) or release. Framework thread.</summary>
    private string FestivalAction(JsonObject arguments)
    {
        var festivals = session.Festivals;
        var op = String(arguments, "op") ?? throw new ArgumentException("festival: give op, list, set, add, remove or release.");
        switch (op)
        {
            case "list":
                return "Brio's festivals, the unsafe ones left out, are under festivalList.";
            case "set":
                if (arguments["ids"] is not JsonArray ids)
                    throw new ArgumentException("festival set: give ids, [id or {id, phase}] (an empty array takes every festival off).");
                // A bare id keeps the phase it has on, else Brio's default.
                var on = festivals.Slots ?? [];
                var wanted = ids.Select(item => item switch
                {
                    JsonValue value when value.TryGetValue<int>(out var id) => new WorldFestival(FestivalId(id), on.FirstOrDefault(slot => slot.Id == id && id != 0) is { Id: not 0 } kept ? kept.Phase : FestivalSlots.DefaultPhase),
                    JsonObject entry when Int(entry, "id") is { } id => new WorldFestival(FestivalId(id), FestivalPhase(Int(entry, "phase")) ?? FestivalSlots.DefaultPhase),
                    _ => throw new ArgumentException("festival set: each of ids is an id or {id, phase}."),
                }).ToList();
                Refuse(festivals.Set(wanted));
                return festivals.Waiting ? $"Festivals set ({wanted.Count}); waiting for the layout." : $"Festivals set ({wanted.Count}).";
            case "add":
                var addId = FestivalId(Int(arguments, "id") ?? throw new ArgumentException("festival add: give id."));
                Refuse(festivals.Add(addId, FestivalPhase(Int(arguments, "phase"))));
                return festivals.Waiting ? $"Festival {addId} on; waiting for the layout." : $"Festival {addId} on.";
            case "remove":
                var removeId = FestivalId(Int(arguments, "id") ?? throw new ArgumentException("festival remove: give id."));
                Refuse(festivals.Remove(removeId));
                return festivals.Waiting ? $"Festival {removeId} off; waiting for the layout." : $"Festival {removeId} off.";
            case "release":
                var result = festivals.Release("instantpose_world festival release");
                return result == default ? "The festivals weren't changed." : $"Festivals released: put back {result.Written}, left {result.Dropped}.";
            default:
                throw new ArgumentException($"festival: unknown op '{op}': list, set, add, remove or release.");
        }
    }

    private static ushort FestivalId(int id) => id is > 0 and <= ushort.MaxValue ? (ushort)id : throw new ArgumentException($"festival: {id} isn't a festival id (1 to 65535).");

    private static ushort? FestivalPhase(int? phase) => phase switch
    {
        null => null,
        >= 0 and <= ushort.MaxValue => (ushort)phase.Value,
        _ => throw new ArgumentException($"festival: {phase} isn't a phase (0 to 65535)."),
    };

    /// <summary>
    /// The festivals: problem (why they can't be changed now), changed, waiting (a set waits for the layout), layoutStatus, slots (as they are or
    /// are about to be), active (the game's now), pending (the set waiting, in its zone), found and foundTerritory (the set that goes back, null
    /// while unchanged); each set as its taken slots, {slot, id, phase, name}. Framework thread.
    /// </summary>
    private JsonObject FestivalEditsNode()
    {
        var festivals = session.Festivals;
        var baseline = session.WorldBaseline;
        var queue = baseline.FestivalQueue;
        return new JsonObject
        {
            ["problem"] = session.GPose.IsGPosing ? null : WorldFestivalEdits.NotGPosing,
            ["changed"] = festivals.Changed,
            ["waiting"] = festivals.Waiting,
            ["layoutStatus"] = session.WorldState.ReadFestivalStatus(),
            ["slots"] = TakenSlotsNode(festivals.Slots),
            ["active"] = TakenSlotsNode(session.WorldState.ReadFestivals()),
            ["pending"] = queue.Pending is { } pending ? new JsonObject { ["territory"] = queue.PendingTerritory, ["slots"] = TakenSlotsNode(pending) } : null,
            ["found"] = TakenSlotsNode(baseline.Festivals),
            ["foundTerritory"] = baseline.Festivals != null ? baseline.FestivalTerritory : null,
        };
    }

    private JsonArray? TakenSlotsNode(WorldFestival[]? slots) => slots == null ? null : new JsonArray([.. slots.Select((slot, index) => (slot, index))
        .Where(pair => pair.slot.Id != 0)
        .Select(pair => (JsonNode)new JsonObject { ["slot"] = pair.index, ["id"] = pair.slot.Id, ["phase"] = pair.slot.Phase, ["name"] = session.FestivalSheet.Name(pair.slot.Id) })]);

    /// <summary>water: freeze or unfreeze. Framework thread.</summary>
    private string WaterAction(JsonObject arguments)
    {
        var water = session.WorldWaterHousing;
        var op = String(arguments, "op") ?? throw new ArgumentException("water: give op, freeze or unfreeze.");
        SceneRefused();
        switch (op)
        {
            case "freeze":
                Refuse(water.Freeze());
                return "Water frozen.";
            case "unfreeze":
                var result = water.Unfreeze("instantpose_world water unfreeze");
                return result == default ? "The water wasn't frozen." : $"Water unfrozen: let go {result.LetGo}.";
            default:
                throw new ArgumentException($"water: unknown op '{op}': freeze or unfreeze.");
        }
    }

    /// <summary>housing: brightness (value 0 to 1), ssao (value true or false) or release. Framework thread.</summary>
    private string HousingAction(JsonObject arguments)
    {
        var water = session.WorldWaterHousing;
        var op = String(arguments, "op") ?? throw new ArgumentException("housing: give op, brightness, ssao or release.");
        switch (op)
        {
            case "brightness":
                var brightness = arguments["value"] is JsonValue number && number.TryGetValue<double>(out var b) ? (float)b
                    : throw new ArgumentException("housing brightness: give value, a number from 0 to 1.");
                Refuse(water.SetBrightness(brightness));
                return $"Brightness set to {brightness}.";
            case "ssao":
                var on = arguments["value"] is JsonValue flag && flag.TryGetValue<bool>(out var s) ? s
                    : throw new ArgumentException("housing ssao: give value, true or false.");
                Refuse(water.SetSsao(on));
                return $"SSAO {(on ? "on" : "off")}.";
            case "release":
                var result = water.ReleaseHousing("instantpose_world housing release");
                return result == default ? "The house wasn't changed." : $"House released: put back {result.Written}, left {result.Dropped}.";
            default:
                throw new ArgumentException($"housing: unknown op '{op}': brightness, ssao or release.");
        }
    }

    /// <summary>The water: frozen, the plan's flag, the hook's state and whether it is on, the updates skipped. Framework thread.</summary>
    private JsonObject WaterNode()
    {
        var hooks = session.WorldHooks;
        return new JsonObject
        {
            ["frozen"] = session.WorldWaterHousing.WaterFrozen,
            ["planFrozen"] = hooks.Plan.WaterFrozen,
            ["hook"] = hooks.WaterHook.State.ToString(),
            ["hookReason"] = hooks.WaterHook.Reason,
            ["hookOn"] = hooks.WaterOn,
            ["skips"] = hooks.OtherCalls.WaterSkips,
        };
    }

    /// <summary>
    /// The house's edits: inside, problem (why it can't be changed now), game (the fields now, null outside), touched, found (the values that go
    /// back, with the interior and zone), ssaoFunction (offset or null) and ssaoProblem. Framework thread.
    /// </summary>
    private JsonObject HousingEditsNode()
    {
        var water = session.WorldWaterHousing;
        var hooks = session.WorldHooks;
        var house = session.WorldState.ReadHousing();
        var found = session.WorldBaseline.Housing;
        return new JsonObject
        {
            ["inside"] = house != null,
            ["problem"] = water.HousingProblem(),
            ["game"] = house is { } h ? HousingNode(h) : null,
            ["touched"] = PartsNode(water.HousingTouched),
            ["found"] = found is { } f && water.HousingTouched != WorldParts.None ? new JsonObject
            {
                ["interior"] = Hex(f.Interior),
                ["territory"] = f.Territory,
                ["brightnessTarget"] = (water.HousingTouched & WorldParts.Brightness) != 0 ? Finite(f.BrightnessTarget) : null,
                ["ssaoEnable"] = (water.HousingTouched & WorldParts.Ssao) != 0 ? f.SSAOEnable : null,
            } : null,
            ["ssaoFunction"] = hooks.SsaoScan.Offset is { } offset ? Hex(offset) : null,
            ["ssaoProblem"] = hooks.SsaoProblem,
        };
    }

    /// <summary>The reply: the whole world (<see cref="WorldNode"/>), or with compact the short one (<see cref="WorldCompactNode"/>), the default of section, water, housing and festival. Framework thread.</summary>
    private JsonObject WorldReply(JsonObject arguments, IReadOnlyList<WorldScan> scans, string? message, bool compactByDefault)
    {
        var compact = arguments["compact"] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : compactByDefault;
        // A section named for get (or by the section action) has its game values in the reply even while it is off.
        var named = String(arguments, "section") is { } name ? EnvFields.Parse(name) ?? WorldParts.None : WorldParts.None;
        if (string.Equals(String(arguments, "section"), "all", StringComparison.OrdinalIgnoreCase))
            named = WorldParts.Sections;
        if (compact)
            return WorldCompactNode(message, named);
        var node = WorldNode(scans, message);
        node["sectionEdits"] = SectionEditsNode(named);
        node["water"] = WaterNode();
        node["housingEdits"] = HousingEditsNode();
        node["festivalEdits"] = FestivalEditsNode();
        return node;
    }

    /// <summary>
    /// section: on (switch the section, or all, on with its values as found; values then set as by set), set (values: {field: number or
    /// [numbers]} into a section that is on; every value checked before any is set), off or release (out of the plan, then the game's latest
    /// values written back). Framework thread.
    /// </summary>
    private string SectionAction(JsonObject arguments)
    {
        var edits = session.WorldSections;
        var name = String(arguments, "section") ?? throw new ArgumentException("section: give section, one of sky, lighting, stars, fog, clouds, rain, dust, wind, or all.");
        var all = string.Equals(name, "all", StringComparison.OrdinalIgnoreCase);
        var sections = all ? WorldParts.Sections : EnvFields.Parse(name) ?? throw new ArgumentException($"section: '{name}' isn't a section: sky, lighting, stars, fog, clouds, rain, dust, wind or all.");
        var op = String(arguments, "op") ?? throw new ArgumentException("section: give op, on, set, off or release.");
        SceneRefused();
        switch (op)
        {
            case "on":
            case "set":
                var values = SectionValues(arguments, sections, all);
                if (op == "set" && values.Count == 0)
                    throw new ArgumentException("section set: give values, {field: number or [numbers]}.");
                if (op == "on")
                    Refuse(edits.SwitchOn(sections));
                foreach (var (field, value) in values)
                    Refuse(edits.Set(sections, field.Name, value));
                return op == "on"
                    ? $"{PartsText(sections)} on{(values.Count > 0 ? $", {values.Count} fields set" : string.Empty)}."
                    : $"Set {values.Count} fields of {EnvFields.Name(sections)}.";
            case "off":
            case "release":
                var result = edits.Release(sections, $"instantpose_world section {op}");
                return result == default ? $"{PartsText(sections)} wasn't on." : $"{PartsText(sections)} released: put back {result.Written}, left {result.Dropped}.";
            default:
                throw new ArgumentException($"section: unknown op '{op}': on, set, off or release.");
        }
    }

    /// <summary>The values argument, each field found and its numbers checked; a refusal names the first that fails.</summary>
    private static List<(EnvField Field, float[] Value)> SectionValues(JsonObject arguments, WorldParts section, bool all)
    {
        var list = new List<(EnvField, float[])>();
        if (arguments["values"] is not JsonObject values || values.Count == 0)
            return list;
        if (all)
            throw new ArgumentException("section: values go to one section at a time.");
        foreach (var (key, node) in values)
        {
            var field = EnvFields.Find(section, key)
                ?? throw new ArgumentException($"{EnvFields.Name(section)} has no field '{key}': {string.Join(", ", EnvFields.Of(section).Select(f => f.Name))}.");
            float[] value = node switch
            {
                JsonValue one when one.TryGetValue<double>(out var number) => [(float)number],
                JsonArray many when many.All(item => item is JsonValue v && v.TryGetValue<double>(out _)) => [.. many.Select(item => (float)item!.GetValue<double>())],
                _ => throw new ArgumentException($"{key}: give a number or an array of numbers."),
            };
            Refuse(field.Refusal(value));
            list.Add((field, value));
        }
        return list;
    }

    private static string PartsText(WorldParts sections) => sections == WorldParts.Sections ? "every section" : string.Join(", ", EnvFields.Sections.Where(s => (sections & s) != 0).Select(EnvFields.Name));

    /// <summary>
    /// The short reply: the message, GPose, the zone, the locks, the plan's sections with the state copy hook's state and its writes, the
    /// baseline's touched parts, <see cref="SectionEditsNode"/>, <see cref="WaterNode"/>, <see cref="HousingEditsNode"/> and
    /// <see cref="FestivalEditsNode"/>. Framework thread.
    /// </summary>
    private JsonObject WorldCompactNode(string? message, WorldParts named)
    {
        var hooks = session.WorldHooks;
        var locks = session.WorldLocks;
        return new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["territory"] = session.WorldState.Territory,
            ["timeLocked"] = locks.TimeLocked,
            ["heldTime"] = locks.HeldTime,
            ["weatherLocked"] = locks.WeatherLocked,
            ["heldWeather"] = locks.HeldWeather,
            ["touched"] = PartsNode(session.WorldBaseline.Touched),
            ["copyHook"] = hooks.CopyHook.State.ToString(),
            ["copyOn"] = hooks.CopyOn,
            ["copyWrites"] = hooks.CopyCalls.Writes,
            ["sectionEdits"] = SectionEditsNode(named),
            ["water"] = WaterNode(),
            ["housingEdits"] = HousingEditsNode(),
            ["festivalEdits"] = FestivalEditsNode(),
        };
    }

    /// <summary>
    /// The section switches: on (the sections switched on), and per section that is on or named: on, plan (the values it holds, null while
    /// off), found (the values that go back on release: the baseline's, the game's latest copy; null while untouched) and game (the state's
    /// now: after a frame, the plan's while on), named fields only. Framework thread.
    /// </summary>
    private JsonObject SectionEditsNode(WorldParts named)
    {
        var edits = session.WorldSections;
        var baseline = session.WorldBaseline;
        var on = edits.On;
        var game = session.WorldState.ReadSections();
        var node = new JsonObject { ["on"] = new JsonArray([.. EnvFields.Sections.Where(s => (on & s) != 0).Select(s => (JsonNode)EnvFields.Name(s))]) };
        foreach (var section in EnvFields.Sections.Where(s => ((on | named) & s) != 0))
        {
            node[EnvFields.Name(section)] = new JsonObject
            {
                ["on"] = (on & section) != 0,
                ["plan"] = (on & section) != 0 ? SectionFieldsNode(edits.Values, section) : null,
                ["found"] = (baseline.Touched & section) != 0 ? SectionFieldsNode(baseline.Sections, section) : null,
                ["game"] = game is { } state ? SectionFieldsNode(state, section) : null,
            };
        }
        return node;
    }

    /// <summary>A section's named fields (<see cref="EnvFields"/>): a number each, or an array for a colour; a texture id as a whole number.</summary>
    private static JsonObject SectionFieldsNode(in EnvLayout state, WorldParts section)
    {
        var node = new JsonObject();
        foreach (var field in EnvFields.Of(section))
        {
            var value = field.Read(state);
            node[field.Name] = field.Kind == EnvFieldKind.Texture ? (uint)value[0]
                : value.Length == 1 ? Finite(value[0]) : new JsonArray([.. value.Select(Finite)]);
        }
        return node;
    }

    /// <summary>time: lock (at the time shown), set (eorzeaTime, or minute and day, each keeping the rest) or release. Framework thread.</summary>
    private string TimeAction(JsonObject arguments)
    {
        var locks = session.WorldLocks;
        var op = String(arguments, "op") ?? throw new ArgumentException("time: give op, lock, set or release.");
        SceneRefused();
        switch (op)
        {
            case "lock":
                Refuse(locks.LockTime());
                return $"Time locked at {TimeText(locks.HeldTime)}.";
            case "set":
                var eorzeaTime = arguments["eorzeaTime"] is JsonValue value && value.TryGetValue<long>(out var seconds) ? seconds : (long?)null;
                var minute = Int(arguments, "minute");
                var day = Int(arguments, "day");
                if (eorzeaTime == null && minute == null && day == null)
                    throw new ArgumentException("time set: give eorzeaTime, or minute (0 to 1439) and/or day (1 to 32).");
                if (minute is < 0 or >= EorzeaClock.MinutesPerDay || day is < 1 or > EorzeaClock.DaysPerMonth)
                    throw new ArgumentException("time set: minute runs 0 to 1439, day 1 to 32.");
                if (eorzeaTime is { } time)
                    Refuse(locks.SetTime(time));
                if (minute is { } m)
                    Refuse(locks.SetMinute(m));
                if (day is { } d)
                    Refuse(locks.SetDay(d));
                return $"Time locked at {TimeText(locks.HeldTime)}.";
            case "release":
                var result = locks.ReleaseTime("instantpose_world time release");
                return result == default ? "The time wasn't locked." : $"Time released: put back {result.Written}, left {result.Dropped}.";
            default:
                throw new ArgumentException($"time: unknown op '{op}': lock, set or release.");
        }
    }

    /// <summary>weather: list (the zone's and the sheet's), set (id) or release. Framework thread.</summary>
    private string WeatherAction(JsonObject arguments)
    {
        var locks = session.WorldLocks;
        var op = String(arguments, "op") ?? throw new ArgumentException("weather: give op, list, set or release.");
        if (op != "list")
            SceneRefused();
        switch (op)
        {
            case "list":
                return "The zone's weathers are under weather.zoneWeathers.";
            case "set":
                var id = Int(arguments, "id") ?? throw new ArgumentException("weather set: give id.");
                if (id is < 1 or > byte.MaxValue)
                    throw new ArgumentException($"weather set: {id} isn't a weather id (1 to 255).");
                Refuse(locks.SetWeather((byte)id));
                return $"Weather {id} held.";
            case "release":
                var result = locks.ReleaseWeather("instantpose_world weather release");
                return result == default ? "The weather wasn't locked." : $"Weather released: put back {result.Written} (the zone's weather), let go {result.LetGo}, left {result.Dropped}.";
            default:
                throw new ArgumentException($"weather: unknown op '{op}': list, set or release.");
        }
    }

    private static void Refuse(string? problem)
    {
        if (problem != null)
            throw new ArgumentException(problem);
    }

    /// <summary>
    /// Refuses a change the GPose Together lobby shares (the environment, the fog, void mode, the studio set, the stage) while another member has control
    /// of the scene, with the World editor's words (<see cref="PoseSession.SceneHeldBy"/>). Framework thread.
    /// </summary>
    private void SceneRefused() => Refuse(session.SceneHeldBy());

    private static string TimeText(long? time) => time is { } t
        ? $"{t} ({EorzeaClock.Text(EorzeaClock.MinuteOfDay(t))}, day {EorzeaClock.DayOfMonth(t)}, month {EorzeaClock.MonthOfYear(t)}, year {EorzeaClock.YearOf(t)})"
        : "nothing";

    /// <summary>An Eorzea time broken down as the World editor shows it.</summary>
    private static JsonObject EorzeaNode(long time) => new()
    {
        ["eorzeaTime"] = time,
        ["minuteOfDay"] = EorzeaClock.MinuteOfDay(time),
        ["text"] = EorzeaClock.Text(EorzeaClock.MinuteOfDay(time)),
        ["day"] = EorzeaClock.DayOfMonth(time),
        ["month"] = EorzeaClock.MonthOfYear(time),
        ["year"] = EorzeaClock.YearOf(time),
    };

    private JsonObject WeatherEntryNode(byte id) => session.WeatherSheet.Find(id) is { } entry
        ? new JsonObject { ["id"] = id, ["name"] = entry.Name, ["icon"] = entry.Icon }
        : new JsonObject { ["id"] = id, ["name"] = null, ["icon"] = null };

    /// <summary>
    /// probe: every world hook on with nothing changed (the plan's probe) for some frames in GPose, then off again whatever happens; the calls
    /// each hook saw meanwhile, per frame, and the state copy's calls by destination.
    /// </summary>
    private JsonNode WorldProbe(JsonObject arguments, IReadOnlyList<WorldScan> scans)
    {
        var frames = Math.Clamp(Int(arguments, "frames") ?? 10, 1, 300);
        var hooks = session.WorldHooks;
        var start = OnFramework(() =>
        {
            if (!session.GPose.IsGPosing)
                throw new ArgumentException("probe: enter GPose first.");
            var counts = (Hooks: WorldHookCounts(), Copy: hooks.CopyCalls, Other: hooks.OtherCalls, Frame: session.Frame);
            hooks.Apply(hooks.Plan with { Probe = true });
            return counts;
        });
        // The ticks the hooks were really on, which a frame's wait and hop can make more than frames.
        var framesOn = 0L;
        var maxima = new Dictionary<string, int>();
        try
        {
            for (var frame = 0; frame < frames; frame++)
            {
                framework.DelayTicks(1).GetAwaiter().GetResult();
                OnFramework(() =>
                {
                    foreach (var status in WorldHookStatuses())
                        maxima[status.Name] = Math.Max(maxima.GetValueOrDefault(status.Name), status.CallsLastFrame);
                    return true;
                });
            }
        }
        finally
        {
            OnFramework(() =>
            {
                hooks.Apply(hooks.Plan with { Probe = false });
                framesOn = session.Frame - start.Frame;
                return true;
            });
        }
        return OnFramework(() =>
        {
            var now = WorldHookCounts();
            var copy = hooks.CopyCalls;
            var other = hooks.OtherCalls;
            var node = WorldReply(arguments, scans, $"Probed the world hooks for {frames} frames.", false);
            node["probe"] = new JsonObject
            {
                ["frames"] = frames,
                ["framesOn"] = framesOn,
                ["hooks"] = new JsonArray([.. WorldHookStatuses().Select(status => (JsonNode)new JsonObject
                {
                    ["name"] = status.Name,
                    ["offset"] = Hex(status.Offset),
                    ["calls"] = now[status.Name].Total - start.Hooks[status.Name].Total,
                    ["perFrame"] = Math.Round((double)(now[status.Name].Total - start.Hooks[status.Name].Total) / Math.Max(1, framesOn), 3),
                    ["maxPerFrame"] = maxima.GetValueOrDefault(status.Name),
                    ["offThreadCalls"] = now[status.Name].OffThread - start.Hooks[status.Name].OffThread,
                    ["lastCallOnFrameworkThread"] = status.LastCallOnFrameworkThread,
                })]),
                ["copyOurs"] = copy.Ours - start.Copy.Ours,
                ["copyOther"] = copy.Other - start.Copy.Other,
                ["copyLastOther"] = Hex(copy.LastOther),
                ["copyLastOtherFromEnvManager"] = copy.LastOther != 0 && WorldState.EnvManagerAddress() is var manager and not 0
                    ? $"{(copy.LastOther >= manager ? "+" : "-")}0x{Math.Abs((long)(copy.LastOther - manager)):X}" : null,
                ["offThread"] = other.OffThread - start.Other.OffThread,
            };
            return (JsonNode)node;
        });
    }

    private IEnumerable<HookStatus> WorldHookStatuses() => [session.WorldHooks.CopyHook, session.WorldHooks.UpdateHook, session.WorldHooks.WaterHook];

    private Dictionary<string, (long Total, long OffThread)> WorldHookCounts() =>
        WorldHookStatuses().ToDictionary(status => status.Name, status => (status.TotalCalls, status.OffThreadCalls));

    /// <summary>The fields a world restore can write or a world feature will, read now for restore_check; the running clock left out. Framework thread.</summary>
    private JsonObject WorldRestorable()
    {
        var state = session.WorldState;
        var time = state.ReadTime();
        var weather = state.ReadWeather();
        var pick = state.ReadWeatherPick();
        var housing = state.ReadHousing();
        return new JsonObject
        {
            ["timeOverride"] = time?.Override,
            ["timeOverridden"] = time?.Overridden,
            ["activeWeather"] = weather?.Active,
            ["weatherOverride"] = pick?.WeatherOverride,
            ["individualWeatherId"] = pick?.IndividualWeatherId,
            ["individualFlag"] = pick?.IndividualFlag,
            ["sections"] = state.ReadSections() is { } sections ? SectionsNode(sections) : null,
            ["housing"] = housing is { } house ? HousingNode(house) : null,
            ["festivals"] = FestivalSlotsNode(state.Festivals().Active),
        };
    }

    private JsonObject WorldNode(IReadOnlyList<WorldScan> scans, string? message)
    {
        var hooks = session.WorldHooks;
        var state = session.WorldState;
        var baseline = session.WorldBaseline;
        var locks = session.WorldLocks;
        var plan = hooks.Plan;
        var copy = hooks.CopyCalls;
        var other = hooks.OtherCalls;
        var clock = state.Clock();
        var weather = state.Weather();
        var festivals = state.Festivals();
        return new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["territory"] = state.Territory,
            ["envManager"] = Hex(WorldState.EnvManagerAddress()),
            ["envState"] = Hex(WorldState.EnvStateAddress()),
            ["envScene"] = Hex(WorldState.EnvSceneAddress()),
            ["time"] = clock is { } c ? new JsonObject
            {
                ["eorzeaTime"] = c.EorzeaTime,
                ["milliseconds"] = Finite(c.Milliseconds),
                ["override"] = c.Override.Override,
                ["overridden"] = c.Override.Overridden,
                ["unnamedOverride"] = c.UnnamedOverride,
                ["unnamedFlag"] = c.UnnamedFlag,
                ["dayTimeSeconds"] = c.DayTimeSeconds is { } seconds ? Finite(seconds) : null,
                ["shown"] = EorzeaNode(c.Shown),
            } : null,
            ["weather"] = weather is { } w ? new JsonObject
            {
                ["active"] = w.Shown.Active,
                ["transitionTime"] = Finite(w.Shown.TransitionTime),
                ["activeTransitionTime"] = Finite(w.ActiveTransitionTime),
                ["currentTransitionTime"] = Finite(w.CurrentTransitionTime),
                ["transitionProgress"] = Finite(w.TransitionProgress),
                ["managerWeatherId"] = w.ManagerWeatherId,
                ["weatherOverride"] = w.WeatherOverride,
                ["individualWeatherId"] = w.IndividualWeatherId,
                ["individualFlag"] = w.IndividualFlag,
                ["current"] = w.Current,
                ["zone"] = new JsonArray([.. w.Zone.Select(id => (JsonNode)id)]),
                ["zoneWeathers"] = new JsonArray([.. w.Zone.Select(id => (JsonNode)WeatherEntryNode(id))]),
                ["shownEntry"] = WeatherEntryNode(w.Shown.Active),
            } : null,
            ["locks"] = new JsonObject
            {
                ["timeLocked"] = locks.TimeLocked,
                ["heldTime"] = locks.HeldTime is { } held ? EorzeaNode(held) : null,
                ["weatherLocked"] = locks.WeatherLocked,
                ["heldWeather"] = locks.HeldWeather,
                ["weatherRoute"] = WorldLocks.Route.ToString(),
                ["timeByHook"] = WorldLocks.TimeByHook,
            },
            ["sections"] = state.ReadSections() is { } sections ? SectionsNode(sections) : null,
            ["housing"] = state.ReadHousing() is { } house ? HousingNode(house) : null,
            ["festivals"] = new JsonObject
            {
                ["active"] = FestivalSlotsNode(festivals.Active),
                ["queued"] = FestivalSlotsNode(festivals.Queued),
                ["layoutStatus"] = festivals.LayoutStatus,
            },
            ["plan"] = new JsonObject
            {
                ["sections"] = PartsNode(plan.Sections & WorldParts.Sections),
                ["weather"] = plan.Weather,
                ["time"] = plan.Time,
                ["waterFrozen"] = plan.WaterFrozen,
                ["probe"] = plan.Probe,
                ["copyOn"] = hooks.CopyOn,
                ["updateOn"] = hooks.UpdateOn,
                ["waterOn"] = hooks.WaterOn,
                ["timeOn"] = hooks.TimeOn,
            },
            ["baseline"] = new JsonObject
            {
                ["touched"] = PartsNode(baseline.Touched),
                ["time"] = baseline.Time is { } time ? new JsonObject { ["override"] = time.Override, ["overridden"] = time.Overridden } : null,
                ["weather"] = baseline.Weather is { } found ? new JsonObject { ["active"] = found.Active, ["transitionTime"] = Finite(found.TransitionTime) } : null,
                ["weatherPick"] = baseline.WeatherPick is { } pick
                    ? new JsonObject { ["weatherOverride"] = pick.WeatherOverride, ["individualWeatherId"] = pick.IndividualWeatherId, ["individualFlag"] = pick.IndividualFlag }
                    : null,
                ["sectionTerritory"] = baseline.SectionTerritory == 0 ? null : baseline.SectionTerritory,
                // Only the touched sections, by their named fields: an untouched one holds nothing.
                ["sections"] = (baseline.Touched & WorldParts.Sections) != 0
                    ? new JsonObject(EnvFields.Sections.Where(s => (baseline.Touched & s) != 0)
                        .Select(s => new KeyValuePair<string, JsonNode?>(EnvFields.Name(s), SectionFieldsNode(baseline.Sections, s))))
                    : null,
            },
            // The state copy's calls by destination (open check 1: two callers), counted only while the hook is on.
            ["copy"] = new JsonObject
            {
                ["expectedDest"] = Hex(WorldState.EnvStateAddress()),
                ["ours"] = copy.Ours,
                ["other"] = copy.Other,
                ["writes"] = copy.Writes,
                ["lastOther"] = Hex(copy.LastOther),
                ["offThread"] = other.OffThread,
                ["weatherWrites"] = other.WeatherWrites,
                ["waterSkips"] = other.WaterSkips,
                ["timeWrites"] = hooks.TimeWrites,
            },
            ["hooks"] = new JsonArray([.. new[]
            {
                (hooks.CopyHook, hooks.CopyScan),
                (hooks.UpdateHook, hooks.UpdateScan),
                (hooks.WaterHook, hooks.WaterScan),
                (hooks.TimeHook, hooks.TimeScan),
            }.Select(pair => (JsonNode)new JsonObject
            {
                ["name"] = pair.Item1.Name,
                ["source"] = pair.Item1.Source,
                ["state"] = pair.Item1.State.ToString(),
                ["reason"] = pair.Item1.Reason,
                ["offset"] = Hex(pair.Item1.Offset),
                ["matches"] = pair.Item2.Matches,
                ["totalCalls"] = pair.Item1.TotalCalls,
                ["callsLastFrame"] = pair.Item1.CallsLastFrame,
                ["maxCallsPerFrame"] = pair.Item1.MaxCallsPerFrame,
                ["offThreadCalls"] = pair.Item1.OffThreadCalls,
                ["lastCallOnFrameworkThread"] = pair.Item1.LastCallOnFrameworkThread,
                ["errors"] = pair.Item1.ErrorCount,
            })]),
            ["scans"] = new JsonArray([.. scans.Select(scan => (JsonNode)new JsonObject
            {
                ["name"] = scan.Name,
                ["source"] = scan.Source,
                ["signature"] = scan.Scan.Signature,
                ["matches"] = scan.Scan.Matches,
                ["targets"] = new JsonArray([.. scan.Scan.Targets.Select(target => (JsonNode?)Hex(target))]),
                ["offset"] = scan.Scan.Offset is { } offset ? Hex(offset) : null,
                ["expected"] = new JsonArray([.. scan.Expected.Select(target => (JsonNode?)Hex(target))]),
                ["asExpected"] = scan.Scan.Problem == null && scan.Scan.Targets.Order().SequenceEqual(scan.Expected.Order()),
                ["problem"] = scan.Scan.Problem,
            })]),
        };
    }

    private static JsonArray PartsNode(WorldParts parts) => new([.. Enum.GetValues<WorldParts>()
        .Where(part => part is not (WorldParts.None or WorldParts.Sections or WorldParts.Housing or WorldParts.All) && (parts & part) != 0)
        .Select(part => (JsonNode)part.ToString())]);

    private static JsonArray FestivalSlotsNode(WorldFestival[] slots) =>
        new([.. slots.Select(slot => (JsonNode)new JsonObject { ["id"] = slot.Id, ["phase"] = slot.Phase })]);

    private static JsonObject HousingNode(WorldHousing house) => new()
    {
        ["territory"] = Hex(house.Interior),
        ["invertedBrightness"] = house.InvertedBrightness,
        ["brightnessCurrent"] = Finite(house.BrightnessCurrent),
        ["brightnessTarget"] = Finite(house.BrightnessTarget),
        ["brightnessTransitionSpeed"] = Finite(house.BrightnessTransitionSpeed),
        ["isBrightnessTransitioning"] = house.IsBrightnessTransitioning,
        ["ssaoEnable"] = house.SSAOEnable,
        ["savedInvertedBrightness"] = house.SavedInvertedBrightness,
        ["savedSSAOEnable"] = house.SavedSSAOEnable,
    };

    /// <summary>Every section's named fields; the unnamed ones only under unknown, as numbers.</summary>
    private static JsonObject SectionsNode(EnvLayout state) => new()
    {
        ["skyId"] = state.SkyId,
        ["lighting"] = new JsonObject
        {
            ["sunLightColor"] = Floats(state.Lighting.SunLightColor),
            ["moonLightColor"] = Floats(state.Lighting.MoonLightColor),
            ["ambient"] = Floats(state.Lighting.Ambient),
            ["ambientSaturation"] = Finite(state.Lighting.AmbientSaturation),
            ["temperature"] = Finite(state.Lighting.Temperature),
            ["unknown"] = new JsonArray(Finite(state.Lighting.Unknown24), Finite(state.Lighting.Unknown30), Finite(state.Lighting.Unknown34), Finite(state.Lighting.Unknown38)),
        },
        ["stars"] = new JsonObject
        {
            ["constellationIntensity"] = Finite(state.Stars.ConstellationIntensity),
            ["constellations"] = Finite(state.Stars.Constellations),
            ["stars"] = Finite(state.Stars.Stars),
            ["galaxyIntensity"] = Finite(state.Stars.GalaxyIntensity),
            ["starIntensity"] = Finite(state.Stars.StarIntensity),
            ["moonColor"] = Floats(state.Stars.MoonColor),
            ["moonBrightness"] = Finite(state.Stars.MoonBrightness),
        },
        ["fog"] = new JsonObject
        {
            ["color"] = Floats(state.Fog.Color),
            ["distance"] = Finite(state.Fog.Distance),
            ["thickness"] = Finite(state.Fog.Thickness),
            ["opacity"] = Finite(state.Fog.Opacity),
            ["skyVisibility"] = Finite(state.Fog.SkyVisibility),
            ["unknown"] = new JsonArray(Finite(state.Fog.Unknown18), Finite(state.Fog.Unknown1C)),
        },
        // ClientStructs' EnvState.Rain (+0x12C), in no section.
        ["rain"] = Finite(state.Rain),
        ["clouds"] = new JsonObject
        {
            ["cloudColor"] = Floats(state.Clouds.CloudColor),
            ["color2"] = Floats(state.Clouds.Color2),
            ["gradient"] = Finite(state.Clouds.Gradient),
            ["sideHeight"] = Finite(state.Clouds.SideHeight),
            ["cloudTexture"] = state.Clouds.CloudTexture,
            ["cloudSideTexture"] = state.Clouds.CloudSideTexture,
        },
        ["rainfall"] = new JsonObject
        {
            ["raindrops"] = Finite(state.Rainfall.Raindrops),
            ["intensity"] = Finite(state.Rainfall.Intensity),
            ["weight"] = Finite(state.Rainfall.Weight),
            ["scatter"] = Finite(state.Rainfall.Scatter),
            ["size"] = Finite(state.Rainfall.Size),
            ["color"] = Floats(state.Rainfall.Color),
            ["unknown"] = new JsonArray(Finite(state.Rainfall.Unknown10), Finite(state.Rainfall.Unknown28), Finite(state.Rainfall.Unknown2C), state.Rainfall.Unknown30),
        },
        ["dust"] = new JsonObject
        {
            ["intensity"] = Finite(state.Dust.Intensity),
            ["weight"] = Finite(state.Dust.Weight),
            ["spread"] = Finite(state.Dust.Spread),
            ["speed"] = Finite(state.Dust.Speed),
            ["size"] = Finite(state.Dust.Size),
            ["color"] = Floats(state.Dust.Color),
            ["glow"] = Finite(state.Dust.Glow),
            ["spin"] = Finite(state.Dust.Spin),
            ["textureId"] = state.Dust.TextureId,
            ["unknown"] = new JsonArray(Finite(state.Dust.Unknown00)),
        },
        ["wind"] = new JsonObject
        {
            ["direction"] = Finite(state.Wind.Direction),
            ["angle"] = Finite(state.Wind.Angle),
            ["speed"] = Finite(state.Wind.Speed),
        },
    };

    private static JsonArray Floats(Vector3 value) => new(Finite(value.X), Finite(value.Y), Finite(value.Z));

    private static JsonArray Floats(Vector4 value) => new(Finite(value.X), Finite(value.Y), Finite(value.Z), Finite(value.W));

    private JsonObject GodRaysNode(string message)
    {
        var s = session.PostFx.GodRays;
        var st = session.PostFx.Status;
        var game = session.PostFxHost;
        return new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["settings"] = new JsonObject
            {
                ["enabled"] = s.Enabled,
                ["sourceMode"] = s.SourceMode.ToString(),
                ["angleDegrees"] = Finite(s.AngleDegrees),
                ["screenPos"] = new JsonArray(Finite(s.ScreenPos.X), Finite(s.ScreenPos.Y)),
                ["worldPos"] = s.HasWorldPos ? Floats(s.WorldPos) : null,
                ["linkedLightId"] = s.LinkedLightId,
                ["intensity"] = Finite(s.Intensity),
                ["tint"] = Floats(s.Tint),
                ["density"] = Finite(s.Density),
                ["decay"] = Finite(s.Decay),
                ["threshold"] = Finite(s.Threshold),
                ["softness"] = Finite(s.Softness),
                ["samples"] = s.Samples,
                ["useDepth"] = s.UseDepth,
                ["foregroundOcclusion"] = Finite(s.ForegroundOcclusion),
                ["debugView"] = s.DebugView.ToString(),
            },
            ["status"] = new JsonObject
            {
                ["hooked"] = st.Hooked,
                ["preUiActive"] = st.PreUiActive,
                ["forcePresent"] = game.ForcePresent,
                ["framesRendered"] = st.FramesRendered,
                ["preUiFrames"] = st.PreUiFrames,
                ["fallbackFrames"] = st.FallbackFrames,
                ["width"] = st.Width,
                ["height"] = st.Height,
                ["hasDepth"] = st.HasDepth,
                ["depthFellBack"] = st.DepthFellBack,
                ["problem"] = st.Problem,
                ["hooks"] = new JsonArray([.. new[]
                {
                    game.OMSetRenderTargetsHook,
                    game.PresentHook,
                    game.ResizeBuffersHook,
                }.Select(h => (JsonNode)new JsonObject
                {
                    ["name"] = h.Name,
                    ["state"] = h.State.ToString(),
                    ["reason"] = h.Reason,
                    ["totalCalls"] = h.TotalCalls,
                    ["errors"] = h.ErrorCount,
                })]),
            },
        };
    }

    private JsonObject GodRaysTraceNode()
    {
        var t = session.PostFxHost.ReadFrameTrace();
        if (t == null)
            return new JsonObject { ["ready"] = false };
        var interesting = t.Entries
            .Where(e => e.IsBackbufferRtv0 || e.IsDepthDsv || e.TriggeredHere || e.NumViews >= 3 || e.Index > t.TotalOmCalls - 25)
            .Select(e => (JsonNode)$"#{e.Index}: views={e.NumViews} rtv0=0x{e.Rtv0Tex:X} dsv=0x{e.DsvTex:X}{(e.IsBackbufferRtv0 ? " [BB]" : "")}{(e.IsDepthDsv ? " [DEPTH]" : "")}{(e.TriggeredHere ? " [RAN]" : "")}")
            .ToArray();
        return new JsonObject
        {
            ["ready"] = true,
            ["prePresentBb"] = $"0x{t.PrePresentBb:X}",
            ["postPresentBb"] = $"0x{t.PostPresentBb:X}",
            ["targetDepth"] = $"0x{t.TargetDepthTex:X}",
            ["totalOmCalls"] = t.TotalOmCalls,
            ["ranAtOmIndex"] = t.RanAtOmIndex,
            ["ranAtPresent"] = t.RanAtPresent,
            ["bbFormat"] = t.BbFormat,
            ["bbBindFlags"] = $"0x{t.BbBindFlags:X}",
            ["bbSamples"] = t.BbSamples,
            ["depthFormat"] = t.DepthFormat,
            ["depthSize"] = $"{t.DepthWidth}x{t.DepthHeight}",
            ["depthBindFlags"] = $"0x{t.DepthBindFlags:X}",
            ["entries"] = new JsonArray(interesting),
        };
    }

    private static GodRaySettings ReadGodRaySettings(JsonObject arguments, GodRaySettings current)
    {
        if (String(arguments, "preset") is { } presetName)
            current = GodRayPresets.Apply(current, presetName) ?? throw new ArgumentException($"Unknown god ray preset '{presetName}'.");

        var mode = current.SourceMode;
        if (String(arguments, "sourceMode") is { } modeText && !Enum.TryParse(modeText, ignoreCase: true, out mode))
            throw new ArgumentException($"Unknown sourceMode '{modeText}'.");

        var debug = current.DebugView;
        if (String(arguments, "debugView") is { } dbgText && !Enum.TryParse(dbgText, ignoreCase: true, out debug))
            throw new ArgumentException($"Unknown debugView '{dbgText}'.");

        bool BoolArg(string key, bool fallback) => arguments[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        float FloatArg(string key, float fallback) => arguments[key] is JsonValue v && v.TryGetValue<double>(out var d) ? (float)d : fallback;

        var screenPos = current.ScreenPos;
        if (arguments["screenPos"] is JsonArray sp && sp.Count >= 2 &&
            sp[0] is JsonValue sp0 && sp0.TryGetValue<double>(out var sx) &&
            sp[1] is JsonValue sp1 && sp1.TryGetValue<double>(out var sy))
            screenPos = new Vector2((float)sx, (float)sy);

        var worldPos = current.WorldPos;
        var hasWorld = current.HasWorldPos;
        if (arguments["worldPos"] is JsonArray wp && wp.Count >= 3 &&
            wp[0] is JsonValue w0 && w0.TryGetValue<double>(out var wx) &&
            wp[1] is JsonValue w1 && w1.TryGetValue<double>(out var wy) &&
            wp[2] is JsonValue w2 && w2.TryGetValue<double>(out var wz))
        {
            worldPos = new Vector3((float)wx, (float)wy, (float)wz);
            hasWorld = true;
        }

        var tint = current.Tint;
        if (arguments["tint"] is JsonArray tp && tp.Count >= 3 &&
            tp[0] is JsonValue t0 && t0.TryGetValue<double>(out var tr) &&
            tp[1] is JsonValue t1 && t1.TryGetValue<double>(out var tg) &&
            tp[2] is JsonValue t2 && t2.TryGetValue<double>(out var tb))
            tint = new Vector3((float)tr, (float)tg, (float)tb);

        return current with
        {
            Enabled = BoolArg("enabled", current.Enabled),
            SourceMode = mode,
            AngleDegrees = FloatArg("angleDegrees", current.AngleDegrees),
            ScreenPos = screenPos,
            WorldPos = worldPos,
            HasWorldPos = hasWorld,
            LinkedLightId = Int(arguments, "linkedLightId") ?? current.LinkedLightId,
            Intensity = FloatArg("intensity", current.Intensity),
            Tint = tint,
            Density = FloatArg("density", current.Density),
            Decay = FloatArg("decay", current.Decay),
            Threshold = FloatArg("threshold", current.Threshold),
            Softness = FloatArg("softness", current.Softness),
            Samples = Int(arguments, "samples") ?? current.Samples,
            UseDepth = BoolArg("useDepth", current.UseDepth),
            ForegroundOcclusion = FloatArg("foregroundOcclusion", current.ForegroundOcclusion),
            DebugView = debug,
        };
    }
}
