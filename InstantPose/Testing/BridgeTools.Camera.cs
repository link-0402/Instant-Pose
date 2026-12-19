using System.Numerics;
using System.Text.Json.Nodes;
using Dalamud.Bindings.ImGui;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The camera tool: the active game camera's fields with its scene position and look-at, the baseline taken in GPose with the fields touched
/// since, the camera control's settings and the plan its hooks follow, the camera list, the camera manager's cameras, and each camera hook and
/// signature scan with where it lands (p5-map open checks 1, 2 and 14). set and reset change the current camera through the same
/// <see cref="CameraList.Edit"/> the camera editor uses, in the game's units; camera runs the list's create, clone, select, delete, rename, lock
/// and cycle; each replies two frames later. A free camera (P5.4) adds create_free, its own properties, fly (the keys' step with a set input on
/// real frames), turn (the game's angles moved as its mouse moves them) and probe (the view written against the view rendered, open check 7).
/// P5.5 adds the camera's own undo and redo (each set and reset is one step) and the presets, whose changes go only to the store's unsaved copy,
/// never the file. P5.6 adds xcp, the .xcp cutscene camera: load, play, pause, stop, seek, and sample (the keyframes at a time, no playback).
/// P9.6 adds track, the tracked bones (row 106) set or cleared as the editor's row does, and their point, mode and last write in the reply.
/// P9.9 adds ortho, the orthographic view (row 104) on, off or at a height, and the render camera's isOrtho and orthoHeight in the values.
/// The camera aids add guides_get and guides_set (the composition guides' settings, changed under the settings hold) and lens (a focal length,
/// with keep framing, through <see cref="CameraLens.Apply"/>).
/// A game camera's flight adds camera ops fly (<see cref="CameraList.Fly"/>) and return (<see cref="CameraList.Leave"/>), whose reply waits for
/// the camera to settle back and carries its placement's last numbers (frames, the look's yaw and pitch errors, how far the offset moved, done).
/// </summary>
internal sealed partial class BridgeTools
{
    private static readonly Dictionary<string, CameraProperty> CameraProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        ["angle"] = CameraProperty.Angle,
        ["pan"] = CameraProperty.Pan,
        ["distance"] = CameraProperty.Distance,
        ["zoom"] = CameraProperty.Zoom,
        ["roll"] = CameraProperty.Roll,
        ["portrait"] = CameraProperty.Portrait,
        ["offset"] = CameraProperty.Offset,
        ["fixed"] = CameraProperty.Fixed,
        ["delimit_distance"] = CameraProperty.DelimitDistance,
        ["delimit_pitch"] = CameraProperty.DelimitPitch,
        ["collision"] = CameraProperty.Collision,
        ["orbit"] = CameraProperty.Orbit,
        ["tracking"] = CameraProperty.Tracking,
        ["ortho"] = CameraProperty.Ortho,
    };

    /// <summary>A free camera's own properties, which set takes on a free camera only.</summary>
    private static readonly string[] FreeProperties = ["speed", "move2d", "moves", "position", "look"];

    /// <summary>fly's named directions as [forward, right, up].</summary>
    private static readonly Dictionary<string, Vector3> FlyDirections = new(StringComparer.OrdinalIgnoreCase)
    {
        ["forward"] = new(1, 0, 0),
        ["back"] = new(-1, 0, 0),
        ["right"] = new(0, 1, 0),
        ["left"] = new(0, -1, 0),
        ["up"] = new(0, 0, 1),
        ["down"] = new(0, 0, -1),
    };

    /// <summary>Runs on the bridge's worker thread: the report-only scans run here the first time (a pass over the game's code each), then the reads hop to the framework thread.</summary>
    private JsonNode CameraTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        var hooks = session.CameraHooks;
        var scans = hooks.Scans;
        switch (action)
        {
            case "get":
                return OnFramework(() => CameraNode(scans, null));
            case "set":
            {
                var name = String(arguments, "property") ?? throw new ArgumentException($"Give the property: {string.Join(", ", CameraProperties.Keys.Concat(FreeProperties))}.");
                if (FreeProperties.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    var freeValue = arguments["value"];
                    OnFramework(() => CameraEdit(control => FreeSet(control, name.ToLowerInvariant(), freeValue)));
                    framework.DelayTicks(2).GetAwaiter().GetResult();
                    return OnFramework(() => CameraNode(scans, $"Set the free camera's {name}."));
                }
                var property = CameraPropertyOf(name);
                if (property == CameraProperty.Orbit && !arguments.ContainsKey("value"))
                    throw new ArgumentException("value: give the actor's object index, or null for the game's target.");
                var value = arguments["value"];
                OnFramework(() => CameraEdit(control => CameraSet(control, property, value)));
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => CameraNode(scans, $"Set the camera's {name}."));
            }
            case "reset":
            {
                var name = String(arguments, "property");
                var property = name != null ? CameraPropertyOf(name) : (CameraProperty?)null;
                OnFramework(() => CameraEdit(control => property is { } one ? control.Reset(one) : control.ResetAll(), reset: true));
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => CameraNode(scans, name != null ? $"Reset the camera's {name}." : "Reset the camera."));
            }
            case "camera":
            {
                var op = String(arguments, "op") ?? throw new ArgumentException("Give the op: create, create_free, clone, select, delete, rename, lock, cycle, fly or return.");
                var (message, placing) = OnFramework(() => (CameraListOp(op, arguments), session.CameraControl.Placement));
                framework.DelayTicks(2).GetAwaiter().GetResult();
                // A flown game camera settles back over a few updates (a return, or a switch to one left in flight): the reply waits for it.
                for (var wait = 0; placing != null && wait < CameraPlacement.MaxTicks && OnFramework(() => session.CameraControl.Placement == placing); wait++)
                    framework.DelayTicks(1).GetAwaiter().GetResult();
                return OnFramework(() =>
                {
                    var node = CameraNode(scans, message);
                    if (placing != null)
                        node["settled"] = PlacementNode(placing);
                    return (JsonNode)node;
                });
            }
            case "fly":
                return FlyAction(arguments, scans);
            case "turn":
                return TurnAction(arguments, scans);
            case "probe":
                return ProbeAction(arguments, scans);
            case "undo":
            case "redo":
            {
                var message = OnFramework(() => (action == "undo" ? session.Cameras.Undo() : session.Cameras.Redo()) is { } why
                    ? throw new ArgumentException(why)
                    : $"Camera {session.Cameras.Current.Name}: {(action == "undo" ? "undone" : "redone")}.");
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => CameraNode(scans, message));
            }
            case "preset_list":
                return OnFramework(() => CameraPresetsNode(null));
            case "preset_save":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("Give the preset's name.");
                return OnFramework(() =>
                {
                    var (record, why) = CameraPresetGlue.Save(name, persist: false);
                    if (why != null)
                        throw new ArgumentException(why);
                    var node = CameraPresetsNode($"Saved the current camera as the preset {record!.Name} (not to the file).");
                    node["preset"] = CameraRecords.Write(record);
                    return node;
                });
            }
            case "preset_load":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("Give the preset's name.");
                var (note, anchor) = OnFramework(() =>
                {
                    var (why, loadNote, placedBy) = CameraPresetGlue.Load(name);
                    return why != null ? throw new ArgumentException(why) : (loadNote, placedBy);
                });
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() =>
                {
                    var node = CameraNode(scans, $"Loaded the preset as {session.Cameras.Current.Name} (id {session.Cameras.Current.Id}), current.");
                    node["note"] = note;
                    node["anchor"] = AnchorNode(anchor);
                    return (JsonNode)node;
                });
            }
            case "preset_rename":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("Give the preset's name.");
                var to = String(arguments, "new_name") ?? throw new ArgumentException("Give new_name.");
                return OnFramework(() => session.CameraPresets.Rename(name, to, persist: false) is { } why
                    ? throw new ArgumentException(why)
                    : CameraPresetsNode($"Renamed the preset {name} to {to.Trim()} (not in the file)."));
            }
            case "preset_delete":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("Give the preset's name.");
                return OnFramework(() => session.CameraPresets.Delete(name, persist: false) is { } why
                    ? throw new ArgumentException(why)
                    : CameraPresetsNode($"Deleted the preset {name} (not from the file)."));
            }
            case "xcp":
                return XcpAction(arguments, scans);
            case "track":
            {
                var message = OnFramework(() => TrackAction(arguments));
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => CameraNode(scans, message));
            }
            case "ortho":
            {
                var message = OnFramework(() => OrthoAction(arguments));
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => CameraNode(scans, message));
            }
            case "guides_get":
                return OnFramework(() => GuidesNode(null));
            case "guides_set":
            {
                var message = OnFramework(() => GuidesSet(arguments["guides"] as JsonObject));
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() => GuidesNode(message));
            }
            case "lens":
            {
                var focal = CameraFloat(arguments, "focal") ?? throw new ArgumentException("Give focal, the focal length in mm.");
                var keep = Bool(arguments, "keep_framing");
                string? note = null;
                OnFramework(() => CameraEdit(control =>
                {
                    var (why, said) = CameraLens.Apply(control, focal, keep);
                    note = said;
                    return why;
                }));
                framework.DelayTicks(2).GetAwaiter().GetResult();
                return OnFramework(() =>
                {
                    var node = CameraNode(scans, $"Set a {Round(focal)} mm lens{(keep ? ", keeping the framing" : string.Empty)}.");
                    node["lens"] = LensNode(focal, keep, note);
                    return (JsonNode)node;
                });
            }
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    private CameraPresetActions? cameraPresetGlue;

    /// <summary>The presets' game side, as the camera editor uses it.</summary>
    private CameraPresetActions CameraPresetGlue => cameraPresetGlue ??= new CameraPresetActions(session, roster);

    /// <summary>
    /// One edit of the current camera through <see cref="CameraList.Edit"/>, as the camera editor makes it, and the gesture ended: one call is one
    /// undo step. A refusal throws. Framework thread.
    /// </summary>
    private bool CameraEdit(Func<CameraControl, string?> change, bool reset = false)
    {
        var why = session.Cameras.Edit(change, reset);
        session.Cameras.Commit();
        return why is { } refused ? throw new ArgumentException(refused) : true;
    }

    /// <summary>The camera presets: the test's unsaved copy or the file's, the file's problem, the anchor a load would place by now, and each record. Framework thread.</summary>
    private JsonObject CameraPresetsNode(string? message)
    {
        var store = session.CameraPresets;
        return new JsonObject
        {
            ["message"] = message,
            ["file"] = CameraPresetStore.FileName,
            ["unsaved"] = store.Unsaved,
            ["problem"] = store.Problem,
            ["anchor"] = AnchorNode(CameraPresetGlue.Anchor()),
            ["presets"] = new JsonArray([.. store.Presets.Select(record => (JsonNode)new JsonObject
            {
                ["name"] = record.Name,
                ["kind"] = record.Kind.ToString(),
                ["anchor"] = record.Anchor.ToString(),
                ["orbit"] = record.Orbit is { } orbit ? new JsonObject { ["you"] = orbit.You, ["name"] = orbit.Name } : null,
                ["record"] = CameraRecords.Write(record),
            })]),
        };
    }

    private JsonObject AnchorNode(CameraAnchorSpot anchor) => new()
    {
        ["kind"] = anchor.Anchor.ToString(),
        ["index"] = anchor.Actor?.ObjectIndex,
        ["name"] = anchor.Actor is { } actor ? CameraPresetGlue.Name(actor) : null,
        ["position"] = anchor.Anchor == CameraAnchor.None ? null : Vector(anchor.Spot),
    };

    /// <summary>One camera list action; what it did. A refusal throws. Framework thread.</summary>
    private string CameraListOp(string op, JsonObject arguments)
    {
        var list = session.Cameras;
        // The camera named by id, the current one without it.
        var camera = Int(arguments, "id") is { } id ? list.Find(id) ?? throw new ArgumentException($"There is no camera {id}.") : list.Current;
        var why = op switch
        {
            "create" => list.Create(),
            "create_free" => list.CreateFree(freeKeys.Speed, freeKeys.Moves),
            "clone" => list.Clone(camera.Id),
            "select" => list.Select(camera.Id),
            "delete" => session.HeldBy(InstantPose.Together.SceneKind.Camera, camera.Id) ?? list.Delete(camera.Id),
            "rename" => session.HeldBy(InstantPose.Together.SceneKind.Camera, camera.Id) ?? list.Rename(camera.Id, String(arguments, "name")),
            "lock" => session.HeldBy(InstantPose.Together.SceneKind.Camera, camera.Id) ?? list.SetLocked(camera.Id, arguments["locked"] is JsonValue flag && flag.TryGetValue<bool>(out var locked) ? locked : !camera.Locked),
            "cycle" => list.Cycle(String(arguments, "direction") switch
            {
                null or "next" => 1,
                "previous" => -1,
                var other => throw new ArgumentException($"direction: next or previous, not '{other}'."),
            }),
            "fly" => list.Fly(freeKeys.Speed, freeKeys.Moves),
            "return" => list.Flying ? list.Leave() : "No game camera is flying: camera op fly first.",
            _ => throw new ArgumentException($"Unknown op '{op}': create, create_free, clone, select, delete, rename, lock, cycle, fly or return."),
        };
        if (why != null)
            throw new ArgumentException(why);
        return op switch
        {
            "create" or "create_free" or "clone" or "select" or "cycle" => $"Camera {op}: {list.Current.Name} (id {list.Current.Id}) is current.",
            "fly" => $"Camera {list.Current.Name} (id {list.Current.Id}) flies.",
            "return" => $"Camera {list.Current.Name} (id {list.Current.Id}) is returning as a game camera.",
            "delete" => $"Deleted camera {camera.Id}; {list.Current.Name} is current.",
            "rename" => $"Camera {camera.Id} is {camera.Name}.",
            _ => $"Camera {camera.Id} is {(camera.Locked ? "locked" : "unlocked")}.",
        };
    }

    private static CameraProperty CameraPropertyOf(string name) => CameraProperties.TryGetValue(name, out var property)
        ? property
        : throw new ArgumentException($"Unknown property '{name}': {string.Join(", ", CameraProperties.Keys)}.");

    /// <summary>One property set through the camera control, the value in the game's units. Why not, or null. Framework thread.</summary>
    private string? CameraSet(CameraControl control, CameraProperty property, JsonNode? value)
    {
        return property switch
        {
            CameraProperty.Angle => control.SetAngle(CameraPairOf(value)),
            CameraProperty.Pan => control.SetPan(CameraPairOf(value)),
            CameraProperty.Distance => control.SetDistance(CameraNumberOf(value)),
            CameraProperty.Zoom => control.SetZoom(CameraNumberOf(value)),
            CameraProperty.Roll => control.SetRoll(CameraNumberOf(value)),
            CameraProperty.Portrait => control.SetPortrait(CameraFlagOf(value)),
            CameraProperty.Offset => control.SetOffset(CameraVectorOf(value)),
            // "current" fixes the camera where it is shown now, as the editor's lock does; null lets it follow the game's again.
            CameraProperty.Fixed => value is null ? control.SetFixed(null)
                : value is JsonValue text && text.TryGetValue<string>(out var word) && word == "current"
                    ? CameraState.Scene(CameraState.ActiveAddress()) is { } scene ? control.FixHere(scene.Position) : CameraControl.Unreadable
                    : control.SetFixed(CameraVectorOf(value)),
            CameraProperty.DelimitDistance => control.SetDelimitDistance(CameraFlagOf(value)),
            CameraProperty.DelimitPitch => control.SetDelimitPitch(CameraFlagOf(value)),
            CameraProperty.Collision => control.SetCollision(CameraFlagOf(value)),
            // A tracked actor by object index, or null for the game's target.
            CameraProperty.Orbit => control.SetOrbit(value is null ? null
                : session.Tracker.Find((int)CameraNumberOf(value)) is { } actor ? new ActorId(actor.ObjectIndex, actor.Address)
                : throw new ArgumentException($"No tracked actor at index {value}.")),
            CameraProperty.Tracking => throw new ArgumentException("Set the tracked bones with action track."),
            // true or false, or a height in metres (on).
            CameraProperty.Ortho => value is JsonValue number && number.TryGetValue<float>(out var height) ? control.SetOrtho(true, height) : control.SetOrtho(CameraFlagOf(value)),
            _ => throw new ArgumentException($"Unknown property {property}."),
        };
    }

    /// <summary>
    /// ortho: on (true or false; default true when a height is given) and height (metres, held inside 0.2..30; without it, on starts from the
    /// height the view shows now). One undo step. The message; refused with why. Framework thread.
    /// </summary>
    private string OrthoAction(JsonObject arguments)
    {
        bool? on = arguments["on"] is JsonValue flag && flag.TryGetValue<bool>(out var given) ? given : null;
        var height = CameraFloat(arguments, "height");
        if (on == null && height == null)
            throw new ArgumentException("Give on (true or false), height (metres), or both.");
        CameraEdit(control => control.SetOrtho(on ?? true, height));
        var setup = session.CameraControl.Setup;
        return setup.Ortho ? $"The camera is orthographic, {Round(setup.OrthoHeight)} m high." : "The camera is perspective.";
    }

    /// <summary>lens's reply: the focal length asked for, the camera's FoV now (vertical, FoV plus offset) and its focal length, and the note.</summary>
    private JsonObject LensNode(float focal, bool keep, string? note)
    {
        var live = session.CameraControl.Live;
        var total = live is { } now ? now.FoV + now.Zoom : (float?)null;
        return new JsonObject
        {
            ["requested"] = Round(focal),
            ["keepFraming"] = keep,
            ["note"] = note,
            ["fovDegrees"] = total is { } fov ? Round(fov * 180 / MathF.PI) : null,
            ["focal"] = total is { } shown ? Round(CameraLens.Focal(shown)) : null,
            ["distance"] = live is { } at ? Round(at.Distance) : null,
        };
    }

    /// <summary>
    /// guides_set: each field of <paramref name="given"/> set on the guide settings (show, thirds, golden, spiral, spiral_orientation 0 to 3 or
    /// "next", centre, diagonals, aspect by name, colour [r, g, b] 0 to 1, line_opacity and mask_opacity 0 to 1), then saved, which the settings
    /// hold skips. The message; refused with why. Framework thread.
    /// </summary>
    private string GuidesSet(JsonObject? given)
    {
        if (given == null || given.Count == 0)
            throw new ArgumentException("Give guides: an object with show, thirds, golden, spiral, spiral_orientation, centre, diagonals, aspect, colour, line_opacity or mask_opacity.");
        var guides = freeKeys.Guides;
        var settings = guides.Settings;
        foreach (var (name, value) in given)
        {
            switch (name)
            {
                case "show":
                    settings.Show = CameraFlagOf(value);
                    break;
                case "thirds":
                    settings.Thirds = CameraFlagOf(value);
                    break;
                case "golden":
                    settings.Golden = CameraFlagOf(value);
                    break;
                case "spiral":
                    settings.Spiral = CameraFlagOf(value);
                    break;
                case "centre":
                    settings.Centre = CameraFlagOf(value);
                    break;
                case "diagonals":
                    settings.Diagonals = CameraFlagOf(value);
                    break;
                case "spiral_orientation":
                    settings.SpiralOrientation = value is JsonValue word && word.TryGetValue<string>(out var text) && text == "next"
                        ? (settings.SpiralOrientation + 1) & 3
                        : Math.Clamp((int)CameraNumberOf(value), 0, 3);
                    break;
                case "aspect":
                    var aspect = value is JsonValue named && named.TryGetValue<string>(out var ratio) ? Array.FindIndex(CompositionGuides.AspectNames, entry => entry.Equals(ratio, StringComparison.OrdinalIgnoreCase)) : -1;
                    settings.Aspect = aspect >= 0 ? (GuideAspect)aspect : throw new ArgumentException($"aspect: {string.Join(", ", CompositionGuides.AspectNames)}.");
                    break;
                case "colour":
                    settings.Colour = Vector3.Clamp(CameraVectorOf(value), Vector3.Zero, Vector3.One);
                    break;
                case "line_opacity":
                    settings.LineOpacity = Math.Clamp(CameraNumberOf(value), 0, 1);
                    break;
                case "mask_opacity":
                    settings.MaskOpacity = Math.Clamp(CameraNumberOf(value), 0, 1);
                    break;
                default:
                    throw new ArgumentException($"Unknown guide setting '{name}'.");
            }
        }
        guides.Save();
        return settings.Show ? "The guides are shown." : "The guides are hidden.";
    }

    /// <summary>
    /// The guides: their settings, the toggle key, whether the overlay draws them and the frame it last did, the view's size, the mask's frame and
    /// bands, and the count of lines and spiral points the overlay draws for it. Framework thread.
    /// </summary>
    private JsonObject GuidesNode(string? message)
    {
        var settings = freeKeys.Guides.Settings;
        var view = ImGui.GetMainViewport().Size;
        var frame = CompositionGuides.Frame(view, settings.Aspect);
        return new JsonObject
        {
            ["message"] = message,
            ["settingsHeld"] = this.settings.Held,
            ["show"] = settings.Show,
            ["thirds"] = settings.Thirds,
            ["golden"] = settings.Golden,
            ["spiral"] = settings.Spiral,
            ["spiralOrientation"] = settings.SpiralOrientation,
            ["centre"] = settings.Centre,
            ["diagonals"] = settings.Diagonals,
            ["aspect"] = CompositionGuides.AspectNames[Math.Clamp((int)settings.Aspect, 0, CompositionGuides.AspectNames.Length - 1)],
            ["colour"] = Vector(settings.Colour),
            ["lineOpacity"] = Round(settings.LineOpacity),
            ["maskOpacity"] = Round(settings.MaskOpacity),
            ["key"] = Hotkeys.Describe(editor.HotkeyOf(HotkeyAction.ToggleGuides), key => ((Dalamud.Game.ClientState.Keys.VirtualKey)key).ToString()),
            ["wanted"] = overlay.GuidesWanted,
            ["drawnFrame"] = overlay.GuidesDrawnFrame,
            ["frameNow"] = ImGui.GetFrameCount(),
            ["view"] = Pair(view),
            ["frame"] = frame is { } shown ? new JsonObject { ["min"] = Pair(shown.Min), ["max"] = Pair(shown.Max) } : null,
            ["maskBands"] = frame is { } masked ? CompositionGuides.Mask(view, masked).Count : 0,
            ["lines"] = frame is { } lined ? CompositionGuides.Lines(lined, settings).Count : 0,
            ["spiralPoints"] = frame is { } turned && settings.Spiral ? CompositionGuides.Spiral(turned, settings.SpiralOrientation).Length : 0,
        };
    }

    /// <summary>
    /// track: mode none, aim or follow, or clear; index (an actor's object index) and bones (body bone names) when given, else the bones tracked
    /// now with the new mode (as the editor's mode list), else the posed actor and its selected bones. One undo step. The message; refused with why.
    /// Framework thread.
    /// </summary>
    private string TrackAction(JsonObject arguments)
    {
        var mode = String(arguments, "mode")?.ToLowerInvariant() ?? throw new ArgumentException("Give the mode: none, aim, follow or clear.");
        if (mode == "clear")
        {
            CameraEdit(control => control.SetTracking(null));
            return "The camera tracks no bones.";
        }
        var next = mode switch
        {
            "none" => CameraTrackMode.None,
            "aim" => CameraTrackMode.Aim,
            "follow" => CameraTrackMode.Follow,
            _ => throw new ArgumentException($"mode: none, aim, follow or clear, not '{mode}'."),
        };
        var index = Int(arguments, "index");
        string[]? named = arguments["bones"] is JsonArray list ? [.. list.Select(bone => bone?.GetValue<string>() ?? string.Empty)] : null;
        CameraTrack track;
        if (index != null || named != null)
        {
            var pose = index is { } wanted
                ? session.Tracker.Find(wanted) ?? throw new ArgumentException($"Object {wanted} isn't a tracked actor.")
                : editor.Actor ?? throw new ArgumentException("Give index, or pick an actor in the list.");
            var picked = editor.Actor?.ObjectIndex == pose.ObjectIndex && editor.Slot == SkeletonSlot.Body && editor.Selection.Count > 0 ? editor.Selection.Bones.ToArray() : null;
            track = new CameraTrack(next, new ActorId(pose.ObjectIndex, pose.Address),
                named ?? picked ?? throw new ArgumentException("Give bones, or select some of the actor's body bones in the pose editor."));
        }
        else if (session.CameraControl.Setup.Track is { } now)
            track = now with { Mode = next };
        else
            track = CameraPanel.TrackChoice(editor, out var why) is { } choice
                ? new CameraTrack(next, choice.Actor, choice.Bones)
                : throw new ArgumentException($"{why} Or give index and bones.");
        CameraEdit(control => control.SetTracking(track));
        return $"The camera tracks {string.Join(", ", track.Bones)} of object {track.Actor.ObjectIndex} ({track.Mode}).";
    }

    /// <summary>Tracked bones: the mode, the actor and the bones; null for none.</summary>
    private JsonObject? TrackNode(CameraTrack? track) => track is { } tracked ? new JsonObject
    {
        ["mode"] = tracked.Mode.ToString(),
        ["actor"] = OrbitNode(tracked.Actor),
        ["bones"] = new JsonArray([.. tracked.Bones.Select(bone => (JsonNode)bone)]),
    } : null;

    /// <summary>
    /// The tracking the update hook runs: the point at the camera's last update, whether that update wrote, its writes so far and Follow's
    /// offset kept (rest); null without.
    /// </summary>
    private static JsonObject? TrackingNode(CameraTracking? tracking) => tracking is { } live ? new JsonObject
    {
        ["mode"] = live.Track.Mode.ToString(),
        ["point"] = live.Point is { } point ? Vector(point) : null,
        ["wrote"] = live.Wrote,
        ["writes"] = live.Writes,
        ["rest"] = live.Rest is { } rest ? Vector(rest) : null,
    } : null;

    /// <summary>One free camera property set through the camera control. Why not, or null. Framework thread.</summary>
    private static string? FreeSet(CameraControl control, string name, JsonNode? value)
    {
        if (control.Flight is not { } flight)
            return CameraControl.NotFlying;
        return name switch
        {
            "speed" => control.SetFreeSpeed(CameraNumberOf(value)),
            "move2d" => control.SetMove2D(CameraFlagOf(value)),
            "moves" => control.SetFreeMoves(CameraFlagOf(value)),
            "position" => control.SetFreePose(flight.Pose with { Position = CameraVectorOf(value) }),
            "look" => CameraPairOf(value) is var look ? control.SetFreePose(flight.Pose with { Yaw = look.X, Pitch = look.Y }) : null,
            _ => throw new ArgumentException($"Unknown property '{name}'."),
        };
    }

    /// <summary>
    /// fly: the keys' step with a set input for a set time, on real frames (<see cref="FreeCameraKeys.Fly"/>); the pose before and after, how far
    /// it went and how far the speed says it should have.
    /// </summary>
    private JsonNode FlyAction(JsonObject arguments, IReadOnlyList<CameraScan> scans)
    {
        var direction = arguments["direction"] switch
        {
            JsonValue word when word.TryGetValue<string>(out var text) => FlyDirections.TryGetValue(text, out var named)
                ? named
                : throw new ArgumentException($"direction: {string.Join(", ", FlyDirections.Keys)} or [forward, right, up]."),
            JsonArray array => CameraVectorOf(array),
            null => throw new ArgumentException($"Give the direction: {string.Join(", ", FlyDirections.Keys)} or [forward, right, up]."),
            _ => throw new ArgumentException("direction: a name or [forward, right, up]."),
        };
        var seconds = Math.Clamp(CameraFloat(arguments, "seconds") ?? 1, 0, 10);
        var speed = CameraFloat(arguments, "speed");
        var input = new FreeInput(direction.X, direction.Y, direction.Z, Bool(arguments, "fast"), Bool(arguments, "slow"));
        var start = OnFramework(() =>
        {
            if (session.CameraControl.Flight is not { } flight)
                throw new ArgumentException("No camera flies: camera op create_free or fly, or select a free camera, first.");
            if (!freeKeys.Flying)
                throw new ArgumentException("The free camera can't move now (outside GPose, the update hook off, or the camera not settable).");
            freeKeys.TakeFinished();
            freeKeys.Fly(input, speed, seconds);
            return (flight.Pose, Speed: speed is { } given ? FreeCameraMotion.ClampSpeed(given) : flight.Speed);
        });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        (double Done, int Frames)? done = null;
        while (done == null && clock.Elapsed.TotalSeconds < seconds + 10)
        {
            framework.DelayTicks(1).GetAwaiter().GetResult();
            done = OnFramework(freeKeys.TakeFinished);
        }
        return OnFramework(() =>
        {
            var flight = session.CameraControl.Flight;
            var after = flight?.Pose;
            // The same step from the pose before, so a diagonal held by the length limit or a locked camera expects what the step does.
            float? expected = done is { } finished && flight != null
                ? flight.Locked || !flight.Moves ? 0
                : Vector3.Distance(FreeCameraMotion.Step(start.Pose, input, start.Speed, (float)finished.Done, flight.Move2D, flight.Quarters).Position, start.Pose.Position)
                : null;
            var node = CameraNode(scans, done == null ? "The fly didn't end in time." : "Flew.");
            node["fly"] = new JsonObject
            {
                ["before"] = PoseNode(start.Pose),
                ["after"] = after is { } pose ? PoseNode(pose) : null,
                ["moved"] = after is { } moved ? Round(Vector3.Distance(start.Pose.Position, moved.Position)) : null,
                ["expected"] = expected is { } far ? Round(far) : null,
                ["locked"] = flight?.Locked,
                ["moves"] = flight?.Moves,
                ["speed"] = Round(start.Speed),
                ["seconds"] = done is { } timed ? Math.Round(timed.Done, 5) : null,
                ["frames"] = done?.Frames,
            };
            return (JsonNode)node;
        });
    }

    /// <summary>turn: the game's angles moved before its next update (<see cref="FreeFlight.Nudge"/>); the pose before and after two frames.</summary>
    private JsonNode TurnAction(JsonObject arguments, IReadOnlyList<CameraScan> scans)
    {
        var yaw = CameraFloat(arguments, "yaw") ?? 0;
        var pitch = CameraFloat(arguments, "pitch") ?? 0;
        if (!float.IsFinite(yaw) || !float.IsFinite(pitch))
            throw new ArgumentException(CameraControl.NotFinite);
        var before = OnFramework(() =>
        {
            if (session.CameraControl.Flight is not { } flight)
                throw new ArgumentException("No camera flies: camera op create_free or fly, or select a free camera, first.");
            flight.Nudge(yaw, pitch);
            return (flight.Pose, Game: session.CameraControl.Live);
        });
        framework.DelayTicks(2).GetAwaiter().GetResult();
        return OnFramework(() =>
        {
            var flight = session.CameraControl.Flight;
            var now = session.CameraControl.Live;
            var node = CameraNode(scans, $"Turned the game camera by ({Round(yaw)}, {Round(pitch)}).");
            node["turn"] = new JsonObject
            {
                ["before"] = PoseNode(before.Pose),
                ["after"] = flight != null ? PoseNode(flight.Pose) : null,
                ["yawChange"] = flight != null ? Round(CameraMaths.Wrap(flight.Pose.Yaw - before.Pose.Yaw)) : null,
                ["pitchChange"] = flight != null ? Round(flight.Pose.Pitch - before.Pose.Pitch) : null,
                ["quarters"] = flight?.Quarters,
                ["gameBefore"] = before.Game is { } was ? Pair(new Vector2(was.DirH, was.DirV)) : null,
                ["gameAfter"] = now is { } game ? Pair(new Vector2(game.DirH, game.DirV)) : null,
            };
            return (JsonNode)node;
        });
    }

    /// <summary>
    /// probe: for some frames, the view the free camera wrote against the view matrix the game rendered (open check 7: does the up vector roll
    /// the picture, and which way). Reads only.
    /// </summary>
    private JsonNode ProbeAction(JsonObject arguments, IReadOnlyList<CameraScan> scans)
    {
        var frames = Math.Clamp(Int(arguments, "frames") ?? 10, 1, 300);
        double eyeMax = 0, forwardMax = 0, upMax = 0, rollMax = 0;
        var written = 0;
        JsonObject? last = null;
        for (var frame = 0; frame < frames; frame++)
        {
            if (frame > 0)
                framework.DelayTicks(1).GetAwaiter().GetResult();
            if (OnFramework(ProbeFrame) is not { } sample)
                continue;
            written++;
            eyeMax = Math.Max(eyeMax, sample.Eye);
            forwardMax = Math.Max(forwardMax, sample.Forward);
            upMax = Math.Max(upMax, sample.Up);
            rollMax = Math.Max(rollMax, Math.Abs(CameraMaths.Wrap(sample.Rendered - sample.Requested)));
            last = sample.Node;
        }
        return OnFramework(() =>
        {
            var node = CameraNode(scans, written == 0 ? "No free camera view was written while probing." : $"Probed {written} of {frames} frames.");
            node["probe"] = new JsonObject
            {
                ["frames"] = frames,
                ["written"] = written,
                ["eyeErrorMax"] = Math.Round(eyeMax, 5),
                ["forwardErrorMax"] = Math.Round(forwardMax, 5),
                ["upErrorMax"] = Math.Round(upMax, 5),
                ["rollErrorMax"] = Math.Round(rollMax, 5),
                ["last"] = last,
            };
            return (JsonNode)node;
        });
    }

    /// <summary>One frame of probe: the free camera's last written view against the view matrix now; null without a flight, a write or a matrix.</summary>
    private (double Eye, double Forward, double Up, float Requested, float Rendered, JsonObject Node)? ProbeFrame()
    {
        if (session.CameraControl.Flight is not { Written: { } scene } flight || GameCamera.Read() is not { } camera)
            return null;
        var view = camera.View;
        if (GameCamera.Position(view) is not { } eye)
            return null;
        // System.Numerics' right-handed look-at: the view's third column is the eye's back, its second its up.
        var forward = Vector3.Normalize(-new Vector3(view.M13, view.M23, view.M33));
        var up = Vector3.Normalize(new Vector3(view.M12, view.M22, view.M32));
        var wantForward = Vector3.Normalize(scene.LookAt - scene.Position);
        var wantUp = Vector3.Normalize(scene.Up);
        // Each roll against the pose's own unrolled up and right: up cos r - right sin r.
        var pose = flight.Pose;
        float RollOf(Vector3 vector) => MathF.Atan2(-Vector3.Dot(vector, FreeCameraMotion.Right(pose)), Vector3.Dot(vector, FreeCameraMotion.Up(pose)));
        var requested = RollOf(wantUp);
        var rendered = RollOf(up);
        var eyeError = Vector3.Distance(eye, scene.Position);
        var forwardError = MathF.Acos(Math.Clamp(Vector3.Dot(forward, wantForward), -1, 1));
        var upError = MathF.Acos(Math.Clamp(Vector3.Dot(up, wantUp), -1, 1));
        var node = new JsonObject
        {
            ["written"] = SceneNode(scene),
            ["eye"] = Vector(eye),
            ["forward"] = Vector(forward),
            ["up"] = Vector(up),
            ["eyeError"] = Round(eyeError),
            ["forwardError"] = Round(forwardError),
            ["upError"] = Round(upError),
            ["requestedRoll"] = Round(requested),
            ["renderedRoll"] = Round(rendered),
            ["userRoll"] = Round(flight.Roll),
            ["portrait"] = flight.Portrait,
        };
        return (eyeError, forwardError, upError, requested, rendered, node);
    }

    /// <summary>
    /// xcp: the cutscene camera's load, play, pause, stop and seek through the same calls the camera editor uses (replying as get two frames later),
    /// and sample, the keyframes at a time with no playback. loop, scale, offset, fov and base are applied first.
    /// </summary>
    private JsonNode XcpAction(JsonObject arguments, IReadOnlyList<CameraScan> scans)
    {
        var op = String(arguments, "op") ?? throw new ArgumentException("Give the op: load, play, pause, stop, seek or sample.");
        var path = op == "load" ? String(arguments, "path") ?? throw new ArgumentException("load: give the path of an .xcp file.") : null;
        var message = OnFramework(() =>
        {
            XcpOptions(arguments);
            var player = session.Cutscene;
            switch (op)
            {
                case "load":
                    // The same load as the editor's; the folder isn't remembered.
                    return cutscene.Load(path!, remember: false) is { } refused ? throw new ArgumentException(refused)
                        : $"Loaded {player.FileName}: {player.Path!.Keys.Count} keyframes, {Math.Round(player.Path.Duration, 5)} s.";
                case "play":
                    return cutscene.Play() is { } notPlayed ? throw new ArgumentException(notPlayed) : "Playing.";
                case "pause":
                    return cutscene.Pause() is { } notPaused ? throw new ArgumentException(notPaused) : "Paused.";
                case "stop":
                    cutscene.Stop();
                    return "Stopped.";
                case "seek":
                    var time = CameraFloat(arguments, "time") ?? throw new ArgumentException("seek: give the time in seconds.");
                    return cutscene.Seek(time) is { } notSought ? throw new ArgumentException(notSought) : $"At {Round((float)player.Time)} s.";
                case "sample":
                    return null;
                default:
                    throw new ArgumentException($"Unknown op '{op}': load, play, pause, stop, seek or sample.");
            }
        });
        if (op == "sample")
            return OnFramework(() => XcpSample(arguments));
        framework.DelayTicks(2).GetAwaiter().GetResult();
        return OnFramework(() => (JsonNode)CameraNode(scans, message));
    }

    /// <summary>xcp's loop, scale, offset, fov and base, each only when given. A refusal throws. Framework thread.</summary>
    private void XcpOptions(JsonObject arguments)
    {
        var settings = session.Cutscene.Settings;
        if (arguments["loop"] is JsonValue loop && loop.TryGetValue<bool>(out var looped))
            settings = settings with { Loop = looped };
        if (arguments["fov"] is JsonValue fov && fov.TryGetValue<bool>(out var withFoV))
            settings = settings with { FoV = withFoV };
        if (arguments.ContainsKey("scale"))
            settings = settings with { Scale = arguments["scale"] is JsonValue one ? new Vector3(CameraNumberOf(one)) : CameraVectorOf(arguments["scale"]) };
        if (arguments.ContainsKey("offset"))
            settings = settings with { Offset = CameraVectorOf(arguments["offset"]) };
        if (session.Cutscene.SetSettings(settings) is { } why)
            throw new ArgumentException(why);
        if (arguments.ContainsKey("base"))
            cutscene.BaseActor = arguments["base"] is null ? null
                : session.Tracker.Find((int)CameraNumberOf(arguments["base"])) is { } actor ? new ActorId(actor.ObjectIndex, actor.Address)
                : throw new ArgumentException($"No tracked actor at index {arguments["base"]}.");
    }

    /// <summary>sample: the keyframes at a time with no playback, placed on the playback's base (else the base actor's now). Framework thread.</summary>
    private JsonObject XcpSample(JsonObject arguments)
    {
        var player = session.Cutscene;
        if (player.Path is not { } path)
            throw new ArgumentException(CutscenePlayer.NoFile);
        var asked = CameraFloat(arguments, "time") ?? 0;
        var time = CutsceneMaths.Wrap(asked, path.Duration, player.Settings.Loop);
        var (index, blend) = CutsceneMaths.Frame(path, time);
        var key = CutsceneMaths.Sample(path, time);
        var origin = player.Base ?? cutscene.Base().Base;
        var node = new JsonObject
        {
            ["time"] = Math.Round(time, 5),
            ["index"] = index,
            ["blend"] = Round(blend),
            ["raw"] = new JsonObject { ["position"] = Vector(key.Position), ["rotation"] = QuaternionNode(key.Rotation), ["fov"] = Round(key.FoV) },
            ["settings"] = XcpSettingsNode(player.Settings),
            ["base"] = origin is { } placed ? XcpBaseNode(placed) : null,
        };
        if (origin is { } at)
        {
            var (position, rotation) = CutsceneMaths.Place(key, player.Settings, at);
            node["placed"] = new JsonObject { ["position"] = Vector(position), ["rotation"] = QuaternionNode(rotation) };
            node["view"] = MatrixNode(CutsceneMaths.View(position, rotation));
        }
        if (session.CameraControl.Live is { } live)
        {
            var (min, max) = CameraMaths.ZoomRange(live.FoV);
            node["zoom"] = player.Settings.FoV ? Round(CameraMaths.Clamp(CutsceneMaths.Zoom(key.FoV, live.FoV), min, max)) : null;
        }
        return node;
    }

    /// <summary>get's cutscene: the file, the playback, its settings and base, and the view handed over against the view shown. Framework thread.</summary>
    private JsonObject CutsceneNode()
    {
        var player = session.Cutscene;
        var hooks = session.CameraHooks;
        var view = player.View;
        return new JsonObject
        {
            ["file"] = player.FileName,
            ["path"] = cutscene.FilePath,
            ["keyframes"] = player.Path?.Keys.Count,
            ["duration"] = player.Path is { } path ? Math.Round(path.Duration, 5) : null,
            ["state"] = player.State.ToString(),
            ["time"] = Math.Round(player.Time, 5),
            ["frame"] = player.Frame?.Index,
            ["blend"] = player.Frame is { } frame ? Round(frame.Blend) : null,
            ["settings"] = XcpSettingsNode(player.Settings),
            ["base"] = player.Base is { } origin ? XcpBaseNode(origin) : null,
            ["baseActor"] = cutscene.BaseActor?.ObjectIndex,
            ["note"] = player.Note,
            ["problem"] = cutscene.Problem,
            ["cutsceneProblem"] = hooks.CutsceneProblem,
            ["hideWindows"] = cutscene.HideWindows,
            ["hiding"] = cutscene.Hiding,
            ["sceneViewOn"] = hooks.SceneViewOn,
            ["matrixLoad"] = hooks.MatrixLoadScan.Offset is { } load ? Hex(load) : null,
            ["matrixLoadProblem"] = hooks.MatrixLoadProblem,
            ["writes"] = view?.Writes,
            ["published"] = view?.Frame is { } published ? MatrixNode(published.View) : null,
            ["publishedTime"] = view?.Frame is { } at ? Math.Round(at.Time, 5) : null,
            ["rendered"] = GameCamera.Read() is { } camera ? MatrixNode(camera.View) : null,
        };
    }

    private static JsonObject XcpSettingsNode(CutsceneSettings settings) => new()
    {
        ["scale"] = Vector(settings.Scale),
        ["offset"] = Vector(settings.Offset),
        ["loop"] = settings.Loop,
        ["fov"] = settings.FoV,
    };

    private static JsonObject XcpBaseNode(CutsceneBase origin) => new()
    {
        ["position"] = Vector(origin.Position),
        ["rotation"] = QuaternionNode(origin.Rotation),
    };

    private static JsonArray QuaternionNode(Quaternion value) => new(Round(value.X), Round(value.Y), Round(value.Z), Round(value.W));

    /// <summary>
    /// A flown game camera's placement: the pose it settles at, the updates measured, the look's yaw and pitch errors at the last one (radians),
    /// how far the offset moved then (metres), the offset in the world's axes and in the camera's own (what the setup takes), whether a turn was
    /// held at the pitch limits, and whether it is done or gave up.
    /// </summary>
    private static JsonObject PlacementNode(CameraPlacement placement) => new()
    {
        ["target"] = PoseNode(placement.Target),
        ["frames"] = placement.Frames,
        ["yawError"] = Round(placement.YawError),
        ["pitchError"] = Round(placement.PitchError),
        ["moved"] = Round(placement.Moved),
        ["offset"] = Vector(placement.Offset),
        ["local"] = Vector(placement.Local),
        ["blocked"] = placement.Blocked,
        ["done"] = placement.Done,
        ["gaveUp"] = placement.GaveUp,
    };

    private static JsonObject PoseNode(FreePose pose) => new()
    {
        ["position"] = Vector(pose.Position),
        ["yaw"] = Round(pose.Yaw),
        ["pitch"] = Round(pose.Pitch),
    };

    private static JsonObject SceneNode(CameraScene scene) => new()
    {
        ["position"] = Vector(scene.Position),
        ["lookAt"] = Vector(scene.LookAt),
        ["up"] = Vector(scene.Up),
    };

    private static JsonObject FreeStateNode(FreeState state) => new()
    {
        ["pose"] = PoseNode(state.Pose),
        ["speed"] = Round(state.Speed),
        ["move2d"] = state.Move2D,
        ["moves"] = state.Moves,
    };

    private static float? CameraFloat(JsonObject arguments, string name) =>
        arguments[name] is JsonValue number && number.TryGetValue<float>(out var result) ? result : null;

    private static float CameraNumberOf(JsonNode? value) =>
        value is JsonValue number && number.TryGetValue<float>(out var result) ? result : throw new ArgumentException("value: give a number.");

    private static bool CameraFlagOf(JsonNode? value) =>
        value is JsonValue flag && flag.TryGetValue<bool>(out var result) ? result : throw new ArgumentException("value: give true or false.");

    private static Vector2 CameraPairOf(JsonNode? value) => value is JsonArray { Count: 2 } array
        ? new Vector2(CameraNumberOf(array[0]), CameraNumberOf(array[1]))
        : throw new ArgumentException("value: give two numbers.");

    private static Vector3 CameraVectorOf(JsonNode? value) => value is JsonArray { Count: 3 } array
        ? new Vector3(CameraNumberOf(array[0]), CameraNumberOf(array[1]), CameraNumberOf(array[2]))
        : throw new ArgumentException("value: give three numbers.");

    private JsonObject CameraNode(IReadOnlyList<CameraScan> scans, string? message)
    {
        var hooks = session.CameraHooks;
        var baseline = session.CameraBaseline;
        var control = session.CameraControl;
        var snapshot = session.CameraState.Snapshot();
        var activeUpdate = snapshot?.Update ?? 0;
        var brio = scans[0].Scan.Offset;
        var ktisis = scans[1].Scan.Offset;
        var calls = hooks.UpdateCalls;
        var orbitCalls = hooks.OrbitCalls;
        var setup = control.Setup;
        var plan = hooks.Plan;
        var list = session.Cameras;
        return new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["camera"] = snapshot is { } camera ? new JsonObject
            {
                ["activeIndex"] = camera.ActiveIndex,
                ["previousIndex"] = camera.PreviousIndex,
                ["address"] = Hex(camera.Address),
                ["values"] = CameraValuesNode(camera.Values),
                ["minFoV"] = Finite(camera.MinFoV),
                ["maxFoV"] = Finite(camera.MaxFoV),
                ["zoomMode"] = camera.ZoomMode,
                ["renderFoV"] = camera.RenderFoV is { } fov ? Finite(fov) : null,
                ["renderFoV2"] = camera.RenderFoV2 is { } fov2 ? Finite(fov2) : null,
                ["virtualTable"] = Hex(hooks.Rva(camera.VirtualTable)),
                ["update"] = Hex(hooks.Rva(camera.Update)),
                ["scene"] = CameraState.Scene(camera.Address) is { } scene ? new JsonObject
                {
                    ["position"] = Vector(scene.Position),
                    ["lookAt"] = Vector(scene.LookAt),
                } : null,
            } : null,
            ["control"] = new JsonObject
            {
                ["problem"] = control.Problem,
                ["offset"] = Vector(setup.Offset),
                ["fixed"] = setup.Fixed is { } at ? Vector(at) : null,
                ["delimitDistance"] = setup.DelimitDistance,
                ["delimitPitch"] = setup.DelimitPitch,
                ["collision"] = !setup.NoCollision,
                ["portrait"] = setup.Portrait,
                ["orbit"] = OrbitNode(setup.Orbit),
                ["tracking"] = TrackNode(setup.Track),
                ["ortho"] = setup.Ortho,
                ["orthoHeight"] = setup.Ortho ? Finite(setup.OrthoHeight) : null,
                ["roll"] = snapshot is { } rolled ? Finite(CameraMaths.UserRoll(rolled.Values.Roll, setup.Portrait)) : null,
                ["zoomRange"] = snapshot is { } ranged ? Pair(new Vector2(CameraMaths.ZoomRange(ranged.Values.FoV).Min, CameraMaths.ZoomRange(ranged.Values.FoV).Max)) : null,
                ["changed"] = new JsonArray([.. CameraProperties.Where(pair => control.Changed(pair.Value)).Select(pair => (JsonNode)pair.Key)]),
                // A flown game camera settling back, null otherwise.
                ["placement"] = control.Placement is { } placement ? PlacementNode(placement) : null,
                // What the hooks' detours follow, and whether each hook is on.
                ["plan"] = new JsonObject
                {
                    ["camera"] = Hex(plan.Camera),
                    ["needsUpdate"] = plan.NeedsUpdate,
                    ["needsCollision"] = plan.NeedsCollision,
                    ["pitch"] = plan.Pitch is { } pitch ? Pair(pitch) : null,
                    ["needsOrbit"] = plan.NeedsOrbit,
                    ["orbit"] = OrbitNode(plan.Orbit),
                    ["updateOn"] = hooks.UpdateOn,
                    ["collisionOn"] = hooks.CollisionOn,
                    ["orbitOn"] = hooks.OrbitOn,
                    ["flight"] = plan.Flight != null,
                    ["tracking"] = TrackingNode(plan.Tracking),
                    // The height the update hook holds, and its writes (each one a frame it found the game's switch or height not the plan's).
                    ["ortho"] = plan.Ortho is { } orthoHeight ? Finite(orthoHeight) : null,
                    ["orthoWrites"] = hooks.OrthoWrites,
                    ["needsSceneView"] = plan.NeedsSceneView,
                    ["sceneViewOn"] = hooks.SceneViewOn,
                    // A locked game camera's view held against the game's input, and the updates it undid (each one moved by the mouse or keys).
                    ["hold"] = plan.Hold is { } hold ? new JsonObject
                    {
                        ["angle"] = Pair(hold.View.Angle),
                        ["pan"] = Pair(hold.View.Pan),
                        ["distance"] = Finite(hold.View.Distance),
                        ["undone"] = hold.Undone,
                    } : null,
                    ["holdUndos"] = hooks.HoldUndos,
                },
            },
            // The free camera flying the game camera (P5.4), null unless one flies.
            ["free"] = control.Flight is { } flight ? new JsonObject
            {
                ["pose"] = PoseNode(flight.Pose),
                ["speed"] = Round(flight.Speed),
                ["move2d"] = flight.Move2D,
                ["moves"] = flight.Moves,
                ["roll"] = Round(flight.Roll),
                ["portrait"] = flight.Portrait,
                ["locked"] = flight.Locked,
                ["flip"] = flight.Flip,
                ["quarters"] = flight.Quarters,
                ["held"] = Round(flight.Held),
                ["writes"] = flight.Writes,
                ["written"] = flight.Written is { } written ? SceneNode(written) : null,
                ["keysRunning"] = freeKeys.Running is { } running
                    ? new JsonObject { ["done"] = Math.Round(running.Done, 5), ["left"] = Math.Round(running.Left, 5), ["frames"] = running.Frames }
                    : null,
                ["keysProblem"] = freeKeys.Problem,
                ["flightProblem"] = hooks.FlightProblem,
            } : null,
            // The .xcp cutscene camera (P5.6).
            ["cutscene"] = CutsceneNode(),
            ["list"] = new JsonObject
            {
                ["current"] = list.Current.Id,
                // The current camera is a game camera flying (camera op fly), not yet returned.
                ["flying"] = list.Flying,
                ["editRefusal"] = list.EditRefusal,
                // The current camera's own undo history (P5.5).
                ["undo"] = list.History.UndoCount(list.Current.Id),
                ["redo"] = list.History.RedoCount(list.Current.Id),
                ["undoLimit"] = list.History.Limit,
                ["note"] = list.Note,
                ["cameras"] = new JsonArray([.. list.Cameras.Select(entry => (JsonNode)CameraEntryNode(list, entry))]),
            },
            // The orbit hook at the active camera's vf 18 (open check 10).
            ["orbit"] = new JsonObject
            {
                ["activeVf18"] = Hex(hooks.Rva(CameraState.ActiveTargetObject())),
                ["hooked"] = Hex(hooks.Rva(hooks.HookedOrbit)),
                ["activeIsHooked"] = hooks.HookedOrbit != 0 && CameraState.ActiveTargetObject() == hooks.HookedOrbit,
                ["on"] = hooks.OrbitOn,
                ["redirected"] = orbitCalls.Redirected,
                ["offThread"] = orbitCalls.OffThread,
                ["target"] = plan.Orbit is { } target ? session.Tracker.Resolve(target) is var address and not 0 ? Hex(address) : null : null,
            },
            ["cameras"] = new JsonArray([.. CameraState.Slots().Select(slot => (JsonNode)new JsonObject
            {
                ["index"] = slot.Index,
                ["address"] = Hex(slot.Address),
                ["active"] = snapshot is { } active && active.Address == slot.Address,
                ["virtualTable"] = Hex(hooks.Rva(slot.VirtualTable)),
                ["update"] = Hex(hooks.Rva(slot.Update)),
            })]),
            ["baseline"] = baseline.Values is { } values ? new JsonObject
            {
                ["address"] = Hex(baseline.Address),
                ["activeIsBaseline"] = snapshot?.Address == baseline.Address,
                ["values"] = CameraValuesNode(values),
            } : null,
            ["touched"] = new JsonArray([.. Enum.GetValues<CameraFields>()
                .Where(field => field is not (CameraFields.None or CameraFields.Ortho or CameraFields.All) && (baseline.Touched & field) != 0)
                .Select(field => (JsonNode)field.ToString())]),
            // The three candidates for the camera's update, against the active camera's vf 3 (open check 1).
            ["update"] = new JsonObject
            {
                ["activeVf3"] = Hex(hooks.Rva(activeUpdate)),
                ["hooked"] = Hex(hooks.Rva(hooks.HookedUpdate)),
                ["activeIsHooked"] = activeUpdate != 0 && activeUpdate == hooks.HookedUpdate,
                ["brio"] = brio is { } b ? Hex(b) : null,
                ["ktisis"] = ktisis is { } k ? Hex(k) : null,
                ["activeIsBrio"] = activeUpdate != 0 && brio is { } ab && hooks.Rva(activeUpdate) == ab,
                ["activeIsKtisis"] = activeUpdate != 0 && ktisis is { } ak && hooks.Rva(activeUpdate) == ak,
                ["activeCalls"] = calls.Active,
                ["otherCalls"] = calls.Other,
            },
            ["hooks"] = new JsonArray([.. new[]
            {
                (hooks.UpdateHook, (SignatureScan?)null),
                (hooks.SceneViewHook, hooks.SceneViewScan),
                (hooks.CollisionHook, hooks.CollisionScan),
                (hooks.OrbitHook, null),
            }.Select(pair => (JsonNode)new JsonObject
            {
                ["name"] = pair.Item1.Name,
                ["source"] = pair.Item1.Source,
                ["state"] = pair.Item1.State.ToString(),
                ["reason"] = pair.Item1.Reason,
                ["offset"] = Hex(pair.Item1.Offset),
                ["matches"] = pair.Item2?.Matches,
                ["totalCalls"] = pair.Item1.TotalCalls,
                ["callsLastFrame"] = pair.Item1.CallsLastFrame,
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
                ["expected"] = Hex(scan.Expected),
                ["asExpected"] = scan.Scan.Offset == scan.Expected,
                ["problem"] = scan.Scan.Problem,
            })]),
        };
    }

    /// <summary>An orbit target: its object index and address, whether the tracker still has it there, and the name the actor list shows.</summary>
    private JsonObject? OrbitNode(ActorId? orbit) => orbit is { } actor ? new JsonObject
    {
        ["index"] = actor.ObjectIndex,
        ["address"] = Hex(actor.Address),
        ["tracked"] = session.Tracker.Resolve(actor) != 0,
        ["name"] = session.Tracker.Find(actor.ObjectIndex) is { } found && found.Address == actor.Address ? session.Names.Shown(actor, found.Name) : null,
    } : null;

    /// <summary>One camera of the list with its saved values (the current one's as shown now, unless locked).</summary>
    private JsonObject CameraEntryNode(CameraList list, VirtualCamera camera)
    {
        var saved = camera.Kind == CameraKind.Default ? null : list.Saved(camera);
        return new JsonObject
        {
            ["id"] = camera.Id,
            ["name"] = camera.Name,
            ["kind"] = camera.Kind.ToString(),
            ["current"] = camera == list.Current,
            ["locked"] = camera.Locked,
            // A flown game camera: where it took off from, and where it settles back to (null while it still flies).
            ["flownFrom"] = camera.FlownFrom is { } from ? PoseNode(from) : null,
            ["placeAt"] = camera.PlaceAt is { } back ? PoseNode(back.Pose) : null,
            ["free"] = camera.Kind == CameraKind.Free ? FreeStateNode(list.SavedFree(camera)) : null,
            ["setup"] = saved is { Setup: var setup } ? new JsonObject
            {
                ["offset"] = Vector(setup.Offset),
                ["fixed"] = setup.Fixed is { } at ? Vector(at) : null,
                ["delimitDistance"] = setup.DelimitDistance,
                ["delimitPitch"] = setup.DelimitPitch,
                ["collision"] = !setup.NoCollision,
                ["portrait"] = setup.Portrait,
                ["orbit"] = OrbitNode(setup.Orbit),
                ["tracking"] = TrackNode(setup.Track),
                ["ortho"] = setup.Ortho,
                ["orthoHeight"] = setup.Ortho ? Finite(setup.OrthoHeight) : null,
            } : null,
            ["view"] = saved is { View: var view } ? new JsonObject
            {
                ["angle"] = Pair(view.Angle),
                ["pan"] = Pair(view.Pan),
                ["distance"] = Finite(view.Distance),
                ["zoom"] = Finite(view.Zoom),
                ["roll"] = Finite(view.Roll),
            } : null,
        };
    }

    private static JsonObject CameraValuesNode(CameraValues values) => new()
    {
        ["distance"] = Finite(values.Distance),
        ["interpDistance"] = Finite(values.InterpDistance),
        ["minDistance"] = Finite(values.MinDistance),
        ["maxDistance"] = Finite(values.MaxDistance),
        ["fov"] = Finite(values.FoV),
        ["dirH"] = Finite(values.DirH),
        ["dirV"] = Finite(values.DirV),
        ["dirVMin"] = Finite(values.DirVMin),
        ["dirVMax"] = Finite(values.DirVMax),
        ["zoom"] = Finite(values.Zoom),
        ["pan"] = Pair(values.Pan),
        ["roll"] = Finite(values.Roll),
        ["collide"] = Pair(values.Collide),
        // The render camera's (P9.9).
        ["isOrtho"] = values.IsOrtho,
        ["orthoHeight"] = Finite(values.OrthoHeight),
    };

    private static JsonArray Pair(Vector2 value) => new(Finite(value.X), Finite(value.Y));

    /// <summary>A float as a number, or as text when it isn't finite (JSON has no NaN; an unmeasured offset may read one).</summary>
    private static JsonNode? Finite(float value) => float.IsFinite(value) ? JsonValue.Create(Round(value)) : JsonValue.Create(value.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>An address or an offset from the game module in hex, as the other tools write them; null for 0.</summary>
    private static string? Hex(nint value) => value == 0 ? null : $"0x{value:X}";
}
