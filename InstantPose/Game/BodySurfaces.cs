using System.Diagnostics;
using System.Numerics;
using System.Text;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using InstantPose.Camera;
using InstantPose.Posing;
using InstantPose.Posing.Contact;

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
/// One model of a build: its actor, what it is, its drawn vertices and triangles, whether the decode was kept from before, the racial scaling
/// it was drawn with ("c0201 to c0801", or null), the partial skeleton its bones reach deepest into, what the build skinned, kept and dropped
/// of it, and why it couldn't be read.
/// </summary>
internal sealed record SurfaceModelReport(int Actor, SurfaceModelInfo Info, int Vertices, int Triangles, bool Kept, string? Scaling,
    int Partial, SurfaceModelStats Used, string? Problem);

/// <summary>
/// A build's times, milliseconds: the framework-thread copy, the models' load (wall clock, read and decode on several threads) with the reads'
/// and decodes' sums, the racial deformers, the skinning, the grid, the outer layer (0 when left to the queries) and the whole build.
/// </summary>
internal sealed record SurfaceTimings(double FrameworkMs, double LoadMs, double ReadMs, double DecodeMs, double DeformerMs, double SkinMs, double GridMs,
    double OuterMs, double TotalMs);

/// <summary>A built surface with what went into it.</summary>
internal sealed record SurfaceBuild(BodySurface Surface, IReadOnlyList<SurfaceModelReport> Models, SurfaceTimings Timings, IReadOnlyList<string> Problems);

/// <summary>
/// Builds body surfaces (step H1 of the contact map) from what the game draws: every model on an actor's body draw object
/// (<c>CharacterBase.Models</c>) by the file its resource handle names, the enabled attributes and shapes, the draw-time pose the overlay
/// reads (so Customize+ scale counts) with each skeleton's place, and, for a person's model of another race, the racial deformer the game draws
/// it with from the <c>human.pbd</c> the actor's collection loads. Gear another slot hides is left out, as Instant Edit's look picker leaves it
/// out (<c>Services/ModelVisibility.cs</c>: the render model's bit 0 at 0x28), and so is the placeholder body. The copy is made on the
/// framework thread (Penumbra's resource list and path resolve are called there); the files, the decode, the skinning and the grid run on the thread pool, and decoded
/// models are kept by file, attributes and shapes (<see cref="ModelCache"/>). After Instant Edit's <c>LookPicker</c>.
/// </summary>
internal sealed class BodySurfaces(IFramework framework, IDataManager data, ActorTracker tracker, PoseWriter writer, PenumbraCollections collections,
    IPluginLog log)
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
    private readonly Lock deformerGate = new();
    private readonly Dictionary<(string File, long Length, long Written, ushort Skeleton, ushort Model), (RacialDeformer? Deformer, string? Problem)> deformers = [];

    /// <summary>The decoded models kept between builds.</summary>
    public ModelCache Cache => cache;

    /// <summary>Forgets the decoded models, the racial deformers and the game paths, so the next build reads everything again.</summary>
    public void Forget()
    {
        cache.Clear();
        lock (deformerGate)
            deformers.Clear();
        lock (gamePaths)
        {
            gamePaths.Clear();
            emptyLists.Clear();
        }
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
    public IReadOnlyList<SurfaceModelInfo> Models(int objectIndex) => Copy(objectIndex, new HashSet<string>()).Models;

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

    // ---- The copy, on the framework thread ----

    /// <summary>What a build needs of one actor, copied on the framework thread: null fields and a problem when it can't be read.</summary>
    private sealed record ActorCopy(int ObjectIndex, ushort Race, Matrix4x4 World, IReadOnlyList<SurfaceSkeleton> Skeletons, IReadOnlyDictionary<string, int> BonePartials,
        IReadOnlyList<SurfaceModelInfo> Models, string? Pbd, IReadOnlySet<string> Exclude, string? Problem);

    private List<ActorCopy> Copy(IReadOnlyList<SurfaceRequest> actors) => [.. actors.Select(actor => Copy(actor.ObjectIndex, actor.Exclude))];

    private unsafe ActorCopy Copy(int objectIndex, IReadOnlySet<string> exclude)
    {
        ActorCopy Failed(string problem) => new(objectIndex, 0, Matrix4x4.Identity, [], new Dictionary<string, int>(), [], null, exclude, problem);
        var actor = tracker.Find(objectIndex);
        var character = actor != null ? tracker.Validate(actor) : null;
        if (character == null)
            return Failed($"No tracked actor at index {objectIndex}.");
        var chara = ActorPose.ResolveSlot(character, SkeletonSlot.Body);
        var live = new LiveSlot();
        if (chara == null || chara->Models == null || !writer.ReadLive(objectIndex, SkeletonSlot.Body, live) || live.Model is not { } model)
            return Failed($"Actor {objectIndex}'s body isn't drawn.");

        var skeletons = new List<SurfaceSkeleton>();
        var bonePartials = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var p = 0; p < model.Partials.Count; p++)
        {
            if (live.Partial(p) is not { } pose || model.Partial(p)?.Description is not { } description || description.Bones.Length != pose.Length)
                continue;
            var bones = description.Bones;
            skeletons.Add(new SurfaceSkeleton([.. bones.Select(bone => bone.Name)], [.. bones.Select(bone => bone.Parent)],
                [.. bones.Select(bone => MotionTransform.From(bone.Reference))], [.. pose]));
            foreach (var bone in bones)
                bonePartials.TryAdd(bone.Name, p);
        }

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
        return new ActorCopy(objectIndex, race, PoseGizmo.World(live.Position, live.Rotation, live.Scale), skeletons, bonePartials, models, pbd, exclude, null);
    }

    // ---- The build, on the thread pool ----

    private async Task<SurfaceBuild> BuildCoreAsync(List<ActorCopy> copies, Vector3 centre, float radius, bool outerLayer, double frameworkMs, Stopwatch total)
    {
        var problems = new List<string>();
        var watch = Stopwatch.StartNew();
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
        var loadMs = watch.Elapsed.TotalMilliseconds;

        watch.Restart();
        var actors = new List<SurfaceActor>();
        var used = new List<int>();
        var scalings = new string?[loads.Count];
        for (var a = 0; a < copies.Count; a++)
        {
            var copy = copies[a];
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
                used.Add(i);
            }
            // An actor that couldn't be read has no models.
            if (copy.Problem == null)
                actors.Add(new SurfaceActor(copy.ObjectIndex, copy.World, copy.Skeletons, models, copy.Exclude));
        }
        var deformerMs = watch.Elapsed.TotalMilliseconds;

        var surface = SurfaceBuilder.Build(actors, centre, radius, outerLayer, out var stats);
        var counts = new Dictionary<int, SurfaceModelStats>();
        for (var i = 0; i < used.Count && i < stats.Models.Count; i++)
            counts[used[i]] = stats.Models[i];
        var reports = new List<SurfaceModelReport>();
        for (var i = 0; i < loads.Count; i++)
        {
            var (a, info, task, kept) = loads[i];
            var cached = task.Result;
            var mesh = cached.Model;
            var partial = mesh == null ? -1 : mesh.Bones.Select(bone => copies[a].BonePartials.GetValueOrDefault(bone, -1)).DefaultIfEmpty(-1).Max();
            reports.Add(new SurfaceModelReport(copies[a].ObjectIndex, info, mesh?.VisibleVertices ?? 0, mesh?.TriangleCount ?? 0, kept,
                scalings[i], partial, counts.GetValueOrDefault(i), cached.Problem));
            if (cached.Problem != null)
                problems.Add($"{info.File}: {cached.Problem}");
        }
        foreach (var copy in copies)
            foreach (var info in copy.Models.Where(info => !info.Drawn))
                reports.Add(new SurfaceModelReport(copy.ObjectIndex, info, 0, 0, false, null, -1, default, null));
        var timings = new SurfaceTimings(frameworkMs, loadMs, loads.Where(load => !load.Kept).Sum(load => load.Task.Result.ReadMs),
            loads.Where(load => !load.Kept).Sum(load => load.Task.Result.DecodeMs), deformerMs, stats.SkinMs, stats.GridMs, stats.OuterMs, total.Elapsed.TotalMilliseconds);
        return new SurfaceBuild(surface, reports, timings, problems);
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
