using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Windows;
using CsLightFalloffType = FFXIVClientStructs.FFXIV.Client.Graphics.Render.LightFalloffType;
using CsLightFlags = FFXIVClientStructs.FFXIV.Client.Graphics.Render.LightFlags;
using ResourceHandle = FFXIVClientStructs.FFXIV.Client.System.Resource.Handle.ResourceHandle;
using SceneLight = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Light;
using SceneWorld = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.World;

namespace InstantPose.Testing;

/// <summary>
/// The lights tool (P6.5a, P6.5b): the lights Instant Pose made and GPose's three camera lights, each with every <c>Render.Light</c> field by
/// ClientStructs' names, its virtual table check, <c>ObjectFlags</c>, visibility and parent (p6-map open check 9), and <c>GroupPoseModule</c>'s
/// two flags, read only (open check 10); a light made, set, cloned, moved to the camera, turned off or on, deleted, a camera light set or turned
/// off through the same <see cref="LightList"/> the light editor uses; probe reads a light's render values and visibility over some frames (open
/// check 12). World lights (P6.6a): world walks the world (read only, open check 11), import copies one and hides it, world_visible turns one
/// off without a copy or back on, and get reports each import with its original's state and each world light turned off. Presets (P6.7, through <see cref="LightPresetActions"/> as the editor): saved, deleted only in the store's
/// unsaved copy (release_settings drops it, so a test never writes <c>LightPresets.json</c>), loaded as a new light; record gives a light's
/// record, read only. attach and detach (P9.5) put a light on an actor's bone or take it off; each light reports its link. Textures (P9.7):
/// gobo_set gives a light made a texture through the same <see cref="LightList.SetGobo"/> the editor uses (update_render false skips the one
/// <c>UpdateRender</c> call, to find out whether the game makes it by itself), gobo_clear releases it, gobo_update calls <c>UpdateRender</c>
/// once, gobo_list lists Ktisis's textures with whether the game has each; each light made reports its texture handle, state and file, and get
/// the two texture signatures' scans.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: a change waits two frames, so the reply shows what the game holds then.</summary>
    private JsonNode LightsTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        switch (action)
        {
            case "get":
            {
                // The toggle's and the texture functions' scans, passes over the game's code, run here the first time, off the framework thread.
                var scan = session.LightGame.ToggleScan;
                _ = session.LightGame.TextureScan;
                _ = session.LightGame.CategoryScan;
                return OnFramework(() => LightsReply(arguments, null, false, scan));
            }
            case "spawn":
            {
                if (FixtureArgument(arguments) is { } fixture)
                {
                    var made = OnFramework(() =>
                    {
                        var (light, why) = session.Lights.Add(fixture);
                        return light ?? throw new ArgumentException(why);
                    });
                    return LightsChange(arguments, $"Made light {made.Id} ({made.Label}, the fixture {fixture.Name}) at the camera.", made.Id, null);
                }
                var shape = ShapeArgument(arguments["shape"]) ?? throw new ArgumentException("spawn: give shape, 1 to 4 or a name (WorldLight, PointLight, SpotLight, FlatLight), or fixture (a name fixtures lists).");
                var spawned = OnFramework(() =>
                {
                    var (light, why) = session.Lights.Add(shape);
                    return light ?? throw new ArgumentException(why);
                });
                return LightsChange(arguments, $"Made light {spawned.Id} ({spawned.Label}, {ShapeName(shape)}) at the camera.", spawned.Id, null);
            }
            case "set":
            {
                var fixture = FixtureArgument(arguments);
                var (values, fields) = fixture == null || arguments["values"] != null ? LightValuesArgument(arguments) : (default, LightFields.None);
                var (id, camera) = LightTarget(arguments);
                if (fixture != null && camera != null)
                    throw new ArgumentException("set: a fixture goes on a light Instant Pose made (id), not a camera light.");
                var message = OnFramework(() =>
                {
                    // The fixture first, then any values given over it.
                    if (fixture != null)
                        Refuse(session.HeldBy(InstantPose.Together.SceneKind.Light, id!.Value) ?? session.Lights.SetFixture(id.Value, fixture));
                    if (fields != LightFields.None)
                        Refuse(camera is { } index ? session.Lights.SetCamera(index, values, fields) : session.HeldBy(InstantPose.Together.SceneKind.Light, id!.Value) ?? session.Lights.Set(id.Value, values, fields));
                    return $"{(camera is { } slot ? LightList.CameraLabel(slot) : $"Light {id}")}: set {(fixture != null ? $"the fixture {fixture.Name}" : string.Empty)}"
                        + $"{(fixture != null && fields != LightFields.None ? ", then " : string.Empty)}{(fields != LightFields.None ? fields.ToString() : string.Empty)}.";
                });
                return LightsChange(arguments, message, id, camera);
            }
            case "fixtures":
                return new JsonObject
                {
                    ["fixtures"] = new JsonArray([.. LightFixtures.All.Select(fixture => (JsonNode)new JsonObject
                    {
                        ["name"] = fixture.Name,
                        ["shape"] = ShapeName(fixture.Shape),
                        ["values"] = LightValuesNode(fixture.Values()),
                    })]),
                };
            case "clone":
            {
                var (id, camera) = LightTarget(arguments);
                var made = OnFramework(() =>
                {
                    var (light, why) = camera is { } index ? session.Lights.CloneCamera(index) : session.Lights.Clone(id!.Value);
                    return light ?? throw new ArgumentException(why);
                });
                var source = camera is { } slot ? LightList.CameraLabel(slot) : $"light {id}";
                return LightsChange(arguments, $"Made light {made.Id} ({made.Label}), a clone of {source}.", made.Id, null);
            }
            case "move_to_camera":
            {
                var id = Int(arguments, "id") ?? throw new ArgumentException("move_to_camera: give the light's id.");
                var message = OnFramework(() =>
                {
                    Refuse(session.HeldBy(InstantPose.Together.SceneKind.Light, id) ?? session.Lights.MoveToCamera(id));
                    return $"Light {id}: moved to the camera.";
                });
                return LightsChange(arguments, message, id, null);
            }
            case "visible":
            {
                var id = Int(arguments, "id") ?? throw new ArgumentException("visible: give the light's id (a camera light has no on and off here).");
                var visible = arguments["visible"] is JsonValue value && value.TryGetValue<bool>(out var flag)
                    ? flag
                    : throw new ArgumentException("visible: give visible, true (on) or false (off).");
                var message = OnFramework(() =>
                {
                    Refuse(session.HeldBy(InstantPose.Together.SceneKind.Light, id) ?? session.Lights.SetVisible(id, visible));
                    return $"Light {id}: turned {(visible ? "on" : "off")}.";
                });
                return LightsChange(arguments, message, id, null);
            }
            case "delete":
            {
                var id = Int(arguments, "id") ?? throw new ArgumentException("delete: give the light's id (a camera light is turned off with camera_light).");
                var message = OnFramework(() =>
                {
                    Refuse(session.HeldBy(InstantPose.Together.SceneKind.Light, id) ?? session.Lights.Delete(id));
                    return $"Deleted light {id}.";
                });
                return LightsChange(arguments, message, null, null);
            }
            case "camera_light":
            {
                var index = CameraArgument(arguments) ?? throw new ArgumentException("camera_light: give camera, 1 to 3.");
                var method = String(arguments, "method") switch
                {
                    null or "disable" => CameraLightMethod.Disable,
                    "toggle" => CameraLightMethod.Toggle,
                    var other => throw new ArgumentException($"camera_light: unknown method '{other}': disable or toggle."),
                };
                if (method == CameraLightMethod.Toggle)
                    _ = session.LightGame.ToggleScan;
                var before = OnFramework(() =>
                {
                    var flags = GroupPoseNode();
                    Refuse(session.Lights.CameraLightOff(index, method));
                    return flags;
                });
                var node = LightsChange(arguments, $"{LightList.CameraLabel(index)}: turned off ({method}).", null, null);
                node["groupPoseBefore"] = before;
                return node;
            }
            case "probe":
                return LightProbe(arguments);
            case "place_probe" or "place_drag":
                return PlaceLight(arguments, action == "place_drag");
            case "world":
                return OnFramework(() => WorldLightsNode(arguments));
            case "import":
            {
                var address = AddressArgument(arguments, "address");
                if (address == 0)
                    throw new ArgumentException("import: give address, a world light's as world gives it.");
                var made = OnFramework(() =>
                {
                    var (light, why) = session.Lights.Import(address);
                    return light ?? throw new ArgumentException(why);
                });
                return LightsChange(arguments, $"Made light {made.Id} ({made.Label}), a copy of the world light at {Hex(address)}, which is hidden.", made.Id, null);
            }
            case "world_visible":
            {
                var visible = arguments["visible"] is JsonValue value && value.TryGetValue<bool>(out var flag)
                    ? flag
                    : throw new ArgumentException("world_visible: give visible, true (back on) or false (off).");
                var all = arguments["all"] is JsonValue allValue && allValue.TryGetValue<bool>(out var allFlag) && allFlag;
                var many = arguments["addresses"] is JsonArray list
                    ? list.Select(item => AddressArgument(new JsonObject { ["addresses"] = item?.DeepClone() }, "addresses")).ToArray()
                    : null;
                if (all || many != null)
                {
                    var message = OnFramework(() =>
                    {
                        var (done, why) = session.Lights.SetWorldOnMany(all ? null : many, visible);
                        Refuse(why);
                        return $"{done} world {(done == 1 ? "light" : "lights")} turned {(visible ? "back on" : "off")}.";
                    });
                    return LightsChange(arguments, message, null, null);
                }
                var address = AddressArgument(arguments, "address");
                if (address == 0)
                    throw new ArgumentException("world_visible: give address (a world light's as world gives it), addresses, or all true.");
                var single = OnFramework(() =>
                {
                    Refuse(session.Lights.SetWorldOn(address, visible));
                    return $"The world light at {Hex(address)}: turned {(visible ? "back on" : "off")}.";
                });
                return LightsChange(arguments, single, null, null);
            }
            case "preset_list":
                return OnFramework(() => LightPresetsNode(null));
            case "preset_save":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("preset_save: give the preset's name.");
                return OnFramework(() =>
                {
                    var (id, camera) = LightSource(arguments);
                    var (record, why) = LightPresetGlue.Save(name, id, camera, persist: false);
                    if (record == null)
                        throw new ArgumentException(why);
                    var node = LightPresetsNode($"Saved {(camera is { } slot ? LightList.CameraLabel(slot) : $"light {id}")} as the preset {record.Name} (not to the file).");
                    node["preset"] = LightRecords.Write(record);
                    return node;
                });
            }
            case "preset_load":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("preset_load: give the preset's name.");
                var (made, note, anchor) = OnFramework(() =>
                {
                    var (light, why, placedBy) = LightPresetGlue.Load(name);
                    return (light ?? throw new ArgumentException(why), why, placedBy);
                });
                var loaded = LightsChange(arguments, $"Loaded the preset {name} as light {made.Id} ({made.Label}).", made.Id, null);
                loaded["note"] = note;
                loaded["anchor"] = OnFramework(() => AnchorNode(anchor));
                return loaded;
            }
            case "preset_delete":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("preset_delete: give the preset's name.");
                return OnFramework(() => session.LightPresets.Delete(name, persist: false) is { } why
                    ? throw new ArgumentException(why)
                    : LightPresetsNode($"Deleted the preset {name} (not from the file)."));
            }
            case "record":
            {
                return OnFramework(() =>
                {
                    var (id, camera) = LightSource(arguments);
                    var name = String(arguments, "name") ?? (camera is { } slot ? LightList.CameraLabel(slot) : session.Lights.Find(id!.Value)?.Label ?? $"Light {id}");
                    var anchor = LightPresetGlue.Anchor();
                    var (record, why) = LightPresetGlue.Record(name, id, camera);
                    return record == null
                        ? throw new ArgumentException(why)
                        : new JsonObject { ["anchor"] = AnchorNode(anchor), ["record"] = LightRecords.Write(record) };
                });
            }
            case "attach" or "detach":
            {
                var id = Int(arguments, "id") ?? throw new ArgumentException($"{action}: give the light's id (a camera light can't go on a bone).");
                var message = OnFramework(() => BoneLinkChange(arguments, BoneLinkTarget.Light(id), action == "attach"));
                return LightsChange(arguments, message, id, null);
            }
            case "gobo_set":
            {
                var id = Int(arguments, "id") ?? throw new ArgumentException("gobo_set: give the light's id (a spot or flat light Instant Pose made).");
                var path = String(arguments, "path") ?? throw new ArgumentException("gobo_set: give path, a game texture (gobo_list lists Ktisis's).");
                var updateRender = arguments["update_render"] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : true;
                // Scanned here the first time, off the framework thread.
                _ = session.LightGame.TextureScan;
                _ = session.LightGame.CategoryScan;
                var message = OnFramework(() =>
                {
                    var game = session.LightGame;
                    var before = game.UpdateRenderAfterTexture;
                    game.UpdateRenderAfterTexture = updateRender;
                    try
                    {
                        Refuse(session.HeldBy(InstantPose.Together.SceneKind.Light, id) ?? session.Lights.SetGobo(id, path, updateRender));
                    }
                    finally
                    {
                        game.UpdateRenderAfterTexture = before;
                    }
                    return $"Light {id}: texture {path} set ({(updateRender ? "UpdateRender called once if still loading, then each tick until it isn't" : "no UpdateRender call, now or on the ticks")}).";
                });
                return LightsChange(arguments, message, id, null);
            }
            case "gobo_clear":
            {
                var id = Int(arguments, "id") ?? throw new ArgumentException("gobo_clear: give the light's id.");
                var message = OnFramework(() =>
                {
                    Refuse(session.HeldBy(InstantPose.Together.SceneKind.Light, id) ?? session.Lights.ClearGobo(id));
                    return $"Light {id}: texture released.";
                });
                return LightsChange(arguments, message, id, null);
            }
            case "gobo_update":
            {
                var id = Int(arguments, "id") ?? throw new ArgumentException("gobo_update: give the light's id.");
                var message = OnFramework(() =>
                {
                    var view = session.Lights.Find(id) ?? throw new ArgumentException($"There is no light {id}.");
                    if (!session.LightGame.UpdateRender(view.Address))
                        throw new ArgumentException($"Light {id} isn't one the game still holds.");
                    return $"Light {id}: UpdateRender (vtable slot 4) called once.";
                });
                return LightsChange(arguments, message, id, null);
            }
            case "gobo_list":
                return OnFramework(() => new JsonObject
                {
                    ["count"] = session.GoboSheet.Entries.Count,
                    ["gobos"] = new JsonArray([.. session.GoboSheet.Search(String(arguments, "search") ?? string.Empty).Select(entry => (JsonNode)new JsonObject
                    {
                        ["name"] = entry.Name,
                        ["path"] = entry.Path,
                        ["exists"] = session.GameFileExists(entry.Path),
                    })]),
                });
            default:
                throw new ArgumentException($"Unknown action '{action}': get, spawn, set, fixtures, clone, move_to_camera, visible, delete, camera_light, probe, world, import, "
                    + "place_probe, place_drag, preset_list, preset_save, preset_load, preset_delete, record, attach, detach, gobo_set, gobo_clear, gobo_update or gobo_list.");
        }
    }

    /// <summary>Only the worker waits for the mesh. Keep press through release on one framework tick so an interrupted
    /// test can never leave a light held. The build identifies the pick if it ended while we waited.</summary>
    private JsonObject PlaceLight(JsonObject arguments, bool drag)
    {
        var id = Int(arguments, "id") ?? throw new ArgumentException("Give a light id.");
        var mode = String(arguments, "mode") switch
        {
            null or "Key" => LightPlacementMode.Key,
            "Highlight" => LightPlacementMode.Highlight,
            "Rim" => LightPlacementMode.Rim,
            _ => throw new ArgumentException("Pick Key, Highlight or Rim."),
        };
        var wheel = arguments["wheel"] == null ? 0 : Float(arguments, "wheel");
        var build = OnFramework(() =>
        {
            var tool = window.Lights.GetPlacement(session);
            if (tool.Begin(id, Int(arguments, "index") ?? editor.ActorIndex, mode, bridge: true, ignoreHair: Bool(arguments, "ignore_hair")) is { } why)
                throw new ArgumentException(why);
            return tool.Build!;
        });

        try
        {
            if (!build.Wait(TimeSpan.FromSeconds(10)))
                throw new ArgumentException("Timed out reading the actor.");
            return OnFramework(() =>
            {
                if (window.Lights.Placement is not { Bridge: true } tool || tool.Build != build)
                    throw new ArgumentException("The placement ended while reading the actor.");
                var start = LightRay(arguments);
                var end = drag && arguments["end"] is { } to ? LightRay(to.AsObject()) : start;
                var problem = tool.Input(drag ? LightPlacementInput.Press : LightPlacementInput.Hover, start);
                if (tool.Dragging)
                    problem = tool.Input(LightPlacementInput.Move, end, wheel);
                var hit = tool.Hit;
                var cancel = Bool(arguments, "cancel");
                if (tool.Active)
                {
                    var finish = tool.Dragging && !cancel ? tool.Input(LightPlacementInput.Release, end) : tool.Cancel();
                    problem = finish ?? problem;
                }
                return new JsonObject
                {
                    ["id"] = tool.LightId, ["index"] = tool.ActorIndex, ["mode"] = tool.Mode.ToString(),
                    ["kept"] = drag && !cancel && problem == null, ["problem"] = problem, ["buildMs"] = build.Result.Timings.TotalMs,
                    ["hit"] = hit is { } h ? new JsonObject
                    {
                        ["point"] = Vector(h.Point), ["bone"] = h.Bone, ["normal"] = Vector(h.Normal),
                        ["direction"] = Vector(h.Direction), ["distance"] = h.Distance,
                    } : null,
                    ["values"] = session.Lights.Read(tool.LightId) is { } read ? LightValuesNode(read.Values) : null,
                };
            });
        }
        catch
        {
            OnFramework(() => window.Lights.Placement is { Bridge: true } tool && tool.Build == build ? tool.Cancel() : null);
            throw;
        }
    }

    private (Vector3 Origin, Vector3 Direction)? LightRay(JsonObject arguments)
    {
        if (arguments["screen"] is { } screen)
        {
            if (GameCamera.Read() is not { } camera)
                throw new ArgumentException("The game camera can't be read.");
            var xy = Numbers(screen, "screen", 2);
            return PosingOverlay.MouseRay(camera.View, camera.Projection, new Vector2(xy[0], xy[1]), overlay.Viewport);
        }
        if (arguments["origin"] is JsonArray && arguments["direction"] is JsonArray)
            return (Vector3Of(arguments, "origin"), Vector3Of(arguments, "direction"));
        throw new ArgumentException("Give screen [x, y] or a world ray with origin and direction.");
    }

    /// <summary>id or camera when given (exactly one), else the light picked in the Scene window; refused when none is picked. Framework thread.</summary>
    private (int? Id, int? Camera) LightSource(JsonObject arguments)
    {
        if (arguments["id"] != null || arguments["camera"] != null)
            return LightTarget(arguments);
        return window.Lights.Picked is { } pick
            ? (pick.Id, pick.Camera)
            : throw new ArgumentException("Give id (a light Instant Pose made) or camera (1 to 3), or pick a light in the list.");
    }

    private LightPresetActions? lightPresetGlue;

    /// <summary>The light presets' game side, as the light editor uses it, with the camera presets' anchor.</summary>
    private LightPresetActions LightPresetGlue => lightPresetGlue ??= new LightPresetActions(session, CameraPresetGlue);

    /// <summary>The light presets: the test's unsaved copy or the file's, the file's problem, the anchor a load or save would use now, and each record. Framework thread.</summary>
    private JsonObject LightPresetsNode(string? message)
    {
        var store = session.LightPresets;
        return new JsonObject
        {
            ["message"] = message,
            ["file"] = LightPresetStore.FileName,
            ["unsaved"] = store.Unsaved,
            ["problem"] = store.Problem,
            ["anchor"] = AnchorNode(LightPresetGlue.Anchor()),
            ["presets"] = new JsonArray([.. store.Presets.Select(record => (JsonNode)new JsonObject
            {
                ["name"] = record.Name,
                ["shape"] = ShapeName(record.Values.LightShape),
                ["anchor"] = record.Anchor.ToString(),
                ["visible"] = record.Visible,
                ["record"] = LightRecords.Write(record),
            })]),
        };
    }

    /// <summary>A change ran on the framework thread: waits two frames, then replies (compact unless asked), with the light changed in full.</summary>
    private JsonObject LightsChange(JsonObject arguments, string message, int? id, int? camera)
    {
        framework.DelayTicks(2).GetAwaiter().GetResult();
        return OnFramework(() =>
        {
            var node = LightsReply(arguments, message, true, null);
            if (id is { } light && session.Lights.Find(light) is { } view)
                node["light"] = LightNode(view, true);
            if (camera is { } index)
                node["light"] = CameraLightNode(session.Lights.CameraViews[index], true);
            return node;
        });
    }

    /// <summary>
    /// The reply: gposing, the light virtual table, <c>GroupPoseModule</c>'s flags, the lights and the camera lights; in full (get's default)
    /// each with every render field, the world's address and the toggle's scan. Framework thread.
    /// </summary>
    private JsonObject LightsReply(JsonObject arguments, string? message, bool compactByDefault, SignatureScan? toggle)
    {
        var full = !(arguments["compact"] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : compactByDefault);
        var game = session.LightGame;
        var node = new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["virtualTable"] = game.VirtualTable == 0 ? null : Hex(game.VirtualTable - game.ModuleBase),
            ["virtualTableFromWalk"] = game.VirtualTableFromWalk,
            ["groupPose"] = GroupPoseNode(),
            ["lights"] = new JsonArray([.. session.Lights.Views.Select(view => (JsonNode)LightNode(view, full))]),
            ["cameraLights"] = new JsonArray([.. session.Lights.CameraViews.Select(view => (JsonNode)CameraLightNode(view, full))]),
            ["worldOff"] = new JsonArray([.. session.Lights.WorldOff.Select(pair => (JsonNode)new JsonObject
            {
                ["address"] = Hex(pair.Key),
                ["position"] = Vector(pair.Value.Position),
                ["rehides"] = pair.Value.Rehides,
                ["visibleNow"] = game.Read(pair.Key)?.Visible,
            })]),
        };
        if (!full)
            return node;
        node["offlineVirtualTable"] = $"0x{LightGame.OfflineVirtualTable:X}";
        node["note"] = game.VirtualTable == 0 ? "The light virtual table is learned from the first light Instant Pose makes; until then no camera light pointer is followed." : null;
        node["world"] = Hex(WorldAddress());
        node["ktisisObjectFlag"] = LightGame.SetKtisisObjectFlag;
        if (toggle != null)
        {
            node["toggle"] = new JsonObject
            {
                ["signature"] = toggle.Signature,
                ["matches"] = toggle.Matches,
                ["offset"] = toggle.Offset is { } offset ? Hex(offset) : null,
                ["problem"] = toggle.Problem,
            };
            node["texture"] = new JsonObject
            {
                ["setter"] = ScanNode(game.TextureScan, LightGame.OfflineTextureSetter),
                ["category"] = ScanNode(game.CategoryScan, LightGame.OfflineTextureCategory),
                ["unavailable"] = game.TextureUnavailable,
                ["updateRenderAfterTexture"] = game.UpdateRenderAfterTexture,
                ["list"] = session.GoboSheet.Entries.Count,
            };
        }
        return node;
    }

    private static JsonObject ScanNode(SignatureScan scan, long offline) => new()
    {
        ["signature"] = scan.Signature,
        ["matches"] = scan.Matches,
        ["offset"] = scan.Offset is { } offset ? Hex(offset) : null,
        ["offline"] = $"0x{offline:X}",
        ["problem"] = scan.Problem,
    };

    /// <summary>
    /// A light made's texture as the game holds it: the scene light's handle (+0x98) with its reference count, load state and file name, the
    /// state nibble (+0x89, <see cref="LightTextureState"/>) and the render light's texture (+0x120); null when the light isn't alive.
    /// </summary>
    private unsafe JsonObject? TextureNode(nint address)
    {
        if (session.LightGame.ReadTexture(address) is not { } read)
            return null;
        var handle = (ResourceHandle*)read.Handle;
        return new JsonObject
        {
            ["handle"] = Hex(read.Handle),
            ["handleRefCount"] = handle == null ? null : handle->RefCount,
            ["handleLoadState"] = handle == null ? null : handle->LoadState,
            ["handleFile"] = handle == null ? null : handle->FileName.ToString(),
            ["state"] = read.State,
            ["stateName"] = Enum.IsDefined((LightTextureState)read.State) ? ((LightTextureState)read.State).ToString() : null,
            ["renderTexture"] = Hex(read.RenderTexture),
        };
    }

    private JsonObject LightNode(LightView view, bool full)
    {
        var game = session.LightGame;
        var node = new JsonObject
        {
            ["id"] = view.Id,
            ["label"] = view.Label,
            ["address"] = Hex(view.Address),
            ["hidden"] = view.Hidden,
            ["made"] = game.Made(view.Address),
            ["alive"] = game.Alive(view.Address),
            ["imported"] = view.Imported,
            ["import"] = view.Import is { } import ? ImportNode(import) : null,
            ["link"] = BoneLinkNode(BoneLinkTarget.Light(view.Id)),
            ["gobo"] = view.Gobo,
            ["texture"] = TextureNode(view.Address),
            ["fixture"] = view.Fixture,
            ["fixtureShown"] = session.Lights.Read(view.Id) is { } read ? LightFixtures.Shown(view.Fixture, read.Values) : null,
        };
        Summarise(node, view.Address, full);
        return node;
    }

    /// <summary>An import: the original's address, its position recorded at import, whether it was visible then, the tick's re-hides, and the original as the game holds it now (null when the address fails the virtual table check).</summary>
    private JsonObject ImportNode(LightImport import)
    {
        var now = session.LightGame.Read(import.Original);
        return new JsonObject
        {
            ["original"] = Hex(import.Original),
            ["position"] = Vector(import.Position),
            ["wasVisible"] = import.WasVisible,
            ["rehides"] = import.Rehides,
            ["originalVisible"] = now?.Visible,
            ["originalAtPosition"] = now is { } read ? read.Values.Position == import.Position : null,
        };
    }

    /// <summary>
    /// world: a fresh walk (GPose only; reads, though it may learn the light virtual table): the walk's counts and the lights found, nearest
    /// the camera first, at most limit (default 50).
    /// </summary>
    private JsonObject WorldLightsNode(JsonObject arguments)
    {
        var limit = Math.Clamp(Int(arguments, "limit") ?? LightList.WorldListCap, 1, 5000);
        var (lights, problem) = session.Lights.WalkWorld();
        if (problem != null)
            throw new ArgumentException(problem);
        var walk = session.Lights.LastWalk ?? WorldWalk.Empty;
        var game = session.LightGame;
        return new JsonObject
        {
            ["virtualTable"] = game.VirtualTable == 0 ? null : Hex(game.VirtualTable - game.ModuleBase),
            ["virtualTableFromWalk"] = game.VirtualTableFromWalk,
            ["visited"] = walk.Visited,
            ["lightsByVirtualTable"] = walk.Lights.Count,
            ["skippedByType"] = walk.Skipped,
            ["truncated"] = walk.Truncated,
            ["bounds"] = new JsonObject { ["objects"] = LightGame.MaxWalkObjects, ["depth"] = LightGame.MaxWalkDepth },
            ["count"] = lights.Count,
            ["lights"] = new JsonArray([.. lights.Take(limit).Select(view => (JsonNode)new JsonObject
            {
                ["address"] = Hex(view.Address),
                ["shape"] = ShapeName(view.Values.LightShape),
                ["position"] = Vector(view.Values.Position),
                ["distance"] = view.Distance is { } distance ? Finite(distance) : null,
                ["range"] = Finite(view.Values.Range),
                ["visible"] = view.Visible,
                ["importedBy"] = session.Lights.ImportedBy(view.Address)?.Id,
                ["offHere"] = session.Lights.WorldOff.ContainsKey(view.Address),
            })]),
        };
    }

    private JsonObject CameraLightNode(CameraLightView view, bool full)
    {
        var node = new JsonObject
        {
            ["camera"] = view.Index + 1,
            ["label"] = view.Label,
            ["address"] = Hex(view.Address),
            ["baseline"] = view.BaselineAddress == 0 ? null : new JsonObject { ["address"] = Hex(view.BaselineAddress), ["touched"] = view.Touched.ToString() },
        };
        if (full)
            node["slot"] = Hex(LightGame.RawCameraSlot(view.Index));
        Summarise(node, view.Address, full);
        return node;
    }

    /// <summary>Compact: the light's shape and visibility; full: everything the game holds for it. Nothing for an address that doesn't hold a light.</summary>
    private void Summarise(JsonObject node, nint address, bool full)
    {
        if (full)
        {
            node["game"] = LightGameNode(address);
            return;
        }
        var read = address == 0 ? null : session.LightGame.Read(address);
        node["shape"] = read is { } shaped ? ShapeName(shaped.Values.LightShape) : null;
        node["visible"] = read?.Visible;
    }

    /// <summary>
    /// The scene light at the address and its render light, every field by ClientStructs' names, read only after the virtual table check (null
    /// when it fails): the scene object's <c>ObjectFlags</c>, <c>Flags</c>, visibility, parent (whether it is the world, p6-map open check 9),
    /// position, rotation and scale, and the render light's fields. Framework thread.
    /// </summary>
    private unsafe JsonObject? LightGameNode(nint address)
    {
        if (!session.LightGame.IsLight(address))
            return null;
        var light = (SceneLight*)address;
        var render = light->RenderLight;
        var parent = (nint)light->ParentObject;
        Vector3 color = render == null ? default : render->Color;
        return new JsonObject
        {
            ["vtableMatches"] = true,
            ["objectFlags"] = $"0x{light->ObjectFlags:X}",
            ["flags"] = $"0x{light->Flags:X2}",
            ["visible"] = light->IsVisible,
            ["parent"] = Hex(parent),
            ["parentIsWorld"] = parent != 0 && parent == WorldAddress(),
            ["position"] = Vector(light->Position),
            ["rotation"] = Quaternion(light->Rotation),
            ["rotationDegrees"] = Vector(BoneOffset.ToEuler(light->Rotation)),
            ["scale"] = Vector(light->Scale),
            ["renderLight"] = render == null ? null : new JsonObject
            {
                ["address"] = Hex((nint)render),
                ["RefCount"] = render->RefCount,
                ["LightFlags"] = $"{(uint)render->LightFlags} ({render->LightFlags})",
                ["LightShape"] = ShapeName((uint)render->LightShape),
                ["Transform"] = Hex((nint)render->Transform),
                ["TransformIsLight"] = (nint)render->Transform == (nint)(&light->Position),
                ["Color"] = new JsonArray(Finite(color.X), Finite(color.Y), Finite(color.Z)),
                ["Intensity"] = Finite(render->Intensity),
                ["MaxRange"] = Bounds(render->MaxRange.Min, render->MaxRange.Max),
                ["ShadowPlaneNear"] = Finite(render->ShadowPlaneNear),
                ["ShadowPlaneFar"] = Finite(render->ShadowPlaneFar),
                ["FalloffType"] = $"{(uint)render->FalloffType} ({render->FalloffType})",
                ["FlatLightSkewAngleDegrees"] = new JsonArray(Finite(render->FlatLightSkewAngleDegrees.X), Finite(render->FlatLightSkewAngleDegrees.Y)),
                ["FalloffFactor"] = Finite(render->FalloffFactor),
                ["SpotLightAngleDegrees"] = Finite(render->SpotLightAngleDegrees),
                ["AngularFalloffDegrees"] = Finite(render->AngularFalloffDegrees),
                ["Range"] = Finite(render->Range),
                ["CharacterShadowRange"] = Finite(render->CharacterShadowRange),
                ["CullingBounds"] = Bounds(render->CullingBounds.Min, render->CullingBounds.Max),
                ["RangeBounds"] = Bounds(render->RangeBounds.Min, render->RangeBounds.Max),
                ["EnableSSAOMaybe"] = render->EnableSSAOMaybe,
                ["ShadowBiasMaybe"] = Finite(render->ShadowBiasMaybe),
                ["ShadowDepthNear"] = Finite(render->ShadowDepthNear),
                ["ShadowDepthFar"] = Finite(render->ShadowDepthFar),
                ["ShadowStartDist"] = Finite(render->ShadowStartDist),
                ["ShadowEndDist"] = Finite(render->ShadowEndDist),
                ["LightFade"] = Finite(render->LightFade),
                ["LightFadeLength"] = Finite(render->LightFadeLength),
                ["LightSelect"] = Finite(render->LightSelect),
                ["ProjectedTexture"] = Hex((nint)render->ProjectedTexture),
            },
        };
    }

    private static JsonObject Bounds(Vector3 min, Vector3 max) => new()
    {
        ["Min"] = new JsonArray(Finite(min.X), Finite(min.Y), Finite(min.Z)),
        ["Max"] = new JsonArray(Finite(max.X), Finite(max.Y), Finite(max.Z)),
    };

    private static unsafe nint WorldAddress() => (nint)SceneWorld.Instance();

    /// <summary><c>GroupPoseModule</c>'s flags, read only (the module is GPose's saved light settings: never written).</summary>
    private static JsonObject? GroupPoseNode() => LightGame.GroupPoseFlags() is { } flags
        ? new JsonObject { ["hasChanges"] = flags.HasChanges, ["isSavePending"] = flags.IsSavePending }
        : null;

    /// <summary>
    /// probe: a light's (id) or camera light's (camera) values, <c>ObjectFlags</c> and visibility read once a frame for some frames; the first and
    /// last read and the frames where something changed, with what. Reads only.
    /// </summary>
    private JsonNode LightProbe(JsonObject arguments)
    {
        var (id, camera) = LightTarget(arguments);
        var frames = Math.Clamp(Int(arguments, "frames") ?? 10, 1, 300);
        var reads = new List<JsonObject?>();
        for (var frame = 0; frame < frames; frame++)
        {
            if (frame > 0)
                framework.DelayTicks(1).GetAwaiter().GetResult();
            reads.Add(OnFramework(() =>
            {
                var address = camera is { } index ? session.Lights.CameraViews[index].Address : session.Lights.Find(id!.Value)?.Address ?? 0;
                return address != 0 && session.LightGame.Read(address) is { } read ? LightReadNode(address, read) : null;
            }));
        }
        var changes = new JsonArray();
        for (var frame = 1; frame < reads.Count; frame++)
        {
            var (before, after) = (reads[frame - 1], reads[frame]);
            if (before == null || after == null)
            {
                if (before != after)
                    changes.Add(new JsonObject { ["frame"] = frame, ["changed"] = after == null ? "gone" : "back" });
                continue;
            }
            var keys = after.Select(pair => pair.Key).Where(key => !JsonNode.DeepEquals(before[key], after[key])).ToArray();
            if (keys.Length > 0)
                changes.Add(new JsonObject { ["frame"] = frame, ["changed"] = new JsonArray([.. keys.Select(key => (JsonNode)key)]) });
        }
        return new JsonObject
        {
            ["target"] = camera is { } slot ? LightList.CameraLabel(slot) : $"Light {id}",
            ["frames"] = frames,
            ["framesRead"] = reads.Count(read => read != null),
            ["first"] = reads[0]?.DeepClone(),
            ["last"] = reads[^1]?.DeepClone(),
            ["changes"] = changes,
        };
    }

    private static JsonObject LightReadNode(nint address, LightRead read)
    {
        var node = new JsonObject
        {
            ["address"] = Hex(address),
            ["visible"] = read.Visible,
            ["objectFlags"] = $"0x{read.ObjectFlags:X}",
        };
        foreach (var (key, value) in LightValuesNode(read.Values).ToArray())
            node[key] = value?.DeepClone();
        return node;
    }

    /// <summary>The values by <c>Render.Light</c>'s names, with the scene light's Position, Rotation and Scale (X and Y).</summary>
    private static JsonObject LightValuesNode(LightValues v)
    {
        return new JsonObject
        {
            ["LightFlags"] = v.LightFlags,
            ["LightShape"] = ShapeName(v.LightShape),
            ["Color"] = new JsonArray(Finite(v.Color.X), Finite(v.Color.Y), Finite(v.Color.Z)),
            ["Intensity"] = Finite(v.Intensity),
            ["ShadowPlaneNear"] = Finite(v.ShadowPlaneNear),
            ["ShadowPlaneFar"] = Finite(v.ShadowPlaneFar),
            ["FalloffType"] = v.FalloffType,
            ["FlatLightSkewAngleDegrees"] = new JsonArray(Finite(v.FlatLightSkewAngleDegrees.X), Finite(v.FlatLightSkewAngleDegrees.Y)),
            ["FalloffFactor"] = Finite(v.FalloffFactor),
            ["SpotLightAngleDegrees"] = Finite(v.SpotLightAngleDegrees),
            ["AngularFalloffDegrees"] = Finite(v.AngularFalloffDegrees),
            ["Range"] = Finite(v.Range),
            ["CharacterShadowRange"] = Finite(v.CharacterShadowRange),
            ["Position"] = Vector(v.Position),
            ["Rotation"] = Quaternion(v.Rotation),
            ["Scale"] = new JsonArray(Finite(v.Scale.X), Finite(v.Scale.Y)),
        };
    }

    /// <summary>fixture: a name from the catalog (case ignored; fixtures lists them), or null when not given.</summary>
    private static LightFixture? FixtureArgument(JsonObject arguments) => String(arguments, "fixture") switch
    {
        null => null,
        var name => LightFixtures.Find(name)
            ?? throw new ArgumentException($"fixture: unknown '{name}': {string.Join(", ", LightFixtures.All.Select(fixture => fixture.Name))}."),
    };

    private static string ShapeName(uint shape) => Enum.IsDefined((LightShapeId)shape) ? ((LightShapeId)shape).ToString() : shape.ToString();

    /// <summary>id (a light made) or camera (1 to 3), exactly one; the camera as a slot index 0 to 2.</summary>
    private static (int? Id, int? Camera) LightTarget(JsonObject arguments)
    {
        var id = Int(arguments, "id");
        var camera = CameraArgument(arguments);
        if ((id == null) == (camera == null))
            throw new ArgumentException("Give id (a light Instant Pose made) or camera (1 to 3), not both.");
        return (id, camera);
    }

    private static int? CameraArgument(JsonObject arguments) => Int(arguments, "camera") switch
    {
        null => null,
        >= 1 and <= LightList.CameraSlots and var camera => camera - 1,
        var other => throw new ArgumentException($"camera: {other} isn't 1 to {LightList.CameraSlots}."),
    };

    /// <summary>A shape as a number or a name (WorldLight, PointLight, SpotLight, FlatLight; Line and Specular are refused by the list); null when missing.</summary>
    private static uint? ShapeArgument(JsonNode? node) => node switch
    {
        null => null,
        JsonValue value when value.TryGetValue<int>(out var number) => number >= 0 ? (uint)number : throw new ArgumentException($"shape: {number} isn't a shape."),
        JsonValue value when value.TryGetValue<string>(out var name) && Enum.TryParse<LightShapeId>(name, true, out var shape) && Enum.IsDefined(shape) => (uint)shape,
        _ => throw new ArgumentException("shape: 1 to 4 or a name: WorldLight, PointLight, SpotLight, FlatLight."),
    };

    /// <summary>
    /// set's values: {field: value} by ClientStructs' <c>Render.Light</c> names, with Position and Rotation (the scene light's); the values and the
    /// fields given. The list checks them before anything is written.
    /// </summary>
    private static (LightValues Values, LightFields Fields) LightValuesArgument(JsonObject arguments)
    {
        if (arguments["values"] is not JsonObject given || given.Count == 0)
            throw new ArgumentException("set: give values {field: value}: LightFlags, LightShape, Color, Intensity, ShadowPlaneNear, ShadowPlaneFar, FalloffType, "
                + "FlatLightSkewAngleDegrees, FalloffFactor, SpotLightAngleDegrees, AngularFalloffDegrees, Range, CharacterShadowRange, Position, Rotation, Scale [x, y]; "
                + "or fixture.");
        var values = default(LightValues);
        var fields = LightFields.None;
        foreach (var (name, node) in given)
        {
            if (name.Length == 0 || !char.IsLetter(name[0]) || !Enum.TryParse<LightFields>(name, false, out var field) || !Enum.IsDefined(field)
                || field is LightFields.None or LightFields.All)
                throw new ArgumentException($"set: unknown field '{name}'.");
            values = field switch
            {
                LightFields.LightFlags => values with { LightFlags = FlagsArgument(node) },
                LightFields.LightShape => values with { LightShape = ShapeArgument(node) ?? throw new ArgumentException("LightShape: give a shape.") },
                LightFields.Color => values with { Color = Numbers(node, name, 3) is var c ? new Vector3(c[0], c[1], c[2]) : default },
                LightFields.Intensity => values with { Intensity = Numbers(node, name, 1)[0] },
                LightFields.ShadowPlaneNear => values with { ShadowPlaneNear = Numbers(node, name, 1)[0] },
                LightFields.ShadowPlaneFar => values with { ShadowPlaneFar = Numbers(node, name, 1)[0] },
                LightFields.FalloffType => values with { FalloffType = FalloffArgument(node) },
                LightFields.FlatLightSkewAngleDegrees => values with { FlatLightSkewAngleDegrees = Numbers(node, name, 2) is var s ? new Vector2(s[0], s[1]) : default },
                LightFields.FalloffFactor => values with { FalloffFactor = Numbers(node, name, 1)[0] },
                LightFields.SpotLightAngleDegrees => values with { SpotLightAngleDegrees = Numbers(node, name, 1)[0] },
                LightFields.AngularFalloffDegrees => values with { AngularFalloffDegrees = Numbers(node, name, 1)[0] },
                LightFields.Range => values with { Range = Numbers(node, name, 1)[0] },
                LightFields.CharacterShadowRange => values with { CharacterShadowRange = Numbers(node, name, 1)[0] },
                LightFields.Position => values with { Position = Numbers(node, name, 3) is var p ? new Vector3(p[0], p[1], p[2]) : default },
                LightFields.Rotation => values with { Rotation = RotationArgument(node) },
                LightFields.Scale => values with { Scale = Numbers(node, name, 2) is var x ? new Vector2(x[0], x[1]) : default },
                _ => throw new ArgumentException($"set: unknown field '{name}'."),
            };
            fields |= field;
        }
        return (values, fields);
    }

    /// <summary>A number, or an array of exactly <paramref name="count"/> numbers.</summary>
    private static float[] Numbers(JsonNode? node, string name, int count)
    {
        if (count == 1 && node is JsonValue single && single.TryGetValue<float>(out var number))
            return [number];
        if (node is JsonArray array && array.Count == count && array.All(item => item is JsonValue value && value.TryGetValue<float>(out _)))
            return [.. array.Select(item => item!.GetValue<float>())];
        throw new ArgumentException(count == 1 ? $"{name}: give a number." : $"{name}: give {count} numbers.");
    }

    /// <summary>[x, y, z] in degrees (as props take a turn) or a quaternion [x, y, z, w].</summary>
    private static Quaternion RotationArgument(JsonNode? node) => node is JsonArray { Count: 4 }
        ? Numbers(node, "Rotation", 4) is var q ? new Quaternion(q[0], q[1], q[2], q[3]) : default
        : Numbers(node, "Rotation", 3) is var d ? BoneOffset.FromEuler(new Vector3(d[0], d[1], d[2])) : default;

    /// <summary>LightFlags as a number or an array of ClientStructs' names (SpecularHighlights, DynamicShadows, CharacterShadows, ObjectShadows, TimeAdjusted, SSAO_Omnishadows).</summary>
    private static uint FlagsArgument(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<int>(out var number))
            return number >= 0 ? (uint)number : throw new ArgumentException("LightFlags: not below 0.");
        if (node is not JsonArray names)
            throw new ArgumentException("LightFlags: a number or an array of flag names.");
        uint flags = 0;
        foreach (var item in names)
        {
            if (item is not JsonValue named || !named.TryGetValue<string>(out var name) || !Enum.TryParse<CsLightFlags>(name, false, out var flag) || !Enum.IsDefined(flag))
                throw new ArgumentException($"LightFlags: '{item}' isn't a flag: {string.Join(", ", Enum.GetNames<CsLightFlags>())}.");
            flags |= (uint)flag;
        }
        return flags;
    }

    /// <summary>FalloffType as 0 to 2 or ClientStructs' name (Linear, Quadratic, Cubic).</summary>
    private static uint FalloffArgument(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<int>(out var number))
            return number >= 0 ? (uint)number : throw new ArgumentException("FalloffType: not below 0.");
        if (node is JsonValue named && named.TryGetValue<string>(out var name) && Enum.TryParse<CsLightFalloffType>(name, false, out var type) && Enum.IsDefined(type))
            return (uint)type;
        throw new ArgumentException("FalloffType: 0 to 2 or Linear, Quadratic, Cubic.");
    }
}
