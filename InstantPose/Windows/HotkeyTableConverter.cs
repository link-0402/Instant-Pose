using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace InstantPose.Windows;

/// <summary>
/// Reads the saved hotkeys, leaving out what this version can't: an action a newer version added (after going back to an older one) or a binding
/// that isn't one. Read as Newtonsoft does by itself, one such name fails the whole configuration, and the plugin doesn't load. Written as usual.
/// </summary>
internal sealed class HotkeyTableConverter : JsonConverter<Dictionary<HotkeyAction, HotkeyBinding>>
{
    public override bool CanWrite => false;

    public override Dictionary<HotkeyAction, HotkeyBinding>? ReadJson(JsonReader reader, Type objectType, Dictionary<HotkeyAction, HotkeyBinding>? existingValue,
        bool hasExistingValue, JsonSerializer serializer)
    {
        var table = existingValue ?? [];
        if (reader.TokenType == JsonToken.Null || JToken.Load(reader) is not JObject saved)
            return table;
        foreach (var (name, value) in saved)
        {
            // A name only: TryParse alone takes any number too.
            if (!Enum.IsDefined(typeof(HotkeyAction), name) || !Enum.TryParse<HotkeyAction>(name, out var action))
                continue;
            try
            {
                if (value?.ToObject<HotkeyBinding>(serializer) is { } binding)
                    table[action] = binding;
            }
            catch (JsonException)
            {
                // Its default stays.
            }
        }
        return table;
    }

    public override void WriteJson(JsonWriter writer, Dictionary<HotkeyAction, HotkeyBinding>? value, JsonSerializer serializer) => throw new NotSupportedException();
}