using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InstantPose.Game;

/// <summary>A look change as <see cref="ActorAppearances.Set"/> makes it: the look drawn before it, the look after it and the parts asked for.</summary>
internal readonly record struct LookEdit(ActorLook Before, ActorLook After, LookFields Asked);

/// <summary>
/// The colours of Glamourer's advanced customization in one of its states (<c>GetStateBase64</c>: a version byte, then gzipped JSON), so a
/// look edit on our spawn that drops the state copied onto it keeps them: no customize byte holds them. Only the user's own are kept
/// (<see cref="Names"/>): Glamourer lists every colour as applied, the game's too, so one the customize bytes draw anyway
/// (<see cref="HumanCmp.Drawn"/>) is left to the game, which draws another for another tribe or sex. <see cref="State"/> applies those colours
/// and nothing else, so Glamourer holds no other part of the look against later edits (checked in game 2026-12-22, Glamourer 1.7.1.3). The
/// advanced dyes (<c>Materials</c>) belong to the gear and aren't kept. No game access: the offline tests compile this file.
/// </summary>
internal sealed class LookColours
{
    private const byte Version = 6;

    // The game's own colour as Glamourer reads it is the file's to the 1/255; the face paint's darkest components come out up to 7 lower.
    private const float Near = 1.5f, PaintNear = 8;

    // The state with every Apply off.
    private readonly JsonObject state;

    private LookColours(JsonObject state, HashSet<string> names)
    {
        this.state = state;
        Names = names;
    }

    /// <summary>The colours kept, by Glamourer's parameter names; never empty.</summary>
    public IReadOnlySet<string> Names { get; }

    /// <summary>A Glamourer state's JSON, or null when it can't be read.</summary>
    public static JsonObject? Open(string state)
    {
        try
        {
            var raw = Convert.FromBase64String(state);
            if (raw.Length < 2 || raw[0] != Version)
                return null;
            using var unzipped = new GZipStream(new MemoryStream(raw, 1, raw.Length - 1), CompressionMode.Decompress);
            return JsonNode.Parse(unzipped) as JsonObject;
        }
        catch (Exception e) when (e is FormatException or InvalidDataException or IOException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The user's own colours in <paramref name="state"/>, of an actor drawn with <paramref name="customize"/>; null when it has none or can't be
    /// read. <paramref name="drawn"/> answers the colour the game draws for a palette, tribe, sex and customize value, or null when it isn't known
    /// (the colour then counts as the user's).
    /// </summary>
    public static LookColours? Read(string state, byte[] customize, Func<CustomizePalette, byte, byte, byte, uint?>? drawn)
    {
        try
        {
            if (Open(state) is not { } json)
                return null;
            var names = Own(json, customize, drawn);
            if (names.Count == 0)
                return null;
            ApplyNone(json);
            json.Remove("Materials");
            return new LookColours(json, names);
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// What a saved <paramref name="state"/> has that a saved look drawn with <paramref name="customize"/> doesn't: a state with the user's own
    /// colours and the advanced dyes, null when it has neither. The rest stays off: a part changed here in place isn't in the state, which would
    /// draw the one from before over the look. For the same reason a colour the state's own customize bytes draw isn't the user's. Whether the
    /// state could be read.
    /// </summary>
    public static (bool Readable, string? State) Beyond(string state, byte[] customize, Func<CustomizePalette, byte, byte, byte, uint?>? drawn)
    {
        try
        {
            if (Open(state) is not { } json)
                return (false, null);
            var names = Own(json, customize, drawn);
            names.IntersectWith(Own(json, Stated(json, customize), drawn));
            var dyes = json["Materials"] as JsonObject;
            if (names.Count == 0 && dyes is not { Count: > 0 })
                return (true, null);
            json.Remove("Materials");
            ApplyNone(json);
            if (dyes != null)
                json["Materials"] = dyes;
            return (true, Pack(json, names));
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException)
        {
            return (false, null);
        }
    }

    private static HashSet<string> Own(JsonObject json, byte[] customize, Func<CustomizePalette, byte, byte, byte, uint?>? drawn) =>
        json["Parameters"] is not JsonObject parameters ? []
            : parameters.Where(pair => pair.Value is JsonObject value && (bool?)value["Apply"] == true && !Games(pair.Key, value, customize, drawn))
                .Select(pair => pair.Key).ToHashSet();

    // The bytes the colours come from as the state has them, the others as given.
    private static byte[] Stated(JsonObject json, byte[] customize)
    {
        var bytes = (byte[])customize.Clone();
        foreach (var (name, index) in new[]
                 {
                     ("Gender", ActorLook.Sex), ("Clan", ActorLook.Tribe), ("SkinColor", CustomizeIndex.SkinColor), ("HairColor", CustomizeIndex.HairColor),
                     ("Highlights", CustomizeIndex.Highlights), ("HighlightsColor", CustomizeIndex.HighlightsColor), ("EyeColorLeft", CustomizeIndex.EyeColorLeft),
                     ("EyeColorRight", CustomizeIndex.EyeColorRight), ("TattooColor", CustomizeIndex.TattooColor), ("Lipstick", CustomizeIndex.Mouth),
                     ("LipColor", CustomizeIndex.LipColor), ("MuscleMass", CustomizeIndex.MuscleMass), ("FacePaint", CustomizeIndex.FacePaint),
                     ("FacePaintColor", CustomizeIndex.FacePaintColor),
                 })
            if ((json["Customize"]?[name] as JsonObject)?["Value"] is JsonValue held && held.TryGetValue(out byte value))
                bytes[index] = value;
        return bytes;
    }

    /// <summary>A Glamourer state that applies these colours only.</summary>
    public string State() => Pack((JsonObject)state.DeepClone(), Names);

    private static string Pack(JsonObject json, IEnumerable<string> names)
    {
        foreach (var name in names)
            json["Parameters"]![name]!["Apply"] = true;
        using var stream = new MemoryStream();
        stream.WriteByte(Version);
        using (var zipped = new GZipStream(stream, CompressionLevel.Optimal, true))
            zipped.Write(Encoding.UTF8.GetBytes(json.ToJsonString()));
        return Convert.ToBase64String(stream.ToArray());
    }

    /// <summary>Whether the edit asks for a part one of these colours would be drawn over.</summary>
    public bool ChangedBy(LookEdit edit) => Names.Any(name => Changes(name, edit));

    /// <summary>These colours without those the edit changes; null when none is left, or the look after it is no human's.</summary>
    public LookColours? Without(LookEdit edit)
    {
        var left = Names.Where(name => !Changes(name, edit)).ToHashSet();
        return left.Count > 0 && edit.After.ModelId == 0 ? new LookColours(state, left) : null;
    }

    private static bool Changes(string name, LookEdit edit)
    {
        var before = edit.Before.Customize;
        bool Asked(int index) => (edit.Asked & LookBits.CustomizeByte(index)) != 0;
        // A byte that keeps a switch: only the switch counts, not the hairstyle or mouth shape beside it.
        bool Switched(int index) => Asked(index) && CustomizeFlags.Has(before[index]) != CustomizeFlags.Has(edit.After.Customize[index]);
        return name switch
        {
            "SkinDiffuse" => Asked(CustomizeIndex.SkinColor),
            "MuscleTone" => Asked(CustomizeIndex.MuscleMass),
            "HairDiffuse" => Asked(CustomizeIndex.HairColor),
            // The game gives the highlights the hair's colour while they are off.
            "HairHighlight" => Asked(CustomizeIndex.HighlightsColor) || Switched(CustomizeIndex.Highlights)
                || Asked(CustomizeIndex.HairColor) && !CustomizeFlags.Has(before[CustomizeIndex.Highlights]),
            "LeftEye" => Asked(CustomizeIndex.EyeColorLeft),
            "RightEye" => Asked(CustomizeIndex.EyeColorRight),
            // No byte sets the rings' strength: it goes with a whole look, which asks for its tribe.
            "LeftLimbalIntensity" or "RightLimbalIntensity" => Asked(ActorLook.Tribe),
            "FeatureColor" => Asked(CustomizeIndex.TattooColor),
            "LipDiffuse" => Asked(CustomizeIndex.LipColor) || Switched(CustomizeIndex.Mouth),
            "DecalColor" => Asked(CustomizeIndex.FacePaintColor) || Asked(CustomizeIndex.FacePaint),
            "FacePaintUvMultiplier" or "FacePaintUvOffset" => Asked(CustomizeIndex.FacePaint),
            _ => true,
        };
    }

    // Whether the value is what the game draws for the customize by itself; one this doesn't know counts as the game's, so it isn't kept.
    private static bool Games(string name, JsonObject value, byte[] customize, Func<CustomizePalette, byte, byte, byte, uint?>? drawn)
    {
        float Number(string part) => (float?)value[part] ?? 0;
        bool Is(uint colour, float near) => Math.Abs(Number("Red") * 255 - (colour & 0xFF)) < near && Math.Abs(Number("Green") * 255 - (colour >> 8 & 0xFF)) < near
            && Math.Abs(Number("Blue") * 255 - (colour >> 16 & 0xFF)) < near && (value["Alpha"] == null || Math.Abs(Number("Alpha") * 255 - (colour >> 24)) < near);
        bool Listed(CustomizePalette palette, int index, float near = Near) =>
            drawn?.Invoke(palette, customize[ActorLook.Tribe], customize[ActorLook.Sex], customize[index]) is { } colour && Is(colour, near);
        bool On(int index) => CustomizeFlags.Has(customize[index]);
        return name switch
        {
            "SkinDiffuse" => Listed(CustomizePalette.Skin, CustomizeIndex.SkinColor),
            // The byte's percentage, half as much again for some bodies (Midlander men).
            "MuscleTone" => Math.Abs(Number("Percentage") * 100 - customize[CustomizeIndex.MuscleMass]) < 1
                || Math.Abs(Number("Percentage") * 100 - customize[CustomizeIndex.MuscleMass] * 1.5f) < 1,
            "HairDiffuse" => Listed(CustomizePalette.Hair, CustomizeIndex.HairColor),
            "HairHighlight" => On(CustomizeIndex.Highlights) ? Listed(CustomizePalette.Highlights, CustomizeIndex.HighlightsColor)
                : Listed(CustomizePalette.Hair, CustomizeIndex.HairColor),
            "LeftEye" => Listed(CustomizePalette.Eyes, CustomizeIndex.EyeColorLeft),
            "RightEye" => Listed(CustomizePalette.Eyes, CustomizeIndex.EyeColorRight),
            "LeftLimbalIntensity" or "RightLimbalIntensity" => Number("Percentage") == 0,
            "FeatureColor" => Listed(CustomizePalette.Feature, CustomizeIndex.TattooColor),
            "LipDiffuse" => On(CustomizeIndex.Mouth) ? Listed(CustomizePalette.Lips, CustomizeIndex.LipColor) : Is(0, Near),
            "DecalColor" => Listed(CustomizePalette.FacePaint, CustomizeIndex.FacePaintColor, PaintNear),
            "FacePaintUvMultiplier" => !On(CustomizeIndex.FacePaint) && Number("Value") == 1,
            "FacePaintUvOffset" => !On(CustomizeIndex.FacePaint) && Number("Value") == 0,
            _ => true,
        };
    }

    // Glamourer's switches: Apply, ApplyStain, ApplyCrest, at any depth.
    private static void ApplyNone(JsonNode? node)
    {
        if (node is JsonArray array)
            foreach (var item in array)
                ApplyNone(item);
        if (node is not JsonObject json)
            return;
        foreach (var name in json.Select(pair => pair.Key).ToList())
            if (name.StartsWith("Apply", StringComparison.Ordinal) && json[name] is JsonValue)
                json[name] = false;
            else
                ApplyNone(json[name]);
    }
}
