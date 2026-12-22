using System.Diagnostics;
using System.Numerics;
using InstantPose.Posing.Contact;
using InstantPose.Tests.Support;
using LinkIk;
using static InstantPose.Tests.HandContactScenarios;
using Made = MadeFiles.Mesh;

namespace InstantPose.Tests;

/// <summary>
/// The people the library reads, as Place on body names and lists them (<see cref="SurfacePeople"/>, <see cref="BodyRegions"/>,
/// <see cref="BodyPlaces"/>): bodies made up as the library's own shape tests make them, read by its reader, put in a surface by its builder. The
/// words on a woman, a man, a Lalafell and a child; the way from the surface's vertices back to the body's; the list on each of them, on a moved
/// leg and under a crossed arm; and a hand put on places of the posed actor's body and of partners at other scales.
/// </summary>
internal static class BodyPlacesScenarios
{
    public static void Run()
    {
        Scenarios.Run(WordsOnAWoman);
        Scenarios.Run(WordsOnTheOthers);
        Scenarios.Run(SurfaceLeadsBackToTheBody);
        Scenarios.Run(ListsWhatIsMeasured);
        Scenarios.Run(ListOnLalafellAndChildren);
        Scenarios.Run(PlacesFollowThePose);
        Scenarios.Run(HandOnTheOwnBody);
        Scenarios.Run(HandOnPartners);
    }

    // ---- People ----

    static readonly (string Name, string Parent, Vector3 At)[] Trunk =
    [
        ("n_root", "", default), ("j_kosi", "n_root", new(0, 1, 0)), ("j_sebo_a", "j_kosi", new(0, 1, 0)), ("j_sebo_b", "j_sebo_a", new(0, 1.12f, -.01f)),
        ("j_sebo_c", "j_sebo_b", new(0, 1.25f, -.01f)), ("j_kubi", "j_sebo_c", new(0, 1.37f, 0)), ("j_kao", "j_kubi", new(0, 1.45f, 0)),
        ("iv_omanko", "j_kosi", new(0, .84f, .02f)),
        ("n_sippo_a", "j_kosi", TailAt(0)), ("n_sippo_b", "n_sippo_a", TailAt(.2f)), ("n_sippo_c", "n_sippo_b", TailAt(.4f)), ("n_sippo_d", "n_sippo_c", TailAt(.6f)),
        ("n_sippo_e", "n_sippo_d", TailAt(.8f)),
    ];

    static readonly (string Name, string Parent, Vector3 At)[] Pairs =
    [
        ("j_sako", "j_sebo_c", new(.03f, 1.28f, 0)), ("j_ude_a", "j_sako", new(.16f, 1.3f, 0)), ("j_ude_b", "j_ude_a", new(.34f, 1.12f, -.02f)), ("j_te", "j_ude_b", new(.5f, .96f, 0)),
        ("j_asi_a", "j_kosi", new(.085f, .9f, 0)), ("j_asi_b", "j_asi_a", new(.085f, .55f, 0)), ("j_asi_c", "j_asi_b", new(.085f, .49f, 0)), ("j_asi_d", "j_asi_c", new(.085f, .09f, 0)),
        ("j_mune", "j_sebo_b", new(.035f, 1.2f, -.01f)), ("iv_shiri", "j_kosi", new(.07f, .92f, -.03f)), ("j_mimi", "j_kao", new(.08f, 1.5f, 0)), ("j_sk_b_a", "j_kosi", new(.05f, 1, -.1f)),
    ];

    static Vector3 TailAt(float along) => new Vector3(0, .98f, -.1f) + new Vector3(0, -.2f, -.6f) * along;

    static Vector3 At(string bone, bool left) => Pairs.First(b => b.Name == bone).At * new Vector3(left ? 1 : -1, 1, 1);

    static SkeletonInput Skeleton()
    {
        var all = Trunk.Concat(Pairs.SelectMany(b => new[] { ("_l", 1f), ("_r", -1f) }.Select(s => (Name: b.Name + s.Item1,
            Parent: Trunk.Any(t => t.Name == b.Parent) ? b.Parent : b.Parent + s.Item1, At: b.At with { X = b.At.X * s.Item2 })))).ToArray();
        int Parent(string name) => Array.FindIndex(all, b => b.Name == name);
        return new([.. all.Select(b => b.Name)], [.. all.Select(b => Parent(b.Parent))],
            [.. all.Select(b => new BoneTransform(b.At - (Parent(b.Parent) is var p and >= 0 ? all[p].At : default), Quaternion.Identity, Vector3.One))]);
    }

    /// <summary>An open sleeve round a line: half its width and depth, and the bone each place goes with, by where along the line.</summary>
    static Made Tube(string material, Vector3 a, Vector3 b, int rings, Func<float, Vector2> half, Func<float, string> on)
    {
        const int around = 24;
        var axis = Vector3.Normalize(b - a);
        var front = Vector3.Normalize(Vector3.UnitZ - axis * axis.Z);
        var side = Vector3.Cross(front, axis);
        var (positions, normals, weights, triangles) = (new List<Vector3>(), new List<Vector3>(), new List<(string, byte)[]>(), new List<int>());
        for (var r = 0; r <= rings; r++)
            for (var i = 0; i < around; i++)
            {
                var t = r / (float)rings;
                var (sin, cos) = MathF.SinCos(MathF.Tau * i / around);
                var size = half(t);
                positions.Add(Vector3.Lerp(a, b, t) + side * cos * size.X + front * sin * size.Y);
                normals.Add(Vector3.Normalize(side * cos * size.Y + front * sin * size.X));
                weights.Add([(on(t), 255)]);
                if (r == rings)
                    continue;
                int here = r * around + i, next = r * around + (i + 1) % around;
                triangles.AddRange([here, next, here + around, next, next + around, here + around]);
            }
        return new(material, [.. positions], [.. normals], [.. weights], [new([.. triangles])]);
    }

    /// <summary>The part of a ball within reach (radians) of the way out, all of it one bone's.</summary>
    static Made Cap(string material, Vector3 at, float radius, Vector3 way, float reach, string bone)
    {
        const int around = 24, rings = 8;
        way = Vector3.Normalize(way);
        var side = Vector3.Normalize(Vector3.Cross(way, MathF.Abs(way.Y) < .9f ? Vector3.UnitY : Vector3.UnitX));
        var up = Vector3.Cross(side, way);
        var (normals, triangles) = (new List<Vector3> { way }, new List<int>());
        for (var r = 1; r <= rings; r++)
            for (var i = 0; i < around; i++)
            {
                var (sin, cos) = MathF.SinCos(reach * r / rings);
                var (s, c) = MathF.SinCos(MathF.Tau * i / around);
                normals.Add(way * cos + (side * c + up * s) * sin);
                int Vertex(int ring, int k) => ring == 0 ? 0 : 1 + (ring - 1) * around + k % around;
                triangles.AddRange([Vertex(r - 1, i), Vertex(r, i), Vertex(r, i + 1)]);
                if (r > 1)
                    triangles.AddRange([Vertex(r - 1, i), Vertex(r, i + 1), Vertex(r - 1, i + 1)]);
            }
        return new(material, [.. normals.Select(n => at + n * radius)], [.. normals], [.. normals.Select(_ => new[] { (bone, (byte)255) })], [new([.. triangles])]);
    }

    // Half the torso's width and depth by height.
    static readonly (float Y, float Width, float Depth)[] Build = [(.8f, .13f, .1f), (.9f, .16f, .11f), (1.1f, .1f, .08f), (1.25f, .13f, .1f), (1.34f, .05f, .05f)];

    static Vector2 TorsoSize(float y)
    {
        var i = 1;
        while (i < Build.Length - 1 && Build[i].Y < y)
            i++;
        var (a, b) = (Build[i - 1], Build[i]);
        return Vector2.Lerp(new(a.Width, a.Depth), new(b.Width, b.Depth), Math.Clamp((y - a.Y) / (b.Y - a.Y), 0, 1));
    }

    static readonly Vector3 BustWay = Vector3.Normalize(new(.02f, -.01f, .1f)), CheekWay = Vector3.Normalize(new(.01f, 0, -.07f));

    static Vector3 Side(Vector3 v, bool left) => left ? v : v with { X = -v.X };

    static Vector3 BustFront(bool left) => Side(At("j_mune", true) + BustWay * .16f, left);

    static Vector3 CheekBack(bool left) => Side(At("iv_shiri", true) + CheekWay * .15f, left);

    /// <summary>A person of <paramref name="race"/>, read by the library: always the same meshes, <paramref name="bust"/> and <paramref name="tail"/> aside.</summary>
    static CharacterBody Read(ushort race, bool bust = true, bool tail = true)
    {
        var skin = $"/mt_c{race:0000}b0001_a.mtrl";
        List<Made> meshes = [Tube(skin, new(0, .8f, 0), new(0, 1.34f, 0), 27, t => TorsoSize(float.Lerp(.8f, 1.34f, t)),
            t => float.Lerp(.8f, 1.34f, t) switch { < 1 => "j_kosi", < 1.12f => "j_sebo_a", < 1.25f => "j_sebo_b", _ => "j_sebo_c" }),
            Cap(skin, new(0, 1.5f, 0), .08f, Vector3.UnitY, 2.6f, "j_kao"), Cap(skin, new(0, .82f, .02f), .03f, -Vector3.UnitY, 1.2f, "iv_omanko")];
        foreach (var left in new[] { true, false })
        {
            var end = left ? "_l" : "_r";
            foreach (var (from, to, a, b) in new[] { ("j_ude_a", "j_ude_b", .045f, .035f), ("j_ude_b", "j_te", .035f, .025f), ("j_asi_a", "j_asi_b", .08f, .055f), ("j_asi_c", "j_asi_d", .055f, .035f) })
                meshes.Add(Tube(skin, At(from, left), At(to, left), 12, t => new Vector2(float.Lerp(a, b, t)), _ => from + end));
            meshes.Add(Cap(skin, At("j_ude_a", left), .045f, Side(new(.1f, 1, 0), left), 1.4f, "j_ude_a" + end));
            meshes.Add(Cap(skin, Side(At("iv_shiri", true) + CheekWay * .07f, left), .08f, Side(CheekWay, left), 1.4f, "iv_shiri" + end));
            meshes.Add(Cap(skin, At("j_mimi", left), .02f, Side(Vector3.UnitX, left), 1.4f, "j_mimi" + end));
            if (bust)
                meshes.Add(Cap(skin, Side(At("j_mune", true) + BustWay * .1f, left), .06f, Side(BustWay, left), 1.6f, "j_mune" + end));
        }
        // A model file has room for as many vertices as fit 16 bits.
        var files = meshes.Chunk(8).Select((m, i) => (Path: $"c{race:0000}e{i:0000}_top.mdl", Bytes: MadeFiles.Model([], m))).ToDictionary(f => f.Path, f => f.Bytes);
        if (tail)
            files[$"c{race:0000}t0001_til.mdl"] = MadeFiles.Model([], Tube($"/mt_c{race:0000}t0001_a.mtrl", TailAt(0), TailAt(1), 20, _ => new Vector2(.03f),
                t => t < .2f ? "n_sippo_a" : t < .4f ? "n_sippo_b" : t < .6f ? "n_sippo_c" : t < .8f ? "n_sippo_d" : "n_sippo_e"));
        return new BodyReader(files.GetValueOrDefault).Read(new(race, [Skeleton()], [.. files.Keys.Select(f => new ModelInput(f, f))]));
    }

    static readonly Dictionary<(ushort, bool, bool), CharacterBody> read = [];

    /// <summary>One person in a surface: <paramref name="moved"/> puts a bone elsewhere than at rest (model space).</summary>
    static SurfacePerson Person(int actor, ushort race, Matrix4x4? world = null, bool bust = true, bool tail = true, bool adult = true, string? without = null,
        Func<string, Matrix4x4?>? moved = null)
    {
        if (!read.TryGetValue((race, bust, tail), out var body))
            read[(race, bust, tail)] = body = Read(race, bust, tail);
        HashSet<string> arm = without == null ? [] : ["j_sako" + without, "j_ude_a" + without, "j_ude_b" + without, "j_te" + without];
        var pose = body.Bones.Select(bone => bone.Reference * (moved?.Invoke(bone.Name) ?? Matrix4x4.Identity)).ToArray();
        return new SurfacePerson(body, new ContactBody(actor, ContactSkin.From(body), pose, world ?? Matrix4x4.Identity, arm), adult);
    }

    static (BodySurface Surface, SurfacePeople People) Together(params SurfacePerson[] persons) => Together(Vector3.Zero, float.PositiveInfinity, persons);

    static (BodySurface Surface, SurfacePeople People) Together(Vector3 centre, float radius, params SurfacePerson[] persons)
    {
        ContactBody[] bodies = [.. persons.Select(person => person.Drawn)];
        var surface = SurfaceBuilder.Build(bodies, centre, radius, false, out var stats);
        return (surface, SurfacePeople.Of(bodies, persons, centre, radius, stats));
    }

    static string? Word((BodySurface Surface, SurfacePeople People) made, Vector3 at) =>
        BodyPlace.Near(made.Surface, at, .06f, _ => Vector3.UnitZ, made.People)?.RegionName;

    /// <summary>A place of an actor's by its name, required.</summary>
    static PlaceSpot Place((BodySurface Surface, SurfacePeople People) made, string name, int actor = 200)
    {
        var places = BodyPlaces.Of(made.Surface, made.People).Where(place => place.Actor == actor).ToArray();
        Assertions.Require(places.Any(place => place.Region == name), $"{name} is offered ({string.Join(", ", places.Select(place => place.Region))})");
        return places.First(place => place.Region == name);
    }

    // ---- Scenarios ----

    static readonly (Vector3 At, string Woman, string Man, string Small)[] Words =
    [
        (BustFront(true), "Left breast", "Chest", "Chest"), (BustFront(false), "Right breast", "Chest", "Chest"),
        (CheekBack(true), "Left butt cheek", "Left butt cheek", "Hips"), (CheekBack(false), "Right butt cheek", "Right butt cheek", "Hips"),
        (new(0, .79f, .02f), "Groin", "Groin", "Hips"),
        (new(.1f, 1.5f, 0), "Left ear", "Left ear", "Left ear"), (TailAt(.5f) + new Vector3(0, .03f, 0), "Tail", "Tail", "Tail"),
        (new(0, 1.58f, 0), "Head", "Head", "Head"), (new(.165f, 1.345f, 0), "Left upper arm", "Left upper arm", "Left upper arm"),
        (new(0, 1.05f, .09f), "Stomach", "Stomach", "Stomach"), (new(0, 1.05f, -.09f), "Back", "Back", "Back"), (new(0, 1.28f, -.08f), "Back", "Back", "Back"),
        (new(0, .95f, .11f), "Hips", "Hips", "Hips"), (new(-.085f, .72f, .07f), "Right thigh", "Right thigh", "Right thigh"), (new(.085f, .3f, .045f), "Left shin", "Left shin", "Left shin"),
        (new(-.42f, 1.04f, .025f), "Right forearm", "Right forearm", "Right forearm"),
    ];

    static void WordsOnAWoman()
    {
        var woman = Together(Person(200, 801));
        foreach (var (at, word, _, _) in Words)
            Assertions.Check(Word(woman, at) == word, $"a woman's {at}: {Word(woman, at)}, {word} expected");
        Assertions.Check(BodyPlace.Near(woman.Surface, BustFront(true), .06f)?.Region == "Chest", "a body nobody read keeps its bones' words");
    }

    static void WordsOnTheOthers()
    {
        var man = Together(Person(200, 701));
        foreach (var (at, _, word, _) in Words)
            Assertions.Check(Word(man, at) == word, $"a man's {at}: {Word(man, at)}, {word} expected");
        foreach (var (who, person) in new[]
                 {
                     ("a Lalafell woman", Person(200, 1201)), ("a Lalafell man", Person(200, 1101)), ("a girl", Person(200, 804)),
                     ("a woman's body on a child's look", Person(200, 801, adult: false)),
                 })
        {
            var made = Together(person);
            foreach (var (at, _, _, word) in Words)
                Assertions.Check(Word(made, at) == word, $"{who}'s {at}: {Word(made, at)}, {word} expected");
        }
    }

    static void SurfaceLeadsBackToTheBody()
    {
        // Two people, one without an arm, in a build trimmed to a sphere: every corner's vertex is the one the body has there.
        var turned = Matrix4x4.CreateScale(1.2f) * Matrix4x4.CreateRotationY(2.5f) * Matrix4x4.CreateTranslation(.2f, 0, .5f);
        SurfacePerson[] both = [Person(200, 801, without: "_l"), Person(201, 701, turned)];
        foreach (var radius in new[] { float.PositiveInfinity, .45f })
        {
            var (surface, people) = Together(new Vector3(.18f, 1.3f, .1f), radius, both);
            var (worst, seen) = (0f, new HashSet<int>());
            for (var t = 0; t < surface.TriangleCount; t++)
                for (var c = 0; c < 3; c++)
                {
                    var at = surface.Corner(t, c);
                    Assertions.Require(people.At(surface, new SurfacePoint(at, Vector3.UnitY, t, "", surface.ActorOf(t), 0)) is not null, "every triangle is a known person's");
                    var (person, vertex) = people.At(surface, new SurfacePoint(at, Vector3.UnitY, t, "", surface.ActorOf(t), 0))!.Value;
                    worst = MathF.Max(worst, Vector3.Distance(at, Vector3.Transform(person.Body.Rest[vertex], person.Drawn.World)));
                    seen.Add(person.Drawn.Actor);
                }
            Assertions.Check(worst < 1e-4f && seen.Count == 2, $"radius {radius}: the corners' vertices lie {worst * 1000:F3} mm off, {surface.TriangleCount} triangles of {seen.Count} people");
        }
        var bodies = both.Select(person => person.Drawn).ToArray();
        var whole = SurfaceBuilder.Build(bodies, Vector3.Zero, float.PositiveInfinity, false, out var stats);
        var wrong = SurfacePeople.Of(bodies, both, Vector3.Zero, .45f, stats);
        Assertions.Check(!wrong.All.Any() && BodyPlace.Near(whole, BustFront(true), .06f, null, wrong)?.Region == "Chest", "a count that differs names spots by their bones");
    }

    static readonly string[] Women =
    [
        "Left shoulder", "Right shoulder", "Left upper arm", "Right upper arm", "Left breast", "Right breast", "Upper back", "Stomach", "Left waist", "Right waist", "Lower back",
        "Left hip", "Right hip", "Left butt cheek", "Right butt cheek", "Tail", "Left thigh", "Right thigh",
    ];

    static string[] Names(params SurfacePerson[] persons) => Together(persons) is var (surface, people) ? [.. BodyPlaces.Of(surface, people).Select(place => place.RegionName)] : [];

    static void ListsWhatIsMeasured()
    {
        void Lists(string who, string[] names, IEnumerable<string> expected) => Assertions.Check(names.SequenceEqual(expected), $"{who}: {string.Join(", ", names)}");
        var clock = Stopwatch.StartNew();
        var woman = Names(Person(200, 801));
        Console.WriteLine($"  a woman read and measured: {clock.Elapsed.TotalMilliseconds:F0} ms");
        Lists("a woman has every place, and no opening", woman, Women);
        string[] flat = [.. Women.Where(name => name != "Right breast").Select(name => name == "Left breast" ? "Chest" : name)];
        Lists("a man's chest is one place, breast bones or not", Names(Person(200, 701)), flat);
        Lists("without breasts and tail, the chest and no tail", Names(Person(200, 801, bust: false, tail: false)), flat.Where(name => name != "Tail"));
        Lists("the placed hand's arm isn't offered", Names(Person(200, 801, without: "_l")), Women.Where(name => name is not ("Left shoulder" or "Left upper arm")));

        // The right forearm laid across the stomach.
        var across = Matrix4x4.CreateTranslation(new Vector3(0, 1.07f, .125f) - (At("j_ude_b", false) + At("j_te", false)) / 2);
        Lists("a place under a crossed arm isn't offered", Names(Person(200, 801, moved: bone => bone is "j_ude_b_r" or "j_te_r" ? across : null)), Women.Where(name => name != "Stomach"));

        // The spots themselves: on the outermost skin of each, facing off it.
        var made = Together(Person(200, 801));
        foreach (var (name, at, way) in new[]
                 {
                     ("Left breast", BustFront(true), BustWay), ("Right breast", BustFront(false), Side(BustWay, false)), ("Left butt cheek", CheekBack(true), CheekWay),
                     ("Right butt cheek", CheekBack(false), Side(CheekWay, false)), ("Left waist", new(.1f, 1.1f, 0), Vector3.UnitX), ("Stomach", new(0, 1.1f, .08f), Vector3.UnitZ),
                     ("Lower back", new(0, 1.1f, -.08f), -Vector3.UnitZ), ("Right hip", new(-.16f, .9f, 0), -Vector3.UnitX), ("Left shoulder", new(.16f, 1.345f, 0), Vector3.UnitY),
                 })
        {
            var spot = Place(made, name);
            Assertions.Check(Vector3.Distance(spot.Point, at) < .02f && Vector3.Dot(spot.Normal, way) > .85f, $"{name} is at {spot.Point} facing {spot.Normal}, {at} expected");
        }
    }

    static void ListOnLalafellAndChildren()
    {
        string[] few = ["Left shoulder", "Right shoulder", "Left upper arm", "Right upper arm", "Upper back"];
        foreach (var (who, person) in new[]
                 {
                     ("a Lalafell woman", Person(200, 1201)), ("a Lalafell man", Person(200, 1101)), ("a girl", Person(200, 804)), ("a boy", Person(200, 104)),
                     ("a woman's body on a child's look", Person(200, 801, adult: false)),
                 })
            Assertions.Check(Names(person).SequenceEqual(few), $"{who} has shoulders, upper arms and upper back: {string.Join(", ", Names(person))}");
        var beside = Names(Person(200, 801), Person(201, 1201, Matrix4x4.CreateTranslation(1, 0, 0)));
        Assertions.Check(beside.SequenceEqual(Women.Concat(few)), $"nor beside a woman ({string.Join(", ", beside)})");
    }

    static void PlacesFollowThePose()
    {
        // Sitting: the left leg turned forward at the hip, so the thigh's front faces up.
        var hip = At("j_asi_a", true);
        var sit = Matrix4x4.CreateTranslation(-hip) * Matrix4x4.CreateRotationX(-MathF.PI / 2) * Matrix4x4.CreateTranslation(hip);
        var made = Together(Person(200, 801, moved: bone => bone is "j_asi_a_l" or "j_asi_b_l" or "j_asi_c_l" or "j_asi_d_l" ? sit : null));
        var thigh = Place(made, "Left thigh");
        Assertions.Check(thigh.Normal.Y > .95f && thigh.Point.Z is > .1f and < .25f && thigh.Point.Y is > .95f and < 1, $"a sitting thigh's place is on its top ({thigh.Point}, {thigh.Normal})");
        var other = Place(made, "Right thigh");
        Assertions.Check(other.Normal.Z > .95f && other.Point.Y < .8f, $"the standing one's on its front ({other.Point}, {other.Normal})");
    }

    /// <summary>
    /// Puts the hand on a place: the very spot a click straight onto it picks, solved the same, and landing as a click's does
    /// (<see cref="PlaceOnBodyScenarios.Lands"/>), but that on something this small not every finger has to touch.
    /// </summary>
    static void Hand(string hand, (BodySurface Surface, SurfacePeople People) made, string name, int actor, string where)
    {
        var spot = Place(made, name, actor);
        var click = BodyPlace.Pick(made.Surface, spot.Point + spot.Normal * .05f, -spot.Normal, null, made.People);
        Assertions.Check(click is { } clicked && clicked.Actor == actor && Vector3.Distance(clicked.Point, spot.Point) < 1e-3f && Vector3.Distance(clicked.Normal, spot.Normal) < 1e-2f,
            $"{where}: a click there picks the same spot ({click?.Point}, {spot.Point})");
        var rig = HandContactScenarios.Build();
        var (result, pose) = PlaceOnBodyScenarios.Lands(rig, hand, made.Surface, spot, where, touching: 0);
        var same = PlaceOnBodyScenarios.Place(rig, hand, made.Surface, click!.Value).Placed;
        Assertions.Check(pose.Zip(same).All(pair => Vector3.Distance(pair.First.Position, pair.Second.Position) < 5e-3f), $"{where}: a click there leaves the arm and hand the same");
        var owner = actor == 200 ? null : "Lyse";
        Assertions.Check(BodyPlace.Result(result, spot, owner) == (owner == null ? $"Placed on the {name.ToLowerInvariant()}." : $"Placed on Lyse's {name.ToLowerInvariant()}."),
            BodyPlace.Result(result, spot, owner));
    }

    // The rig's shoulders are a little higher than these people's.
    static SurfacePerson Own(string without) => Person(200, 801, Matrix4x4.CreateScale(1.1f), without: without);

    static void HandOnTheOwnBody()
    {
        Hand("j_te_l", Together(Own("_l")), "Right breast", 200, "the own right breast");
        Hand("j_te_l", Together(Own("_l")), "Left waist", 200, "the own left waist");
    }

    static void HandOnPartners()
    {
        // Facing the posed actor, taller; the same on a step, smaller; and with the back turned.
        Matrix4x4 Facing(float scale, float up, float far) => Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(MathF.PI) * Matrix4x4.CreateTranslation(0, up, far);
        Hand("j_te_l", Together(Own("_l"), Person(201, 801, Facing(1.2f, 0, .55f))), "Right breast", 201, "a taller partner's right breast");
        Hand("j_te_l", Together(Own("_l"), Person(201, 801, Facing(.8f, .4f, .48f))), "Right breast", 201, "a smaller partner's right breast");
        var turned = Matrix4x4.CreateScale(1.2f) * Matrix4x4.CreateTranslation(.05f, .08f, .5f);
        Hand("j_te_l", Together(Own("_l"), Person(201, 801, turned)), "Left butt cheek", 201, "a taller partner's left butt cheek");
    }
}
