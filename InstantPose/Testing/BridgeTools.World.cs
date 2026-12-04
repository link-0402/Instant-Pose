using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;

namespace InstantPose.Testing;

/// <summary>
/// The world tool (P6.1, P6.2): the environment's time, weather, sections, housing and festivals as the game holds them, the time and weather
/// locks, the world plan the hooks follow, the baseline (touched parts and their values as found), each world hook and signature scan with
/// where it lands (p6-map open check 1); time and weather set, lock and release through <see cref="WorldLocks"/>, as the World tab does; probe
/// turns the state copy, update and water hooks on for some frames with nothing changed and reports their calls; restore_check reads, runs the
/// exit path GPose end runs, and reads again.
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
                return OnFramework(() => WorldNode(scans, null));
            case "probe":
                return WorldProbe(arguments, scans);
            case "time":
                return OnFramework(() => WorldNode(scans, TimeAction(arguments)));
            case "weather":
                return OnFramework(() => WorldNode(scans, WeatherAction(arguments)));
            case "release_all":
                return OnFramework(() =>
                {
                    var result = session.WorldLocks.ReleaseAll("instantpose_world release_all");
                    return WorldNode(scans, $"Released all world: put back {result.Written}, let go {result.LetGo}, left {result.Dropped}.");
                });
            case "restore_check":
                return OnFramework(() =>
                {
                    var before = WorldRestorable();
                    var result = session.RestoreWorld(WorldExit.GPoseEnded, "restore_check");
                    var after = WorldRestorable();
                    var node = WorldNode(scans, "Ran the world's exit path.");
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
            default:
                throw new ArgumentException($"Unknown action '{action}': get, time, weather, release_all, probe or restore_check.");
        }
    }

    /// <summary>time: lock (at the time shown), set (eorzeaTime, or minute and day, each keeping the rest) or release. Framework thread.</summary>
    private string TimeAction(JsonObject arguments)
    {
        var locks = session.WorldLocks;
        var op = String(arguments, "op") ?? throw new ArgumentException("time: give op, lock, set or release.");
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
                return result == default ? "The weather wasn't locked." : $"Weather released: put back {result.Written}, let go {result.LetGo}, left {result.Dropped}.";
            default:
                throw new ArgumentException($"weather: unknown op '{op}': list, set or release.");
        }
    }

    private static void Refuse(string? problem)
    {
        if (problem != null)
            throw new ArgumentException(problem);
    }

    private static string TimeText(long? time) => time is { } t
        ? $"{t} ({EorzeaClock.Text(EorzeaClock.MinuteOfDay(t))}, day {EorzeaClock.DayOfMonth(t)}, month {EorzeaClock.MonthOfYear(t)}, year {EorzeaClock.YearOf(t)})"
        : "nothing";

    /// <summary>An Eorzea time broken down as the World tab shows it.</summary>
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
            var node = WorldNode(scans, $"Probed the world hooks for {frames} frames.");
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
        var housing = state.Housing();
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
            ["housing"] = state.Housing() is { } house ? HousingNode(house) : null,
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
                ["sections"] = (baseline.Touched & WorldParts.Sections) != 0 ? SectionsNode(baseline.Sections) : null,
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
        .Where(part => part is not (WorldParts.None or WorldParts.Sections or WorldParts.All) && (parts & part) != 0)
        .Select(part => (JsonNode)part.ToString())]);

    private static JsonArray FestivalSlotsNode(WorldFestival[] slots) =>
        new([.. slots.Select(slot => (JsonNode)new JsonObject { ["id"] = slot.Id, ["phase"] = slot.Phase })]);

    private static JsonObject HousingNode(WorldHousing house) => new()
    {
        ["territory"] = Hex(house.Territory),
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
}
