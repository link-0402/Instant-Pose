using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace InstantPose.Game;

/// <summary>
/// A <c>.chara</c> file as read (p7-map row P7.7, section 4): the look it gives (<see cref="Look"/>, meaningful only for the parts in
/// <see cref="Present"/>; the rest 0), the shader colours it holds by the buffer slot they go to (<see cref="Held"/>), and the nickname Ktisis
/// writes. The model id is always present (both writers always write it, 0 for a player race); the glasses are the first glasses slot alone;
/// the toggles are never in a file.
/// </summary>
internal sealed record CharaFile(ActorLook Look, LookFields Present, IReadOnlyDictionary<HeldField, Vector4> Held, string? Nickname = null);

/// <summary>
/// Anamnesis's <c>.chara</c> JSON (MIT; the format both Brio and Ktisis read), read and written with no file and no game: the fields after Brio's
/// <c>Files/AnamnesisCharaFile.cs</c> (lines 36 to 95, GPL-3.0) and Ktisis's <c>Data/Files/CharaFile.cs</c> (lines 29 to 77, GPL-3.0). The
/// customize bytes by Anamnesis's names in <see cref="ActorLook.CustomizeNames"/>' order (<c>EnableHighlights</c> is byte 7's 0x80, <c>Highlights</c>
/// the highlight colour, byte 11); the gear by slot (<c>RightRing</c> is <c>RFinger</c>, slot 8); a gear piece's <c>ModelBase</c> is its id,
/// a weapon's <c>ModelSet</c> its id and <c>ModelBase</c> its type. The variants both write are read: enums as names (case ignored, and
/// Ktisis's other spellings: Lalafell, SunSeeker, MoonKeeper, Helion, Lost, Legacy) or numbers (an undefined value, such as race 0, is written
/// as a number), the facial features as flag names joined by commas, nullable fields absent or null (Ktisis), Brio's dyes as bytes and
/// Ktisis's weapon dyes as numbers (both 0 to 255), the glasses as <c>{"GlassesId": n}</c> or Brio's older bare number, vectors as
/// <c>"x, y, z"</c> with or without the space. Brio's shader colours (<c>BrioHuman.ShaderParams</c>, as stored, squared) go to the buffer slot
/// Brio reads them from: <c>RightEyeColor</c> is at +0x40 (<see cref="HeldField.LeftEyeColor"/>, ClientStructs' <c>LeftColor</c>) and
/// <c>LeftEyeColor</c> at +0x50; <c>MuscleTone</c>, which Brio always writes, counts only with a colour (Brio's
/// <c>IsExtendedAppearanceValid</c>). A file whose race is 0 has no player-race customize or colours (a monster's model). Refused, with why:
/// more than <see cref="MaximumBytes"/>, a key repeated in an object, race 0 with model 0 (Brio's check for an empty file), a number out of
/// its field's range (race and tribe 0 to 8 and 0 to 16, gender 0 or 1, the transparency 0 to 1), an unknown name, a non-finite number. Written in
/// Brio's shape with Ktisis's header, so both read every field back; a field the file doesn't have is left out, never null. The offline tests
/// compile this file.
/// </summary>
internal static class CharaFiles
{
    public const string Extension = ".chara";

    /// <summary>Larger files are refused: Brio's library may embed a picture, and that stays far below this.</summary>
    public const int MaximumBytes = 16 * 1024 * 1024;

    public const string TypeName = "Instant Pose Character File";

    /// <summary>Ktisis's <c>CurrentVersion</c>; read, not checked (neither plugin checks it).</summary>
    public const int FileVersion = 1;

    /// <summary>Anamnesis's name for each customize byte, by index.</summary>
    public static readonly string[] CustomizeKeys =
    [
        "Race", "Gender", "Age", "Height", "Tribe", "Head", "Hair", "EnableHighlights", "Skintone", "REyeColor", "HairTone", "Highlights",
        "FacialFeatures", "LimbalEyes", "Eyebrows", "LEyeColor", "Eyes", "Nose", "Jaw", "Mouth", "LipsToneFurPattern", "EarMuscleTailSize",
        "TailEarsType", "Bust", "FacePaint", "FacePaintColor",
    ];

    /// <summary>Anamnesis's name for each gear slot, by slot.</summary>
    public static readonly string[] GearKeys = ["HeadGear", "Body", "Hands", "Legs", "Feet", "Ears", "Neck", "Wrists", "RightRing", "LeftRing"];

    public static readonly string[] WeaponKeys = ["MainHand", "OffHand"];

    /// <summary>Brio's shader colour names and the held field of the buffer slot each is read from and written to.</summary>
    public static readonly (string Key, HeldField Field)[] ColourKeys =
    [
        ("SkinColor", HeldField.SkinColor), ("MouthColor", HeldField.LipColor), ("HairColor", HeldField.HairColor), ("HairHighlight", HeldField.HighlightsColor),
        ("RightEyeColor", HeldField.LeftEyeColor), ("LeftEyeColor", HeldField.RightEyeColor), ("LimbalRingColor", HeldField.FeatureColor),
    ];

    public const string MuscleKey = "MuscleTone";

    // Brio's slot order when writing: the left ring before the right.
    private static readonly int[] WriteOrder = [0, 1, 2, 3, 4, 5, 6, 7, 9, 8];

    private static readonly string?[] Races = [null, "Hyur", "Elezen", "Lalafel", "Miqote", "Roegadyn", "AuRa", "Hrothgar", "Viera"];

    private static readonly string?[] Tribes =
    [
        null, "Midlander", "Highlander", "Wildwood", "Duskwight", "Plainsfolk", "Dunesfolk", "SeekerOfTheSun", "KeeperOfTheMoon", "SeaWolf", "Hellsguard",
        "Raen", "Xaela", "Helions", "TheLost", "Rava", "Veena",
    ];

    private static readonly string?[] Genders = ["Masculine", "Feminine"];

    private static readonly string?[] Ages = [null, "Normal", null, "Old", "Young"];

    private static readonly string[] Features = ["First", "Second", "Third", "Fourth", "Fifth", "Sixth", "Seventh", "LegacyTattoo"];

    // Ktisis's own enums' spellings (Structs/Characters/CustomizeContainer.cs), read as well.
    private static readonly Dictionary<string, byte> RaceAliases = new(StringComparer.OrdinalIgnoreCase) { ["Lalafell"] = 3 };

    private static readonly Dictionary<string, byte> TribeAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SunSeeker"] = 7, ["MoonKeeper"] = 8, ["Helion"] = 13, ["Lost"] = 14,
    };

    private static readonly Dictionary<string, byte> FeatureAliases = new(StringComparer.OrdinalIgnoreCase) { ["Legacy"] = 128, ["None"] = 0 };

    /// <summary>The parts an export writes: the whole drawn look but the toggles and the second glasses.</summary>
    public const LookFields Exported = LookFields.Customize | LookFields.Gear | LookFields.Weapons | (LookFields)(1UL << LookBits.Glasses) | LookFields.ModelId
                                       | LookFields.Alpha;

    /// <summary>
    /// The file an export writes for a look: <see cref="Exported"/> of <paramref name="drawn"/>, the shader colours given (Brio's: every colour
    /// when one is held, as read now) and the nickname (Ktisis's: the actor's name).
    /// </summary>
    public static CharaFile From(ActorLook drawn, IReadOnlyDictionary<HeldField, Vector4> colours, string? nickname) =>
        new(drawn, Exported, new Dictionary<HeldField, Vector4>(colours), string.IsNullOrWhiteSpace(nickname) ? null : nickname.Trim());

    /// <summary>The file in <paramref name="bytes"/>, or null with why it can't be read.</summary>
    public static CharaFile? Read(byte[] bytes, out string? problem)
    {
        if (bytes.Length > MaximumBytes)
            return Refuse($"it is larger than {MaximumBytes / (1024 * 1024)} MB", out problem);
        // Some tools write a byte order mark, which the JSON reader doesn't skip.
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        try
        {
            using var document = JsonDocument.Parse(bytes.AsMemory(start),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return Parse(document.RootElement, out problem);
        }
        catch (JsonException e)
        {
            return Refuse($"it isn't JSON ({e.Message})", out problem);
        }
        // A repeated key throws ArgumentException from the dictionary it is read into; text that isn't UTF-8 inside a string
        // InvalidOperationException.
        catch (Exception e) when (e is InvalidDataException or FormatException or InvalidOperationException or OverflowException or ArgumentException)
        {
            return Refuse(e.Message.TrimEnd('.'), out problem);
        }
    }

    private static CharaFile Parse(JsonElement root, out string? problem)
    {
        problem = null;
        var props = Properties(root, "the file");
        var customize = new byte[ActorLook.CustomizeSize];
        var present = LookFields.ModelId;
        for (var i = 0; i < ActorLook.CustomizeSize; i++)
        {
            if (Value(props, CustomizeKeys[i]) is not { } element)
                continue;
            customize[i] = CustomizeByte(i, element);
            present |= LookBits.CustomizeByte(i);
        }
        var model = Value(props, "ModelType") is { } modelType ? (int)Integer(modelType, "ModelType", 0, int.MaxValue) : 0;
        var gear = new LookGear[ActorLook.GearSlots];
        for (var slot = 0; slot < ActorLook.GearSlots; slot++)
        {
            if (Value(props, GearKeys[slot]) is not { } element)
                continue;
            gear[slot] = Item(element, GearKeys[slot]);
            present |= LookBits.GearSlot(slot);
        }
        var weapons = new LookWeapon[ActorLook.WeaponSlots];
        for (var slot = 0; slot < ActorLook.WeaponSlots; slot++)
        {
            if (Value(props, WeaponKeys[slot]) is not { } element)
                continue;
            weapons[slot] = Weapon(element, WeaponKeys[slot]);
            present |= LookBits.WeaponSlot(slot);
        }
        var glasses = new ushort[ActorLook.GlassesSlots];
        if (Value(props, "Glasses") is { } glassesElement)
        {
            glasses[0] = Glasses(glassesElement);
            present |= LookBits.GlassesSlot(0);
        }
        var alpha = 1f;
        if (Value(props, "Transparency") is { } transparency)
        {
            alpha = Number(transparency, "Transparency");
            if (alpha is < 0 or > 1)
                throw new InvalidDataException($"Transparency {alpha.ToString(CultureInfo.InvariantCulture)} isn't 0 to 1");
            present |= LookFields.Alpha;
        }
        var race = customize[ActorLook.Race];
        if (race == 0 && model == 0)
            throw new InvalidDataException("it has no race or model, so it holds no character");
        var held = new Dictionary<HeldField, Vector4>();
        foreach (var (key, field) in ColourKeys)
            if (Value(props, key) is { } element)
                held[field] = Colour(element, key, HeldLayout.Components(field));
        if (held.Count > 0 && Value(props, MuscleKey) is { } muscle)
            held[HeldField.MuscleTone] = new Vector4(Number(muscle, MuscleKey), 0, 0, 0);
        if (race == 0)
        {
            // A monster's model: its customize bytes and colours mean nothing.
            present &= ~LookFields.Customize;
            held.Clear();
        }
        var nickname = Value(props, "Nickname") is { ValueKind: JsonValueKind.String } named ? named.GetString() : null;
        var look = new ActorLook
        {
            Customize = customize,
            Gear = gear,
            Weapons = weapons,
            Glasses = glasses,
            ModelId = model,
            Alpha = alpha,
        };
        return new CharaFile(look, present, held, string.IsNullOrWhiteSpace(nickname) ? null : nickname.Trim());
    }

    /// <summary>The file as JSON text: Brio's field shape and order after Ktisis's header, only the parts the file has.</summary>
    public static string Write(CharaFile file)
    {
        var look = file.Look;
        bool Has(LookFields field) => (file.Present & field) == field;
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();
            writer.WriteString("FileExtension", Extension);
            writer.WriteString("TypeName", TypeName);
            writer.WriteNumber("FileVersion", FileVersion);
            if (file.Nickname != null)
                writer.WriteString("Nickname", file.Nickname);
            writer.WriteNumber("ModelType", look.ModelId);
            for (var i = 0; i < ActorLook.CustomizeSize; i++)
                if (Has(LookBits.CustomizeByte(i)))
                    WriteCustomize(writer, i, look.Customize[i]);
            for (var slot = 0; slot < ActorLook.WeaponSlots; slot++)
            {
                if (!Has(LookBits.WeaponSlot(slot)))
                    continue;
                var weapon = look.Weapons[slot];
                writer.WriteStartObject(WeaponKeys[slot]);
                // Anamnesis's weapon tint and scale: neither plugin reads them; the values that change nothing.
                writer.WriteString("Color", "1, 1, 1");
                writer.WriteString("Scale", "1, 1, 1");
                writer.WriteNumber("ModelSet", weapon.Id);
                writer.WriteNumber("ModelBase", weapon.Type);
                writer.WriteNumber("ModelVariant", weapon.Variant);
                writer.WriteNumber("DyeId", weapon.Stain0);
                writer.WriteNumber("DyeId2", weapon.Stain1);
                writer.WriteEndObject();
            }
            foreach (var slot in WriteOrder)
            {
                if (!Has(LookBits.GearSlot(slot)))
                    continue;
                var gear = look.Gear[slot];
                writer.WriteStartObject(GearKeys[slot]);
                writer.WriteNumber("ModelBase", gear.Id);
                writer.WriteNumber("ModelVariant", gear.Variant);
                writer.WriteNumber("DyeId", gear.Stain0);
                writer.WriteNumber("DyeId2", gear.Stain1);
                writer.WriteEndObject();
            }
            if (Has(LookBits.GlassesSlot(0)))
            {
                writer.WriteStartObject("Glasses");
                writer.WriteNumber("GlassesId", look.Glasses[0]);
                writer.WriteEndObject();
            }
            if (Has(LookFields.Alpha))
                writer.WriteNumber("Transparency", look.Alpha);
            if (file.Held.TryGetValue(HeldField.MuscleTone, out var muscle))
                writer.WriteNumber(MuscleKey, muscle.X);
            foreach (var (key, field) in ColourKeys)
                if (file.Held.TryGetValue(field, out var colour))
                    writer.WriteString(key, Vector(colour, HeldLayout.Components(field)));
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Why a Bridge export may not write <paramref name="path"/>, or null: it must lie under <paramref name="root"/> (the system's temp folder,
    /// where the test scratchpads are), so no test writes into the user's folders.
    /// </summary>
    public static string? ExportPathProblem(string path, string root)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "Give the path to write.";
        string full, under;
        try
        {
            full = Path.GetFullPath(path);
            under = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return $"The path can't be used: {e.Message}";
        }
        return full.StartsWith(under, StringComparison.OrdinalIgnoreCase) && full.Length > under.Length
            ? null
            : $"A test export writes only under the temp folder ({under}); {full} isn't there.";
    }

    private static void WriteCustomize(Utf8JsonWriter writer, int index, byte value)
    {
        var key = CustomizeKeys[index];
        switch (index)
        {
            case ActorLook.Race:
                WriteEnum(writer, key, value, Races);
                break;
            case ActorLook.Sex:
                WriteEnum(writer, key, value, Genders);
                break;
            case ActorLook.BodyType:
                WriteEnum(writer, key, value, Ages);
                break;
            case ActorLook.Tribe:
                WriteEnum(writer, key, value, Tribes);
                break;
            case HighlightsByte:
                writer.WriteBoolean(key, (value & 0x80) != 0);
                break;
            case FeaturesByte:
                writer.WriteString(key, FeatureNames(value));
                break;
            default:
                writer.WriteNumber(key, value);
                break;
        }
    }

    private const int HighlightsByte = 7, FeaturesByte = 12;

    /// <summary>As .NET's string enum converter writes a value: its name where it has one, else its number.</summary>
    private static void WriteEnum(Utf8JsonWriter writer, string key, byte value, string?[] names)
    {
        if (value < names.Length && names[value] is { } name)
            writer.WriteString(key, name);
        else
            writer.WriteNumber(key, value);
    }

    /// <summary>The facial features as .NET writes a flags enum: "None", or the set bits' names, lowest first, joined by ", ".</summary>
    public static string FeatureNames(byte value) =>
        value == 0 ? "None" : string.Join(", ", Enumerable.Range(0, Features.Length).Where(bit => (value & (1 << bit)) != 0).Select(bit => Features[bit]));

    private static string Vector(Vector4 value, int count) =>
        string.Join(", ", Enumerable.Range(0, count).Select(i => value[i].ToString(CultureInfo.InvariantCulture)));

    // ---- Reading ----

    /// <summary>An object's properties by name; a repeated name throws (the dictionary's ArgumentException, reworded).</summary>
    private static Dictionary<string, JsonElement> Properties(JsonElement element, string where)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"{where} isn't a JSON object");
        var props = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            try
            {
                props.Add(property.Name, property.Value);
            }
            catch (ArgumentException)
            {
                throw new InvalidDataException($"the key {property.Name} is repeated in {where}");
            }
        }
        return props;
    }

    /// <summary>The value of a key, or null when the key is missing or null.</summary>
    private static JsonElement? Value(Dictionary<string, JsonElement> props, string key) =>
        props.TryGetValue(key, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;

    private static byte CustomizeByte(int index, JsonElement element)
    {
        var key = CustomizeKeys[index];
        return index switch
        {
            ActorLook.Race => Named(element, key, Races, RaceAliases, Races.Length - 1),
            ActorLook.Sex => Named(element, key, Genders, null, Genders.Length - 1),
            ActorLook.BodyType => Named(element, key, Ages, null, byte.MaxValue),
            ActorLook.Tribe => Named(element, key, Tribes, TribeAliases, Tribes.Length - 1),
            HighlightsByte => element.ValueKind switch
            {
                JsonValueKind.True => 0x80,
                JsonValueKind.False => 0,
                _ => throw new InvalidDataException($"{key} isn't true or false"),
            },
            FeaturesByte => FeatureBits(element, key),
            _ => (byte)Integer(element, key, 0, byte.MaxValue),
        };
    }

    /// <summary>An enum byte: a name (case ignored) or a number, up to <paramref name="most"/>.</summary>
    private static byte Named(JsonElement element, string key, string?[] names, Dictionary<string, byte>? aliases, int most)
    {
        if (element.ValueKind != JsonValueKind.String)
            return (byte)Integer(element, key, 0, most);
        var text = element.GetString()!.Trim();
        for (var i = 0; i < names.Length; i++)
            if (string.Equals(names[i], text, StringComparison.OrdinalIgnoreCase))
                return (byte)i;
        if (aliases != null && aliases.TryGetValue(text, out var alias))
            return alias;
        if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) && number >= 0 && number <= most)
            return (byte)number;
        throw new InvalidDataException($"{key} '{text}' isn't one this reads");
    }

    /// <summary>The facial features: a number, or flag names joined by commas.</summary>
    private static byte FeatureBits(JsonElement element, string key)
    {
        if (element.ValueKind != JsonValueKind.String)
            return (byte)Integer(element, key, 0, byte.MaxValue);
        var text = element.GetString()!;
        if (long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            return number is >= 0 and <= byte.MaxValue ? (byte)number : throw new InvalidDataException($"{key} {number} isn't 0 to 255");
        var bits = 0;
        foreach (var word in text.Split(',', StringSplitOptions.TrimEntries))
        {
            var bit = Array.FindIndex(Features, name => string.Equals(name, word, StringComparison.OrdinalIgnoreCase));
            if (bit >= 0)
                bits |= 1 << bit;
            else if (FeatureAliases.TryGetValue(word, out var alias))
                bits |= alias;
            else
                throw new InvalidDataException($"{key} '{word}' isn't a facial feature");
        }
        return (byte)bits;
    }

    private static LookGear Item(JsonElement element, string key)
    {
        var props = Properties(element, key);
        return new LookGear((ushort)Field(props, key, "ModelBase", ushort.MaxValue), (byte)Field(props, key, "ModelVariant", byte.MaxValue),
            (byte)Field(props, key, "DyeId", byte.MaxValue), (byte)Field(props, key, "DyeId2", byte.MaxValue));
    }

    /// <summary>A weapon; its Anamnesis tint and scale (<c>Color</c>, <c>Scale</c>) are left unread, as both plugins leave them.</summary>
    private static LookWeapon Weapon(JsonElement element, string key)
    {
        var props = Properties(element, key);
        return new LookWeapon((ushort)Field(props, key, "ModelSet", ushort.MaxValue), (ushort)Field(props, key, "ModelBase", ushort.MaxValue),
            (ushort)Field(props, key, "ModelVariant", ushort.MaxValue), (byte)Field(props, key, "DyeId", byte.MaxValue), (byte)Field(props, key, "DyeId2", byte.MaxValue));
    }

    /// <summary>A number inside a gear piece or weapon, 0 when missing (as the writers' defaults read).</summary>
    private static long Field(Dictionary<string, JsonElement> props, string key, string name, int most) =>
        Value(props, name) is { } element ? Integer(element, $"{key}.{name}", 0, most) : 0;

    private static ushort Glasses(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number)
            return (ushort)Integer(element, "Glasses", 0, ushort.MaxValue);
        var props = Properties(element, "Glasses");
        return (ushort)Field(props, "Glasses", "GlassesId", ushort.MaxValue);
    }

    private static long Integer(JsonElement element, string key, long least, long most)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var value) && value >= least && value <= most)
            return value;
        throw new InvalidDataException($"{key} {Raw(element)} isn't a whole number from {least} to {most}");
    }

    private static float Number(JsonElement element, string key)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetSingle(out var value) && float.IsFinite(value))
            return value;
        throw new InvalidDataException($"{key} {Raw(element)} isn't a finite number");
    }

    /// <summary>A colour as Brio writes it: "x, y, z" (or four), each a finite number; the components past the field's are 0.</summary>
    private static Vector4 Colour(JsonElement element, string key, int count)
    {
        if (element.ValueKind != JsonValueKind.String)
            throw new InvalidDataException($"{key} isn't a string of {count} numbers");
        var parts = element.GetString()!.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != count)
            throw new InvalidDataException($"{key} '{element.GetString()}' isn't {count} numbers");
        var value = Vector4.Zero;
        for (var i = 0; i < count; i++)
        {
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !float.IsFinite(number))
                throw new InvalidDataException($"{key} '{element.GetString()}' has a part that isn't a finite number");
            value[i] = number;
        }
        return value;
    }

    private static string Raw(JsonElement element)
    {
        var raw = element.GetRawText();
        return raw.Length > 40 ? raw[..40] + "..." : raw;
    }

    private static CharaFile? Refuse(string why, out string? problem)
    {
        problem = $"The .chara file can't be read: {why}.";
        return null;
    }
}

/// <summary>
/// What a <c>.chara</c> apply takes from the file (p7-map row P7.7), by the NPC library's parts (<see cref="NpcParts"/>, Ktisis's
/// <c>SaveModes</c>, <c>Editor/Characters/EntityCharaConverter.cs</c> lines 17 to 30 and 115 to 214, GPL-3.0): the customize bytes as
/// <see cref="NpcApply"/>'s tables (Ktisis's <c>.chara</c> table), the model id and the transparency with the body, gear head to feet, the
/// accessories ears to the rings with the first glasses, the weapons; the shader colours with the part they colour (hair and highlights with
/// the hair; lips, eyes and the feature with the face; skin and muscle tone with the body). Only what the file has is asked for: a file without
/// glasses leaves the actor's glasses as they are (Ktisis's import removes them, <c>EntityCharaConverter.cs</c> lines 213 to 214), and a file
/// that has <c>{"GlassesId": 0}</c> takes them off. No game access: the offline tests compile this file.
/// </summary>
internal static class CharaApply
{
    /// <summary>The look's parts <paramref name="parts"/> covers, whatever a file has.</summary>
    public static LookFields Fields(NpcParts parts)
    {
        var fields = LookFields.None;
        void Bytes(int[] indices)
        {
            foreach (var index in indices)
                fields |= LookBits.CustomizeByte(index);
        }
        if ((parts & NpcParts.Hair) != 0)
            Bytes(NpcApply.HairBytes);
        if ((parts & NpcParts.Face) != 0)
            Bytes(NpcApply.FaceBytes);
        if ((parts & NpcParts.Body) != 0)
        {
            Bytes(NpcApply.BodyBytes);
            fields |= LookFields.ModelId | LookFields.Alpha;
        }
        if ((parts & (NpcParts.Face | NpcParts.Body)) != 0)
            Bytes(NpcApply.FrameBytes);
        for (var slot = 0; slot < ActorLook.GearSlots; slot++)
            if ((parts & (slot < GearSlot.Ears ? NpcParts.Gear : NpcParts.Accessories)) != 0)
                fields |= LookBits.GearSlot(slot);
        if ((parts & NpcParts.Accessories) != 0)
            fields |= LookBits.GlassesSlot(0);
        if ((parts & NpcParts.Weapons) != 0)
            fields |= LookFields.Weapons;
        return fields;
    }

    /// <summary>The shader colours <paramref name="parts"/> covers.</summary>
    public static HeldFields Colours(NpcParts parts) =>
        ((parts & NpcParts.Hair) != 0 ? HeldFields.HairColor | HeldFields.HighlightsColor : HeldFields.None)
        | ((parts & NpcParts.Face) != 0 ? HeldFields.LipColor | HeldFields.LeftEyeColor | HeldFields.RightEyeColor | HeldFields.FeatureColor : HeldFields.None)
        | ((parts & NpcParts.Body) != 0 ? HeldFields.SkinColor | HeldFields.MuscleTone : HeldFields.None);

    /// <summary>The look's parts an apply asks the setter for: those <paramref name="parts"/> covers that the file has, with the gear the toggles, which only a scene's look has (<see cref="SceneLooks"/>).</summary>
    public static LookFields Mask(NpcParts parts, CharaFile file) =>
        (Fields(parts) | ((parts & NpcParts.Gear) != 0 ? LookFields.Toggles : LookFields.None)) & file.Present;

    /// <summary>The file's shader colours <paramref name="parts"/> covers, with the body the tints and wetness, which only a scene's look has (<see cref="SceneLooks"/>).</summary>
    public static Dictionary<HeldField, Vector4> Held(NpcParts parts, CharaFile file)
    {
        var covered = Colours(parts) | ((parts & NpcParts.Body) != 0 ? HeldFields.Extended : HeldFields.None);
        return file.Held.Where(pair => (covered & HeldLayout.Bit(pair.Key)) != 0).ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    /// <summary>The look <paramref name="now"/> with the file's parts that <paramref name="parts"/> asks for, and those parts (for the setter's asked).</summary>
    public static (ActorLook Target, LookFields Asked) Target(ActorLook now, CharaFile file, NpcParts parts)
    {
        var asked = Mask(parts, file);
        return (now.Merge(file.Look, asked), asked);
    }
}

/// <summary>The last <c>.chara</c> apply: the actor, the setter's outcome (null when it wasn't called or refused), and why something wasn't done.</summary>
internal sealed record CharaResult(LookActor Actor, LookOutcome? Outcome, string? Problem);

/// <summary>What a queued apply waits for: our spawn to settle (then the file goes on), or a redraw to end (then its colours go on).</summary>
internal enum CharaWait
{
    Spawn,
    Colours,
}

/// <summary>
/// An apply waiting: the actor (index and address), the file and parts, what it waits for, the frames it waited, and what the file is to the
/// user (<see cref="What"/>: "its .chara file", "the NPC's look"), for the messages.
/// </summary>
internal sealed class CharaPending(LookActor actor, CharaFile file, NpcParts parts, CharaWait wait, string what = CharaApplies.FileWhat)
{
    public string What { get; } = what;

    public LookActor Actor { get; } = actor;

    public CharaFile File { get; } = file;

    public NpcParts Parts { get; } = parts;

    public CharaWait Wait { get; } = wait;

    public int Frames { get; set; }

    /// <summary>Of those, the ones it waited for a weapon alone (<see cref="CharaApplies.WeaponFrames"/>).</summary>
    public int WeaponFrames { get; set; }
}

/// <summary>
/// <c>.chara</c> applies on GPose actors (p7-map row P7.7): the look through <see cref="ActorAppearances.Set"/> asking for exactly the file's
/// parts taken (<see cref="CharaApply"/>; a change that redraws registers in the override table as every set does), then the file's shader colours
/// held by <see cref="LookHolds"/>, at once, or once the set's redraw has ended so they land on the new draw object. A spawn from a file
/// (row 3) is queued (<see cref="Queue"/>) and applied once our spawn has settled (drawn, its Glamourer state on and that redraw past), with
/// a redraw asked for, so every part the file changes goes into the override table, and the setter's redraw drops the Glamourer state copied
/// onto the spawn (<see cref="ActorAppearances"/>, p7-map decision 2's fallback), which Glamourer otherwise drew over the file at the next
/// redraw (the 2026-12-05 round's failure 2). A queued apply whose actor goes, changes or waits past <see cref="MaxWaitFrames"/> is dropped
/// with a warning; a refused spawn apply leaves the spawn as it is (a copy of you, its Glamourer state kept), with the reason in
/// <see cref="Last"/>. A spawn apply that is dropped or refused, and colours that time out or are refused, also go to
/// <paramref name="spawnNote"/>, so a spawn of ours shows them with its other notes. No game access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="spawnSettled">Whether the actor is our spawn and has settled; null when it is no longer our spawn.</param>
/// <param name="spawnNote">Puts a note on our spawn (<see cref="ActorSpawns.AddNote"/>); nothing happens when the actor is no longer ours.</param>
internal sealed class CharaApplies(ActorAppearances looks, LookHolds holds, Func<LookActor, bool?> spawnSettled, Action<string>? warn = null,
    Action<LookActor, string>? spawnNote = null)
{
    /// <summary>
    /// Frames a queued apply waits: well past a spawn's longest settle (<see cref="ActorSpawns"/>' draw and redraw stages, a few
    /// <see cref="ActorSpawns.DrawFrames"/> each, then Glamourer's redraw), so only a spawn that never settles gives up.
    /// </summary>
    public const int MaxWaitFrames = 1500;

    /// <summary>Frames the colours wait for a weapon whose tint is among them once the body's can be read: a scene's look may name a weapon the actor hasn't.</summary>
    public const int WeaponFrames = 60;

    /// <summary>What a queued <c>.chara</c> file is to the user, in the messages.</summary>
    public const string FileWhat = "its .chara file";

    /// <summary>What an NPC's look queued for its spawn is to the user (<see cref="NpcApply.File"/>).</summary>
    public const string NpcWhat = "the NPC's look";

    private readonly List<CharaPending> pending = [];

    public IReadOnlyList<CharaPending> Pending => pending;

    /// <summary>The last apply's result, for the Appearance window and the Bridge.</summary>
    public CharaResult? Last { get; private set; }

    /// <summary>Whether an apply waits for the actor at the index.</summary>
    public bool Waiting(int objectIndex) => pending.Any(entry => entry.Actor.ObjectIndex == objectIndex);

    /// <summary>
    /// Applies the file's <paramref name="parts"/> to the actor at the index now; <paramref name="forceRedraw"/> redraws even when in place would
    /// do, so the changed parts go into the override table. The setter's outcome (null when the file asks only for colours), and why something
    /// wasn't done: nothing is written when the setter refuses; a colour refusal comes after the look went on. <paramref name="worn"/>: as the
    /// setter's.
    /// </summary>
    public (LookOutcome? Outcome, string? Problem) Apply(int objectIndex, CharaFile file, NpcParts parts, bool forceRedraw = false, LookGear? worn = null)
    {
        var (resolved, refused) = looks.Resolve(objectIndex);
        if (resolved is not { } actor)
            return (null, refused);
        if (looks.Read(objectIndex) is not { } now)
            return Done(actor, null, "Couldn't read the actor's look. It may still be loading.");
        var (target, asked) = CharaApply.Target(now.Drawn, file, parts);
        var colours = CharaApply.Held(parts, file);
        if (asked == LookFields.None && colours.Count == 0 && !forceRedraw)
            return Done(actor, null, $"The file has none of {NpcApply.Describe(parts)}.");
        LookOutcome? outcome = null;
        if (asked != LookFields.None || forceRedraw)
        {
            var (done, problem) = looks.Set(objectIndex, target, asked, forceRedraw, worn: worn);
            if (done == null)
                return Done(actor, null, problem);
            outcome = done;
        }
        if (colours.Count == 0)
            return Done(actor, outcome, null);
        // A weapon put on in place has its new draw object some frames later, as after a redraw.
        if (outcome is { Redrawing: true } || outcome != null && (outcome.Changed & LookFields.Weapons) != 0 && colours.Keys.Any(field => HeldLayout.Object(field) != HeldObject.Body))
        {
            pending.Add(new CharaPending(actor, file, parts, CharaWait.Colours));
            return Done(actor, outcome, null);
        }
        return Done(actor, outcome, Hold(objectIndex, colours));
    }

    /// <summary>
    /// Puts a scene's whole look on the actor at the index now. What is held on it and not in the look (<see cref="SceneLooks.Released"/>) is let
    /// go first, as a release puts back the colour of the look the actor has then, and held again when the look is refused.
    /// <paramref name="routed"/>: the toggles sent to Glamourer already, left out here; a hat it hides goes on under the empty head, one it
    /// refused to hide is left out. <paramref name="worn"/>: the hat worn before they were sent. Why something wasn't done, or null.
    /// </summary>
    public string? ApplyScene(int objectIndex, CharaFile look, LookFields routed, bool forceRedraw, LookGear? worn = null)
    {
        var kept = new Dictionary<HeldField, Vector4>();
        if (looks.Resolve(objectIndex).Actor is { } actor && SceneLooks.Released(look, holds.HeldOn(objectIndex, actor.Address)) is var released and not HeldFields.None)
        {
            foreach (var field in HeldLayout.In(released))
                kept[field] = holds.Find(objectIndex)!.Fields[field].Value;
            holds.Release(objectIndex, released);
        }
        var hat = (routed & LookFields.HatHidden) != 0;
        if (routed != LookFields.None)
            look = look with { Present = look.Present & ~routed, Look = hat && !looks.HidesHat(objectIndex) ? look.Look.AsShown() : look.Look };
        var (outcome, problem) = Apply(objectIndex, look, NpcParts.All, forceRedraw, hat ? worn ?? default(LookGear) : null);
        if (outcome == null && problem != null && kept.Count > 0)
            Hold(objectIndex, kept);
        return problem;
    }

    /// <summary>
    /// Queues the file for our spawn just made, applied once it has settled; <paramref name="what"/> names it in the messages
    /// (<see cref="FileWhat"/>, <see cref="NpcWhat"/>). Why not, or null.
    /// </summary>
    public string? Queue(LookActor spawn, CharaFile file, NpcParts parts, string what = FileWhat)
    {
        if (ActorAppearances.OutOfRange(spawn.ObjectIndex) is { } outside)
            return outside;
        pending.RemoveAll(entry => entry.Actor.ObjectIndex == spawn.ObjectIndex);
        pending.Add(new CharaPending(spawn, file, parts, CharaWait.Spawn, what));
        return null;
    }

    /// <summary>Called every framework tick, after the redraws step: each queued apply whose wait is over goes on.</summary>
    public void Step()
    {
        foreach (var entry in pending.ToList())
        {
            entry.Frames++;
            var index = entry.Actor.ObjectIndex;
            if (entry.Wait == CharaWait.Spawn)
            {
                var settled = spawnSettled(entry.Actor);
                if (settled == null)
                {
                    Drop(entry, $"The actor was gone before {entry.What} was applied.");
                    continue;
                }
                if (settled == false || looks.Resolve(index).Actor != entry.Actor || looks.Redrawing(index) != null || looks.Read(index) == null)
                {
                    if (entry.Frames > MaxWaitFrames)
                    {
                        var late = $"The actor wasn't ready within {MaxWaitFrames} frames, so {entry.What} wasn't applied.";
                        Drop(entry, late);
                        spawnNote?.Invoke(entry.Actor, late);
                    }
                    continue;
                }
                pending.Remove(entry);
                // The forced redraw sends any colours to a Colours entry, so a problem here is a refused set: the spawn is left as it was.
                if (Apply(index, entry.File, entry.Parts, true).Problem is { } why)
                {
                    warn?.Invoke($"Spawn {index}: {why}");
                    spawnNote?.Invoke(entry.Actor, $"{char.ToUpperInvariant(entry.What[0])}{entry.What[1..]} wasn't applied: {why}");
                }
                continue;
            }
            if (holds.Resolve(index).Actor != entry.Actor)
            {
                Drop(entry, "The actor changed or was gone before the .chara file's colours were applied.");
                continue;
            }
            var colours = CharaApply.Held(entry.Parts, entry.File);
            // The new draw object's colours may be readable a frame after the redraw ends.
            var readable = looks.Redrawing(index) == null ? holds.Read(index)?.Readable : null;
            var missing = colours.Keys.Where(field => ((readable ?? HeldFields.None) & HeldLayout.Bit(field)) == 0).ToList();
            if (readable == null || missing.Any(field => HeldLayout.Object(field) == HeldObject.Body) || missing.Count > 0 && ++entry.WeaponFrames <= WeaponFrames)
            {
                if (entry.Frames > MaxWaitFrames)
                {
                    var unread = $"Couldn't read the actor's colours {MaxWaitFrames} frames after its redraw, so the .chara file's colours weren't applied.";
                    Drop(entry, unread);
                    spawnNote?.Invoke(entry.Actor, unread);
                }
                continue;
            }
            pending.Remove(entry);
            if (Hold(index, colours) is { } partly)
            {
                Last = new CharaResult(entry.Actor, Last?.Actor == entry.Actor ? Last.Outcome : null, partly);
                warn?.Invoke($"Actor {index}: {partly}");
                spawnNote?.Invoke(entry.Actor, partly);
            }
        }
    }

    /// <summary>
    /// Holds the colours on the actor; what wasn't held and why, or null. The tint of a weapon that isn't there is left out, as the holds refuse
    /// a set whole when one of its fields can't be read.
    /// </summary>
    private string? Hold(int index, Dictionary<HeldField, Vector4> colours)
    {
        var readable = holds.Read(index)?.Readable ?? HeldFields.None;
        var there = colours.Where(pair => HeldLayout.Object(pair.Key) == HeldObject.Body || (readable & HeldLayout.Bit(pair.Key)) != 0).ToDictionary();
        if (there.Count > 0 && holds.Set(index, there) is { } why)
            return $"The look was applied, but not its colours: {why}";
        return there.Count < colours.Count ? "The look was applied, but not the tint of a weapon that isn't there." : null;
    }

    /// <summary>The tracker dropped the actor at the index: what waits for it is forgotten.</summary>
    public void ActorGone(int objectIndex) => pending.RemoveAll(entry => entry.Actor.ObjectIndex == objectIndex);

    /// <summary>Every queued apply forgotten (an exit); how many.</summary>
    public int Clear()
    {
        var count = pending.Count;
        pending.Clear();
        return count;
    }

    private (LookOutcome? Outcome, string? Problem) Done(LookActor actor, LookOutcome? outcome, string? problem)
    {
        Last = new CharaResult(actor, outcome, problem);
        return (outcome, problem);
    }

    private void Drop(CharaPending entry, string why)
    {
        pending.Remove(entry);
        Last = new CharaResult(entry.Actor, null, why);
        warn?.Invoke(why);
    }
}
