using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Testing;

/// <summary>
/// The look tool (P7.1, p7-map section 9): an actor's look read from its draw object and from <c>DrawData</c>, its first-touch baseline and the
/// redraw under way (get, read only); a look set by field names through the same <see cref="ActorAppearances"/> the Appearance tab will use,
/// waiting for its redraw; the Appearance tab's quick gear states (quick, P7.4); the look read once a frame (probe, read only); the exit path
/// run with the reads before and after (restore_check); and the redraw override table with its hooks (override, read only; P7.2). Every write
/// is refused for an object index below 201.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: a set and a restore_check wait frames between their framework steps.</summary>
    private JsonNode LookTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        switch (action)
        {
            case "get":
            {
                var index = LookIndex(arguments, false);
                return OnFramework(() => LookGetNode(index));
            }
            case "set":
                return LookSet(arguments);
            case "revert":
                return LookRevert(arguments);
            case "quick":
                return LookQuick(arguments);
            case "probe":
                return LookProbe(arguments);
            case "restore_check":
                return LookRestoreCheck(arguments);
            case "override":
                return OnFramework(() => (JsonNode)new JsonObject
                {
                    ["entries"] = new JsonArray([.. session.Appearances.Overrides.Snapshot.Select(entry => (JsonNode)LookOverrideNode(entry))]),
                    ["hooks"] = LookHooksNode(),
                });
            default:
                throw new ArgumentException($"Unknown action '{action}': get, set, revert, quick, probe, restore_check or override.");
        }
    }

    /// <summary>The index argument; without one the first tracked actor, unless <paramref name="required"/>. Framework thread for the default.</summary>
    private int LookIndex(JsonObject arguments, bool required)
    {
        if (Int(arguments, "index") is { } index)
            return index;
        if (required)
            throw new ArgumentException("Give index, the actor's object index (201 or more).");
        return OnFramework(() => session.Tracker.Actors.FirstOrDefault()?.ObjectIndex) ?? throw new ArgumentException("No actor is tracked.");
    }

    /// <summary>
    /// set: the look as drawn now with the fields given, set; then up to frames frames waited for its redraw. Replies with the outcome, the draw
    /// object before and after, the frames the redraw took, and the look then.
    /// </summary>
    private JsonNode LookSet(JsonObject arguments)
    {
        var index = LookIndex(arguments, true);
        var force = Bool(arguments, "redraw");
        var frames = Math.Clamp(Int(arguments, "frames") ?? 150, 1, 600);
        var (outcome, before) = OnFramework(() =>
        {
            if (ActorAppearances.OutOfRange(index) is { } refused)
                throw new ArgumentException(refused);
            var now = session.Appearances.Read(index) ?? throw new ArgumentException($"Object {index} isn't a tracked GPose actor whose look can be read.");
            var (target, asked) = LookTarget(arguments, now.Drawn);
            if (asked == LookFields.None && !force)
                throw new ArgumentException("Give customize, gear, weapons, glasses, hatHidden, visorToggled, weaponHidden, vieraEarsHidden, modelId or alpha (or redraw true).");
            var (done, why) = session.Appearances.Set(index, target, asked, force);
            return (done ?? throw new ArgumentException(why), now.DrawObject);
        });
        return LookWaited(index, outcome, before, frames);
    }

    /// <summary>revert: the Appearance tab's Revert on the actor, then up to frames frames waited for its redraw; replies as set.</summary>
    private JsonNode LookRevert(JsonObject arguments)
    {
        var index = LookIndex(arguments, true);
        var frames = Math.Clamp(Int(arguments, "frames") ?? 150, 1, 600);
        var (outcome, before) = OnFramework(() =>
        {
            var now = session.Appearances.Read(index) ?? throw new ArgumentException($"Object {index} isn't a tracked GPose actor whose look can be read.");
            var (done, why) = session.Appearances.Revert(index);
            return (done ?? throw new ArgumentException(why), now.DrawObject);
        });
        return LookWaited(index, outcome, before, frames);
    }

    /// <summary>
    /// quick: the Appearance tab's quick gear state (state: none, smallclothes, invisible or emperors; <see cref="GearStates"/>) on the actor, one
    /// set of exactly the state's parts, then up to frames frames waited for its redraw; replies as set.
    /// </summary>
    private JsonNode LookQuick(JsonObject arguments)
    {
        var index = LookIndex(arguments, true);
        var frames = Math.Clamp(Int(arguments, "frames") ?? 150, 1, 600);
        var state = (String(arguments, "state") ?? throw new ArgumentException("Give state: none, smallclothes, invisible or emperors.")) switch
        {
            "none" => GearState.NoGear,
            "smallclothes" => GearState.Smallclothes,
            "invisible" => GearState.Invisible,
            "emperors" => GearState.Emperors,
            var other => throw new ArgumentException($"state: unknown '{other}': none, smallclothes, invisible or emperors."),
        };
        var (outcome, before) = OnFramework(() =>
        {
            if (ActorAppearances.OutOfRange(index) is { } refused)
                throw new ArgumentException(refused);
            var now = session.Appearances.Read(index) ?? throw new ArgumentException($"Object {index} isn't a tracked GPose actor whose look can be read.");
            var (done, why) = session.Appearances.Set(index, GearStates.Apply(now.Drawn, state), GearStates.Mask(state));
            return (done ?? throw new ArgumentException(why), now.DrawObject);
        });
        return LookWaited(index, outcome, before, frames);
    }

    /// <summary>A set's or revert's reply: up to <paramref name="frames"/> frames waited for its redraw, then the outcome, the draw objects and the look.</summary>
    private JsonNode LookWaited(int index, LookOutcome outcome, nint before, int frames)
    {
        var waited = 0;
        while (waited < frames && OnFramework(() => session.Appearances.Redrawing(index) != null))
        {
            framework.DelayTicks(1).GetAwaiter().GetResult();
            waited++;
        }
        if (!outcome.Redrawing)
            framework.DelayTicks(2).GetAwaiter().GetResult();
        return OnFramework(() =>
        {
            var redraw = session.Appearances.Redrawing(index);
            var read = session.Appearances.Read(index);
            return (JsonNode)new JsonObject
            {
                ["message"] = $"Actor {index}: {ActorLook.Describe(outcome.Changed)} ({outcome.Path}).",
                ["outcome"] = LookOutcomeNode(outcome),
                ["drawObjectBefore"] = Hex(before),
                ["drawObjectAfter"] = read != null ? Hex(read.DrawObject) : null,
                ["redrawFrames"] = outcome.Redrawing ? waited : null,
                ["redrawFinished"] = outcome.Redrawing ? redraw == null : null,
                ["redraw"] = LookRedrawNode(redraw),
                ["look"] = read != null ? LookNode(read.Drawn) : null,
                ["dataDiffers"] = read != null ? NamesNode(read.Drawn.Diff(read.Data)) : null,
            };
        });
    }

    /// <summary>
    /// The look <paramref name="now"/> with the fields the arguments give, and those fields. customize: {name: byte} or the 26 bytes; gear:
    /// {slot: [id, variant] or [id, variant, stain0, stain1]}; weapons: {MainHand or OffHand: [id, type, variant] or [id, type, variant, stain0,
    /// stain1]}; glasses: [first, second]; hatHidden, visorToggled, weaponHidden, vieraEarsHidden: true or false; modelId; alpha.
    /// </summary>
    private static (ActorLook Target, LookFields Asked) LookTarget(JsonObject arguments, ActorLook now)
    {
        var customize = (byte[])now.Customize.Clone();
        var gear = (LookGear[])now.Gear.Clone();
        var weapons = (LookWeapon[])now.Weapons.Clone();
        var glasses = (ushort[])now.Glasses.Clone();
        var asked = LookFields.None;
        switch (arguments["customize"])
        {
            case null:
                break;
            case JsonArray bytes:
                if (bytes.Count != ActorLook.CustomizeSize)
                    throw new ArgumentException($"customize: give {ActorLook.CustomizeSize} bytes or {{name: byte}}.");
                // Only the bytes that differ from the look now count as asked for, so the sanitizer judges only what the call changes.
                for (var i = 0; i < ActorLook.CustomizeSize; i++)
                {
                    customize[i] = ByteOf(bytes[i], $"customize[{i}]");
                    if (customize[i] != now.Customize[i])
                        asked |= LookBits.CustomizeByte(i);
                }
                break;
            case JsonObject named:
                foreach (var (name, value) in named)
                {
                    var i = Array.FindIndex(ActorLook.CustomizeNames, known => string.Equals(known, name, StringComparison.OrdinalIgnoreCase));
                    if (i < 0)
                        throw new ArgumentException($"customize: unknown '{name}'; the names are {string.Join(", ", ActorLook.CustomizeNames)}.");
                    customize[i] = ByteOf(value, $"customize {name}");
                    asked |= LookBits.CustomizeByte(i);
                }
                break;
            default:
                throw new ArgumentException("customize: give {name: byte} or 26 bytes.");
        }
        if (arguments["gear"] is { } gearNode)
        {
            foreach (var (name, value) in gearNode as JsonObject ?? throw new ArgumentException("gear: give {slot: [id, variant, stain0, stain1]}."))
            {
                var slot = SlotOf(ActorLook.GearNames, name, "gear");
                var ids = Numbers(value, $"gear {name}", 2, 4);
                gear[slot] = new LookGear(Ushort(ids[0], $"gear {name} id"), ByteOf(ids[1], $"gear {name} variant"),
                    ids.Length > 2 ? ByteOf(ids[2], $"gear {name} stain0") : gear[slot].Stain0, ids.Length > 2 ? ByteOf(ids[3], $"gear {name} stain1") : gear[slot].Stain1);
                asked |= LookBits.GearSlot(slot);
            }
        }
        if (arguments["weapons"] is { } weaponNode)
        {
            foreach (var (name, value) in weaponNode as JsonObject ?? throw new ArgumentException("weapons: give {MainHand or OffHand: [id, type, variant, stain0, stain1]}."))
            {
                var slot = SlotOf(ActorLook.WeaponNames, name, "weapons");
                var ids = Numbers(value, $"weapons {name}", 3, 5);
                weapons[slot] = new LookWeapon(Ushort(ids[0], $"weapons {name} id"), Ushort(ids[1], $"weapons {name} type"), Ushort(ids[2], $"weapons {name} variant"),
                    ids.Length > 3 ? ByteOf(ids[3], $"weapons {name} stain0") : weapons[slot].Stain0, ids.Length > 3 ? ByteOf(ids[4], $"weapons {name} stain1") : weapons[slot].Stain1);
                asked |= LookBits.WeaponSlot(slot);
            }
        }
        if (arguments["glasses"] is { } glassesNode)
        {
            var ids = Numbers(glassesNode, "glasses", ActorLook.GlassesSlots, ActorLook.GlassesSlots);
            for (var slot = 0; slot < ActorLook.GlassesSlots; slot++)
            {
                glasses[slot] = Ushort(ids[slot], $"glasses[{slot}]");
                asked |= LookBits.GlassesSlot(slot);
            }
        }
        bool? Flag(string name, LookFields field)
        {
            if (arguments[name] is null)
                return null;
            asked |= field;
            return arguments[name] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : throw new ArgumentException($"{name}: true or false.");
        }
        var hat = Flag("hatHidden", LookFields.HatHidden) ?? now.HatHidden;
        var visor = Flag("visorToggled", LookFields.VisorToggled) ?? now.VisorToggled;
        var weaponHidden = Flag("weaponHidden", LookFields.WeaponHidden) ?? now.WeaponHidden;
        var earsHidden = Flag("vieraEarsHidden", LookFields.VieraEarsHidden) ?? now.VieraEarsHidden;
        var modelId = now.ModelId;
        if (arguments["modelId"] is not null)
        {
            modelId = Int(arguments, "modelId") ?? throw new ArgumentException("modelId: a whole number.");
            asked |= LookFields.ModelId;
        }
        var alpha = now.Alpha;
        if (arguments["alpha"] is not null)
        {
            alpha = arguments["alpha"] is JsonValue alphaValue && alphaValue.TryGetValue<float>(out var number) ? number : throw new ArgumentException("alpha: a number, 0 to 1.");
            asked |= LookFields.Alpha;
        }
        return (new ActorLook
        {
            Customize = customize,
            Gear = gear,
            Weapons = weapons,
            Glasses = glasses,
            HatHidden = hat,
            VisorToggled = visor,
            WeaponHidden = weaponHidden,
            VieraEarsHidden = earsHidden,
            ModelId = modelId,
            Alpha = alpha,
        }, asked);
    }

    /// <summary>probe: the actor's look, draw object and render flags read once a frame for some frames; the first and last read and the frames where something changed.</summary>
    private JsonNode LookProbe(JsonObject arguments)
    {
        var index = LookIndex(arguments, false);
        var frames = Math.Clamp(Int(arguments, "frames") ?? 10, 1, 300);
        var reads = new List<JsonObject?>();
        for (var frame = 0; frame < frames; frame++)
        {
            if (frame > 0)
                framework.DelayTicks(1).GetAwaiter().GetResult();
            reads.Add(OnFramework(() => session.Appearances.Read(index) is { } read ? LookReadNode(read) : null));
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
            ["index"] = index,
            ["frames"] = frames,
            ["framesRead"] = reads.Count(read => read != null),
            ["first"] = reads[0]?.DeepClone(),
            ["last"] = reads[^1]?.DeepClone(),
            ["changes"] = changes,
        };
    }

    /// <summary>
    /// restore_check: each changed actor read, the exit path run (exit unload, the default: Penumbra's redraw when it is there; unload_no_penumbra: disable and
    /// enable back to back; gpose: GPose's end, which forgets everything with no game call), frames frames waited, each read again and compared with its first-touch reads on
    /// the parts that were to go back. Our spawns are put back too here (GPose's end and an unload leave theirs to the delete).
    /// </summary>
    private JsonNode LookRestoreCheck(JsonObject arguments)
    {
        var exit = (String(arguments, "exit") ?? "unload") switch
        {
            "gpose" => LookExit.GPoseEnded,
            "unload" => LookExit.Unload,
            "unload_no_penumbra" => LookExit.UnloadWithoutPenumbra,
            var other => throw new ArgumentException($"exit: unknown '{other}': gpose, unload or unload_no_penumbra."),
        };
        var frames = Math.Clamp(Int(arguments, "frames") ?? 30, 0, 300);
        var (baselines, before, results) = OnFramework(() =>
        {
            var taken = session.Appearances.Baseline.Entries.OrderBy(entry => entry.Actor.ObjectIndex).ToList();
            var reads = taken.ToDictionary(entry => entry.Actor.ObjectIndex, entry => session.Appearances.Read(entry.Actor.ObjectIndex));
            return (taken, reads, session.Appearances.Exit(exit));
        });
        if (frames > 0)
            framework.DelayTicks(frames).GetAwaiter().GetResult();
        return OnFramework(() =>
        {
            var actors = new JsonArray();
            foreach (var baseline in baselines)
            {
                var index = baseline.Actor.ObjectIndex;
                var after = session.Appearances.Read(index);
                var result = results.FirstOrDefault(entry => entry.Actor == baseline.Actor);
                var dataAimed = baseline.DataWritten & LookPlanner.Split;
                actors.Add(new JsonObject
                {
                    ["index"] = index,
                    ["address"] = Hex(baseline.Actor.Address),
                    ["path"] = result?.Path,
                    ["drawnWritten"] = result != null ? NamesNode(result.Drawn) : null,
                    ["dataWritten"] = result != null ? NamesNode(result.Data) : null,
                    ["touched"] = NamesNode(baseline.Touched),
                    ["dataChanged"] = NamesNode(baseline.DataWritten),
                    ["drawObjectBefore"] = before[index] is { } was ? Hex(was.DrawObject) : null,
                    ["drawObjectAfter"] = after != null ? Hex(after.DrawObject) : null,
                    // The parts that were to go back and don't read as first touched.
                    ["drawnMismatch"] = after != null ? NamesNode(after.Drawn.Diff(baseline.First.Drawn) & baseline.Touched) : null,
                    ["dataMismatch"] = after != null ? NamesNode(after.Data.Diff(baseline.First.Data) & dataAimed) : null,
                    ["firstDrawn"] = LookNode(baseline.First.Drawn),
                    ["firstData"] = LookNode(baseline.First.Data),
                    ["before"] = before[index] is { } read ? LookNode(read.Drawn) : null,
                    ["after"] = after != null ? LookNode(after.Drawn) : null,
                    ["afterData"] = after != null ? LookNode(after.Data) : null,
                });
            }
            return (JsonNode)new JsonObject
            {
                ["message"] = $"Ran the looks' exit path ({exit}) on {baselines.Count} {(baselines.Count == 1 ? "actor" : "actors")}, then waited {frames} frames.",
                ["exit"] = exit.ToString(),
                ["actors"] = actors,
                ["baselinesLeft"] = session.Appearances.Baseline.Count,
                ["redrawsLeft"] = session.Appearances.Redraws.Count,
            };
        });
    }

    /// <summary>get: the actor's reads, its baseline, the redraw under way and the last set on it. Framework thread.</summary>
    private JsonObject LookGetNode(int index)
    {
        var appearances = session.Appearances;
        var read = appearances.Read(index);
        var baseline = appearances.Baseline.Find(index);
        var refused = appearances.Resolve(index).Problem;
        var node = new JsonObject
        {
            ["index"] = index,
            ["gposing"] = session.GPose.IsGPosing,
            ["tracked"] = session.Tracker.Find(index) != null,
            ["writable"] = refused == null,
            ["refused"] = refused,
            ["read"] = read != null ? LookReadNode(read) : null,
            ["data"] = read != null ? LookNode(read.Data) : null,
            ["baseline"] = baseline == null ? null : new JsonObject
            {
                ["address"] = Hex(baseline.Actor.Address),
                ["touched"] = NamesNode(baseline.Touched),
                ["dataChanged"] = NamesNode(baseline.DataWritten),
                ["firstDrawn"] = LookNode(baseline.First.Drawn),
                ["firstData"] = LookNode(baseline.First.Data),
            },
            ["redraw"] = LookRedrawNode(appearances.Redrawing(index)),
            ["last"] = appearances.Last is { } last && last.Actor.ObjectIndex == index ? LookOutcomeNode(last) : null,
            ["redrawsDone"] = appearances.RedrawsDone,
            ["redrawsTimedOut"] = appearances.RedrawsTimedOut,
            ["override"] = appearances.Overrides.Find(index) is { } entry ? LookOverrideNode(entry) : null,
            ["overrideHooks"] = LookHooksNode(),
        };
        return node;
    }

    /// <summary>One override entry: the actor, the parts it holds, those the create hook replays, and their values.</summary>
    private static JsonObject LookOverrideNode(LookOverride entry)
    {
        var values = entry.Values;
        var customize = new JsonObject();
        for (var i = 0; i < ActorLook.CustomizeSize; i++)
            if ((entry.Fields & LookBits.CustomizeByte(i)) != 0)
                customize[ActorLook.CustomizeNames[i]] = values.Customize[i];
        var gear = new JsonObject();
        for (var slot = 0; slot < ActorLook.GearSlots; slot++)
            if ((entry.Fields & LookBits.GearSlot(slot)) != 0)
                gear[ActorLook.GearNames[slot]] = new JsonArray(values.Gear[slot].Id, values.Gear[slot].Variant, values.Gear[slot].Stain0, values.Gear[slot].Stain1);
        var weapons = new JsonObject();
        for (var slot = 0; slot < ActorLook.WeaponSlots; slot++)
        {
            if ((entry.Fields & LookBits.WeaponSlot(slot)) == 0)
                continue;
            var weapon = values.Weapons[slot];
            weapons[ActorLook.WeaponNames[slot]] = new JsonArray(weapon.Id, weapon.Type, weapon.Variant, weapon.Stain0, weapon.Stain1);
        }
        return new JsonObject
        {
            ["index"] = entry.Actor.ObjectIndex,
            ["address"] = Hex(entry.Actor.Address),
            ["fields"] = NamesNode(entry.Fields),
            ["replayed"] = NamesNode(entry.Replayed),
            ["customize"] = customize,
            ["gear"] = gear,
            ["weapons"] = weapons,
            ["modelId"] = (entry.Fields & LookFields.ModelId) != 0 ? values.ModelId : null,
        };
    }

    /// <summary>The override hooks' states and calls, and what their detours did.</summary>
    private JsonObject LookHooksNode()
    {
        var hooks = session.AppearanceHooks;
        var counts = hooks.Counts;
        JsonObject Status(HookStatus hook) => new()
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
            ["errors"] = hook.ErrorCount,
        };
        return new JsonObject
        {
            ["on"] = hooks.On,
            ["problem"] = hooks.Problem,
            ["create"] = Status(hooks.CreateHook),
            ["enableDraw"] = Status(hooks.EnableDrawHook),
            ["enableDrawsMatched"] = counts.Matched,
            ["replays"] = counts.Replays,
            ["replaysChangingTheGame"] = counts.Changing,
            ["furtherCreates"] = counts.ExtraCreates,
            ["missingArguments"] = counts.MissingArguments,
            ["offThread"] = counts.OffThread,
            ["last"] = counts.Last is { } last ? new JsonObject
            {
                ["index"] = last.ObjectIndex,
                ["written"] = NamesNode(last.Written),
                ["differed"] = NamesNode(last.Differed),
                ["headYielded"] = last.HeadYielded,
            } : null,
        };
    }

    /// <summary>One read: the draw object, render flags, whether a human, the drawn look and the parts <c>DrawData</c> holds otherwise.</summary>
    private static JsonObject LookReadNode(LookRead read) => new()
    {
        ["drawObject"] = Hex(read.DrawObject),
        ["renderFlags"] = $"0x{read.RenderFlags:X}",
        ["human"] = read.Human,
        ["look"] = LookNode(read.Drawn),
        ["dataDiffers"] = NamesNode(read.Drawn.Diff(read.Data)),
    };

    private static JsonObject LookNode(ActorLook look)
    {
        var customize = new JsonObject();
        for (var i = 0; i < ActorLook.CustomizeSize; i++)
            customize[ActorLook.CustomizeNames[i]] = look.Customize[i];
        var gear = new JsonObject();
        for (var slot = 0; slot < ActorLook.GearSlots; slot++)
            gear[ActorLook.GearNames[slot]] = new JsonArray(look.Gear[slot].Id, look.Gear[slot].Variant, look.Gear[slot].Stain0, look.Gear[slot].Stain1);
        var weapons = new JsonObject();
        for (var slot = 0; slot < ActorLook.WeaponSlots; slot++)
        {
            var weapon = look.Weapons[slot];
            weapons[ActorLook.WeaponNames[slot]] = new JsonArray(weapon.Id, weapon.Type, weapon.Variant, weapon.Stain0, weapon.Stain1);
        }
        return new JsonObject
        {
            ["customize"] = customize,
            ["gear"] = gear,
            ["weapons"] = weapons,
            ["glasses"] = new JsonArray([.. look.Glasses.Select(id => (JsonNode)id)]),
            ["hatHidden"] = look.HatHidden,
            ["visorToggled"] = look.VisorToggled,
            ["weaponHidden"] = look.WeaponHidden,
            ["vieraEarsHidden"] = look.VieraEarsHidden,
            ["modelId"] = look.ModelId,
            ["alpha"] = float.IsFinite(look.Alpha) ? Round(look.Alpha) : look.Alpha.ToString(),
        };
    }

    private static JsonObject LookOutcomeNode(LookOutcome outcome) => new()
    {
        ["index"] = outcome.Actor.ObjectIndex,
        ["changed"] = NamesNode(outcome.Changed),
        ["fitted"] = NamesNode(outcome.Fitted),
        ["redrawCause"] = NamesNode(outcome.RedrawCause),
        ["path"] = outcome.Path,
        ["updateDrawData"] = outcome.UpdateDrawData,
        ["gear"] = new JsonArray([.. outcome.Gear.Select(answer => (JsonNode)new JsonObject
        {
            ["slot"] = ActorLook.GearNames[answer.Slot],
            ["setEquipmentSlotModel"] = answer.Answer,
        })]),
        ["redrawing"] = outcome.Redrawing,
    };

    private static JsonObject? LookRedrawNode(LookRedraw? redraw) => redraw == null ? null : new JsonObject
    {
        ["enabled"] = redraw.Enabled,
        ["frames"] = redraw.Frames,
        ["totalFrames"] = redraw.TotalFrames,
        ["timedOut"] = redraw.TimedOut,
    };

    private static JsonArray NamesNode(LookFields fields) => new([.. ActorLook.Names(fields).Select(name => (JsonNode)name)]);

    private static int SlotOf(string[] names, string name, string what)
    {
        var slot = Array.FindIndex(names, known => string.Equals(known, name, StringComparison.OrdinalIgnoreCase));
        return slot >= 0 ? slot : throw new ArgumentException($"{what}: unknown slot '{name}'; the slots are {string.Join(", ", names)}.");
    }

    private static JsonNode?[] Numbers(JsonNode? node, string what, int least, int most) =>
        node is JsonArray array && (array.Count == least || array.Count == most) ? [.. array]
            : throw new ArgumentException($"{what}: give {least}{(most != least ? $" or {most}" : string.Empty)} numbers.");

    private static byte ByteOf(JsonNode? node, string what) =>
        node is JsonValue value && value.TryGetValue<int>(out var number) && number is >= 0 and <= byte.MaxValue ? (byte)number
            : throw new ArgumentException($"{what}: a whole number, 0 to 255.");

    private static ushort Ushort(JsonNode? node, string what) =>
        node is JsonValue value && value.TryGetValue<int>(out var number) && number is >= 0 and <= ushort.MaxValue ? (ushort)number
            : throw new ArgumentException($"{what}: a whole number, 0 to 65535.");
}
