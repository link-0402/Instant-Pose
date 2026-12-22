using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The look tool (P7.1, p7-map section 9): an actor's look read from its draw object and from <c>DrawData</c>, its first-touch baseline and the
/// redraw under way (get, read only); a look set by field names through the same <see cref="ActorAppearances"/> the Appearance window will use,
/// waiting for its redraw; the Appearance window's quick gear states (quick, P7.4); the look read once a frame (probe, read only); the exit path
/// run with the reads before and after (restore_check); the redraw override table with its hooks (override, read only; P7.2); and the held
/// tints, wetness and shader colours (extended_get and shader_get read only, extended_set, shader_set and their releases; P7.5); and the NPC
/// library (npc_list read only, npc_apply, npc_spawn; P7.6); and .chara files (chara_read read only, chara_apply, chara_export under the temp folder only,
/// chara_spawn; P7.7); and the plugin panels and route (links_get read only, links_set, links_revert, route_set; P7.8); and MCDF files
/// (mcdf_read read only, mcdf_apply on our spawns only, mcdf_spawn; P7.9). Every write is refused for an object index below 200.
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
            case "extended_get":
            case "shader_get":
            {
                var index = LookIndex(arguments, false);
                return OnFramework(() => (JsonNode)HeldNode(index, action == "extended_get" ? HeldFields.Extended : HeldFields.Shader));
            }
            case "extended_set":
                return LookHeldSet(arguments, HeldFields.Extended);
            case "shader_set":
                return LookHeldSet(arguments, HeldFields.Shader);
            case "extended_release":
                return LookHeldRelease(arguments, HeldFields.Extended);
            case "shader_release":
                return LookHeldRelease(arguments, HeldFields.Shader);
            case "npc_list":
                AwaitNpcs();
                return OnFramework(() => NpcList(arguments));
            case "npc_apply":
                return NpcApplyTool(arguments);
            case "npc_spawn":
                return NpcSpawnTool(arguments);
            case "chara_read":
            {
                var file = CharaFileActions.Load(CharaPath(arguments), out var problem);
                return CharaNode(file, problem);
            }
            case "chara_apply":
                return CharaApplyTool(arguments);
            case "chara_export":
                return CharaExport(arguments);
            case "chara_spawn":
                return CharaSpawn(arguments);
            case "links_get":
            {
                var index = LookIndex(arguments, false);
                return OnFramework(() => (JsonNode)LinksNode(index));
            }
            case "links_set":
            case "links_revert":
            case "route_set":
                return LinksWrite(arguments, action);
            case "mcdf_read":
                return McdfRead(arguments);
            case "mcdf_apply":
                return McdfApplyTool(arguments);
            case "mcdf_spawn":
                return McdfSpawnTool(arguments);
            default:
                throw new ArgumentException($"Unknown action '{action}': get, set, revert, quick, probe, restore_check, override, extended_get, extended_set, "
                    + "extended_release, shader_get, shader_set, shader_release, npc_list, npc_apply, npc_spawn, chara_read, chara_apply, chara_export, chara_spawn, "
                    + "links_get, links_set, links_revert, route_set, mcdf_read, mcdf_apply or mcdf_spawn.");
        }
    }

    /// <summary>
    /// mcdf_read (read only): the MCDF file at path read whole, nothing written: readable, problem (the refusal), and the header's summary
    /// (description, glamourer and customizePlus present, manipulations length, files, paths, swaps, bytes, trailing bytes after the last file).
    /// Runs on the bridge's worker thread.
    /// </summary>
    private static JsonNode McdfRead(JsonObject arguments)
    {
        var header = McdfFiles.Inspect(McdfPath(arguments), out var problem, out var trailing);
        return McdfHeaderNode(header, problem, trailing);
    }

    /// <summary>
    /// mcdf_apply: the MCDF file at path read and extracted here (off the framework thread), then put on our spawn at index as the Appearance
    /// tab does; up to frames frames waited for Penumbra's redraw. Replies with applied, problem, the header's summary and the spawn (with its
    /// mcdf: source, collection id, folder and whether the folder is there).
    /// </summary>
    private JsonNode McdfApplyTool(JsonObject arguments)
    {
        var index = LookIndex(arguments, true);
        var frames = Math.Clamp(Int(arguments, "frames") ?? 150, 1, 600);
        var load = McdfFiles.Load(McdfPath(arguments), session.McdfFolders, session.McdfStopping, out var unreadable) ?? throw new ArgumentException(unreadable);
        var (applied, problem) = OnFramework(() =>
        {
            var actions = window.Mcdf;
            var view = session.Spawns.Views.FirstOrDefault(spawn => spawn.Actor.ObjectIndex == index);
            if (actions == null || view == null)
            {
                session.McdfFolders.Drop(load.Folder);
                throw new ArgumentException(actions == null ? "The posing core hasn't started." : $"Object {index} isn't an actor Instant Pose spawned: an MCDF file goes only on Instant Pose's spawns.");
            }
            var why = actions.ApplyLoaded(index, view.Actor.Address, load);
            return (session.Mcdf.Last is { Applied: true } last && last.Actor.ObjectIndex == index, why);
        });
        McdfRedrawWaited(frames);
        return OnFramework(() => (JsonNode)McdfReply(index, applied, problem, load.Header));
    }

    /// <summary>
    /// mcdf_spawn: the MCDF file at path read and extracted, a copy of your GPose character spawned with the New actor options (without your
    /// Glamourer state and Customize+ profile) and the file put on it once it has settled; waits for that (unless wait is false) and Penumbra's
    /// redraw, up to frames frames. Replies as mcdf_apply with waiting.
    /// </summary>
    private JsonNode McdfSpawnTool(JsonObject arguments)
    {
        var frames = Math.Clamp(Int(arguments, "frames") ?? 150, 1, 600);
        var wait = arguments["wait"] is not JsonValue waitValue || !waitValue.TryGetValue<bool>(out var waitFlag) || waitFlag;
        var load = McdfFiles.Load(McdfPath(arguments), session.McdfFolders, session.McdfStopping, out var unreadable) ?? throw new ArgumentException(unreadable);
        var made = OnFramework(() =>
        {
            if (window.Mcdf is not { } actions)
            {
                session.McdfFolders.Drop(load.Folder);
                throw new ArgumentException("The posing core hasn't started.");
            }
            var (spawned, why) = actions.SpawnLoaded(load);
            return spawned ?? throw new ArgumentException(why);
        });
        var index = made.Actor.ObjectIndex;
        if (wait)
        {
            // The spawn settles first (30 seconds at most), then Penumbra's redraw.
            var started = DateTime.UtcNow;
            while (DateTime.UtcNow - started < TimeSpan.FromSeconds(30) && OnFramework(() => session.Mcdf.Waiting(index)))
                Thread.Sleep(50);
            McdfRedrawWaited(frames);
        }
        return OnFramework(() =>
        {
            var last = session.Mcdf.Last is { } result && result.Actor.ObjectIndex == index ? result : null;
            var node = McdfReply(index, last?.Applied == true, last?.Problem, load.Header);
            node["waiting"] = session.Mcdf.Waiting(index);
            return (JsonNode)node;
        });
    }

    /// <summary>Up to <paramref name="frames"/> frames waited while a spawn's redraw after a collection change waits, then two more.</summary>
    private void McdfRedrawWaited(int frames)
    {
        var waited = 0;
        while (waited < frames && OnFramework(() => session.Links.PendingRedraws > 0))
        {
            framework.DelayTicks(1).GetAwaiter().GetResult();
            waited++;
        }
        framework.DelayTicks(2).GetAwaiter().GetResult();
    }

    /// <summary>mcdf_apply's and mcdf_spawn's reply. Framework thread.</summary>
    private JsonObject McdfReply(int index, bool applied, string? problem, McdfHeader header)
    {
        var view = session.Spawns.Views.FirstOrDefault(spawn => spawn.Actor.ObjectIndex == index);
        JsonObject? spawnNode = null;
        if (view != null)
        {
            spawnNode = SpawnNode(view);
            spawnNode["mcdf"] = view.Mcdf is { } on
                ? new JsonObject { ["source"] = on.Source, ["collection"] = on.Collection.ToString(), ["folder"] = on.Folder, ["folderExists"] = Directory.Exists(on.Folder) }
                : null;
        }
        return new JsonObject
        {
            ["applied"] = applied,
            ["problem"] = problem,
            ["file"] = McdfHeaderNode(header, null, false),
            ["spawn"] = spawnNode,
            ["pendingRedraws"] = session.Links.PendingRedraws,
            ["importFolders"] = session.McdfFolders.Count,
        };
    }

    private static JsonObject McdfHeaderNode(McdfHeader? header, string? problem, bool trailing) => header == null
        ? new JsonObject { ["readable"] = false, ["problem"] = problem }
        : new JsonObject
        {
            ["readable"] = true,
            ["problem"] = null,
            ["description"] = header.Description,
            ["glamourer"] = header.Glamourer.Length > 0,
            ["customizePlus"] = header.CustomizePlus != null,
            ["manipulations"] = header.Manipulations.Length,
            ["files"] = header.Files.Count,
            ["paths"] = header.Paths,
            ["swaps"] = header.Swaps.Count,
            ["bytes"] = header.Bytes,
            ["trailing"] = trailing,
        };

    private static string McdfPath(JsonObject arguments) =>
        String(arguments, "path") is { Length: > 0 } path ? path : throw new ArgumentException("Give path, the MCDF file's full path.");

    /// <summary>
    /// chara_apply: the .chara file at path applied to the actor with the parts mode names, as the Appearance window's File section does (one set
    /// asking for exactly the parts taken that the file has, then its shader colours held once any redraw ended); up to frames frames waited
    /// for the redraw and the colours. Replies as set (without outcome when the file gave colours only), with parts, asked, colours (as
    /// shader_get's fields) and problem (a colour refusal after the look went on).
    /// </summary>
    private JsonNode CharaApplyTool(JsonObject arguments)
    {
        var index = LookIndex(arguments, true);
        var frames = Math.Clamp(Int(arguments, "frames") ?? 150, 1, 600);
        var parts = CharaParts(arguments);
        var file = CharaFileActions.Load(CharaPath(arguments), out var unreadable) ?? throw new ArgumentException(unreadable);
        var (outcome, before) = OnFramework(() =>
        {
            if (ActorAppearances.OutOfRange(index) is { } refused)
                throw new ArgumentException(refused);
            var now = session.Appearances.Read(index) ?? throw new ArgumentException($"Object {index} isn't a tracked GPose actor whose look can be read.");
            var (done, why) = session.Charas.Apply(index, file, parts);
            if (done == null && why != null)
                throw new ArgumentException(why);
            return (done, now.DrawObject);
        });
        var node = outcome != null ? (JsonObject)LookWaited(index, outcome, before, frames) : new JsonObject { ["message"] = $"Actor {index}: the file's colours only." };
        CharaWaited(index, frames);
        return OnFramework(() =>
        {
            node["parts"] = NpcApply.Describe(parts);
            node["asked"] = NamesNode(CharaApply.Mask(parts, file));
            node["colours"] = HeldNode(index, HeldFields.Shader)["fields"]?.DeepClone();
            node["problem"] = session.Charas.Last is { } last && last.Actor.ObjectIndex == index ? last.Problem : null;
            return (JsonNode)node;
        });
    }

    /// <summary>
    /// chara_export: the actor's drawn look (and its shader colours when one is held) saved as a .chara file at path, which must lie under the
    /// system's temp folder (no test writes into the user's folders); the folder isn't remembered. Replies with the path, the bytes and the
    /// file read back as chara_read reads it.
    /// </summary>
    private JsonNode CharaExport(JsonObject arguments)
    {
        var index = LookIndex(arguments, true);
        var path = CharaPath(arguments);
        if (CharaFiles.ExportPathProblem(path, Path.GetTempPath()) is { } outside)
            throw new ArgumentException(outside);
        path = Path.GetFullPath(path);
        OnFramework(() =>
        {
            var charas = window.Charas ?? throw new ArgumentException("The posing core hasn't started.");
            return charas.Save(index, path, false) is { } why ? throw new ArgumentException(why) : 0;
        });
        var node = CharaNode(CharaFileActions.Load(path, out var problem), problem);
        node["path"] = path;
        node["bytes"] = new FileInfo(path).Length;
        return node;
    }

    /// <summary>
    /// chara_spawn: a copy of your GPose character spawned with the New actor options, the .chara file at path (mode as chara_apply) applied
    /// once it has settled with a redraw, so its parts go into the override table; waits for that (unless wait is false) and the redraw and
    /// colours after, up to frames frames. Replies with spawned, applied, problem (why the file didn't go on: the spawn stays a copy of you),
    /// parts, asked and the spawn's get (look, override entry).
    /// </summary>
    private JsonNode CharaSpawn(JsonObject arguments)
    {
        var frames = Math.Clamp(Int(arguments, "frames") ?? 150, 1, 600);
        var wait = arguments["wait"] is not JsonValue waitValue || !waitValue.TryGetValue<bool>(out var waitFlag) || waitFlag;
        var parts = CharaParts(arguments);
        var file = CharaFileActions.Load(CharaPath(arguments), out var unreadable) ?? throw new ArgumentException(unreadable);
        var (made, queued) = OnFramework(() =>
        {
            var charas = window.Charas ?? throw new ArgumentException("The posing core hasn't started.");
            // Spawned with a problem: the file couldn't be queued, so the spawn stays a copy of you.
            var (spawned, why) = charas.Spawn(file, parts);
            return (spawned ?? throw new ArgumentException(why), why);
        });
        var index = made.Actor.ObjectIndex;
        if (wait)
            CharaSpawnWaited(index, frames);
        return OnFramework(() =>
        {
            // This spawn's own result only: an earlier actor at the index has another address.
            var last = session.Charas.Last is { } result && result.Actor == new LookActor(index, made.Actor.Address) ? result : null;
            return (JsonNode)new JsonObject
            {
                ["spawned"] = session.Spawns.Views.FirstOrDefault(view => view.Actor == made.Actor) is { } view ? SpawnNode(view) : null,
                ["waiting"] = session.Charas.Waiting(index),
                ["applied"] = queued == null && last is { Outcome: not null, Problem: null },
                ["problem"] = queued ?? last?.Problem,
                ["outcome"] = last?.Outcome is { } outcome ? LookOutcomeNode(outcome) : null,
                ["parts"] = NpcApply.Describe(parts),
                ["asked"] = NamesNode(CharaApply.Mask(parts, file)),
                ["actor"] = LookGetNode(index),
            };
        });
    }

    /// <summary>
    /// A spawn's queued file waited for: the spawn settles first (30 seconds at most), then up to
    /// <paramref name="frames"/> frames for its redraw and for its colours after.
    /// </summary>
    private void CharaSpawnWaited(int index, int frames)
    {
        var started = DateTime.UtcNow;
        while (DateTime.UtcNow - started < TimeSpan.FromSeconds(30) && OnFramework(() => session.Charas.Pending.Any(entry => entry.Actor.ObjectIndex == index && entry.Wait == CharaWait.Spawn)))
            Thread.Sleep(50);
        var waited = 0;
        while (waited < frames && OnFramework(() => session.Appearances.Redrawing(index) != null))
        {
            framework.DelayTicks(1).GetAwaiter().GetResult();
            waited++;
        }
        CharaWaited(index, frames);
    }

    /// <summary>Up to <paramref name="frames"/> frames waited while a .chara apply waits for the actor (its colours after a redraw), then two for the held write.</summary>
    private void CharaWaited(int index, int frames)
    {
        var waited = 0;
        while (waited < frames && OnFramework(() => session.Charas.Waiting(index)))
        {
            framework.DelayTicks(1).GetAwaiter().GetResult();
            waited++;
        }
        framework.DelayTicks(2).GetAwaiter().GetResult();
    }

    private static string CharaPath(JsonObject arguments) =>
        String(arguments, "path") is { Length: > 0 } path ? path : throw new ArgumentException("Give path, the .chara file's full path.");

    private static NpcParts CharaParts(JsonObject arguments) =>
        NpcApply.Parse(String(arguments, "mode") ?? "all")
        ?? throw new ArgumentException("mode: all, customize, equipment, or part names (gear, accessories, weapons, hair, face, body) joined by commas.");

    /// <summary>chara_read's reply: the refusal, or the parts the file has, its look (only those parts mean anything), its shader colours as stored, and the nickname.</summary>
    private static JsonObject CharaNode(CharaFile? file, string? problem)
    {
        if (file == null)
            return new JsonObject { ["readable"] = false, ["problem"] = problem };
        var colours = new JsonObject();
        foreach (var (field, value) in file.Held.OrderBy(pair => pair.Key))
            colours[field.ToString()] = HeldValueNode(field, value);
        return new JsonObject
        {
            ["readable"] = true,
            ["problem"] = null,
            ["nickname"] = file.Nickname,
            ["present"] = NamesNode(file.Present),
            ["modelId"] = file.Look.ModelId,
            ["look"] = LookNode(file.Look),
            ["colours"] = colours,
        };
    }

    /// <summary>npc_list (read only): the NPC library searched (search, kind, limit), as the Appearance window's NPC section lists it. Framework thread.</summary>
    private JsonNode NpcList(JsonObject arguments)
    {
        var kinds = NpcKindsOf(String(arguments, "kind"));
        var limit = Math.Clamp(Int(arguments, "limit") ?? 50, 1, 500);
        var sheets = session.NpcSheet;
        var all = sheets.Load() ?? throw new ArgumentException("The NPC library isn't read yet; try again.");
        var found = NpcCatalog.Search(all, String(arguments, "search") ?? string.Empty, kinds).ToList();
        return new JsonObject
        {
            ["rows"] = sheets.Rows,
            ["listed"] = all.Count,
            ["battleNamed"] = sheets.BattleNamed,
            ["problem"] = sheets.Problem,
            ["matched"] = found.Count,
            ["entries"] = new JsonArray([.. found.Take(limit).Select(entry => (JsonNode)new JsonObject
            {
                ["kind"] = NpcKindName(entry.Kind),
                ["id"] = entry.Id,
                ["name"] = entry.Label,
                ["named"] = entry.Name.Length > 0,
                ["modelId"] = entry.Look.ModelId,
                ["icon"] = entry.Icon,
                ["customize"] = entry.Look.Customize != null,
                ["gear"] = entry.Look.Gear != null,
                ["weapons"] = entry.Look.Weapons != null,
            })]),
        };
    }

    /// <summary>Waits for the NPC library, whose read a first use starts here; a tool that needs it says so when it still isn't read.</summary>
    private void AwaitNpcs() => AwaitImport(() => session.NpcSheet.Load() != null, 600);

    /// <summary>
    /// npc_apply: the NPC row (kind and id, looked up among every row, de-duplicated away or not) applied to the actor with the parts mode
    /// names, one set of exactly the parts it has, then up to frames frames waited for its redraw; replies as set, with the NPC and the parts asked.
    /// </summary>
    private JsonNode NpcApplyTool(JsonObject arguments)
    {
        var index = LookIndex(arguments, true);
        var frames = Math.Clamp(Int(arguments, "frames") ?? 150, 1, 600);
        var kind = String(arguments, "kind") is { } named ? NpcKindOf(named) : throw new ArgumentException("Give kind: battle, event, mount, minion or ornament.");
        var id = Int(arguments, "id") is { } row and >= 0 ? (uint)row : throw new ArgumentException("Give id, the NPC's row id (0 or more).");
        var parts = NpcApply.Parse(String(arguments, "mode") ?? "all")
                    ?? throw new ArgumentException("mode: all, customize, equipment, or part names (gear, accessories, weapons, hair, face, body) joined by commas.");
        AwaitNpcs();
        var (outcome, before, entry, asked) = OnFramework(() =>
        {
            if (ActorAppearances.OutOfRange(index) is { } refused)
                throw new ArgumentException(refused);
            if (session.NpcSheet.Load() == null)
                throw new ArgumentException("The NPC library isn't read yet; try again.");
            var npc = session.NpcSheet.Find(kind, id) ?? throw new ArgumentException($"The library has no {NpcKindName(kind)} row {id}.");
            var now = session.Appearances.Read(index) ?? throw new ArgumentException($"Object {index} isn't a tracked GPose actor whose look can be read.");
            var (target, fields) = NpcApply.Target(now.Drawn, npc.Look, parts, npc.Kind);
            if (fields == LookFields.None)
                throw new ArgumentException($"{npc.Label} has none of {NpcApply.Describe(parts)}.");
            var (done, why) = session.Appearances.Set(index, target, fields);
            return (done ?? throw new ArgumentException(why), now.DrawObject, npc, fields);
        });
        var node = (JsonObject)LookWaited(index, outcome, before, frames);
        node["npc"] = new JsonObject
        {
            ["kind"] = NpcKindName(entry.Kind),
            ["id"] = entry.Id,
            ["name"] = entry.Label,
            ["modelId"] = entry.Look.ModelId,
        };
        node["parts"] = NpcApply.Describe(parts);
        node["asked"] = NamesNode(asked);
        return node;
    }

    /// <summary>
    /// npc_spawn: the NPC row (kind and id, as npc_apply) spawned as its own actor as the Actors + menu's Minion, Monster, NPC, Mount and
    /// Ornament pickers do (<see cref="CharaFileActions.SpawnNpc"/>), its look applied once it has settled; waits for that (unless wait is false)
    /// and the redraw, up to frames frames. Replies with index, name (the list's), gameName, npc, spawned, waiting, applied, problem (the look
    /// didn't go on: the spawn stays a copy of you), outcome, asked and actor (as get).
    /// </summary>
    private JsonNode NpcSpawnTool(JsonObject arguments)
    {
        var frames = Math.Clamp(Int(arguments, "frames") ?? 150, 1, 600);
        var wait = arguments["wait"] is not JsonValue waitValue || !waitValue.TryGetValue<bool>(out var waitFlag) || waitFlag;
        var kind = String(arguments, "kind") is { } named ? NpcKindOf(named) : throw new ArgumentException("Give kind: battle, event, mount, minion or ornament.");
        var id = Int(arguments, "id") is { } row and >= 0 ? (uint)row : throw new ArgumentException("Give id, the NPC's row id (0 or more).");
        AwaitNpcs();
        var (made, entry, queued) = OnFramework(() =>
        {
            var charas = window.Charas ?? throw new ArgumentException("The posing core hasn't started.");
            if (session.NpcSheet.Load() == null)
                throw new ArgumentException("The NPC library isn't read yet; try again.");
            var npc = session.NpcSheet.Find(kind, id) ?? throw new ArgumentException($"The library has no {NpcKindName(kind)} row {id}.");
            // Spawned with a problem: the look couldn't be queued, so the spawn stays a copy of you.
            var (spawned, why) = charas.SpawnNpc(npc);
            return (spawned ?? throw new ArgumentException(why), npc, why);
        });
        var index = made.Actor.ObjectIndex;
        if (wait)
            CharaSpawnWaited(index, frames);
        return OnFramework(() =>
        {
            // This spawn's own result only: an earlier actor at the index has another address.
            var last = session.Charas.Last is { } result && result.Actor == new LookActor(index, made.Actor.Address) ? result : null;
            var view = session.Spawns.Views.FirstOrDefault(spawn => spawn.Actor == made.Actor);
            return (JsonNode)new JsonObject
            {
                ["index"] = index,
                ["name"] = session.Names.Get(new ActorId(index, made.Actor.Address)) ?? made.Name,
                ["gameName"] = made.Name,
                ["npc"] = new JsonObject
                {
                    ["kind"] = NpcKindName(entry.Kind),
                    ["id"] = entry.Id,
                    ["name"] = entry.Label,
                    ["modelId"] = entry.Look.ModelId,
                },
                ["spawned"] = view != null ? SpawnNode(view) : null,
                ["waiting"] = session.Charas.Waiting(index),
                ["applied"] = queued == null && last is { Outcome: not null, Problem: null },
                ["problem"] = queued ?? last?.Problem,
                ["outcome"] = last?.Outcome is { } outcome ? LookOutcomeNode(outcome) : null,
                ["asked"] = NamesNode(CharaApply.Mask(NpcParts.All, NpcApply.File(entry.Look))),
                ["actor"] = LookGetNode(index),
            };
        });
    }

    private static string NpcKindName(NpcKind kind) => kind.ToString().ToLowerInvariant();

    /// <summary>One kind by name, for npc_apply and npc_spawn; <paramref name="orAll"/> offers "all" too in the error (npc_list, <see cref="NpcKindsOf"/>).</summary>
    private static NpcKind NpcKindOf(string name, bool orAll = false)
    {
        foreach (var kind in NpcCatalog.Kinds)
            if (NpcKindName(kind) == name.Trim().ToLowerInvariant())
                return kind;
        throw new ArgumentException($"kind: unknown '{name}': battle, event, mount, minion {(orAll ? "or ornament, or all" : "or ornament")}.");
    }

    private static NpcKinds NpcKindsOf(string? name) =>
        name == null || name.Trim().Equals("all", StringComparison.OrdinalIgnoreCase) ? NpcKinds.All : NpcCatalog.Bit(NpcKindOf(name, orAll: true));

    /// <summary>
    /// extended_set and shader_set: the held values given (values: {field: number or [components]}, the group's fields only; shader colours as
    /// stored, or as the editor shows them with display true) set and held, then for extended_set the alpha and model id through the setter;
    /// two frames waited, or the model id's redraw. Replies with the group's read.
    /// </summary>
    private JsonNode LookHeldSet(JsonObject arguments, HeldFields group)
    {
        var index = LookIndex(arguments, true);
        var frames = Math.Clamp(Int(arguments, "frames") ?? 150, 1, 600);
        var extended = group == HeldFields.Extended;
        var outcome = OnFramework<LookOutcome?>(() =>
        {
            if (ActorAppearances.OutOfRange(index) is { } refused)
                throw new ArgumentException(refused);
            var values = HeldArguments(arguments, group, Bool(arguments, "display"));
            var asked = LookFields.None;
            ActorLook? target = null;
            if (extended && (arguments["alpha"] is not null || arguments["modelId"] is not null))
            {
                var now = session.Appearances.Read(index) ?? throw new ArgumentException($"Object {index} isn't a tracked GPose actor whose look can be read.");
                (target, asked) = LookTarget(new JsonObject { ["alpha"] = arguments["alpha"]?.DeepClone(), ["modelId"] = arguments["modelId"]?.DeepClone() }, now.Drawn);
            }
            if (values.Count == 0 && asked == LookFields.None)
                throw new ArgumentException(extended ? "Give values ({field: value}), alpha or modelId." : "Give values ({field: value}).");
            // The held values first, on the draw objects as they are before a model id redraws them (the per-tick write puts them on the new ones).
            if (values.Count > 0 && session.Holds.Set(index, values) is { } why)
                throw new ArgumentException(why);
            if (target == null)
                return null;
            var (done, problem) = session.Appearances.Set(index, target, asked);
            return done ?? throw new ArgumentException(values.Count > 0 ? $"The held values were set; {problem}" : problem);
        });
        var waited = 0;
        while (outcome is { Redrawing: true } && waited < frames && OnFramework(() => session.Appearances.Redrawing(index) != null))
        {
            framework.DelayTicks(1).GetAwaiter().GetResult();
            waited++;
        }
        framework.DelayTicks(2).GetAwaiter().GetResult();
        return OnFramework(() =>
        {
            var node = HeldNode(index, group);
            node["outcome"] = outcome != null ? LookOutcomeNode(outcome) : null;
            node["redrawFrames"] = outcome is { Redrawing: true } ? waited : null;
            return (JsonNode)node;
        });
    }

    /// <summary>extended_release and shader_release: the fields named (fields: [names], default the whole group) let go, each put back as found; two frames waited.</summary>
    private JsonNode LookHeldRelease(JsonObject arguments, HeldFields group)
    {
        var index = LookIndex(arguments, true);
        OnFramework(() =>
        {
            var fields = group;
            if (arguments["fields"] is { } named)
            {
                fields = HeldFields.None;
                foreach (var name in named as JsonArray ?? throw new ArgumentException("fields: give [names]."))
                    fields |= HeldLayout.Bit(HeldFieldOf(name?.GetValue<string>() ?? string.Empty, group));
            }
            if (session.Holds.Release(index, fields) is { } why)
                throw new ArgumentException(why);
            return 0;
        });
        framework.DelayTicks(2).GetAwaiter().GetResult();
        return OnFramework(() => (JsonNode)HeldNode(index, group));
    }

    /// <summary>The values argument for the group: each field's components (a number for one, an array for more), finite or refused later by the set.</summary>
    private static Dictionary<HeldField, Vector4> HeldArguments(JsonObject arguments, HeldFields group, bool display)
    {
        var values = new Dictionary<HeldField, Vector4>();
        if (arguments["values"] is not { } node)
            return values;
        foreach (var (name, value) in node as JsonObject ?? throw new ArgumentException("values: give {field: value}."))
        {
            var field = HeldFieldOf(name, group);
            var count = HeldLayout.Components(field);
            var parts = new float[4];
            if (count == 1 && value is JsonValue single && single.TryGetValue<float>(out var number))
                parts[0] = number;
            else if (value is JsonArray array && array.Count == count)
                for (var i = 0; i < count; i++)
                    parts[i] = array[i] is JsonValue part && part.TryGetValue<float>(out var component) ? component : throw new ArgumentException($"values {name}[{i}]: a number.");
            else
                throw new ArgumentException($"values {name}: give {(count == 1 ? "a number" : $"{count} numbers")}.");
            var vector = new Vector4(parts[0], parts[1], parts[2], parts[3]);
            values[field] = display && HeldLayout.Coloured(field) ? ShaderColour.ToStored(vector) : vector;
        }
        return values;
    }

    private static HeldField HeldFieldOf(string name, HeldFields group) =>
        HeldLayout.Find(name) is { } field && (HeldLayout.Bit(field) & group) != 0 ? field
            : throw new ArgumentException($"Unknown field '{name}': {string.Join(", ", HeldLayout.In(group))}.");

    /// <summary>
    /// The group's held fields on the actor: the draw objects, each field's source, whether it can be read, its value read now (and as the
    /// editor shows a shader colour), and while held our value, the first found, the draw object it was found on and the ticks that wrote it
    /// again; extended adds the alpha and model id. Framework thread.
    /// </summary>
    private JsonObject HeldNode(int index, HeldFields group)
    {
        var read = session.Holds.Read(index);
        var entry = session.Holds.Find(index);
        var fields = new JsonObject();
        foreach (var field in HeldLayout.In(group))
        {
            var readable = read != null && (read.Readable & HeldLayout.Bit(field)) != 0;
            var held = entry?.Fields.GetValueOrDefault(field);
            fields[field.ToString()] = new JsonObject
            {
                ["source"] = HeldLayout.Source(field),
                ["readable"] = readable,
                ["value"] = readable ? HeldValueNode(field, read![field]) : null,
                ["display"] = readable && HeldLayout.Coloured(field) ? HeldValueNode(field, ShaderColour.ToDisplay(read![field])) : null,
                ["held"] = held == null ? null : new JsonObject
                {
                    ["value"] = HeldValueNode(field, held.Value),
                    ["first"] = HeldValueNode(field, held.First),
                    ["firstObject"] = Hex(held.FirstObject),
                    ["rewrites"] = held.Rewrites,
                },
            };
        }
        var node = new JsonObject
        {
            ["index"] = index,
            ["writable"] = session.Holds.Resolve(index).Problem == null,
            ["refused"] = session.Holds.Resolve(index).Problem,
            ["entryAddress"] = entry != null ? Hex(entry.Actor.Address) : null,
            ["drawObjects"] = read == null ? null : new JsonObject
            {
                ["body"] = Hex(read.Body),
                ["mainHand"] = Hex(read.MainHand),
                ["offHand"] = Hex(read.OffHand),
            },
            ["fields"] = fields,
            // Which stage of the colour buffer read failed (ShaderBuffer.Problem), null when the colours read.
            ["shaderProblem"] = read?.ShaderProblem,
            ["actorsHeld"] = session.Holds.Count,
            ["rewritesTotal"] = session.Holds.Rewrites,
        };
        if (group == HeldFields.Extended && session.Appearances.Read(index) is { } look)
        {
            node["alpha"] = float.IsFinite(look.Drawn.Alpha) ? Round(look.Drawn.Alpha) : look.Drawn.Alpha.ToString();
            node["modelId"] = look.Drawn.ModelId;
        }
        return node;
    }

    private static JsonNode HeldValueNode(HeldField field, Vector4 value)
    {
        var count = HeldLayout.Components(field);
        if (count == 1)
            return HeldNumber(value.X);
        var array = new JsonArray();
        for (var i = 0; i < count; i++)
            array.Add(HeldNumber(value[i]));
        return array;
    }

    private static JsonNode HeldNumber(float value) => float.IsFinite(value) ? JsonValue.Create(Round(value)) : JsonValue.Create(value.ToString())!;

    /// <summary>The index argument; without one your GPose copy, unless <paramref name="required"/>. Framework thread for the default.</summary>
    private int LookIndex(JsonObject arguments, bool required)
    {
        if (Int(arguments, "index") is { } index)
            return index;
        if (required)
            throw new ArgumentException("Give index, the actor's object index (200 or more).");
        return OnFramework(() => session.Tracker.Find(session.YourCopy.Index)?.ObjectIndex) ?? throw new ArgumentException("Your GPose copy isn't tracked; give an index.");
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
        var (outcome, before, routed) = OnFramework(() =>
        {
            if (ActorAppearances.OutOfRange(index) is { } refused)
                throw new ArgumentException(refused);
            var now = session.Appearances.Read(index) ?? throw new ArgumentException($"Object {index} isn't a tracked GPose actor whose look can be read.");
            var (target, asked) = LookTarget(arguments, now.Drawn);
            if (asked == LookFields.None && !force)
                throw new ArgumentException("Give customize, gear, weapons, glasses, hatHidden, visorToggled, weaponHidden, vieraEarsHidden, modelId or alpha (or redraw true).");
            // Through the actor's route (P7.8): on plugins its toggles go to Glamourer, the rest to the setter.
            var (done, why, plugins) = session.SetLook(index, target, asked, force);
            if (why != null)
                throw new ArgumentException(plugins != LookFields.None ? $"{why} (Glamourer took {ActorLook.Describe(plugins)} already)" : why);
            return (done, now.DrawObject, plugins);
        });
        if (outcome == null)
        {
            framework.DelayTicks(2).GetAwaiter().GetResult();
            return OnFramework(() => (JsonNode)new JsonObject
            {
                ["message"] = $"Actor {index}: {ActorLook.Describe(routed)} sent to Glamourer (plugins route).",
                ["routed"] = NamesNode(routed),
                ["look"] = session.Appearances.Read(index) is { } read ? LookNode(read.Drawn) : null,
            });
        }
        var node = LookWaited(index, outcome, before, frames);
        if (routed != LookFields.None)
            node["routed"] = NamesNode(routed);
        return node;
    }

    /// <summary>
    /// links_get: the plugin panels' and route's view of the actor (P7.8), read only: no call that makes a plugin state (no Glamourer state
    /// read), only the plugins' versions, Penumbra's cutscene parent and the object table.
    /// </summary>
    private JsonObject LinksNode(int index)
    {
        var links = session.Links;
        var (actor, refused) = links.Resolve(index);
        var spawn = actor is { } tracked ? session.Spawns.Views.FirstOrDefault(view => view.Actor.ObjectIndex == index && view.Actor.Address == tracked.Address) : null;
        var identity = actor is { } named ? session.LinkGame.Identity(named) : null;
        return new JsonObject
        {
            ["index"] = index,
            ["writable"] = refused == null,
            ["refused"] = refused,
            ["penumbra"] = session.Collections.Available,
            ["glamourer"] = session.Looks.Available,
            ["customizePlus"] = session.Profiles.Available,
            ["spawn"] = spawn == null ? null : new JsonObject
            {
                ["name"] = spawn.Name,
                ["collection"] = spawn.Collection,
                ["design"] = spawn.Design,
                ["profile"] = spawn.Profile,
                ["glamourerApplied"] = spawn.Glamourer,
                ["temporaryProfile"] = spawn.CustomizePlus,
            },
            ["identity"] = identity is { } who ? new JsonObject { ["name"] = who.Name, ["you"] = who.You } : null,
            ["route"] = links.RouteOf(index) == LookRoute.Plugins ? "plugins" : "memory",
            ["records"] = new JsonArray([.. links.RecordsOf(index).Select(record => (JsonNode)LinkRecordNode(record))]),
            ["allRecords"] = new JsonArray([.. links.Records.Select(record => (JsonNode)LinkRecordNode(record))]),
            ["pendingRedraws"] = links.PendingRedraws,
            ["capabilities"] = new JsonArray([.. ActorLinks.Capabilities.Select(row => (JsonNode)new JsonObject { ["edit"] = row.Edit, ["where"] = row.Where, ["why"] = row.Why })]),
        };
    }

    private static JsonObject LinkRecordNode(LinkRecord record) => new()
    {
        ["plugin"] = ActorLinks.Name(record.Plugin),
        ["identity"] = record.Identity.Name,
        ["you"] = record.Identity.You,
        ["picked"] = record.Picked,
        ["toggles"] = NamesNode(record.Toggles),
        ["order"] = record.Order,
        ["actors"] = new JsonArray([.. record.Actors.Select(actor => (JsonNode)new JsonObject { ["index"] = actor.ObjectIndex, ["address"] = Hex(actor.Address) })]),
        ["temporaryProfile"] = record.Temporary?.ToString(),
        ["priorStateLength"] = record.Prior?.Length,
    };

    /// <summary>
    /// links_set, links_revert and route_set (P7.8): the panel's pick, the actor's put back or the route switch, refused below 200; then two
    /// frames, and links_get's view with the message. A test may pick only the test collection (MCPTest), never one of the user's.
    /// </summary>
    private JsonNode LinksWrite(JsonObject arguments, string action)
    {
        var index = LookIndex(arguments, true);
        var message = OnFramework(() =>
        {
            if (ActorAppearances.OutOfRange(index) is { } outside)
                throw new ArgumentException(outside);
            var links = session.Links;
            var plugin = String(arguments, "plugin");
            string? problem;
            string done;
            switch (action)
            {
                case "links_set":
                {
                    var pick = String(arguments, "pick") ?? throw new ArgumentException("Give pick: the name or id, or none for back to before.");
                    problem = plugin switch
                    {
                        "collection" => links.SetCollection(index, LinkPick(session.Collections.List(), pick, "Penumbra collection", TestCollection)),
                        "design" => links.SetDesign(index, LinkPick(session.Looks.Designs(), pick, "Glamourer design")),
                        "profile" => links.SetProfile(index, LinkPick(session.Profiles.List(), pick, "Customize+ profile")),
                        _ => throw new ArgumentException("Give plugin: collection, design or profile."),
                    };
                    done = $"Actor {index}: {plugin} {(IsNone(pick) ? "back to before" : pick)}.";
                    break;
                }
                case "links_revert":
                    problem = links.Revert(index, plugin switch
                    {
                        null => null,
                        "glamourer" => LinkPlugin.Glamourer,
                        "customizeplus" => LinkPlugin.CustomizePlus,
                        _ => throw new ArgumentException("plugin: glamourer or customizeplus (default both)."),
                    });
                    done = $"Actor {index}: put back.";
                    break;
                default:
                {
                    var route = String(arguments, "route") switch
                    {
                        "memory" => LookRoute.Memory,
                        "plugins" => LookRoute.Plugins,
                        _ => throw new ArgumentException("Give route: memory or plugins."),
                    };
                    problem = links.SetRoute(index, route);
                    done = $"Actor {index}: route {(route == LookRoute.Plugins ? "plugins" : "memory")}.";
                    break;
                }
            }
            return problem != null ? throw new ArgumentException(problem) : done;
        });
        framework.DelayTicks(2).GetAwaiter().GetResult();
        return OnFramework(() =>
        {
            var node = LinksNode(index);
            node["message"] = message;
            return (JsonNode)node;
        });
    }

    // The test collection the user made for the tests (XIV Bridge's Penumbra.UseTestCollection): the only one a test may put on a spawn.
    private const string TestCollection = "MCPTest";

    private static bool IsNone(string pick) => pick.Equals("none", StringComparison.OrdinalIgnoreCase);

    /// <summary>A pick by id or name (case ignored) from the plugin's list; none is null; <paramref name="only"/> limits it to one name.</summary>
    private static PartnerLink? LinkPick(IReadOnlyList<PartnerLink> list, string pick, string what, string? only = null)
    {
        if (IsNone(pick))
            return null;
        var found = (Guid.TryParse(pick, out var id)
                        ? list.FirstOrDefault(link => link.Id == id)
                        : list.FirstOrDefault(link => string.Equals(link.Name, pick, StringComparison.OrdinalIgnoreCase)))
                    ?? throw new ArgumentException($"There is no {what} '{pick}' (is the plugin loaded?).");
        if (only != null && !string.Equals(found.Name, only, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"A test may put only the {what} {only} on an actor, never one of the user's.");
        return found;
    }

    /// <summary>revert: the Appearance window's Revert on the actor, then up to frames frames waited for its redraw; replies as set.</summary>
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
    /// quick: the Appearance window's quick gear state (state: none, smallclothes, invisible or emperors; <see cref="GearStates"/>) on the actor, one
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
        var (baselines, before, results, held) = OnFramework(() =>
        {
            var taken = session.Appearances.Baseline.Entries.OrderBy(entry => entry.Actor.ObjectIndex).ToList();
            var reads = taken.ToDictionary(entry => entry.Actor.ObjectIndex, entry => session.Appearances.Read(entry.Actor.ObjectIndex));
            // The held values first, as the session's exit runs them.
            var heldResults = session.Holds.Exit(exit);
            return (taken, reads, session.Appearances.Exit(exit), heldResults);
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
                var dataAimed = baseline.DataAimed;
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
                    // DrawData's aim: as first read, or as drawn once our spawn's copied Glamourer look was dropped (LookBaseline.Targets).
                    ["dataMismatch"] = after != null ? NamesNode(after.Data.Diff(baseline.CopiedLookDropped ? after.Drawn : baseline.First.Data) & dataAimed) : null,
                    ["copiedLookDropped"] = baseline.CopiedLookDropped,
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
                ["held"] = new JsonArray([.. held.Select(result => (JsonNode)new JsonObject
                {
                    ["index"] = result.Actor.ObjectIndex,
                    ["address"] = Hex(result.Actor.Address),
                    ["path"] = result.Path,
                    ["written"] = new JsonArray([.. HeldLayout.In(result.Written).Select(field => (JsonNode)field.ToString())]),
                })]),
                ["heldLeft"] = session.Holds.Count,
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
                ["copiedLookDropped"] = baseline.CopiedLookDropped,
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
