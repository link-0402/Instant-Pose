namespace InstantPose.Game;

/// <summary>
/// A read kept for a short time (p8-map row 187): a plugin's IPC version gate, which every <c>Available</c> read called, and the plugin list.
/// Read again once <see cref="Lifetime"/> milliseconds of the clock passed, or at the next read after <see cref="Invalidate"/> (a plugin's
/// Initialized or Disposed event, Dalamud's plugin list changing). Invalidate only flips a flag, so the events may come from any thread; the
/// reads are the framework thread's. No game access: the offline tests compile this file.
/// </summary>
internal sealed class ShortCache<T>(Func<T> read, Func<long> clock, long lifetime)
{
    private T value = default!;
    private long readAt;
    private volatile bool fresh;

    public long Lifetime => lifetime;

    public T Value
    {
        get
        {
            var now = clock();
            if (!fresh || now - readAt >= lifetime)
            {
                // Marked fresh before the read: an invalidation during it makes the next read go to the plugin again.
                fresh = true;
                value = read();
                readAt = now;
            }
            return value;
        }
    }

    public void Invalidate() => fresh = false;
}

/// <summary>A refusal by an Allow switch: what it said, and when (local time).</summary>
internal sealed record PluginRefusal(string Text, DateTime At);

/// <summary>
/// The Settings window's Allow switches for Penumbra, Glamourer and Customize+ (p8-map decision 10, Brio's <c>Allow*Integration</c>, on by
/// default), read live through <paramref name="allowed"/> (a Bridge test's settings release puts them back in place). A switch gates only new
/// calls: an apply, a link, a spawn's copied look or collection. Every put back (a spawn's delete, an <see cref="ActorLinks"/> record, an MCDF
/// collection, a Glamourer state dropped, the exits) runs whatever it says, so switching a plugin off never strands what Instant Pose put
/// there. Each refusal says why and is kept as the plugin's last, for its status line. No game access: the offline tests compile this file.
/// Framework thread only.
/// </summary>
internal sealed class PluginSwitches(Func<LinkPlugin, bool> allowed, Func<DateTime>? now = null)
{
    private readonly Dictionary<LinkPlugin, PluginRefusal> last = [];

    public static string Off(LinkPlugin plugin) => $"{ActorLinks.Name(plugin)} is switched off in Settings.";

    public bool Allowed(LinkPlugin plugin) => allowed(plugin);

    /// <summary>Why a new call to the plugin is refused now (with what it leaves out, when given), kept as its last refusal; null when allowed.</summary>
    public string? Refused(LinkPlugin plugin, string? consequence = null)
    {
        if (allowed(plugin))
            return null;
        var text = consequence == null ? Off(plugin) : $"{ActorLinks.Name(plugin)} is switched off in Settings: {consequence}";
        last[plugin] = new PluginRefusal(text, (now ?? (() => DateTime.Now))());
        return text;
    }

    public PluginRefusal? LastRefusal(LinkPlugin plugin) => last.GetValueOrDefault(plugin);
}

/// <summary>A plugin as Dalamud lists it: its internal name (the one matched), its shown name, whether it is loaded, and its version.</summary>
internal readonly record struct InstalledPlugin(string InternalName, string Name, bool IsLoaded, string? Version);

/// <summary>Whether a plugin is loaded now, with its version.</summary>
internal readonly record struct PluginPresence(bool Loaded, string? Version)
{
    /// <summary>
    /// The loaded plugin with this internal name (Ktisis's <c>IpcManager</c> test, not Brio's shown-name match, p8-map row 187), else one
    /// installed but not loaded (its version shown), else none.
    /// </summary>
    public static PluginPresence Find(IEnumerable<InstalledPlugin> installed, string internalName)
    {
        PluginPresence found = default;
        foreach (var plugin in installed)
        {
            if (!string.Equals(plugin.InternalName, internalName, StringComparison.Ordinal))
                continue;
            if (plugin.IsLoaded)
                return new PluginPresence(true, plugin.Version);
            found = new PluginPresence(false, plugin.Version);
        }
        return found;
    }
}

/// <summary>
/// One plugin's status line on the Settings window and for the Bridge: loaded (with its version), whether its IPC answers at a version Instant
/// Pose reads, whether its switch allows new calls, and its last refusal by the switch.
/// </summary>
internal sealed record PluginStatus(LinkPlugin Plugin, bool Loaded, string? Version, bool Answers, bool Allowed, PluginRefusal? LastRefusal)
{
    /// <summary>The internal names Dalamud lists them by.</summary>
    public static string InternalName(LinkPlugin plugin) => plugin switch
    {
        LinkPlugin.Penumbra => "Penumbra",
        LinkPlugin.Glamourer => "Glamourer",
        _ => "CustomizePlus",
    };

    public string Text
    {
        get
        {
            var name = ActorLinks.Name(Plugin) + (Version != null ? " " + Version : string.Empty);
            var state = Answers ? "ready" : Loaded ? "loaded, but its IPC isn't ready or its version isn't supported" : "not loaded";
            var text = $"{name}: {state}; {(Allowed ? "allowed" : "switched off in Settings")}.";
            return LastRefusal is { } refusal ? $"{text} Last refusal at {refusal.At:HH:mm:ss}: {refusal.Text}" : text;
        }
    }
}

/// <summary>The banner Brio or Ktisis being loaded puts on the posing window; a warning, or a note while only an idle Ktisis is loaded.</summary>
internal sealed record PosingBanner(string Text, bool Warning);

/// <summary>
/// Brio and Ktisis next to Instant Pose (p8-map rows 181 and decision 10): each writes the same bones and the GPose camera, so posing one actor
/// with two of them makes them fight. Found by internal name; Ktisis's <c>IsPosing</c> read at most once a second. Nothing here calls either
/// plugin to change anything, and nothing is switched off. No game access: the offline tests compile this file.
/// </summary>
internal static class PosingPlugins
{
    public const string Brio = "Brio", Ktisis = "Ktisis";

    /// <summary>Ktisis's own gate: <c>() -> bool</c>, whether its posing is on (Ktisis 2c8015c6 <c>Interop/Ipc/IpcProvider.cs</c>, source-read).</summary>
    public const string KtisisIsPosing = "Ktisis.IsPosing";

    /// <summary>How long a Ktisis <c>IsPosing</c> answer, the plugin list and each plugin's version gate are kept, in milliseconds.</summary>
    public const long CacheMilliseconds = 1000;

    /// <summary>The banner, or null with neither loaded. <paramref name="ktisisPosing"/> is null when Ktisis didn't answer.</summary>
    public static PosingBanner? Banner(bool brio, bool ktisis, bool? ktisisPosing)
    {
        if (!brio && !ktisis)
            return null;
        var who = brio && ktisis ? "Brio and Ktisis are" : brio ? "Brio is" : "Ktisis is";
        var text = $"{who} loaded: {(brio && ktisis ? "they write" : "it writes")} the same bones and camera as Instant Pose in GPose, so posing an actor " +
                   "with both makes them fight. Pose with one at a time; Instant Pose switches nothing off.";
        if (ktisis && ktisisPosing == true)
            text += " Ktisis's posing is on now.";
        return new PosingBanner(text, brio || ktisis && ktisisPosing == true);
    }
}
