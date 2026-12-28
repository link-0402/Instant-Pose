using InstantPose.Tests.Support;
using InstantPose.Windows;
using Newtonsoft.Json;

namespace InstantPose.Tests;

/// <summary>The configuration read back as Dalamud reads it (Newtonsoft, with type names), after a newer version wrote it.</summary>
internal static class SavedSettingsScenarios
{
    public static void Run()
    {
        var settings = new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.Objects };
        var made = new Configuration { AutoSaveSeconds = 77 };
        made.Hotkeys.Remove(HotkeyAction.ToggleGizmoMode);
        var older = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(made, settings), settings)!;
        Assertions.Check(Hotkeys.Of(older.Hotkeys, HotkeyAction.ToggleGizmoMode) == new HotkeyBinding(Hotkeys.Z),
            "hotkeys: old configurations get plain Z for the gizmo switch");
        made.Hotkeys[HotkeyAction.ToggleGizmoMode] = new HotkeyBinding(Hotkeys.Y, Shift: true);
        made.Hotkeys[HotkeyAction.ToggleIk] = new HotkeyBinding(0x4B, Ctrl: true);
        made.Hotkeys[HotkeyAction.Undo] = HotkeyBinding.None;
        var text = JsonConvert.SerializeObject(made, settings);
        var read = JsonConvert.DeserializeObject<Configuration>(text, settings)!;
        Assertions.Check(read.AutoSaveSeconds == 77 && read.Hotkeys.OrderBy(pair => pair.Key).SequenceEqual(made.Hotkeys.OrderBy(pair => pair.Key)),
            "hotkeys: read back as they were written, a cleared one too");

        var newer = text.Replace("\"ToggleIk\":", "\"AddedLater\":{\"Key\":9,\"Ctrl\":false,\"Shift\":false,\"Alt\":false},\"3\":{\"Key\":9},\"ToggleOverlay\":\"broken\",\"ToggleIk\":", StringComparison.Ordinal);
        Assertions.Require(newer != text, "hotkeys: the file has the action's name");
        read = JsonConvert.DeserializeObject<Configuration>(newer, settings)!;
        Assertions.Check(read.AutoSaveSeconds == 77 && read.Hotkeys[HotkeyAction.ToggleIk] == new HotkeyBinding(0x4B, Ctrl: true) &&
                         read.Hotkeys.GetValueOrDefault(HotkeyAction.ToggleOverlay) == Hotkeys.Defaults.GetValueOrDefault(HotkeyAction.ToggleOverlay) &&
                         read.Hotkeys.Count == made.Hotkeys.Count,
            "hotkeys: an action only a newer version knows is left out, and a binding that isn't one takes its default; the rest is read");
    }
}
