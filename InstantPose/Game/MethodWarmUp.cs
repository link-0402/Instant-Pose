using System.Reflection;
using System.Runtime.CompilerServices;

namespace InstantPose.Game;

/// <summary>
/// Compiles code before its first run, so that run doesn't stop the game: a plugin's methods are compiled one by one as they are first
/// called, which made a first scene capture take 0.2 to 0.5 s instead of a few ms (measured 2026-12-24). Runs nothing but static
/// constructors, so any thread may call it. No game access: the offline tests compile this file.
/// </summary>
internal static class MethodWarmUp
{
    private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    /// <summary>
    /// Compiles every method of <paramref name="types"/> and of the types nested in them (lambdas and iterators are), but for generic ones, whose
    /// arguments only a call gives. Stops between two methods once <paramref name="stop"/> is set. How many were compiled.
    /// </summary>
    public static int Compile(IEnumerable<Type> types, CancellationToken stop)
    {
        var compiled = 0;
        foreach (var type in types)
        {
            if (!type.ContainsGenericParameters)
                foreach (var method in type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)))
                {
                    if (stop.IsCancellationRequested)
                        return compiled;
                    if (method.IsAbstract || method.ContainsGenericParameters || method.GetMethodBody() == null)
                        continue;
                    RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    compiled++;
                }
            compiled += Compile(type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic), stop);
        }
        return compiled;
    }
}
