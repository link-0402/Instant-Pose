using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InstantPose.Game;

/// <summary>What a record's positions are relative to: the GPose target, your GPose character (object 201), or nothing (they are the world's).</summary>
internal enum CameraAnchor
{
    None,
    Target,
    You,
}

/// <summary>
/// An orbit target by actor rather than by address, so another GPose session can find it: your GPose character (<paramref name="You"/>, object
/// 201 in any session), else the actor the Actors list shows as <paramref name="Name"/> (its renamed name, else the game's), case ignored. A
/// "you" link keeps the name too, for the panel.
/// </summary>
internal sealed record CameraOrbitLink(bool You, string? Name);

/// <summary>
/// A camera's tracked bones (row 106) by actor rather than by address: the mode, the actor as <see cref="CameraOrbitLink"/> names it (null in a
/// scene, which keeps it by the actor's id), and the body bones by name, compared by value.
/// </summary>
internal sealed record CameraTrackLink(CameraTrackMode Mode, CameraOrbitLink? Actor, IReadOnlyList<string> Bones)
{
    public bool Equals(CameraTrackLink? other) => other is not null && Mode == other.Mode && Actor == other.Actor && Bones.SequenceEqual(other.Bones);

    public override int GetHashCode() => HashCode.Combine(Mode, Actor, Bones.Count);
}

/// <summary>
/// One camera's saved fields as a plain record (rows 109 and 113 of the adoption plan; the user's ruling of 2026-12-03 for a JSON record rather
/// than Brio's MessagePack of its whole camera object): its kind (Game or Free), name, the setup (offset, fixed position, lifted distance and
/// pitch limits, collision off, portrait; <see cref="CameraSetup.Orbit"/> and <see cref="CameraSetup.Track"/> always null here, the orbit is
/// <see cref="Orbit"/> and the tracked bones <see cref="Track"/>, an optional key that older files lack, as are the orthographic view and its
/// height, P9.9's), the view (angle,
/// pan, distance, FoV offset, the user's roll), and a free camera's pose, speed, Move2D and movement switch. The fixed position and the free
/// pose's position are relative to <see cref="Anchor"/> (Brio's camera presets relative to the local player, <c>Services/PresetSystem.cs</c>;
/// Ktisis's scene cameras relative to the actors, <c>Services/Data/SceneDataService.cs</c>); the offset is in the camera's own axes
/// (<see cref="CameraSetup.Offset"/>) and stays as it is. Positions only: the angles and the free camera's yaw stay the world's. Presets keep it
/// in their file; P8's scene files and GPose Together's camera objects embed the same JSON.
/// </summary>
internal sealed record CameraRecord(CameraKind Kind, string Name, CameraSetup Setup, CameraView View, FreeState? Free = null, CameraOrbitLink? Orbit = null,
    CameraAnchor Anchor = CameraAnchor.None, CameraTrackLink? Track = null);

/// <summary>
/// <see cref="CameraRecord"/>'s maths and JSON, with no file and no game: a camera's live values made relative to an anchor and placed back by
/// another, and the record written to and read from a <see cref="JsonObject"/> (P8 embeds the object; the preset store writes it). Every number
/// is written as JSON writes a float, which reads back to the same float, so a record round-trips exactly; vectors are arrays. A record read
/// back is refused, with why, for another version, a kind other than Game or Free, an empty name, a missing or non-finite number, or a free
/// camera without its free part, or tracking with an unknown mode or without sound bone names. Its JSON readers and writers are shared with <see cref="LightRecords"/> and <see cref="EnvironmentRecords"/>.
/// Version 2 keeps the offset in the camera's own axes; a version 1 record's, in the world's, is read into them by the record's own view
/// angles, so it shows as it did (a fixed camera's added to its fixed position instead, the offset 0, as a fixed camera keeps none). A plugin
/// from before refuses a version 2 record as a newer one (GPose Together's members included), so none reads an offset in the wrong axes.
/// The offline tests compile this file.
/// </summary>
internal static class CameraRecords
{
    public const int Version = 2;

    /// <summary>The first version, whose offset was in the world's axes.</summary>
    public const int WorldOffsetVersion = 1;

    /// <summary>
    /// The record of a camera of <paramref name="kind"/> (the default camera is kept as a game camera: its view, nothing set) with its live
    /// values, the fixed position and a free camera's position made relative to <paramref name="anchor"/>'s spot (none: kept as the world's).
    /// A free camera keeps portrait alone of the setup, as it flies; a game camera keeps <paramref name="track"/>.
    /// </summary>
    public static CameraRecord From(CameraKind kind, string name, CameraSetup setup, CameraView view, FreeState free, CameraOrbitLink? orbit,
        CameraAnchor anchor, Vector3 spot, CameraTrackLink? track = null)
    {
        var at = anchor == CameraAnchor.None ? Vector3.Zero : spot;
        if (kind == CameraKind.Free)
            return new CameraRecord(CameraKind.Free, name, new CameraSetup { Portrait = setup.Portrait }, view,
                free with { Pose = free.Pose with { Position = free.Pose.Position - at } }, null, anchor);
        return new CameraRecord(CameraKind.Game, name, setup with { Fixed = setup.Fixed is { } fixedAt ? fixedAt - at : null, Orbit = null, Track = null }, view, null,
            orbit, anchor, track is null ? null : track with { Bones = [.. track.Bones] });
    }

    /// <summary>
    /// The record's setup, view and free state in the world, placed by <paramref name="spot"/> (the anchor's position now; ignored for a record
    /// with no anchor). The setup's orbit is <paramref name="orbit"/>, and it tracks the record's bones of <paramref name="track"/> (none without
    /// either). Null when the record has an anchor and there is no spot to place it by.
    /// </summary>
    public static (CameraSetup Setup, CameraView View, FreeState Free)? Place(CameraRecord record, Vector3? spot, ActorId? orbit = null, ActorId? track = null)
    {
        if (record.Anchor != CameraAnchor.None && spot == null)
            return null;
        var at = record.Anchor == CameraAnchor.None ? Vector3.Zero : spot!.Value;
        var setup = record.Setup with
        {
            Fixed = record.Setup.Fixed is { } fixedAt ? fixedAt + at : null,
            Orbit = orbit,
            Track = record.Track is { } bones && track is { } actor ? new CameraTrack(bones.Mode, actor, [.. bones.Bones]) : null,
        };
        var free = record.Free is { } saved ? saved with { Pose = saved.Pose with { Position = saved.Pose.Position + at } } : default;
        return (setup, record.View, free);
    }

    public static JsonObject Write(CameraRecord record) => new()
    {
        ["Version"] = Version,
        ["Kind"] = record.Kind.ToString(),
        ["Name"] = record.Name,
        ["Anchor"] = record.Anchor.ToString(),
        ["Setup"] = new JsonObject
        {
            ["Offset"] = Array(record.Setup.Offset),
            ["Fixed"] = record.Setup.Fixed is { } fixedAt ? Array(fixedAt) : null,
            ["DelimitDistance"] = record.Setup.DelimitDistance,
            ["DelimitPitch"] = record.Setup.DelimitPitch,
            ["Collision"] = !record.Setup.NoCollision,
            ["Portrait"] = record.Setup.Portrait,
            ["Orbit"] = record.Orbit is { } orbit ? new JsonObject { ["You"] = orbit.You, ["Name"] = orbit.Name } : null,
            ["Track"] = record.Track is { } track ? new JsonObject
            {
                ["Mode"] = track.Mode.ToString(),
                ["Actor"] = track.Actor is { } actor ? new JsonObject { ["You"] = actor.You, ["Name"] = actor.Name } : null,
                ["Bones"] = new JsonArray([.. track.Bones.Select(bone => (JsonNode)bone)]),
            } : null,
            ["Ortho"] = record.Setup.Ortho,
            ["OrthoHeight"] = record.Setup.Ortho ? record.Setup.OrthoHeight : null,
        },
        ["View"] = new JsonObject
        {
            ["Angle"] = Array(record.View.Angle),
            ["Pan"] = Array(record.View.Pan),
            ["Distance"] = record.View.Distance,
            ["Zoom"] = record.View.Zoom,
            ["Roll"] = record.View.Roll,
        },
        ["Free"] = record.Free is { } free ? new JsonObject
        {
            ["Position"] = Array(free.Pose.Position),
            ["Yaw"] = free.Pose.Yaw,
            ["Pitch"] = free.Pose.Pitch,
            ["Speed"] = free.Speed,
            ["Move2D"] = free.Move2D,
            ["Moves"] = free.Moves,
        } : null,
    };

    /// <summary>The record in <paramref name="node"/>, or null with why it can't be read.</summary>
    public static CameraRecord? Read(JsonNode? node, out string? problem)
    {
        try
        {
            problem = null;
            if (node is not JsonObject root)
                return Refuse("it isn't a JSON object", out problem);
            var version = Required(root, "Version").GetValue<int>();
            if (version != Version && version != WorldOffsetVersion)
                return Refuse(version > Version ? $"it was saved by a newer version (file version {version}); update the plugin to load it" : $"its file version {version} isn't supported", out problem);
            CameraKind? kind = Required(root, "Kind").GetValue<string>() switch
            {
                "Game" => CameraKind.Game,
                "Free" => CameraKind.Free,
                _ => null,
            };
            if (kind == null)
                return Refuse("its kind isn't Game or Free", out problem);
            var name = Required(root, "Name").GetValue<string>().Trim();
            if (name.Length == 0)
                return Refuse("it has no name", out problem);
            if (!Enum.TryParse<CameraAnchor>(Required(root, "Anchor").GetValue<string>(), false, out var anchor) || !Enum.IsDefined(anchor))
                return Refuse("its anchor isn't Target, You or None", out problem);
            var setupNode = Required(root, "Setup");
            CameraOrbitLink? orbit = null;
            if (setupNode["Orbit"] is JsonObject link)
            {
                if ((orbit = Link(link)) == null)
                    return Refuse("its orbit target has no name", out problem);
            }
            else if (setupNode["Orbit"] != null)
                return Refuse("its orbit target isn't an object", out problem);
            // The tracked bones (P9.6): older files have no Track.
            CameraTrackLink? track = null;
            if (setupNode["Track"] is JsonObject trackNode)
            {
                if (!Enum.TryParse<CameraTrackMode>(Required(trackNode, "Mode").GetValue<string>(), false, out var mode) || !Enum.IsDefined(mode))
                    return Refuse("its tracking mode isn't None, Aim or Follow", out problem);
                CameraOrbitLink? actor = null;
                if (trackNode["Actor"] is JsonObject actorNode)
                {
                    if ((actor = Link(actorNode)) == null)
                        return Refuse("its tracked actor has no name", out problem);
                }
                else if (trackNode["Actor"] != null)
                    return Refuse("its tracked actor isn't an object", out problem);
                if (Required(trackNode, "Bones") is not JsonArray boneArray)
                    return Refuse("its tracked bones aren't a list", out problem);
                string[] bones = [.. boneArray.Select(bone => bone?.GetValue<string>() ?? string.Empty)];
                if (CameraTrack.Problem(mode, bones) is { } bad)
                    return Refuse($"its tracking is wrong: {bad}", out problem);
                track = new CameraTrackLink(mode, actor, bones);
            }
            else if (setupNode["Track"] != null)
                return Refuse("its tracking isn't an object", out problem);
            // The orthographic view (P9.9): older files have neither key and read as perspective; on, the height must be there.
            var ortho = setupNode["Ortho"]?.GetValue<bool>() ?? false;
            var setup = new CameraSetup(Vector3Of(setupNode, "Offset"), setupNode["Fixed"] != null ? Vector3Of(setupNode, "Fixed") : null,
                Required(setupNode, "DelimitDistance").GetValue<bool>(), Required(setupNode, "DelimitPitch").GetValue<bool>(),
                !Required(setupNode, "Collision").GetValue<bool>(), Required(setupNode, "Portrait").GetValue<bool>(),
                Ortho: ortho, OrthoHeight: ortho ? Number(setupNode, "OrthoHeight") : 0);
            var viewNode = Required(root, "View");
            var view = new CameraView(Vector2Of(viewNode, "Angle"), Vector2Of(viewNode, "Pan"), Number(viewNode, "Distance"), Number(viewNode, "Zoom"), Number(viewNode, "Roll"));
            // Version 1's offset is the world's: into the camera's own axes by the angles it was saved with, so it shows as it did; a fixed
            // camera keeps no offset, so there it moves the fixed position (in the world, as the anchor moves it: translation only).
            if (version == WorldOffsetVersion)
                setup = setup.Fixed is { } fixedAt ? setup with { Fixed = fixedAt + setup.Offset, Offset = Vector3.Zero }
                    : setup with { Offset = CameraMaths.ToLocal(setup.Offset, view.Angle.X, view.Angle.Y) };
            FreeState? free = null;
            if (kind == CameraKind.Free)
            {
                if (root["Free"] is not JsonObject freeNode)
                    return Refuse("it is a free camera without its free part", out problem);
                free = new FreeState(new FreePose(Vector3Of(freeNode, "Position"), Number(freeNode, "Yaw"), Number(freeNode, "Pitch")), Number(freeNode, "Speed"),
                    Required(freeNode, "Move2D").GetValue<bool>(), Required(freeNode, "Moves").GetValue<bool>());
            }
            return new CameraRecord(kind.Value, name, setup, view, free, kind == CameraKind.Game ? orbit : null, anchor, kind == CameraKind.Game ? track : null);
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException or KeyNotFoundException or InvalidDataException or OverflowException or ArgumentException)
        {
            return Refuse(e.Message, out problem);
        }
    }

    /// <summary>An actor link (<see cref="CameraOrbitLink"/>), or null when it is neither you nor named.</summary>
    private static CameraOrbitLink? Link(JsonObject node)
    {
        var you = Required(node, "You").GetValue<bool>();
        var name = node["Name"]?.GetValue<string>();
        return !you && string.IsNullOrWhiteSpace(name) ? null : new CameraOrbitLink(you, name);
    }

    private static CameraRecord? Refuse(string why, out string? problem)
    {
        problem = $"The camera record can't be read: {why}.";
        return null;
    }

    internal static JsonNode Required(JsonNode node, string name) => node[name] ?? throw new InvalidDataException($"{name} is missing");

    /// <summary>A finite number, else it throws.</summary>
    internal static float Number(JsonNode node, string name) => Finite(Required(node, name).GetValue<float>(), name);

    internal static float Finite(float value, string name) => float.IsFinite(value) ? value : throw new InvalidDataException($"{name} isn't a finite number");

    internal static float[] Floats(JsonNode node, string name, int count) =>
        Required(node, name) is JsonArray array && array.Count == count
            ? [.. array.Select(item => Finite((item ?? throw new InvalidDataException($"{name} holds a null")).GetValue<float>(), name))]
            : throw new InvalidDataException($"{name} isn't {count} numbers");

    internal static Vector3 Vector3Of(JsonNode node, string name)
    {
        var v = Floats(node, name, 3);
        return new Vector3(v[0], v[1], v[2]);
    }

    internal static Vector2 Vector2Of(JsonNode node, string name)
    {
        var v = Floats(node, name, 2);
        return new Vector2(v[0], v[1]);
    }

    internal static JsonArray Array(Vector3 value) => new(value.X, value.Y, value.Z);

    internal static JsonArray Array(Vector2 value) => new(value.X, value.Y);
}
