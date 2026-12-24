using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using InstantPose.ImagePose;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.PoseFixture;

namespace InstantPose.Tests;

/// <summary>
/// Pose from picture, stage 2: the picture as the reference window shows it (turned), its pixels read back, the source it makes
/// (<see cref="SourceKind.Image"/>, forced like the T-pose, with its notes), the model files' store on a fake fetch, and, when
/// INSTANTPOSE_IMAGEPOSE_MODELS names the model folder, the pinned hashes and the whole way from RGBA to the source.
/// </summary>
internal static class ImagePoseSourceScenarios
{
    public static void Run()
    {
        Scenarios.Run(QuarterTurnsReadTheTurnedPicture);
        Scenarios.Run(TurnedPictureKeepsBlackCornersOut);
        Scenarios.Run(ReadbackToTightRgba);
        Scenarios.Run(ReadbackSizeKeepsProportions);
        Scenarios.Run(AreaIsThePersonBox);
        Scenarios.Run(HandOutsideTheAreaIsLeftOut);
        Scenarios.Run(ImageSourceIsForcedLikeTheTPose);
        Scenarios.Run(ImageSourceNotes);
        Scenarios.Run(ImageSourceIsCalibrated);
        Scenarios.Run(ProblemsArePlainLines);
        Scenarios.Run(StoreDownloadsGoodFiles);
        Scenarios.Run(StoreRefusesBadFiles);
        Scenarios.Run(StoreCancelsMidFile);
        Scenarios.Run(StoreReplacesStaleAndWrongFiles);
        Scenarios.Run(StoreSaysWhatItCouldNotDelete);
        Scenarios.Run(StoreDownloadsOneAtATime);
        Scenarios.Run(StoreLeavesTheUsersFolderAlone);
        Scenarios.Run(PictureToSource);
        Scenarios.Run(RunStopsPromptly);
        Scenarios.Run(PictureIsThePattern);
        Scenarios.Run(PictureBonesMatchTheFixture);
    }

    private const float ByteLevel = 1 / 255f / 0.224f;

    static readonly ImmutableArray<BoneCategory> Categories = BoneCategories.Load();

    // ---- The picture as shown ----

    /// <summary><paramref name="rgba"/> turned clockwise on screen by a quarter turn <paramref name="quarters"/> times, by moving pixels.</summary>
    static (byte[] Rgba, int Width, int Height) Turned(byte[] rgba, int width, int height, int quarters)
    {
        for (var q = 0; q < quarters; q++)
        {
            // Clockwise (y down): the shown pixel (x, y) is the picture's (y, h - 1 - x); the shown picture is h wide.
            var turned = new byte[rgba.Length];
            for (var y = 0; y < width; y++)
                for (var x = 0; x < height; x++)
                    Array.Copy(rgba, ((height - 1 - x) * width + y) * 4, turned, (y * height + x) * 4, 4);
            (rgba, width, height) = (turned, height, width);
        }
        return (rgba, width, height);
    }

    static void QuarterTurnsReadTheTurnedPicture()
    {
        var (width, height) = (300, 520);
        var rgba = ImagePoseScenarios.Pattern(width, height, 4);
        foreach (var quarters in new[] { 1, 2, 3 })
        {
            var degrees = quarters * 90f;
            var view = new PictureView(width, height, degrees);
            var (shown, shownWidth, shownHeight) = Turned(rgba, width, height, quarters);
            Assertions.Check(view.ShownWidth == shownWidth && view.ShownHeight == shownHeight, $"{degrees}°: the shown picture is the turned one's size exactly ({view.ShownWidth} x {view.ShownHeight})");
            var crop = ImagePoseMath.Crop(view.Whole);
            Assertions.Check(crop == ImagePoseMath.Crop(PersonBox.Whole(shownWidth, shownHeight)) &&
                             ImagePoseMath.Cliff(view.Whole, view.ShownWidth, view.ShownHeight).SequenceEqual(ImagePoseMath.Cliff(PersonBox.Whole(shownWidth, shownHeight), shownWidth, shownHeight)),
                $"{degrees}°: the crop and cliff_cond are the turned picture's");
            var folded = ImagePoseMath.Tensor(rgba, width, height, crop, degrees);
            var fed = ImagePoseMath.Tensor(shown, shownWidth, shownHeight, crop);
            var differences = folded.Zip(fed, (a, b) => MathF.Abs(a - b)).ToArray();
            var off = differences.Count(d => d > 1e-6f);
            // The same four pixels with the same weights, added in another order: a mix that lands exactly on a half byte (common at a crop
            // scale of 13/6, with whole-byte pixels) rounds either way by a float's last bit.
            Assertions.Check(differences.Max() <= ByteLevel * 1.01f && off <= differences.Length / 200,
                $"{degrees}°: the turn folded into the warp reads what feeding the turned picture reads ({off} of {differences.Length} values a byte level off, worst {differences.Max() / ByteLevel:F2} levels)");
        }
        var plain = ImagePoseMath.Tensor(rgba, width, height, ImagePoseMath.Crop(PersonBox.Whole(width, height)));
        Assertions.Check(plain.SequenceEqual(ImagePoseMath.Tensor(rgba, width, height, ImagePoseMath.Crop(new PictureView(width, height, 360f).Whole), 360f)),
            "a full turn reads exactly as no turn");
    }

    static void TurnedPictureKeepsBlackCornersOut()
    {
        var (width, height) = (400, 400);
        var view = new PictureView(width, height, 45f);
        Assertions.Check(MathF.Abs((float)view.ShownWidth - 400 * MathF.Sqrt(2)) < 1e-3f, "45°: the shown picture is the turned square's bounding box");
        var crop = ImagePoseMath.Crop(view.Whole);
        var joints3d = new float[ImagePoseMath.Keypoints * 3];
        var joints2d = new float[ImagePoseMath.Keypoints * 2];
        // Every keypoint at the shown picture's centre (inside the picture), then the left hand's wrist at the shown picture's top left
        // corner: inside the shown box, outside the turned picture.
        float Normal(double pixel, int origin, int side) => (float)((pixel - origin) / side * 2 - 1);
        for (var k = 0; k < ImagePoseMath.Keypoints; k++)
            (joints2d[k * 2], joints2d[k * 2 + 1]) = (Normal(view.ShownWidth / 2, crop.X1, crop.Width), Normal(view.ShownHeight / 2, crop.Y1, crop.Height));
        var seen = ImagePoseMath.Joints(joints3d, joints2d, crop, width, height, 45f);
        Assertions.Check(seen[BodyJoint.LeftIndex].Visibility == 1, "45°: a hand at the shown centre is seen");
        var wrist = ImagePoseMath.IndexOf(BodyJoint.LeftWrist);
        (joints2d[wrist * 2], joints2d[wrist * 2 + 1]) = (Normal(5, crop.X1, crop.Width), Normal(5, crop.Y1, crop.Height));
        var corner = ImagePoseMath.Joints(joints3d, joints2d, crop, width, height, 45f);
        Assertions.Check(corner[BodyJoint.LeftIndex].Visibility == 0 && corner[BodyJoint.RightIndex].Visibility == 1,
            "45°: a wrist in a black corner of the turned picture leaves that hand out, as outside the picture");
        var unturned = ImagePoseMath.Joints(joints3d, joints2d, crop, (int)Math.Ceiling(view.ShownWidth), (int)Math.Ceiling(view.ShownHeight));
        Assertions.Check(unturned[BodyJoint.LeftIndex].Visibility == 1, "without the turn the same point would count as inside");
    }

    static void ReadbackToTightRgba()
    {
        // 3 x 2 pixels, rows padded to 16 bytes, B G R A order.
        var raw = new byte[16 * 2];
        for (var y = 0; y < 2; y++)
            for (var x = 0; x < 3; x++)
            {
                var at = y * 16 + x * 4;
                (raw[at], raw[at + 1], raw[at + 2], raw[at + 3]) = ((byte)(10 * x + y), 100, (byte)(200 + x), 255);
            }
        var bgra = ImagePoseMath.Rgba(raw, 3, 2, 16, 87);
        Assertions.Check(bgra.Length == 3 * 2 * 4 && bgra[0] == 200 && bgra[1] == 100 && bgra[2] == 0 && bgra[(1 * 3 + 2) * 4 + 2] == 21,
            "a BGRA readback with padded rows becomes tight RGBA, red and blue swapped");
        var rgba = ImagePoseMath.Rgba(raw, 3, 2, 16, 28);
        Assertions.Check(rgba[0] == 0 && rgba[2] == 200 && rgba[4 * 4] == 11, "an RGBA readback keeps its order, the padding dropped");
        Assertions.Check(ImagePoseMath.Readable(29) && ImagePoseMath.Readable(91) && !ImagePoseMath.Readable(71) && !ImagePoseMath.Readable(0),
            "the 8-bit RGBA and BGRA formats are read; a compressed one isn't");
        Assertions.Reject(() => ImagePoseMath.Rgba(raw, 3, 2, 16, 71), "a format it can't read is refused");
        Assertions.Reject(() => ImagePoseMath.Rgba(raw.AsSpan(0, 20), 3, 2, 16, 87), "fewer bytes than the size needs are refused");
        Assertions.Reject(() => ImagePoseMath.Rgba(raw, 3, 2, 8, 87), "a pitch shorter than a row is refused");
    }

    static void ReadbackSizeKeepsProportions()
    {
        Assertions.Check(ImagePoseMath.ReadbackSize(800, 600) == (800, 600) && ImagePoseMath.ReadbackSize(1024, 300) == (1024, 300),
            "a picture whose longest side is at most 1024 is read back as it is");
        foreach (var (width, height) in new[] { (4000, 3000), (1000, 3001), (6000, 4001), (1025, 7), (5000, 1) })
        {
            var (w, h) = ImagePoseMath.ReadbackSize(width, height);
            var scale = 1024.0 / Math.Max(width, height);
            Assertions.Check(Math.Max(w, h) == 1024 && Math.Abs(w - width * scale) <= 0.5 + 1e-9 && (Math.Abs(h - height * scale) <= 0.5 + 1e-9 || h == 1) && w >= 1 && h >= 1,
                $"{width} x {height} is read back at {w} x {h}: the longest side 1024, each side rounded, never cropped");
        }
    }

    static void AreaIsThePersonBox()
    {
        var view = new PictureView(400, 200);
        Assertions.Check(view.Box(view.Area(0, 0, 400, 200)!.Value) == view.Whole, "a box around the whole picture is the whole picture");
        var box = view.Box(view.Area(300, 150, 220, 30)!.Value);
        Assertions.Check(Math.Abs(box.X1 - 220) < 1e-3 && Math.Abs(box.Y1 - 30) < 1e-3 && Math.Abs(box.X2 - 300) < 1e-3 && Math.Abs(box.Y2 - 150) < 1e-3,
            "a box drawn from any corner is the person's box, in pixels");
        var area = view.Area(220, 30, 300, 150)!.Value;
        // The centre (260, 90) turned a quarter clockwise: x = 200 - 90, y = 260.
        var turned = new PictureView(400, 200, 90).Box(area);
        Assertions.Check(Math.Abs((turned.X1 + turned.X2) / 2 - 110) < 1e-3 && Math.Abs((turned.Y1 + turned.Y2) / 2 - 260) < 1e-3,
            "turned after it was drawn, the box keeps its centre on the person");
        Assertions.Check(view.Area(-10, 10, -5, 50) == null && view.Area(10, 10, 10, 50) == null, "a box beside the picture or without a width is none");

        Assertions.Check(ImagePoseMath.ReadbackSize(6000, 4000, new PictureArea(new(0.5f), new(0.3f, 0.6f))) == (1024, 683), "a large box reads the picture back as without one");
        Assertions.Check(ImagePoseMath.ReadbackSize(6000, 4000, new PictureArea(new(0.5f), new(0.1f, 0.25f))) == (2048, 1365), "a small box reads it back larger, 512 pixels for the box");
        Assertions.Check(ImagePoseMath.ReadbackSize(6000, 4000, new PictureArea(new(0.5f), new(0.01f, 0.02f))) == (4096, 2731) &&
                         ImagePoseMath.ReadbackSize(1500, 1000, new PictureArea(new(0.5f), new(0.01f, 0.02f))) == (1500, 1000),
            "at most 4096 a side, and never larger than the picture");
    }

    static void HandOutsideTheAreaIsLeftOut()
    {
        var view = new PictureView(1000, 500);
        var crop = ImagePoseMath.Crop(view.Box(view.Area(100, 100, 300, 400)!.Value));
        var joints3d = new float[ImagePoseMath.Keypoints * 3];
        // Every keypoint at the box's centre, but the right wrist inside the picture, beyond the crop the network saw.
        var joints2d = new float[ImagePoseMath.Keypoints * 2];
        joints2d[ImagePoseMath.IndexOf(BodyJoint.RightWrist) * 2] = 1.5f;
        var seen = ImagePoseMath.Joints(joints3d, joints2d, crop, view.Width, view.Height);
        Assertions.Check(seen[BodyJoint.LeftIndex].Visibility == 1 && seen[BodyJoint.RightIndex].Visibility == 0,
            "a hand the network couldn't see beside the box is left out, though the picture goes on there");
        var notes = ImagePoseImport.Source(RestJoints(rightHand: false), "p", frame: "box").Notes;
        Assertions.Check(notes.SequenceEqual([ImagePoseImport.LeftAlone, "The right hand is outside the box and left as it is."]), "and the note says the box");
    }

    // ---- The source ----

    static Dictionary<BodyJoint, JointSample> RestJoints(bool leftHand = true, bool rightHand = true)
    {
        var joints = JointRig.Rest(BuiltInPoses.Load(BuiltInPoses.TPose).File).ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var joint in new[] { BodyJoint.LeftHeel, BodyJoint.RightHeel, BodyJoint.LeftToe, BodyJoint.RightToe })
            joints[joint] = joints[joint] with { Visibility = 0 };
        if (!leftHand)
            foreach (var joint in new[] { BodyJoint.LeftIndex, BodyJoint.LeftPinky })
                joints[joint] = joints[joint] with { Visibility = 0 };
        if (!rightHand)
            foreach (var joint in new[] { BodyJoint.RightIndex, BodyJoint.RightPinky })
                joints[joint] = joints[joint] with { Visibility = 0 };
        return joints;
    }

    static void ImageSourceIsForcedLikeTheTPose()
    {
        var source = ImagePoseImport.Source(RestJoints(), "pic.png");
        Assertions.Check(source.Kind == SourceKind.Image && source.Label == "pic.png" && source.File.Tool == ImagePoseImport.Tool && source.RotationOnly && source.BodyOnly,
            "a pose from a picture is an Image source, named after the picture, turns only and body only, its tool named");
        var asked = new ImportOptions { Rotation = false, Position = true, Scale = true, Mode = ImportMode.Face, Weapons = true, Prop = true, Ornament = true, ModelTransform = true };
        var effective = source.Effective(asked);
        var tpose = BuiltInPoses.Load(BuiltInPoses.TPose).Effective(asked);
        Assertions.Check(effective == tpose with { } && effective.Rotation && effective.Position == false && !effective.Scale && effective.Mode == ImportMode.Body &&
                         !effective.Weapons && !effective.Prop && !effective.Ornament && !effective.ModelTransform,
            "its options are forced as the T-pose's: rotation on; position, scale, weapons, prop, ornament and the actor transform off; the body");
        Assertions.Check(source.Forced == "A pose from a picture has body rotations only.", "and it says why");
        var plan = ImportChoice.Plan(source, new ImportOptions { LeftOut = ["weapon", "ex"] }, SkeletonOf(Partial()), [], Categories);
        Assertions.Check(plan.Options.Mode == ImportMode.Body && plan.Takes(0) && !plan.Takes(1) && plan.Notes.Contains(source.Forced) &&
                         plan.Notes.Contains(ImagePoseImport.LeftAlone) && !plan.Notes.Any(note => note.Contains("Position is off", StringComparison.Ordinal)),
            "its plan takes the body partial only, with its notes and no position note");
        Assertions.Check(new[] { "j_kosi", "j_sebo_b", "j_kubi", "j_kao", "j_ude_a_l", "j_te_r", "j_asi_c_l" }.All(plan.Keeps),
            "the bones it writes (trunk, neck, head, arms, hands, legs) are kept by the default categories");
        Assertions.Check(!source.File.Bones.Keys.Any(bone => bone.StartsWith("j_asi_d", StringComparison.Ordinal) || bone.StartsWith("j_f_", StringComparison.Ordinal)),
            "it writes no feet and no face");
    }

    static Skeleton SkeletonOf(params PartialSkeleton[] partials)
    {
        var skeleton = new Skeleton();
        foreach (var partial in partials)
            skeleton.Set(partial);
        skeleton.Link();
        return skeleton;
    }

    static void ImageSourceNotes()
    {
        string[] Notes(bool left, bool right) => [.. ImagePoseImport.Source(RestJoints(left, right), "p").Notes];
        Assertions.Check(Notes(true, true).SequenceEqual(["Feet, fingers and the face are left as they are."]), "both hands in the picture: one note");
        Assertions.Check(Notes(false, true).SequenceEqual([ImagePoseImport.LeftAlone, "The left hand is outside the picture and left as it is."]), "the left hand out: said");
        Assertions.Check(Notes(true, false).SequenceEqual([ImagePoseImport.LeftAlone, "The right hand is outside the picture and left as it is."]), "the right hand out: said");
        Assertions.Check(Notes(false, false).SequenceEqual([ImagePoseImport.LeftAlone, "Both hands are outside the picture and left as they are."]), "both out: said once");
        var leftOut = ImagePoseImport.Source(RestJoints(leftHand: false), "p").File;
        Assertions.Check(!leftOut.Bones.ContainsKey("j_te_l") && leftOut.Bones.ContainsKey("j_te_r"), "and the hand left out isn't written");
    }

    static void ImageSourceIsCalibrated()
    {
        var tpose = BuiltInPoses.Load(BuiltInPoses.TPose).File;
        var joints = RestJoints();
        var source = ImagePoseImport.Source(joints, "p").File;
        var built = JointPose.Build(joints, tpose, ImagePoseImport.Calibration);
        Assertions.Check(ImagePoseImport.Calibration.ChestPitchDegrees == -10 && ImagePoseImport.Calibration.HeadPitchDegrees == -10 &&
                         source.Bones.Count == built.Bones.Count && source.Bones.All(pair => built.Bones.TryGetValue(pair.Key, out var other) && other == pair.Value),
            "a picture's joints are posed with the calibration: the chest and head tipped back 10 degrees");
        float FromTPose(PoseFile pose, string bone) => Apart(pose.Bones[bone].Rotation, tpose.Bones[bone].Rotation);
        var (chest, head, pelvis) = (FromTPose(source, "j_sebo_c"), FromTPose(source, "j_kao"), FromTPose(source, "j_kosi"));
        Assertions.Check(MathF.Abs(chest - 10) < 0.01f && MathF.Abs(head - 10) < 0.01f && pelvis < 0.01f,
            $"the T-pose's own joints come back with j_sebo_c {chest:F3}° and j_kao {head:F3}° from it, j_kosi {pelvis:F4}°");
        var plain = ImagePoseImport.Source(joints, "p", new JointPoseOptions()).File;
        Assertions.Check(FromTPose(plain, "j_sebo_c") < 0.01f && FromTPose(plain, "j_kao") < 0.01f, "and without it, as they are");
    }

    static void ProblemsArePlainLines()
    {
        const string reinstall = "ONNX Runtime couldn't be loaded. Reinstall Instant Pose, or restart the game if it was just updated.";
        Assertions.Check(ImagePoseImport.Problem(new DllNotFoundException("onnxruntime.dll isn't beside the plugin")) == reinstall &&
                         ImagePoseImport.Problem(new TypeInitializationException("NativeMethods", new DllNotFoundException())) == reinstall,
            "a missing ONNX Runtime, wrapped or not, reads as the reinstall line");
        Assertions.Check(ImagePoseImport.Problem(new FileNotFoundException("gone", @"C:\models\instanthmr-medium.onnx")) == "A model file is missing: instanthmr-medium.onnx",
            "a missing model file is named, without its folder");
        Assertions.Check(ImagePoseImport.Problem(new OperationCanceledException()) == "The model was closed. Try again." &&
                         ImagePoseImport.Problem(new ObjectDisposedException("runtime")) == "The model was closed. Try again.",
            "a run stopped by the model's close reads as closed");
    }

    // ---- The model files ----

    sealed class Server(Dictionary<string, byte[]> files)
    {
        public int Requests;
        public Func<string, Stream, Stream>? Wrap;

        public Task<Stream> Fetch(Uri url, CancellationToken token)
        {
            Requests++;
            var name = url.Segments[^1];
            if (!files.TryGetValue(name, out var bytes))
                throw new HttpRequestException("the server answered 404 Not Found");
            Stream body = new MemoryStream(bytes, writable: false);
            return Task.FromResult(Wrap?.Invoke(name, body) ?? body);
        }
    }

    /// <summary>A body that cancels the download after its first read.</summary>
    sealed class Cancelling(Stream inner, CancellationTokenSource stop) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            var read = await inner.ReadAsync(buffer[..Math.Min(buffer.Length, 1000)], token);
            stop.Cancel();
            return read;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A body whose first read waits for <paramref name="release"/>, saying so through <paramref name="started"/>.</summary>
    sealed class Held(Stream inner, TaskCompletionSource started, Task release) : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            started.TrySetResult();
            await release.WaitAsync(token);
            return await inner.ReadAsync(buffer, token);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    static (ModelFile[] Pins, Dictionary<string, byte[]> Bytes) FakeFiles()
    {
        var network = Enumerable.Range(0, 70_000).Select(i => (byte)(i * 7)).ToArray();
        var body = Enumerable.Range(0, 9_000).Select(i => (byte)(i * 13 + 1)).ToArray();
        var licence = "SAM License"u8.ToArray();
        string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        ModelFile[] pins = [new(ImagePoseRuntime.NetworkFile, network.Length, Hash(network)), new(ImagePoseRuntime.BodyFile, body.Length, Hash(body)),
            new("LICENSE", licence.Length, null, Required: false)];
        return (pins, new() { [ImagePoseRuntime.NetworkFile] = network, [ImagePoseRuntime.BodyFile] = body, ["LICENSE"] = licence });
    }

    static string Folder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "instantpose-tests", "imagepose-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    static bool NoParts(string folder) => !Directory.Exists(folder) || Directory.GetFiles(folder, "*.part").Length == 0;

    static void StoreDownloadsGoodFiles()
    {
        var (pins, bytes) = FakeFiles();
        var folder = Path.Combine(Folder(), "ImagePose");
        var server = new Server(bytes);
        var store = new ImagePoseModels(folder, () => null, server.Fetch, pins);
        store.Refresh();
        Assertions.Check(store.Status.State == ModelState.Missing && server.Requests == 0, "nothing there: missing, and nothing is fetched until asked");
        store.Download(CancellationToken.None).GetAwaiter().GetResult();
        Assertions.Check(store.Ready && pins.All(pin => new FileInfo(Path.Combine(folder, pin.Name)).Length == pin.Size) && NoParts(folder) && server.Requests == 3,
            "a download fetches the three files, each renamed into place, no part file left; ready");
        Assertions.Check(store.Verify(folder, CancellationToken.None) == null, "the files downloaded pass the check before a runtime is made");
        store.Download(CancellationToken.None).GetAwaiter().GetResult();
        Assertions.Check(server.Requests == 3 && store.Ready, "files already there as pinned aren't fetched again");
        Assertions.Check(store.DeleteDownloaded() == null && store.Status.State == ModelState.Missing && !store.HasDownloaded, "Delete downloaded files: gone, missing again");
        Directory.Delete(Path.GetDirectoryName(folder)!, true);
    }

    static void StoreRefusesBadFiles()
    {
        var (pins, bytes) = FakeFiles();
        foreach (var (what, bad) in new (string, byte[])[]
                 {
                     ("contents", bytes[ImagePoseRuntime.BodyFile].Select((b, i) => i == 50 ? (byte)(b ^ 1) : b).ToArray()),
                     ("longer", [.. bytes[ImagePoseRuntime.BodyFile], 0]),
                     ("shorter", bytes[ImagePoseRuntime.BodyFile][..^1]),
                 })
        {
            var folder = Folder();
            var served = new Dictionary<string, byte[]>(bytes) { [ImagePoseRuntime.BodyFile] = bad };
            var store = new ImagePoseModels(folder, () => null, new Server(served).Fetch, pins);
            store.Download(CancellationToken.None).GetAwaiter().GetResult();
            Assertions.Check(store.Status is { State: ModelState.Failed, Problem: { } problem } && problem.Contains(ImagePoseRuntime.BodyFile) &&
                             !File.Exists(Path.Combine(folder, ImagePoseRuntime.BodyFile)) && NoParts(folder),
                $"a body graph that differs ({what}) fails with a plain line naming it; neither it nor its part file is kept ({store.Status.Problem})");
            Directory.Delete(folder, true);
        }
        var missing = Folder();
        var gone = new Dictionary<string, byte[]>(bytes);
        gone.Remove(ImagePoseRuntime.NetworkFile);
        var store404 = new ImagePoseModels(missing, () => null, new Server(gone).Fetch, pins);
        store404.Download(CancellationToken.None).GetAwaiter().GetResult();
        Assertions.Check(store404.Status is { State: ModelState.Failed, Problem: { } why } && why.StartsWith("The download failed", StringComparison.Ordinal) && NoParts(missing),
            $"a server error is a plain line too ({store404.Status.Problem})");
        Directory.Delete(missing, true);
    }

    static void StoreCancelsMidFile()
    {
        var (pins, bytes) = FakeFiles();
        var folder = Folder();
        using var stop = new CancellationTokenSource();
        var server = new Server(bytes) { Wrap = (name, body) => name == ImagePoseRuntime.NetworkFile ? new Cancelling(body, stop) : body };
        var store = new ImagePoseModels(folder, () => null, server.Fetch, pins);
        store.Download(stop.Token).GetAwaiter().GetResult();
        Assertions.Check(store.Status.State == ModelState.Missing && NoParts(folder) && !File.Exists(Path.Combine(folder, ImagePoseRuntime.NetworkFile)) &&
                         server.Requests == 1, "a download cancelled mid-file is missing again, its part file deleted, nothing further fetched");
        Directory.Delete(folder, true);
    }

    static void StoreReplacesStaleAndWrongFiles()
    {
        var (pins, bytes) = FakeFiles();
        var folder = Folder();
        var server = new Server(bytes);
        var store = new ImagePoseModels(folder, () => null, server.Fetch, pins);
        var (network, body) = (Path.Combine(folder, ImagePoseRuntime.NetworkFile), Path.Combine(folder, ImagePoseRuntime.BodyFile));
        // A part file a game closed mid-download left.
        File.WriteAllBytes(network + ".part", [1, 2, 3]);
        Assertions.Check(store.HasDownloaded, "a part file left behind counts as downloaded, so Delete downloaded files is offered");
        Assertions.Check(store.DeleteDownloaded() == null && !store.HasDownloaded && NoParts(folder), "and Delete downloaded files removes it");
        File.WriteAllBytes(network + ".part", [1, 2, 3]);
        // A body graph of the right size with other contents.
        File.WriteAllBytes(body, bytes[ImagePoseRuntime.BodyFile].Select((b, i) => i == 0 ? (byte)(b ^ 0xFF) : b).ToArray());
        store.Download(CancellationToken.None).GetAwaiter().GetResult();
        Assertions.Check(store.Ready && server.Requests == 3 && NoParts(folder) && File.ReadAllBytes(network).SequenceEqual(bytes[ImagePoseRuntime.NetworkFile]) &&
                         File.ReadAllBytes(body).SequenceEqual(bytes[ImagePoseRuntime.BodyFile]),
            "a stale part file is written over, and a file of the right size but other contents is fetched again; ready, no part file left");
        Directory.Delete(folder, true);
    }

    static void StoreSaysWhatItCouldNotDelete()
    {
        var (pins, bytes) = FakeFiles();
        var folder = Folder();
        var store = new ImagePoseModels(folder, () => null, new Server(bytes).Fetch, pins);
        store.Download(CancellationToken.None).GetAwaiter().GetResult();
        string? problem;
        using (new FileStream(Path.Combine(folder, ImagePoseRuntime.BodyFile), FileMode.Open, FileAccess.Read, FileShare.None))
            problem = store.DeleteDownloaded();
        Assertions.Check(problem != null && problem.Contains(ImagePoseRuntime.BodyFile) && !problem.Contains(folder, StringComparison.OrdinalIgnoreCase) &&
                         !File.Exists(Path.Combine(folder, ImagePoseRuntime.NetworkFile)) && store.HasDownloaded,
            $"a file in use isn't deleted and is named in a plain line; the others are deleted ({problem})");
        Assertions.Check(store.DeleteDownloaded() == null && !store.HasDownloaded, "once it is free, Delete downloaded files removes it");
        Directory.Delete(folder, true);
    }

    static void StoreDownloadsOneAtATime()
    {
        var (pins, bytes) = FakeFiles();
        var folder = Folder();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new Server(bytes) { Wrap = (name, body) => name == ImagePoseRuntime.NetworkFile ? new Held(body, started, release.Task) : body };
        var store = new ImagePoseModels(folder, () => null, server.Fetch, pins);
        var first = Task.Run(() => store.Download(CancellationToken.None));
        Assertions.Check(started.Task.Wait(TimeSpan.FromSeconds(10)), "the first download is under way");
        var second = store.Download(CancellationToken.None);
        Assertions.Check(second.IsCompleted && server.Requests == 1 && store.Status.State == ModelState.Downloading,
            "a second Download while one runs returns at once and fetches nothing; the first goes on");
        release.SetResult();
        Assertions.Check(first.Wait(TimeSpan.FromSeconds(10)) && store.Ready && server.Requests == 3 && NoParts(folder), "the first then finishes alone: ready");
        Directory.Delete(folder, true);
    }

    static void StoreLeavesTheUsersFolderAlone()
    {
        var (pins, bytes) = FakeFiles();
        var own = Folder();
        var theirs = Folder();
        File.WriteAllBytes(Path.Combine(theirs, ImagePoseRuntime.NetworkFile), bytes[ImagePoseRuntime.NetworkFile]);
        var bad = bytes[ImagePoseRuntime.BodyFile].Select((b, i) => i == 0 ? (byte)(b + 1) : b).ToArray();
        File.WriteAllBytes(Path.Combine(theirs, ImagePoseRuntime.BodyFile), bad);
        string? user = theirs;
        var server = new Server(bytes);
        var store = new ImagePoseModels(own, () => user, server.Fetch, pins);
        store.Refresh();
        Assertions.Check(store.Folder == theirs && store.Ready, "a folder the user picked is read; same sizes count as ready until checked");
        var problem = store.Verify(theirs, CancellationToken.None);
        Assertions.Check(problem != null && problem.Contains(ImagePoseRuntime.BodyFile) && problem.Contains("contents differ"),
            $"its body graph with other contents fails the check, named ({problem})");
        store.Download(CancellationToken.None).GetAwaiter().GetResult();
        Assertions.Check(store.Status.State == ModelState.Failed && server.Requests == 0, "no download while the user's folder is in use");
        Assertions.Check(store.DeleteDownloaded() == null && File.ReadAllBytes(Path.Combine(theirs, ImagePoseRuntime.BodyFile)).SequenceEqual(bad) &&
                         File.Exists(Path.Combine(theirs, ImagePoseRuntime.NetworkFile)), "Delete downloaded files never touches the user's folder, bad file included");
        user = null;
        store.Reset();
        Assertions.Check(store.Folder == own && store.Status.State == ModelState.Missing, "back to the plugin's folder: missing there");
        Directory.Delete(own, true);
        Directory.Delete(theirs, true);
    }

    // ---- With the model files ----

    static void PictureToSource()
    {
        var folder = Environment.GetEnvironmentVariable(ImagePoseScenarios.ModelsVariable);
        if (string.IsNullOrWhiteSpace(folder) || !File.Exists(Path.Combine(folder, ImagePoseRuntime.NetworkFile)) ||
            !File.Exists(Path.Combine(folder, ImagePoseRuntime.BodyFile)))
        {
            Assertions.Check(true, $"skipped the picture to source: {ImagePoseScenarios.ModelsVariable} doesn't name the model folder");
            return;
        }
        var store = new ImagePoseModels(folder, () => null, (_, _) => throw new InvalidOperationException("no download in the tests"));
        var clock = Stopwatch.StartNew();
        var problem = store.Verify(folder, CancellationToken.None);
        Assertions.Check(problem == null, $"the model files match their pinned sizes and SHA-256 ({problem ?? "ok"}; checked in {clock.Elapsed.TotalMilliseconds:F0} ms)");

        using var runtime = new ImagePoseRuntime(folder, AppContext.BaseDirectory);
        var (width, height) = (300, 520);
        var rgba = ImagePoseScenarios.Pattern(width, height, 2);
        clock.Restart();
        var source = ImagePoseImport.Estimate(runtime, rgba, width, height, 0, "tall.png", CancellationToken.None);
        var first = clock.Elapsed.TotalMilliseconds;
        Assertions.Check(source.Kind == SourceKind.Image && source.File.Tool == ImagePoseImport.Tool && source.Notes.Contains(ImagePoseImport.LeftAlone) &&
                         source.File.Bones.ContainsKey("j_kosi") && !source.File.Bones.Keys.Any(bone => bone.StartsWith("j_asi_d", StringComparison.Ordinal)),
            $"RGBA to an Image source with its notes ({source.File.Bones.Count} bones, notes: {string.Join(" | ", source.Notes)}; {first:F0} ms with the sessions made)");

        // The same picture turned a quarter, fed turned and folded into the warp: the poses agree.
        var (turned, turnedWidth, turnedHeight) = Turned(rgba, width, height, 1);
        var folded = ImagePoseImport.Estimate(runtime, rgba, width, height, 90f, "t", CancellationToken.None).File;
        var fed = ImagePoseImport.Estimate(runtime, turned, turnedWidth, turnedHeight, 0, "t", CancellationToken.None).File;
        var worst = folded.Bones.Keys.Union(fed.Bones.Keys).Max(bone => folded.Bones.TryGetValue(bone, out var a) && fed.Bones.TryGetValue(bone, out var b)
            ? 2 * MathF.Acos(Math.Min(1f, MathF.Abs(System.Numerics.Quaternion.Dot(a.Rotation, b.Rotation)))) * 180 / MathF.PI : 180f);
        Assertions.Check(worst < 1f, $"a quarter turn folded into the warp poses as the turned picture fed (worst bone {worst:F3}°)");

        // The box around the whole picture poses as no box.
        var boxed = ImagePoseImport.Estimate(runtime, rgba, width, height, 0, "tall.png", CancellationToken.None,
            area: new PictureView(width, height).Area(0, 0, width, height)).File;
        var apart = boxed.Bones.Max(pair => Apart(pair.Value.Rotation, source.File.Bones[pair.Key].Rotation));
        Assertions.Check(apart < 0.01f, $"a box around the whole picture poses as the picture without one (worst bone {apart:F4}°)");
    }

    /// <summary>How <paramref name="run"/> ended: its output, or the exception it threw.</summary>
    static object Outcome(Task<ImagePoseOutput> run)
    {
        try
        {
            return run.GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            return error;
        }
    }

    static string? ModelFolder()
    {
        var folder = Environment.GetEnvironmentVariable(ImagePoseScenarios.ModelsVariable);
        return string.IsNullOrWhiteSpace(folder) || !File.Exists(Path.Combine(folder, ImagePoseRuntime.NetworkFile)) ||
               !File.Exists(Path.Combine(folder, ImagePoseRuntime.BodyFile)) ? null : folder;
    }

    static void RunStopsPromptly()
    {
        if (ModelFolder() is not { } folder)
        {
            Assertions.Check(true, $"skipped stopping a run: {ImagePoseScenarios.ModelsVariable} doesn't name the model folder");
            return;
        }
        var (width, height) = (300, 520);
        var box = PersonBox.Whole(width, height);
        var image = ImagePoseMath.Tensor(ImagePoseScenarios.Pattern(width, height, 3), width, height, ImagePoseMath.Crop(box));
        var cliff = ImagePoseMath.Cliff(box, width, height);
        var runtime = new ImagePoseRuntime(folder, AppContext.BaseDirectory);
        var plain = runtime.Run(image, cliff);
        var clock = Stopwatch.StartNew();
        runtime.Run(image, cliff);
        var whole = clock.Elapsed.TotalMilliseconds;

        // A run started on a runtime and let go after waiting; when it ended, as a Stopwatch timestamp.
        long ended = 0;
        Task<ImagePoseOutput> Started(ImagePoseRuntime on, CancellationToken token, double wait)
        {
            var going = new ManualResetEventSlim();
            var run = Task.Run(() =>
            {
                going.Set();
                try
                {
                    return on.Run(image, cliff, token);
                }
                finally
                {
                    ended = Stopwatch.GetTimestamp();
                }
            });
            going.Wait();
            Thread.Sleep(Math.Max(1, (int)wait));
            return run;
        }

        // The wait is coarse (the system timer), so a run can finish before the stop lands: that isn't the code failing, so a few tries,
        // each stopping sooner, and only a try that caught a run in flight is judged.
        var finished = 0;
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var cancel = new CancellationTokenSource();
            var run = Started(runtime, cancel.Token, whole / (4 * attempt));
            var at = Stopwatch.GetTimestamp();
            cancel.Cancel();
            var outcome = Outcome(run);
            var stopped = Stopwatch.GetElapsedTime(at).TotalMilliseconds;
            if (outcome is ImagePoseOutput)
            {
                finished++;
                continue;
            }
            Assertions.Check(outcome is OperationCanceledException && stopped < whole / 2,
                $"a run cancelled in flight ends as cancelled, at once ({stopped:F1} ms after the cancel; a whole run {whole:F0} ms; {outcome.GetType().Name}; " +
                $"{finished} earlier tries finished first)");
            break;
        }
        Assertions.Check(finished < 5, $"one of 5 tries caught a run in flight to cancel ({finished} finished first)");
        var again = runtime.Run(image, cliff);
        Assertions.Check(again.Joints3d.SequenceEqual(plain.Joints3d), "the next run isn't stopped and gives the same joints");

        finished = 0;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (attempt > 1)
            {
                // The last try's runtime is disposed: a new one, its sessions made first.
                runtime = new ImagePoseRuntime(folder, AppContext.BaseDirectory);
                runtime.Run(image, cliff);
            }
            var during = Started(runtime, CancellationToken.None, whole / (4 * attempt));
            var disposed = Stopwatch.GetTimestamp();
            runtime.Dispose();
            var disposing = Stopwatch.GetElapsedTime(disposed).TotalMilliseconds;
            var stoppedBy = Outcome(during);
            if (stoppedBy is ImagePoseOutput)
            {
                finished++;
                continue;
            }
            // The sessions' release comes on top of the run's stop, so only the run's end is held to the bound.
            var stoppedAfter = Stopwatch.GetElapsedTime(disposed, ended).TotalMilliseconds;
            Assertions.Check(stoppedAfter < whole / 2 && stoppedBy is OperationCanceledException,
                $"Dispose during a run stops it rather than waiting for its end (the run ended {stoppedAfter:F1} ms after the Dispose, which took {disposing:F1} ms " +
                $"with the sessions released; a whole run {whole:F0} ms; the run: {stoppedBy.GetType().Name}; {finished} earlier tries finished first)");
            break;
        }
        Assertions.Check(finished < 3, $"one of 3 tries caught a run in flight to dispose under ({finished} finished first)");
        Assertions.Check(Outcome(Task.Run(() => runtime.Run(image, cliff))) is ObjectDisposedException, "and a run after it is refused");
    }

    // ---- The fixture's picture (ImagePoseWide.png), for the in-game readback check ----

    /// <summary>
    /// The fixture's picture as tight RGBA, decoded from the embedded PNG by hand: the PNG the script writes is 8-bit RGB, not interlaced,
    /// every row filtered None or Sub, so nothing more is read (anything else is refused).
    /// </summary>
    static (byte[] Rgba, int Width, int Height) DecodePicture()
    {
        using var stream = typeof(ImagePoseSourceScenarios).Assembly.GetManifestResourceStream("InstantPose.Tests.ImagePoseWide.png")
                           ?? throw new InvalidDataException("The fixture's picture isn't embedded.");
        using var reader = new BinaryReader(stream);
        if (!reader.ReadBytes(8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }))
            throw new InvalidDataException("Not a PNG.");
        int BigEndian() => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(reader.ReadBytes(4));
        var (width, height) = (0, 0);
        using var packed = new MemoryStream();
        while (true)
        {
            var length = BigEndian();
            var kind = System.Text.Encoding.ASCII.GetString(reader.ReadBytes(4));
            var data = reader.ReadBytes(length);
            reader.ReadBytes(4);
            if (kind == "IHDR")
            {
                (width, height) = (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data), System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(4)));
                if (data[8] != 8 || data[9] != 2 || data[12] != 0)
                    throw new InvalidDataException("Only 8-bit RGB without interlace is read.");
            }
            else if (kind == "IDAT")
                packed.Write(data);
            else if (kind == "IEND")
                break;
        }
        packed.Position = 0;
        using var inflate = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Decompress);
        using var rows = new MemoryStream();
        inflate.CopyTo(rows);
        var bytes = rows.ToArray();
        var rgba = new byte[width * height * 4];
        var stride = width * 3 + 1;
        for (var y = 0; y < height; y++)
        {
            var filter = bytes[y * stride];
            if (filter is not (0 or 1))
                throw new InvalidDataException($"Row {y} has filter {filter}; only None and Sub are read.");
            for (var i = 0; i < width * 3; i++)
            {
                var value = bytes[y * stride + 1 + i];
                if (filter == 1 && i >= 3)
                    value = (byte)(value + rgba[(y * width + (i - 3) / 3) * 4 + (i - 3) % 3]);
                rgba[(y * width + i / 3) * 4 + i % 3] = value;
            }
            for (var x = 0; x < width; x++)
                rgba[(y * width + x) * 4 + 3] = 255;
        }
        return (rgba, width, height);
    }

    static JsonElement Picture() => ImagePoseScenarios.Fixture().GetProperty("picture");

    static void PictureIsThePattern()
    {
        var picture = Picture();
        var (width, height, seed) = (picture.GetProperty("width").GetInt32(), picture.GetProperty("height").GetInt32(), picture.GetProperty("seed").GetInt32());
        var pattern = ImagePoseScenarios.Pattern(width, height, seed);
        var (decoded, decodedWidth, decodedHeight) = DecodePicture();
        Assertions.Check(decodedWidth == width && decodedHeight == height && decoded.SequenceEqual(pattern),
            $"ImagePoseWide.png decodes to exactly the pattern the tests make ({width} x {height}, seed {seed})");
        var means = ImagePoseMath.Means(pattern);
        var want = picture.GetProperty("means").EnumerateArray().Select(value => value.GetDouble()).ToArray();
        Assertions.Check(means.Zip(want, (a, b) => Math.Abs(a - b)).Max() < 1e-9 && want.Length == 4,
            $"its RGBA byte means per channel are the fixture's ({string.Join(", ", means.Select(mean => mean.ToString("F4")))})");
    }

    /// <summary>
    /// The source the whole chain makes from the fixture's picture, as the feature makes it from a reference picture (no turn), but
    /// uncalibrated, as the fixture's bones were written: they pin the chain, not <see cref="ImagePoseImport.Calibration"/>.
    /// </summary>
    static ImportSource PictureSource(ImagePoseRuntime runtime, int width, int height, int seed) =>
        ImagePoseImport.Estimate(runtime, ImagePoseScenarios.Pattern(width, height, seed), width, height, 0, "ImagePoseWide.png", CancellationToken.None,
            new JointPoseOptions());

    /// <summary>The angle between two rotations, in degrees, read with atan2 so tiny ones keep their precision.</summary>
    static float Apart(System.Numerics.Quaternion a, System.Numerics.Quaternion b)
    {
        var d = System.Numerics.Quaternion.Normalize(a) * System.Numerics.Quaternion.Inverse(System.Numerics.Quaternion.Normalize(b));
        return 2 * MathF.Atan2(new System.Numerics.Vector3(d.X, d.Y, d.Z).Length(), MathF.Abs(d.W)) * 180 / MathF.PI;
    }

    static void PictureBonesMatchTheFixture()
    {
        if (ModelFolder() is not { } folder)
        {
            Assertions.Check(true, $"skipped the picture's bones: {ImagePoseScenarios.ModelsVariable} doesn't name the model folder");
            return;
        }
        var picture = Picture();
        using var runtime = new ImagePoseRuntime(folder, AppContext.BaseDirectory);
        var source = PictureSource(runtime, picture.GetProperty("width").GetInt32(), picture.GetProperty("height").GetInt32(), picture.GetProperty("seed").GetInt32());
        var wanted = picture.GetProperty("bones").EnumerateObject().ToDictionary(bone => bone.Name, bone =>
        {
            var q = bone.Value.EnumerateArray().Select(value => (float)value.GetDouble()).ToArray();
            return new System.Numerics.Quaternion(q[0], q[1], q[2], q[3]);
        });
        var worst = source.File.Bones.Where(pair => wanted.ContainsKey(pair.Key)).Select(pair => Apart(pair.Value.Rotation, wanted[pair.Key]))
            .DefaultIfEmpty(180f).Max();
        Assertions.Check(wanted.Count > 0 && source.File.Bones.Keys.ToHashSet().SetEquals(wanted.Keys) && worst < 0.1f,
            $"the fixture's picture through the whole chain, uncalibrated, writes the fixture's bones ({wanted.Count}), each within 0.1° (worst {worst:F4}°)");

        // As the feature imports it: the chest and head tipped 10 degrees from the fixture's, the pelvis as it is.
        var (width, height) = (picture.GetProperty("width").GetInt32(), picture.GetProperty("height").GetInt32());
        var calibrated = ImagePoseImport.Estimate(runtime, ImagePoseScenarios.Pattern(width, height, picture.GetProperty("seed").GetInt32()), width, height, 0, "p",
            CancellationToken.None).File;
        var (chest, head, pelvis) = (Apart(calibrated.Bones["j_sebo_c"].Rotation, wanted["j_sebo_c"]), Apart(calibrated.Bones["j_kao"].Rotation, wanted["j_kao"]),
            Apart(calibrated.Bones["j_kosi"].Rotation, wanted["j_kosi"]));
        Assertions.Check(MathF.Abs(chest - 10) < 0.1f && MathF.Abs(head - 10) < 0.1f && pelvis < 0.1f,
            $"the picture imported as the feature does is calibrated: j_sebo_c {chest:F3}° and j_kao {head:F3}° from the fixture's, j_kosi {pelvis:F4}°");
    }

    /// <summary>
    /// <c>imagepose-bones &lt;modelsDir&gt; &lt;bones.json&gt;</c>: the bones the whole chain writes for the fixture's picture (the wide
    /// pattern, 640 x 360, seed 1), as <c>{"bones": {bone: [x, y, z, w]}}</c> for scripts/make_imagepose_fixture.py --bones.
    /// </summary>
    public static int WriteBones(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("usage: InstantPose.Tests imagepose-bones <modelsDir> <bones.json>");
            return 2;
        }
        using var runtime = new ImagePoseRuntime(args[0], AppContext.BaseDirectory);
        var source = PictureSource(runtime, 640, 360, 1);
        static double Short(float value) => double.Parse(value.ToString("G9", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture);
        var bones = new System.Text.Json.Nodes.JsonObject();
        foreach (var (name, bone) in source.File.Bones.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            bones[name] = new System.Text.Json.Nodes.JsonArray(Short(bone.Rotation.X), Short(bone.Rotation.Y), Short(bone.Rotation.Z), Short(bone.Rotation.W));
        File.WriteAllText(args[1], new System.Text.Json.Nodes.JsonObject { ["bones"] = bones }.ToJsonString());
        Console.WriteLine($"written {args[1]} ({bones.Count} bones)");
        return 0;
    }
}
