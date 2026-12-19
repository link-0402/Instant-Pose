using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InstantPose.Game;

/// <summary>
/// One light's saved fields as a plain record (row 121 of the adoption plan; p6-map section 6): its name, every <see cref="LightValues"/> field
/// (the shape, the flags, the falloff type and the flat light's skew included, which Brio's <c>LightDTO</c> leaves out) with the position and
/// turn (which Ktisis's <c>.ktlight</c> leaves out), whether it is on, and the anchor its position is relative to. The anchor maths is
/// <see cref="CameraRecord"/>'s (Brio's light presets relative to the anchor's position, <c>Services/Models/LightDTO.cs</c>): the position
/// relative to the GPose target or your GPose character, the turn the world's. Presets keep it in their file; P8's scene files embed the same
/// JSON. A scene's light attached to a bone keeps its <paramref name="Link"/> (P9.5); a preset never keeps one. A spot or flat light's texture
/// keeps its game path as <paramref name="Gobo"/> (P9.7), in presets and scenes alike. A light made as a fixture keeps the fixture's name as
/// <paramref name="Fixture"/> (L1), for the editor's Fixture row only: the values stay the truth.
/// </summary>
internal sealed record LightRecord(string Name, LightValues Values, bool Visible = true, CameraAnchor Anchor = CameraAnchor.None, BoneLinkRecord? Link = null,
    string? Gobo = null, string? Fixture = null);

/// <summary>
/// <see cref="LightRecord"/>'s maths and JSON, with no file and no game: a light's values made relative to an anchor and placed back by
/// another, and the record written to and read from a <see cref="JsonObject"/> by <c>Render.Light</c>'s names, as the Bridge's set takes them.
/// Every number is written as JSON writes a float, which reads back to the same float, so a record round-trips exactly; vectors and the turn
/// (a quaternion) are arrays, the shape a word. A record is refused, with why, for another version, an empty name, an unknown anchor, a shape
/// outside world, point, spot and flat (Line and Specular wait for p6-map open check 12, as the game layer refuses them), a missing or
/// non-finite number, a flag bit ClientStructs doesn't name, a falloff type outside 0 to 2 or a zero turn: the same refusals
/// <see cref="LightValues.Problem"/> makes before a write, so a record read back can always be made. The bone link is optional
/// (<see cref="BoneLinkRecords"/>): a record without the key reads as unlinked, so older files read as before at the same version, and one
/// whose link can't be used is refused. The texture is optional the same way (<c>Gobo</c>, a path or null): one that isn't a path
/// <see cref="GoboPaths"/> takes, or on a light that isn't spot or flat, is refused; whether the game has the file is asked when it is loaded.
/// The scale (L1, <c>Scale</c>, X and Y) is optional too: a record without it reads as 1 by 1, so files, presets, setups and GPose Together
/// members from before it read as before at the same version; one that isn't two finite numbers, or has a side at 0 or below or past 20, is
/// refused (a record made from a light holds its scale to 0.01 to 20 instead, <see cref="LightRecords.From"/>). The fixture's name (<c>Fixture</c>,
/// text or null) is optional; a name the catalog doesn't know isn't refused, it shows as Custom. The offline tests compile this file.
/// </summary>
internal static class LightRecords
{
    public const int Version = 1;

    public const string GoboKey = "Gobo";

    public const string ScaleKey = "Scale";

    public const string FixtureKey = "Fixture";

    public const string NoAnchor = "This preset is placed relative to an actor, but there's no GPose target or character.";

    /// <summary>
    /// The record of a light with <paramref name="values"/> and the texture <paramref name="gobo"/>, its position made relative to
    /// <paramref name="anchor"/>'s spot (none: kept as the world's); the light's <paramref name="fixture"/> is kept only while the values still
    /// match it (<see cref="LightFixtures.Kept"/>). The scale is held to <see cref="LightValues.MinScale"/> to <see cref="LightValues.MaxScale"/>
    /// (<see cref="LightValues.ClampScale"/>): a world light's copy may hold any the game had, which a record doesn't keep.
    /// </summary>
    public static LightRecord From(string name, LightValues values, bool visible, CameraAnchor anchor, Vector3 spot, string? gobo = null, string? fixture = null) =>
        new(name, values with { Position = values.Position - At(anchor, spot), Scale = LightValues.ClampScale(values.Scale) }, visible, anchor, Gobo: gobo,
            Fixture: LightFixtures.Kept(fixture, values));

    /// <summary>Whether a record's JSON holds a scale: one from before it (an older file or GPose Together member) reads as 1 by 1 without one.</summary>
    public static bool HasScale(JsonObject json) => json.TryGetPropertyValue(ScaleKey, out var scale) && scale != null;

    /// <summary>
    /// The record's values in the world, placed by <paramref name="spot"/> (the anchor's position now; ignored for a record with no anchor). Null
    /// when the record has an anchor and there is no spot to place it by.
    /// </summary>
    public static LightValues? Place(LightRecord record, Vector3? spot)
    {
        if (record.Anchor != CameraAnchor.None && spot == null)
            return null;
        return record.Values with { Position = record.Values.Position + At(record.Anchor, spot ?? Vector3.Zero) };
    }

    /// <summary>
    /// Why the record can't be kept or written, or null: an empty name, values a light can't take (<see cref="LightValues.Problem"/>) or a scale
    /// at 0 or below or past <see cref="LightValues.MaxScale"/> (<see cref="From"/> never makes one). What <see cref="Read"/> refuses.
    /// </summary>
    public static string? Problem(LightRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.Name))
            return "It has no name.";
        if (!Enum.IsDefined(record.Anchor))
            return "Its anchor isn't Target, You or None.";
        return record.Values.Problem(LightFields.All) ?? ScaleProblem(record.Values.Scale) ?? (record.Link is { } link ? BoneLinkRecords.Problem(link) : null) ?? GoboProblem(record);
    }

    /// <summary>Why a record can't keep the scale, or null: each side must be above 0 and at most <see cref="LightValues.MaxScale"/>.</summary>
    private static string? ScaleProblem(Vector2 scale) =>
        scale.X > 0 && scale.X <= LightValues.MaxScale && scale.Y > 0 && scale.Y <= LightValues.MaxScale
            ? null
            : $"Its scale must be above 0 and at most {(int)LightValues.MaxScale} on each side.";

    /// <summary>Why the record's texture can't be kept, or null: a path <see cref="GoboPaths"/> refuses, or a light that takes none.</summary>
    private static string? GoboProblem(LightRecord record)
    {
        if (record.Gobo is not { } gobo)
            return null;
        if (GoboPaths.Problem(gobo) is { } bad)
            return bad;
        return GoboPaths.Takes(record.Values.LightShape) ? null : GoboPaths.ShapeRefused;
    }

    /// <summary>The record as JSON; the caller checked it (<see cref="Problem"/>), as a non-finite number can't be written.</summary>
    public static JsonObject Write(LightRecord record)
    {
        var v = record.Values;
        return new JsonObject
        {
            ["Version"] = Version,
            ["Name"] = record.Name,
            ["Anchor"] = record.Anchor.ToString(),
            ["Visible"] = record.Visible,
            ["LightShape"] = ((LightShapeId)v.LightShape).ToString(),
            ["LightFlags"] = v.LightFlags,
            ["Color"] = CameraRecords.Array(v.Color),
            ["Intensity"] = v.Intensity,
            ["ShadowPlaneNear"] = v.ShadowPlaneNear,
            ["ShadowPlaneFar"] = v.ShadowPlaneFar,
            ["FalloffType"] = v.FalloffType,
            ["FlatLightSkewAngleDegrees"] = CameraRecords.Array(v.FlatLightSkewAngleDegrees),
            ["FalloffFactor"] = v.FalloffFactor,
            ["SpotLightAngleDegrees"] = v.SpotLightAngleDegrees,
            ["AngularFalloffDegrees"] = v.AngularFalloffDegrees,
            ["Range"] = v.Range,
            ["CharacterShadowRange"] = v.CharacterShadowRange,
            ["Position"] = CameraRecords.Array(v.Position),
            ["Rotation"] = new JsonArray(v.Rotation.X, v.Rotation.Y, v.Rotation.Z, v.Rotation.W),
            [ScaleKey] = CameraRecords.Array(v.Scale),
            [BoneLinkRecords.Key] = BoneLinkRecords.Write(record.Link),
            [GoboKey] = record.Gobo,
            [FixtureKey] = record.Fixture,
        };
    }

    /// <summary>The record in <paramref name="node"/>, or null with why it can't be read.</summary>
    public static LightRecord? Read(JsonNode? node, out string? problem)
    {
        try
        {
            problem = null;
            if (node is not JsonObject root)
                return Refuse("it isn't a JSON object", out problem);
            var version = CameraRecords.Required(root, "Version").GetValue<int>();
            if (version != Version)
                return Refuse(version > Version ? $"it was saved by a newer version (file version {version}); update the plugin to load it" : $"its file version {version} isn't supported", out problem);
            var name = CameraRecords.Required(root, "Name").GetValue<string>().Trim();
            // A number such as "7" parses too; Problem refuses it.
            if (!Enum.TryParse<CameraAnchor>(CameraRecords.Required(root, "Anchor").GetValue<string>(), false, out var anchor))
                return Refuse("its anchor isn't Target, You or None", out problem);
            var shapeName = CameraRecords.Required(root, "LightShape").GetValue<string>();
            // A word only: Enum.TryParse also takes "3".
            if (shapeName.Length == 0 || !char.IsLetter(shapeName[0]) || !Enum.TryParse<LightShapeId>(shapeName, false, out var shape) || !Enum.IsDefined(shape))
                return Refuse($"its shape '{shapeName}' isn't WorldLight, PointLight, SpotLight or FlatLight", out problem);
            var skew = CameraRecords.Vector2Of(root, "FlatLightSkewAngleDegrees");
            var turn = CameraRecords.Floats(root, "Rotation", 4);
            var record = new LightRecord(name, new LightValues(
                CameraRecords.Required(root, "LightFlags").GetValue<uint>(), (uint)shape, CameraRecords.Vector3Of(root, "Color"), CameraRecords.Number(root, "Intensity"),
                CameraRecords.Number(root, "ShadowPlaneNear"), CameraRecords.Number(root, "ShadowPlaneFar"), CameraRecords.Required(root, "FalloffType").GetValue<uint>(),
                skew, CameraRecords.Number(root, "FalloffFactor"), CameraRecords.Number(root, "SpotLightAngleDegrees"), CameraRecords.Number(root, "AngularFalloffDegrees"),
                CameraRecords.Number(root, "Range"), CameraRecords.Number(root, "CharacterShadowRange"), CameraRecords.Vector3Of(root, "Position"),
                new Quaternion(turn[0], turn[1], turn[2], turn[3])) { Scale = HasScale(root) ? CameraRecords.Vector2Of(root, ScaleKey) : Vector2.One },
                CameraRecords.Required(root, "Visible").GetValue<bool>(), anchor, BoneLinkRecords.Read(root),
                root.TryGetPropertyValue(GoboKey, out var gobo) && gobo != null ? gobo.GetValue<string>() : null,
                root.TryGetPropertyValue(FixtureKey, out var fixture) && fixture != null ? fixture.GetValue<string>() : null);
            if (Problem(record) is { } why)
                return Refuse(why.TrimEnd('.'), out problem);
            return record;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException or KeyNotFoundException or InvalidDataException or OverflowException or ArgumentException)
        {
            return Refuse(e.Message, out problem);
        }
    }

    private static Vector3 At(CameraAnchor anchor, Vector3 spot) => anchor == CameraAnchor.None ? Vector3.Zero : spot;

    private static LightRecord? Refuse(string why, out string? problem)
    {
        problem = $"The light record can't be read: {why}.";
        return null;
    }
}
