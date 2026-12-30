using System.Numerics;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

internal static class MinionPropScenarios
{
    internal static readonly MinionChoice Room = new(new MinionSource("Apartment", "Artist", "1.0", new string('A', 64), 100), [0, 1]);
    private static readonly ActorTransform Start = new(new Vector3(3, 0, 1), ScenePlacement.Turn(1), Vector3.One);

    public static void Run()
    {
        Scenarios.Run(IndependentCopies);
        Scenarios.Run(LocalLoss);
        Scenarios.Run(CancelledLoad);
        Scenarios.Run(PortableRecord);
        Scenarios.Run(Categories);
        Scenarios.Run(BatchCategories);
        Scenarios.Run(SavedLibrary);
    }

    private sealed class Game : IMinionGame, ISpawnTemporaryCollections
    {
        public readonly Dictionary<SpawnedActor, ActorTransform> Live = [];
        public readonly Dictionary<Guid, int> Assigned = [];
        public readonly List<MinionChoice> Loads = [];
        public TaskCompletionSource<MinionLoad>? Waiting;
        public CancellationToken LastToken;
        public bool RefuseAssignment, Missing;
        public int Drawn;
        private ushort next = 250;

        public ISpawnTemporaryCollections Collections => this;
        public bool Available => true;
        public static MinionLoad Files => new(456, new Dictionary<string, string> { ["model"] = "local" });

        public Task<MinionLoad> Load(MinionChoice choice, CancellationToken stop)
        {
            Loads.Add(choice);
            LastToken = stop;
            return Waiting?.Task ?? Task.FromResult(Missing ? Files with { Problem = "missing" } : Files);
        }

        public (SpawnedActor? Actor, string? Problem) Spawn(int modelId, ActorTransform transform)
        {
            Assertions.Check(modelId == 456, "only the resolved local model is drawn");
            next++;
            var actor = new SpawnedActor(next, next, next);
            Live.Add(actor, transform);
            return (actor, null);
        }

        public bool Exists(SpawnedActor actor) => Live.ContainsKey(actor);
        public bool Ready(SpawnedActor actor, Guid collection) => Assigned[collection] == actor.ObjectIndex;
        public void Draw(SpawnedActor actor) => Drawn++;
        public bool Place(SpawnedActor actor, ActorTransform transform)
        {
            Live[actor] = transform;
            return true;
        }
        public void Delete(SpawnedActor actor) => Live.Remove(actor);

        public (AssignOutcome Outcome, Guid? Collection) CreateTemporary(string name)
        {
            var id = Guid.NewGuid();
            Assigned.Add(id, 0);
            return (new AssignOutcome(AssignStatus.Applied), id);
        }

        public AssignOutcome AddTemporaryMod(Guid collection, string tag, IReadOnlyDictionary<string, string> paths, string manipulations, int priority) =>
            new(Assigned.ContainsKey(collection) && paths["model"] == "local" ? AssignStatus.Applied : AssignStatus.Failed);

        public bool Assign(SpawnedActor actor, Guid collection)
        {
            Assigned[collection] = actor.ObjectIndex;
            return !RefuseAssignment;
        }

        public AssignOutcome AssignTemporary(Guid collection, int objectIndex) => throw new InvalidOperationException("forced assignment");

        public AssignOutcome DeleteTemporary(Guid collection)
        {
            var index = Assigned[collection];
            Assertions.Check(!Live.Keys.Any(actor => actor.ObjectIndex == index), "the actor goes before its collection");
            Assigned.Remove(collection);
            return new AssignOutcome(AssignStatus.Applied);
        }
    }

    private static void IndependentCopies()
    {
        var game = new Game();
        var weapons = new PropScenarios.FakeGame();
        var props = new PropSpawns(weapons, minions: game);
        var first = props.PlaceMinion(Room, "Room", Start).Prop!;
        var second = props.PlaceMinion(Room, "Room", Start).Prop!;
        var third = props.Duplicate(first.Id).Prop!;
        Assertions.Check(props.Views.Select(prop => prop.Label).Distinct().Count() == 3 && third.Transform == first.Transform &&
            game.Live.Count == 0, "placing twice and cloning make separate copies, draw deferred");
        var moved = Start with { Position = Vector3.One, Scale = new Vector3(2) };
        props.SetTransform(second.Id, moved);
        for (var i = 0; i <= ActorSpawns.CollectionFrames; i++)
            props.Step();
        Assertions.Check(game.Drawn == 0 && game.Live.Count == 3 && game.Assigned.Values.Distinct().Count() == 3,
            "three instances of the same minion have different actors and collections before the first draw");
        props.Step();
        props.Step();
        var kept = game.Live.Single(pair => pair.Value == moved).Key;
        var changed = Room with { Options = [1, 2] };
        props.SetOptions(first.Id, changed);
        props.SetHidden(third.Id, true);
        Assertions.Check(game.Live.Single().Key == kept && game.Assigned.Values.Single() == kept.ObjectIndex &&
            props.Find(second.Id)?.Minion == Room && props.Find(third.Id)?.Minion == Room, "changing one and hiding another preserve the untouched instance");
        props.Step();
        props.SetOptions(first.Id, changed with { Options = [1, 2] });
        props.Step();
        Assertions.Check(game.Loads.Count == 4 && game.Loads[^1] == changed && game.Live.Count == 2, "equal incoming choices don't restart a load");
        props.Delete(first.Id);
        props.SetHidden(third.Id, false);
        props.Step();
        Assertions.Check(game.Live.Count == 2 && game.Live[kept] == moved, "show restores a copy without moving its sibling");
        weapons.InGPose = false;
        props.Step();
        Assertions.Check(game.Live.Count == 0 && game.Assigned.Count == 0 && props.Count == 0 && weapons.Calls.Count == 0,
            "GPose exit cleans all minion actors and collections without weapon calls");
    }

    private static void LocalLoss()
    {
        var game = new Game { Missing = true };
        var props = new PropSpawns(new PropScenarios.FakeGame(), minions: game);
        var id = props.Add(default, minion: Room).Prop!.Id;
        props.Step();
        props.Step();
        Assertions.Check(props.Find(id)?.Problem == "missing" && game.Loads.Count == 1 && game.Live.Count == 0, "missing local data stays as one prop with a retry");
        game.Missing = false;
        game.RefuseAssignment = true;
        props.Retry(id);
        props.Step();
        Assertions.Check(props.Find(id)?.Problem != null && game.Live.Count + game.Assigned.Count == 0, "assignment failure releases both resources");
        game.RefuseAssignment = false;
        props.Retry(id);
        props.Step();
        game.Live.Clear();
        props.Step();
        Assertions.Check(game.Assigned.Count == 0 && props.Find(id)?.Minion == Room, "game loss clears the collection without deleting the shared prop");
    }

    private static void CancelledLoad()
    {
        var game = new Game { Waiting = new() };
        var props = new PropSpawns(new PropScenarios.FakeGame(), minions: game);
        var id = props.Add(default, minion: Room).Prop!.Id;
        props.Step();
        props.Delete(id);
        game.Waiting.SetResult(Game.Files);
        props.Step();
        Assertions.Check(game.LastToken.IsCancellationRequested && game.Live.Count == 0, "a late read can't resurrect a deleted prop");
    }

    private static void Categories()
    {
        var source = Room.Source;
        var environments = new HashSet<string> { source.CategoryKey() };
        var copy = System.Text.Json.JsonSerializer.Deserialize<HashSet<string>>(System.Text.Json.JsonSerializer.Serialize(environments))!;
        Assertions.Check(copy.Contains((source with { Version = "2", Schema = new string('B', 64) }).CategoryKey()),
            "a locally filed environment stays filed through a mod update");
        Assertions.Check(!copy.Contains((source with { Companion = 101 }).CategoryKey()) &&
            !copy.Contains((source with { Author = "Other" }).CategoryKey()) && !copy.Contains((source with { Name = "Tablet" }).CategoryKey()),
            "accessories in the same mod and other mods can stay under Props");
        Assertions.Check(copy.Remove(source.CategoryKey()) && copy.Count == 0, "returning the room to Props clears its local category override");
    }

    private static void BatchCategories()
    {
        var room = new MinionEntry(Room, "Plush Cushion");
        var tablet = new MinionEntry(Room with { Source = Room.Source with { Companion = 101 } }, "Wind-up Cursor");
        var sky = new MinionEntry(Room with { Source = Room.Source with { Author = "Sky artist", Name = "Clouds" } }, "Campfire");
        var entries = new[] { room, tablet, sky };
        var roomKey = room.Choice.Source.CategoryKey();
        var tabletKey = tablet.Choice.Source.CategoryKey();
        var skyKey = sky.Choice.Source.CategoryKey();
        var saved = new HashSet<string> { tabletKey };
        var saves = 0;
        var batch = new MinionCategoryBatch();
        batch.SelectMatches(entries.Where(entry => entry.Matches("apartment")), saved);
        Assertions.Check(batch.Count == 2 && batch.TryGet(roomKey, out var a) && !a && batch.TryGet(tabletKey, out var b) && b,
            "select matches starts each piece in its own saved category and skips unrelated mods");
        batch.SetAll(true);
        batch.Set(tabletKey, false);
        batch.SelectMatches(entries.Where(entry => entry.Matches("CURSOR")), saved);
        batch.SelectMatches(entries.Where(entry => entry.Matches("sky artist")), saved);
        Assertions.Check(batch.Count == 3 && batch.TryGet(roomKey, out var r) && r && batch.TryGet(tabletKey, out var t) && !t &&
            batch.TryGet(skyKey, out var s) && !s && saved.SetEquals([tabletKey]),
            "changing search and reselecting matches preserves pending per-row choices without saving");
        batch.SetAll(true);
        batch.Set(tabletKey, false);
        batch.Remove(skyKey);
        batch.Apply(saved, () => saves++);
        Assertions.Check(saves == 1 && batch.Count == 0 && saved.SetEquals([roomKey]),
            "one save applies mixed categories and leaves unchecked entries alone");
        batch.Set(skyKey, true);
        batch.Clear();
        batch.Apply(saved, () => saves++);
        Assertions.Check(saves == 1 && saved.SetEquals([roomKey]), "cancelling the batch leaves the library untouched");
    }

    private static void SavedLibrary()
    {
        var folder = Directory.CreateTempSubdirectory("MinionIndex-");
        var messages = new List<string>();
        var entry = new MinionEntry(Room, "Plush Cushion");
        static bool Ready(MinionIndex index) => SpinWait.SpinUntil(() => index.Saved != null, 3000);
        try
        {
            using (var index = new MinionIndex(folder.FullName, messages.Add))
            {
                Assertions.Check(Ready(index) && index.Saved!.Count == 0 && !folder.EnumerateFiles().Any(),
                    "first category open has no mod discovery and writes nothing");
                index.Publish([entry], CancellationToken.None);
                Assertions.Check(index.Saved!.Single() == entry, "a completed All search updates both pickers");
                try { index.Publish([], new CancellationToken(true)); }
                catch (OperationCanceledException) { }
                Assertions.Check(index.Saved!.Single() == entry, "an interrupted scan preserves the previous list");
            }
            var file = folder.EnumerateFiles().Single().FullName;
            using (var restarted = new MinionIndex(folder.FullName, messages.Add))
            {
                Assertions.Check(Ready(restarted) && restarted.Saved!.Single() == entry && messages.Count == 0,
                    "after restart the saved label, source and options are available without Penumbra");
                var json = File.ReadAllText(file);
                Assertions.Check(!json.Contains("Path") && !json.Contains("Label") && !json.Contains("Category"),
                    "the list stores no file paths, derived labels or category overrides");
            }
            File.WriteAllText(file, "{");
            using var broken = new MinionIndex(folder.FullName, messages.Add);
            Assertions.Check(Ready(broken) && broken.Saved!.Count == 0 && messages.Count == 1,
                "a broken saved list stays empty until an explicit All search");
            broken.Publish([entry], CancellationToken.None);
            Assertions.Check(broken.Saved!.Single() == entry, "a fresh All search repairs the list");
        }
        finally { folder.Delete(true); }
    }

    private static void PortableRecord()
    {
        var record = new PropRecord("Room", default, 0, 0, Start, true, Minion: Room);
        var json = PropRecords.Write(record).ToJsonString();
        Assertions.Check(PropRecords.Read(JsonNode.Parse(json), out _) == record && !json.Contains("Path") && !json.Contains("ModelId") && !json.Contains("Category"),
            "scene and relay records round-trip without paths, local categories or a character model id");
        var mixed = record with { Model = new PropModel(9001, 1, 1) };
        Assertions.Check(PropRecords.Read(JsonNode.Parse(PropRecords.Write(mixed).ToJsonString()), out _) == null &&
            PropRecords.Problem(record with { Stain0 = 1 }) != null, "custom props never fall through to a weapon");
        foreach (var bad in new[] { Room with { Source = null! }, Room with { Source = Room.Source with { Schema = "bad" } },
                     Room with { Source = Room.Source with { Companion = 0 } }, Room with { Options = new uint[MinionChoice.MaxGroups + 1] } })
            Assertions.Check(PropRecords.Read(JsonNode.Parse(PropRecords.Write(record with { Minion = bad }).ToJsonString()), out _) == null,
                "malformed minion record refused");
    }
}
