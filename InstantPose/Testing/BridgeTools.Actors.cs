using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The actors tool: the tracked GPose actors with which of them Instant Pose spawned, a clone of one spawned (waiting for it to be drawn),
/// and our spawns deleted, one or all. Another tool's actor is never deleted. The actor list's row actions through the same
/// <see cref="ActorRoster"/> the Scene window's Actors group uses: pick the actor to pose, rename, hide and show, Move to you, Move to camera; the GPose
/// target sync's two settings and the hide-player-names setting, and what the GPose target window's name hook shows; the partner presets: listed, made, changed and deleted only in the store's unsaved copy (dropped by
/// release_settings), and spawned; a minion, mount or ornament set on a spawn with a companion slot, waiting for it to be drawn; and the
/// actors from the world listed and one copied into GPose, waiting for it to settle as a clone.
/// </summary>
internal sealed partial class BridgeTools
{
    // How long a spawn is waited for to settle, and a companion set up on it to draw.
    private static readonly TimeSpan SpawnWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CompanionWait = TimeSpan.FromSeconds(10);

    // How many minions, mounts and ornaments of each kind list's lists returns.
    private const int CompanionListSize = 10;

    /// <summary>Runs on the bridge's worker thread: a spawn waits for frames.</summary>
    private JsonNode ActorsTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "list";
        switch (action)
        {
            case "list":
            {
                var lists = Bool(arguments, "lists");
                var search = String(arguments, "search");
                return OnFramework(() =>
                {
                    var node = ActorList();
                    if (lists)
                        node["companionLists"] = CompanionListsNode(search);
                    return node;
                });
            }
            case "companion":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the index of the spawn.");
                var kind = String(arguments, "kind")?.ToLowerInvariant() switch
                {
                    null or "none" => CompanionKind.None,
                    "companion" or "minion" => CompanionKind.Companion,
                    "mount" => CompanionKind.Mount,
                    "ornament" => CompanionKind.Ornament,
                    var other => throw new ArgumentException($"Unknown kind '{other}': companion, mount, ornament or none."),
                };
                var id = Int(arguments, "id") ?? (String(arguments, "id") is { } text ? int.TryParse(text, out var parsed) ? parsed
                    : throw new ArgumentException($"Id '{text}' isn't a number.") : 0);
                if (id is < 0 or > short.MaxValue)
                    throw new ArgumentException($"Id {id} is out of range.");
                var wait = arguments["wait"] is not JsonValue waitValue || !waitValue.TryGetValue<bool>(out var waitFlag) || waitFlag;
                var made = OnFramework(() => roster.SetCompanion(index, kind, (ushort)id) is { } why
                    ? throw new ArgumentException(why)
                    : session.Spawns.Views.First(view => view.Actor.ObjectIndex == index));
                return CompanionSettled(made, wait);
            }
            case "spawn":
            {
                var source = Int(arguments, "source") ?? GPoseIndices.First;
                var reserve = Bool(arguments, "reserve_companion");
                var copyPosition = Bool(arguments, "copy_position");
                var copyLook = arguments["copy_look"] is not JsonValue lookValue || !lookValue.TryGetValue<bool>(out var lookFlag) || lookFlag;
                var wait = arguments["wait"] is not JsonValue waitValue || !waitValue.TryGetValue<bool>(out var waitFlag) || waitFlag;
                var (spawned, problem) = OnFramework(() => session.Spawns.Clone(source, reserve, copyPosition, copyLook));
                return Settled(spawned ?? throw new ArgumentException(problem), wait);
            }
            case "world":
            {
                var search = String(arguments, "search");
                return OnFramework(() => WorldNode(search));
            }
            case "add_world":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the object index of the actor from the world.");
                var address = AddressArgument(arguments, "address");
                var copyLook = arguments["copy_look"] is JsonValue lookValue && lookValue.TryGetValue<bool>(out var lookFlag) ? lookFlag : (bool?)null;
                var wait = arguments["wait"] is not JsonValue waitValue || !waitValue.TryGetValue<bool>(out var waitFlag) || waitFlag;
                // The object table is read in the same framework call as the spawn, so the address can't change in between.
                var (spawned, problem) = OnFramework(() => roster.AddFromWorld(index, address, copyLook));
                return Settled(spawned ?? throw new ArgumentException(problem), wait);
            }
            case "presets":
            {
                var lists = Bool(arguments, "lists");
                return OnFramework(() => PresetsNode(lists));
            }
            case "preset_save":
                return OnFramework(() =>
                {
                    var old = String(arguments, "id") is { } id ? FindPreset(id) : null;
                    var preset = new PartnerPreset(old?.Id ?? Guid.NewGuid(), String(arguments, "name") ?? old?.Name ?? throw new ArgumentException("Give the preset's name."),
                        LinkArgument(arguments, "collection", session.Collections.List(), "Penumbra collection", old?.Collection),
                        LinkArgument(arguments, "design", session.Looks.Designs(), "Glamourer design", old?.Design),
                        LinkArgument(arguments, "profile", session.Profiles.List(), "Customize+ profile", old?.Profile));
                    // Never saved: the store's unsaved copy, dropped by release_settings.
                    if (roster.SavePreset(preset, persist: false) is { } why)
                        throw new ArgumentException(why);
                    return new JsonObject
                    {
                        ["message"] = $"{(old == null ? "Made" : "Changed")} the preset {preset.Name.Trim()}, not saved.",
                        ["preset"] = PresetNode(session.Presets.Find(preset.Id)!),
                        ["presets"] = PresetsNode(false),
                    };
                });
            case "preset_delete":
                return OnFramework(() =>
                {
                    var preset = FindPreset(String(arguments, "id") ?? String(arguments, "name") ?? throw new ArgumentException("Give the preset's id or name."));
                    roster.DeletePreset(preset.Id, persist: false);
                    return new JsonObject
                    {
                        ["message"] = $"Deleted the preset {preset.Name}, not saved.",
                        ["presets"] = PresetsNode(false),
                        ["list"] = ActorList(),
                    };
                });
            case "preset_spawn":
            {
                var wait = arguments["wait"] is not JsonValue waitValue || !waitValue.TryGetValue<bool>(out var waitFlag) || waitFlag;
                var reserve = Bool(arguments, "reserve_companion");
                var copyPosition = Bool(arguments, "copy_position");
                var key = String(arguments, "id") ?? String(arguments, "name") ?? throw new ArgumentException("Give the preset's id or name.");
                var (spawned, problem) = OnFramework(() => session.Spawns.SpawnPreset(FindPreset(key), reserve, copyPosition));
                return Settled(spawned ?? throw new ArgumentException(problem), wait);
            }
            case "delete":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the index of the actor to delete.");
                return OnFramework(() => session.Spawns.Delete(index) is { } why ? throw new ArgumentException(why) : new JsonObject
                {
                    ["message"] = $"Deleted object {index}.",
                    ["list"] = ActorList(),
                });
            }
            case "delete_all":
                return OnFramework(() => new JsonObject
                {
                    ["message"] = $"Deleted {session.Spawns.DeleteAll()} spawned actors.",
                    ["list"] = ActorList(),
                });
            case "select":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the index of the actor to pose.");
                return ActorReply(() =>
                {
                    if (session.Tracker.Find(index) == null)
                        return $"Object {index} isn't a tracked actor.";
                    // A pick, as a row's click: the GPose target follows it when its setting is on.
                    if (!editor.PickActor(index))
                        return "A gesture is under way; end it first.";
                    // With the main window closed (the plugin off) nothing needs the editor's watches on the new actor's bones.
                    if (!window.MainOpen)
                        editor.Release();
                    return null;
                }, $"Posing object {index}.");
            }
            case "rename":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the index of the actor to rename.");
                var name = arguments["name"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
                return ActorReply(() => roster.Rename(index, name),
                    string.IsNullOrWhiteSpace(name) ? $"Object {index} shows the game's name." : $"Object {index} renamed in the list.");
            }
            case "hide":
            case "show":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException($"Give the index of the actor to {action}.");
                return ActorReply(() => roster.SetVisible(index, action == "show"), action == "show" ? $"Showed object {index}." : $"Hid object {index}.");
            }
            case "move_to_you":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the index of the actor to move.");
                return ActorReply(() => roster.MoveToYou(index), $"Moved object {index} to you.");
            }
            case "move_to_camera":
            {
                var index = Int(arguments, "index") ?? throw new ArgumentException("Give the index of the actor to move.");
                return ActorReply(() => roster.MoveToCamera(index), $"Moved object {index} under the camera.");
            }
            case "target_sync":
            {
                var pickSets = arguments["pick_sets_target"] is JsonValue pickValue && pickValue.TryGetValue<bool>(out var pick) ? pick : (bool?)null;
                var targetPicks = arguments["target_picks"] is JsonValue targetValue && targetValue.TryGetValue<bool>(out var follow) ? follow : (bool?)null;
                var hideNames = arguments["hide_player_names"] is JsonValue hideValue && hideValue.TryGetValue<bool>(out var hide) ? hide : (bool?)null;
                var changes = pickSets != null || targetPicks != null || hideNames != null;
                return OnFramework(() =>
                {
                    // Reading changes nothing; a change takes the settings hold first, as every other change does.
                    if (changes)
                        settings.Take();
                    if (pickSets is { } setPick)
                        roster.PickSetsTarget = setPick;
                    if (targetPicks is { } setFollow)
                        roster.TargetPicks = setFollow;
                    if (hideNames is { } setHide)
                        roster.HidePlayerNames = setHide;
                    return new JsonObject
                    {
                        ["message"] = changes ? "Set." : null,
                        ["targetSync"] = TargetSyncNode(),
                        ["settingsHeld"] = settings.Held,
                    };
                });
            }
            case "target_name":
                return OnFramework(TargetNameNode);
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>Waits for a spawn to settle, up to <see cref="SpawnWait"/> unless <paramref name="wait"/> is false; the reply with the spawn and the list.</summary>
    private JsonNode Settled(SpawnView made, bool wait)
    {
        var started = DateTime.UtcNow;
        var view = made;
        while (wait && !view.Settled && DateTime.UtcNow - started < SpawnWait)
        {
            Thread.Sleep(50);
            if (OnFramework(() => session.Spawns.Views.FirstOrDefault(other => other.Actor == made.Actor)) is not { } now)
                throw new ArgumentException($"The spawn at object {made.Actor.ObjectIndex} went before it settled.");
            view = now;
        }
        return OnFramework(() => new JsonObject
        {
            ["message"] = view.Settled ? $"Spawned {view.Name} at object {view.Actor.ObjectIndex}." :
                $"Spawned {view.Name} at object {view.Actor.ObjectIndex}; {(wait ? "not settled in time" : "not waited for")}.",
            ["waitedMs"] = (int)(DateTime.UtcNow - started).TotalMilliseconds,
            ["spawned"] = SpawnNode(view),
            ["list"] = ActorList(),
        });
    }

    /// <summary>Waits for a companion set up on a spawn to be drawn, up to <see cref="CompanionWait"/> unless <paramref name="wait"/> is false; the reply with the spawn and the list.</summary>
    private JsonNode CompanionSettled(SpawnView made, bool wait)
    {
        var started = DateTime.UtcNow;
        var view = made;
        while (wait && view.CompanionPending != null && DateTime.UtcNow - started < CompanionWait)
        {
            Thread.Sleep(50);
            if (OnFramework(() => session.Spawns.Views.FirstOrDefault(other => other.Actor == made.Actor)) is not { } now)
                throw new ArgumentException($"The spawn at object {made.Actor.ObjectIndex} went before its companion was drawn.");
            view = now;
        }
        return OnFramework(() => new JsonObject
        {
            ["message"] = view.CompanionPending is { } pending
                ? $"Set up {pending} on object {view.Actor.ObjectIndex}; {(wait ? "not drawn in time" : "not waited for")}."
                : $"Object {view.Actor.ObjectIndex} has {view.Companions} out.",
            ["waitedMs"] = (int)(DateTime.UtcNow - started).TotalMilliseconds,
            ["spawned"] = SpawnNode(view),
            ["list"] = ActorList(),
        });
    }

    /// <summary>Up to <see cref="CompanionListSize"/> minions, mounts and ornaments of each kind whose name holds <paramref name="search"/>, with their ids. Framework thread.</summary>
    private JsonObject CompanionListsNode(string? search)
    {
        var node = new JsonObject();
        foreach (var kind in new[] { CompanionKind.Companion, CompanionKind.Mount, CompanionKind.Ornament })
            node[kind.ToString().ToLowerInvariant()] = new JsonArray([.. roster.Companions.Entries
                .Where(entry => entry.Kind == kind && (string.IsNullOrEmpty(search) || entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase)))
                .Take(CompanionListSize)
                .Select(entry => (JsonNode)new JsonObject { ["id"] = entry.Id, ["name"] = entry.Name })]);
        return node;
    }

    /// <summary>What a spawn has out, each kind's id and name, null for none.</summary>
    private JsonObject CompanionsNode(CompanionsOut companions)
    {
        var node = new JsonObject();
        foreach (var kind in new[] { CompanionKind.Companion, CompanionKind.Mount, CompanionKind.Ornament })
            node[kind.ToString().ToLowerInvariant()] = companions.Id(kind) is var id and not 0
                ? new JsonObject { ["id"] = id, ["name"] = roster.Companions.Find(new CompanionPick(kind, id))?.Name }
                : null;
        return node;
    }

    /// <summary>The preset with this id, or else this name (case ignored). Framework thread.</summary>
    private PartnerPreset FindPreset(string key) =>
        (Guid.TryParse(key, out var id) ? session.Presets.Find(id) : session.Presets.Find(key)) ?? throw new ArgumentException($"There is no preset '{key}'.");

    /// <summary>
    /// A preset link from the arguments: missing keeps <paramref name="kept"/>, null or empty is none, a string is looked up by id or name
    /// (case ignored) in the plugin's list, and an object {id, name} is taken as given, so a test can link something the plugin doesn't have.
    /// </summary>
    private static PartnerLink? LinkArgument(JsonObject arguments, string key, IReadOnlyList<PartnerLink> list, string what, PartnerLink? kept)
    {
        if (!arguments.TryGetPropertyValue(key, out var node))
            return kept;
        switch (node)
        {
            case null:
                return null;
            case JsonObject given:
            {
                var id = Guid.TryParse(String(given, "id"), out var parsed) ? parsed : throw new ArgumentException($"{key}: give its id.");
                return new PartnerLink(id, String(given, "name") ?? id.ToString());
            }
            case JsonValue value when value.TryGetValue<string>(out var text):
            {
                if (text.Length == 0)
                    return null;
                var found = Guid.TryParse(text, out var id)
                    ? list.FirstOrDefault(link => link.Id == id)
                    : list.FirstOrDefault(link => string.Equals(link.Name, text, StringComparison.OrdinalIgnoreCase));
                return found ?? throw new ArgumentException($"There is no {what} '{text}' (is the plugin loaded?).");
            }
            default:
                throw new ArgumentException($"{key}: give a name, an id, an object with id and name, or null.");
        }
    }

    /// <summary>The presets (the unsaved copy while a test changed them), each with its spawn; with <paramref name="lists"/>, the plugins' lists to pick from. Framework thread.</summary>
    private JsonObject PresetsNode(bool lists)
    {
        var node = new JsonObject
        {
            ["file"] = PartnerPresetStore.FileName,
            ["unsaved"] = session.Presets.Unsaved,
            ["presets"] = new JsonArray([.. session.Presets.Presets.Select(preset => (JsonNode)PresetNode(preset))]),
        };
        if (lists)
        {
            node["collections"] = LinksNode(session.Collections.List());
            node["designs"] = LinksNode(session.Looks.Designs());
            node["profiles"] = LinksNode(session.Profiles.List());
        }
        return node;
    }

    private JsonObject PresetNode(PartnerPreset preset) => new()
    {
        ["id"] = preset.Id.ToString(),
        ["name"] = preset.Name,
        ["collection"] = LinkNode(preset.Collection),
        ["design"] = LinkNode(preset.Design),
        ["profile"] = LinkNode(preset.Profile),
        ["spawned"] = session.Spawns.PresetSpawn(preset.Id) is { } view ? SpawnNode(view) : null,
    };

    private static JsonObject? LinkNode(PartnerLink? link) => link == null ? null : new JsonObject { ["id"] = link.Id.ToString(), ["name"] = link.Name };

    private static JsonArray LinksNode(IReadOnlyList<PartnerLink> links) => new([.. links.Select(link => (JsonNode)LinkNode(link)!)]);

    /// <summary>Runs a row action on the framework thread: its refusal as an error, else the message and the list.</summary>
    private JsonNode ActorReply(Func<string?> run, string done) => OnFramework(() => run() is { } why ? throw new ArgumentException(why) : new JsonObject
    {
        ["message"] = done,
        ["lastGesture"] = editor.LastGesture,
        ["list"] = ActorList(),
    });

    private JsonObject TargetSyncNode() => new()
    {
        ["pickSetsTarget"] = roster.PickSetsTarget,
        ["targetPicks"] = roster.TargetPicks,
        ["hidePlayerNames"] = roster.HidePlayerNames,
    };

    /// <summary>
    /// The GPose target window's name hook: its state, the text the last call decided (null for the game's), the buffer's text read in the
    /// detour after that call, whether the buffer holds ours, the cache resets and layout misses, the setting and the target. Framework thread.
    /// </summary>
    private JsonObject TargetNameNode()
    {
        var name = session.TargetName;
        var hook = name.NameHook;
        var target = roster.TargetIndex;
        var actor = target is { } index ? session.Tracker.Find(index) : null;
        return new JsonObject
        {
            ["gposing"] = session.GPose.IsGPosing,
            ["hook"] = new JsonObject
            {
                ["state"] = hook.State.ToString(),
                ["reason"] = hook.Reason,
                ["offset"] = hook.Offset == 0 ? null : $"0x{hook.Offset:X}",
                ["totalCalls"] = hook.TotalCalls,
                ["callsLastFrame"] = hook.CallsLastFrame,
                ["lastCallOnFrameworkThread"] = hook.LastCallOnFrameworkThread,
                ["offThreadCalls"] = hook.OffThreadCalls,
                ["secondsSinceLastCall"] = hook.SecondsSinceLastCall,
                ["errors"] = hook.ErrorCount,
            },
            ["shown"] = name.Shown,
            ["buffer"] = name.BufferText,
            ["overriding"] = name.Overriding,
            ["cacheResets"] = name.CacheResets,
            ["layoutMisses"] = name.LayoutMisses,
            ["hidePlayerNames"] = roster.HidePlayerNames,
            // The GPose target when it is a tracked actor: its game name, kind and the Actors list's name.
            ["gposeTarget"] = actor == null ? null : new JsonObject
            {
                ["index"] = actor.ObjectIndex,
                ["name"] = actor.Name,
                ["kind"] = actor.Kind,
                ["listName"] = session.Names.Get(new ActorId(actor.ObjectIndex, actor.Address)),
            },
            ["settingsHeld"] = settings.Held,
        };
    }

    /// <summary>The tracked actors (ours marked) and our spawns, with their Penumbra collections. Framework thread.</summary>
    private JsonObject ActorList()
    {
        var penumbra = session.Collections.Available;
        var views = session.Spawns.Views;
        return new JsonObject
        {
            ["gposing"] = session.GPose.IsGPosing,
            ["guard"] = new JsonObject
            {
                ["installed"] = session.Spawner.GuardProblem == null,
                ["problem"] = session.Spawner.GuardProblem,
            },
            ["penumbra"] = penumbra,
            ["glamourer"] = session.Looks.Available,
            ["customizePlus"] = session.Profiles.Available,
            // The names whose Penumbra assignment a spawn of ours made and hasn't undone (live spawns' and ones left behind).
            ["ownedAssignments"] = new JsonArray([.. session.Assignments.Names.Select(name => (JsonNode)name)]),
            ["posing"] = editor.ActorIndex,
            ["gposeTarget"] = roster.TargetIndex,
            ["targetSync"] = TargetSyncNode(),
            ["picked"] = new JsonArray([.. session.Picks.Picked.Select(picked => (JsonNode)picked.ObjectIndex)]),
            // In the Scene window's order: you, our spawns with their companions, then the others.
            ["actors"] = new JsonArray([.. roster.Rows().Select(row => (JsonNode)new JsonObject
            {
                ["index"] = row.Index,
                ["name"] = row.GameName,
                ["shownName"] = row.Name,
                // What the lists show with Hide player names applied (P8.7b), and whether the game reads it as a player character.
                ["listShown"] = row.Shown,
                ["isPlayer"] = session.Tracker.Find(row.Index)?.IsPlayer,
                ["renamed"] = row.Name != row.GameName,
                ["kind"] = session.Tracker.Find(row.Index)?.Kind,
                ["whose"] = row.Kind.ToString(),
                ["ours"] = row.Kind == ActorKind.Ours,
                ["stage"] = row.Spawn?.Stage.ToString(),
                ["visible"] = row.Visible,
                ["posing"] = row.Index == editor.ActorIndex,
                ["picked"] = session.Picks.Contains(row.Id),
                ["modelOverride"] = session.Transforms.Get(row.Index) != null,
                ["refused"] = new JsonObject([.. Enum.GetValues<ActorAction>()
                    .Select(rowAction => (rowAction, why: roster.Refusal(row, rowAction)))
                    .Where(pair => pair.why != null)
                    .Select(pair => KeyValuePair.Create(pair.rowAction.ToString(), (JsonNode?)pair.why))]),
                ["collection"] = penumbra ? CollectionNode(row.Index) : null,
            })]),
            ["spawns"] = new JsonArray([.. views.Select(view => (JsonNode)SpawnNode(view))]),
        };
    }

    private JsonObject SpawnNode(SpawnView view) => new()
    {
        ["index"] = view.Actor.ObjectIndex,
        ["slot"] = view.Actor.Slot,
        ["address"] = $"0x{view.Actor.Address:X}",
        ["name"] = view.Name,
        ["source"] = view.SourceIndex,
        ["stage"] = view.Stage.ToString(),
        ["settled"] = view.Settled,
        ["tracked"] = session.Tracker.Find(view.Actor.ObjectIndex) is { } actor && actor.Address == view.Actor.Address,
        ["collection"] = view.Collection,
        // The source's Glamourer state, and its Customize+ profile as a temporary one, are on the spawn now.
        ["glamourer"] = view.Glamourer,
        ["customizePlus"] = view.CustomizePlus,
        ["preset"] = view.Preset?.ToString(),
        // Spawned with a companion slot; the minion, mount and ornament it has out; one set up that waits to draw.
        ["companionSlot"] = view.CompanionSlot,
        ["companions"] = CompanionsNode(view.Companions),
        ["companionPending"] = view.CompanionPending is { } pending
            ? new JsonObject { ["kind"] = pending.Kind.ToString().ToLowerInvariant(), ["id"] = pending.Id }
            : null,
        ["notes"] = new JsonArray([.. view.Notes.Select(note => (JsonNode)note)]),
        // The actor from the world it copies, as it was at the spawn; null for a copy of a GPose actor (source is then a tracked index).
        ["world"] = view.World is { } world ? WorldActorNode(world) : null,
    };

    /// <summary>The actors from the world a spawn can copy now (our spawns left out), whose name or kind holds <paramref name="search"/>, nearest first. Framework thread.</summary>
    private JsonObject WorldNode(string? search)
    {
        var actors = roster.WorldActors(search);
        return new JsonObject
        {
            ["gposing"] = session.GPose.IsGPosing,
            ["count"] = actors.Count,
            ["actors"] = new JsonArray([.. actors.Select(actor => (JsonNode)WorldActorNode(actor))]),
        };
    }

    private static JsonObject WorldActorNode(WorldActor actor) => new()
    {
        ["index"] = actor.ObjectIndex,
        ["address"] = $"0x{actor.Address:X}",
        ["name"] = actor.Name,
        ["kind"] = actor.Kind.ToString(),
        ["distance"] = actor.Distance is { } distance ? Math.Round(distance, 2) : null,
        ["copiesLook"] = WorldSources.CopiesLook(actor.Kind),
    };

    /// <summary>An address argument: a number, or a string in hex ("0x1A2B") or decimal; 0 when it is missing.</summary>
    private static nint AddressArgument(JsonObject arguments, string name)
    {
        switch (arguments[name])
        {
            case null:
                return 0;
            case JsonValue value when value.TryGetValue<long>(out var number):
                return (nint)number;
            case JsonValue value when value.TryGetValue<string>(out var text) && text.Length > 0:
            {
                var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
                if (long.TryParse(hex ? text[2..] : text, hex ? System.Globalization.NumberStyles.HexNumber : System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                    return (nint)parsed;
                throw new ArgumentException($"{name}: '{text}' isn't an address.");
            }
            default:
                throw new ArgumentException($"{name}: give a number or a hex string such as 0x1A2B.");
        }
    }

    private JsonObject? CollectionNode(int objectIndex) => session.Collections.Current(objectIndex) is { } collection
        ? new JsonObject { ["name"] = collection.Name, ["id"] = collection.Id.ToString(), ["individual"] = collection.Individual }
        : null;
}
