using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InstantPose.Game;

/// <summary>
/// One of Slappy's GPose links (IPC v2): the game object indices of the actor doing it and the one it is done to, the action by its place in
/// <see cref="ISlappy.Actions"/>, and its kind by its place in <see cref="ISlappy.Kinds"/> (0 for an action without kinds).
/// </summary>
internal readonly record struct SlappyLink(int Doer, int Other, int Action, int Kind)
{
    /// <summary>Whether it is the same link, whatever its kind: Slappy names a link by its actors and action.</summary>
    public bool Same(SlappyLink other) => (Doer, Other, Action) == (other.Doer, other.Other, other.Action);
}

/// <summary>What Slappy says to a link added (its <c>Gpose.Link.Add</c>); <see cref="Failed"/> when it can't be reached.</summary>
internal enum SlappyAdded
{
    Failed = -1,
    Ok = 0,
    Disabled = 1,
    NotInGPose = 2,
    ActorRefused = 3,
    RuleRefused = 4,
    Full = 5,
    InvalidArgument = 6,
}

/// <summary>Where a link's two ends were in the last drawn frame, in the world: the doer's (<paramref name="From"/>) and the spot it should meet.</summary>
internal readonly record struct SlappyPoints(Vector3 From, Vector3 To);

/// <summary>Moves linked actors so a link's two ends meet, through Instant Pose's own model transforms. Framework thread only.</summary>
internal interface ISlappyAligner
{
    /// <summary>Whether an align runs.</summary>
    bool Busy { get; }

    /// <summary>What the align does, or how the last one ended; null for nothing to say.</summary>
    string? Status { get; }

    /// <summary>
    /// Starts moving the doer (the other when the doer can't be moved) so the action's two points meet, the actors by object index and the action
    /// by Slappy's number. Ignored while one is under way.
    /// </summary>
    void Align(int doer, int other, int action);

    /// <summary>
    /// Moves the actor by <paramref name="move"/> metres in its own frame (x to its left, y up, z the way it faces) and turns it by
    /// <paramref name="yaw"/> radians (to its left when positive, as the game's yaw), as one undo step. Ignored while an align runs.
    /// </summary>
    void Nudge(int actor, Vector3 move, float yaw);

    /// <summary>Stops the align under way, the actor back where it stood.</summary>
    void Cancel();
}

/// <summary>Stands in until the posing core has started (<see cref="SlappyAlign"/> then): does nothing.</summary>
internal sealed class NoSlappyAligner : ISlappyAligner
{
    public static readonly NoSlappyAligner Instance = new();

    public bool Busy => false;

    public string? Status => null;

    public void Align(int doer, int other, int action)
    {
    }

    public void Nudge(int actor, Vector3 move, float yaw)
    {
    }

    public void Cancel()
    {
    }
}

internal enum SlappyFieldType : byte { Float, Int, Bool, Choice }

/// <summary>One setting of a link or an actor, as Slappy's schema describes it: a slider, a checkbox or a list, and the heading it stands under ("" for none).</summary>
internal sealed record SlappyField(string Key, string Label, SlappyFieldType Type, float Min, float Max, float Step, string[] Choices, string Group = "")
{
    /// <summary>The slider's number format, by the step.</summary>
    public string Format => Type == SlappyFieldType.Int || Step >= 1 ? "0" : Step >= .1f ? "0.0" : Step is > 0 and < .01f ? "0.000" : "0.00";
}

/// <summary>
/// Slappy's settings schemas (<c>Gpose.Link.OptionsSchema</c>, <c>Gpose.Actor.SettingsSchema</c>) and the values they describe, so the window
/// draws whatever this Slappy has. Every value is handled as a float: a checkbox's 0 or 1, a list's place in its choices. Nothing throws: JSON that
/// can't be read has no fields and no values. No game access: the offline tests compile this file.
/// </summary>
internal static class SlappyFields
{
    /// <summary>The schema's fields in order; one without a key, of a type not known, or without a usable range or choices is left out.</summary>
    public static IReadOnlyList<SlappyField> Parse(string json)
    {
        if (Document(json) is not { ValueKind: JsonValueKind.Array } root)
            return [];
        var fields = new List<SlappyField>();
        foreach (var item in root.EnumerateArray())
            if (FieldOf(item) is { } field && fields.All(each => each.Key != field.Key))
                fields.Add(field with { Group = Text(item, "group") ?? string.Empty });
        return fields;
    }

    /// <summary>The values by key; empty when the JSON isn't an object.</summary>
    public static IReadOnlyDictionary<string, JsonElement> Values(string json)
    {
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (Document(json) is { ValueKind: JsonValueKind.Object } root)
            foreach (var property in root.EnumerateObject())
                values[property.Name] = property.Value;
        return values;
    }

    /// <summary>The link options that aren't the link's: Slappy keeps them in the user's own settings, for every leash and balloon. A scene never holds or sets them.</summary>
    public static readonly string[] GlobalOptions = ["chainScale", "clearance"];

    /// <summary>A link's options without <see cref="GlobalOptions"/>; "" when nothing else is in them, the text as it is when none is.</summary>
    public static string OwnOptions(string json)
    {
        if (Document(json) is not { ValueKind: JsonValueKind.Object } root)
            return json;
        var own = root.EnumerateObject().Where(option => !GlobalOptions.Contains(option.Name)).ToList();
        return own.Count == root.EnumerateObject().Count() ? json
            : own.Count == 0 ? string.Empty
            : $"{{{string.Join(",", own.Select(option => $"{JsonSerializer.Serialize(option.Name)}:{option.Value.GetRawText()}"))}}}";
    }

    /// <summary>Whether the text is a JSON object.</summary>
    public static bool IsObject(string json) => Document(json) is { ValueKind: JsonValueKind.Object };

    /// <summary>The field's value; one missing or of another type reads as the field's least (a checkbox off, the first choice).</summary>
    public static float Value(SlappyField field, IReadOnlyDictionary<string, JsonElement> values)
    {
        if (!values.TryGetValue(field.Key, out var value))
            return field.Min;
        return value.ValueKind switch
        {
            JsonValueKind.True => 1,
            JsonValueKind.Number when value.TryGetSingle(out var number) && float.IsFinite(number) => number,
            JsonValueKind.String when field.Type == SlappyFieldType.Choice => Math.Max(0, Array.IndexOf(field.Choices, value.GetString())),
            _ => field.Min,
        };
    }

    /// <summary>The value on the field's steps and within its range.</summary>
    public static float Snap(SlappyField field, float value)
    {
        var step = field.Type == SlappyFieldType.Float ? field.Step : MathF.Max(1, field.Step);
        return Math.Clamp(step > 0 ? field.Min + MathF.Round((value - field.Min) / step) * step : value, field.Min, field.Max);
    }

    /// <summary>The partial update that sets the field to <paramref name="value"/>; a list goes back as it came, by name or by number.</summary>
    public static string Change(SlappyField field, float value, IReadOnlyDictionary<string, JsonElement> values)
    {
        JsonNode node = field.Type switch
        {
            SlappyFieldType.Bool => value != 0,
            SlappyFieldType.Int => (int)MathF.Round(value),
            SlappyFieldType.Choice when values.TryGetValue(field.Key, out var was) && was.ValueKind == JsonValueKind.String => field.Choices[Place(field, value)],
            SlappyFieldType.Choice => Place(field, value),
            _ => value,
        };
        return new JsonObject { [field.Key] = node }.ToJsonString();
    }

    /// <summary>The choice a value stands for, within the list.</summary>
    public static int Place(SlappyField field, float value) => Math.Clamp((int)MathF.Round(value), 0, field.Choices.Length - 1);

    private static SlappyField? FieldOf(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || Text(item, "key") is not { Length: > 0 } key)
            return null;
        var label = Text(item, "label") is { Length: > 0 } named ? named : key;
        switch (Text(item, "type"))
        {
            case "bool":
                return new SlappyField(key, label, SlappyFieldType.Bool, 0, 1, 1, []);
            case "choice":
                var choices = item.TryGetProperty("choices", out var list) && list.ValueKind == JsonValueKind.Array
                    ? list.EnumerateArray().Select(choice => choice.ValueKind == JsonValueKind.String ? choice.GetString()! : choice.ToString()).ToArray() : [];
                return choices.Length == 0 ? null : new SlappyField(key, label, SlappyFieldType.Choice, 0, choices.Length - 1, 1, choices);
            case var type and ("float" or "int"):
                if (Number(item, "min") is not { } min || Number(item, "max") is not { } max || min >= max)
                    return null;
                return new SlappyField(key, label, type == "int" ? SlappyFieldType.Int : SlappyFieldType.Float, min, max, MathF.Max(0, Number(item, "step") ?? 0), []);
            default:
                return null;
        }
    }

    private static string? Text(JsonElement item, string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static float? Number(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out var number) && float.IsFinite(number) ? number : null;

    private static JsonElement? Document(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>What Slappy says of an actor (<c>Gpose.Actor.State</c>): whether it offers it, its penis and the holes set on it, how far down it crouches and whether it can.</summary>
internal sealed record SlappyActorState(bool Offered, bool HasPenis, IReadOnlyList<string> Holes, float Crouch, bool CanCrouch)
{
    /// <summary>The furthest crouch: 1 is a full squat, 2 sat right down (Slappy's <c>CrouchMost</c>).</summary>
    public const float MostCrouch = 2;

    /// <summary>The state read, each part missing or of another type as off; null when it isn't a JSON object.</summary>
    public static SlappyActorState? Parse(string json)
    {
        if (!SlappyFields.IsObject(json))
            return null;
        var values = SlappyFields.Values(json);
        bool On(string key) => values.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.True;
        IReadOnlyList<string> holes = values.TryGetValue("holes", out var list) && list.ValueKind == JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(hole => hole.ValueKind == JsonValueKind.String).Select(hole => hole.GetString()!)] : [];
        var crouch = values.TryGetValue("crouch", out var level) && level.ValueKind == JsonValueKind.Number && level.TryGetSingle(out var down) && float.IsFinite(down) ? down : 0;
        return new SlappyActorState(On("offered"), On("hasPenis"), holes, crouch, On("canCrouch"));
    }

    /// <summary>The line under the actor's name: its penis and the holes set up on its body.</summary>
    public string Summary => string.Join(" · ", new[] { HasPenis ? "Has a penis" : null, Holes.Count > 0 ? $"Spots set up: {string.Join(", ", Holes)}" : null }.Where(part => part != null)) is
        { Length: > 0 } text ? text : "No spots set up on this body yet.";
}
