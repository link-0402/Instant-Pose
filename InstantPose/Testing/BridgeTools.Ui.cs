using System.Numerics;
using System.Text.Json.Nodes;
using Dalamud.Bindings.ImGui;
using InstantPose.Camera;
using InstantPose.Posing;
using InstantPose.Posing.Contact;
using InstantPose.Windows;
using NQuaternion = System.Numerics.Quaternion;

namespace InstantPose.Testing;

/// <summary>
/// The posing UI's test tool: each action calls the same <see cref="PoseEditor"/> handler the window, the overlay's mouse
/// or ImGuizmo's drag calls, so a test drives the real code paths without a mouse.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>The button that opens the main window again in GPose (P9.2), set once the posing core runs.</summary>
    public ReopenButton? Reopen { get; init; }

    /// <summary>Runs on the bridge's worker thread: begin-type actions wait for the writer to copy the primary bone's partial.</summary>
    private JsonNode UiTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "state";
        var (primary, body) = OnFramework(() =>
        {
            // The overlay draws, and the editor watches the primary bone's partial and the body, while the main window is open (the plugin on);
            // the Posing window opens with it, the bone editor these actions drive. Close closes the main window, the plugin off.
            if (window.MainWindow != null)
                window.MainWindow.IsOpen = action != "close";
            if (action != "close")
                window.IsOpen = true;
            editor.Refresh();
            return (editor.PrimaryBone is { } bone ? new PartialKey(editor.ActorIndex, editor.Slot, bone.PartialIndex) : (PartialKey?)null,
                editor.Actor != null ? new PartialKey(editor.ActorIndex, SkeletonSlot.Body, 0) : (PartialKey?)null);
        });
        if (primary is { } key && action is "drag_begin" or "ik_drag" or "ball" or "wheel" or "field" or "reset" or "reach" or "place_on_body")
            AwaitCapture(key);
        if (body is { } bodyKey && action is "mirror_pose" or "hand_shape" or "natural_joints")
            AwaitCapture(bodyKey);
        var full = action == "state" || String(arguments, "detail") == "full";
        var sections = arguments["sections"] is JsonArray wanted ? wanted.Select(name => name?.GetValue<string>() ?? string.Empty).ToHashSet(StringComparer.Ordinal) : null;
        // ik_drag begins on one frame, waits here for the bodies hand contact reads (the framework thread runs on), then steps and ends.
        IkDragPlan? plan = null;
        if (action == "ik_drag")
        {
            plan = OnFramework(() => IkDragBegin(arguments));
            if (OnFramework(() => editor.ContactBuild) is { } build)
            {
                try
                {
                    build.Wait(TimeSpan.FromSeconds(10));
                }
                catch (AggregateException)
                {
                    // The release reports that the bodies couldn't be read.
                }
            }
            // A whole arm's cut of the surface into parts, begun once the bodies are in: waited for too, so the solve's obstacle doesn't race it.
            if (OnFramework(() => editor.ArmSurfaceCut()) is { } cut)
            {
                try
                {
                    cut.Wait(TimeSpan.FromSeconds(10));
                }
                catch (AggregateException)
                {
                    // The arm keeps the capsules; ik.last.armSurface says why.
                }
            }
            // And what keeps a leg or an arm out of the bodies.
            if (OnFramework(() => editor.GuardCut()) is { } guard)
            {
                try
                {
                    guard.Wait(TimeSpan.FromSeconds(10));
                }
                catch (AggregateException)
                {
                    // The drag is the plain one; ik.guard says why.
                }
            }
        }
        // place_on_body begins the pick on one frame and waits here for its bodies, then places on another. After a Shift place the pick reads
        // them again a couple of the writer's frames on: that read is waited for to begin (up to 3 s), then to end.
        if (action == "place_on_body" && String(arguments, "pick") != "cancel")
        {
            var bodies = OnFramework(() => PlaceBegin());
            for (var tries = 0; bodies == null && tries < 60 && OnFramework(() => editor.Placing); tries++)
            {
                Thread.Sleep(50);
                bodies = OnFramework(() => editor.PlaceBuild);
            }
            try
            {
                bodies?.Wait(TimeSpan.FromSeconds(10));
            }
            catch (AggregateException)
            {
                // The pick's status says that the bodies couldn't be read.
            }
            try
            {
                OnFramework(() => editor.PlaceList)?.Wait(TimeSpan.FromSeconds(10));
            }
            catch (AggregateException)
            {
                // Without the list, naming a place says so.
            }
        }
        return OnFramework(() =>
        {
            var message = plan != null ? IkDragSteps(plan) : UiAction(action, arguments);
            var reply = full ? Sections(UiState(message), sections) : UiSummary(message);
            if (action == "reach")
                reply["reachMiss"] = editor.LastReachMiss is { } miss ? Round(miss) : null;
            if (action == "place_on_body")
            {
                reply["place"] = PlaceNode();
                reply["contact"] = ContactNode();
            }
            return reply;
        });
    }

    /// <summary>The reply to an action without detail: what it said and where the editing stands, in a few lines.</summary>
    private JsonObject UiSummary(string? message)
    {
        var active = session.Gestures.Active;
        return new JsonObject
        {
            ["message"] = message,
            ["settingsHeld"] = settings.Held,
            ["actor"] = editor.Actor?.ObjectIndex,
            ["slot"] = editor.Slot.ToString(),
            // A Shift+click can select half the body: the count and the first dozen.
            ["selected"] = editor.Selection.Count,
            ["selection"] = new JsonArray(editor.Selection.Bones.Take(12).Select(name => (JsonNode)JsonValue.Create(name)).ToArray()),
            ["primary"] = editor.Selection.Primary,
            ["primaryLocked"] = editor.PrimaryLocked,
            ["gesture"] = active == null ? null : $"partial {active.Key.Partial}, {active.Updates} updates{(editor.Editing ? string.Empty : ", not this window's")}",
            ["lastGesture"] = editor.LastGesture,
            ["undo"] = editor.UndoCount,
            ["redo"] = editor.RedoCount,
            ["actorEdits"] = editor.ActorIndex >= 0 ? EditStore.ActorEdits(session.Edits.Snapshot, editor.ActorIndex).Length : 0,
            ["actorMoved"] = editor.ModelSet,
        };
    }

    /// <summary>Only the state's <paramref name="sections"/> (its top-level names) with the message and whether the settings are held; all of it when none are named.</summary>
    private static JsonObject Sections(JsonObject state, HashSet<string>? sections)
    {
        if (sections == null || sections.Count == 0)
            return state;
        var unknown = sections.Where(name => !state.ContainsKey(name)).ToArray();
        if (unknown.Length > 0)
            throw new ArgumentException($"Unknown section(s) {string.Join(", ", unknown)}; the sections are {string.Join(", ", state.Select(pair => pair.Key))}.");
        var picked = new JsonObject { ["message"] = state["message"]?.DeepClone(), ["settingsHeld"] = state["settingsHeld"]?.DeepClone() };
        foreach (var name in sections)
            picked[name] = state[name]?.DeepClone();
        return picked;
    }

    private string? UiAction(string action, JsonObject arguments)
    {
        switch (action)
        {
            case "state":
                return null;
            case "open":
                return "Open.";
            case "close":
                return "Closed.";
            case "actor":
                if (editor.Editing)
                    throw new ArgumentException("A gesture is under way; end it first.");
                editor.PickActor(ActorIndex(arguments));
                return $"Actor {editor.ActorIndex}.";
            case "click":
                editor.Click(BoneNamed(arguments), Bool(arguments, "ctrl"), Bool(arguments, "shift"));
                return "Clicked.";
            case "select":
            {
                if (arguments["bones"] is not JsonArray names)
                    throw new ArgumentException("List the bones.");
                editor.SelectBones(names.Select(name => name?.GetValue<string>() ?? string.Empty), Bool(arguments, "add"), String(arguments, "primary"));
                return "Selected.";
            }
            case "siblings":
                editor.SelectSiblings(BoneNamed(arguments, true), Bool(arguments, "add"));
                return "Selected the siblings.";
            case "descendants":
                editor.SelectDescendants(BoneNamed(arguments, true), Bool(arguments, "add"));
                return "Selected the descendants.";
            case "clear_selection":
                editor.ClearSelection();
                return "Cleared.";
            case "overlay":
            {
                var mode = String(arguments, "mode");
                if (mode == null && arguments["areas"] is not JsonArray)
                    throw new ArgumentException("Give the mode or the areas.");
                if (mode != null)
                    editor.OverlayMode = Parse<BoneOverlayMode>(mode);
                // Each name on its own: Parse refuses a mix of flags, and an empty list is none.
                if (arguments["areas"] is JsonArray areas)
                    editor.OverlayAreas = areas.Aggregate(OverlayAreas.None, (all, area) => all | Parse<OverlayAreas>(area?.GetValue<string>() ?? string.Empty));
                return $"Overlay {editor.OverlayMode}, areas {editor.OverlayAreas}.";
            }
            case "freeze_motion":
                // The window's Freeze actor button (all: Shift+click, every GPose actor).
                return editor.FreezeMotion(Bool(arguments, "all"));
            case "gizmo":
                if (String(arguments, "operation") is { } operation)
                {
                    var requested = Parse<GizmoOperation>(operation);
                    if (requested is not (GizmoOperation.Translate or GizmoOperation.Rotate))
                        throw new ArgumentException("Choose translate or rotate.");
                    if (!editor.CanSwitchGizmo)
                        throw new ArgumentException("Finish the current drag first.");
                    if (requested != editor.GizmoMode)
                        editor.Run(HotkeyAction.ToggleGizmoMode);
                }
                if (String(arguments, "axes") is { } axes)
                    editor.Axes = Parse<GizmoAxes>(axes);
                if (String(arguments, "ball_axes") is { } ballAxes)
                    editor.BallAxes = Parse<GizmoAxes>(ballAxes);
                if (arguments["axis_flip"] is JsonValue)
                    editor.AllowAxisFlip = Bool(arguments, "axis_flip");
                if (arguments["hold_snap"] is JsonValue)
                    editor.AllowHoldSnap = Bool(arguments, "hold_snap");
                if (arguments["ray_snap"] is JsonValue)
                    editor.AllowRaySnap = Bool(arguments, "ray_snap");
                return "Gizmo set.";
            case "drag_begin":
            {
                if (editor.Drag != null)
                    throw new ArgumentException($"A {editor.Drag} drag is under way.");
                if (!overlay.Wanted)
                    throw new ArgumentException("The overlay doesn't draw (overlay Off, the window closed or out of GPose): a drag ends when it stops drawing.");
                var matrix = editor.GizmoMatrix() ?? throw new ArgumentException("No primary bone, or it can't be read this frame.");
                editor.ContactHeld = editor.GizmoMode == GizmoOperation.Translate && Bool(arguments, "alt");
                if (!editor.GizmoBegin(matrix, DragSource.Tool, editor.GizmoMode))
                    throw new ArgumentException(Refusal("The drag didn't begin: a gesture is under way or the pose isn't copied yet."));
                return "Drag began.";
            }
            case "drag_step":
            {
                if (editor.Drag != DragSource.Tool)
                    throw new ArgumentException("No tool drag is under way; drag_begin first.");
                var next = arguments["matrix"] is JsonArray values ? MatrixOf(values) : Moved(editor.GizmoMatrix()!.Value, arguments);
                if (!editor.GizmoStep(next))
                    throw new ArgumentException("The step was refused: the pose wasn't copied this frame or the gesture was dropped.");
                return "Stepped.";
            }
            case "drag_end":
                if (editor.Drag != DragSource.Tool)
                    throw new ArgumentException("No tool drag is under way.");
                editor.GizmoEnd();
                return editor.LastGesture;
            case "ik":
                return IkSettings(arguments);
            case "ik_drag":
                return IkDragSteps(IkDragBegin(arguments));
            case "reach":
                return ReachAction(arguments);
            case "place_on_body":
                return PlaceAction(arguments);
            case "ball":
            {
                var axis = Axis(arguments);
                var steps = Math.Max(1, Int(arguments, "steps") ?? 1);
                var angle = Float(arguments, "degrees") * MathF.PI / 180f;
                if (!editor.BallBegin())
                    throw new ArgumentException(Refusal("The ball drag didn't begin: a gesture is under way or the pose isn't copied yet."));
                for (var i = 0; i < steps; i++)
                    editor.BallStep(BallTurns.AxisTurn(axis, angle / steps));
                editor.BallEnd();
                return editor.LastGesture;
            }
            case "wheel":
                if (!editor.BallWheel(BallTurns.WheelTurn(Axis(arguments), Float(arguments, "notches"), Bool(arguments, "fine"))))
                    throw new ArgumentException(Refusal("The wheel turn was refused: a gesture is under way or the pose isn't copied yet."));
                return editor.LastGesture;
            case "field":
            {
                var field = String(arguments, "field") ?? throw new ArgumentException("Name the field.");
                if (arguments["value"] is not JsonArray)
                    throw new ArgumentException("Give the value.");
                var value = Vector3Of(arguments, "value");
                if (!editor.FieldBegin())
                    throw new ArgumentException(Refusal("The field wasn't taken: a gesture is under way or the pose isn't copied yet."));
                var (position, euler, scale) = editor.FieldStart;
                switch (field)
                {
                    case "position": position = value; break;
                    case "rotation": euler = value; break;
                    case "scale": scale = value; break;
                    default:
                        editor.FieldEnd();
                        throw new ArgumentException($"Unknown field '{field}'.");
                }
                editor.FieldSet(position, euler, scale);
                editor.FieldEnd();
                return editor.LastGesture;
            }
            case "reset":
            {
                var which = String(arguments, "which") ?? throw new ArgumentException("Say which.");
                if (!editor.CanChange)
                    throw new ArgumentException("A gesture is under way or no actor is chosen.");
                switch (which)
                {
                    case "bones": editor.ResetBones(); break;
                    case "face": editor.ResetFace(); break;
                    case "body": editor.ResetBody(); break;
                    case "all": editor.ResetAll(); break;
                    case "reference":
                        if (!editor.CanResetToReference)
                            throw new ArgumentException("The primary bone's partial has no reference pose, or no bone is selected.");
                        if (!editor.ResetToReference())
                            throw new ArgumentException(Refusal(editor.LastGesture ?? "Reset to reference refused."));
                        break;
                    default:
                        throw new ArgumentException($"Unknown reset '{which}'.");
                }
                return editor.LastGesture;
            }
            case "map":
                if (arguments["view"] is JsonValue)
                    window.MapView = Bool(arguments, "view");
                if (String(arguments, "page") is { } mapPage)
                    window.MapPage = mapPage;
                return $"Map {(window.MapView ? "shown" : "hidden")}, {window.MapPage}; it draws on the next frame.";
            case "map_spot":
                return MapSpotAction(arguments);
            case "categories":
            {
                var filter = editor.Filter;
                if (arguments["nsfw"] is JsonValue)
                    editor.ShowNsfw = Bool(arguments, "nsfw");
                if (arguments["all"] is JsonValue)
                    filter.All(Bool(arguments, "all"));
                if (Bool(arguments, "reset"))
                    filter.Reset();
                if (String(arguments, "only") is { } only)
                    filter.Only(CategoryNamed(only));
                if (String(arguments, "category") is { } category)
                    filter.Set(CategoryNamed(category), arguments["enabled"] is JsonValue ? Bool(arguments, "enabled") : !filter.IsEnabled(category));
                if (arguments["only_moved"] is JsonValue)
                    editor.OnlyMoved = Bool(arguments, "only_moved");
                return "Categories set.";
            }
            case "reopen_button":
            {
                var reopen = Reopen ?? throw new ArgumentException("The reopen button isn't there: the posing core didn't start.");
                if (arguments["enabled"] is JsonValue)
                    reopen.Enabled = Bool(arguments, "enabled");
                return $"Reopen button {(reopen.Enabled ? "on" : "off")}.";
            }
            case "preset_save":
                return $"Saved '{editor.SavePreset(String(arguments, "name") ?? throw new ArgumentException("Name the preset."))}'.";
            case "preset_apply":
                return editor.ApplyPreset(String(arguments, "name") ?? throw new ArgumentException("Name the preset.")) ? "Applied." : throw new ArgumentException("No such preset.");
            case "preset_delete":
                return editor.DeletePreset(String(arguments, "name") ?? throw new ArgumentException("Name the preset.")) ? "Deleted." : throw new ArgumentException("No such preset.");
            case "lock":
            case "unlock":
            {
                var bone = BoneNamed(arguments, true);
                editor.SetLock(bone, action == "lock");
                return $"{bone.Name} {action}ed.";
            }
            case "mirror_pose":
                if (!editor.CanChange)
                    throw new ArgumentException("A gesture is under way or no actor is chosen.");
                if (!editor.MirrorPose())
                    throw new ArgumentException(editor.LastGesture ?? "The mirror was refused.");
                return editor.LastGesture;
            case "natural_joints":
                if (!editor.CanChange)
                    throw new ArgumentException("A gesture is under way or no actor is chosen.");
                return editor.NaturalJoints() ?? throw new ArgumentException(editor.LastGesture ?? "Natural joints was refused.");
            case "mirror_mode":
            {
                var bone = BoneNamed(arguments, true);
                if (!editor.HasTwin(bone))
                    throw new ArgumentException($"{bone.Name} has no twin in its part.");
                editor.SetMirrorMode(bone, String(arguments, "mirror") is { } mode ? Parse<MirrorMode>(mode) : MirrorModes.Next(editor.MirrorModeOf(bone)));
                return $"{bone.Name}: mirror mode {editor.MirrorModeOf(bone)}.";
            }
            case "hand_shape":
            {
                if (!editor.CanChange)
                    throw new ArgumentException("A gesture is under way or no actor is chosen.");
                var shape = String(arguments, "shape") ?? throw new ArgumentException("Name the shape.");
                if (!HandShapes.BuiltIn.ContainsKey(shape))
                    throw new ArgumentException($"Unknown shape '{shape}'; the shapes are {string.Join(", ", HandShapes.Order)}.");
                MotionSide? side = (String(arguments, "side") ?? "both") switch
                {
                    "left" => MotionSide.Left,
                    "right" => MotionSide.Right,
                    "both" => null,
                    var other => throw new ArgumentException($"Unknown side '{other}'."),
                };
                var curl = arguments["curl"] is JsonValue ? Math.Clamp(Float(arguments, "curl"), -1, 1) : 0;
                var spread = arguments["spread"] is JsonValue ? Math.Clamp(Float(arguments, "spread"), -1, 1) : 0;
                if (!editor.ApplyHandShape(side, new HandShape(shape, curl, spread)))
                    throw new ArgumentException(editor.LastGesture ?? "The hand shape was refused.");
                return editor.LastGesture;
            }
            case "pivot":
                editor.Pivot = Bool(arguments, "enabled");
                return $"Pivot {(editor.Pivot ? "on" : "off")}.";
            case "slot":
            {
                var slotName = String(arguments, "slot") ?? throw new ArgumentException("Name the slot.");
                var slot = Parse<SkeletonSlot>(slotName);
                if (!editor.SelectSlot(slot))
                    throw new ArgumentException($"Slot {slot} refused: a gesture is under way or the actor has nothing there; offered {string.Join(", ", editor.OfferedSlots)}.");
                return $"Slot {editor.Slot}.";
            }
            case "actor_transform":
                return ActorTransformAction(arguments);
            case "attach":
            {
                var writer = session.Writer;
                return $"Attachment updates: {writer.AttachRuns} run ({writer.LastFrameAttachRuns} last frame), {writer.AttachSkips} skipped, {writer.AttachErrors} errors" +
                       (writer.LastAttachError is { } error ? $" (last: {error})." : ".");
            }
            case "dot_offset":
            {
                if (arguments["use_offsets"] is JsonValue)
                    editor.UseDotOffsets = Bool(arguments, "use_offsets");
                if (String(arguments, "bone") is { } offsetBone)
                {
                    if (Bool(arguments, "clear"))
                    {
                        if (!editor.SetDotOffset(offsetBone, null))
                            throw new ArgumentException($"{offsetBone} has no dot offset.");
                    }
                    else if (arguments["offset"] is JsonArray)
                    {
                        if (!editor.SetDotOffset(offsetBone, Vector3Of(arguments, "offset")))
                            throw new ArgumentException("The offset was refused (empty name or not finite).");
                    }
                    else
                        throw new ArgumentException("Give offset or clear.");
                }
                return $"Dot offsets {(editor.UseDotOffsets ? "on" : "off")}: " + (editor.DotOffsetTable.Count == 0 ? "none." :
                    string.Join("; ", editor.DotOffsetTable.Select(pair => $"{pair.Key} ({Round(pair.Value.X)}, {Round(pair.Value.Y)}, {Round(pair.Value.Z)})")) + ".");
            }
            case "hotkeys":
                return string.Join("; ", Hotkeys.Order.Select(hotkey => $"{hotkey}: {Hotkeys.Describe(editor.HotkeyOf(hotkey), key => ((Dalamud.Game.ClientState.Keys.VirtualKey)key).ToString())}")) +
                       (Hotkeys.Conflicts(editor.HotkeyTable) is { Count: > 0 } conflicts ? $". Conflicts: {string.Join(", ", conflicts.Select(pair => $"{pair.First}/{pair.Second}"))}." : ".");
            case "hotkey_set":
            {
                var hotkey = Parse<HotkeyAction>(String(arguments, "hotkey") ?? throw new ArgumentException("Name the hotkey action."));
                var keyName = String(arguments, "key") ?? throw new ArgumentException("Give the key (a VirtualKey name such as Z or ESCAPE, none, or default).");
                var binding = keyName.ToLowerInvariant() switch
                {
                    "none" => HotkeyBinding.None,
                    "default" => Hotkeys.Defaults.GetValueOrDefault(hotkey) ?? HotkeyBinding.None,
                    _ => new HotkeyBinding((int)Parse<Dalamud.Game.ClientState.Keys.VirtualKey>(keyName), Bool(arguments, "ctrl"), Bool(arguments, "shift"), Bool(arguments, "alt")),
                };
                editor.SetHotkey(hotkey, binding);
                window.HotkeysChanged();
                return $"{hotkey}: {Hotkeys.Describe(editor.HotkeyOf(hotkey), key => ((Dalamud.Game.ClientState.Keys.VirtualKey)key).ToString())}.";
            }
            case "press":
                return editor.Run(Parse<HotkeyAction>(String(arguments, "hotkey") ?? throw new ArgumentException("Name the hotkey action.")));
            case "undo":
                return editor.Undo() ? "Undone." : "Nothing to undo, or a gesture is under way.";
            case "redo":
                return editor.Redo() ? "Redone." : "Nothing to redo, or a gesture is under way.";
            case "hold_settings":
                // Taken before this runs, as for every changing action (TakesHold).
                return settings.Held ? "Settings held: nothing is saved, and the timed autosaves go to the test folder until GPose ends." : "The settings couldn't be held.";
            case "release_settings":
            {
                // The settings first: the importer's options worked out again below are the user's.
                var released = ReleaseSettings();
                import.DropUnsaved();
                browser.Library.DropUnsaved();
                return (released ? "Settings released: the user's are back in memory, nothing was saved." : "The settings weren't held.") +
                       " The importer's, the library's and the presets' unsaved changes were dropped.";
            }
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>What the posing window and the overlay show now.</summary>
    private JsonObject UiState(string? message)
    {
        var live = editor.Live();
        var gizmo = editor.GizmoMatrix();
        JsonArray? gizmoNow = null;
        if (gizmo is { } matrix && live != null && GameCamera.Read() is { } camera)
        {
            var viewport = overlay.Viewport;
            var toClip = PoseGizmo.World(live.Position, live.Rotation, live.Scale) * camera.View * viewport.Projection(camera.Projection);
            if (PoseGizmo.Project(matrix.Translation, toClip, viewport.Pos, viewport.Size, out var screen))
                gizmoNow = new JsonArray(Round(screen.X), Round(screen.Y));
        }
        var bone = editor.PrimaryBone;
        JsonObject? primary = null;
        if (bone != null)
        {
            var key = new BoneKey(editor.ActorIndex, editor.Slot, bone.PartialIndex, bone.Name);
            var stored = session.Edits.Get(key);
            primary = new JsonObject
            {
                ["name"] = bone.Name,
                ["readable"] = BoneNames.Readable(bone.Name),
                ["partial"] = bone.PartialIndex,
                ["shown"] = editor.PrimaryTransform() is { } shown ? Transform(shown) : null,
                ["offset"] = new JsonObject
                {
                    ["position"] = Vector(stored.Position),
                    ["rotationDegrees"] = Vector(BoneOffset.ToEuler(stored.Rotation)),
                    ["scale"] = Vector(stored.Scale),
                },
                ["captured"] = editor.PrimaryCaptured,
                ["locked"] = editor.PrimaryLocked,
                ["mirrorMode"] = editor.HasTwin(bone) ? editor.MirrorModeOf(bone).ToString() : "no twin",
                ["moved"] = editor.IsMoved(bone),
                ["inFilter"] = editor.Shows(bone),
            };
        }
        var active = session.Gestures.Active;
        return new JsonObject
        {
            ["message"] = message,
            ["settingsHeld"] = settings.Held,
            ["gposing"] = session.GPose.IsGPosing,
            ["frame"] = session.Frame,
            ["windowOpen"] = window.MainOpen,
            ["posingWindowOpen"] = window.IsOpen,
            ["actor"] = editor.Actor is { } actor ? new JsonObject { ["index"] = actor.ObjectIndex, ["name"] = actor.Name } : null,
            ["slot"] = new JsonObject
            {
                ["chosen"] = editor.Slot.ToString(),
                ["offered"] = new JsonArray(editor.OfferedSlots.Select(slot => (JsonNode)JsonValue.Create(slot.ToString())).ToArray()),
            },
            ["actorTransform"] = ActorTransformNode(),
            ["selection"] = new JsonObject
            {
                ["bones"] = new JsonArray(editor.Selection.Bones.Select(name => (JsonNode)JsonValue.Create(name)).ToArray()),
                ["primary"] = editor.Selection.Primary,
                ["spansPartials"] = editor.SpansPartials,
            },
            ["primary"] = primary,
            ["overlay"] = new JsonObject
            {
                ["mode"] = editor.OverlayMode.ToString(),
                ["areas"] = editor.OverlayAreas.ToString(),
                ["wanted"] = overlay.Wanted,
                ["drawnFrame"] = overlay.DrawnFrame,
                ["imguiFrame"] = ImGui.GetFrameCount(),
                ["dotsShown"] = overlay.DotsShown,
                ["lights"] = new JsonObject
                {
                    ["wanted"] = overlay.LightsWanted,
                    ["shapes"] = overlay.LightsDrawn,
                    ["markers"] = overlay.MarkersDrawn,
                    ["hovered"] = overlay.LightHovered,
                    ["dragging"] = overlay.LightDragging,
                },
            },
            ["gizmo"] = new JsonObject
            {
                ["operation"] = editor.GizmoMode.ToString(),
                ["axes"] = editor.Axes.ToString(),
                ["ballAxes"] = editor.BallAxes.ToString(),
                ["axisFlip"] = editor.AllowAxisFlip,
                ["holdSnap"] = editor.AllowHoldSnap,
                ["raySnap"] = editor.AllowRaySnap,
                ["drag"] = editor.Drag?.ToString(),
                ["matrix"] = gizmo is { } now ? MatrixNode(now) : null,
                ["screenNow"] = gizmoNow,
                ["drawnMatrix"] = overlay.GizmoMatrix is { } drawn ? MatrixNode(drawn) : null,
                ["drawnScreen"] = overlay.GizmoScreen is { } at ? new JsonArray(Round(at.X), Round(at.Y)) : null,
            },
            ["ik"] = IkNode(),
            ["place"] = PlaceNode(),
            ["ballDragging"] = editor.BallDragging,
            ["fieldEditing"] = editor.FieldEditing,
            ["gesture"] = active == null ? null : new JsonObject
            {
                ["ours"] = editor.Editing,
                ["partial"] = active.Key.Partial,
                ["updates"] = active.Updates,
                ["offsets"] = active.Offsets?.Count(offset => !offset.IsIdentity),
            },
            ["map"] = MapNode(),
            ["categories"] = CategoriesNode(),
            ["reopenButton"] = Reopen is { } reopen ? new JsonObject
            {
                ["enabled"] = reopen.Enabled,
                ["wanted"] = reopen.Wanted,
                ["drawnFrame"] = reopen.DrawnFrame,
                ["spot"] = reopen.DrawnSpot is { } spot ? new JsonArray(Round(spot.X), Round(spot.Y)) : null,
            } : null,
            ["presets"] = new JsonObject(editor.Presets.OrderBy(preset => preset.Key, StringComparer.OrdinalIgnoreCase).Select(preset =>
                KeyValuePair.Create(preset.Key, (JsonNode?)new JsonArray(preset.Value.Select(id => (JsonNode)JsonValue.Create(id)).ToArray())))),
            ["locks"] = new JsonArray(editor.Locks.Actor(editor.ActorIndex).Select(key => (JsonNode)JsonValue.Create($"{key.Partial}:{key.Bone}")).ToArray()),
            ["mirrorModes"] = new JsonObject(editor.Mirrors.Actor(editor.ActorIndex).Select(pair =>
                KeyValuePair.Create($"{pair.Key.Partial}:{pair.Key.Bone}", (JsonNode?)JsonValue.Create(pair.Mode.ToString())))),
            ["pivot"] = editor.Pivot,
            ["groups"] = new JsonArray(editor.Groups().Select(group => (JsonNode)new JsonObject
            {
                ["name"] = group.Group.Name,
                ["members"] = group.Members.Length,
            }).ToArray()),
            ["lastGesture"] = editor.LastGesture,
            ["undo"] = editor.UndoCount,
            ["redo"] = editor.RedoCount,
            ["actorEdits"] = editor.ActorIndex >= 0 ? EditStore.ActorEdits(session.Edits.Snapshot, editor.ActorIndex).Length : 0,
        };
    }

    /// <summary>
    /// ik: sets the IK box, the Keep out of bodies box (keep_out), the Bend slider, the Whole arm and Hold head boxes, the Hand contact box and its Fit (hand_contact, fit) and the Hold
    /// boxes the primary bone's drag shows, as the window's controls do.
    /// </summary>
    private string IkSettings(JsonObject arguments)
    {
        if (arguments["enabled"] is JsonValue)
            editor.Ik = Bool(arguments, "enabled");
        if (arguments["keep_out"] is JsonValue)
            editor.KeepOut = Bool(arguments, "keep_out");
        if (arguments["bend"] is JsonValue)
            editor.DragBend = Math.Clamp(Float(arguments, "bend"), -180, 180);
        if (arguments["whole_arm"] is JsonValue)
            editor.Holds.WholeArm = Bool(arguments, "whole_arm");
        if (arguments["hold_head"] is JsonValue)
            editor.Holds.ArmHoldsHead = Bool(arguments, "hold_head");
        if (arguments["hand_contact"] is JsonValue)
            editor.Holds.HandContact = Bool(arguments, "hand_contact");
        if (String(arguments, "fit") is { } fit)
            editor.Holds.Fit = ContactFits.Parse(fit) ?? throw new ArgumentException($"Unknown fit '{fit}': {string.Join(", ", ContactFits.Names)}.");
        if (arguments["holds"] is JsonObject holds)
        {
            var choice = editor.Choice;
            if (choice.Holds == DragHold.None || editor.PrimarySkeleton is not { } skeleton || editor.PrimaryBone is not { } bone)
                throw new ArgumentException("The primary bone's drag shows no Hold boxes: select the hips, the head or a back bone, with IK on.");
            var head = choice.Holds == DragHold.Head;
            var offered = editor.Holds.Bones(skeleton, head, editor.Selection.Bones, head ? bone.Name : PinChains.Head);
            foreach (var (name, value) in holds)
            {
                if (!offered.Contains(name))
                    throw new ArgumentException($"No Hold box for {name}; the boxes are {string.Join(", ", offered)}.");
                editor.Holds.Hold(head, name, value is JsonValue held && held.TryGetValue<bool>(out var flag) && flag);
            }
        }
        // A tool drag under way follows a Hand contact or Fit change at once, as a mouse drag does on its next frame.
        editor.ContactCheck();
        return "IK set.";
    }

    /// <summary>
    /// ik_drag: one gizmo drag through the handlers ImGuizmo's drag calls (begin, steps, end), the gizmo matrix moved by move (model
    /// space) or turned by turn (degrees, turn_space) over steps equal steps. The arguments choose the operation independently
    /// of the on-screen mode. IK runs as the IK box has it. alt holds the Hand
    /// contact modifier for the drag; with contact on, the tool waits after the begin (up to 10 s) for the bodies to be read.
    /// </summary>
    private sealed record IkDragPlan(Vector3 Scale, NQuaternion Rotation, Vector3 Position, Vector3 Move, NQuaternion Turn, bool BoneSpace, int Steps);

    /// <summary>ik_drag's begin, see <see cref="IkDragPlan"/>.</summary>
    private IkDragPlan IkDragBegin(JsonObject arguments)
    {
        if (editor.Drag != null)
            throw new ArgumentException($"A {editor.Drag} drag is under way.");
        var turning = arguments["turn"] is JsonArray;
        var moving = arguments["move"] is JsonArray;
        if (turning == moving)
            throw new ArgumentException("Give move or turn.");
        var operation = moving ? GizmoOperation.Translate : GizmoOperation.Rotate;
        var start = editor.GizmoMatrix() ?? throw new ArgumentException("No primary bone, or it can't be read this frame.");
        if (!Matrix4x4.Decompose(start, out var scale, out var rotation, out var position))
            throw new ArgumentException("The gizmo's matrix can't be taken apart.");
        var move = Vector3Of(arguments, "move");
        var turn = BoneOffset.FromEuler(Vector3Of(arguments, "turn"));
        var space = String(arguments, "turn_space") ?? "bone";
        if (space is not ("bone" or "model"))
            throw new ArgumentException($"Unknown turn_space '{space}'.");
        var steps = Math.Max(1, Int(arguments, "steps") ?? 1);
        editor.ContactHeld = Bool(arguments, "alt");
        if (!editor.GizmoBegin(start, DragSource.Tool, operation))
            throw new ArgumentException(Refusal("The drag didn't begin: a gesture is under way or the pose isn't copied yet."));
        return new IkDragPlan(scale, rotation, position, move, turn, space == "bone", steps);
    }

    /// <summary>ik_drag's steps and end, after <see cref="IkDragBegin"/>.</summary>
    private string? IkDragSteps(IkDragPlan plan)
    {
        var (scale, rotation, position, move, turn, boneSpace, steps) = plan;
        if (editor.Drag != DragSource.Tool)
            throw new ArgumentException("The drag ended before its steps (the gesture was dropped).");
        for (var i = 1; i <= steps; i++)
        {
            var part = NQuaternion.Slerp(NQuaternion.Identity, turn, (float)i / steps);
            var turned = boneSpace ? rotation * part : part * rotation;
            var matrix = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(NQuaternion.Normalize(turned)) *
                         Matrix4x4.CreateTranslation(position + move * i / steps);
            if (!editor.GizmoStep(matrix))
            {
                editor.GizmoEnd();
                throw new ArgumentException($"Step {i} was refused: the pose wasn't copied this frame or the gesture was dropped.");
            }
        }
        editor.GizmoEnd();
        return editor.LastGesture;
    }

    /// <summary>
    /// reach: the window's Reach to (<see cref="PoseEditor.Reach"/>) for the active bone onto <c>bone</c> of the actor at <c>index</c> (default the
    /// posed actor), <c>gap</c> metres short (default the saved gap, which this doesn't change). A refusal is an error; the miss goes in reachMiss.
    /// </summary>
    private string ReachAction(JsonObject arguments)
    {
        var index = Int(arguments, "index") ?? editor.ActorIndex;
        var actor = session.Tracker.Find(index) ?? throw new ArgumentException($"No tracked actor at index {index}.");
        var bone = String(arguments, "bone") ?? throw new ArgumentException("Name the target bone.");
        var gap = arguments["gap"] is JsonValue ? Float(arguments, "gap") : editor.ReachGap;
        var result = editor.Reach(new Game.ActorId(actor.ObjectIndex, actor.Address), bone, gap);
        return editor.LastReachMiss != null ? result : throw new ArgumentException(result);
    }

    /// <summary>place_on_body's first frame: the pick begun when none is under way (a refusal is an error); the build to wait for.</summary>
    private Task<Game.SurfaceBuild>? PlaceBegin()
    {
        if (!editor.Placing && editor.BeginPlace() is { } refused)
            throw new ArgumentException(refused);
        return editor.PlaceBuild;
    }

    /// <summary>
    /// place_on_body after the bodies were waited for: begin says how the pick stands, cancel ends it as Escape does, and place puts the hand on
    /// the spot screen, origin and direction, or point picks, or on the measured place named, through the same calls the overlay's click makes
    /// (<see cref="PoseEditor.PlaceOnBody"/>).
    /// </summary>
    private string? PlaceAction(JsonObject arguments)
    {
        switch (String(arguments, "pick") ?? "place")
        {
            case "cancel":
                editor.CancelPlace(BodyPlace.Cancelled);
                return editor.LastGesture;
            case "begin":
                return editor.PlaceStatus;
            case "place":
                break;
            default:
                throw new ArgumentException($"Unknown pick '{String(arguments, "pick")}': begin, place or cancel.");
        }
        if (editor.PlaceBuild is not { IsCompletedSuccessfully: true })
            throw new ArgumentException(editor.PlaceStatus ?? "No pick is under way.");
        PlaceSpot? spot;
        if (arguments["screen"] is JsonArray { Count: 2 } screen)
        {
            if (GameCamera.Read() is not { } camera)
                throw new ArgumentException("The game camera can't be read.");
            var viewport = overlay.Viewport;
            var at = new Vector2(screen[0]!.GetValue<float>(), screen[1]!.GetValue<float>());
            spot = PosingOverlay.MouseRay(camera.View, camera.Projection, at, viewport) is var (origin, direction) ? editor.PlaceAim(origin, direction) : null;
        }
        else if (arguments["origin"] is JsonArray && arguments["direction"] is JsonArray)
            spot = editor.PlaceAim(Vector3Of(arguments, "origin"), Vector3Of(arguments, "direction"));
        else if (arguments["point"] is JsonArray)
            spot = editor.PlaceNear(Vector3Of(arguments, "point"), BodyPlace.NearReach);
        else if (String(arguments, "place") is { } name)
        {
            if (editor.PlaceList is not { IsCompletedSuccessfully: true } list)
                throw new ArgumentException("The places on the bodies couldn't be measured.");
            var index = Int(arguments, "index") ?? editor.ActorIndex;
            PlaceSpot[] places = [.. list.Result.Where(place => place.Actor == index)];
            spot = places.Where(place => place.RegionName.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(place => (PlaceSpot?)place).FirstOrDefault() ??
                throw new ArgumentException($"Actor {index} has no place '{name}': {(places.Length > 0 ? string.Join(", ", places.Select(place => place.RegionName)) : "none found")}.");
        }
        else
            throw new ArgumentException("Give screen [x, y], origin and direction, point, or place.");
        return spot is { } picked ? editor.PlaceOnBody(picked, Bool(arguments, "stay")) : "Nothing placed: no body there.";
    }

    /// <summary>Place on body's pick: whether it is under way and for which hand, its status, why it can't begin, its bodies, and the spots hovered and last placed on.</summary>
    private JsonObject PlaceNode()
    {
        JsonObject? Spot(PlaceSpot? spot) => spot is { } at
            ? new JsonObject
            {
                ["point"] = Vector(at.Point),
                ["normal"] = Vector(at.Normal),
                ["actor"] = at.Actor,
                ["bone"] = at.Bone,
                ["region"] = at.RegionName,
                ["label"] = BodyPlace.Label(at, editor.PlaceOwner(at)),
            }
            : null;
        var built = editor.PlaceBuild is { IsCompletedSuccessfully: true } build ? build.Result : null;
        return new JsonObject
        {
            ["picking"] = editor.Placing,
            ["hand"] = editor.PlaceHand,
            ["status"] = editor.PlaceStatus,
            ["refusal"] = editor.PlaceRefusal(),
            ["build"] = editor.Placing ? editor.PlaceBuild?.Status.ToString() ?? "WaitingToRead" : null,
            ["buildMs"] = built != null ? Round((float)built.Timings.TotalMs) : null,
            ["triangles"] = built?.Surface.TriangleCount,
            ["actors"] = built != null ? new JsonArray(built.Surface.Actors.Select(index => (JsonNode)JsonValue.Create(index)).ToArray()) : null,
            ["problems"] = built is { Problems.Count: > 0 } ? new JsonArray(built.Problems.Select(problem => (JsonNode)JsonValue.Create(problem)).ToArray()) : null,
            ["places"] = editor.PlaceList is { IsCompletedSuccessfully: true } list
                ? new JsonArray([.. list.Result.Select(place => (JsonNode)new JsonObject
                {
                    ["place"] = place.RegionName, ["actor"] = place.Actor, ["bone"] = place.Bone, ["point"] = Vector(place.Point), ["normal"] = Vector(place.Normal),
                })])
                : null,
            ["overlayWanted"] = overlay.BodyPickWanted,
            ["hovered"] = Spot(editor.PlaceHovered),
            ["last"] = Spot(editor.LastPlace),
        };
    }

    /// <summary>
    /// map_spot: where the map drew <c>bone</c>'s dots at its last draw, and which bone the mouse's hit test takes at each; with click, a
    /// click there (ctrl, shift) through the same handler the map's click calls.
    /// </summary>
    private string MapSpotAction(JsonObject arguments)
    {
        var name = String(arguments, "bone") ?? throw new ArgumentException("Name the bone.");
        if (!window.MapView || window.MapDrawnFrame < 0)
            throw new ArgumentException("The map isn't shown: set it with the map action and let a frame draw.");
        var spots = window.MapSpots.Where(spot => spot.Bone.Name == name).ToArray();
        if (spots.Length == 0)
            return $"The map has no dot for {name} (on the {window.MapPage} page).";
        var hit = PosingWindow.MapHit(window.MapSpots, spots[0].At, PosingWindow.MapReach);
        var taken = hit >= 0 ? window.MapSpots[hit].Bone : null;
        if (Bool(arguments, "click"))
        {
            if (taken == null)
                throw new ArgumentException("The hit test took no dot there.");
            editor.Click(taken, Bool(arguments, "ctrl"), Bool(arguments, "shift"));
        }
        return $"{spots.Length} dot(s): " + string.Join("; ", spots.Select(spot => $"{spot.Section} at ({Round(spot.At.X)}, {Round(spot.At.Y)})")) +
               $"; the hit test there takes {taken?.Name ?? "nothing"}" + (Bool(arguments, "click") ? ", clicked." : ".");
    }

    /// <summary>The map as last drawn.</summary>
    private JsonObject MapNode()
    {
        var model = editor.Actor?.Body.Model;
        var race = PoseMap.Race(editor.Actor?.Body.RaceCode, model?.Partial(0)?.FileName);
        return new JsonObject
        {
            ["view"] = window.MapView,
            ["page"] = window.MapPage,
            ["drawnFrame"] = window.MapDrawnFrame,
            ["race"] = race,
            ["faceSection"] = model != null ? PoseMap.FaceSection(race, bone => model.FirstVisible(bone) != null).Key : null,
            ["sections"] = new JsonArray(window.MapSections.Select(key => (JsonNode)JsonValue.Create(key)).ToArray()),
            ["spots"] = window.MapSpots.Count,
            ["spotBones"] = new JsonArray(window.MapSpots.Select(spot => spot.Bone.Name).Distinct().Select(bone => (JsonNode)JsonValue.Create(bone)).ToArray()),
        };
    }

    /// <summary>The category filter as the Filter menu shows it.</summary>
    private JsonObject CategoriesNode()
    {
        var filter = editor.Filter;
        return new JsonObject
        {
            ["nsfw"] = editor.ShowNsfw,
            ["onlyMoved"] = editor.OnlyMoved,
            ["movedBones"] = editor.MovedCount,
            ["version"] = filter.Version,
            ["enabled"] = new JsonArray(filter.Enabled.Select(id => (JsonNode)JsonValue.Create(id)).ToArray()),
            ["list"] = new JsonArray(filter.Categories.Select(category => (JsonNode)new JsonObject
            {
                ["id"] = category.Id,
                ["name"] = category.Name,
                ["group"] = category.IsGroup,
                ["offered"] = filter.Offered(category),
                ["enabled"] = category.IsGroup ? filter.GroupState(category) is { } state ? JsonValue.Create(state) : JsonValue.Create("mixed") : JsonValue.Create(filter.IsEnabled(category.Id)),
                ["nsfw"] = category.IsNsfw,
            }).ToArray()),
        };
    }

    private string CategoryNamed(string id) =>
        editor.Filter.Categories.Any(category => category.Id == id) ? id : throw new ArgumentException($"Unknown category '{id}'.");

    /// <summary>The IK row as the window shows it, the GPose settings it warns about, and the last IK solve.</summary>
    private JsonObject IkNode()
    {
        var choice = editor.Choice;
        var node = new JsonObject
        {
            ["box"] = editor.Ik,
            ["ik"] = choice.Ik,
            ["enabled"] = choice.IkEnabled,
            ["drags"] = choice.Drags,
            ["tip"] = choice.Tip,
            ["keepOut"] = editor.KeepOut,
            ["guard"] = editor.GuardState,
            ["swings"] = new JsonArray(editor.LastSwings.Select(swing => (JsonNode)Round(swing)).ToArray()),
            ["bendShown"] = choice.Bends,
            ["bend"] = Round(editor.DragBend),
            ["wholeArmShown"] = choice.Arms,
            ["wholeArm"] = editor.Holds.WholeArm,
            ["holdHead"] = editor.Holds.ArmHoldsHead,
            ["wholeArmTip"] = choice.ArmTip,
            ["handContactShown"] = choice.Contacts,
            ["handContact"] = editor.Holds.HandContact,
            ["fit"] = editor.Holds.Fit.ToString(),
            ["contact"] = ContactNode(),
            ["motionFrozen"] = editor.MotionFrozen,
            ["faceCameraTurnsHead"] = editor.FaceCameraTurnsHead,
        };
        if (choice.Holds != DragHold.None && editor.PrimarySkeleton is { } skeleton && editor.PrimaryBone is { } bone)
        {
            var head = choice.Holds == DragHold.Head;
            node["holds"] = new JsonArray(editor.Holds.Bones(skeleton, head, editor.Selection.Bones, head ? bone.Name : PinChains.Head)
                .Select(name => (JsonNode)new JsonObject { ["bone"] = name, ["label"] = DragHolds.Label(name), ["held"] = editor.Holds.Holds(head, name) })
                .ToArray());
        }
        if (editor.LastIk is { } last)
        {
            var solve = new JsonObject
            {
                ["solver"] = last.Solver,
                ["end"] = last.EndName,
                ["chain"] = new JsonArray(last.Chain.Select(name => (JsonNode)JsonValue.Create(name)).ToArray()),
                ["anchors"] = new JsonArray(last.Anchors.Select(name => (JsonNode)JsonValue.Create(name)).ToArray()),
                ["aim"] = last.Aim is { } aim ? Vector(aim) : null,
                ["aimMiss"] = last.Aim != null ? Round(last.Miss) : null,
                ["anchorMiss"] = Round(last.AnchorMiss),
                ["turnShortDegrees"] = last.Aim == null ? Round(last.AngleShort) : null,
                ["twinEnd"] = last.TwinEnd,
                ["twinAim"] = last.TwinAim is { } twinAim ? Vector(twinAim) : null,
                ["twinMiss"] = last.TwinMiss is { } twinMiss ? Round(twinMiss) : null,
                ["obstacle"] = last.Obstacle,
                ["armSurface"] = last.Obstacle != null ? editor.ArmObstacleState : null,
            };
            // Where the writer put the end since: on the body only, as a face's or hair's final pose stands on the body's head. The aim is in
            // the pose without the gaze, so on a body the gaze turned it isn't compared.
            if (last.Aim is { } aimed && session.Gestures.Last is { Key.Partial: 0 } gesture && session.Captures.Latest(gesture.Key) is { } capture &&
                capture.Partial == gesture.Partial && last.End < capture.Final.Length)
                solve["finalMiss"] = capture.GazeTurned
                    ? "none: the gaze turned the body, and the aim is in the pose without it"
                    : capture.Frame > gesture.UpdatedFrame
                        ? Round(Vector3.Distance(capture.Final[last.End].Position, aimed))
                        : "not yet: the writer hasn't run since the last update";
            node["last"] = solve;
        }
        return node;
    }

    /// <summary>
    /// What the last hand-contact solve did (world metres, degrees), how the bodies' read for the drag stands, and the drawn palm's offset from
    /// the built one at the drag's start (model space; Customize+ shows it); null before the first.
    /// </summary>
    private JsonObject? ContactNode()
    {
        var offset = editor.ContactDrawnOffset is { } drawn ? Vector(drawn) : null;
        if (editor.LastContact is not { } last)
            return editor.ContactBuild != null || offset != null
                ? new JsonObject { ["build"] = editor.ContactBuild?.Status.ToString(), ["drawnOffset"] = offset }
                : null;
        return new JsonObject
        {
            ["drawnOffset"] = offset,
            ["cutShort"] = last.CutShort,
            ["snapped"] = last.Snapped,
            ["full"] = last.Full,
            ["outOfReach"] = last.OutOfReach,
            ["distance"] = last.Distance is { } distance ? Round(distance) : null,
            ["gap"] = last.Gap is { } gap ? Round(gap) : null,
            ["targetGap"] = Round(last.TargetGap),
            ["turn"] = last.Turn is { } turn ? Round(turn) : null,
            ["tilt"] = last.Tilt is { } tilt ? Round(tilt) : null,
            ["slides"] = last.Slides,
            ["actor"] = last.Actor,
            ["bone"] = last.Bone,
            ["touching"] = new JsonArray(last.Touching.Select(finger => (JsonNode)JsonValue.Create(finger)).ToArray()),
            ["wristExcess"] = Round(last.WristExcess),
            ["candidates"] = last.Candidates,
            ["milliseconds"] = Round((float)last.Milliseconds),
            ["miss"] = last.Miss is { } miss ? Round(miss) : null,
            ["build"] = editor.ContactBuild?.Status.ToString(),
        };
    }

    /// <summary>The gizmo's matrix moved from <paramref name="current"/> by the turn, move and scale factor the arguments give.</summary>
    private static Matrix4x4 Moved(Matrix4x4 current, JsonObject arguments)
    {
        if (!Matrix4x4.Decompose(current, out var scale, out var rotation, out var position))
            throw new ArgumentException("The gizmo's matrix can't be taken apart.");
        if (arguments["turn"] is JsonArray)
        {
            var turn = BoneOffset.FromEuler(Vector3Of(arguments, "turn"));
            var space = String(arguments, "turn_space") ?? "bone";
            rotation = space switch
            {
                "bone" => rotation * turn,
                "model" => turn * rotation,
                _ => throw new ArgumentException($"Unknown turn_space '{space}'."),
            };
        }
        position += Vector3Of(arguments, "move");
        if (arguments["scale"] is JsonArray)
            scale *= Vector3Of(arguments, "scale");
        return Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(NQuaternion.Normalize(rotation)) * Matrix4x4.CreateTranslation(position);
    }

    private static Matrix4x4 MatrixOf(JsonArray values)
    {
        if (values.Count != 16)
            throw new ArgumentException("matrix needs 16 numbers.");
        var m = new float[16];
        for (var i = 0; i < 16; i++)
            m[i] = values[i]!.GetValue<float>();
        return new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7], m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
    }

    private static JsonArray MatrixNode(Matrix4x4 m) => new(
        Round(m.M11), Round(m.M12), Round(m.M13), Round(m.M14),
        Round(m.M21), Round(m.M22), Round(m.M23), Round(m.M24),
        Round(m.M31), Round(m.M32), Round(m.M33), Round(m.M34),
        Round(m.M41), Round(m.M42), Round(m.M43), Round(m.M44));

    /// <summary>The bone a UI action names, as the list shows it; with <paramref name="orPrimary"/> the primary bone when none is named.</summary>
    private Bone BoneNamed(JsonObject arguments, bool orPrimary = false)
    {
        var name = String(arguments, "bone");
        if (name == null)
            return orPrimary && editor.PrimaryBone is { } primary ? primary : throw new ArgumentException("Name the bone.");
        return editor.SlotModel?.FirstVisible(name) ?? throw new ArgumentException($"The actor's {editor.Slot} has no shown bone {name}.");
    }

    /// <summary>Why a begin was refused: the primary bone's lock when it has one, else <paramref name="otherwise"/>.</summary>
    private string Refusal(string otherwise) =>
        editor.PrimaryLocked ? $"{editor.PrimaryBone!.Name} is locked: unlock it to pose it." : otherwise;

    /// <summary>
    /// actor_transform: op read (default), set (actor_position, actor_rotation in degrees, actor_scale; each left as it is when not given)
    /// as the Actor fields do (one undo step), or reset (back to the original, one undo step).
    /// </summary>
    private string ActorTransformAction(JsonObject arguments)
    {
        var op = String(arguments, "op") ?? "read";
        switch (op)
        {
            case "read":
                return ActorTransformNode()?.ToJsonString() ?? "The actor's place can't be read.";
            case "set":
            {
                Vector3? position = arguments["actor_position"] is JsonArray ? Vector3Of(arguments, "actor_position") : null;
                NQuaternion? rotation = arguments["actor_rotation"] is JsonArray ? BoneOffset.FromEuler(Vector3Of(arguments, "actor_rotation")) : null;
                Vector3? scale = arguments["actor_scale"] is JsonArray ? Vector3Of(arguments, "actor_scale") : null;
                // The begin keeps an open preview as its own undo step, its move included: the values not given are where the actor is after it.
                if (!editor.ModelBegin())
                    throw new ArgumentException("A gesture or another change is under way, no actor is chosen, or not in GPose.");
                if (editor.ModelNow() is not { } now)
                {
                    editor.ModelEnd();
                    throw new ArgumentException("The actor's place can't be read.");
                }
                var set = editor.ModelChange(new ActorTransform(position ?? now.Position, rotation ?? now.Rotation, scale ?? now.Scale));
                editor.ModelEnd();
                if (!set)
                    throw new ArgumentException("The transform was refused: not finite, a scale near zero, or the actor's draw object changed.");
                return editor.LastGesture ?? "Set.";
            }
            case "reset":
            {
                // The reset ends an open preview first (kept as its own undo step); one that ended and left nothing more to reset: done all the same.
                var previewing = import.Previewing;
                if (editor.ModelReset())
                    return editor.LastGesture ?? "Reset.";
                if (previewing && !import.Previewing)
                    return "The preview ended; nothing more to reset.";
                throw new ArgumentException("Nothing to reset, or a gesture is under way.");
            }
            default:
                throw new ArgumentException($"Unknown op '{op}'.");
        }
    }

    /// <summary>The actor's model transform as the game has it now, its stored override and original.</summary>
    private JsonObject? ActorTransformNode()
    {
        if (editor.Actor is not { } actor)
            return null;
        static JsonObject Node(ActorTransform value) => new()
        {
            ["position"] = Vector(value.Position),
            ["rotationDegrees"] = Vector(BoneOffset.ToEuler(value.Rotation)),
            ["scale"] = Vector(value.Scale),
        };
        var stored = session.Transforms.Get(actor.ObjectIndex);
        return new JsonObject
        {
            ["game"] = session.Models.Read(actor) is { } now ? Node(now) : null,
            ["override"] = stored is { } pose ? Node(pose.Value) : null,
            ["original"] = stored is { } kept ? Node(kept.Original) : null,
            ["reapplied"] = session.Models.Reapplied,
            ["setPositionHook"] = session.Models.SetPositionHook.Summary,
        };
    }

    private static int Axis(JsonObject arguments)
    {
        var axis = Int(arguments, "axis") ?? throw new ArgumentException("Give the axis (0 X, 1 Y, 2 Z).");
        if ((uint)axis > 2)
            throw new ArgumentException("The axis is 0, 1 or 2.");
        return axis;
    }

    private static T Parse<T>(string text) where T : struct, Enum =>
        Enum.TryParse<T>(text, true, out var value) && Enum.IsDefined(value) && !int.TryParse(text, out _)
            ? value
            : throw new ArgumentException($"Unknown value '{text}'.");

    private static bool Bool(JsonObject arguments, string name)
        => arguments[name] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    private static float Float(JsonObject arguments, string name)
        => arguments[name] is JsonValue value && value.TryGetValue<float>(out var number) ? number : throw new ArgumentException($"Give {name}.");
}
