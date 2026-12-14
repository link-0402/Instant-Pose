using System.Numerics;
using System.Text.Json;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// A spike tool: <c>joints &lt;input.json&gt; &lt;outputDir&gt;</c> turns body joints into poses on Brio's T-pose. The input is
/// <c>{ "name": "x", "joints": { "Nose": [x, y, z, visibility], ... } }</c> or an array of them, keys <see cref="BodyJoint"/> names in
/// the camera's frame (a missing visibility is 1). Each entry writes <c>&lt;name&gt;.pose</c> and <c>&lt;name&gt;.rebuilt.json</c>: the
/// joints as <see cref="JointPose"/> aligned them, the joints the pose puts back (<see cref="JointRig"/>, model space in metres) and
/// the bones written.
/// </summary>
internal static class JointConverter
{
    public static int Run(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Usage: joints <input.json> <outputDir>");
            return 2;
        }
        var reference = BuiltInPoses.Load(BuiltInPoses.TPose).File;
        Directory.CreateDirectory(args[1]);
        using var document = JsonDocument.Parse(File.ReadAllBytes(args[0]));
        var entries = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.EnumerateArray().ToArray() : [document.RootElement];
        var failed = 0;
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            var name = entry.TryGetProperty("name", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString()! : $"pose{i + 1}";
            if (PoseFiles.NameProblem(name) is { } problem)
            {
                Console.Error.WriteLine($"{name}: {problem}");
                failed++;
                continue;
            }
            var joints = new Dictionary<BodyJoint, JointSample>();
            if (entry.TryGetProperty("joints", out var list) && list.ValueKind == JsonValueKind.Object)
                foreach (var joint in list.EnumerateObject())
                {
                    var values = joint.Value.ValueKind == JsonValueKind.Array ? joint.Value.EnumerateArray().Select(value => value.GetSingle()).ToArray() : [];
                    if (!Enum.TryParse<BodyJoint>(joint.Name, out var key) || values.Length is not (3 or 4))
                    {
                        Console.Error.WriteLine($"{name}: skipped joint '{joint.Name}' (not a joint name, or not [x, y, z, visibility]).");
                        continue;
                    }
                    joints[key] = new JointSample(new Vector3(values[0], values[1], values[2]), values.Length == 4 ? values[3] : 1);
                }
            var pose = JointPose.Build(joints, reference);
            if (pose.Bones.Count == 0)
            {
                Console.Error.WriteLine($"{name}: no bone could be measured.");
                failed++;
                continue;
            }
            File.WriteAllBytes(PoseFiles.PathFor(args[1], name), PoseFiles.Write(pose));
            File.WriteAllBytes(Path.Combine(args[1], name.Trim() + ".rebuilt.json"),
                Rebuilt(JointPose.Align(joints, reference), JointRig.Joints(JointRig.Posed(pose, reference), reference), pose));
            Console.WriteLine($"{name}: {pose.Bones.Count} bones.");
        }
        return failed == 0 ? 0 : 1;
    }

    private static byte[] Rebuilt(IReadOnlyDictionary<BodyJoint, Vector3> aligned, IReadOnlyDictionary<BodyJoint, Vector3> rebuilt, PoseFile pose)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            WriteJoints(json, "aligned", aligned);
            WriteJoints(json, "rebuilt", rebuilt);
            json.WriteStartArray("bones");
            foreach (var bone in pose.Bones.Keys.Order(StringComparer.Ordinal))
                json.WriteStringValue(bone);
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    private static void WriteJoints(Utf8JsonWriter json, string name, IReadOnlyDictionary<BodyJoint, Vector3> joints)
    {
        json.WriteStartObject(name);
        foreach (var (joint, at) in joints.OrderBy(pair => pair.Key))
        {
            json.WriteStartArray(joint.ToString());
            json.WriteNumberValue(at.X);
            json.WriteNumberValue(at.Y);
            json.WriteNumberValue(at.Z);
            json.WriteEndArray();
        }
        json.WriteEndObject();
    }
}
