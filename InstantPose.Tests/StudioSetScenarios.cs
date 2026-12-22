using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// Studio sets (<see cref="StudioCatalogs"/>, <see cref="StudioMath"/>, <see cref="StudioSets"/>) over a fake game: the catalog parses; paths
/// that aren't our own new bg paths, files that leave the folder and layouts naming unknown pieces or variants are refused; a piece 2 m behind
/// the subject in Blender lands 2 m behind the character's facing at any yaw; the generator's own anchor numbers come out of the placement
/// (the yaw's sign); the lights aim along the emitter, named by their piece; a variant choice makes only the pieces it changes again at the
/// new path, and placing a layout resets the choices to its own; the files'
/// temporary mod goes on the Base collection before any piece is made, comes off after they are destroyed, follows a new Base collection and
/// comes back after a Penumbra restart; GPose's end and the game shutting down; refusals.
/// </summary>
internal static class StudioSetScenarios
{
    public static void Run()
    {
        Scenarios.Run(ParsesCatalog);
        Scenarios.Run(RefusesForeignPaths);
        Scenarios.Run(BehindLandsBehind);
        Scenarios.Run(GeneratorAnchorMatches);
        Scenarios.Run(LightsAim);
        Scenarios.Run(VariantSwap);
        Scenarios.Run(FilesFollowBase);
        Scenarios.Run(ExitsAndRefusals);
        Scenarios.Run(LightsFollowTheSet);
        Scenarios.Run(ChoicesFollowTheLayout);
        Scenarios.Run(RefusesOutOfRange);
        Scenarios.Run(PlacedAtOrigin);
    }

    private const string P = StudioPaths.Prefix;
    private static readonly Guid BaseA = new("11111111-1111-1111-1111-111111111111"), BaseB = new("22222222-2222-2222-2222-222222222222");

    /// <summary>A catalog with a sweep (white, black), a fresnel (unlit by default, lit, an emitter) and a stool; a Paper colour and a Lights group; two layouts.</summary>
    private static JsonObject Catalog() => new()
    {
        ["Version"] = 1,
        ["Files"] = new JsonObject
        {
            [P + "bgparts/ip_sweep.mdl"] = "bgparts/ip_sweep.mdl",
            [P + "bgparts/ip_sweep_black.mdl"] = "bgparts/ip_sweep_black.mdl",
            [P + "bgparts/ip_fresnel.mdl"] = "bgparts/ip_fresnel.mdl",
            [P + "bgparts/ip_fresnel_off.mdl"] = "bgparts/ip_fresnel_off.mdl",
            [P + "bgparts/ip_stool.mdl"] = "bgparts/ip_stool.mdl",
            [P + "material/ip_sweep.mtrl"] = "material/ip_sweep.mtrl",
            [P + "texture/ip_sweep_d.tex"] = "texture/ip_sweep_d.tex",
        },
        ["Pieces"] = new JsonArray(
            new JsonObject { ["Name"] = "ip_sweep", ["Default"] = "white", ["Variants"] = new JsonObject { ["white"] = P + "bgparts/ip_sweep.mdl", ["black"] = P + "bgparts/ip_sweep_black.mdl" } },
            new JsonObject
            {
                ["Name"] = "ip_fresnel", ["Default"] = "unlit",
                ["Variants"] = new JsonObject { ["lit"] = P + "bgparts/ip_fresnel.mdl", ["unlit"] = P + "bgparts/ip_fresnel_off.mdl" },
                // The generator's ip_fresnel emitter, Blender (0, -0.1473, 1.995) along (0, -0.9563, -0.29237), in game space.
                ["Anchor"] = new JsonObject { ["Position"] = new JsonArray(0, 1.995, 0.1473), ["Direction"] = new JsonArray(0, -0.29237, 0.9563), ["BeamDegrees"] = 35 },
            },
            new JsonObject { ["Name"] = "ip_stool", ["Variants"] = new JsonObject { ["default"] = P + "bgparts/ip_stool.mdl" } }),
        ["Groups"] = new JsonArray(
            new JsonObject { ["Name"] = "Paper colour", ["Pieces"] = new JsonArray("ip_sweep"), ["Options"] = new JsonArray("white", "black") },
            new JsonObject { ["Name"] = "Lights", ["Pieces"] = new JsonArray("ip_fresnel"), ["Options"] = new JsonArray("unlit", "lit") }),
        ["Layouts"] = new JsonArray(
            new JsonObject
            {
                ["Name"] = "Low-key", ["Description"] = "One warm key.",
                ["Items"] = new JsonArray(
                    new JsonObject { ["Piece"] = "ip_sweep", ["Position"] = new JsonArray(0, 0, -1.05), ["YawDegrees"] = 0, ["Scale"] = 1, ["Variant"] = "black" },
                    // The generator's Low-key fresnel: Blender (-2.05, -1.55, 0), yaw 127.1, 3400 K.
                    new JsonObject
                    {
                        ["Piece"] = "ip_fresnel", ["Position"] = new JsonArray(-2.05, 0, 1.55), ["YawDegrees"] = 127.1, ["Scale"] = 1, ["Variant"] = "lit",
                        ["Light"] = new JsonObject { ["Kelvin"] = 3400, ["Intensity"] = 1 },
                    },
                    new JsonObject { ["Piece"] = "ip_stool", ["Position"] = new JsonArray(0, 0, 0), ["YawDegrees"] = 0, ["Scale"] = 1 }),
            },
            new JsonObject
            {
                ["Name"] = "Plain", ["Items"] = new JsonArray(new JsonObject { ["Piece"] = "ip_sweep", ["Position"] = new JsonArray(0, 0, -2) }),
            }),
    };

    private static bool Near(Vector3 a, Vector3 b, float tolerance = 1e-3f) => Vector3.Distance(a, b) <= tolerance;

    /// <summary>Whether the parse refuses the file whole (<see cref="JsonException"/>).</summary>
    private static bool Throws(Action parse)
    {
        try { parse(); }
        catch (JsonException) { return true; }
        return false;
    }

    static void ParsesCatalog()
    {
        var catalog = StudioCatalogs.Parse(Catalog());
        Assertions.Check(catalog.Problems.Count == 0, $"parse: no problems ({string.Join(" | ", catalog.Problems)})");
        Assertions.Check(catalog.Files.Count == 7 && catalog.Pieces.Count == 3 && catalog.Groups.Count == 2 && catalog.Layouts.Count == 2, "parse: files, pieces, groups and layouts kept");
        var fresnel = catalog.Pieces["ip_fresnel"];
        Assertions.Check(fresnel.DefaultVariant == "unlit" && fresnel.Variants["unlit"] == P + "bgparts/ip_fresnel_off.mdl" && fresnel.Anchor is { BeamDegrees: 35 },
            "parse: a piece's variants, default and emitter");
        Assertions.Check(catalog.Pieces["ip_stool"].DefaultVariant == "default", "parse: a piece without a default takes its first variant");
        var low = catalog.Find("low-key");
        Assertions.Check(low is { Items.Count: 3 } && low.Items[1].Light is { Kelvin: 3400 } && low.Items[2].Variant == "default" && low.Description == "One warm key.",
            "parse: a layout found by name, case ignored, its items, light and default variant");
        Assertions.Check(catalog.Find("Plain")!.Items[0] is { YawDegrees: 0, Scale: 1, Variant: "white" }, "parse: an item's yaw, scale and variant default to 0, 1 and the piece's default");
        Assertions.Check(Throws(() => StudioCatalogs.Parse(new JsonObject { ["Version"] = 2 })), "parse: another version is refused");
        Assertions.Check(Throws(() => StudioCatalogs.Parse(JsonNode.Parse("[]"))), "parse: a file that isn't an object is refused");
        var empty = StudioCatalogs.Load(Path.Combine(Path.GetTempPath(), "InstantPose.Tests", Guid.NewGuid().ToString("N")));
        Assertions.Check(empty.Layouts.Count == 0 && empty.Problems.Count == 0, "load: no studio.json is an empty catalog, no problem");
        Assertions.Check(StudioMath.Label("mid_grey") == "Mid grey" && StudioMath.Label("lit") == "Lit", "label: an id as the UI shows it");
    }

    static void RefusesForeignPaths()
    {
        Assertions.Check(StudioPaths.IsOwn(P + "bgparts/ip_a.mdl", model: true) && StudioPaths.IsOwn(P + "texture/ip_a_d.tex"), "paths: our own model and texture");
        foreach (var path in new[]
                 {
                     "chara/monster/m8058/obj/body/b0001/model/m8058b0001.mdl", "bg/ffxiv/fst_f1/twn/common/bgparts/f1t0_a0_taru1.mdl",
                     P + "../sea_s1/bgparts/x.mdl", P + "bgparts/IP_Upper.mdl", P + "bgparts//x.mdl", P + "bgparts/x.sklb", P + "bgparts/x.mdl ",
                     "bg/ffxiv/zzz_instantpose/studiox/x.mdl", P + "bgparts\\x.mdl",
                 })
            Assertions.Check(!StudioPaths.IsOwn(path), $"paths: {path} refused");
        Assertions.Check(!StudioPaths.IsOwn(P + "material/a.mtrl", model: true), "paths: only a model is spawned");
        Assertions.Check(StudioPaths.IsInside("bgparts/a.mdl") && !StudioPaths.IsInside("../a.mdl") && !StudioPaths.IsInside("C:/a.mdl")
                         && !StudioPaths.IsInside("/a.mdl") && !StudioPaths.IsInside("a/../../b.mdl"), "paths: a file stays inside the files folder");

        var file = Catalog();
        var files = (JsonObject)file["Files"]!;
        files["chara/monster/m8058/obj/body/b0001/model/m8058b0001.mdl"] = "monster.mdl";
        files[P + "bgparts/escape.mdl"] = "../../escape.mdl";
        var pieces = (JsonArray)file["Pieces"]!;
        // A piece whose model is a game file, one whose model isn't served, one whose "model" is a material.
        pieces.Add(new JsonObject { ["Name"] = "ip_monster", ["Variants"] = new JsonObject { ["default"] = "chara/monster/m8058/obj/body/b0001/model/m8058b0001.mdl" } });
        pieces.Add(new JsonObject { ["Name"] = "ip_ghost", ["Variants"] = new JsonObject { ["default"] = P + "bgparts/ip_ghost.mdl" } });
        pieces.Add(new JsonObject { ["Name"] = "ip_mat", ["Variants"] = new JsonObject { ["default"] = P + "material/ip_sweep.mtrl" } });
        var layouts = (JsonArray)file["Layouts"]!;
        layouts.Add(new JsonObject { ["Name"] = "Monster", ["Items"] = new JsonArray(new JsonObject { ["Piece"] = "ip_monster", ["Position"] = new JsonArray(0, 0, 0) }) });
        layouts.Add(new JsonObject { ["Name"] = "Pink", ["Items"] = new JsonArray(new JsonObject { ["Piece"] = "ip_sweep", ["Position"] = new JsonArray(0, 0, 0), ["Variant"] = "pink" }) });
        ((JsonArray)file["Groups"]!).Add(new JsonObject { ["Name"] = "Ghosts", ["Pieces"] = new JsonArray("ip_ghost"), ["Options"] = new JsonArray("a", "b") });
        var catalog = StudioCatalogs.Parse(file);
        Assertions.Check(!catalog.Files.ContainsKey("chara/monster/m8058/obj/body/b0001/model/m8058b0001.mdl") && !catalog.Files.ContainsKey(P + "bgparts/escape.mdl"),
            "refuse: a game path that isn't ours and a file leaving the folder aren't served");
        Assertions.Check(!catalog.Pieces.ContainsKey("ip_monster") && !catalog.Pieces.ContainsKey("ip_ghost") && !catalog.Pieces.ContainsKey("ip_mat"),
            "refuse: pieces with a foreign, unserved or non-model path");
        Assertions.Check(catalog.Find("Monster") == null && catalog.Find("Pink") == null && catalog.Find("Low-key") != null,
            "refuse: layouts naming an unknown piece or variant; the rest kept");
        Assertions.Check(catalog.Group("Ghosts") == null && catalog.Problems.Count == 8, $"refuse: each refusal says why ({catalog.Problems.Count}: {string.Join(" | ", catalog.Problems)})");
    }

    static void BehindLandsBehind()
    {
        // Blender: the subject at the origin faces -Y, so +Y is behind it. Game: the catalog's subject faces +Z.
        var behind = StudioMath.FromBlender(new Vector3(0, 2, 0));
        Assertions.Check(Near(behind, new Vector3(0, 0, -2)), $"axes: Blender (0, 2, 0) is game (0, 0, -2) ({behind})");
        Assertions.Check(Near(StudioMath.FromBlender(new Vector3(0, -1, 0)), new Vector3(0, 0, 1)), "axes: the Blender subject's facing (-Y) is the game's yaw-0 facing (+Z)");
        var item = new StudioItem("ip_sweep", behind, 0, 1, "white", null);
        var subject = new Vector3(10, 3, 5);
        foreach (var yaw in new[] { 0f, MathF.PI / 2, 0.4f, -2.5f })
        {
            var facing = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw));
            var placed = StudioMath.Place(item, subject, yaw);
            Assertions.Check(Near(placed.Position, subject - 2 * facing), $"place: 2 m behind the character's facing at yaw {yaw:0.00} ({placed.Position})");
        }
        // A piece turned 90 degrees in Blender (about +Z, counter-clockwise from above) has its front (-Y) on +X; in game the same yaw about +Y.
        var front = Vector3.Transform(Vector3.UnitZ, StudioMath.Place(item with { YawDegrees = 90 }, Vector3.Zero, 0).Rotation);
        Assertions.Check(Near(front, StudioMath.FromBlender(new Vector3(1, 0, 0))), $"yaw: Blender yaw 90 turns the front to +X in both ({front})");
    }

    static void GeneratorAnchorMatches()
    {
        // The generator's Low-key fresnel (layouts.json): its anchor's world position and direction, Blender space, from its local ones.
        var catalog = StudioCatalogs.Parse(Catalog());
        var fresnel = catalog.Find("Low-key")!.Items[1];
        var anchor = catalog.Pieces["ip_fresnel"].Anchor!;
        var placed = StudioMath.Place(fresnel, Vector3.Zero, 0);
        var (position, direction) = StudioMath.PlaceAnchor(anchor, placed);
        Assertions.Check(Near(position, StudioMath.FromBlender(new Vector3(-1.9325f, -1.4611f, 1.995f))), $"anchor: the generator's world position ({position})");
        Assertions.Check(Near(direction, StudioMath.FromBlender(new Vector3(0.76273f, 0.57685f, -0.29237f))), $"anchor: the generator's world direction ({direction})");
        // The whole frame turns with the subject: the anchor follows about the subject's spot.
        var subject = new Vector3(-4, 1, 7);
        const float Yaw = 1.1f;
        var (turned, aim) = StudioMath.PlaceAnchor(anchor, StudioMath.Place(fresnel, subject, Yaw));
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw);
        Assertions.Check(Near(turned, subject + Vector3.Transform(position, turn)) && Near(aim, Vector3.Transform(direction, turn)), "anchor: follows the subject's spot and yaw");
        var scaled = StudioMath.PlaceAnchor(anchor, StudioMath.Place(fresnel with { Scale = 2 }, Vector3.Zero, 0));
        Assertions.Check(Near(scaled.Position - placed.Position, 2 * (position - placed.Position)), "anchor: scales with the piece");
    }

    static void LightsAim()
    {
        foreach (var direction in new[] { Vector3.UnitZ, -Vector3.UnitZ, Vector3.UnitX, new Vector3(0.76273f, -0.29237f, -0.57685f), new Vector3(0.2f, -0.9f, 0.3f) })
        {
            var d = Vector3.Normalize(direction);
            var shone = Vector3.Transform(LightAim.Forward, StudioMath.Aim(d));
            Assertions.Check(Near(shone, d), $"aim: the light's forward axis along {d} ({shone})");
        }
        var warm = StudioMath.KelvinColor(3400);
        var white = StudioMath.KelvinColor(6600);
        var cool = StudioMath.KelvinColor(10000);
        Assertions.Check(warm.X == 1 && warm.Z < 0.7f && white.X > 0.95f && white.Z > 0.95f && cool.Z == 1 && cool.X < 0.9f,
            $"kelvin: 3400 K warm, 6600 K white, 10000 K cool ({warm}, {white}, {cool})");
        var anchor = new StudioAnchor(new Vector3(0, 2, 0), new Vector3(0, 0, 1), 35);
        var values = StudioMath.Light(StudioMath.PlaceAnchor(anchor, new StudioPlacement(new Vector3(1, 0, 1), Quaternion.Identity, Vector3.One)), 35, new StudioItemLight(3400, 0.5f));
        Assertions.Check(values.LightShape == (uint)LightShapeId.SpotLight && Near(values.Position, new Vector3(1, 2, 1)) && values.Intensity == 0.5f
                         && values.SpotLightAngleDegrees == 17.5f && values.Problem(LightFields.All) == null, "light: a spot light at the emitter, the item's intensity, half the beam");
    }

    /// <summary>The game: our temporary mod per collection, the pieces made (address to path), and every call in order.</summary>
    internal sealed class FakeGame : IStudioGame
    {
        public readonly List<string> Log = [];
        public readonly Dictionary<nint, string> Made = [];
        public readonly HashSet<Guid> Served = [];
        public bool InGPose { get; set; } = true;
        public bool Unloading { get; set; }
        public string? PenumbraProblem { get; set; }
        public Guid? Base = BaseA;
        public bool Restarted;
        private nint next = 0x1000;

        public Guid? DefaultCollection() => Base;

        public bool TakeRestarted()
        {
            var was = Restarted;
            Restarted = false;
            return was;
        }

        public string? AddFiles(Guid collection, IReadOnlyDictionary<string, string> files)
        {
            Log.Add($"add {collection.ToString()[..1]} {files.Count}");
            Served.Add(collection);
            return null;
        }

        /// <summary>Penumbra's refusal of a remove, or null.</summary>
        public string? RemoveRefusal;

        /// <summary>A model path the game fails to make, or null.</summary>
        public string? Fails;

        public readonly List<nint> Forgot = [];

        public string? RemoveFiles(Guid collection)
        {
            Log.Add($"remove {collection.ToString()[..1]}");
            if (RemoveRefusal == null)
                Served.Remove(collection);
            return RemoveRefusal;
        }

        public (nint Address, string? Problem) Create(string gamePath, StudioPlacement placement)
        {
            if (!StudioPaths.IsOwn(gamePath, model: true))
                throw new InvalidOperationException($"made a foreign path {gamePath}");
            if (gamePath == Fails)
                return (0, "the game couldn't");
            var address = next += 0x100;
            Made[address] = gamePath;
            Log.Add($"make {gamePath[P.Length..]}" + (Served.Count == 0 ? " UNSERVED" : string.Empty));
            return (address, null);
        }

        public bool Alive(nint address) => Made.ContainsKey(address);

        public void Destroy(nint address)
        {
            if (Made.Remove(address, out var path))
                Log.Add($"destroy {path[P.Length..]}");
        }

        public void Forget(nint address) => Forgot.Add(address);

        public StudioObjectRead Read(nint address) => new(Alive(address), 7, 3, Vector3.Zero);
    }

    internal sealed class FakeLights : IStudioLights
    {
        public readonly Dictionary<int, LightValues> Lights = [];
        public readonly Dictionary<int, string> Labels = [];
        private int next;

        public (int? Id, string? Problem) Make(LightValues values, string label)
        {
            Lights[++next] = values;
            Labels[next] = label;
            return (next, null);
        }

        public bool Exists(int id) => Lights.ContainsKey(id);

        public void Delete(int id) => Lights.Remove(id);
    }

    /// <summary>GPose Together's studio set: placed at a given world place and yaw (the controller's), not around your character, and the place it used kept.</summary>
    static void PlacedAtOrigin()
    {
        var f = new Fixture();
        Assertions.Check(f.Sets.Place("Low-key") == (true, null) && f.Sets.Origin == f.Subject, "origin: placed around your character, its place kept");
        var at = (new Vector3(-20, 1, 40), 1.2f);
        var layout = f.Sets.Catalog.Find("Low-key")!;
        Assertions.Check(f.Sets.Place("Low-key", at) == (true, null) && f.Sets.Origin == at && f.Sets.Pieces.Count == layout.Items.Count &&
                         f.Sets.Pieces.All(piece => piece.Placement == StudioMath.Place(layout.Items[piece.Item], at.Item1, at.Item2)),
            "origin: placed at the given place and yaw, every piece where the maths puts it there");
        f.Subject = null;
        Assertions.Check(f.Sets.Place("Plain", at).Placed && f.Sets.Origin == at, "origin: a given place needs no character of yours");
        f.Sets.Clear("test");
        Assertions.Check(f.Sets.Origin == null, "origin: none once cleared");
    }

    internal sealed class Fixture
    {
        public readonly FakeGame Game = new();
        public readonly FakeLights Lights = new();
        public readonly List<string> Warnings = [];
        public readonly StudioSets Sets;
        public (Vector3, float)? Subject = (new Vector3(10, 0, 5), 0);

        public Fixture(JsonObject? catalog = null)
        {
            Sets = new StudioSets(Game, Lights, () => Subject, Warnings.Add);
            Sets.Use(StudioCatalogs.Parse(catalog ?? Catalog()) with { FilesFolder = Path.Combine(Path.GetTempPath(), "studio", "files"), Missing = [] });
        }

        public string Calls => string.Join(", ", Game.Log);
    }

    static void VariantSwap()
    {
        var catalog = StudioCatalogs.Parse(Catalog());
        var sweep = catalog.Find("Low-key")!.Items[0];
        var choices = new Dictionary<string, string>();
        Assertions.Check(StudioMath.Variant(catalog, sweep, choices) == "black", "variant: the layout's own without a choice");
        choices["Paper colour"] = "white";
        Assertions.Check(StudioMath.Variant(catalog, sweep, choices) == "white", "variant: the group's choice");
        choices["Lights"] = "unlit";
        Assertions.Check(StudioMath.Variant(catalog, catalog.Find("Low-key")!.Items[2], choices) == "default", "variant: a piece in no group keeps its own");

        var f = new Fixture();
        Assertions.Check(f.Sets.Place("Low-key") == (true, null) && f.Sets.Pieces.Count == 3, $"swap: placed ({f.Calls})");
        var stool = f.Sets.Pieces[2].Address;
        var fresnel = f.Sets.Pieces[1].Address;
        f.Game.Log.Clear();
        Assertions.Check(f.Sets.SetChoice("Paper colour", "white") == null, "swap: a choice taken");
        Assertions.Check(f.Calls == "add 1 7, destroy bgparts/ip_sweep_black.mdl, make bgparts/ip_sweep.mdl", $"swap: only the sweep made again, at the white path, files served first ({f.Calls})");
        Assertions.Check(f.Sets.Pieces[0] is { Variant: "white", Path: P + "bgparts/ip_sweep.mdl" } && f.Sets.Pieces[2].Address == stool && f.Sets.Pieces[1].Address == fresnel,
            "swap: the others untouched");
        var placement = f.Sets.Pieces[0].Placement;
        Assertions.Check(Near(placement.Position, new Vector3(10, 0, 5 - 1.05f)), "swap: made again where it was");
        f.Game.Log.Clear();
        f.Sets.SetChoice("Lights", "unlit");
        Assertions.Check(f.Calls.EndsWith("destroy bgparts/ip_fresnel.mdl, make bgparts/ip_fresnel_off.mdl"), $"swap: unlit is the unlit model ({f.Calls})");
        f.Game.Log.Clear();
        f.Sets.SetChoice("Paper colour", null);
        Assertions.Check(f.Sets.Pieces[0].Variant == "black" && f.Sets.Choice("Paper colour") == null, $"swap: as in the set again ({f.Calls})");
        Assertions.Check(f.Sets.SetChoice("Paper colour", "pink") != null && f.Sets.SetChoice("Wallpaper", "white") != null, "swap: an unknown option or group is refused");
        f.Game.Log.Clear();
        f.Sets.SetChoice("Paper colour", "black");
        Assertions.Check(f.Game.Log.Count == 0, "swap: a choice that changes nothing makes nothing again");
    }

    static void FilesFollowBase()
    {
        var f = new Fixture();
        f.Sets.Place("Low-key");
        Assertions.Check(f.Game.Log[0] == "add 1 7" && !f.Calls.Contains("UNSERVED") && f.Sets.ModCollection == BaseA, $"files: served on the Base collection before any piece ({f.Calls})");
        f.Game.Log.Clear();
        f.Sets.Step(0.5);
        f.Sets.Step(0.6);
        Assertions.Check(f.Game.Log.Count == 0, $"files: nothing while the Base collection stays ({f.Calls})");
        f.Game.Base = BaseB;
        f.Sets.Step(StudioSets.CheckSeconds);
        Assertions.Check(f.Calls == "add 2 7, remove 1" && f.Sets.ModCollection == BaseB, $"files: a new Base collection gets them, then the old loses them ({f.Calls})");
        f.Game.Log.Clear();
        f.Game.Restarted = true;
        f.Sets.Step(StudioSets.CheckSeconds);
        Assertions.Check(f.Calls == "add 2 7", $"files: served again after Penumbra restarts ({f.Calls})");
        f.Game.Log.Clear();
        // A restart seen while Penumbra doesn't answer is kept until it does.
        f.Game.Restarted = true;
        f.Game.PenumbraProblem = "Penumbra isn't loaded, so studio sets can't be placed.";
        f.Sets.Step(StudioSets.CheckSeconds);
        f.Game.PenumbraProblem = null;
        f.Sets.Step(StudioSets.CheckSeconds);
        Assertions.Check(f.Calls == "add 2 7", $"files: a restart seen while Penumbra was away is served once it answers ({f.Calls})");
        f.Game.Log.Clear();
        // A Base collection set to None: nothing served there, the old one kept.
        f.Game.Base = Guid.Empty;
        f.Sets.Step(StudioSets.CheckSeconds);
        Assertions.Check(f.Game.Log.Count == 0 && f.Sets.ModCollection == BaseB, $"files: a Base collection set to None gets nothing ({f.Calls})");
        f.Game.Base = BaseB;
        f.Game.Log.Clear();
        // A piece gone by itself is forgotten with no call.
        f.Game.Made.Remove(f.Sets.Pieces[2].Address);
        f.Sets.Step(StudioSets.CheckSeconds);
        Assertions.Check(f.Sets.Pieces.Count == 2 && f.Game.Log.Count == 0 && f.Warnings.Count == 1, "files: a piece gone by itself is forgotten");
        f.Game.Log.Clear();
        f.Sets.Clear("test");
        Assertions.Check(f.Calls == "destroy bgparts/ip_fresnel.mdl, destroy bgparts/ip_sweep_black.mdl, remove 2" && f.Sets.ModCollection == null && f.Sets.Layout == null,
            $"clear: the pieces destroyed, newest first, then the files taken off ({f.Calls})");
        // Placing again removes the set first.
        var g = new Fixture();
        g.Sets.Place("Low-key");
        g.Game.Log.Clear();
        g.Sets.Place("Plain");
        Assertions.Check(g.Calls == "destroy bgparts/ip_stool.mdl, destroy bgparts/ip_fresnel.mdl, destroy bgparts/ip_sweep_black.mdl, remove 1, add 1 7, make bgparts/ip_sweep.mdl"
                         && g.Sets.Layout?.Name == "Plain", $"place again: the old set goes first ({g.Calls})");
    }

    static void ExitsAndRefusals()
    {
        var f = new Fixture();
        f.Sets.SetMatchingLights(true);
        f.Sets.Place("Low-key");
        Assertions.Check(f.Lights.Lights.Count == 1 && f.Sets.Lights.Count == 1, "lights: one spot light for the one lit piece");
        var light = f.Lights.Lights.Values.Single();
        var emitter = StudioMath.PlaceAnchor(f.Sets.Catalog.Pieces["ip_fresnel"].Anchor!, f.Sets.Pieces[1].Placement);
        Assertions.Check(Near(light.Position, emitter.Position) && light.Color.X > light.Color.Z, "lights: at the emitter, warm for 3400 K");
        f.Sets.SetMatchingLights(false);
        Assertions.Check(f.Lights.Lights.Count == 0 && f.Sets.Lights.Count == 0, "lights: switched off, deleted");
        f.Sets.SetMatchingLights(true);
        Assertions.Check(f.Lights.Lights.Count == 1, "lights: switched on with a set placed, made at once");
        f.Game.InGPose = false;
        f.Game.Log.Clear();
        f.Sets.Step(0.01);
        Assertions.Check(f.Sets.Pieces.Count == 0 && f.Lights.Lights.Count == 0 && f.Calls.EndsWith("remove 1") && f.Game.Made.Count == 0,
            $"exit: out of GPose the set goes at the next step ({f.Calls})");
        Assertions.Check(f.Sets.Place("Low-key") == (false, StudioSets.NotInGPose), "refuse: outside GPose");

        var g = new Fixture();
        g.Sets.SetMatchingLights(true);
        g.Sets.Place("Low-key");
        g.Game.Unloading = true;
        g.Game.Log.Clear();
        Assertions.Check(g.Sets.Clear("the plugin unloads") == 3 && !g.Calls.Contains("destroy") && g.Sets.Pieces.Count == 0 && g.Warnings.Count == 1,
            $"exit: while the game shuts down the pieces are only forgotten ({g.Calls})");
        Assertions.Check(g.Lights.Lights.Count == 1 && g.Sets.Lights.Count == 0, "exit: while the game shuts down the lights are only forgotten too, none deleted");

        var h = new Fixture();
        h.Game.PenumbraProblem = "Penumbra isn't loaded, so studio sets can't be placed.";
        Assertions.Check(h.Sets.Place("Low-key") == (false, h.Game.PenumbraProblem) && h.Game.Log.Count == 0, "refuse: without Penumbra nothing is made");
        h.Game.PenumbraProblem = null;
        h.Game.Base = null;
        Assertions.Check(h.Sets.Place("Low-key") == (false, StudioSets.NoBase) && h.Game.Made.Count == 0, "refuse: without a Base collection nothing is made");
        h.Game.Base = Guid.Empty;
        Assertions.Check(h.Sets.Place("Low-key") == (false, StudioSets.BaseNone) && h.Game.Made.Count == 0, "refuse: a Base collection set to None, said so");
        h.Game.Base = BaseA;
        h.Sets.Place("Low-key");
        var kept = h.Sets.Pieces.Count;
        h.Subject = null;
        Assertions.Check(h.Sets.Place("Plain") == (false, StudioSets.NoSubject) && h.Sets.Layout?.Name == "Low-key" && h.Sets.Pieces.Count == kept,
            "refuse: a refused place leaves the set placed before, and says it wasn't placed");
        h.Sets.Clear("test");
        Assertions.Check(h.Sets.Place("Low-key") == (false, StudioSets.NoSubject), "refuse: without your character");
        h.Subject = (Vector3.Zero, 0);
        Assertions.Check(h.Sets.Place("Studio 54") is (false, not null) && h.Game.Made.Count == 0, "refuse: an unknown layout");
        h.Sets.Use(h.Sets.Catalog with { Missing = [P + "texture/ip_sweep_d.tex"] });
        Assertions.Check(h.Sets.Place("Low-key") == (false, StudioSets.FilesMissing), "refuse: files missing on disk");
        h.Sets.Use(StudioCatalog.Empty);
        Assertions.Check(h.Sets.Refusal() == StudioSets.NoSets, "refuse: no studio sets installed");
    }

    static void LightsFollowTheSet()
    {
        // The Lights group: lit with the checkbox on has a light, unlit none; the checkbox matters only while lit.
        var f = new Fixture();
        f.Sets.Place("Low-key");
        f.Sets.SetChoice("Lights", "unlit");
        f.Sets.SetMatchingLights(true);
        Assertions.Check(f.Lights.Lights.Count == 0 && f.Sets.Lights.Count == 0, "lights: unlit, the checkbox on makes none");
        f.Sets.SetChoice("Lights", "lit");
        Assertions.Check(f.Lights.Lights.Count == 1 && f.Sets.Lights.Count == 1, "lights: lit again, its light made");
        var first = f.Sets.Lights[0];
        f.Sets.SetChoice("Paper colour", "white");
        Assertions.Check(f.Sets.Lights.SequenceEqual([first]), "lights: a change to another piece leaves the light as it is");
        f.Sets.SetChoice("Lights", "unlit");
        Assertions.Check(f.Lights.Lights.Count == 0 && f.Sets.Lights.Count == 0 && f.Sets.MatchingLights, "lights: unlit chosen, the light deleted, the checkbox kept");
        f.Sets.SetChoice("Lights", null);
        Assertions.Check(f.Lights.Lights.Count == 1, "lights: as in the set (lit), the light back");

        // A light deleted from outside is forgotten, not made again on its own; with none left the checkbox goes off.
        f.Lights.Lights.Clear();
        f.Sets.Step(StudioSets.CheckSeconds);
        f.Sets.Step(StudioSets.CheckSeconds);
        Assertions.Check(f.Sets.Lights.Count == 0 && f.Lights.Lights.Count == 0 && f.Sets.Pieces.Count == 3, "lights: one deleted from outside is forgotten, the pieces kept");
        Assertions.Check(!f.Sets.MatchingLights, "lights: the last one deleted from outside switches them off");
        f.Sets.SetChoice("Lights", "unlit");
        f.Sets.SetChoice("Lights", "lit");
        Assertions.Check(f.Lights.Lights.Count == 0, "lights: once off, a variant change doesn't bring the deleted light back");
        f.Sets.SetMatchingLights(true);
        Assertions.Check(f.Lights.Lights.Count == 1 && f.Sets.Lights.Count == 1, "lights: switched on again, made again at once");
        // After a scene load's exit took every light: dropped, the checkbox off.
        f.Lights.Lights.Clear();
        f.Sets.LightsGone();
        Assertions.Check(f.Sets.Lights.Count == 0 && !f.Sets.MatchingLights && f.Sets.Pieces.Count == 3, "lights: gone with a scene load's exit, dropped and switched off");

        // A piece gone by itself: forgotten in the game too, its light deleted.
        f.Sets.SetMatchingLights(true);
        var fresnel = f.Sets.Pieces[1].Address;
        f.Game.Made.Remove(fresnel);
        f.Sets.Step(StudioSets.CheckSeconds);
        Assertions.Check(f.Game.Forgot.SequenceEqual([fresnel]) && f.Lights.Lights.Count == 0 && f.Sets.Lights.Count == 0 && f.Sets.Pieces.Count == 2,
            "lights: a piece gone by itself is forgotten by the game, its light deleted");
        Assertions.Check(f.Sets.MatchingLights, "lights: a light that went with its piece leaves them switched on");

        // On with every lamp unlit: no light there to lose, so a check leaves the checkbox on.
        var u = new Fixture();
        u.Sets.Place("Low-key");
        u.Sets.SetChoice("Lights", "unlit");
        u.Sets.SetMatchingLights(true);
        u.Sets.Step(StudioSets.CheckSeconds);
        Assertions.Check(u.Sets.MatchingLights && u.Sets.Lights.Count == 0, "lights: on with every lamp unlit, a check leaves them on");

        // One of two deleted from outside: the other still shows, so they stay on until it goes too.
        var two = Catalog();
        var items = two["Layouts"]![0]!["Items"]!.AsArray();
        items.Add(items[1]!.DeepClone());
        var t = new Fixture(two);
        t.Sets.SetMatchingLights(true);
        t.Sets.Place("Low-key");
        Assertions.Require(t.Sets.Lights.Count == 2, "lights: two lit pieces, two lights");
        t.Lights.Lights.Remove(t.Sets.Lights[0]);
        t.Sets.Step(StudioSets.CheckSeconds);
        Assertions.Check(t.Sets.MatchingLights && t.Sets.Lights.Count == 1, "lights: one of two deleted from outside leaves them switched on");
        t.Lights.Lights.Clear();
        t.Sets.Step(StudioSets.CheckSeconds);
        Assertions.Check(!t.Sets.MatchingLights && t.Sets.Lights.Count == 0, "lights: the second deleted too, switched off");

        // A piece that can't be made again at its new variant goes, its light with it.
        var h = new Fixture();
        h.Sets.SetMatchingLights(true);
        h.Sets.Place("Low-key");
        h.Game.Fails = P + "bgparts/ip_fresnel_off.mdl";
        Assertions.Check(h.Sets.SetChoice("Lights", "unlit") != null && h.Sets.Pieces.Count == 2 && h.Lights.Lights.Count == 0 && h.Sets.Lights.Count == 0,
            "lights: a piece that failed its change is removed with its light");

        // A remove Penumbra refuses is warned of once.
        var r = new Fixture();
        r.Game.RemoveRefusal = "Penumbra refused (Failed, 3).";
        r.Sets.Place("Low-key");
        r.Sets.Clear("test");
        r.Sets.Place("Plain");
        r.Sets.Clear("test");
        Assertions.Check(r.Warnings.Count(warning => warning.Contains("couldn't be removed")) == 1, $"files: a refused remove warned of once ({string.Join(" | ", r.Warnings)})");
    }

    static void ChoicesFollowTheLayout()
    {
        // Placing a layout resets each group to the layout's own choice: a choice made before (or for another set) doesn't carry over.
        var f = new Fixture();
        f.Sets.SetChoice("Paper colour", "white");
        f.Sets.Place("Low-key");
        Assertions.Check(f.Sets.Choice("Paper colour") == "black" && f.Sets.Choice("Lights") == "lit" && f.Sets.Pieces[0].Variant == "black",
            $"choices: a place takes the layout's own (black paper, lit) over an earlier pick ({f.Sets.Choice("Paper colour")}, {f.Sets.Choice("Lights")})");
        f.Sets.SetChoice("Paper colour", "white");
        f.Sets.Place("Low-key");
        Assertions.Check(f.Sets.Choice("Paper colour") == "black" && f.Sets.Pieces[0].Variant == "black", "choices: placed again, the pick made on the set is reset");
        f.Sets.Place("Plain");
        Assertions.Check(f.Sets.Choice("Paper colour") == "white" && f.Sets.Choice("Lights") == "unlit",
            $"choices: a layout without the group's pieces takes the group's default ({f.Sets.Choice("Paper colour")}, {f.Sets.Choice("Lights")})");
        f.Sets.SetChoice("Paper colour", "black");
        f.Subject = null;
        Assertions.Check(f.Sets.Place("Low-key").Placed == false && f.Sets.Choice("Paper colour") == "black" && f.Sets.Choice("Lights") == "unlit",
            "choices: a refused place keeps them");
        f.Sets.Clear("test");
        Assertions.Check(f.Sets.Choice("Paper colour") == "black", "choices: a clear keeps them (the next place resets them)");

        // Items of a group that show different variants: no single choice, each keeps its own.
        var catalog = StudioCatalogs.Parse(Catalog());
        var fresnel = catalog.Find("Low-key")!.Items[1];
        var mixed = new StudioLayout("Mixed", string.Empty, [fresnel, fresnel with { Variant = "unlit" }]);
        Assertions.Check(StudioMath.LayoutChoice(catalog, mixed, catalog.Group("Lights")!) == null, "choices: a group whose items differ is left as in the set");

        // The matching lights are named by their piece, numbered only when the layout holds it more than once.
        var g = new Fixture();
        g.Sets.SetMatchingLights(true);
        g.Sets.Place("Low-key");
        g.Sets.SetChoice("Lights", "unlit");
        g.Sets.SetChoice("Lights", "lit");
        Assertions.Check(g.Lights.Labels.Values.All(label => label == "Studio light: fresnel"), $"labels: by the piece, the same after a relight ({string.Join(" | ", g.Lights.Labels.Values)})");
        var two = new StudioLayout("Two", string.Empty, [fresnel, catalog.Find("Low-key")!.Items[2], fresnel]);
        Assertions.Check(StudioMath.LightLabel(two, 0) == "Studio light: fresnel 1" && StudioMath.LightLabel(two, 2) == "Studio light: fresnel 2",
            $"labels: a piece held twice is numbered ({StudioMath.LightLabel(two, 0)}, {StudioMath.LightLabel(two, 2)})");
        Assertions.Check(catalog.Find("Low-key")!.HasRoom == false && new StudioLayout("Room", string.Empty, [fresnel with { Piece = "ip_room_floor" }]).HasRoom,
            "room: a layout with an ip_room_ piece builds a room");
    }

    static void RefusesOutOfRange()
    {
        var file = Catalog();
        var layouts = (JsonArray)file["Layouts"]!;
        layouts.Add(new JsonObject { ["Name"] = "Huge", ["Items"] = new JsonArray(new JsonObject { ["Piece"] = "ip_stool", ["Position"] = JsonNode.Parse("[1e39, 0, 0]") }) });
        layouts.Add(new JsonObject { ["Name"] = "Far", ["Items"] = new JsonArray(new JsonObject { ["Piece"] = "ip_stool", ["Position"] = new JsonArray(0, 0, 500) }) });
        var pieces = (JsonArray)file["Pieces"]!;
        pieces.Add(new JsonObject
        {
            ["Name"] = "ip_lamp", ["Variants"] = new JsonObject { ["default"] = P + "bgparts/ip_stool.mdl" },
            ["Anchor"] = new JsonObject { ["Position"] = JsonNode.Parse("[0, 1e39, 0]"), ["Direction"] = new JsonArray(0, 0, 1) },
        });
        var catalog = StudioCatalogs.Parse(file);
        Assertions.Check(catalog.Find("Huge") == null && catalog.Find("Far") == null && !catalog.Pieces.ContainsKey("ip_lamp") && catalog.Find("Low-key") != null,
            $"range: a number past float's range and an item or emitter past {StudioCatalogs.MaxReach} m are refused ({string.Join(" | ", catalog.Problems)})");
    }
}
