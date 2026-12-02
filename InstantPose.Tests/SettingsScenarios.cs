using System.Numerics;
using InstantPose.Posing;
using InstantPose.Tests.Support;
using InstantPose.Windows;

namespace InstantPose.Tests;

/// <summary>
/// The settings hold a Bridge test takes: no save while held, and the release puts the settings back as they were, unsaved, the
/// collections refilled in place so the library's references to them stay good. On a stand-in for the configuration, which needs Dalamud.
/// </summary>
internal static class SettingsScenarios
{
    public static void Run()
    {
        Scenarios.Run(HeldSavesSkipped);
        Scenarios.Run(FirstTakeKept);
        Scenarios.Run(CollectionsRefilledInPlace);
        Scenarios.Run(LibraryUnderHold);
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
        var library = new PoseLibraryState(settings.Folders, settings.Favourites, hold.Save, Path.Combine(root, "AutoSaves"));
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
