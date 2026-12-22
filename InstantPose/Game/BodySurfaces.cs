using System.Diagnostics;
using System.Numerics;
using System.Text;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using InstantPose.Camera;
using InstantPose.Posing;
using InstantPose.Posing.Contact;
using LinkIk;
using LinkIk.Game;
using Bone = InstantPose.Posing.Bone;

namespace InstantPose.Game;

/// <summary>An actor to put in a surface and the bones whose triangles stay out (a dragged arm's).</summary>
internal sealed record SurfaceRequest(int ObjectIndex, IReadOnlySet<string> Exclude);

/// <summary>
/// A model an actor's draw object has loaded: its slot, the file the game loaded (a mod's disk path or a game path), the game path it stands
/// for (null for a mod's file Penumbra didn't list), the attributes and shapes the game enables on it, whether it is hair, whether other gear
/// hides it, whether it is the placeholder body (<see cref="ModelPaths.IsPlaceholder"/>), and the race its game path names (null for any other
/// model).
/// </summary>
internal sealed record SurfaceModelInfo(int Slot, string SlotName, string File, string? GamePath, uint Attributes, uint Shapes, bool Hair, bool Hidden,
    bool Placeholder, ushort? ModelRace)
{
    public bool Disk => ModelPaths.IsDisk(File);

    /// <summary>Whether the game draws it, so that it is part of a surface.</summary>
    public bool Drawn => !Hidden && !Placeholder;
}

/// <summary>
/// One model of a body the library didn't read: its actor, what it is, its drawn vertices and triangles, whether the decode was kept from before,
/// the racial scaling it was drawn with ("c0201 to c0801", or null), and why it couldn't be read.
/// </summary>
internal sealed record SurfaceModelReport(int Actor, SurfaceModelInfo Info, int Vertices, int Triangles, bool Kept, string? Scaling, string? Problem);

/// <summary>One body of a build: whose, the person the library read (null for a body this plugin read), its vertices and triangles, and what the build skinned, kept and dropped of it.</summary>
internal sealed record SurfaceBodyReport(int Actor, CharacterBody? Person, int Vertices, int Triangles, SurfaceBodyStats Used);

/// <summary>
/// A build's times, milliseconds: the framework-thread copy, the models' load (wall clock, read and decode on several threads) with the reads'
/// and decodes' sums, the racial deformers, the skinning, the grid, the outer layer (0 when left to the queries) and the whole build.
/// </summary>
internal sealed record SurfaceTimings(double FrameworkMs, double LoadMs, double ReadMs, double DecodeMs, double DeformerMs, double SkinMs, double GridMs,
    double OuterMs, double TotalMs);

/// <summary>A built surface with the people the library read in it and what went into it.</summary>
internal sealed record SurfaceBuild(BodySurface Surface, SurfacePeople People, IReadOnlyList<SurfaceBodyReport> Bodies, IReadOnlyList<SurfaceModelReport> Models, SurfaceTimings Timings,
    IReadOnlyList<string> Problems);

/// <summary>
/// Builds body surfaces from what the game draws, posed with the draw-time pose the overlay reads (so Customize+ scale counts) and put where each
/// skeleton stands. A person's body is read by the library (<see cref="CharacterCapture"/>, <see cref="BodyReader"/>) once per outfit, on the thread
/// pool, and kept while the draw object and its files stay the same (<see cref="Warm"/> begins it when an actor is picked). Any other body, and a
/// person the library can't copy (one whose body plays no animation), is read here for each build: every model on the body draw object
/// (<c>CharacterBase.Models</c>) by the file its resource handle names, the enabled attributes and shapes, and, for a person's model of another
/// race, the racial deformer the game draws it with from the <c>human.pbd</c> the actor's collection loads. Gear another slot hides is left out, as
/// Instant Edit's look picker leaves it out (<c>Services/ModelVisibility.cs</c>: the render model's bit 0 at 0x28), and so is the placeholder body.
/// The copy is made on the framework thread (Penumbra's resource list and path resolve are called there); the files, the decode, the skinning and
/// the grid run on the thread pool, and decoded models are kept by file, attributes and shapes (<see cref="ModelCache"/>).
/// </summary>
internal sealed class BodySurfaces(IDalamudPluginInterface pluginInterface, IFramework framework, IDataManager data, ActorTracker tracker, PoseWriter writer,
    PenumbraCollections collections, IPluginLog log)
{
    private const int MaximumModels = 64;
    private const int GearSlots = 10;
    private const int ModelFlagsOffset = 0x28;

    private readonly ModelCache cache = new(file => Read(data, log, file));
    // An actor's loaded file (normalised) and race to the game path it was requested under, from Penumbra's resource list; locked on itself.
    private readonly Dictionary<(int ObjectIndex, string File, ushort Race), string?> gamePaths = [];
    // An actor's draw object whose resource list came back empty or failed, to when it is asked again (Environment.TickCount64): a hand drag
    // reads the bodies each time it begins, and the list is a framework-thread call. A redraw makes a new draw object, so it is asked at once.
    // Locked with gamePaths.
    private readonly Dictionary<(int ObjectIndex, nint Draw), long> emptyLists = [];
    private const long EmptyListMs = 10_000;
    // The people read by the library, one body per actor; locked on itself.
    private readonly CharacterCapture capture = new(pluginInterface, data, log);
    private readonly Dictionary<int, Person> people = [];
    private readonly Lock deformerGate = new();
    private readonly Dictionary<(string File, long Length, long Written, ushort Skeleton, ushort Model), (RacialDeformer? Deformer, string? Problem)> deformers = [];

    /// <summary>The decoded models kept between builds.</summary>
    public ModelCache Cache => cache;

    /// <summary>Forgets the people's bodies, the decoded models, the racial deformers and the game paths, so the next build reads everything again.</summary>
    public void Forget()
    {
        lock (people)
            people.Clear();
        capture.Reader.Forget();
        cache.Clear();
        lock (deformerGate)
            deformers.Clear();
        lock (gamePaths)
        {
            gamePaths.Clear();
            emptyLists.Clear();
        }
    }

    /// <summary>Forgets the body read for an actor that is gone.</summary>
    public void Forget(int objectIndex)
    {
        lock (people)
            people.Remove(objectIndex);
    }

    /// <summary>Begins reading a person's body, so a drag finds it ready; nothing for any other body, or for one that is read. Framework thread.</summary>
    public unsafe void Warm(int objectIndex)
    {
        if (tracker.Find(objectIndex) is { } actor && tracker.Validate(actor) is var character && character != null)
            PersonOf(objectIndex, (nint)character);
    }

    /// <summary>One actor's surface, see <see cref="BuildAsync(IReadOnlyList{SurfaceRequest}, Vector3, float, bool)"/>.</summary>
    public Task<SurfaceBuild> BuildAsync(int objectIndex, Vector3 centre, float radius, IReadOnlySet<string> exclude, bool outerLayer = false) =>
        BuildAsync([new SurfaceRequest(objectIndex, exclude)], centre, radius, outerLayer);

    /// <summary>
    /// The actors' surface within <paramref name="radius"/> of <paramref name="centre"/> (world, metres; infinity for all of it). The copy is read
    /// on the framework thread, inline when called there; the rest runs on the thread pool. With <paramref name="outerLayer"/> every triangle's
    /// outer-layer flag is worked out in the build, otherwise queries work out the ones they need.
    /// </summary>
    public async Task<SurfaceBuild> BuildAsync(IReadOnlyList<SurfaceRequest> actors, Vector3 centre, float radius, bool outerLayer = false)
    {
        var watch = Stopwatch.StartNew();
        var copies = framework.IsInFrameworkUpdateThread
            ? Copy(actors)
            : await framework.RunOnFrameworkThread(() => Copy(actors)).ConfigureAwait(false);
        var frameworkMs = watch.Elapsed.TotalMilliseconds;
        // An await on the framework thread's work carries on there; the build must not.
        return await Task.Run(() => BuildCoreAsync(copies, centre, radius, outerLayer, frameworkMs, watch)).ConfigureAwait(false);
    }

    /// <summary>The models the actor's body draw object has loaded, hidden ones included; empty when it isn't tracked. Framework thread.</summary>
    public IReadOnlyList<SurfaceModelInfo> Models(int objectIndex) => Copy(objectIndex, new HashSet<string>(), listed: true).Models;

    /// <summary>A body bone's place in the world from the draw-time pose; null when the actor or bone isn't there. Framework thread.</summary>
    public Vector3? BoneWorld(int objectIndex, string bone)
    {
        if (tracker.Find(objectIndex) is not { } actor)
            return null;
        var partials = actor.Body.Model.Partials;
        for (var p = 0; p < partials.Count; p++)
            if (partials[p]?.IndexOf(bone) >= 0 &&
                writer.ReadLive(new BoneKey(objectIndex, SkeletonSlot.Body, p, bone), out var transform, out var place))
                return Vector3.Transform(transform.Position, PoseGizmo.World(place.Position, place.Rotation, place.Scale));
        return null;
    }

    /// <summary>
    /// A body bone's turn in the world from the draw-time pose, and its turn in the model in the skeleton's reference pose; null when the actor,
    /// the bone or the reference pose isn't there. Framework thread.
    /// </summary>
    public (Quaternion World, Quaternion AtRest)? BoneTurn(int objectIndex, string bone)
    {
        if (tracker.Find(objectIndex) is not { } actor)
            return null;
        var partials = actor.Body.Model.Partials;
        for (var p = 0; p < partials.Count; p++)
            if (partials[p] is { } partial && partial.IndexOf(bone) is >= 0 and var index && partial.Description is { } skeleton &&
                skeleton.RestModel() is var rest && index < rest.Length &&
                writer.ReadLive(new BoneKey(objectIndex, SkeletonSlot.Body, p, bone), out var transform, out var place))
                return (Quaternion.Normalize(place.Rotation) * Quaternion.Normalize(transform.Rotation), rest[index].Rotation);
        return null;
    }

    /// <summary>
    /// The named bones and every bone below them in the actor's body skeleton (other partials hanging from them included), for leaving a dragged
    /// limb out; names the skeleton lacks are kept as they are. Framework thread.
    /// </summary>
    public HashSet<string> WithBonesBelow(int objectIndex, IEnumerable<string> roots)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var partials = tracker.Find(objectIndex)?.Body.Model.Partials ?? [];
        foreach (var root in roots)
        {
            names.Add(root);
            if (partials.Select(partial => partial?.Find(root)).FirstOrDefault(found => found != null) is not { } bone)
                continue;
            var stack = new Stack<Bone>([bone]);
            while (stack.TryPop(out var next))
                foreach (var child in next.Children)
                {
                    names.Add(child.Name);
                    stack.Push(child);
                }
        }
        return names;
    }

    // ---- People, read by the library ----

    /// <summary>A person's body and its skin for contact, with the disk files it was read from as they were.</summary>
    private sealed record PersonBody(CharacterBody Body, ContactSkin Skin, (long Length, long Written)[] Files, long ReadAt);

    /// <summary>
    /// One person's body: the draw object and the outfit's signature it is for, what was copied of it, its read, and when the copy is made again
    /// because Penumbra didn't say which game path a mod's file stands for (<see cref="EmptyListMs"/>).
    /// </summary>
    private sealed class Person(nint drawn, ulong signature, CharacterInput input, long askAgain, Task<PersonBody> read)
    {
        public nint Drawn { get; } = drawn;
        public ulong Signature { get; } = signature;
        public CharacterInput Input { get; } = input;
        public long AskAgain { get; set; } = askAgain;
        public Task<PersonBody> Read { get; set; } = read;
        public bool Unnamed => Input.Models.Any(model => !model.Hidden && model.GamePath == null && ModelPaths.IsDisk(model.File));
    }

    /// <summary>
    /// The actor's body as the library reads it, its read begun when the actor, its draw object or its outfit is new; null for anything the library
    /// can't copy: not a person, or not animated. Framework thread.
    /// </summary>
    private unsafe Person? PersonOf(int objectIndex, nint character)
    {
        var signature = capture.Signature(character);
        var drawn = (nint)((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)character)->DrawObject;
        var now = Environment.TickCount64;
        lock (people)
        {
            var known = people.GetValueOrDefault(objectIndex);
            if (signature == 0 || known != null && (known.Drawn != drawn || known.Signature != signature))
            {
                people.Remove(objectIndex);
                known = null;
            }
            if (signature == 0 || known != null && (!known.Unnamed || now < known.AskAgain))
                return known;
            if (capture.Copy(character) is not { } input)
                return known;
            if (known != null && known.Input.Models.SequenceEqual(input.Models))
            {
                known.AskAgain = now + EmptyListMs;
                return known;
            }
            return people[objectIndex] = new Person(drawn, signature, input, now + EmptyListMs, Task.Run(() => ReadPerson(input)));
        }
    }

    private PersonBody ReadPerson(CharacterInput input)
    {
        var files = Stamps(input);
        var body = capture.Reader.Read(input);
        return new PersonBody(body, ContactSkin.From(body), files, Environment.TickCount64);
    }

    /// <summary>The person's body, read again first when a file was written since, or after a while when one couldn't be read. Off the framework thread.</summary>
    private Task<PersonBody> Current(Person person)
    {
        lock (person)
        {
            var read = person.Read.IsCompletedSuccessfully ? person.Read.Result : null;
            if (person.Read.IsFaulted || read != null &&
                (!read.Files.AsSpan().SequenceEqual(Stamps(person.Input)) || !read.Body.Whole && Environment.TickCount64 > read.ReadAt + EmptyListMs))
                person.Read = Task.Run(() => ReadPerson(person.Input));
            return person.Read;
        }
    }

    private static (long, long)[] Stamps(CharacterInput input) => [.. input.Models.Select(model => Stamp(model.File)).Append(input.RaceFile is { } file ? Stamp(file) : default)];

    // ---- The copy, on the framework thread ----

    /// <summary>
    /// What a build needs of one actor, copied on the framework thread: null fields and a problem when it can't be read. A <paramref name="Person"/>
    /// the library reads has no models here; <paramref name="Adult"/> is what its look says (<see cref="AnimationPlayer.SlappyPairs"/>'s rule).
    /// </summary>
    private sealed record ActorCopy(int ObjectIndex, ushort Race, Matrix4x4 World, IReadOnlyList<SurfaceSkeleton> Skeletons, Person? Person, bool Adult,
        IReadOnlyList<SurfaceModelInfo> Models, string? Pbd, IReadOnlySet<string> Exclude, string? Problem);

    private List<ActorCopy> Copy(IReadOnlyList<SurfaceRequest> actors) => [.. actors.Select(actor => Copy(actor.ObjectIndex, actor.Exclude))];

    /// <summary>The actor as it is drawn; with <paramref name="listed"/> its models are listed even when the library reads them.</summary>
    private unsafe ActorCopy Copy(int objectIndex, IReadOnlySet<string> exclude, bool listed = false)
    {
        ActorCopy Failed(string problem) => new(objectIndex, 0, Matrix4x4.Identity, [], null, false, [], null, exclude, problem);
        var actor = tracker.Find(objectIndex);
        var character = actor != null ? tracker.Validate(actor) : null;
        if (character == null)
            return Failed($"No tracked actor at index {objectIndex}.");
        var chara = ActorPose.ResolveSlot(character, SkeletonSlot.Body);
        var live = new LiveSlot();
        if (chara == null || chara->Models == null || !writer.ReadLive(objectIndex, SkeletonSlot.Body, live) || live.Model is not { } model)
            return Failed($"Actor {objectIndex}'s body isn't drawn.");

        var skeletons = new List<SurfaceSkeleton>();
        for (var p = 0; p < model.Partials.Count; p++)
        {
            if (live.Partial(p) is not { } pose || model.Partial(p)?.Description is not { } description || description.Bones.Length != pose.Length)
                continue;
            var bones = description.Bones;
            skeletons.Add(new SurfaceSkeleton([.. bones.Select(bone => bone.Name)], [.. bones.Select(bone => bone.Parent)],
                [.. bones.Select(bone => MotionTransform.From(bone.Reference))], [.. pose]));
        }
        var world = PoseGizmo.World(live.Position, live.Rotation, live.Scale);
        if (!listed && PersonOf(objectIndex, (nint)character) is { } person)
            return new ActorCopy(objectIndex, 0, world, skeletons, person, AnimationPlayer.SlappyPairs(character), [], null, exclude, null);

        var human = chara->GetModelType() == CharacterBase.ModelType.Human;
        var race = human ? ((Human*)chara)->RaceSexId : (ushort)0;
        var loaded = new List<(int Slot, string File, uint Attributes, uint Shapes, bool Hidden)>();
        for (var slot = 0; slot < Math.Min((int)chara->SlotCount, MaximumModels); slot++)
        {
            var drawn = chara->Models[slot];
            if (drawn == null || drawn->ModelResourceHandle == null)
                continue;
            var file = ModelPaths.Clean(Encoding.UTF8.GetString(drawn->ModelResourceHandle->FileName.AsSpan()));
            if (file.Length == 0)
                continue;
            var hidden = human && slot < GearSlots && (*(uint*)((byte*)drawn + ModelFlagsOffset) & 1) == 0;
            loaded.Add((slot, file, drawn->EnabledAttributeIndexMask, drawn->EnabledShapeKeyIndexMask, hidden));
        }

        // The game path each file was requested under, which names the race the game draws it as: a mod's disk file says nothing of it, and a
        // game file Penumbra swapped in for another race's stands for the path it replaced. Penumbra's list of the actor's resources has both.
        var requested = new Dictionary<string, string?>(StringComparer.Ordinal);
        lock (gamePaths)
        {
            foreach (var entry in loaded)
                if (gamePaths.TryGetValue((objectIndex, ModelPaths.Normalize(entry.File), race), out var known))
                    requested[entry.File] = known;
            if (requested.Count < loaded.Count)
            {
                var (now, draw) = (Environment.TickCount64, (objectIndex, (nint)chara));
                var asked = !(emptyLists.TryGetValue(draw, out var until) && now < until);
                var resources = asked && objectIndex is >= 0 and <= ushort.MaxValue ? collections.ResourcePaths((ushort)objectIndex) : null;
                if (asked && resources is not { Count: > 0 })
                {
                    if (emptyLists.Count > 64)
                        emptyLists.Clear();
                    emptyLists[draw] = now + EmptyListMs;
                }
                if (gamePaths.Count > 1024)
                    gamePaths.Clear();
                foreach (var entry in loaded.Where(entry => !requested.ContainsKey(entry.File)))
                {
                    var found = resources is { Count: > 0 } ? ModelPaths.GamePathOf(entry.File, resources, race) : null;
                    found ??= ModelPaths.IsDisk(entry.File) ? null : entry.File;
                    requested[entry.File] = found;
                    // A failed or empty read isn't kept: it is asked again after a redraw or EmptyListMs.
                    if (resources is { Count: > 0 })
                        gamePaths[(objectIndex, ModelPaths.Normalize(entry.File), race)] = found;
                }
            }
        }

        var models = new List<SurfaceModelInfo>();
        foreach (var (slot, file, attributes, shapes, hidden) in loaded)
        {
            var gamePath = requested.GetValueOrDefault(file);
            models.Add(new SurfaceModelInfo(slot, ModelPaths.SlotName(slot, human), file, gamePath, attributes, shapes,
                ModelPaths.IsHair(gamePath ?? file), hidden, ModelPaths.IsPlaceholder(gamePath ?? file), human ? ModelPaths.Race(gamePath) : null));
        }

        // The deformer file the actor's collection loads, when a model of another race needs it.
        string? pbd = null;
        if (human && models.Any(entry => entry.Drawn && entry.ModelRace is { } modelRace && modelRace != race))
        {
            pbd = RacialDeformer.GamePath;
            if (collections.Current(objectIndex) is { } collection)
            {
                try { pbd = collections.Resolve(collection.Id, objectIndex, RacialDeformer.GamePath); }
                catch (IOException e) { log.Debug(e, "The body surface reads the game's racial deformer file."); }
            }
        }
        return new ActorCopy(objectIndex, race, world, skeletons, null, false, models, pbd, exclude, null);
    }

    // ---- The build, on the thread pool ----

    private async Task<SurfaceBuild> BuildCoreAsync(List<ActorCopy> copies, Vector3 centre, float radius, bool outerLayer, double frameworkMs, Stopwatch total)
    {
        var problems = new List<string>();
        var watch = Stopwatch.StartNew();
        var reads = copies.Select(copy => copy.Person is { } person ? Current(person) : null).ToList();
        var loads = new List<(int Actor, SurfaceModelInfo Info, Task<CachedModel> Task, bool Kept)>();
        for (var a = 0; a < copies.Count; a++)
        {
            if (copies[a].Problem is { } problem)
                problems.Add(problem);
            foreach (var info in copies[a].Models)
            {
                if (!info.Drawn)
                    continue;
                var (length, written) = Stamp(info.File);
                loads.Add((a, info, cache.Get(new ModelKey(info.File, info.Attributes, info.Shapes, length, written), out var kept), kept));
            }
        }
        await Task.WhenAll(loads.Select(load => load.Task)).ConfigureAwait(false);
        var read = new PersonBody?[copies.Count];
        for (var a = 0; a < copies.Count; a++)
            if (reads[a] is { } reading)
            {
                try
                {
                    read[a] = await reading.ConfigureAwait(false);
                    problems.AddRange(read[a]!.Body.Problems);
                }
                catch (Exception e)
                {
                    // The other bodies still count.
                    log.Debug(e, $"Actor {copies[a].ObjectIndex}'s body couldn't be read.");
                    problems.Add($"Actor {copies[a].ObjectIndex}'s body couldn't be read: {e.Message}");
                }
            }
        var loadMs = watch.Elapsed.TotalMilliseconds;

        watch.Restart();
        var bodies = new List<ContactBody>();
        var persons = new List<SurfacePerson?>();
        var scalings = new string?[loads.Count];
        for (var a = 0; a < copies.Count; a++)
        {
            var copy = copies[a];
            // An actor that couldn't be read has no body.
            if (copy.Problem != null || copy.Person != null && read[a] == null)
                continue;
            if (read[a] is { } person)
            {
                var drawn = new ContactBody(copy.ObjectIndex, person.Skin, ModelSkin.Pose(person.Skin, copy.Skeletons), copy.World, copy.Exclude);
                bodies.Add(drawn);
                persons.Add(new SurfacePerson(person.Body, drawn, copy.Adult));
                continue;
            }
            var models = new List<SurfaceModel>();
            for (var i = 0; i < loads.Count; i++)
            {
                var load = loads[i];
                if (load.Actor != a || load.Task.Result.Model is not { } mesh)
                    continue;
                RacialDeformer? deformer = null;
                if (copy.Pbd != null && load.Info.ModelRace is { } modelRace && modelRace != copy.Race)
                {
                    (deformer, var problem) = Deformer(copy.Pbd, copy.Race, modelRace);
                    if (problem != null)
                        problems.Add($"{load.Info.File}: drawn without racial scaling ({problem}).");
                    else
                        scalings[i] = $"c{modelRace:D4} to c{copy.Race:D4}";
                }
                models.Add(new SurfaceModel(mesh, deformer, load.Info.Hair));
            }
            var skin = ModelSkin.Of(copy.Skeletons, models);
            bodies.Add(new ContactBody(copy.ObjectIndex, skin, ModelSkin.Pose(skin, copy.Skeletons), copy.World, copy.Exclude));
            persons.Add(null);
        }
        var deformerMs = watch.Elapsed.TotalMilliseconds;

        var surface = SurfaceBuilder.Build(bodies, centre, radius, outerLayer, out var stats);
        var known = SurfacePeople.Of(bodies, persons, centre, radius, stats);
        var reports = new List<SurfaceModelReport>();
        for (var i = 0; i < loads.Count; i++)
        {
            var (a, info, task, kept) = loads[i];
            var cached = task.Result;
            var mesh = cached.Model;
            reports.Add(new SurfaceModelReport(copies[a].ObjectIndex, info, mesh?.VisibleVertices ?? 0, mesh?.TriangleCount ?? 0, kept, scalings[i], cached.Problem));
            if (cached.Problem != null)
                problems.Add($"{info.File}: {cached.Problem}");
        }
        foreach (var copy in copies)
            foreach (var info in copy.Models.Where(info => !info.Drawn))
                reports.Add(new SurfaceModelReport(copy.ObjectIndex, info, 0, 0, false, null, null));
        var timings = new SurfaceTimings(frameworkMs, loadMs, loads.Where(load => !load.Kept).Sum(load => load.Task.Result.ReadMs),
            loads.Where(load => !load.Kept).Sum(load => load.Task.Result.DecodeMs), deformerMs, stats.SkinMs, stats.GridMs, stats.OuterMs, total.Elapsed.TotalMilliseconds);
        List<SurfaceBodyReport> parts = [.. bodies.Select((body, b) =>
            new SurfaceBodyReport(body.Actor, persons[b]?.Body, body.Skin.Positions.Length, body.Skin.Hair.Length, stats.Bodies[b]))];
        return new SurfaceBuild(surface, known, parts, reports, timings, problems);
    }

    /// <summary>The racial deformer for a model race on a skeleton race from a pbd file, kept by the file's stamp.</summary>
    private (RacialDeformer? Deformer, string? Problem) Deformer(string pbd, ushort skeletonRace, ushort modelRace)
    {
        var (length, written) = Stamp(pbd);
        var key = (pbd, length, written, skeletonRace, modelRace);
        lock (deformerGate)
            if (deformers.TryGetValue(key, out var kept))
                return kept;
        (RacialDeformer?, string?) made;
        try
        {
            var bytes = ModelPaths.IsDisk(pbd) ? File.ReadAllBytes(pbd) : data.GetFile(pbd)?.Data;
            made = bytes != null ? (RacialDeformer.Create(bytes, skeletonRace, modelRace), null) : (null, "the racial deformer file isn't there");
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            made = (null, e.Message);
        }
        lock (deformerGate)
        {
            if (deformers.Count > 64)
                deformers.Clear();
            deformers[key] = made;
        }
        return made;
    }

    /// <summary>A disk file's length and write time, for the caches; zero for a game file or one that isn't there.</summary>
    private static (long Length, long Written) Stamp(string file)
    {
        if (!ModelPaths.IsDisk(file))
            return (0, 0);
        try
        {
            var info = new FileInfo(file);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc.Ticks) : (0, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (0, 0);
        }
    }

    /// <summary>A loaded file's bytes: a mod's file from disk, a game file from the game's data; null when there is none.</summary>
    private static async Task<byte[]?> Read(IDataManager data, IPluginLog log, string file)
    {
        try
        {
            if (ModelPaths.IsDisk(file))
                return File.Exists(file) ? await File.ReadAllBytesAsync(file).ConfigureAwait(false) : null;
            return data.FileExists(file) ? (await data.GetFileAsync<Lumina.Data.FileResource>(file, CancellationToken.None).ConfigureAwait(false)).Data : null;
        }
        catch (Exception e)
        {
            log.Debug(e, $"The body surface couldn't read {file}.");
            return null;
        }
    }
}
