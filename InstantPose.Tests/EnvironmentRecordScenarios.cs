using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The environment record (<see cref="EnvironmentRecords"/>) on a fake game, through the World tab's own classes: every part round-trips
/// through JSON to the same bits (texture ids as whole numbers, sections by name); the capture holds the locked time as its minute and day, the
/// held weather, only the switched-on sections with their held values, and the water freeze; a record that isn't whole or strict is refused
/// with why; an apply sets only what the record holds (an empty record changes nothing, a lacking part is neither set nor released), refuses
/// a weather outside the zone's list alone with a note while the rest is set, sets nothing outside GPose, and a record taken in one place and
/// applied in another gives the same record back.
/// </summary>
internal static class EnvironmentRecordScenarios
{
    public static void Run()
    {
        Scenarios.Run(RoundTrip);
        Scenarios.Run(Capture);
        Scenarios.Run(Refusals);
        Scenarios.Run(ClipboardFog);
        Scenarios.Run(EmptyChangesNothing);
        Scenarios.Run(OnlyWhatItHolds);
        Scenarios.Run(OutOfZoneWeatherAlone);
        Scenarios.Run(NotInGPose);
        Scenarios.Run(ReproducesElsewhere);
    }

    internal const long Clock = 1234 * EorzeaClock.Year + 4 * EorzeaClock.Month + 9 * EorzeaClock.Day + 613 * EorzeaClock.Minute + 17;
    // 8 is in the sheet but not in the fixture's zone list (the in-game black screen of 2026-12-04).
    private static readonly HashSet<byte> Sheet = [2, 3, 4, 7, 8, 50];

    private const float Third = 1f / 3, Tenth = 0.1f, Large = float.MaxValue, Tiny = float.Epsilon;

    /// <summary>A game with a running clock, the override pair, a weather, a zone list and an environment state; every write in order.</summary>
    internal sealed class FakeGame(List<string> log) : IWorldGame
    {
        public long Clock = EnvironmentRecordScenarios.Clock;
        public WorldTime Time = new(0, false);
        public WorldWeather Weather = new(2, 0.5f);
        public byte[] Zone = [2, 3, 4];
        public EnvLayout State = Filled(10);

        public uint Territory { get; set; } = 132;

        public WorldTime? ReadTime() => Time;

        public void WriteTime(WorldTime time)
        {
            log.Add($"time {time.Override} {time.Overridden}");
            Time = time;
        }

        public long? ReadShownTime() => EorzeaClock.Shown(Clock, 0, false, Time);

        public WorldWeather? ReadWeather() => Weather;

        public byte? ReadCurrentWeather() => Weather.Active;

        public void WriteActiveWeather(byte id)
        {
            log.Add($"weather {id}");
            Weather = Weather with { Active = id };
        }

        public byte[] ReadZoneWeathers() => Zone;

        public WorldWeatherPick? ReadWeatherPick() => new WorldWeatherPick(0, 0, 0);

        public void WriteWeatherPick(WorldWeatherPick pick) => log.Add("pick");

        public EnvLayout? ReadSections() => State;

        public void WriteSections(in EnvLayout values, WorldParts sections)
        {
            log.Add($"sections {sections}");
            EnvSections.Copy(ref State, values, sections);
        }

        public WorldHousing? ReadHousing() => null;

        public void WriteBrightness(float target) => log.Add($"brightness {target}");

        public void WriteSsao(bool on) => log.Add($"ssao {on}");

        public WorldFestival[]? ReadFestivals() => null;

        public uint? ReadFestivalStatus() => null;

        public void SetFestivals(WorldFestival[] slots) => log.Add("festivals");

        public void QueueFestivals(WorldFestival[] slots) => log.Add("festivals queued");
    }

    /// <summary>The game, the plan the hooks would follow, the baseline (its let go clears the plan), and the World tab's classes.</summary>
    internal sealed class Fixture
    {
        public readonly List<string> Log = [];
        public readonly FakeGame Game;
        public readonly WorldBaseline Baseline;
        public readonly WorldLocks Locks;
        public readonly WorldSectionEdits Sections;
        public readonly WorldWaterHousing Water;
        public WorldPlan Plan = WorldPlan.None;
        public bool GPosing = true;

        public Fixture()
        {
            Game = new FakeGame(Log);
            Baseline = new WorldBaseline(Game, () => Apply(WorldPlan.None), () => GPosing, null);
            Locks = new WorldLocks(Game, Baseline, () => Plan, Apply, () => GPosing, Sheet.Contains);
            Sections = new WorldSectionEdits(Baseline, () => Plan, Apply, () => GPosing);
            Water = new WorldWaterHousing(Game, Baseline, () => Plan, Apply, () => GPosing, () => null, () => null);
        }

        private void Apply(WorldPlan next)
        {
            Log.Add("plan");
            Plan = next;
        }

        public EnvironmentRecord Now => EnvironmentRecords.From(Locks, Sections, Water);

        public EnvironmentApplied Paste(EnvironmentRecord record) => EnvironmentRecords.Apply(record, GPosing, Locks, Sections, Water);
    }

    /// <summary>A layout with every named field set to its own value from <paramref name="seed"/> (texture ids whole).</summary>
    internal static EnvLayout Filled(float seed)
    {
        var layout = default(EnvLayout);
        var i = 0;
        foreach (var field in EnvFields.All)
        {
            i++;
            float[] value = field.Kind == EnvFieldKind.Texture ? [MathF.Floor(seed) + i] : [.. Enumerable.Range(0, field.Width).Select(k => seed + i * Third + k * Tenth)];
            field.Write(ref layout, value);
        }
        return layout;
    }

    private static bool Bits(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    /// <summary>Two records equal part for part, each number to the bit, sections and fields in the same order.</summary>
    private static bool SameBits(EnvironmentRecord a, EnvironmentRecord b) =>
        a.Time == b.Time && a.Weather == b.Weather && a.WaterFrozen == b.WaterFrozen && a.Sections.Count == b.Sections.Count &&
        a.Sections.Zip(b.Sections).All(pair => pair.First.Section == pair.Second.Section && pair.First.Fields.Count == pair.Second.Fields.Count &&
            pair.First.Fields.Zip(pair.Second.Fields).All(field => field.First.Name == field.Second.Name && field.First.Value.Length == field.Second.Value.Length &&
                field.First.Value.Zip(field.Second.Value).All(value => Bits(value.First, value.Second))));

    private static string Text(EnvironmentRecord record) => EnvironmentRecords.Write(record).ToJsonString();

    private static EnvironmentRecord? Through(EnvironmentRecord record, out string? problem) =>
        EnvironmentRecords.Read(JsonNode.Parse(Text(record)), out problem);

    /// <summary>Every section on, every field from a filled layout with the awkward floats put into some.</summary>
    private static EnvironmentRecord Full()
    {
        var layout = Filled(3);
        EnvFields.Find(WorldParts.Fog, "distance")!.Write(ref layout, [Large]);
        EnvFields.Find(WorldParts.Fog, "color")!.Write(ref layout, [Third, -0f, Tiny, -Tenth]);
        EnvFields.Find(WorldParts.Wind, "speed")!.Write(ref layout, [-0f]);
        EnvFields.Find(WorldParts.Sky, "skyId")!.Write(ref layout, [999]);
        return EnvironmentRecords.From(Clock, 7, WorldParts.Sections, layout, true);
    }

    static void RoundTrip()
    {
        var full = Full();
        var back = Through(full, out var problem);
        Assertions.Check(problem == null && back != null && SameBits(full, back), $"record: the time, weather, every section's every field and the water read back to the bit ({problem})");
        Assertions.Check(back != null && Text(back) == Text(full), "record: written again, the same text");
        var empty = new EnvironmentRecord(null, null, [], false);
        Assertions.Check(Through(empty, out _) is { } none && SameBits(empty, none) && !none.HoldsAnything, "record: a record holding nothing reads back as such");
        var json = EnvironmentRecords.Write(full);
        Assertions.Check((int)json["Version"]! == EnvironmentRecords.Version && json["Sections"]!.AsObject().Select(pair => pair.Key).SequenceEqual(EnvFields.Sections.Select(EnvFields.Name)) &&
                         json["Sections"]!["sky"]!["skyId"]!.ToJsonString() == "999" && json["Sections"]!["fog"]!["color"] is JsonArray { Count: 4 } &&
                         json["Time"]!["Minute"]!.GetValue<int>() == 613 && json["Time"]!["Day"]!.GetValue<int>() == 10 && (int)json["Weather"]! == 7,
            "record: sections and fields by name, texture ids whole numbers, colours arrays, the time as minute and day");
        Assertions.Check(Text(empty).Contains("\"Time\":null") && Text(empty).Contains("\"Weather\":null"), "record: a time or weather not held is written as null");
    }

    static void Capture()
    {
        var f = new Fixture();
        Assertions.Check(!f.Now.HoldsAnything && f.Now.Time == null && f.Now.Weather == null && f.Now.Sections.Count == 0 && !f.Now.WaterFrozen,
            "capture: nothing held, nothing in the record");
        var held = Clock + 5 * EorzeaClock.Day;
        f.Locks.SetTime(held);
        f.Locks.SetWeather(3);
        f.Sections.SwitchOn(WorldParts.Fog | WorldParts.Sky);
        f.Sections.Set(WorldParts.Fog, "distance", [42]);
        f.Water.Freeze();
        var record = f.Now;
        Assertions.Check(record.Time == new EnvironmentTime(EorzeaClock.MinuteOfDay(held), EorzeaClock.DayOfMonth(held)) && record.Weather == 3 && record.WaterFrozen,
            "capture: the locked time as its minute and day, the held weather, the water frozen");
        var fog = record.Sections.Count == 2 ? record.Sections[1] : null;
        Assertions.Check(record.Sections.Select(section => section.Section).SequenceEqual([WorldParts.Sky, WorldParts.Fog]) &&
                         fog!.Fields.Select(field => field.Name).SequenceEqual(EnvFields.Of(WorldParts.Fog).Select(field => field.Name)) &&
                         fog.Fields.Single(field => field.Name == "distance").Value.SequenceEqual([42f]) &&
                         fog.Fields.Single(field => field.Name == "thickness").Value.SequenceEqual(EnvFields.Find(WorldParts.Fog, "thickness")!.Read(Filled(10))),
            "capture: only the switched-on sections, in the tab's order, every named field from the values they hold");
        Assertions.Check(EnvironmentRecords.Problem(record) == null, "capture: a sound record");
        var odd = EnvironmentRecords.From(null, null, WorldParts.Fog, Filled(1), false);
        var nan = Filled(1);
        EnvFields.Find(WorldParts.Fog, "opacity")!.Write(ref nan, [float.NaN]);
        Assertions.Check(EnvironmentRecords.Problem(odd) == null && EnvironmentRecords.Problem(EnvironmentRecords.From(null, null, WorldParts.Fog, nan, false)) != null &&
                         EnvironmentRecords.ToText(EnvironmentRecords.From(null, null, WorldParts.Fog, nan, false), out var why) == null && why != null,
            "capture: a value the game holds that a record can't (NaN) is refused before it is written");
    }

    static void Refusals()
    {
        string? Problem(Action<JsonObject> spoil)
        {
            var json = EnvironmentRecords.Write(Full());
            spoil(json);
            return EnvironmentRecords.Read(JsonNode.Parse(json.ToJsonString()), out var problem) == null ? problem : null;
        }
        JsonObject Fog(JsonObject json) => json["Sections"]!["fog"]!.AsObject();
        Assertions.Check(Problem(json => json["Version"] = 2)?.Contains("newer") == true && Problem(json => json["Version"] = 0) != null, "refused: a newer version, or version 0");
        Assertions.Check(Problem(json => json.Remove("Time")) != null && Problem(json => json.Remove("Weather")) != null && Problem(json => json.Remove("Sections")) != null &&
                         Problem(json => json.Remove("WaterFrozen")) != null && Problem(json => json.Remove("Version")) != null,
            "refused: a missing key (a time or weather not held is null, never left out)");
        Assertions.Check(Problem(json => json["Time"]!["Minute"] = 1440) != null && Problem(json => json["Time"]!["Minute"] = -1) != null &&
                         Problem(json => json["Time"]!["Day"] = 0) != null && Problem(json => json["Time"]!["Day"] = 33) != null &&
                         Problem(json => json["Time"]!.AsObject().Remove("Day")) != null && Problem(json => json["Time"] = 600) != null,
            "refused: a minute outside 0 to 1439, a day outside 1 to 32, a time without its day or that isn't an object");
        Assertions.Check(Problem(json => json["Weather"] = 0) != null && Problem(json => json["Weather"] = 256)?.Contains("isn't 1 to 255") == true &&
                         Problem(json => json["Weather"] = -1) != null && Problem(json => json["Weather"] = "3") != null,
            "refused: weather 0, past 255, below 0, or not a number");
        Assertions.Check(Problem(json => json["Sections"]!.AsObject().Add("sun", new JsonObject()))?.Contains("'sun' isn't a section") == true &&
                         Problem(json => { var fog = Fog(json); json["Sections"]!.AsObject().Remove("fog"); json["Sections"]!.AsObject().Add("Fog", fog); }) != null &&
                         Problem(json => json["Sections"] = new JsonArray()) != null && Problem(json => json["Sections"]!["fog"] = 1) != null,
            "refused: a section name that isn't one (exact, as written), Sections or a section that isn't an object");
        Assertions.Check(Problem(json => Fog(json).Add("colour", 1))?.Contains("no field 'colour'") == true &&
                         Problem(json => { var color = Fog(json)["color"]!.DeepClone(); Fog(json).Remove("color"); Fog(json).Add("Color", color); })?.Contains("no field 'Color'") == true,
            "refused: an unknown section field name, and a field name of another case");
        Assertions.Check(Problem(json => Fog(json).Remove("distance"))?.Contains("distance is missing") == true, "refused: a section without one of its fields");
        Assertions.Check(Problem(json => Fog(json)["color"] = new JsonArray(1, 2, 3)) != null && Problem(json => Fog(json)["distance"] = new JsonArray(1, 2)) != null,
            "refused: a colour or number of the wrong width");
        Assertions.Check(Problem(json => Fog(json)["distance"] = JsonNode.Parse("1e39")) != null && Problem(json => Fog(json)["distance"] = "NaN") != null &&
                         Problem(json => Fog(json)["color"] = new JsonArray(1, 2, null, 4)) != null,
            "refused: a number that isn't finite, isn't one, or a null in a colour");
        Assertions.Check(Problem(json => json["Sections"]!["sky"]!["skyId"] = 1000) != null && Problem(json => json["Sections"]!["sky"]!["skyId"] = 1.5) != null,
            "refused: a texture id past 999 or not whole");
        Assertions.Check(Problem(json => json["WaterFrozen"] = "yes") != null && EnvironmentRecords.Read(new JsonArray(), out _) == null &&
                         EnvironmentRecords.FromText("not json", out var text) == null && text?.Contains("isn't JSON") == true,
            "refused: a water switch that isn't true or false, something that isn't an object, text that isn't JSON");
        Assertions.Check(Problem(_ => { }) == null, "refused: nothing, when nothing is spoilt");
        var repeated = Text(Full()).Replace("\"WaterFrozen\":true", "\"WaterFrozen\":true,\"WaterFrozen\":false");
        Assertions.Check(EnvironmentRecords.FromText(repeated, out var twice) == null && twice != null && EnvironmentRecords.FromText("""{"Version":1,"Version":1}""", out _) == null,
            "refused: pasted text with a key given twice, said rather than thrown");
        var fog =Full().Sections.Single(section => section.Section == WorldParts.Fog);
        Assertions.Check(EnvironmentRecords.Problem(new EnvironmentRecord(null, null, [fog, fog], false))?.Contains("twice") == true &&
                         EnvironmentRecords.Problem(new EnvironmentRecord(null, null, [fog with { Section = WorldParts.Water }], false))?.Contains("isn't an environment section") == true &&
                         EnvironmentRecords.Problem(new EnvironmentRecord(null, null, [fog with { Fields = [.. fog.Fields, fog.Fields[0]] }], false)) != null,
            "refused: a record made in code with a section twice, a part that isn't a section, or a field twice");
    }

    /// <summary>
    /// The clipboard's height fog: a fog that is on goes with the record under "Fog" without its debug view and reads back the same; a fog that
    /// is off, none, or a null Fog gives none; the record alone (a fog-only copy) round-trips; the one-out overload still reads text with fog;
    /// an unreadable Fog refuses the text.
    /// </summary>
    private static void ClipboardFog()
    {
        var mist = HeightFogSettings.Default with { Enabled = true, Density = 0.2f, FloorY = 12.5f, DebugView = HeightFogDebugView.FogOnly };
        var text = EnvironmentRecords.ToText(Full(), out var why, mist);
        var node = JsonNode.Parse(text!)!.AsObject();
        Assertions.Check(why == null && node["Fog"] is JsonObject block && (string?)block["DebugView"] == nameof(HeightFogDebugView.Final),
            "clipboard: a fog that is on is copied with the record, without your debug view");
        var back = EnvironmentRecords.FromText(text!, out var fog, out var problem);
        Assertions.Check(problem == null && back != null && Text(back) == Text(Full()) && fog == (mist with { DebugView = HeightFogDebugView.Final }).Sanitize(),
            "clipboard: the record and the fog read back the same");
        Assertions.Check(EnvironmentRecords.FromText(text!, out var oneOut) != null && oneOut == null, "clipboard: the record-only read still takes text with fog");
        var off = EnvironmentRecords.ToText(Full(), out _, mist with { Enabled = false });
        Assertions.Check(!JsonNode.Parse(off!)!.AsObject().ContainsKey("Fog") && !JsonNode.Parse(EnvironmentRecords.ToText(Full(), out _)!)!.AsObject().ContainsKey("Fog"),
            "clipboard: a fog that is off, or none, isn't copied");
        Assertions.Check(EnvironmentRecords.FromText(off!, out var none, out _) != null && none == null, "clipboard: text without fog gives no fog");
        node["Fog"] = null;
        Assertions.Check(EnvironmentRecords.FromText(node.ToJsonString(), out var nulled, out _) != null && nulled == null, "clipboard: a null Fog gives no fog");
        var empty = new EnvironmentRecord(null, null, [], false);
        var fogOnly = EnvironmentRecords.ToText(empty, out _, mist);
        Assertions.Check(EnvironmentRecords.FromText(fogOnly!, out var only, out _) is { HoldsAnything: false } && only?.Enabled == true,
            "clipboard: a fog-only copy holds no environment part and the fog");
        node["Fog"] = "thick";
        var notObject = EnvironmentRecords.FromText(node.ToJsonString(), out _, out var notObjectWhy);
        node["Fog"] = JsonNode.Parse("""{"Enabled":true,"DebugView":"Sideways"}""");
        var badView = EnvironmentRecords.FromText(node.ToJsonString(), out _, out var badViewWhy);
        Assertions.Check(notObject == null && notObjectWhy?.Contains("Fog") == true && badView == null && badViewWhy?.Contains("Fog") == true,
            "clipboard: a Fog that isn't an object, or can't be read, refuses the text");
    }

    /// <summary>A locked, held, switched-on and frozen world: the time, weather 2, fog with distance 5 and the water.</summary>
    internal static Fixture Busy()
    {
        var f = new Fixture();
        f.Locks.SetTime(Clock);
        f.Locks.SetWeather(2);
        f.Sections.SwitchOn(WorldParts.Fog);
        f.Sections.Set(WorldParts.Fog, "distance", [5]);
        f.Water.Freeze();
        return f;
    }

    static void EmptyChangesNothing()
    {
        var f = Busy();
        var before = (f.Log.Count, f.Plan, f.Baseline.Touched, Text(f.Now));
        var applied = f.Paste(new EnvironmentRecord(null, null, [], false));
        Assertions.Check(applied.Applied == WorldParts.None && applied.Notes.Count == 0 && (f.Log.Count, f.Plan, f.Baseline.Touched, Text(f.Now)) == before,
            "apply: an empty record (no time, no weather, no section, water false) neither sets nor releases anything");
    }

    static void OnlyWhatItHolds()
    {
        var f = Busy();
        var applied = f.Paste(new EnvironmentRecord(null, 4, [], false));
        Assertions.Check(applied.Applied == WorldParts.Weather && f.Locks.HeldWeather == 4 && f.Locks.HeldTime == Clock && f.Sections.On == WorldParts.Fog &&
                         EnvFields.Find(WorldParts.Fog, "distance")!.Read(f.Sections.Values)[0] == 5 && f.Water.WaterFrozen,
            "apply: a weather alone changes the weather; the locked time, the fog and the frozen water stay");

        var sky = new EnvironmentSection(WorldParts.Sky, [new EnvironmentField("skyId", [42])]);
        applied = f.Paste(new EnvironmentRecord(null, null, [sky], false));
        Assertions.Check(applied.Applied == WorldParts.Sky && f.Sections.On == (WorldParts.Fog | WorldParts.Sky) && f.Sections.Values.SkyId == 42 &&
                         EnvFields.Find(WorldParts.Fog, "distance")!.Read(f.Sections.Values)[0] == 5,
            "apply: a section is switched on with its fields; a section on already and not in the record stays as it was");

        var g = new Fixture();
        applied = g.Paste(new EnvironmentRecord(new EnvironmentTime(100, 20), null, [], false));
        Assertions.Check(applied.Applied == WorldParts.Time && g.Locks.HeldTime == EorzeaClock.WithDay(EorzeaClock.WithMinute(Clock, 100), 20) &&
                         !g.Locks.WeatherLocked && g.Sections.On == WorldParts.None && !g.Water.WaterFrozen && (g.Baseline.Touched & ~WorldParts.Time) == WorldParts.None,
            "apply: a time alone locks the time at its minute and day, keeping the month and year; nothing else is touched");

        var h = new Fixture();
        h.Water.Freeze();
        h.Paste(new EnvironmentRecord(new EnvironmentTime(0, 1), null, [], false));
        Assertions.Check(h.Water.WaterFrozen, "apply: water false in a record never unfreezes the water");
        Assertions.Check(h.Paste(new EnvironmentRecord(new EnvironmentTime(2000, 1), 3, [], true)) is { Applied: WorldParts.None, Notes.Count: 1 } && !h.Locks.WeatherLocked,
            "apply: a record that isn't sound sets nothing");
    }

    static void OutOfZoneWeatherAlone()
    {
        var f = new Fixture();
        var fog = Full().Sections.Single(section => section.Section == WorldParts.Fog);
        var applied = f.Paste(new EnvironmentRecord(new EnvironmentTime(600, 3), 8, [fog], true));
        Assertions.Check(applied.Applied == (WorldParts.Time | WorldParts.Fog | WorldParts.Water) && applied.Notes.Count == 1 &&
                         applied.Notes[0].StartsWith("Weather:", StringComparison.Ordinal) && applied.Notes[0].Contains("isn't available in this zone"),
            "apply: a weather outside this zone's list is refused alone, with a note; the time, the fog and the water are set");
        Assertions.Check(!f.Locks.WeatherLocked && f.Plan.Weather == null && f.Locks.TimeLocked && f.Water.WaterFrozen &&
                         SameBits(f.Now with { Time = null, WaterFrozen = false }, new EnvironmentRecord(null, null, [fog], false)),
            "apply: the weather untouched, the fog holding the record's values to the bit");
    }

    static void NotInGPose()
    {
        var f = new Fixture { GPosing = false };
        var applied = f.Paste(Full());
        Assertions.Check(applied.Applied == WorldParts.None && applied.Notes.SequenceEqual([EnvironmentRecords.NotGPosing]) && f.Log.Count == 0 &&
                         f.Baseline.Touched == WorldParts.None,
            "apply: outside GPose nothing is set or touched, one note says why");
    }

    static void ReproducesElsewhere()
    {
        var here = Busy();
        here.Sections.SwitchOn(WorldParts.Wind);
        here.Sections.Set(WorldParts.Wind, "speed", [Third]);
        var record = EnvironmentRecords.Read(JsonNode.Parse(Text(here.Now)), out _)!;
        var there = new Fixture();
        there.Game.Territory = 401;
        there.Game.Zone = [2, 9];
        there.Game.Clock = Clock + 3 * EorzeaClock.Month + 7 * EorzeaClock.Day;
        there.Game.State = Filled(77);
        var applied = there.Paste(record);
        Assertions.Check(applied.Applied == (WorldParts.Time | WorldParts.Weather | WorldParts.Fog | WorldParts.Wind | WorldParts.Water) && applied.Notes.Count == 0 &&
                         SameBits(there.Now, record) && Text(there.Now) == Text(here.Now),
            "apply: a record taken in one place and applied in another (another zone, clock and environment) gives the same record back");
        Assertions.Check(EorzeaClock.MonthOfYear(there.Locks.HeldTime!.Value) == EorzeaClock.MonthOfYear(there.Game.Clock), "apply: the month there is kept");
    }
}
