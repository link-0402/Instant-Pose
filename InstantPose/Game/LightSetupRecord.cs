using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// A lighting setup (lighting-setups-map section 3): a name, a description and one to eight lights in the setup's own frame. Each light is a
/// <see cref="LightRecord"/> (its name the light's label) placed as if the setup stood at Size 1 with its centre at the origin and its front
/// along +Z: +Z towards the camera, +Y up, +X the right of the shot as the camera sees it. A light keeps no anchor and no bone link; its texture is
/// kept, and the fixture it was made as (<see cref="LightRecord.Fixture"/>), while its values still match it. <paramref name="Category"/> is the
/// list's heading for it (contact-reach-hints-fixtures-map L3): Portrait, Cinematic or Scene for the built-in setups, null for none (listed
/// as Other).
/// </summary>
internal sealed record LightSetupRecord(string Name, string Description, IReadOnlyList<LightRecord> Lights, string? Category = null);

/// <summary>
/// <see cref="LightSetupRecord"/>'s JSON (<c>{ "Version": 1, "Name", "Category", "Description", "Lights": [light records] }</c>, each light as
/// <see cref="LightRecords.Write"/> writes it). A record is refused, with why, for another version, an empty name, a description that isn't text
/// or is longer than <see cref="MaxDescription"/>, a category that isn't text or is longer than <see cref="MaxCategory"/>, no lights or more
/// than <see cref="MaxLights"/>, a light a light record read refuses, and a light with an anchor or a bone link. A missing or null description
/// reads as empty. The category is optional (L3), so files and your setups from before it read as before at the same version: a missing, null
/// or blank one reads as none. Any text is kept; the list shows a known one in its own spelling (<see cref="Shown"/>). No game access: the
/// offline tests compile this file.
/// </summary>
internal static class LightSetupRecords
{
    public const int Version = 1;
    public const int MaxLights = 8;
    public const int MaxDescription = 256;
    public const int MaxCategory = 32;

    public const string CategoryKey = "Category";

    public const string Portrait = "Portrait", Cinematic = "Cinematic", Scene = "Scene", Other = "Other";

    /// <summary>The built-in categories, in the list's order.</summary>
    public static readonly IReadOnlyList<string> Categories = [Portrait, Cinematic, Scene];

    /// <summary>
    /// The heading a setup of <paramref name="category"/> is listed under: <see cref="Other"/> for none or a blank one, a built-in category or
    /// Other in its own spelling (case ignored), else the text trimmed.
    /// </summary>
    public static string Shown(string? category)
    {
        var trimmed = category?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return Other;
        return Categories.Append(Other).FirstOrDefault(known => string.Equals(known, trimmed, StringComparison.OrdinalIgnoreCase)) ?? trimmed;
    }

    /// <summary>The category to keep: trimmed, null for none or a blank one.</summary>
    public static string? Kept(string? category) => category?.Trim() is { Length: > 0 } trimmed ? trimmed : null;

    /// <summary>Why the record can't be kept or written, or null: what <see cref="Read"/> refuses.</summary>
    public static string? Problem(LightSetupRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.Name))
            return "It has no name.";
        if (record.Description.Length > MaxDescription)
            return $"Its description is longer than {MaxDescription} characters.";
        if (record.Category?.Length > MaxCategory)
            return $"Its category is longer than {MaxCategory} characters.";
        if (record.Lights.Count == 0)
            return "It has no lights.";
        if (record.Lights.Count > MaxLights)
            return $"It has {record.Lights.Count} lights; a lighting setup holds up to {MaxLights}.";
        for (var i = 0; i < record.Lights.Count; i++)
        {
            var light = record.Lights[i];
            if (light.Anchor != CameraAnchor.None)
                return $"Light {i + 1} is placed relative to an actor.";
            if (light.Link != null)
                return $"Light {i + 1} is attached to a bone.";
            if (LightRecords.Problem(light) is { } why)
                return $"Light {i + 1}: {why}";
        }
        return null;
    }

    /// <summary>The record as JSON; the caller checked it (<see cref="Problem"/>).</summary>
    public static JsonObject Write(LightSetupRecord record) => new()
    {
        ["Version"] = Version,
        ["Name"] = record.Name,
        [CategoryKey] = record.Category,
        ["Description"] = record.Description,
        ["Lights"] = new JsonArray([.. record.Lights.Select(light => (JsonNode)LightRecords.Write(light))]),
    };

    /// <summary>The record in <paramref name="node"/>, or null with why it can't be read.</summary>
    public static LightSetupRecord? Read(JsonNode? node, out string? problem)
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
            var description = root.TryGetPropertyValue("Description", out var text) && text != null ? text.GetValue<string>().Trim() : string.Empty;
            var category = root.TryGetPropertyValue(CategoryKey, out var kind) && kind != null ? Kept(kind.GetValue<string>()) : null;
            if (CameraRecords.Required(root, "Lights") is not JsonArray list)
                return Refuse("its Lights isn't a list", out problem);
            if (list.Count == 0 || list.Count > MaxLights)
                return Refuse($"it has {list.Count} lights; a lighting setup holds 1 to {MaxLights}", out problem);
            var lights = new List<LightRecord>(list.Count);
            for (var i = 0; i < list.Count; i++)
            {
                if (LightRecords.Read(list[i], out var why) is not { } light)
                    return Refuse($"light {i + 1}: {Detail(why)}", out problem);
                lights.Add(light);
            }
            var record = new LightSetupRecord(name, description, lights, category);
            if (Problem(record) is { } refused)
                return Refuse(refused.TrimEnd('.'), out problem);
            return record;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException or KeyNotFoundException or InvalidDataException or OverflowException or ArgumentException)
        {
            return Refuse(e.Message, out problem);
        }
    }

    private const string LightPrefix = "The light record can't be read: ";

    /// <summary>A light record's refusal without its own lead-in.</summary>
    private static string Detail(string? why) =>
        (why ?? "it can't be read").Replace(LightPrefix, string.Empty, StringComparison.Ordinal).TrimEnd('.');

    private static LightSetupRecord? Refuse(string why, out string? problem)
    {
        problem = $"The lighting setup can't be read: {why}.";
        return null;
    }
}

/// <summary>
/// Where a light stands around an actor's head: <paramref name="Angle"/> in degrees about it, 0 in front of the actor and positive to the right
/// as seen from there (the actor's left), <paramref name="Height"/> in degrees above it and <paramref name="Distance"/> in metres.
/// </summary>
internal readonly record struct LightOrbit(float Angle, float Height, float Distance)
{
    /// <summary>The most height, short of straight above, where the angle would be lost.</summary>
    public const float MaxHeight = 89;

    public const float MinDistance = 0.1f;
}

/// <summary>
/// A lighting setup's frame maths (lighting-setups-map section 3, "Maths"), with no game access: the offline tests compile this file. A frame is
/// a centre, a yaw (radians, about +Y, 0 facing +Z: the game's, <see cref="ScenePlacement.Turn"/>) and a size. Placing turns a light's frame
/// position by the yaw, scales it and its range by the size and its intensity by the size to the power of its falloff type plus one, and adds
/// the centre; its turn is pre-multiplied by the yaw. Capturing is the inverse. The game's light falls off as d^-(n+1) for falloff type n
/// (linear d^-1, quadratic d^-2, cubic d^-3; contact-reach-hints-fixtures-map S0 probe 3), and the range only cuts it off, so that power keeps
/// a group's look as it grows; a world light has no range, so neither is scaled. The group's controls act on the lights' values as they are
/// now, about the group's centre: Size scales the position about the centre, the range and, by that power, the intensity; Turn turns the position and the turn
/// about the centre's vertical axis; Strength scales the intensity. The front is the horizontal direction from the centre to the camera; with the camera within
/// <see cref="Overhead"/> of straight above or below it is the actor's own facing.
/// </summary>
internal static class LightSetupMath
{
    public const float MinSize = 0.25f;
    public const float MaxSize = 4f;
    public const float MinStrength = 0.05f;
    public const float MaxStrength = 10f;
    public const float MaxTurn = 180f;

    /// <summary>Horizontal distance, in metres, under which the camera counts as straight above or below the centre.</summary>
    public const float Overhead = 0.05f;

    public static float ClampSize(float size) => float.IsFinite(size) ? Math.Clamp(size, MinSize, MaxSize) : 1;

    public static float ClampStrength(float strength) => float.IsFinite(strength) ? Math.Clamp(strength, MinStrength, MaxStrength) : 1;

    /// <summary>Turn in degrees, held to -180 to 180.</summary>
    public static float ClampTurn(float degrees) => float.IsFinite(degrees) ? Math.Clamp(degrees, -MaxTurn, MaxTurn) : 0;

    public static float Radians(float degrees) => degrees * MathF.PI / 180;

    private static float Degrees(float radians) => radians * 180 / MathF.PI;

    /// <summary>Whether a light of the shape has a range and an intensity a size scales: all but a world light.</summary>
    public static bool Ranged(uint shape) => shape != (uint)LightShapeId.WorldLight;

    /// <summary>
    /// The intensity of <paramref name="light"/> at <paramref name="size"/> times its distance: by size^(n+1) for its falloff type n (a type past
    /// cubic as cubic), a world light's as it is.
    /// </summary>
    private static float Falloff(LightValues light, float size) =>
        Ranged(light.LightShape) ? light.Intensity * MathF.Pow(size, Math.Min(light.FalloffType, 2u) + 1f) : light.Intensity;

    /// <summary>
    /// The setup's front at <paramref name="centre"/> with the camera at <paramref name="camera"/>: the yaw of the horizontal direction from the
    /// centre to the camera; with the camera within <see cref="Overhead"/> of straight above or below (or a value that isn't finite),
    /// <paramref name="facing"/> (the actor's yaw) and <c>FellBack</c>.
    /// </summary>
    public static (float Yaw, bool FellBack) Front(Vector3 centre, Vector3 camera, float facing)
    {
        var x = camera.X - centre.X;
        var z = camera.Z - centre.Z;
        if (!(x * x + z * z >= Overhead * Overhead) || !float.IsFinite(x) || !float.IsFinite(z))
            return (CameraMaths.Wrap(float.IsFinite(facing) ? facing : 0), true);
        return (MathF.Atan2(x, z), false);
    }

    /// <summary>
    /// A light on the other side of the upright plane through <paramref name="centre"/> that faces along <paramref name="yaw"/>: left and right
    /// swap as seen from the front. Its texture and a flat light's skew stay as they are.
    /// </summary>
    public static LightValues Mirror(LightValues world, Vector3 centre, float yaw)
    {
        var front = ScenePlacement.Turn(yaw);
        return world with
        {
            Position = centre + MotionMirror.Position(world.Position - centre, front),
            // The turn in the front's frame, mirrored there: the light's own left and right swap too, so its beam and its upright stay true.
            Rotation = Quaternion.Normalize(front * MotionMirror.Rotation(Quaternion.Inverse(front) * world.Rotation)),
        };
    }

    /// <summary>Where a light at <paramref name="light"/> stands around <paramref name="head"/>, of an actor facing <paramref name="facing"/> (its yaw).</summary>
    public static LightOrbit Around(Vector3 light, Vector3 head, float facing)
    {
        var from = light - head;
        var flat = MathF.Sqrt(from.X * from.X + from.Z * from.Z);
        // Straight above or below (or on the head) no direction is left to read: the front.
        var angle = flat > 1e-4f ? CameraMaths.Wrap(MathF.Atan2(from.X, from.Z) - facing) : 0;
        return new LightOrbit(Degrees(angle), Degrees(MathF.Atan2(from.Y, flat)), from.Length());
    }

    /// <summary>
    /// The light at <paramref name="to"/> around <paramref name="head"/>, of an actor facing <paramref name="facing"/>, and pointed at the head
    /// (<see cref="PointAt"/>). The height is held to <see cref="LightOrbit.MaxHeight"/>, the distance to <see cref="LightOrbit.MinDistance"/> or more.
    /// </summary>
    public static LightValues Orbit(LightValues now, Vector3 head, float facing, LightOrbit to)
    {
        var height = Radians(Math.Clamp(to.Height, -LightOrbit.MaxHeight, LightOrbit.MaxHeight));
        var (up, flat) = MathF.SinCos(height);
        var direction = Vector3.Transform(new Vector3(0, up, flat), ScenePlacement.Turn(facing + Radians(to.Angle)));
        return PointAt(now with { Position = head + direction * MathF.Max(to.Distance, LightOrbit.MinDistance) }, head);
    }

    /// <summary>
    /// The light turned where it is so its beam meets <paramref name="target"/>. Its roll about the beam is kept as it was against the upright
    /// aim (<see cref="StudioMath.Aim"/>), so a light carried round and back is turned as it was; a beam straight up or down has no upright, so
    /// it leaves there with no roll. A light on the target is left as it is.
    /// </summary>
    public static LightValues PointAt(LightValues light, Vector3 target)
    {
        var towards = target - light.Position;
        if (!(towards.LengthSquared() > 1e-8f))
            return light;
        var beam = Vector3.Transform(LightAim.Forward, light.Rotation);
        var roll = Quaternion.Identity;
        if (beam.X * beam.X + beam.Z * beam.Z > 1e-6f)
        {
            // Only the turn about the beam (+Z), so rounding never leaves the beam beside the target.
            var rest = Quaternion.Inverse(StudioMath.Aim(beam)) * light.Rotation;
            roll = Quaternion.Normalize(new Quaternion(0, 0, rest.Z, rest.W));
        }
        return light with { Rotation = Quaternion.Normalize(StudioMath.Aim(towards) * roll) };
    }

    /// <summary>A light in the setup's frame placed in the world by a frame at <paramref name="centre"/>, <paramref name="yaw"/> and <paramref name="size"/>.</summary>
    public static LightValues Place(LightValues local, Vector3 centre, float yaw, float size)
    {
        var turn = ScenePlacement.Turn(yaw);
        return local with
        {
            Position = centre + Vector3.Transform(local.Position * size, turn),
            Rotation = Quaternion.Normalize(turn * local.Rotation),
            Range = Ranged(local.LightShape) ? local.Range * size : local.Range,
            Intensity = Falloff(local, size),
        };
    }

    /// <summary>A light in the world taken into the frame at <paramref name="centre"/>, <paramref name="yaw"/> and <paramref name="size"/>: <see cref="Place"/>'s inverse.</summary>
    public static LightValues Capture(LightValues world, Vector3 centre, float yaw, float size)
    {
        var back = ScenePlacement.Turn(-yaw);
        return world with
        {
            Position = Vector3.Transform(world.Position - centre, back) / size,
            Rotation = Quaternion.Normalize(back * world.Rotation),
            Range = Ranged(world.LightShape) ? world.Range / size : world.Range,
            Intensity = Falloff(world, 1 / size),
        };
    }

    /// <summary>Size by <paramref name="ratio"/>: the position scaled about the centre, the range with it and the intensity by ratio^(n+1) for falloff type n.</summary>
    public static LightValues Scale(LightValues now, Vector3 centre, float ratio) => now with
    {
        Position = centre + (now.Position - centre) * ratio,
        Range = Ranged(now.LightShape) ? now.Range * ratio : now.Range,
        Intensity = Falloff(now, ratio),
    };

    /// <summary>Turn by <paramref name="radians"/> about the centre's vertical axis: the position and the turn.</summary>
    public static LightValues Rotate(LightValues now, Vector3 centre, float radians)
    {
        var turn = ScenePlacement.Turn(radians);
        return now with
        {
            Position = centre + Vector3.Transform(now.Position - centre, turn),
            Rotation = Quaternion.Normalize(turn * now.Rotation),
        };
    }

    /// <summary>Strength by <paramref name="ratio"/>: the intensity.</summary>
    public static LightValues Brighten(LightValues now, float ratio) => now with { Intensity = now.Intensity * ratio };
}
