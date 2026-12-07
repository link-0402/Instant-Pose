using System.Collections;
using System.Globalization;
using System.Reflection;
using InstantPose.Tests.Support;

namespace InstantPose.Tests.Resize;

/// <summary>
/// The window-size tests that came over from WindowResize+, kept in their xunit shape: every <see cref="FactAttribute"/>
/// and each <see cref="InlineDataAttribute"/> row of a <see cref="TheoryAttribute"/> runs as a scenario on a new instance,
/// and <see cref="Assert"/> reports through <see cref="Assertions"/>.
/// </summary>
internal static class ResizeScenarios
{
    public static void Run()
    {
        var tests = typeof(ResizeScenarios).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(ResizeScenarios).Namespace && t.IsClass && !t.IsAbstract)
            .OrderBy(t => t.Name, StringComparer.Ordinal);
        foreach (var type in tests)
            foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static).OrderBy(m => m.MetadataToken))
            {
                if (method.GetCustomAttribute<FactAttribute>() != null)
                    RunOne(type, method, []);
                else if (method.GetCustomAttribute<TheoryAttribute>() != null)
                    foreach (var row in method.GetCustomAttributes<InlineDataAttribute>())
                        RunOne(type, method, row.Data);
            }
    }

    private static void RunOne(Type type, MethodInfo method, object?[] data)
    {
        var name = data.Length == 0 ? $"{type.Name}.{method.Name}"
            : $"{type.Name}.{method.Name}({string.Join(", ", data.Select(d => Convert.ToString(d, CultureInfo.InvariantCulture)))})";
        Scenarios.Run(() =>
        {
            Assert.Current = name;
            var parameters = method.GetParameters();
            var args = data.Select((value, i) => value == null || parameters[i].ParameterType.IsInstanceOfType(value) ? value
                : Convert.ChangeType(value, parameters[i].ParameterType, CultureInfo.InvariantCulture)).ToArray();
            var instance = method.IsStatic ? null : Activator.CreateInstance(type);
            try { method.Invoke(instance, args); }
            catch (TargetInvocationException e) when (e.InnerException is SkipException skip)
            {
                Console.WriteLine($"[SKIP] {name}: {skip.Message}");
            }
            catch (TargetInvocationException e) when (e.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            }
            finally { (instance as IDisposable)?.Dispose(); }
        }, name);
    }
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class FactAttribute : Attribute;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class TheoryAttribute : Attribute;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
internal sealed class InlineDataAttribute(params object?[] data) : Attribute
{
    public object?[] Data { get; } = data;
}

internal sealed class SkipException(string message) : Exception(message);

/// <summary>The xunit asserts these tests use, each one check; a failed one is counted and the test goes on, as every scenario here does.</summary>
internal static class Assert
{
    public static string Current { get; set; } = string.Empty;

    private static void Check(bool condition, string what) => Assertions.Check(condition, $"{Current}: {what}");

    private static string Show(object? value) => value switch
    {
        null => "null",
        string s => $"\"{s}\"",
        IEnumerable sequence => "[" + string.Join(", ", sequence.Cast<object?>().Select(Show)) + "]",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "?",
    };

    public static void Equal<T>(T expected, T actual)
    {
        bool same = expected is IEnumerable left && actual is IEnumerable right && expected is not string
            ? left.Cast<object?>().SequenceEqual(right.Cast<object?>())
            : EqualityComparer<T>.Default.Equals(expected, actual);
        Check(same, $"expected {Show(expected)}, got {Show(actual)}");
    }

    public static void Equal<T>(IEnumerable<T> expected, IEnumerable<T> actual) =>
        Check(expected.SequenceEqual(actual), $"expected {Show(expected)}, got {Show(actual)}");

    public static void Equal(double expected, double actual, int precision) =>
        Check(Math.Round(expected, precision) == Math.Round(actual, precision), $"expected {Show(expected)}, got {Show(actual)} to {precision} places");

    public static void Equal(float expected, float actual, int precision) => Equal((double)expected, actual, precision);

    public static void True(bool condition, string? message = null) => Check(condition, message ?? "expected true");

    public static void False(bool condition, string? message = null) => Check(!condition, message ?? "expected false");

    public static void Null(object? value) => Check(value == null, $"expected null, got {Show(value)}");

    public static void NotNull(object? value) => Check(value != null, "expected a value, got null");

    public static void Empty(IEnumerable sequence) => Check(!sequence.Cast<object?>().Any(), $"expected empty, got {Show(sequence)}");

    public static T Single<T>(IEnumerable<T> sequence)
    {
        var items = sequence.ToList();
        Check(items.Count == 1, $"expected one item, got {Show(items)}");
        return items.Count > 0 ? items[0] : default!;
    }

    public static void All<T>(IEnumerable<T> sequence, Action<T> check)
    {
        foreach (var item in sequence)
            check(item);
    }

    public static void Skip(string reason) => throw new SkipException(reason);
}
