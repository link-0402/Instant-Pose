using InstantPose.Posing;
using Microsoft.ML.OnnxRuntime;

namespace InstantPose.ImagePose;

/// <summary>
/// Pose from picture as an import source: a picture's pixels (as the reference window shows it, turned) through both graphs, its joints
/// posed on Brio's T-pose by <see cref="JointPose.Build"/>, with what the pose leaves alone in its notes; and the plain line a failure
/// shows. No game access: the offline tests compile this file.
/// </summary>
internal static class ImagePoseImport
{
    /// <summary>What the pose file card names as the tool that made the pose.</summary>
    public const string Tool = "Pose from picture";

    public const string LeftAlone = "Feet, fingers and the face are left as they are.";

    // The reference the joints are posed on, read once.
    private static readonly Lazy<PoseFile> Reference = new(() => BuiltInPoses.Load(BuiltInPoses.TPose).File);

    /// <summary>
    /// The pose in <paramref name="rgba"/> (<paramref name="width"/> x <paramref name="height"/>, tight RGBA) shown turned by
    /// <paramref name="degrees"/>: the whole shown picture as the person's box, both graphs on <paramref name="runtime"/>, then
    /// <see cref="Source"/>. Off the framework thread.
    /// </summary>
    public static ImportSource Estimate(ImagePoseRuntime runtime, byte[] rgba, int width, int height, float degrees, string label, CancellationToken token)
    {
        var view = new PictureView(width, height, degrees);
        var box = view.Whole;
        var crop = ImagePoseMath.Crop(box);
        var image = ImagePoseMath.Tensor(rgba, width, height, crop, degrees);
        token.ThrowIfCancellationRequested();
        var output = runtime.Run(image, ImagePoseMath.Cliff(box, view.ShownWidth, view.ShownHeight), token);
        token.ThrowIfCancellationRequested();
        return Source(ImagePoseMath.Joints(output.Joints3d, output.Joints2d, crop, width, height, degrees), label);
    }

    /// <summary>The joints posed on the T-pose as a <see cref="SourceKind.Image"/> source, with its notes: what it leaves alone, and a hand left out.</summary>
    public static ImportSource Source(IReadOnlyDictionary<BodyJoint, JointSample> joints, string label)
    {
        var pose = JointPose.Build(joints, Reference.Value) with { Tool = Tool };
        bool Out(BodyJoint index, BodyJoint pinky) =>
            !(joints.TryGetValue(index, out var a) && a.Visibility >= 0.5f && joints.TryGetValue(pinky, out var b) && b.Visibility >= 0.5f);
        var (left, right) = (Out(BodyJoint.LeftIndex, BodyJoint.LeftPinky), Out(BodyJoint.RightIndex, BodyJoint.RightPinky));
        string[] notes = (left, right) switch
        {
            (true, true) => [LeftAlone, "Both hands are outside the picture and left as they are."],
            (true, false) => [LeftAlone, "The left hand is outside the picture and left as it is."],
            (false, true) => [LeftAlone, "The right hand is outside the picture and left as it is."],
            _ => [LeftAlone],
        };
        return new ImportSource(SourceKind.Image, label, pose) { Notes = [.. notes] };
    }

    /// <summary>
    /// The line the import panel shows for a failure of the model side: the native library missing or the wrong one, a model the runtime
    /// can't read, memory, the model closed under it (its run stopped). Anything else by its own message.
    /// </summary>
    public static string Problem(Exception error)
    {
        while (error is TypeInitializationException or AggregateException && error.InnerException != null)
            error = error.InnerException!;
        return error switch
        {
            DllNotFoundException or BadImageFormatException =>
                "ONNX Runtime couldn't be loaded. Reinstall Instant Pose, or restart the game if it was just updated.",
            EntryPointNotFoundException => "Another ONNX Runtime is loaded in the game. Restart the game.",
            OutOfMemoryException or InsufficientExecutionStackException => "Not enough memory to estimate the pose.",
            ObjectDisposedException or OperationCanceledException => "The model was closed. Try again.",
            FileNotFoundException missing => $"A model file is missing: {Path.GetFileName(missing.FileName) ?? missing.Message}",
            OnnxRuntimeException => $"The model couldn't run: {error.Message}",
            _ => error.Message,
        };
    }
}
