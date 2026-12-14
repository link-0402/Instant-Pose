using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using InstantPose.ImagePose;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Pose from image, stage 1: InstantHMR's preprocessing and keypoint reading against the Python reference (Data/ImagePoseFixture.json,
/// made by the harness's make_fixture.py on synthetic images), and, when INSTANTPOSE_IMAGEPOSE_MODELS names a folder with both graphs,
/// the graphs themselves through ONNX Runtime.
/// </summary>
internal static class ImagePoseScenarios
{
    public const string ModelsVariable = "INSTANTPOSE_IMAGEPOSE_MODELS";

    public static void Run()
    {
        Scenarios.Run(PatternMatchesPython);
        Scenarios.Run(CropAndCliffMatchPython);
        Scenarios.Run(TensorMatchesPython);
        Scenarios.Run(PixelsMatchPython);
        Scenarios.Run(KeypointMapAndAxes);
        Scenarios.Run(KeypointMapOnModelOutput);
        Scenarios.Run(VisibilityRules);
        Scenarios.Run(GraphsMatchPython);
    }

    // OpenCV rounds the warp's coordinates to 1/32 pixel and its weights to fixed point, so a value here can land one byte level off.
    private const float ByteLevel = 1 / 255f / 0.224f;

    internal static JsonElement Fixture()
    {
        using var stream = typeof(ImagePoseScenarios).Assembly.GetManifestResourceStream("InstantPose.Tests.ImagePoseFixture.json")
                           ?? throw new InvalidDataException("The image pose fixture isn't embedded.");
        return JsonDocument.Parse(stream).RootElement.Clone();
    }

    static IEnumerable<JsonElement> Images() => Fixture().GetProperty("images").EnumerateArray();

    static float[] Floats(JsonElement element, string name) => [.. element.GetProperty(name).EnumerateArray().Select(value => (float)value.GetDouble())];

    static PersonBox Box(JsonElement image)
    {
        var box = image.GetProperty("box").EnumerateArray().Select(value => value.GetDouble()).ToArray();
        return new PersonBox(box[0], box[1], box[2], box[3]);
    }

    /// <summary>The fixture's synthetic picture as RGBA (alpha 255): per channel a triangle wave of an integer line, as make_fixture.py makes it.</summary>
    public static byte[] Pattern(int width, int height, int seed)
    {
        (int A, int B, int C)[] lines = [(3, 2, 17), (1, 5, 101), (7, 3, 211)];
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var at = (y * width + x) * 4;
                for (var c = 0; c < 3; c++)
                {
                    var t = (lines[c].A * x + lines[c].B * y + lines[c].C + seed * 37 + x * y / 64) % 512;
                    rgba[at + c] = (byte)(t < 256 ? t : 511 - t);
                }
                rgba[at + 3] = 255;
            }
        return rgba;
    }

    static byte[] Pattern(JsonElement image) =>
        Pattern(image.GetProperty("width").GetInt32(), image.GetProperty("height").GetInt32(), image.GetProperty("seed").GetInt32());

    /// <summary>The fixture's checksum: the RGB bytes in order, each times (index mod 251 + 1), mod 2^32.</summary>
    static uint Checksum(byte[] rgba)
    {
        ulong sum = 0;
        long index = 0;
        for (var at = 0; at < rgba.Length; at += 4)
            for (var c = 0; c < 3; c++, index++)
                sum += (ulong)rgba[at + c] * (ulong)(index % 251 + 1);
        return (uint)(sum % (1UL << 32));
    }

    static void PatternMatchesPython()
    {
        foreach (var image in Images())
            Assertions.Check(Checksum(Pattern(image)) == image.GetProperty("checksum").GetUInt32(),
                $"{image.GetProperty("name")}: the synthetic picture is Python's byte for byte");
    }

    static void CropAndCliffMatchPython()
    {
        foreach (var image in Images())
        {
            var (width, height) = (image.GetProperty("width").GetInt32(), image.GetProperty("height").GetInt32());
            var crop = ImagePoseMath.Crop(Box(image));
            var want = image.GetProperty("crop").EnumerateArray().Select(value => value.GetInt32()).ToArray();
            Assertions.Check(crop == new ImageCrop(want[0], want[1], want[2], want[3]), $"{image.GetProperty("name")}: the crop is Python's ({crop})");
            var cliff = ImagePoseMath.Cliff(Box(image), width, height);
            var miss = cliff.Zip(Floats(image, "cliff"), (a, b) => MathF.Abs(a - b)).Max();
            Assertions.Check(miss == 0, $"{image.GetProperty("name")}: cliff_cond is Python's (worst {miss:E2})");
        }
    }

    static void TensorMatchesPython()
    {
        foreach (var image in Images())
        {
            var name = image.GetProperty("name").GetString();
            var (width, height) = (image.GetProperty("width").GetInt32(), image.GetProperty("height").GetInt32());
            var tensor = ImagePoseMath.Tensor(Pattern(image), width, height, ImagePoseMath.Crop(Box(image)));
            var samples = image.GetProperty("samples").EnumerateArray().Select(value => value.GetInt32()).ToArray();
            var values = Floats(image, "values");
            var differences = samples.Select((at, i) => MathF.Abs(tensor[at] - values[i])).ToArray();
            var worst = differences.Max();
            var off = differences.Count(difference => difference > 1e-6f);
            const int plane = ImagePoseMath.Side * ImagePoseMath.Side;
            var means = Floats(image, "means");
            var meanMiss = Enumerable.Range(0, 3).Max(c => Math.Abs(tensor.Skip(c * plane).Take(plane).Average(value => (double)value) - means[c]));
            Assertions.Check(worst <= ByteLevel * 1.01f && meanMiss < 0.002,
                $"{name}: the image tensor is Python's within a byte level ({off} of {samples.Length} samples off, worst {worst:F4} = {worst / ByteLevel:F2} levels; channel means off {meanMiss:E2} at most)");
        }
        var offCentre = Images().First(image => image.GetProperty("name").GetString() == "offcentre");
        var black = ImagePoseMath.Tensor(Pattern(offCentre), 500, 400, ImagePoseMath.Crop(Box(offCentre)));
        // The crop's last column lies past the picture's right edge: the network sees black there.
        Assertions.Check(MathF.Abs(black[ImagePoseMath.Side - 1] - (0 - 0.485f) / 0.229f) < 1e-6f, "offcentre: outside the picture is black");
    }

    static void PixelsMatchPython()
    {
        foreach (var image in Images())
        {
            var crop = ImagePoseMath.Crop(Box(image));
            var raw = Floats(image, "joints2d");
            var pixels = Floats(image, "pixels");
            var worst = Enumerable.Range(0, ImagePoseMath.Keypoints)
                .Max(k => Vector2.Distance(ImagePoseMath.Pixel(raw, k, crop), new Vector2(pixels[k * 2], pixels[k * 2 + 1])));
            Assertions.Check(worst < 1e-3f, $"{image.GetProperty("name")}: joints_2d reads as Python's pixels (worst {worst:E2} px)");
        }
    }

    static void KeypointMapAndAxes()
    {
        var joints3d = new float[ImagePoseMath.Keypoints * 3];
        for (var k = 0; k < ImagePoseMath.Keypoints; k++)
            (joints3d[k * 3], joints3d[k * 3 + 1], joints3d[k * 3 + 2]) = (k, 100 + k, 200 + k);
        var joints2d = new float[ImagePoseMath.Keypoints * 2];
        var crop = new ImageCrop(0, 0, 100, 100);
        var joints = ImagePoseMath.Joints(joints3d, joints2d, crop, 100, 100);
        (BodyJoint Joint, int Index)[] want =
        [
            (BodyJoint.Nose, 0), (BodyJoint.LeftEar, 3), (BodyJoint.RightEar, 4), (BodyJoint.LeftShoulder, 5), (BodyJoint.RightShoulder, 6),
            (BodyJoint.LeftElbow, 7), (BodyJoint.RightElbow, 8), (BodyJoint.LeftWrist, 62), (BodyJoint.RightWrist, 41),
            (BodyJoint.LeftIndex, 49), (BodyJoint.RightIndex, 28), (BodyJoint.LeftPinky, 61), (BodyJoint.RightPinky, 40),
            (BodyJoint.LeftHip, 9), (BodyJoint.RightHip, 10), (BodyJoint.LeftKnee, 11), (BodyJoint.RightKnee, 12),
            (BodyJoint.LeftAnkle, 13), (BodyJoint.RightAnkle, 14), (BodyJoint.LeftHeel, 17), (BodyJoint.RightHeel, 20),
            (BodyJoint.LeftToe, 15), (BodyJoint.RightToe, 18),
        ];
        Assertions.Check(joints.Count == Enum.GetValues<BodyJoint>().Length && want.Length == joints.Count, "every body joint is read");
        Assertions.Check(want.All(pair => joints[pair.Joint].Position == new Vector3(pair.Index, -(100 + pair.Index), -(200 + pair.Index))),
            "each joint reads its MHR70 keypoint, turned to x right, y up, z toward the camera (x, -y, -z)");
    }

    static void KeypointMapOnModelOutput()
    {
        // The body graph's own joints_3d on the fixture's parameters (Python's, a person facing the camera): read through the map and the
        // axis turn, they make a body, which pins the map to the model rather than to the table above.
        var joints = ImagePoseMath.Joints(Floats(Fixture().GetProperty("body"), "joints3d"), new float[ImagePoseMath.Keypoints * 2], new ImageCrop(0, 0, 100, 100), 100, 100);
        Vector3 At(BodyJoint joint) => joints[joint].Position;
        float Apart(BodyJoint a, BodyJoint b) => Vector3.Distance(At(a), At(b));
        Assertions.Check(At(BodyJoint.LeftShoulder).X > 0 && At(BodyJoint.LeftWrist).X > 0 && At(BodyJoint.RightShoulder).X < 0 && At(BodyJoint.RightWrist).X < 0,
            $"the subject's left shoulder and wrist are at x > 0, the right ones at x < 0 (left shoulder {At(BodyJoint.LeftShoulder).X:F3}, wrist {At(BodyJoint.LeftWrist).X:F3})");
        Assertions.Check(At(BodyJoint.Nose).Z > At(BodyJoint.LeftEar).Z && At(BodyJoint.Nose).Z > At(BodyJoint.RightEar).Z && At(BodyJoint.Nose).Y > At(BodyJoint.LeftHip).Y,
            $"the nose is in front of both ears (z {At(BodyJoint.Nose).Z:F3} against {At(BodyJoint.LeftEar).Z:F3}, {At(BodyJoint.RightEar).Z:F3}) and above the hips");
        Assertions.Check(Apart(BodyJoint.LeftIndex, BodyJoint.LeftWrist) < 0.1f && Apart(BodyJoint.LeftPinky, BodyJoint.LeftWrist) < 0.1f &&
                         Apart(BodyJoint.RightIndex, BodyJoint.RightWrist) < 0.1f && Apart(BodyJoint.RightPinky, BodyJoint.RightWrist) < 0.1f &&
                         Apart(BodyJoint.LeftIndex, BodyJoint.RightWrist) > 0.2f,
            $"each hand's knuckles (49 and 61, 28 and 40) are within 10 cm of its own wrist (62, 41): {Apart(BodyJoint.LeftIndex, BodyJoint.LeftWrist):F3}, " +
            $"{Apart(BodyJoint.LeftPinky, BodyJoint.LeftWrist):F3}, {Apart(BodyJoint.RightIndex, BodyJoint.RightWrist):F3}, {Apart(BodyJoint.RightPinky, BodyJoint.RightWrist):F3} m");
    }

    static void VisibilityRules()
    {
        var crop = new ImageCrop(0, 0, 100, 100);
        var joints3d = new float[ImagePoseMath.Keypoints * 3];
        // Every keypoint at the crop's centre, inside the 100 x 100 picture.
        var inside = new float[ImagePoseMath.Keypoints * 2];
        float Seen(float[] joints2d, BodyJoint joint) => ImagePoseMath.Joints(joints3d, joints2d, crop, 100, 100)[joint].Visibility;
        float[] Outside(params int[] keypoints)
        {
            var moved = (float[])inside.Clone();
            foreach (var k in keypoints)
                moved[k * 2] = 1.5f;
            return moved;
        }

        Assertions.Check(Seen(inside, BodyJoint.LeftIndex) == 1 && Seen(inside, BodyJoint.RightPinky) == 1, "a hand inside the picture is seen");
        Assertions.Check(Seen(Outside(49), BodyJoint.LeftIndex) == 0 && Seen(Outside(49), BodyJoint.LeftPinky) == 0 && Seen(Outside(49), BodyJoint.RightIndex) == 1,
            "a knuckle outside the picture leaves that hand's index and pinky unseen, the other hand seen");
        Assertions.Check(Seen(Outside(41), BodyJoint.RightPinky) == 0 && Seen(Outside(41), BodyJoint.RightWrist) == 1,
            "a wrist outside the picture leaves its hand unseen; the wrist itself stays seen");
        var feet = new[] { BodyJoint.LeftHeel, BodyJoint.RightHeel, BodyJoint.LeftToe, BodyJoint.RightToe };
        Assertions.Check(feet.All(joint => Seen(inside, joint) == 0), "heels and toes are never seen, even inside the picture");
        var allOut = Outside([.. Enumerable.Range(0, ImagePoseMath.Keypoints)]);
        var always = Enum.GetValues<BodyJoint>().Except([.. feet, BodyJoint.LeftIndex, BodyJoint.RightIndex, BodyJoint.LeftPinky, BodyJoint.RightPinky]);
        Assertions.Check(always.All(joint => Seen(allOut, joint) == 1), "trunk, head, arm and leg joints are seen even outside the picture");

        // The T-pose's own joints as the body graph would give them (x, -y, -z): every bone but the feet comes back.
        var reference = BuiltInPoses.Load(BuiltInPoses.TPose).File;
        foreach (var (joint, sample) in JointRig.Rest(reference))
        {
            var k = ImagePoseMath.IndexOf(joint);
            (joints3d[k * 3], joints3d[k * 3 + 1], joints3d[k * 3 + 2]) = (sample.Position.X, -sample.Position.Y, -sample.Position.Z);
        }
        var pose = JointPose.Build(ImagePoseMath.Joints(joints3d, inside, crop, 100, 100), reference);
        Assertions.Check(pose.Bones.ContainsKey("j_te_l") && pose.Bones.ContainsKey("j_asi_c_r") && !pose.Bones.Keys.Any(bone => bone.StartsWith("j_asi_d", StringComparison.Ordinal)),
            $"so a pose from an image writes the hands and shins but never the feet ({pose.Bones.Count} bones)");
    }

    static void GraphsMatchPython()
    {
        var folder = Environment.GetEnvironmentVariable(ModelsVariable);
        if (string.IsNullOrWhiteSpace(folder) || !File.Exists(Path.Combine(folder, ImagePoseRuntime.NetworkFile)) ||
            !File.Exists(Path.Combine(folder, ImagePoseRuntime.BodyFile)))
        {
            Assertions.Check(true, $"skipped the graphs: {ModelsVariable} doesn't name a folder with {ImagePoseRuntime.NetworkFile} and {ImagePoseRuntime.BodyFile}");
            return;
        }
        using var runtime = new ImagePoseRuntime(folder, AppContext.BaseDirectory);
        var native = runtime.Describe();
        Assertions.Check(string.Equals(Path.GetDirectoryName(native.Loaded), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase) &&
                         native.Modules.Length == 1 && string.Equals(native.Modules[0], native.Loaded, StringComparison.OrdinalIgnoreCase) && native.RuntimeVersion == "1.32.0",
            $"the runtime is the one beside the tests, the only onnxruntime.dll loaded ({native.Loaded}, file {native.FileVersion}, runtime {native.RuntimeVersion}, modules {string.Join("; ", native.Modules)})");

        var fixture = Fixture();
        var body = fixture.GetProperty("body");
        var joints = runtime.Body(Floats(body, "mhr"), Floats(body, "shape"));
        var bodyMiss = joints.Zip(Floats(body, "joints3d"), (a, b) => MathF.Abs(a - b)).Max();
        Assertions.Check(bodyMiss < 1e-5f, $"the body graph on fixed parameters gives Python's joints_3d (worst {bodyMiss:E2} m; session {runtime.BodyLoadMs:F0} ms)");

        foreach (var image in Images())
        {
            var name = image.GetProperty("name").GetString();
            var (width, height) = (image.GetProperty("width").GetInt32(), image.GetProperty("height").GetInt32());
            var rgba = Pattern(image);
            var times = new List<double>();
            ImagePoseOutput? output = null;
            for (var run = 0; run < 5; run++)
            {
                var clock = Stopwatch.StartNew();
                var crop = ImagePoseMath.Crop(Box(image));
                output = runtime.Run(ImagePoseMath.Tensor(rgba, width, height, crop), ImagePoseMath.Cliff(Box(image), width, height));
                times.Add(clock.Elapsed.TotalMilliseconds);
            }
            float Worst(float[] mine, string field) => mine.Zip(Floats(image, field), (a, b) => MathF.Abs(a - b)).Max();
            var (j3, j2, cam) = (Worst(output!.Joints3d, "joints3d"), Worst(output.Joints2d, "joints2d"), Worst(output.CamTrans, "camTrans"));
            times.Sort();
            Assertions.Check(j3 < 0.005f && j2 < 0.005f && cam < 0.02f,
                $"{name}: the whole chain gives Python's joints_3d (worst {j3:E2} m), joints_2d ({j2:E2} of the crop's half side) and cam_trans ({cam:E2} m); " +
                $"first run {times.Max():F0} ms, median {times[2]:F0} ms (Python {image.GetProperty("pythonMs").GetDouble():F0} ms), " +
                $"network session {runtime.NetworkLoadMs:F0} ms, {ImagePoseRuntime.Threads} threads");
        }

        var wide = Images().First();
        var pose = runtime.Pose(Pattern(wide), 640, 360, null, BuiltInPoses.Load(BuiltInPoses.TPose).File);
        Assertions.Check(pose.Bones.ContainsKey("j_kosi") && pose.Bones.ContainsKey("j_ude_a_l") && !pose.Bones.ContainsKey("j_asi_d_l"),
            $"a picture goes to a pose through the entry point ({pose.Bones.Count} bones, no feet)");
        // The fixture's picture is this one; its bones are uncalibrated, so the entry point's chest and head sit 10 degrees from them.
        float FromFixture(string bone)
        {
            var q = fixture.GetProperty("picture").GetProperty("bones").GetProperty(bone).EnumerateArray().Select(value => (float)value.GetDouble()).ToArray();
            var d = Quaternion.Normalize(pose.Bones[bone].Rotation) * Quaternion.Inverse(Quaternion.Normalize(new Quaternion(q[0], q[1], q[2], q[3])));
            return 2 * MathF.Atan2(new Vector3(d.X, d.Y, d.Z).Length(), MathF.Abs(d.W)) * 180 / MathF.PI;
        }
        var (chest, head, pelvis) = (FromFixture("j_sebo_c"), FromFixture("j_kao"), FromFixture("j_kosi"));
        Assertions.Check(MathF.Abs(chest - 10) < 0.1f && MathF.Abs(head - 10) < 0.1f && pelvis < 0.1f,
            $"the entry point poses with the calibration: j_sebo_c {chest:F3}° and j_kao {head:F3}° from the fixture's uncalibrated bones, j_kosi {pelvis:F4}°");
    }
}
