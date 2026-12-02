using System.Collections;
using System.Reflection;

namespace InstantPose;

/// <summary>
/// Every save of the settings <paramref name="live"/> goes through <see cref="Save"/>, which a Bridge test can hold: <see cref="Take"/> keeps
/// a deep copy (<paramref name="copy"/>) and from then on every save is skipped, so the file on disk stays the user's whatever the test
/// changes, even if the plugin is unloaded or the game stops mid-test. <see cref="Release"/> puts the copy back into the live object without
/// saving: each public property set again, and each collection (a list, a set, a dictionary) emptied and refilled in place, since the
/// windows keep references to them (the library's folders and favourites). No game access: the offline tests compile this file.
/// </summary>
internal sealed class SettingsHold<T>(T live, Action save, Func<T, T> copy) where T : class
{
    private T? held;

    /// <summary>Whether a test holds the settings: nothing is saved until <see cref="Release"/>.</summary>
    public bool Held => held != null;

    /// <summary>Saves the settings, unless they are held.</summary>
    public void Save()
    {
        if (held == null)
            save();
    }

    /// <summary>Holds the settings as they are now; false when they are held already (the first copy is kept).</summary>
    public bool Take()
    {
        if (held != null)
            return false;
        held = copy(live);
        return true;
    }

    /// <summary>Puts the settings back as they were when taken, unsaved, and lets saves through again; false when they weren't held.</summary>
    public bool Release()
    {
        if (held is not { } saved)
            return false;
        held = null;
        foreach (var property in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0)
                continue;
            var value = property.GetValue(saved);
            if (!Refill(property.GetValue(live), value) && property.CanWrite)
                property.SetValue(live, value);
        }
        return true;
    }

    /// <summary>Empties the collection <paramref name="into"/> and fills it with <paramref name="from"/>'s items; false when it isn't a writable collection of the same type.</summary>
    private static bool Refill(object? into, object? from)
    {
        if (into == null || from == null || into.GetType() != from.GetType() || ReferenceEquals(into, from))
            return false;
        var collection = into.GetType().GetInterfaces().FirstOrDefault(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ICollection<>));
        if (collection == null || collection.GetProperty(nameof(ICollection<object>.IsReadOnly))!.GetValue(into) is true)
            return false;
        var add = collection.GetMethod(nameof(ICollection<object>.Add))!;
        collection.GetMethod(nameof(ICollection<object>.Clear))!.Invoke(into, null);
        foreach (var item in (IEnumerable)from)
            add.Invoke(into, [item]);
        return true;
    }
}
