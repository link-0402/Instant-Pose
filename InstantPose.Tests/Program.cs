using System.Reflection;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Runs every <c>*Scenarios</c> type that has a parameterless <c>public static void Run()</c>, in name order.
/// New test files only add such a type, so tasks never edit this file. <c>joints &lt;input.json&gt; &lt;outputDir&gt;</c> runs the
/// joint converter (<see cref="JointConverter"/>) instead, and <c>imagepose-bones &lt;modelsDir&gt; &lt;bones.json&gt;</c> writes the bones
/// the image pose fixture's picture gives (<see cref="ImagePoseSourceScenarios.WriteBones"/>).
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "joints")
            return JointConverter.Run(args[1..]);
        if (args.Length > 0 && args[0] == "imagepose-bones")
            return ImagePoseSourceScenarios.WriteBones(args[1..]);
        // only LinkScenarios,GearScenarios: just those suites, while working on something.
        var only = args.Length > 1 && args[0] == "only" ? args[1].Split(',', StringSplitOptions.RemoveEmptyEntries) : null;
        if (only?.FirstOrDefault(name => typeof(Program).Assembly.GetTypes().All(t => t.Name != name)) is { } unknown)
        {
            Console.WriteLine($"No suite is called {unknown}.");
            return 2;
        }
        var suites = typeof(Program).Assembly.GetTypes()
            .Where(t => t.Name.EndsWith("Scenarios", StringComparison.Ordinal) && (only == null || only.Contains(t.Name)))
            .Select(t => (Type: t, Run: t.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)))
            .Where(s => s.Run != null && s.Run.ReturnType == typeof(void))
            .OrderBy(s => s.Type.Name, StringComparer.Ordinal);
        foreach (var (type, run) in suites)
        {
            try { run!.Invoke(null, null); }
            catch (TargetInvocationException e)
            {
                Assertions.Fail($"{type.Name}.Run stopped: {e.InnerException?.GetType().Name}: {e.InnerException?.Message}");
                Console.WriteLine(e.InnerException);
            }
        }
        return Scenarios.Finish("InstantPose.Tests");
    }
}
