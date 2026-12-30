using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// One prop's saved fields as a plain record (p8-map section 4; props had none before P8): its label, model, stains, transform and whether it
/// is hidden, as <see cref="PropView"/> holds them. Scene files embed it with the transform in the scene's frame (<see cref="SceneFrame.Prop"/>),
/// and with its <paramref name="Link"/> when it is attached to a bone (P9.5).
/// </summary>
internal sealed record PropRecord(string Label, PropModel Model, byte Stain0, byte Stain1, ActorTransform Transform, bool Hidden = false,
    BoneLinkRecord? Link = null, MinionChoice? Minion = null);

/// <summary>
/// <see cref="PropRecord"/>'s JSON, with no file and no game, in <see cref="CameraRecords"/>' pattern: every number written as JSON writes a
/// float, so a record round-trips exactly; the model ids, stains and vectors as arrays. A record is refused, with why, for another version, a
/// missing key, an empty label or one longer than <see cref="MaxLabel"/>, model set 0, an id or stain outside its whole-number range, or a
/// transform that isn't valid (<see cref="ActorTransform.IsValid"/>: not finite, no turn, scaled to nothing), or a bone link that can't be used
/// (<see cref="BoneLinkRecords"/>; without the key a record reads as unlinked, so older files read as before at the same version). The offline
/// tests compile this file.
/// </summary>
internal static class PropRecords
{
    public const int Version = 1;

    public const int MaxLabel = 256;

    public static PropRecord From(PropView view) => new(view.Label, view.Model, view.Stain0, view.Stain1, view.Transform, view.Hidden, Minion: view.Minion);

    /// <summary>Why the record can't be kept or written, or null. What <see cref="Read"/> refuses.</summary>
    public static string? Problem(PropRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.Label))
            return "It has no label.";
        if (record.Label.Length > MaxLabel)
            return $"Its label is longer than {MaxLabel} characters.";
        // A minion never carries a weapon model, so older readers safely skip the prop.
        if (record.Minion is { } minion && (record.Model != default || record.Stain0 != 0 || record.Stain1 != 0 || !minion.Valid()))
            return "It has an invalid minion mod or options.";
        if (record.Minion == null && record.Model.IsEmpty)
            return "It has no model.";
        if (!record.Transform.IsValid)
            return "Its transform is invalid or scaled to zero.";
        return record.Link is { } link ? BoneLinkRecords.Problem(link) : null;
    }

    /// <summary>The record as JSON; the caller checked it (<see cref="Problem"/>), as a non-finite number can't be written.</summary>
    public static JsonObject Write(PropRecord record)
    {
        var root = new JsonObject
        {
            ["Version"] = Version,
            ["Label"] = record.Label,
            ["Model"] = new JsonArray(record.Model.Set, record.Model.Secondary, record.Model.Variant),
            ["Stains"] = new JsonArray(record.Stain0, record.Stain1),
            ["Hidden"] = record.Hidden,
            ["Transform"] = SceneRecords.Write(record.Transform),
            [BoneLinkRecords.Key] = BoneLinkRecords.Write(record.Link),
        };
        if (record.Minion != null)
            root["Minion"] = JsonSerializer.SerializeToNode(record.Minion);
        return root;
    }

    /// <summary>The record in <paramref name="node"/>, or null with why it can't be read.</summary>
    public static PropRecord? Read(JsonNode? node, out string? problem)
    {
        try
        {
            problem = null;
            if (node is not JsonObject root)
                return Refuse("it isn't a JSON object", out problem);
            var version = CameraRecords.Required(root, "Version").GetValue<int>();
            if (version != Version)
                return Refuse(version > Version ? $"it was saved by a newer version (file version {version}); update the plugin to load it" : $"its file version {version} isn't supported", out problem);
            var model = SceneRecords.Wholes(root, "Model", 3, ushort.MaxValue);
            var stains = SceneRecords.Wholes(root, "Stains", 2, byte.MaxValue);
            if (root["Minion"] is { } custom && custom["Options"] is not JsonArray { Count: <= MinionChoice.MaxGroups })
                return Refuse("invalid minion options", out problem);
            var record = new PropRecord(CameraRecords.Required(root, "Label").GetValue<string>().Trim(), new PropModel((ushort)model[0], (ushort)model[1], (ushort)model[2]),
                (byte)stains[0], (byte)stains[1], SceneRecords.TransformOf(root, "Transform"), CameraRecords.Required(root, "Hidden").GetValue<bool>(),
                BoneLinkRecords.Read(root), root["Minion"]?.Deserialize<MinionChoice>());
            if (Problem(record) is { } why)
                return Refuse(why.TrimEnd('.'), out problem);
            return record;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException or KeyNotFoundException or InvalidDataException or OverflowException or ArgumentException)
        {
            return Refuse(e.Message.TrimEnd('.'), out problem);
        }
    }

    private static PropRecord? Refuse(string why, out string? problem)
    {
        problem = $"The prop record can't be read: {why}.";
        return null;
    }
}
