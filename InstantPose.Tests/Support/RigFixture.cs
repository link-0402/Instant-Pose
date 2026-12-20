using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using InstantPose.Posing;

namespace InstantPose.Tests.Support;

/// <summary>
/// A real game rig read in game (<c>Fixtures/miqote-f-rig.json</c>): Miqo'te F on a modded skeleton (172 bones, no Customize+ scaling), the
/// GPose idle with motion frozen as the start of a drag, and the emote Dote's swing at 10 Hz (frame 0 whole, then the joint-limited bones'
/// turns, the hips' bone's place; the other bones keep frame 0's). All local; <see cref="MotionMath.ModelSpace"/> gives the model space.
/// </summary>
internal sealed class RigFixture
{
    private static readonly Lazy<RigFixture> Loaded = new(() => Read(Path.Combine(AppContext.BaseDirectory, "Fixtures", "miqote-f-rig.json")));

    /// <summary>The rig, read once.</summary>
    public static RigFixture Miqote => Loaded.Value;

    public required SkeletonDescription Skeleton { get; init; }

    /// <summary>The frozen GPose idle's locals.</summary>
    public required MotionTransform[] Start { get; init; }

    /// <summary>The emote's frames at <see cref="Hz"/>, each every bone's locals.</summary>
    public required MotionTransform[][] Idle { get; init; }

    public required float Hz { get; init; }

    /// <summary>Frame 0's model-space positions as the game had them, to check the locals against.</summary>
    public required Vector3[] FirstModel { get; init; }

    /// <summary>A bone's index by name.</summary>
    public int At(string name) => MotionMath.Index(Skeleton)[name];

    private static RigFixture Read(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        var bones = root.GetProperty("skeleton").GetProperty("bones").EnumerateArray()
            .Select(bone => new SkeletonBone(bone.GetProperty("name").GetString()!, bone.GetProperty("parent").GetInt16(), Transform(bone.GetProperty("local")).ToBone()))
            .ToImmutableArray();
        var skeleton = new SkeletonDescription(root.GetProperty("skeleton").GetProperty("name").GetString()!, bones);
        var idle = root.GetProperty("idle");
        var first = idle.GetProperty("first").EnumerateArray().Select(Transform).ToArray();
        var index = MotionMath.Index(skeleton);
        var kept = idle.GetProperty("bones").EnumerateArray().Select(name => index[name.GetString()!]).ToArray();
        var hara = index["n_hara"];
        var places = idle.GetProperty("hara").EnumerateArray().Select(Floats).ToArray();
        var frames = idle.GetProperty("rot").EnumerateArray().Select((turns, f) =>
        {
            var frame = (MotionTransform[])first.Clone();
            var q = Floats(turns);
            for (var k = 0; k < kept.Length; k++)
                frame[kept[k]] = frame[kept[k]] with { Rotation = Quaternion.Normalize(new Quaternion(q[4 * k], q[4 * k + 1], q[4 * k + 2], q[4 * k + 3])) };
            frame[hara] = frame[hara] with { Position = new Vector3(places[f][0], places[f][1], places[f][2]) };
            return frame;
        }).ToArray();
        // Frame 0 exactly as read, rounded turns aside.
        frames[0] = first;
        return new RigFixture
        {
            Skeleton = skeleton,
            Start = root.GetProperty("start").EnumerateArray().Select(Transform).ToArray(),
            Idle = frames,
            Hz = idle.GetProperty("hz").GetSingle(),
            FirstModel = idle.GetProperty("firstModel").EnumerateArray().Select(Floats).Select(v => new Vector3(v[0], v[1], v[2])).ToArray(),
        };
    }

    private static float[] Floats(JsonElement array) => array.EnumerateArray().Select(value => value.GetSingle()).ToArray();

    private static MotionTransform Transform(JsonElement element)
    {
        var v = Floats(element);
        return new MotionTransform(new Vector3(v[0], v[1], v[2]), Quaternion.Normalize(new Quaternion(v[3], v[4], v[5], v[6])), new Vector3(v[7], v[8], v[9]));
    }
}
