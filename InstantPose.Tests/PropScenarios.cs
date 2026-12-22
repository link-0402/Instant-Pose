using System.Numerics;
using InstantPose.Game;
using InstantPose.Posing;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The props Instant Pose places (<see cref="PropSpawns"/>) on a fake game: a prop placed at your character, the refusals, a failed create that
/// leaves nothing, the cap, a duplicate's model, stains and transform, a restain built again on the next step with its hidden state kept, every
/// prop destroyed when GPose ends, by the step outside GPose and on unload (only forgotten while the game shuts down), a prop gone by itself
/// forgotten with no call, nothing touched after a destroy; and the catalog's rules (<see cref="PropCatalog"/>): model ids decoded from an
/// item's packed id, Anamnesis's prop list read (inline and the embedded file), the merge, the search, the favourites and recents.
/// </summary>
internal static class PropScenarios
{
    public static void Run()
    {
        Scenarios.Run(AddAtYou);
        Scenarios.Run(Refusals);
        Scenarios.Run(FailedCreateLeavesNothing);
        Scenarios.Run(Cap);
        Scenarios.Run(DuplicateCopies);
        Scenarios.Run(RestainReloads);
        Scenarios.Run(ReloadFailureDestroys);
        Scenarios.Run(HideAndMove);
        Scenarios.Run(GPoseEndDestroysAll);
        Scenarios.Run(StepOutsideGPoseSweeps);
        Scenarios.Run(UnloadDestroysAll);
        Scenarios.Run(ShuttingDownForgets);
        Scenarios.Run(GoneByItself);
        Scenarios.Run(DestroyThrows);
        Scenarios.Run(ModelIds);
        Scenarios.Run(PropList);
        Scenarios.Run(EmbeddedPropList);
        Scenarios.Run(MergeAndSearch);
        Scenarios.Run(QuickLists);
    }

    private static readonly PropModel Meol = new(9001, 269, 1);
    private static readonly PropModel Apple = new(9001, 249, 1);
    private static readonly Vector3 You = new(1, 2, 3);
    private static readonly Vector3 Camera = new(10, 20, 30);

    /// <summary>A game holding the props it made by address; every call but Alive on one it destroyed, or that went by itself, is a violation.</summary>
    internal sealed class FakeGame : IPropGame
    {
        public sealed class State(PropModel model, byte stain0, byte stain1, ActorTransform transform)
        {
            public PropModel Model = model;
            public byte Stain0 = stain0, Stain1 = stain1;
            public ActorTransform Transform = transform;
            public bool Hidden;
            public int Reloads;
        }

        public readonly Dictionary<nint, State> Live = [];
        public readonly HashSet<nint> Gone = [];
        public readonly List<nint> Destroys = [];
        public readonly List<string> Calls = [];
        public readonly List<string> Violations = [];
        public bool InGPose { get; set; } = true;
        public bool Unloading { get; set; }
        public Vector3? YourSpot { get; set; } = You;
        public Vector3? CameraSpot { get; set; } = Camera;
        public bool FailCreate, ThrowCreate, ThrowReload, ThrowDestroy;
        private nint next = 0x1000;

        public (nint Address, string? Problem) Create(PropModel model, byte stain0, byte stain1, ActorTransform transform)
        {
            Calls.Add("create");
            if (ThrowCreate)
                throw new InvalidOperationException("no world");
            if (FailCreate)
                return (0, "The game couldn't make the model.");
            next += 0x100;
            Live[next] = new State(model, stain0, stain1, transform);
            return (next, null);
        }

        public bool Alive(nint address) => Live.ContainsKey(address);

        public bool SetTransform(nint address, ActorTransform transform)
        {
            if (!Touch(address, "move"))
                return false;
            Live[address].Transform = transform;
            return true;
        }

        public bool Reload(nint address, PropModel model, byte stain0, byte stain1, ActorTransform transform, bool hidden)
        {
            if (!Touch(address, "reload"))
                return false;
            if (ThrowReload)
                throw new InvalidOperationException("the game couldn't build the model again");
            var state = Live[address];
            (state.Model, state.Stain0, state.Stain1, state.Transform, state.Hidden) = (model, stain0, stain1, transform, hidden);
            state.Reloads++;
            return true;
        }

        public bool SetHidden(nint address, bool hidden)
        {
            if (!Touch(address, "hide"))
                return false;
            Live[address].Hidden = hidden;
            return true;
        }

        public void Destroy(nint address)
        {
            if (!Touch(address, "destroy"))
                return;
            if (ThrowDestroy)
                throw new InvalidOperationException("destroy failed");
            Live.Remove(address);
            Gone.Add(address);
            Destroys.Add(address);
        }

        public PropRead? Read(nint address) =>
            Live.TryGetValue(address, out var state) ? new PropRead(state.Model, state.Stain0, state.Stain1, state.Hidden ? 1f : 0f, state.Transform) : null;

        /// <summary>The game frees the prop by itself.</summary>
        public void Vanish(nint address)
        {
            Live.Remove(address);
            Gone.Add(address);
        }

        private bool Touch(nint address, string what)
        {
            Calls.Add(what);
            if (Gone.Contains(address))
                Violations.Add($"{what} on 0x{address:X} after it went");
            return Live.ContainsKey(address);
        }
    }

    private static (FakeGame Game, PropSpawns Props, List<string> Warnings) Fixture()
    {
        var game = new FakeGame();
        var warnings = new List<string>();
        return (game, new PropSpawns(game, warnings.Add), warnings);
    }

    private static PropView Placed(PropSpawns props, PropModel model, byte stain0 = 0, byte stain1 = 0) =>
        props.Add(model, stain0, stain1).Prop ?? throw new InvalidOperationException("the add was refused");

    static void AddAtYou()
    {
        var (game, props, _) = Fixture();
        var (prop, problem) = props.Add(Meol, 3, 7, "Gigantic Meol");
        Assertions.Check(problem == null && prop is { Label: "Gigantic Meol", Stain0: 3, Stain1: 7, Hidden: false, Reloading: false }, "add: placed with its label and stains");
        Assertions.Check(prop!.Transform == new ActorTransform(You, Quaternion.Identity, Vector3.One), "add: at your character's drawn spot, no turn, scale 1");
        Assertions.Check(game.Live[prop.Address] is { Model: var model, Stain0: 3, Stain1: 7 } && model == Meol, "add: the game made the model with its stains");
        Assertions.Check(props.Read(prop.Id) is { Visible: true } read && read.Transform.Position == You, "add: read back shown, at your spot");
        Assertions.Check(Placed(props, Apple).Label == "Model 9001, 249, 1", "add: without a label, the model's ids");
        Assertions.Check(props.Views.Select(view => view.Id).SequenceEqual([1, 2]) && props.Count == 2, "add: ids in order");
    }

    static void Refusals()
    {
        var (game, props, _) = Fixture();
        var prop = Placed(props, Meol);
        game.Calls.Clear();
        game.InGPose = false;
        Assertions.Check(props.Add(Apple).Problem == PropSpawns.NotInGPose && props.Duplicate(prop.Id).Problem == PropSpawns.NotInGPose &&
                         props.Restain(prop.Id, 1, 1) == PropSpawns.NotInGPose && props.SetHidden(prop.Id, true) == PropSpawns.NotInGPose &&
                         props.SetTransform(prop.Id, prop.Transform) == PropSpawns.NotInGPose && props.MoveToYou(prop.Id) == PropSpawns.NotInGPose,
            "refusals: outside GPose every change is refused");
        Assertions.Check(game.Calls.Count == 0 && game.Live[prop.Address].Stain0 == 0, "refusals: and no game call is made");
        game.InGPose = true;
        Assertions.Check(props.Add(new PropModel(0, 1, 1)).Problem == PropSpawns.NoModel, "refusals: model set 0");
        game.YourSpot = null;
        Assertions.Check(props.Add(Apple).Problem is { } nowhere && nowhere.Contains("isn't loaded") && props.MoveToYou(prop.Id) is { } away && away.Contains("isn't loaded"),
            "refusals: no GPose character to place at");
        game.CameraSpot = null;
        Assertions.Check(props.MoveToCamera(prop.Id) == "Couldn't read the camera.", "refusals: no camera");
        Assertions.Check(props.SetTransform(prop.Id, prop.Transform with { Scale = Vector3.Zero }) is { } flat && flat.Contains("Invalid transform") &&
                         props.SetTransform(prop.Id, prop.Transform with { Position = new Vector3(float.NaN) }) != null,
            "refusals: a flat scale or a value that isn't a number");
        Assertions.Check(props.Delete(99) == "Prop 99 doesn't exist." && props.Duplicate(99).Problem == "Prop 99 doesn't exist." && props.Restain(99, 1, 1) != null,
            "refusals: an unknown id");
        Assertions.Check(game.Calls.Count == 0 && props.Count == 1, "refusals: nothing was made or touched");
    }

    static void FailedCreateLeavesNothing()
    {
        var (game, props, _) = Fixture();
        game.FailCreate = true;
        Assertions.Check(props.Add(Meol) is { Prop: null, Problem: "The game couldn't make the model." } && props.Count == 0, "create: a refused create keeps nothing");
        game.FailCreate = false;
        game.ThrowCreate = true;
        Assertions.Check(props.Add(Meol) is { Prop: null, Problem: { } why } && why.Contains("no world") && props.Count == 0, "create: a create that throws keeps nothing");
        game.ThrowCreate = false;
        Assertions.Check(Placed(props, Meol).Id == 1, "create: the ids start at the first prop made");
        Assertions.Check(game.Destroys.Count == 0, "create: nothing to destroy");
    }

    static void Cap()
    {
        var (game, props, _) = Fixture();
        for (var i = 0; i < PropSpawns.MaxProps; i++)
            Placed(props, Apple);
        game.Calls.Clear();
        Assertions.Check(props.Add(Apple).Problem == PropSpawns.Full && props.Duplicate(1).Problem == PropSpawns.Full, "cap: past the most props, add and duplicate are refused");
        Assertions.Check(!game.Calls.Contains("create") && props.Count == PropSpawns.MaxProps, "cap: with no create");
        props.Delete(1);
        Assertions.Check(props.Add(Apple).Prop is { Id: PropSpawns.MaxProps + 1 }, "cap: a delete makes room; ids aren't used again");
    }

    static void DuplicateCopies()
    {
        var (game, props, _) = Fixture();
        var source = props.Add(Meol, 5, 9, "Meol").Prop!;
        var moved = new ActorTransform(new Vector3(4, 5, 6), Quaternion.Normalize(new Quaternion(0, .3f, 0, 1)), new Vector3(2, 2, 2));
        props.SetTransform(source.Id, moved);
        props.SetHidden(source.Id, true);
        var (copy, problem) = props.Duplicate(source.Id);
        Assertions.Check(problem == null && copy is { Label: "Meol", Stain0: 5, Stain1: 9, Hidden: false } && copy.Model == Meol, "duplicate: the same model, stains and label, shown");
        Assertions.Check(copy!.Id != source.Id && copy.Address != source.Address, "duplicate: a prop of its own");
        Assertions.Check(Near(copy.Transform, moved) && game.Live[copy.Address] is { Hidden: false } made && Near(made.Transform, moved) && made.Model == Meol &&
                         made.Stain0 == 5 && made.Stain1 == 9, "duplicate: made by the game at its source's transform, with its stains");
        props.Restain(source.Id, 1, 2);
        Assertions.Check(props.Duplicate(source.Id).Prop is { Stain0: 1, Stain1: 2 }, "duplicate: a restain still waiting for its build is copied as set");
    }

    static void RestainReloads()
    {
        var (game, props, _) = Fixture();
        var prop = props.Add(Meol, 1, 1).Prop!;
        props.SetHidden(prop.Id, true);
        Assertions.Check(props.Restain(prop.Id, 7, 8) == null && props.Find(prop.Id) is { Reloading: true, Stain0: 7, Stain1: 8 }, "restain: kept, waiting for the next step");
        Assertions.Check(game.Live[prop.Address] is { Reloads: 0, Stain0: 1 }, "restain: nothing built yet");
        props.Step();
        Assertions.Check(game.Live[prop.Address] is { Reloads: 1, Stain0: 7, Stain1: 8, Hidden: true } built && built.Model == Meol && Near(built.Transform, prop.Transform),
            "restain: the step builds it again with the stains, its transform and its hidden state");
        Assertions.Check(props.Find(prop.Id) is { Reloading: false }, "restain: done");
        props.Step();
        Assertions.Check(game.Live[prop.Address].Reloads == 1, "restain: built once only");
        Assertions.Check(props.Restain(prop.Id, 7, 8) == null && props.Find(prop.Id) is { Reloading: false }, "restain: the same stains change nothing");
    }

    static void ReloadFailureDestroys()
    {
        var (game, props, warnings) = Fixture();
        var prop = Placed(props, Meol);
        var other = Placed(props, Apple);
        props.Restain(prop.Id, 3, 3);
        game.ThrowReload = true;
        props.Step();
        Assertions.Check(props.Find(prop.Id) == null && props.Find(other.Id) != null, "build: a failed build drops that prop only");
        Assertions.Check(game.Destroys.SequenceEqual([prop.Address]) && warnings.Any(warning => warning.Contains("couldn't build")), "build: it is destroyed, with a warning");
        Assertions.Check(game.Violations.Count == 0, "build: nothing touched after");
    }

    static void HideAndMove()
    {
        var (game, props, _) = Fixture();
        var prop = Placed(props, Meol);
        var turned = Quaternion.Normalize(new Quaternion(.2f, 0, 0, 1));
        props.SetTransform(prop.Id, prop.Transform with { Rotation = turned, Scale = new Vector3(3, 1, 1) });
        Assertions.Check(props.SetHidden(prop.Id, true) == null && props.Find(prop.Id)!.Hidden && props.Read(prop.Id) is { Visible: false }, "hide: hidden in the game");
        Assertions.Check(props.SetHidden(prop.Id, false) == null && props.Read(prop.Id) is { Visible: true }, "hide: shown again");
        props.SetTransform(prop.Id, prop.Transform with { Position = new Vector3(5, 7, 9), Rotation = turned, Scale = new Vector3(3, 1, 1) });
        Assertions.Check(props.MoveToCamera(prop.Id) == null && props.Find(prop.Id)!.Transform is var atCamera && atCamera.Position == new Vector3(Camera.X, 7, Camera.Z) &&
                         atCamera.Scale == new Vector3(3, 1, 1) && Quaternion.Dot(atCamera.Rotation, turned) > .9999f,
            "move to camera: under the camera at its own height, turn and scale kept");
        Assertions.Check(props.MoveToYou(prop.Id) == null && game.Live[prop.Address].Transform.Position == You && game.Live[prop.Address].Transform.Scale == new Vector3(3, 1, 1),
            "move to you: at your spot in the game, scale kept");
    }

    static void GPoseEndDestroysAll()
    {
        var (game, props, _) = Fixture();
        var first = Placed(props, Meol);
        var second = Placed(props, Apple);
        game.InGPose = false;
        Assertions.Check(props.DeleteAll() == 2 && props.Count == 0, "GPose end: every prop goes");
        Assertions.Check(game.Destroys.SequenceEqual([second.Address, first.Address]) && game.Live.Count == 0, "GPose end: destroyed newest first");
        game.Calls.Clear();
        props.Step();
        Assertions.Check(props.SetHidden(first.Id, true) == PropSpawns.NotInGPose && props.Delete(first.Id) == $"Prop {first.Id} doesn't exist.",
            "after: the old ids are gone");
        game.InGPose = true;
        Assertions.Check(props.SetHidden(first.Id, true) == $"Prop {first.Id} doesn't exist.", "after: in GPose again, still gone");
        Assertions.Check(game.Calls.Count == 0 && game.Violations.Count == 0, "after: nothing touched after the destroy");
    }

    static void StepOutsideGPoseSweeps()
    {
        var (game, props, _) = Fixture();
        Placed(props, Meol);
        Placed(props, Apple);
        props.Step();
        Assertions.Check(props.Count == 2 && game.Destroys.Count == 0, "sweep: in GPose the step keeps them");
        game.InGPose = false;
        props.Step();
        Assertions.Check(props.Count == 0 && game.Destroys.Count == 2 && game.Live.Count == 0, "sweep: the first step outside GPose destroys them");
    }

    static void UnloadDestroysAll()
    {
        var (game, props, warnings) = Fixture();
        Placed(props, Meol);
        Placed(props, Apple);
        Assertions.Check(props.DeleteAll() == 2 && game.Live.Count == 0 && game.Destroys.Count == 2 && warnings.Count == 0, "unload: a plugin unload in GPose destroys them");
    }

    static void ShuttingDownForgets()
    {
        var (game, props, warnings) = Fixture();
        Placed(props, Meol);
        Placed(props, Apple);
        game.Unloading = true;
        game.Calls.Clear();
        Assertions.Check(props.DeleteAll() == 2 && props.Count == 0, "shutdown: every prop is let go");
        Assertions.Check(game.Calls.Count == 0 && game.Live.Count == 2, "shutdown: with no game call, the game's scene going with them");
        Assertions.Check(warnings.Any(warning => warning.Contains("shutting down")), "shutdown: with a warning");
    }

    static void GoneByItself()
    {
        var (game, props, warnings) = Fixture();
        var lost = Placed(props, Meol);
        var kept = Placed(props, Apple);
        game.Vanish(lost.Address);
        props.Step();
        Assertions.Check(props.Find(lost.Id) == null && props.Find(kept.Id) != null, "gone: the step forgets it");
        Assertions.Check(game.Destroys.Count == 0 && warnings.Any(warning => warning.Contains("went by itself")), "gone: with no destroy, and a warning");
        var touched = Placed(props, Meol);
        game.Vanish(touched.Address);
        Assertions.Check(props.SetHidden(touched.Id, true) is { } why && why.Contains("is gone") && props.Find(touched.Id) == null, "gone: a change finds it gone and forgets it");
        props.DeleteAll();
        Assertions.Check(game.Violations.Count == 0 && game.Destroys.SequenceEqual([kept.Address]), "gone: nothing touched after it went; only the other one destroyed");
    }

    static void DestroyThrows()
    {
        var (game, props, warnings) = Fixture();
        Placed(props, Meol);
        Placed(props, Apple);
        game.ThrowDestroy = true;
        Assertions.Check(props.DeleteAll() == 2 && props.Count == 0, "destroy: a throw doesn't stop the rest");
        Assertions.Check(warnings.Count(warning => warning.Contains("destroy failed")) == 2, "destroy: each failure reported");
    }

    static void ModelIds()
    {
        // An item's ModelMain for a weapon: set 201, secondary 1, variant 1, a stain in the top bits.
        const ulong modelMain = 201UL | 1UL << 16 | 1UL << 32 | 0x0500UL << 48;
        Assertions.Check(PropCatalog.FromItem(modelMain) == new PropModel(201, 1, 1), "ids: set, secondary and variant from the packed id, the stains left out");
        Assertions.Check(PropCatalog.FromItem(0) == null && PropCatalog.FromItem(5UL << 16) == null, "ids: model set 0 is no model");
        Assertions.Check(PropModel.FromValue(Meol.Value) == Meol && Meol.Value == (9001UL | 269UL << 16 | 1UL << 32), "ids: packed as the game packs them");
        Assertions.Check(new PropModel(ushort.MaxValue, ushort.MaxValue, ushort.MaxValue).Value == 0xFFFF_FFFF_FFFFUL, "ids: each 16 bits");
        Assertions.Check(PropCatalog.ParseIds("9001, 269, 1") == Meol && PropCatalog.ParseIds("9001-269-1") == Meol && PropCatalog.ParseIds(" 9001 269 1 ") == Meol,
            "ids: typed with commas, dashes or spaces");
        Assertions.Check(PropCatalog.ParseIds("9214, 1") == null && PropCatalog.ParseIds("9001, x, 1") == null && PropCatalog.ParseIds("70000, 1, 1") == null,
            "ids: two parts, a word or a number past 65535 aren't a model");
        Assertions.Check(Meol.ToString() == "9001, 269, 1", "ids: shown as the prop list writes them");
    }

    static void PropList()
    {
        const string json = """
            [
              { "Name": "Forum Member's Attire", "Id": "9214, 1", "Slot": "Equipment" },
              { "Name": "Gigantic Meol", "Id": "9001, 269, 1", "Slot": "Weapons" },
              { "Name": "Il Mheg Looking Grass", "Description": "Grass that reveals the pixies", "Id": "9001, 268, 1", "Slot": "Weapons" },
              { "Name": "", "Id": "9001, 1, 1" },
              { "Name": "Broken", "Id": "9001, x, 1" },
              { "Name": "No set", "Id": "0, 1, 1" },
              { "Id": "9001, 2, 1" },
              "not an entry"
            ]
            """;
        var read = PropCatalog.ParseProps(json);
        Assertions.Check(read.Select(entry => entry.Name).SequenceEqual(["Gigantic Meol", "Il Mheg Looking Grass"]), "prop list: only weapon ids with a name and a model set");
        Assertions.Check(read[0] is { Source: PropSource.Prop, ItemId: 0, Description: null } meol && meol.Model == Meol, "prop list: its model, from the list");
        Assertions.Check(read[1].Description == "Grass that reveals the pixies", "prop list: its description");
    }

    static void EmbeddedPropList()
    {
        using var stream = typeof(PropScenarios).Assembly.GetManifestResourceStream(PropCatalog.PropsResource);
        Assertions.Check(stream != null, "embedded: the prop list ships under its resource name");
        if (stream == null)
            return;
        var read = PropCatalog.ParseProps(new StreamReader(stream).ReadToEnd());
        Assertions.Check(read.Count == 1311, $"embedded: Brio's file has 1311 weapon rows of 1313 (read {read.Count})");
        Assertions.Check(read.Any(entry => entry.Name == "Gigantic Meol" && entry.Model == Meol), "embedded: Gigantic Meol is 9001, 269, 1");
        Assertions.Check(read.Any(entry => entry.Name == "Ornate Metal Sphere") && read.All(entry => entry.Name != "Forum Member's Attire" && entry.Name != "Regulator (On)"),
            "embedded: an off hand row is kept, the equipment rows left out");
        var merged = PropCatalog.Merge([], read);
        Assertions.Check(merged.Count < read.Count && merged.Count >= 884, $"embedded: its exact repeats dropped ({merged.Count})");
    }

    static void MergeAndSearch()
    {
        PropEntry[] items =
        [
            new(new PropModel(201, 1, 1), "Weathered Shortsword", PropSource.Item, 1601),
            new(new PropModel(201, 1, 1), "Weathered Shortsword", PropSource.Item, 1602),
            new(new PropModel(2001, 5, 1), "Round Shield", PropSource.Item, 2001),
        ];
        PropEntry[] props =
        [
            new(Meol, "Gigantic Meol", PropSource.Prop),
            new(Meol, "gigantic meol", PropSource.Prop),
            new(new PropModel(201, 1, 1), "A Sword", PropSource.Prop),
        ];
        var merged = PropCatalog.Merge(items, props);
        Assertions.Check(merged.Select(entry => entry.Name).SequenceEqual(["Weathered Shortsword", "Round Shield", "Gigantic Meol", "A Sword"]),
            "merge: items first, each name and model once (case ignored), one model under two names kept");
        Assertions.Check(PropCatalog.Search(merged, "  ").Count() == 4, "search: blank keeps every entry");
        Assertions.Check(PropCatalog.Search(merged, "SHIELD").Single().Model == new PropModel(2001, 5, 1), "search: the name, case ignored");
        Assertions.Check(PropCatalog.Search(merged, "9001").Single().Name == "Gigantic Meol" && PropCatalog.Search(merged, "9001, 26").Single().Name == "Gigantic Meol" &&
                         PropCatalog.Search(merged, "9001-269-1").Single().Name == "Gigantic Meol", "search: the ids the model starts with, however typed");
        Assertions.Check(PropCatalog.Search(merged, "201").Select(entry => entry.Name).SequenceEqual(["Weathered Shortsword", "A Sword"]) &&
                         !PropCatalog.Search(merged, "201").Any(entry => entry.Name == "Round Shield"), "search: ids match from the start only");
        Assertions.Check(!PropCatalog.Search(merged, "269").Any(), "search: not an id in the middle");
        PropStain[] stains = [new(0, "None", 0), new(1, "Snow White", 0xE4DFD0), new(36, "Jet Black", 0x1E1E1E)];
        Assertions.Check(PropCatalog.SearchStains(stains, "black").Single().Id == 36 && PropCatalog.SearchStains(stains, "1").Single().Id == 1 &&
                         PropCatalog.SearchStains(stains, "").Count() == 3, "stains: by name, or by the exact id");
    }

    static void QuickLists()
    {
        var recents = new List<ulong>();
        for (ushort i = 1; i <= PropCatalog.MaxRecents + 3; i++)
            PropCatalog.PushRecent(recents, new PropModel(9001, i, 1));
        Assertions.Check(recents.Count == PropCatalog.MaxRecents && PropModel.FromValue(recents[0]).Secondary == PropCatalog.MaxRecents + 3,
            "recents: newest first, at most the cap");
        PropCatalog.PushRecent(recents, new PropModel(9001, 10, 1));
        Assertions.Check(recents.Count == PropCatalog.MaxRecents && PropModel.FromValue(recents[0]).Secondary == 10 && recents.Count(value => value == new PropModel(9001, 10, 1).Value) == 1,
            "recents: placing one again moves it first, once");

        var favourites = new List<ulong>();
        Assertions.Check(PropCatalog.SetFavourite(favourites, Meol, true) == null && PropCatalog.SetFavourite(favourites, Meol, true) == null && favourites.Count == 1,
            "favourites: added once");
        for (ushort i = 1; favourites.Count < PropCatalog.MaxFavourites; i++)
            PropCatalog.SetFavourite(favourites, new PropModel(9002, i, 1), true);
        Assertions.Check(PropCatalog.SetFavourite(favourites, Apple, true) is { } full && full.Contains("up to") && !favourites.Contains(Apple.Value),
            "favourites: past the cap a new one is refused");
        Assertions.Check(PropCatalog.SetFavourite(favourites, Meol, false) == null && !favourites.Contains(Meol.Value) && PropCatalog.SetFavourite(favourites, Apple, true) == null,
            "favourites: removed, which makes room");
    }

    private static bool Near(ActorTransform a, ActorTransform b) =>
        Vector3.Distance(a.Position, b.Position) < 1e-5f && Vector3.Distance(a.Scale, b.Scale) < 1e-5f && MathF.Abs(Quaternion.Dot(a.Rotation, b.Rotation)) > .99999f;
}
