using System.Numerics;
using System.Text;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The file half every preset store shares, run through each of the seven: two game clients on one file keep each other's presets; a file that
/// can't be read is backed up before it is written over, also when it broke after this client read it; one in use isn't written over; and each
/// store says so in its own words.
/// </summary>
internal static class PresetFileScenarios
{
    public static void Run()
    {
        foreach (var row in Rows)
        {
            Scenarios.Run(() => TwoClients(row), row.File);
            Scenarios.Run(() => Unreadable(row), row.File);
            Scenarios.Run(() => BrokenMeanwhile(row), row.File);
            Scenarios.Run(() => InUse(row), row.File);
        }
    }

    /// <summary>One game client's store: saves a preset of the name given, the names it shows, and its problem.</summary>
    private sealed record Client(Action<string> Save, Func<IEnumerable<string>> Shown, Func<string?> Problem)
    {
        public string Names => string.Join(", ", Shown());
    }

    /// <summary>A store and its words: a file it can't read, where the copy went, a file in use and a write that failed.</summary>
    private sealed record Row(string File, string Unread, string Copied, string InUse, string NotSaved, Func<string, Action<string>?, Client> Open);

    // Names a partner preset may have too.
    private const string First = "Aria Sun", Second = "Bea Moon", Third = "Cid Star";

    private static readonly CameraRecord Camera = new(CameraKind.Game, First, default, new CameraView(Vector2.Zero, Vector2.Zero, 3, 0, 0));
    private static readonly LightRecord Light = new(First, LightDefaults.For((uint)LightShapeId.PointLight)!.Value);
    private static readonly EnvironmentRecord Weather = new(null, 4, [], false);
    private static readonly PostFxRecord Rays = new(GodRaySettings.Default with { Enabled = true });
    private static readonly NamedFace Face = NamedFaceCatalog.Load().Faces[0];

    private static readonly Row[] Rows =
    [
        new(CameraPresetStore.FileName, "The camera presets couldn't be read (", "it was backed up as",
            "The camera presets weren't saved: another program is using their file. Try again.", "The camera presets couldn't be saved: ", (folder, warn) =>
            {
                var store = new CameraPresetStore(folder, warn);
                return new Client(name => store.Save(Camera with { Name = name }), () => store.Presets.Select(preset => preset.Name), () => store.Problem);
            }),
        new(LightPresetStore.FileName, "The light presets couldn't be read (", "it was backed up as",
            "The light presets weren't saved: another program is using their file. Try again.", "The light presets couldn't be saved: ", (folder, warn) =>
            {
                var store = new LightPresetStore(folder, warn);
                return new Client(name => store.Save(Light with { Name = name }), () => store.Presets.Select(preset => preset.Name), () => store.Problem);
            }),
        new(LightSetupStore.FileName, "The lighting setups couldn't be read (", "it was backed up as",
            "The lighting setups weren't saved: another program is using their file. Try again.", "The lighting setups couldn't be saved: ", (folder, warn) =>
            {
                var store = new LightSetupStore(folder, warn);
                return new Client(name => store.Save(new LightSetupRecord(name, "One light.", [Light])), () => store.Setups.Select(setup => setup.Name), () => store.Problem);
            }),
        new(EnvironmentPresetStore.FileName, "The environment presets couldn't be read (", "it was backed up as",
            "The environment presets weren't saved: another program is using their file. Try again.", "The environment presets couldn't be saved: ", (folder, warn) =>
            {
                var store = new EnvironmentPresetStore(folder, [], warn);
                return new Client(name => store.Save(name, Weather), () => store.Presets.Select(preset => preset.Name), () => store.Problem);
            }),
        new(PartnerPresetStore.FileName, "The presets couldn't be read (", "it was backed up as",
            "The presets weren't saved: another program is using their file. Try again.", "The presets couldn't be saved: ", (folder, warn) =>
            {
                var store = new PartnerPresetStore(folder, warn);
                return new Client(name => store.Save(new PartnerPreset(new Guid(Encoding.ASCII.GetBytes(name.PadRight(16))), name, null, null, null), null, out _), () => store.Presets.Select(preset => preset.Name),
                    () => store.Problem);
            }),
        new(PostFxPresetStore.FileName, "The effects presets couldn't be read (", "it was backed up as",
            "The effects presets weren't saved: another program is using their file. Try again.", "Couldn't save the effects presets: ", (folder, warn) =>
            {
                var store = new PostFxPresetStore(folder, warn);
                return new Client(name => store.Save(name, Rays), () => store.Presets.Select(preset => preset.Name), () => store.Problem);
            }),
        new(SavedFaceStore.FileName, "The saved expressions couldn't be read (", "the file was backed up as",
            "The expressions weren't saved: another program is using their file. Try again.", "The expressions couldn't be saved: ", (folder, warn) =>
            {
                var store = new SavedFaceStore(folder, warn);
                return new Client(name => store.Save(Face with { Id = "own-" + name, Name = name }), () => store.Faces.Select(face => face.Name), () => store.Problem);
            }),
    ];

    private static void InFolder(Action<string> run)
    {
        var temp = Path.Combine(Path.GetTempPath(), "ip-preset-file-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try { run(temp); }
        finally { Directory.Delete(temp, true); }
    }

    private static void TwoClients(Row row) => InFolder(temp =>
    {
        var warnings = new List<string>();
        var mine = row.Open(temp, warnings.Add);
        var other = row.Open(temp, warnings.Add);
        mine.Save(First);
        other.Save(Second);
        Assertions.Check(row.Open(temp, null).Names == $"{First}, {Second}" && other.Names == $"{First}, {Second}" && mine.Problem() == null && other.Problem() == null &&
                         warnings.Count == 0 && Directory.GetFiles(temp).Length == 1,
            $"{row.File}: two clients each save one, both are kept ({row.Open(temp, null).Names})");
        mine.Save(Third);
        Assertions.Check(row.Open(temp, null).Names == $"{First}, {Second}, {Third}", $"{row.File}: and the first one's next save keeps the other's");
    });

    private static void Unreadable(Row row) => InFolder(temp =>
    {
        var warnings = new List<string>();
        var file = Path.Combine(temp, row.File);
        File.WriteAllText(file, "not json");
        var store = row.Open(temp, warnings.Add);
        Assertions.Check(store.Names == "" && store.Problem() is { } said && said.StartsWith(row.Unread, StringComparison.Ordinal) &&
                         said.EndsWith($"); {row.Copied} {row.File}.bak.", StringComparison.Ordinal) && warnings.SequenceEqual([said]) && File.ReadAllText(file + ".bak") == "not json",
            $"{row.File}: an unreadable file loads empty, is backed up and said once ({store.Problem()})");
        store.Save(First);
        Assertions.Check(store.Problem() == null && row.Open(temp, null).Names == First && File.ReadAllText(file + ".bak") == "not json",
            $"{row.File}: the next save writes the file, the backup left as it was");

        const string noList = """{ "Version": 1, "Kept": [ "by a later version" ] }""";
        File.WriteAllText(file, noList);
        store = row.Open(temp, null);
        store.Save(Second);
        Assertions.Check(row.Open(temp, null).Names == Second && File.ReadAllText(file + ".1.bak") == noList,
            $"{row.File}: JSON without the list it should have is backed up too before a save writes over it");
    });

    private static void BrokenMeanwhile(Row row) => InFolder(temp =>
    {
        var file = Path.Combine(temp, row.File);
        var store = row.Open(temp, null);
        store.Save(First);
        File.WriteAllText(file, "{ not json");
        store.Save(Second);
        Assertions.Check(row.Open(temp, null).Names == $"{First}, {Second}" && File.ReadAllText(file + ".bak") == "{ not json" &&
                         store.Problem()?.StartsWith(row.Unread, StringComparison.Ordinal) == true,
            $"{row.File}: a file broken meanwhile loses none of this client's, and is backed up ({store.Problem()})");
    });

    private static void InUse(Row row) => InFolder(temp =>
    {
        var file = Path.Combine(temp, row.File);
        var store = row.Open(temp, null);
        var other = row.Open(temp, null);
        other.Save(First);
        using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            store.Save(Second);
        Assertions.Check(store.Problem() == row.InUse && row.Open(temp, null).Names == First && !File.Exists(file + ".bak"),
            $"{row.File}: a changed file in use isn't written over, and that is said ({store.Problem()})");
        store.Save(Second);
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            store.Save(Third);
        Assertions.Check(store.Problem()?.StartsWith(row.NotSaved, StringComparison.Ordinal) == true && row.Open(temp, null).Names == $"{First}, {Second}",
            $"{row.File}: a file that can't be replaced is said ({store.Problem()})");
        store.Save(Third);
        Assertions.Check(store.Problem() == null && row.Open(temp, null).Names == $"{First}, {Second}, {Third}", $"{row.File}: tried again, it is saved");
    });
}
