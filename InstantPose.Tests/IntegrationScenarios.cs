using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.Assertions;

namespace InstantPose.Tests;

/// <summary>
/// P8.7a's game-free parts (<c>Game/PluginIntegrations.cs</c>): the short cache on a version gate (kept until its lifetime runs out, read again
/// at once after an invalidation, one made during a read not lost); the Allow switches' refusal text and last refusal; a plugin found by its
/// internal name and loaded, not its shown name; the status line; and the Brio and Ktisis banner.
/// </summary>
internal static class IntegrationScenarios
{
    public static void Run()
    {
        Scenarios.Run(CacheExpires);
        Scenarios.Run(CacheInvalidated);
        Scenarios.Run(SwitchRefusals);
        Scenarios.Run(PresenceByInternalName);
        Scenarios.Run(StatusText);
        Scenarios.Run(BannerDecision);
    }

    static void CacheExpires()
    {
        long now = 5000;
        var reads = 0;
        var answer = true;
        var cache = new ShortCache<bool>(() => { reads++; return answer; }, () => now, 1000);
        Check(cache.Value && reads == 1, "cache: the first read asks");
        answer = false;
        now += 999;
        Check(cache.Value && reads == 1, "cache: kept until its lifetime runs out");
        now += 1;
        Check(!cache.Value && reads == 2, "cache: read again once the lifetime ran out, to the millisecond");
        Check(!cache.Value && reads == 2, "cache: then kept again");
        Check(PosingPlugins.CacheMilliseconds == 1000, "cache: a second");
    }

    static void CacheInvalidated()
    {
        long now = 0;
        var reads = 0;
        var answer = 1;
        ShortCache<int>? cache = null;
        var invalidateDuringRead = false;
        cache = new ShortCache<int>(() =>
        {
            reads++;
            if (invalidateDuringRead)
            {
                invalidateDuringRead = false;
                cache!.Invalidate();
            }
            return answer;
        }, () => now, 1000);
        Check(cache.Value == 1 && reads == 1, "invalidate: first read");
        answer = 2;
        cache.Invalidate();
        Check(cache.Value == 2 && reads == 2, "invalidate: the next read asks again at once (a plugin's Initialized or Disposed event)");
        Check(cache.Value == 2 && reads == 2, "invalidate: then kept");
        answer = 3;
        invalidateDuringRead = true;
        cache.Invalidate();
        Check(cache.Value == 3 && reads == 3, "invalidate: read during an event");
        answer = 4;
        Check(cache.Value == 4 && reads == 4, "invalidate: an event during the read makes the next read ask again");
        Check(cache.Value == 4 && reads == 4, "invalidate: and after that it is kept");
    }

    static void SwitchRefusals()
    {
        var allowed = new Dictionary<LinkPlugin, bool> { [LinkPlugin.Penumbra] = true, [LinkPlugin.Glamourer] = false, [LinkPlugin.CustomizePlus] = false };
        var at = new DateTime(2026, 12, 5, 14, 3, 22);
        var switches = new PluginSwitches(plugin => allowed[plugin], () => at);
        Check(switches.Allowed(LinkPlugin.Penumbra) && !switches.Allowed(LinkPlugin.Glamourer), "switches: read live");
        Check(switches.Refused(LinkPlugin.Penumbra) == null && switches.LastRefusal(LinkPlugin.Penumbra) == null, "switches: allowed, no refusal kept");
        Check(PluginSwitches.Off(LinkPlugin.Glamourer) == "Glamourer is switched off in Settings." && PluginSwitches.Off(LinkPlugin.CustomizePlus) == "Customize+ is switched off in Settings.",
            "switches: the refusal names the plugin and says where");
        Check(switches.Refused(LinkPlugin.Glamourer) == "Glamourer is switched off in Settings." &&
              switches.LastRefusal(LinkPlugin.Glamourer) == new PluginRefusal("Glamourer is switched off in Settings.", at), "switches: refused and kept with its time");
        at = at.AddMinutes(1);
        Check(switches.Refused(LinkPlugin.Glamourer, "the look wasn't applied.") == "Glamourer is switched off in Settings, so the look wasn't applied." &&
              switches.LastRefusal(LinkPlugin.Glamourer)!.At == at, "switches: with what it left out, the newest kept");
        Check(switches.LastRefusal(LinkPlugin.CustomizePlus) == null, "switches: kept per plugin");
        allowed[LinkPlugin.Glamourer] = true;
        Check(switches.Refused(LinkPlugin.Glamourer) == null && switches.LastRefusal(LinkPlugin.Glamourer) != null, "switches: on again, the last refusal stays for the status line");
    }

    static void PresenceByInternalName()
    {
        InstalledPlugin[] list =
        [
            new("BrioFork", "Brio", true, "9.9"),
            new("Ktisis", "Ktisis", false, "0.3"),
            new("CustomizePlus", "Customize+", false, "2.2.1.2"),
            new("CustomizePlus", "Customize+", true, "2.2.1.3"),
            new("Glamourer", "Glamourer", true, null),
        ];
        Check(PluginPresence.Find(list, "Brio") == default, "presence: a plugin shown as Brio but named otherwise isn't Brio");
        Check(PluginPresence.Find(list, "Ktisis") == new PluginPresence(false, "0.3"), "presence: installed but not loaded");
        Check(PluginPresence.Find(list, "CustomizePlus") == new PluginPresence(true, "2.2.1.3"), "presence: the loaded one of two entries");
        Check(PluginPresence.Find(list, "Glamourer") == new PluginPresence(true, null), "presence: loaded, version unknown");
        Check(PluginPresence.Find(list, "glamourer") == default, "presence: the internal name matched exactly");
        Check(PluginStatus.InternalName(LinkPlugin.CustomizePlus) == "CustomizePlus" && PluginStatus.InternalName(LinkPlugin.Penumbra) == "Penumbra" &&
              PluginStatus.InternalName(LinkPlugin.Glamourer) == "Glamourer", "presence: the internal names");
    }

    static void StatusText()
    {
        var refusal = new PluginRefusal("Glamourer is switched off in Settings.", new DateTime(2026, 12, 5, 14, 3, 22));
        Check(new PluginStatus(LinkPlugin.Penumbra, true, "1.7.2.1", true, true, null).Text == "Penumbra 1.7.2.1: ready; allowed.", "status: ready and allowed");
        Check(new PluginStatus(LinkPlugin.Glamourer, true, "1.7.1.3", true, false, refusal).Text ==
              "Glamourer 1.7.1.3: ready; switched off in Settings. Last blocked at 14:03:22: Glamourer is switched off in Settings.", "status: switched off, with its last refusal");
        Check(new PluginStatus(LinkPlugin.CustomizePlus, true, "3.0", false, true, null).Text ==
              "Customize+ 3.0: loaded, but not responding or its version isn't supported; allowed.", "status: loaded at a version not read");
        Check(new PluginStatus(LinkPlugin.CustomizePlus, false, null, false, true, null).Text == "Customize+: not loaded; allowed.", "status: not loaded");
    }

    static void BannerDecision()
    {
        Check(PosingPlugins.Banner(false, false, null) == null && PosingPlugins.Banner(false, false, true) == null, "banner: none without Brio or Ktisis");
        Check(PosingPlugins.Banner(true, false, null) is { Warning: true } brio && brio.Text.StartsWith("Brio is loaded and also poses bones and the camera", StringComparison.Ordinal) &&
              brio.Text.Contains("Don't pose the same actor with both"),
            "banner: Brio loaded, a warning");
        Check(PosingPlugins.Banner(false, true, false) is { Warning: false } idle && idle.Text.StartsWith("Ktisis is loaded", StringComparison.Ordinal) && !idle.Text.Contains("posing is on"),
            "banner: Ktisis loaded and not posing, a note");
        Check(PosingPlugins.Banner(false, true, null) is { Warning: false }, "banner: Ktisis not answering, a note");
        Check(PosingPlugins.Banner(false, true, true) is { Warning: true } posing && posing.Text.EndsWith("Ktisis posing is on.", StringComparison.Ordinal),
            "banner: Ktisis posing, a warning that says so");
        Check(PosingPlugins.Banner(true, true, false) is { Warning: true } both && both.Text.StartsWith("Brio and Ktisis are loaded and also pose", StringComparison.Ordinal),
            "banner: both loaded");
        Check(PosingPlugins.Banner(false, false, true) == null, "banner: a posing answer without Ktisis loaded shows nothing");
        Check(PosingPlugins.KtisisIsPosing == "Ktisis.IsPosing", "banner: Ktisis's gate");
    }
}
