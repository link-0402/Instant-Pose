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

    /// <summary>Where the right hand hung at the side in an in-game GPose start (model space): the left's is its mirror about the shoulders.</summary>
    public static readonly Vector3 HangingHand = new(-.213f, .902f, -.020f);

    /// <summary>The elbow's bend from straight in <see cref="Hanging"/>, in degrees: the frozen idle's own left arm hangs at 24.5°.</summary>
    public const float HangingBend = 25;

    /// <summary>
    /// <see cref="Start"/> with both arms hanging at the sides, as a frozen GPose start had them in game: each limb solved by the plain drag
    /// (<see cref="PinSolver.Reach"/>, no bend) toward <see cref="HangingHand"/> from its shoulder, the left toward its mirror across the body
    /// (model X), as far out as an elbow bent <see cref="HangingBend"/> puts the hand (a relaxed idle's, just inside the limb's soft reach, as
    /// in game, where the clavicle stirred from the first step). The hands keep their turns on the forearms.
    /// </summary>
    public MotionTransform[] Hanging(float bend = HangingBend)
    {
        var local = (MotionTransform[])Start.Clone();
        var model = MotionMath.ModelSpace(Skeleton, local);
        var right = model[At("j_ude_a_r")].Position;
        foreach (var side in new[] { "_r", "_l" })
        {
            var (shoulder, elbow, hand) = (model[At("j_ude_a" + side)].Position, model[At("j_ude_b" + side)].Position, model[At("j_te" + side)].Position);
            var (upper, lower) = (Vector3.Distance(shoulder, elbow), Vector3.Distance(elbow, hand));
            var away = MathF.Sqrt(upper * upper + lower * lower + 2 * upper * lower * MathF.Cos(bend * MathF.PI / 180));
            var toward = (HangingHand - right) * (side == "_r" ? Vector3.One : new Vector3(-1, 1, 1));
            var (limb, rest) = PoseIk.Limb(Skeleton, "j_te" + side);
            PinSolver.Reach(Skeleton, local, model, limb, shoulder + Vector3.Normalize(toward) * away, rest);
        }
        return local;
    }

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
