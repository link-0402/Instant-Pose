using System.Text.Json;
using System.Text.Json.Nodes;

namespace InstantPose.Game;

/// <summary>A held time: the minute of the Eorzea day (0 to 1439) and the day of the month (1 to 32); the month and year are the game's at apply.</summary>
internal readonly record struct EnvironmentTime(int Minute, int Day);

/// <summary>One named field of an environment section (<see cref="EnvField.Name"/>) and its numbers: one, or three or four for a colour.</summary>
internal sealed record EnvironmentField(string Name, float[] Value);

/// <summary>A switched-on section (one of <see cref="EnvFields.Sections"/>) and every one of its named fields.</summary>
internal sealed record EnvironmentSection(WorldParts Section, IReadOnlyList<EnvironmentField> Fields);

/// <summary>
/// The environment as a plain record (row 136 of the adoption plan; p6-map section 6): the time when it is locked (minute and day), the weather
/// when it is held, each switched-on section's fields by name (<see cref="EnvFields"/>, never the struct's bytes as Ktisis's scenes keep them,
/// so a patch moving a field breaks no record), and whether the water is frozen. Not the house or the festivals: they belong to a place. A part
/// the record lacks (null, a section not listed, water false) is left as it is when the record is applied. No UI state: P8's scene files embed
/// the same JSON.
/// </summary>
internal sealed record EnvironmentRecord(EnvironmentTime? Time, byte? Weather, IReadOnlyList<EnvironmentSection> Sections, bool WaterFrozen)
{
    /// <summary>Whether the record holds any part to apply.</summary>
    public bool HoldsAnything => Time != null || Weather != null || Sections.Count > 0 || WaterFrozen;
}

/// <summary>What an apply did: the parts set (Time, Weather, each section, Water) and a note for each part refused, with why.</summary>
internal sealed record EnvironmentApplied(WorldParts Applied, IReadOnlyList<string> Notes);

/// <summary>
/// <see cref="EnvironmentRecord"/>'s capture, JSON and apply, with no game: the record of what the World editor holds now, written to and read
/// from a <see cref="JsonObject"/> (every number as JSON writes a float, so it round-trips exactly; texture ids as whole numbers), and applied
/// through the World editor's own classes (<see cref="WorldLocks"/>, <see cref="WorldSectionEdits"/>, <see cref="WorldWaterHousing"/>), never by
/// raw writes. A record is refused, with why, for another version, a missing key, a minute outside 0 to 1439, a day outside 1 to 32, weather 0
/// or past 255, a section name that isn't one, a section listed twice, a section without every one of its named fields or with a name it lacks
/// (names exact, as written), or a value its field refuses (<see cref="EnvField.Refusal"/>). The offline tests compile this file.
/// </summary>
internal static class EnvironmentRecords
{
    public const int Version = 1;

    public const string NotGPosing = "Enter GPose to apply an environment. It resets when you leave GPose.";

    private static readonly JsonSerializerOptions TextOptions = new() { WriteIndented = true };

    /// <summary>
    /// The record of the world as held now: the time the lock holds (<paramref name="heldTime"/>, Eorzea seconds, null while unlocked) as its
    /// minute and day, the weather held, the switched-on sections' named fields from the values they hold, and the water freeze.
    /// </summary>
    public static EnvironmentRecord From(long? heldTime, byte? heldWeather, WorldParts sectionsOn, in EnvLayout values, bool waterFrozen)
    {
        var sections = new List<EnvironmentSection>();
        foreach (var section in EnvFields.Sections.Where(section => (sectionsOn & section) != 0))
        {
            var held = values;
            sections.Add(new EnvironmentSection(section, [.. EnvFields.Of(section).Select(field => new EnvironmentField(field.Name, field.Read(held)))]));
        }
        var time = heldTime is { } at ? new EnvironmentTime(EorzeaClock.MinuteOfDay(at), EorzeaClock.DayOfMonth(at)) : (EnvironmentTime?)null;
        return new EnvironmentRecord(time, heldWeather, sections, waterFrozen);
    }

    /// <summary>The record of what the World editor's classes hold now.</summary>
    public static EnvironmentRecord From(WorldLocks locks, WorldSectionEdits sections, WorldWaterHousing water) =>
        From(locks.HeldTime, locks.HeldWeather, sections.On, sections.Values, water.WaterFrozen);

    /// <summary>Why the record can't be written or applied, or null. What <see cref="Read"/> refuses.</summary>
    public static string? Problem(EnvironmentRecord record)
    {
        if (record.Time is { } time)
        {
            if (time.Minute is < 0 or >= EorzeaClock.MinutesPerDay)
                return $"Its minute {time.Minute} isn't 0 to {EorzeaClock.MinutesPerDay - 1}.";
            if (time.Day is < 1 or > EorzeaClock.DaysPerMonth)
                return $"Its day {time.Day} isn't 1 to {EorzeaClock.DaysPerMonth}.";
        }
        if (record.Weather == 0)
            return "Its weather is 0, which is no weather.";
        var seen = WorldParts.None;
        foreach (var section in record.Sections)
        {
            if (!EnvFields.Sections.Contains(section.Section))
                return $"{section.Section} isn't an environment section.";
            var name = EnvFields.Name(section.Section);
            if ((seen & section.Section) != 0)
                return $"It lists {name} twice.";
            seen |= section.Section;
            var fields = EnvFields.Of(section.Section).ToArray();
            foreach (var given in section.Fields)
            {
                if (fields.FirstOrDefault(field => field.Name == given.Name) is not { } field)
                    return $"{name} has no field '{given.Name}': {string.Join(", ", fields.Select(f => f.Name))}.";
                if (field.Refusal(given.Value) is { } why)
                    return $"{name}: {why}";
            }
            if (fields.FirstOrDefault(field => section.Fields.Count(given => given.Name == field.Name) != 1) is { } missing)
                return $"{name}: {missing.Name} is missing or listed twice.";
        }
        return null;
    }

    /// <summary>The record as JSON; the caller checked it (<see cref="Problem"/>), as a non-finite number can't be written.</summary>
    public static JsonObject Write(EnvironmentRecord record)
    {
        var sections = new JsonObject();
        foreach (var section in record.Sections)
        {
            var fields = new JsonObject();
            foreach (var given in section.Fields)
            {
                var texture = EnvFields.Find(section.Section, given.Name)?.Kind == EnvFieldKind.Texture;
                fields[given.Name] = texture ? (JsonNode)(uint)given.Value[0]
                    : given.Value.Length == 1 ? (JsonNode)given.Value[0] : new JsonArray([.. given.Value.Select(value => (JsonNode)value)]);
            }
            sections[EnvFields.Name(section.Section)] = fields;
        }
        return new JsonObject
        {
            ["Version"] = Version,
            ["Time"] = record.Time is { } time ? new JsonObject { ["Minute"] = time.Minute, ["Day"] = time.Day } : null,
            ["Weather"] = record.Weather is { } weather ? (int)weather : null,
            ["Sections"] = sections,
            ["WaterFrozen"] = record.WaterFrozen,
        };
    }

    /// <summary>The record in <paramref name="node"/>, or null with why it can't be read. Every key must be there; Time and Weather may be null.</summary>
    public static EnvironmentRecord? Read(JsonNode? node, out string? problem)
    {
        try
        {
            problem = null;
            if (node is not JsonObject root)
                return Refuse("it isn't a JSON object", out problem);
            var version = CameraRecords.Required(root, "Version").GetValue<int>();
            if (version != Version)
                return Refuse(version > Version ? $"it was saved by a newer version (file version {version}); update the plugin to load it" : $"its file version {version} isn't supported", out problem);
            EnvironmentTime? time = null;
            if (Present(root, "Time") is JsonObject held)
                time = new EnvironmentTime(CameraRecords.Required(held, "Minute").GetValue<int>(), CameraRecords.Required(held, "Day").GetValue<int>());
            else if (root["Time"] != null)
                return Refuse("Time isn't an object or null", out problem);
            int? weatherId = Present(root, "Weather") is { } id ? id.GetValue<int>() : null;
            if (weatherId is < 0 or > byte.MaxValue)
                return Refuse($"its weather {weatherId} isn't 1 to {byte.MaxValue}", out problem);
            var weather = (byte?)weatherId;
            if (CameraRecords.Required(root, "Sections") is not JsonObject sectionsNode)
                return Refuse("Sections isn't an object", out problem);
            var sections = new List<EnvironmentSection>();
            foreach (var (name, fieldsNode) in sectionsNode)
            {
                var section = EnvFields.Sections.FirstOrDefault(each => EnvFields.Name(each) == name);
                if (section == WorldParts.None)
                    return Refuse($"'{name}' isn't a section: {string.Join(", ", EnvFields.Sections.Select(EnvFields.Name))}", out problem);
                if (fieldsNode is not JsonObject fields)
                    return Refuse($"{name} isn't an object", out problem);
                sections.Add(new EnvironmentSection(section, [.. fields.Select(pair => new EnvironmentField(pair.Key, Numbers(pair.Value, $"{name}.{pair.Key}")))]));
            }
            var record = new EnvironmentRecord(time, weather, sections, CameraRecords.Required(root, "WaterFrozen").GetValue<bool>());
            if (Problem(record) is { } why)
                return Refuse(why.TrimEnd('.'), out problem);
            return record;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException or KeyNotFoundException or InvalidDataException or OverflowException or ArgumentException)
        {
            return Refuse(e.Message, out problem);
        }
    }

    /// <summary>
    /// The record as indented JSON text (the clipboard's), or null with why it can't be written. A <paramref name="fog"/> that is on goes with it
    /// under a top-level "Fog" key (<see cref="PostFxRecords.WriteHeightFog"/>, without its debug view, which is each client's own).
    /// </summary>
    public static string? ToText(EnvironmentRecord record, out string? problem, HeightFogSettings? fog = null)
    {
        problem = Problem(record) is { } why ? $"The environment can't be copied: {why}" : null;
        if (problem != null)
            return null;
        var root = Write(record);
        if (fog is { Enabled: true } on)
            root["Fog"] = PostFxRecords.WriteHeightFog(on with { DebugView = HeightFogDebugView.Final });
        return root.ToJsonString(TextOptions);
    }

    /// <summary>The record in <paramref name="text"/> (the clipboard's), or null with why it can't be read.</summary>
    public static EnvironmentRecord? FromText(string text, out string? problem) => FromText(text, out _, out problem);

    /// <summary>
    /// The record in <paramref name="text"/> (the clipboard's) and the fog it holds (null when it has no "Fog", a null one or one that is off), or
    /// null with why it can't be read; a "Fog" that can't be read refuses the whole text.
    /// </summary>
    public static EnvironmentRecord? FromText(string text, out HeightFogSettings? fog, out string? problem)
    {
        fog = null;
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(text);
        }
        catch (JsonException e)
        {
            problem = $"The environment record can't be read: it isn't JSON ({e.Message}).";
            return null;
        }
        if (Read(node, out problem) is not { } record)
            return null;
        if (node is JsonObject root && root["Fog"] is { } fogNode)
        {
            if (fogNode is not JsonObject block)
                return Refuse("Fog isn't an object or null", out problem);
            HeightFogSettings? read;
            string? fogWhy;
            try
            {
                read = PostFxRecords.ReadHeightFog(block, out fogWhy);
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException or InvalidDataException or OverflowException or ArgumentException)
            {
                (read, fogWhy) = (null, e.Message);
            }
            if (read == null)
                return Refuse($"Fog: {fogWhy?.TrimEnd('.')}", out problem);
            fog = read.Enabled ? read with { DebugView = HeightFogDebugView.Final } : null;
        }
        return record;
    }

    /// <summary>
    /// Sets only what the record holds, through the World editor's classes, in this order: a held time locks the time at its minute, then its day
    /// (the month and year the game's or the lock's); a held weather locks it (refused when it isn't one of this zone's weathers); each listed
    /// section is switched on, then its fields set; a frozen water is frozen. Nothing the record lacks is touched or released. A part refused is
    /// left with a note and the rest go on; outside GPose, or a record that isn't sound, nothing is set.
    /// </summary>
    public static EnvironmentApplied Apply(EnvironmentRecord record, bool gposing, WorldLocks locks, WorldSectionEdits sections, WorldWaterHousing water)
    {
        if (Problem(record) is { } bad)
            return new EnvironmentApplied(WorldParts.None, [$"The environment data is invalid: {bad}"]);
        if (!record.HoldsAnything)
            return new EnvironmentApplied(WorldParts.None, []);
        if (!gposing)
            return new EnvironmentApplied(WorldParts.None, [NotGPosing]);
        var applied = WorldParts.None;
        var notes = new List<string>();
        void Part(WorldParts part, string what, string? why)
        {
            if (why == null)
                applied |= part;
            else
                notes.Add($"{what}: {why}");
        }
        if (record.Time is { } time)
            Part(WorldParts.Time, "Time", locks.SetMinute(time.Minute) ?? locks.SetDay(time.Day));
        if (record.Weather is { } weather)
            Part(WorldParts.Weather, "Weather", locks.SetWeather(weather));
        foreach (var section in record.Sections)
        {
            var why = sections.SwitchOn(section.Section);
            foreach (var field in section.Fields)
                why ??= sections.Set(section.Section, field.Name, field.Value);
            Part(section.Section, EnvFields.Title(section.Section), why);
        }
        if (record.WaterFrozen)
            Part(WorldParts.Water, "Water", water.Freeze());
        return new EnvironmentApplied(applied, notes);
    }

    /// <summary>The key's value (null for a JSON null); throws when the key is missing.</summary>
    private static JsonNode? Present(JsonObject node, string name) => node.ContainsKey(name) ? node[name] : throw new InvalidDataException($"{name} is missing");

    /// <summary>A finite number or an array of finite numbers.</summary>
    private static float[] Numbers(JsonNode? node, string name) => node switch
    {
        JsonValue one => [CameraRecords.Finite(one.GetValue<float>(), name)],
        JsonArray many => [.. many.Select(item => CameraRecords.Finite((item ?? throw new InvalidDataException($"{name} holds a null")).GetValue<float>(), name))],
        _ => throw new InvalidDataException($"{name} isn't a number or an array of numbers"),
    };

    private static EnvironmentRecord? Refuse(string why, out string? problem)
    {
        problem = $"The environment record can't be read: {why}.";
        return null;
    }
}
