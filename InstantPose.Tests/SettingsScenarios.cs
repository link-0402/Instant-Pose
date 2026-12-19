using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// The settings hold a Bridge test takes: no save while held, and the release puts the settings back as they were, unsaved, the
/// collections refilled in place so the library's references to them stay good. On a stand-in for the configuration. Then the gizmo's snap
/// switches, the reopen button, the Only moved bones box and the Appearance window's open state on the configuration itself (compiled with a stand-in for Dalamud's interface), written and read with System.Text.Json in place of
/// Dalamud's Newtonsoft: both keep a property's initial value when the file has none.
/// </summary>
internal static class SettingsScenarios
{
    public static void Run()
    {
        Scenarios.Run(HeldSavesSkipped);
        Scenarios.Run(FirstTakeKept);
        Scenarios.Run(CollectionsRefilledInPlace);
        Scenarios.Run(LibraryUnderHold);
        Scenarios.Run(SnapSettingsDefaults);
        Scenarios.Run(SnapSettingsRoundTrip);
        Scenarios.Run(ReopenAndMovedDefaults);
        Scenarios.Run(ReopenAndMovedRoundTrip);
        Scenarios.Run(AppearanceWindowKept);
    }

    /// <summary>The Appearance window's open state: closed in a new configuration and in an older file without it; saved open, it reads back open.</summary>
    static void AppearanceWindowKept()
    {
        Assertions.Check(!new Configuration().ShowAppearanceWindow, "a new configuration has the Appearance window closed");
        var older = JsonNode.Parse(JsonSerializer.Serialize(new Configuration { ShowAnimationWindow = true }, WithFields))!.AsObject();
        older.Remove(nameof(Configuration.ShowAppearanceWindow));
        var loaded = JsonSerializer.Deserialize<Configuration>(older.ToJsonString(), WithFields)!;
        Assertions.Check(!loaded.ShowAppearanceWindow && loaded.ShowAnimationWindow, "a file saved before it loads with it closed, the rest unchanged");
        var read = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(new Configuration { ShowAppearanceWindow = true }, WithFields), WithFields)!;
        Assertions.Check(read.ShowAppearanceWindow, "saved open, it reads back open");
    }

    // Newtonsoft writes a Vector2's X and Y, which are fields; System.Text.Json does only when asked.
    static readonly JsonSerializerOptions WithFields = new() { IncludeFields = true };

    /// <summary>The reopen button and the Only moved bones box (P9.2): button on, never moved, box off, in a new configuration and in an older file without them.</summary>
    static void ReopenAndMovedDefaults()
    {
        var made = new Configuration();
        Assertions.Check(made.ShowReopenButton && made.ReopenButtonPosition == null, "a new configuration shows the reopen button where it starts");
        Assertions.Check(!made.OnlyMovedBones, "and shows every bone, not only the moved ones");
        var older = JsonNode.Parse(JsonSerializer.Serialize(new Configuration { ShowNsfwBones = true, AllowHoldSnap = false }, WithFields))!.AsObject();
        older.Remove(nameof(Configuration.ShowReopenButton));
        older.Remove(nameof(Configuration.ReopenButtonPosition));
        older.Remove(nameof(Configuration.OnlyMovedBones));
        var loaded = JsonSerializer.Deserialize<Configuration>(older.ToJsonString(), WithFields)!;
        Assertions.Check(loaded.ShowReopenButton && loaded.ReopenButtonPosition == null && !loaded.OnlyMovedBones, "a file saved before them loads with the same");
        Assertions.Check(loaded.ShowNsfwBones && !loaded.AllowHoldSnap, "and with its other settings unchanged");
    }

    /// <summary>Changed, the three are saved and read back; the Bridge's hold puts them back.</summary>
    static void ReopenAndMovedRoundTrip()
    {
        var changed = new Configuration { ShowReopenButton = false, ReopenButtonPosition = new Vector2(812.5f, 64), OnlyMovedBones = true };
        var read = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(changed, WithFields), WithFields)!;
        Assertions.Check(!read.ShowReopenButton && read.ReopenButtonPosition == new Vector2(812.5f, 64) && read.OnlyMovedBones, "the file keeps them and reads them back");
        var settings = new Configuration();
        var hold = new SettingsHold<Configuration>(settings, () => { }, config => JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config, WithFields), WithFields)!);
        hold.Take();
        settings.ShowReopenButton = false;
        settings.ReopenButtonPosition = new Vector2(5, 5);
        settings.OnlyMovedBones = true;
        hold.Release();
        Assertions.Check(settings.ShowReopenButton && settings.ReopenButtonPosition == null && !settings.OnlyMovedBones, "a test's change under the hold is put back on release");
    }

    /// <summary>The gizmo's snap switches (P9.1): on in a new configuration, and on when an older file without them loads, the rest as it was.</summary>
    static void SnapSettingsDefaults()
    {
        var made = new Configuration();
        Assertions.Check(made.AllowHoldSnap && made.AllowRaySnap, "a new configuration has hold snap and ray snap on");
        var older = JsonNode.Parse(JsonSerializer.Serialize(new Configuration { AllowAxisFlip = false, PoseLibraryTile = 200 }))!.AsObject();
        older.Remove(nameof(Configuration.AllowHoldSnap));
        older.Remove(nameof(Configuration.AllowRaySnap));
        var loaded = JsonSerializer.Deserialize<Configuration>(older.ToJsonString())!;
        Assertions.Check(loaded.AllowHoldSnap && loaded.AllowRaySnap, "a file saved before them loads with both on");
        Assertions.Check(!loaded.AllowAxisFlip && loaded.PoseLibraryTile == 200 && loaded.Version == 1, "and with its other settings unchanged");
    }

    /// <summary>Switched off, both are saved and read back off; the Bridge's hold puts them back on.</summary>
    static void SnapSettingsRoundTrip()
    {
        var off = new Configuration { AllowHoldSnap = false, AllowRaySnap = false };
        var json = JsonSerializer.Serialize(off);
        var file = JsonNode.Parse(json)!.AsObject();
        Assertions.Check(file[nameof(Configuration.AllowHoldSnap)]?.GetValue<bool>() == false && file[nameof(Configuration.AllowRaySnap)]?.GetValue<bool>() == false,
            "the file keeps both switched off");
        var read = JsonSerializer.Deserialize<Configuration>(json)!;
        Assertions.Check(!read.AllowHoldSnap && !read.AllowRaySnap, "and reads them back off");
        var settings = new Configuration();
        var hold = new SettingsHold<Configuration>(settings, () => { }, config => JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(config))!);
        hold.Take();
        settings.AllowHoldSnap = false;
        settings.AllowRaySnap = false;
        hold.Release();
        Assertions.Check(settings.AllowHoldSnap && settings.AllowRaySnap, "a test's change under the hold is put back on release");
    }

    /// <summary>The configuration's shapes: values, a record, a list, a set and a dictionary.</summary>
    sealed class Settings
    {
        public int Number { get; set; } = 1;
        public string? Folder { get; set; } = "start";
        public ImportOptions Options { get; set; } = new();
        public List<string> Folders { get; set; } = ["a"];
        public HashSet<string> Favourites { get; set; } = ["x"];
        public Dictionary<string, Vector3> Offsets { get; set; } = new() { ["j_kubi"] = Vector3.UnitY };
    }

    static Settings Copy(Settings settings) => new()
    {
        Number = settings.Number,
        Folder = settings.Folder,
        Options = settings.Options,
        Folders = [.. settings.Folders],
        Favourites = [.. settings.Favourites],
        Offsets = new(settings.Offsets),
    };

    static SettingsHold<Settings> Hold(Settings settings, Action saved) => new(settings, saved, Copy);

    static void HeldSavesSkipped()
    {
        var settings = new Settings();
        var saves = 0;
        var hold = Hold(settings, () => saves++);
        hold.Save();
        Assertions.Check(saves == 1 && !hold.Held, "a save goes through while nothing holds the settings");
        Assertions.Check(hold.Take() && hold.Held, "a test takes the hold");
        settings.Number = 7;
        settings.Folder = null;
        settings.Options = settings.Options with { Rotation = false };
        hold.Save();
        Assertions.Check(saves == 1, "a save while held is skipped");
        Assertions.Check(hold.Release() && !hold.Held && saves == 1, "the release saves nothing");
        Assertions.Check(settings.Number == 1 && settings.Folder == "start" && settings.Options.Rotation, "the release puts the values back as they were");
        hold.Save();
        Assertions.Check(saves == 2, "saves go through again after the release");
        Assertions.Check(!hold.Release() && settings.Number == 1, "a release with nothing held does nothing");
    }

    static void FirstTakeKept()
    {
        var settings = new Settings();
        var hold = Hold(settings, () => { });
        hold.Take();
        settings.Number = 5;
        Assertions.Check(!hold.Take(), "a second take while held is refused");
        hold.Release();
        Assertions.Check(settings.Number == 1, "the release gives back the settings from the first take");
        settings.Number = 9;
        Assertions.Check(hold.Take() && hold.Release() && settings.Number == 9, "a take after a release copies the settings anew");
    }

    static void CollectionsRefilledInPlace()
    {
        var settings = new Settings();
        var (folders, favourites, offsets) = (settings.Folders, settings.Favourites, settings.Offsets);
        var hold = Hold(settings, () => { });
        hold.Take();
        folders.Add("b");
        folders.Remove("a");
        favourites.Add("y");
        offsets["j_kubi"] = Vector3.UnitX;
        offsets["j_kao"] = Vector3.One;
        hold.Release();
        Assertions.Check(ReferenceEquals(settings.Folders, folders) && ReferenceEquals(settings.Favourites, favourites) && ReferenceEquals(settings.Offsets, offsets),
            "the collections are the same objects after the release");
        Assertions.Check(folders.SequenceEqual(["a"]) && favourites.SetEquals(["x"]) && offsets.Count == 1 && offsets["j_kubi"] == Vector3.UnitY,
            "and hold what they held when the hold was taken");
    }

    static void LibraryUnderHold()
    {
        var settings = new Settings { Folders = [], Favourites = [] };
        var saves = 0;
        var hold = Hold(settings, () => saves++);
        var root = Path.Combine(Path.GetTempPath(), "InstantPoseSettings-" + Guid.NewGuid().ToString("N"));
        var library = new PoseLibraryState(settings.Folders, settings.Favourites, [], hold.Save, Path.Combine(root, "AutoSaves"));
        var saved = Path.Combine(root, "Saved");
        var unsaved = Path.Combine(root, "Unsaved");
        hold.Take();
        Assertions.Check(library.AddRoot(saved) && library.Roots.Contains(saved) && saves == 0, "a saved change while held shows, but isn't saved");
        Assertions.Check(library.AddRoot(unsaved, persist: false) && library.Roots.Contains(unsaved), "the Bridge tool's unsaved folder shows over it");
        library.DropUnsaved();
        Assertions.Check(!library.Roots.Contains(unsaved) && library.Roots.Contains(saved), "dropping the unsaved changes keeps the held one");
        hold.Release();
        Assertions.Check(library.Roots.Count == 0 && saves == 0, "the release takes the held change out of the library's own list, unsaved");
        Assertions.Check(library.AddRoot(saved) && saves == 1 && settings.Folders.SequenceEqual([saved]), "after it a change is saved, in the configuration's list");
    }
}
