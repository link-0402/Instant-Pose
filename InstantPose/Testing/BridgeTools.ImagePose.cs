using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dalamud.Interface.Textures;
using InstantPose.ImagePose;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The image pose tool. probe (stage 1): ONNX Runtime inside the game process; it makes its own <see cref="ImagePoseRuntime"/> on the
/// bridge's worker thread, runs the body graph on the parity fixture's fixed parameters, and disposes it again. picture: an open reference
/// picture through pose from picture's own readback, then the whole chain on a runtime of its own, for comparing with the fixture's picture
/// (ImagePoseWide.png opened as a reference picture). Both change nothing: no import, no pose applied, no consent or download asked.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Pose from picture's service, for its readback; null until the posing core starts.</summary>
    public ImagePoseService? ImagePose { get; set; }

    /// <summary>Runs on the bridge's worker thread, never the framework thread: making a session takes a moment.</summary>
    private JsonNode ImagePoseTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "probe";
        return action switch
        {
            "probe" => ImagePoseProbe(arguments),
            "picture" => ImagePosePicture(arguments),
            _ => throw new ArgumentException($"Unknown action '{action}'."),
        };
    }

    private JsonNode ImagePoseProbe(JsonObject arguments)
    {
        var models = String(arguments, "models") ?? throw new ArgumentException("Give the folder holding mhr-body.onnx (models).");
        var fixturePath = String(arguments, "fixture") ?? throw new ArgumentException("Give the parity fixture's full path (fixture).");
        var runs = Math.Clamp(Int(arguments, "runs") ?? 5, 1, 50);
        if (!File.Exists(fixturePath))
            throw new ArgumentException($"There is no fixture at {fixturePath}.");

        float[] mhr, shape, expected;
        using (var fixture = JsonDocument.Parse(File.ReadAllBytes(fixturePath)))
        {
            var body = fixture.RootElement.GetProperty("body");
            float[] Floats(string name) => [.. body.GetProperty(name).EnumerateArray().Select(value => (float)value.GetDouble())];
            (mhr, shape, expected) = (Floats("mhr"), Floats("shape"), Floats("joints3d"));
        }

        var nativeFolder = pi.AssemblyLocation.DirectoryName ?? throw new ArgumentException("The plugin's folder isn't known.");
        using var runtime = new ImagePoseRuntime(models, nativeFolder);
        var clock = Stopwatch.StartNew();
        var native = runtime.Describe();
        var describeMs = clock.Elapsed.TotalMilliseconds;
        var times = new JsonArray();
        float[] joints = [];
        for (var run = 0; run < runs; run++)
        {
            clock.Restart();
            joints = runtime.Body(mhr, shape);
            times.Add(Math.Round(clock.Elapsed.TotalMilliseconds, 2));
        }
        var worst = joints.Length == expected.Length ? joints.Zip(expected, (a, b) => MathF.Abs(a - b)).Max() : float.NaN;
        // Ours: the module at the loaded handle is the plugin's, no other onnxruntime.dll is in the process, and the version the runtime's
        // imports report is that file's (System32's would say 1.17).
        var ours = string.Equals(Path.GetDirectoryName(native.Loaded), Path.TrimEndingDirectorySeparator(nativeFolder), StringComparison.OrdinalIgnoreCase) &&
                   native.Modules.Length == 1 && string.Equals(native.Modules[0], native.Loaded, StringComparison.OrdinalIgnoreCase) &&
                   native.FileVersion?.StartsWith(native.RuntimeVersion + ".", StringComparison.Ordinal) == true;
        return new JsonObject
        {
            ["loaded"] = native.Loaded,
            ["ours"] = ours,
            ["fileVersion"] = native.FileVersion,
            ["runtimeVersion"] = native.RuntimeVersion,
            ["modules"] = new JsonArray([.. native.Modules.Select(module => (JsonNode)module)]),
            ["onFrameworkThread"] = framework.IsInFrameworkUpdateThread,
            ["threads"] = ImagePoseRuntime.Threads,
            ["describeMs"] = Math.Round(describeMs, 2),
            ["bodySessionMs"] = runtime.BodyLoadMs is { } ms ? Math.Round(ms, 2) : null,
            ["runMs"] = times,
            ["maxDifference"] = worst,
            ["joints"] = joints.Length / 3,
        };
    }

    /// <summary>
    /// An open reference picture (by name, or the first) read back as pose from picture reads it, its RGBA's channel means, and with models
    /// the bones the whole chain writes for it (as shown, turned; without <see cref="ImagePoseImport.Calibration"/>, as the fixture's were
    /// written); with fixture, both compared with the fixture's picture.
    /// </summary>
    private JsonNode ImagePosePicture(JsonObject arguments)
    {
        var service = ImagePose ?? throw new ArgumentException("Pose from picture hasn't started (the posing core isn't running).");
        var name = String(arguments, "name");
        var models = String(arguments, "models");
        var fixturePath = String(arguments, "fixture");
        var (id, label, degrees, area) = OnFramework(() =>
        {
            var image = references.Images.FirstOrDefault(open => name == null || string.Equals(open.Name, name, StringComparison.OrdinalIgnoreCase))
                        ?? throw new ArgumentException(name == null ? "No reference picture is open." : $"No open reference picture is named {name}.");
            if (image.Loading || image.Texture == null)
                throw new ArgumentException($"{image.Name} is still loading.");
            return (image.Id, image.Name, image.Rotation, image.Area);
        });

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var clock = Stopwatch.StartNew();
        var (spec, raw) = service.Readback(id, area, stop.Token);
        var readbackMs = clock.Elapsed.TotalMilliseconds;
        var rgba = ImagePoseMath.Rgba(raw, spec.Width, spec.Height, spec.Pitch, spec.DxgiFormat);
        var means = ImagePoseMath.Means(rgba);
        var result = new JsonObject
        {
            ["name"] = label,
            ["rotation"] = Round(degrees),
            ["width"] = spec.Width,
            ["height"] = spec.Height,
            ["dxgiFormat"] = spec.DxgiFormat,
            ["pitch"] = spec.Pitch,
            ["rawBytes"] = raw.Length,
            ["readbackMs"] = Math.Round(readbackMs, 2),
            ["means"] = new JsonArray([.. means.Select(mean => (JsonNode)Math.Round(mean, 6))]),
        };

        JsonElement? picture = null;
        if (fixturePath != null)
        {
            if (!File.Exists(fixturePath))
                throw new ArgumentException($"There is no fixture at {fixturePath}.");
            using var fixture = JsonDocument.Parse(File.ReadAllBytes(fixturePath));
            if (fixture.RootElement.TryGetProperty("picture", out var section))
                picture = section.Clone();
            else
                result["fixtureProblem"] = "The fixture has no picture section.";
        }
        if (picture is { } expected)
        {
            var want = expected.GetProperty("means").EnumerateArray().Select(value => value.GetDouble()).ToArray();
            result["fixtureSize"] = new JsonArray(expected.GetProperty("width").GetInt32(), expected.GetProperty("height").GetInt32());
            result["meansDifference"] = new JsonArray([.. means.Zip(want, (a, b) => (JsonNode)Math.Round(a - b, 6))]);
        }

        if (models == null)
            return result;
        var nativeFolder = pi.AssemblyLocation.DirectoryName ?? throw new ArgumentException("The plugin's folder isn't known.");
        using var runtime = new ImagePoseRuntime(models, nativeFolder);
        clock.Restart();
        // Uncalibrated, as the fixture's bones were written: the calibration's tips are checked offline.
        var source = ImagePoseImport.Estimate(runtime, rgba, spec.Width, spec.Height, degrees, label, stop.Token, new JointPoseOptions(), area);
        result["estimateMs"] = Math.Round(clock.Elapsed.TotalMilliseconds, 2);
        result["notes"] = new JsonArray([.. source.Notes.Select(note => (JsonNode)note)]);
        var bones = new JsonObject();
        foreach (var (bone, value) in source.File.Bones.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            bones[bone] = new JsonArray(Round6(value.Rotation.X), Round6(value.Rotation.Y), Round6(value.Rotation.Z), Round6(value.Rotation.W));
        result["bones"] = bones;
        if (picture is { } withBones && withBones.TryGetProperty("bones", out var fixtureBones))
        {
            var wanted = fixtureBones.EnumerateObject().ToDictionary(bone => bone.Name, bone =>
            {
                var q = bone.Value.EnumerateArray().Select(value => (float)value.GetDouble()).ToArray();
                return new Quaternion(q[0], q[1], q[2], q[3]);
            });
            var missing = wanted.Keys.Except(source.File.Bones.Keys).Concat(source.File.Bones.Keys.Except(wanted.Keys)).OrderBy(bone => bone, StringComparer.Ordinal).ToArray();
            var worst = source.File.Bones.Where(pair => wanted.ContainsKey(pair.Key))
                .Select(pair => (Bone: pair.Key, Degrees: Angle(pair.Value.Rotation, wanted[pair.Key])))
                .OrderByDescending(pair => pair.Degrees).FirstOrDefault();
            result["bonesNotInBoth"] = new JsonArray([.. missing.Select(bone => (JsonNode)bone)]);
            result["worstBone"] = worst.Bone;
            result["worstBoneDegrees"] = Math.Round(worst.Degrees, 4);
        }
        return result;
    }

    private static double Round6(float value) => Math.Round(value, 6);
}
