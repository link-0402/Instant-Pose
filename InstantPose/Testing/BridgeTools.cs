using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Camera;

namespace InstantPose.Testing;

/// <summary>
/// Test tools for XIV Bridge, a separate dev plugin that lets Claude Code look inside the running game.
/// Registered over Dalamud IPC only when Instant Pose runs as a dev plugin; without the bridge nothing happens. The
/// bridge calls <c>InstantPose.XivBridge.Invoke</c> on a worker thread, and every tool hops to the framework thread,
/// where the posing core lives. The edit tool changes only Instant Pose's own edit store and its physics freeze. Follows Instant Edit's <c>Services/Testing/BridgeTools.cs</c>.
/// </summary>
internal sealed class BridgeTools : IDisposable
{
    private const string Owner = "InstantPose";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private readonly IDalamudPluginInterface pi;
    private readonly IFramework framework;
    private readonly IPluginLog log;
    private readonly PoseSession session;
    private readonly ICallGateProvider<string, string, string> invoke;
    private readonly ICallGateSubscriber<object> ready;
    private readonly Dictionary<string, Func<JsonObject, JsonNode?>> tools;

    public BridgeTools(IDalamudPluginInterface pi, IFramework framework, IPluginLog log, PoseSession session)
    {
        this.pi = pi;
        this.framework = framework;
        this.log = log;
        this.session = session;
        tools = new Dictionary<string, Func<JsonObject, JsonNode?>>(StringComparer.Ordinal)
        {
            ["instantpose_state"] = arguments => framework.RunOnFrameworkThread(State).GetAwaiter().GetResult(),
            ["instantpose_skeleton"] = arguments => framework.RunOnFrameworkThread(() => Skeleton(arguments)).GetAwaiter().GetResult(),
            ["instantpose_edit"] = arguments => framework.RunOnFrameworkThread(() => Edit(arguments)).GetAwaiter().GetResult(),
        };

        invoke = pi.GetIpcProvider<string, string, string>($"{Owner}.XivBridge.Invoke");
        invoke.RegisterFunc(Invoke);
        ready = pi.GetIpcSubscriber<object>("XivBridge.Ready");
        ready.Subscribe(Register);
        Register();
    }

    private const string Tools = """
        [
          { "name": "instantpose_state",
            "description": "Everything Instant Pose's debug view shows: GPose state and its last change, the tracked index range and the indices seen, every hook (source, state, offset, calls per frame, thread, last call, errors), the tracked actors with their skeleton slots, partials (bones, resource id, file, pose present), type flags and root bone, and the camera check.",
            "inputSchema": { "type": "object", "properties": {} } },
          { "name": "instantpose_skeleton",
            "description": "The bones of one tracked actor's skeleton partial, read live from the current pose: index, name, parent, and model-space position, rotation and scale.",
            "inputSchema": { "type": "object", "properties": {
              "index": { "type": "integer", "description": "The actor's object index. Default: the first tracked actor." },
              "slot": { "type": "string", "enum": ["Body", "MainHand", "OffHand", "Prop", "Ornament"], "description": "The skeleton slot. Default Body." },
              "partial": { "type": "integer", "description": "The partial skeleton's index. Default 0 (the body partial)." } } } },
          { "name": "instantpose_edit",
            "description": "Changes and measures bone edits. set stores a model-space offset for one bone (replacing its old one; all zero removes it), clear drops one bone's edit, clear_all drops every edit, freeze and unfreeze toggle the physics freeze, probe picks a bone to measure just before and just after the writer each frame (probe_off stops), report changes nothing. Every action returns the edits, the freeze state, the writer counters and the probe's last samples with the delta applied in each frame.",
            "inputSchema": { "type": "object", "properties": {
              "action": { "type": "string", "enum": ["set", "clear", "clear_all", "freeze", "unfreeze", "probe", "probe_off", "report"], "description": "Default report." },
              "index": { "type": "integer", "description": "The actor's object index. Default: the first tracked actor." },
              "slot": { "type": "string", "enum": ["Body", "MainHand", "OffHand", "Prop", "Ornament"], "description": "Default Body." },
              "partial": { "type": "integer", "description": "The partial skeleton's index. Default 0." },
              "bone": { "type": "string", "description": "The bone's name, such as j_kubi. Needed by set, clear and probe." },
              "position": { "type": "array", "items": { "type": "number" }, "description": "Position delta [x, y, z] in model space. Default zero." },
              "rotation": { "type": "array", "items": { "type": "number" }, "description": "Rotation delta in degrees [x pitch, y yaw, z roll], applied on the right of the bone's rotation. Default zero." },
              "scale": { "type": "array", "items": { "type": "number" }, "description": "Scale delta [x, y, z], added. Default zero." },
              "samples": { "type": "integer", "description": "Probe samples to return, newest last. Default 60." } } } }
        ]
        """;

    private void Register()
    {
        try
        {
            pi.GetIpcSubscriber<string, string, object>("XivBridge.RegisterTools").InvokeAction(Owner, Tools);
            log.Debug("Registered the XIV Bridge test tools.");
        }
        catch (IpcNotReadyError)
        {
            // The bridge isn't loaded; XivBridge.Ready calls Register when it is.
        }
        catch (Exception error)
        {
            log.Warning(error, "Could not register the XIV Bridge test tools.");
        }
    }

    private string Invoke(string tool, string argumentsJson)
    {
        if (!tools.TryGetValue(tool, out var run))
            throw new ArgumentException($"Instant Pose has no test tool '{tool}'.");
        var arguments = (string.IsNullOrWhiteSpace(argumentsJson) ? null : JsonNode.Parse(argumentsJson)) as JsonObject ?? new JsonObject();
        return run(arguments)?.ToJsonString(JsonOptions) ?? "null";
    }

    // ---- Tools (framework thread) ----

    private JsonNode State()
    {
        var camera = GameCamera.Read();
        var viewport = ImGui.GetMainViewport();
        var cameraNode = new JsonObject { ["found"] = camera != null };
        if (camera is { } matrices)
        {
            cameraNode["position"] = GameCamera.Position(matrices.View) is { } eye ? Vector(eye) : null;
            cameraNode["viewport"] = new JsonObject { ["x"] = viewport.Pos.X, ["y"] = viewport.Pos.Y, ["width"] = viewport.Size.X, ["height"] = viewport.Size.Y };
        }

        var actors = new JsonArray();
        foreach (var actor in session.Tracker.Actors)
        {
            var root = new JsonObject { ["valid"] = actor.RootValid };
            if (actor.RootValid)
            {
                root["model"] = Vector(actor.RootModel);
                root["world"] = Vector(RootCheck.World(actor));
                root["skeletonPosition"] = Vector(actor.Position);
                root["skeletonRotation"] = Quaternion(actor.Rotation);
                root["skeletonScale"] = Vector(actor.Scale);
                if (camera is { } m)
                {
                    var onScreen = RootCheck.Screen(actor, m.View, m.Projection, viewport.Pos, viewport.Size, out var screen);
                    root["inFrontOfCamera"] = onScreen;
                    root["screen"] = onScreen ? new JsonArray(screen.X, screen.Y) : null;
                }
            }
            actors.Add(new JsonObject
            {
                ["index"] = actor.ObjectIndex,
                ["name"] = actor.Name,
                ["kind"] = actor.Kind,
                ["address"] = actor.AddressText,
                ["source"] = actor.Source,
                ["flags"] = actor.Flags.ToString(),
                ["flagsText"] = SkeletonMarkers.Describe(actor.Flags),
                ["root"] = root,
                ["slots"] = new JsonArray(actor.Slots.Where(slot => slot.DrawObject != 0).Select(slot => (JsonNode)new JsonObject
                {
                    ["slot"] = slot.SlotText,
                    ["drawObject"] = slot.DrawObjectText,
                    ["renderSkeleton"] = $"0x{slot.RenderSkeleton:X}",
                    ["modelType"] = slot.ModelType,
                    ["rebuilds"] = slot.Rebuilds,
                    ["boneCount"] = slot.Model.BoneCount,
                    ["partials"] = new JsonArray(slot.Model.Partials.Where(partial => partial != null).Select(partial => (JsonNode)new JsonObject
                    {
                        ["index"] = partial!.Index,
                        ["bones"] = partial.Bones.Length,
                        ["resourceId"] = partial.IdText,
                        ["havokSkeleton"] = $"0x{partial.Identity.HavokSkeleton:X}",
                        ["file"] = partial.FileName,
                        ["posePresent"] = partial.PosePresent,
                        ["roots"] = new JsonArray(partial.RootBones.Select(bone => (JsonNode)new JsonObject
                        {
                            ["name"] = bone.Name,
                            ["linkedTo"] = bone.Parent is { } parent ? $"{parent.PartialIndex}:{parent.Name}" : null,
                        }).ToArray()),
                    }).ToArray()),
                }).ToArray()),
            });
        }

        return new JsonObject
        {
            ["dev"] = pi.IsDev,
            ["frame"] = session.Frame,
            ["frameworkThreadId"] = HookStatus.FrameworkThreadId,
            ["gpose"] = new JsonObject
            {
                ["active"] = session.GPose.IsGPosing,
                ["lastChange"] = session.GPose.LastChange,
                ["range"] = new JsonObject { ["first"] = GPoseIndices.First, ["last"] = GPoseIndices.Last },
                ["indicesSeen"] = session.Tracker.SeenIndicesText,
            },
            ["hooks"] = new JsonArray(session.Hooks.Select(hook => (JsonNode)new JsonObject
            {
                ["name"] = hook.Name,
                ["source"] = hook.Source,
                ["state"] = hook.State.ToString(),
                ["reason"] = hook.Reason,
                ["offset"] = hook.Offset == 0 ? null : $"0x{hook.Offset:X}",
                ["totalCalls"] = hook.TotalCalls,
                ["callsLastFrame"] = hook.CallsLastFrame,
                ["maxCallsPerFrame"] = hook.MaxCallsPerFrame,
                ["lastThreadId"] = hook.LastThreadId,
                ["lastCallOnFrameworkThread"] = hook.LastCallOnFrameworkThread,
                ["offThreadCalls"] = hook.OffThreadCalls,
                ["secondsSinceLastCall"] = hook.SecondsSinceLastCall,
                ["errors"] = hook.ErrorCount,
            }).ToArray()),
            ["actors"] = actors,
            ["camera"] = cameraNode,
            ["edits"] = EditsNode(),
            ["physicsFreeze"] = PhysicsNode(),
            ["writer"] = WriterNode(),
        };
    }

    private JsonNode Edit(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "report";
        string? message = null;
        switch (action)
        {
            case "set":
            {
                var key = Key(arguments);
                var offset = BoneOffset.FromParts(Vector3Of(arguments, "position"), Vector3Of(arguments, "rotation"), Vector3Of(arguments, "scale"));
                if (!session.Edits.Set(key, offset))
                    throw new ArgumentException("The offset has a value that isn't a finite number.");
                message = BoneFound(key) ? $"Set {key.Bone}." : $"Set {key.Bone}, but the partial has no bone of that name now; it applies when one appears.";
                break;
            }
            case "clear":
                message = session.Edits.Clear(Key(arguments)) ? "Cleared." : "That bone had no edit.";
                break;
            case "clear_all":
                message = $"Cleared {session.Edits.ClearAll()} edits.";
                break;
            case "freeze":
                message = session.Physics.Enable(session.GPose.IsGPosing);
                break;
            case "unfreeze":
                message = session.Physics.Disable("turned off by a Bridge tool");
                break;
            case "probe":
            {
                var key = Key(arguments);
                session.Writer.SetProbe(key);
                message = BoneFound(key) ? $"Probing {key.Bone}." : $"Probing {key.Bone}, which the partial doesn't have now.";
                break;
            }
            case "probe_off":
                session.Writer.SetProbe(null);
                message = "Probe off.";
                break;
            case "report":
                break;
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
        return new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["frame"] = session.Frame,
            ["edits"] = EditsNode(),
            ["physicsFreeze"] = PhysicsNode(),
            ["writer"] = WriterNode(),
            ["probe"] = ProbeNode(Math.Clamp(Int(arguments, "samples") ?? PoseWriter.ProbeSamples, 0, PoseWriter.ProbeSamples)),
        };
    }

    /// <summary>The bone an edit or probe names: index (default the first tracked actor), slot (Body), partial (0), bone.</summary>
    private BoneKey Key(JsonObject arguments)
    {
        var bone = String(arguments, "bone") ?? throw new ArgumentException("Name the bone.");
        var index = Int(arguments, "index") ?? session.Tracker.Actors.FirstOrDefault()?.ObjectIndex
            ?? throw new ArgumentException("No actor is tracked; give an index.");
        var slotName = String(arguments, "slot") ?? nameof(SkeletonSlot.Body);
        if (!Enum.TryParse<SkeletonSlot>(slotName, true, out var slot) || !Enum.IsDefined(slot) || int.TryParse(slotName, out _))
            throw new ArgumentException($"Unknown slot '{slotName}'.");
        // An edit for an actor that isn't tracked would never be cleared and would land on the next actor at that index.
        if (session.Tracker.Find(index) == null)
            throw new ArgumentException($"No tracked actor at index {index}.");
        var key = new BoneKey(index, slot, Int(arguments, "partial") ?? 0, bone);
        if (!EditStore.IsUsable(key))
            throw new ArgumentException("The partial index can't be negative.");
        return key;
    }

    private bool BoneFound(BoneKey key) =>
        session.Tracker.Find(key.ObjectIndex)?.Slots[(int)key.Slot].Model.Partial(key.Partial)?.IndexOf(key.Bone) >= 0;

    private JsonArray EditsNode() => new(session.Edits.Snapshot.Select(edit => (JsonNode)new JsonObject
    {
        ["index"] = edit.Key.ObjectIndex,
        ["slot"] = edit.Key.Slot.ToString(),
        ["partial"] = edit.Key.Partial,
        ["bone"] = edit.Key.Bone,
        ["position"] = Vector(edit.Offset.Position),
        ["rotationDegrees"] = Vector(BoneOffset.ToEuler(edit.Offset.Rotation)),
        ["rotation"] = Quaternion(edit.Offset.Rotation),
        ["scale"] = Vector(edit.Offset.Scale),
        ["boneFound"] = BoneFound(edit.Key),
    }).ToArray());

    private JsonObject PhysicsNode() => new()
    {
        ["state"] = session.Physics.State.ToString(),
        ["detail"] = session.Physics.Detail,
        ["offset"] = session.Physics.Offset == 0 ? null : $"0x{session.Physics.Offset:X}",
    };

    private JsonObject WriterNode()
    {
        var writer = session.Writer;
        return new JsonObject
        {
            ["frames"] = writer.Frames,
            ["actorsWritten"] = writer.ActorsWritten,
            ["bonesWritten"] = writer.BonesWritten,
            ["skippedPartials"] = writer.SkippedPartials,
            ["skippedActors"] = writer.SkippedActors,
            ["missingBones"] = writer.MissingBones,
            ["absentSlotEdits"] = writer.AbsentSlotEdits,
            ["offThreadSkips"] = writer.OffThreadSkips,
            ["lastFrameActors"] = writer.LastFrameActors,
            ["lastFrameBones"] = writer.LastFrameBones,
            ["errors"] = session.Skeletons.UpdateBonePhysics.ErrorCount,
            ["lastError"] = session.Skeletons.UpdateBonePhysics.Reason,
        };
    }

    private JsonObject? ProbeNode(int samples)
    {
        if (session.Writer.Probe is not { } probe)
            return null;
        return new JsonObject
        {
            ["index"] = probe.ObjectIndex,
            ["slot"] = probe.Slot.ToString(),
            ["partial"] = probe.Partial,
            ["bone"] = probe.Bone,
            ["sampleCount"] = session.Writer.ProbeRing.Count,
            ["samples"] = new JsonArray(session.Writer.ProbeRing.Latest(samples).Select(sample => (JsonNode)new JsonObject
            {
                ["frame"] = sample.Frame,
                ["before"] = new JsonObject
                {
                    ["position"] = Vector(sample.BeforePosition),
                    ["rotation"] = Quaternion(sample.BeforeRotation),
                    ["scale"] = Vector(sample.BeforeScale),
                },
                ["after"] = new JsonObject
                {
                    ["position"] = Vector(sample.AfterPosition),
                    ["rotation"] = Quaternion(sample.AfterRotation),
                    ["scale"] = Vector(sample.AfterScale),
                },
                // after = before * turn, so the turn applied is before^-1 * after.
                ["applied"] = new JsonObject
                {
                    ["position"] = Vector(sample.AfterPosition - sample.BeforePosition),
                    ["rotationDegrees"] = Vector(BoneOffset.ToEuler(System.Numerics.Quaternion.Conjugate(sample.BeforeRotation) * sample.AfterRotation)),
                    ["scale"] = Vector(sample.AfterScale - sample.BeforeScale),
                },
            }).ToArray()),
        };
    }

    private unsafe JsonNode Skeleton(JsonObject arguments)
    {
        var index = Int(arguments, "index");
        var actor = index is { } wanted ? session.Tracker.Find(wanted) : session.Tracker.Actors.FirstOrDefault();
        if (actor == null)
            throw new ArgumentException(index is null ? "No actor is tracked." : $"No tracked actor at index {index}.");
        var slotName = String(arguments, "slot") ?? nameof(SkeletonSlot.Body);
        if (!Enum.TryParse<SkeletonSlot>(slotName, true, out var slot) || !Enum.IsDefined(slot))
            throw new ArgumentException($"Unknown slot '{slotName}'.");
        var partialIndex = Int(arguments, "partial") ?? 0;

        var character = session.Tracker.Validate(actor);
        if (character == null)
            throw new ArgumentException($"Actor {actor.ObjectIndex} no longer sits at its index.");
        var chara = ActorPose.ResolveSlot(character, slot);
        var skeleton = chara != null ? chara->Skeleton : null;
        var partialCount = SkeletonReader.PartialCount(skeleton);
        if ((uint)partialIndex >= (uint)partialCount)
            throw new ArgumentException($"The {slot} slot has {partialCount} partials; there is no partial {partialIndex}.");

        var partial = &skeleton->PartialSkeletons[partialIndex];
        var handle = partial->SkeletonResourceHandle;
        var pose = partial->GetHavokPose(0);
        var havok = SkeletonReader.Readable(pose);
        var model = SkeletonReader.ModelSpace(pose, out var modelCount);
        var known = actor.Slots[(int)slot].Model.Partial(partialIndex);
        var bones = new JsonArray();
        if (havok != null)
        {
            for (var i = 0; i < havok->Bones.Length; i++)
            {
                var bone = new JsonObject
                {
                    ["index"] = i,
                    ["name"] = havok->Bones[i].Name.String ?? string.Empty,
                    ["parent"] = (int)havok->ParentIndices[i],
                };
                if (model != null && i < modelCount)
                {
                    bone["position"] = Vector(SkeletonReader.Position(model[i]));
                    bone["rotation"] = Quaternion(SkeletonReader.Rotation(model[i]));
                    bone["scale"] = Vector(SkeletonReader.Scale(model[i]));
                }
                bones.Add(bone);
            }
        }
        return new JsonObject
        {
            ["index"] = actor.ObjectIndex,
            ["slot"] = slot.ToString(),
            ["partial"] = partialIndex,
            ["partialCount"] = partialCount,
            ["resourceId"] = handle != null ? $"0x{handle->Id:X8}" : null,
            ["file"] = SkeletonReader.FileName(handle),
            ["posePresent"] = havok != null,
            ["modelSpaceRead"] = model != null,
            ["trackedResourceId"] = known?.IdText,
            ["trackedBoneCount"] = known?.Bones.Length,
            ["bones"] = bones,
        };
    }

    // ---- Values and arguments ----

    private static JsonArray Vector(Vector3 value) => new(Round(value.X), Round(value.Y), Round(value.Z));

    private static JsonArray Quaternion(System.Numerics.Quaternion value) => new(Round(value.X), Round(value.Y), Round(value.Z), Round(value.W));

    private static double Round(float value) => Math.Round(value, 5);

    private static string? String(JsonObject arguments, string name)
        => arguments[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    /// <summary>An [x, y, z] argument; zero when it is missing.</summary>
    private static Vector3 Vector3Of(JsonObject arguments, string name)
    {
        if (arguments[name] is not JsonArray array)
            return Vector3.Zero;
        if (array.Count != 3)
            throw new ArgumentException($"{name} needs three numbers.");
        return new Vector3(array[0]!.GetValue<float>(), array[1]!.GetValue<float>(), array[2]!.GetValue<float>());
    }

    private static int? Int(JsonObject arguments, string name)
        => arguments[name] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    public void Dispose()
    {
        try { pi.GetIpcSubscriber<string, object>("XivBridge.UnregisterTools").InvokeAction(Owner); }
        catch (IpcNotReadyError) { }
        catch (Exception error) { log.Warning(error, "Could not unregister the XIV Bridge test tools."); }
        ready.Unsubscribe(Register);
        invoke.UnregisterFunc();
    }
}
