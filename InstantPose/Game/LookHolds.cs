using System.Numerics;

namespace InstantPose.Game;

/// <summary>
/// The values P7.5 holds on an actor's draw objects (p7-map rows 155 and 156): the tints of the body and both weapons, the four wetness fields
/// (ClientStructs' <c>CharacterBase</c> names) and the skin, muscle tone, lip, hair, highlight, eye and feature colours of a human's
/// <c>CustomizeParameter</c> constant buffer. Each is one <see cref="Vector4"/> whose first <see cref="HeldLayout.Components"/> components mean
/// something (a wetness or the muscle tone is X alone).
/// </summary>
internal enum HeldField
{
    CharacterTint,
    MainHandTint,
    OffHandTint,
    WeatherWetness,
    SwimmingWetness,
    WetnessDepth,
    ForcedWetness,
    SkinColor,
    MuscleTone,
    LipColor,
    HairColor,
    HighlightsColor,
    LeftEyeColor,
    RightEyeColor,
    FeatureColor,
}

/// <summary>The held fields as bits, one per <see cref="HeldField"/>, and their groups: the Extended section's and the Shader section's.</summary>
[Flags]
internal enum HeldFields : uint
{
    None = 0,
    CharacterTint = 1u << 0,
    MainHandTint = 1u << 1,
    OffHandTint = 1u << 2,
    WeatherWetness = 1u << 3,
    SwimmingWetness = 1u << 4,
    WetnessDepth = 1u << 5,
    ForcedWetness = 1u << 6,
    SkinColor = 1u << 7,
    MuscleTone = 1u << 8,
    LipColor = 1u << 9,
    HairColor = 1u << 10,
    HighlightsColor = 1u << 11,
    LeftEyeColor = 1u << 12,
    RightEyeColor = 1u << 13,
    FeatureColor = 1u << 14,
    Tints = CharacterTint | MainHandTint | OffHandTint,
    Wetness = WeatherWetness | SwimmingWetness | WetnessDepth | ForcedWetness,
    Extended = Tints | Wetness,
    Shader = SkinColor | MuscleTone | LipColor | HairColor | HighlightsColor | LeftEyeColor | RightEyeColor | FeatureColor,
    All = Extended | Shader,
}

/// <summary>The draw object a held field lives on: the body's (a human's for the shader colours) or a weapon's.</summary>
internal enum HeldObject
{
    Body,
    MainHand,
    OffHand,
}

/// <summary>
/// Where each held field lives (p7-map section 3, ClientStructs 7.58.1.9524): the tints in <c>CharacterBase.Tint</c> (+0x290) of the body and
/// of each weapon's draw object, the wetness in <c>CharacterBase.WeatherWetness</c>, <c>SwimmingWetness</c>, <c>WetnessDepth</c> and
/// <c>ForcedWetness</c> (+0x2E0 to +0x2EC; Brio's <c>Wetness</c> is <c>SwimmingWetness</c>), the shader colours in <c>CustomizeParameter</c>
/// by ClientStructs' names: <c>SkinColor</c> (XYZ the skin, W the muscle tone, Brio's), <c>LipColor</c>, <c>MainColor</c> (hair),
/// <c>MeshColor</c> (highlights), <c>LeftColor</c> (+0x40, the left eye), <c>RightColor</c> (+0x50, the right eye; Brio's
/// <c>BrioHuman.ShaderParams</c> has the two swapped) and <c>OptionColor</c> (feature). A field writes only its own components: the eyes'
/// fourth and the skin's muscle tone are left as found. No game access: the offline tests compile this file.
/// </summary>
internal static class HeldLayout
{
    public const int Count = 15;

    public static readonly HeldField[] All = Enum.GetValues<HeldField>();

    public static HeldFields Bit(HeldField field) => (HeldFields)(1u << (int)field);

    /// <summary>The fields among <paramref name="fields"/>, in order.</summary>
    public static IEnumerable<HeldField> In(HeldFields fields) => All.Where(field => (fields & Bit(field)) != 0);

    /// <summary>The field by its name (case ignored), or null.</summary>
    public static HeldField? Find(string name) => Enum.TryParse<HeldField>(name, true, out var field) && Enum.IsDefined(field) ? field : null;

    /// <summary>The components of the field's <see cref="Vector4"/> that mean something.</summary>
    public static int Components(HeldField field) => field switch
    {
        HeldField.CharacterTint or HeldField.MainHandTint or HeldField.OffHandTint or HeldField.LipColor => 4,
        HeldField.WeatherWetness or HeldField.SwimmingWetness or HeldField.WetnessDepth or HeldField.ForcedWetness or HeldField.MuscleTone => 1,
        _ => 3,
    };

    public static HeldObject Object(HeldField field) => field switch
    {
        HeldField.MainHandTint => HeldObject.MainHand,
        HeldField.OffHandTint => HeldObject.OffHand,
        _ => HeldObject.Body,
    };

    /// <summary>Whether the field is a shader colour, shown through Brio's colour transform (<see cref="ShaderColour"/>); the muscle tone isn't.</summary>
    public static bool Coloured(HeldField field) => (Bit(field) & HeldFields.Shader & ~HeldFields.MuscleTone) != 0;

    /// <summary>The ClientStructs field it is written to, with its component when it shares the vector.</summary>
    public static string Source(HeldField field) => field switch
    {
        HeldField.CharacterTint => "CharacterBase.Tint (body)",
        HeldField.MainHandTint => "CharacterBase.Tint (main hand weapon)",
        HeldField.OffHandTint => "CharacterBase.Tint (off hand weapon)",
        HeldField.WeatherWetness => "CharacterBase.WeatherWetness",
        HeldField.SwimmingWetness => "CharacterBase.SwimmingWetness",
        HeldField.WetnessDepth => "CharacterBase.WetnessDepth",
        HeldField.ForcedWetness => "CharacterBase.ForcedWetness",
        HeldField.SkinColor => "CustomizeParameter.SkinColor (XYZ)",
        HeldField.MuscleTone => "CustomizeParameter.SkinColor (W)",
        HeldField.LipColor => "CustomizeParameter.LipColor",
        HeldField.HairColor => "CustomizeParameter.MainColor",
        HeldField.HighlightsColor => "CustomizeParameter.MeshColor",
        HeldField.LeftEyeColor => "CustomizeParameter.LeftColor (XYZ)",
        HeldField.RightEyeColor => "CustomizeParameter.RightColor (XYZ)",
        _ => "CustomizeParameter.OptionColor",
    };

    /// <summary>The byte offset in <c>CustomizeParameter</c> of the vector a shader field writes into (p7-map section 3), or -1.</summary>
    public static int ShaderOffset(HeldField field) => field switch
    {
        HeldField.SkinColor or HeldField.MuscleTone => 0x00,
        HeldField.LipColor => 0x10,
        HeldField.HairColor => 0x20,
        HeldField.HighlightsColor => 0x30,
        HeldField.LeftEyeColor => 0x40,
        HeldField.RightEyeColor => 0x50,
        HeldField.FeatureColor => 0x60,
        _ => -1,
    };

    /// <summary>The name the Appearance tab shows.</summary>
    public static string Label(HeldField field) => field switch
    {
        HeldField.CharacterTint => "Character tint",
        HeldField.MainHandTint => "Main hand tint",
        HeldField.OffHandTint => "Off hand tint",
        HeldField.WeatherWetness => "Weather wetness",
        HeldField.SwimmingWetness => "Swimming wetness",
        HeldField.WetnessDepth => "Wetness depth",
        HeldField.ForcedWetness => "Forced wetness",
        HeldField.SkinColor => "Skin",
        HeldField.MuscleTone => "Muscle tone",
        HeldField.LipColor => "Lips",
        HeldField.HairColor => "Hair",
        HeldField.HighlightsColor => "Highlights",
        HeldField.LeftEyeColor => "Left eye",
        HeldField.RightEyeColor => "Right eye",
        _ => "Feature",
    };

    /// <summary>Whether the field's components are the same in both, bit for bit (a NaN read twice is the same value).</summary>
    public static bool Same(HeldField field, Vector4 a, Vector4 b)
    {
        for (var i = 0; i < Components(field); i++)
            if (BitConverter.SingleToInt32Bits(a[i]) != BitConverter.SingleToInt32Bits(b[i]))
                return false;
        return true;
    }

    /// <summary>Whether the field's components are all finite numbers.</summary>
    public static bool Finite(HeldField field, Vector4 value)
    {
        for (var i = 0; i < Components(field); i++)
            if (!float.IsFinite(value[i]))
                return false;
        return true;
    }
}

/// <summary>
/// Brio's colour transform for the shader colours (<c>UI/Controls/Editors/AppearanceEditorCommon.cs</c>, GPL-3.0, which credits Glamourer's
/// <c>MaterialValueManager</c>): the buffer holds the colour squared (near linear light) and the editor shows its square root (near sRGB), each
/// component on its own. Here the root keeps the sign as the square does, so the two undo each other for every finite value; Brio's root
/// drops it, which turns a negative stored component positive on its way through the editor. No game access: the offline tests compile this file.
/// </summary>
internal static class ShaderColour
{
    public static float Square(float value) => value < 0 ? -value * value : value * value;

    public static float Root(float value) => value < 0 ? -MathF.Sqrt(-value) : MathF.Sqrt(value);

    /// <summary>A stored colour as the editor shows it.</summary>
    public static Vector4 ToDisplay(Vector4 stored) => new(Root(stored.X), Root(stored.Y), Root(stored.Z), Root(stored.W));

    /// <summary>A colour from the editor as the buffer stores it.</summary>
    public static Vector4 ToStored(Vector4 shown) => new(Square(shown.X), Square(shown.Y), Square(shown.Z), Square(shown.W));
}

/// <summary>
/// Whether a human's colour buffer (<c>Human.CustomizeParameterCBuffer</c>) can be read, each stage on its own so a refusal names the one that
/// failed: a draw object, a human one, its buffer, ClientStructs' readable rule (<c>ConstantBuffer.TryGetSourcePointer</c> gives no pointer
/// while <c>Flags &amp; 0x4003</c>), room for the colours, and the contents pointer. No game access: the offline tests compile this file.
/// </summary>
internal static class ShaderBuffer
{
    /// <summary>The <c>ConstantBuffer.Flags</c> bits under which ClientStructs gives no contents pointer.</summary>
    public const int UnreadableFlags = 0x4003;

    /// <summary>Why the colours can't be read, or null when they can.</summary>
    public static string? Problem(bool drawObject, bool human, bool buffer, int flags, int byteSize, bool contents, int needed) =>
        !drawObject ? "it has no draw object"
        : !human ? "its draw object isn't a human"
        : !buffer ? "its draw object has no colour buffer"
        : (flags & UnreadableFlags) != 0 ? $"its colour buffer isn't readable (flags 0x{flags:X}, 0x{flags & UnreadableFlags:X} of them under 0x{UnreadableFlags:X})"
        : byteSize < needed ? $"its colour buffer holds {byteSize} bytes, fewer than the {needed} the colours take"
        : !contents ? "its colour buffer has no contents"
        : null;
}

/// <summary>
/// The held fields of an actor read at once: each field's value, the fields that can be read now (a weapon drawn, a human's constant buffer
/// there) and the addresses of the draw objects they live on, each field's value meaning nothing unless it is readable; why the shader colours
/// can't be read, when the game layer says (<see cref="ShaderBuffer.Problem"/>).
/// </summary>
internal sealed record HeldRead(Vector4[] Values, HeldFields Readable, nint Body, nint MainHand, nint OffHand, string? ShaderProblem = null)
{
    public Vector4 this[HeldField field] => Values[(int)field];

    public nint ObjectOf(HeldField field) => HeldLayout.Object(field) switch
    {
        HeldObject.MainHand => MainHand,
        HeldObject.OffHand => OffHand,
        _ => Body,
    };
}

/// <summary>
/// The game calls behind <see cref="LookHolds"/> (<c>AppearanceGame</c>), on one actor named by object index and address. A write refuses an
/// index outside the GPose actors and an object no longer at its index, and writes only the field's own components. Framework thread only.
/// </summary>
internal interface IHeldGame
{
    bool InGPose { get; }

    /// <summary>The tracked GPose actor at the index while it still sits there, or null.</summary>
    LookActor? Tracked(int objectIndex);

    /// <summary>Whether the object table still holds a character at the actor's index and address.</summary>
    bool Exists(LookActor actor);

    /// <summary>The held fields as the actor's draw objects have them now, or null when the actor can't be read.</summary>
    HeldRead? ReadHeld(LookActor actor);

    /// <summary>Writes the field's components of <paramref name="value"/> into the draw object it lives on now.</summary>
    void WriteHeld(LookActor actor, HeldField field, Vector4 value);
}

/// <summary>
/// One held field: our value, and the value first found on the draw object it was first held on (<see cref="FirstObject"/>), which is what a
/// release and an unload put back, only on that same draw object. <see cref="Rewrites"/> counts the ticks that found the field changed and
/// wrote it again (p7-map open checks 4 and 5).
/// </summary>
internal sealed class HeldValue(Vector4 value, Vector4 first, nint firstObject)
{
    public Vector4 Value { get; set; } = value;

    public Vector4 First { get; set; } = first;

    public nint FirstObject { get; set; } = firstObject;

    public int Rewrites { get; set; }
}

/// <summary>One actor's held fields: the actor (object index and address) and each field held.</summary>
internal sealed class HeldEntry(LookActor actor)
{
    public LookActor Actor { get; } = actor;

    public Dictionary<HeldField, HeldValue> Fields { get; } = [];

    public HeldFields Held => Fields.Keys.Aggregate(HeldFields.None, (held, one) => held | HeldLayout.Bit(one));
}

/// <summary>What a put back did for one actor: how, and the fields it wrote.</summary>
internal sealed record HeldRestore(LookActor Actor, string Path, HeldFields Written);

/// <summary>
/// The held values (p7-map decisions 6 and 9, rows 155, 156 and 163): tints, wetness and shader colours set on a GPose actor and written again
/// every framework tick while set (Ktisis's per-frame wetness, <c>Scene/Entities/Game/ActorEntity.cs</c> lines 106 to 115, GPL-3.0), with no
/// hook: <see cref="Step"/> reads each held field and writes ours where the game changed it. Every set passes the guard first: an object index in
/// the GPose range (<see cref="GPoseIndices"/>, never your real character 0 or the world below 201), a tracked GPose actor still at its
/// address, GPose on. The first set of a field keeps the value found on its draw object; a redraw or a weapon change makes a new draw object,
/// whose own value becomes the first found before ours is written on it, so a put back never writes an old object's value on a new one. A
/// release puts the field's first-found value back once, only on that same draw object, and stops holding it. An unload in GPose puts every
/// field back the same way (our spawns, deleted next, left unwritten); GPose's end, a zone change and logout forget every held field with no
/// game call, as does an actor that goes; another actor at the index starts its own entry, the old one forgotten unwritten. No game access:
/// the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class LookHolds(IHeldGame game, Action<string>? warn = null)
{
    private readonly Dictionary<int, HeldEntry> entries = [];

    public int Count => entries.Count;

    public IReadOnlyCollection<HeldEntry> Entries => entries.Values;

    /// <summary>Writes made by <see cref="Step"/> since the plugin started: the ticks that found a held field changed.</summary>
    public long Rewrites { get; private set; }

    /// <summary>The entry at the index, or null.</summary>
    public HeldEntry? Find(int objectIndex) => entries.GetValueOrDefault(objectIndex);

    /// <summary>The held fields of the actor at the index, while the entry is that actor's (index and address).</summary>
    public HeldFields HeldOn(int objectIndex, nint address) =>
        entries.TryGetValue(objectIndex, out var entry) && entry.Actor == new LookActor(objectIndex, address) ? entry.Held : HeldFields.None;

    /// <summary>The guard for a set: the tracked GPose actor at the index, in GPose; or why not.</summary>
    public (LookActor? Actor, string? Problem) Resolve(int objectIndex)
    {
        if (ActorAppearances.OutOfRange(objectIndex) is { } outside)
            return (null, outside);
        if (!game.InGPose)
            return (null, ActorAppearances.NotGPosing);
        if (game.Tracked(objectIndex) is not { } actor || !game.Exists(actor))
            return (null, $"Object {objectIndex} isn't a tracked GPose actor.");
        return (actor, null);
    }

    /// <summary>The held fields of the tracked actor at the index as read now (no first value taken), or null.</summary>
    public HeldRead? Read(int objectIndex) => game.Tracked(objectIndex) is { } actor ? game.ReadHeld(actor) : null;

    /// <summary>
    /// Holds <paramref name="values"/> on the actor from now on and writes them at once. Every value is checked before any is written: a finite
    /// number in each of the field's components, and a field that can be read now (its draw object there). Null, or why nothing was written.
    /// </summary>
    public string? Set(int objectIndex, IReadOnlyDictionary<HeldField, Vector4> values)
    {
        var (resolved, problem) = Resolve(objectIndex);
        if (resolved is not { } actor)
            return problem;
        if (values.Count == 0)
            return "Give a value to set.";
        if (game.ReadHeld(actor) is not { } now)
            return $"Actor {objectIndex} can't be read (isn't it drawn yet?).";
        foreach (var (field, value) in values)
        {
            if (!HeldLayout.Finite(field, value))
                return $"{HeldLayout.Label(field)}: {value} isn't a finite number in every part.";
            if ((now.Readable & HeldLayout.Bit(field)) == 0)
                return $"{HeldLayout.Label(field)} can't be set: {Unreadable(field, now)}.";
        }
        if (!entries.TryGetValue(objectIndex, out var entry) || entry.Actor != actor)
            entries[objectIndex] = entry = new HeldEntry(actor);
        foreach (var (field, value) in values)
        {
            var at = now.ObjectOf(field);
            if (!entry.Fields.TryGetValue(field, out var held) || held.FirstObject != at)
                entry.Fields[field] = held = new HeldValue(value, now[field], at);
            held.Value = value;
            game.WriteHeld(actor, field, value);
        }
        return null;
    }

    /// <summary>
    /// Stops holding <paramref name="fields"/> on the actor at the index: each one's first-found value put back once, only on the draw object it
    /// was found on, then forgotten. An entry whose actor is no longer the tracked one there is forgotten unwritten. Null, or why not.
    /// </summary>
    public string? Release(int objectIndex, HeldFields fields)
    {
        if (ActorAppearances.OutOfRange(objectIndex) is { } outside)
            return outside;
        if (!entries.TryGetValue(objectIndex, out var entry))
            return null;
        if (game.Tracked(objectIndex) != entry.Actor || !game.Exists(entry.Actor))
        {
            entries.Remove(objectIndex);
            return null;
        }
        PutBack(entry, fields);
        foreach (var field in HeldLayout.In(fields))
            entry.Fields.Remove(field);
        if (entry.Fields.Count == 0)
            entries.Remove(objectIndex);
        return null;
    }

    /// <summary>
    /// Called every framework tick: each held field written again where the game changed it. An actor no longer the tracked one at its index is
    /// forgotten with no call; a field whose draw object isn't there is skipped (still held); on a new draw object its own value becomes the
    /// first found before ours is written. Out of GPose everything is forgotten with no call.
    /// </summary>
    public void Step()
    {
        if (entries.Count == 0)
            return;
        if (!game.InGPose)
        {
            entries.Clear();
            return;
        }
        foreach (var entry in entries.Values.ToList())
        {
            var actor = entry.Actor;
            if (game.Tracked(actor.ObjectIndex) != actor || !game.Exists(actor))
            {
                entries.Remove(actor.ObjectIndex);
                continue;
            }
            if (game.ReadHeld(actor) is not { } now)
                continue;
            foreach (var (field, held) in entry.Fields)
            {
                if ((now.Readable & HeldLayout.Bit(field)) == 0)
                    continue;
                var at = now.ObjectOf(field);
                if (at != held.FirstObject)
                {
                    held.First = now[field];
                    held.FirstObject = at;
                }
                if (HeldLayout.Same(field, now[field], held.Value))
                    continue;
                game.WriteHeld(actor, field, held.Value);
                held.Rewrites++;
                Rewrites++;
            }
        }
    }

    /// <summary>The tracker dropped the actor at the index: its held fields are forgotten, nothing written.</summary>
    public bool ActorGone(int objectIndex) => entries.Remove(objectIndex);

    /// <summary>
    /// The exit path (p7-map section 5). A zone change, logout and GPose's end forget every held field with no game call (the game takes the
    /// GPose actors down). An unload in GPose puts every held field's first-found value back on the draw object it was found on, while the actor
    /// is still the tracked one at its address; an actor <paramref name="deletedNext"/> names (our spawns) is left unwritten. What each did.
    /// </summary>
    public List<HeldRestore> Exit(LookExit exit, Func<int, bool>? deletedNext = null)
    {
        var all = entries.Values.OrderBy(entry => entry.Actor.ObjectIndex).ToList();
        entries.Clear();
        var results = new List<HeldRestore>();
        if (exit is LookExit.ZoneChanged or LookExit.Logout or LookExit.GPoseEnded)
            return results;
        foreach (var entry in all)
        {
            try
            {
                results.Add(deletedNext?.Invoke(entry.Actor.ObjectIndex) == true
                    ? new HeldRestore(entry.Actor, "left: our spawn is deleted next", HeldFields.None)
                    : PutBack(entry, HeldFields.All));
            }
            catch (Exception e)
            {
                warn?.Invoke($"Putting the held values of actor {entry.Actor.ObjectIndex} back failed ({exit}): {e.GetType().Name}: {e.Message}");
                results.Add(new HeldRestore(entry.Actor, $"failed: {e.Message}", HeldFields.None));
            }
        }
        return results;
    }

    /// <summary>
    /// Why a field can't be read: its weapon isn't drawn, or the actor has no human constant buffer (the stage that failed when
    /// <paramref name="read"/> says), or no draw object.
    /// </summary>
    public static string Unreadable(HeldField field, HeldRead? read = null) => HeldLayout.Object(field) switch
    {
        HeldObject.MainHand => "no main hand weapon is drawn",
        HeldObject.OffHand => "no off hand weapon is drawn",
        _ when (HeldLayout.Bit(field) & HeldFields.Shader) != 0 => read?.ShaderProblem ?? "its draw object isn't a human with its colours readable",
        _ => "it has no draw object",
    };

    private HeldRestore PutBack(HeldEntry entry, HeldFields fields)
    {
        var actor = entry.Actor;
        // The guard for a put back: the actor must still be the tracked GPose actor the entry came from.
        if (ActorAppearances.OutOfRange(actor.ObjectIndex) != null || game.Tracked(actor.ObjectIndex) != actor || !game.Exists(actor))
            return new HeldRestore(actor, "left: the actor changed or went", HeldFields.None);
        if (game.ReadHeld(actor) is not { } now)
            return new HeldRestore(actor, "left: it can't be read", HeldFields.None);
        var written = HeldFields.None;
        foreach (var (field, held) in entry.Fields)
        {
            var bit = HeldLayout.Bit(field);
            // A new draw object has the game's own value: nothing of ours to take back.
            if ((fields & bit) == 0 || (now.Readable & bit) == 0 || now.ObjectOf(field) != held.FirstObject || HeldLayout.Same(field, now[field], held.First))
                continue;
            game.WriteHeld(actor, field, held.First);
            written |= bit;
        }
        return new HeldRestore(actor, written == HeldFields.None ? "nothing to put back" : "put back", written);
    }
}
